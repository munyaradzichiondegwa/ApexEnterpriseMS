using ApexERP.Domain.Common;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services;

public sealed record ManagementScenarioAssumption(
    string Name, decimal MonthlyRevenueGrowthPercent, decimal MonthlyExpenseGrowthPercent);

public sealed record ManagementScenarioAnalysisRequest(
    DateTime AsOfDate, int HorizonMonths, IReadOnlyList<ManagementScenarioAssumption> Scenarios);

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

public sealed record ManagementScenarioResult(
    string Name, decimal MonthlyRevenueGrowthPercent, decimal MonthlyExpenseGrowthPercent,
    IReadOnlyList<ManagementScenarioMonth> Months, decimal TotalProjectedRevenue,
    decimal TotalProjectedOperatingExpense, decimal TotalProjectedOperatingResult);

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
            request.Scenarios == null || request.Scenarios.Count is < 1 or > 5)
            throw new ArgumentException("A company, completed as-of date, 1–24 month horizon and 1–5 scenarios are required.");
        if (_db.CurrentCompanyId.HasValue && _db.CurrentCompanyId.Value != companyId)
            throw new InvalidOperationException("Management scenario analysis is restricted to the authenticated legal company.");

        if (request.Scenarios.Any(x => string.IsNullOrWhiteSpace(x.Name) || x.Name.Trim().Length > 80 ||
            x.MonthlyRevenueGrowthPercent is < -100m or > 100m ||
            x.MonthlyExpenseGrowthPercent is < -100m or > 100m) ||
            request.Scenarios.Select(x => x.Name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != request.Scenarios.Count)
            throw new ArgumentException("Scenario names must be unique and monthly growth assumptions must be between -100% and 100%.");

        var asOf = request.AsOfDate.Date;
        var actualsStart = new DateTime(asOf.Year, asOf.Month, 1).AddMonths(-2);
        var endExclusive = ReportingDates.EndExclusive(asOf);
        var actuals = await (from line in _db.JournalLines.AsNoTracking()
            join journal in _db.JournalEntries.AsNoTracking() on line.JournalEntryId equals journal.Id
            join account in _db.GlAccounts.AsNoTracking() on line.GlAccountId equals account.Id
            where journal.CompanyId == companyId && account.CompanyId == companyId &&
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
        // Return a continuous three-month series. Months with no postings are zero-activity
        // periods, not missing observations that should disappear from management trend charts.
        var monthlyActuals = Enumerable.Range(0, 3).Select(offset =>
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
            throw new InvalidOperationException("No posted income or expense activity exists in the trailing three-month baseline; a scenario cannot be produced.");

        var company = await _db.Companies.AsNoTracking().FirstAsync(x => x.Id == companyId, ct);
        var averageRevenue = Math.Max(0m, actualRevenue) / 3m;
        var averageExpense = Math.Max(0m, actualExpense) / 3m;
        var forecastStart = new DateTime(asOf.Year, asOf.Month, 1).AddMonths(1);
        var scenarios = request.Scenarios.Select(assumption =>
        {
            var revenue = averageRevenue;
            var expense = averageExpense;
            var months = new List<ManagementScenarioMonth>(request.HorizonMonths);
            for (var month = 1; month <= request.HorizonMonths; month++)
            {
                revenue *= 1m + assumption.MonthlyRevenueGrowthPercent / 100m;
                expense *= 1m + assumption.MonthlyExpenseGrowthPercent / 100m;
                // Derive the displayed result from the displayed components so that
                // every month and the summed scenario reconcile to the cent.
                var displayedRevenue = Math.Round(revenue, 2);
                var displayedExpense = Math.Round(expense, 2);
                months.Add(new ManagementScenarioMonth(month, forecastStart.AddMonths(month - 1),
                    displayedRevenue, displayedExpense, displayedRevenue - displayedExpense));
            }
            return new ManagementScenarioResult(assumption.Name.Trim(),
                assumption.MonthlyRevenueGrowthPercent, assumption.MonthlyExpenseGrowthPercent, months,
                months.Sum(x => x.ProjectedRevenue), months.Sum(x => x.ProjectedOperatingExpense),
                months.Sum(x => x.ProjectedOperatingResult));
        }).ToList();

        return new ManagementScenarioAnalysis(companyId, company.FunctionalCurrency,
            actualsStart, asOf, 3, actualRevenue, actualExpense, averageRevenue, averageExpense,
            forecastStart, request.HorizonMonths,
            "Baseline uses posted GL income and expense account balances for the trailing three calendar months, averaged evenly. Scenarios compound the user-entered monthly revenue and expense growth assumptions. Excludes seasonality, approved budgets, backlog, sales pipeline, payroll commitments, tax, working capital, FX remeasurement, capacity constraints, grant restrictions, public-sector appropriations and cash timing. This is a management what-if analysis, not an approved forecast or cash-flow statement.",
            scenarios)
        {
            MonthlyActuals = monthlyActuals,
            ActualAccountBreakdown = actualAccountBreakdown,
            MonthlyAccountBreakdown = monthlyAccountBreakdown
        };
    }
}
