using ApexERP.Application.Services;
using ApexERP.API.Authorization;
using ApexERP.Application.Security;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;

namespace ApexERP.API.Controllers
{
    public record CreateCrmLeadRequest(string Name, string? Email, string? Phone, string? CompanyName,
        string? Source, decimal ValueEstimate, string? Notes);
    public record CreateSalesOrderRequest(Guid CustomerId, DateTime OrderDate, List<SalesOrderLineRequest> Lines);
    public record ConvertToInvoiceRequest(Guid IncomeAccountId, Guid VatControlAccountId);
    public record FulfillSalesOrderRequest(Guid? WarehouseId, DateTime FulfillmentDate,
        string? RecipientName = null, string? SignedBy = null, DateTime? SignedAt = null,
        string? EvidenceReference = null);
    public record DeliveryNoteLineRequest(Guid SalesOrderLineId, decimal Quantity);
    public record CreateDeliveryNoteRequest(DateTime DispatchDate, Guid? WarehouseId, string? Carrier,
        string? VehicleReference, string RecipientName, string SignedBy, DateTime SignedAt,
        string EvidenceReference, List<DeliveryNoteLineRequest> Lines);
    public record CancelSalesOrderRequest(string Reason);
    public record CancelDeliveryNoteRequest(string Reason);
    public record DeliveryNoteTraceSelection(Guid DeliveryNoteLineId, Guid TraceBalanceId, decimal Quantity);
    public record PostDeliveryNoteRequest(List<DeliveryNoteTraceSelection>? TraceSelections = null);
    public record SalesQuoteLineRequest(Guid InventoryItemId, decimal Quantity, decimal UnitPrice);
    public record CreateSalesQuoteRequest(Guid CustomerId, DateTime QuoteDate, DateTime ValidUntil,
        List<SalesQuoteLineRequest> Lines, string? Notes);
    public record ReviseSalesQuoteRequest(DateTime ValidUntil, List<SalesQuoteLineRequest> Lines, string? Notes);
    public record SalesQuoteLineSnapshot(Guid InventoryItemId, string Sku, string Description,
        decimal Quantity, decimal UnitPrice, decimal LineTotal);
    public record SalesQuoteVersionSnapshot(int Version, DateTime CreatedAtUtc, DateTime ValidUntil,
        string Currency, string? Notes, List<SalesQuoteLineSnapshot> Lines);
    public record SalesQuoteDecisionRequest(string Reason);

    [Route("api/v1/crm")]
    public class CrmController : ApiControllerBase
    {
        private readonly ApexErpDbContext _db;
        private readonly CrmService _crm;
        private readonly AuditService _audit;
        private readonly InventoryService? _inventory;

        public CrmController(ApexErpDbContext db, CrmService crm, AuditService audit,
            InventoryService? inventory = null)
        {
            _db = db;
            _crm = crm;
            _audit = audit;
            _inventory = inventory;
        }

        [HttpGet("leads")]
        public async Task<IActionResult> GetLeads() => Ok(await _db.CrmLeads.Where(l => l.CompanyId == CompanyId).ToListAsync());

        [HttpPost("leads")]
        public async Task<IActionResult> CreateLead([FromBody] CreateCrmLeadRequest request)
        {
            if (string.IsNullOrWhiteSpace(request.Name) || request.ValueEstimate < 0m)
                return BadRequest(new { error = "A lead name and non-negative value estimate are required." });

            // Accept only prospect data. Status, assignment, identity and tenant scope are
            // controlled by the server and cannot be mass-assigned from the request body.
            var lead = new CrmLead
            {
                CompanyId = CompanyId,
                Name = request.Name.Trim(),
                Email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim(),
                Phone = string.IsNullOrWhiteSpace(request.Phone) ? null : request.Phone.Trim(),
                CompanyName = string.IsNullOrWhiteSpace(request.CompanyName) ? null : request.CompanyName.Trim(),
                Source = string.IsNullOrWhiteSpace(request.Source) ? null : request.Source.Trim(),
                ValueEstimate = request.ValueEstimate,
                Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(),
                Status = LeadStatus.New
            };
            _db.CrmLeads.Add(lead);
            _audit.Record(CompanyId, UserId, "CRM.LeadCreated", "CRM", nameof(CrmLead),
                lead.Id, null, new { lead.Name, lead.Email, lead.CompanyName, lead.Source, lead.ValueEstimate });
            await _db.SaveChangesAsync();
            return Ok(lead);
        }

        [HttpPost("leads/{id}/status")]
        public async Task<IActionResult> UpdateLeadStatus(Guid id, [FromBody] LeadStatus status,
            CancellationToken ct)
        {
            if (!Enum.IsDefined(status))
                return BadRequest(new { error = "The requested lead status is not recognised." });

            try
            {
                var lead = await _db.InTransactionAsync(async token =>
                {
                    // Serialize lead progression across API instances and keep the status
                    // change and its audit event in the same transaction.
                    await _db.AcquireTransactionLockAsync($"crm:lead-status:{CompanyId:N}:{id:N}", token);
                    var existing = await _db.CrmLeads.FirstOrDefaultAsync(l =>
                        l.Id == id && l.CompanyId == CompanyId, token);
                    if (existing == null) return null;

                    var previousStatus = existing.Status;
                    var updated = await _crm.ConvertLeadStatusAsync(CompanyId, id, status, token);
                    if (updated.Status != previousStatus)
                    {
                        _audit.Record(CompanyId, UserId, "CRM.LeadStatusChanged", "CRM", nameof(CrmLead),
                            updated.Id, new { status = previousStatus }, new { status = updated.Status });
                        await _db.SaveChangesAsync(token);
                    }
                    return updated;
                }, ct);

                return lead == null ? NotFound(new { error = "Lead not found." }) : Ok(lead);
            }
            catch (InvalidOperationException ex)
            {
                return Conflict(new { error = ex.Message });
            }
        }

        [HttpGet("sales-quotes")]
        public async Task<IActionResult> GetSalesQuotes(CancellationToken ct)
        {
            var quotes = await _db.SalesQuotes.AsNoTracking()
                .Where(q => q.CompanyId == CompanyId)
                .OrderByDescending(q => q.QuoteDate)
                .ToListAsync(ct);
            return Ok(quotes);
        }

        [HttpPost("sales-quotes")]
        public async Task<IActionResult> CreateSalesQuote([FromBody] CreateSalesQuoteRequest request,
            CancellationToken ct)
        {
            if (request.CustomerId == Guid.Empty || request.QuoteDate == default ||
                request.ValidUntil.Date < request.QuoteDate.Date || request.Lines == null ||
                request.Lines.Count == 0 ||
                request.Lines.Any(x => x.InventoryItemId == Guid.Empty || x.Quantity <= 0m || x.UnitPrice < 0m))
                return BadRequest(new { error = "A customer, valid date range and at least one valid quote line are required." });

            var quoteDateUtc = DateTime.SpecifyKind(request.QuoteDate.Date, DateTimeKind.Utc);
            var validUntilUtc = DateTime.SpecifyKind(request.ValidUntil.Date, DateTimeKind.Utc);
            try
            {
                var quote = await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireTransactionLockAsync($"crm:sales-quote-create:{CompanyId:N}", token);
                    var customer = await _db.Customers.FirstOrDefaultAsync(x => x.Id == request.CustomerId &&
                        x.CompanyId == CompanyId && x.IsActive, token)
                        ?? throw new InvalidOperationException("The quote customer must be active and belong to this company.");
                    var quoteCurrency = customer.Currency.Trim().ToUpperInvariant();
                    if (quoteCurrency.Length != 3 || quoteCurrency.Any(c => c < 'A' || c > 'Z'))
                        throw new InvalidOperationException("The customer must have a valid three-letter transaction currency.");
                    var itemIds = request.Lines.Select(x => x.InventoryItemId).Distinct().ToList();
                    var items = await _db.InventoryItems.Where(x => itemIds.Contains(x.Id) &&
                        x.CompanyId == CompanyId && x.IsActive).ToDictionaryAsync(x => x.Id, token);
                    if (items.Count != itemIds.Count)
                        throw new InvalidOperationException("Every quoted item must be active and belong to this company.");

                    var prefix = $"QT-{DateTime.UtcNow:yyyy}-";
                    await _db.TryAcquireTransactionLockAsync($"docno:{CompanyId:N}:{prefix}", token);
                    var count = await _db.SalesQuotes.IgnoreQueryFilters()
                        .CountAsync(x => x.CompanyId == CompanyId && x.QuoteNo.StartsWith(prefix), token);
                    var lines = request.Lines.Select(x =>
                    {
                        var item = items[x.InventoryItemId];
                        return new SalesQuoteLineSnapshot(item.Id, item.Sku, item.Name, x.Quantity,
                            x.UnitPrice, Math.Round(x.Quantity * x.UnitPrice, 6));
                    }).ToList();
                    var snapshot = new SalesQuoteVersionSnapshot(1, DateTime.UtcNow, validUntilUtc,
                        quoteCurrency, string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(), lines);
                    var created = new SalesQuote
                    {
                        CompanyId = CompanyId,
                        QuoteNo = $"{prefix}{count + 1:D5}",
                        CustomerId = request.CustomerId,
                        QuoteDate = quoteDateUtc,
                        ValidUntil = validUntilUtc,
                        CurrentVersion = 1,
                        Status = "Draft",
                        VersionsJson = JsonSerializer.Serialize(new[] { snapshot })
                    };
                    _db.SalesQuotes.Add(created);
                    _audit.Record(CompanyId, UserId, "CRM.SalesQuoteCreated", "CRM", nameof(SalesQuote),
                        created.Id, null, new { created.QuoteNo, created.CustomerId, created.CurrentVersion });
                    await _db.SaveChangesAsync(token);
                    return created;
                }, ct);
                return Ok(quote);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("sales-quotes/{id}/revise")]
        public async Task<IActionResult> ReviseSalesQuote(Guid id, [FromBody] ReviseSalesQuoteRequest request,
            CancellationToken ct)
        {
            if (request.Lines == null || request.Lines.Count == 0 ||
                request.Lines.Any(x => x.InventoryItemId == Guid.Empty || x.Quantity <= 0m || x.UnitPrice < 0m))
                return BadRequest(new { error = "A revised quote requires at least one valid line." });
            try
            {
                var quote = await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireTransactionLockAsync($"crm:sales-quote:{CompanyId:N}:{id:N}", token);
                    var current = await _db.SalesQuotes.FirstOrDefaultAsync(x =>
                        x.Id == id && x.CompanyId == CompanyId, token);
                    if (current == null) return null;
                    if (current.Status is not ("Draft" or "Rejected") || current.ConvertedSalesOrderId.HasValue)
                        throw new InvalidOperationException("Only an unconverted draft or rejected quote can be revised.");
                    var validUntilUtc = DateTime.SpecifyKind(request.ValidUntil.Date, DateTimeKind.Utc);
                    if (validUntilUtc.Date < current.QuoteDate.Date)
                        throw new InvalidOperationException("Quote expiry cannot precede the quote date.");
                    var customer = await _db.Customers.FirstOrDefaultAsync(x => x.Id == current.CustomerId &&
                        x.CompanyId == CompanyId && x.IsActive, token)
                        ?? throw new InvalidOperationException("The quote customer must remain active in this company.");
                    var quoteCurrency = customer.Currency.Trim().ToUpperInvariant();
                    if (quoteCurrency.Length != 3 || quoteCurrency.Any(c => c < 'A' || c > 'Z'))
                        throw new InvalidOperationException("The customer must have a valid three-letter transaction currency.");
                    var approvedCurrency = JsonSerializer.Deserialize<List<SalesQuoteVersionSnapshot>>(current.VersionsJson)?
                        .FirstOrDefault(x => x.Version == current.CurrentVersion)?.Currency;
                    if (string.IsNullOrWhiteSpace(approvedCurrency) ||
                        !string.Equals(approvedCurrency, quoteCurrency, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("The customer currency changed after this quote version was created; restore the original currency before revising, or create a new quote with the new currency.");
                    var itemIds = request.Lines.Select(x => x.InventoryItemId).Distinct().ToList();
                    var items = await _db.InventoryItems.Where(x => itemIds.Contains(x.Id) &&
                        x.CompanyId == CompanyId && x.IsActive).ToDictionaryAsync(x => x.Id, token);
                    if (items.Count != itemIds.Count)
                        throw new InvalidOperationException("Every revised quote item must be active and belong to this company.");
                    var history = JsonSerializer.Deserialize<List<SalesQuoteVersionSnapshot>>(current.VersionsJson)
                        ?? throw new InvalidOperationException("The quote version history is invalid.");
                    if (history.Count != current.CurrentVersion)
                        throw new InvalidOperationException("The quote version history does not reconcile to its version number.");
                    var nextVersion = current.CurrentVersion + 1;
                    var lines = request.Lines.Select(x =>
                    {
                        var item = items[x.InventoryItemId];
                        return new SalesQuoteLineSnapshot(item.Id, item.Sku, item.Name, x.Quantity,
                            x.UnitPrice, Math.Round(x.Quantity * x.UnitPrice, 6));
                    }).ToList();
                    history.Add(new SalesQuoteVersionSnapshot(nextVersion, DateTime.UtcNow, validUntilUtc,
                        quoteCurrency, string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(), lines));
                    current.CurrentVersion = nextVersion;
                    current.ValidUntil = validUntilUtc;
                    current.VersionsJson = JsonSerializer.Serialize(history);
                    current.Status = "Draft";
                    current.SubmittedAt = null;
                    current.ApprovedAt = null;
                    current.ApprovedBy = null;
                    current.DecisionReason = null;
                    _audit.Record(CompanyId, UserId, "CRM.SalesQuoteRevised", "CRM", nameof(SalesQuote),
                        current.Id, new { version = nextVersion - 1 }, new { version = nextVersion });
                    await _db.SaveChangesAsync(token);
                    return current;
                }, ct);
                return quote == null ? NotFound() : Ok(quote);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("sales-quotes/{id}/submit")]
        public async Task<IActionResult> SubmitSalesQuote(Guid id, CancellationToken ct)
        {
            try
            {
                var quote = await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireTransactionLockAsync($"crm:sales-quote:{CompanyId:N}:{id:N}", token);
                    var current = await _db.SalesQuotes.FirstOrDefaultAsync(x =>
                        x.Id == id && x.CompanyId == CompanyId, token);
                    if (current == null) return null;
                    if (current.Status != "Draft" || current.ConvertedSalesOrderId.HasValue)
                        throw new InvalidOperationException("Only an unconverted draft quote can be submitted.");
                    if (current.ValidUntil.Date < DateTime.UtcNow.Date)
                        throw new InvalidOperationException("An expired quote cannot be submitted for approval.");
                    current.Status = "PendingApproval";
                    current.SubmittedAt = DateTime.UtcNow;
                    _audit.Record(CompanyId, UserId, "CRM.SalesQuoteSubmitted", "CRM", nameof(SalesQuote),
                        current.Id, new { status = "Draft" }, new { status = current.Status, current.CurrentVersion });
                    await _db.SaveChangesAsync(token);
                    return current;
                }, ct);
                return quote == null ? NotFound() : Ok(quote);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("sales-quotes/{id}/approve")]
        [HasPermission(Permissions.CrmSalesQuotesApprove)]
        public async Task<IActionResult> ApproveSalesQuote(Guid id, CancellationToken ct)
        {
            try
            {
                var quote = await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireTransactionLockAsync($"crm:sales-quote:{CompanyId:N}:{id:N}", token);
                    var current = await _db.SalesQuotes.FirstOrDefaultAsync(x =>
                        x.Id == id && x.CompanyId == CompanyId, token);
                    if (current == null) return null;
                    if (current.Status != "PendingApproval")
                        throw new InvalidOperationException("Only a quote pending approval can be approved.");
                    if (current.CreatedBy == UserId)
                        throw new InvalidOperationException("The quote creator cannot approve their own quote.");
                    if (current.ValidUntil.Date < DateTime.UtcNow.Date)
                        throw new InvalidOperationException("An expired quote cannot be approved.");
                    current.Status = "Approved";
                    current.ApprovedBy = UserId;
                    current.ApprovedAt = DateTime.UtcNow;
                    current.DecisionReason = null;
                    _audit.Record(CompanyId, UserId, "CRM.SalesQuoteApproved", "CRM", nameof(SalesQuote),
                        current.Id, new { status = "PendingApproval" }, new { status = current.Status, current.CurrentVersion });
                    await _db.SaveChangesAsync(token);
                    return current;
                }, ct);
                return quote == null ? NotFound() : Ok(quote);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("sales-quotes/{id}/reject")]
        [HasPermission(Permissions.CrmSalesQuotesApprove)]
        public async Task<IActionResult> RejectSalesQuote(Guid id, [FromBody] SalesQuoteDecisionRequest request,
            CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(request.Reason))
                return BadRequest(new { error = "A rejection reason is required." });
            try
            {
                var quote = await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireTransactionLockAsync($"crm:sales-quote:{CompanyId:N}:{id:N}", token);
                    var current = await _db.SalesQuotes.FirstOrDefaultAsync(x =>
                        x.Id == id && x.CompanyId == CompanyId, token);
                    if (current == null) return null;
                    if (current.Status != "PendingApproval")
                        throw new InvalidOperationException("Only a quote pending approval can be rejected.");
                    if (current.CreatedBy == UserId)
                        throw new InvalidOperationException("The quote creator cannot reject their own quote.");
                    current.Status = "Rejected";
                    current.DecisionReason = request.Reason.Trim();
                    _audit.Record(CompanyId, UserId, "CRM.SalesQuoteRejected", "CRM", nameof(SalesQuote),
                        current.Id, new { status = "PendingApproval" },
                        new { status = current.Status, reason = current.DecisionReason, current.CurrentVersion });
                    await _db.SaveChangesAsync(token);
                    return current;
                }, ct);
                return quote == null ? NotFound() : Ok(quote);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("sales-quotes/{id}/convert")]
        public async Task<IActionResult> ConvertSalesQuote(Guid id, CancellationToken ct)
        {
            try
            {
                var order = await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireTransactionLockAsync($"crm:sales-quote:{CompanyId:N}:{id:N}", token);
                    var quote = await _db.SalesQuotes.FirstOrDefaultAsync(x =>
                        x.Id == id && x.CompanyId == CompanyId, token);
                    if (quote == null) return null;
                    if (quote.ConvertedSalesOrderId.HasValue)
                        return await _db.SalesOrders.Include(x => x.Lines).FirstOrDefaultAsync(x =>
                            x.Id == quote.ConvertedSalesOrderId.Value && x.CompanyId == CompanyId, token)
                            ?? throw new InvalidOperationException("The quote conversion link points to a missing sales order.");
                    if (quote.Status != "Approved")
                        throw new InvalidOperationException("Only an approved quote can be converted to a sales order.");
                    if (quote.ValidUntil.Date < DateTime.UtcNow.Date)
                        throw new InvalidOperationException("An expired quote cannot be converted.");
                    var history = JsonSerializer.Deserialize<List<SalesQuoteVersionSnapshot>>(quote.VersionsJson)
                        ?? throw new InvalidOperationException("The quote version history is invalid.");
                    var version = history.SingleOrDefault(x => x.Version == quote.CurrentVersion)
                        ?? throw new InvalidOperationException("The current quote version snapshot is missing.");
                    var customerCurrency = await _db.Customers.Where(x => x.Id == quote.CustomerId &&
                        x.CompanyId == CompanyId && x.IsActive).Select(x => x.Currency).SingleOrDefaultAsync(token)
                        ?? throw new InvalidOperationException("The quote customer must remain active in this company.");
                    if (!string.Equals(version.Currency, customerCurrency.Trim(), StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("The customer currency changed after this quote version was approved; revise and reapprove the quote before conversion.");
                    var lines = version.Lines.Select(x =>
                        new SalesOrderLineRequest(x.InventoryItemId, x.Quantity, x.UnitPrice)).ToList();
                    var created = await _crm.CreateSalesOrderAsync(CompanyId, quote.CustomerId,
                        quote.QuoteDate, lines, token);
                    quote.Status = "Converted";
                    quote.ConvertedSalesOrderId = created.Id;
                    _audit.Record(CompanyId, UserId, "CRM.SalesQuoteConverted", "CRM", nameof(SalesQuote),
                        quote.Id, new { quote.CurrentVersion }, new { salesOrderId = created.Id, quote.CurrentVersion });
                    await _db.SaveChangesAsync(token);
                    return created;
                }, ct);
                return order == null ? NotFound() : Ok(order);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpGet("sales-orders")]
        public async Task<IActionResult> GetSalesOrders() =>
            Ok(await _db.SalesOrders.Include(o => o.Lines).Where(o => o.CompanyId == CompanyId).OrderByDescending(o => o.OrderDate).ToListAsync());

        [HttpPost("sales-orders")]
        public async Task<IActionResult> CreateSalesOrder(CreateSalesOrderRequest req)
        {
            try
            {
                if (req.CustomerId == Guid.Empty || req.OrderDate == default || req.Lines == null || req.Lines.Count == 0)
                    return BadRequest(new { error = "A customer, order date and at least one order line are required." });
                var order = await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireTransactionLockAsync($"sales-order-create:{CompanyId:N}", token);
                    var created = await _crm.CreateSalesOrderAsync(CompanyId, req.CustomerId, req.OrderDate, req.Lines, token);
                    _audit.Record(CompanyId, UserId, "CRM.SalesOrderCreated", "CRM", nameof(SalesOrder),
                        created.Id, null, new { created.OrderNo, created.CustomerId, created.OrderDate, created.Total });
                    await _db.SaveChangesAsync(token);
                    return created;
                });
                return Ok(order);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("sales-orders/{id}/confirm")]
        public async Task<IActionResult> ConfirmSalesOrder(Guid id)
        {
            try
            {
                var order = await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireTransactionLockAsync($"sales-order-state:{CompanyId:N}:{id:N}", token);
                    var current = await _db.SalesOrders.Include(o => o.Lines)
                        .FirstOrDefaultAsync(o => o.Id == id && o.CompanyId == CompanyId, token);
                    if (current == null) return null;
                    if (current.Status != SalesOrderStatus.Draft)
                        throw new InvalidOperationException("Only draft sales orders can be confirmed.");
                    if (current.Lines.Count == 0)
                        throw new InvalidOperationException("A sales order without item lines cannot be confirmed.");
                    if (!await _db.Customers.AnyAsync(customer =>
                        customer.Id == current.CustomerId && customer.CompanyId == CompanyId && customer.IsActive, token))
                        throw new InvalidOperationException("The sales-order customer must remain active in this company at confirmation.");
                    var itemIds = current.Lines.Select(line => line.InventoryItemId).Distinct().OrderBy(itemId => itemId).ToList();
                    foreach (var itemId in itemIds)
                        await _db.AcquireTransactionLockAsync($"inventory:item:{CompanyId:N}:{itemId:N}", token);
                    var items = await _db.InventoryItems.Where(item =>
                        item.CompanyId == CompanyId && item.IsActive && itemIds.Contains(item.Id))
                        .ToDictionaryAsync(item => item.Id, token);
                    if (items.Count != itemIds.Count)
                        throw new InvalidOperationException("Every reserved sales-order item must remain active in this company.");
                    var dispatched = await (from line in _db.DeliveryNoteLines
                        join note in _db.DeliveryNotes on line.DeliveryNoteId equals note.Id
                        where note.CompanyId == CompanyId && note.Status == "Posted" &&
                            itemIds.Contains(line.InventoryItemId)
                        group line by line.SalesOrderLineId into grouped
                        select new { LineId = grouped.Key, Quantity = grouped.Sum(x => x.Quantity) })
                        .ToDictionaryAsync(x => x.LineId, x => x.Quantity, token);
                    var reserved = await (from line in _db.SalesOrderLines
                        join order in _db.SalesOrders on line.SalesOrderId equals order.Id
                        where itemIds.Contains(line.InventoryItemId) && order.CompanyId == CompanyId &&
                            (order.Status == SalesOrderStatus.Confirmed || order.Status == SalesOrderStatus.Invoiced)
                        select new { line.Id, line.InventoryItemId, line.Quantity }).ToListAsync(token);
                    var reservedByItem = reserved.GroupBy(x => x.InventoryItemId)
                        .ToDictionary(g => g.Key, g => g.Sum(x =>
                            Math.Max(0m, x.Quantity - dispatched.GetValueOrDefault(x.Id))));
                    var traceBalances = await _db.InventoryLotBalances.Where(x =>
                        x.CompanyId == CompanyId && itemIds.Contains(x.InventoryItemId) && x.QuantityOnHand > 0m)
                        .ToListAsync(token);
                    foreach (var requested in current.Lines.GroupBy(line => line.InventoryItemId))
                    {
                        var item = items[requested.Key];
                        var itemTraceBalances = traceBalances.Where(x => x.InventoryItemId == requested.Key).ToList();
                        var requiresTraceability = item.RequiresLotTracking || item.RequiresSerialTracking || item.RequiresExpiryTracking;
                        if (requiresTraceability && Math.Abs(itemTraceBalances.Sum(x => x.QuantityOnHand) - item.QuantityOnHand) > 0.000001m)
                            throw new InvalidOperationException($"Traceability balances do not reconcile to company stock for {item.Sku}; correct the lot/serial ledger before confirming reservations.");
                        var quarantinedQuantity = itemTraceBalances.Where(x => x.IsQuarantined).Sum(x => x.QuantityOnHand);
                        var expiredOrUnclassifiedQuantity = item.RequiresExpiryTracking
                            ? itemTraceBalances.Where(x => !x.IsQuarantined &&
                                (!x.ExpiryDate.HasValue || x.ExpiryDate.Value.Date < DateTime.UtcNow.Date))
                                .Sum(x => x.QuantityOnHand)
                            : 0m;
                        if (quarantinedQuantity + expiredOrUnclassifiedQuantity > item.QuantityOnHand + 0.000001m)
                            throw new InvalidOperationException($"Quarantined or expired stock exceeds the recorded balance for {item.Sku}; reconcile inventory before confirming reservations.");
                        var alreadyReserved = reservedByItem.TryGetValue(requested.Key, out var quantity)
                            ? quantity : 0m;
                        var available = item.QuantityOnHand - quarantinedQuantity -
                            expiredOrUnclassifiedQuantity - alreadyReserved;
                        var requestedQuantity = requested.Sum(line => line.Quantity);
                        if (requestedQuantity > available)
                            throw new InvalidOperationException($"Insufficient eligible unreserved stock for {item.Sku}: on hand {item.QuantityOnHand}, quarantined {quarantinedQuantity}, expired/unclassified {expiredOrUnclassifiedQuantity}, already reserved {alreadyReserved}, requested {requestedQuantity}.");
                    }
                    var previousStatus = current.Status;
                    current.Status = SalesOrderStatus.Confirmed;
                    _audit.Record(CompanyId, UserId, "CRM.SalesOrderConfirmed", "CRM", nameof(SalesOrder),
                        current.Id, new { status = previousStatus }, new { status = current.Status });
                    await _db.SaveChangesAsync(token);
                    return current;
                });
                return order == null ? NotFound() : Ok(order);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpGet("sales-orders/{id}/delivery-notes")]
        public async Task<IActionResult> GetDeliveryNotes(Guid id)
        {
            if (!await _db.SalesOrders.AnyAsync(x => x.Id == id && x.CompanyId == CompanyId))
                return NotFound();
            return Ok(await _db.DeliveryNotes.Include(x => x.Lines)
                .Where(x => x.CompanyId == CompanyId && x.SalesOrderId == id)
                .OrderByDescending(x => x.DispatchDate).ToListAsync());
        }

        [HttpPost("sales-orders/{id}/delivery-notes")]
        public async Task<IActionResult> CreateDeliveryNote(Guid id, CreateDeliveryNoteRequest req,
            CancellationToken ct)
        {
            try
            {
                var note = await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireTransactionLockAsync($"sales-order-state:{CompanyId:N}:{id:N}", token);
                    var order = await _db.SalesOrders.Include(x => x.Lines)
                        .FirstOrDefaultAsync(x => x.Id == id && x.CompanyId == CompanyId, token);
                    if (order == null) return null;
                    if (order.Status is not (SalesOrderStatus.Confirmed or SalesOrderStatus.Invoiced))
                        throw new InvalidOperationException("Delivery notes require a confirmed or invoiced sales order.");
                    if (req.DispatchDate == default || req.DispatchDate.Date < order.OrderDate.Date ||
                        req.Lines == null || req.Lines.Count == 0)
                        throw new InvalidOperationException("A valid dispatch date and at least one dispatch line are required.");
                    if (req.WarehouseId.HasValue && !await _db.Warehouses.AnyAsync(x =>
                        x.Id == req.WarehouseId.Value && x.CompanyId == CompanyId && x.IsActive, token))
                        throw new InvalidOperationException("The selected dispatch warehouse must be active in this company.");
                    var orderLines = order.Lines.ToDictionary(x => x.Id);
                    if (req.Lines.Any(x => x.SalesOrderLineId == Guid.Empty || x.Quantity <= 0m ||
                        !orderLines.ContainsKey(x.SalesOrderLineId)) ||
                        req.Lines.Select(x => x.SalesOrderLineId).Distinct().Count() != req.Lines.Count)
                        throw new InvalidOperationException("Each delivery-note line must identify one distinct sales-order line and a positive quantity.");
                    var note = new DeliveryNote
                    {
                        CompanyId = CompanyId, SalesOrderId = order.Id,
                        NoteNumber = $"DN-{Guid.NewGuid():N}",
                        DispatchDate = req.DispatchDate.Date, WarehouseId = req.WarehouseId,
                        Carrier = string.IsNullOrWhiteSpace(req.Carrier) ? null : req.Carrier.Trim(),
                        VehicleReference = string.IsNullOrWhiteSpace(req.VehicleReference) ? null : req.VehicleReference.Trim(),
                        RecipientName = req.RecipientName?.Trim() ?? string.Empty,
                        SignedBy = req.SignedBy?.Trim(), SignedAt = req.SignedAt,
                        EvidenceReference = req.EvidenceReference?.Trim()
                    };
                    foreach (var line in req.Lines)
                    {
                        var orderLine = orderLines[line.SalesOrderLineId];
                        note.Lines.Add(new DeliveryNoteLine
                        {
                            CompanyId = CompanyId, SalesOrderLineId = orderLine.Id,
                            InventoryItemId = orderLine.InventoryItemId, Quantity = line.Quantity
                        });
                    }
                    _db.DeliveryNotes.Add(note);
                    await _db.SaveChangesAsync(token);
                    _audit.Record(CompanyId, UserId, "CRM.DeliveryNoteCreated", "CRM",
                        nameof(DeliveryNote), note.Id, null, new { note.NoteNumber, note.SalesOrderId, lineCount = note.Lines.Count });
                    await _db.SaveChangesAsync(token);
                    return note;
                }, ct);
                return note == null ? NotFound() : Ok(note);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpGet("delivery-notes/{id}/trace-balances")]
        public async Task<IActionResult> GetDeliveryNoteTraceBalances(Guid id, CancellationToken ct)
        {
            var note = await _db.DeliveryNotes.Include(x => x.Lines)
                .FirstOrDefaultAsync(x => x.Id == id && x.CompanyId == CompanyId, ct);
            if (note == null) return NotFound();
            if (note.Status != "Draft")
                return Conflict(new { error = "Trace allocations are available only while the delivery note is a draft." });

            var itemIds = note.Lines.Select(x => x.InventoryItemId).Distinct().ToList();
            var items = await _db.InventoryItems.Where(x => x.CompanyId == CompanyId && itemIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, ct);
            var balances = await _db.InventoryLotBalances.AsNoTracking().Where(x =>
                x.CompanyId == CompanyId && itemIds.Contains(x.InventoryItemId) &&
                x.WarehouseId == note.WarehouseId && x.QuantityOnHand > 0m && !x.IsQuarantined &&
                (!x.ExpiryDate.HasValue || x.ExpiryDate.Value.Date >= note.DispatchDate.Date))
                .OrderBy(x => x.ExpiryDate).ThenBy(x => x.CreatedAt).ThenBy(x => x.Id)
                .ToListAsync(ct);
            return Ok(note.Lines.Select(line =>
            {
                var item = items[line.InventoryItemId];
                var required = item.RequiresLotTracking || item.RequiresSerialTracking || item.RequiresExpiryTracking;
                return new
                {
                    deliveryNoteLineId = line.Id,
                    itemId = item.Id,
                    sku = item.Sku,
                    itemName = item.Name,
                    required,
                    quantity = line.Quantity,
                    balances = balances.Where(x => x.InventoryItemId == item.Id && (!item.RequiresExpiryTracking || x.ExpiryDate.HasValue)).Select(x => new
                    {
                        id = x.Id, x.LotNumber, x.SerialNumber, x.ExpiryDate,
                        quantityOnHand = x.QuantityOnHand, x.UnitCost
                    }).ToList()
                };
            }));
        }

        [HttpPost("delivery-notes/{id}/post")]
        public async Task<IActionResult> PostDeliveryNote(Guid id, [FromBody] PostDeliveryNoteRequest? request, CancellationToken ct)
        {
            if (_inventory == null)
                return StatusCode(503, new { error = "Inventory dispatch posting is not configured." });
            try
            {
                var note = await _db.InTransactionAsync(async token =>
                {
                    var initial = await _db.DeliveryNotes.FirstOrDefaultAsync(x =>
                        x.Id == id && x.CompanyId == CompanyId, token);
                    if (initial == null) return null;
                    await _db.AcquireTransactionLockAsync($"sales-order-state:{CompanyId:N}:{initial.SalesOrderId:N}", token);
                    await _db.AcquireTransactionLockAsync($"delivery-note:{CompanyId:N}:{id:N}", token);
                    var current = await _db.DeliveryNotes.Include(x => x.Lines)
                        .FirstOrDefaultAsync(x => x.Id == id && x.CompanyId == CompanyId, token);
                    if (current == null) return null;
                    if (current.Status == "Posted") return current;
                    if (current.Status != "Draft")
                        throw new InvalidOperationException("Only a draft delivery note can be posted.");
                    if (string.IsNullOrWhiteSpace(current.RecipientName) || current.RecipientName.Length > 200 ||
                        string.IsNullOrWhiteSpace(current.SignedBy) || current.SignedBy.Length > 200 ||
                        !current.SignedAt.HasValue || current.SignedAt.Value > DateTime.UtcNow.AddMinutes(5) ||
                        current.SignedAt.Value.Date < current.DispatchDate.Date ||
                        string.IsNullOrWhiteSpace(current.EvidenceReference) || current.EvidenceReference.Length > 500)
                        throw new InvalidOperationException("Posting requires recipient, signatory, valid sign-off time and a durable signed-delivery evidence reference.");
                    var order = await _db.SalesOrders.Include(x => x.Lines)
                        .FirstOrDefaultAsync(x => x.Id == current.SalesOrderId && x.CompanyId == CompanyId, token)
                        ?? throw new InvalidOperationException("The source sales order no longer exists in this company.");
                    if (order.Status is not (SalesOrderStatus.Confirmed or SalesOrderStatus.Invoiced))
                        throw new InvalidOperationException("The source sales order is not open for dispatch.");
                    if (!await _db.Customers.AnyAsync(x => x.Id == order.CustomerId &&
                        x.CompanyId == CompanyId && x.IsActive, token))
                        throw new InvalidOperationException("The sales-order customer must remain active when the delivery note is posted.");
                    foreach (var itemId in current.Lines.Select(x => x.InventoryItemId).Distinct().OrderBy(x => x))
                        await _db.AcquireTransactionLockAsync($"inventory:item:{CompanyId:N}:{itemId:N}", token);
                    var traceSelections = request?.TraceSelections ?? new List<DeliveryNoteTraceSelection>();
                    if (traceSelections.Any(x => x.DeliveryNoteLineId == Guid.Empty || x.TraceBalanceId == Guid.Empty || x.Quantity <= 0m) ||
                        traceSelections.GroupBy(x => new { x.DeliveryNoteLineId, x.TraceBalanceId }).Any(g => g.Count() > 1) ||
                        traceSelections.Any(x => current.Lines.All(line => line.Id != x.DeliveryNoteLineId)))
                        throw new InvalidOperationException("Trace allocations must identify valid delivery-note lines and distinct positive-quantity trace balances.");
                    var traceByLine = traceSelections.GroupBy(x => x.DeliveryNoteLineId)
                        .ToDictionary(g => g.Key, g => g.ToList());
                    foreach (var line in current.Lines.OrderBy(x => x.SalesOrderLineId))
                    {
                        var orderLine = order.Lines.SingleOrDefault(x => x.Id == line.SalesOrderLineId &&
                            x.InventoryItemId == line.InventoryItemId)
                            ?? throw new InvalidOperationException("A delivery-note line no longer matches its source sales-order line.");
                        var priorLineIds = await _db.DeliveryNoteLines.Where(x =>
                            x.CompanyId == CompanyId && x.SalesOrderLineId == orderLine.Id &&
                            x.DeliveryNoteId != current.Id).Select(x => x.Id).ToListAsync(token);
                        var alreadyDispatched = priorLineIds.Count == 0 ? 0m :
                            await _db.InventoryMovements.Where(x => x.CompanyId == CompanyId &&
                                x.MovementType == MovementType.Sale && priorLineIds.Contains(x.DeliveryNoteLineId!.Value))
                                .SumAsync(x => (decimal?)(-x.Quantity), token) ?? 0m;
                        if (alreadyDispatched + line.Quantity > orderLine.Quantity)
                            throw new InvalidOperationException($"Delivery quantity exceeds the remaining quantity for sales-order line {orderLine.Id}.");
                        var item = await _db.InventoryItems.FirstAsync(x =>
                            x.Id == line.InventoryItemId && x.CompanyId == CompanyId, token);
                        var requiresTrace = item.RequiresLotTracking || item.RequiresSerialTracking || item.RequiresExpiryTracking;
                        var lineAllocations = traceByLine.GetValueOrDefault(line.Id) ?? new List<DeliveryNoteTraceSelection>();
                        if (!requiresTrace && lineAllocations.Count > 0)
                            throw new InvalidOperationException($"Untracked item {item.Sku} cannot receive trace allocations.");
                        if (requiresTrace && (lineAllocations.Count == 0 ||
                            Math.Abs(lineAllocations.Sum(x => x.Quantity) - line.Quantity) > 0.000001m))
                            throw new InvalidOperationException($"Trace allocations for {item.Sku} must total exactly the delivery-note line quantity.");
                        if (item.RequiresSerialTracking && lineAllocations.Any(x => x.Quantity != 1m))
                            throw new InvalidOperationException($"Serial-tracked item {item.Sku} must be allocated one unit per serial number.");
                        var issueAllocations = requiresTrace ? lineAllocations : new List<DeliveryNoteTraceSelection>
                        {
                            new(line.Id, Guid.Empty, line.Quantity)
                        };
                        foreach (var allocation in issueAllocations)
                        {
                            var selectedTraceId = allocation.TraceBalanceId;
                            var selectedTrace = selectedTraceId == Guid.Empty ? null :
                                await _db.InventoryLotBalances.FirstOrDefaultAsync(x =>
                                    x.Id == selectedTraceId && x.CompanyId == CompanyId &&
                                    x.InventoryItemId == line.InventoryItemId && x.WarehouseId == current.WarehouseId &&
                                    x.QuantityOnHand >= allocation.Quantity && !x.IsQuarantined &&
                                    (!x.ExpiryDate.HasValue || x.ExpiryDate.Value.Date >= current.DispatchDate.Date) &&
                                    (!item.RequiresExpiryTracking || x.ExpiryDate.HasValue), token);
                            if (requiresTrace && selectedTrace == null)
                                throw new InvalidOperationException($"The selected lot/serial balance for {item.Sku} is unavailable, quarantined, expired, or insufficient.");
                            var traceReference = selectedTraceId == Guid.Empty ? "" : $"|TRACE:{selectedTraceId:N}";
                            var movement = await _inventory.IssueAsync(CompanyId, line.InventoryItemId,
                                current.WarehouseId, allocation.Quantity, current.DispatchDate, MovementType.Sale,
                                $"DN-{current.Id:N}-{line.Id:N}{traceReference}", null, token, salesOrderId: order.Id,
                                lotNumber: selectedTrace?.LotNumber, serialNumber: selectedTrace?.SerialNumber,
                                traceBalanceId: selectedTraceId == Guid.Empty ? null : selectedTraceId,
                                deliveryNoteId: current.Id, deliveryNoteLineId: line.Id);
                            line.InventoryMovementId ??= movement.Id;
                        }
                    }
                    // Persist every source movement link before the database posting trigger
                    // validates the header's transition to Posted.
                    await _db.SaveChangesAsync(token);
                    current.Status = "Posted";
                    current.PostedBy = UserId;
                    current.PostedAt = DateTime.UtcNow;
                    var allDispatched = true;
                    foreach (var orderLine in order.Lines)
                    {
                        var noteLineIds = await _db.DeliveryNoteLines.Where(x =>
                            x.CompanyId == CompanyId && x.SalesOrderLineId == orderLine.Id)
                            .Select(x => x.Id).ToListAsync(token);
                        var dispatched = noteLineIds.Count == 0 ? 0m :
                            await _db.InventoryMovements.Where(x => x.CompanyId == CompanyId &&
                                x.MovementType == MovementType.Sale && noteLineIds.Contains(x.DeliveryNoteLineId!.Value))
                                .SumAsync(x => (decimal?)(-x.Quantity), token) ?? 0m;
                        if (dispatched < orderLine.Quantity) allDispatched = false;
                    }
                    if (allDispatched) order.Status = SalesOrderStatus.Fulfilled;
                    _audit.Record(CompanyId, UserId, "CRM.DeliveryNotePosted", "CRM",
                        nameof(DeliveryNote), current.Id, new { status = "Draft" },
                        new { status = current.Status, current.SalesOrderId, current.DispatchDate,
                            current.WarehouseId, current.RecipientName, current.SignedBy,
                            current.SignedAt, current.EvidenceReference, orderStatus = order.Status,
                            traceSelections = traceSelections.Select(x => new { x.DeliveryNoteLineId, x.TraceBalanceId, x.Quantity }) });
                    await _db.SaveChangesAsync(token);
                    return current;
                }, ct);
                return note == null ? NotFound() : Ok(note);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("delivery-notes/{id}/cancel")]
        public async Task<IActionResult> CancelDeliveryNote(Guid id, [FromBody] CancelDeliveryNoteRequest req,
            CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(req.Reason) || req.Reason.Trim().Length > 1000)
                return BadRequest(new { error = "A cancellation reason of 1–1000 characters is required." });

            try
            {
                var note = await _db.InTransactionAsync(async token =>
                {
                    var initial = await _db.DeliveryNotes.AsNoTracking().FirstOrDefaultAsync(x =>
                        x.Id == id && x.CompanyId == CompanyId, token);
                    if (initial == null) return null;

                    await _db.AcquireTransactionLockAsync(
                        $"sales-order-state:{CompanyId:N}:{initial.SalesOrderId:N}", token);
                    await _db.AcquireTransactionLockAsync($"delivery-note:{CompanyId:N}:{id:N}", token);

                    var current = await _db.DeliveryNotes.Include(x => x.Lines)
                        .FirstOrDefaultAsync(x => x.Id == id && x.CompanyId == CompanyId, token);
                    if (current == null) return null;
                    if (current.Status == "Cancelled") return current;
                    if (current.Status != "Draft")
                        throw new InvalidOperationException(
                            "Only draft delivery notes can be cancelled. Posted dispatches require a controlled customer-return process.");

                    var movementExists = await _db.InventoryMovements.AnyAsync(x =>
                        x.CompanyId == CompanyId && x.DeliveryNoteId == current.Id, token);
                    if (movementExists)
                        throw new InvalidOperationException(
                            "A delivery note with posted inventory movements cannot be cancelled.");

                    current.Status = "Cancelled";
                    _audit.Record(CompanyId, UserId, "CRM.DeliveryNoteCancelled", "CRM",
                        nameof(DeliveryNote), current.Id, new { status = "Draft" },
                        new { status = current.Status, reason = req.Reason.Trim(), current.SalesOrderId });
                    await _db.SaveChangesAsync(token);
                    return current;
                }, ct);

                return note == null ? NotFound() : Ok(note);
            }
            catch (InvalidOperationException ex)
            {
                return Conflict(new { error = ex.Message });
            }
        }

        [HttpPost("sales-orders/{id}/fulfill")]
        public async Task<IActionResult> FulfillSalesOrder(Guid id, FulfillSalesOrderRequest req,
            CancellationToken ct)
        {
            if (_inventory == null)
                return StatusCode(503, new { error = "Inventory fulfilment is not configured." });
            if (req.FulfillmentDate == default || string.IsNullOrWhiteSpace(req.RecipientName) ||
                string.IsNullOrWhiteSpace(req.SignedBy) || !req.SignedAt.HasValue ||
                string.IsNullOrWhiteSpace(req.EvidenceReference))
                return BadRequest(new { error = "Fulfilment requires a valid date, recipient, signatory, sign-off timestamp and durable signed-delivery evidence reference. Use the delivery-note workflow for partial dispatches." });

            try
            {
                var order = await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireTransactionLockAsync($"sales-order-state:{CompanyId:N}:{id:N}", token);
                    var current = await _db.SalesOrders.Include(x => x.Lines)
                        .FirstOrDefaultAsync(x => x.Id == id && x.CompanyId == CompanyId, token);
                    if (current == null) return null;
                    if (current.Status == SalesOrderStatus.Fulfilled) return current;
                    if (current.Status is not (SalesOrderStatus.Confirmed or SalesOrderStatus.Invoiced))
                        throw new InvalidOperationException("Only confirmed or invoiced sales orders can be fulfilled.");
                    if (!await _db.Customers.AnyAsync(customer =>
                        customer.Id == current.CustomerId && customer.CompanyId == CompanyId && customer.IsActive, token))
                        throw new InvalidOperationException("The sales-order customer must remain active in this company at fulfilment.");
                    if (req.FulfillmentDate.Date < current.OrderDate.Date ||
                        req.SignedAt.Value > DateTime.UtcNow.AddMinutes(5) ||
                        req.SignedAt.Value.Date < req.FulfillmentDate.Date ||
                        req.RecipientName.Trim().Length > 200 || req.SignedBy.Trim().Length > 200 ||
                        req.EvidenceReference.Trim().Length > 500)
                        throw new InvalidOperationException("Fulfilment dates or signed-delivery evidence details are invalid.");
                    if (req.WarehouseId.HasValue && !await _db.Warehouses.AnyAsync(x =>
                        x.Id == req.WarehouseId.Value && x.CompanyId == CompanyId && x.IsActive, token))
                        throw new InvalidOperationException("The selected fulfilment warehouse must be active in this company.");
                    if (current.Lines.Count == 0)
                        throw new InvalidOperationException("A sales order without item lines cannot be fulfilled.");
                    var orderItemIds = current.Lines.Select(line => line.InventoryItemId).Distinct().ToList();
                    var trackedItems = await _db.InventoryItems.Where(x =>
                        x.CompanyId == CompanyId && orderItemIds.Contains(x.Id) &&
                        (x.RequiresLotTracking || x.RequiresSerialTracking || x.RequiresExpiryTracking))
                        .Select(x => x.Sku).ToListAsync(token);
                    if (trackedItems.Count > 0)
                        throw new InvalidOperationException($"Exact lot/serial allocation is required for {string.Join(", ", trackedItems)}. Create a delivery note and use its Allocate & post workflow.");

                    foreach (var itemId in current.Lines.Select(x => x.InventoryItemId).Distinct().OrderBy(x => x))
                        await _db.AcquireTransactionLockAsync($"inventory:item:{CompanyId:N}:{itemId:N}", token);

                    var remainingLines = new List<(SalesOrderLine OrderLine, decimal Quantity)>();
                    foreach (var orderLine in current.Lines.OrderBy(x => x.Id))
                    {
                        var dispatched = await (
                            from deliveryLine in _db.DeliveryNoteLines
                            join movement in _db.InventoryMovements
                                on (Guid?)deliveryLine.Id equals movement.DeliveryNoteLineId
                            join deliveryHeader in _db.DeliveryNotes
                                on deliveryLine.DeliveryNoteId equals deliveryHeader.Id
                            where deliveryLine.CompanyId == CompanyId &&
                                deliveryLine.SalesOrderLineId == orderLine.Id &&
                                deliveryHeader.CompanyId == CompanyId && deliveryHeader.Status == "Posted" &&
                                movement.CompanyId == CompanyId && movement.MovementType == MovementType.Sale
                            select (decimal?)(-movement.Quantity)).SumAsync(token) ?? 0m;
                        var remaining = orderLine.Quantity - dispatched;
                        if (remaining < 0m)
                            throw new InvalidOperationException("Existing delivery-note movements exceed the sales-order line quantity; reconcile dispatch before retrying.");
                        if (remaining > 0m) remainingLines.Add((orderLine, remaining));
                    }

                    if (remainingLines.Count == 0)
                    {
                        current.Status = SalesOrderStatus.Fulfilled;
                        await _db.SaveChangesAsync(token);
                        return current;
                    }

                    var note = new DeliveryNote
                    {
                        CompanyId = CompanyId, SalesOrderId = current.Id,
                        NoteNumber = $"DN-{Guid.NewGuid():N}",
                        DispatchDate = req.FulfillmentDate.Date, WarehouseId = req.WarehouseId,
                        Status = "Draft", RecipientName = req.RecipientName.Trim(),
                        SignedBy = req.SignedBy.Trim(), SignedAt = req.SignedAt.Value,
                        EvidenceReference = req.EvidenceReference.Trim()
                    };
                    foreach (var remaining in remainingLines)
                        note.Lines.Add(new DeliveryNoteLine
                        {
                            CompanyId = CompanyId, SalesOrderLineId = remaining.OrderLine.Id,
                            InventoryItemId = remaining.OrderLine.InventoryItemId,
                            Quantity = remaining.Quantity
                        });
                    _db.DeliveryNotes.Add(note);
                    await _db.SaveChangesAsync(token);

                    foreach (var line in note.Lines.OrderBy(x => x.SalesOrderLineId))
                    {
                        var movement = await _inventory.IssueAsync(CompanyId, line.InventoryItemId,
                            note.WarehouseId, line.Quantity, note.DispatchDate, MovementType.Sale,
                            $"DN-{note.Id:N}-{line.Id:N}", null, token, salesOrderId: current.Id,
                            deliveryNoteId: note.Id, deliveryNoteLineId: line.Id);
                        line.InventoryMovementId = movement.Id;
                    }
                    await _db.SaveChangesAsync(token);

                    note.Status = "Posted";
                    note.PostedBy = UserId;
                    note.PostedAt = DateTime.UtcNow;
                    current.Status = SalesOrderStatus.Fulfilled;
                    _audit.Record(CompanyId, UserId, "CRM.DeliveryNotePosted", "CRM",
                        nameof(DeliveryNote), note.Id, new { status = "Draft" },
                        new { status = note.Status, note.SalesOrderId, note.DispatchDate,
                            note.WarehouseId, note.RecipientName, note.SignedBy, note.SignedAt,
                            note.EvidenceReference, legacyFulfilmentEndpoint = true });
                    await _db.SaveChangesAsync(token);
                    return current;
                }, ct);
                return order == null ? NotFound() : Ok(order);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("sales-orders/{id}/cancel")]
        public async Task<IActionResult> CancelSalesOrder(Guid id, CancelSalesOrderRequest req,
            CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(req.Reason))
                return BadRequest(new { error = "A cancellation reason is required." });

            try
            {
                var order = await _db.InTransactionAsync(async token =>
                {
                    // Use both lifecycle locks so cancellation cannot race with fulfilment,
                    // invoice conversion, or confirmation on another API instance.
                    await _db.AcquireTransactionLockAsync($"sales-order-state:{CompanyId:N}:{id:N}", token);
                    await _db.AcquireTransactionLockAsync($"crm:sales-order-invoice:{CompanyId:N}:{id:N}", token);
                    var current = await _db.SalesOrders.Include(x => x.Lines)
                        .FirstOrDefaultAsync(x => x.Id == id && x.CompanyId == CompanyId, token);
                    if (current == null) return null;
                    if (current.Status == SalesOrderStatus.Cancelled) return current;
                    if (current.Status is not (SalesOrderStatus.Draft or SalesOrderStatus.Confirmed) ||
                        current.ArInvoiceId.HasValue)
                        throw new InvalidOperationException(
                            "Only draft or confirmed sales orders without an AR invoice can be cancelled. Fulfilled or invoiced orders require a controlled return or credit-note workflow.");

                    var references = current.Lines.Select(line =>
                        $"SO-FULFILL-{current.Id:N}-{line.InventoryItemId:N}").Distinct().ToList();
                    var hasSaleIssue = await _db.InventoryMovements.AnyAsync(x =>
                        x.CompanyId == CompanyId && x.MovementType == MovementType.Sale &&
                        (x.SalesOrderId == current.Id || references.Contains(x.Reference!)), token);
                    if (hasSaleIssue)
                        throw new InvalidOperationException(
                            "A sales order with posted stock issues cannot be cancelled; process a controlled customer return instead.");

                    var previousStatus = current.Status;
                    current.Status = SalesOrderStatus.Cancelled;
                    _audit.Record(CompanyId, UserId, "CRM.SalesOrderCancelled", "CRM",
                        nameof(SalesOrder), current.Id, new { status = previousStatus },
                        new { status = current.Status, reason = req.Reason.Trim() });
                    await _db.SaveChangesAsync(token);
                    return current;
                }, ct);

                return order == null ? NotFound() : Ok(order);
            }
            catch (InvalidOperationException ex)
            {
                return Conflict(new { error = ex.Message });
            }
        }

        [HttpPost("sales-orders/{id}/invoice")]
        public async Task<IActionResult> ConvertToInvoice(Guid id, ConvertToInvoiceRequest req)
        {
            try
            {
                var invoice = await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireTransactionLockAsync($"crm:sales-order-invoice:{CompanyId:N}:{id:N}", token);
                    var previousStatus = await _db.SalesOrders.Where(o =>
                        o.Id == id && o.CompanyId == CompanyId)
                        .Select(o => (SalesOrderStatus?)o.Status).FirstOrDefaultAsync(token);
                    var wasAlreadyInvoiced = await _db.SalesOrders.AnyAsync(o =>
                        o.Id == id && o.CompanyId == CompanyId && o.ArInvoiceId != null, token);
                    var invoice = await _crm.ConvertToInvoiceAsync(
                        CompanyId, id, req.IncomeAccountId, req.VatControlAccountId, token);
                    if (!wasAlreadyInvoiced)
                    {
                        var resultingStatus = await _db.SalesOrders.Where(o =>
                            o.Id == id && o.CompanyId == CompanyId)
                            .Select(o => o.Status).SingleAsync(token);
                        _audit.Record(CompanyId, UserId, "CRM.SalesOrderInvoiced", "CRM", nameof(SalesOrder),
                            id, new { status = previousStatus?.ToString() ?? "Unknown" },
                            new { status = resultingStatus.ToString(), invoiceId = invoice.Id });
                        await _db.SaveChangesAsync(token);
                    }
                    return invoice;
                });
                return Ok(invoice);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }
    }
}
