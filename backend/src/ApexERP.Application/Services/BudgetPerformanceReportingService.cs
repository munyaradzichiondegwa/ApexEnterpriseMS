using ApexERP.Domain.Common;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services;

public sealed record BudgetPerformanceLine(
    string DimensionCode, string DimensionName, string AccountCode, string AccountName,
    decimal Budget, decimal Actual, decimal Variance, decimal VariancePercent,
    string ActualBasis, bool OverBudget);

public sealed record BudgetPerformanceReport(
    Guid CompanyId, string Scope, string PeriodBasis, DateTime? PeriodStart, DateTime? PeriodEnd,
    int? FinancialYear, bool Comparable, string BasisNote,
    decimal TotalBudget, decimal TotalActual, decimal TotalVariance,
    IReadOnlyList<BudgetPerformanceLine> Lines);

/// <summary>
/// Reporting facade over existing approved budget ledgers. It deliberately preserves each
/// module's real period and actual basis instead of presenting lifetime grant/project measures
/// as if they were period-aligned GL budget actuals.
/// </summary>
public sealed class BudgetPerformanceReportingService
{
    private readonly ApexErpDbContext _db;
    private readonly PublicSectorService _publicSector;
    private readonly GrantService _grants;
    private readonly ProjectService _projects;

    public BudgetPerformanceReportingService(
        ApexErpDbContext db, PublicSectorService publicSector, GrantService grants, ProjectService projects)
    {
        _db = db;
        _publicSector = publicSector;
        _grants = grants;
        _projects = projects;
    }

    public async Task<BudgetPerformanceReport> GetPublicSectorAsync(
        Guid companyId, int financialYear, Guid? fundCentreId, CancellationToken ct = default)
    {
        var lines = await _publicSector.GetBudgetVarianceReportAsync(companyId, financialYear, fundCentreId, ct);
        var startMonth = await _db.Companies.Where(x => x.Id == companyId)
            .Select(x => x.FiscalYearStartMonth).FirstAsync(ct);
        var start = FiscalCalendar.FiscalYearStart(new DateTime(financialYear, 12, 31), startMonth);
        var rows = lines.Select(x => new BudgetPerformanceLine(
            x.FundCentreCode, x.FundCentreName, x.AccountCode, x.AccountName,
            x.ApprovedBudget, x.PostedActuals, x.Variance, x.VariancePercent,
            "Posted GL actuals on the same fiscal-year, fund-centre, cost-centre and GL-account dimensions",
            x.PostedActuals > x.ApprovedBudget)).ToList();
        return Build(companyId, "public-sector", "Versioned approved fiscal-year budget vs posted accrual GL actuals",
            start, start.AddYears(1).AddTicks(-1), financialYear, true,
            "This is the existing approved Public Sector Budget Allocation variance report. It is not the separate IPSAS 24 original/final budget statement; use the versioned IPSAS 24 comparison workflow for statutory budget-to-financial-statement reconciliation.",
            rows);
    }

    public async Task<BudgetPerformanceReport> GetGrantAsync(
        Guid companyId, Guid grantId, CancellationToken ct = default)
    {
        var grant = await _db.Grants.AsNoTracking().FirstOrDefaultAsync(x => x.Id == grantId && x.CompanyId == companyId, ct)
            ?? throw new InvalidOperationException("Grant not found in the authenticated company.");
        var lines = await _grants.GetBudgetVsActualAsync(companyId, grantId, ct);
        var rows = lines.Select(x => new BudgetPerformanceLine(
            grant.Code, grant.Title, x.GlAccountId.ToString("N"), x.AccountName,
            x.Budget, x.Actual, x.Variance, x.Budget == 0m ? 0m : Math.Round(x.Variance / x.Budget * 100m, 2),
            "Grant-to-date posted GL lines tagged to the grant; budget lines are grant-lifetime amounts, not a selected-period budget",
            x.OverBudget)).ToList();
        return Build(companyId, "grant", "Grant-to-date budget and posted grant-tagged GL actuals (lifetime basis)",
            null, null, null, true,
            "This module's existing grant budget lines and actuals are lifetime totals. They must not be compared to a selected month/quarter without periodised grant budgets.",
            rows);
    }

    public async Task<BudgetPerformanceReport> GetProjectAsync(
        Guid companyId, Guid projectId, CancellationToken ct = default)
    {
        var project = await _db.Projects.AsNoTracking().FirstOrDefaultAsync(x => x.Id == projectId && x.CompanyId == companyId, ct)
            ?? throw new InvalidOperationException("Project not found in the authenticated company.");
        var (budget, actual, variancePct) = await _projects.GetBudgetVsActualAsync(companyId, projectId, ct);
        var variance = budget - actual;
        var rows = new[]
        {
            new BudgetPerformanceLine(project.Code, project.Name, "PROJECT", "Approved billable value",
                budget, actual, variance, budget == 0m ? 0m : Math.Round(variance / budget * 100m, 2),
                "Approved timesheet hours multiplied by submitted bill rate; operational billable value, not posted project cost or GL actual",
                actual > budget)
        };
        return Build(companyId, "project", "Project-to-date operational billable value vs project budget (lifetime basis)",
            null, null, null, false,
            "Project actual is approved timesheet billable value. It is not payroll cost, project cost or a ledger actual. Periodised budget, cost actual, commitments and forecast remain separate work.",
            rows);
    }

    private static BudgetPerformanceReport Build(
        Guid companyId, string scope, string periodBasis, DateTime? start, DateTime? end,
        int? year, bool comparable, string basisNote, IReadOnlyList<BudgetPerformanceLine> rows) =>
        new(companyId, scope, periodBasis, start, end, year, comparable, basisNote,
            rows.Sum(x => x.Budget), rows.Sum(x => x.Actual), rows.Sum(x => x.Variance), rows);
}
