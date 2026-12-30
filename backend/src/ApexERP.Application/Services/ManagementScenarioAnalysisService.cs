using ApexERP.Domain.Common;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services;

public sealed record ManagementScenarioAssumption(
    string Name, decimal MonthlyRevenueGrowthPercent, decimal MonthlyExpenseGrowthPercent);

public sealed record ManagementScenarioAnalysisRequest(
    DateTime AsOfDate, int HorizonMonths, IReadOnlyList<ManagementScenarioAssumption> Scenarios,
    Guid? GrantId = null, Guid? ProjectId = null, Guid? FundCentreId = null, Guid? CostCentreId = null,
    Guid? BranchId = null, Guid? SegmentId = null, int ActualsMonths = 3);

public sealed record ManagementScenarioMonth(
    int MonthNumber, DateTime PeriodStart, decimal ProjectedRevenue,
    decimal ProjectedOperatingExpense, decimal ProjectedOperatingResult);

public sealed record ManagementActualMonth(
    DateTime PeriodStart, decimal Revenue, decimal OperatingExpense, decimal OperatingResult);

public sealed record ManagementActualSource(string Source, decimal Amount, int JournalCount, int LineCount);

public sealed record ManagementActualAccount(
    Guid AccountId, string AccountCode, string AccountName, string AccountType,
    decimal Amount, int JournalCount, int LineCount)
{
    public IReadOnlyList<Guid> SourceJournalIds { get; init; } = Array.Empty<Guid>();
    public IReadOnlyList<ManagementActualSource> Sources { get; init; } = Array.Empty<ManagementActualSource>();
}

public sealed record ManagementActualAccountMonth(
    Guid AccountId, string AccountCode, string AccountName, string AccountType,
    DateTime PeriodStart, decimal Amount, int JournalCount, int LineCount)
{
    public IReadOnlyList<Guid> SourceJournalIds { get; init; } = Array.Empty<Guid>();
    public IReadOnlyList<ManagementActualSource> Sources { get; init; } = Array.Empty<ManagementActualSource>();
}

public sealed record ManagementScenarioAccountProjection(
    Guid AccountId, string AccountCode, string AccountName, string AccountType,
    DateTime PeriodStart, decimal ProjectedAmount);

public sealed record ManagementScenarioResult(
    string Name, decimal MonthlyRevenueGrowthPercent, decimal MonthlyExpenseGrowthPercent,
    IReadOnlyList<ManagementScenarioMonth> Months, decimal TotalProjectedRevenue,
    decimal TotalProjectedOperatingExpense, decimal TotalProjectedOperatingResult)
{
    public IReadOnlyList<ManagementScenarioAccountProjection> AccountProjections { get; init; } =
        Array.Empty<ManagementScenarioAccountProjection>();
}

public sealed record ManagementScenarioAnalysis(
    Guid CompanyId, string FunctionalCurrency, DateTime ActualsPeriodStart, DateTime ActualsPeriodEnd,
    int ActualsMonths, decimal ActualRevenue, decimal ActualOperatingExpense,
    decimal AverageMonthlyRevenue, decimal AverageMonthlyOperatingExpense,
    DateTime ForecastStart, int HorizonMonths, string BasisAndLimitations,
    IReadOnlyList<ManagementScenarioResult> Scenarios)
{
    public IReadOnlyList<ManagementActualMonth> MonthlyActuals { get; init; } =
        Array.Empty<ManagementActualMonth>();
    public IReadOnlyList<ManagementActualAccount> ActualAccountBreakdown { get; init; } =
        Array.Empty<ManagementActualAccount>();
    public IReadOnlyList<ManagementActualAccountMonth> MonthlyAccountBreakdown { get; init; } =
        Array.Empty<ManagementActualAccountMonth>();
    public string ActualsScope { get; init; } = "company-wide";
}

/// <summary>
/// Transparent, assumption-driven management planning scenarios based on posted GL actuals.
/// This is not an approved budget, statistical forecast, cash forecast or IFRS measurement model.
/// </summary>
public sealed class ManagementScenarioAnalysisService
{
    private readonly ApexErpDbContext _db;

    public ManagementScenarioAnalysisService(ApexErpDbContext db) => _db = db;

    public async Task<ManagementScenarioAnalysis> RunAsync(
        Guid companyId, ManagementScenarioAnalysisRequest request, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty || request.AsOfDate == default ||
            request.AsOfDate.Date > DateTime.UtcNow.Date ||
            request.HorizonMonths is < 1 or > 24 ||
            request.ActualsMonths is < 1 or > 36 ||
            request.Scenarios == null || request.Scenarios.Count is < 1 or > 5)
            throw new ArgumentException("A company, completed as-of date, 1–24 month horizon and 1–5 scenarios are required.");
        if (_db.CurrentCompanyId != companyId)
            throw new InvalidOperationException("Management scenario analysis requires an authenticated legal-company context matching the requested company.");
        await ReconciliationService.EnsureExactJournalReversalEvidenceAsync(
            _db.JournalEntries, new[] { companyId }, ct, "Management scenario analysis");

        if ((request.GrantId.HasValue ? 1 : 0) + (request.ProjectId.HasValue ? 1 : 0) +
            (request.FundCentreId.HasValue ? 1 : 0) > 1)
            throw new ArgumentException("Select only one primary grant, project or fund-centre scenario scope; a cost centre may further narrow that scope.");
        if (request.GrantId.HasValue && !await _db.Grants.AnyAsync(x => x.Id == request.GrantId && x.CompanyId == companyId, ct))
            throw new InvalidOperationException("The selected grant is not in the authenticated company.");
        if (request.ProjectId.HasValue && !await _db.Projects.AnyAsync(x => x.Id == request.ProjectId && x.CompanyId == companyId, ct))
            throw new InvalidOperationException("The selected project is not in the authenticated company.");
        if (request.FundCentreId.HasValue && !await _db.FundCentres.AnyAsync(x => x.Id == request.FundCentreId && x.CompanyId == companyId, ct))
            throw new InvalidOperationException("The selected fund centre is not in the authenticated company.");
        if (request.CostCentreId.HasValue && !await _db.CostCentres.AnyAsync(x => x.Id == request.CostCentreId && x.CompanyId == companyId, ct))
            throw new InvalidOperationException("The selected cost centre is not in the authenticated company.");
        if (request.BranchId.HasValue && !await _db.OrganisationalBranches.AnyAsync(x => x.Id == request.BranchId && x.CompanyId == companyId, ct))
            throw new InvalidOperationException("The selected branch is not in the authenticated company.");
        if (request.SegmentId.HasValue && !await _db.Segments.AnyAsync(x => x.Id == request.SegmentId && x.CompanyId == companyId, ct))
            throw new InvalidOperationException("The selected segment is not in the authenticated company.");

        if (request.Scenarios.Any(x => string.IsNullOrWhiteSpace(x.Name) || x.Name.Trim().Length > 80 ||
            x.MonthlyRevenueGrowthPercent is < -100m or > 100m ||
            x.MonthlyExpenseGrowthPercent is < -100m or > 100m) ||
            request.Scenarios.Select(x => x.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != request.Scenarios.Count)
            throw new ArgumentException("Scenario names must be unique and monthly growth assumptions must be between -100% and 100%.");

        var asOf = request.AsOfDate.Date;
        // Compare like-for-like full months. Including a partial as-of month in the
        // average would systematically understate the monthly run-rate and distort
        // every account-level scenario projection.
        var currentMonthStart = new DateTime(asOf.Year, asOf.Month, 1);
        var actualsStart = currentMonthStart.AddMonths(-request.ActualsMonths);
        var actualsEnd = currentMonthStart.AddDays(-1);
        var endExclusive = currentMonthStart;
        var actuals = await (from line in _db.JournalLines.AsNoTracking()
            join journal in _db.JournalEntries.AsNoTracking() on line.JournalEntryId equals journal.Id
            join account in _db.GlAccounts.AsNoTracking() on line.GlAccountId equals account.Id
            where journal.CompanyId == companyId && account.CompanyId == companyId &&
                (!request.GrantId.HasValue || line.GrantId == request.GrantId.Value) &&
                (!request.ProjectId.HasValue || line.ProjectId == request.ProjectId.Value) &&
                (!request.FundCentreId.HasValue || line.FundCentreId == request.FundCentreId.Value) &&
                (!request.CostCentreId.HasValue || line.CostCentreId == request.CostCentreId.Value) &&
                (!request.BranchId.HasValue || _db.CostCentres.Any(dimension => dimension.CompanyId == companyId && dimension.Id == line.CostCentreId && dimension.BranchId == request.BranchId.Value)) &&
                (!request.SegmentId.HasValue || _db.CostCentres.Any(dimension => dimension.CompanyId == companyId && dimension.Id == line.CostCentreId && dimension.SegmentId == request.SegmentId.Value)) &&
                (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                journal.Source != JournalSource.YearEnd &&
                journal.EntryDate >= actualsStart && journal.EntryDate < endExclusive &&
                (account.Type == GlAccountType.Income || account.Type == GlAccountType.Expense)
            group line by account.Type into g
            select new
            {
                Type = g.Key,
                Amount = g.Key == GlAccountType.Income
                    ? g.Sum(x => x.BaseCredit - x.BaseDebit)
                    : g.Sum(x => x.BaseDebit - x.BaseCredit)
            }).ToListAsync(ct);

        var monthlyActualRows = await (from line in _db.JournalLines.AsNoTracking()
            join journal in _db.JournalEntries.AsNoTracking() on line.JournalEntryId equals journal.Id
            join account in _db.GlAccounts.AsNoTracking() on line.GlAccountId equals account.Id
            where journal.CompanyId == companyId && account.CompanyId == companyId &&
                (!request.GrantId.HasValue || line.GrantId == request.GrantId.Value) &&
                (!request.ProjectId.HasValue || line.ProjectId == request.ProjectId.Value) &&
                (!request.FundCentreId.HasValue || line.FundCentreId == request.FundCentreId.Value) &&
                (!request.CostCentreId.HasValue || line.CostCentreId == request.CostCentreId.Value) &&
                (!request.BranchId.HasValue || _db.CostCentres.Any(dimension => dimension.CompanyId == companyId && dimension.Id == line.CostCentreId && dimension.BranchId == request.BranchId.Value)) &&
                (!request.SegmentId.HasValue || _db.CostCentres.Any(dimension => dimension.CompanyId == companyId && dimension.Id == line.CostCentreId && dimension.SegmentId == request.SegmentId.Value)) &&
                (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                journal.Source != JournalSource.YearEnd &&
                journal.EntryDate >= actualsStart && journal.EntryDate < endExclusive &&
                (account.Type == GlAccountType.Income || account.Type == GlAccountType.Expense)
            group line by new { journal.EntryDate.Year, journal.EntryDate.Month, account.Type } into g
            select new
            {
                g.Key.Year, g.Key.Month, Type = g.Key.Type,
                Amount = g.Key.Type == GlAccountType.Income
                    ? g.Sum(x => x.BaseCredit - x.BaseDebit)
                    : g.Sum(x => x.BaseDebit - x.BaseCredit)
            }).ToListAsync(ct);
        // Return a continuous series across the selected baseline. Months with no postings are
        // zero-activity periods, not missing observations that should disappear from trend charts.
        var monthlyActuals = Enumerable.Range(0, request.ActualsMonths).Select(offset =>
        {
            var period = actualsStart.AddMonths(offset);
            var rows = monthlyActualRows.Where(x => x.Year == period.Year && x.Month == period.Month).ToList();
            var revenue = rows.Where(x => x.Type == GlAccountType.Income).Sum(x => x.Amount);
            var expense = rows.Where(x => x.Type == GlAccountType.Expense).Sum(x => x.Amount);
            return new ManagementActualMonth(period, revenue, expense, revenue - expense);
        }).ToList();

        var actualAccountRows = await (from line in _db.JournalLines.AsNoTracking()
            join journal in _db.JournalEntries.AsNoTracking() on line.JournalEntryId equals journal.Id
            join account in _db.GlAccounts.AsNoTracking() on line.GlAccountId equals account.Id
            where journal.CompanyId == companyId && account.CompanyId == companyId &&
                (!request.GrantId.HasValue || line.GrantId == request.GrantId.Value) &&
                (!request.ProjectId.HasValue || line.ProjectId == request.ProjectId.Value) &&
                (!request.FundCentreId.HasValue || line.FundCentreId == request.FundCentreId.Value) &&
                (!request.CostCentreId.HasValue || line.CostCentreId == request.CostCentreId.Value) &&
                (!request.BranchId.HasValue || _db.CostCentres.Any(dimension => dimension.CompanyId == companyId && dimension.Id == line.CostCentreId && dimension.BranchId == request.BranchId.Value)) &&
                (!request.SegmentId.HasValue || _db.CostCentres.Any(dimension => dimension.CompanyId == companyId && dimension.Id == line.CostCentreId && dimension.SegmentId == request.SegmentId.Value)) &&
                (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                journal.Source != JournalSource.YearEnd &&
                journal.EntryDate >= actualsStart && journal.EntryDate < endExclusive &&
                (account.Type == GlAccountType.Income || account.Type == GlAccountType.Expense)
            group new { line, journal } by new
            {
                account.Id, account.Code, account.Name, account.Type
            } into grouped
            select new
            {
                grouped.Key.Id, grouped.Key.Code, grouped.Key.Name, Type = grouped.Key.Type,
                Amount = grouped.Key.Type == GlAccountType.Income
                    ? grouped.Sum(x => x.line.BaseCredit - x.line.BaseDebit)
                    : grouped.Sum(x => x.line.BaseDebit - x.line.BaseCredit),
                JournalCount = grouped.Select(x => x.journal.Id).Distinct().Count(),
                LineCount = grouped.Count()
            }).ToListAsync(ct);
        // Preserve exact source-journal identities for controlled drill-through. Counts alone
        // are not sufficient evidence when a reviewer needs to trace a reported balance.
        var sourceJournalLinks = await (from line in _db.JournalLines.AsNoTracking()
            join journal in _db.JournalEntries.AsNoTracking() on line.JournalEntryId equals journal.Id
            join account in _db.GlAccounts.AsNoTracking() on line.GlAccountId equals account.Id
            where journal.CompanyId == companyId && account.CompanyId == companyId &&
                (!request.GrantId.HasValue || line.GrantId == request.GrantId.Value) &&
                (!request.ProjectId.HasValue || line.ProjectId == request.ProjectId.Value) &&
                (!request.FundCentreId.HasValue || line.FundCentreId == request.FundCentreId.Value) &&
                (!request.CostCentreId.HasValue || line.CostCentreId == request.CostCentreId.Value) &&
                (!request.BranchId.HasValue || _db.CostCentres.Any(dimension => dimension.CompanyId == companyId && dimension.Id == line.CostCentreId && dimension.BranchId == request.BranchId.Value)) &&
                (!request.SegmentId.HasValue || _db.CostCentres.Any(dimension => dimension.CompanyId == companyId && dimension.Id == line.CostCentreId && dimension.SegmentId == request.SegmentId.Value)) &&
                (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                journal.Source != JournalSource.YearEnd &&
                journal.EntryDate >= actualsStart && journal.EntryDate < endExclusive &&
                (account.Type == GlAccountType.Income || account.Type == GlAccountType.Expense)
            select new { AccountId = account.Id, journal.EntryDate.Year, journal.EntryDate.Month, JournalId = journal.Id })
            .Distinct().ToListAsync(ct);
        var accountSourceIds = sourceJournalLinks.GroupBy(x => x.AccountId)
            .ToDictionary(x => x.Key, x => (IReadOnlyList<Guid>)x.Select(y => y.JournalId).OrderBy(y => y).ToList());
        var monthlySourceIds = sourceJournalLinks.GroupBy(x => (x.AccountId, x.Year, x.Month))
            .ToDictionary(x => x.Key, x => (IReadOnlyList<Guid>)x.Select(y => y.JournalId).OrderBy(y => y).ToList());

        // Keep source-module amounts traceable to the same ledger population as the account totals.
        var sourceRows = await (from line in _db.JournalLines.AsNoTracking()
            join journal in _db.JournalEntries.AsNoTracking() on line.JournalEntryId equals journal.Id
            join account in _db.GlAccounts.AsNoTracking() on line.GlAccountId equals account.Id
            where journal.CompanyId == companyId && account.CompanyId == companyId &&
                (!request.GrantId.HasValue || line.GrantId == request.GrantId.Value) &&
                (!request.ProjectId.HasValue || line.ProjectId == request.ProjectId.Value) &&
                (!request.FundCentreId.HasValue || line.FundCentreId == request.FundCentreId.Value) &&
                (!request.CostCentreId.HasValue || line.CostCentreId == request.CostCentreId.Value) &&
                (!request.BranchId.HasValue || _db.CostCentres.Any(dimension => dimension.CompanyId == companyId && dimension.Id == line.CostCentreId && dimension.BranchId == request.BranchId.Value)) &&
                (!request.SegmentId.HasValue || _db.CostCentres.Any(dimension => dimension.CompanyId == companyId && dimension.Id == line.CostCentreId && dimension.SegmentId == request.SegmentId.Value)) &&
                (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                journal.Source != JournalSource.YearEnd &&
                journal.EntryDate >= actualsStart && journal.EntryDate < endExclusive &&
                (account.Type == GlAccountType.Income || account.Type == GlAccountType.Expense)
            group new { line, journal } by new
            {
                AccountId = account.Id, account.Type, journal.Source,
                journal.EntryDate.Year, journal.EntryDate.Month
            } into g
            select new
            {
                g.Key.AccountId, g.Key.Source, g.Key.Year, g.Key.Month,
                Amount = g.Key.Type == GlAccountType.Income
                    ? g.Sum(x => x.line.BaseCredit - x.line.BaseDebit)
                    : g.Sum(x => x.line.BaseDebit - x.line.BaseCredit),
                JournalCount = g.Select(x => x.journal.Id).Distinct().Count(),
                LineCount = g.Count()
            }).ToListAsync(ct);
        var accountSources = sourceRows.GroupBy(x => x.AccountId).ToDictionary(g => g.Key,
            g => (IReadOnlyList<ManagementActualSource>)g.GroupBy(x => x.Source)
                .Select(s => new ManagementActualSource(s.Key.ToString(), s.Sum(x => x.Amount),
                    s.Sum(x => x.JournalCount), s.Sum(x => x.LineCount)))
                .OrderBy(x => x.Source, StringComparer.Ordinal).ToList());
        var monthSources = sourceRows.GroupBy(x => (x.AccountId, x.Year, x.Month)).ToDictionary(g => g.Key,
            g => (IReadOnlyList<ManagementActualSource>)g.Select(x => new ManagementActualSource(
                x.Source.ToString(), x.Amount, x.JournalCount, x.LineCount))
                .OrderBy(x => x.Source, StringComparer.Ordinal).ToList());

        var actualAccountBreakdown = actualAccountRows
            .Select(x => new ManagementActualAccount(x.Id, x.Code, x.Name, x.Type.ToString(),
                x.Amount, x.JournalCount, x.LineCount)
            {
                SourceJournalIds = accountSourceIds.GetValueOrDefault(x.Id, Array.Empty<Guid>()),
                Sources = accountSources.GetValueOrDefault(x.Id, Array.Empty<ManagementActualSource>())
            })
            .OrderBy(x => x.AccountType, StringComparer.Ordinal)
            .ThenBy(x => x.AccountCode, StringComparer.Ordinal).ToList();

        var monthlyAccountRows = await (from line in _db.JournalLines.AsNoTracking()
            join journal in _db.JournalEntries.AsNoTracking() on line.JournalEntryId equals journal.Id
            join account in _db.GlAccounts.AsNoTracking() on line.GlAccountId equals account.Id
            where journal.CompanyId == companyId && account.CompanyId == companyId &&
                (!request.GrantId.HasValue || line.GrantId == request.GrantId.Value) &&
                (!request.ProjectId.HasValue || line.ProjectId == request.ProjectId.Value) &&
                (!request.FundCentreId.HasValue || line.FundCentreId == request.FundCentreId.Value) &&
                (!request.CostCentreId.HasValue || line.CostCentreId == request.CostCentreId.Value) &&
                (!request.BranchId.HasValue || _db.CostCentres.Any(dimension => dimension.CompanyId == companyId && dimension.Id == line.CostCentreId && dimension.BranchId == request.BranchId.Value)) &&
                (!request.SegmentId.HasValue || _db.CostCentres.Any(dimension => dimension.CompanyId == companyId && dimension.Id == line.CostCentreId && dimension.SegmentId == request.SegmentId.Value)) &&
                (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                journal.Source != JournalSource.YearEnd &&
                journal.EntryDate >= actualsStart && journal.EntryDate < endExclusive &&
                (account.Type == GlAccountType.Income || account.Type == GlAccountType.Expense)
            group new { line, journal } by new
            {
                account.Id, account.Code, account.Name, account.Type,
                journal.EntryDate.Year, journal.EntryDate.Month
            } into grouped
            select new
            {
                grouped.Key.Id, grouped.Key.Code, grouped.Key.Name, Type = grouped.Key.Type,
                grouped.Key.Year, grouped.Key.Month,
                Amount = grouped.Key.Type == GlAccountType.Income
                    ? grouped.Sum(x => x.line.BaseCredit - x.line.BaseDebit)
                    : grouped.Sum(x => x.line.BaseDebit - x.line.BaseCredit),
                JournalCount = grouped.Select(x => x.journal.Id).Distinct().Count(),
                LineCount = grouped.Count()
            }).ToListAsync(ct);
        var monthlyAccountBreakdown = monthlyAccountRows
            .Select(x => new ManagementActualAccountMonth(x.Id, x.Code, x.Name, x.Type.ToString(),
                new DateTime(x.Year, x.Month, 1), x.Amount, x.JournalCount, x.LineCount)
            {
                SourceJournalIds = monthlySourceIds.GetValueOrDefault(
                    (x.Id, x.Year, x.Month), Array.Empty<Guid>()),
                Sources = monthSources.GetValueOrDefault((x.Id, x.Year, x.Month), Array.Empty<ManagementActualSource>())
            })
            .OrderBy(x => x.PeriodStart).ThenBy(x => x.AccountType, StringComparer.Ordinal)
            .ThenBy(x => x.AccountCode, StringComparer.Ordinal).ToList();

        var actualRevenue = actuals.Where(x => x.Type == GlAccountType.Income).Sum(x => x.Amount);
        var actualExpense = actuals.Where(x => x.Type == GlAccountType.Expense).Sum(x => x.Amount);
        if (actualRevenue <= 0m && actualExpense <= 0m)
            throw new InvalidOperationException($"No posted income or expense activity exists in the trailing {request.ActualsMonths}-month baseline; a scenario cannot be produced.");

        var company = await _db.Companies.AsNoTracking().FirstAsync(x => x.Id == companyId, ct);
        var averageRevenue = Math.Max(0m, actualRevenue) / request.ActualsMonths;
        var averageExpense = Math.Max(0m, actualExpense) / request.ActualsMonths;
        var forecastStart = new DateTime(asOf.Year, asOf.Month, 1).AddMonths(1);
        var scenarios = request.Scenarios.Select(assumption =>
        {
            var accountBalances = actualAccountBreakdown.ToDictionary(x => x.AccountId,
                x => x.Amount / request.ActualsMonths);
            var months = new List<ManagementScenarioMonth>(request.HorizonMonths);
            var accountProjections = new List<ManagementScenarioAccountProjection>(
                request.HorizonMonths * actualAccountBreakdown.Count);
            for (var month = 1; month <= request.HorizonMonths; month++)
            {
                var periodStart = forecastStart.AddMonths(month - 1);
                foreach (var account in actualAccountBreakdown)
                {
                    var growth = account.AccountType == GlAccountType.Income.ToString()
                        ? assumption.MonthlyRevenueGrowthPercent : assumption.MonthlyExpenseGrowthPercent;
                    var unroundedProjection = accountBalances[account.AccountId] * (1m + growth / 100m);
                    accountBalances[account.AccountId] = unroundedProjection;
                    var projected = Math.Round(unroundedProjection, 2);
                    accountProjections.Add(new ManagementScenarioAccountProjection(
                        account.AccountId, account.AccountCode, account.AccountName, account.AccountType,
                        periodStart, projected));
                }
                var displayedRevenue = accountProjections.Where(x => x.PeriodStart == periodStart &&
                    x.AccountType == GlAccountType.Income.ToString()).Sum(x => x.ProjectedAmount);
                var displayedExpense = accountProjections.Where(x => x.PeriodStart == periodStart &&
                    x.AccountType == GlAccountType.Expense.ToString()).Sum(x => x.ProjectedAmount);
                months.Add(new ManagementScenarioMonth(month, periodStart,
                    displayedRevenue, displayedExpense, displayedRevenue - displayedExpense));
            }
            return new ManagementScenarioResult(assumption.Name.Trim(),
                assumption.MonthlyRevenueGrowthPercent, assumption.MonthlyExpenseGrowthPercent, months,
                months.Sum(x => x.ProjectedRevenue), months.Sum(x => x.ProjectedOperatingExpense),
                months.Sum(x => x.ProjectedOperatingResult))
            {
                AccountProjections = accountProjections
            };
        }).ToList();

        return new ManagementScenarioAnalysis(companyId, company.FunctionalCurrency,
            actualsStart, actualsEnd, request.ActualsMonths, actualRevenue, actualExpense, averageRevenue, averageExpense,
            forecastStart, request.HorizonMonths,
            $"Baseline uses posted GL income and expense account balances for the trailing {request.ActualsMonths} completed calendar months before the as-of month, averaged evenly, within the selected company or grant/project/fund-centre/cost-centre scope. Scenarios compound user-entered monthly growth assumptions by GL account and return monthly account-level projections that reconcile to the scenario totals. Approved grant and public-sector budgets can be compared separately over an aligned forecast horizon in the management dashboard; they do not constrain or alter the scenario assumptions. The model excludes seasonality, backlog, sales pipeline, payroll commitments, tax, working capital, FX remeasurement, capacity constraints, grant restrictions and cash timing. This is a management what-if analysis, not an approved forecast or cash-flow statement.",
            scenarios)
        {
            MonthlyActuals = monthlyActuals,
            ActualAccountBreakdown = actualAccountBreakdown,
            MonthlyAccountBreakdown = monthlyAccountBreakdown,
            ActualsScope = request.GrantId.HasValue ? "grant" : request.ProjectId.HasValue ? "project" :
                request.FundCentreId.HasValue ? "fund-centre" : request.CostCentreId.HasValue ? "cost-centre" :
                request.BranchId.HasValue ? "branch" : request.SegmentId.HasValue ? "segment" : "company-wide"
        };
    }
}
