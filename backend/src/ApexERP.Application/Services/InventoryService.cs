using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services
{
    /// <summary>
    /// Implements real FIFO and Weighted-Average (AVCO) perpetual inventory costing, and posts
    /// every movement to the GL (Inventory Asset debit / Cost of Sales credit and vice versa)
    /// as required by PRD Module 6 (Inventory).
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

        /// <summary>Receive stock in (GRN, production receipt, positive adjustment).</summary>
        public Task<InventoryMovement> ReceiveAsync(Guid companyId, Guid itemId, Guid? warehouseId,
            decimal quantity, decimal unitCost, DateTime date, MovementType type, string? reference,
            Guid? costCentreId = null, CancellationToken ct = default, Guid? projectId = null,
            Guid? fundCentreId = null, Guid? grantId = null)
        {
            if (quantity <= 0m || unitCost < 0m || date == default)
                throw new InvalidOperationException("A valid receipt date, positive quantity and non-negative unit cost are required.");

            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"inventory:item:{companyId:N}:{itemId:N}", token);
                var item = await _db.InventoryItems.FirstOrDefaultAsync(
                    i => i.Id == itemId && i.CompanyId == companyId && i.IsActive, token)
                    ?? throw new InvalidOperationException("Active inventory item not found in this company.");
                var latestMovementDate = await _db.InventoryMovements.Where(x =>
                    x.CompanyId == companyId && x.InventoryItemId == itemId)
                    .Select(x => (DateTime?)x.MovementDate).MaxAsync(token);
                if (latestMovementDate.HasValue && date.Date < latestMovementDate.Value.Date)
                    throw new InvalidOperationException("An inventory receipt cannot be backdated before the latest item movement; reconcile the valuation sequence before posting.");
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
                    MovementDate = date, MovementType = type, Quantity = quantity, UnitCost = unitCost, Reference = reference
                };
                _db.InventoryMovements.Add(movement);

                if (item.ValuationMethod == ValuationMethod.FIFO)
                {
                    _db.InventoryCostLayers.Add(new InventoryCostLayer
                    {
                        CompanyId = companyId, InventoryItemId = itemId, WarehouseId = warehouseId,
                        ReceiptDate = date, OriginalQuantity = quantity, RemainingQuantity = quantity,
                        UnitCost = unitCost, SourceMovementId = movement.Id
                    });
                    item.AverageCost = await WeightedAverageAfterReceiptAsync(item, quantity, unitCost, token);
                }
                else
                {
                    var existingValue = item.QuantityOnHand * item.AverageCost;
                    var incomingValue = quantity * unitCost;
                    var newQty = item.QuantityOnHand + quantity;
                    item.AverageCost = newQty == 0m ? 0m : Math.Round((existingValue + incomingValue) / newQty, 6);
                }

                item.QuantityOnHand += quantity;
                var totalValue = Math.Round(quantity * unitCost, 6);
                var offsetAccountId = await ResolveReceiptOffsetAccountAsync(companyId, item, type, token);
                var journal = await _gl.PostAsync(companyId, date, MapSource(type),
                    $"Stock receipt: {item.Sku} x{quantity}", reference,
                    new[]
                    {
                        new GlLineRequest(item.AssetAccountId, totalValue, 0m, functionalCurrency, 1m, costCentreId, "Inventory asset increase", fundCentreId, grantId, ProjectId: projectId),
                        new GlLineRequest(offsetAccountId, 0m, totalValue, functionalCurrency, 1m, costCentreId, "GRNI / WIP / inventory adjustment offset", fundCentreId, grantId, ProjectId: projectId)
                    }, token);

                movement.JournalEntryId = journal.Id;
                await _db.SaveChangesAsync(token);
                return movement;
            }, ct);
        }

        /// <summary>Issue stock out (sale, production issue, negative adjustment). Costs the issue using the
        /// item's configured valuation method and posts COGS.</summary>
        public Task<InventoryMovement> IssueAsync(Guid companyId, Guid itemId, Guid? warehouseId,
            decimal quantity, DateTime date, MovementType type, string? reference,
            Guid? costCentreId = null, CancellationToken ct = default, Guid? projectId = null,
            Guid? fundCentreId = null, Guid? grantId = null, Guid? salesOrderId = null)
        {
            if (quantity <= 0m || date == default)
                throw new InvalidOperationException("A valid issue date and positive issue quantity are required.");

            return _db.InTransactionAsync(async token =>
            {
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
                    var expectedReference = $"SO-FULFILL-{salesOrder.Id:N}-{itemId:N}";
                    if (!string.Equals(reference, expectedReference, StringComparison.Ordinal))
                        throw new InvalidOperationException("The sale movement reference must identify the exact sales-order and item fulfilment.");
                    var orderedQuantity = salesOrder.Lines.Where(x => x.InventoryItemId == itemId).Sum(x => x.Quantity);
                    var previouslyIssued = await _db.InventoryMovements.Where(x =>
                        x.CompanyId == companyId && x.InventoryItemId == itemId &&
                        x.MovementType == MovementType.Sale && x.Reference == expectedReference)
                        .SumAsync(x => (decimal?)(-x.Quantity), token) ?? 0m;
                    if (orderedQuantity <= 0m || previouslyIssued + quantity > orderedQuantity)
                        throw new InvalidOperationException("The sale issue exceeds the remaining quantity reserved by its sales order.");
                }
                else
                {
                    var reservedQuantity = await (from line in _db.SalesOrderLines
                        join order in _db.SalesOrders on line.SalesOrderId equals order.Id
                        where order.CompanyId == companyId && line.InventoryItemId == itemId &&
                            (order.Status == SalesOrderStatus.Confirmed || order.Status == SalesOrderStatus.Invoiced)
                        select (decimal?)line.Quantity).SumAsync(token) ?? 0m;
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

                if (_db.CurrentCompanyId != companyId)
                    throw new InvalidOperationException("The active company context does not match the inventory movement company.");
                var functionalCurrency = await _db.Companies.IgnoreQueryFilters().Where(x => x.Id == companyId)
                    .Select(x => x.FunctionalCurrency).FirstOrDefaultAsync(token);
                if (string.IsNullOrWhiteSpace(functionalCurrency))
                    throw new InvalidOperationException("Company functional currency is not configured.");

                var costOfIssue = item.ValuationMethod == ValuationMethod.FIFO
                    ? await ConsumeFifoLayersAsync(companyId, itemId, warehouseId, quantity, token)
                    : Math.Round(quantity * item.AverageCost, 6);
                item.QuantityOnHand -= quantity;

                var movement = new InventoryMovement
                {
                    CompanyId = companyId, InventoryItemId = itemId, WarehouseId = warehouseId,
                    MovementDate = date, MovementType = type, Quantity = -quantity,
                    UnitCost = Math.Round(costOfIssue / quantity, 6), Reference = reference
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
        private async Task<decimal> ConsumeFifoLayersAsync(Guid companyId, Guid itemId, Guid? warehouseId, decimal quantity, CancellationToken ct)
        {
            var layers = await _db.InventoryCostLayers
                .Where(l => l.CompanyId == companyId && l.InventoryItemId == itemId && l.WarehouseId == warehouseId && l.RemainingQuantity > 0)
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

            return Math.Round(totalCost, 6);
        }

        private Task<decimal> WeightedAverageAfterReceiptAsync(InventoryItem item, decimal qty, decimal unitCost, CancellationToken ct)
        {
            var existingValue = item.QuantityOnHand * item.AverageCost;
            var incomingValue = qty * unitCost;
            var newQty = item.QuantityOnHand + qty;
            return Task.FromResult(newQty == 0 ? 0 : Math.Round((existingValue + incomingValue) / newQty, 6));
        }

        private static JournalSource MapSource(MovementType type) => type switch
        {
            MovementType.ProductionIssue or MovementType.ProductionReceipt => JournalSource.Manufacturing,
            MovementType.GRN => JournalSource.Procurement,
            _ => JournalSource.Inventory
        };

        private Task<Guid> ResolveReceiptOffsetAccountAsync(Guid companyId, InventoryItem item, MovementType type, CancellationToken ct)
        {
            return type switch
            {
                MovementType.GRN => ResolveConfiguredAccountAsync(companyId, "inventory.accounting.grniAccountId", GlAccountType.Liability, "GRNI liability", ct),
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

                if (item.ValuationMethod == ValuationMethod.FIFO)
                {
                    var layers = await _db.InventoryCostLayers.Where(x => x.CompanyId == companyId &&
                        x.InventoryItemId == itemId && x.WarehouseId == sourceWarehouseId && x.RemainingQuantity > 0m)
                        .OrderBy(x => x.ReceiptDate).ThenBy(x => x.CreatedAt).ThenBy(x => x.Id).ToListAsync(token);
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
                    transferredValue = Math.Round(quantity * item.AverageCost, 6);
                }

                var unitCost = Math.Round(transferredValue / quantity, 6);
                outbound.UnitCost = unitCost;
                inbound.UnitCost = unitCost;
                _db.InventoryMovements.AddRange(outbound, inbound);
                await _db.SaveChangesAsync(token);
                return (outbound, inbound, unitCost);
            }, ct);
        }
    }
}
