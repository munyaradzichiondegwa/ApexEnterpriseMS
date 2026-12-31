using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services;

public sealed record FiscalYearPeriodsResult(DateTime FiscalYearStart, DateTime FiscalYearEnd, IReadOnlyList<AccountingPeriod> Periods);
public sealed record FiscalYearCloseResult(DateTime FiscalYearStart, DateTime FiscalYearEnd, Guid RetainedEarningsAccountId, JournalEntry? ClosingJournal, bool AlreadyClosed);
public sealed record FiscalYearOpeningBalanceLine(Guid AccountId, string Code, string Name, GlAccountType Type, decimal Debit, decimal Credit, decimal NetDebitBalance);
public sealed record FiscalYearOpeningBalanceResult(DateTime FiscalYearStart, DateTime OpeningBalanceAsOf, IReadOnlyList<FiscalYearOpeningBalanceLine> Accounts, decimal NetDebitDifference, bool IsBalanced);

/// <summary>
/// Company-scoped fiscal-year preparation and P&amp;L close. The retained-earnings destination is explicit company
/// configuration; no account is inferred from a code or name. The closing journal is posted through the single
/// GlPostingService ledger writer and is idempotent for a fiscal-year reference.
/// </summary>
public sealed class FiscalYearCloseService
{
    public const string RetainedEarningsAccountSetting = "gl.yearEnd.retainedEarningsAccountId";
    private readonly ApexErpDbContext _db;
    private readonly GlPostingService _gl;
    private readonly AuditService _audit;

    public FiscalYearCloseService(ApexErpDbContext db, GlPostingService gl, AuditService audit)
    {
        _db = db;
        _gl = gl;
        _audit = audit;
    }

    private async Task<Company> GetCompanyAsync(Guid companyId, CancellationToken ct)
    {
        if (companyId == Guid.Empty || _db.CurrentCompanyId != companyId)
            throw new UnauthorizedAccessException("Fiscal-year operations must use the authenticated company context.");
        var company = await _db.Companies.FirstOrDefaultAsync(c => c.Id == companyId, ct)
            ?? throw new InvalidOperationException("Company not found in the authenticated tenant.");
        if (company.FiscalYearStartMonth is < 1 or > 12)
            throw new InvalidOperationException("Configure a valid fiscal-year start month (1–12) before year-end processing.");
        return company;
    }

    private static (DateTime Start, DateTime End) GetFiscalYear(DateTime asOfDate, int startMonth)
    {
        var start = FiscalCalendar.FiscalYearStart(asOfDate, startMonth);
        return (start, start.AddYears(1).AddDays(-1));
    }

    private static bool AllowsSource(GlAccount account, JournalSource source)
    {
        if (string.IsNullOrWhiteSpace(account.AllowedSourcesCsv)) return true;
        return account.AllowedSourcesCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(value => Enum.TryParse<JournalSource>(value, true, out var allowed) && allowed == source);
    }

    public async Task<GlAccount?> GetRetainedEarningsAccountAsync(Guid companyId, CancellationToken ct = default)
    {
        await GetCompanyAsync(companyId, ct);
        var setting = await _db.CompanySettings.FirstOrDefaultAsync(s =>
            s.CompanyId == companyId && s.Key == RetainedEarningsAccountSetting, ct);
        if (setting == null || !Guid.TryParse(setting.Value, out var accountId)) return null;
        return await _db.GlAccounts.FirstOrDefaultAsync(a => a.CompanyId == companyId && a.Id == accountId, ct);
    }

    public async Task<GlAccount> ConfigureRetainedEarningsAccountAsync(Guid companyId, Guid userId, Guid accountId, CancellationToken ct = default)
    {
        await GetCompanyAsync(companyId, ct);
        if (accountId == Guid.Empty) throw new InvalidOperationException("Select an existing retained-earnings account.");
        var account = await _db.GlAccounts.FirstOrDefaultAsync(a => a.CompanyId == companyId && a.Id == accountId, ct)
            ?? throw new InvalidOperationException("The selected account does not belong to this company.");
        if (account.Type != GlAccountType.Equity || !account.IsActive || !account.IsPostable)
            throw new InvalidOperationException("The retained-earnings destination must be an active, postable Equity account.");
        if (!AllowsSource(account, JournalSource.YearEnd))
            throw new InvalidOperationException("The retained-earnings account posting-source rules must permit YearEnd journals.");
        var existing = await _db.CompanySettings.FirstOrDefaultAsync(s =>
            s.CompanyId == companyId && s.Key == RetainedEarningsAccountSetting, ct);
        var before = existing?.Value;
        if (existing == null)
            _db.CompanySettings.Add(new CompanySetting { CompanyId = companyId, Key = RetainedEarningsAccountSetting, Value = account.Id.ToString(), CreatedBy = userId });
        else
        {
            existing.Value = account.Id.ToString();
            existing.UpdatedBy = userId;
            existing.UpdatedAt = DateTime.UtcNow;
        }
        _audit.Record(companyId, userId, "FiscalYearClose.RetainedEarningsAccountConfigured", "GL", nameof(GlAccount), account.Id,
            before: new { accountId = before }, after: new { accountId = account.Id, account.Code, account.Name });
        await _db.SaveChangesAsync(ct);
        return account;
    }

    /// <summary>Creates missing calendar-month rows for one company fiscal year; existing period status is never changed.</summary>
    public Task<FiscalYearPeriodsResult> EnsureFiscalYearPeriodsAsync(Guid companyId, Guid userId, DateTime asOfDate, CancellationToken ct = default)
    {
        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
            var company = await GetCompanyAsync(companyId, token);
            var (start, end) = GetFiscalYear(asOfDate, company.FiscalYearStartMonth);
            await _db.AcquireTransactionLockAsync($"fiscal-periods:{companyId:N}:{start:yyyyMMdd}", token);
            var periods = new List<AccountingPeriod>(12);
            for (var i = 0; i < 12; i++)
            {
                var monthStart = start.AddMonths(i);
                var monthEnd = monthStart.AddMonths(1).AddDays(-1);
                var period = await _db.AccountingPeriods.FirstOrDefaultAsync(p =>
                    p.CompanyId == companyId && p.Year == monthStart.Year && p.PeriodNo == monthStart.Month, token);
                if (period == null)
                {
                    period = new AccountingPeriod
                    {
                        CompanyId = companyId, Year = monthStart.Year, PeriodNo = monthStart.Month,
                        StartDate = monthStart, EndDate = monthEnd, Status = PeriodStatus.Open
                    };
                    _db.AccountingPeriods.Add(period);
                    _audit.Record(companyId, userId, "FiscalYear.PeriodCreated", "GL", nameof(AccountingPeriod), period.Id,
                        null, new { period.Year, period.PeriodNo, period.StartDate, period.EndDate, fiscalYearStart = start, fiscalYearEnd = end });
                }
                else if (period.StartDate.Date != monthStart.Date || period.EndDate.Date != monthEnd.Date)
                    throw new InvalidOperationException($"Accounting period {monthStart:yyyy-MM} has dates that do not match its calendar month. Resolve the period configuration before proceeding.");
                periods.Add(period);
            }
            await _db.SaveChangesAsync(token);
            return new FiscalYearPeriodsResult(start, end, periods);
        }, ct);
    }

    /// <summary>
    /// Posts the year-end P&amp;L transfer into the final, still-open month. All prior months must already be closed
    /// or locked. The final month is closed and locked separately after the close checklist is certified.
    /// </summary>
    public Task<FiscalYearCloseResult> CloseFiscalYearAsync(Guid companyId, Guid userId, DateTime fiscalYearEnd, CancellationToken ct = default)
    {
        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
            var company = await GetCompanyAsync(companyId, token);
            var (start, end) = GetFiscalYear(fiscalYearEnd, company.FiscalYearStartMonth);
            if (fiscalYearEnd.Date != end.Date)
                throw new InvalidOperationException($"The supplied date must be the configured fiscal-year end ({end:yyyy-MM-dd}).");
            var reference = $"FY-CLOSE:{start:yyyyMMdd}:{end:yyyyMMdd}";
            await _db.AcquireTransactionLockAsync($"fiscal-year-close:{companyId:N}:{start:yyyyMMdd}", token);

            var existing = await _db.JournalEntries.Include(j => j.Lines).FirstOrDefaultAsync(j =>
                j.CompanyId == companyId && j.Source == JournalSource.YearEnd && j.Reference == reference, token);
            if (existing != null)
            {
                if (existing.Status == JournalStatus.Posted)
                {
                    var usedAccountId = await ValidateExistingYearEndJournalAsync(
                        companyId, company, start, end, reference, existing, token);
                    return new FiscalYearCloseResult(start, end, usedAccountId, existing, true);
                }
                throw new InvalidOperationException("A year-end closing journal exists but is not in Posted status. Resolve its reversal or status history before retrying.");
            }

            var configuredAccount = await GetRetainedEarningsAccountAsync(companyId, token)
                ?? throw new InvalidOperationException("Configure the company's retained-earnings Equity account before year-end processing.");
            if (configuredAccount.Type != GlAccountType.Equity || !configuredAccount.IsActive || !configuredAccount.IsPostable)
                throw new InvalidOperationException("The configured retained-earnings account must remain active, postable and classified as Equity.");
            if (!AllowsSource(configuredAccount, JournalSource.YearEnd))
                throw new InvalidOperationException("The configured retained-earnings account posting-source rules must permit YearEnd journals.");

            var periods = new List<AccountingPeriod>(12);
            for (var i = 0; i < 12; i++)
            {
                var monthStart = start.AddMonths(i);
                var period = await _db.AccountingPeriods.FirstOrDefaultAsync(p =>
                    p.CompanyId == companyId && p.Year == monthStart.Year && p.PeriodNo == monthStart.Month, token);
                if (period == null)
                    throw new InvalidOperationException($"Fiscal-year period {monthStart:yyyy-MM} is missing. Prepare the 12 monthly periods first.");
                var monthEnd = monthStart.AddMonths(1).AddDays(-1);
                if (period.StartDate.Date != monthStart.Date || period.EndDate.Date != monthEnd.Date)
                    throw new InvalidOperationException($"Fiscal-year period {monthStart:yyyy-MM} does not match its calendar month.");
                periods.Add(period);
            }

            for (var i = 0; i < 11; i++)
                if (periods[i].Status == PeriodStatus.Open)
                    throw new InvalidOperationException($"Close the earlier fiscal-year period {periods[i].Year}-{periods[i].PeriodNo:D2} before posting the year-end journal.");
            if (periods[11].Status != PeriodStatus.Open)
                throw new InvalidOperationException("The final fiscal-year month must remain Open until the year-end journal is posted and the final close checklist is completed.");

            var noActivityClose = await _db.AuditLogs.IgnoreQueryFilters().AnyAsync(a => a.CompanyId == companyId &&
                a.Action == "FiscalYear.CloseNoPnlActivity" && a.EntityId == periods[11].Id, token);
            if (noActivityClose)
                return new FiscalYearCloseResult(start, end, configuredAccount.Id, null, true);

            var priorPnl = await (from line in _db.JournalLines
                                  join priorJournal in _db.JournalEntries on line.JournalEntryId equals priorJournal.Id
                                  join account in _db.GlAccounts on line.GlAccountId equals account.Id
                                  where priorJournal.CompanyId == companyId && account.CompanyId == companyId &&
                                        priorJournal.EntryDate < start &&
                                        (priorJournal.Status == JournalStatus.Posted || priorJournal.Status == JournalStatus.Reversed) &&
                                        (account.Type == GlAccountType.Income || account.Type == GlAccountType.Expense)
                                  group line by new { account.Code, account.Name } into g
                                  select new { g.Key.Code, g.Key.Name, NetDebit = g.Sum(x => x.BaseDebit - x.BaseCredit) }).ToListAsync(token);
            var unclearedPriorPnl = priorPnl.Where(x => x.NetDebit != 0m).ToList();
            if (unclearedPriorPnl.Count > 0)
                throw new InvalidOperationException("Prior fiscal-year Income/Expense balances remain uncleared. Complete the previous fiscal-year close before processing this year.");

            var periodIds = periods.Select(p => p.Id).ToArray();
            var pending = await _db.JournalEntries.CountAsync(j => j.CompanyId == companyId && periodIds.Contains(j.PeriodId) &&
                (j.Status == JournalStatus.Draft || j.Status == JournalStatus.Submitted || j.Status == JournalStatus.Approved), token);
            if (pending > 0) throw new InvalidOperationException($"There are {pending} unposted journal(s) in the fiscal year. Resolve them before year-end close.");

            var activity = await (from line in _db.JournalLines
                                  join activityJournal in _db.JournalEntries on line.JournalEntryId equals activityJournal.Id
                                  join account in _db.GlAccounts on line.GlAccountId equals account.Id
                                  where activityJournal.CompanyId == companyId && account.CompanyId == companyId &&
                                        periodIds.Contains(activityJournal.PeriodId) && activityJournal.EntryDate >= start && activityJournal.EntryDate < end.AddDays(1) &&
                                        (activityJournal.Status == JournalStatus.Posted || activityJournal.Status == JournalStatus.Reversed) &&
                                        (account.Type == GlAccountType.Income || account.Type == GlAccountType.Expense)
                                  group line by new { account.Id, account.Code, account.Name, account.Type, account.IsActive, account.IsPostable, account.AllowedSourcesCsv } into g
                                  select new
                                  {
                                      g.Key.Id, g.Key.Code, g.Key.Name, g.Key.Type, g.Key.IsActive, g.Key.IsPostable, g.Key.AllowedSourcesCsv,
                                      NetDebit = g.Sum(x => x.BaseDebit - x.BaseCredit)
                                  }).ToListAsync(token);

            var activeActivity = activity.Where(x => x.NetDebit != 0m).ToList();
            if (activeActivity.Any(x => !x.IsActive || !x.IsPostable))
                throw new InvalidOperationException("An Income or Expense account with year activity is inactive or non-postable. Review the chart of accounts before closing the fiscal year.");
            var restrictedActivity = activeActivity.Where(x => !AllowsSource(new GlAccount { CompanyId = companyId, Id = x.Id, AllowedSourcesCsv = x.AllowedSourcesCsv }, JournalSource.YearEnd)).ToList();
            if (restrictedActivity.Count > 0)
                throw new InvalidOperationException("Year-end closing is blocked by account posting-source restrictions: " + string.Join(", ", restrictedActivity.Select(x => x.Code)) + ". Review the chart of accounts before closing the fiscal year.");

            var lines = new List<GlLineRequest>();
            foreach (var account in activeActivity)
            {
                var amount = Math.Abs(account.NetDebit);
                lines.Add(account.NetDebit > 0m
                    ? new GlLineRequest(account.Id, 0m, amount, company.FunctionalCurrency, 1m, null, $"Year-end close {start:yyyy-MM-dd} to {end:yyyy-MM-dd}")
                    : new GlLineRequest(account.Id, amount, 0m, company.FunctionalCurrency, 1m, null, $"Year-end close {start:yyyy-MM-dd} to {end:yyyy-MM-dd}"));
            }

            var closingDebit = lines.Sum(x => x.Debit);
            var closingCredit = lines.Sum(x => x.Credit);
            var retainedEarningsMovement = closingDebit - closingCredit;
            if (retainedEarningsMovement > 0m)
                lines.Add(new GlLineRequest(configuredAccount.Id, 0m, retainedEarningsMovement, company.FunctionalCurrency, 1m, null, "Transfer fiscal-year profit to retained earnings"));
            else if (retainedEarningsMovement < 0m)
                lines.Add(new GlLineRequest(configuredAccount.Id, -retainedEarningsMovement, 0m, company.FunctionalCurrency, 1m, null, "Transfer fiscal-year loss to retained earnings"));

            if (lines.Count == 0)
            {
                _audit.Record(companyId, userId, "FiscalYear.CloseNoPnlActivity", "GL", nameof(AccountingPeriod), periods[11].Id,
                    null, new { fiscalYearStart = start, fiscalYearEnd = end, retainedEarningsAccountId = configuredAccount.Id });
                await _db.SaveChangesAsync(token);
                return new FiscalYearCloseResult(start, end, configuredAccount.Id, null, false);
            }

            var journal = await _gl.PostAsync(companyId, end, JournalSource.YearEnd,
                $"Fiscal-year profit and loss transfer {start:yyyy-MM-dd} to {end:yyyy-MM-dd}", reference, lines, token, userId);
            _audit.Record(companyId, userId, "FiscalYear.CloseJournalPosted", "GL", nameof(JournalEntry), journal.Id,
                null, new { fiscalYearStart = start, fiscalYearEnd = end, retainedEarningsAccountId = configuredAccount.Id, entryNo = journal.EntryNo });
            await _db.SaveChangesAsync(token);
            return new FiscalYearCloseResult(start, end, configuredAccount.Id, journal, false);
        }, ct);
    }
    private async Task<Guid> ValidateExistingYearEndJournalAsync(
        Guid companyId, Company company, DateTime start, DateTime end, string reference,
        JournalEntry journal, CancellationToken ct)
    {
        if (journal.CompanyId != companyId || journal.Source != JournalSource.YearEnd ||
            journal.Reference != reference || journal.EntryDate.Date != end.Date ||
            journal.ReversalOfId.HasValue)
            throw new InvalidOperationException("The existing year-end journal does not match the exact company, fiscal-year reference, date and original-posting identity.");
        if (await _db.JournalEntries.AsNoTracking().AnyAsync(x =>
            x.CompanyId == companyId && x.ReversalOfId == journal.Id, ct))
            throw new InvalidOperationException("The existing year-end journal has a direct reversal sibling and cannot be treated as the active idempotent close result.");

        var finalPeriod = await _db.AccountingPeriods.FirstOrDefaultAsync(p =>
            p.CompanyId == companyId && p.StartDate.Date == end.AddDays(1).AddMonths(-1).Date &&
            p.EndDate.Date == end.Date, ct);
        if (finalPeriod == null || journal.PeriodId != finalPeriod.Id)
            throw new InvalidOperationException("The existing year-end journal is not assigned to the fiscal year's final accounting period.");

        if (journal.Lines.Count < 2 ||
            Math.Abs(journal.Lines.Sum(x => x.Debit) - journal.Lines.Sum(x => x.Credit)) > 0.005m ||
            Math.Abs(journal.Lines.Sum(x => x.BaseDebit) - journal.Lines.Sum(x => x.BaseCredit)) > 0.005m)
            throw new InvalidOperationException("The existing year-end journal is incomplete or unbalanced.");

        var journalAccountIds = journal.Lines.Select(x => x.GlAccountId).Distinct().ToArray();
        var accounts = await _db.GlAccounts.Where(a => a.CompanyId == companyId &&
            journalAccountIds.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
        if (accounts.Count != journalAccountIds.Length ||
            journal.Lines.Any(line => !accounts.TryGetValue(line.GlAccountId, out var account) ||
                !account.IsActive || !account.IsPostable ||
                line.Debit < 0m || line.Credit < 0m ||
                (line.Debit > 0m && line.Credit > 0m) ||
                !string.Equals(line.Currency, company.FunctionalCurrency, StringComparison.OrdinalIgnoreCase) ||
                line.ExchangeRate != 1m ||
                Math.Abs(line.BaseDebit - line.Debit) > 0.005m ||
                Math.Abs(line.BaseCredit - line.Credit) > 0.005m))
            throw new InvalidOperationException("The existing year-end journal contains invalid accounts or non-functional-currency line evidence.");

        var equityLines = journal.Lines.Where(x => accounts[x.GlAccountId].Type == GlAccountType.Equity).ToList();
        if (equityLines.Count != 1)
            throw new InvalidOperationException("The existing year-end journal must contain exactly one retained-earnings Equity line.");
        var retainedEarningsAccountId = equityLines[0].GlAccountId;

        var sourceActivity = await (from line in _db.JournalLines
                                    join sourceJournal in _db.JournalEntries on line.JournalEntryId equals sourceJournal.Id
                                    join account in _db.GlAccounts on line.GlAccountId equals account.Id
                                    where sourceJournal.CompanyId == companyId && sourceJournal.Id != journal.Id &&
                                        account.CompanyId == companyId && sourceJournal.EntryDate >= start &&
                                        sourceJournal.EntryDate < end.AddDays(1) &&
                                        (sourceJournal.Status == JournalStatus.Posted || sourceJournal.Status == JournalStatus.Reversed) &&
                                        (account.Type == GlAccountType.Income || account.Type == GlAccountType.Expense)
                                    group line by line.GlAccountId into g
                                    select new { AccountId = g.Key, NetDebit = g.Sum(x => x.BaseDebit - x.BaseCredit) })
            .ToListAsync(ct);

        var expected = sourceActivity.Where(x => x.NetDebit != 0m).ToDictionary(
            x => x.AccountId,
            x => (Debit: Math.Max(0m, -x.NetDebit), Credit: Math.Max(0m, x.NetDebit)));
        if (expected.Count == 0)
            throw new InvalidOperationException("The existing year-end journal has no source P&L activity to close.");

        var closingDebit = expected.Values.Sum(x => x.Debit);
        var closingCredit = expected.Values.Sum(x => x.Credit);
        var retainedMovement = closingDebit - closingCredit;
        var expectedRetainedDebit = retainedMovement < 0m ? -retainedMovement : 0m;
        var expectedRetainedCredit = retainedMovement > 0m ? retainedMovement : 0m;
        var actualPnlLines = journal.Lines.Where(x =>
            accounts[x.GlAccountId].Type == GlAccountType.Income ||
            accounts[x.GlAccountId].Type == GlAccountType.Expense).ToList();

        if (actualPnlLines.Count != expected.Count ||
            actualPnlLines.Select(x => x.GlAccountId).Distinct().Count() != actualPnlLines.Count)
            throw new InvalidOperationException("The existing year-end journal does not contain exactly one closing line for each active P&L balance.");

        foreach (var line in actualPnlLines)
        {
            if (!expected.TryGetValue(line.GlAccountId, out var amount) ||
                Math.Abs(line.Debit - amount.Debit) > 0.005m ||
                Math.Abs(line.Credit - amount.Credit) > 0.005m)
                throw new InvalidOperationException("The existing year-end journal's P&L closing lines do not reconcile to the posted fiscal-year ledger balances.");
        }

        if (Math.Abs(equityLines[0].Debit - expectedRetainedDebit) > 0.005m ||
            Math.Abs(equityLines[0].Credit - expectedRetainedCredit) > 0.005m)
            throw new InvalidOperationException("The existing year-end retained-earnings movement does not reconcile to the fiscal-year P&L result.");

        return retainedEarningsAccountId;
    }

    /// <summary>Reconstructs the opening balance-sheet balances from posted ledger history immediately before fiscal-year start.</summary>
    public async Task<FiscalYearOpeningBalanceResult> GetOpeningBalanceContinuityAsync(Guid companyId, DateTime asOfDate, CancellationToken ct = default)
    {
        var company = await GetCompanyAsync(companyId, ct);
        var fiscalStart = FiscalCalendar.FiscalYearStart(asOfDate, company.FiscalYearStartMonth);
        if (asOfDate.Date != fiscalStart.Date)
            throw new InvalidOperationException($"Opening-balance verification requires the first day of the fiscal year ({fiscalStart:yyyy-MM-dd}).");

        var openingJournalIds = await _db.JournalEntries
            .Where(journal => journal.CompanyId == companyId && journal.EntryDate < fiscalStart &&
                (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed))
            .Select(journal => journal.Id).ToListAsync(ct);
        using var crossTenant = _db.CrossTenantScope();
        await ReconciliationService.EnsureSelectedJournalReversalEvidenceAsync(
            _db.JournalEntries, companyId, openingJournalIds, ct,
            "Fiscal-year opening-balance continuity");

        var rows = await (from line in _db.JournalLines
                          join journal in _db.JournalEntries on line.JournalEntryId equals journal.Id
                          join account in _db.GlAccounts on line.GlAccountId equals account.Id
                          where journal.CompanyId == companyId && account.CompanyId == companyId &&
                                journal.EntryDate < fiscalStart &&
                                (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                                (account.Type == GlAccountType.Asset || account.Type == GlAccountType.Liability || account.Type == GlAccountType.Equity)
                          group line by new { account.Id, account.Code, account.Name, account.Type } into g
                          orderby g.Key.Code
                          select new FiscalYearOpeningBalanceLine(g.Key.Id, g.Key.Code, g.Key.Name, g.Key.Type,
                              g.Sum(x => x.BaseDebit), g.Sum(x => x.BaseCredit), g.Sum(x => x.BaseDebit - x.BaseCredit))).ToListAsync(ct);
        var difference = rows.Sum(x => x.NetDebitBalance);
        return new FiscalYearOpeningBalanceResult(fiscalStart, fiscalStart.AddDays(-1), rows, difference, difference == 0m);
    }
}
