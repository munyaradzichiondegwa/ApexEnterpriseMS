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

    [Route("api/v1/crm")]
    public class CrmController : ApiControllerBase
    {
        private readonly ApexErpDbContext _db;
        private readonly CrmService _crm;
        private readonly AuditService _audit;

        public CrmController(ApexErpDbContext db, CrmService crm, AuditService audit)
        {
            _db = db;
            _crm = crm;
            _audit = audit;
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
        public async Task<IActionResult> UpdateLeadStatus(Guid id, [FromBody] LeadStatus status)
        {
            try
            {
                var existing = await _db.CrmLeads.FirstOrDefaultAsync(l => l.Id == id && l.CompanyId == CompanyId);
                if (existing == null) return NotFound(new { error = "Lead not found." });
                var previousStatus = existing.Status;
                var lead = await _crm.ConvertLeadStatusAsync(CompanyId, id, status);
                _audit.Record(CompanyId, UserId, "CRM.LeadStatusChanged", "CRM", nameof(CrmLead),
                    lead.Id, new { status = previousStatus }, new { status = lead.Status });
                await _db.SaveChangesAsync();
                return Ok(lead);
            }
            catch (InvalidOperationException ex) { return NotFound(new { error = ex.Message }); }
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
                    foreach (var requested in current.Lines.GroupBy(line => line.InventoryItemId))
                    {
                        var alreadyReserved = reservedByItem.TryGetValue(requested.Key, out var quantity)
                            ? quantity : 0m;
                        var available = items[requested.Key].QuantityOnHand - alreadyReserved;
                        var requestedQuantity = requested.Sum(line => line.Quantity);
                        if (requestedQuantity > available)
                            throw new InvalidOperationException($"Insufficient unreserved stock for {items[requested.Key].Sku}: on hand {items[requested.Key].QuantityOnHand}, already reserved {alreadyReserved}, requested {requestedQuantity}.");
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

        [HttpPost("sales-orders/{id}/invoice")]
        public async Task<IActionResult> ConvertToInvoice(Guid id, ConvertToInvoiceRequest req)
        {
            try
            {
                var invoice = await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireTransactionLockAsync($"sales-order-invoice:{CompanyId:N}:{id:N}", token);
                    var wasAlreadyInvoiced = await _db.SalesOrders.AnyAsync(o =>
                        o.Id == id && o.CompanyId == CompanyId &&
                        o.Status == SalesOrderStatus.Invoiced && o.ArInvoiceId != null, token);
                    var invoice = await _crm.ConvertToInvoiceAsync(
                        CompanyId, id, req.IncomeAccountId, req.VatControlAccountId, token);
                    if (!wasAlreadyInvoiced)
                    {
                        _audit.Record(CompanyId, UserId, "CRM.SalesOrderInvoiced", "CRM", nameof(SalesOrder),
                            id, new { status = SalesOrderStatus.Confirmed.ToString() },
                            new { status = SalesOrderStatus.Invoiced.ToString(), invoiceId = invoice.Id });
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
