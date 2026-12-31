using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services
{
    public record GrantBudgetVsActualLine(Guid GlAccountId, string AccountName, decimal Budget, decimal Actual, decimal Variance, decimal PercentConsumed, bool OverBudget);
    public record DonorReport(Grant Grant, DateTime PeriodStart, DateTime PeriodEnd, List<GrantBudgetVsActualLine> BudgetLines,
        decimal TotalBudget, decimal TotalActual, decimal IndirectCostRecovered, decimal? FxVariance,
        string FxVarianceStatus, int BeneficiaryCount, decimal TotalDistributed);

    /// <summary>PRD Module 15 (Grants, Donors & NGO Management): grant master, GL-account-level
    /// budgets with real-time restriction enforcement, indirect cost recovery posting, sub-award
    /// disbursement tracking, beneficiary/distribution tracking, and donor financial reports.</summary>
    public class GrantService
    {
        private readonly ApexErpDbContext _db;
        private readonly GlPostingService _gl;
        private readonly TaxComplianceService _tax;
        private readonly FrameworkAccountingRuleService? _frameworkRules;

        public GrantService(ApexErpDbContext db, GlPostingService gl, TaxComplianceService tax,
            FrameworkAccountingRuleService? frameworkRules = null)
        {
            _db = db;
            _gl = gl;
            _tax = tax;
            _frameworkRules = frameworkRules;
        }

        public Task<Grant> CreateGrantAsync(Guid companyId, string grantNo, string title, Guid donorCustomerId,
            decimal awardAmount, string? currency, DateTime startDate, DateTime endDate, decimal indirectCostRatePct,
            string restrictionsJson, bool enforceRestriction, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(grantNo) || string.IsNullOrWhiteSpace(title) ||
                awardAmount <= 0m ||
                startDate == default || endDate < startDate || indirectCostRatePct < 0m || indirectCostRatePct > 100m)
                throw new InvalidOperationException("Grant number, title, positive award amount, valid date range, and an indirect-cost rate from 0 to 100% are required.");
            var grantNoNormalized = grantNo.Trim();
            return _db.InTransactionAsync(async token =>
            {
                // Grant numbers are company-scoped identifiers. Serialize the existence check
                // and insert so concurrent donor onboarding cannot create duplicate numbers.
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync(
                    $"grant-number:{companyId:N}:{grantNoNormalized.ToUpperInvariant()}", token);
                var donor = await _db.Customers.FirstOrDefaultAsync(c =>
                    c.Id == donorCustomerId && c.CompanyId == companyId && c.IsActive, token)
                    ?? throw new InvalidOperationException("The donor must be an active customer in this company.");
                var companyCurrency = await _db.Companies.Where(c => c.Id == companyId)
                    .Select(c => c.FunctionalCurrency).SingleOrDefaultAsync(token);
                var selectedCurrency = (string.IsNullOrWhiteSpace(currency)
                    ? (string.IsNullOrWhiteSpace(donor.Currency) ? companyCurrency : donor.Currency)
                    : currency)?.Trim().ToUpperInvariant();
                if (string.IsNullOrWhiteSpace(selectedCurrency) || selectedCurrency.Length != 3 ||
                    selectedCurrency.Any(ch => ch < 'A' || ch > 'Z'))
                    throw new InvalidOperationException("Grant currency must be a valid donor, company-functional or explicitly selected ISO currency.");
                if (await _db.Grants.AnyAsync(g =>
                    g.CompanyId == companyId && g.GrantNo == grantNoNormalized, token))
                    throw new InvalidOperationException("The grant number already exists in this company.");

                var grant = new Grant
                {
                    CompanyId = companyId,
                    GrantNo = grantNoNormalized,
                    Title = title.Trim(),
                    DonorCustomerId = donorCustomerId,
                    AwardAmount = awardAmount,
                    Currency = selectedCurrency,
                    StartDate = startDate,
                    EndDate = endDate,
                    IndirectCostRatePct = indirectCostRatePct,
                    RestrictionsJson = restrictionsJson,
                    EnforceRestriction = enforceRestriction,
                    Status = GrantStatus.Active
                };
                _db.Grants.Add(grant);
                await _db.SaveChangesAsync(token);
                return grant;
            }, ct);
        }

        public async Task<FrameworkAdvancedAccountingResult> ExecuteFrameworkGrantAccountingAsync(
            Guid companyId, Guid grantId, string jurisdiction, string framework, DateTime asOfDate,
            DateTime periodStart, DateTime periodEnd, GrantAccountingInput input, CancellationToken ct = default)
        {
            if (_frameworkRules == null)
                throw new InvalidOperationException("Framework accounting policy service is not configured.");
            if (companyId == Guid.Empty || grantId == Guid.Empty || periodStart == default ||
                periodEnd < periodStart || asOfDate.Date < periodStart.Date || asOfDate.Date > periodEnd.Date)
                throw new InvalidOperationException("Company, grant, reporting date and valid grant accounting period are required.");
            var grant = await _db.Grants.FirstOrDefaultAsync(g => g.Id == grantId && g.CompanyId == companyId, ct)
                ?? throw new InvalidOperationException("Grant not found in the selected company.");
            if (periodStart.Date < grant.StartDate.Date || periodEnd.Date > grant.EndDate.Date)
                throw new InvalidOperationException("The accounting period must fall within the grant's approved award period.");
            if (!string.Equals(input.Currency ?? grant.Currency, grant.Currency, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Grant accounting currency must match the grant's award currency; translate through the approved FX workflow separately.");
            var companySettings = await _db.Companies.AsNoTracking()
                .Where(company => company.Id == companyId)
                .Select(company => new { company.FunctionalCurrency, company.FiscalYearStartMonth })
                .SingleOrDefaultAsync(ct);
            if (companySettings is null || companySettings.FiscalYearStartMonth is < 1 or > 12)
                throw new InvalidOperationException("The grant recipient company must have a valid fiscal-year start month before framework accounting can be measured.");
            var functionalCurrency = companySettings.FunctionalCurrency;
            var fiscalYearStartMonth = companySettings.FiscalYearStartMonth;
            var fiscalYearStartYear = asOfDate.Month >= fiscalYearStartMonth ? asOfDate.Year : asOfDate.Year - 1;
            var annualReportingPeriodStart = new DateTime(fiscalYearStartYear, fiscalYearStartMonth, 1);
            if (!string.Equals(functionalCurrency, grant.Currency, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Grant costs are measured in company functional currency. Cross-currency grant recognition requires the approved FX translation workflow and cannot compare functional-currency costs directly with a foreign-currency award.");
            if (input.CashReceived > 0m)
            {
                if (string.IsNullOrWhiteSpace(input.GrantCashMovementEvidenceReference) ||
                    !input.CashMovementReconciledToGl)
                    throw new InvalidOperationException("A grant cash movement reference and explicit GL reconciliation are required.");
                var cashMovementRows = await (
                    from line in _db.JournalLines.AsNoTracking()
                    join account in _db.GlAccounts.AsNoTracking() on line.GlAccountId equals account.Id
                    where line.GrantId == grantId && account.CompanyId == companyId && account.IsBankAccount &&
                        line.JournalEntry!.CompanyId == companyId &&
                        line.JournalEntry.Reference == input.GrantCashMovementEvidenceReference &&
                        line.JournalEntry.Status == JournalStatus.Posted &&
                        line.JournalEntry.EntryDate >= periodStart.Date && line.JournalEntry.EntryDate <= periodEnd.Date
                    select new { line.JournalEntryId, Movement = line.BaseDebit - line.BaseCredit }).ToListAsync(ct);
                if (cashMovementRows.Count == 0 || cashMovementRows.Select(row => row.JournalEntryId).Distinct().Count() != 1)
                    throw new InvalidOperationException("The grant cash movement evidence reference must resolve to exactly one posted, same-company, grant-tagged bank-account journal in the selected accounting period.");
                var expectedCashMovement = string.Equals(input.Role, "provider", StringComparison.OrdinalIgnoreCase)
                    ? -input.CashReceived : input.CashReceived;
                if (Math.Round(cashMovementRows.Sum(row => row.Movement), 2, MidpointRounding.AwayFromZero) !=
                    Math.Round(expectedCashMovement, 2, MidpointRounding.AwayFromZero))
                    throw new InvalidOperationException("The posted grant bank-account movement does not reconcile exactly to the declared receipt/disbursement amount and direction.");
                var cashJournalId = cashMovementRows.Select(row => row.JournalEntryId).Distinct().Single();
                var cashGrantLines = await _db.JournalLines.AsNoTracking().Where(line =>
                    line.JournalEntryId == cashJournalId && line.GrantId == grantId)
                    .Select(line => new { line.GlAccountId, line.BaseDebit, line.BaseCredit }).ToListAsync(ct);
                var cashGrantAccountIds = cashGrantLines.Select(line => line.GlAccountId).Distinct().ToList();
                var cashGrantAccounts = await _db.GlAccounts.AsNoTracking().Where(account =>
                    account.CompanyId == companyId && cashGrantAccountIds.Contains(account.Id))
                    .ToDictionaryAsync(account => account.Id, ct);
                if (cashGrantLines.Count < 2 ||
                    cashGrantLines.Any(line => !cashGrantAccounts.ContainsKey(line.GlAccountId)) ||
                    Math.Abs(cashGrantLines.Sum(line => line.BaseDebit - line.BaseCredit)) > 0.005m ||
                    !cashGrantLines.Any(line => !cashGrantAccounts[line.GlAccountId].IsBankAccount))
                    throw new InvalidOperationException("The grant cash source journal must contain balanced, same-grant bank and non-bank offset lines.");
            }

            if (input.RepaymentAmount > 0m)
            {
                if (string.IsNullOrWhiteSpace(input.GrantRepaymentEvidenceReference) ||
                    !input.GrantRepaymentReconciledToGl)
                    throw new InvalidOperationException("A grant repayment evidence reference and explicit GL reconciliation are required.");
                var repaymentRows = await (
                    from line in _db.JournalLines.AsNoTracking()
                    join account in _db.GlAccounts.AsNoTracking() on line.GlAccountId equals account.Id
                    where line.GrantId == grantId && account.CompanyId == companyId && account.IsBankAccount &&
                        line.JournalEntry!.CompanyId == companyId &&
                        line.JournalEntry.Reference == input.GrantRepaymentEvidenceReference &&
                        line.JournalEntry.Status == JournalStatus.Posted &&
                        line.JournalEntry.EntryDate >= periodStart.Date && line.JournalEntry.EntryDate <= periodEnd.Date
                    select new { line.JournalEntryId, Movement = line.BaseDebit - line.BaseCredit }).ToListAsync(ct);
                var expectedRepaymentMovement = string.Equals(input.Role, "provider", StringComparison.OrdinalIgnoreCase)
                    ? input.RepaymentAmount : -input.RepaymentAmount;
                if (repaymentRows.Count == 0 || repaymentRows.Select(row => row.JournalEntryId).Distinct().Count() != 1 ||
                    Math.Round(repaymentRows.Sum(row => row.Movement), 2, MidpointRounding.AwayFromZero) !=
                    Math.Round(expectedRepaymentMovement, 2, MidpointRounding.AwayFromZero))
                    throw new InvalidOperationException("Grant repayment evidence must resolve to exactly one posted, same-company, grant-tagged bank journal and reconcile to the repayment amount and direction.");
                var repaymentJournalId = repaymentRows.Select(row => row.JournalEntryId).Distinct().Single();
                var hasGrantTaggedOffset = await (
                    from line in _db.JournalLines.AsNoTracking()
                    join account in _db.GlAccounts.AsNoTracking() on line.GlAccountId equals account.Id
                    where line.JournalEntryId == repaymentJournalId && line.GrantId == grantId &&
                        account.CompanyId == companyId && !account.IsBankAccount &&
                        line.JournalEntry!.CompanyId == companyId &&
                        line.JournalEntry.Status == JournalStatus.Posted
                    select line.Id).AnyAsync(ct);
                var repaymentGrantLines = await _db.JournalLines.AsNoTracking().Where(line =>
                    line.JournalEntryId == repaymentJournalId && line.GrantId == grantId)
                    .Select(line => new { line.GlAccountId, line.BaseDebit, line.BaseCredit }).ToListAsync(ct);
                var repaymentGrantAccountIds = repaymentGrantLines.Select(line => line.GlAccountId).Distinct().ToList();
                var repaymentGrantAccounts = await _db.GlAccounts.AsNoTracking().Where(account =>
                    account.CompanyId == companyId && repaymentGrantAccountIds.Contains(account.Id))
                    .ToDictionaryAsync(account => account.Id, ct);
                if (!hasGrantTaggedOffset || repaymentGrantLines.Count < 2 ||
                    repaymentGrantLines.Any(line => !repaymentGrantAccounts.ContainsKey(line.GlAccountId)) ||
                    Math.Abs(repaymentGrantLines.Sum(line => line.BaseDebit - line.BaseCredit)) > 0.005m)
                    throw new InvalidOperationException("The posted grant repayment bank journal must contain balanced, same-grant bank and non-bank offset lines.");
            }

            if (input.GrantReceivableRecognisedThisPeriod > 0m)
            {
                if (string.IsNullOrWhiteSpace(input.GrantReceivableEvidenceReference) ||
                    !input.GrantReceivableReconciledToArGl)
                    throw new InvalidOperationException("A grant receivable evidence reference and explicit AR/GL reconciliation are required.");
                var receivableRows = await (
                    from line in _db.JournalLines.AsNoTracking()
                    join account in _db.GlAccounts.AsNoTracking() on line.GlAccountId equals account.Id
                    where line.GrantId == grantId && account.CompanyId == companyId &&
                        account.Type == GlAccountType.Asset && account.IsControlAccount && !account.IsBankAccount &&
                        line.JournalEntry!.CompanyId == companyId &&
                        line.JournalEntry.Reference == input.GrantReceivableEvidenceReference &&
                        line.JournalEntry.Status == JournalStatus.Posted &&
                        line.JournalEntry.EntryDate >= periodStart.Date && line.JournalEntry.EntryDate <= periodEnd.Date
                    select new { line.JournalEntryId, Movement = line.BaseDebit - line.BaseCredit }).ToListAsync(ct);
                if (receivableRows.Count == 0 || receivableRows.Select(row => row.JournalEntryId).Distinct().Count() != 1 ||
                    Math.Round(receivableRows.Sum(row => row.Movement), 2, MidpointRounding.AwayFromZero) !=
                    Math.Round(input.GrantReceivableRecognisedThisPeriod, 2, MidpointRounding.AwayFromZero))
                    throw new InvalidOperationException("The grant receivable evidence must resolve to exactly one posted same-company grant-tagged AR control-account journal and reconcile to the accrued grant receivable amount.");
                var receivableJournalId = receivableRows.Select(row => row.JournalEntryId).Distinct().Single();
                var receivableGrantLines = await _db.JournalLines.AsNoTracking().Where(line =>
                    line.JournalEntryId == receivableJournalId && line.GrantId == grantId)
                    .Select(line => new { line.GlAccountId, line.BaseDebit, line.BaseCredit }).ToListAsync(ct);
                var receivableGrantAccountIds = receivableGrantLines.Select(line => line.GlAccountId).Distinct().ToList();
                var receivableGrantAccounts = await _db.GlAccounts.AsNoTracking().Where(account =>
                    account.CompanyId == companyId && receivableGrantAccountIds.Contains(account.Id))
                    .ToDictionaryAsync(account => account.Id, ct);
                if (receivableGrantLines.Count < 2 ||
                    receivableGrantLines.Any(line => !receivableGrantAccounts.ContainsKey(line.GlAccountId)) ||
                    Math.Abs(receivableGrantLines.Sum(line => line.BaseDebit - line.BaseCredit)) > 0.005m ||
                    !receivableGrantLines.Any(line => receivableGrantAccounts.TryGetValue(line.GlAccountId,
                        out var account) && account.Type != GlAccountType.Asset))
                    throw new InvalidOperationException("The grant receivable source journal must contain balanced, same-grant AR and non-AR offset lines.");
            }

            var grantBudgetLines = await _db.GrantBudgetLines.AsNoTracking()
                .Where(line => line.GrantId == grantId && line.PeriodYear >= periodStart.Year &&
                    line.PeriodYear <= periodEnd.Year &&
                    (line.PeriodMonth == null ||
                     (line.PeriodYear > periodStart.Year || line.PeriodMonth.Value >= periodStart.Month) &&
                     (line.PeriodYear < periodEnd.Year || line.PeriodMonth.Value <= periodEnd.Month)))
                .ToListAsync(ct);
            var budgetAccountIds = grantBudgetLines.Select(line => line.GlAccountId).Distinct().ToList();
            if (budgetAccountIds.Count == 0)
                throw new InvalidOperationException("Grant recognition requires approved grant budget account mappings for the selected period.");

            var expenseAccountIds = await _db.GlAccounts.AsNoTracking()
                .Where(account => account.CompanyId == companyId && account.IsActive &&
                    account.Type == GlAccountType.Expense)
                .Select(account => account.Id).ToListAsync(ct);
            var postedGrantExpenses = await _db.JournalLines.AsNoTracking()
                .Where(line => line.GrantId == grantId && expenseAccountIds.Contains(line.GlAccountId) &&
                    line.JournalEntry!.CompanyId == companyId &&
                    (line.JournalEntry.Status == JournalStatus.Posted || line.JournalEntry.Status == JournalStatus.Reversed) &&
                    line.JournalEntry.EntryDate >= periodStart.Date && line.JournalEntry.EntryDate <= periodEnd.Date)
                .Select(line => new { line.GlAccountId, Amount = line.BaseDebit - line.BaseCredit })
                .ToListAsync(ct);
            var unbudgetedAccounts = postedGrantExpenses.Select(line => line.GlAccountId).Distinct()
                .Where(accountId => !budgetAccountIds.Contains(accountId)).ToArray();
            if (unbudgetedAccounts.Length > 0)
                throw new InvalidOperationException("Posted grant expenses exist in accounts without approved grant budget mappings; resolve the actual-only grant cost accounts before recognising or matching grant income.");
            foreach (var accountId in budgetAccountIds)
            {
                decimal approvedBudgetForAccount = 0m;
                var accountMonthlyLines = grantBudgetLines.Where(line => line.GlAccountId == accountId &&
                    line.PeriodMonth.HasValue).ToList();
                if (accountMonthlyLines.Count > 0)
                {
                    var month = new DateTime(periodStart.Year, periodStart.Month, 1);
                    for (; month <= new DateTime(periodEnd.Year, periodEnd.Month, 1); month = month.AddMonths(1))
                    {
                        var monthLines = accountMonthlyLines.Where(line => line.PeriodYear == month.Year &&
                            line.PeriodMonth == month.Month).ToArray();
                        if (monthLines.Length != 1)
                            throw new InvalidOperationException($"Grant account {accountId} must have exactly one approved monthly budget line for {month:yyyy-MM}; missing or duplicate periods are not treated as zero or summed.");
                        approvedBudgetForAccount += monthLines[0].BudgetAmount;
                    }
                }
                else
                {
                    if (periodStart.Month != 1 || periodStart.Day != 1 ||
                        periodEnd.Month != 12 || periodEnd.Day != DateTime.DaysInMonth(periodEnd.Year, 12))
                        throw new InvalidOperationException($"Grant account {accountId} has only an annual budget. A partial-year recognition period requires approved monthly budget lines.");
                    var annualLines = grantBudgetLines.Where(line => line.GlAccountId == accountId &&
                        !line.PeriodMonth.HasValue).ToArray();
                    foreach (var year in Enumerable.Range(periodStart.Year, periodEnd.Year - periodStart.Year + 1))
                    {
                        var yearLines = annualLines.Where(line => line.PeriodYear == year).ToArray();
                        if (yearLines.Length != 1)
                            throw new InvalidOperationException($"Grant account {accountId} must have exactly one approved annual budget for {year}.");
                        approvedBudgetForAccount += yearLines[0].BudgetAmount;
                    }
                }
                var actualForAccount = postedGrantExpenses.Where(line => line.GlAccountId == accountId)
                    .Sum(line => line.Amount);
                if (grant.EnforceRestriction && actualForAccount > approvedBudgetForAccount)
                    throw new InvalidOperationException($"Posted grant costs for account {accountId} ({actualForAccount}) exceed its approved period budget ({approvedBudgetForAccount}); grant recognition is blocked until the account-level budget variance is approved.");
            }
            var eligibleCosts = postedGrantExpenses.Sum(line => line.Amount);
            if (eligibleCosts < 0m)
                throw new InvalidOperationException("Grant eligible expense activity is net credit; investigate reversals and source-account classification before recognition.");

            var measuredInput = input with
            {
                AwardAmount = grant.AwardAmount,
                EligibleCostsIncurred = eligibleCosts,
                RelatedExpenseRecognised = eligibleCosts,
                GrantAnnualReportingPeriodStart = annualReportingPeriodStart,
                Currency = grant.Currency
            };
            return await _frameworkRules.ExecuteAdvancedAsync(companyId, jurisdiction, framework,
                "government-grants-transfers", asOfDate, measuredInput, ct);
        }

        public Task<GrantBudgetLine> SetBudgetLineAsync(Guid companyId, Guid grantId, Guid glAccountId, int year, int? month, decimal amount, CancellationToken ct = default) =>
            SetBudgetLineAsync(companyId, grantId, glAccountId, year, month, amount, null, ct);

        public async Task<GrantBudgetLine> SetBudgetLineAsync(Guid companyId, Guid grantId, Guid glAccountId,
            int year, int? month, decimal amount, Guid? costCentreId, CancellationToken ct = default)
        {
            if (year is < 2000 or > 2200 || month is < 1 or > 12 || amount < 0m)
                throw new InvalidOperationException("A valid budget year, optional month and non-negative amount are required.");
            _ = await _db.Grants.FirstOrDefaultAsync(g => g.Id == grantId && g.CompanyId == companyId, ct)
                ?? throw new InvalidOperationException("Grant not found.");
            if (!await _db.GlAccounts.AnyAsync(a => a.Id == glAccountId && a.CompanyId == companyId && a.IsActive, ct))
                throw new InvalidOperationException("The budget account must be active and belong to this company.");
            if (costCentreId.HasValue && !await _db.CostCentres.AnyAsync(x =>
                    x.Id == costCentreId.Value && x.CompanyId == companyId && x.IsActive, ct))
                throw new InvalidOperationException("The budget cost centre must be active and belong to this company.");
            if (await _db.GrantBudgetLines.AnyAsync(l => l.GrantId == grantId &&
                    l.GlAccountId == glAccountId && l.CostCentreId == costCentreId &&
                    l.PeriodYear == year && l.PeriodMonth == month, ct))
                throw new InvalidOperationException("A budget line already exists for this grant, account, cost centre and period.");
            var line = new GrantBudgetLine
            {
                GrantId = grantId, GlAccountId = glAccountId, CostCentreId = costCentreId,
                PeriodYear = year, PeriodMonth = month, BudgetAmount = amount
            };
            _db.GrantBudgetLines.Add(line);
            await _db.SaveChangesAsync(ct);
            return line;
        }

        /// <summary>Checks whether posting `amount` against `glAccountId` for this grant would
        /// exceed its budget. Called before committing grant-tagged expenditure when the grant's
        /// EnforceRestriction flag is set (PRD: "prevents postings that would exceed grant budget").</summary>
        public async Task<bool> WouldExceedBudgetAsync(Guid companyId, Guid grantId, Guid glAccountId, decimal amount, CancellationToken ct = default)
        {
            var grant = await _db.Grants.FirstOrDefaultAsync(g => g.Id == grantId && g.CompanyId == companyId, ct)
                ?? throw new InvalidOperationException("Grant not found.");
            if (!grant.EnforceRestriction) return false;

            var budgetLines = _db.GrantBudgetLines
                .Where(l => l.GrantId == grantId && l.GlAccountId == glAccountId);
            // An explicitly approved zero budget is a restriction, not a missing budget.
            if (!await budgetLines.AnyAsync(ct)) return false;
            var budget = await budgetLines.SumAsync(l => l.BudgetAmount, ct);

            var actual = await _db.JournalLines
                .Where(l => l.GrantId == grantId && l.GlAccountId == glAccountId && l.JournalEntry!.CompanyId == companyId &&
                    l.JournalEntry.Source != JournalSource.YearEnd &&
                    (l.JournalEntry.Status == JournalStatus.Posted || l.JournalEntry.Status == JournalStatus.Reversed))
                .SumAsync(l => l.BaseDebit - l.BaseCredit, ct);

            return actual + amount > budget;
        }

        public async Task<List<GrantBudgetVsActualLine>> GetBudgetVsActualAsync(Guid companyId, Guid grantId, CancellationToken ct = default)
        {
            if (!await _db.Grants.AnyAsync(g => g.Id == grantId && g.CompanyId == companyId, ct))
                throw new InvalidOperationException("Grant not found.");
            var budgetLines = await _db.GrantBudgetLines.AsNoTracking()
                .Where(l => l.GrantId == grantId).ToListAsync(ct);
            var budgetAccountIds = budgetLines.Select(l => l.GlAccountId).Distinct().ToList();
            var actualAccountIds = await (
                from line in _db.JournalLines.AsNoTracking()
                join journal in _db.JournalEntries.AsNoTracking() on line.JournalEntryId equals journal.Id
                where line.GrantId == grantId && journal.CompanyId == companyId &&
                    journal.Source != JournalSource.YearEnd &&
                    (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed)
                select line.GlAccountId).Distinct().ToListAsync(ct);
            var glAccountIds = budgetAccountIds.Concat(actualAccountIds).Distinct().ToList();
            var accounts = await _db.GlAccounts.AsNoTracking()
                .Where(a => a.CompanyId == companyId && glAccountIds.Contains(a.Id))
                .ToDictionaryAsync(a => a.Id, ct);
            if (accounts.Count != glAccountIds.Count)
                throw new InvalidOperationException("Every grant budget and posted-actual account must belong to the selected company; cross-company dimensions are rejected.");

            var result = new List<GrantBudgetVsActualLine>();
            foreach (var accountId in glAccountIds)
            {
                var budget = budgetLines.Where(l => l.GlAccountId == accountId).Sum(l => l.BudgetAmount);
                var actual = await _db.JournalLines
                    .Where(l => l.GrantId == grantId && l.GlAccountId == accountId &&
                        l.JournalEntry!.CompanyId == companyId &&
                        l.JournalEntry.Source != JournalSource.YearEnd &&
                        (l.JournalEntry.Status == JournalStatus.Posted || l.JournalEntry.Status == JournalStatus.Reversed))
                    .SumAsync(l => l.BaseDebit - l.BaseCredit, ct);
                var variance = budget - actual;
                var pct = budget == 0 ? 0 : Math.Round(actual / budget * 100, 2);
                result.Add(new GrantBudgetVsActualLine(accountId, accounts.GetValueOrDefault(accountId)?.Name ?? "Unknown", budget, actual, variance, pct, actual > budget));
            }
            return result;
        }

        /// <summary>Applies the grant's indirect cost rate to its eligible direct costs for the
        /// period and posts the recovery: Dr Grant Indirect Cost Expense, Cr Overhead Recovery Income.</summary>
        public Task<JournalEntry> CalculateAndPostIndirectCostRecoveryAsync(Guid companyId, Guid grantId, DateTime periodDate,
            Guid indirectCostExpenseAccountId, Guid overheadRecoveryIncomeAccountId, CancellationToken ct = default)
        {
            if (periodDate == default || indirectCostExpenseAccountId == Guid.Empty ||
                overheadRecoveryIncomeAccountId == Guid.Empty ||
                indirectCostExpenseAccountId == overheadRecoveryIncomeAccountId)
                throw new InvalidOperationException("A reporting period and two distinct recovery accounts are required.");

            var periodStart = new DateTime(periodDate.Year, periodDate.Month, 1);
            var periodEndExclusive = periodStart.AddMonths(1);
            var reference = $"GRANT-RECOVERY-{grantId:N}-{periodStart:yyyyMM}";
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync(
                    $"grant-indirect-cost-recovery:{companyId:N}:{grantId:N}:{periodStart:yyyyMM}", token);
                var grant = await _db.Grants.FirstOrDefaultAsync(g =>
                    g.Id == grantId && g.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Grant not found in this company.");
                if (grant.Status != GrantStatus.Active ||
                    periodDate.Date < grant.StartDate.Date || periodDate.Date > grant.EndDate.Date)
                    throw new InvalidOperationException("Indirect-cost recovery requires an active grant and a reporting date within its approved award dates.");
                var eligiblePeriodStart = periodStart.Date < grant.StartDate.Date
                    ? grant.StartDate.Date : periodStart.Date;
                var grantEndExclusive = grant.EndDate.Date.AddDays(1);
                var eligiblePeriodEndExclusive = periodEndExclusive < grantEndExclusive
                    ? periodEndExclusive : grantEndExclusive;

                var accounts = await _db.GlAccounts.AsNoTracking().Where(x =>
                    x.CompanyId == companyId &&
                    (x.Id == indirectCostExpenseAccountId || x.Id == overheadRecoveryIncomeAccountId))
                    .ToDictionaryAsync(x => x.Id, token);
                if (accounts.Count != 2 ||
                    !accounts.TryGetValue(indirectCostExpenseAccountId, out var expenseAccount) ||
                    expenseAccount.Type != GlAccountType.Expense || !expenseAccount.IsActive || !expenseAccount.IsPostable ||
                    !accounts.TryGetValue(overheadRecoveryIncomeAccountId, out var incomeAccount) ||
                    incomeAccount.Type != GlAccountType.Income || !incomeAccount.IsActive || !incomeAccount.IsPostable)
                    throw new InvalidOperationException("Grant recovery requires active, postable, same-company expense and income accounts.");

                var functionalCurrency = await _db.Companies.AsNoTracking()
                    .Where(x => x.Id == companyId)
                    .Select(x => x.FunctionalCurrency)
                    .SingleOrDefaultAsync(token);
                if (string.IsNullOrWhiteSpace(functionalCurrency))
                    throw new InvalidOperationException("The company's functional currency must be configured before grant indirect-cost recovery.");
                functionalCurrency = functionalCurrency.Trim().ToUpperInvariant();

                var existing = await _db.JournalEntries.Include(x => x.Lines).FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Reference == reference, token);
                if (existing != null)
                {
                    var expenseLines = existing.Lines.Where(x => x.GlAccountId == indirectCostExpenseAccountId).ToList();
                    var incomeLines = existing.Lines.Where(x => x.GlAccountId == overheadRecoveryIncomeAccountId).ToList();
                    var periodMatches = await _db.AccountingPeriods.AnyAsync(x =>
                        x.CompanyId == companyId && x.Id == existing.PeriodId &&
                        x.StartDate.Date <= periodDate.Date && x.EndDate.Date >= periodDate.Date, token);
                    var validExisting = existing.Status == JournalStatus.Posted &&
                        existing.Source == JournalSource.Manual &&
                        existing.EntryDate.Date == periodDate.Date && periodMatches &&
                        existing.Lines.Count == 2 && expenseLines.Count == 1 && incomeLines.Count == 1 &&
                        existing.Lines.All(x => x.GrantId == grantId &&
                            string.Equals(x.Currency, functionalCurrency, StringComparison.OrdinalIgnoreCase) &&
                            x.ExchangeRate == 1m &&
                            x.BaseDebit == x.Debit && x.BaseCredit == x.Credit) &&
                        expenseLines[0].Debit > 0m && expenseLines[0].Credit == 0m &&
                        incomeLines[0].Credit == expenseLines[0].Debit && incomeLines[0].Debit == 0m &&
                        incomeLines[0].BaseCredit == expenseLines[0].BaseDebit &&
                        existing.Lines.Sum(x => x.Debit) == existing.Lines.Sum(x => x.Credit);
                    if (!validExisting)
                        throw new InvalidOperationException("A prior grant recovery reference exists but its posted journal does not match the exact grant, period, functional-currency and recovery-account evidence. Resolve it through the controlled GL reversal workflow.");
                    return existing;
                }

                var expenseAccountIds = await _db.GlAccounts.AsNoTracking()
                    .Where(x => x.CompanyId == companyId && x.Type == GlAccountType.Expense)
                    .Select(x => x.Id).ToListAsync(token);
                var directCosts = await _db.JournalLines.AsNoTracking()
                    .Where(line => line.GrantId == grantId && expenseAccountIds.Contains(line.GlAccountId) &&
                        line.JournalEntry!.CompanyId == companyId &&
                        (line.JournalEntry.Status == JournalStatus.Posted ||
                         line.JournalEntry.Status == JournalStatus.Reversed) &&
                        line.JournalEntry.EntryDate >= eligiblePeriodStart &&
                        line.JournalEntry.EntryDate < eligiblePeriodEndExclusive &&
                        (line.JournalEntry.Reference == null ||
                         !line.JournalEntry.Reference.StartsWith("GRANT-RECOVERY-")))
                    .SumAsync(line => line.BaseDebit - line.BaseCredit, token);
                var recoveryAmount = Math.Round(directCosts * (grant.IndirectCostRatePct / 100m),
                    6, MidpointRounding.AwayFromZero);
                if (recoveryAmount <= 0m)
                    throw new InvalidOperationException("No positive eligible direct grant costs remain for indirect-cost recovery in this period.");

                var journal = await _gl.PostAsync(companyId, periodDate, JournalSource.Manual,
                    $"Indirect cost recovery - {grant.GrantNo}", reference,
                    new[]
                    {
                        new GlLineRequest(indirectCostExpenseAccountId, recoveryAmount, 0m,
                            functionalCurrency, 1m, null, "Indirect cost allocation",
                            GrantId: grantId),
                        new GlLineRequest(overheadRecoveryIncomeAccountId, 0m, recoveryAmount,
                            functionalCurrency, 1m, null, "Overhead recovery income",
                            GrantId: grantId)
                    }, token);
                return journal;
            }, ct);
        }

        public Task<SubAward> CreateSubAwardAsync(Guid companyId, Guid grantId, string subAwardeeName, Guid? vendorId,
            decimal amount, string? currency, DateTime startDate, DateTime endDate, string? reportingRequirements, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(subAwardeeName) || amount <= 0m ||
                startDate == default || endDate < startDate)
                throw new InvalidOperationException("Sub-awardee, positive amount and a valid date range are required; currency defaults to the parent grant.");

            return _db.InTransactionAsync(async token =>
            {
                // Acquire the global accounting-configuration lock before the grant lock.
                // Sub-award currency/award amounts are part of the company's guarded source inventory.
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                // Share the grant-level lock with disbursements and closeout. Without this,
                // concurrent sub-award creation can both read the same remaining award balance.
                await _db.AcquireTransactionLockAsync($"grant-subaward:{companyId:N}:{grantId:N}", token);
                var grant = await _db.Grants.FirstOrDefaultAsync(g =>
                    g.Id == grantId && g.CompanyId == companyId && g.Status == GrantStatus.Active, token)
                    ?? throw new InvalidOperationException("The grant must be active and belong to this company.");
                if (vendorId.HasValue && !await _db.Vendors.AnyAsync(v =>
                    v.Id == vendorId.Value && v.CompanyId == companyId, token))
                    throw new InvalidOperationException("The selected vendor must belong to this company.");

                currency = (string.IsNullOrWhiteSpace(currency) ? grant.Currency : currency).Trim().ToUpperInvariant();
                if (currency.Length != 3 || currency.Any(ch => ch < 'A' || ch > 'Z'))
                    throw new InvalidOperationException("Sub-award currency must be a valid three-letter ISO code.");
                if (!string.Equals(currency, grant.Currency.Trim(), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Sub-award commitments must use the grant award currency; cross-currency commitments require a separately approved conversion and cannot be compared at face value.");
                if (startDate.Date < grant.StartDate.Date || endDate.Date > grant.EndDate.Date)
                    throw new InvalidOperationException("A sub-award's effective dates must fall entirely within the grant award period.");

                var alreadyCommitted = await _db.SubAwards.Where(s =>
                    s.GrantId == grantId && s.CompanyId == companyId && s.Status == SubAwardStatus.Active)
                    .SumAsync(s => s.Amount, token);
                if (alreadyCommitted + amount > grant.AwardAmount)
                    throw new InvalidOperationException("The sub-award would cause total active sub-awards to exceed the grant award amount.");

                var subAward = new SubAward
                {
                    CompanyId = companyId,
                    GrantId = grantId,
                    SubAwardeeName = subAwardeeName.Trim(),
                    SubAwardeeVendorId = vendorId,
                    Amount = amount,
                    Currency = currency,
                    StartDate = startDate,
                    EndDate = endDate,
                    ReportingRequirements = reportingRequirements,
                    Status = SubAwardStatus.Active
                };
                _db.SubAwards.Add(subAward);
                await _db.SaveChangesAsync(token);
                return subAward;
            }, ct);
        }

        public async Task<SubAwardDisbursement> RecordDisbursementAsync(Guid companyId, Guid subAwardId, decimal amount, DateTime date, Guid? apPaymentId, CancellationToken ct = default)
        {
            if (amount <= 0m || date == default)
                throw new InvalidOperationException("A positive disbursement amount and valid date are required.");
            return await _db.InTransactionAsync(async token =>
            {
                // Disbursement records carry grant-currency amounts and are included in the
                // company accounting-configuration source guard.
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                var grantId = await _db.SubAwards.Where(s => s.Id == subAwardId && s.CompanyId == companyId)
                    .Select(s => (Guid?)s.GrantId).FirstOrDefaultAsync(token)
                    ?? throw new InvalidOperationException("Sub-award not found.");
                await _db.AcquireTransactionLockAsync(
                    $"grant-subaward:{companyId:N}:{grantId:N}", token);
                await _db.AcquireTransactionLockAsync(
                    $"grant-subaward-disbursement:{companyId:N}:{subAwardId:N}", token);
                var subAward = await _db.SubAwards.FirstOrDefaultAsync(s =>
                    s.Id == subAwardId && s.CompanyId == companyId && s.GrantId == grantId, token)
                    ?? throw new InvalidOperationException("Sub-award not found.");
                if (subAward.Status != SubAwardStatus.Active)
                    throw new InvalidOperationException("Only active sub-awards can receive disbursements.");
                if (date.Date < subAward.StartDate.Date || date.Date > subAward.EndDate.Date)
                    throw new InvalidOperationException("A sub-award disbursement date must fall within the approved sub-award period.");

                if (apPaymentId.HasValue)
                {
                    await _db.AcquireTransactionLockAsync(
                        $"grant-subaward-payment:{companyId:N}:{apPaymentId.Value:N}", token);
                    var payment = await _db.ApPayments.FirstOrDefaultAsync(x =>
                        x.Id == apPaymentId.Value && x.CompanyId == companyId, token)
                        ?? throw new InvalidOperationException("The linked AP payment must exist in the same company.");
                    if (!subAward.SubAwardeeVendorId.HasValue)
                        throw new InvalidOperationException("An AP payment can be linked only when the sub-award identifies its procurement vendor.");
                    var supplier = await _db.Suppliers.FirstOrDefaultAsync(x =>
                        x.Id == payment.SupplierId && x.CompanyId == companyId, token);
                    if (supplier == null || supplier.ProcurementVendorId != subAward.SubAwardeeVendorId ||
                        !string.Equals(payment.Currency, subAward.Currency, StringComparison.OrdinalIgnoreCase) ||
                        date.Date < payment.PaymentDate.Date || !payment.JournalEntryId.HasValue)
                        throw new InvalidOperationException("The linked AP payment must match the sub-award vendor crosswalk, currency and disbursement date, and retain a posted source journal.");
                    var paymentJournal = await _db.JournalEntries.Include(x => x.Lines).FirstOrDefaultAsync(x =>
                        x.Id == payment.JournalEntryId.Value && x.CompanyId == companyId &&
                        x.Source == JournalSource.AP && x.Status == JournalStatus.Posted &&
                        x.Reference == payment.PaymentNo && x.ReversalOfId == null &&
                        !_db.JournalEntries.Any(reversal => reversal.CompanyId == companyId &&
                            reversal.ReversalOfId == x.Id), token);
                    if (paymentJournal == null || payment.Amount <= 0m || paymentJournal.Lines.Count < 2 ||
                        Math.Abs(paymentJournal.Lines.Sum(x => x.Debit) - payment.Amount) > 0.01m ||
                        Math.Abs(paymentJournal.Lines.Sum(x => x.Credit) - payment.Amount) > 0.01m ||
                        paymentJournal.Lines.Any(x =>
                            !string.Equals(x.Currency, payment.Currency, StringComparison.OrdinalIgnoreCase) ||
                            Math.Abs(x.ExchangeRate - 1m) > 0.0000001m))
                        throw new InvalidOperationException("The linked AP payment journal must remain posted, unreversed, reference the exact payment number and reconcile to its currency and amount.");
                    var alreadyLinkedToPayment = await (from linkedDisbursement in _db.SubAwardDisbursements
                        join award in _db.SubAwards on linkedDisbursement.SubAwardId equals award.Id
                        where award.CompanyId == companyId && linkedDisbursement.ApPaymentId == payment.Id
                        select linkedDisbursement.Amount).SumAsync(token);
                    if (alreadyLinkedToPayment + amount > payment.Amount)
                        throw new InvalidOperationException("Linked sub-award disbursements cannot exceed the exact AP payment amount.");
                }

                var persistedDisbursements = await _db.SubAwardDisbursements
                    .Where(x => x.SubAwardId == subAwardId)
                    .SumAsync(x => (decimal?)x.Amount, token) ?? 0m;
                if (Math.Abs(subAward.TotalDisbursed - persistedDisbursements) > 0.01m)
                    throw new InvalidOperationException("The sub-award's stored disbursed total does not reconcile to its immutable disbursement records.");
                if (persistedDisbursements + amount > subAward.Amount)
                    throw new InvalidOperationException("Disbursement would exceed the sub-award's total amount.");

                var disbursement = new SubAwardDisbursement
                {
                    SubAwardId = subAwardId, Amount = amount,
                    DisbursementDate = date, ApPaymentId = apPaymentId
                };
                _db.SubAwardDisbursements.Add(disbursement);
                subAward.TotalDisbursed = persistedDisbursements + amount;
                await _db.SaveChangesAsync(token);
                return disbursement;
            }, ct);
        }

        /// <summary>Compiles a donor financial report: budget vs actual by GL category, indirect
        /// cost recovery, source-supported FX variance when available, and beneficiary/distribution summary.</summary>
        public async Task<DonorReport> GenerateDonorReportAsync(Guid companyId, Guid grantId, DateTime periodStart, DateTime periodEnd, CancellationToken ct = default)
        {
            if (periodStart == default || periodEnd == default || periodStart.Date > periodEnd.Date ||
                (periodEnd.Date - periodStart.Date).TotalDays > 3660)
                throw new InvalidOperationException("A valid donor-report period of no more than ten years is required.");

            var grant = await _db.Grants.FirstOrDefaultAsync(g => g.Id == grantId && g.CompanyId == companyId, ct)
                ?? throw new InvalidOperationException("Grant not found.");
            var start = periodStart.Date;
            var endExclusive = periodEnd.Date.AddDays(1);

            // Match the periodised grant budget policy: include selected monthly budgets,
            // include annual budgets only for complete calendar years, and never prorate them.
            var budgetSource = await _db.GrantBudgetLines.AsNoTracking()
                .Where(x => x.GrantId == grantId && x.PeriodYear >= start.Year && x.PeriodYear <= periodEnd.Year)
                .ToListAsync(ct);
            var monthlyKeys = budgetSource.Where(x => x.PeriodMonth.HasValue)
                .Select(x => (x.GlAccountId, x.CostCentreId, x.PeriodYear)).ToHashSet();
            var selectedBudget = new Dictionary<Guid, decimal>();
            foreach (var line in budgetSource)
            {
                if (line.PeriodMonth.HasValue)
                {
                    var monthStart = new DateTime(line.PeriodYear, line.PeriodMonth.Value, 1);
                    if (monthStart < endExclusive && monthStart.AddMonths(1) > start)
                        selectedBudget[line.GlAccountId] = selectedBudget.GetValueOrDefault(line.GlAccountId) + line.BudgetAmount;
                    continue;
                }

                var yearStart = new DateTime(line.PeriodYear, 1, 1);
                var yearEndExclusive = yearStart.AddYears(1);
                if (!monthlyKeys.Contains((line.GlAccountId, line.CostCentreId, line.PeriodYear)) &&
                    start <= yearStart && endExclusive >= yearEndExclusive)
                    selectedBudget[line.GlAccountId] = selectedBudget.GetValueOrDefault(line.GlAccountId) + line.BudgetAmount;
            }

            var actuals = await _db.JournalEntries.AsNoTracking()
                .Where(j => j.CompanyId == companyId &&
                    j.EntryDate >= start && j.EntryDate < endExclusive &&
                    j.Source != JournalSource.YearEnd &&
                    (j.Status == JournalStatus.Posted || j.Status == JournalStatus.Reversed))
                .SelectMany(j => j.Lines)
                .Where(line => line.GrantId == grantId)
                .GroupBy(line => line.GlAccountId)
                .Select(group => new
                {
                    AccountId = group.Key,
                    Actual = group.Sum(line => line.BaseDebit - line.BaseCredit)
                })
                .ToDictionaryAsync(x => x.AccountId, x => x.Actual, ct);

            var accountIds = selectedBudget.Keys.Concat(actuals.Keys).Distinct().ToList();
            var accounts = await _db.GlAccounts.AsNoTracking()
                .Where(x => x.CompanyId == companyId && accountIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, ct);
            if (accounts.Count != accountIds.Count)
                throw new InvalidOperationException("Every donor-report budget and actual GL account must belong to the selected company.");

            var budgetLines = accountIds.Select(accountId =>
            {
                var budget = selectedBudget.GetValueOrDefault(accountId);
                var actual = actuals.GetValueOrDefault(accountId);
                return new GrantBudgetVsActualLine(accountId, accounts[accountId].Name,
                    budget, actual, budget - actual,
                    budget == 0m ? 0m : Math.Round(actual / budget * 100m, 2),
                    actual > budget);
            }).OrderBy(x => accounts[x.GlAccountId].Code, StringComparer.Ordinal).ToList();

            var totalBudget = budgetLines.Where(x => accounts[x.GlAccountId].Type == GlAccountType.Expense)
                .Sum(x => x.Budget);
            var totalActual = budgetLines.Where(x => accounts[x.GlAccountId].Type == GlAccountType.Expense)
                .Sum(x => x.Actual);

            // Recovery journals use an exact GRANT-RECOVERY-{grantId}-{yyyyMM}
            // reference. Validate the two-sided grant-tagged journal before including its
            // income leg; a forged prefix or a balanced but misclassified journal is not
            // donor-report evidence. Load the full recovery history so reversals can be
            // checked against their original, even when the two entries fall in different
            // reporting periods.
            var recoveryPrefix = $"GRANT-RECOVERY-{grantId:N}-";
            var recoverySources = await _db.JournalEntries.AsNoTracking()
                .Include(x => x.Lines)
                .Where(x => x.CompanyId == companyId && x.Source == JournalSource.Manual &&
                    x.Reference != null && x.Reference.StartsWith(recoveryPrefix))
                .ToListAsync(ct);
            var recoverySourceIds = recoverySources.Select(x => x.Id).ToArray();
            var recoveryReversalRows = recoverySourceIds.Length == 0
                ? new List<JournalEntry>()
                : await _db.JournalEntries.AsNoTracking().Include(x => x.Lines)
                    .Where(x => x.CompanyId == companyId && x.ReversalOfId.HasValue &&
                        recoverySourceIds.Contains(x.ReversalOfId.Value))
                    .ToListAsync(ct);
            // Load every direct sibling, including wrong-reference, Draft and duplicate
            // rows. They are lifecycle evidence, not optional reporting decorations.
            var recoveryEntries = recoverySources.Concat(recoveryReversalRows)
                .GroupBy(x => x.Id).Select(x => x.First()).ToList();
            var recoveryAccountIds = recoveryEntries.SelectMany(x => x.Lines)
                .Select(x => x.GlAccountId).Distinct().ToArray();
            var recoveryAccounts = await _db.GlAccounts.AsNoTracking()
                .Where(x => x.CompanyId == companyId && recoveryAccountIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, ct);
            var recoveryById = recoveryEntries.ToDictionary(x => x.Id);
            decimal indirectRecovered = 0m;

            bool ValidRecoveryStructure(JournalEntry journal, out JournalLine expenseLine, out JournalLine incomeLine)
            {
                expenseLine = null!;
                incomeLine = null!;
                if (string.IsNullOrWhiteSpace(journal.Reference) ||
                    !journal.Reference.StartsWith(recoveryPrefix, StringComparison.Ordinal))
                    return false;
                var suffix = journal.Reference.Substring(recoveryPrefix.Length);
                if (suffix.Length != 6 || !int.TryParse(suffix[..4], out var year) ||
                    !int.TryParse(suffix[4..], out var month) || year < 1 || month is < 1 or > 12 ||
                    journal.Lines.Count != 2 ||
                    journal.Lines.Any(x => x.GrantId != grantId || !recoveryAccounts.ContainsKey(x.GlAccountId)))
                    return false;

                expenseLine = journal.Lines.SingleOrDefault(x =>
                    recoveryAccounts[x.GlAccountId].Type == GlAccountType.Expense)!;
                incomeLine = journal.Lines.SingleOrDefault(x =>
                    recoveryAccounts[x.GlAccountId].Type == GlAccountType.Income)!;
                if (expenseLine == null || incomeLine == null ||
                    expenseLine.GlAccountId == incomeLine.GlAccountId ||
                    string.IsNullOrWhiteSpace(expenseLine.Currency) ||
                    !string.Equals(expenseLine.Currency, incomeLine.Currency, StringComparison.OrdinalIgnoreCase) ||
                    expenseLine.ExchangeRate <= 0m || expenseLine.ExchangeRate != incomeLine.ExchangeRate)
                    return false;

                var originalDirection = expenseLine.Debit > 0m && expenseLine.Credit == 0m &&
                    incomeLine.Credit > 0m && incomeLine.Debit == 0m;
                var reversalDirection = expenseLine.Credit > 0m && expenseLine.Debit == 0m &&
                    incomeLine.Debit > 0m && incomeLine.Credit == 0m;
                var expenseAmount = expenseLine.Debit - expenseLine.Credit;
                var incomeAmount = incomeLine.Credit - incomeLine.Debit;
                var expenseBase = expenseLine.BaseDebit - expenseLine.BaseCredit;
                var incomeBase = incomeLine.BaseCredit - incomeLine.BaseDebit;
                if ((!originalDirection && !reversalDirection) ||
                    expenseAmount != incomeAmount || expenseBase != incomeBase ||
                    Math.Abs(expenseLine.BaseDebit - expenseLine.Debit * expenseLine.ExchangeRate) > 0.005m ||
                    Math.Abs(expenseLine.BaseCredit - expenseLine.Credit * expenseLine.ExchangeRate) > 0.005m ||
                    Math.Abs(incomeLine.BaseDebit - incomeLine.Debit * incomeLine.ExchangeRate) > 0.005m ||
                    Math.Abs(incomeLine.BaseCredit - incomeLine.Credit * incomeLine.ExchangeRate) > 0.005m)
                    return false;

                if (journal.ReversalOfId == null)
                {
                    var directReversals = recoveryEntries.Where(x => x.ReversalOfId == journal.Id).ToList();
                    if (journal.Status == JournalStatus.Posted)
                        return directReversals.Count == 0 && journal.EntryDate.Year == year &&
                            journal.EntryDate.Month == month && originalDirection;
                    if (journal.Status == JournalStatus.Reversed)
                        return directReversals.Count == 1 &&
                            directReversals[0].Status == JournalStatus.Posted &&
                            journal.EntryDate.Year == year && journal.EntryDate.Month == month &&
                            originalDirection &&
                            ReconciliationService.JournalReversesExactly(journal, directReversals[0]);
                    return false;
                }

                if (!recoveryById.TryGetValue(journal.ReversalOfId.Value, out var original) ||
                    original.ReversalOfId != null || original.Status != JournalStatus.Reversed ||
                    journal.Status != JournalStatus.Posted ||
                    original.CompanyId != journal.CompanyId || original.Source != journal.Source ||
                    !string.Equals(original.Reference, journal.Reference, StringComparison.Ordinal) ||
                    journal.EntryDate.Date < original.EntryDate.Date ||
                    !ReconciliationService.JournalReversesExactly(original, journal) ||
                    !ValidRecoveryStructureWithoutRecursion(original, out var originalExpense, out var originalIncome))
                    return false;

                return reversalDirection &&
                    expenseLine.GlAccountId == originalExpense.GlAccountId &&
                    incomeLine.GlAccountId == originalIncome.GlAccountId &&
                    expenseLine.Debit == originalExpense.Credit &&
                    expenseLine.Credit == originalExpense.Debit &&
                    incomeLine.Debit == originalIncome.Credit &&
                    incomeLine.Credit == originalIncome.Debit &&
                    expenseLine.BaseDebit == originalExpense.BaseCredit &&
                    expenseLine.BaseCredit == originalExpense.BaseDebit &&
                    incomeLine.BaseDebit == originalIncome.BaseCredit &&
                    incomeLine.BaseCredit == originalIncome.BaseDebit &&
                    string.Equals(expenseLine.Currency, originalExpense.Currency, StringComparison.OrdinalIgnoreCase) &&
                    expenseLine.ExchangeRate == originalExpense.ExchangeRate;
            }

            bool ValidRecoveryStructureWithoutRecursion(JournalEntry journal, out JournalLine expenseLine, out JournalLine incomeLine)
            {
                expenseLine = null!;
                incomeLine = null!;
                if (string.IsNullOrWhiteSpace(journal.Reference) ||
                    !journal.Reference.StartsWith(recoveryPrefix, StringComparison.Ordinal)) return false;
                var suffix = journal.Reference.Substring(recoveryPrefix.Length);
                if (suffix.Length != 6 || !int.TryParse(suffix[..4], out var year) ||
                    !int.TryParse(suffix[4..], out var month) || year < 1 || month is < 1 or > 12 ||
                    journal.EntryDate.Year != year || journal.EntryDate.Month != month ||
                    journal.Lines.Count != 2 ||
                    journal.Lines.Any(x => x.GrantId != grantId || !recoveryAccounts.ContainsKey(x.GlAccountId)))
                    return false;
                expenseLine = journal.Lines.SingleOrDefault(x =>
                    recoveryAccounts[x.GlAccountId].Type == GlAccountType.Expense)!;
                incomeLine = journal.Lines.SingleOrDefault(x =>
                    recoveryAccounts[x.GlAccountId].Type == GlAccountType.Income)!;
                if (expenseLine == null || incomeLine == null ||
                    !string.Equals(expenseLine.Currency, incomeLine.Currency, StringComparison.OrdinalIgnoreCase) ||
                    expenseLine.ExchangeRate <= 0m || expenseLine.ExchangeRate != incomeLine.ExchangeRate)
                    return false;
                return expenseLine.Debit > 0m && expenseLine.Credit == 0m &&
                    incomeLine.Credit > 0m && incomeLine.Debit == 0m &&
                    expenseLine.Debit == incomeLine.Credit &&
                    expenseLine.BaseDebit == incomeLine.BaseCredit &&
                    Math.Abs(expenseLine.BaseDebit - expenseLine.Debit * expenseLine.ExchangeRate) <= 0.005m;
            }

            foreach (var journal in recoveryEntries.Where(x => x.EntryDate >= start && x.EntryDate < endExclusive))
            {
                if (!ValidRecoveryStructure(journal, out _, out var incomeLine))
                    throw new InvalidOperationException($"Grant recovery journal {journal.EntryNo} has an invalid reference, account classification, currency, amount, grant tag or reversal link; it is excluded from donor reporting.");
                if (journal.ReversalOfId == null && journal.Status == JournalStatus.Reversed)
                {
                    var linkedReversals = recoveryEntries.Where(x =>
                        x.ReversalOfId == journal.Id).ToList();
                    if (linkedReversals.Count != 1 ||
                        !ReconciliationService.JournalReversesExactly(journal, linkedReversals[0]))
                        throw new InvalidOperationException($"Grant recovery journal {journal.EntryNo} must have exactly one posted, exact reversal; missing, duplicate or altered reversal evidence blocks donor reporting.");
                }
                indirectRecovered += incomeLine.BaseCredit - incomeLine.BaseDebit;
            }

            var company = await _db.Companies.AsNoTracking()
                .Where(c => c.Id == companyId)
                .Select(c => new { c.FunctionalCurrency })
                .SingleAsync(ct);
            decimal? fxVariance = null;
            var fxVarianceStatus = string.Equals(grant.Currency, company.FunctionalCurrency,
                StringComparison.OrdinalIgnoreCase)
                ? "Not applicable: grant and company functional currencies are the same."
                : "Not calculated: donor-report actuals are already functional-currency ledger values. Grant-level FX variance requires source-linked transaction-currency balances and realised or unrealised FX evidence; applying a period-end rate to functional-currency totals would be misleading.";
            if (string.Equals(grant.Currency, company.FunctionalCurrency,
                StringComparison.OrdinalIgnoreCase))
                fxVariance = 0m;

            var distributions = await _db.Distributions.Where(d =>
                d.CompanyId == companyId && d.GrantId == grantId &&
                d.DistributionDate >= start && d.DistributionDate < endExclusive).ToListAsync(ct);
            var beneficiaryCount = distributions.Select(d => d.BeneficiaryId).Distinct().Count();
            var totalDistributed = distributions.Sum(d => d.Quantity);

            return new DonorReport(grant, start, periodEnd.Date, budgetLines,
                totalBudget, totalActual, indirectRecovered, fxVariance, fxVarianceStatus,
                beneficiaryCount, totalDistributed);
        }

        public async Task<GrantCloseoutChecklist> InitiateCloseoutAsync(Guid companyId, Guid grantId, CancellationToken ct = default)
        {
            return await _db.InTransactionAsync(async token =>
            {
                // Checklist creation shares the grant-level lock used by sub-award creation,
                // disbursement and closeout attestation. Concurrent callers therefore return
                // the same persisted checklist instead of racing to create duplicate records.
                await _db.AcquireTransactionLockAsync($"grant-subaward:{companyId:N}:{grantId:N}", token);
                if (!await _db.Grants.AnyAsync(g => g.Id == grantId && g.CompanyId == companyId, token))
                    throw new InvalidOperationException("Grant not found for closeout in the selected company.");

                var existing = await _db.GrantCloseoutChecklists.FirstOrDefaultAsync(c =>
                    c.GrantId == grantId && c.CompanyId == companyId, token);
                if (existing != null) return existing;

                var checklist = new GrantCloseoutChecklist { CompanyId = companyId, GrantId = grantId };
                _db.GrantCloseoutChecklists.Add(checklist);
                await _db.SaveChangesAsync(token);
                return checklist;
            }, ct);
        }

        public async Task<GrantCloseoutChecklist> UpdateCloseoutChecklistAsync(Guid companyId, Guid checklistId,
            bool allExpendituresPosted, bool subAwardsClosed, bool indirectCostCalculated, bool finalReportGenerated,
            decimal? surplusAmount, string? surplusDisposition, Guid acknowledgedBy, CancellationToken ct = default)
        {
            return await _db.InTransactionAsync(async token =>
            {
                if (surplusAmount < 0m || (surplusAmount > 0m && string.IsNullOrWhiteSpace(surplusDisposition)))
                    throw new InvalidOperationException("A non-negative surplus amount is required; any positive surplus must have a documented disposition.");
                var checklist = await _db.GrantCloseoutChecklists.FirstOrDefaultAsync(c =>
                    c.Id == checklistId && c.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Closeout checklist not found.");
                if (checklist.AcknowledgedAt.HasValue)
                    throw new InvalidOperationException("An acknowledged grant closeout is immutable. Reopening requires a separately governed process.");
                var grant = await _db.Grants.FirstOrDefaultAsync(g =>
                    g.Id == checklist.GrantId && g.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("The grant linked to this closeout checklist no longer exists in the selected company.");

                if (subAwardsClosed)
                {
                    // Use the same grant-level lock as sub-award creation and disbursement.
                    // This prevents a disbursement from racing the final closeout attestation.
                    await _db.AcquireTransactionLockAsync($"grant-subaward:{companyId:N}:{grant.Id:N}", token);
                    await _db.Entry(checklist).ReloadAsync(token);
                    await _db.Entry(grant).ReloadAsync(token);
                    if (checklist.AcknowledgedAt.HasValue)
                        throw new InvalidOperationException("An acknowledged grant closeout is immutable. Reopening requires a separately governed process.");

                    var subAwards = await _db.SubAwards.Where(x =>
                        x.CompanyId == companyId && x.GrantId == grant.Id)
                        .Select(x => new { x.Id, x.Status, x.Amount, x.TotalDisbursed })
                        .ToListAsync(token);
                    if (subAwards.Any(x => x.Status == SubAwardStatus.Active))
                        throw new InvalidOperationException("Active sub-awards must be formally closed before the grant closeout can attest that all sub-awards are closed.");
                    var subAwardIds = subAwards.Select(x => x.Id).ToArray();
                    var disbursements = subAwardIds.Length == 0
                        ? new Dictionary<Guid, decimal>()
                        : await _db.SubAwardDisbursements.Where(x => subAwardIds.Contains(x.SubAwardId))
                            .GroupBy(x => x.SubAwardId)
                            .Select(group => new { SubAwardId = group.Key, Amount = group.Sum(x => x.Amount) })
                            .ToDictionaryAsync(x => x.SubAwardId, x => x.Amount, token);
                    if (subAwards.Any(x => x.TotalDisbursed > x.Amount ||
                        Math.Abs(x.TotalDisbursed - disbursements.GetValueOrDefault(x.Id)) > 0.01m))
                        throw new InvalidOperationException("Sub-award disbursement totals must reconcile to their immutable disbursement records and remain within each award before grant closeout.");

                    // A previously accepted disbursement cannot remain valid merely because
                    // its AP payment was later cancelled, reversed, or detached from its vendor.
                    // Recheck the source payment and its exact posted journal at closeout.
                    var linkedDisbursements = await _db.SubAwardDisbursements
                        .Where(x => subAwardIds.Contains(x.SubAwardId) && x.ApPaymentId.HasValue)
                        .ToListAsync(token);
                    foreach (var disbursement in linkedDisbursements)
                    {
                        var award = await _db.SubAwards.FirstOrDefaultAsync(x =>
                            x.Id == disbursement.SubAwardId && x.CompanyId == companyId &&
                            x.GrantId == grant.Id, token);
                        var payment = await _db.ApPayments.FirstOrDefaultAsync(x =>
                            x.Id == disbursement.ApPaymentId!.Value && x.CompanyId == companyId, token);
                        if (award == null || payment == null || !award.SubAwardeeVendorId.HasValue ||
                            !payment.JournalEntryId.HasValue ||
                            !string.Equals(payment.Currency, award.Currency, StringComparison.OrdinalIgnoreCase) ||
                            disbursement.DisbursementDate.Date < payment.PaymentDate.Date ||
                            payment.Amount <= 0m || disbursement.Amount <= 0m)
                            throw new InvalidOperationException("Every AP-linked sub-award disbursement must retain its same-company payment, vendor, currency, date and source-journal linkage through grant closeout.");

                        var linkedPaymentDisbursements = await _db.SubAwardDisbursements
                            .Where(x => x.ApPaymentId == payment.Id)
                            .SumAsync(x => (decimal?)x.Amount, token) ?? 0m;
                        var supplier = await _db.Suppliers.FirstOrDefaultAsync(x =>
                            x.Id == payment.SupplierId && x.CompanyId == companyId, token);
                        if (linkedPaymentDisbursements <= 0m ||
                            linkedPaymentDisbursements > payment.Amount + 0.01m ||
                            supplier == null || supplier.ProcurementVendorId != award.SubAwardeeVendorId)
                            throw new InvalidOperationException("An AP-linked sub-award disbursement no longer matches its approved supplier/vendor crosswalk.");

                        var paymentJournal = await _db.JournalEntries.Include(x => x.Lines).FirstOrDefaultAsync(x =>
                            x.Id == payment.JournalEntryId.Value && x.CompanyId == companyId &&
                            x.Source == JournalSource.AP && x.Status == JournalStatus.Posted &&
                            x.Reference == payment.PaymentNo && x.ReversalOfId == null &&
                            !_db.JournalEntries.Any(reversal => reversal.CompanyId == companyId &&
                                reversal.ReversalOfId == x.Id), token);
                        if (paymentJournal == null || paymentJournal.Lines.Count < 2 ||
                            Math.Abs(paymentJournal.Lines.Sum(x => x.Debit) - payment.Amount) > 0.01m ||
                            Math.Abs(paymentJournal.Lines.Sum(x => x.Credit) - payment.Amount) > 0.01m ||
                            Math.Abs(paymentJournal.Lines.Sum(x => x.BaseDebit) - payment.Amount) > 0.01m ||
                            Math.Abs(paymentJournal.Lines.Sum(x => x.BaseCredit) - payment.Amount) > 0.01m ||
                            paymentJournal.Lines.Any(x =>
                                !string.Equals(x.Currency, payment.Currency, StringComparison.OrdinalIgnoreCase) ||
                                Math.Abs(x.ExchangeRate - 1m) > 0.0000001m ||
                                x.BaseDebit != x.Debit || x.BaseCredit != x.Credit))
                            throw new InvalidOperationException("An AP-linked sub-award disbursement no longer has an exact posted, unreversed AP payment journal matching its payment amount and currency.");
                    }
                }

                checklist.AllExpendituresPosted = allExpendituresPosted;
                checklist.SubAwardsClosed = subAwardsClosed;
                checklist.IndirectCostCalculated = indirectCostCalculated;
                checklist.FinalDonorReportGenerated = finalReportGenerated;
                checklist.SurplusIdentified = surplusAmount.HasValue && surplusAmount > 0;
                checklist.SurplusAmount = surplusAmount;
                checklist.SurplusDisposition = surplusDisposition;

                if (allExpendituresPosted && subAwardsClosed && indirectCostCalculated && finalReportGenerated)
                {
                    if (checklist.CreatedBy == acknowledgedBy)
                        throw new InvalidOperationException("The user who initiated the closeout checklist cannot independently acknowledge and close the grant.");
                    checklist.AcknowledgedBy = acknowledgedBy;
                    checklist.AcknowledgedAt = DateTime.UtcNow;
                    grant.Status = GrantStatus.Closed;
                }

                await _db.SaveChangesAsync(token);
                return checklist;
            }, ct);
        }
    }
}
