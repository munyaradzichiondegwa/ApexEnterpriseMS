using ApexERP.Domain.Common;

namespace ApexERP.Application.Services;

public sealed record ManagementBudgetAccountComparison(
    string AccountCode, decimal? ApprovedBudget, decimal? ProjectedForecast,
    decimal? Variance, bool HasScenarioBaseline, bool HasApprovedBudget);

/// <summary>Grant budget amounts use the debit-positive GL convention. Scenario
/// projections use account-normal signs (income credit-positive, expenses debit-positive).
/// Missing populations are not zero budgets or zero forecasts.</summary>
public static class ManagementBudgetComparison
{
    public static bool IsAlignedPublicSectorScope(BudgetPerformanceReport budget,
        ManagementScenarioAnalysis scenarios, ManagementScenarioAnalysisRequest request) =>
        budget.Comparable && request.FundCentreId.HasValue && !request.CostCentreId.HasValue &&
        !request.BranchId.HasValue && !request.SegmentId.HasValue &&
        scenarios.ActualsScope == "fund-centre" &&
        budget.PeriodStart?.Date == scenarios.ForecastStart.Date &&
        budget.PeriodEnd?.Date == scenarios.ForecastStart.AddMonths(scenarios.HorizonMonths).AddDays(-1).Date;

    public static bool HasCompleteAccountCoverage(
        IReadOnlyList<BudgetPerformanceLine> budget,
        IReadOnlyList<ManagementScenarioAccountProjection> projections)
    {
        var rows = Compare(budget, projections);
        return rows.Count > 0 && rows.All(x => x.HasApprovedBudget && x.HasScenarioBaseline);
    }

    public static IReadOnlyList<ManagementBudgetAccountComparison> Compare(
        IReadOnlyList<BudgetPerformanceLine> budget,
        IReadOnlyList<ManagementScenarioAccountProjection> projections)
    {
        // An account may span several cost centres. A partially approved population
        // is not a complete approved account budget, even if another row is approved.
        var budgets = budget.GroupBy(x => x.AccountCode, StringComparer.OrdinalIgnoreCase)
            .Where(x => x.All(y => y.HasApprovedBudget))
            .ToDictionary(x => x.Key, x => x.Sum(y => y.Budget), StringComparer.OrdinalIgnoreCase);
        var forecasts = projections.GroupBy(x => x.AccountCode, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => new
            {
                Types = x.Select(y => y.AccountType).Distinct().ToArray(),
                Amount = x.Sum(y => y.ProjectedAmount)
            }, StringComparer.OrdinalIgnoreCase);
        return budget.Select(x => x.AccountCode).Union(forecasts.Keys, StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x, StringComparer.Ordinal)
            .Select(code =>
            {
                var hasBudget = budgets.TryGetValue(code, out var budgetAmount);
                var hasForecast = forecasts.TryGetValue(code, out var forecast);
                if (hasForecast && (forecast!.Types.Length != 1 ||
                    (forecast.Types[0] != GlAccountType.Income.ToString() &&
                     forecast.Types[0] != GlAccountType.Expense.ToString())))
                    throw new InvalidOperationException("Scenario account types must be consistent and limited to income or expense.");
                decimal? variance = null;
                if (hasBudget && hasForecast)
                {
                    var ledgerForecast = forecast!.Types[0] == GlAccountType.Income.ToString()
                        ? -forecast.Amount : forecast.Amount;
                    variance = budgetAmount - ledgerForecast;
                }
                return new ManagementBudgetAccountComparison(code, hasBudget ? budgetAmount : null,
                    hasForecast ? forecast!.Amount : null, variance, hasForecast, hasBudget);
            }).ToList();
    }
}
