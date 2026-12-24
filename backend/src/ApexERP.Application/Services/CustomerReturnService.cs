using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services;

public sealed record CustomerReturnLineInput(Guid DeliveryNoteLineId, decimal QuantityReturned, Guid? ArInvoiceLineId = null);
public sealed record CustomerReturnInspectionInput(Guid LineId, decimal QuantityAccepted, decimal QuantityRejected, string Disposition, string? Notes = null);

/// <summary>
/// Controls the physical-return intake and inspection stages. Financial credit and stock posting
/// deliberately remain separate so uninspected goods cannot affect inventory or receivables.
/// </summary>
public sealed class CustomerReturnService
{
    private readonly ApexErpDbContext _db;

    public CustomerReturnService(ApexErpDbContext db) => _db = db;

    public Task<CustomerReturn> CreateAsync(Guid companyId, Guid deliveryNoteId, DateTime returnDate,
        string reason, IReadOnlyCollection<CustomerReturnLineInput> lines, Guid actorId, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty || deliveryNoteId == Guid.Empty || actorId == Guid.Empty ||
            returnDate == default || string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < 5 ||
            lines == null || lines.Count == 0)
            throw new InvalidOperationException("A posted delivery, return date, reason and at least one return line are required.");
        if (lines.Any(x => x.DeliveryNoteLineId == Guid.Empty || x.QuantityReturned <= 0m) ||
            lines.Select(x => x.DeliveryNoteLineId).Distinct().Count() != lines.Count)
            throw new InvalidOperationException("Return lines must have unique delivery-line references and positive quantities.");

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
                orderLineIds.Contains(x.Id) && x.CompanyId == companyId && x.SalesOrderId == order.Id).ToListAsync(token);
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
                ReturnDate = returnDate,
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
                    .Select(x => new { Quantity = -x.Quantity, Value = -x.Quantity * x.UnitCost })
                    .ToListAsync(token);
                var issuedQuantity = issued.Sum(x => x.Quantity);
                if (issuedQuantity <= 0m)
                    throw new InvalidOperationException("The selected delivery line has no posted inventory issue evidence.");
                var alreadyReturned = await (from line in _db.CustomerReturnLines
                    join header in _db.CustomerReturns on line.CustomerReturnId equals header.Id
                    where line.CompanyId == companyId && line.DeliveryNoteLineId == deliveryLine.Id &&
                        header.CompanyId == companyId && header.Status != "Cancelled"
                    select (decimal?)line.QuantityReturned).SumAsync(token) ?? 0m;
                if (alreadyReturned + input.QuantityReturned > issuedQuantity)
                    throw new InvalidOperationException("The requested return exceeds the quantity actually dispatched and not previously returned.");

                if (input.ArInvoiceLineId.HasValue)
                {
                    if (!invoiceLines.TryGetValue(input.ArInvoiceLineId.Value, out var invoiceLine) ||
                        invoiceLine.InventoryItemId != deliveryLine.InventoryItemId)
                        throw new InvalidOperationException("The selected AR invoice line must be an inventory line on the original posted invoice for this order and customer.");
                }

                var unitCost = Math.Round(issued.Sum(x => x.Value) / issuedQuantity, 6);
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
                    UnitCost = unitCost,
                    CostOfSalesReversal = Math.Round(unitCost * input.QuantityReturned, 6),
                    ArInvoiceLineId = input.ArInvoiceLineId,
                    CreatedBy = actorId
                });
            }

            _db.CustomerReturns.Add(result);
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
                if (input.QuantityAccepted == 0m && disposition is "Restock" or "Quarantine" or "Rework")
                    throw new InvalidOperationException("A stock disposition requires an accepted quantity.");

                line.QuantityAccepted = input.QuantityAccepted;
                line.QuantityRejected = input.QuantityRejected;
                line.InspectionStatus = input.QuantityAccepted == 0m ? "Rejected" :
                    input.QuantityRejected == 0m ? "Accepted" : "Partial";
                line.Disposition = disposition;
                line.InspectionNotes = string.IsNullOrWhiteSpace(input.Notes) ? null : input.Notes.Trim();
                line.UpdatedBy = inspectorId;
            }

            result.Status = "Inspected";
            result.InspectedBy = inspectorId;
            result.InspectedAt = DateTime.UtcNow;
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
