using System.Text.Json;
using ApexERP.API.Authorization;
using ApexERP.Application.Security;
using ApexERP.Application.Services;
using Microsoft.AspNetCore.Mvc;

namespace ApexERP.API.Controllers;

public sealed record ExecuteAdvancedFrameworkAccountingRequest(
    string JurisdictionCode, string FrameworkCode, string TopicCode, DateTime AsOfDate, JsonElement Input);

[Route("api/v1/reports/framework-accounting")]
public sealed class FrameworkAdvancedAccountingController : ApiControllerBase
{
    private readonly FrameworkAccountingRuleService _rules;

    public FrameworkAdvancedAccountingController(FrameworkAccountingRuleService rules) => _rules = rules;

    [HttpPost("execute-advanced")]
    [HasPermission(Permissions.ReportsFrameworksManage)]
    public async Task<IActionResult> ExecuteAdvanced(
        [FromBody] ExecuteAdvancedFrameworkAccountingRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.JurisdictionCode) ||
            string.IsNullOrWhiteSpace(request.FrameworkCode) ||
            string.IsNullOrWhiteSpace(request.TopicCode) || request.AsOfDate == default ||
            request.Input.ValueKind != JsonValueKind.Object)
            return BadRequest(new { error = "Jurisdiction, framework, topic, date and a structured accounting input are required." });

        object input;
        try
        {
            input = request.TopicCode.Trim().ToLowerInvariant() switch
            {
                "government-grants-transfers" => throw new InvalidOperationException("Execute grant accounting through the grant subledger endpoint so award, period budget and posted GL evidence are reconciled."),
                "foreign-currency" => request.Input.Deserialize<FxAccountingInput>()!,
                "hyperinflation" => request.Input.Deserialize<HyperinflationAccountingInput>()!,
                "accounting-policies-estimates-errors" => request.Input.Deserialize<AccountingPolicyTransitionInput>()!,
                "first-time-adoption" => request.Input.Deserialize<FirstTimeAdoptionInput>()!,
                "ifrs18-transition" => request.Input.Deserialize<Ifrs18TransitionInput>()!,
                "presentation" or "notes-disclosures" or "public-sector-statements" => request.Input.Deserialize<FrameworkStatementPackInput>()!,
                "cash-basis-recognition" or "cash-flows" or "controlled-entities" or "third-party-payments" or "disclosures"
                    when request.FrameworkCode.Trim().ToUpperInvariant() == "IPSAS_CASH" =>
                        request.Input.Deserialize<IpsasCashBasisStatementPackInput>()!,
                _ => throw new InvalidOperationException("No advanced input contract is registered for this topic.")
            };
        }
        catch (JsonException)
        {
            return BadRequest(new { error = "The accounting input does not match the selected topic's required input contract." });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { error = ex.Message });
        }

        try
        {
            var result = await _rules.ExecuteAdvancedAsync(CompanyId, request.JurisdictionCode,
                request.FrameworkCode, request.TopicCode, request.AsOfDate, input, ct);
            return Ok(result);
        }
        catch (InvalidOperationException ex)
        {
            return Conflict(new { error = ex.Message });
        }
    }
}
