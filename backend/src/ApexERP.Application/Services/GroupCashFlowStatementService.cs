using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services;

public sealed record GroupCashFlowLine(string Description, decimal Amount, Guid CompanyId);
public sealed record GroupCashFlowElimination(Guid FirstJournalEntryId, Guid SecondJournalEntryId, string Source, decimal FirstAmount, decimal SecondAmount);
public sealed record GroupCashFlowStatementResult(
    DateTime PeriodStart, DateTime PeriodEnd, string PresentationCurrency,
    IReadOnlyList<GroupCashFlowLine> OperatingActivities, decimal NetCashFromOperating,
    IReadOnlyList<GroupCashFlowLine> InvestingActivities, decimal NetCashFromInvesting,
    IReadOnlyList<GroupCashFlowLine> FinancingActivities, decimal NetCashFromFinancing,
    decimal UnclassifiedCashMovement, decimal NetIncreaseInCash,
    decimal CashAtStart, decimal CashAtEnd, decimal FxEffectOnCash, decimal ReconciliationDifference,
    IReadOnlyList<GroupCashFlowLine> NonCashInvestingAndFinancing,
    IReadOnlyList<string> ClassificationExceptions,
    IReadOnlyList<GroupCashFlowElimination> IntercompanyCashEliminations,
    IReadOnlyList<ConsolidationRateEvidence> RateEvidence);

/// <summary>
/// Group IAS 7 direct-method cash flow. Every cash movement is translated using the effective
/// functional-to-presentation-currency rate on the journal date. Opening and closing cash use
/// their respective balance-sheet-date rates. Matched internal settlements are removed only
/// where both linked cash journals exist and offset in presentation currency.
/// </summary>
public sealed class GroupCashFlowStatementService
{
    internal static bool JournalPairMatchesCounterparties(Guid firstCompanyId, Guid secondCompanyId,
        Guid expectedFirstCompanyId, Guid expectedSecondCompanyId) =>
        expectedFirstCompanyId != expectedSecondCompanyId &&
        firstCompanyId == expectedFirstCompanyId && secondCompanyId == expectedSecondCompanyId;

    internal static bool AreNonCashDisclosureCategoriesClassifiable(IEnumerable<CashFlowCategory> categories)
    {
        var values = categories.Distinct().ToArray();
        return values.Length > 0 && values.All(category =>
            category is CashFlowCategory.Investing or CashFlowCategory.Financing);
    }

    internal static bool IsUnclassifiedNonCashBalanceSheetMovement(
        GlAccountType accountType, CashFlowCategory cashFlowCategory) =>
        (accountType is GlAccountType.Asset or GlAccountType.Liability or GlAccountType.Equity) &&
        cashFlowCategory == CashFlowCategory.NotApplicable;

    internal static decimal CalculateNonCashInvestingFinancingAmount(
        IEnumerable<(CashFlowCategory? Category, decimal Debit, decimal Credit)> counterpartLines)
    {
        var relevant = counterpartLines.Where(x =>
            x.Category is CashFlowCategory.Investing or CashFlowCategory.Financing).ToList();
        return Math.Max(relevant.Sum(x => x.Debit), relevant.Sum(x => x.Credit));
    }

    internal static HashSet<Guid> ResolveKnownDepreciationJournalIds(
        IReadOnlyCollection<JournalEntry> journalRows,
        IReadOnlyCollection<Guid> depreciationSourceJournalIds,
        DateTime periodStart,
        DateTime periodEndExclusive)
    {
        var known = new HashSet<Guid>();
        foreach (var source in journalRows.Where(x => depreciationSourceJournalIds.Contains(x.Id)))
        {
            var siblings = journalRows.Where(x => x.CompanyId == source.CompanyId &&
                x.ReversalOfId == source.Id).ToList();
            if (source.Status == JournalStatus.Posted && siblings.Count == 0)
            {
                known.Add(source.Id);
                continue;
            }

            if (source.Status == JournalStatus.Reversed && siblings.Count == 1 &&
                ReconciliationService.JournalReversesExactly(source, siblings[0]))
            {
                known.Add(source.Id);
                if (siblings[0].EntryDate >= periodStart && siblings[0].EntryDate < periodEndExclusive)
                    known.Add(siblings[0].Id);
            }
        }

        return known;
    }

    private readonly ApexErpDbContext _db;
    private readonly ConsolidationService _consolidation;
    private readonly Ifrs18PresentationService? _ifrs18Presentation;
    private readonly ReportingFrameworkProfileService? _frameworkProfiles;
    private readonly FrameworkAccountingRuleService? _frameworkRules;

    public GroupCashFlowStatementService(
        ApexErpDbContext db,
        ConsolidationService consolidation,
        Ifrs18PresentationService? ifrs18Presentation = null,
        ReportingFrameworkProfileService? frameworkProfiles = null,
        FrameworkAccountingRuleService? frameworkRules = null)
    {
        _db = db;
        _consolidation = consolidation;
        _ifrs18Presentation = ifrs18Presentation;
        _frameworkProfiles = frameworkProfiles;
        _frameworkRules = frameworkRules;
    }

    private sealed record CashJournal(Guid Id, Guid CompanyId, DateTime Date, string EntryNo,
        decimal LocalCash, decimal GroupCash,
        IReadOnlyDictionary<CashFlowCategory, decimal> IncomeTaxCashMovements,
        IReadOnlyDictionary<CashFlowCategory, decimal> ActivityAmounts,
        bool ClassificationValid, string? ClassificationException,
        IReadOnlyList<CashFlowCategory> NonCashCategories, decimal NonCashAmount);

    public async Task<GroupCashFlowStatementResult> GetStatementAsync(
        Guid parentCompanyId, DateTime periodStart, DateTime periodEnd, CancellationToken ct = default)
    {
        if (parentCompanyId == Guid.Empty || periodStart == default || periodEnd == default ||
            periodStart.Date > periodEnd.Date || (periodEnd.Date - periodStart.Date).TotalDays > 3660)
            throw new ArgumentException("A valid group cash-flow reporting period is required.");

        // Reuse the authoritative group P&L gate for exact period alignment and group presentation currency.
        var income = await _consolidation.ConsolidateIncomeStatementAsync(parentCompanyId, periodStart, periodEnd, ct);
        var group = await _consolidation.GetGroupStructureAsync(parentCompanyId, ct);
        var companies = group.ToDictionary(x => x.Id);
        var companyIds = companies.Keys.ToList();
        var target = income.PresentationCurrency.Trim().ToUpperInvariant();
        using var crossTenant = _db.CrossTenantScope();
        var start = ReportingDates.StartInclusive(periodStart);
        var endExclusive = ReportingDates.EndExclusive(periodEnd);

        var accounts = await _db.GlAccounts.IgnoreQueryFilters()
            .Where(a => companyIds.Contains(a.CompanyId)).ToListAsync(ct);
        var accountsByCompany = accounts.GroupBy(account => account.CompanyId)
            .ToDictionary(grouping => grouping.Key, grouping => (IReadOnlyCollection<GlAccount>)grouping.ToList());
        var (reportingFrameworkCode, usesIfrs18) =
            await ResolveCashFlowFrameworkAsync(parentCompanyId, periodStart, ct);
        var presentations = new Dictionary<Guid, Ifrs18ProfitOrLossPresentation>();
        var ias7PoliciesByCompany = new Dictionary<Guid, IReadOnlyList<Ias7CashFlowPolicyRecord>>();
        var ifrs18PresentationService = _ifrs18Presentation;
        if (ifrs18PresentationService != null)
        {
            foreach (var companyId in companyIds)
            {
                if (usesIfrs18)
                    presentations[companyId] = await ifrs18PresentationService.GetPresentationAsync(
                        companyId, periodStart.Date, periodEnd.Date, ct);
                else if (reportingFrameworkCode is "IFRS" or "IFRS_FOR_SME" or "IPSAS_ACCRUAL" or "IPSAS_CASH")
                    ias7PoliciesByCompany[companyId] =
                        await ifrs18PresentationService.GetIas7CashFlowPoliciesAsync(companyId, ct);
            }
        }
        var cashFlowResolutions = new Dictionary<(Guid CompanyId, DateTime Date), CashFlowCategoryResolution>();
        var cashFlowClassificationExceptions = new List<string>();
        if (reportingFrameworkCode == "IPSAS_CASH")
            cashFlowClassificationExceptions.Add("IPSAS Cash Basis requires a statement of cash receipts and payments; the accrual indirect-method group statement is not an acceptable substitute.");
        CashFlowCategoryResolution ResolveCashFlowCategories(Guid companyId, DateTime date)
        {
            var key = (companyId, date.Date);
            if (!cashFlowResolutions.TryGetValue(key, out var resolution))
            {
                var companyAccounts = accountsByCompany.GetValueOrDefault(companyId) ?? Array.Empty<GlAccount>();
                var presentation = presentations.GetValueOrDefault(companyId);
                resolution = Ias7CashFlowCategoryResolver.Resolve(companyAccounts, date.Date, presentation,
                    requireIfrs18Profile: usesIfrs18 && presentation == null,
                    ias7Policies: ias7PoliciesByCompany.GetValueOrDefault(companyId),
                    reportingFrameworkCode: reportingFrameworkCode);
                cashFlowResolutions[key] = resolution;
                cashFlowClassificationExceptions.AddRange(resolution.Exceptions.Select(message =>
                    $"{companies[companyId].Name}: {message}"));
            }
            return resolution;
        }
        foreach (var account in accounts.Where(Ias7CashFlowCategoryResolver.IsInvalidCashAndCashEquivalentAccount))
            cashFlowClassificationExceptions.Add(
                $"{companies[account.CompanyId].Name}: GL account {account.Code} — {account.Name} is marked as a bank account or cash equivalent but is not an Asset account explicitly classified as cash and cash equivalents; excluded from IAS 7 group cash balances.");
        var cashAccountIds = accounts.Where(Ias7CashFlowCategoryResolver.IsCashAndCashEquivalentAccount)
            .Select(a => a.Id).ToHashSet();
        if (cashAccountIds.Count == 0)
            throw new InvalidOperationException("The group has no bank or cash-and-cash-equivalents GL accounts.");

        foreach (var companyId in companyIds)
            await ReconciliationService.EnsureCashJournalReversalEvidenceAsync(
                _db.JournalEntries.IgnoreQueryFilters(),
                _db.JournalLines.IgnoreQueryFilters(),
                _db.GlAccounts.IgnoreQueryFilters(),
                companyId, cashAccountIds, endExclusive, ct, "IAS 7 group cash-flow statement");

        var incomeTaxMovementsByJournal = new Dictionary<(Guid CompanyId, Guid JournalId), List<IncomeTaxCashFlowMovement>>();
        var incomeTaxControlLineCategories = new Dictionary<(Guid CompanyId, Guid LineId), CashFlowCategory>();
        if (_frameworkRules != null)
        {
            foreach (var companyId in companyIds)
            {
                try
                {
                    var evidence = await GroupFinancialStatementPackService.ResolvePublishedIncomeTaxCashFlowEvidenceAsync(
                        _db, _frameworkRules, companyId, periodStart.Date, periodEnd.Date, ct,
                        parentCompanyId, reportingFrameworkCode);
                    foreach (var movement in evidence.Movements)
                    {
                        var key = (movement.CompanyId, movement.JournalEntryId);
                        if (!incomeTaxMovementsByJournal.TryGetValue(key, out var items))
                            incomeTaxMovementsByJournal[key] = items = new List<IncomeTaxCashFlowMovement>();
                        items.Add(movement);
                        if (!incomeTaxControlLineCategories.TryAdd(
                                (movement.CompanyId, movement.TaxControlLineId), movement.ActivityCategory))
                            throw new InvalidOperationException("A group tax-control journal line is mapped to more than one cash-flow activity.");
                    }
                }
                catch (InvalidOperationException ex)
                {
                    if (reportingFrameworkCode is "IFRS" or "IFRS_FOR_SME" or "US_GAAP" or "IPSAS_ACCRUAL" or "IPSAS_CASH")
                        cashFlowClassificationExceptions.Add(
                            $"{companies[companyId].Name}: published income-tax cash-flow evidence is incomplete: {ex.Message}");
                }
                catch (System.Text.Json.JsonException)
                {
                    if (reportingFrameworkCode is "IFRS" or "IFRS_FOR_SME" or "US_GAAP" or "IPSAS_ACCRUAL" or "IPSAS_CASH")
                        cashFlowClassificationExceptions.Add(
                            $"{companies[companyId].Name}: published income-tax source register contains an invalid schedule payload.");
                }
            }
        }
        else if (reportingFrameworkCode is "IFRS" or "IFRS_FOR_SME" or "US_GAAP" or "IPSAS_ACCRUAL" or "IPSAS_CASH")
        {
            cashFlowClassificationExceptions.Add(
                "Published income-tax source-register access is required for the selected framework's group cash-flow reporting.");
        }
        if (string.IsNullOrWhiteSpace(reportingFrameworkCode))
            cashFlowClassificationExceptions.Add("An explicitly selected reporting framework is required for group cash-flow reporting.");

        var foreignIds = group.Where(c => !string.Equals(c.FunctionalCurrency.Trim(), target,
            StringComparison.OrdinalIgnoreCase)).Select(c => c.Id).ToList();
        var rates = foreignIds.Count == 0 ? new List<ExchangeRate>() :
            await _db.ExchangeRates.IgnoreQueryFilters()
                .Where(r => foreignIds.Contains(r.CompanyId) && r.RateDate < endExclusive && r.Rate > 0)
                .ToListAsync(ct);
        var chosenRates = new Dictionary<(Guid CompanyId, DateTime Date), SelectedExchangeRate>();
        var rateEvidence = new List<ConsolidationRateEvidence>();

        decimal RateAt(Guid companyId, DateTime date)
        {
            var company = companies[companyId];
            var from = company.FunctionalCurrency.Trim().ToUpperInvariant();
            if (from == target) return 1m;
            var key = (companyId, date.Date);
            if (!chosenRates.TryGetValue(key, out var chosen))
            {
                var candidates = rates.Where(x => x.CompanyId == companyId).ToList();
                var direct = candidates.Where(x => x.FromCurrency.Equals(from, StringComparison.OrdinalIgnoreCase) &&
                    x.ToCurrency.Equals(target, StringComparison.OrdinalIgnoreCase)).ToList();
                var inverse = candidates.Where(x => x.FromCurrency.Equals(target, StringComparison.OrdinalIgnoreCase) &&
                    x.ToCurrency.Equals(from, StringComparison.OrdinalIgnoreCase)).ToList();
                chosen = ExchangeRateResolver.SelectEffectiveRate(direct, inverse, date.Date)
                    ?? throw new InvalidOperationException($"Missing {from}/{target} rate for {company.Name} on or before {date:yyyy-MM-dd}.");
                chosenRates[key] = chosen;
                rateEvidence.Add(new ConsolidationRateEvidence(companyId, company.Name, from, target,
                    date.Date, chosen.Rate.RateDate.Date, chosen.Rate.Rate,
                    chosen.IsInverse ? 1m / chosen.Rate.Rate : chosen.Rate.Rate,
                    chosen.IsInverse, chosen.Rate.IsManualOverride, chosen.Rate.RateSource, chosen.Rate.SourceReference));
            }
            return chosen.IsInverse ? 1m / chosen.Rate.Rate : chosen.Rate.Rate;
        }

        async Task<decimal> CashBalanceAtAsync(DateTime exclusiveDate)
        {
            var balances = await (
                from line in _db.JournalLines.IgnoreQueryFilters()
                join journal in _db.JournalEntries.IgnoreQueryFilters() on line.JournalEntryId equals journal.Id
                where cashAccountIds.Contains(line.GlAccountId) && companyIds.Contains(journal.CompanyId) &&
                    (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                    journal.EntryDate < exclusiveDate
                group line by journal.CompanyId into g
                select new { CompanyId = g.Key, Balance = g.Sum(x => x.BaseDebit - x.BaseCredit) }
            ).ToListAsync(ct);
            var effectiveDate = exclusiveDate.AddDays(-1).Date;
            return balances.Sum(x => x.Balance * RateAt(x.CompanyId, effectiveDate));
        }

        var cashAtStart = await CashBalanceAtAsync(start);
        var cashAtEnd = await CashBalanceAtAsync(endExclusive);
        // Match entity reporting's treatment of non-cash balance-sheet movements:
        // depreciation and impairment are known non-cash sources; other unclassified
        // asset/liability/equity movements must not disappear from the group statement.
        var depreciationSourceIds = _db.JournalEntries.IgnoreQueryFilters()
            .Where(j => companyIds.Contains(j.CompanyId) && j.Status == JournalStatus.Posted &&
                j.ReversalOfId.HasValue && j.EntryDate >= start && j.EntryDate < endExclusive)
            .Select(j => j.ReversalOfId!.Value);
        var depreciationEntryJournalIds = await (
            from entry in _db.DepreciationEntries.IgnoreQueryFilters()
            join journal in _db.JournalEntries.IgnoreQueryFilters() on entry.JournalEntryId!.Value equals journal.Id
            where entry.JournalEntryId.HasValue && companyIds.Contains(entry.CompanyId) && journal.CompanyId == entry.CompanyId &&
                journal.Source == JournalSource.Assets &&
                (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                journal.EntryDate.Date == entry.PeriodDate.Date &&
                ((entry.PeriodDate >= start && entry.PeriodDate < endExclusive) ||
                 depreciationSourceIds.Contains(entry.JournalEntryId!.Value))
            select entry.JournalEntryId!.Value).Distinct().ToListAsync(ct);
        var knownDepreciationJournalIds = new HashSet<Guid>();
        if (depreciationEntryJournalIds.Count > 0)
        {
            // Resolve each source and every direct reversal sibling together. A Posted
            // pointer alone is not sufficient: cash-flow history must use the same exact
            // line, currency, carrying-value, dimension and chronology validator as the
            // ledger, tax, settlement and reconciliation paths.
            var depreciationJournalRows = await _db.JournalEntries.IgnoreQueryFilters()
                .AsNoTracking().Include(j => j.Lines)
                .Where(j => companyIds.Contains(j.CompanyId) &&
                    (depreciationEntryJournalIds.Contains(j.Id) ||
                     (j.ReversalOfId.HasValue && depreciationEntryJournalIds.Contains(j.ReversalOfId.Value))))
                .ToListAsync(ct);
            knownDepreciationJournalIds = ResolveKnownDepreciationJournalIds(
                depreciationJournalRows, depreciationEntryJournalIds, start, endExclusive);
        }

        var rows = await (
            from line in _db.JournalLines.IgnoreQueryFilters()
            join journal in _db.JournalEntries.IgnoreQueryFilters() on line.JournalEntryId equals journal.Id
            join account in _db.GlAccounts.IgnoreQueryFilters() on line.GlAccountId equals account.Id
            where companyIds.Contains(journal.CompanyId) && account.CompanyId == journal.CompanyId &&
                (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                journal.Source != JournalSource.YearEnd && journal.Source != JournalSource.FxRevaluation &&
                journal.EntryDate >= start && journal.EntryDate < endExclusive
            select new { JournalId = journal.Id, LineId = line.Id, journal.CompanyId, journal.EntryDate, journal.EntryNo,
                JournalSource = journal.Source, line.GlAccountId, AccountType = account.Type,
                account.CashFlowCategory, line.BaseDebit, line.BaseCredit }
        ).ToListAsync(ct);

        var intercompany = await _db.IntercompanyTransactions.IgnoreQueryFilters()
            .Where(x => companyIds.Contains(x.FromCompanyId) && companyIds.Contains(x.ToCompanyId) &&
                x.TransactionDate >= start && x.TransactionDate < endExclusive).ToListAsync(ct);
        var journalRowsById = rows.GroupBy(x => x.JournalId)
            .ToDictionary(group => group.Key, group => group.ToList());
        // Matched, balanced, non-cash source/mirror journals are eliminated in the group
        // consolidation and do not create a cash-flow movement. Do not flag their internal
        // receivable/payable counterparts as unexplained non-cash movements.
        var matchedNonCashIntercompanyJournalIds = intercompany
            .Where(x => x.Status == IntercompanyStatus.Matched &&
                x.SourceJournalEntryId.HasValue && x.MirrorJournalEntryId.HasValue &&
                x.FromCompanyId != x.ToCompanyId)
            .Where(x =>
            {
                if (!journalRowsById.TryGetValue(x.SourceJournalEntryId!.Value, out var sourceRows) ||
                    !journalRowsById.TryGetValue(x.MirrorJournalEntryId!.Value, out var mirrorRows) ||
                    sourceRows.Any(row => row.CompanyId != x.FromCompanyId || cashAccountIds.Contains(row.GlAccountId)) ||
                    mirrorRows.Any(row => row.CompanyId != x.ToCompanyId || cashAccountIds.Contains(row.GlAccountId)))
                    return false;
                return Math.Abs(sourceRows.Sum(row => row.BaseDebit) - sourceRows.Sum(row => row.BaseCredit)) <= 0.01m &&
                    Math.Abs(mirrorRows.Sum(row => row.BaseDebit) - mirrorRows.Sum(row => row.BaseCredit)) <= 0.01m;
            })
            .SelectMany(x => new[] { x.SourceJournalEntryId!.Value, x.MirrorJournalEntryId!.Value })
            .ToHashSet();

        var unclassifiedNonCashExceptions = new List<string>();
        var journals = new Dictionary<Guid, CashJournal>();
        foreach (var journal in rows.GroupBy(x => new { x.JournalId, x.CompanyId, x.EntryDate, x.EntryNo }))
        {
            var cash = journal.Where(x => cashAccountIds.Contains(x.GlAccountId)).Sum(x => x.BaseDebit - x.BaseCredit);
            var resolution = ResolveCashFlowCategories(journal.Key.CompanyId, journal.Key.EntryDate);
            var taxMovements = incomeTaxMovementsByJournal.GetValueOrDefault(
                (journal.Key.CompanyId, journal.Key.JournalId)) ?? new List<IncomeTaxCashFlowMovement>();
            var incomeTaxCashMovements = taxMovements.GroupBy(x => x.ActivityCategory)
                .ToDictionary(grouping => grouping.Key, grouping => grouping.Sum(x => x.CashMovement));
            var counterpart = journal.Where(x => !cashAccountIds.Contains(x.GlAccountId))
                .Select(x => new
                {
                    Row = x,
                    Category = incomeTaxControlLineCategories.TryGetValue((journal.Key.CompanyId, x.LineId), out var taxActivity)
                        ? taxActivity
                        : resolution.Categories.TryGetValue(x.GlAccountId, out var category)
                            ? category : x.CashFlowCategory
                }).ToList();
            var allocation = CashFlowActivityAllocationService.Resolve(counterpart.Select(x =>
                ((CashFlowCategory?)x.Category, x.Row.BaseDebit, x.Row.BaseCredit)), cash);
            var nonCash = CalculateNonCashInvestingFinancingAmount(counterpart.Select(x =>
                ((CashFlowCategory?)x.Category, x.Row.BaseDebit, x.Row.BaseCredit)));
            if (cash == 0m && nonCash == 0m &&
                counterpart.Any(x => IsUnclassifiedNonCashBalanceSheetMovement(x.Row.AccountType, x.Category)) &&
                journal.First().JournalSource != JournalSource.Impairment &&
                !knownDepreciationJournalIds.Contains(journal.Key.JournalId) &&
                !matchedNonCashIntercompanyJournalIds.Contains(journal.Key.JournalId))
            {
                unclassifiedNonCashExceptions.Add(
                    $"Journal {journal.Key.EntryNo} contains non-cash balance-sheet movements without an explicit cash-flow classification or recognised non-cash source.");
            }
            if (cash != 0m || nonCash != 0m || incomeTaxCashMovements.Values.Any(amount => amount != 0m))
                journals[journal.Key.JournalId] = new CashJournal(journal.Key.JournalId, journal.Key.CompanyId,
                    journal.Key.EntryDate, journal.Key.EntryNo, cash,
                    cash * RateAt(journal.Key.CompanyId, journal.Key.EntryDate), incomeTaxCashMovements,
                    allocation.Amounts, allocation.IsValid, allocation.Exception,
                    counterpart.Select(x => x.Category).Distinct().ToArray(), nonCash);
        }

        var exceptions = new List<string>(unclassifiedNonCashExceptions.Concat(cashFlowClassificationExceptions)
            .Distinct(StringComparer.Ordinal));
        var eliminations = new List<GroupCashFlowElimination>();
        var eliminated = new HashSet<Guid>();
        var eliminatedPairs = new HashSet<(Guid First, Guid Second)>();
        void TryEliminate(Guid? firstId, Guid? secondId, string source,
            Guid? expectedFirstCompanyId = null, Guid? expectedSecondCompanyId = null)
        {
            if (!firstId.HasValue || !secondId.HasValue)
            {
                if (firstId.HasValue || secondId.HasValue)
                    exceptions.Add($"{source}: incomplete journal pair; neither side was eliminated.");
                return;
            }
            var hasFirst = journals.TryGetValue(firstId.Value, out var first);
            var hasSecond = journals.TryGetValue(secondId.Value, out var second);
            if (!hasFirst && !hasSecond) return; // Non-cash source/mirror journals do not affect IAS 7.
            if (!hasFirst || !hasSecond || first!.LocalCash == 0m || second!.LocalCash == 0m)
            {
                exceptions.Add($"{source}: only one linked journal contains cash; neither side was eliminated.");
                return;
            }
            if (expectedFirstCompanyId.HasValue && expectedSecondCompanyId.HasValue &&
                !JournalPairMatchesCounterparties(first.CompanyId, second.CompanyId,
                    expectedFirstCompanyId.Value, expectedSecondCompanyId.Value))
            {
                exceptions.Add($"{source}: linked cash journals do not belong to the transaction's stated from/to companies; neither side was eliminated.");
                return;
            }
            if (Math.Abs(first.GroupCash + second.GroupCash) > 0.01m)
            {
                exceptions.Add($"{source}: linked cash movements do not offset in presentation currency; neither side was eliminated.");
                return;
            }
            // A settled intercompany transaction may also be represented by its netting batch.
            // Suppress only the exact same unordered journal pair; any partial overlap remains
            // an exception so a journal cannot be silently consumed by two different settlements.
            var pair = firstId.Value.CompareTo(secondId.Value) < 0
                ? (First: firstId.Value, Second: secondId.Value)
                : (First: secondId.Value, Second: firstId.Value);
            if (eliminatedPairs.Contains(pair)) return;
            if (eliminated.Contains(firstId.Value) || eliminated.Contains(secondId.Value))
            {
                exceptions.Add($"{source}: a journal is assigned to more than one distinct elimination pair.");
                return;
            }
            eliminated.Add(firstId.Value);
            eliminated.Add(secondId.Value);
            eliminatedPairs.Add(pair);
            eliminations.Add(new GroupCashFlowElimination(firstId.Value, secondId.Value, source,
                first.GroupCash, second.GroupCash));
        }

        foreach (var item in intercompany.Where(x => x.Status == IntercompanyStatus.Matched))
            TryEliminate(item.SourceJournalEntryId, item.MirrorJournalEntryId,
                $"Intercompany transaction {item.Id}", item.FromCompanyId, item.ToCompanyId);
        foreach (var item in intercompany.Where(x => x.Status != IntercompanyStatus.Matched &&
            (x.SourceJournalEntryId.HasValue || x.MirrorJournalEntryId.HasValue)))
            exceptions.Add($"Intercompany transaction {item.Id} is unmatched; automatic cash-flow elimination was not attempted.");

        var batches = await _db.NettingBatches.IgnoreQueryFilters()
            .Where(x => companyIds.Contains(x.CompanyAId) && companyIds.Contains(x.CompanyBId) &&
                x.BatchDate >= start && x.BatchDate < endExclusive &&
                x.SettlementJournalEntryIdPayer.HasValue && x.SettlementJournalEntryIdPayee.HasValue)
            .ToListAsync(ct);
        foreach (var batch in batches)
        {
            var expectedPayeeCompanyId = batch.PayerCompanyId == batch.CompanyAId
                ? batch.CompanyBId : batch.CompanyAId;
            TryEliminate(batch.SettlementJournalEntryIdPayer, batch.SettlementJournalEntryIdPayee,
                $"Netting batch {batch.Id}", batch.PayerCompanyId, expectedPayeeCompanyId);
        }

        var operating = new List<GroupCashFlowLine>();
        var investing = new List<GroupCashFlowLine>();
        var financing = new List<GroupCashFlowLine>();
        var nonCashLines = new List<GroupCashFlowLine>();
        decimal unclassified = 0m, allCashMovements = 0m;
        foreach (var item in journals.Values.Where(x => !eliminated.Contains(x.Id)))
        {
            if (item.LocalCash == 0m && item.IncomeTaxCashMovements.Count == 0)
            {
                if (item.NonCashAmount != 0m)
                {
                    nonCashLines.Add(new GroupCashFlowLine($"Non-cash investing/financing — {item.EntryNo}",
                        item.NonCashAmount * RateAt(item.CompanyId, item.Date), item.CompanyId));
                    if (!AreNonCashDisclosureCategoriesClassifiable(item.NonCashCategories))
                        exceptions.Add($"Journal {item.EntryNo} contains non-cash investing/financing movements with an operating or unclassified counterpart.");
                }
                continue;
            }
            if (item.LocalCash == 0m && item.NonCashAmount != 0m)
            {
                nonCashLines.Add(new GroupCashFlowLine($"Non-cash investing/financing — {item.EntryNo}",
                    item.NonCashAmount * RateAt(item.CompanyId, item.Date), item.CompanyId));
                if (!AreNonCashDisclosureCategoriesClassifiable(item.NonCashCategories))
                    exceptions.Add($"Journal {item.EntryNo} contains non-cash investing/financing movements with an operating or unclassified counterpart.");
            }

            allCashMovements += item.GroupCash;
            if (!item.ClassificationValid)
            {
                unclassified += item.GroupCash;
                exceptions.Add($"Journal {item.EntryNo} has cash movement that cannot be allocated: {item.ClassificationException}");
                continue;
            }

            var activityAmounts = item.ActivityAmounts.ToDictionary(x => x.Key, x => x.Value);
            foreach (var taxMovement in item.IncomeTaxCashMovements.Where(x => x.Value != 0m))
            {
                activityAmounts[taxMovement.Key] =
                    activityAmounts.GetValueOrDefault(taxMovement.Key) - taxMovement.Value;
                var taxLine = new GroupCashFlowLine(
                    $"Income taxes paid/(refunded) — {item.EntryNo}",
                    taxMovement.Value * RateAt(item.CompanyId, item.Date), item.CompanyId);
                if (taxMovement.Key == CashFlowCategory.Operating) operating.Add(taxLine);
                else if (taxMovement.Key == CashFlowCategory.Investing) investing.Add(taxLine);
                else if (taxMovement.Key == CashFlowCategory.Financing) financing.Add(taxLine);
            }
            foreach (var activity in activityAmounts.Where(x => x.Value != 0m))
            {
                var groupAmount = activity.Value * RateAt(item.CompanyId, item.Date);
                var line = new GroupCashFlowLine(item.EntryNo, groupAmount, item.CompanyId);
                if (activity.Key == CashFlowCategory.Operating) operating.Add(line);
                else if (activity.Key == CashFlowCategory.Investing) investing.Add(line);
                else if (activity.Key == CashFlowCategory.Financing) financing.Add(line);
            }
        }

        var operatingTotal = operating.Sum(x => x.Amount);
        var investingTotal = investing.Sum(x => x.Amount);
        var financingTotal = financing.Sum(x => x.Amount);
        var netIncrease = operatingTotal + investingTotal + financingTotal + unclassified;
        // The residual isolates IAS 7's exchange-rate effect after every known cash transaction
        // has been translated at its transaction-date rate. Unclassified cash is shown separately.
        var fxEffect = cashAtEnd - cashAtStart - allCashMovements;
        var difference = JournalValidator.Round(cashAtEnd - cashAtStart - netIncrease - fxEffect);

        return new GroupCashFlowStatementResult(periodStart.Date, periodEnd.Date, target,
            operating, operatingTotal, investing, investingTotal, financing, financingTotal,
            unclassified, netIncrease, cashAtStart, cashAtEnd, fxEffect, difference,
            nonCashLines, exceptions, eliminations,
            rateEvidence.OrderBy(x => x.CompanyName).ThenBy(x => x.EffectiveDate).ToArray());
    }
    private async Task<(string? FrameworkCode, bool UsesIfrs18)> ResolveCashFlowFrameworkAsync(
        Guid parentCompanyId, DateTime periodStart, CancellationToken ct)
    {
        // Resolve framework identity independently from IFRS 18 applicability so a US GAAP
        // group cannot inherit IAS 7 classification elections.
        var jurisdiction = await _db.TenantJurisdictions
            .Where(x => x.CompanyId == parentCompanyId)
            .OrderByDescending(x => x.IsPrimary)
            .ThenBy(x => x.CountryCode)
            .Select(x => new { x.CountryCode, x.ReportingFramework })
            .FirstOrDefaultAsync(ct);
        var frameworkCode = string.IsNullOrWhiteSpace(jurisdiction?.ReportingFramework)
            ? null
            : jurisdiction.ReportingFramework.Trim().ToUpperInvariant();
        if (frameworkCode != "IFRS") return (frameworkCode, false);
        if (periodStart.Date >= new DateTime(2027, 1, 1)) return (frameworkCode, true);
        if (string.IsNullOrWhiteSpace(jurisdiction!.CountryCode) || _frameworkProfiles == null)
            return (frameworkCode, false);

        var effectiveStandards = await _frameworkProfiles.GetEffectiveStandardsAsync(
            parentCompanyId, jurisdiction.CountryCode, "IFRS", periodStart.Date, ct);
        return (frameworkCode, effectiveStandards.Any(x =>
            string.Equals(x.Code.Replace(" ", string.Empty), "IFRS18", StringComparison.OrdinalIgnoreCase)));
    }

}
