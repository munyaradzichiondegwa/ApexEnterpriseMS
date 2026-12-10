using ApexERP.API.Authorization;
using ApexERP.Application.Security;
using ApexERP.Application.Services;
using Microsoft.AspNetCore.Mvc;

namespace ApexERP.API.Controllers;

public sealed record CreateReportingFrameworkProfileRequest(
    string FrameworkCode,
    string FrameworkName,
    string JurisdictionCode,
    int Version,
    string StandardSetEdition,
    DateTime EffectiveFrom,
    DateTime? EffectiveTo,
    string AccountingBasis,
    string CoverageStatus,
    string LicensingStatus,
    IReadOnlyList<ReportingFrameworkStandardReference> Standards,
    IReadOnlyList<ReportingFrameworkSource> Sources);

[Route("api/v1/reports/framework-profiles")]
public sealed class ReportingFrameworkProfilesController : ApiControllerBase
{
    private readonly ReportingFrameworkProfileService _profiles;

    public ReportingFrameworkProfilesController(ReportingFrameworkProfileService profiles) => _profiles = profiles;

    [HttpGet]
    [HasPermission(Permissions.ReportsFinancialRead)]
    public async Task<IActionResult> List(
        [FromQuery] string? jurisdictionCode,
        [FromQuery] string? frameworkCode,
        CancellationToken ct) =>
        Ok(await _profiles.ListAsync(CompanyId, jurisdictionCode, frameworkCode, ct));

    [HttpGet("effective")]
    [HasPermission(Permissions.ReportsFinancialRead)]
    public async Task<IActionResult> GetEffective(
        [FromQuery] string jurisdictionCode,
        [FromQuery] string frameworkCode,
        [FromQuery] DateTime? asOf,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(jurisdictionCode) || string.IsNullOrWhiteSpace(frameworkCode))
            return BadRequest(new { error = "Jurisdiction and framework codes are required." });
        return Ok(await _profiles.GetEffectiveAsync(CompanyId, jurisdictionCode, frameworkCode, asOf ?? DateTime.UtcNow, ct));
    }

    [HttpPost]
    [HasPermission(Permissions.ReportsFrameworksManage)]
    public async Task<IActionResult> CreateDraft([FromBody] CreateReportingFrameworkProfileRequest request, CancellationToken ct)
    {
        var document = await _profiles.CreateDraftAsync(
            CompanyId, request.FrameworkCode, request.FrameworkName, request.JurisdictionCode,
            request.Version, request.StandardSetEdition, request.EffectiveFrom, request.EffectiveTo,
            request.AccountingBasis, request.CoverageStatus, request.LicensingStatus,
            request.Standards, request.Sources, UserId, ct);
        return Ok(document);
    }

    [HttpPost("{jurisdictionCode}/{frameworkCode}/{version:int}/review")]
    [HasPermission(Permissions.ReportsFrameworksManage)]
    public async Task<IActionResult> Review(string jurisdictionCode, string frameworkCode, int version, CancellationToken ct) =>
        Ok(await _profiles.ReviewAsync(CompanyId, jurisdictionCode, frameworkCode, version, UserId, ct));

    [HttpPost("{jurisdictionCode}/{frameworkCode}/{version:int}/approve")]
    [HasPermission(Permissions.ReportsFrameworksManage)]
    public async Task<IActionResult> Approve(string jurisdictionCode, string frameworkCode, int version, CancellationToken ct) =>
        Ok(await _profiles.ApproveAsync(CompanyId, jurisdictionCode, frameworkCode, version, UserId, ct));

    [HttpPost("{jurisdictionCode}/{frameworkCode}/{version:int}/publish")]
    [HasPermission(Permissions.ReportsFrameworksManage)]
    public async Task<IActionResult> Publish(string jurisdictionCode, string frameworkCode, int version, CancellationToken ct) =>
        Ok(await _profiles.PublishAsync(CompanyId, jurisdictionCode, frameworkCode, version, UserId, ct));
}
