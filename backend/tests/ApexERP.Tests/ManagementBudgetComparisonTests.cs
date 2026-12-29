using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using Xunit;

namespace ApexERP.Tests;

public sealed class ManagementBudgetComparisonTests
{
    [Fact]
    public void Compares_normal_sign_forecasts_to_debit_positive_budgets_without_inventing_missing_values()
    {
        var budget = new[]
        {
            Line("4000", -120m), Line("5000", 80m), Line("5000", 20m), Line("6000", 0m), Line("8000", 0m) with { HasApprovedBudget = false }
        };
        var projections = new[]
        {
            Projection("4000", GlAccountType.Income, 50m), Projection("4000", GlAccountType.Income, 60m),
            Projection("5000", GlAccountType.Expense, 90m), Projection("7000", GlAccountType.Expense, 0m), Projection("8000", GlAccountType.Expense, 12m)
        };
        var rows = ManagementBudgetComparison.Compare(budget, projections).ToDictionary(x => x.AccountCode);
        Assert.Equal(-10m, rows["4000"].Variance);
        Assert.Equal(10m, rows["5000"].Variance);
        Assert.Null(rows["6000"].ProjectedForecast);
        Assert.Null(rows["6000"].Variance);
        Assert.False(rows["6000"].HasScenarioBaseline);
        Assert.Null(rows["7000"].ApprovedBudget);
        Assert.Null(rows["7000"].Variance);
        Assert.False(rows["7000"].HasApprovedBudget);
        Assert.Null(rows["8000"].ApprovedBudget);
        Assert.Null(rows["8000"].Variance);
        Assert.False(rows["8000"].HasApprovedBudget);
    }

    [Fact]
    public void Rejects_mixed_account_types_in_a_single_account_population()
    {
        Assert.Throws<InvalidOperationException>(() => ManagementBudgetComparison.Compare(
            new[] { Line("4000", 10m) },
            new[] { Projection("4000", GlAccountType.Income, 5m), Projection("4000", GlAccountType.Expense, 5m) }));
    }

    [Fact]
    public void Unapproved_actual_only_account_cannot_disappear_from_coverage()
    {
        var budget = new[]
        {
            Line("5000", 100m),
            Line("6000", 0m) with { HasApprovedBudget = false, Actual = 25m }
        };
        var forecast = new[] { Projection("5000", GlAccountType.Expense, 100m) };
        var rows = ManagementBudgetComparison.Compare(budget, forecast).ToDictionary(x => x.AccountCode);
        Assert.False(rows["6000"].HasApprovedBudget);
        Assert.False(rows["6000"].HasScenarioBaseline);
        Assert.False(ManagementBudgetComparison.HasCompleteAccountCoverage(budget, forecast));
    }

    [Fact]
    public void Partially_approved_account_dimensions_do_not_count_as_complete_budget()
    {
        var budget = new[]
        {
            Line("5000", 100m),
            Line("5000", 0m) with { DimensionCode = "OTHER", HasApprovedBudget = false, Actual = 20m }
        };
        var forecast = new[] { Projection("5000", GlAccountType.Expense, 100m) };
        var row = Assert.Single(ManagementBudgetComparison.Compare(budget, forecast));
        Assert.False(row.HasApprovedBudget);
        Assert.Null(row.ApprovedBudget);
        Assert.Null(row.Variance);
        Assert.False(ManagementBudgetComparison.HasCompleteAccountCoverage(budget, forecast));
    }

    private static BudgetPerformanceLine Line(string code, decimal amount) =>
        new("CC", "Cost centre", code, code, amount, 0m, 0m, 0m, "test", false);
    private static ManagementScenarioAccountProjection Projection(string code, GlAccountType type, decimal amount) =>
        new(Guid.NewGuid(), code, code, type.ToString(), new DateTime(2027, 1, 1), amount);


    [Fact]
    public void Complete_budget_comparison_requires_both_budget_and_forecast_for_every_account_dimension()
    {
        var budget = new[] { Line("4000", -100m) with { HasApprovedBudget = true }, Line("5000", 80m) with { HasApprovedBudget = true } };
        var completeForecast = new[]
        {
            Projection("4000", GlAccountType.Income, 100m),
            Projection("5000", GlAccountType.Expense, 80m)
        };
        var forecastOnly = completeForecast.Append(Projection("7000", GlAccountType.Expense, 5m)).ToArray();
        var missingForecast = completeForecast.Where(x => x.AccountCode != "5000").ToArray();
        var missingBudget = budget.Where(x => x.AccountCode != "5000").ToArray();

        Assert.True(ManagementBudgetComparison.HasCompleteAccountCoverage(budget, completeForecast));
        Assert.False(ManagementBudgetComparison.HasCompleteAccountCoverage(budget, forecastOnly));
        Assert.False(ManagementBudgetComparison.HasCompleteAccountCoverage(budget, missingForecast));
        Assert.False(ManagementBudgetComparison.HasCompleteAccountCoverage(missingBudget, completeForecast));
        Assert.False(ManagementBudgetComparison.HasCompleteAccountCoverage(Array.Empty<BudgetPerformanceLine>(), completeForecast));
    }

    [Fact]
    public void Public_sector_comparison_requires_the_full_fiscal_year_and_matching_scope()
    {
        var start = new DateTime(2026, 1, 1);
        var budget = new BudgetPerformanceReport(Guid.NewGuid(), "public-sector", "fiscal year",
            start, start.AddYears(1).AddTicks(-1), 2026, true, "test", 0m, 0m, 0m,
            Array.Empty<BudgetPerformanceLine>());
        var request = new ManagementScenarioAnalysisRequest(start.AddMonths(-1), 12,
            Array.Empty<ManagementScenarioAssumption>(), FundCentreId: Guid.NewGuid());
        var scenarios = new ManagementScenarioAnalysis(Guid.NewGuid(), "USD",
            start.AddMonths(-3), start.AddDays(-1), 3, 0m, 0m, 0m, 0m, start, 12,
            "test", Array.Empty<ManagementScenarioResult>()) { ActualsScope = "fund-centre" };
        Assert.True(ManagementBudgetComparison.IsAlignedPublicSectorScope(budget, scenarios, request));
        Assert.False(ManagementBudgetComparison.IsAlignedPublicSectorScope(budget with { Comparable = false }, scenarios, request));
        Assert.False(ManagementBudgetComparison.IsAlignedPublicSectorScope(budget, scenarios with { HorizonMonths = 6 }, request));
        Assert.False(ManagementBudgetComparison.IsAlignedPublicSectorScope(budget, scenarios with { ActualsScope = "company-wide" }, request));
        Assert.False(ManagementBudgetComparison.IsAlignedPublicSectorScope(budget, scenarios, request with { CostCentreId = Guid.NewGuid() }));
        Assert.False(ManagementBudgetComparison.IsAlignedPublicSectorScope(budget, scenarios, request with { BranchId = Guid.NewGuid() }));
        Assert.False(ManagementBudgetComparison.IsAlignedPublicSectorScope(budget, scenarios, request with { SegmentId = Guid.NewGuid() }));
        Assert.False(ManagementBudgetComparison.IsAlignedPublicSectorScope(budget, scenarios, request with { FundCentreId = null }));
    }
}
