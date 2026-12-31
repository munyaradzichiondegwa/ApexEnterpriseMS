using System.Text.Json;
using ApexERP.Application.Services;
using Xunit;

namespace ApexERP.Tests;

public sealed class ReportIssuanceDisclosureGateTests
{
    private const string CompletePack = """
    {
      "statementPack": {
        "notes": {
          "financingLiabilityMovements": [
            { "isReconciled": true, "requiresOtherChangeExplanation": false, "unallocatedChanges": 0 }
          ],
          "propertyPlantEquipment": [
            { "isReconciled": true }
          ],
          "supplierFinanceArrangements": []
        }
      }
    }
    """;

    [Fact]
    public void Complete_note_schedules_do_not_add_issuance_limitations()
    {
        using var document = JsonDocument.Parse(CompletePack);

        Assert.Empty(ReportIssuanceService.GetCompanyDisclosureLimitations(document.RootElement));
    }

    [Fact]
    public void Unreconciled_financing_liability_schedule_blocks_issuance()
    {
        using var document = JsonDocument.Parse(CompletePack.Replace(
            "\"isReconciled\": true, \"requiresOtherChangeExplanation\": false",
            "\"isReconciled\": false, \"requiresOtherChangeExplanation\": false",
            StringComparison.Ordinal));

        Assert.Contains(ReportIssuanceService.GetCompanyDisclosureLimitations(document.RootElement),
            x => x.Contains("financing-liability movement does not reconcile", StringComparison.Ordinal));
    }

    [Fact]
    public void Unexplained_non_cash_financing_movement_blocks_issuance_even_when_totals_reconcile()
    {
        using var document = JsonDocument.Parse(CompletePack.Replace(
            "\"requiresOtherChangeExplanation\": false",
            "\"requiresOtherChangeExplanation\": true",
            StringComparison.Ordinal));

        Assert.Contains(ReportIssuanceService.GetCompanyDisclosureLimitations(document.RootElement),
            x => x.Contains("requires preparer explanation", StringComparison.Ordinal));
    }

    [Fact]
    public void Unreconciled_ppe_movement_blocks_issuance()
    {
        using var document = JsonDocument.Parse(CompletePack.Replace(
            "\"propertyPlantEquipment\": [\n        { \"isReconciled\": true }",
            "\"propertyPlantEquipment\": [\n        { \"isReconciled\": false }",
            StringComparison.Ordinal));

        Assert.Contains(ReportIssuanceService.GetCompanyDisclosureLimitations(document.RootElement),
            x => x.Contains("PPE cost, depreciation or component-transfer", StringComparison.Ordinal));
    }

    [Fact]
    public void Incomplete_registered_supplier_finance_arrangement_blocks_issuance()
    {
        using var document = JsonDocument.Parse(CompletePack.Replace(
            "\"supplierFinanceArrangements\": []",
            "\"supplierFinanceArrangements\": [{ \"isComplete\": false }]",
            StringComparison.Ordinal));

        Assert.Contains(ReportIssuanceService.GetCompanyDisclosureLimitations(document.RootElement),
            x => x.Contains("supplier-finance arrangements have incomplete", StringComparison.Ordinal));
    }

    [Fact]
    public void Missing_notes_schedule_blocks_issuance()
    {
        using var document = JsonDocument.Parse("{}");

        Assert.Contains(ReportIssuanceService.GetCompanyDisclosureLimitations(document.RootElement),
            x => x.Contains("missing its notes-to-financial-statements", StringComparison.Ordinal));
    }
}
