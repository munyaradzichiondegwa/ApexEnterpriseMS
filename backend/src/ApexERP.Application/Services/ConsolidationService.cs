using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services
{
    public record ConsolidatedAccountLine(string Code, string Name, GlAccountType Type, decimal GroupAmount, decimal EliminatedAmount, decimal ConsolidatedAmount);
    public record IntercompanyEliminationException(Guid CompanyAId, Guid CompanyBId, string AccountCode,
        decimal CompanyABalance, decimal CompanyBBalance, decimal Difference, string Reason);
    public record ConsolidationRateEvidence(
        Guid CompanyId, string CompanyName, string FromCurrency, string ToCurrency,
        DateTime EffectiveDate, DateTime RateDate, decimal QuotedRate, decimal AppliedRate,
        bool IsInverse, bool IsManualOverride, string RateSource, string? SourceReference);

    public record ConsolidationPeriodEvidence(
        Guid CompanyId, string CompanyName, int? Year, int? PeriodNo,
        DateTime? PeriodStart, DateTime? PeriodEnd, string Status,
        bool IsPeriodEndAligned, bool HasOverlappingPeriods, bool IsGroupPeriodAligned);

    public sealed record ConsolidatedProfitLossLine(
        string Code, string Name, GlAccountType Type,
        decimal GroupAmount, decimal EliminatedAmount, decimal ConsolidatedAmount);
    public sealed record ConsolidatedProfitLossException(
        Guid FromCompanyId, Guid ToCompanyId, Guid TransactionId, decimal SourceAmount,
        decimal MirrorAmount, decimal Difference, string Reason);
    public sealed record ConsolidatedIncomeStatementResult(
        Guid ParentCompanyId, DateTime PeriodStart, DateTime PeriodEnd, string PresentationCurrency,
        IReadOnlyList<ConsolidatedProfitLossLine> RevenueLines,
        IReadOnlyList<ConsolidatedProfitLossLine> ExpenseLines,
        decimal TotalRevenue, decimal TotalExpenses, decimal NetProfit,
        decimal NonControllingInterestShare, decimal ProfitAttributableToOwners,
        IReadOnlyList<ConsolidatedProfitLossException> Exceptions,
        IReadOnlyList<ConsolidationRateEvidence> RateEvidence);
    public sealed record ConsolidatedStatementLine(string Code, string Name, decimal Amount);
    public sealed record ConsolidatedStatementOfFinancialPosition(
        IReadOnlyList<ConsolidatedStatementLine> Assets,
        IReadOnlyList<ConsolidatedStatementLine> Liabilities,
        IReadOnlyList<ConsolidatedStatementLine> Equity,
        decimal TotalAssets, decimal TotalLiabilities, decimal TotalGroupEquity,
        decimal TotalNonControllingInterest, decimal TotalEquityAndNci,
        decimal ReconciliationDifference, bool IsBalanced);

    public record ConsolidationResult(
        Guid ParentCompanyId, List<Guid> SubsidiaryCompanyIds, DateTime AsOfDate,
        List<ConsolidatedAccountLine> Lines,
        decimal TotalAssets, decimal TotalLiabilities, decimal TotalGroupEquity, decimal TotalNonControllingInterest,
        decimal TotalEliminations, IReadOnlyList<IntercompanyEliminationException> IntercompanyExceptions,
        IReadOnlyList<ConsolidationRateEvidence> RateEvidence,
        IReadOnlyList<ConsolidationPeriodEvidence> PeriodEvidence)
    {
        public string GroupPresentationCurrency { get; init; } = "USD";

        /// <summary>
        /// Translation-reserve contribution by legal entity, calculated from each entity's
        /// translated trial balance before group aggregation. This permits ownership/NCI
        /// attribution without allocating one aggregate CTA using an arbitrary group percentage.
        /// </summary>
        public IReadOnlyDictionary<Guid, decimal> ForeignCurrencyTranslationReserveByCompany { get; init; }
            = new Dictionary<Guid, decimal>();

        /// <summary>
        /// Consolidated closing cash and cash equivalents, translated using each entity's
        /// closing-date rate and retained by account identity before chart-code aggregation.
        /// </summary>
        public decimal ConsolidatedCashAndCashEquivalents { get; init; }

        /// <summary>
        /// The statement presentation is derived from the translated and eliminated consolidated
        /// trial balance. Credit-normal GL balances are presented as positive liabilities/equity.
        /// The balancing earnings/equity movement includes current-period results and NCI attribution.
        /// </summary>
        public ConsolidatedStatementOfFinancialPosition StatementOfFinancialPosition
        {
            get
            {
                var assets = Lines.Where(x => x.Type == GlAccountType.Asset)
                    .Select(x => new ConsolidatedStatementLine(x.Code, x.Name, x.ConsolidatedAmount))
                    .ToArray();
                var liabilities = Lines.Where(x => x.Type == GlAccountType.Liability)
                    .Select(x => new ConsolidatedStatementLine(x.Code, x.Name, -x.ConsolidatedAmount))
                    .ToArray();
                var equityAccounts = Lines.Where(x => x.Type == GlAccountType.Equity)
                    .Select(x => new ConsolidatedStatementLine(x.Code, x.Name, -x.ConsolidatedAmount)).ToList();
                var reportedEquityAccounts = equityAccounts.Sum(x => x.Amount);
                var retainedAndAttributionMovement = TotalGroupEquity - reportedEquityAccounts;
                if (retainedAndAttributionMovement != 0m)
                    equityAccounts.Add(new ConsolidatedStatementLine("GROUP-RESULT",
                        "Current-period results and group equity attribution", retainedAndAttributionMovement));
                var totalEquityAndNci = TotalGroupEquity + TotalNonControllingInterest;
                var difference = Math.Round(TotalAssets - TotalLiabilities - totalEquityAndNci, 6);
                return new ConsolidatedStatementOfFinancialPosition(assets, liabilities, equityAccounts,
                    TotalAssets, TotalLiabilities, TotalGroupEquity, TotalNonControllingInterest,
                    totalEquityAndNci, difference, difference == 0m);
            }
        }
    }

    /// <summary>
    /// PRD Module 2 ("As a Group Accountant, I want to consolidate the GL of multiple companies
    /// with automatic elimination entries... and calculate minority interest"). Consolidation is
    /// computed as a presentation-layer worksheet -- it does not post anything into any single
    /// legal entity's own GL, which is the correct accounting treatment: consolidated financial
    /// statements are prepared FOR the group, not posted INTO any one entity's books.
    /// </summary>
    public class ConsolidationService
    {
        private readonly ApexErpDbContext _db;
        private readonly ReportingService _reporting;
        private readonly GroupScopeService _scope;

        public ConsolidationService(ApexErpDbContext db, ReportingService reporting, GroupScopeService scope)
        {
            _db = db;
            _reporting = reporting;
            _scope = scope;
        }

        /// <summary>Returns every company in the group rooted at parentCompanyId (parent + all
        /// direct and indirect subsidiaries), each with its ownership percentage from its immediate parent.</summary>
        public async Task<List<Company>> GetGroupStructureAsync(Guid parentCompanyId, CancellationToken ct = default)
        {
            var callerCompanyId = _db.CurrentCompanyId
                ?? throw new InvalidOperationException("A company context is required for group consolidation.");
            var visibleCompanyIds = await _scope.GetVisibleCompanyIdsAsync(callerCompanyId, ct);
            if (!visibleCompanyIds.Contains(parentCompanyId))
                throw new InvalidOperationException("Parent company is outside the caller's tenant-scoped group.");

            // Keep the group graph tenant-scoped. Cross-company financial reads are opened only
            // after this allow-list has been established in ConsolidateAsync.
            var all = await _db.Companies
                .Where(c => visibleCompanyIds.Contains(c.Id))
                .ToListAsync(ct);
            var group = new List<Company>();
            void AddChildren(Guid id)
            {
                var children = all.Where(c => c.ParentCompanyId == id).ToList();
                foreach (var child in children)
                {
                    group.Add(child);
                    AddChildren(child.Id);
                }
            }
            var parent = all.FirstOrDefault(c => c.Id == parentCompanyId)
                ?? throw new InvalidOperationException("Parent company not found.");
            group.Add(parent);
            AddChildren(parentCompanyId);
            return group;
        }

        public Task<ConsolidationResult> ConsolidateAsync(Guid parentCompanyId, DateTime asOfDate, CancellationToken ct = default) =>
            ConsolidateCoreAsync(parentCompanyId, asOfDate, requireAlignedPeriodEnd: true, ct);

        /// <summary>
        /// Builds a translated group position at an opening-balance date without requiring that
        /// date to be a period end. Used only to establish the opening column of a movement
        /// statement; normal closing statements continue to require aligned group period ends.
        /// </summary>
        public Task<ConsolidationResult> ConsolidateAtDateAsync(Guid parentCompanyId, DateTime asOfDate, CancellationToken ct = default) =>
            ConsolidateCoreAsync(parentCompanyId, asOfDate, requireAlignedPeriodEnd: false, ct);

        private async Task<ConsolidationResult> ConsolidateCoreAsync(
            Guid parentCompanyId, DateTime asOfDate, bool requireAlignedPeriodEnd, CancellationToken ct)
        {
            if (parentCompanyId == Guid.Empty || asOfDate == default)
                throw new ArgumentException("A valid group parent and reporting date are required.");
            var group = await GetGroupStructureAsync(parentCompanyId, ct);
            if (group.Count == 0)
                throw new InvalidOperationException("The requested group is empty.");

            // The group allow-list is established before opening cross-company reads. Keep every
            // subsequent query constrained to these verified legal entities.
            using var crossTenant = _db.CrossTenantScope();
            var subsidiaries = group.Where(c => c.Id != parentCompanyId).ToList();
            var groupCompanyIds = group.Select(c => c.Id).ToList();

            // Consolidated balances include both original reversed journals and their compensating
            // entries. Do not translate or eliminate either side until every reversal in the group
            // has a unique, exact, same-company posted source/reversal pair.
            var reversedGroupJournals = await _db.JournalEntries.IgnoreQueryFilters().AsNoTracking()
                .Include(j => j.Lines)
                .Where(j => groupCompanyIds.Contains(j.CompanyId) && j.Status == JournalStatus.Reversed)
                .ToListAsync(ct);
            var groupReversalJournals = await _db.JournalEntries.IgnoreQueryFilters().AsNoTracking()
                .Include(j => j.Lines)
                .Where(j => groupCompanyIds.Contains(j.CompanyId) && j.ReversalOfId.HasValue)
                .ToListAsync(ct);
            var reversedGroupById = reversedGroupJournals.ToDictionary(j => j.Id);
            var reversalsByGroupOriginal = groupReversalJournals
                .GroupBy(j => j.ReversalOfId!.Value)
                .ToDictionary(g => g.Key, g => g.ToList());
            var invalidGroupOriginal = reversedGroupJournals.Any(original =>
                !reversalsByGroupOriginal.TryGetValue(original.Id, out var matches) ||
                matches.Count != 1 ||
                !ReconciliationService.JournalReversesExactly(original, matches[0]));
            var invalidGroupReversal = groupReversalJournals.Any(reversal =>
                !reversal.ReversalOfId.HasValue ||
                !reversedGroupById.TryGetValue(reversal.ReversalOfId.Value, out var original) ||
                !ReconciliationService.JournalReversesExactly(original, reversal));
            if (invalidGroupOriginal || invalidGroupReversal)
                throw new InvalidOperationException(
                    "Group consolidation is blocked by a missing, duplicate, cross-company or non-exact journal reversal.");

            var periodsCoveringReportDate = await _db.AccountingPeriods.IgnoreQueryFilters()
                .Where(p => groupCompanyIds.Contains(p.CompanyId) &&
                    p.StartDate <= asOfDate.Date && p.EndDate >= asOfDate.Date)
                .ToListAsync(ct);
            var periodEvidence = group.Select(company =>
            {
                var matches = periodsCoveringReportDate.Where(p => p.CompanyId == company.Id)
                    .OrderBy(p => p.Year).ThenBy(p => p.PeriodNo).ToList();
                if (matches.Count == 0)
                    return new ConsolidationPeriodEvidence(company.Id, company.Name, null, null,
                        null, null, "No accounting period covers the reporting date", false, false, false);
                if (matches.Count > 1)
                    return new ConsolidationPeriodEvidence(company.Id, company.Name, null, null,
                        null, null, "Multiple accounting periods overlap the reporting date", false, true, false);

                var period = matches[0];
                var aligned = period.EndDate.Date == asOfDate.Date;
                return new ConsolidationPeriodEvidence(company.Id, company.Name, period.Year, period.PeriodNo,
                    period.StartDate.Date, period.EndDate.Date,
                    aligned ? "Period end aligned" : "Reporting date falls before the period end",
                    aligned, false, false);
            }).OrderBy(x => x.CompanyName).ToList();

            // A company can individually cover the report date while still using a different
            // reporting window from the parent. Surface both period-end and group-window alignment.
            var parentPeriod = periodEvidence.FirstOrDefault(x => x.CompanyId == parentCompanyId);
            periodEvidence = periodEvidence.Select(evidence =>
            {
                var alignedToParent = parentPeriod?.PeriodStart != null && parentPeriod.PeriodEnd != null &&
                    parentPeriod.IsPeriodEndAligned && !parentPeriod.HasOverlappingPeriods &&
                    evidence.PeriodStart == parentPeriod.PeriodStart &&
                    evidence.PeriodEnd == parentPeriod.PeriodEnd &&
                    evidence.IsPeriodEndAligned && !evidence.HasOverlappingPeriods;
                var status = evidence.Status;
                if (evidence.IsPeriodEndAligned && !alignedToParent)
                    status = parentPeriod?.PeriodStart == null
                        ? "Period end aligned; parent period unavailable"
                        : "Period end aligned; reporting window differs from parent";
                return evidence with { Status = status, IsGroupPeriodAligned = alignedToParent };
            }).ToList();

            // Group reporting policy is strict period alignment: every entity must have exactly
            // one accounting period covering the report date, and its start/end dates must match
            // the parent's period with the report date at period end. Consolidation never silently
            // shifts dates or manufactures adjusting entries; entity adjustments must be posted
            // and approved in the relevant ledgers before the group worksheet is produced.
            var misalignedPeriods = periodEvidence.Where(x => !x.IsGroupPeriodAligned).ToList();
            if (requireAlignedPeriodEnd && misalignedPeriods.Count > 0)
            {
                var details = string.Join("; ", misalignedPeriods.Select(x =>
                    $"{x.CompanyName}: {x.Status}"));
                throw new InvalidOperationException(
                    $"Consolidation is blocked by the group reporting-period policy. " +
                    $"All entities must have one matching period ending on {asOfDate:yyyy-MM-dd}. {details}");
            }

            // Financial rows are read across legal companies only after the tenant-scoped group
            // allow-list has been established. Every query below retains an explicit CompanyId predicate.

            // Aggregate each entity's trial balance line-by-line (by account code, since a well-run
            // group typically shares a common CoA structure across entities; accounts unique to one
            // entity simply appear with that entity's amount only).
            var aggregated = new Dictionary<string, ConsolidatedAccountLine>();
            var accountsById = new Dictionary<Guid, GlAccount>();
            var translatedBalancesByAccount = new Dictionary<Guid, decimal>();
            var translatedTrialBalancesByCompany = new Dictionary<Guid, List<TrialBalanceLine>>();
            var rateEvidence = new List<ConsolidationRateEvidence>();
            var parentCurrency = group.First(c => c.Id == parentCompanyId).FunctionalCurrency;

            foreach (var company in group)
            {
                var companyAccounts = await _db.GlAccounts.IgnoreQueryFilters()
                    .Where(a => a.CompanyId == company.Id).ToListAsync(ct);
                foreach (var account in companyAccounts) accountsById[account.Id] = account;

                // IAS 21 foreign-operation translation: assets/liabilities use the closing rate;
                // equity and income/expense movements use the rate effective on each posting date.
                // The latter is more precise than an average-rate approximation when daily rates exist.
                var translated = await TranslateTrialBalanceAsync(company, parentCurrency, asOfDate, companyAccounts, ct);
                translatedTrialBalancesByCompany[company.Id] = translated.Lines;
                rateEvidence.AddRange(translated.RateEvidence);
                foreach (var balance in translated.AccountBalances)
                    translatedBalancesByAccount[balance.Key] = balance.Value;

                foreach (var line in translated.Lines)
                {
                    var net = line.Debit - line.Credit;
                    if (!aggregated.TryGetValue(line.Code, out var existing))
                    {
                        aggregated[line.Code] = new ConsolidatedAccountLine(line.Code, line.Name, line.Type, net, 0, net);
                    }
                    else
                    {
                        // Reciprocal intercompany receivables/payables may share a code while
                        // having opposite balance-sheet classifications. They are matched and
                        // eliminated by account identity below, not by the shared code.
                        var reciprocalBalanceCode = (existing.Type == GlAccountType.Asset && line.Type == GlAccountType.Liability ||
                            existing.Type == GlAccountType.Liability && line.Type == GlAccountType.Asset) &&
                            companyAccounts.Where(a => a.Code == line.Code).All(a => a.IsIntercompanyAccount &&
                                a.IntercompanyCounterpartyCompanyId.HasValue) &&
                            accountsById.Values.Where(a => a.Code == line.Code).All(a => a.IsIntercompanyAccount &&
                                a.IntercompanyCounterpartyCompanyId.HasValue);
                        if (existing.Type != line.Type && !reciprocalBalanceCode)
                            throw new InvalidOperationException(
                                $"Group account code {line.Code} has inconsistent account types across legal entities; " +
                                "configure a consistent group chart mapping before consolidation.");
                        aggregated[line.Code] = existing with
                        {
                            GroupAmount = existing.GroupAmount + net,
                            ConsolidatedAmount = existing.ConsolidatedAmount + net
                        };
                    }
                }
            }

            // ---- Eliminate inter-company balances between entities in this consolidation set ----
            var groupIds = group.Select(c => c.Id).ToList();
            var intercoAccounts = accountsById.Values.Where(a => a.IsIntercompanyAccount && groupIds.Contains(a.CompanyId)
                                                                   && a.IntercompanyCounterpartyCompanyId.HasValue
                                                                   && groupIds.Contains(a.IntercompanyCounterpartyCompanyId.Value)).ToList();
            var companiesById = group.ToDictionary(c => c.Id);
            var eliminatedAccountIds = new HashSet<Guid>();
            var accountBalances = new Dictionary<Guid, decimal>();
            var intercompanyExceptions = new List<IntercompanyEliminationException>();
            var reportedExceptionKeys = new HashSet<(Guid CompanyA, Guid CompanyB, string AccountCode)>();
            decimal totalEliminations = 0;

            // Load the transaction register before balance elimination so journal activity can be
            // reconciled in both directions: recorded transactions -> journals, and posted
            // intercompany journals -> transaction records.
            var groupIntercompanyTransactions = await _db.IntercompanyTransactions.IgnoreQueryFilters()
                .Where(t => groupIds.Contains(t.FromCompanyId) && groupIds.Contains(t.ToCompanyId))
                .OrderBy(t => t.TransactionDate).ThenBy(t => t.Id)
                .ToListAsync(ct);
            var transactionJournalIds = new HashSet<Guid>(groupIntercompanyTransactions
                .SelectMany(t => new[] { t.SourceJournalEntryId, t.MirrorJournalEntryId })
                .Where(id => id.HasValue).Select(id => id!.Value));
            var duplicateLinkedJournalIds = groupIntercompanyTransactions
                .SelectMany(t => new[] { t.SourceJournalEntryId, t.MirrorJournalEntryId })
                .Where(id => id.HasValue).Select(id => id!.Value)
                .GroupBy(id => id).Where(grouping => grouping.Count() > 1)
                .Select(grouping => grouping.Key).ToHashSet();

            // Discover posted intercompany-account journal activity that has no transaction
            // register entry. Such activity is an exception and must not be silently eliminated.
            var reportDateExclusive = ReportingDates.EndExclusive(asOfDate);
            var orphanedIntercompanyLines = await (
                from journalLine in _db.JournalLines.IgnoreQueryFilters()
                join journal in _db.JournalEntries.IgnoreQueryFilters()
                    on journalLine.JournalEntryId equals journal.Id
                join account in _db.GlAccounts.IgnoreQueryFilters()
                    on journalLine.GlAccountId equals account.Id
                where groupIds.Contains(journal.CompanyId) &&
                    account.CompanyId == journal.CompanyId &&
                    account.IsIntercompanyAccount &&
                    account.IntercompanyCounterpartyCompanyId.HasValue &&
                    groupIds.Contains(account.IntercompanyCounterpartyCompanyId.Value) &&
                    (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                    journal.EntryDate < reportDateExclusive
                select new
                {
                    JournalEntryId = journal.Id,
                    journal.EntryNo,
                    journal.EntryDate,
                    journal.CompanyId,
                    CounterpartyCompanyId = account.IntercompanyCounterpartyCompanyId!.Value,
                    AccountId = account.Id,
                    AccountCode = account.Code,
                    journalLine.BaseDebit,
                    journalLine.BaseCredit
                }).ToListAsync(ct);

            var orphanedIntercompanyAccountIds = new HashSet<Guid>();
            // Reused source/mirror journals make the transaction register ambiguous. Keep
            // every affected reciprocal account visible rather than allowing a balanced pair
            // to be eliminated solely because its balances happen to offset.
            foreach (var duplicateLine in orphanedIntercompanyLines.Where(line =>
                duplicateLinkedJournalIds.Contains(line.JournalEntryId)))
                orphanedIntercompanyAccountIds.Add(duplicateLine.AccountId);
            foreach (var transaction in groupIntercompanyTransactions.Where(transaction =>
                (transaction.SourceJournalEntryId.HasValue &&
                    duplicateLinkedJournalIds.Contains(transaction.SourceJournalEntryId.Value)) ||
                (transaction.MirrorJournalEntryId.HasValue &&
                    duplicateLinkedJournalIds.Contains(transaction.MirrorJournalEntryId.Value))))
            {
                intercompanyExceptions.Add(new IntercompanyEliminationException(
                    transaction.FromCompanyId, transaction.ToCompanyId,
                    $"IC-DUPLICATE-{transaction.Id:N}", transaction.Amount, 0m, transaction.Amount,
                    "A source or mirror journal is linked by more than one intercompany transaction; affected reciprocal balances were not eliminated."));
            }
            foreach (var orphan in orphanedIntercompanyLines
                .GroupBy(x => new { x.JournalEntryId, x.EntryNo, x.EntryDate, x.CompanyId,
                    x.CounterpartyCompanyId, x.AccountId, x.AccountCode })
                .Where(g => !transactionJournalIds.Contains(g.Key.JournalEntryId)))
            {
                var signedAmount = orphan.Sum(x => x.BaseDebit - x.BaseCredit);
                var companyAId = orphan.Key.CompanyId.CompareTo(orphan.Key.CounterpartyCompanyId) < 0
                    ? orphan.Key.CompanyId : orphan.Key.CounterpartyCompanyId;
                var companyBId = companyAId == orphan.Key.CompanyId
                    ? orphan.Key.CounterpartyCompanyId : orphan.Key.CompanyId;
                orphanedIntercompanyAccountIds.Add(orphan.Key.AccountId);
                intercompanyExceptions.Add(new IntercompanyEliminationException(
                    companyAId, companyBId,
                    $"IC-ORPHAN-{orphan.Key.JournalEntryId:N}-{orphan.Key.AccountCode}",
                    orphan.Key.CompanyId == companyAId ? signedAmount : 0m,
                    orphan.Key.CompanyId == companyBId ? signedAmount : 0m,
                    signedAmount,
                    $"Posted intercompany-account journal {orphan.Key.EntryNo} dated {orphan.Key.EntryDate:yyyy-MM-dd} has no IntercompanyTransaction source/mirror link; affected account balances were not eliminated."));
            }

            // Never eliminate a one-sided or unmatched intercompany balance. A valid elimination
            // requires reciprocal accounts and equal/opposite balances translated into the
            // parent's functional currency as at the reporting date. This prevents an unmatched
            // receivable or payable from disappearing from the consolidated statements.
            foreach (var account in intercoAccounts.OrderBy(a => a.CompanyId).ThenBy(a => a.Code))
            {
                if (eliminatedAccountIds.Contains(account.Id) ||
                    !companiesById.ContainsKey(account.CompanyId) ||
                    !companiesById.ContainsKey(account.IntercompanyCounterpartyCompanyId!.Value))
                    continue;

                if (!accountBalances.TryGetValue(account.Id, out var accountBalance))
                {
                    accountBalance = translatedBalancesByAccount.TryGetValue(account.Id, out var translated)
                        ? translated : 0m;
                    accountBalances[account.Id] = accountBalance;
                }
                if (accountBalance == 0m) continue;

                var reciprocal = intercoAccounts.FirstOrDefault(candidate =>
                    candidate.Id != account.Id &&
                    candidate.CompanyId == account.IntercompanyCounterpartyCompanyId.Value &&
                    candidate.IntercompanyCounterpartyCompanyId == account.CompanyId &&
                    string.Equals(candidate.Code, account.Code, StringComparison.OrdinalIgnoreCase));
                var companyA = account.CompanyId.CompareTo(account.IntercompanyCounterpartyCompanyId.Value) < 0
                    ? account.CompanyId : account.IntercompanyCounterpartyCompanyId.Value;
                var companyB = companyA == account.CompanyId ? account.IntercompanyCounterpartyCompanyId.Value : account.CompanyId;
                var exceptionKey = (companyA, companyB, account.Code.ToUpperInvariant());

                if (reciprocal == null)
                {
                    if (reportedExceptionKeys.Add(exceptionKey))
                    {
                        intercompanyExceptions.Add(new IntercompanyEliminationException(
                            companyA, companyB, account.Code,
                            account.CompanyId == companyA ? accountBalance : 0m,
                            account.CompanyId == companyB ? accountBalance : 0m,
                            accountBalance,
                            "No reciprocal intercompany account with the same code and counterparty was found."));
                    }
                    continue;
                }
                if (eliminatedAccountIds.Contains(reciprocal.Id))
                    continue;

                if (!accountBalances.TryGetValue(reciprocal.Id, out var reciprocalBalance))
                {
                    reciprocalBalance = translatedBalancesByAccount.TryGetValue(reciprocal.Id, out var translated)
                        ? translated : 0m;
                    accountBalances[reciprocal.Id] = reciprocalBalance;
                }

                if (!AreReciprocalBalancesMatched(accountBalance, reciprocalBalance))
                {
                    if (reportedExceptionKeys.Add(exceptionKey))
                    {
                        intercompanyExceptions.Add(new IntercompanyEliminationException(
                            companyA, companyB, account.Code,
                            account.CompanyId == companyA ? accountBalance : reciprocalBalance,
                            account.CompanyId == companyB ? accountBalance : reciprocalBalance,
                            accountBalance + reciprocalBalance,
                            "Reciprocal balances do not agree within the one-cent tolerance; neither side was eliminated."));
                    }
                    continue;
                }

                // A reciprocal account pair can still be arithmetically matched while its
                // underlying posted journal activity is absent from the transaction register.
                // Keep the balances visible until that source-to-mirror control gap is resolved.
                if (orphanedIntercompanyAccountIds.Contains(account.Id) ||
                    orphanedIntercompanyAccountIds.Contains(reciprocal.Id))
                    continue;

                foreach (var matched in new[] { (Account: account, Balance: accountBalance), (Account: reciprocal, Balance: reciprocalBalance) })
                {
                    if (aggregated.TryGetValue(matched.Account.Code, out var line))
                    {
                        var elimination = -matched.Balance;
                        aggregated[matched.Account.Code] = line with
                        {
                            EliminatedAmount = line.EliminatedAmount + elimination,
                            ConsolidatedAmount = line.ConsolidatedAmount + elimination
                        };
                    }
                }

                eliminatedAccountIds.Add(account.Id);
                eliminatedAccountIds.Add(reciprocal.Id);
                totalEliminations += Math.Abs(accountBalance);
            }

            // Eliminate the income/expense sides of matched mirror postings by their linked
            // source and mirror journals. These accounts are not necessarily the same GL code
            // (revenue versus expense), so balance-sheet reciprocal-account matching above cannot
            // safely identify them. Translate each P&L line at its own posting-date rate first.
            var journalIds = transactionJournalIds.ToList();
            var journalHeaders = await _db.JournalEntries.IgnoreQueryFilters()
                .Where(j => journalIds.Contains(j.Id))
                .Select(j => new { j.Id, j.CompanyId, j.Status })
                .ToDictionaryAsync(j => j.Id, ct);

            foreach (var transaction in groupIntercompanyTransactions)
            {
                var transactionCode = $"IC-TXN-{transaction.Id:N}";
                if (transaction.Status == IntercompanyStatus.Unmatched ||
                    !transaction.SourceJournalEntryId.HasValue || !transaction.MirrorJournalEntryId.HasValue)
                {
                    intercompanyExceptions.Add(new IntercompanyEliminationException(
                        transaction.FromCompanyId, transaction.ToCompanyId, transactionCode,
                        transaction.Amount, 0m, transaction.Amount,
                        "Intercompany transaction is unmatched or is missing its source/mirror journal link; no elimination was performed."));
                    continue;
                }

                var sourceJournalId = transaction.SourceJournalEntryId.Value;
                var mirrorJournalId = transaction.MirrorJournalEntryId.Value;
                if (duplicateLinkedJournalIds.Contains(sourceJournalId) ||
                    duplicateLinkedJournalIds.Contains(mirrorJournalId))
                {
                    intercompanyExceptions.Add(new IntercompanyEliminationException(
                        transaction.FromCompanyId, transaction.ToCompanyId, transactionCode,
                        transaction.Amount, 0m, transaction.Amount,
                        "A source or mirror journal is linked by more than one intercompany transaction; duplicate journal ownership blocks P&L elimination."));
                    continue;
                }
                var sourceValid = journalHeaders.TryGetValue(sourceJournalId, out var sourceHeader) &&
                    sourceHeader.CompanyId == transaction.FromCompanyId &&
                    sourceHeader.Status is JournalStatus.Posted or JournalStatus.Reversed;
                var mirrorValid = journalHeaders.TryGetValue(mirrorJournalId, out var mirrorHeader) &&
                    mirrorHeader.CompanyId == transaction.ToCompanyId &&
                    mirrorHeader.Status is JournalStatus.Posted or JournalStatus.Reversed;
                if (!sourceValid || !mirrorValid)
                {
                    intercompanyExceptions.Add(new IntercompanyEliminationException(
                        transaction.FromCompanyId, transaction.ToCompanyId, transactionCode,
                        transaction.Amount, 0m, transaction.Amount,
                        "Source or mirror journal is missing, belongs to the wrong company, or is not posted; no elimination was performed."));
                    continue;
                }
                var pnlLines = await (
                    from journalLine in _db.JournalLines.IgnoreQueryFilters()
                    join journal in _db.JournalEntries.IgnoreQueryFilters()
                        on journalLine.JournalEntryId equals journal.Id
                    join account in _db.GlAccounts.IgnoreQueryFilters()
                        on journalLine.GlAccountId equals account.Id
                    where ((journal.Id == sourceJournalId && journal.CompanyId == transaction.FromCompanyId) ||
                           (journal.Id == mirrorJournalId && journal.CompanyId == transaction.ToCompanyId)) &&
                          (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                          (account.Type == GlAccountType.Income || account.Type == GlAccountType.Expense)
                    select new
                    {
                        journal.CompanyId,
                        journal.EntryDate,
                        AccountCode = account.Code,
                        SignedAmount = journalLine.BaseDebit - journalLine.BaseCredit
                    }).ToListAsync(ct);

                if (pnlLines.Count == 0)
                {
                    intercompanyExceptions.Add(new IntercompanyEliminationException(
                        transaction.FromCompanyId, transaction.ToCompanyId, transactionCode,
                        0m, 0m, 0m,
                        "Linked journals contain no posted income or expense lines to reconcile; no P&L elimination was performed."));
                    continue;
                }

                decimal TranslatePnlLine(Guid companyId, DateTime entryDate, decimal signedAmount)
                {
                    var companyCurrency = companiesById[companyId].FunctionalCurrency.Trim();
                    if (string.Equals(companyCurrency, parentCurrency, StringComparison.OrdinalIgnoreCase))
                        return signedAmount;

                    var selectedRate = rateEvidence.FirstOrDefault(r =>
                        r.CompanyId == companyId && r.EffectiveDate == entryDate.Date);
                    if (selectedRate == null)
                        throw new InvalidOperationException(
                            $"Missing posting-date translation evidence for intercompany journal {companyId:N} on {entryDate:yyyy-MM-dd}.");
                    return signedAmount * selectedRate.AppliedRate;
                }

                decimal sourceTotal;
                decimal mirrorTotal;
                try
                {
                    sourceTotal = pnlLines.Where(l => l.CompanyId == transaction.FromCompanyId)
                        .Sum(l => TranslatePnlLine(l.CompanyId, l.EntryDate, l.SignedAmount));
                    mirrorTotal = pnlLines.Where(l => l.CompanyId == transaction.ToCompanyId)
                        .Sum(l => TranslatePnlLine(l.CompanyId, l.EntryDate, l.SignedAmount));
                }
                catch (InvalidOperationException ex) when (
                    ex.Message.Contains("Missing posting-date translation evidence", StringComparison.OrdinalIgnoreCase))
                {
                    // Missing posting-date FX is an elimination exception, not a reason to
                    // abort the entire group report. Preserve both companies' reported P&L
                    // lines and make the missing evidence visible to the group reviewer.
                    var sourceUntranslated = pnlLines.Where(l => l.CompanyId == transaction.FromCompanyId)
                        .Sum(l => l.SignedAmount);
                    var mirrorUntranslated = pnlLines.Where(l => l.CompanyId == transaction.ToCompanyId)
                        .Sum(l => l.SignedAmount);
                    intercompanyExceptions.Add(new IntercompanyEliminationException(
                        transaction.FromCompanyId, transaction.ToCompanyId, transactionCode,
                        sourceUntranslated, mirrorUntranslated,
                        sourceUntranslated + mirrorUntranslated,
                        $"Intercompany P&L was not eliminated because posting-date FX evidence is incomplete: {ex.Message} Both source and mirror journal amounts remain in the consolidated result."));
                    continue;
                }

                if (!AreReciprocalBalancesMatched(sourceTotal, mirrorTotal))
                {
                    intercompanyExceptions.Add(new IntercompanyEliminationException(
                        transaction.FromCompanyId, transaction.ToCompanyId,
                        $"IC-TXN-{transaction.Id:N}", sourceTotal, mirrorTotal, sourceTotal + mirrorTotal,
                        "Linked intercompany income/expense journal amounts do not agree in group currency; neither side was eliminated."));
                    continue;
                }

                foreach (var line in pnlLines)
                {
                    if (!aggregated.TryGetValue(line.AccountCode, out var consolidatedLine)) continue;
                    var translatedAmount = TranslatePnlLine(line.CompanyId, line.EntryDate, line.SignedAmount);
                    var elimination = -translatedAmount;
                    aggregated[line.AccountCode] = consolidatedLine with
                    {
                        EliminatedAmount = consolidatedLine.EliminatedAmount + elimination,
                        ConsolidatedAmount = consolidatedLine.ConsolidatedAmount + elimination
                    };
                }

                totalEliminations += Math.Abs(sourceTotal);
            }

            // The difference caused by translating foreign operations at closing and historical
            // rates is presented in equity as the foreign-currency translation reserve (CTA).
            var translationReserveByCompany = translatedTrialBalancesByCompany.ToDictionary(
                entry => entry.Key,
                entry => -entry.Value.Sum(line => line.Debit - line.Credit));
            var translationReserve = -aggregated.Values.Sum(l => l.ConsolidatedAmount);
            if (translationReserve != 0m)
            {
                const string ctaCode = "FX-CTA";
                if (aggregated.ContainsKey(ctaCode))
                    throw new InvalidOperationException("The chart of accounts uses reserved code FX-CTA; rename that account before group translation.");
                aggregated[ctaCode] = new ConsolidatedAccountLine(ctaCode,
                    "Foreign currency translation reserve", GlAccountType.Equity,
                    0m, 0m, translationReserve);
            }

            var lines = aggregated.Values.OrderBy(l => l.Code).ToList();
            var totalAssets = lines.Where(l => l.Type == GlAccountType.Asset).Sum(l => l.ConsolidatedAmount);
            var totalLiabilities = lines.Where(l => l.Type == GlAccountType.Liability).Sum(l => -l.ConsolidatedAmount);

            // ---- Non-controlling interest: for each <100%-owned subsidiary, split its net equity ----
            decimal totalNci = 0, totalGroupEquityAdj = 0;
            foreach (var sub in subsidiaries)
            {
                // NCI in a lower-tier subsidiary includes both the immediate minority interests
                // and the indirect minority interests held through intermediate subsidiaries.
                // Multiply ownership along the complete path from the consolidation parent.
                var effectiveGroupOwnership = CalculateEffectiveGroupOwnershipPercentage(
                    group, parentCompanyId, sub.Id);
                if (!effectiveGroupOwnership.HasValue || effectiveGroupOwnership.Value >= 1m)
                    continue;

                var subTrialBalance = translatedTrialBalancesByCompany[sub.Id];
                // Net assets includes current-period earnings and the subsidiary's translated
                // equity reserve, even where the local year-end close has not yet transferred P&L.
                var subAssets = subTrialBalance.Where(l => l.Type == GlAccountType.Asset).Sum(l => l.Debit - l.Credit);
                var subLiabilities = subTrialBalance.Where(l => l.Type == GlAccountType.Liability).Sum(l => l.Credit - l.Debit);
                var subEquity = subAssets - subLiabilities;
                var subsidiaryEliminationAdjustment = eliminatedAccountIds
                    .Where(id => accountsById[id].CompanyId == sub.Id && translatedBalancesByAccount.ContainsKey(id))
                    .Sum(id =>
                    {
                        var account = accountsById[id];
                        var signedBalance = translatedBalancesByAccount[id];
                        return account.Type is GlAccountType.Asset or GlAccountType.Liability
                            ? -signedBalance
                            : account.Type is GlAccountType.Income or GlAccountType.Expense
                                ? signedBalance
                                : 0m;
                    });
                subEquity += subsidiaryEliminationAdjustment;
                var nciShare = subEquity * (1 - effectiveGroupOwnership.Value);
                totalNci += nciShare;
                totalGroupEquityAdj -= nciShare; // remove NCI's share from the raw aggregated equity total
            }

            var rawEquity = lines.Where(l => l.Type == GlAccountType.Equity).Sum(l => -l.ConsolidatedAmount);
            var currentPeriodProfit = -lines.Where(l => l.Type is GlAccountType.Income or GlAccountType.Expense)
                .Sum(l => l.ConsolidatedAmount);
            var totalGroupEquity = rawEquity + currentPeriodProfit + totalGroupEquityAdj;

            return new ConsolidationResult(parentCompanyId, subsidiaries.Select(s => s.Id).ToList(), asOfDate,
                lines, totalAssets, totalLiabilities, totalGroupEquity, totalNci, totalEliminations,
                intercompanyExceptions.OrderBy(x => x.CompanyAId).ThenBy(x => x.CompanyBId).ThenBy(x => x.AccountCode).ToList(),
                rateEvidence.OrderBy(x => x.CompanyName).ThenBy(x => x.EffectiveDate).ToList(),
                periodEvidence)
            {
                GroupPresentationCurrency = parentCurrency.Trim().ToUpperInvariant(),
                ForeignCurrencyTranslationReserveByCompany = translationReserveByCompany,
                ConsolidatedCashAndCashEquivalents = accountsById.Values
                    .Where(account => account.IsBankAccount ||
                        account.CashFlowCategory == CashFlowCategory.CashAndCashEquivalents)
                    .Sum(account => translatedBalancesByAccount.GetValueOrDefault(account.Id))
            };
        }

        /// <summary>
        /// Builds the group's period profit-or-loss statement from posted GL movements, translates
        /// each foreign operation at its posting-date rate, and eliminates only validated linked
        /// source/mirror journals. Unmatched or unequal intercompany activity remains visible.
        /// </summary>
        public async Task<ConsolidatedIncomeStatementResult> ConsolidateIncomeStatementAsync(
            Guid parentCompanyId, DateTime fromDate, DateTime toDate, CancellationToken ct = default)
        {
            if (fromDate == default || toDate == default || fromDate.Date > toDate.Date)
                throw new ArgumentException("A valid consolidated income-statement period is required.");

            // Reuse the authoritative group position workflow to enforce one aligned,
            // period-ending accounting period for every entity before producing group P&L.
            var alignedPosition = await ConsolidateAsync(parentCompanyId, toDate, ct);
            var parentPeriod = alignedPosition.PeriodEvidence.Single(x => x.CompanyId == parentCompanyId);
            if (parentPeriod.PeriodStart?.Date != fromDate.Date)
                throw new InvalidOperationException(
                    $"Consolidated profit or loss must start at the aligned group accounting-period start ({parentPeriod.PeriodStart:yyyy-MM-dd}).");

            var group = await GetGroupStructureAsync(parentCompanyId, ct);
            var groupIds = group.Select(x => x.Id).ToList();
            var companiesById = group.ToDictionary(x => x.Id);
            var presentationCurrency = alignedPosition.GroupPresentationCurrency.Trim().ToUpperInvariant();
            using var crossTenant = _db.CrossTenantScope();
            var start = ReportingDates.StartInclusive(fromDate);
            var endExclusive = ReportingDates.EndExclusive(toDate);

            var sourceRows = await (
                from line in _db.JournalLines.IgnoreQueryFilters()
                join journal in _db.JournalEntries.IgnoreQueryFilters() on line.JournalEntryId equals journal.Id
                join account in _db.GlAccounts.IgnoreQueryFilters() on line.GlAccountId equals account.Id
                where groupIds.Contains(journal.CompanyId) && account.CompanyId == journal.CompanyId &&
                    (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                    journal.Source != JournalSource.YearEnd &&
                    journal.EntryDate >= start && journal.EntryDate < endExclusive &&
                    (account.Type == GlAccountType.Income || account.Type == GlAccountType.Expense)
                select new
                {
                    JournalId = journal.Id, journal.CompanyId, journal.EntryDate, account.Code, account.Name, account.Type,
                    line.BaseDebit, line.BaseCredit
                }).ToListAsync(ct);

            var companyIdsWithForeignCurrency = group.Where(x =>
                !string.Equals(x.FunctionalCurrency.Trim(), presentationCurrency, StringComparison.OrdinalIgnoreCase))
                .Select(x => x.Id).ToList();
            var exchangeRates = companyIdsWithForeignCurrency.Count == 0
                ? new List<ExchangeRate>()
                : await _db.ExchangeRates.IgnoreQueryFilters()
                    .Where(x => companyIdsWithForeignCurrency.Contains(x.CompanyId) &&
                        x.RateDate < endExclusive && x.Rate > 0)
                    .ToListAsync(ct);
            var selectedRates = new Dictionary<(Guid CompanyId, DateTime Date), SelectedExchangeRate>();
            var rateEvidence = new List<ConsolidationRateEvidence>();

            decimal RateAt(Guid companyId, DateTime effectiveDate)
            {
                var company = companiesById[companyId];
                var fromCurrency = company.FunctionalCurrency.Trim().ToUpperInvariant();
                if (string.Equals(fromCurrency, presentationCurrency, StringComparison.OrdinalIgnoreCase))
                    return 1m;
                var key = (companyId, effectiveDate.Date);
                if (!selectedRates.TryGetValue(key, out var selected))
                {
                    var companyRates = exchangeRates.Where(x => x.CompanyId == companyId).ToList();
                    var direct = companyRates.Where(x =>
                        x.FromCurrency.Equals(fromCurrency, StringComparison.OrdinalIgnoreCase) &&
                        x.ToCurrency.Equals(presentationCurrency, StringComparison.OrdinalIgnoreCase)).ToList();
                    var inverse = companyRates.Where(x =>
                        x.FromCurrency.Equals(presentationCurrency, StringComparison.OrdinalIgnoreCase) &&
                        x.ToCurrency.Equals(fromCurrency, StringComparison.OrdinalIgnoreCase)).ToList();
                    selected = ExchangeRateResolver.SelectEffectiveRate(direct, inverse, effectiveDate.Date)
                        ?? throw new InvalidOperationException(
                            $"Missing {fromCurrency}/{presentationCurrency} posting-date rate for {company.Name} on {effectiveDate:yyyy-MM-dd}.");
                    selectedRates[key] = selected;
                    var applied = selected.IsInverse ? 1m / selected.Rate.Rate : selected.Rate.Rate;
                    rateEvidence.Add(new ConsolidationRateEvidence(companyId, company.Name, fromCurrency,
                        presentationCurrency, effectiveDate.Date, selected.Rate.RateDate.Date,
                        selected.Rate.Rate, applied, selected.IsInverse, selected.Rate.IsManualOverride,
                        selected.Rate.RateSource, selected.Rate.SourceReference));
                }
                return selected.IsInverse ? 1m / selected.Rate.Rate : selected.Rate.Rate;
            }

            var totals = new Dictionary<(Guid CompanyId, string Code, GlAccountType Type), (string Name, decimal Amount)>();
            foreach (var row in sourceRows)
            {
                var rate = RateAt(row.CompanyId, row.EntryDate);
                var amount = row.Type == GlAccountType.Income
                    ? row.BaseCredit - row.BaseDebit
                    : row.BaseDebit - row.BaseCredit;
                var key = (row.CompanyId, row.Code, row.Type);
                var current = totals.GetValueOrDefault(key, (Name: row.Name, Amount: 0m));
                totals[key] = (current.Name, current.Amount + amount * rate);
            }

            var exceptions = new List<ConsolidatedProfitLossException>();
            var eliminations = new Dictionary<(Guid CompanyId, string Code, GlAccountType Type), decimal>();
            var transactions = await _db.IntercompanyTransactions.IgnoreQueryFilters()
                .Where(x => groupIds.Contains(x.FromCompanyId) && groupIds.Contains(x.ToCompanyId) &&
                    x.TransactionDate >= start && x.TransactionDate < endExclusive)
                .OrderBy(x => x.TransactionDate).ThenBy(x => x.Id).ToListAsync(ct);
            var journalLinkCounts = transactions
                .SelectMany(x => new[] { x.SourceJournalEntryId, x.MirrorJournalEntryId })
                .Where(x => x.HasValue).Select(x => x.GetValueOrDefault())
                .GroupBy(x => x).ToDictionary(grouping => grouping.Key, grouping => grouping.Count());
            var journalIds = journalLinkCounts.Keys.ToList();
            var headers = journalIds.Count == 0
                ? new Dictionary<Guid, (Guid CompanyId, JournalStatus Status)>()
                : await _db.JournalEntries.IgnoreQueryFilters().Where(x => journalIds.Contains(x.Id))
                    .Select(x => new { x.Id, x.CompanyId, x.Status })
                    .ToDictionaryAsync(x => x.Id, x => (x.CompanyId, x.Status), ct);

            foreach (var transaction in transactions)
            {
                if (transaction.Status != IntercompanyStatus.Matched ||
                    !transaction.SourceJournalEntryId.HasValue || !transaction.MirrorJournalEntryId.HasValue)
                {
                    exceptions.Add(new ConsolidatedProfitLossException(transaction.FromCompanyId,
                        transaction.ToCompanyId, transaction.Id, transaction.Amount, 0m, transaction.Amount,
                        "Intercompany transaction is unmatched or lacks both source and mirror journal links."));
                    continue;
                }

                var sourceId = transaction.SourceJournalEntryId.Value;
                var mirrorId = transaction.MirrorJournalEntryId.Value;
                if (journalLinkCounts.GetValueOrDefault(sourceId) != 1 ||
                    journalLinkCounts.GetValueOrDefault(mirrorId) != 1)
                {
                    exceptions.Add(new ConsolidatedProfitLossException(transaction.FromCompanyId,
                        transaction.ToCompanyId, transaction.Id, transaction.Amount, 0m, transaction.Amount,
                        "A source or mirror journal is linked by more than one intercompany transaction; duplicate journal ownership blocks P&L elimination."));
                    continue;
                }
                var sourceValid = headers.TryGetValue(sourceId, out var sourceHeader) &&
                    sourceHeader.CompanyId == transaction.FromCompanyId &&
                    sourceHeader.Status is JournalStatus.Posted or JournalStatus.Reversed;
                var mirrorValid = headers.TryGetValue(mirrorId, out var mirrorHeader) &&
                    mirrorHeader.CompanyId == transaction.ToCompanyId &&
                    mirrorHeader.Status is JournalStatus.Posted or JournalStatus.Reversed;
                if (!sourceValid || !mirrorValid)
                {
                    exceptions.Add(new ConsolidatedProfitLossException(transaction.FromCompanyId,
                        transaction.ToCompanyId, transaction.Id, transaction.Amount, 0m, transaction.Amount,
                        "Source or mirror journal is missing, belongs to the wrong company, or is not posted."));
                    continue;
                }

                var linkedLines = await (
                    from line in _db.JournalLines.IgnoreQueryFilters()
                    join journal in _db.JournalEntries.IgnoreQueryFilters() on line.JournalEntryId equals journal.Id
                    join account in _db.GlAccounts.IgnoreQueryFilters() on line.GlAccountId equals account.Id
                    where (journal.Id == sourceId && journal.CompanyId == transaction.FromCompanyId ||
                           journal.Id == mirrorId && journal.CompanyId == transaction.ToCompanyId) &&
                        account.CompanyId == journal.CompanyId &&
                        (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                        journal.EntryDate >= start && journal.EntryDate < endExclusive &&
                        (account.Type == GlAccountType.Income || account.Type == GlAccountType.Expense)
                    select new
                    {
                        journal.CompanyId, journal.EntryDate, account.Code, account.Name, account.Type,
                        line.BaseDebit, line.BaseCredit
                    }).ToListAsync(ct);
                if (linkedLines.Count == 0)
                {
                    exceptions.Add(new ConsolidatedProfitLossException(transaction.FromCompanyId,
                        transaction.ToCompanyId, transaction.Id, 0m, 0m, 0m,
                        "Linked source and mirror journals contain no in-period income or expense lines."));
                    continue;
                }

                var sourceAmount = linkedLines.Where(x => x.CompanyId == transaction.FromCompanyId)
                    .Sum(x => (x.BaseDebit - x.BaseCredit) * RateAt(x.CompanyId, x.EntryDate));
                var mirrorAmount = linkedLines.Where(x => x.CompanyId == transaction.ToCompanyId)
                    .Sum(x => (x.BaseDebit - x.BaseCredit) * RateAt(x.CompanyId, x.EntryDate));
                if (!AreReciprocalBalancesMatched(sourceAmount, mirrorAmount))
                {
                    exceptions.Add(new ConsolidatedProfitLossException(transaction.FromCompanyId,
                        transaction.ToCompanyId, transaction.Id, sourceAmount, mirrorAmount,
                        sourceAmount + mirrorAmount,
                        "Linked intercompany income/expense journal amounts do not agree in group currency; neither side was eliminated."));
                    continue;
                }

                foreach (var line in linkedLines)
                {
                    var presentationAmount = (line.Type == GlAccountType.Income
                        ? line.BaseCredit - line.BaseDebit
                        : line.BaseDebit - line.BaseCredit) * RateAt(line.CompanyId, line.EntryDate);
                    var key = (line.CompanyId, line.Code, line.Type);
                    eliminations[key] = eliminations.GetValueOrDefault(key) + presentationAmount;
                }
            }

            // Posted P&L journals using intercompany control accounts must be linked to
            // a registered source/mirror transaction. Keep orphaned income/expense activity visible.
            var linkedJournalIds = new HashSet<Guid>(journalIds);
            var orphanIntercompanyJournalAccounts = await (
                from line in _db.JournalLines.IgnoreQueryFilters()
                join journal in _db.JournalEntries.IgnoreQueryFilters() on line.JournalEntryId equals journal.Id
                join account in _db.GlAccounts.IgnoreQueryFilters() on line.GlAccountId equals account.Id
                where groupIds.Contains(journal.CompanyId) && account.CompanyId == journal.CompanyId &&
                    account.IsIntercompanyAccount && account.IntercompanyCounterpartyCompanyId.HasValue &&
                    groupIds.Contains(account.IntercompanyCounterpartyCompanyId.Value) &&
                    (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                    journal.EntryDate >= start && journal.EntryDate < endExclusive
                select new
                {
                    JournalId = journal.Id, journal.EntryNo, journal.CompanyId,
                    CounterpartyId = account.IntercompanyCounterpartyCompanyId ?? Guid.Empty
                }).Distinct().ToListAsync(ct);
            foreach (var orphan in orphanIntercompanyJournalAccounts
                .Where(x => !linkedJournalIds.Contains(x.JournalId))
                .GroupBy(x => new { x.JournalId, x.EntryNo, x.CompanyId, x.CounterpartyId })
                .Select(x => x.Key))
            {
                var orphanProfitLoss = sourceRows.Where(x => x.JournalId == orphan.JournalId)
                    .Sum(x => (x.BaseDebit - x.BaseCredit) * RateAt(x.CompanyId, x.EntryDate));
                exceptions.Add(new ConsolidatedProfitLossException(orphan.CompanyId,
                    orphan.CounterpartyId, Guid.Empty, orphanProfitLoss, 0m, orphanProfitLoss,
                    $"Posted intercompany journal {orphan.EntryNo} has no registered source/mirror transaction; its P&L activity was not eliminated."));
            }

            var groupedLines = totals.GroupBy(x => (x.Key.Code, x.Key.Type))
                .Select(g =>
                {
                    var groupAmount = g.Sum(x => x.Value.Amount);
                    var eliminated = g.Sum(x => eliminations.GetValueOrDefault(x.Key));
                    return new ConsolidatedProfitLossLine(g.Key.Code, g.First().Value.Name, g.Key.Type,
                        groupAmount, eliminated, groupAmount - eliminated);
                }).OrderBy(x => x.Code).ToList();
            var revenueLines = groupedLines.Where(x => x.Type == GlAccountType.Income).ToArray();
            var expenseLines = groupedLines.Where(x => x.Type == GlAccountType.Expense).ToArray();
            var revenue = revenueLines.Sum(x => x.ConsolidatedAmount);
            var expenses = expenseLines.Sum(x => x.ConsolidatedAmount);
            var netProfit = revenue - expenses;

            var nciProfit = 0m;
            foreach (var subsidiary in group.Where(x => x.Id != parentCompanyId))
            {
                var ownership = CalculateEffectiveGroupOwnershipPercentage(group, parentCompanyId, subsidiary.Id);
                if (!ownership.HasValue || ownership.Value >= 1m) continue;
                var subsidiaryProfit = totals.Where(x => x.Key.CompanyId == subsidiary.Id)
                    .Sum(x => x.Key.Type == GlAccountType.Income ? x.Value.Amount : -x.Value.Amount);
                var subsidiaryEliminations = eliminations.Where(x => x.Key.CompanyId == subsidiary.Id)
                    .Sum(x => x.Key.Type == GlAccountType.Income ? x.Value : -x.Value);
                nciProfit += (subsidiaryProfit - subsidiaryEliminations) * (1m - ownership.Value);
            }

            return new ConsolidatedIncomeStatementResult(parentCompanyId, fromDate.Date, toDate.Date,
                presentationCurrency, revenueLines, expenseLines, revenue, expenses, netProfit,
                nciProfit, netProfit - nciProfit, exceptions,
                rateEvidence.OrderBy(x => x.CompanyName).ThenBy(x => x.EffectiveDate).ToArray());
        }

        private sealed record TranslatedTrialBalance(List<TrialBalanceLine> Lines,
            Dictionary<Guid, decimal> AccountBalances, List<ConsolidationRateEvidence> RateEvidence);

        private async Task<TranslatedTrialBalance> TranslateTrialBalanceAsync(Company company, string groupCurrency,
            DateTime asOfDate, List<GlAccount> accounts, CancellationToken ct)
        {
            var accountIds = accounts.Select(a => a.Id).ToList();
            var asOfExclusive = ReportingDates.EndExclusive(asOfDate);
            var movements = await _db.JournalLines.IgnoreQueryFilters()
                .Where(l => accountIds.Contains(l.GlAccountId) && l.JournalEntry!.CompanyId == company.Id &&
                    (l.JournalEntry.Status == JournalStatus.Posted || l.JournalEntry.Status == JournalStatus.Reversed) &&
                    l.JournalEntry.EntryDate < asOfExclusive)
                .Select(l => new { l.GlAccountId, l.BaseDebit, l.BaseCredit, EntryDate = l.JournalEntry!.EntryDate })
                .ToListAsync(ct);

            var functionalCurrency = company.FunctionalCurrency.Trim().ToUpperInvariant();
            var targetCurrency = groupCurrency.Trim().ToUpperInvariant();
            var sameCurrency = string.Equals(functionalCurrency, targetCurrency, StringComparison.OrdinalIgnoreCase);
            var directRates = new List<ExchangeRate>();
            var inverseRateRecords = new List<ExchangeRate>();
            Func<DateTime, decimal> rateAt = _ => 1m;
            var selectedRatesByDate = new Dictionary<DateTime, SelectedExchangeRate>();
            if (!sameCurrency)
            {
                directRates = await _db.ExchangeRates.IgnoreQueryFilters()
                    .Where(r => r.CompanyId == company.Id && r.FromCurrency.ToUpper() == functionalCurrency &&
                        r.ToCurrency.ToUpper() == targetCurrency && r.RateDate < asOfExclusive && r.Rate > 0)
                    .ToListAsync(ct);
                inverseRateRecords = await _db.ExchangeRates.IgnoreQueryFilters()
                    .Where(r => r.CompanyId == company.Id && r.FromCurrency.ToUpper() == targetCurrency &&
                        r.ToCurrency.ToUpper() == functionalCurrency && r.RateDate < asOfExclusive && r.Rate > 0)
                    .ToListAsync(ct);
                if (directRates.Count == 0 && inverseRateRecords.Count == 0)
                    throw new InvalidOperationException($"Missing exchange rates to translate subsidiary {company.Name} from {functionalCurrency} to group currency {targetCurrency}.");

                rateAt = date =>
                {
                    var effectiveDate = date.Date;
                    if (!selectedRatesByDate.TryGetValue(effectiveDate, out var selected))
                    {
                        selected = ExchangeRateResolver.SelectEffectiveRate(directRates, inverseRateRecords, effectiveDate)
                            ?? throw new InvalidOperationException($"No {functionalCurrency}/{targetCurrency} exchange rate is available on or before {effectiveDate:yyyy-MM-dd} for subsidiary {company.Name}.");
                        selectedRatesByDate[effectiveDate] = selected;
                    }
                    return selected.IsInverse ? 1m / selected.Rate.Rate : selected.Rate.Rate;
                };
            }

            // A translation reserve may explain differences between exchange rates, never an
            // unbalanced functional-currency ledger. Reject source imbalance before translation.
            var functionalDifference = movements.Sum(m => m.BaseDebit - m.BaseCredit);
            if (functionalDifference != 0m)
                throw new InvalidOperationException(
                    $"Company {company.Name} has an unbalanced functional-currency trial balance ({functionalDifference}); " +
                    "correct the source ledger before consolidation. FX translation reserve cannot absorb a source imbalance.");

            var accountBalances = new Dictionary<Guid, decimal>();
            var movementGroups = movements.GroupBy(m => m.GlAccountId).ToDictionary(g => g.Key, g => g.ToList());
            foreach (var account in accounts)
            {
                if (!movementGroups.TryGetValue(account.Id, out var accountMovements))
                    continue;

                decimal translatedBalance;
                if (sameCurrency)
                {
                    translatedBalance = accountMovements.Sum(m => m.BaseDebit - m.BaseCredit);
                }
                else if (account.Type is GlAccountType.Asset or GlAccountType.Liability)
                {
                    var localBalance = accountMovements.Sum(m => m.BaseDebit - m.BaseCredit);
                    translatedBalance = localBalance * rateAt(asOfDate);
                }
                else
                {
                    // IAS 21 transaction-date rates for equity and profit-or-loss movements.
                    translatedBalance = accountMovements.Sum(m =>
                        (m.BaseDebit - m.BaseCredit) * rateAt(m.EntryDate));
                }
                accountBalances[account.Id] = translatedBalance;
            }

            var lines = new List<TrialBalanceLine>();
            foreach (var group in accounts.GroupBy(a => a.Code))
            {
                var signed = group.Where(a => accountBalances.ContainsKey(a.Id))
                    .Sum(a => accountBalances[a.Id]);
                if (signed == 0m) continue;
                var representative = group.First();
                // Account movements are already stored as debit-minus-credit in functional
                // currency. Preserve that sign when presenting debit/credit columns for every
                // account type; flipping credit-normal balances here reverses equity/liabilities.
                lines.Add(new TrialBalanceLine(representative.Code, representative.Name, representative.Type,
                    Math.Max(signed, 0m), Math.Max(-signed, 0m)));
            }

            var evidence = selectedRatesByDate.Select(selection =>
            {
                var selected = selection.Value;
                var appliedRate = selected.IsInverse ? 1m / selected.Rate.Rate : selected.Rate.Rate;
                return new ConsolidationRateEvidence(company.Id, company.Name, functionalCurrency, targetCurrency,
                    selection.Key, selected.Rate.RateDate.Date, selected.Rate.Rate, appliedRate,
                    selected.IsInverse, selected.Rate.IsManualOverride, selected.Rate.RateSource,
                    selected.Rate.SourceReference);
            }).OrderBy(x => x.EffectiveDate).ToList();

            return new TranslatedTrialBalance(lines, accountBalances, evidence);
        }

        /// <summary>Returns the signed functional-currency balance for one GL account, including
        /// both sides of a reversed journal so the original and reversal net to zero.</summary>
        private async Task<decimal> GetAccountBalanceAsync(Guid accountId, Guid companyId, DateTime asOfDate, CancellationToken ct)
        {
            var asOfExclusive = ReportingDates.EndExclusive(asOfDate);
            return await _db.JournalLines.IgnoreQueryFilters()
                .Where(l => l.GlAccountId == accountId && l.JournalEntry!.CompanyId == companyId &&
                    (l.JournalEntry.Status == JournalStatus.Posted || l.JournalEntry.Status == JournalStatus.Reversed) &&
                    l.JournalEntry.EntryDate < asOfExclusive)
                .SumAsync(l => l.BaseDebit - l.BaseCredit, ct);
        }

        /// <summary>
        /// Calculates the consolidation parent's effective ownership in a subsidiary by
        /// multiplying ownership percentages along the complete parent chain. Returns null
        /// when the subsidiary is outside the supplied group, the chain is cyclic/incomplete,
        /// or any required ownership percentage is unspecified or invalid.
        /// </summary>
        public static decimal? CalculateEffectiveGroupOwnershipPercentage(
            IEnumerable<Company> group, Guid parentCompanyId, Guid subsidiaryCompanyId)
        {
            var companies = group.ToDictionary(c => c.Id);
            if (!companies.ContainsKey(parentCompanyId) || !companies.ContainsKey(subsidiaryCompanyId))
                return null;
            if (parentCompanyId == subsidiaryCompanyId)
                return 1m;

            decimal effectiveOwnership = 1m;
            var current = companies[subsidiaryCompanyId];
            var visited = new HashSet<Guid>();
            while (current.Id != parentCompanyId)
            {
                if (!visited.Add(current.Id) ||
                    !current.OwnershipPercentage.HasValue ||
                    current.OwnershipPercentage.Value < 0m ||
                    current.OwnershipPercentage.Value > 100m ||
                    !current.ParentCompanyId.HasValue ||
                    !companies.TryGetValue(current.ParentCompanyId.Value, out var parent))
                    return null;

                effectiveOwnership *= current.OwnershipPercentage.Value / 100m;
                current = parent;
            }

            return effectiveOwnership;
        }

        /// <summary>Only exact reciprocal balances (within one cent) are eligible for elimination.</summary>
        public static bool AreReciprocalBalancesMatched(decimal left, decimal right, decimal tolerance = 0.01m) =>
            tolerance >= 0m && Math.Abs(left + right) <= tolerance;

        private async Task<decimal> GetNetEquityAsync(Guid companyId, DateTime asOfDate, CancellationToken ct)
        {
            var tb = await GetTrialBalanceIgnoringFiltersAsync(companyId, asOfDate, ct);
            return tb.Where(l => l.Type == GlAccountType.Equity).Sum(l => l.Credit - l.Debit);
        }

        /// <summary>Same computation as ReportingService.GetTrialBalanceAsync but safe to call for
        /// any entity in the group regardless of the current request's own tenant context.</summary>
        private async Task<List<TrialBalanceLine>> GetTrialBalanceIgnoringFiltersAsync(Guid companyId, DateTime asOfDate, CancellationToken ct)
        {
            // Inactive accounts are included: their historical balances still belong in the consolidation (audit finding 3).
            var asOfExclusive = ReportingDates.EndExclusive(asOfDate);
            var accounts = await _db.GlAccounts.IgnoreQueryFilters().Where(a => a.CompanyId == companyId).ToListAsync(ct);
            var movementsByAccount = await _db.JournalLines.IgnoreQueryFilters()
                .Where(l => l.JournalEntry!.CompanyId == companyId && (l.JournalEntry.Status == JournalStatus.Posted || l.JournalEntry.Status == JournalStatus.Reversed) && l.JournalEntry.EntryDate < asOfExclusive)
                .GroupBy(l => l.GlAccountId)
                .Select(g => new { AccountId = g.Key, Debit = g.Sum(x => x.BaseDebit), Credit = g.Sum(x => x.BaseCredit) })
                .ToListAsync(ct);
            var lookup = movementsByAccount.ToDictionary(m => m.AccountId, m => (m.Debit, m.Credit));

            var result = new List<TrialBalanceLine>();
            foreach (var acc in accounts.OrderBy(a => a.Code))
            {
                var (debit, credit) = lookup.TryGetValue(acc.Id, out var m) ? m : (0m, 0m);
                var isDebitNormal = acc.Type is GlAccountType.Asset or GlAccountType.Expense;
                var net = isDebitNormal ? debit - credit : credit - debit;
                if (net == 0 && debit == 0 && credit == 0) continue;
                result.Add(isDebitNormal
                    ? new TrialBalanceLine(acc.Code, acc.Name, acc.Type, Math.Max(net, 0), Math.Max(-net, 0))
                    : new TrialBalanceLine(acc.Code, acc.Name, acc.Type, Math.Max(-net, 0), Math.Max(net, 0)));
            }
            return result;
        }
    }
}
