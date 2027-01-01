using System.Text.Json;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services
{
    public record CashFlowLine(string Label, decimal Amount);

    public record CashFlowStatementResult(
        DateTime PeriodStart, DateTime PeriodEnd,
        decimal NetProfit, List<CashFlowLine> OperatingAdjustments, decimal NetCashFromOperating,
        List<CashFlowLine> InvestingActivities, decimal NetCashFromInvesting,
        List<CashFlowLine> FinancingActivities, decimal NetCashFromFinancing,
        decimal NetIncreaseInCash, decimal CashAtStart, decimal CashAtEnd, decimal ReconciliationDifference)
    {
        /// <summary>Investing/financing transactions recorded without a cash movement. These are disclosed separately and excluded from cash totals.</summary>
        public List<CashFlowLine> NonCashInvestingAndFinancing { get; init; } = new();

        /// <summary>Transactions or account movements that cannot be safely classified into the indirect cash-flow statement.</summary>
        public List<string> ClassificationExceptions { get; init; } = new();

        /// <summary>IAS 7 separate effect of exchange-rate changes on cash and cash equivalents.</summary>
        public decimal FxEffectOnCash { get; init; }
        public decimal OperatingProfitStartingPoint { get; init; } = NetProfit;
        public string OperatingProfitStartingPointLabel { get; init; } = "Profit or loss";
        public decimal IncomeTaxCashMovement { get; init; }
        public bool IncomeTaxCashFlowEvidenceComplete { get; init; } = true;
        public int IncomeTaxCashMovementEvidenceCount { get; init; }
    }

    /// <summary>
    /// IAS 7 indirect-method statement. The starting subtotal is framework- and effective-date
    /// aware (profit or loss, or IFRS 18 operating profit or loss).
    /// It adjusts for non-cash charges and classified working-capital balances. Investing and financing cash
    /// movements are derived only from posted journals that contain both a cash-equivalent GL
    /// line and a counterpart account explicitly classified to the relevant activity. Fixed-asset
    /// register acquisition cost and disposal proceeds are not treated as cash by themselves.
    /// </summary>
    public class CashFlowStatementService
    {
        internal sealed record DepreciationJournalEvidence(DateTime EntryDate, JournalSource Source, JournalStatus Status, DateTime? ReversalDate, bool ReversalEvidenceValid, bool HasReversalRecord = false);

        internal sealed record Ifrs18CashFlowStartingPoint(
            decimal Amount, bool IsApplicable, bool IsComplete, string? Exception);

        internal sealed record Ifrs18CashFlowPnlLine(
            Guid JournalEntryId, Guid AccountId, DateTime EntryDate, JournalSource Source,
            GlAccountType AccountType, CashFlowCategory CashFlowCategory,
            decimal BaseDebit, decimal BaseCredit, string? Ifrs18Category);

        internal static string? ResolveIfrs18AccountCategory(
            Ifrs18ProfitOrLossPresentation presentation, Guid accountId, DateTime entryDate)
        {
            var segments = presentation.Segments.Count > 0
                ? presentation.Segments
                : new[] { presentation };
            var applicableSegments = segments.Where(segment =>
                entryDate.Date >= segment.PeriodStart.Date && entryDate.Date <= segment.PeriodEnd.Date).ToArray();
            if (applicableSegments.Length != 1) return null;
            var categories = applicableSegments[0].AccountLines
                .Where(line => line.AccountId == accountId)
                .Select(line => line.Category)
                .Distinct(StringComparer.Ordinal).ToArray();
            return categories.Length == 1 ? categories[0] : null;
        }

        internal static decimal CalculateIfrs18CashFlowPnlAdjustment(
            IEnumerable<(string? Ifrs18Category, CashFlowCategory CashFlowCategory, decimal Debit, decimal Credit)> lines)
        {
            decimal adjustment = 0m;
            foreach (var line in lines)
            {
                var profitOrLossEffect = line.Credit - line.Debit;
                if (string.Equals(line.Ifrs18Category, Ifrs18PresentationCategories.Operating,
                        StringComparison.Ordinal) &&
                    line.CashFlowCategory is CashFlowCategory.Investing or CashFlowCategory.Financing)
                    adjustment -= profitOrLossEffect;
                else if ((string.Equals(line.Ifrs18Category, Ifrs18PresentationCategories.Investing,
                             StringComparison.Ordinal) ||
                          string.Equals(line.Ifrs18Category, Ifrs18PresentationCategories.Financing,
                             StringComparison.Ordinal)) &&
                         line.CashFlowCategory == CashFlowCategory.Operating)
                    adjustment += profitOrLossEffect;
            }
            return adjustment;
        }

        internal static Ifrs18CashFlowStartingPoint ResolveIfrs18CashFlowStartingPoint(
            decimal netProfit, bool isApplicable, bool mappingComplete,
            decimal operatingProfitOrLoss, decimal profitOrLossBeforeIncomeTaxes,
            decimal profitOrLossFromContinuingOperations, decimal discontinuedOperations,
            decimal presentedProfitOrLoss, decimal totalTaxAccountEffect,
            bool incomeTaxCashFlowEvidenceComplete = false)
        {
            if (!isApplicable)
                return new Ifrs18CashFlowStartingPoint(netProfit, false, true, null);
            if (!mappingComplete)
                return new Ifrs18CashFlowStartingPoint(netProfit, true, false,
                    "IFRS 18 operating-profit starting point is incomplete because approved effective-dated P&L mappings do not cover every account.");
            if (Math.Abs(discontinuedOperations) > 0.01m)
                return new Ifrs18CashFlowStartingPoint(netProfit, true, false,
                    "Discontinued-operation cash-flow allocation is not yet supported by the IFRS 18 indirect-method bridge.");
            if (Math.Abs(presentedProfitOrLoss - netProfit) > 0.01m)
                return new Ifrs18CashFlowStartingPoint(netProfit, true, false,
                    "The IFRS 18 profit-or-loss presentation does not reconcile to the ledger-derived income statement.");
            var expectedTaxExpense = profitOrLossBeforeIncomeTaxes - profitOrLossFromContinuingOperations;
            if (Math.Abs(expectedTaxExpense + totalTaxAccountEffect) > 0.01m)
                return new Ifrs18CashFlowStartingPoint(netProfit, true, false,
                    "IFRS 18 income-tax account movements do not reconcile to the presented tax expense.");
            if (Math.Abs(expectedTaxExpense) > 0.01m && !incomeTaxCashFlowEvidenceComplete)
                return new Ifrs18CashFlowStartingPoint(netProfit, true, false,
                    "Income-tax cash flows are not yet linked to approved tax control-account evidence; the IFRS 18 indirect-method report cannot be approved.");
            return new Ifrs18CashFlowStartingPoint(
                operatingProfitOrLoss, true, true, null);
        }

        internal static (decimal Amount, int UnsupportedCount) ResolveDepreciationAddBack(
            IReadOnlyList<(decimal Amount, DateTime PeriodDate, Guid? JournalEntryId)> entries,
            IReadOnlyDictionary<Guid, DepreciationJournalEvidence> journals,
            DateTime reportingPeriodStart,
            DateTime reportingPeriodEnd)
        {
            decimal amount = 0m;
            var unsupported = 0;
            foreach (var entry in entries)
            {
                if (entry.Amount <= 0m)
                {
                    if (entry.PeriodDate.Date >= reportingPeriodStart.Date &&
                        entry.PeriodDate.Date <= reportingPeriodEnd.Date)
                        unsupported++;
                    continue;
                }

                var originalInPeriod = entry.PeriodDate.Date >= reportingPeriodStart.Date &&
                    entry.PeriodDate.Date <= reportingPeriodEnd.Date;
                if (!entry.JournalEntryId.HasValue ||
                    !journals.TryGetValue(entry.JournalEntryId.Value, out var journal))
                {
                    if (originalInPeriod) unsupported++;
                    continue;
                }

                var reversalInPeriod = journal.ReversalDate.HasValue &&
                    journal.ReversalDate.Value.Date >= reportingPeriodStart.Date &&
                    journal.ReversalDate.Value.Date <= reportingPeriodEnd.Date;
                var relevantInPeriod = originalInPeriod || reversalInPeriod;
                var exactSource = journal.EntryDate.Date == entry.PeriodDate.Date &&
                    journal.Source == JournalSource.Assets;
                if (!exactSource)
                {
                    if (relevantInPeriod) unsupported++;
                    continue;
                }

                if (journal.Status == JournalStatus.Posted)
                {
                    // A draft, pending, duplicate or otherwise malformed reversal sibling
                    // invalidates the source even when the original row still says Posted.
                    if (journal.HasReversalRecord || journal.ReversalDate.HasValue)
                    {
                        if (relevantInPeriod) unsupported++;
                        continue;
                    }
                    if (originalInPeriod) amount += entry.Amount;
                    continue;
                }

                if (journal.Status == JournalStatus.Reversed)
                {
                    if (!journal.HasReversalRecord || !journal.ReversalDate.HasValue || !journal.ReversalEvidenceValid ||
                        journal.ReversalDate.Value.Date < journal.EntryDate.Date)
                    {
                        if (relevantInPeriod) unsupported++;
                        continue;
                    }
                    // The original non-cash expense is added back in its posting period;
                    // its reversal is deducted in the period in which that reversal posts.
                    if (originalInPeriod) amount += entry.Amount;
                    if (reversalInPeriod) amount -= entry.Amount;
                    continue;
                }

                if (relevantInPeriod) unsupported++;
            }

            return (amount, unsupported);
        }

        private readonly ApexErpDbContext _db;
        private readonly ReportingService _reporting;
        private readonly FrameworkAccountingRuleService? _frameworkRules;

        public CashFlowStatementService(ApexErpDbContext db, ReportingService reporting,
            FrameworkAccountingRuleService? frameworkRules = null)
        {
            _db = db;
            _reporting = reporting;
            _frameworkRules = frameworkRules;
        }

        public async Task<CashFlowStatementResult> GetStatementAsync(
            Guid companyId, DateTime periodStart, DateTime periodEnd, CancellationToken ct = default,
            Ifrs18ProfitOrLossPresentation? ifrs18Presentation = null, bool requireIfrs18Profile = false,
            IReadOnlyList<Ias7CashFlowPolicyRecord>? ias7Policies = null,
            string? reportingFrameworkCode = "IFRS",
            bool requireIncomeTaxCashFlowEvidence = false)
        {
            if (periodStart == default || periodEnd == default || periodStart.Date > periodEnd.Date)
                throw new ArgumentException("A valid cash-flow reporting period is required.");

            var start = ReportingDates.StartInclusive(periodStart);
            var endExclusive = ReportingDates.EndExclusive(periodEnd);
            var startAsOf = start.AddDays(-1);
            var incomeStatement = await _reporting.GetIncomeStatementAsync(companyId, start, periodEnd.Date, ct);
            var netProfit = incomeStatement.NetProfit;
            var accounts = await _db.GlAccounts.Where(a => a.CompanyId == companyId).ToListAsync(ct);
            var cashAccounts = accounts
                .Where(Ias7CashFlowCategoryResolver.IsCashAndCashEquivalentAccount)
                .ToList();
            var cashAccountIds = cashAccounts.Select(a => a.Id).ToHashSet();
            await ReconciliationService.EnsureCashJournalReversalEvidenceAsync(
                _db.JournalEntries, _db.JournalLines, _db.GlAccounts,
                companyId, cashAccountIds, endExclusive, ct, "IAS 7 entity cash-flow statement");
            var incomeTaxCashMovements = new List<IncomeTaxCashFlowMovement>();
            var taxControlAccountIds = new HashSet<Guid>();
            var incomeTaxCashControlCategories = new Dictionary<Guid, CashFlowCategory>();
            string? incomeTaxEvidenceException = null;
            if (ifrs18Presentation != null || requireIfrs18Profile || requireIncomeTaxCashFlowEvidence)
            {
                if (_frameworkRules == null)
                    incomeTaxEvidenceException = "Framework accounting source-register access is not configured.";
                else
                {
                    try
                    {
                        var evidence = await GroupFinancialStatementPackService.ResolvePublishedIncomeTaxCashFlowEvidenceAsync(
                            _db, _frameworkRules, companyId, periodStart.Date, periodEnd.Date, ct,
                            expectedFrameworkCode: reportingFrameworkCode);
                        incomeTaxCashMovements.AddRange(evidence.Movements);
                        taxControlAccountIds.UnionWith(evidence.TaxControlAccountIds);
                        foreach (var movement in evidence.Movements)
                            if (!incomeTaxCashControlCategories.TryAdd(movement.TaxControlLineId, movement.ActivityCategory))
                                throw new InvalidOperationException("A tax-control journal line is mapped to more than one cash-flow activity.");
                    }
                    catch (InvalidOperationException ex)
                    {
                        incomeTaxEvidenceException = ex.Message;
                    }
                    catch (JsonException)
                    {
                        incomeTaxEvidenceException = "The published income-tax source register contains an invalid schedule payload.";
                    }
                }
            }
            var incomeTaxEvidenceComplete = incomeTaxEvidenceException == null;
            var cashFlowCategoryResolutions = new Dictionary<DateTime, CashFlowCategoryResolution>();
            var cashFlowCategoryExceptions = new List<string>();
            if (incomeTaxEvidenceException != null)
                cashFlowCategoryExceptions.Add("Income-tax cash-flow evidence: " + incomeTaxEvidenceException);
            CashFlowCategoryResolution ResolveCashFlowCategories(DateTime date)
            {
                var key = date.Date;
                if (!cashFlowCategoryResolutions.TryGetValue(key, out var resolution))
                {
                    resolution = Ias7CashFlowCategoryResolver.Resolve(
                        accounts, key, ifrs18Presentation, requireIfrs18Profile, ias7Policies, reportingFrameworkCode);
                    cashFlowCategoryResolutions[key] = resolution;
                    cashFlowCategoryExceptions.AddRange(resolution.Exceptions);
                }
                return resolution;
            }
            CashFlowCategory ResolveCashFlowCategory(Guid accountId, DateTime date, CashFlowCategory fallback)
            {
                var resolution = ResolveCashFlowCategories(date);
                return resolution.Categories.TryGetValue(accountId, out var category)
                    ? category : fallback;
            }

            var pnlRows = await (
                from line in _db.JournalLines
                join account in _db.GlAccounts on line.GlAccountId equals account.Id
                join journal in _db.JournalEntries on line.JournalEntryId equals journal.Id
                where journal.CompanyId == companyId &&
                    (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                    journal.EntryDate >= start && journal.EntryDate < endExclusive &&
                    (account.Type == GlAccountType.Income || account.Type == GlAccountType.Expense)
                select new Ifrs18CashFlowPnlLine(line.JournalEntryId, account.Id,
                    journal.EntryDate, journal.Source, account.Type, account.CashFlowCategory,
                    line.BaseDebit, line.BaseCredit, null)
            ).ToListAsync(ct);
            var pnlLines = pnlRows.Select(line => line with
            {
                CashFlowCategory = ResolveCashFlowCategory(line.AccountId, line.EntryDate, line.CashFlowCategory),
                Ifrs18Category = ifrs18Presentation == null ? null :
                    ResolveIfrs18AccountCategory(ifrs18Presentation, line.AccountId, line.EntryDate)
            }).ToList();
            var taxPnlLines = pnlLines.Where(line =>
                string.Equals(line.Ifrs18Category, Ifrs18PresentationCategories.IncomeTax,
                    StringComparison.Ordinal)).ToList();
            var totalTaxAccountEffect = taxPnlLines.Sum(line => line.BaseCredit - line.BaseDebit);
            var ifrs18StartingPoint = ifrs18Presentation == null
                ? requireIfrs18Profile
                    ? new Ifrs18CashFlowStartingPoint(netProfit, true, false,
                        "This reporting period requires an effective IFRS 18 presentation, but no complete presentation was supplied.")
                    : new Ifrs18CashFlowStartingPoint(netProfit, false, true, null)
                : ResolveIfrs18CashFlowStartingPoint(netProfit, true,
                    ifrs18Presentation.MappingComplete && pnlLines.All(line => line.Ifrs18Category != null),
                    ifrs18Presentation.OperatingProfitOrLoss,
                    ifrs18Presentation.ProfitOrLossBeforeIncomeTaxes,
                    ifrs18Presentation.ProfitOrLossFromContinuingOperations,
                    ifrs18Presentation.DiscontinuedOperations, ifrs18Presentation.ProfitOrLoss,
                    totalTaxAccountEffect, incomeTaxEvidenceComplete);

            var classificationExceptions = cashFlowCategoryExceptions;
            if (string.Equals(reportingFrameworkCode, "IPSAS_CASH", StringComparison.OrdinalIgnoreCase))
                classificationExceptions.Add("IPSAS Cash Basis requires a statement of cash receipts and payments; this accrual indirect-method statement is not an acceptable substitute.");
            var unclassifiedBankAccountIds = accounts
                .Where(Ias7CashFlowCategoryResolver.IsInvalidCashAndCashEquivalentAccount)
                .Select(a => a.Id).ToHashSet();
            foreach (var account in accounts.Where(a => unclassifiedBankAccountIds.Contains(a.Id)))
                classificationExceptions.Add(
                    $"GL account {account.Code} — {account.Name} is marked as a bank account or cash equivalent but is not explicitly classified as cash and cash equivalents on an eligible Asset account; its balance is excluded pending accounting-policy review.");

            // A bank flag identifies the operational bank account; it is not, by itself,
            // evidence that the balance qualifies as cash and cash equivalents for IAS 7.
            // Use only explicit chart-of-accounts classification in the statement totals.
            var openingTb = (await _reporting.GetTrialBalanceAsync(companyId, startAsOf, ct))
                .ToDictionary(l => l.Code, l => l.Debit - l.Credit);
            var closingTb = (await _reporting.GetTrialBalanceAsync(companyId, periodEnd.Date, ct))
                .ToDictionary(l => l.Code, l => l.Debit - l.Credit);

            // ---- Operating activities (indirect method) ----
            var operatingAdjustments = new List<CashFlowLine>();
            if (ifrs18StartingPoint.Exception != null)
                classificationExceptions.Add(ifrs18StartingPoint.Exception);
            // Depreciation add-backs and their reversals are reconstructed from exact source
            // journals so historical periods retain the original charge while the reversal
            // appears as a negative non-cash adjustment in its own posting period.
            var reversalSourceIds = _db.JournalEntries
                .Where(j => j.CompanyId == companyId && j.Status == JournalStatus.Posted &&
                    j.ReversalOfId.HasValue && j.EntryDate >= start && j.EntryDate < endExclusive)
                .Select(j => j.ReversalOfId!.Value);
            var depreciationEntries = await _db.DepreciationEntries
                .Where(d => d.CompanyId == companyId &&
                    ((d.PeriodDate >= start && d.PeriodDate < endExclusive) ||
                     (d.JournalEntryId.HasValue && reversalSourceIds.Contains(d.JournalEntryId.Value))))
                .Select(d => new { d.Amount, d.PeriodDate, d.JournalEntryId })
                .ToListAsync(ct);
            var depreciationJournalIds = depreciationEntries.Where(x => x.JournalEntryId.HasValue)
                .Select(x => x.JournalEntryId!.Value).Distinct().ToArray();
            var depreciationJournalRows = depreciationJournalIds.Length == 0
                ? new List<JournalEntry>()
                : await _db.JournalEntries.AsNoTracking().Include(j => j.Lines)
                    .Where(j => j.CompanyId == companyId &&
                        (depreciationJournalIds.Contains(j.Id) ||
                         (j.ReversalOfId.HasValue && depreciationJournalIds.Contains(j.ReversalOfId.Value))))
                    .ToListAsync(ct);
            var depreciationJournals = depreciationJournalRows
                .Where(j => depreciationJournalIds.Contains(j.Id))
                .ToDictionary(j => j.Id, j =>
                {
                    // Include every direct sibling, regardless of status. Ignoring a Draft or
                    // Pending sibling would let a forged duplicate reversal coexist with a
                    // supposedly valid posted source or compensating journal.
                    var reversalRows = depreciationJournalRows.Where(reversal =>
                        reversal.ReversalOfId == j.Id && reversal.CompanyId == companyId).ToList();
                    var reversal = reversalRows.Count == 1 ? reversalRows[0] : null;
                    var validReversal = reversal != null &&
                        ReconciliationService.JournalReversesExactly(j, reversal);
                    var reversalDate = reversalRows.Count > 0
                        ? reversalRows.Min(x => x.EntryDate).Date
                        : (DateTime?)null;
                    return new DepreciationJournalEvidence(j.EntryDate.Date, j.Source, j.Status,
                        reversalDate, validReversal, reversalRows.Count > 0);
                });

            var depreciationResolution = ResolveDepreciationAddBack(
                depreciationEntries.Select(x => (x.Amount, x.PeriodDate, x.JournalEntryId)).ToList(),
                depreciationJournals,
                periodStart,
                periodEnd);
            var depreciationJournalIdsInPeriod = depreciationJournalRows
                .Where(j => j.CompanyId == companyId && j.Source == JournalSource.Assets &&
                    (j.Status == JournalStatus.Posted || j.Status == JournalStatus.Reversed) &&
                    j.EntryDate >= start && j.EntryDate < endExclusive &&
                    (depreciationJournalIds.Contains(j.Id) ||
                     (j.ReversalOfId.HasValue && depreciationJournalIds.Contains(j.ReversalOfId.Value))))
                .Select(j => j.Id).ToHashSet();
            var depreciationExpenseLines = pnlLines.Where(line =>
                depreciationJournalIdsInPeriod.Contains(line.JournalEntryId) &&
                line.Source == JournalSource.Assets && line.AccountType == GlAccountType.Expense).ToList();
            var journalDepreciationTotal = depreciationExpenseLines.Sum(line => line.BaseDebit - line.BaseCredit);
            var depreciationEvidenceMatches =
                Math.Abs(journalDepreciationTotal - depreciationResolution.Amount) <= 0.01m;
            var unsupportedDepreciationCount = depreciationResolution.UnsupportedCount;
            if (!depreciationEvidenceMatches) unsupportedDepreciationCount++;
            var depreciationCharge = !depreciationEvidenceMatches ? 0m :
                ifrs18StartingPoint.IsApplicable && ifrs18StartingPoint.IsComplete
                    ? depreciationExpenseLines
                        .Where(line => string.Equals(line.Ifrs18Category,
                            Ifrs18PresentationCategories.Operating, StringComparison.Ordinal))
                        .Sum(line => line.BaseDebit - line.BaseCredit)
                    : journalDepreciationTotal;
            if (unsupportedDepreciationCount > 0)
                classificationExceptions.Add($"{unsupportedDepreciationCount} depreciation subledger row(s) or source-journal totals lack exact same-company Assets evidence; unsupported add-backs were not recognised.");
            if (depreciationCharge != 0m)
                operatingAdjustments.Add(new CashFlowLine(
                    ifrs18StartingPoint.IsApplicable && ifrs18StartingPoint.IsComplete
                        ? "Operating-category depreciation (non-cash add-back)"
                        : "Depreciation (non-cash add-back)", depreciationCharge));

            // Only the profit-or-loss impairment component classified as operating is an
            // operating cash-flow add-back under IFRS 18. OCI and investing/financing
            // impairment components are not reintroduced into operating profit.
            var impairmentExpenseLines = pnlLines.Where(line =>
                line.Source == JournalSource.Impairment && line.AccountType == GlAccountType.Expense);
            var impairmentExpenseEffect = ifrs18StartingPoint.IsApplicable && ifrs18StartingPoint.IsComplete
                ? impairmentExpenseLines.Where(line => string.Equals(line.Ifrs18Category,
                    Ifrs18PresentationCategories.Operating, StringComparison.Ordinal))
                    .Sum(line => line.BaseDebit - line.BaseCredit)
                : impairmentExpenseLines.Where(line =>
                    line.CashFlowCategory is not (CashFlowCategory.Investing or CashFlowCategory.Financing))
                    .Sum(line => line.BaseDebit - line.BaseCredit);
            if (impairmentExpenseEffect != 0m)
                operatingAdjustments.Add(new CashFlowLine(
                    ifrs18StartingPoint.IsApplicable && ifrs18StartingPoint.IsComplete
                        ? "Operating-category impairment losses / reversals (non-cash)"
                        : "Impairment losses / reversals (non-cash)", impairmentExpenseEffect));

            // These source journals are already accounted for as non-cash adjustments or
            // separately translated FX/closing movements. Do not mislabel their balance-sheet
            // legs as unexplained cash-flow classifications.
            var knownNonCashJournalIds = depreciationJournalRows
                .Where(j => j.EntryDate >= start && j.EntryDate < endExclusive &&
                    (j.Status == JournalStatus.Posted || j.Status == JournalStatus.Reversed))
                .Select(j => j.Id).ToHashSet();
            var otherNonCashJournalIds = await _db.JournalEntries
                .Where(j => j.CompanyId == companyId &&
                    (j.Status == JournalStatus.Posted || j.Status == JournalStatus.Reversed) &&
                    j.EntryDate >= start && j.EntryDate < endExclusive &&
                    (j.Source == JournalSource.Impairment ||
                     j.Source == JournalSource.FxRevaluation ||
                     j.Source == JournalSource.YearEnd))
                .Select(j => j.Id).ToListAsync(ct);
            knownNonCashJournalIds.UnionWith(otherNonCashJournalIds);

            var unexplainedUnclassifiedAccountIds = await (
                from line in _db.JournalLines
                join account in _db.GlAccounts on line.GlAccountId equals account.Id
                join journal in _db.JournalEntries on line.JournalEntryId equals journal.Id
                where journal.CompanyId == companyId &&
                    (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                    journal.EntryDate >= start && journal.EntryDate < endExclusive &&
                    !knownNonCashJournalIds.Contains(journal.Id) &&
                    !cashAccountIds.Contains(account.Id) &&
                    !taxControlAccountIds.Contains(account.Id) &&
                    !unclassifiedBankAccountIds.Contains(account.Id) &&
                    (account.Type == GlAccountType.Asset || account.Type == GlAccountType.Liability ||
                     account.Type == GlAccountType.Equity) &&
                    account.CashFlowCategory == CashFlowCategory.NotApplicable &&
                    (line.BaseDebit != 0m || line.BaseCredit != 0m)
                select account.Id).Distinct().ToListAsync(ct);
            var unexplainedUnclassifiedAccountSet = unexplainedUnclassifiedAccountIds.ToHashSet();

            // IAS 7 (as amended by IFRS 18) requires adjustments where the P&L category
            // and the associated cash-flow activity differ in either direction.
            var nonOperatingProfitLossAdjustment = 0m;
            var nonCashJournalFilteredPnlLines = pnlLines.Where(line =>
                !knownNonCashJournalIds.Contains(line.JournalEntryId)).ToList();
            if (ifrs18StartingPoint.IsApplicable && ifrs18StartingPoint.IsComplete)
            {
                nonOperatingProfitLossAdjustment = CalculateIfrs18CashFlowPnlAdjustment(
                    nonCashJournalFilteredPnlLines.Select(line =>
                        (line.Ifrs18Category, line.CashFlowCategory, line.BaseDebit, line.BaseCredit)));
            }
            else
            {
                nonOperatingProfitLossAdjustment = -nonCashJournalFilteredPnlLines
                    .Where(line => line.CashFlowCategory is CashFlowCategory.Investing or CashFlowCategory.Financing)
                    .Sum(line => line.BaseCredit - line.BaseDebit);
            }
            if (nonOperatingProfitLossAdjustment != 0m)
                operatingAdjustments.Add(new CashFlowLine(
                    ifrs18StartingPoint.IsApplicable && ifrs18StartingPoint.IsComplete
                        ? "Align IFRS 18 profit-or-loss categories with IAS 7 cash-flow activities"
                        : "Remove investing/financing income and expenses from operating profit",
                    nonOperatingProfitLossAdjustment));

            var operatingMovements = await _db.JournalLines
                .Where(line => line.JournalEntry!.CompanyId == companyId
                    && (line.JournalEntry.Status == JournalStatus.Posted || line.JournalEntry.Status == JournalStatus.Reversed)
                    && !knownNonCashJournalIds.Contains(line.JournalEntryId)
                    && line.JournalEntry.Source != JournalSource.FxRevaluation
                    && line.JournalEntry.Source != JournalSource.YearEnd
                    && line.JournalEntry.EntryDate >= start && line.JournalEntry.EntryDate < endExclusive)
                .GroupBy(line => line.GlAccountId)
                .Select(group => new { AccountId = group.Key, Movement = group.Sum(line => line.BaseDebit - line.BaseCredit) })
                .ToDictionaryAsync(x => x.AccountId, x => x.Movement, ct);

            var fxProfitLossLines = pnlLines.Where(line => line.Source == JournalSource.FxRevaluation);
            var fxProfitLossEffect = ifrs18StartingPoint.IsApplicable && ifrs18StartingPoint.IsComplete
                ? fxProfitLossLines.Where(line => string.Equals(line.Ifrs18Category,
                    Ifrs18PresentationCategories.Operating, StringComparison.Ordinal))
                    .Sum(line => line.BaseCredit - line.BaseDebit)
                : fxProfitLossLines.Sum(line => line.BaseCredit - line.BaseDebit);

            decimal workingCapitalMovement = 0m;
            foreach (var account in accounts.Where(a => (a.Type == GlAccountType.Asset || a.Type == GlAccountType.Liability) &&
                a.CashFlowCategory == CashFlowCategory.Operating && !cashAccountIds.Contains(a.Id) &&
                !taxControlAccountIds.Contains(a.Id)))
            {
                var change = operatingMovements.GetValueOrDefault(account.Id);
                var cashImpact = -change;
                if (cashImpact == 0m) continue;

                var label = account.Type == GlAccountType.Asset
                    ? $"{(cashImpact < 0 ? "Increase" : "Decrease")} in {account.Name}"
                    : $"{(cashImpact > 0 ? "Increase" : "Decrease")} in {account.Name}";
                operatingAdjustments.Add(new CashFlowLine(label, cashImpact));
                workingCapitalMovement += cashImpact;
            }

            var nonCashFxAdjustment = -fxProfitLossEffect;
            if (nonCashFxAdjustment != 0m)
                operatingAdjustments.Add(new CashFlowLine("Remove non-cash foreign exchange gains / add back losses", nonCashFxAdjustment));
            var incomeTaxCashMovement = incomeTaxCashMovements
                .Where(x => x.ActivityCategory == CashFlowCategory.Operating)
                .Sum(x => x.CashMovement);
            if (incomeTaxCashMovement != 0m)
                operatingAdjustments.Add(new CashFlowLine("Income taxes paid/(refunded)", incomeTaxCashMovement));
            var netCashFromOperating = ifrs18StartingPoint.Amount + depreciationCharge + impairmentExpenseEffect +
                nonOperatingProfitLossAdjustment + workingCapitalMovement + nonCashFxAdjustment + incomeTaxCashMovement;

            // ---- Investing and financing activities ----
            // A register event is not proof of cash paid/received. Pair activity-classified
            // counterpart journal lines with the cash/bank lines in the same posted journal.
            var activityLines = await (
                from line in _db.JournalLines
                join account in _db.GlAccounts on line.GlAccountId equals account.Id
                join journal in _db.JournalEntries on line.JournalEntryId equals journal.Id
                where journal.CompanyId == companyId
                    && (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed)
                    && journal.Source != JournalSource.FxRevaluation
                    && journal.Source != JournalSource.YearEnd
                    && journal.EntryDate >= start && journal.EntryDate < endExclusive
                    && !cashAccountIds.Contains(account.Id)
                select new
                {
                    line.Id,
                    line.JournalEntryId,
                    AccountId = account.Id,
                    EntryDate = journal.EntryDate,
                    account.CashFlowCategory,
                    line.BaseDebit,
                    line.BaseCredit,
                    journal.EntryNo,
                    journal.Reference,
                    journal.Description
                }).ToListAsync(ct);
            var classifiedActivityLines = activityLines.Select(line => new
            {
                line.JournalEntryId,
                line.AccountId,
                line.EntryDate,
                CashFlowCategory = incomeTaxCashControlCategories.TryGetValue(line.Id, out var taxActivity)
                    ? taxActivity
                    : ResolveCashFlowCategory(line.AccountId, line.EntryDate, line.CashFlowCategory),
                line.BaseDebit,
                line.BaseCredit,
                line.EntryNo,
                line.Reference,
                line.Description
            }).ToList();

            var cashMovements = await _db.JournalLines
                .Where(line => cashAccountIds.Contains(line.GlAccountId)
                    && line.JournalEntry!.CompanyId == companyId
                    && (line.JournalEntry.Status == JournalStatus.Posted || line.JournalEntry.Status == JournalStatus.Reversed)
                    && line.JournalEntry.Source != JournalSource.FxRevaluation
                    && line.JournalEntry.Source != JournalSource.YearEnd
                    && line.JournalEntry.EntryDate >= start && line.JournalEntry.EntryDate < endExclusive)
                .GroupBy(line => line.JournalEntryId)
                .Select(group => new { JournalEntryId = group.Key, CashMovement = group.Sum(line => line.BaseDebit - line.BaseCredit) })
                .ToDictionaryAsync(x => x.JournalEntryId, x => x.CashMovement, ct);

            var investing = new List<CashFlowLine>();
            var financing = new List<CashFlowLine>();
            var nonCash = new List<CashFlowLine>();
            foreach (var journalGroup in classifiedActivityLines.GroupBy(line => line.JournalEntryId))
            {
                var categories = journalGroup.Select(line => line.CashFlowCategory).Distinct().ToList();
                var journal = journalGroup.First();
                var reference = journal.Reference ?? journal.Description ?? journal.EntryNo;
                var hasCashMovement = cashMovements.TryGetValue(journalGroup.Key, out var cashMovement) &&
                    cashMovement != 0m;

                if (!hasCashMovement)
                {
                    // Non-cash operating journals (for example impairment expense) are handled
                    // by indirect-method adjustments, not by investing/financing disclosure.
                    var nonCashCategories = categories.Where(c =>
                        c is CashFlowCategory.Investing or CashFlowCategory.Financing).Distinct().ToList();
                    if (nonCashCategories.Count == 0) continue;
                    if (categories.Any(c => c is not (CashFlowCategory.Investing or CashFlowCategory.Financing)))
                    {
                        classificationExceptions.Add($"Journal {journal.EntryNo} ({reference}) has ambiguous non-cash investing/financing classifications.");
                        continue;
                    }

                    nonCash.Add(new CashFlowLine($"Non-cash investing/financing transaction — {reference}",
                        Math.Max(journalGroup.Sum(line => line.BaseDebit), journalGroup.Sum(line => line.BaseCredit))));
                    continue;
                }

                var allocation = CashFlowActivityAllocationService.Resolve(
                    journalGroup.Select(line =>
                        ((CashFlowCategory?)line.CashFlowCategory, line.BaseDebit, line.BaseCredit)),
                    cashMovement);
                if (!allocation.IsValid)
                {
                    classificationExceptions.Add($"Journal {journal.EntryNo} ({reference}) cannot be allocated: {allocation.Exception}");
                    continue;
                }

                // Operating cash flows are already reconstructed by the indirect method.
                // Investing and financing components are presented from the exact journal legs.
                foreach (var activity in allocation.Amounts)
                {
                    if (activity.Key == CashFlowCategory.Investing && activity.Value != 0m)
                        investing.Add(new CashFlowLine(reference, activity.Value));
                    else if (activity.Key == CashFlowCategory.Financing && activity.Value != 0m)
                        financing.Add(new CashFlowLine(reference, activity.Value));
                }
            }

            // A non-zero cash movement without an activity-classified counterpart cannot be
            // silently omitted from the statement.
            var classifiedJournalIds = classifiedActivityLines.Select(x => x.JournalEntryId).ToHashSet();
            var unclassifiedCash = cashMovements
                .Where(x => x.Value != 0m && !classifiedJournalIds.Contains(x.Key))
                .Select(x => x.Key)
                .ToList();
            if (unclassifiedCash.Count > 0)
                classificationExceptions.Add($"{unclassifiedCash.Count} posted journal(s) contain cash movements without an operating, investing or financing classification.");

            // Balance-sheet movements that changed but have no cash-flow classification also
            // require review; otherwise the indirect-method reconciliation can be misleading.
            foreach (var account in accounts.Where(a => unexplainedUnclassifiedAccountSet.Contains(a.Id)))
                classificationExceptions.Add($"Account {account.Code} — {account.Name} has posted balance-sheet journal movements without a cash-flow classification or an identified non-cash source.");

            var fxEffectOnCash = await _db.JournalLines
                .Where(line => cashAccountIds.Contains(line.GlAccountId)
                    && line.JournalEntry!.CompanyId == companyId
                    && line.JournalEntry.Source == JournalSource.FxRevaluation
                    && (line.JournalEntry.Status == JournalStatus.Posted || line.JournalEntry.Status == JournalStatus.Reversed)
                    && line.JournalEntry.EntryDate >= start && line.JournalEntry.EntryDate < endExclusive)
                .SumAsync(line => line.BaseDebit - line.BaseCredit, ct);

            var netCashFromInvesting = investing.Sum(x => x.Amount);
            var netCashFromFinancing = financing.Sum(x => x.Amount);
            var netIncrease = netCashFromOperating + netCashFromInvesting + netCashFromFinancing + fxEffectOnCash;

            var cashAtStart = cashAccounts.Sum(a => openingTb.GetValueOrDefault(a.Code));
            var cashAtEnd = cashAccounts.Sum(a => closingTb.GetValueOrDefault(a.Code));
            var reconciliationDifference = Math.Round((cashAtStart + netIncrease) - cashAtEnd, 2);

            return new CashFlowStatementResult(periodStart.Date, periodEnd.Date, netProfit, operatingAdjustments, netCashFromOperating,
                investing, netCashFromInvesting, financing, netCashFromFinancing, netIncrease, cashAtStart, cashAtEnd, reconciliationDifference)
            {
                NonCashInvestingAndFinancing = nonCash,
                ClassificationExceptions = classificationExceptions.Distinct(StringComparer.Ordinal).ToList(),
                FxEffectOnCash = fxEffectOnCash,
                OperatingProfitStartingPoint = ifrs18StartingPoint.Amount,
                OperatingProfitStartingPointLabel = ifrs18StartingPoint.IsApplicable
                    ? ifrs18StartingPoint.IsComplete
                        ? "Operating profit or loss (IFRS 18 / IAS 7)"
                        : "IFRS 18 operating profit or loss (required; mapping incomplete)"
                    : string.Equals(reportingFrameworkCode, "US_GAAP", StringComparison.OrdinalIgnoreCase)
                        ? "Net income"
                        : string.Equals(reportingFrameworkCode, "IPSAS_ACCRUAL", StringComparison.OrdinalIgnoreCase)
                            ? "Surplus or deficit"
                            : "Profit or loss",
                IncomeTaxCashMovement = incomeTaxCashMovements.Sum(x => x.CashMovement),
                IncomeTaxCashFlowEvidenceComplete = incomeTaxEvidenceComplete,
                IncomeTaxCashMovementEvidenceCount = incomeTaxCashMovements.Count
            };
        }
    }

    internal sealed record CashFlowCategoryResolution(
        IReadOnlyDictionary<Guid, CashFlowCategory> Categories,
        IReadOnlyList<string> Exceptions);

    /// <summary>
    /// Resolves special interest/dividend cash-flow natures. Before IFRS 18, an independently
    /// approved, effective-dated IAS 7 policy is mandatory. Under IFRS 18, approved
    /// main-business-activity profiles drive the related P&amp;L category; a policy choice is
    /// required when related items span categories.
    /// </summary>
    internal static class Ias7CashFlowCategoryResolver
    {
        /// <summary>
        /// A bank-register flag identifies an operational account, not IAS 7 cash-equivalent eligibility.
        /// Financial statements use only asset accounts explicitly classified as cash and cash equivalents.
        /// </summary>
        public static bool IsCashAndCashEquivalentAccount(GlAccount account) =>
            account.Type == GlAccountType.Asset &&
            account.CashFlowCategory == CashFlowCategory.CashAndCashEquivalents;

        /// <summary>
        /// Identifies both operational bank accounts and ledger accounts labelled as cash equivalents
        /// that fail the IAS 7 asset/classification gate. This same predicate is used by entity and
        /// group reporting so invalid balances are never silently omitted from one level only.
        /// </summary>
        public static bool IsInvalidCashAndCashEquivalentAccount(GlAccount account) =>
            (account.IsBankAccount || account.CashFlowCategory == CashFlowCategory.CashAndCashEquivalents) &&
            !IsCashAndCashEquivalentAccount(account);

        public static CashFlowCategoryResolution Resolve(
            IReadOnlyCollection<GlAccount> accounts,
            DateTime asOfDate,
            Ifrs18ProfitOrLossPresentation? presentation,
            bool requireIfrs18Profile = false,
            IReadOnlyList<Ias7CashFlowPolicyRecord>? ias7Policies = null,
            string? reportingFrameworkCode = "IFRS")
        {
            var categories = accounts.ToDictionary(account => account.Id, account => account.CashFlowCategory);
            var exceptions = new List<string>();
            var specialGroups = accounts.Where(account => IsSpecialNature(account.CashFlowCategory))
                .GroupBy(account => account.CashFlowCategory);

            var applicableSegments = presentation == null
                ? Array.Empty<Ifrs18ProfitOrLossPresentation>()
                : presentation.Segments.Count == 0
                    ? (asOfDate.Date >= presentation.PeriodStart.Date &&
                       asOfDate.Date <= presentation.PeriodEnd.Date
                        ? new[] { presentation }
                        : Array.Empty<Ifrs18ProfitOrLossPresentation>())
                    : presentation.Segments.Where(item =>
                        asOfDate.Date >= item.PeriodStart.Date &&
                        asOfDate.Date <= item.PeriodEnd.Date).ToArray();
            // An uncovered or overlapping profile period is an accounting exception, not
            // an invitation to throw from SingleOrDefault or silently use an unrelated profile.
            var segment = applicableSegments.Length == 1 ? applicableSegments[0] : null;
            var normalizedFrameworkCode = reportingFrameworkCode?.Trim().ToUpperInvariant();

            foreach (var group in specialGroups)
            {
                var nature = group.Key;
                var groupAccounts = group.ToList();
                var isCapitalisedInterestPaid = nature == CashFlowCategory.CapitalisedInterestPaid;
                var expectedTypeValid = groupAccounts.All(account => nature switch
                {
                    CashFlowCategory.InterestPaid => account.Type == GlAccountType.Expense,
                    CashFlowCategory.InterestReceived => account.Type == GlAccountType.Income,
                    CashFlowCategory.DividendsReceived => account.Type == GlAccountType.Income,
                    CashFlowCategory.DividendsPaid => account.Type is GlAccountType.Equity or GlAccountType.Expense,
                    CashFlowCategory.CapitalisedInterestPaid => account.Type == GlAccountType.Liability,
                    _ => false
                });
                if (!expectedTypeValid)
                {
                    AddException(groupAccounts, "has an account type inconsistent with its interest/dividend cash-flow nature");
                    continue;
                }

                if (normalizedFrameworkCode == "US_GAAP")
                {
                    // ASC 230 fixes the classification; IAS 7 policy elections and IFRS 18
                    // main-business-activity profiles must never override US GAAP.
                    var usGaapCategory = nature switch
                    {
                        CashFlowCategory.InterestPaid => CashFlowCategory.Operating,
                        CashFlowCategory.InterestReceived => CashFlowCategory.Operating,
                        CashFlowCategory.DividendsReceived => CashFlowCategory.Operating,
                        CashFlowCategory.DividendsPaid => CashFlowCategory.Financing,
                        // ASC 230-10-45-13(c): paid capitalised interest is an investing outflow.
                        CashFlowCategory.CapitalisedInterestPaid => CashFlowCategory.Investing,
                        _ => CashFlowCategory.NotApplicable
                    };
                    SetGroupCategory(groupAccounts, usGaapCategory);
                    continue;
                }

                if (normalizedFrameworkCode == null)
                {
                    AddException(groupAccounts, "requires an explicitly selected reporting framework before special interest/dividend cash-flow classification");
                    continue;
                }

                if (normalizedFrameworkCode is not ("IFRS" or "IFRS_FOR_SME" or "IPSAS_ACCRUAL" or "IPSAS_CASH"))
                {
                    AddException(groupAccounts, $"is not supported by the cash-flow classification engine for framework {normalizedFrameworkCode}");
                    continue;
                }

                if (isCapitalisedInterestPaid)
                {
                    // IAS 7.32 includes interest paid whether expensed or capitalised.
                    // Under IAS 7.34A–34D, the total is classified with interest paid;
                    // the separate US GAAP investing treatment was resolved above.
                    if (normalizedFrameworkCode is not ("IFRS" or "IFRS_FOR_SME"))
                    {
                        AddException(groupAccounts,
                            "requires a framework-specific capitalised-interest cash-flow rule that is not yet executable");
                        continue;
                    }
                    nature = CashFlowCategory.InterestPaid;
                }

                if (nature == CashFlowCategory.DividendsPaid && (presentation != null || requireIfrs18Profile))
                {
                    SetGroupCategory(groupAccounts, CashFlowCategory.Financing);
                    continue;
                }

                if (presentation == null)
                {
                    if (requireIfrs18Profile)
                    {
                        AddException(groupAccounts,
                            "requires an IFRS 18 profit-or-loss presentation and approved main-business-activity profile");
                        continue;
                    }
                    var applicablePolicies = (ias7Policies ?? Array.Empty<Ias7CashFlowPolicyRecord>())
                        .Where(policy => policy.Status == "Approved" && policy.ApprovedBy.HasValue && policy.ApprovedAt.HasValue &&
                            asOfDate.Date >= policy.EffectiveFrom.Date &&
                            (!policy.EffectiveTo.HasValue || asOfDate.Date <= policy.EffectiveTo.Value.Date))
                        .ToArray();
                    if (applicablePolicies.Length != 1)
                    {
                        AddException(groupAccounts, applicablePolicies.Length == 0
                            ? "requires an independently approved, effective-dated IAS 7 cash-flow policy"
                            : "has overlapping approved IAS 7 cash-flow policies for the reporting date");
                        continue;
                    }
                    var resolvedPolicyCategory = MapPresentationCategory(PolicyChoice(applicablePolicies[0], nature));
                    if (!resolvedPolicyCategory.HasValue || !IsAllowedPreIfrs18PolicyChoice(nature, resolvedPolicyCategory.Value))
                    {
                        AddException(groupAccounts, "has an invalid IAS 7 policy category for its interest/dividend nature");
                        continue;
                    }
                    SetGroupCategory(groupAccounts, resolvedPolicyCategory.Value);
                    continue;
                }

                var profile = segment?.BusinessActivityProfile;
                if (segment == null || profile == null ||
                    !string.Equals(profile.Status, "Approved", StringComparison.OrdinalIgnoreCase) ||
                    !profile.ApprovedBy.HasValue || !profile.ApprovedAt.HasValue ||
                    asOfDate.Date < profile.EffectiveFrom.Date ||
                    (profile.EffectiveTo.HasValue && asOfDate.Date > profile.EffectiveTo.Value.Date))
                {
                    var approvedProfileOutsideEffectiveDates = profile != null &&
                        string.Equals(profile.Status, "Approved", StringComparison.OrdinalIgnoreCase) &&
                        profile.ApprovedBy.HasValue && profile.ApprovedAt.HasValue &&
                        (asOfDate.Date < profile.EffectiveFrom.Date ||
                         (profile.EffectiveTo.HasValue && asOfDate.Date > profile.EffectiveTo.Value.Date));
                    AddException(groupAccounts, approvedProfileOutsideEffectiveDates
                        ? "has an approved IFRS 18 main-business-activity profile whose effective dates do not cover the cash-flow date"
                        : "requires an approved IFRS 18 main-business-activity profile covering the cash-flow date");
                    continue;
                }

                var profileEvidenceComplete =
                    (!profile.InvestsInAssetsAsMainBusinessActivity ||
                        (!string.IsNullOrWhiteSpace(profile.InvestmentActivityRationale) &&
                         profile.InvestmentActivityEvidenceReferences.Any(x => !string.IsNullOrWhiteSpace(x)))) &&
                    (!profile.ProvidesFinancingToCustomersAsMainBusinessActivity ||
                        (!string.IsNullOrWhiteSpace(profile.FinancingActivityRationale) &&
                         profile.FinancingActivityEvidenceReferences.Any(x => !string.IsNullOrWhiteSpace(x))));
                if (!profileEvidenceComplete)
                {
                    AddException(groupAccounts,
                        "has an approved IFRS 18 main-business-activity profile without the rationale and evidence references required for its asserted activities");
                    continue;
                }

                var hasSpecifiedMainActivity = profile.InvestsInAssetsAsMainBusinessActivity ||
                    profile.ProvidesFinancingToCustomersAsMainBusinessActivity;
                if (!hasSpecifiedMainActivity)
                {
                    SetGroupCategory(groupAccounts, DefaultCategory(nature));
                    continue;
                }

                var categorySourceAccounts = isCapitalisedInterestPaid
                    ? accounts.Where(account => account.CashFlowCategory == CashFlowCategory.InterestPaid &&
                        account.Type == GlAccountType.Expense).ToList()
                    : groupAccounts;
                if (categorySourceAccounts.Count == 0)
                {
                    AddException(groupAccounts,
                        "has no mapped interest-expense accounts from which to determine the IFRS 18 category for capitalised interest paid");
                    continue;
                }
                var accountLineGroups = segment.AccountLines
                    .Where(line => categorySourceAccounts.Any(account => account.Id == line.AccountId))
                    .GroupBy(line => line.AccountId)
                    .ToDictionary(group => group.Key, group => group.ToList());
                var missingAccounts = categorySourceAccounts.Where(account =>
                    !accountLineGroups.TryGetValue(account.Id, out var mappings) || mappings.Count != 1).ToList();
                if (missingAccounts.Count > 0)
                {
                    AddException(missingAccounts,
                        "has missing or ambiguous approved IFRS 18 profit-or-loss categories for the related interest/dividend income or expense");
                    continue;
                }

                var accountLines = categorySourceAccounts.ToDictionary(account => account.Id,
                    account => accountLineGroups[account.Id][0].Category);
                var relatedCategories = categorySourceAccounts.Select(account => accountLines[account.Id])
                    .Distinct(StringComparer.Ordinal).ToArray();
                var policyChoice = PolicyChoice(profile, nature);
                string? resolvedCategory;
                if (relatedCategories.Length == 1)
                {
                    resolvedCategory = relatedCategories[0];
                    if (policyChoice != null && !string.Equals(policyChoice, resolvedCategory, StringComparison.Ordinal))
                    {
                        AddException(groupAccounts,
                            $"has one related IFRS 18 P&L category ({resolvedCategory}) that conflicts with its IAS 7 policy choice ({policyChoice})");
                        continue;
                    }
                }
                else
                {
                    resolvedCategory = policyChoice;
                    if (resolvedCategory == null || !relatedCategories.Contains(resolvedCategory, StringComparer.Ordinal))
                    {
                        AddException(groupAccounts,
                            "has related IFRS 18 P&L items in multiple categories and requires an approved IAS 7 cash-flow policy choice within those associated categories");
                        continue;
                    }
                }

                var cashFlowCategory = MapPresentationCategory(resolvedCategory);
                if (!cashFlowCategory.HasValue)
                {
                    AddException(groupAccounts,
                        $"has related IFRS 18 P&L category '{resolvedCategory}' that cannot be mapped to an IAS 7 cash-flow activity");
                    continue;
                }
                SetGroupCategory(groupAccounts, cashFlowCategory.Value);
            }

            return new CashFlowCategoryResolution(categories, exceptions.Distinct(StringComparer.Ordinal).ToList());

            void SetGroupCategory(IEnumerable<GlAccount> groupAccounts, CashFlowCategory category)
            {
                foreach (var account in groupAccounts) categories[account.Id] = category;
            }

            void AddException(IEnumerable<GlAccount> groupAccounts, string reason)
            {
                var codes = string.Join(", ", groupAccounts.Select(account => account.Code).OrderBy(code => code, StringComparer.Ordinal));
                foreach (var account in groupAccounts) categories[account.Id] = CashFlowCategory.NotApplicable;
                exceptions.Add($"IAS 7 cash-flow classification for {natureLabel(groupAccounts)} GL account(s) {codes} {reason}.");
            }
        }

        private static bool IsSpecialNature(CashFlowCategory category) =>
            category is CashFlowCategory.InterestPaid or CashFlowCategory.InterestReceived or
                CashFlowCategory.DividendsPaid or CashFlowCategory.DividendsReceived or
                CashFlowCategory.CapitalisedInterestPaid;

        // IFRS 18 default classification for entities without a specified main business activity.
        private static CashFlowCategory DefaultCategory(CashFlowCategory nature) => nature switch
        {
            CashFlowCategory.InterestPaid => CashFlowCategory.Financing,
            CashFlowCategory.InterestReceived => CashFlowCategory.Investing,
            CashFlowCategory.DividendsReceived => CashFlowCategory.Investing,
            CashFlowCategory.DividendsPaid => CashFlowCategory.Financing,
            _ => CashFlowCategory.NotApplicable
        };

        private static string? PolicyChoice(Ias7CashFlowPolicyRecord policy, CashFlowCategory nature) => nature switch
        {
            CashFlowCategory.InterestPaid => policy.InterestPaidCategory,
            CashFlowCategory.InterestReceived => policy.InterestReceivedCategory,
            CashFlowCategory.DividendsReceived => policy.DividendsReceivedCategory,
            CashFlowCategory.DividendsPaid => policy.DividendsPaidCategory,
            _ => null
        };

        private static bool IsAllowedPreIfrs18PolicyChoice(CashFlowCategory nature, CashFlowCategory category) => nature switch
        {
            CashFlowCategory.InterestPaid or CashFlowCategory.DividendsPaid => category is CashFlowCategory.Operating or CashFlowCategory.Financing,
            CashFlowCategory.InterestReceived or CashFlowCategory.DividendsReceived => category is CashFlowCategory.Operating or CashFlowCategory.Investing,
            _ => false
        };

        private static string? PolicyChoice(Ifrs18BusinessActivityProfileRecord profile, CashFlowCategory nature) => nature switch
        {
            CashFlowCategory.InterestPaid => profile.InterestPaidCashFlowCategory,
            CashFlowCategory.InterestReceived => profile.InterestReceivedCashFlowCategory,
            CashFlowCategory.DividendsReceived => profile.DividendsReceivedCashFlowCategory,
            _ => null
        };

        private static CashFlowCategory? MapPresentationCategory(string? category) => category switch
        {
            Ifrs18PresentationCategories.Operating => CashFlowCategory.Operating,
            Ifrs18PresentationCategories.Investing => CashFlowCategory.Investing,
            Ifrs18PresentationCategories.Financing => CashFlowCategory.Financing,
            _ => null
        };

        private static string natureLabel(IEnumerable<GlAccount> accounts)
        {
            var first = accounts.FirstOrDefault();
            return first?.CashFlowCategory.ToString() ?? "Special";
        }
    }
}
