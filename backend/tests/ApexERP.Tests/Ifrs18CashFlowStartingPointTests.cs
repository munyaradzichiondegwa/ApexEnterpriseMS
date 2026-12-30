using ApexERP.Application.Services;
using Xunit;

namespace ApexERP.Tests;

public sealed class Ifrs18CashFlowStartingPointTests
{
    [Fact]
    public void Pre_2027_periods_retain_profit_or_loss_starting_point()
    {
        var result = CashFlowStatementService.ResolveIfrs18CashFlowStartingPoint(
            120m, false, true, 80m, 100m, 80m, 0m, 120m, 0m);

        Assert.False(result.IsApplicable);
        Assert.True(result.IsComplete);
        Assert.Equal(120m, result.Amount);
    }

    [Fact]
    public void Full_ifrs_2027_period_requires_income_tax_cash_flow_evidence()
    {
        var result = CashFlowStatementService.ResolveIfrs18CashFlowStartingPoint(
            80m, true, true, 60m, 100m, 80m, 0m, 80m, -20m);

        Assert.True(result.IsApplicable);
        Assert.False(result.IsComplete);
        Assert.Equal(80m, result.Amount);
        Assert.Contains("Income-tax cash flows", result.Exception);
    }

    [Fact]
    public void Approved_early_adoption_requires_income_tax_cash_flow_evidence()
    {
        var result = CashFlowStatementService.ResolveIfrs18CashFlowStartingPoint(
            80m, true, true, 60m, 100m, 80m, 0m, 80m, -20m);

        Assert.True(result.IsApplicable);
        Assert.False(result.IsComplete);
        Assert.Equal(80m, result.Amount);
        Assert.Contains("Income-tax cash flows", result.Exception);
    }

    [Fact]
    public void Complete_published_tax_cash_evidence_allows_operating_profit_starting_point()
    {
        var result = CashFlowStatementService.ResolveIfrs18CashFlowStartingPoint(
            80m, true, true, 60m, 100m, 80m, 0m, 80m, -20m,
            incomeTaxCashFlowEvidenceComplete: true);

        Assert.True(result.IsApplicable);
        Assert.True(result.IsComplete);
        Assert.Equal(60m, result.Amount);
        Assert.Null(result.Exception);
    }

    [Fact]
    public void Incomplete_ifrs18_mapping_fails_closed_in_2027()
    {
        var result = CashFlowStatementService.ResolveIfrs18CashFlowStartingPoint(
            80m, true, false, 60m, 100m, 80m, 0m, 80m, -20m);

        Assert.True(result.IsApplicable);
        Assert.False(result.IsComplete);
        Assert.Equal(80m, result.Amount);
        Assert.NotNull(result.Exception);
    }

    [Fact]
    public void Discontinued_operations_require_a_separate_cash_flow_allocation()
    {
        var result = CashFlowStatementService.ResolveIfrs18CashFlowStartingPoint(
            80m, true, true, 60m, 100m, 80m, 5m, 85m, -20m);

        Assert.False(result.IsComplete);
        Assert.Equal(80m, result.Amount);
        Assert.Contains("Discontinued-operation", result.Exception);
    }

    [Fact]
    public void Ifrs18_profit_or_loss_must_tie_to_the_ledger_income_statement()
    {
        var result = CashFlowStatementService.ResolveIfrs18CashFlowStartingPoint(
            80m, true, true, 60m, 100m, 80m, 0m, 79m, -20m);

        Assert.False(result.IsComplete);
        Assert.Contains("does not reconcile", result.Exception);
    }

    [Fact]
    public void Income_tax_account_evidence_must_reconcile_to_the_presentation()
    {
        var result = CashFlowStatementService.ResolveIfrs18CashFlowStartingPoint(
            80m, true, true, 60m, 100m, 80m, 0m, 80m, -18m);

        Assert.False(result.IsComplete);
        Assert.Contains("income-tax account movements", result.Exception);
    }

    [Fact]
    public void Ifrs18_starting_point_uses_operating_profit_when_no_income_tax_expense_exists()
    {
        var result = CashFlowStatementService.ResolveIfrs18CashFlowStartingPoint(
            80m, true, true, 60m, 80m, 80m, 0m, 80m, 0m);

        Assert.True(result.IsComplete);
        Assert.Equal(60m, result.Amount);
    }
}
