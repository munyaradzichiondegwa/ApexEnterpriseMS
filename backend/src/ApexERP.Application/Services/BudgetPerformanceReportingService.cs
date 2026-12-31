using ApexERP.Domain.Common;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services;

public sealed record BudgetPerformanceLine(
    string DimensionCode, string DimensionName, string AccountCode, string AccountName,
    decimal Budget, decimal Actual, decimal Variance, decimal VariancePercent,
    string ActualBasis, bool OverBudget)
{
    public bool HasApprovedBudget { get; init; } = true;
}

public sealed record BudgetPerformanceReport(
    Guid CompanyId, string Scope, string PeriodBasis, DateTime? PeriodStart, DateTime? PeriodEnd,
    int? FinancialYear, bool Comparable, string BasisNote,
    decimal TotalBudget, decimal TotalActual, decimal TotalVariance,
    IReadOnlyList<BudgetPerformanceLine> Lines);

public sealed record ProjectGlBridgeAccountLine(string AccountCode, string AccountName, decimal PostedExpense);
public sealed record ProjectGlBridgeReport(
    Guid CompanyId, Guid ProjectId, string ProjectNumber, string ProjectName, string FunctionalCurrency,
    DateTime PeriodStart, DateTime PeriodEnd, Guid? CostCentreId, decimal ProjectBudget,
    decimal? PostedGlExpense, decimal? BudgetVariance, decimal ApprovedTimesheetBillableValue,
    bool Comparable, string AllocationStatus, string BasisNote,
    IReadOnlyList<ProjectGlBridgeAccountLine> PostedExpenseByAccount);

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
            x.PostedActuals > x.ApprovedBudget) { HasApprovedBudget = x.HasApprovedBudget }).ToList();
        var budgetAccountIds = lines.Select(x => x.GlAccountId).Distinct().ToList();
        // Netting opposite unallocated postings can conceal missing fund attribution.
        // Count non-zero source lines instead of relying on a net balance.
        var unattributedLines = budgetAccountIds.Count == 0 ? 0 :
            await (from line in _db.JournalLines.AsNoTracking()
                join journal in _db.JournalEntries.AsNoTracking() on line.JournalEntryId equals journal.Id
                where journal.CompanyId == companyId && budgetAccountIds.Contains(line.GlAccountId) &&
                    !line.FundCentreId.HasValue && journal.EntryDate >= start &&
                    journal.EntryDate < start.AddYears(1) && journal.Source != JournalSource.YearEnd &&
                    (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                    (line.BaseDebit != 0m || line.BaseCredit != 0m)
                select line.Id).CountAsync(ct);
        var comparable = rows.Count > 0 && rows.All(x => x.HasApprovedBudget) &&
            unattributedLines == 0;
        var basis = comparable
            ? "Approved Public Sector Budget Allocation variance report using posted accrual GL actuals on the same fiscal-year, fund-centre, cost-centre and GL-account dimensions. IPSAS 24 original/final budget comparison remains a separate versioned statement workflow."
            : $"Not fully comparable: actual-only dimensions, {unattributedLines} unallocated GL movement line(s) on budget accounts, or missing approved budget coverage must be explained; this operational allocation report is not the separate IPSAS 24 original/final budget statement.";
        return Build(companyId, "public-sector", "Approved fiscal-year budget vs posted accrual GL actuals",
            start, start.AddYears(1).AddTicks(-1), financialYear, comparable, basis, rows);
    }

    public async Task<BudgetPerformanceReport> GetGrantAsync(
        Guid companyId, Guid grantId, CancellationToken ct = default)
    {
        var grant = await _db.Grants.AsNoTracking().FirstOrDefaultAsync(x => x.Id == grantId && x.CompanyId == companyId, ct)
            ?? throw new InvalidOperationException("Grant not found in the authenticated company.");
        var lines = await _grants.GetBudgetVsActualAsync(companyId, grantId, ct);
        var rows = lines.Select(x => new BudgetPerformanceLine(
            grant.GrantNo, grant.Title, x.GlAccountId.ToString("N"), x.AccountName,
            x.Budget, x.Actual, x.Variance, x.Budget == 0m ? 0m : Math.Round(x.Variance / x.Budget * 100m, 2),
            "Grant-to-date posted GL lines tagged to the grant; budget lines are grant-lifetime amounts, not a selected-period budget",
            x.OverBudget)).ToList();
        return Build(companyId, "grant", "Grant-to-date budget and posted grant-tagged GL actuals (lifetime basis)",
            null, null, null, true,
            "This module's existing grant budget lines and actuals are lifetime totals. They must not be compared to a selected month/quarter without periodised grant budgets.",
            rows);
    }


    /// <summary>
    /// Returns a calendar-period grant budget comparison. Monthly budgets are matched only to
    /// their selected months. Annual budgets are included only for a complete calendar year and
    /// only where no monthly budget schedule exists for that grant/account/year. Posted GL
    /// actuals are filtered by journal date and grant tag; lifetime grant totals are never
    /// substituted for a period result.
    /// </summary>
    public async Task<BudgetPerformanceReport> GetGrantPeriodAsync(
        Guid companyId, Guid grantId, DateTime periodStart, DateTime periodEnd,
        CancellationToken ct = default, Guid? costCentreId = null)
    {
        if (periodStart == default || periodEnd == default || periodStart.Date > periodEnd.Date ||
            (periodEnd.Date - periodStart.Date).TotalDays > 3660)
            throw new ArgumentException("A valid grant reporting period of no more than ten years is required.");

        var start = periodStart.Date;
        var endExclusive = periodEnd.Date.AddDays(1);
        var grant = await _db.Grants.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == grantId && x.CompanyId == companyId, ct)
            ?? throw new InvalidOperationException("Grant not found in the authenticated company.");
        if (costCentreId.HasValue && !await _db.CostCentres.AnyAsync(
            x => x.Id == costCentreId.Value && x.CompanyId == companyId, ct))
            throw new InvalidOperationException("The selected grant cost centre is not in the authenticated company.");

        var firstYear = start.Year;
        var lastYear = periodEnd.Date.Year;
        var budgetLines = await _db.GrantBudgetLines.AsNoTracking()
            .Where(x => x.GrantId == grantId && x.PeriodYear >= firstYear && x.PeriodYear <= lastYear &&
                (!costCentreId.HasValue || x.CostCentreId == costCentreId.Value))
            .ToListAsync(ct);
        var budgetAccountIdsForPeriod = budgetLines.Select(x => x.GlAccountId).Distinct().ToList();
        var ownedBudgetAccountCount = await _db.GlAccounts.AsNoTracking()
            .CountAsync(x => x.CompanyId == companyId && budgetAccountIdsForPeriod.Contains(x.Id), ct);
        if (ownedBudgetAccountCount != budgetAccountIdsForPeriod.Count)
            throw new InvalidOperationException("Every grant budget account must belong to the selected company; cross-company budget dimensions are rejected.");

        var monthlyScheduleKeys = budgetLines.Where(x => x.PeriodMonth.HasValue)
            .Select(x => (x.GlAccountId, x.CostCentreId, x.PeriodYear)).ToHashSet();
        var selectedBudget = new Dictionary<(Guid AccountId, Guid? CostCentreId), decimal>();
        var coveredMonths = new Dictionary<(Guid AccountId, Guid? CostCentreId), HashSet<(int Year, int Month)>>();
        var excludedAnnualBudget = false;
        var excludedAnnualKeys = new HashSet<(Guid AccountId, Guid? CostCentreId)>();

        foreach (var line in budgetLines)
        {
            var key = (line.GlAccountId, line.CostCentreId);
            if (line.PeriodMonth.HasValue)
            {
                var month = line.PeriodMonth.Value;
                var monthStart = new DateTime(line.PeriodYear, month, 1);
                var monthEndExclusive = monthStart.AddMonths(1);
                if (monthStart >= endExclusive || monthEndExclusive <= start) continue;
                selectedBudget[key] = selectedBudget.GetValueOrDefault(key) + line.BudgetAmount;
                if (!coveredMonths.TryGetValue(key, out var months))
                    coveredMonths[key] = months = new HashSet<(int Year, int Month)>();
                months.Add((line.PeriodYear, month));
                continue;
            }

            var yearStart = new DateTime(line.PeriodYear, 1, 1);
            var yearEndExclusive = yearStart.AddYears(1);
            if (monthlyScheduleKeys.Contains((line.GlAccountId, line.CostCentreId, line.PeriodYear)))
                continue;
            if (start <= yearStart && endExclusive >= yearEndExclusive)
                selectedBudget[key] = selectedBudget.GetValueOrDefault(key) + line.BudgetAmount;
            else
            {
                excludedAnnualBudget = true;
                excludedAnnualKeys.Add(key);
            }
        }

        var actuals = await _db.JournalEntries.AsNoTracking()
            .Where(j => j.CompanyId == companyId &&
                (j.Status == JournalStatus.Posted || j.Status == JournalStatus.Reversed) &&
                j.Source != JournalSource.YearEnd &&
                j.EntryDate >= start && j.EntryDate < endExclusive)
            .SelectMany(j => j.Lines)
            .Where(line => line.GrantId == grantId &&
                (!costCentreId.HasValue || line.CostCentreId == costCentreId.Value))
            .GroupBy(line => new { line.GlAccountId, line.CostCentreId })
            .Select(group => new
            {
                AccountId = group.Key.GlAccountId,
                CostCentreId = group.Key.CostCentreId,
                Actual = group.Sum(line => line.BaseDebit - line.BaseCredit)
            })
            .ToDictionaryAsync(x => (x.AccountId, x.CostCentreId), x => x.Actual, ct);

        var dimensionKeys = selectedBudget.Keys
            .Union(excludedAnnualKeys)
            .Union(actuals.Keys)
            .Distinct().ToList();
        var accountIds = dimensionKeys.Select(x => x.AccountId).Distinct().ToList();
        var costCentreIds = dimensionKeys.Where(x => x.CostCentreId.HasValue)
            .Select(x => x.CostCentreId!.Value).Distinct().ToList();
        var accounts = await _db.GlAccounts.AsNoTracking()
            .Where(x => x.CompanyId == companyId && accountIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, ct);
        var costCentres = await _db.CostCentres.AsNoTracking()
            .Where(x => x.CompanyId == companyId && costCentreIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, ct);

        var expectedMonths = new List<(int Year, int Month)>();
        var cursor = new DateTime(start.Year, start.Month, 1);
        var lastMonth = new DateTime(periodEnd.Year, periodEnd.Month, 1);
        while (cursor <= lastMonth)
        {
            expectedMonths.Add((cursor.Year, cursor.Month));
            cursor = cursor.AddMonths(1);
        }

        var rows = dimensionKeys.Select(key =>
        {
            var budget = selectedBudget.GetValueOrDefault(key);
            var actual = actuals.GetValueOrDefault(key);
            var account = accounts.GetValueOrDefault(key.AccountId);
            var costCentre = key.CostCentreId.HasValue
                ? costCentres.GetValueOrDefault(key.CostCentreId.Value) : null;
            return new BudgetPerformanceLine(
                costCentre?.Code ?? "UNALLOCATED", costCentre?.Name ?? "Unallocated cost centre",
                account?.Code ?? key.AccountId.ToString("N"), account?.Name ?? "Unknown account",
                budget, actual, budget - actual,
                budget == 0m ? 0m : Math.Round((budget - actual) / budget * 100m, 2),
                "Posted/reversed journal lines dated within the selected period and tagged to this grant, GL account and cost centre; budget uses matching cost-centre period rows or a full-calendar-year annual row.",
                actual > budget) { HasApprovedBudget = selectedBudget.ContainsKey(key) };
        }).OrderBy(x => x.DimensionCode, StringComparer.Ordinal)
          .ThenBy(x => x.AccountCode, StringComparer.Ordinal).ToList();

        var hasUnbudgetedActuals = actuals.Keys.Any(key => !selectedBudget.ContainsKey(key));
        var monthlyCoverageComplete = dimensionKeys.All(key =>
            !monthlyScheduleKeys.Any(x => x.GlAccountId == key.AccountId &&
                x.CostCentreId == key.CostCentreId) ||
            (coveredMonths.TryGetValue(key, out var months) && expectedMonths.All(months.Contains)));
        var hasUnresolvedCostCentre = dimensionKeys.Any(key =>
            key.CostCentreId.HasValue && !costCentres.ContainsKey(key.CostCentreId.Value));
        var hasUnresolvedAccount = dimensionKeys.Any(key => !accounts.ContainsKey(key.AccountId));
        var periodAlignedToMonths = start.Day == 1 &&
            endExclusive == new DateTime(periodEnd.Year, periodEnd.Month, 1).AddMonths(1);
        var comparable = rows.Count > 0 && !excludedAnnualBudget && !hasUnbudgetedActuals &&
            !hasUnresolvedCostCentre && !hasUnresolvedAccount && monthlyCoverageComplete &&
            (monthlyScheduleKeys.Count == 0 || periodAlignedToMonths);

        var basis = comparable
            ? "Period-aligned grant budget versus posted grant-tagged GL actuals by GL account and cost centre."
            : "Not fully comparable: annual budgets cannot be prorated into partial years, monthly schedules must cover every selected month and account/cost-centre combination, actual-only combinations remain visible, and unresolved or cross-company GL account/cost-centre references block comparison.";
        return Build(companyId, "grant", "Selected calendar period: cost-centre and GL-account periodised grant budget vs posted grant-tagged GL actuals",
            start, periodEnd.Date, null, comparable, basis, rows);
    }

    public async Task<BudgetPerformanceReport> GetProjectAsync(
        Guid companyId, Guid projectId, CancellationToken ct = default)
    {
        var project = await _db.Projects.AsNoTracking().FirstOrDefaultAsync(x => x.Id == projectId && x.CompanyId == companyId, ct)
            ?? throw new InvalidOperationException("Project not found in the authenticated company.");
        var (budget, actual, _) = await _projects.GetBudgetVsActualAsync(companyId, projectId, ct);
        var variance = budget - actual;
        var rows = new[]
        {
            new BudgetPerformanceLine(project.ProjectNo, project.Name, "PROJECT", "Approved billable value",
                budget, actual, variance, budget == 0m ? 0m : Math.Round(variance / budget * 100m, 2),
                "Approved timesheet hours multiplied by submitted bill rate; operational billable value, not posted project cost or GL actual",
                actual > budget)
        };
        return Build(companyId, "project", "Project-to-date operational billable value vs project budget (lifetime basis)",
            null, null, null, false,
            "Project actual is approved timesheet billable value. It is not payroll cost, project cost or a ledger actual. Periodised budget, cost actual, commitments and forecast remain separate work.",
            rows);
    }

    /// <summary>
    /// Reconciles a project budget to directly tagged posted expense GL activity, with a
    /// backwards-compatible fallback for untagged lines on an exclusive project cost centre.
    /// Shared cost-centre activity is never apportioned or presented as project cost.
    /// Approved timesheet billable value is returned separately and is not treated as GL cost.
    /// </summary>
    public async Task<ProjectGlBridgeReport> GetProjectGlBridgeAsync(
        Guid companyId, Guid projectId, CancellationToken ct = default)
    {
        var project = await _db.Projects.AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == projectId && x.CompanyId == companyId, ct)
            ?? throw new InvalidOperationException("Project not found in the authenticated company.");
        var periodStart = project.StartDate.Date;
        var periodEnd = (project.EndDate?.Date ?? DateTime.UtcNow.Date);
        if (periodEnd < periodStart)
            throw new InvalidOperationException("The project end date precedes its start date; project GL reconciliation is unavailable.");
        var endExclusive = periodEnd.AddDays(1);
        var billable = await _db.Timesheets.AsNoTracking()
            .Where(x => x.CompanyId == companyId && x.ProjectId == projectId && x.IsApproved &&
                x.Date >= periodStart && x.Date < endExclusive)
            .SumAsync(x => x.Hours * (x.BillRate ?? 0m), ct);

        var company = await _db.Companies.AsNoTracking()
            .FirstAsync(x => x.Id == companyId, ct);
        var allocationStatus = "NoDirectProjectAttribution";
        var projectPeriodComplete = project.Status == ProjectStatus.Completed &&
            project.EndDate.HasValue && project.EndDate.Value.Date <= DateTime.UtcNow.Date;
        var comparable = false;
        decimal? postedExpense = null;
        decimal? variance = null;
        var accountLines = new List<ProjectGlBridgeAccountLine>();

        var directLineCount = await (from line in _db.JournalLines.AsNoTracking()
            join journal in _db.JournalEntries.AsNoTracking() on line.JournalEntryId equals journal.Id
            join account in _db.GlAccounts.AsNoTracking() on line.GlAccountId equals account.Id
            where journal.CompanyId == companyId && account.CompanyId == companyId &&
                line.ProjectId == projectId && journal.EntryDate >= periodStart &&
                journal.EntryDate < endExclusive && journal.Source != JournalSource.YearEnd &&
                (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                account.Type == GlAccountType.Expense
            select line.Id).CountAsync(ct);

        var legacyCostCentreIsExclusive = false;
        if (project.CostCentreId.HasValue)
        {
            var projectCount = await _db.Projects.AsNoTracking().CountAsync(x =>
                x.CompanyId == companyId && x.CostCentreId == project.CostCentreId.Value, ct);
            legacyCostCentreIsExclusive = projectCount == 1;
        }

        if (directLineCount > 0 || legacyCostCentreIsExclusive)
        {
            var actuals = await (from line in _db.JournalLines.AsNoTracking()
                join journal in _db.JournalEntries.AsNoTracking() on line.JournalEntryId equals journal.Id
                join account in _db.GlAccounts.AsNoTracking() on line.GlAccountId equals account.Id
                where journal.CompanyId == companyId && account.CompanyId == companyId &&
                    (line.ProjectId == projectId ||
                        (legacyCostCentreIsExclusive && !line.ProjectId.HasValue &&
                            line.CostCentreId == project.CostCentreId)) &&
                    journal.EntryDate >= periodStart && journal.EntryDate < endExclusive &&
                    journal.Source != JournalSource.YearEnd &&
                    (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                    account.Type == GlAccountType.Expense
                group line by new { account.Code, account.Name } into grouped
                select new ProjectGlBridgeAccountLine(grouped.Key.Code, grouped.Key.Name,
                    grouped.Sum(x => x.BaseDebit - x.BaseCredit))).ToListAsync(ct);
            accountLines = actuals.OrderBy(x => x.AccountCode, StringComparer.Ordinal).ToList();
            postedExpense = accountLines.Sum(x => x.PostedExpense);
            // A lifetime project budget cannot be compared with partial-life actuals.
            // Keep the GL bridge visible, but withhold the variance until the project period ends.
            comparable = projectPeriodComplete;
            variance = comparable ? project.Budget - postedExpense.Value : null;
            allocationStatus = directLineCount > 0
                ? legacyCostCentreIsExclusive
                    ? "DirectProjectTagWithExclusiveLegacyCostCentre"
                    : "DirectProjectTag"
                : "ExclusiveProjectCostCentreLegacy";
        }
        else if (project.CostCentreId.HasValue)
        {
            allocationStatus = "SharedCostCentreNotAllocated";
        }
        else
        {
            allocationStatus = "NoProjectCostCentre";
        }

        var basis = comparable
            ? "Completed-project lifetime budget compared with posted/reversed expense journal lines directly tagged to this project, plus legacy untagged lines from an exclusive project cost centre where available. Approved timesheet billable value is a separate operational measure, not payroll cost."
            : allocationStatus == "SharedCostCentreNotAllocated"
                ? "Not comparable: the cost centre is shared and no direct ProjectId-tagged expense journal lines exist for the period. Shared GL expense is deliberately not apportioned."
                : !projectPeriodComplete && postedExpense.HasValue
                    ? "Not comparable: the project is still open or has no completed end date, so lifetime budget cannot be compared with partial-life posted costs. Directly attributed GL costs remain visible."
                    : "Not comparable: no direct project-tagged expense journal lines or exclusive legacy project cost-centre activity exist. Approved timesheet billable value is not substituted for payroll or GL cost.";

        return new ProjectGlBridgeReport(companyId, projectId, project.ProjectNo, project.Name,
            company.FunctionalCurrency, periodStart, periodEnd, project.CostCentreId, project.Budget,
            postedExpense, variance, billable, comparable, allocationStatus, basis, accountLines);
    }

    private static BudgetPerformanceReport Build(
        Guid companyId, string scope, string periodBasis, DateTime? start, DateTime? end,
        int? year, bool comparable, string basisNote, IReadOnlyList<BudgetPerformanceLine> rows) =>
        new(companyId, scope, periodBasis, start, end, year, comparable, basisNote,
            rows.Sum(x => x.Budget), rows.Sum(x => x.Actual), rows.Sum(x => x.Variance), rows);
}
