using ApexERP.API.Common;
using ApexERP.API.Authorization;
using ApexERP.Application.Security;
using ApexERP.Application.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.API.Controllers;

public sealed record CreateCustomerReturnRequest(Guid DeliveryNoteId, DateTime ReturnDate, string Reason,
    IReadOnlyCollection<CustomerReturnLineInput> Lines);
public sealed record InspectCustomerReturnRequest(IReadOnlyCollection<CustomerReturnInspectionInput> Lines);
public sealed record CancelCustomerReturnRequest(string Reason);

[Route("api/v1/crm/customer-returns")]
public sealed class CustomerReturnsController : ApiControllerBase
{
    private readonly CustomerReturnService _returns;
    public CustomerReturnsController(CustomerReturnService returns) => _returns = returns;

    [HttpPost("{id:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid id, CancelCustomerReturnRequest request, CancellationToken ct)
    {
        try { return Ok(await _returns.CancelAsync(CompanyId, id, request.Reason, UserId, ct)); }
        catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        catch (DbUpdateException) { return Conflict(new { error = "Return source, quantity or workflow state changed concurrently. Refresh the return and retry." }); }
    }

    [HttpPost("{id:guid}/post-inventory")]
    [HasPermission(Permissions.InventoryWrite)]
    public async Task<IActionResult> PostInventory(Guid id, CancellationToken ct)
    {
        try { return Ok(await _returns.PostInventoryAsync(CompanyId, id, UserId, ct)); }
        catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        catch (DbUpdateException) { return Conflict(new { error = "Return source, quantity or workflow state changed concurrently. Refresh the return and retry." }); }
    }

    [HttpGet("delivery-notes/{deliveryNoteId:guid}/candidates")]
    public async Task<IActionResult> GetCandidates(Guid deliveryNoteId, CancellationToken ct)
    {
        try { return Ok(await _returns.GetReturnCandidatesAsync(CompanyId, deliveryNoteId, ct)); }
        catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        catch (DbUpdateException) { return Conflict(new { error = "Return source, quantity or workflow state changed concurrently. Refresh the return and retry." }); }
    }

    [HttpGet]
    public async Task<IActionResult> Get([FromQuery] Guid? deliveryNoteId, CancellationToken ct) =>
        Ok(await _returns.GetAsync(CompanyId, deliveryNoteId, ct));

    [HttpPost]
    public async Task<IActionResult> Create(CreateCustomerReturnRequest request, CancellationToken ct)
    {
        try
        {
            var result = await _returns.CreateAsync(CompanyId, request.DeliveryNoteId, request.ReturnDate,
                request.Reason, request.Lines, UserId, ct);
            return CreatedAtAction(nameof(Get), new { deliveryNoteId = result.DeliveryNoteId }, result);
        }
        catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        catch (DbUpdateException) { return Conflict(new { error = "Return source, quantity or workflow state changed concurrently. Refresh the return and retry." }); }
    }

    [HttpPost("{id:guid}/receive")]
    [HasPermission(Permissions.InventoryWrite)]
    public async Task<IActionResult> Receive(Guid id, CancellationToken ct)
    {
        try { return Ok(await _returns.ReceiveAsync(CompanyId, id, UserId, ct)); }
        catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        catch (DbUpdateException) { return Conflict(new { error = "Return source, quantity or workflow state changed concurrently. Refresh the return and retry." }); }
    }

    [HttpPost("{id:guid}/inspect")]
    [HasPermission(Permissions.InventoryWrite)]
    public async Task<IActionResult> Inspect(Guid id, InspectCustomerReturnRequest request, CancellationToken ct)
    {
        try { return Ok(await _returns.InspectAsync(CompanyId, id, request.Lines, UserId, ct)); }
        catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        catch (DbUpdateException) { return Conflict(new { error = "Return source, quantity or workflow state changed concurrently. Refresh the return and retry." }); }
    }
}
