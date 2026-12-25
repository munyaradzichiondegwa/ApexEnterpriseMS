using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services;

public sealed record CustomerReturnLineInput(Guid DeliveryNoteLineId, decimal QuantityReturned, Guid? ArInvoiceLineId = null, Guid? InventoryLotBalanceId = null, Guid? SourceInventoryMovementId = null);
public sealed record CustomerReturnInspectionInput(Guid LineId, decimal QuantityAccepted, decimal QuantityRejected, string Disposition, string? Notes = null);

public sealed record CustomerReturnSourceMovementCandidate(Guid Id, decimal QuantityIssued, decimal QuantityPreviouslyReturned,
    decimal QuantityRemaining, decimal UnitCost, Guid? WarehouseId, Guid? InventoryLotBalanceId, string? LotNumber,
    string? SerialNumber, DateTime? ExpiryDate, bool IsQuarantined, bool TraceabilityEvidenceMissing,
    bool LedgerEvidenceAvailable);
public sealed record CustomerReturnDeliveryLineCandidate(Guid DeliveryNoteLineId, Guid SalesOrderLineId, Guid InventoryItemId,
    string Sku, string ItemName, decimal QuantityDispatched, decimal QuantityPreviouslyReturned, decimal QuantityRemaining,
    Guid? ArInvoiceLineId, bool InvoiceExists, bool InvoiceLineSourceAvailable, bool FinancialCreditAvailable, bool RequiresTraceability,
    IReadOnlyList<CustomerReturnSourceMovementCandidate> SourceMovements);
public sealed record CustomerReturnCandidates(Guid DeliveryNoteId, Guid SalesOrderId, string DeliveryStatus,
    IReadOnlyList<CustomerReturnDeliveryLineCandidate> Lines);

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

    public async Task<CustomerReturnCandidates> GetReturnCandidatesAsync(Guid companyId, Guid deliveryNoteId, CancellationToken ct = default)
    {
        var note = await _db.DeliveryNotes.Include(x => x.Lines)
            .FirstOrDefaultAsync(x => x.Id == deliveryNoteId && x.CompanyId == companyId, ct)
            ?? throw new InvalidOperationException("Delivery note not found.");
        if (note.Status != "Posted")
            throw new InvalidOperationException("Only a posted delivery note can be returned.");
        var order = await _db.SalesOrders.FirstOrDefaultAsync(x =>
            x.Id == note.SalesOrderId && x.CompanyId == companyId, ct)
            ?? throw new InvalidOperationException("The delivery note's sales order was not found.");
        var lineIds = note.Lines.Select(x => x.Id).ToArray();
        var itemIds = note.Lines.Select(x => x.InventoryItemId).Distinct().ToArray();
        var items = await _db.InventoryItems.Where(x => x.CompanyId == companyId && itemIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, ct);
        if (note.Lines.Any(x => !items.ContainsKey(x.InventoryItemId)))
            throw new InvalidOperationException("A delivery line references an inventory item outside this company.");
        var prior = await (from line in _db.CustomerReturnLines
            join header in _db.CustomerReturns on line.CustomerReturnId equals header.Id
            where line.CompanyId == companyId && lineIds.Contains(line.DeliveryNoteLineId) &&
                header.CompanyId == companyId && header.Status != "Cancelled"
            select new { line.DeliveryNoteLineId, line.SourceInventoryMovementId, line.QuantityReturned }).ToListAsync(ct);
        var movements = await _db.InventoryMovements.Where(x => x.CompanyId == companyId &&
            x.DeliveryNoteLineId.HasValue && lineIds.Contains(x.DeliveryNoteLineId.Value) &&
            x.MovementType == MovementType.Sale && x.Quantity < 0m)
            .OrderBy(x => x.MovementDate).ThenBy(x => x.Id).ToListAsync(ct);
        var traceIds = movements.Select(x =>
        {
            const string marker = "|TRACE:";
            var index = x.Reference?.LastIndexOf(marker, StringComparison.Ordinal) ?? -1;
            return index >= 0 && Guid.TryParseExact(x.Reference![(index + marker.Length)..], "N", out var id)
                ? (Guid?)id : null;
        }).Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToArray();
        var traces = traceIds.Length == 0
            ? new Dictionary<Guid, InventoryLotBalance>()
            : await _db.InventoryLotBalances.Where(x => x.CompanyId == companyId && traceIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, ct);
        var invoice = order.ArInvoiceId.HasValue
            ? await _db.ArInvoices.FirstOrDefaultAsync(x => x.Id == order.ArInvoiceId.Value && x.CompanyId == companyId, ct)
            : null;
        var invoiceLines = invoice != null && invoice.Status is not (InvoiceStatus.Draft or InvoiceStatus.Cancelled)
            ? await _db.ArInvoiceLines.Where(x => x.ArInvoiceId == invoice.Id && x.SalesOrderLineId.HasValue).ToListAsync(ct)
            : new List<ArInvoiceLine>();
        var sourceJournalIds = movements.Where(x => x.JournalEntryId.HasValue)
            .Select(x => x.JournalEntryId!.Value).Distinct().ToArray();
        var sourceJournals = sourceJournalIds.Length == 0
            ? new Dictionary<Guid, JournalEntry>()
            : await _db.JournalEntries.Where(x => x.CompanyId == companyId && sourceJournalIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, ct);
        var sourceJournalLineCounts = sourceJournalIds.Length == 0
            ? new Dictionary<Guid, (int DebitLines, int CreditLines)>()
            : (await _db.JournalLines.Where(x => sourceJournalIds.Contains(x.JournalEntryId))
                .GroupBy(x => x.JournalEntryId)
                .Select(g => new
                {
                    JournalEntryId = g.Key,
                    DebitLines = g.Count(x => x.Debit > 0m),
                    CreditLines = g.Count(x => x.Credit > 0m)
                }).ToListAsync(ct))
                .ToDictionary(x => x.JournalEntryId, x => (x.DebitLines, x.CreditLines));

        var candidates = note.Lines.OrderBy(x => x.Id).Select(line =>
        {
            var item = items[line.InventoryItemId];
            var linePrior = prior.Where(x => x.DeliveryNoteLineId == line.Id).Sum(x => x.QuantityReturned);
            var sourceCandidates = movements.Where(x => x.DeliveryNoteLineId == line.Id).Select(movement =>
            {
                var previouslyReturned = prior.Where(x => x.SourceInventoryMovementId == movement.Id)
                    .Sum(x => x.QuantityReturned);
                var marker = "|TRACE:";
                var markerIndex = movement.Reference?.LastIndexOf(marker, StringComparison.Ordinal) ?? -1;
                Guid? traceId = markerIndex >= 0 &&
                    Guid.TryParseExact(movement.Reference![(markerIndex + marker.Length)..], "N", out var parsedTrace)
                    ? parsedTrace : null;
                traces.TryGetValue(traceId ?? Guid.Empty, out var trace);
                var requiresTraceability = item.RequiresLotTracking || item.RequiresSerialTracking || item.RequiresExpiryTracking;
                return new CustomerReturnSourceMovementCandidate(
                    movement.Id, -movement.Quantity, previouslyReturned,
                    Math.Max(0m, -movement.Quantity - previouslyReturned), movement.UnitCost,
                    movement.WarehouseId, trace?.Id, trace?.LotNumber, trace?.SerialNumber, trace?.ExpiryDate,
                    trace?.IsQuarantined ?? false, requiresTraceability && trace == null,
                    movement.JournalEntryId.HasValue && sourceJournals.TryGetValue(movement.JournalEntryId.Value, out var journal) &&
                        journal.Status == JournalStatus.Posted &&
                        sourceJournalLineCounts.TryGetValue(movement.JournalEntryId.Value, out var counts) &&
                        counts.DebitLines == 1 && counts.CreditLines == 1);
            }).ToList();
            var matchingInvoiceLines = invoiceLines.Where(x => x.SalesOrderLineId == line.SalesOrderLineId &&
                x.InventoryItemId == line.InventoryItemId).Take(2).ToList();
            var invoiceLine = matchingInvoiceLines.Count == 1 ? matchingInvoiceLines[0] : null;
            return new CustomerReturnDeliveryLineCandidate(
                line.Id, line.SalesOrderLineId, line.InventoryItemId, item.Sku, item.Name,
                line.Quantity, linePrior, Math.Max(0m, line.Quantity - linePrior),
                invoiceLine?.Id, order.ArInvoiceId.HasValue,
                invoice != null && invoice.Status is not (InvoiceStatus.Draft or InvoiceStatus.Cancelled) && invoiceLine != null,
                invoice != null && (invoice.Status is InvoiceStatus.Posted or InvoiceStatus.Partial) && invoice.Outstanding > 0m && invoiceLine != null,
                item.RequiresLotTracking || item.RequiresSerialTracking || item.RequiresExpiryTracking,
                sourceCandidates);
        }).ToList();
        return new CustomerReturnCandidates(note.Id, order.Id, note.Status, candidates);
    }

    public Task<CustomerReturn> CreateAsync(Guid companyId, Guid deliveryNoteId, DateTime returnDate,
        string reason, IReadOnlyCollection<CustomerReturnLineInput> lines, Guid actorId, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty || deliveryNoteId == Guid.Empty || actorId == Guid.Empty ||
            returnDate == default || string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < 5 || reason.Trim().Length > 1000 ||
            returnDate.Date > DateTime.UtcNow.Date || lines == null || lines.Count == 0)
            throw new InvalidOperationException("A posted delivery, return date, reason and at least one return line are required.");
        if (lines.Any(x => x.DeliveryNoteLineId == Guid.Empty || x.QuantityReturned <= 0m) ||
            lines.GroupBy(x => new { x.DeliveryNoteLineId, x.InventoryLotBalanceId, x.SourceInventoryMovementId }).Any(g => g.Count() > 1))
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
            // Different delivery notes can fulfil the same order line. Serialize all
            // returns against the order before checking cumulative quantities, not
            // just against the individual delivery note.
            await _db.AcquireTransactionLockAsync($"sales-return-order:{companyId:N}:{order.Id:N}", token);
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
                var salesOrderLine = orderLines.Single(x => x.Id == deliveryLine.SalesOrderLineId);
                if (salesOrderLine.InventoryItemId != deliveryLine.InventoryItemId ||
                    deliveryLine.Quantity > salesOrderLine.Quantity)
                    throw new InvalidOperationException("The posted delivery line does not match the original sales-order line item or quantity.");
                var requestedForOrderLine = lines.Where(x => note.Lines.Any(dl =>
                    dl.Id == x.DeliveryNoteLineId && dl.SalesOrderLineId == salesOrderLine.Id)).Sum(x => x.QuantityReturned);
                var previouslyReturnedForOrderLine = await (from returnLine in _db.CustomerReturnLines
                    join delivery in _db.DeliveryNoteLines on returnLine.DeliveryNoteLineId equals delivery.Id
                    join header in _db.CustomerReturns on returnLine.CustomerReturnId equals header.Id
                    where returnLine.CompanyId == companyId && delivery.CompanyId == companyId &&
                        delivery.SalesOrderLineId == salesOrderLine.Id && header.CompanyId == companyId &&
                        header.Status != "Cancelled"
                    select (decimal?)returnLine.QuantityReturned).SumAsync(token) ?? 0m;
                if (previouslyReturnedForOrderLine + requestedForOrderLine > salesOrderLine.Quantity)
                    throw new InvalidOperationException("Cumulative returns across all delivery notes cannot exceed the original sales-order line quantity.");
                var issued = await _db.InventoryMovements.Where(x =>
                    x.CompanyId == companyId && x.MovementType == MovementType.Sale &&
                    x.DeliveryNoteLineId == deliveryLine.Id && x.Quantity < 0m)
                    .Select(x => new { x.Id, Quantity = -x.Quantity, Value = -x.Quantity * x.UnitCost, x.UnitCost, x.Reference, x.WarehouseId, x.CostCentreId, x.ProjectId, x.FundCentreId, x.GrantId })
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
                if (input.SourceInventoryMovementId.HasValue)
                    selectedIssues = issued.Where(x => x.Id == input.SourceInventoryMovementId.Value).ToList();
                else if (input.InventoryLotBalanceId.HasValue)
                {
                    var traceReference = $"|TRACE:{input.InventoryLotBalanceId.Value:N}";
                    selectedIssues = issued.Where(x => x.Reference != null &&
                        x.Reference.EndsWith(traceReference, StringComparison.Ordinal)).ToList();
                }
                if (selectedIssues.Count != 1)
                    throw new InvalidOperationException("A customer return line must identify exactly one original inventory issue movement; split returns across source movements into separate lines.");
                var sourceMovement = selectedIssues[0];
                if (input.InventoryLotBalanceId.HasValue)
                {
                    var trace = await _db.InventoryLotBalances.FirstOrDefaultAsync(x =>
                        x.Id == input.InventoryLotBalanceId.Value && x.CompanyId == companyId &&
                        x.InventoryItemId == deliveryLine.InventoryItemId &&
                        x.WarehouseId == sourceMovement.WarehouseId, token)
                        ?? throw new InvalidOperationException("The selected original lot or serial balance does not match the source issue movement and company.");
                    var traceReference = $"|TRACE:{trace.Id:N}";
                    if (sourceMovement.Reference == null || !sourceMovement.Reference.EndsWith(traceReference, StringComparison.Ordinal))
                        throw new InvalidOperationException("The selected traceability balance is not the lot or serial issued on this source movement.");
                }
                else if (item.RequiresLotTracking || item.RequiresSerialTracking || item.RequiresExpiryTracking)
                    throw new InvalidOperationException("A lot-, serial- or expiry-controlled return must identify the exact original traceability balance.");
                if (note.WarehouseId.HasValue && sourceMovement.WarehouseId != note.WarehouseId)
                    throw new InvalidOperationException("The source inventory issue warehouse differs from the posted delivery-note warehouse.");
                var alreadyReturnedFromSource = await (from line in _db.CustomerReturnLines
                    join header in _db.CustomerReturns on line.CustomerReturnId equals header.Id
                    where line.CompanyId == companyId && line.SourceInventoryMovementId == sourceMovement.Id &&
                        header.CompanyId == companyId && header.Status != "Cancelled"
                    select (decimal?)line.QuantityReturned).SumAsync(token) ?? 0m;
                // The projection above stores the positive magnitude of the negative sale issue.
                // Include all lines in this request that resolve to the same source, including
                // a trace-only selection and an explicit movement selection.
                var requestedFromSource = lines.Where(x =>
                    x.DeliveryNoteLineId == deliveryLine.Id &&
                    (x.SourceInventoryMovementId == sourceMovement.Id ||
                     (!x.SourceInventoryMovementId.HasValue &&
                      (x.InventoryLotBalanceId == input.InventoryLotBalanceId ||
                       (!x.InventoryLotBalanceId.HasValue && issued.Count == 1)))))
                    .Sum(x => x.QuantityReturned);
                if (alreadyReturnedFromSource + requestedFromSource > sourceMovement.Quantity)
                    throw new InvalidOperationException("Cumulative returns cannot exceed the quantity on the exact source inventory issue movement.");
                var sourceWarehouseId = sourceMovement.WarehouseId;
                var selectedQuantity = sourceMovement.Quantity;
                if (selectedQuantity <= 0m || input.QuantityReturned > selectedQuantity)
                    throw new InvalidOperationException("The return quantity exceeds the original issue quantity for the selected source movement.");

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

                var unitCost = sourceMovement.UnitCost;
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
                    SourceInventoryMovementId = sourceMovement.Id,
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
                if (disposition == "Restock" && trace?.IsQuarantined == true)
                    throw new InvalidOperationException("Stock already under quarantine cannot be released through a return inspection; keep it quarantined and use the controlled quarantine-release workflow.");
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

    public Task<CustomerReturn> CancelAsync(Guid companyId, Guid id, string reason, Guid actorId, CancellationToken ct = default) =>
        _db.InTransactionAsync(async token =>
        {
            if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < 5 || reason.Trim().Length > 1000)
                throw new InvalidOperationException("A cancellation reason of 5 to 1000 characters is required.");
            await _db.AcquireTransactionLockAsync($"sales-return:{companyId:N}:{id:N}", token);
            var result = await _db.CustomerReturns.FirstOrDefaultAsync(x =>
                x.Id == id && x.CompanyId == companyId, token)
                ?? throw new InvalidOperationException("Customer return not found.");
            if (result.Status != "Draft")
                throw new InvalidOperationException("Only a draft customer return can be cancelled; received goods require inspection and disposition.");
            result.Status = "Cancelled";
            _audit.Record(companyId, actorId, "CustomerReturn.Cancelled", "Sales", nameof(CustomerReturn),
                result.Id, "Draft", new { result.ReturnNumber, result.Status, Reason = reason.Trim() });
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

            var inventoryReceiptDate = result.ReceivedAt ?? result.InspectedAt ?? DateTime.UtcNow;
            // Match inventory's item lock order across multi-item returns.
            foreach (var line in result.Lines.OrderBy(x => x.InventoryItemId).ThenBy(x => x.Id))
            {
                if (line.QuantityAccepted <= 0m || line.Disposition is not ("Restock" or "Quarantine" or "Rework"))
                    continue;
                await _db.AcquireTransactionLockAsync($"inventory:item:{companyId:N}:{line.InventoryItemId:N}", token);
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

                if (line.Disposition == "Restock" &&
                    (trace?.IsQuarantined == true || (trace?.ExpiryDate.HasValue == true && trace.ExpiryDate.Value.Date < DateTime.UtcNow.Date)))
                    throw new InvalidOperationException("The original lot is now quarantined or expired; it cannot be restocked without a new controlled inspection.");
                var sourceMovement = await _db.InventoryMovements.FirstOrDefaultAsync(x =>
                    x.Id == line.SourceInventoryMovementId && x.CompanyId == companyId &&
                    x.DeliveryNoteLineId == line.DeliveryNoteLineId && x.MovementType == MovementType.Sale && x.Quantity < 0m, token)
                    ?? throw new InvalidOperationException("The original inventory issue movement for this return line is missing.");
                var originalCogsAccountId = await (from journalLine in _db.JournalLines
                    join journal in _db.JournalEntries on journalLine.JournalEntryId equals journal.Id
                    where journal.CompanyId == companyId && journal.Id == sourceMovement.JournalEntryId &&
                        journalLine.Debit > 0m
                    select (Guid?)journalLine.GlAccountId).SingleOrDefaultAsync(token)
                    ?? throw new InvalidOperationException("The original sale issue journal does not identify a single COGS debit account.");
                var originalAssetAccountId = await (from journalLine in _db.JournalLines
                    join journal in _db.JournalEntries on journalLine.JournalEntryId equals journal.Id
                    where journal.CompanyId == companyId && journal.Id == sourceMovement.JournalEntryId &&
                        journalLine.Credit > 0m
                    select (Guid?)journalLine.GlAccountId).SingleOrDefaultAsync(token)
                    ?? throw new InvalidOperationException("The original sale issue journal does not identify a single inventory asset credit account.");
                var movement = await _inventory.ReceiveAsync(companyId, line.InventoryItemId, line.WarehouseId,
                    line.QuantityAccepted, line.UnitCost, inventoryReceiptDate, MovementType.CustomerReturn,
                    $"CR-{result.Id:N}-{line.Id:N}", sourceMovement.CostCentreId, token,
                    projectId: sourceMovement.ProjectId, fundCentreId: sourceMovement.FundCentreId, grantId: sourceMovement.GrantId,
                    lotNumber: trace?.LotNumber, serialNumber: trace?.SerialNumber, expiryDate: trace?.ExpiryDate,
                    traceBalanceId: trace?.Id, customerReturnId: result.Id, customerReturnLineId: line.Id,
                    customerReturnCogsAccountId: originalCogsAccountId,
                    customerReturnAssetAccountId: originalAssetAccountId);

                line.InventoryMovementId = movement.Id;
                line.UpdatedBy = actorId;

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
