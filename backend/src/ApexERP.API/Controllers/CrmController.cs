using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.API.Controllers
{
    public record CreateCrmLeadRequest(string Name, string? Email, string? Phone, string? CompanyName,
        string? Source, decimal ValueEstimate, string? Notes);
    public record CreateSalesOrderRequest(Guid CustomerId, DateTime OrderDate, List<SalesOrderLineRequest> Lines);
    public record ConvertToInvoiceRequest(Guid IncomeAccountId, Guid VatControlAccountId);
    public record FulfillSalesOrderRequest(Guid? WarehouseId, DateTime FulfillmentDate);
    public record CancelSalesOrderRequest(string Reason);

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
                    var reserved = await _db.SalesOrderLines.Where(line =>
                        itemIds.Contains(line.InventoryItemId) &&
                        _db.SalesOrders.Any(order => order.CompanyId == CompanyId &&
                            order.Id == line.SalesOrderId &&
                            (order.Status == SalesOrderStatus.Confirmed || order.Status == SalesOrderStatus.Invoiced)))
                        .GroupBy(line => line.InventoryItemId)
                        .Select(group => new { ItemId = group.Key, Quantity = group.Sum(line => line.Quantity) })
                        .ToListAsync(token);
                    var reservedByItem = reserved.ToDictionary(row => row.ItemId, row => row.Quantity);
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

        [HttpPost("sales-orders/{id}/fulfill")]
        public async Task<IActionResult> FulfillSalesOrder(Guid id, FulfillSalesOrderRequest req,
            CancellationToken ct)
        {
            if (_inventory == null)
                return StatusCode(503, new { error = "Inventory fulfilment is not configured." });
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
                    if (req.FulfillmentDate == default || req.FulfillmentDate.Date < current.OrderDate.Date)
                        throw new InvalidOperationException("The fulfilment date must be valid and cannot precede the sales-order date.");
                    if (req.WarehouseId.HasValue && !await _db.Warehouses.AnyAsync(x =>
                        x.Id == req.WarehouseId.Value && x.CompanyId == CompanyId && x.IsActive, token))
                        throw new InvalidOperationException("The selected fulfilment warehouse must be active in this company.");

                    var itemGroups = current.Lines.GroupBy(x => x.InventoryItemId)
                        .OrderBy(group => group.Key).ToList();
                    if (itemGroups.Count == 0)
                        throw new InvalidOperationException("A sales order without item lines cannot be fulfilled.");
                    foreach (var group in itemGroups)
                        await _db.AcquireTransactionLockAsync($"inventory:item:{CompanyId:N}:{group.Key:N}", token);

                    foreach (var group in itemGroups)
                    {
                        var reference = $"SO-FULFILL-{current.Id:N}-{group.Key:N}";
                        var alreadyIssued = await _db.InventoryMovements.Where(x =>
                            x.CompanyId == CompanyId && x.InventoryItemId == group.Key &&
                            x.MovementType == MovementType.Sale && x.Reference == reference)
                            .SumAsync(x => (decimal?)(-x.Quantity), token) ?? 0m;
                        var remaining = group.Sum(x => x.Quantity) - alreadyIssued;
                        if (remaining < 0m)
                            throw new InvalidOperationException("Existing sale movements exceed the sales-order item quantity; reconcile fulfilment before retrying.");
                        if (remaining > 0m)
                            await _inventory.IssueAsync(CompanyId, group.Key, req.WarehouseId,
                                remaining, req.FulfillmentDate, MovementType.Sale, reference,
                                null, token, salesOrderId: current.Id);
                    }

                    var previousStatus = current.Status;
                    current.Status = SalesOrderStatus.Fulfilled;
                    _audit.Record(CompanyId, UserId, "CRM.SalesOrderFulfilled", "CRM",
                        nameof(SalesOrder), current.Id, new { status = previousStatus },
                        new { status = current.Status, req.FulfillmentDate, req.WarehouseId });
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
                        references.Contains(x.Reference!), token);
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
                    await _db.AcquireTransactionLockAsync($"sales-order-invoice:{CompanyId:N}:{id:N}", token);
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
