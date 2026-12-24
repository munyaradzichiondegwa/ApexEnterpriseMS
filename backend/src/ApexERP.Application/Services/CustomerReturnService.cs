using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services;

public sealed record CustomerReturnLineInput(Guid DeliveryNoteLineId, decimal QuantityReturned, Guid? ArInvoiceLineId = null, Guid? InventoryLotBalanceId = null);
public sealed record CustomerReturnInspectionInput(Guid LineId, decimal QuantityAccepted, decimal QuantityRejected, string Disposition, string? Notes = null);

/// <summary>
/// Controls the physical-return intake and inspection stages. Financial credit and stock posting
/// deliberately remain separate so uninspected goods cannot affect inventory or receivables.
/// </summary>
public sealed class CustomerReturnService
{
    private readonly ApexErpDbContext _db;
    private readonly InventoryService _inventory;
    private readonly AuditService _audit;

    public CustomerReturnService(ApexErpDbContext db, InventoryService inventory, AuditService audit)
    {
        _db = db;
        _inventory = inventory;
        _audit = audit;
    }

    public Task<CustomerReturn> CreateAsync(Guid companyId, Guid deliveryNoteId, DateTime returnDate,
        string reason, IReadOnlyCollection<CustomerReturnLineInput> lines, Guid actorId, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty || deliveryNoteId == Guid.Empty || actorId == Guid.Empty ||
            returnDate == default || string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < 5 || reason.Trim().Length > 1000 ||
            returnDate.Date > DateTime.UtcNow.Date || lines == null || lines.Count == 0)
            throw new InvalidOperationException("A posted delivery, return date, reason and at least one return line are required.");
        if (lines.Any(x => x.DeliveryNoteLineId == Guid.Empty || x.QuantityReturned <= 0m) ||
            lines.GroupBy(x => new { x.DeliveryNoteLineId, x.InventoryLotBalanceId }).Any(g => g.Count() > 1))
            throw new InvalidOperationException("Return lines must have unique delivery-line and traceability references with positive quantities.");
        var normalizedReturnDate = DateTime.SpecifyKind(returnDate.Date, DateTimeKind.Utc);

        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"sales-return:{companyId:N}:{deliveryNoteId:N}", token);
            var note = await _db.DeliveryNotes.Include(x => x.Lines)
                .FirstOrDefaultAsync(x => x.Id == deliveryNoteId && x.CompanyId == companyId && x.Status == "Posted", token)
                ?? throw new InvalidOperationException("Only a posted delivery note in this company can be returned.");
            var order = await _db.SalesOrders.FirstOrDefaultAsync(x =>
                x.Id == note.SalesOrderId && x.CompanyId == companyId, token)
                ?? throw new InvalidOperationException("The delivery note's sales order was not found.");
            if (returnDate.Date < note.DispatchDate.Date)
                throw new InvalidOperationException("A customer return cannot predate the original dispatch.");

            var customer = await _db.Customers.FirstOrDefaultAsync(x =>
                x.Id == order.CustomerId && x.CompanyId == companyId, token)
                ?? throw new InvalidOperationException("The original customer is no longer available in this company.");
            var orderLineIds = note.Lines.Select(x => x.SalesOrderLineId).ToArray();
            var orderLines = await _db.SalesOrderLines.Where(x =>
                orderLineIds.Contains(x.Id) && x.SalesOrderId == order.Id).ToListAsync(token);
            if (orderLines.Count != orderLineIds.Distinct().Count())
                throw new InvalidOperationException("The delivery note contains a line that is not part of its original sales order.");

            var invoiceLines = new Dictionary<Guid, ArInvoiceLine>();
            if (order.ArInvoiceId.HasValue)
            {
                var invoice = await _db.ArInvoices.Include(x => x.Lines).FirstOrDefaultAsync(x =>
                    x.Id == order.ArInvoiceId.Value && x.CompanyId == companyId && x.CustomerId == customer.Id, token);
                if (invoice != null && invoice.Status is not InvoiceStatus.Draft and not InvoiceStatus.Cancelled)
                    invoiceLines = invoice.Lines.ToDictionary(x => x.Id);
            }

            await _db.AcquireTransactionLockAsync($"docno:{companyId:N}:CUSTOMER-RETURN", token);
            var count = await _db.CustomerReturns.IgnoreQueryFilters().CountAsync(x => x.CompanyId == companyId, token);
            var result = new CustomerReturn
            {
                CompanyId = companyId,
                ReturnNumber = $"CR-{DateTime.UtcNow:yyyy}-{count + 1:D5}",
                SalesOrderId = order.Id,
                DeliveryNoteId = note.Id,
                CustomerId = customer.Id,
                ReturnDate = normalizedReturnDate,
                Reason = reason.Trim(),
                Status = "Draft",
                PreparedBy = actorId,
                CreatedBy = actorId
            };

            foreach (var input in lines)
            {
                var deliveryLine = note.Lines.SingleOrDefault(x => x.Id == input.DeliveryNoteLineId)
                    ?? throw new InvalidOperationException("A return line must reference a line on the selected delivery note.");
                var issued = await _db.InventoryMovements.Where(x =>
                    x.CompanyId == companyId && x.MovementType == MovementType.Sale &&
                    x.DeliveryNoteLineId == deliveryLine.Id && x.Quantity < 0m)
                    .Select(x => new { Quantity = -x.Quantity, Value = -x.Quantity * x.UnitCost, x.Reference, x.WarehouseId })
                    .ToListAsync(token);
                var issuedQuantity = issued.Sum(x => x.Quantity);
                if (issuedQuantity <= 0m)
                    throw new InvalidOperationException("The selected delivery line has no posted inventory issue evidence.");
                var requestedForDeliveryLine = lines.Where(x => x.DeliveryNoteLineId == deliveryLine.Id).Sum(x => x.QuantityReturned);
                var alreadyReturned = await (from line in _db.CustomerReturnLines
                    join header in _db.CustomerReturns on line.CustomerReturnId equals header.Id
                    where line.CompanyId == companyId && line.DeliveryNoteLineId == deliveryLine.Id &&
                        header.CompanyId == companyId && header.Status != "Cancelled"
                    select (decimal?)line.QuantityReturned).SumAsync(token) ?? 0m;
                if (alreadyReturned + requestedForDeliveryLine > issuedQuantity)
                    throw new InvalidOperationException("The requested return exceeds the quantity actually dispatched and not previously returned.");

                var item = await _db.InventoryItems.FirstAsync(x =>
                    x.Id == deliveryLine.InventoryItemId && x.CompanyId == companyId, token);
                var selectedIssues = issued;
                var issueWarehouses = issued.Select(x => x.WarehouseId).Distinct().ToList();
                if (issueWarehouses.Count > 1 || (note.WarehouseId.HasValue && issueWarehouses.Any(x => x != note.WarehouseId)))
                    throw new InvalidOperationException("The original delivery line has inconsistent warehouse issue evidence; reconcile the dispatch before accepting a return.");
                Guid? sourceWarehouseId = note.WarehouseId ?? issueWarehouses.SingleOrDefault();
                if (input.InventoryLotBalanceId.HasValue)
                {
                    var trace = await _db.InventoryLotBalances.FirstOrDefaultAsync(x =>
                        x.Id == input.InventoryLotBalanceId.Value && x.CompanyId == companyId &&
                        x.InventoryItemId == deliveryLine.InventoryItemId, token)
                        ?? throw new InvalidOperationException("The selected original lot or serial balance does not belong to the returned item and company.");
                    sourceWarehouseId = trace.WarehouseId;
                    var traceReference = $"|TRACE:{trace.Id:N}";
                    selectedIssues = issued.Where(x => x.Reference != null &&
                        x.Reference.EndsWith(traceReference, StringComparison.Ordinal)).ToList();
                    var traceIssued = selectedIssues.Sum(x => x.Quantity);
                    var traceAlreadyReturned = await (from line in _db.CustomerReturnLines
                        join header in _db.CustomerReturns on line.CustomerReturnId equals header.Id
                        where line.CompanyId == companyId && line.DeliveryNoteLineId == deliveryLine.Id &&
                            line.InventoryLotBalanceId == trace.Id && header.CompanyId == companyId &&
                            header.Status != "Cancelled"
                        select (decimal?)line.QuantityReturned).SumAsync(token) ?? 0m;
                    if (traceIssued <= 0m || traceAlreadyReturned + input.QuantityReturned > traceIssued)
                        throw new InvalidOperationException("The requested quantity exceeds the remaining quantity issued from the selected original lot or serial.");
                }
                else if (item.RequiresLotTracking || item.RequiresSerialTracking || item.RequiresExpiryTracking)
                    throw new InvalidOperationException("A lot-, serial- or expiry-controlled return must identify the exact original traceability balance.");
                var selectedQuantity = selectedIssues.Sum(x => x.Quantity);
                if (selectedQuantity <= 0m || input.QuantityReturned > selectedQuantity)
                    throw new InvalidOperationException("The return quantity exceeds the original issue quantity for the selected trace identity.");

                Guid? sourceInvoiceLineId = input.ArInvoiceLineId;
                if (order.ArInvoiceId.HasValue)
                {
                    var exactInvoiceLines = invoiceLines.Values.Where(x =>
                        x.SalesOrderLineId == deliveryLine.SalesOrderLineId &&
                        x.InventoryItemId == deliveryLine.InventoryItemId).ToList();
                    if (exactInvoiceLines.Count != 1)
                        throw new InvalidOperationException("The original invoice must contain exactly one source-linked line for this sales-order line; reconcile legacy or ambiguous invoice lines before accepting a creditable return.");
                    if (sourceInvoiceLineId.HasValue && sourceInvoiceLineId.Value != exactInvoiceLines[0].Id)
                        throw new InvalidOperationException("The selected AR invoice line is not the exact source line for this delivery line.");
                    sourceInvoiceLineId = exactInvoiceLines[0].Id;
                }
                else if (sourceInvoiceLineId.HasValue)
                    throw new InvalidOperationException("An uninvoiced sales order cannot reference an AR invoice line.");

                var unitCost = Math.Round(selectedIssues.Sum(x => x.Value) / selectedQuantity, 6);
                result.Lines.Add(new CustomerReturnLine
                {
                    CompanyId = companyId,
                    DeliveryNoteLineId = deliveryLine.Id,
                    InventoryItemId = deliveryLine.InventoryItemId,
                    QuantityReturned = input.QuantityReturned,
                    QuantityAccepted = 0m,
                    QuantityRejected = 0m,
                    InspectionStatus = "Pending",
                    Disposition = "Quarantine",
                    InventoryLotBalanceId = input.InventoryLotBalanceId,
                    WarehouseId = sourceWarehouseId,
                    UnitCost = unitCost,
                    CostOfSalesReversal = 0m,
                    ArInvoiceLineId = sourceInvoiceLineId,
                    CreatedBy = actorId
                });
            }

            _db.CustomerReturns.Add(result);
            _audit.Record(companyId, actorId, "CustomerReturn.Created", "Sales", nameof(CustomerReturn), result.Id, null,
                new { result.ReturnNumber, result.DeliveryNoteId, result.SalesOrderId, LineCount = result.Lines.Count });
            await _db.SaveChangesAsync(token);
            return result;
        }, ct);
    }

    public Task<CustomerReturn> ReceiveAsync(Guid companyId, Guid id, Guid actorId, CancellationToken ct = default) =>
        _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"sales-return:{companyId:N}:{id:N}", token);
            var result = await _db.CustomerReturns.Include(x => x.Lines).FirstOrDefaultAsync(x =>
                x.Id == id && x.CompanyId == companyId, token)
                ?? throw new InvalidOperationException("Customer return not found.");
            if (result.Status != "Draft")
                throw new InvalidOperationException("Only a draft customer return can be marked received.");
            if (result.Lines.Count == 0)
                throw new InvalidOperationException("A customer return cannot be received without lines.");
            result.Status = "Received";
            result.ReceivedBy = actorId;
            result.ReceivedAt = DateTime.UtcNow;
            _audit.Record(companyId, actorId, "CustomerReturn.Received", "Sales", nameof(CustomerReturn), result.Id,
                new { result.Status }, new { result.Status, result.ReceivedAt });
            await _db.SaveChangesAsync(token);
            return result;
        }, ct);

    public Task<CustomerReturn> InspectAsync(Guid companyId, Guid id,
        IReadOnlyCollection<CustomerReturnInspectionInput> inspections, Guid inspectorId, CancellationToken ct = default) =>
        _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"sales-return:{companyId:N}:{id:N}", token);
            var result = await _db.CustomerReturns.Include(x => x.Lines).FirstOrDefaultAsync(x =>
                x.Id == id && x.CompanyId == companyId, token)
                ?? throw new InvalidOperationException("Customer return not found.");
            if (result.Status != "Received")
                throw new InvalidOperationException("Only a received customer return can be inspected.");
            if (inspections == null || inspections.Count != result.Lines.Count ||
                inspections.Select(x => x.LineId).Distinct().Count() != result.Lines.Count ||
                inspections.Any(x => result.Lines.All(line => line.Id != x.LineId)))
                throw new InvalidOperationException("Inspection must provide exactly one decision for every return line.");

            foreach (var input in inspections)
            {
                var line = result.Lines.Single(x => x.Id == input.LineId);
                if (input.QuantityAccepted < 0m || input.QuantityRejected < 0m ||
                    input.QuantityAccepted + input.QuantityRejected != line.QuantityReturned)
                    throw new InvalidOperationException("Accepted and rejected quantities must be non-negative and exactly reconcile to the received quantity.");
                var disposition = (input.Disposition ?? string.Empty).Trim();
                if (disposition is not ("Quarantine" or "Restock" or "Rework" or "Scrap" or "ReturnToCustomer"))
                    throw new InvalidOperationException("Select a supported customer-return disposition.");
                if (input.QuantityAccepted > 0m && disposition == "ReturnToCustomer")
                    throw new InvalidOperationException("Accepted quantities cannot be dispositioned as returned to the customer.");
                if (input.QuantityAccepted == 0m && (disposition is "Restock" or "Quarantine" or "Rework"))
                    throw new InvalidOperationException("A stock disposition requires an accepted quantity.");
                var item = await _db.InventoryItems.FirstAsync(x =>
                    x.Id == line.InventoryItemId && x.CompanyId == companyId, token);
                var trace = line.InventoryLotBalanceId.HasValue
                    ? await _db.InventoryLotBalances.FirstOrDefaultAsync(x => x.Id == line.InventoryLotBalanceId.Value &&
                        x.CompanyId == companyId && x.InventoryItemId == line.InventoryItemId, token)
                    : null;
                if (line.InventoryLotBalanceId.HasValue && trace == null)
                    throw new InvalidOperationException("The original lot or serial balance is no longer available.");
                if ((disposition is "Quarantine" or "Rework") && !line.InventoryLotBalanceId.HasValue)
                    throw new InvalidOperationException("Quarantine and rework require a traceable lot or serial identity.");
                if (disposition == "Restock" && trace?.ExpiryDate.HasValue == true &&
                    trace.ExpiryDate.Value.Date < DateTime.UtcNow.Date)
                    throw new InvalidOperationException("Expired returned stock cannot be restocked; quarantine, scrap or return it to the customer.");
                if (item.RequiresExpiryTracking && trace?.ExpiryDate == null)
                    throw new InvalidOperationException("Expiry-controlled returned stock must retain its original expiry evidence.");

                line.QuantityAccepted = input.QuantityAccepted;
                line.QuantityRejected = input.QuantityRejected;
                line.InspectionStatus = input.QuantityAccepted == 0m ? "Rejected" :
                    input.QuantityRejected == 0m ? "Accepted" : "Partial";
                line.Disposition = disposition;
                line.CostOfSalesReversal = input.QuantityAccepted > 0m &&
                    (disposition is "Restock" or "Quarantine" or "Rework")
                    ? Math.Round(line.UnitCost * input.QuantityAccepted, 6) : 0m;
                line.InspectionNotes = string.IsNullOrWhiteSpace(input.Notes) ? null : input.Notes.Trim();
                line.UpdatedBy = inspectorId;
            }

            result.Status = "Inspected";
            result.InspectedBy = inspectorId;
            result.InspectedAt = DateTime.UtcNow;
            _audit.Record(companyId, inspectorId, "CustomerReturn.Inspected", "Inventory", nameof(CustomerReturn), result.Id,
                new { result.Status }, new { result.Status, AcceptedQuantity = result.Lines.Sum(x => x.QuantityAccepted),
                    RejectedQuantity = result.Lines.Sum(x => x.QuantityRejected),
                    CostOfSalesReversal = result.Lines.Sum(x => x.CostOfSalesReversal) });
            await _db.SaveChangesAsync(token);
            return result;
        }, ct);

    public Task<CustomerReturn> PostInventoryAsync(Guid companyId, Guid id, Guid actorId, CancellationToken ct = default) =>
        _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"sales-return:{companyId:N}:{id:N}", token);
            var result = await _db.CustomerReturns.Include(x => x.Lines).FirstOrDefaultAsync(x =>
                x.Id == id && x.CompanyId == companyId, token)
                ?? throw new InvalidOperationException("Customer return not found.");
            if (result.Status != "Inspected")
                throw new InvalidOperationException("Only an inspected customer return can be posted to inventory.");

            foreach (var line in result.Lines.OrderBy(x => x.Id))
            {
                if (line.QuantityAccepted <= 0m || line.Disposition is not ("Restock" or "Quarantine" or "Rework"))
                    continue;
                var item = await _db.InventoryItems.FirstAsync(x =>
                    x.Id == line.InventoryItemId && x.CompanyId == companyId, token);
                var trace = line.InventoryLotBalanceId.HasValue
                    ? await _db.InventoryLotBalances.FirstOrDefaultAsync(x => x.Id == line.InventoryLotBalanceId.Value &&
                        x.CompanyId == companyId && x.InventoryItemId == line.InventoryItemId, token)
                    : null;
                if (line.InventoryLotBalanceId.HasValue && trace == null)
                    throw new InvalidOperationException("The original lot or serial balance cannot be found for inventory receipt.");
                if ((item.RequiresLotTracking || item.RequiresSerialTracking || item.RequiresExpiryTracking) && trace == null)
                    throw new InvalidOperationException("A traceability-controlled return must restore its exact original lot or serial balance.");
                if (line.Disposition is "Quarantine" or "Rework" && trace == null)
                    throw new InvalidOperationException("Quarantine or rework posting requires an original lot or serial identity.");

                var movement = await _inventory.ReceiveAsync(companyId, line.InventoryItemId, line.WarehouseId,
                    line.QuantityAccepted, line.UnitCost, result.ReturnDate, MovementType.CustomerReturn,
                    $"CR-{result.Id:N}-{line.Id:N}", ct: token,
                    lotNumber: trace?.LotNumber, serialNumber: trace?.SerialNumber, expiryDate: trace?.ExpiryDate,
                    traceBalanceId: trace?.Id, customerReturnId: result.Id, customerReturnLineId: line.Id);

                if (line.Disposition is "Quarantine" or "Rework")
                {
                    var balanceId = trace?.Id ?? await _db.InventoryLotBalances.Where(x =>
                        x.CompanyId == companyId && x.SourceMovementId == movement.Id)
                        .Select(x => (Guid?)x.Id).FirstOrDefaultAsync(token);
                    if (!balanceId.HasValue)
                        throw new InvalidOperationException("The returned stock could not be assigned a traceability balance for quarantine.");
                    var balance = await _db.InventoryLotBalances.FirstAsync(x =>
                        x.Id == balanceId.Value && x.CompanyId == companyId, token);
                    if (!balance.IsQuarantined)
                        await _inventory.SetLotQuarantineAsync(companyId, balance.Id, true,
                            line.Disposition == "Rework" ? "Customer return pending controlled rework" : "Customer return pending inspection release",
                            actorId, line.InspectionNotes ?? result.Reason, token);
                }
            }

            result.Status = "Posted";
            result.PostedBy = actorId;
            result.PostedAt = DateTime.UtcNow;
            _audit.Record(companyId, actorId, "CustomerReturn.InventoryPosted", "Inventory",
                nameof(CustomerReturn), result.Id, "Inspected", new
                {
                    result.ReturnNumber,
                    AcceptedQuantity = result.Lines.Sum(x => x.QuantityAccepted),
                    StockedQuantity = result.Lines.Where(x => x.Disposition is "Restock" or "Quarantine" or "Rework").Sum(x => x.QuantityAccepted),
                    CostOfSalesReversal = result.Lines.Sum(x => x.CostOfSalesReversal)
                });
            await _db.SaveChangesAsync(token);
            return result;
        }, ct);

    public async Task<IReadOnlyList<CustomerReturn>> GetAsync(Guid companyId, Guid? deliveryNoteId = null, CancellationToken ct = default)
    {
        var query = _db.CustomerReturns.Include(x => x.Lines).Where(x => x.CompanyId == companyId);
        if (deliveryNoteId.HasValue) query = query.Where(x => x.DeliveryNoteId == deliveryNoteId.Value);
        return await query.OrderByDescending(x => x.ReturnDate).ThenByDescending(x => x.CreatedAt).Take(200).ToListAsync(ct);
    }
}
