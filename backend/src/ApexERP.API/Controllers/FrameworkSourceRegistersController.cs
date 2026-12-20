using ApexERP.API.Authorization;
using ApexERP.Application.Security;
using ApexERP.Application.Services;
using Microsoft.AspNetCore.Mvc;

namespace ApexERP.API.Controllers;

[Route("api/v1/reports/source-registers")]
public sealed class FrameworkSourceRegistersController : ApiControllerBase
{
    private readonly FrameworkAccountingRuleService _rules;
    public FrameworkSourceRegistersController(FrameworkAccountingRuleService rules) => _rules = rules;

    [HttpGet]
    [HasPermission(Permissions.ReportsFinancialRead)]
    public async Task<IActionResult> List(CancellationToken ct) =>
        Ok(await _rules.ListSourceRegistersAsync(CompanyId, ct));

    [HttpPost]
    [HasPermission(Permissions.ReportsFrameworksManage)]
    public async Task<IActionResult> Create([FromBody] SourceRegisterDraft draft, CancellationToken ct) =>
        Ok(await _rules.CreateSourceRegisterAsync(CompanyId, UserId, draft, ct));

    [HttpPost("{id:guid}/{transition}")]
    [HasPermission(Permissions.ReportsFrameworksManage)]
    public async Task<IActionResult> Advance(Guid id, string transition, CancellationToken ct)
    {
        var next = transition.ToLowerInvariant() switch
        {
            "review" => "Reviewed", "approve" => "Approved", "publish" => "Published",
            _ => throw new InvalidOperationException("Unknown source register transition.")
        };
        return Ok(await _rules.AdvanceSourceRegisterAsync(CompanyId, id, UserId, next, ct));
    }
}
