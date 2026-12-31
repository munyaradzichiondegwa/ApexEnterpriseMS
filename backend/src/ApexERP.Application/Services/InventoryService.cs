using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services
{
    public sealed record InventoryExpiryAlert(
        Guid LotBalanceId, Guid InventoryItemId, string Sku, string ItemName, Guid? WarehouseId, string? WarehouseCode,
        string LotNumber, string? SerialNumber, DateTime? ExpiryDate, decimal QuantityOnHand,
        decimal UnitCost, int? DaysToExpiry, string Status, bool IsQuarantined, string? QuarantineReason);

    /// <summary>
    /// Implements FIFO and Weighted-Average (AVCO) perpetual inventory costing. Financial
    /// receipts, issues and adjustments post to the GL; warehouse transfers and opening-stock
    /// location allocations preserve existing company value without duplicate GL postings.
    /// </summary>
    public class InventoryService
    {
        private readonly ApexErpDbContext _db;
        private readonly GlPostingService _gl;

        public InventoryService(ApexErpDbContext db, GlPostingService gl)
        {
            _db = db;
            _gl = gl;
        }

        public async Task<IReadOnlyList<InventoryExpiryAlert>> GetExpiryAlertsAsync(
            Guid companyId, DateTime asOfDate, int daysAhead = 90, CancellationToken ct = default)
        {
            if (companyId == Guid.Empty || asOfDate == default || daysAhead < 0 || daysAhead > 365)
                throw new InvalidOperationException("Expiry monitoring requires a company, valid as-of date and a horizon between 0 and 365 days.");

            var today = asOfDate.Date;
            var horizon = today.AddDays(daysAhead);
            var balances = await (
                from lot in _db.InventoryLotBalances
                join item in _db.InventoryItems on lot.InventoryItemId equals item.Id
                join warehouse in _db.Warehouses on lot.WarehouseId equals warehouse.Id into warehouseJoin
                from warehouse in warehouseJoin.DefaultIfEmpty()
                where lot.CompanyId == companyId && item.CompanyId == companyId &&
                    item.RequiresExpiryTracking && lot.QuantityOnHand > 0m &&
                    (!lot.ExpiryDate.HasValue || lot.ExpiryDate.Value.Date <= horizon)
                select new
                {
                    LotBalanceId = lot.Id, lot.InventoryItemId, item.Sku, ItemName = item.Name, lot.WarehouseId,
                    WarehouseCode = warehouse == null ? null : warehouse.Code,
                    lot.LotNumber, lot.SerialNumber, lot.ExpiryDate, lot.QuantityOnHand, lot.UnitCost,
                    lot.IsQuarantined, lot.QuarantineReason
                }).ToListAsync(ct);

            return balances.Select(x =>
            {
                var days = x.ExpiryDate.HasValue ? (int?)(x.ExpiryDate.Value.Date - today).Days : null;
                var status = !x.ExpiryDate.HasValue ? "MissingExpiry" :
                    x.ExpiryDate.Value.Date < today ? "Expired" :
                    x.ExpiryDate.Value.Date <= horizon ? "DueSoon" : "Current";
                return new InventoryExpiryAlert(x.LotBalanceId, x.InventoryItemId, x.Sku, x.ItemName,
                    x.WarehouseId, x.WarehouseCode, x.LotNumber, x.SerialNumber,
                    x.ExpiryDate, x.QuantityOnHand, x.UnitCost, days, status, x.IsQuarantined, x.QuarantineReason);
            }).OrderBy(x => x.ExpiryDate ?? DateTime.MinValue)
              .ThenBy(x => x.Sku).ThenBy(x => x.LotNumber).ToList();
        }

        public Task<InventoryLotBalance> SetLotQuarantineAsync(Guid companyId, Guid lotBalanceId,
            bool quarantine, string reason, Guid actorId, string? notes = null, CancellationToken ct = default)
        {
            if (companyId == Guid.Empty || lotBalanceId == Guid.Empty || actorId == Guid.Empty ||
                string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < 5)
                throw new InvalidOperationException("A valid company, lot balance, actor and reason of at least five characters are required.");
            if (!quarantine && string.IsNullOrWhiteSpace(notes))
                throw new InvalidOperationException("A release decision requires documented inspection or disposition notes.");

            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                var balance = await _db.InventoryLotBalances.FirstOrDefaultAsync(x =>
                    x.Id == lotBalanceId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("The traceability balance was not found in this company.");
                // Use the same item-level lock as issues and transfers so stock cannot
                // leave the warehouse while a quarantine decision is being committed.
                await _db.AcquireTransactionLockAsync(
                    $"inventory:item:{companyId:N}:{balance.InventoryItemId:N}", token);
                await _db.AcquireTransactionLockAsync(
                    $"inventory:lot-quarantine:{companyId:N}:{balance.InventoryItemId:N}:{balance.Id:N}", token);
                await _db.Entry(balance).ReloadAsync(token);
                if (balance.CompanyId != companyId || balance.QuantityOnHand <= 0m)
                    throw new InvalidOperationException("Only a positive traceability balance in this company can be quarantined or released.");

                if (quarantine)
                {
                    if (balance.IsQuarantined)
                        throw new InvalidOperationException("This lot or serial balance is already quarantined.");
                    balance.IsQuarantined = true;
                    balance.QuarantineReason = reason.Trim();
                    balance.QuarantinedAt = DateTime.UtcNow;
                    balance.QuarantinedBy = actorId;
                }
                else
                {
                    if (!balance.IsQuarantined)
                        throw new InvalidOperationException("This lot or serial balance is not currently quarantined.");
                    if (balance.QuarantinedBy == actorId)
                        throw new InvalidOperationException("The person who quarantined the stock cannot approve its release.");
                    var requiresExpiry = await _db.InventoryItems.AnyAsync(x =>
                        x.Id == balance.InventoryItemId && x.CompanyId == companyId &&
                        x.RequiresExpiryTracking, token);
                    if (requiresExpiry && !balance.ExpiryDate.HasValue)
                        throw new InvalidOperationException("An expiry-controlled lot with no recorded expiry date cannot be released from quarantine.");
                    if (balance.ExpiryDate.HasValue && balance.ExpiryDate.Value.Date < DateTime.UtcNow.Date)
                        throw new InvalidOperationException("Expired stock cannot be released from quarantine; use the controlled supplier-return or expiry write-off workflow.");
                    balance.IsQuarantined = false;
                    balance.QuarantineReason = null;
                    balance.QuarantinedAt = null;
                    balance.QuarantinedBy = null;
                }

                _db.InventoryLotQuarantineEvents.Add(new InventoryLotQuarantineEvent
                {
                    CompanyId = companyId, InventoryLotBalanceId = balance.Id,
                    Action = quarantine ? "Quarantined" : "Released",
                    Reason = reason.Trim(), Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(),
                    ActorId = actorId, OccurredAt = DateTime.UtcNow
                });
                await _db.SaveChangesAsync(token);
                return balance;
            }, ct);
        }

        public async Task<IReadOnlyList<InventoryLotQuarantineEvent>> GetLotQuarantineHistoryAsync(
            Guid companyId, Guid lotBalanceId, CancellationToken ct = default)
        {
            if (!await _db.InventoryLotBalances.AnyAsync(x =>
                x.Id == lotBalanceId && x.CompanyId == companyId, ct))
                throw new InvalidOperationException("The traceability balance was not found in this company.");
            return await _db.InventoryLotQuarantineEvents.Where(x =>
                x.CompanyId == companyId && x.InventoryLotBalanceId == lotBalanceId)
                .OrderBy(x => x.OccurredAt).ThenBy(x => x.Id).ToListAsync(ct);
        }

        /// <summary>Receive stock in (GRN, production receipt, positive adjustment).</summary>
        public Task<InventoryMovement> ReceiveAsync(Guid companyId, Guid itemId, Guid? warehouseId,
            decimal quantity, decimal unitCost, DateTime date, MovementType type, string? reference,
            Guid? costCentreId = null, CancellationToken ct = default, Guid? projectId = null,
            Guid? fundCentreId = null, Guid? grantId = null, string? lotNumber = null,
            string? serialNumber = null, DateTime? expiryDate = null, Guid? traceBalanceId = null,
            Guid? customerReturnId = null, Guid? customerReturnLineId = null, Guid? customerReturnCogsAccountId = null, Guid? customerReturnAssetAccountId = null)
        {
            if (quantity <= 0m || unitCost < 0m || date == default)
                throw new InvalidOperationException("A valid receipt date, positive quantity and non-negative unit cost are required.");

            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync($"inventory:item:{companyId:N}:{itemId:N}", token);
                var item = await _db.InventoryItems.FirstOrDefaultAsync(
                    i => i.Id == itemId && i.CompanyId == companyId && i.IsActive, token)
                    ?? throw new InvalidOperationException("Active inventory item not found in this company.");
                var latestMovementDate = await _db.InventoryMovements.Where(x =>
                    x.CompanyId == companyId && x.InventoryItemId == itemId)
                    .Select(x => (DateTime?)x.MovementDate).MaxAsync(token);
                if (latestMovementDate.HasValue && date.Date < latestMovementDate.Value.Date)
                    throw new InvalidOperationException("An inventory receipt cannot be backdated before the latest item movement; reconcile the valuation sequence before posting.");
                if (type == MovementType.CustomerReturn)
                {
                    if (!customerReturnId.HasValue || !customerReturnLineId.HasValue ||
                        !string.Equals(reference, $"CR-{customerReturnId.Value:N}-{customerReturnLineId.Value:N}", StringComparison.Ordinal))
                        throw new InvalidOperationException("A customer-return receipt must identify its exact return header and line.");
                    var sourceLine = await _db.CustomerReturnLines.FirstOrDefaultAsync(x =>
                        x.Id == customerReturnLineId.Value && x.CompanyId == companyId &&
                        x.CustomerReturnId == customerReturnId.Value && x.InventoryItemId == itemId, token)
                        ?? throw new InvalidOperationException("The customer-return source line does not match this inventory item and company.");
                    var sourceReturn = await _db.CustomerReturns.FirstOrDefaultAsync(x =>
                        x.Id == customerReturnId.Value && x.CompanyId == companyId && x.Status == "Inspected", token)
                        ?? throw new InvalidOperationException("Only an inspected customer return can create an inventory receipt.");
                    if (sourceLine.QuantityAccepted <= 0m || sourceLine.QuantityAccepted != quantity ||
                        sourceLine.Disposition is not ("Restock" or "Quarantine" or "Rework") ||
                        sourceLine.WarehouseId != warehouseId ||
                        Math.Abs(sourceLine.UnitCost - unitCost) > 0.000001m ||
                        sourceLine.InventoryLotBalanceId != traceBalanceId)
                        throw new InvalidOperationException("The return receipt quantity, cost, disposition and original trace identity must exactly match the inspected return line.");
                    if (!customerReturnCogsAccountId.HasValue || !await _db.GlAccounts.AnyAsync(a =>
                        a.Id == customerReturnCogsAccountId.Value && a.CompanyId == companyId && a.IsActive &&
                        a.IsPostable && a.Type == GlAccountType.Expense, token))
                        throw new InvalidOperationException("The original sale's COGS account must remain active, postable and in this company before a customer-return reversal.");
                    if (!customerReturnAssetAccountId.HasValue || !await _db.GlAccounts.AnyAsync(a =>
                        a.Id == customerReturnAssetAccountId.Value && a.CompanyId == companyId && a.IsActive &&
                        a.IsPostable && a.Type == GlAccountType.Asset, token))
                        throw new InvalidOperationException("The original inventory asset account must remain active, postable and in this company before a customer-return reversal.");
                    if (await _db.InventoryMovements.AnyAsync(x =>
                        x.CompanyId == companyId && x.CustomerReturnLineId == sourceLine.Id, token))
                        throw new InvalidOperationException("This customer-return line already has an inventory receipt.");
                }
                else if (customerReturnId.HasValue || customerReturnLineId.HasValue || customerReturnCogsAccountId.HasValue || customerReturnAssetAccountId.HasValue)
                    throw new InvalidOperationException("Customer-return source references may only be used for customer-return receipts.");
                if ((item.RequiresLotTracking || item.RequiresExpiryTracking) && string.IsNullOrWhiteSpace(lotNumber))
                    throw new InvalidOperationException("This inventory item requires a lot number on every receipt.");
                if (item.RequiresSerialTracking && (string.IsNullOrWhiteSpace(serialNumber) || quantity != 1m))
                    throw new InvalidOperationException("This inventory item requires one unique serial number per received unit.");
                if (item.RequiresExpiryTracking && !expiryDate.HasValue)
                    throw new InvalidOperationException("This inventory item requires an expiry date on every receipt.");
                if (item.RequiresExpiryTracking && string.IsNullOrWhiteSpace(lotNumber) && string.IsNullOrWhiteSpace(serialNumber))
                    throw new InvalidOperationException("Expiry-tracked inventory requires a lot or serial identity on every receipt.");
                if (!string.IsNullOrWhiteSpace(serialNumber) && await _db.InventoryLotBalances.AnyAsync(x =>
                    x.CompanyId == companyId && x.InventoryItemId == itemId && x.SerialNumber == serialNumber.Trim() &&
                    !(type == MovementType.CustomerReturn && traceBalanceId.HasValue && x.Id == traceBalanceId.Value && x.QuantityOnHand == 0m), token))
                    throw new InvalidOperationException("The serial number has already been recorded for this inventory item.");
                if (expiryDate.HasValue && expiryDate.Value.Date < date.Date && type is not (MovementType.Adjustment or MovementType.CustomerReturn))
                    throw new InvalidOperationException("A lot expiry date cannot precede its receipt date.");
                if (warehouseId.HasValue && !await _db.Warehouses.AnyAsync(
                    w => w.Id == warehouseId.Value && w.CompanyId == companyId && w.IsActive, token))
                    throw new InvalidOperationException("The selected warehouse is not active in this company.");
                if (costCentreId.HasValue && !await _db.CostCentres.AnyAsync(
                    c => c.Id == costCentreId.Value && c.CompanyId == companyId, token))
                    throw new InvalidOperationException("The selected cost centre does not belong to this company.");
                if (fundCentreId.HasValue && !await _db.FundCentres.AnyAsync(
                    x => x.Id == fundCentreId.Value && x.CompanyId == companyId && !x.IsClosed, token))
                    throw new InvalidOperationException("The selected fund centre is closed or does not belong to this company.");
                if (grantId.HasValue && !await _db.Grants.AnyAsync(
                    x => x.Id == grantId.Value && x.CompanyId == companyId, token))
                    throw new InvalidOperationException("The selected grant does not belong to this company.");

                if (_db.CurrentCompanyId != companyId)
                    throw new InvalidOperationException("The active company context does not match the inventory movement company.");
                var functionalCurrency = await _db.Companies.IgnoreQueryFilters().Where(x => x.Id == companyId)
                    .Select(x => x.FunctionalCurrency).FirstOrDefaultAsync(token);
                if (string.IsNullOrWhiteSpace(functionalCurrency))
                    throw new InvalidOperationException("Company functional currency is not configured.");

                var movement = new InventoryMovement
                {
                    CompanyId = companyId, InventoryItemId = itemId, WarehouseId = warehouseId,
                    MovementDate = date, MovementType = type, Quantity = quantity, UnitCost = unitCost, Reference = reference,
                    CostCentreId = costCentreId, ProjectId = projectId, FundCentreId = fundCentreId, GrantId = grantId,
                    CustomerReturnId = customerReturnId, CustomerReturnLineId = customerReturnLineId
                };
                if (item.ValuationMethod == ValuationMethod.FIFO)
                {
                    item.AverageCost = await WeightedAverageAfterReceiptAsync(item, quantity, unitCost, token);
                }
                else
                {
                    var existingValue = item.QuantityOnHand * item.AverageCost;
                    var incomingValue = quantity * unitCost;
                    var newQty = item.QuantityOnHand + quantity;
                    item.AverageCost = newQty == 0m ? 0m : JournalValidator.Round((existingValue + incomingValue) / newQty);
                }

                item.QuantityOnHand += quantity;
                var totalValue = JournalValidator.Round(quantity * unitCost);
                var offsetAccountId = type == MovementType.CustomerReturn
                    ? customerReturnCogsAccountId!.Value
                    : await ResolveReceiptOffsetAccountAsync(companyId, item, type, token);
                var assetAccountId = type == MovementType.CustomerReturn
                    ? customerReturnAssetAccountId!.Value
                    : item.AssetAccountId;
                var journal = await _gl.PostAsync(companyId, date, MapSource(type),
                    $"Stock receipt: {item.Sku} x{quantity}", reference,
                    new[]
                    {
                        new GlLineRequest(assetAccountId, totalValue, 0m, functionalCurrency, 1m, costCentreId, "Inventory asset increase", fundCentreId, grantId, ProjectId: projectId),
                        new GlLineRequest(offsetAccountId, 0m, totalValue, functionalCurrency, 1m, costCentreId, "GRNI / WIP / inventory adjustment offset", fundCentreId, grantId, ProjectId: projectId)
                    }, token);

                // Persist the posted journal before inserting the movement. Database guards
                // require customer-return receipts to reference an already-posted journal at
                // INSERT time; adding the movement before PostAsync flushes it with a null FK.
                movement.JournalEntryId = journal.Id;
                _db.InventoryMovements.Add(movement);
                if (item.ValuationMethod == ValuationMethod.FIFO)
                {
                    _db.InventoryCostLayers.Add(new InventoryCostLayer
                    {
                        CompanyId = companyId, InventoryItemId = itemId, WarehouseId = warehouseId,
                        ReceiptDate = date, OriginalQuantity = quantity, RemainingQuantity = quantity,
                        UnitCost = unitCost, SourceMovementId = movement.Id
                    });
                }
                var normalizedLotNumber = string.IsNullOrWhiteSpace(lotNumber)
                    ? (string.IsNullOrWhiteSpace(serialNumber) ? null : serialNumber.Trim())
                    : lotNumber.Trim();
                var normalizedSerialNumber = string.IsNullOrWhiteSpace(serialNumber) ? null : serialNumber.Trim();
                var normalizedExpiryDate = expiryDate?.Date;
                if (traceBalanceId.HasValue)
                {
                    var existingBalance = await _db.InventoryLotBalances.FirstOrDefaultAsync(x =>
                        x.Id == traceBalanceId.Value && x.CompanyId == companyId &&
                        x.InventoryItemId == itemId && x.WarehouseId == warehouseId &&
                        x.LotNumber == normalizedLotNumber && x.SerialNumber == normalizedSerialNumber &&
                        x.ExpiryDate == normalizedExpiryDate, token)
                        ?? throw new InvalidOperationException("The selected traceability balance no longer matches the receipt identity.");
                    if (item.RequiresSerialTracking &&
                        !(type == MovementType.CustomerReturn && existingBalance.SerialNumber != null &&
                          existingBalance.QuantityOnHand == 0m && quantity == 1m))
                        throw new InvalidOperationException("A serial-tracked receipt cannot increase an existing serial balance except for the exact dispatched serial on an authorised customer return.");
                    var previousQuantity = existingBalance.QuantityOnHand;
                    var newQuantity = previousQuantity + quantity;
                    existingBalance.UnitCost = newQuantity > 0m
                        ? JournalValidator.Round((previousQuantity * existingBalance.UnitCost + quantity * unitCost) / newQuantity)
                        : unitCost;
                    existingBalance.QuantityOnHand = newQuantity;
                }
                else if (!string.IsNullOrWhiteSpace(lotNumber) || !string.IsNullOrWhiteSpace(serialNumber) || item.RequiresExpiryTracking)
                {
                    _db.InventoryLotBalances.Add(new InventoryLotBalance
                    {
                        CompanyId = companyId, InventoryItemId = itemId, WarehouseId = warehouseId,
                        LotNumber = string.IsNullOrWhiteSpace(lotNumber) ? serialNumber!.Trim() : lotNumber.Trim(),
                        SerialNumber = string.IsNullOrWhiteSpace(serialNumber) ? null : serialNumber.Trim(),
                        ExpiryDate = expiryDate?.Date, QuantityOnHand = quantity, UnitCost = unitCost,
                        SourceMovementId = movement.Id
                    });
                }
                await _db.SaveChangesAsync(token);
                return movement;
            }, ct);
        }

        /// <summary>Issue stock out (sale, production issue, negative adjustment). Costs the issue using the
        /// item's configured valuation method and posts COGS.</summary>
        public Task<InventoryMovement> IssueAsync(Guid companyId, Guid itemId, Guid? warehouseId,
            decimal quantity, DateTime date, MovementType type, string? reference,
            Guid? costCentreId = null, CancellationToken ct = default, Guid? projectId = null,
            Guid? fundCentreId = null, Guid? grantId = null, Guid? salesOrderId = null,
            string? lotNumber = null, string? serialNumber = null, Guid? traceBalanceId = null,
            Guid? sourceMovementId = null, Guid? deliveryNoteId = null, Guid? deliveryNoteLineId = null)
        {
            if (quantity <= 0m || date == default)
                throw new InvalidOperationException("A valid issue date and positive issue quantity are required.");

            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync($"inventory:item:{companyId:N}:{itemId:N}", token);
                var item = await _db.InventoryItems.FirstOrDefaultAsync(
                    i => i.Id == itemId && i.CompanyId == companyId && i.IsActive, token)
                    ?? throw new InvalidOperationException("Active inventory item not found in this company.");
                var latestMovementDate = await _db.InventoryMovements.Where(x =>
                    x.CompanyId == companyId && x.InventoryItemId == itemId)
                    .Select(x => (DateTime?)x.MovementDate).MaxAsync(token);
                if (latestMovementDate.HasValue && date.Date < latestMovementDate.Value.Date)
                    throw new InvalidOperationException("An inventory issue cannot be backdated before the latest item movement; reconcile the valuation sequence before posting.");
                if (type == MovementType.Sale)
                {
                    if (!salesOrderId.HasValue)
                        throw new InvalidOperationException("A sale issue must be linked to its confirmed or invoiced sales order.");
                    var salesOrder = await _db.SalesOrders.Include(x => x.Lines).FirstOrDefaultAsync(x =>
                        x.Id == salesOrderId.Value && x.CompanyId == companyId &&
                        (x.Status == SalesOrderStatus.Confirmed || x.Status == SalesOrderStatus.Invoiced), token)
                        ?? throw new InvalidOperationException("The linked sales order must remain confirmed or invoiced in this company.");
                    if (deliveryNoteId.HasValue || deliveryNoteLineId.HasValue)
                    {
                        if (!deliveryNoteId.HasValue || !deliveryNoteLineId.HasValue)
                            throw new InvalidOperationException("A delivery-note sale issue must identify both its header and exact line.");
                        var note = await _db.DeliveryNotes.Include(x => x.Lines).FirstOrDefaultAsync(x =>
                            x.Id == deliveryNoteId.Value && x.CompanyId == companyId &&
                            x.SalesOrderId == salesOrder.Id && x.Status == "Draft", token)
                            ?? throw new InvalidOperationException("The delivery note must be a draft for this sales order.");
                        var noteLine = note.Lines.SingleOrDefault(x => x.Id == deliveryNoteLineId.Value &&
                            x.InventoryItemId == itemId && salesOrder.Lines.Any(orderLine =>
                                orderLine.Id == x.SalesOrderLineId && orderLine.InventoryItemId == itemId))
                            ?? throw new InvalidOperationException("The delivery-note line must reference an exact line on this sales order.");
                        var expectedReference = $"DN-{note.Id:N}-{noteLine.Id:N}";
                        var expectedTraceReference = traceBalanceId.HasValue
                            ? $"{expectedReference}|TRACE:{traceBalanceId.Value:N}" : expectedReference;
                        if (!string.Equals(reference, expectedTraceReference, StringComparison.Ordinal))
                            throw new InvalidOperationException("The sale movement reference must identify the exact delivery-note line and, when selected, its exact trace balance.");
                        var previouslyIssued = await _db.InventoryMovements.Where(x =>
                            x.CompanyId == companyId && x.MovementType == MovementType.Sale &&
                            x.DeliveryNoteLineId == noteLine.Id)
                            .SumAsync(x => (decimal?)(-x.Quantity), token) ?? 0m;
                        if (previouslyIssued + quantity > noteLine.Quantity)
                            throw new InvalidOperationException("The sale issue exceeds the quantity authorised by its delivery-note line.");
                    }
                    else
                    {
                        var expectedReference = $"SO-FULFILL-{salesOrder.Id:N}-{itemId:N}";
                        if (!string.Equals(reference, expectedReference, StringComparison.Ordinal))
                            throw new InvalidOperationException("The sale movement reference must identify the exact sales-order and item fulfilment.");
                        var orderedQuantity = salesOrder.Lines.Where(x => x.InventoryItemId == itemId).Sum(x => x.Quantity);
                        var previouslyIssued = await _db.InventoryMovements.Where(x =>
                            x.CompanyId == companyId && x.InventoryItemId == itemId &&
                            x.MovementType == MovementType.Sale &&
                            (x.SalesOrderId == salesOrder.Id || x.Reference == expectedReference))
                            .SumAsync(x => (decimal?)(-x.Quantity), token) ?? 0m;
                        if (orderedQuantity <= 0m || previouslyIssued + quantity > orderedQuantity)
                            throw new InvalidOperationException("The sale issue exceeds the remaining quantity reserved by its sales order.");
                    }
                }
                else
                {
                    var reservedLines = await (from line in _db.SalesOrderLines
                        join order in _db.SalesOrders on line.SalesOrderId equals order.Id
                        where order.CompanyId == companyId && line.InventoryItemId == itemId &&
                            (order.Status == SalesOrderStatus.Confirmed || order.Status == SalesOrderStatus.Invoiced)
                        select new { line.Id, line.Quantity }).ToListAsync(token);
                    var reservedLineIds = reservedLines.Select(x => x.Id).ToList();
                    var dispatchedByLine = reservedLineIds.Count == 0
                        ? new Dictionary<Guid, decimal>()
                        : (await (from deliveryLine in _db.DeliveryNoteLines
                            join dispatchedMovement in _db.InventoryMovements on (Guid?)deliveryLine.Id equals dispatchedMovement.DeliveryNoteLineId
                            where deliveryLine.CompanyId == companyId && reservedLineIds.Contains(deliveryLine.SalesOrderLineId) &&
                                dispatchedMovement.CompanyId == companyId && dispatchedMovement.MovementType == MovementType.Sale
                            group dispatchedMovement by deliveryLine.SalesOrderLineId into grouped
                            select new { SalesOrderLineId = grouped.Key, Quantity = grouped.Sum(x => -x.Quantity) })
                            .ToListAsync(token)).ToDictionary(x => x.SalesOrderLineId, x => x.Quantity);
                    var reservedQuantity = reservedLines.Sum(x =>
                        Math.Max(0m, x.Quantity - dispatchedByLine.GetValueOrDefault(x.Id)));
                    // Distinguish a genuine reservation conflict from ordinary stock shortage.
                    // When physical stock itself is insufficient, let the stock validation below
                    // report that condition; reservation protection applies only when stock exists
                    // but some of it is committed to confirmed/invoiced sales orders.
                    if (reservedQuantity > 0m && item.QuantityOnHand >= quantity &&
                        item.QuantityOnHand - reservedQuantity < quantity)
                        throw new InvalidOperationException($"The issue would consume stock reserved for confirmed sales orders. On hand {item.QuantityOnHand}, reserved {reservedQuantity}, requested {quantity}.");
                }
                if (warehouseId.HasValue && !await _db.Warehouses.AnyAsync(
                    w => w.Id == warehouseId.Value && w.CompanyId == companyId && w.IsActive, token))
                    throw new InvalidOperationException("The selected warehouse is not active in this company.");
                if (costCentreId.HasValue && !await _db.CostCentres.AnyAsync(
                    c => c.Id == costCentreId.Value && c.CompanyId == companyId, token))
                    throw new InvalidOperationException("The selected cost centre does not belong to this company.");
                if (fundCentreId.HasValue && !await _db.FundCentres.AnyAsync(
                    x => x.Id == fundCentreId.Value && x.CompanyId == companyId && !x.IsClosed, token))
                    throw new InvalidOperationException("The selected fund centre is closed or does not belong to this company.");
                if (grantId.HasValue && !await _db.Grants.AnyAsync(
                    x => x.Id == grantId.Value && x.CompanyId == companyId, token))
                    throw new InvalidOperationException("The selected grant does not belong to this company.");
                if (item.QuantityOnHand < quantity)
                    throw new InvalidOperationException($"Insufficient company-wide stock for {item.Sku}: on hand {item.QuantityOnHand}, requested {quantity}.");
                var hasWarehouseMovements = await _db.InventoryMovements.AnyAsync(x =>
                    x.CompanyId == companyId && x.InventoryItemId == itemId && x.WarehouseId.HasValue, token);
                decimal availableInSelectedLocation;
                if (warehouseId.HasValue || hasWarehouseMovements)
                {
                    var locationMovements = _db.InventoryMovements.Where(x =>
                        x.CompanyId == companyId && x.InventoryItemId == itemId &&
                        x.WarehouseId == warehouseId);
                    availableInSelectedLocation = await locationMovements
                        .Select(x => (decimal?)x.Quantity).SumAsync(token) ?? 0m;
                }
                else
                {
                    // Legacy items with no warehouse-tagged movement history are treated as
                    // unassigned stock until an evidenced opening allocation is recorded.
                    availableInSelectedLocation = item.QuantityOnHand;
                }
                if (availableInSelectedLocation < quantity)
                    throw new InvalidOperationException($"Insufficient stock in the selected warehouse or unassigned location for {item.Sku}: available {availableInSelectedLocation}, requested {quantity}.");
                var selectedLocationValue = await _db.InventoryMovements
                    .Where(x => x.CompanyId == companyId && x.InventoryItemId == itemId &&
                        x.WarehouseId == warehouseId)
                    .Select(x => (decimal?)(x.Quantity * x.UnitCost))
                    .SumAsync(token) ?? 0m;

                var traceBalances = new List<InventoryLotBalance>();
                var hasTraceBalances = await _db.InventoryLotBalances.AnyAsync(x =>
                    x.CompanyId == companyId && x.InventoryItemId == itemId &&
                    x.WarehouseId == warehouseId && x.QuantityOnHand > 0m, token);
                var isExplicitExpiryWriteOff = type == MovementType.Adjustment &&
                    traceBalanceId.HasValue && sourceMovementId.HasValue &&
                    reference?.StartsWith("EXPIRY-WRITEOFF:", StringComparison.OrdinalIgnoreCase) == true;
                if (!isExplicitExpiryWriteOff && type != MovementType.SupplierReturn)
                {
                    var quarantinedBalance = await _db.InventoryLotBalances.AnyAsync(x =>
                        x.CompanyId == companyId && x.InventoryItemId == itemId &&
                        x.WarehouseId == warehouseId && x.QuantityOnHand > 0m && x.IsQuarantined &&
                        (!string.IsNullOrWhiteSpace(lotNumber) ? x.LotNumber == lotNumber.Trim() : true) &&
                        (!string.IsNullOrWhiteSpace(serialNumber) ? x.SerialNumber == serialNumber.Trim() : true) &&
                        (!traceBalanceId.HasValue || x.Id == traceBalanceId.Value), token);
                    if (quarantinedBalance)
                        throw new InvalidOperationException("The selected lot or serial balance is quarantined and cannot be issued, transferred or adjusted until an independent release decision is recorded.");
                }
                // Expiry-controlled lots default to FEFO when the caller has not pinned a lot.
                // Serial-controlled stock and supplier returns still require exact identities.
                var autoSelectFefo = item.RequiresExpiryTracking && !item.RequiresSerialTracking &&
                    string.IsNullOrWhiteSpace(lotNumber) && string.IsNullOrWhiteSpace(serialNumber) &&
                    !traceBalanceId.HasValue && type != MovementType.SupplierReturn && !isExplicitExpiryWriteOff;
                if (item.RequiresLotTracking && string.IsNullOrWhiteSpace(lotNumber) && !autoSelectFefo)
                    throw new InvalidOperationException("This inventory item requires a lot number on every issue.");
                if (item.RequiresSerialTracking && (string.IsNullOrWhiteSpace(serialNumber) || quantity != 1m))
                    throw new InvalidOperationException("This inventory item requires one exact serial number per issued unit.");
                if (item.RequiresExpiryTracking && string.IsNullOrWhiteSpace(lotNumber) &&
                    string.IsNullOrWhiteSpace(serialNumber) && !traceBalanceId.HasValue && !autoSelectFefo)
                    throw new InvalidOperationException("Expiry-tracked inventory issues must identify the exact lot or serial balance.");
                if (item.RequiresLotTracking || item.RequiresSerialTracking || item.RequiresExpiryTracking ||
                    hasTraceBalances || autoSelectFefo || !string.IsNullOrWhiteSpace(lotNumber) ||
                    !string.IsNullOrWhiteSpace(serialNumber) || traceBalanceId.HasValue)
                {
                    var traceQuery = _db.InventoryLotBalances.Where(x => x.CompanyId == companyId &&
                        x.InventoryItemId == itemId && x.WarehouseId == warehouseId && x.QuantityOnHand > 0m &&
                        (!x.IsQuarantined || type == MovementType.SupplierReturn || isExplicitExpiryWriteOff));
                    if (!string.IsNullOrWhiteSpace(lotNumber))
                        traceQuery = traceQuery.Where(x => x.LotNumber == lotNumber.Trim());
                    if (!string.IsNullOrWhiteSpace(serialNumber))
                        traceQuery = traceQuery.Where(x => x.SerialNumber == serialNumber.Trim());
                    if (sourceMovementId.HasValue)
                        traceQuery = traceQuery.Where(x => x.SourceMovementId == sourceMovementId.Value);
                    if (traceBalanceId.HasValue)
                        traceQuery = traceQuery.Where(x => x.Id == traceBalanceId.Value);
                    traceBalances = await traceQuery.OrderBy(x => x.ExpiryDate)
                        .ThenBy(x => x.CreatedAt).ThenBy(x => x.Id).ToListAsync(token);
                    if (item.RequiresExpiryTracking && traceBalances.Any(x => !x.ExpiryDate.HasValue))
                        throw new InvalidOperationException("Expiry-tracked inventory contains a traceability balance without an expiry date; reconcile it before issuing stock.");
                    if (isExplicitExpiryWriteOff && traceBalances.Any(x => !x.IsQuarantined))
                        throw new InvalidOperationException("An expiry write-off must identify a quarantined traceability balance; quarantine the exact lot or serial before posting its write-off.");
                    if (isExplicitExpiryWriteOff && traceBalances.Any(x =>
                        !x.ExpiryDate.HasValue || x.ExpiryDate.Value.Date >= date.Date))
                        throw new InvalidOperationException("An expiry write-off must identify stock that was expired on or before the write-off date; a caller-supplied reference cannot convert unexpired stock into an expiry disposal.");
                    if (autoSelectFefo)
                    {
                        // FEFO governs physical lot selection, not the financial FIFO cost-layer
                        // sequence. Expired lots remain traceable but are never selected for issue.
                        traceBalances = traceBalances.Where(x => x.ExpiryDate!.Value.Date >= date.Date)
                            .OrderBy(x => x.ExpiryDate).ThenBy(x => x.CreatedAt).ThenBy(x => x.Id).ToList();
                        if (traceBalances.Sum(x => x.QuantityOnHand) < quantity)
                            throw new InvalidOperationException("Insufficient unexpired traceable stock for FEFO issue in this warehouse.");
                    }
                    else
                    {
                        // Expired traceable stock may be returned to the supplier or written off
                        // through an explicit reference, but never sold or issued to production.
                        var containsExpiredStock = traceBalances.Any(x =>
                            x.ExpiryDate.HasValue && x.ExpiryDate.Value.Date < date.Date);
                        if (containsExpiredStock && type != MovementType.SupplierReturn && !isExplicitExpiryWriteOff)
                            throw new InvalidOperationException("Expired lot stock may only be returned to its supplier or removed through an explicitly referenced expiry write-off; it cannot be issued for sale, production or general adjustment.");
                        if (traceBalances.Sum(x => x.QuantityOnHand) < quantity)
                            throw new InvalidOperationException("The selected lot or serial does not have sufficient traceable quantity in this warehouse.");
                    }
                }
                if (_db.CurrentCompanyId != companyId)
                    throw new InvalidOperationException("The active company context does not match the inventory movement company.");
                var functionalCurrency = await _db.Companies.IgnoreQueryFilters().Where(x => x.Id == companyId)
                    .Select(x => x.FunctionalCurrency).FirstOrDefaultAsync(token);
                if (string.IsNullOrWhiteSpace(functionalCurrency))
                    throw new InvalidOperationException("Company functional currency is not configured.");

                if (type == MovementType.SupplierReturn && !sourceMovementId.HasValue)
                    throw new InvalidOperationException("A supplier return must reference the exact source GRN inventory movement.");
                // Traceability determines which eligible receipt sources may be consumed;
                // FIFO valuation still orders those sources by receipt date, not by FEFO expiry.
                var fifoSourceMovementIds = traceBalances.Count > 0
                    ? traceBalances.Select(x => x.SourceMovementId).Distinct().ToList()
                    : sourceMovementId.HasValue ? new List<Guid> { sourceMovementId.Value } : null;
                var avcoUnitCost = (warehouseId.HasValue || hasWarehouseMovements) &&
                    availableInSelectedLocation > 0m
                    ? JournalValidator.Round(selectedLocationValue / availableInSelectedLocation)
                    : item.AverageCost;
                var costOfIssue = item.ValuationMethod == ValuationMethod.FIFO
                    ? await ConsumeFifoLayersAsync(companyId, itemId, warehouseId, quantity, token, fifoSourceMovementIds)
                    : JournalValidator.Round(quantity * avcoUnitCost);
                item.QuantityOnHand -= quantity;
                var traceRemaining = quantity;
                foreach (var traceBalance in traceBalances)
                {
                    if (traceRemaining <= 0m) break;
                    var consumed = Math.Min(traceBalance.QuantityOnHand, traceRemaining);
                    traceBalance.QuantityOnHand -= consumed;
                    traceRemaining -= consumed;
                }

                var movement = new InventoryMovement
                {
                    CompanyId = companyId, InventoryItemId = itemId, WarehouseId = warehouseId,
                    MovementDate = date, MovementType = type, Quantity = -quantity,
                    UnitCost = JournalValidator.Round(costOfIssue / quantity), Reference = reference,
                    CostCentreId = costCentreId, ProjectId = projectId, FundCentreId = fundCentreId, GrantId = grantId,
                    SalesOrderId = salesOrderId, DeliveryNoteId = deliveryNoteId, DeliveryNoteLineId = deliveryNoteLineId
                };
                _db.InventoryMovements.Add(movement);

                var debitAccountId = await ResolveIssueDebitAccountAsync(companyId, item, type, token);
                var journal = await _gl.PostAsync(companyId, date, MapSource(type),
                    $"Stock issue: {item.Sku} x{quantity}", reference,
                    new[]
                    {
                        new GlLineRequest(debitAccountId, costOfIssue, 0m, functionalCurrency, 1m, costCentreId, "COGS / WIP / inventory adjustment loss", fundCentreId, grantId, ProjectId: projectId),
                        new GlLineRequest(item.AssetAccountId, 0m, costOfIssue, functionalCurrency, 1m, costCentreId, "Inventory asset decrease", fundCentreId, grantId, ProjectId: projectId)
                    }, token);

                movement.JournalEntryId = journal.Id;
                await _db.SaveChangesAsync(token);
                return movement;
            }, ct);
        }

        /// <summary>Consumes the oldest remaining FIFO cost layers first and returns the total cost of the issue.</summary>
        /// <summary>
        /// Posts the GRNI/PPV difference when an AVCO supplier return removes inventory at its
        /// current carrying average but the supplier credit reverses the original receipt price.
        /// The stock issue journal remains valued at AVCO; this companion journal reconciles GRNI
        /// to the original receipt amount without distorting the inventory asset.
        /// </summary>
        public Task<Guid?> PostSupplierReturnPriceVarianceAsync(Guid companyId, decimal quantity,
            decimal receiptUnitCost, decimal inventoryCarryingUnitCost, DateTime postingDate,
            string reference, Guid postedBy, Guid? costCentreId = null, Guid? projectId = null,
            Guid? fundCentreId = null, Guid? grantId = null, CancellationToken ct = default)
        {
            if (companyId == Guid.Empty || quantity <= 0m || receiptUnitCost < 0m ||
                inventoryCarryingUnitCost < 0m || postingDate == default ||
                string.IsNullOrWhiteSpace(reference) || postedBy == Guid.Empty)
                throw new InvalidOperationException("Supplier-return PPV requires valid company, quantity, costs, date, reference and posting user.");

            var variance = JournalValidator.Round(quantity * (receiptUnitCost - inventoryCarryingUnitCost));
            if (Math.Abs(variance) <= 0.000001m)
                return Task.FromResult<Guid?>(null);

            return _db.InTransactionAsync<Guid?>(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync("inventory:supplier-return-ppv:" +
                    companyId.ToString("N") + ":" + reference, token);
                var grniAccountId = await ResolveConfiguredAccountAsync(companyId,
                    "inventory.accounting.grniAccountId", GlAccountType.Liability,
                    "GRNI liability", token);
                var ppvAccountId = await ResolveConfiguredAccountAsync(companyId,
                    "inventory.accounting.purchasePriceVarianceAccountId", GlAccountType.Expense,
                    "purchase price variance expense", token);
                var company = await _db.Companies.FirstOrDefaultAsync(x => x.Id == companyId, token)
                    ?? throw new InvalidOperationException("Company not found for supplier-return PPV posting.");
                var currency = company.FunctionalCurrency?.Trim().ToUpperInvariant();
                if (string.IsNullOrWhiteSpace(currency))
                    throw new InvalidOperationException("Company functional currency is required for supplier-return PPV posting.");

                var amount = Math.Abs(variance);
                var lines = variance > 0m
                    ? new[]
                    {
                        new GlLineRequest(grniAccountId, amount, 0m, currency, 1m, costCentreId,
                            "Supplier return reverses GRNI at original receipt price", fundCentreId, grantId,
                            ProjectId: projectId),
                        new GlLineRequest(ppvAccountId, 0m, amount, currency, 1m, costCentreId,
                            "Favourable AVCO supplier-return purchase price variance", fundCentreId, grantId,
                            ProjectId: projectId)
                    }
                    : new[]
                    {
                        new GlLineRequest(ppvAccountId, amount, 0m, currency, 1m, costCentreId,
                            "Unfavourable AVCO supplier-return purchase price variance", fundCentreId, grantId,
                            ProjectId: projectId),
                        new GlLineRequest(grniAccountId, 0m, amount, currency, 1m, costCentreId,
                            "Supplier return GRNI correction to original receipt price", fundCentreId, grantId,
                            ProjectId: projectId)
                    };
                var journal = await _gl.PostAsync(companyId, postingDate, JournalSource.Procurement,
                    "Supplier return AVCO purchase price variance", reference, lines, token, postedBy);
                return (Guid?)journal.Id;
            }, ct);
        }

        private async Task<decimal> ConsumeFifoLayersAsync(Guid companyId, Guid itemId, Guid? warehouseId,
            decimal quantity, CancellationToken ct, IReadOnlyCollection<Guid>? sourceMovementIds = null)
        {
            var query = _db.InventoryCostLayers
                .Where(l => l.CompanyId == companyId && l.InventoryItemId == itemId &&
                    l.WarehouseId == warehouseId && l.RemainingQuantity > 0);
            if (sourceMovementIds != null)
                query = query.Where(l => sourceMovementIds.Contains(l.SourceMovementId));
            var layers = await query
                .OrderBy(l => l.ReceiptDate).ThenBy(l => l.CreatedAt).ThenBy(l => l.Id)
                .ToListAsync(ct);

            decimal remainingToConsume = quantity;
            decimal totalCost = 0m;
            foreach (var layer in layers)
            {
                if (remainingToConsume <= 0) break;
                var take = Math.Min(layer.RemainingQuantity, remainingToConsume);
                layer.RemainingQuantity -= take;
                totalCost += take * layer.UnitCost;
                remainingToConsume -= take;
            }

            if (remainingToConsume > 0)
                throw new InvalidOperationException("FIFO cost layers insufficient to cost the full issue quantity (data integrity issue).");

            return JournalValidator.Round(totalCost);
        }

        private Task<decimal> WeightedAverageAfterReceiptAsync(InventoryItem item, decimal qty, decimal unitCost, CancellationToken ct)
        {
            var existingValue = item.QuantityOnHand * item.AverageCost;
            var incomingValue = qty * unitCost;
            var newQty = item.QuantityOnHand + qty;
            return Task.FromResult(newQty == 0 ? 0 : JournalValidator.Round((existingValue + incomingValue) / newQty));
        }

        private static JournalSource MapSource(MovementType type) => type switch
        {
            MovementType.ProductionIssue or MovementType.ProductionReceipt => JournalSource.Manufacturing,
            MovementType.GRN or MovementType.SupplierReturn => JournalSource.Procurement,
            _ => JournalSource.Inventory
        };

        private Task<Guid> ResolveReceiptOffsetAccountAsync(Guid companyId, InventoryItem item, MovementType type, CancellationToken ct)
        {
            return type switch
            {
                MovementType.GRN or MovementType.SupplierReturn => ResolveConfiguredAccountAsync(companyId, "inventory.accounting.grniAccountId", GlAccountType.Liability, "GRNI liability", ct),
                MovementType.ProductionReceipt => ResolveConfiguredAccountAsync(companyId, "inventory.accounting.wipAccountId", GlAccountType.Asset, "work-in-progress asset", ct),
                MovementType.Adjustment => ResolveConfiguredAccountAsync(companyId, "inventory.accounting.adjustmentGainAccountId", GlAccountType.Income, "inventory adjustment gain", ct),
                MovementType.Transfer => throw new InvalidOperationException("Use the controlled stock-transfer workflow; transfer postings cannot be inferred from a single receipt."),
                _ => Task.FromResult(item.CogsAccountId)
            };
        }

        private Task<Guid> ResolveIssueDebitAccountAsync(Guid companyId, InventoryItem item, MovementType type, CancellationToken ct)
        {
            return type switch
            {
                MovementType.ProductionIssue => ResolveConfiguredAccountAsync(companyId, "inventory.accounting.wipAccountId", GlAccountType.Asset, "work-in-progress asset", ct),
                MovementType.Adjustment => ResolveConfiguredAccountAsync(companyId, "inventory.accounting.adjustmentLossAccountId", GlAccountType.Expense, "inventory adjustment loss", ct),
                MovementType.SupplierReturn => ResolveConfiguredAccountAsync(companyId, "inventory.accounting.grniAccountId", GlAccountType.Liability, "GRNI liability", ct),
                MovementType.Transfer => throw new InvalidOperationException("Use the controlled stock-transfer workflow; transfer postings cannot be inferred from a single issue."),
                _ => Task.FromResult(item.CogsAccountId)
            };
        }

        private async Task<Guid> ResolveConfiguredAccountAsync(Guid companyId, string key, GlAccountType expectedType,
            string description, CancellationToken ct)
        {
            var setting = await _db.CompanySettings.FirstOrDefaultAsync(s => s.CompanyId == companyId && s.Key == key, ct);
            if (setting == null || !Guid.TryParse(setting.Value, out var accountId))
                throw new InvalidOperationException($"Configure the {description} GL account in Inventory > Accounting Setup before posting this movement.");
            if (!await _db.GlAccounts.AnyAsync(a => a.Id == accountId && a.CompanyId == companyId &&
                a.IsActive && a.IsPostable && a.Type == expectedType, ct))
                throw new InvalidOperationException($"The configured {description} account is missing, inactive, or has the wrong account type.");
            return accountId;
        }

        /// <summary>
        /// Transfers stock between two warehouses without changing company-wide quantity or GL value.
        /// The paired movements and FIFO layer relocation are committed atomically. A transfer is a
        /// location change, not a receipt or issue; it must never create COGS, GRNI or adjustment journals.
        /// </summary>
        public Task<InventoryCount> CreateCountAsync(Guid companyId, Guid? warehouseId, DateTime countDate,
            Guid preparedBy, CancellationToken ct = default)
        {
            if (countDate == default || preparedBy == Guid.Empty || !warehouseId.HasValue)
                throw new InvalidOperationException("A valid count date, warehouse and preparer are required.");

            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync($"inventory:count-number:{companyId:N}:{countDate:yyyyMMdd}", token);
                if (warehouseId.HasValue && !await _db.Warehouses.AnyAsync(x =>
                    x.Id == warehouseId.Value && x.CompanyId == companyId && x.IsActive, token))
                    throw new InvalidOperationException("The count warehouse must be active and belong to this company.");

                var prefix = $"IC-{countDate:yyyyMMdd}-";
                var sequence = await _db.InventoryCounts.CountAsync(x =>
                    x.CompanyId == companyId && x.CountNumber.StartsWith(prefix), token) + 1;
                var count = new InventoryCount
                {
                    CompanyId = companyId,
                    CountNumber = $"{prefix}{sequence:D4}",
                    WarehouseId = warehouseId,
                    CountDate = countDate,
                    Status = "Draft",
                    PreparedBy = preparedBy
                };

                var items = await _db.InventoryItems.Where(x =>
                    x.CompanyId == companyId && x.IsActive).OrderBy(x => x.Sku).ToListAsync(token);
                var itemIds = items.Select(x => x.Id).ToList();
                var companyLedgerTotals = await _db.InventoryMovements.Where(x =>
                    x.CompanyId == companyId && itemIds.Contains(x.InventoryItemId) &&
                    x.MovementDate.Date <= countDate.Date)
                    .GroupBy(x => x.InventoryItemId)
                    .Select(g => new { ItemId = g.Key, Quantity = g.Sum(x => x.Quantity) })
                    .ToDictionaryAsync(x => x.ItemId, x => x.Quantity, token);
                var warehouseLedgerTotals = await _db.InventoryMovements.Where(x =>
                    x.CompanyId == companyId && itemIds.Contains(x.InventoryItemId) &&
                    x.MovementDate.Date <= countDate.Date &&
                    (!warehouseId.HasValue || x.WarehouseId == warehouseId.Value))
                    .GroupBy(x => x.InventoryItemId)
                    .Select(g => new { ItemId = g.Key, Quantity = g.Sum(x => x.Quantity) })
                    .ToDictionaryAsync(x => x.ItemId, x => x.Quantity, token);
                // A count is a point-in-time snapshot. Any later movement for one of the items,
                // including another warehouse, makes the item-master total incomparable to this date.
                var futureMovement = await _db.InventoryMovements.AnyAsync(x =>
                    x.CompanyId == companyId && itemIds.Contains(x.InventoryItemId) &&
                    x.MovementDate.Date > countDate.Date, token);
                if (futureMovement)
                    throw new InvalidOperationException("The count date precedes an already-posted inventory movement. Reconcile the movement chronology before opening this count.");

                var lots = await _db.InventoryLotBalances.Where(x =>
                    x.CompanyId == companyId && itemIds.Contains(x.InventoryItemId) &&
                    (!warehouseId.HasValue || x.WarehouseId == warehouseId) &&
                    (x.QuantityOnHand > 0m || x.SerialNumber != null)).ToListAsync(token);

                foreach (var item in items)
                {
                    var companyLedgerQuantity = companyLedgerTotals.GetValueOrDefault(item.Id);
                    if (companyLedgerQuantity < 0m)
                        throw new InvalidOperationException($"The company movement ledger is negative for item {item.Sku}; reconcile it before counting.");
                    if (Math.Abs(companyLedgerQuantity - item.QuantityOnHand) > 0.000001m)
                        throw new InvalidOperationException($"The item-master quantity does not reconcile to the company movement ledger for {item.Sku}; reconcile stock before opening a physical count.");
                    var expected = warehouseLedgerTotals.GetValueOrDefault(item.Id);
                    if (expected < 0m)
                        throw new InvalidOperationException($"The movement ledger is negative for item {item.Sku}; reconcile it before counting.");
                    var itemLots = lots.Where(x => x.InventoryItemId == item.Id).ToList();
                    var lotQuantity = itemLots.Sum(x => x.QuantityOnHand);
                    if ((item.RequiresLotTracking || item.RequiresSerialTracking || item.RequiresExpiryTracking) &&
                        expected > 0m && Math.Abs(lotQuantity - expected) > 0.000001m)
                        throw new InvalidOperationException("Tracked lot/serial quantity does not reconcile to the movement ledger; reconcile traceability before counting.");
                    if (lotQuantity > expected)
                        throw new InvalidOperationException($"Tracked lot quantity exceeds the movement ledger for item {item.Sku}; reconcile traceability before counting.");

                    foreach (var lot in itemLots)
                    {
                        countLineAdd(count, item.Id, lot.Id, lot.QuantityOnHand, lot.UnitCost);
                    }

                    var untrackedQuantity = expected - lotQuantity;
                    if (untrackedQuantity > 0m || itemLots.Count == 0)
                        countLineAdd(count, item.Id, null, untrackedQuantity, item.AverageCost);
                }

                _db.InventoryCounts.Add(count);
                await _db.SaveChangesAsync(token);
                return count;

                void countLineAdd(InventoryCount header, Guid itemId, Guid? lotId, decimal quantity, decimal unitCost)
                {
                    _db.InventoryCountLines.Add(new InventoryCountLine
                    {
                        CompanyId = companyId, InventoryCountId = header.Id,
                        InventoryItemId = itemId, InventoryLotBalanceId = lotId,
                        ExpectedQuantity = quantity, CountedQuantity = 0m,
                        UnitCost = unitCost, IsCounted = false
                    });
                }
            }, ct);
        }

        public Task<InventoryCountLine> AddCountLineAsync(Guid companyId, Guid countId,
            Guid inventoryItemId, Guid recordedBy, string? lotNumber = null,
            string? serialNumber = null, DateTime? expiryDate = null, CancellationToken ct = default)
        {
            if (companyId == Guid.Empty || countId == Guid.Empty || inventoryItemId == Guid.Empty ||
                recordedBy == Guid.Empty)
                throw new InvalidOperationException("A company, count, item and recording user are required.");
            var normalizedLot = lotNumber?.Trim();
            var normalizedSerial = serialNumber?.Trim();
            var normalizedExpiry = expiryDate?.Date;
            if (normalizedLot == string.Empty || normalizedSerial == string.Empty)
                throw new InvalidOperationException("Lot and serial identifiers cannot be blank.");

            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync("inventory:count:" +
                    companyId.ToString("N") + ":" + countId.ToString("N"), token);
                var count = await _db.InventoryCounts.FirstOrDefaultAsync(x =>
                    x.Id == countId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Inventory count not found.");
                if (count.Status != "Draft" || !count.WarehouseId.HasValue)
                    throw new InvalidOperationException("Only a draft warehouse count can accept additional traceability lines.");
                if (count.PreparedBy == recordedBy)
                    throw new InvalidOperationException("The count preparer cannot add or attest physical count lines.");

                var item = await _db.InventoryItems.FirstOrDefaultAsync(x =>
                    x.Id == inventoryItemId && x.CompanyId == companyId && x.IsActive, token)
                    ?? throw new InvalidOperationException("The inventory item is not active in this company.");
                if (!item.RequiresLotTracking && !item.RequiresSerialTracking && !item.RequiresExpiryTracking)
                    throw new InvalidOperationException("Additional count lines are reserved for lot-, serial- or expiry-tracked items.");
                if (!item.RequiresLotTracking && !item.RequiresExpiryTracking && normalizedLot != null)
                    throw new InvalidOperationException("A lot number cannot be added to an item that is not lot- or expiry-tracked.");
                if ((item.RequiresLotTracking || item.RequiresExpiryTracking) && string.IsNullOrWhiteSpace(normalizedLot))
                    throw new InvalidOperationException("A lot number is required for this tracked item.");
                if (item.RequiresSerialTracking && string.IsNullOrWhiteSpace(normalizedSerial))
                    throw new InvalidOperationException("A serial number is required for this tracked item.");
                if (!item.RequiresSerialTracking && normalizedSerial != null)
                    throw new InvalidOperationException("A serial number cannot be added to an item that is not serial-tracked.");
                if (item.RequiresExpiryTracking && !normalizedExpiry.HasValue)
                    throw new InvalidOperationException("An expiry date is required for this tracked item.");

                if (item.RequiresSerialTracking)
                {
                    var serialBalance = await _db.InventoryLotBalances.FirstOrDefaultAsync(x =>
                        x.CompanyId == companyId && x.InventoryItemId == inventoryItemId &&
                        x.SerialNumber == normalizedSerial, token);
                    if (serialBalance != null &&
                        (serialBalance.WarehouseId != count.WarehouseId ||
                         serialBalance.LotNumber != (normalizedLot ?? string.Empty) ||
                         (normalizedExpiry.HasValue && serialBalance.ExpiryDate?.Date != normalizedExpiry)))
                        throw new InvalidOperationException("The serial already exists with a different warehouse, lot or expiry identity; use a controlled transfer or correct the scanned identity.");
                }

                var matchingLots = await _db.InventoryLotBalances.Where(x =>
                    x.CompanyId == companyId && x.InventoryItemId == inventoryItemId &&
                    (normalizedLot == null || x.LotNumber == normalizedLot) &&
                    (normalizedSerial == null || x.SerialNumber == normalizedSerial)).ToListAsync(token);
                if (normalizedExpiry.HasValue && matchingLots.Any(x => x.ExpiryDate?.Date != normalizedExpiry))
                    throw new InvalidOperationException("The counted expiry date does not match the existing identity of this lot.");
                if (item.RequiresSerialTracking && matchingLots.Any(x => x.WarehouseId != count.WarehouseId))
                    throw new InvalidOperationException("This serial already exists in another warehouse; use a controlled warehouse transfer rather than counting it as new stock.");

                var existingLot = matchingLots.FirstOrDefault(x => x.WarehouseId == count.WarehouseId);
                var duplicateLine = await _db.InventoryCountLines.AnyAsync(x =>
                    x.CompanyId == companyId && x.InventoryCountId == countId &&
                    x.InventoryItemId == inventoryItemId &&
                    ((existingLot != null && x.InventoryLotBalanceId == existingLot.Id) ||
                     (x.CountedLotNumber == normalizedLot && x.CountedSerialNumber == normalizedSerial)), token);
                if (duplicateLine)
                    throw new InvalidOperationException("This lot or serial identity already has a line in the selected physical count.");

                var line = new InventoryCountLine
                {
                    CompanyId = companyId,
                    InventoryCountId = countId,
                    InventoryItemId = inventoryItemId,
                    InventoryLotBalanceId = existingLot?.Id,
                    ExpectedQuantity = existingLot?.QuantityOnHand ?? 0m,
                    CountedQuantity = 0m,
                    CountedLotNumber = normalizedLot,
                    CountedSerialNumber = normalizedSerial,
                    CountedExpiryDate = normalizedExpiry,
                    UnitCost = existingLot?.UnitCost ?? matchingLots.FirstOrDefault()?.UnitCost ?? item.AverageCost,
                    IsCounted = false
                };
                _db.InventoryCountLines.Add(line);
                await _db.SaveChangesAsync(token);
                return line;
            }, ct);
        }

        public Task<InventoryCountLine> RecordCountAsync(Guid companyId, Guid countId, Guid lineId,
            decimal countedQuantity, Guid recordedBy, CancellationToken ct = default,
            string? countedLotNumber = null, string? countedSerialNumber = null, DateTime? countedExpiryDate = null)
        {
            if (countedQuantity < 0m || recordedBy == Guid.Empty)
                throw new InvalidOperationException("A non-negative physical quantity and recorder are required.");
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync($"inventory:count:{companyId:N}:{countId:N}", token);
                var count = await _db.InventoryCounts.FirstOrDefaultAsync(x =>
                    x.Id == countId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Inventory count not found.");
                if (count.Status != "Draft")
                    throw new InvalidOperationException("Only draft inventory counts can be changed.");
                if (count.PreparedBy == recordedBy)
                    throw new InvalidOperationException("The count preparer cannot record or attest the physical count.");
                var line = await _db.InventoryCountLines.FirstOrDefaultAsync(x =>
                    x.Id == lineId && x.CompanyId == companyId && x.InventoryCountId == countId, token)
                    ?? throw new InvalidOperationException("Inventory count line not found in this count.");
                var item = await _db.InventoryItems.FirstOrDefaultAsync(x =>
                    x.Id == line.InventoryItemId && x.CompanyId == companyId && x.IsActive, token)
                    ?? throw new InvalidOperationException("Counted inventory item is no longer active in this company.");
                var existingLot = line.InventoryLotBalanceId.HasValue
                    ? await _db.InventoryLotBalances.FirstOrDefaultAsync(x =>
                        x.Id == line.InventoryLotBalanceId.GetValueOrDefault() && x.CompanyId == companyId &&
                        x.InventoryItemId == line.InventoryItemId, token)
                    : null;
                if (line.InventoryLotBalanceId.HasValue && existingLot == null)
                    throw new InvalidOperationException("The count line's traceability balance no longer exists.");
                var resolvedLotNumber = countedLotNumber?.Trim() ?? line.CountedLotNumber;
                var resolvedSerialNumber = countedSerialNumber?.Trim() ?? line.CountedSerialNumber;
                var resolvedExpiryDate = countedExpiryDate?.Date ?? line.CountedExpiryDate?.Date;
                if (existingLot != null)
                {
                    if (resolvedLotNumber != null && resolvedLotNumber != existingLot.LotNumber)
                        throw new InvalidOperationException("The counted lot number cannot change the lot identity on an existing count line.");
                    if (resolvedSerialNumber != null && resolvedSerialNumber != existingLot.SerialNumber)
                        throw new InvalidOperationException("The counted serial number cannot change the serial identity on an existing count line.");
                    if (resolvedExpiryDate.HasValue && resolvedExpiryDate != existingLot.ExpiryDate?.Date)
                        throw new InvalidOperationException("The counted expiry date cannot change the expiry identity on an existing count line.");
                    resolvedLotNumber ??= existingLot.LotNumber;
                    resolvedSerialNumber ??= existingLot.SerialNumber;
                    resolvedExpiryDate ??= existingLot.ExpiryDate?.Date;
                }
                if (item.RequiresSerialTracking && countedQuantity != 0m && countedQuantity != 1m)
                    throw new InvalidOperationException("Serial-tracked physical counts must be recorded one serial unit per count line.");
                if (countedQuantity > 0m && (item.RequiresLotTracking || item.RequiresExpiryTracking) && string.IsNullOrWhiteSpace(resolvedLotNumber))
                    throw new InvalidOperationException("A positive lot-tracked physical count requires an identified lot number.");
                if (countedQuantity > 0m && item.RequiresSerialTracking && string.IsNullOrWhiteSpace(resolvedSerialNumber))
                    throw new InvalidOperationException("A positive serial-tracked physical count requires an identified serial number.");
                if (countedQuantity > 0m && item.RequiresExpiryTracking && !resolvedExpiryDate.HasValue)
                    throw new InvalidOperationException("A positive expiry-tracked physical count requires an expiry date.");
                if (!item.RequiresSerialTracking && !string.IsNullOrWhiteSpace(resolvedSerialNumber))
                    throw new InvalidOperationException("A serial number cannot be recorded for an item that is not serial-tracked.");
                if (!item.RequiresLotTracking && !item.RequiresExpiryTracking &&
                    !string.IsNullOrWhiteSpace(resolvedLotNumber))
                    throw new InvalidOperationException("A lot number cannot be recorded for an item that is not lot- or expiry-tracked.");
                if (item.RequiresSerialTracking && countedQuantity > 0m && existingLot == null &&
                    await _db.InventoryLotBalances.AnyAsync(x => x.CompanyId == companyId &&
                        x.InventoryItemId == item.Id && x.SerialNumber == resolvedSerialNumber, token))
                    throw new InvalidOperationException("The counted serial number already exists in this company's inventory traceability ledger.");
                if (existingLot == null && countedQuantity > 0m &&
                    (item.RequiresLotTracking || item.RequiresExpiryTracking) &&
                    !string.IsNullOrWhiteSpace(resolvedLotNumber))
                {
                    var matchingLotBalances = await _db.InventoryLotBalances.Where(x =>
                        x.CompanyId == companyId && x.InventoryItemId == item.Id &&
                        x.LotNumber == resolvedLotNumber &&
                        (resolvedSerialNumber == null || x.SerialNumber == resolvedSerialNumber)).ToListAsync(token);
                    if (matchingLotBalances.Any(x => x.WarehouseId == count.WarehouseId))
                        throw new InvalidOperationException("The counted lot already exists in this warehouse; use its existing count line.");
                    if (resolvedExpiryDate.HasValue &&
                        matchingLotBalances.Any(x => x.ExpiryDate?.Date != resolvedExpiryDate))
                        throw new InvalidOperationException("The counted expiry date conflicts with the existing identity of this lot.");
                }

                // A zero-balance placeholder and an explicitly added line must not
                // both claim the same newly discovered lot or serial.
                if (countedQuantity > 0m && (item.RequiresLotTracking || item.RequiresSerialTracking || item.RequiresExpiryTracking) &&
                    await _db.InventoryCountLines.AnyAsync(x => x.CompanyId == companyId &&
                        x.InventoryCountId == countId && x.InventoryItemId == item.Id && x.Id != line.Id &&
                        x.IsCounted && x.CountedQuantity > 0m &&
                        x.CountedLotNumber == resolvedLotNumber && x.CountedSerialNumber == resolvedSerialNumber, token))
                    throw new InvalidOperationException("This physical count already records the same lot or serial identity on another line.");

                line.CountedQuantity = countedQuantity;
                line.CountedBy = recordedBy;
                line.CountedAt = DateTime.UtcNow;
                line.CountedLotNumber = resolvedLotNumber;
                line.CountedSerialNumber = resolvedSerialNumber;
                line.CountedExpiryDate = resolvedExpiryDate;
                line.IsCounted = true;
                await _db.SaveChangesAsync(token);
                return line;
            }, ct);
        }

        public Task<InventoryCount> PostCountAsync(Guid companyId, Guid countId, Guid postedBy,
            CancellationToken ct = default)
        {
            if (postedBy == Guid.Empty)
                throw new InvalidOperationException("A posting user is required.");
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync($"inventory:count:{companyId:N}:{countId:N}", token);
                var count = await _db.InventoryCounts.FirstOrDefaultAsync(x =>
                    x.Id == countId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Inventory count not found.");
                if (count.Status != "Draft")
                    throw new InvalidOperationException("Only a draft inventory count can be posted.");
                if (count.PreparedBy == postedBy)
                    throw new InvalidOperationException("The count preparer cannot post their own inventory count.");
                var lines = await _db.InventoryCountLines.Where(x =>
                    x.CompanyId == companyId && x.InventoryCountId == countId)
                    .OrderBy(x => x.InventoryItemId).ThenBy(x => x.Id).ToListAsync(token);
                if (lines.Count == 0 || lines.Any(x => !x.IsCounted))
                    throw new InvalidOperationException("Every inventory count line must have an independently recorded physical quantity before posting.");

                if (lines.Any(x => x.CountedBy == postedBy))
                    throw new InvalidOperationException("A physical count recorder cannot post their own count.");
                var duplicateIdentities = lines.Where(x => x.CountedQuantity > 0m &&
                    (x.CountedLotNumber != null || x.CountedSerialNumber != null))
                    .GroupBy(x => new { x.InventoryItemId, x.CountedLotNumber, x.CountedSerialNumber })
                    .Any(g => g.Count() > 1);
                if (duplicateIdentities)
                    throw new InvalidOperationException("A lot or serial identity is counted more than once.");

                // Freeze each item before comparing the physical-count snapshot with current stock.
                // A receipt or issue after the snapshot requires a fresh count, not a stale adjustment.
                foreach (var itemGroup in lines.GroupBy(x => x.InventoryItemId).OrderBy(x => x.Key))
                {
                    await _db.AcquireTransactionLockAsync($"inventory:item:{companyId:N}:{itemGroup.Key:N}", token);
                    var currentQuantity = await _db.InventoryMovements.Where(x =>
                        x.CompanyId == companyId && x.InventoryItemId == itemGroup.Key &&
                        x.WarehouseId == count.WarehouseId).SumAsync(x => (decimal?)x.Quantity, token) ?? 0m;
                    if (Math.Abs(currentQuantity - itemGroup.Sum(x => x.ExpectedQuantity)) > 0.000001m)
                        throw new InvalidOperationException("Inventory changed after the count snapshot; open a fresh count before posting.");
                    foreach (var line in itemGroup.Where(x => x.InventoryLotBalanceId.HasValue))
                    {
                        var currentLot = await _db.InventoryLotBalances.AsNoTracking().FirstOrDefaultAsync(x =>
                            x.Id == line.InventoryLotBalanceId.GetValueOrDefault() && x.CompanyId == companyId &&
                            x.InventoryItemId == itemGroup.Key && x.WarehouseId == count.WarehouseId, token);
                        if (currentLot == null || Math.Abs(currentLot.QuantityOnHand - line.ExpectedQuantity) > 0.000001m)
                            throw new InvalidOperationException("A counted lot or serial balance changed after the snapshot; open a fresh count.");
                    }
                }

                foreach (var line in lines)
                {
                    var variance = line.CountedQuantity - line.ExpectedQuantity;
                    if (variance == 0m) continue;
                    var item = await _db.InventoryItems.FirstOrDefaultAsync(x =>
                        x.Id == line.InventoryItemId && x.CompanyId == companyId && x.IsActive, token)
                        ?? throw new InvalidOperationException("A counted inventory item is no longer active in this company.");
                    var reference = $"INV-COUNT-{count.Id:N}-{line.Id:N}";
                    InventoryMovement movement;
                    var selectedLot = line.InventoryLotBalanceId.HasValue
                        ? await _db.InventoryLotBalances.FirstOrDefaultAsync(x =>
                            x.Id == line.InventoryLotBalanceId.GetValueOrDefault() && x.CompanyId == companyId &&
                            x.InventoryItemId == line.InventoryItemId, token)
                            ?? throw new InvalidOperationException("The counted lot no longer exists in this company.")
                        : null;
                    if (variance > 0m)
                    {
                        var lotNumber = selectedLot?.LotNumber ?? line.CountedLotNumber;
                        var serialNumber = selectedLot?.SerialNumber ?? line.CountedSerialNumber;
                        var expiryDate = selectedLot?.ExpiryDate ?? line.CountedExpiryDate;
                        if ((item.RequiresLotTracking || item.RequiresExpiryTracking) && string.IsNullOrWhiteSpace(lotNumber))
                            throw new InvalidOperationException("A positive lot- or expiry-tracked count variance requires an identified lot.");
                        if (item.RequiresSerialTracking && (string.IsNullOrWhiteSpace(serialNumber) || variance != 1m))
                            throw new InvalidOperationException("A positive serial-tracked count variance requires one uniquely identified serial unit.");
                        if (item.RequiresExpiryTracking && !expiryDate.HasValue)
                            throw new InvalidOperationException("A positive expiry-tracked count variance requires a known expiry date.");
                        movement = await ReceiveAsync(companyId, item.Id, count.WarehouseId,
                            variance, line.UnitCost, count.CountDate, MovementType.Adjustment,
                            reference, ct: token, lotNumber: lotNumber,
                            serialNumber: serialNumber, expiryDate: expiryDate, traceBalanceId: selectedLot?.Id);
                    }
                    else
                    {
                        if ((item.RequiresLotTracking || item.RequiresSerialTracking) && selectedLot == null)
                            throw new InvalidOperationException("A negative traceable-stock count variance must identify the exact lot or serial balance being reduced.");
                        var issueReference = selectedLot?.ExpiryDate.HasValue == true &&
                            selectedLot.ExpiryDate.Value.Date < count.CountDate.Date
                            ? $"EXPIRY-WRITEOFF:COUNT:{count.Id:N}:{line.Id:N}"
                            : reference;
                        if (issueReference.StartsWith("EXPIRY-WRITEOFF:", StringComparison.OrdinalIgnoreCase) &&
                            selectedLot != null && !selectedLot.IsQuarantined)
                        {
                            await SetLotQuarantineAsync(companyId, selectedLot.Id, true,
                                "Expired stock identified during physical count", postedBy,
                                $"Count {count.Id:N}; expiry {selectedLot.ExpiryDate:yyyy-MM-dd}; source movement {selectedLot.SourceMovementId.ToString("N")}.",
                                token);
                        }
                        movement = await IssueAsync(companyId, item.Id, count.WarehouseId,
                            -variance, count.CountDate, MovementType.Adjustment,
                            issueReference, ct: token, lotNumber: selectedLot?.LotNumber,
                            serialNumber: selectedLot?.SerialNumber, traceBalanceId: selectedLot?.Id,
                            sourceMovementId: selectedLot?.SourceMovementId);
                        if (selectedLot != null)
                            selectedLot.QuantityOnHand = line.CountedQuantity;
                    }
                    line.AdjustmentMovementId = movement.Id;
                }

                count.Status = "Posted";
                count.PostedBy = postedBy;
                count.PostedAt = DateTime.UtcNow;
                await _db.SaveChangesAsync(token);
                return count;
            }, ct);
        }

        public Task<(InventoryMovement Outbound, InventoryMovement Inbound, decimal UnitCost)> TransferAsync(
            Guid companyId, Guid itemId, Guid sourceWarehouseId, Guid destinationWarehouseId,
            decimal quantity, DateTime transferDate, CancellationToken ct = default)
        {
            if (sourceWarehouseId == Guid.Empty || destinationWarehouseId == Guid.Empty ||
                sourceWarehouseId == destinationWarehouseId)
                throw new InvalidOperationException("Select two different warehouses in the same company.");
            if (quantity <= 0m || transferDate == default)
                throw new InvalidOperationException("A valid transfer date and positive quantity are required.");

            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync($"inventory:item:{companyId:N}:{itemId:N}", token);
                if (_db.CurrentCompanyId != companyId)
                    throw new InvalidOperationException("The active company context does not match the inventory company.");

                var item = await _db.InventoryItems.FirstOrDefaultAsync(
                    x => x.Id == itemId && x.CompanyId == companyId && x.IsActive, token)
                    ?? throw new InvalidOperationException("Active inventory item not found in this company.");
                var warehouseIds = await _db.Warehouses.Where(x => x.CompanyId == companyId && x.IsActive &&
                    (x.Id == sourceWarehouseId || x.Id == destinationWarehouseId)).Select(x => x.Id).ToListAsync(token);
                if (warehouseIds.Count != 2)
                    throw new InvalidOperationException("Both transfer warehouses must be active and belong to this company.");

                if (item.QuantityOnHand < quantity)
                    throw new InvalidOperationException($"Insufficient company-wide stock: available {item.QuantityOnHand}, requested {quantity}.");
                var sourceMovements = _db.InventoryMovements.Where(x =>
                    x.CompanyId == companyId && x.InventoryItemId == itemId &&
                    x.WarehouseId == sourceWarehouseId);
                var sourceQuantity = await sourceMovements.Select(x => (decimal?)x.Quantity).SumAsync(token) ?? 0m;
                if (sourceQuantity < quantity)
                    throw new InvalidOperationException($"Insufficient stock in the source warehouse: available {sourceQuantity}, requested {quantity}.");
                var latestMovementDate = await _db.InventoryMovements.Where(x =>
                    x.CompanyId == companyId && x.InventoryItemId == itemId)
                    .Select(x => (DateTime?)x.MovementDate).MaxAsync(token);
                if (latestMovementDate.HasValue && transferDate.Date < latestMovementDate.Value.Date)
                    throw new InvalidOperationException("A warehouse transfer cannot be backdated before the latest item movement; this protects FIFO and moving-average valuation chronology.");

                var transferReference = $"WH-TRANSFER-{Guid.NewGuid():N}";
                var outbound = new InventoryMovement
                {
                    CompanyId = companyId, InventoryItemId = itemId, WarehouseId = sourceWarehouseId,
                    MovementDate = transferDate, MovementType = MovementType.Transfer,
                    Quantity = -quantity, UnitCost = item.AverageCost, Reference = transferReference + "-OUT"
                };
                var inbound = new InventoryMovement
                {
                    CompanyId = companyId, InventoryItemId = itemId, WarehouseId = destinationWarehouseId,
                    MovementDate = transferDate, MovementType = MovementType.Transfer,
                    Quantity = quantity, UnitCost = item.AverageCost, Reference = transferReference + "-IN"
                };
                decimal transferredValue = 0m;
                List<Guid>? eligibleSourceMovementIds = null;

                var hasSourceTraceBalances = await _db.InventoryLotBalances.AnyAsync(x =>
                    x.CompanyId == companyId && x.InventoryItemId == itemId &&
                    x.WarehouseId == sourceWarehouseId && x.QuantityOnHand > 0m, token);
                if (item.RequiresLotTracking || item.RequiresSerialTracking ||
                    item.RequiresExpiryTracking || hasSourceTraceBalances)
                {
                    var traceBalances = await _db.InventoryLotBalances.Where(x =>
                        x.CompanyId == companyId && x.InventoryItemId == itemId &&
                        x.WarehouseId == sourceWarehouseId && x.QuantityOnHand > 0m)
                        .ToListAsync(token);
                    if (item.ValuationMethod == ValuationMethod.FIFO)
                    {
                        var sourceMovementIds = traceBalances.Select(x => x.SourceMovementId).Distinct().ToList();
                        var sourceMovementDates = await _db.InventoryMovements.Where(x =>
                            x.CompanyId == companyId && sourceMovementIds.Contains(x.Id))
                            .ToDictionaryAsync(x => x.Id, x => x.MovementDate, token);
                        if (sourceMovementDates.Count != sourceMovementIds.Count)
                            throw new InvalidOperationException("A tracked FIFO balance has no source movement; reconcile its valuation provenance before transferring.");
                        traceBalances = traceBalances.OrderBy(x => sourceMovementDates[x.SourceMovementId])
                            .ThenBy(x => x.CreatedAt).ThenBy(x => x.Id).ToList();
                    }
                    else
                    {
                        traceBalances = traceBalances.OrderBy(x => x.ExpiryDate)
                            .ThenBy(x => x.CreatedAt).ThenBy(x => x.Id).ToList();
                    }
                    var traceQuantity = traceBalances.Sum(x => x.QuantityOnHand);
                    if (Math.Abs(traceQuantity - sourceQuantity) > 0.000001m)
                        throw new InvalidOperationException("Tracked source-warehouse balances do not reconcile to the movement ledger; reconcile lot/serial identity before transferring.");
                    if (item.RequiresSerialTracking &&
                        (quantity != decimal.Truncate(quantity) || traceBalances.Any(x =>
                            x.QuantityOnHand != 1m || string.IsNullOrWhiteSpace(x.SerialNumber))))
                        throw new InvalidOperationException("Serial-tracked transfers require whole units with one unique serial identity per unit.");
                    if (item.RequiresLotTracking && traceBalances.Any(x => string.IsNullOrWhiteSpace(x.LotNumber)))
                        throw new InvalidOperationException("A tracked source balance is missing its lot identity; reconcile it before transferring.");
                    if (item.RequiresExpiryTracking && traceBalances.Any(x => !x.ExpiryDate.HasValue))
                        throw new InvalidOperationException("An expiry-tracked source balance is missing its expiry date; reconcile it before transferring.");

                    var eligibleTraceBalances = traceBalances.Where(x => !x.IsQuarantined).ToList();
                    if (eligibleTraceBalances.Sum(x => x.QuantityOnHand) < quantity)
                        throw new InvalidOperationException("Warehouse transfer exceeds non-quarantined stock; quarantined lots and serials cannot be transferred.");
                    eligibleSourceMovementIds = eligibleTraceBalances.Select(x => x.SourceMovementId).Distinct().ToList();
                    var remainingTraceQuantity = quantity;
                    foreach (var sourceBalance in eligibleTraceBalances)
                    {
                        if (remainingTraceQuantity <= 0m) break;
                        var movedQuantity = Math.Min(sourceBalance.QuantityOnHand, remainingTraceQuantity);
                        if (item.RequiresSerialTracking && movedQuantity != 1m)
                            throw new InvalidOperationException("A serial-tracked transfer cannot split a serial identity.");

                        if (item.RequiresSerialTracking)
                        {
                            // Serial identity is unique company-wide, so move the existing identity
                            // row rather than creating a duplicate serial record at the destination.
                            sourceBalance.WarehouseId = destinationWarehouseId;
                            sourceBalance.SourceMovementId = inbound.Id;
                        }
                        else
                        {
                            // FIFO trace balances must retain one source-movement identity per
                            // cost-layer provenance. Merging receipts into one lot row would leave
                            // later transfers unable to select every FIFO layer created by prior transfers.
                            var previousDestinationQuantity = item.ValuationMethod == ValuationMethod.FIFO
                                ? null
                                : await _db.InventoryLotBalances
                                    .FirstOrDefaultAsync(x => x.CompanyId == companyId &&
                                        x.InventoryItemId == itemId && x.WarehouseId == destinationWarehouseId &&
                                        x.LotNumber == sourceBalance.LotNumber &&
                                        x.SerialNumber == sourceBalance.SerialNumber &&
                                        x.ExpiryDate == sourceBalance.ExpiryDate, token);
                            sourceBalance.QuantityOnHand -= movedQuantity;
                            if (previousDestinationQuantity == null)
                            {
                                _db.InventoryLotBalances.Add(new InventoryLotBalance
                                {
                                    CompanyId = companyId, InventoryItemId = itemId,
                                    WarehouseId = destinationWarehouseId, LotNumber = sourceBalance.LotNumber,
                                    SerialNumber = sourceBalance.SerialNumber, ExpiryDate = sourceBalance.ExpiryDate,
                                    QuantityOnHand = movedQuantity, UnitCost = sourceBalance.UnitCost,
                                    SourceMovementId = inbound.Id
                                });
                            }
                            else
                            {
                                var combinedQuantity = previousDestinationQuantity.QuantityOnHand + movedQuantity;
                                previousDestinationQuantity.UnitCost = combinedQuantity > 0m
                                    ? JournalValidator.Round((previousDestinationQuantity.QuantityOnHand * previousDestinationQuantity.UnitCost +
                                        movedQuantity * sourceBalance.UnitCost) / combinedQuantity)
                                    : sourceBalance.UnitCost;
                                previousDestinationQuantity.QuantityOnHand = combinedQuantity;
                            }
                        }
                        remainingTraceQuantity -= movedQuantity;
                    }
                    if (remainingTraceQuantity > 0m)
                        throw new InvalidOperationException("The source warehouse traceability balances cannot support the requested transfer quantity.");
                }

                if (item.ValuationMethod == ValuationMethod.FIFO)
                {
                    var layerQuery = _db.InventoryCostLayers.Where(x => x.CompanyId == companyId &&
                        x.InventoryItemId == itemId && x.WarehouseId == sourceWarehouseId && x.RemainingQuantity > 0m);
                    if (eligibleSourceMovementIds != null)
                        layerQuery = layerQuery.Where(x => eligibleSourceMovementIds.Contains(x.SourceMovementId));
                    var layers = await layerQuery.OrderBy(x => x.ReceiptDate)
                        .ThenBy(x => x.CreatedAt).ThenBy(x => x.Id).ToListAsync(token);
                    var remaining = quantity;
                    foreach (var layer in layers)
                    {
                        if (remaining <= 0m) break;
                        var moved = Math.Min(layer.RemainingQuantity, remaining);
                        layer.RemainingQuantity -= moved;
                        transferredValue += moved * layer.UnitCost;
                        _db.InventoryCostLayers.Add(new InventoryCostLayer
                        {
                            CompanyId = companyId, InventoryItemId = itemId, WarehouseId = destinationWarehouseId,
                            ReceiptDate = layer.ReceiptDate, OriginalQuantity = moved, RemainingQuantity = moved,
                            UnitCost = layer.UnitCost, SourceMovementId = inbound.Id
                        });
                        remaining -= moved;
                    }
                    if (remaining > 0m)
                        throw new InvalidOperationException("The source warehouse FIFO layers do not support the recorded warehouse balance; reconcile inventory before transferring.");
                }
                else
                {
                    transferredValue = JournalValidator.Round(quantity * item.AverageCost);
                }

                var unitCost = JournalValidator.Round(transferredValue / quantity);
                outbound.UnitCost = unitCost;
                inbound.UnitCost = unitCost;
                _db.InventoryMovements.AddRange(outbound, inbound);
                await _db.SaveChangesAsync(token);
                return (outbound, inbound, unitCost);
            }, ct);
        }
        /// <summary>
        /// Assigns existing company-level opening quantity to a warehouse without changing
        /// company quantity or posting a second GL value. Source evidence and actor are retained
        /// on the immutable movement legs; FIFO layers and traceability identities move with stock.
        /// </summary>
        public Task<InventoryMovement> AllocateOpeningStockAsync(Guid companyId, Guid itemId,
            Guid warehouseId, decimal quantity, DateTime openingDate, string evidenceReference,
            Guid allocatedBy, decimal? fifoUnitCost = null, CancellationToken ct = default)
        {
            if (companyId == Guid.Empty || itemId == Guid.Empty || warehouseId == Guid.Empty ||
                allocatedBy == Guid.Empty || quantity <= 0m || openingDate == default ||
                string.IsNullOrWhiteSpace(evidenceReference) || evidenceReference.Trim().Length > 100 ||
                (fifoUnitCost.HasValue && fifoUnitCost.Value < 0m))
                throw new InvalidOperationException("Opening-stock allocation requires an item, warehouse, actor, positive quantity, valid date and source evidence reference.");

            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync($"inventory:item:{companyId:N}:{itemId:N}", token);
                if (_db.CurrentCompanyId != companyId)
                    throw new InvalidOperationException("The active company context does not match the inventory allocation company.");

                var item = await _db.InventoryItems.FirstOrDefaultAsync(x =>
                    x.Id == itemId && x.CompanyId == companyId && x.IsActive, token)
                    ?? throw new InvalidOperationException("Active inventory item not found in this company.");
                if (!await _db.Warehouses.AnyAsync(x =>
                    x.Id == warehouseId && x.CompanyId == companyId && x.IsActive, token))
                    throw new InvalidOperationException("The selected warehouse is not active in this company.");
                if (openingDate.Date > DateTime.UtcNow.Date)
                    throw new InvalidOperationException("An opening-stock allocation date cannot be in the future.");

                var reference = evidenceReference.Trim();
                var sourceReference = "OPENING-ALLOC-SOURCE:" + reference;
                var destinationReference = "OPENING-ALLOC:" + reference;
                var openingReference = "OPENING-SOURCE:" + reference;
                if (await _db.InventoryMovements.AnyAsync(x => x.CompanyId == companyId &&
                    x.InventoryItemId == itemId &&
                    (x.Reference == sourceReference || x.Reference == destinationReference ||
                     x.Reference == openingReference), token))
                    throw new InvalidOperationException("This opening-stock evidence reference has already been allocated for the item.");

                var warehouseBalances = await _db.InventoryMovements
                    .Where(x => x.CompanyId == companyId && x.InventoryItemId == itemId && x.WarehouseId != null)
                    .GroupBy(x => x.WarehouseId)
                    .Select(x => x.Sum(m => m.Quantity)).ToListAsync(token);
                if (warehouseBalances.Any(x => x < -0.000001m))
                    throw new InvalidOperationException("A warehouse already has a negative movement balance; reconcile location stock before allocating opening quantity.");
                var assignedQuantity = warehouseBalances.Sum();
                var unallocatedQuantity = item.QuantityOnHand - assignedQuantity;
                if (unallocatedQuantity < -0.000001m)
                    throw new InvalidOperationException("Assigned warehouse movements exceed company on-hand quantity; reconcile before allocating stock.");
                if (unallocatedQuantity + 0.000001m < quantity)
                    throw new InvalidOperationException($"Opening-stock allocation exceeds unassigned company stock: available {Math.Max(0m, unallocatedQuantity)}, requested {quantity}.");

                var unassignedMovementQuantity = await _db.InventoryMovements
                    .Where(x => x.CompanyId == companyId && x.InventoryItemId == itemId && x.WarehouseId == null)
                    .SumAsync(x => (decimal?)x.Quantity, token) ?? 0m;
                if (unassignedMovementQuantity < -0.000001m ||
                    unassignedMovementQuantity > unallocatedQuantity + 0.000001m)
                    throw new InvalidOperationException("The unassigned movement ledger does not reconcile to remaining company stock.");
                var earliestUnassignedReceipt = await _db.InventoryMovements
                    .Where(x => x.CompanyId == companyId && x.InventoryItemId == itemId &&
                        x.WarehouseId == null && x.Quantity > 0m)
                    .Select(x => (DateTime?)x.MovementDate).MinAsync(token);
                if (earliestUnassignedReceipt.HasValue &&
                    openingDate.Date < earliestUnassignedReceipt.Value.Date)
                    throw new InvalidOperationException("An opening-stock allocation cannot predate the earliest unassigned stock source movement.");

                var traceRequired = item.RequiresLotTracking || item.RequiresSerialTracking || item.RequiresExpiryTracking;
                List<InventoryLotBalance> traceBalances = new();
                if (traceRequired)
                {
                    if (item.RequiresSerialTracking && quantity != decimal.Truncate(quantity))
                        throw new InvalidOperationException("Serial-tracked opening-stock allocations require whole units.");
                    traceBalances = await _db.InventoryLotBalances.Where(x =>
                        x.CompanyId == companyId && x.InventoryItemId == itemId &&
                        x.WarehouseId == null && x.QuantityOnHand > 0m)
                        .OrderBy(x => x.ExpiryDate).ThenBy(x => x.CreatedAt).ThenBy(x => x.Id)
                        .ToListAsync(token);
                    if (Math.Abs(traceBalances.Sum(x => x.QuantityOnHand) - unassignedMovementQuantity) > 0.000001m ||
                        traceBalances.Sum(x => x.QuantityOnHand) + 0.000001m < quantity)
                        throw new InvalidOperationException("Tracked opening stock must have complete unassigned lot/serial/expiry evidence before warehouse allocation.");
                    if (item.RequiresSerialTracking && traceBalances.Any(x =>
                        x.QuantityOnHand != 1m || string.IsNullOrWhiteSpace(x.SerialNumber)))
                        throw new InvalidOperationException("Every serial-tracked opening unit must have one unique serial identity.");
                    if (item.RequiresLotTracking && traceBalances.Any(x => string.IsNullOrWhiteSpace(x.LotNumber)))
                        throw new InvalidOperationException("Lot-tracked opening stock is missing a lot identity.");
                    if (item.RequiresExpiryTracking && traceBalances.Any(x => !x.ExpiryDate.HasValue))
                        throw new InvalidOperationException("Expiry-tracked opening stock is missing an expiry date.");
                }

                var openingQuantity = traceRequired ? 0m : Math.Max(0m, quantity - unassignedMovementQuantity);
                var openingMovement = openingQuantity > 0m ? new InventoryMovement
                {
                    CompanyId = companyId, InventoryItemId = itemId, WarehouseId = null,
                    MovementDate = openingDate, MovementType = MovementType.OpeningBalance,
                    Quantity = openingQuantity, Reference = openingReference, CreatedBy = allocatedBy
                } : null;
                var sourceMovement = new InventoryMovement
                {
                    CompanyId = companyId, InventoryItemId = itemId, WarehouseId = null,
                    MovementDate = openingDate, MovementType = MovementType.Transfer,
                    Quantity = -quantity, Reference = sourceReference, CreatedBy = allocatedBy
                };
                var destinationMovement = new InventoryMovement
                {
                    CompanyId = companyId, InventoryItemId = itemId, WarehouseId = warehouseId,
                    MovementDate = openingDate, MovementType = MovementType.Transfer,
                    Quantity = quantity, Reference = destinationReference, CreatedBy = allocatedBy
                };
                if (openingMovement != null) _db.InventoryMovements.Add(openingMovement);
                _db.InventoryMovements.AddRange(sourceMovement, destinationMovement);

                decimal unitCost;
                if (item.ValuationMethod == ValuationMethod.FIFO)
                {
                    var layers = await _db.InventoryCostLayers.Where(x =>
                        x.CompanyId == companyId && x.InventoryItemId == itemId &&
                        x.WarehouseId == null && x.RemainingQuantity > 0m)
                        .OrderBy(x => x.ReceiptDate).ThenBy(x => x.CreatedAt).ThenBy(x => x.Id)
                        .ToListAsync(token);
                    if (layers.Sum(x => x.RemainingQuantity) > unassignedMovementQuantity + 0.000001m)
                        throw new InvalidOperationException("Unassigned FIFO layers exceed the unassigned movement balance.");
                    var remaining = quantity;
                    decimal movedValue = 0m;
                    foreach (var layer in layers)
                    {
                        if (remaining <= 0m) break;
                        var moved = Math.Min(layer.RemainingQuantity, remaining);
                        layer.RemainingQuantity -= moved;
                        movedValue += moved * layer.UnitCost;
                        _db.InventoryCostLayers.Add(new InventoryCostLayer
                        {
                            CompanyId = companyId, InventoryItemId = itemId, WarehouseId = warehouseId,
                            ReceiptDate = layer.ReceiptDate, OriginalQuantity = moved, RemainingQuantity = moved,
                            UnitCost = layer.UnitCost, SourceMovementId = destinationMovement.Id,
                            CreatedBy = allocatedBy
                        });
                        remaining -= moved;
                    }
                    if (remaining > 0m)
                    {
                        if (!fifoUnitCost.HasValue)
                            throw new InvalidOperationException("The unlayered FIFO opening quantity requires a source-evidenced unit cost.");
                        movedValue += remaining * fifoUnitCost.Value;
                        _db.InventoryCostLayers.Add(new InventoryCostLayer
                        {
                            CompanyId = companyId, InventoryItemId = itemId, WarehouseId = warehouseId,
                            ReceiptDate = openingDate, OriginalQuantity = remaining, RemainingQuantity = remaining,
                            UnitCost = fifoUnitCost.Value, SourceMovementId = destinationMovement.Id,
                            CreatedBy = allocatedBy
                        });
                    }
                    unitCost = JournalValidator.Round(movedValue / quantity);
                }
                else
                {
                    if (item.AverageCost <= 0m)
                        throw new InvalidOperationException("AVCO opening-stock allocation requires a positive existing company moving-average cost.");
                    unitCost = item.AverageCost;
                }

                if (traceRequired)
                {
                    var remainingTrace = quantity;
                    foreach (var sourceBalance in traceBalances)
                    {
                        if (remainingTrace <= 0m) break;
                        var moved = Math.Min(sourceBalance.QuantityOnHand, remainingTrace);
                        if (item.RequiresSerialTracking && moved != 1m)
                            throw new InvalidOperationException("Serial-tracked opening allocations must move complete serial identities.");
                        if (!string.IsNullOrWhiteSpace(sourceBalance.SerialNumber) &&
                            moved != sourceBalance.QuantityOnHand)
                            throw new InvalidOperationException("A serial-identified opening balance must be allocated as a complete identity.");
                        if (!string.IsNullOrWhiteSpace(sourceBalance.SerialNumber))
                        {
                            var duplicateSerial = await _db.InventoryLotBalances.AnyAsync(x =>
                                x.CompanyId == companyId && x.InventoryItemId == itemId &&
                                x.SerialNumber == sourceBalance.SerialNumber && x.Id != sourceBalance.Id &&
                                x.QuantityOnHand > 0m, token);
                            if (duplicateSerial)
                                throw new InvalidOperationException("A serial identity already exists in another balance; reconcile the serial register before allocating it.");
                            sourceBalance.WarehouseId = warehouseId;
                            sourceBalance.SourceMovementId = destinationMovement.Id;
                            sourceBalance.UpdatedBy = allocatedBy;
                            sourceBalance.UpdatedAt = DateTime.UtcNow;
                        }
                        else
                        {
                            sourceBalance.QuantityOnHand -= moved;
                            var destinationBalance = await _db.InventoryLotBalances.FirstOrDefaultAsync(x =>
                                x.CompanyId == companyId && x.InventoryItemId == itemId &&
                                x.WarehouseId == warehouseId && x.LotNumber == sourceBalance.LotNumber &&
                                x.SerialNumber == sourceBalance.SerialNumber && x.ExpiryDate == sourceBalance.ExpiryDate &&
                                x.IsQuarantined == sourceBalance.IsQuarantined &&
                                x.QuarantineReason == sourceBalance.QuarantineReason &&
                                x.QuarantinedAt == sourceBalance.QuarantinedAt &&
                                x.QuarantinedBy == sourceBalance.QuarantinedBy, token);
                            if (destinationBalance == null)
                            {
                                var allocatedBalance = new InventoryLotBalance
                                {
                                    CompanyId = companyId, InventoryItemId = itemId, WarehouseId = warehouseId,
                                    LotNumber = sourceBalance.LotNumber, SerialNumber = sourceBalance.SerialNumber,
                                    ExpiryDate = sourceBalance.ExpiryDate, QuantityOnHand = moved,
                                    UnitCost = sourceBalance.UnitCost, SourceMovementId = destinationMovement.Id,
                                    IsQuarantined = sourceBalance.IsQuarantined,
                                    QuarantineReason = sourceBalance.QuarantineReason,
                                    QuarantinedAt = sourceBalance.QuarantinedAt,
                                    QuarantinedBy = sourceBalance.QuarantinedBy, CreatedBy = allocatedBy
                                };
                                _db.InventoryLotBalances.Add(allocatedBalance);
                                if (allocatedBalance.IsQuarantined)
                                {
                                    if (string.IsNullOrWhiteSpace(allocatedBalance.QuarantineReason) ||
                                        !allocatedBalance.QuarantinedAt.HasValue ||
                                        !allocatedBalance.QuarantinedBy.HasValue)
                                        throw new InvalidOperationException("A quarantined opening balance is missing its original quarantine actor, date or reason.");
                                    // The destination balance is a new row, so carry forward the
                                    // original quarantine decision as append-only evidence for
                                    // that new identity in the same transaction.
                                    _db.InventoryLotQuarantineEvents.Add(new InventoryLotQuarantineEvent
                                    {
                                        CompanyId = companyId, InventoryLotBalanceId = allocatedBalance.Id,
                                        Action = "Quarantined", Reason = allocatedBalance.QuarantineReason,
                                        Notes = "Original quarantine state preserved during opening-stock warehouse allocation.",
                                        ActorId = allocatedBalance.QuarantinedBy.Value,
                                        OccurredAt = allocatedBalance.QuarantinedAt.Value
                                    });
                                }
                            }
                            else
                            {
                                var combined = destinationBalance.QuantityOnHand + moved;
                                destinationBalance.UnitCost = JournalValidator.Round((destinationBalance.QuantityOnHand *
                                    destinationBalance.UnitCost + moved * sourceBalance.UnitCost) / combined);
                                destinationBalance.QuantityOnHand = combined;
                            }
                        }
                        remainingTrace -= moved;
                    }
                    if (remainingTrace > 0m)
                        throw new InvalidOperationException("Unassigned traceability balances cannot support the requested allocation.");
                }

                if (openingMovement != null)
                    openingMovement.UnitCost = item.ValuationMethod == ValuationMethod.FIFO
                        ? fifoUnitCost!.Value : unitCost;
                sourceMovement.UnitCost = unitCost;
                destinationMovement.UnitCost = unitCost;
                await _db.SaveChangesAsync(token);
                return destinationMovement;
            }, ct);
        }

    }
}
