using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services;

public sealed record GroupEquityAttribution(
    decimal OpeningOwnersEquity, decimal ProfitAttributableToOwners, decimal ClosingOwnersEquity,
    decimal OpeningNonControllingInterest, decimal ProfitAttributableToNonControllingInterests,
    decimal ClosingNonControllingInterest, decimal ForeignCurrencyTranslationReserveAttributableToOwners,
    decimal ForeignCurrencyTranslationReserveAttributableToNci, decimal ParentOwnerDistributions,
    decimal NonControllingInterestDistributions, decimal OtherOwnersMovement, decimal OtherNciMovement);
public sealed record GroupEquityMovementLine(string Description, decimal Amount);
public sealed record GroupDividendDisclosure(
    Guid CompanyId, DateTime DeclarationDate, decimal Amount, string Currency,
    DividendRecipientClassification RecipientClassification, Guid? RecipientCompanyId, string? RecipientCompanyName,
    decimal? PresentationAmount, decimal? AppliedRate, DateTime? RateDate, string? RateSource,
    string? RateReference, bool EliminatedInConsolidation);
public sealed record GroupChangesInEquityResult(
    DateTime PeriodStart, DateTime PeriodEnd, string PresentationCurrency,
    decimal OpeningTotalEquity, decimal GroupProfitForPeriod, decimal ForeignCurrencyTranslationReserveMovement,
    decimal ShareCapitalMovement, decimal ParentOwnerDistributions, decimal NonControllingInterestDistributions,
    decimal IntraGroupDistributionsEliminated, decimal OtherEquityMovements, decimal ClosingTotalEquity,
    GroupEquityAttribution OwnershipAttribution, IReadOnlyList<GroupEquityMovementLine> Movements,
    IReadOnlyList<GroupDividendDisclosure> DividendDeclarations,
    bool IsReconciled, decimal ReconciliationDifference, IReadOnlyList<string> ReviewExceptions);

public sealed record GroupEntityNotesDisclosure(
    Guid CompanyId, string CompanyName, string FunctionalCurrency, NotesToFinancialStatementsResult Notes);
public sealed record GroupIntercompanyDisclosure(
    Guid TransactionId, DateTime TransactionDate, string FromCompany, string ToCompany,
    decimal Amount, string Currency, string Status);
public sealed record GroupNotesDisclosureResult(
    string PresentationCurrency, IReadOnlyList<GroupEntityNotesDisclosure> EntitySchedules,
    IReadOnlyList<GroupIntercompanyDisclosure> IntraGroupTransactions,
    IReadOnlyList<string> ConsolidationDisclosures, bool AmountsTranslatedToPresentationCurrency);

public sealed record GroupStatementReconciliationResult(
    bool StatementOfFinancialPositionBalanced, bool CashFlowReconciled, bool CashFlowTiesToPosition,
    bool ChangesInEquityReconciled, bool EquityTiesToPosition, bool ProfitAttributionReconciled,
    decimal CashFlowDifference, decimal CashToPositionDifference,
    decimal EquityDifference, decimal EquityToPositionDifference, decimal ProfitAttributionDifference,
    bool IsNumericallyReconciled, bool IsComplete);

public sealed record GroupFinancialStatementPackResult(
    Guid ParentCompanyId, DateTime PeriodStart, DateTime PeriodEnd, string PresentationCurrency,
    ConsolidatedStatementOfFinancialPosition StatementOfFinancialPosition,
    ConsolidatedIncomeStatementResult IncomeStatement,
    GroupCashFlowStatementResult CashFlowStatement,
    GroupChangesInEquityResult ChangesInEquity,
    GroupNotesDisclosureResult Notes,
    GroupStatementReconciliationResult Reconciliation,
    IReadOnlyList<string> CompletionLimitations);

/// <summary>
/// Assembles the five group-level financial statement components. Primary statements use the
/// existing tenant-scoped consolidation engine. Notes remain separated by legal entity and
/// functional currency until their source schedules carry sufficient dates for safe translation.
/// </summary>
public sealed class GroupFinancialStatementPackService
{
    private readonly ApexErpDbContext _db;
    private readonly ConsolidationService _consolidation;
    private readonly GroupCashFlowStatementService _cashFlow;
    private readonly NotesToFinancialStatementsService _notes;

    public GroupFinancialStatementPackService(
        ApexErpDbContext db, ConsolidationService consolidation,
        GroupCashFlowStatementService cashFlow, NotesToFinancialStatementsService notes)
    {
        _db = db;
        _consolidation = consolidation;
        _cashFlow = cashFlow;
        _notes = notes;
    }

    public async Task<GroupFinancialStatementPackResult> GetStatementPackAsync(
        Guid parentCompanyId, DateTime periodStart, DateTime periodEnd, CancellationToken ct = default)
    {
        if (parentCompanyId == Guid.Empty || periodStart == default || periodEnd == default ||
            periodStart.Date > periodEnd.Date || (periodEnd.Date - periodStart.Date).TotalDays > 3660)
            throw new ArgumentException("A valid group statement-pack period of no more than ten years is required.");

        var income = await _consolidation.ConsolidateIncomeStatementAsync(parentCompanyId, periodStart, periodEnd, ct);
        var closing = await _consolidation.ConsolidateAsync(parentCompanyId, periodEnd, ct);
        var opening = await _consolidation.ConsolidateAtDateAsync(parentCompanyId, periodStart.Date.AddDays(-1), ct);
        var cashFlow = await _cashFlow.GetStatementAsync(parentCompanyId, periodStart, periodEnd, ct);
        var equity = await BuildChangesInEquityAsync(periodStart, periodEnd, opening, closing, income, ct);
        var notes = await BuildGroupNotesAsync(parentCompanyId, periodStart, periodEnd,
            closing.GroupPresentationCurrency, ct);

        // Compare against the same translated, company-specific cash-account population used
        // by consolidation. Matching on chart code alone is unsafe because legal entities may
        // legitimately reuse a code for a non-cash account.
        var statementCash = closing.ConsolidatedCashAndCashEquivalents;

        var cashDifference = Math.Round(cashFlow.ReconciliationDifference, 6);
        var cashToPositionDifference = Math.Round(cashFlow.CashAtEnd - statementCash, 6);
        var equityDifference = Math.Round(equity.ReconciliationDifference, 6);
        var closingEquity = closing.TotalGroupEquity + closing.TotalNonControllingInterest;
        var equityToPositionDifference = Math.Round(equity.ClosingTotalEquity - closingEquity, 6);
        var profitDifference = Math.Round(income.NetProfit -
            income.ProfitAttributableToOwners - income.NonControllingInterestShare, 6);

        var positionBalanced = closing.StatementOfFinancialPosition.IsBalanced;
        var cashBalanced = cashDifference == 0m;
        var cashTies = cashToPositionDifference == 0m;
        var equityBalanced = equityDifference == 0m;
        var equityTies = equityToPositionDifference == 0m;
        var profitBalanced = profitDifference == 0m;
        var numerical = positionBalanced && cashBalanced && cashTies && equityBalanced && equityTies && profitBalanced;

        var limitations = new List<string>();
        if (!notes.AmountsTranslatedToPresentationCurrency)
            limitations.Add("Notes are retained as legal-entity schedules in each functional currency. PPE, inventory, ageing and qualitative disclosure source models do not yet carry sufficient transaction-date/closing-rate metadata for defensible group-currency aggregation.");
        if (cashFlow.ClassificationExceptions.Count > 0)
            limitations.Add("Resolve all cash-flow classification exceptions before the group cash-flow statement is approved.");
        if (income.Exceptions.Count > 0 || closing.IntercompanyExceptions.Count > 0)
            limitations.Add("Resolve unmatched, orphaned or non-reciprocal intercompany exceptions before the group statements are approved.");
        if (equity.ReviewExceptions.Count > 0)
            limitations.AddRange(equity.ReviewExceptions);
        if (cashFlow.IntercompanyCashEliminations.Count == 0)
            limitations.Add("No matched internal cash-settlement pair was identified in the period; this does not establish that no intercompany cash activity occurred.");

        var complete = numerical && notes.AmountsTranslatedToPresentationCurrency &&
            cashFlow.ClassificationExceptions.Count == 0 && income.Exceptions.Count == 0 &&
            closing.IntercompanyExceptions.Count == 0 && equity.ReviewExceptions.Count == 0;
        var reconciliation = new GroupStatementReconciliationResult(
            positionBalanced, cashBalanced, cashTies, equityBalanced, equityTies, profitBalanced,
            cashDifference, cashToPositionDifference, equityDifference, equityToPositionDifference,
            profitDifference, numerical, complete);

        return new GroupFinancialStatementPackResult(parentCompanyId, periodStart.Date, periodEnd.Date,
            closing.GroupPresentationCurrency, closing.StatementOfFinancialPosition, income,
            cashFlow, equity, notes, reconciliation, limitations);
    }

    private async Task<GroupChangesInEquityResult> BuildChangesInEquityAsync(
        DateTime periodStart, DateTime periodEnd, ConsolidationResult opening, ConsolidationResult closing,
        ConsolidatedIncomeStatementResult income, CancellationToken ct)
    {
        var openingOwners = opening.TotalGroupEquity;
        var closingOwners = closing.TotalGroupEquity;
        var openingNci = opening.TotalNonControllingInterest;
        var closingNci = closing.TotalNonControllingInterest;
        var openingTotal = openingOwners + openingNci;
        var closingTotal = closingOwners + closingNci;
        static decimal Cta(ConsolidationResult value) =>
            -value.Lines.Where(x => x.Code == "FX-CTA").Sum(x => x.ConsolidatedAmount);
        var ctaMovement = Cta(closing) - Cta(opening);
        // Establish the tenant-scoped group allow-list before opening cross-company reads.
        var group = await _consolidation.GetGroupStructureAsync(closing.ParentCompanyId, ct);

        using var crossTenant = _db.CrossTenantScope();
        var parentShareCapitalIds = await _db.GlAccounts.IgnoreQueryFilters()
            .Where(a => a.CompanyId == closing.ParentCompanyId && a.Type == GlAccountType.Equity &&
                a.Name.Contains("Share Capital"))
            .Select(a => a.Id).ToListAsync(ct);
        var endExclusive = ReportingDates.EndExclusive(periodEnd);
        var shareCapitalMovement = parentShareCapitalIds.Count == 0 ? 0m :
            await _db.JournalLines.IgnoreQueryFilters()
                .Where(l => parentShareCapitalIds.Contains(l.GlAccountId) &&
                    l.JournalEntry!.CompanyId == closing.ParentCompanyId &&
                    (l.JournalEntry.Status == JournalStatus.Posted || l.JournalEntry.Status == JournalStatus.Reversed) &&
                    l.JournalEntry.EntryDate >= ReportingDates.StartInclusive(periodStart) &&
                    l.JournalEntry.EntryDate < endExclusive)
                .SumAsync(l => l.BaseCredit - l.BaseDebit, ct);

        var groupIds = closing.SubsidiaryCompanyIds.Append(closing.ParentCompanyId).ToList();
        var groupCompanies = group.ToDictionary(x => x.Id);
        var dividendRows = await _db.DividendDeclarations.IgnoreQueryFilters()
            .Where(x => groupIds.Contains(x.CompanyId) &&
                x.DeclarationDate >= periodStart && x.DeclarationDate <= periodEnd)
            .OrderBy(x => x.DeclarationDate).ThenBy(x => x.Id)
            .ToListAsync(ct);
        var dividendCurrencies = dividendRows.Select(x => x.Currency.Trim().ToUpperInvariant()).Distinct().ToList();
        var dividendRates = await _db.ExchangeRates.IgnoreQueryFilters()
            .Where(x => groupIds.Contains(x.CompanyId) && x.RateDate < ReportingDates.EndExclusive(periodEnd) &&
                x.Rate > 0 && dividendCurrencies.Contains(x.FromCurrency.ToUpper()) &&
                x.ToCurrency.ToUpper() == closing.GroupPresentationCurrency.ToUpper())
            .ToListAsync(ct);
        var dividendInverseRates = await _db.ExchangeRates.IgnoreQueryFilters()
            .Where(x => groupIds.Contains(x.CompanyId) && x.RateDate < ReportingDates.EndExclusive(periodEnd) &&
                x.Rate > 0 && x.FromCurrency.ToUpper() == closing.GroupPresentationCurrency.ToUpper() &&
                dividendCurrencies.Contains(x.ToCurrency.ToUpper()))
            .ToListAsync(ct);

        decimal nciCtaMovement = 0m;
        decimal parentOwnerDistributions = 0m, nciDistributions = 0m, intraGroupDistributions = 0m;
        var review = new List<string>();
        var dividends = new List<GroupDividendDisclosure>();
        foreach (var dividend in dividendRows)
        {
            var currency = dividend.Currency.Trim().ToUpperInvariant();
            decimal? appliedRate = null;
            DateTime? rateDate = null;
            string? rateSource = null, rateReference = null;
            decimal? presentationAmount = null;
            if (currency == closing.GroupPresentationCurrency.Trim().ToUpperInvariant())
            {
                appliedRate = 1m;
                rateDate = dividend.DeclarationDate.Date;
                rateSource = "Identity currency translation";
                presentationAmount = dividend.Amount;
            }
            else
            {
                var direct = dividendRates.Where(x => x.CompanyId == dividend.CompanyId &&
                    x.FromCurrency.Equals(currency, StringComparison.OrdinalIgnoreCase) &&
                    x.ToCurrency.Equals(closing.GroupPresentationCurrency, StringComparison.OrdinalIgnoreCase));
                var inverse = dividendInverseRates.Where(x => x.CompanyId == dividend.CompanyId &&
                    x.FromCurrency.Equals(closing.GroupPresentationCurrency, StringComparison.OrdinalIgnoreCase) &&
                    x.ToCurrency.Equals(currency, StringComparison.OrdinalIgnoreCase));
                var selected = ExchangeRateResolver.SelectEffectiveRate(direct, inverse, dividend.DeclarationDate.Date);
                if (selected == null)
                    review.Add($"Dividend {dividend.Id} has no approved/effective {currency}/{closing.GroupPresentationCurrency} rate on or before its declaration date; no group-currency distribution was assumed.");
                else
                {
                    appliedRate = selected.IsInverse ? 1m / selected.Rate.Rate : selected.Rate.Rate;
                    presentationAmount = dividend.Amount * appliedRate.Value;
                    rateDate = selected.Rate.RateDate.Date;
                    rateSource = selected.Rate.RateSource;
                    rateReference = selected.Rate.SourceReference;
                }
            }

            var eliminated = false;
            switch (dividend.RecipientClassification)
            {
                case DividendRecipientClassification.ParentOwners when dividend.CompanyId == closing.ParentCompanyId:
                    if (presentationAmount.HasValue) parentOwnerDistributions += presentationAmount.Value;
                    break;
                case DividendRecipientClassification.NonControllingInterests when dividend.CompanyId != closing.ParentCompanyId:
                    if (presentationAmount.HasValue) nciDistributions += presentationAmount.Value;
                    break;
                case DividendRecipientClassification.IntraGroupCompany:
                    if (!dividend.RecipientCompanyId.HasValue || !groupCompanies.ContainsKey(dividend.RecipientCompanyId.Value) ||
                        dividend.RecipientCompanyId.Value == dividend.CompanyId)
                        review.Add($"Dividend {dividend.Id} is marked intra-group but its recipient is missing, outside this consolidation group, or the declaring company itself.");
                    else
                    {
                        eliminated = true;
                        if (presentationAmount.HasValue) intraGroupDistributions += presentationAmount.Value;
                    }
                    break;
                case DividendRecipientClassification.ParentOwners:
                    review.Add($"Dividend {dividend.Id} is classified as a parent-owner distribution but was declared by a subsidiary.");
                    break;
                case DividendRecipientClassification.NonControllingInterests when dividend.CompanyId == closing.ParentCompanyId:
                    review.Add($"Dividend {dividend.Id} is classified as an NCI distribution but was declared by the parent company.");
                    break;
                default:
                    review.Add($"Dividend {dividend.Id} has no recipient classification; it cannot be attributed between parent owners, NCI and intra-group distributions.");
                    break;
            }

            dividends.Add(new GroupDividendDisclosure(dividend.CompanyId, dividend.DeclarationDate, dividend.Amount,
                currency, dividend.RecipientClassification, dividend.RecipientCompanyId,
                dividend.RecipientCompanyId.HasValue && groupCompanies.TryGetValue(dividend.RecipientCompanyId.Value, out var recipient)
                    ? recipient.Name : null,
                presentationAmount, appliedRate, rateDate, rateSource, rateReference, eliminated));
        }
        foreach (var subsidiary in group.Where(x => x.Id != closing.ParentCompanyId))
        {
            var ownership = ConsolidationService.CalculateEffectiveGroupOwnershipPercentage(
                group, closing.ParentCompanyId, subsidiary.Id);
            if (!ownership.HasValue || ownership.Value < 0m || ownership.Value > 1m)
            {
                review.Add($"Foreign-currency translation reserve attribution is unavailable for {subsidiary.Name}: effective group ownership is not defined.");
                continue;
            }
            var openingCta = opening.ForeignCurrencyTranslationReserveByCompany.GetValueOrDefault(subsidiary.Id);
            var closingCta = closing.ForeignCurrencyTranslationReserveByCompany.GetValueOrDefault(subsidiary.Id);
            nciCtaMovement += (closingCta - openingCta) * (1m - ownership.Value);
        }
        var ownersCtaMovement = ctaMovement - nciCtaMovement;
        var otherOwners = closingOwners - openingOwners - income.ProfitAttributableToOwners -
            ownersCtaMovement - shareCapitalMovement + parentOwnerDistributions;
        var otherNci = closingNci - openingNci - income.NonControllingInterestShare - nciCtaMovement + nciDistributions;
        var otherMovement = otherOwners + otherNci;
        var difference = Math.Round(closingTotal -
            (openingTotal + income.NetProfit + ctaMovement + shareCapitalMovement -
             parentOwnerDistributions - nciDistributions + otherMovement), 6);

        var attributedCta = group.Where(x => x.Id != closing.ParentCompanyId)
            .Sum(subsidiary => closing.ForeignCurrencyTranslationReserveByCompany.GetValueOrDefault(subsidiary.Id) -
                opening.ForeignCurrencyTranslationReserveByCompany.GetValueOrDefault(subsidiary.Id));
        if (Math.Abs(ctaMovement - attributedCta) > 0.01m)
            review.Add("Entity-level translation-reserve contributions do not reconcile to the group CTA total within one cent; investigate consolidation eliminations and opening-rate evidence.");

        var attribution = new GroupEquityAttribution(openingOwners, income.ProfitAttributableToOwners,
            closingOwners, openingNci, income.NonControllingInterestShare, closingNci,
            ownersCtaMovement, nciCtaMovement, parentOwnerDistributions, nciDistributions, otherOwners, otherNci);
        var movements = new[]
        {
            new GroupEquityMovementLine("Opening total group equity including NCI", openingTotal),
            new GroupEquityMovementLine("Group profit for the period", income.NetProfit),
            new GroupEquityMovementLine("CTA attributable to parent owners", ownersCtaMovement),
            new GroupEquityMovementLine("CTA attributable to non-controlling interests", nciCtaMovement),
            new GroupEquityMovementLine("Parent share capital movement", shareCapitalMovement),
            new GroupEquityMovementLine("Distributions to parent owners", -parentOwnerDistributions),
            new GroupEquityMovementLine("Distributions to non-controlling interests", -nciDistributions),
            new GroupEquityMovementLine("Intra-group distributions eliminated", intraGroupDistributions),
            new GroupEquityMovementLine("Other equity movements", otherMovement),
            new GroupEquityMovementLine("Closing total group equity including NCI", closingTotal)
        };
        return new GroupChangesInEquityResult(periodStart.Date, periodEnd.Date, closing.GroupPresentationCurrency,
            openingTotal, income.NetProfit, ctaMovement, shareCapitalMovement, parentOwnerDistributions,
            nciDistributions, intraGroupDistributions, otherMovement, closingTotal,
            attribution, movements, dividends, difference == 0m, difference, review);
    }

    private async Task<GroupNotesDisclosureResult> BuildGroupNotesAsync(
        Guid parentCompanyId, DateTime periodStart, DateTime periodEnd, string presentationCurrency,
        CancellationToken ct)
    {
        var group = await _consolidation.GetGroupStructureAsync(parentCompanyId, ct);
        var groupIds = group.Select(x => x.Id).ToList();
        var names = group.Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        using var crossTenant = _db.CrossTenantScope();

        var schedules = new List<GroupEntityNotesDisclosure>();
        foreach (var company in group.OrderBy(x => x.Name))
        {
            var source = await _notes.GetNotesAsync(company.Id, periodStart, periodEnd, ct);
            // Intra-group related-party transactions are eliminated from the group related-party
            // note and disclosed separately as intra-group activity below.
            var externalRelatedParties = source.RelatedPartyTransactions
                .Where(x => !names.Contains(x.CounterpartyCompanyName)).ToList();
            schedules.Add(new GroupEntityNotesDisclosure(company.Id, company.Name,
                company.FunctionalCurrency.Trim().ToUpperInvariant(),
                source with { RelatedPartyTransactions = externalRelatedParties }));
        }

        var companyNames = group.ToDictionary(x => x.Id, x => x.Name);
        var intercompany = await _db.IntercompanyTransactions.IgnoreQueryFilters()
            .Where(x => groupIds.Contains(x.FromCompanyId) && groupIds.Contains(x.ToCompanyId) &&
                x.TransactionDate >= periodStart && x.TransactionDate <= periodEnd)
            .OrderBy(x => x.TransactionDate).ThenBy(x => x.Id)
            .Select(x => new
            {
                x.Id, x.TransactionDate, x.FromCompanyId, x.ToCompanyId,
                x.Amount, x.Currency, x.Status
            }).ToListAsync(ct);
        var internalNotes = intercompany.Select(x => new GroupIntercompanyDisclosure(
            x.Id, x.TransactionDate, companyNames.GetValueOrDefault(x.FromCompanyId, "Unknown group entity"),
            companyNames.GetValueOrDefault(x.ToCompanyId, "Unknown group entity"),
            x.Amount, x.Currency, x.Status.ToString())).ToList();

        var disclosures = new List<string>
        {
            "Intra-group related-party transactions are excluded from the group's external related-party schedules and are listed separately for consolidation review.",
            "Supporting PPE, inventory, receivables/payables ageing, share capital and segment schedules remain in each legal entity's functional currency; no unsupported cross-currency aggregation is performed.",
            "The reporting framework, group accounting policies, acquisition accounting, material judgements, commitments, contingencies and subsequent events require management completion and independent review before issue."
        };
        return new GroupNotesDisclosureResult(presentationCurrency, schedules, internalNotes, disclosures,
            AmountsTranslatedToPresentationCurrency: false);
    }
}
