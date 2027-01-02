using System.Text.Json;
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
    decimal NonControllingInterestDistributions, decimal NciDistributionAttributionAdjustment,
    decimal OtherOwnersMovement, decimal OtherNciMovement);
public sealed record GroupEquityMovementLine(string Description, decimal Amount);
public sealed record GroupDividendDisclosure(
    Guid CompanyId, DateTime DeclarationDate, decimal Amount, string Currency,
    DividendRecipientClassification RecipientClassification, Guid? RecipientCompanyId, string? RecipientCompanyName,
    decimal? PresentationAmount, decimal? AppliedRate, DateTime? RateDate, string? RateSource,
    string? RateReference, bool HasPostedDeclaration, bool EliminatedInConsolidation);
public sealed record GroupChangesInEquityResult(
    DateTime PeriodStart, DateTime PeriodEnd, string PresentationCurrency,
    decimal OpeningTotalEquity, decimal GroupProfitForPeriod, decimal ForeignCurrencyTranslationReserveMovement,
    decimal ShareCapitalMovement, decimal ParentOwnerDistributions, decimal NonControllingInterestDistributions,
    decimal IntraGroupDistributionsEliminated, decimal NciDistributionAttributionAdjustment,
    decimal OtherEquityMovements, decimal ClosingTotalEquity,
    GroupEquityAttribution OwnershipAttribution, IReadOnlyList<GroupEquityMovementLine> Movements,
    IReadOnlyList<GroupDividendDisclosure> DividendDeclarations,
    bool IsReconciled, decimal ReconciliationDifference, IReadOnlyList<string> ReviewExceptions);

public sealed record GroupEntityNotesDisclosure(
    Guid CompanyId, string CompanyName, string FunctionalCurrency, NotesToFinancialStatementsResult Notes);
public sealed record GroupIntercompanyDisclosure(
    Guid TransactionId, DateTime TransactionDate, string FromCompany, string ToCompany,
    decimal Amount, string Currency, string Status)
{
    public Guid? SourceJournalEntryId { get; init; }
    public Guid? MirrorJournalEntryId { get; init; }
    public string SourceJournalEvidenceStatus { get; init; } = "Not assessed";
    public string MirrorJournalEvidenceStatus { get; init; } = "Not assessed";
}
public sealed record GroupNoteRateEvidence(
    Guid CompanyId, string CompanyName, string FromCurrency, string ToCurrency,
    DateTime EffectiveDate, DateTime RateDate, decimal QuotedRate, decimal AppliedRate,
    bool IsInverse, bool IsManualOverride, string RateSource, string? SourceReference);
public sealed record GroupNoteTranslatedAmount(
    Guid CompanyId, string CompanyName, string Schedule, string Description, string SourceCurrency,
    DateTime EffectiveDate, string RateBasis, decimal FunctionalAmount, decimal PresentationAmount,
    decimal AppliedRate);
public sealed record GroupNoteConsolidatedAmount(
    string Schedule, string Description, string PresentationCurrency,
    decimal PresentationAmount, int ContributingEntityCount);
public sealed record GroupSourceScheduleEvidence(Guid CompanyId, Guid RegisterId, Guid PolicyId, string Kind, string Currency, string SourceReference, string LedgerReference, object Result);
internal sealed record IncomeTaxCashFlowMovement(
    Guid CompanyId, Guid JournalEntryId, DateTime EntryDate, Guid TaxControlLineId,
    Guid CashLineId, Guid TaxControlAccountId, Guid CashAccountId, decimal CashMovement,
    CashFlowCategory ActivityCategory, string Caption);

internal sealed record IncomeTaxCashFlowEvidence(
    IReadOnlyList<IncomeTaxCashFlowMovement> Movements, IReadOnlySet<Guid> TaxControlAccountIds);

public sealed record GroupNotesDisclosureResult(
    string PresentationCurrency, IReadOnlyList<GroupEntityNotesDisclosure> EntitySchedules,
    IReadOnlyList<GroupIntercompanyDisclosure> IntraGroupTransactions,
    IReadOnlyList<GroupNoteTranslatedAmount> TranslatedAmounts,
    IReadOnlyList<GroupNoteRateEvidence> RateEvidence,
    IReadOnlyList<string> TranslationExceptions,
    IReadOnlyList<string> ConsolidationDisclosures, bool AmountsTranslatedToPresentationCurrency)
{
    public IReadOnlyList<GroupSourceScheduleEvidence> SourceScheduleEvidence { get; init; } = Array.Empty<GroupSourceScheduleEvidence>();
    // Entity-level translated rows remain the audit trail. This separate aggregation is the
    // group-presentation view and never merges unlike schedules or unlike disclosure captions.
    public IReadOnlyList<GroupNoteConsolidatedAmount> ConsolidatedAmounts { get; init; } =
        Array.Empty<GroupNoteConsolidatedAmount>();
}

public sealed record GroupStatementReconciliationResult(
    bool StatementOfFinancialPositionBalanced, bool CashFlowReconciled, bool CashFlowTiesToPosition,
    bool ChangesInEquityReconciled, bool EquityTiesToPosition, bool ProfitAttributionReconciled,
    decimal CashFlowDifference, decimal CashToPositionDifference,
    decimal EquityDifference, decimal EquityToPositionDifference, decimal ProfitAttributionDifference,
    bool IsNumericallyReconciled, bool IsComplete);

public sealed record GroupQualitativeDisclosureChecklistLine(
    Guid CompanyId, string CompanyName, string Scope, string Code, string Title,
    bool Required, string Applicability, string Status, Guid? NoteId)
{
    public int SourceEvidenceCount { get; init; }
    public string SourceEvidenceStatus { get; init; } = "No structured source schedule is linked to this disclosure topic.";
}

public sealed record GroupFinancialStatementPackResult(
    Guid ParentCompanyId, DateTime PeriodStart, DateTime PeriodEnd, string PresentationCurrency,
    ConsolidatedStatementOfFinancialPosition StatementOfFinancialPosition,
    ConsolidatedIncomeStatementResult IncomeStatement,
    GroupCashFlowStatementResult CashFlowStatement,
    GroupChangesInEquityResult ChangesInEquity,
    GroupNotesDisclosureResult Notes,
    GroupStatementReconciliationResult Reconciliation,
    IReadOnlyList<string> CompletionLimitations)
{
    public IReadOnlyList<GroupQualitativeDisclosureChecklistLine> QualitativeDisclosureChecklist { get; init; } =
        Array.Empty<GroupQualitativeDisclosureChecklistLine>();
    public GroupAccountingPolicyConsistencyReport? AccountingPolicyConsistency { get; init; }
    public string IndependentReviewBoundary { get; init; } =
        "A technically complete pack is ready for independent review only; approval and publication remain separate, maker-checker-controlled issuance steps.";
}

/// <summary>
/// Assembles the five group-level financial statement components. Primary statements use the
/// existing tenant-scoped consolidation engine. Entity note schedules are retained as source evidence
/// and translated into group currency only where dated measurement, allocation and reconciliation data
/// support the applicable IAS 21 rate; missing or inconsistent evidence keeps the pack incomplete.
/// </summary>
public sealed class GroupFinancialStatementPackService
{
    private readonly ApexErpDbContext _db;
    private readonly ConsolidationService _consolidation;
    private readonly GroupCashFlowStatementService _cashFlow;
    private readonly NotesToFinancialStatementsService _notes;
    private readonly FrameworkAccountingRuleService? _frameworkAccountingRules;

    public GroupFinancialStatementPackService(
        ApexErpDbContext db, ConsolidationService consolidation,
        GroupCashFlowStatementService cashFlow, NotesToFinancialStatementsService notes,
        FrameworkAccountingRuleService? frameworkAccountingRules = null)
    {
        _db = db;
        _consolidation = consolidation;
        _cashFlow = cashFlow;
        _notes = notes;
        _frameworkAccountingRules = frameworkAccountingRules;
    }

    public async Task<GroupFinancialStatementPackResult> GetStatementPackAsync(
        Guid parentCompanyId, DateTime periodStart, DateTime periodEnd, CancellationToken ct = default,
        string? jurisdictionCode = null, string? frameworkCode = null)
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
        if (string.IsNullOrWhiteSpace(jurisdictionCode) != string.IsNullOrWhiteSpace(frameworkCode))
            throw new ArgumentException("Both jurisdictionCode and frameworkCode are required when group accounting-policy consistency is requested.");
        if (!string.IsNullOrWhiteSpace(jurisdictionCode) && !string.IsNullOrWhiteSpace(frameworkCode))
            notes = await AttachExpectedCreditLossSchedulesAsync(parentCompanyId, periodEnd,
                jurisdictionCode, frameworkCode, notes, ct);
        if (!string.IsNullOrWhiteSpace(jurisdictionCode) && !string.IsNullOrWhiteSpace(frameworkCode))
            notes = await AttachControlledSourceSchedulesAsync(parentCompanyId, periodStart, periodEnd,
                jurisdictionCode, frameworkCode, notes, ct);
        var qualitativeDisclosureChecklist = await BuildQualitativeDisclosureChecklistAsync(
            parentCompanyId, notes, frameworkCode, jurisdictionCode, ct);

        GroupAccountingPolicyConsistencyReport? accountingPolicyConsistency = null;
        if (!string.IsNullOrWhiteSpace(jurisdictionCode) && !string.IsNullOrWhiteSpace(frameworkCode))
        {
            if (_frameworkAccountingRules == null)
                throw new InvalidOperationException("Group accounting-policy consistency is unavailable in this reporting host.");
            accountingPolicyConsistency = await _frameworkAccountingRules.GetGroupPolicyConsistencyAsync(
                parentCompanyId, jurisdictionCode, frameworkCode, periodEnd, ct);
        }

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
        {
            limitations.Add("Group note translation remains incomplete; untranslatable schedules and source-data reconciliation exceptions must be resolved before approval.");
            limitations.AddRange(notes.TranslationExceptions);
        }
        if (cashFlow.ClassificationExceptions.Count > 0)
            limitations.Add("Resolve all cash-flow classification exceptions before the group cash-flow statement is approved.");
        if (income.Exceptions.Count > 0 || closing.IntercompanyExceptions.Count > 0)
            limitations.Add("Resolve unmatched, orphaned or non-reciprocal intercompany exceptions before the group statements are approved.");
        if (equity.ReviewExceptions.Count > 0)
            limitations.AddRange(equity.ReviewExceptions);
        var missingRequiredDisclosures = qualitativeDisclosureChecklist.Count(x => x.Required && x.Status == "Missing");
        var pendingApplicabilityAssessments = qualitativeDisclosureChecklist.Count(x =>
            !x.Required && (x.Status == "Applicability review required" ||
                x.Status == "Jurisdiction/framework configuration required"));
        var sourceDerivedDrafts = qualitativeDisclosureChecklist.Count(x =>
            x.Status == "Source schedule available — disclosure narrative/reconciliation required");
        if (missingRequiredDisclosures > 0 || pendingApplicabilityAssessments > 0 || sourceDerivedDrafts > 0)
            limitations.Add($"Group qualitative disclosure templates have {missingRequiredDisclosures} missing required note(s), {pendingApplicabilityAssessments} conditional applicability/configuration assessment(s), and {sourceDerivedDrafts} source-derived schedule(s) awaiting narrative/reconciliation.");
        if (cashFlow.IntercompanyCashEliminations.Count == 0)
            limitations.Add("No matched internal cash-settlement pair was identified in the period; this does not establish that no intercompany cash activity occurred.");
        if (accountingPolicyConsistency == null)
            limitations.Add("No framework/jurisdiction was selected for group accounting-policy consistency; group policy alignment remains unassessed.");
        else if (!accountingPolicyConsistency.PolicyConfigurationComplete ||
            accountingPolicyConsistency.UngovernedDifferenceTopics.Count > 0)
            limitations.Add("Group accounting-policy configuration is incomplete or has comparable policy differences without independently approved group assessments; resolve missing policies and govern every shared-topic difference before approval.");
        // Independent accounting validation is a separate immutable issuance lifecycle
        // (Prepared -> Reviewed -> Approved -> Published). Do not make technical readiness
        // permanently false by inserting the review gate itself into the technical exception list.

        var complete = numerical && notes.AmountsTranslatedToPresentationCurrency &&
            cashFlow.ClassificationExceptions.Count == 0 && income.Exceptions.Count == 0 &&
            closing.IntercompanyExceptions.Count == 0 && equity.ReviewExceptions.Count == 0 &&
            limitations.Count == 0;
        var reconciliation = new GroupStatementReconciliationResult(
            positionBalanced, cashBalanced, cashTies, equityBalanced, equityTies, profitBalanced,
            cashDifference, cashToPositionDifference, equityDifference, equityToPositionDifference,
            profitDifference, numerical, complete);

        return new GroupFinancialStatementPackResult(parentCompanyId, periodStart.Date, periodEnd.Date,
            closing.GroupPresentationCurrency, closing.StatementOfFinancialPosition, income,
            cashFlow, equity, notes, reconciliation, limitations)
        {
            QualitativeDisclosureChecklist = qualitativeDisclosureChecklist,
            AccountingPolicyConsistency = accountingPolicyConsistency
        };
    }

    private async Task<GroupNotesDisclosureResult> AttachControlledSourceSchedulesAsync(
        Guid root, DateTime start, DateTime end, string jurisdiction, string framework,
        GroupNotesDisclosureResult notes, CancellationToken ct)
    {
        if (_frameworkAccountingRules == null) return notes;
        var evidence = new List<GroupSourceScheduleEvidence>();
        var translated = notes.TranslatedAmounts.ToList();
        var ratesUsed = notes.RateEvidence.ToList();
        var exceptions = notes.TranslationExceptions.ToList();
        var ids = notes.EntitySchedules.Select(x => x.CompanyId).ToArray();
        List<ExchangeRate> rates;
        using (_db.CrossTenantScope())
            rates = await _db.ExchangeRates.IgnoreQueryFilters().AsNoTracking()
                .Where(x => ids.Contains(x.CompanyId) && x.RateDate < ReportingDates.EndExclusive(end) && x.Rate > 0m)
                .ToListAsync(ct);
        foreach (var entity in notes.EntitySchedules)
        {
            var registers = await _frameworkAccountingRules.ListGroupSourceRegistersAsync(root, entity.CompanyId, jurisdiction, framework, ct);
            foreach (var register in registers.Where(x => x.Status == "Published" &&
                x.Draft.Start.Date == start.Date && x.Draft.End.Date == end.Date &&
                x.Draft.Framework == framework.Trim().ToUpperInvariant().Replace('-', '_').Replace(' ', '_') &&
                x.Draft.Jurisdiction == jurisdiction.Trim().ToUpperInvariant()))
            {
                try
                {
                    var d = register.Draft;
                    var policies = await _frameworkAccountingRules.ListGroupEntityPoliciesAsync(root, entity.CompanyId,
                        d.Jurisdiction, d.Framework, d.Topic, ct);
                    var policy = policies.SingleOrDefault(x => x.RuleId == d.PolicyId && x.Status == "Published" &&
                        x.EffectiveFrom.Date <= start.Date && (!x.EffectiveTo.HasValue || x.EffectiveTo.Value.Date >= end.Date));
                    if (policy == null) throw new InvalidOperationException("Effective source policy not found.");
                    var result = FrameworkAccountingRuleService.ExecutePublishedRegister(register, policy, entity.CompanyId, start, end);
                    if (result is CreditLossModelResult)
                    {
                        var input = d.Payload.Deserialize<CreditLossRegisterInput>(new JsonSerializerOptions(JsonSerializerDefaults.Web))
                            ?? throw new InvalidOperationException("Missing credit-loss assessment.");
                        var population = await _notes.GetReceivableCreditLossPopulationAsync(entity.CompanyId, policy.RuleId, end, ct);
                        FrameworkCreditLossModel.RequirePostedPopulationMatch(input.Exposures, population.Exposures);
                    }
                    var basis = ResolveSourceScheduleBasis(d.Kind, d.Payload);
                    if (basis == null) throw new InvalidOperationException("Source schedule basis missing.");
                    if (!basis.Currency.Equals(entity.FunctionalCurrency, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Source register currency differs from entity functional currency.");
                    var movementEvidence = basis.MovementRateEvidence ?? Array.Empty<ScheduleMovementRateEvidence>();
                    RequireScheduleMovementRateEvidence(d.Kind, d.Payload, basis, start, end);
                    var amounts = new List<(string Caption, decimal Amount)>();
                    if (result is LeaseScheduleResult lease)
                    {
                        amounts.Add(("Lease liability closing", lease.CalculatedLiability));
                        amounts.Add(("Right-of-use asset closing", lease.CalculatedRightOfUseAsset));
                    }
                    else if (result is ActuarialScheduleResult actuarial)
                    {
                        amounts.Add(("Defined benefit obligation closing", actuarial.CalculatedObligation));
                        amounts.Add(("Plan assets closing", actuarial.CalculatedPlanAssets));
                    }
                    else if (result is FairValueScheduleResult fv)
                    {
                        amounts.Add(("Fair value hierarchy level 1 assets", fv.LevelOneAssets));
                        amounts.Add(("Fair value hierarchy level 1 liabilities", fv.LevelOneLiabilities));
                        amounts.Add(("Fair value hierarchy level 2 assets", fv.LevelTwoAssets));
                        amounts.Add(("Fair value hierarchy level 2 liabilities", fv.LevelTwoLiabilities));
                        amounts.Add(("Fair value hierarchy level 3 assets", fv.LevelThreeAssets));
                        amounts.Add(("Fair value hierarchy level 3 liabilities", fv.LevelThreeLiabilities));
                    }
                    else if (result is CreditLossModelResult credit)
                    {
                        amounts.Add(($"Credit loss allowance ({credit.Framework}/{credit.Method})", credit.Allowance));
                    }
                    else if (result is TaxScheduleResult tax)
                    {
                        amounts.Add(("Current tax payable closing", tax.CurrentTaxPayableClosing));
                        if (tax.CurrentTaxReceivableClosing != 0m)
                            amounts.Add(("Current tax receivable closing", tax.CurrentTaxReceivableClosing));
                        foreach (var t in tax.DeferredTax)
                        {
                            if (!t.Currency.Equals(basis.Currency, StringComparison.OrdinalIgnoreCase))
                            { exceptions.Add($"Tax schedule {register.Id}: jurisdiction currency differs from functional currency."); continue; }
                            amounts.Add(($"Deferred tax asset {t.Jurisdiction}/{t.TaxAuthority}", t.NetDeferredTaxAsset));
                            amounts.Add(($"Deferred tax liability {t.Jurisdiction}/{t.TaxAuthority}", t.DeferredTaxLiability));
                        }
                    }
                    await RequireScheduleLedgerBalancesAsync(_db, entity.CompanyId, end, basis, amounts, ct);
                    await RequireScheduleMovementLedgerBalancesAsync(_db, entity.CompanyId, start, end,
                        d.Kind, d.Payload, basis, ct);
                    if (d.Kind == "income-tax")
                        await RequireIncomeTaxCashCounterpartEvidenceAsync(
                            _db, entity.CompanyId, start, end, d.Payload, basis, ct);
                    evidence.Add(new(entity.CompanyId, register.Id, policy.RuleId, d.Kind, basis.Currency,
                        d.SourceReference, d.LedgerReference, result));
                    var from = entity.FunctionalCurrency.Trim().ToUpperInvariant();
                    var to = notes.PresentationCurrency.Trim().ToUpperInvariant();
                    decimal rate = 1m;
                    if (from != to)
                    {
                        var direct = rates.Where(x => x.CompanyId == entity.CompanyId &&
                            x.FromCurrency.Equals(from, StringComparison.OrdinalIgnoreCase) && x.ToCurrency.Equals(to, StringComparison.OrdinalIgnoreCase));
                        var inverse = rates.Where(x => x.CompanyId == entity.CompanyId &&
                            x.FromCurrency.Equals(to, StringComparison.OrdinalIgnoreCase) && x.ToCurrency.Equals(from, StringComparison.OrdinalIgnoreCase));
                        var selected = ExchangeRateResolver.SelectEffectiveRate(direct, inverse, end.Date);
                        if (selected == null) { exceptions.Add($"Source register {register.Id}: missing closing FX rate {from}/{to}."); continue; }
                        rate = selected.IsInverse ? 1m / selected.Rate.Rate : selected.Rate.Rate;
                        ratesUsed.Add(new(entity.CompanyId, entity.CompanyName, from, to, end.Date, selected.Rate.RateDate.Date,
                            selected.Rate.Rate, rate, selected.IsInverse, selected.Rate.IsManualOverride,
                            selected.Rate.RateSource, selected.Rate.SourceReference));
                    }
                    foreach (var a in amounts)
                        translated.Add(new(entity.CompanyId, entity.CompanyName, d.Kind, a.Caption, from, end.Date,
                            "Closing rate; before consolidation eliminations", a.Amount, Math.Round(a.Amount * rate, 6), rate));
                    foreach (var movement in movementEvidence)
                    {
                        decimal movementRate = 1m;
                        if (from != to)
                        {
                            var directMovement = rates.Where(x => x.CompanyId == entity.CompanyId &&
                                x.FromCurrency.Equals(from, StringComparison.OrdinalIgnoreCase) &&
                                x.ToCurrency.Equals(to, StringComparison.OrdinalIgnoreCase));
                            var inverseMovement = rates.Where(x => x.CompanyId == entity.CompanyId &&
                                x.FromCurrency.Equals(to, StringComparison.OrdinalIgnoreCase) &&
                                x.ToCurrency.Equals(from, StringComparison.OrdinalIgnoreCase));
                            var selectedMovement = ExchangeRateResolver.SelectEffectiveRate(
                                directMovement, inverseMovement, movement.EffectiveDate.Date);
                            if (selectedMovement == null)
                            {
                                exceptions.Add($"Source register {register.Id}: missing dated movement FX rate {from}/{to} on or before {movement.EffectiveDate:yyyy-MM-dd} for '{movement.Caption}'.");
                                continue;
                            }
                            movementRate = selectedMovement.IsInverse
                                ? 1m / selectedMovement.Rate.Rate : selectedMovement.Rate.Rate;
                            ratesUsed.Add(new(entity.CompanyId, entity.CompanyName, from, to,
                                movement.EffectiveDate.Date, selectedMovement.Rate.RateDate.Date,
                                selectedMovement.Rate.Rate, movementRate, selectedMovement.IsInverse,
                                selectedMovement.Rate.IsManualOverride, selectedMovement.Rate.RateSource,
                                selectedMovement.Rate.SourceReference));
                        }
                        var movementBasis = movement.Caption.StartsWith("Opening ", StringComparison.Ordinal)
                            ? "Opening rate; before consolidation eliminations"
                            : "Transaction-date rate; before consolidation eliminations";
                        translated.Add(new(entity.CompanyId, entity.CompanyName, d.Kind,
                            $"Movement: {movement.Caption}", from, movement.EffectiveDate.Date,
                            movementBasis, movement.Amount, Math.Round(movement.Amount * movementRate, 6), movementRate));
                    }
                }
                catch (InvalidOperationException ex) { exceptions.Add($"Source register {register.Id}: {ex.Message}"); }
                catch (JsonException) { exceptions.Add($"Source register {register.Id}: invalid schedule payload."); }
            }
        }
        var totals = translated.GroupBy(x => new { x.Schedule, x.Description })
            .Select(g => new GroupNoteConsolidatedAmount(g.Key.Schedule, g.Key.Description, notes.PresentationCurrency,
                g.Sum(x => x.PresentationAmount), g.Select(x => x.CompanyId).Distinct().Count())).ToArray();
        return notes with { SourceScheduleEvidence = evidence, TranslatedAmounts = translated, RateEvidence = ratesUsed,
            TranslationExceptions = exceptions, ConsolidatedAmounts = totals,
            AmountsTranslatedToPresentationCurrency = notes.AmountsTranslatedToPresentationCurrency && exceptions.Count == 0,
            ConsolidationDisclosures = notes.ConsolidationDisclosures.Concat(new[] {
                "Controlled source schedules retain entity evidence. Closing balances use evidenced reporting-date rates; non-zero opening balances and movements are reconciled to mapped company GL balances and translated using evidenced opening/transaction-date rates. Schedule-specific intercompany eliminations and independent accounting review remain separate group approval controls."
            }).ToArray() };
    }

    internal static void RequireScheduleMovementLedgerMappings(string kind, JsonElement payload,
        SourceScheduleBasis basis)
    {
        var required = ResolveScheduleMovementAmounts(kind, payload).Where(x => x.Amount != 0m).ToArray();
        var mappings = basis.MovementLedgerMappings ?? Array.Empty<ScheduleMovementLedgerMapping>();
        if (mappings.Any(mapping => mapping is null || string.IsNullOrWhiteSpace(mapping.Caption)) ||
            required.Length != mappings.Count ||
            required.Any(item => mappings.Count(mapping =>
                mapping is not null && mapping.Caption == item.Caption && mapping.AccountIds != null &&
                mapping.AccountIds.Count > 0 && mapping.AccountIds.All(id => id != Guid.Empty) &&
                mapping.AccountIds.Distinct().Count() == mapping.AccountIds.Count &&
                mapping.JournalLineIds != null &&
                (mapping.Caption.StartsWith("Opening ", StringComparison.Ordinal)
                    ? mapping.JournalLineIds.Count == 0
                    : mapping.JournalLineIds.Count > 0 && mapping.JournalLineIds.All(id => id != Guid.Empty) &&
                        mapping.JournalLineIds.Distinct().Count() == mapping.JournalLineIds.Count) &&
                mapping.LedgerSign is -1 or 1) != 1) ||
            mappings.Select(x => x.Caption).Distinct(StringComparer.Ordinal).Count() != mappings.Count ||
            mappings.SelectMany(x => x.JournalLineIds).GroupBy(x => x).Any(group => group.Count() > 1))
            throw new InvalidOperationException("Every non-zero opening balance and period movement requires an explicit company GL account mapping and ledger sign.");
    }

    internal static async Task RequireScheduleMovementLedgerBalancesAsync(ApexErpDbContext db,
        Guid companyId, DateTime periodStart, DateTime periodEnd, string kind, JsonElement payload,
        SourceScheduleBasis basis, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        RequireScheduleMovementLedgerMappings(kind, payload, basis);
        var amounts = ResolveScheduleMovementAmounts(kind, payload)
            .Where(x => x.Amount != 0m).ToDictionary(x => x.Caption, x => x.Amount, StringComparer.Ordinal);
        var mappings = basis.MovementLedgerMappings ?? Array.Empty<ScheduleMovementLedgerMapping>();
        using var crossTenant = db.CrossTenantScope();
        foreach (var mapping in mappings)
        {
            var accountIds = mapping.AccountIds.Distinct().ToArray();
            var ownedCount = await db.GlAccounts.IgnoreQueryFilters().AsNoTracking()
                .CountAsync(x => x.CompanyId == companyId && accountIds.Contains(x.Id), ct);
            if (ownedCount != accountIds.Length)
                throw new InvalidOperationException($"Movement mapping '{mapping.Caption}' contains a missing or foreign-company GL account.");
            var opening = mapping.Caption.StartsWith("Opening ", StringComparison.Ordinal);
            var start = ReportingDates.StartInclusive(periodStart);
            var endExclusive = ReportingDates.EndExclusive(periodEnd);
            List<(Guid JournalEntryId, decimal BaseDebit, decimal BaseCredit)> lines;
            if (opening)
            {
                var openingRows = await db.JournalLines.IgnoreQueryFilters().AsNoTracking()
                    .Where(line => accountIds.Contains(line.GlAccountId) &&
                        line.JournalEntry!.CompanyId == companyId &&
                        (line.JournalEntry.Status == JournalStatus.Posted || line.JournalEntry.Status == JournalStatus.Reversed) &&
                        line.JournalEntry.EntryDate < start)
                    .Select(line => new { line.JournalEntryId, line.BaseDebit, line.BaseCredit })
                    .ToListAsync(ct);
                lines = openingRows.Select(x => (x.JournalEntryId, x.BaseDebit, x.BaseCredit)).ToList();
            }
            else
            {
                var lineIds = mapping.JournalLineIds.ToArray();
                var selected = await db.JournalLines.IgnoreQueryFilters().AsNoTracking()
                    .Where(line => lineIds.Contains(line.Id) && accountIds.Contains(line.GlAccountId) &&
                        line.JournalEntry!.CompanyId == companyId &&
                        (line.JournalEntry.Status == JournalStatus.Posted || line.JournalEntry.Status == JournalStatus.Reversed) &&
                        line.JournalEntry.EntryDate >= start && line.JournalEntry.EntryDate < endExclusive)
                    .ToListAsync(ct);
                if (selected.Count != lineIds.Length || selected.Select(x => x.Id).Distinct().Count() != lineIds.Length)
                    throw new InvalidOperationException($"Movement mapping '{mapping.Caption}' references a missing, foreign-company, unposted or out-of-period journal line.");
                var selectedJournalIds = selected.Select(line => line.JournalEntryId).Distinct().ToArray();
                var roots = await db.JournalEntries.IgnoreQueryFilters().AsNoTracking()
                    .Where(journal => selectedJournalIds.Contains(journal.Id))
                    .Select(journal => journal.ReversalOfId ?? journal.Id)
                    .Distinct().ToArrayAsync(ct);
                var lifecycle = await db.JournalEntries.IgnoreQueryFilters().AsNoTracking()
                    .Include(journal => journal.Lines)
                    .Where(journal => journal.CompanyId == companyId &&
                        (roots.Contains(journal.Id) ||
                         (journal.ReversalOfId.HasValue && roots.Contains(journal.ReversalOfId.Value))))
                    .ToListAsync(ct);
                var expanded = selected.ToDictionary(line => line.Id);
                foreach (var selectedLine in selected)
                {
                    var selectedJournal = lifecycle.SingleOrDefault(journal => journal.Id == selectedLine.JournalEntryId)
                        ?? throw new InvalidOperationException($"Movement mapping '{mapping.Caption}' has no resolved journal lifecycle.");
                    var rootId = selectedJournal.ReversalOfId ?? selectedJournal.Id;
                    var original = lifecycle.SingleOrDefault(journal => journal.Id == rootId)
                        ?? throw new InvalidOperationException($"Movement mapping '{mapping.Caption}' has no original journal for its reversal.");
                    var reversal = lifecycle.SingleOrDefault(journal => journal.ReversalOfId == rootId);
                    if (reversal == null) continue;
                    var counterpartJournal = selectedJournal.Id == original.Id ? reversal : original;
                    var counterparts = counterpartJournal.Lines.Where(line =>
                        line.GlAccountId == selectedLine.GlAccountId &&
                        line.Debit == selectedLine.Credit &&
                        line.Credit == selectedLine.Debit &&
                        line.BaseDebit == selectedLine.BaseCredit &&
                        line.BaseCredit == selectedLine.BaseDebit &&
                        string.Equals(line.Currency, selectedLine.Currency, StringComparison.OrdinalIgnoreCase) &&
                        line.ExchangeRate == selectedLine.ExchangeRate &&
                        line.CostCentreId == selectedLine.CostCentreId &&
                        line.FundCentreId == selectedLine.FundCentreId &&
                        line.GrantId == selectedLine.GrantId &&
                        line.TaxCodeId == selectedLine.TaxCodeId &&
                        line.ProjectId == selectedLine.ProjectId).ToArray();
                    if (counterparts.Length != 1)
                        throw new InvalidOperationException($"Movement mapping '{mapping.Caption}' cannot resolve one exact reversal counterpart for journal line {selectedLine.Id}.");
                    var counterpart = counterparts[0];
                    if (counterpartJournal.EntryDate >= start && counterpartJournal.EntryDate < endExclusive)
                        expanded.TryAdd(counterpart.Id, counterpart);
                }
                lines = expanded.Values.Select(line =>
                    (line.JournalEntryId, line.BaseDebit, line.BaseCredit)).ToList();
            }
            await ReconciliationService.EnsureSelectedJournalReversalEvidenceAsync(
                db.JournalEntries, companyId,
                lines.Select(line => line.JournalEntryId).Distinct().ToArray(), ct,
                $"Framework source schedule movement '{mapping.Caption}'");
            var ledgerBalance = lines.Sum(line => mapping.CreditBalance
                ? line.BaseCredit - line.BaseDebit : line.BaseDebit - line.BaseCredit) * mapping.LedgerSign;
            if (Math.Abs(ledgerBalance - amounts[mapping.Caption]) > 0.01m)
                throw new InvalidOperationException($"Source movement '{mapping.Caption}' does not reconcile to posted GL activity; source {amounts[mapping.Caption]:N2}, ledger {ledgerBalance:N2}.");
        }
    }

    /// <summary>
    /// Income-tax cash movements must be backed by an exact same-journal cash-equivalent line.
    /// Tax-control movements alone are not evidence of cash paid or refunded. Non-cash
    /// withholding credits and applications against payable are deliberately excluded.
    /// </summary>
    internal static async Task<IReadOnlyList<IncomeTaxCashFlowMovement>> ResolveIncomeTaxCashFlowMovementsAsync(
        ApexErpDbContext db, Guid companyId, DateTime periodStart, DateTime periodEnd,
        JsonElement payload, SourceScheduleBasis basis, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var input = payload.Deserialize<TaxScheduleInput>(options)
            ?? throw new InvalidOperationException("Income-tax source register payload is invalid.");
        var receivable = input.CurrentTaxReceivable
            ?? throw new InvalidOperationException("Income-tax source register requires a current-tax receivable roll-forward.");
        var cashCaptions = new Dictionary<string, decimal>(StringComparer.Ordinal)
        {
            ["Current tax paid"] = input.CurrentTax.TaxPaid,
            ["Additional current tax prepayments"] = receivable.AdditionalPrepayments,
            ["Current tax refunds received"] = receivable.RefundsReceived
        };
        var mappings = basis.MovementLedgerMappings ?? Array.Empty<ScheduleMovementLedgerMapping>();
        var start = ReportingDates.StartInclusive(periodStart);
        var endExclusive = ReportingDates.EndExclusive(periodEnd);
        var consumedCashLines = new HashSet<(Guid JournalId, Guid LineId)>();
        var resolved = new List<IncomeTaxCashFlowMovement>();

        foreach (var (caption, amount) in cashCaptions.Where(x => x.Value != 0m))
        {
            var mapping = mappings.SingleOrDefault(x => x.Caption == caption)
                ?? throw new InvalidOperationException($"Income-tax cash movement '{caption}' requires an explicit movement ledger mapping.");
            var activityCategory = mapping.CashFlowActivityCategory ?? CashFlowCategory.Operating;
            if (activityCategory is not (CashFlowCategory.Operating or CashFlowCategory.Investing or CashFlowCategory.Financing))
                throw new InvalidOperationException($"Income-tax cash movement '{caption}' must be classified as operating, investing or financing.");
            var lineIds = mapping.JournalLineIds.Distinct().ToArray();
            if (lineIds.Length == 0 || lineIds.Length != mapping.JournalLineIds.Count)
                throw new InvalidOperationException($"Income-tax cash movement '{caption}' requires unique exact journal-line references.");

            var selected = await db.JournalLines.IgnoreQueryFilters().AsNoTracking()
                .Where(line => lineIds.Contains(line.Id) && mapping.AccountIds.Contains(line.GlAccountId) &&
                    line.JournalEntry!.CompanyId == companyId &&
                    (line.JournalEntry.Status == JournalStatus.Posted || line.JournalEntry.Status == JournalStatus.Reversed) &&
                    line.JournalEntry.EntryDate >= start && line.JournalEntry.EntryDate < endExclusive)
                .ToListAsync(ct);
            if (selected.Count != lineIds.Length || selected.Select(x => x.Id).Distinct().Count() != lineIds.Length)
                throw new InvalidOperationException($"Income-tax cash movement '{caption}' references a missing, foreign-company, unposted or out-of-period tax-control journal line.");

            var selectedJournalIds = selected.Select(x => x.JournalEntryId).Distinct().ToArray();
            var roots = await db.JournalEntries.IgnoreQueryFilters().AsNoTracking()
                .Where(journal => selectedJournalIds.Contains(journal.Id))
                .Select(journal => journal.ReversalOfId ?? journal.Id)
                .Distinct().ToArrayAsync(ct);
            var lifecycle = await db.JournalEntries.IgnoreQueryFilters().AsNoTracking()
                .Include(journal => journal.Lines)
                .Where(journal => journal.CompanyId == companyId &&
                    (roots.Contains(journal.Id) ||
                     (journal.ReversalOfId.HasValue && roots.Contains(journal.ReversalOfId.Value))))
                .ToListAsync(ct);
            var accountIds = lifecycle.SelectMany(x => x.Lines).Select(x => x.GlAccountId).Distinct().ToArray();
            var accounts = await db.GlAccounts.IgnoreQueryFilters().AsNoTracking()
                .Where(account => account.CompanyId == companyId && accountIds.Contains(account.Id))
                .ToDictionaryAsync(account => account.Id, ct);

            foreach (var selectedLine in selected)
            {
                if (!accounts.TryGetValue(selectedLine.GlAccountId, out var taxAccount) ||
                    taxAccount.Type is not (GlAccountType.Asset or GlAccountType.Liability) ||
                    taxAccount.IsBankAccount ||
                    taxAccount.CashFlowCategory == CashFlowCategory.CashAndCashEquivalents)
                    throw new InvalidOperationException($"Income-tax cash movement '{caption}' must map to a same-company current-tax Asset or Liability control account, not an account designated as cash.");

                var selectedJournal = lifecycle.SingleOrDefault(x => x.Id == selectedLine.JournalEntryId)
                    ?? throw new InvalidOperationException($"Income-tax cash movement '{caption}' has no resolved journal lifecycle.");
                var rootId = selectedJournal.ReversalOfId ?? selectedJournal.Id;
                var original = lifecycle.SingleOrDefault(x => x.Id == rootId)
                    ?? throw new InvalidOperationException($"Income-tax cash movement '{caption}' has no original journal.");
                var reversals = lifecycle.Where(x => x.ReversalOfId == rootId).ToArray();

                void RequireCashCounterpart(JournalEntry journal, JournalLine taxLine)
                {
                    var candidates = journal.Lines.Where(line =>
                        line.GlAccountId != taxLine.GlAccountId &&
                        accounts.TryGetValue(line.GlAccountId, out var cashAccount) &&
                        Ias7CashFlowCategoryResolver.IsCashAndCashEquivalentAccount(cashAccount) &&
                        line.Debit == taxLine.Credit && line.Credit == taxLine.Debit &&
                        line.BaseDebit == taxLine.BaseCredit && line.BaseCredit == taxLine.BaseDebit &&
                        string.Equals(line.Currency, taxLine.Currency, StringComparison.OrdinalIgnoreCase) &&
                        line.ExchangeRate == taxLine.ExchangeRate).ToArray();
                    if (candidates.Length != 1)
                        throw new InvalidOperationException($"Income-tax cash movement '{caption}' in journal {journal.EntryNo} requires exactly one equal-and-opposite same-currency cash-equivalent GL line; found {candidates.Length}.");
                    if (!consumedCashLines.Add((journal.Id, candidates[0].Id)))
                        throw new InvalidOperationException($"Income-tax cash movement '{caption}' reuses a cash-equivalent journal line for more than one tax-control movement.");
                    if (journal.EntryDate >= start && journal.EntryDate < endExclusive)
                        resolved.Add(new IncomeTaxCashFlowMovement(companyId, journal.Id, journal.EntryDate.Date,
                            taxLine.Id, candidates[0].Id, taxLine.GlAccountId, candidates[0].GlAccountId,
                            candidates[0].BaseDebit - candidates[0].BaseCredit, activityCategory, caption));
                }

                if (original.Status == JournalStatus.Posted && reversals.Length == 0)
                {
                    if (selectedJournal.Id != original.Id || selectedJournal.Status != JournalStatus.Posted)
                        throw new InvalidOperationException($"Income-tax cash movement '{caption}' has an invalid active journal lifecycle.");
                    RequireCashCounterpart(original, selectedLine);
                    continue;
                }

                if (original.Status != JournalStatus.Reversed || reversals.Length != 1 ||
                    reversals[0].Status != JournalStatus.Posted ||
                    !ReconciliationService.JournalReversesExactly(original, reversals[0]))
                    throw new InvalidOperationException($"Income-tax cash movement '{caption}' has missing, ambiguous or non-exact journal reversal evidence.");

                var reversal = reversals[0];
                var originalLine = selectedJournal.Id == original.Id
                    ? selectedLine
                    : original.Lines.SingleOrDefault(line =>
                        line.GlAccountId == selectedLine.GlAccountId &&
                        line.Debit == selectedLine.Credit && line.Credit == selectedLine.Debit &&
                        line.BaseDebit == selectedLine.BaseCredit && line.BaseCredit == selectedLine.BaseDebit &&
                        string.Equals(line.Currency, selectedLine.Currency, StringComparison.OrdinalIgnoreCase) &&
                        line.ExchangeRate == selectedLine.ExchangeRate);
                var reversalLine = selectedJournal.Id == reversal.Id
                    ? selectedLine
                    : reversal.Lines.SingleOrDefault(line =>
                        line.GlAccountId == selectedLine.GlAccountId &&
                        line.Debit == selectedLine.Credit && line.Credit == selectedLine.Debit &&
                        line.BaseDebit == selectedLine.BaseCredit && line.BaseCredit == selectedLine.BaseDebit &&
                        string.Equals(line.Currency, selectedLine.Currency, StringComparison.OrdinalIgnoreCase) &&
                        line.ExchangeRate == selectedLine.ExchangeRate);
                if (originalLine == null || reversalLine == null)
                    throw new InvalidOperationException($"Income-tax cash movement '{caption}' cannot resolve its exact tax-control reversal counterpart.");
                RequireCashCounterpart(original, originalLine);
                RequireCashCounterpart(reversal, reversalLine);
            }
        }
        return resolved.OrderBy(x => x.EntryDate).ThenBy(x => x.JournalEntryId)
            .ThenBy(x => x.TaxControlLineId).ToArray();
    }

    internal static async Task RequireIncomeTaxCashCounterpartEvidenceAsync(
        ApexErpDbContext db, Guid companyId, DateTime periodStart, DateTime periodEnd,
        JsonElement payload, SourceScheduleBasis basis, CancellationToken ct)
    {
        using var crossTenant = db.CrossTenantScope();
        await ResolveIncomeTaxCashFlowMovementsAsync(
            db, companyId, periodStart, periodEnd, payload, basis, ct);
    }

    internal static bool IsIncomeTaxRegisterFrameworkMatch(string? expectedFrameworkCode, string actualFrameworkCode) =>
        string.IsNullOrWhiteSpace(expectedFrameworkCode) ||
        string.Equals(expectedFrameworkCode.Trim(), actualFrameworkCode?.Trim(), StringComparison.OrdinalIgnoreCase);

    internal static async Task<IncomeTaxCashFlowEvidence> ResolvePublishedIncomeTaxCashFlowEvidenceAsync(
        ApexErpDbContext db, FrameworkAccountingRuleService frameworkRules,
        Guid companyId, DateTime periodStart, DateTime periodEnd, CancellationToken ct,
        Guid? rootCompanyId = null, string? expectedFrameworkCode = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(frameworkRules);
        if (!rootCompanyId.HasValue && db.CurrentCompanyId != companyId)
            throw new InvalidOperationException("Entity income-tax evidence must be resolved inside the authenticated company scope.");
        using var crossTenant = db.CrossTenantScope();
        IReadOnlyList<FrameworkSourceRegister> registers;
        if (rootCompanyId.HasValue)
        {
            var prefix = $"reporting.source-register.v1:{companyId:N}:";
            var values = await db.CompanySettings.IgnoreQueryFilters().AsNoTracking()
                .Where(setting => setting.CompanyId == companyId && setting.Key.StartsWith(prefix))
                .Select(setting => setting.Value).ToListAsync(ct);
            registers = values.Select(value =>
                    JsonSerializer.Deserialize<FrameworkSourceRegister>(value, new JsonSerializerOptions(JsonSerializerDefaults.Web)))
                .Where(register => register != null && register.CompanyId == companyId)
                .Cast<FrameworkSourceRegister>().ToArray();
        }
        else
        {
            registers = await frameworkRules.ListSourceRegistersAsync(companyId, ct);
        }
        var periodRegisters = registers.Where(register => register.Status == "Published" &&
            register.Draft.Kind == "income-tax" &&
            register.Draft.Start.Date == periodStart.Date &&
            register.Draft.End.Date == periodEnd.Date).ToArray();
        var matching = string.IsNullOrWhiteSpace(expectedFrameworkCode)
            ? periodRegisters
            : periodRegisters.Where(register => IsIncomeTaxRegisterFrameworkMatch(
                expectedFrameworkCode, register.Draft.Framework)).ToArray();
        if (!string.IsNullOrWhiteSpace(expectedFrameworkCode) && periodRegisters.Length > 0 && matching.Length == 0)
            throw new InvalidOperationException("The published income-tax source register framework does not match the selected reporting framework.");
        if (matching.Length != 1)
            throw new InvalidOperationException(matching.Length == 0
                ? "One independently published income-tax source register for the exact reporting period is required."
                : "Multiple published income-tax source registers cover the exact reporting period.");

        var register = matching[0];
        var draft = register.Draft;
        var policies = rootCompanyId.HasValue
            ? await frameworkRules.ListGroupEntityPoliciesAsync(
                rootCompanyId.Value, companyId, draft.Jurisdiction, draft.Framework, draft.Topic, ct)
            : await frameworkRules.ListAsync(
                companyId, draft.Jurisdiction, draft.Framework, draft.Topic, ct);
        var policy = policies.SingleOrDefault(item => item.RuleId == draft.PolicyId &&
            item.Status == "Published" && item.EffectiveFrom.Date <= periodStart.Date &&
            (!item.EffectiveTo.HasValue || item.EffectiveTo.Value.Date >= periodEnd.Date));
        if (policy == null)
            throw new InvalidOperationException("The published income-tax source register has no matching effective published accounting policy.");

        var executed = FrameworkAccountingRuleService.ExecutePublishedRegister(
            register, policy, companyId, periodStart, periodEnd);
        if (executed is not TaxScheduleResult taxResult ||
            !taxResult.CurrentTaxReconciled || !taxResult.CurrentTaxReceivableReconciled)
            throw new InvalidOperationException("The published income-tax schedule must reconcile both current-tax payable and current-tax receivable roll-forwards.");

        var input = draft.Payload.Deserialize<TaxScheduleInput>(new JsonSerializerOptions(JsonSerializerDefaults.Web))
            ?? throw new InvalidOperationException("The published income-tax schedule payload is invalid.");
        var basis = input.Basis;
        var companyQuery = rootCompanyId.HasValue
            ? db.Companies.IgnoreQueryFilters()
            : db.Companies;
        var functionalCurrency = await companyQuery.Where(company => company.Id == companyId)
            .Select(company => company.FunctionalCurrency).SingleOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(functionalCurrency) ||
            !basis.Currency.Equals(functionalCurrency.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The published income-tax source register currency must match the company's functional currency.");

        await RequireScheduleMovementLedgerBalancesAsync(
            db, companyId, periodStart, periodEnd, "income-tax", draft.Payload, basis, ct);
        var movements = await ResolveIncomeTaxCashFlowMovementsAsync(
            db, companyId, periodStart, periodEnd, draft.Payload, basis, ct);
        var taxControlAccountIds = (basis.LedgerMappings ?? Array.Empty<ScheduleLedgerMapping>())
            .SelectMany(mapping => mapping.AccountIds)
            .Concat((basis.MovementLedgerMappings ?? Array.Empty<ScheduleMovementLedgerMapping>())
                .SelectMany(mapping => mapping.AccountIds))
            .ToHashSet();
        return new IncomeTaxCashFlowEvidence(movements, taxControlAccountIds);
    }

    internal static void RequireScheduleMovementRateEvidence(string kind, JsonElement payload,
        SourceScheduleBasis basis, DateTime periodStart, DateTime periodEnd)
    {
        if (basis.SourceEvidenceReferences == null || basis.SourceEvidenceReferences.Count == 0 ||
            basis.SourceEvidenceReferences.Any(string.IsNullOrWhiteSpace))
            throw new InvalidOperationException("Movement FX evidence must resolve to the controlled register's source evidence references.");
        var movementAmounts = ResolveScheduleMovementAmounts(kind, payload);
        var evidence = basis.MovementRateEvidence ?? Array.Empty<ScheduleMovementRateEvidence>();
        var required = movementAmounts.Where(x => x.Amount != 0m).ToArray();
        if (evidence.Any(row => row is null || string.IsNullOrWhiteSpace(row.Caption)) ||
            required.Length != evidence.Count ||
            required.Any(item => evidence.Count(row =>
                row is not null && row.Caption.Equals(item.Caption, StringComparison.Ordinal) &&
                row.Amount == item.Amount &&
                !string.IsNullOrWhiteSpace(row.SourceReference) &&
                basis.SourceEvidenceReferences.Contains(row.SourceReference, StringComparer.Ordinal) &&
                (row.Caption.StartsWith("Opening ", StringComparison.Ordinal)
                    ? row.EffectiveDate.Date == periodStart.Date.AddDays(-1)
                    : row.EffectiveDate.Date >= periodStart.Date && row.EffectiveDate.Date <= periodEnd.Date)) != 1) ||
            evidence.Select(x => x.Caption).Distinct(StringComparer.Ordinal).Count() != evidence.Count)
            throw new InvalidOperationException("Every non-zero opening balance and period movement requires one matching amount, dated rate-evidence record and source reference; unsupported movement translation blocks group disclosure.");
    }

    internal static IReadOnlyList<(string Caption, decimal Amount)> ResolveScheduleMovementAmounts(
        string kind, JsonElement payload)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var movements = kind switch
        {
            "leases" => LeaseMovements(payload.Deserialize<LeaseScheduleInput>(options)),
            "income-tax" => TaxMovements(payload.Deserialize<TaxScheduleInput>(options)),
            "employee-benefits" => ActuarialMovements(payload.Deserialize<ActuarialScheduleInput>(options)),
            "fair-value" => FairValueMovements(payload.Deserialize<FairValueScheduleInput>(options)),
            "credit-loss" => CreditLossMovements(payload.Deserialize<CreditLossRegisterInput>(options)),
            _ => throw new InvalidOperationException($"Unsupported source register kind '{kind}'.")
        };
        return movements.Where(x => x.Amount != 0m).ToArray();

        static IReadOnlyList<(string Caption, decimal Amount)> CreditLossMovements(CreditLossRegisterInput? input)
        {
            if (input == null) throw new InvalidOperationException("Credit-loss schedule payload is invalid.");
            var measured = FrameworkCreditLossModel.Calculate(new CreditLossModelPolicy(
                input.Basis.ApprovedPolicyRuleId, FrameworkCreditLossModel.FrameworkForMethod(input.Method),
                input.Method, input.ApprovalEvidence),
                input.Exposures);
            var rollForward = FrameworkCreditLossModel.ReconcileAllowanceRollForward(
                input.RollForward, measured.Allowance, input.Basis.SourceEvidenceReferences);
            return new[]
            {
                ("Opening credit loss allowance", rollForward.OpeningAllowance),
                ("Credit loss impairment charge", rollForward.ImpairmentCharge),
                ("Credit loss write-offs", rollForward.WriteOffs),
                ("Credit loss recoveries", rollForward.Recoveries),
                ("Credit loss foreign exchange movement", rollForward.ForeignExchangeMovement)
            };
        }

        static IReadOnlyList<(string Caption, decimal Amount)> LeaseMovements(LeaseScheduleInput? input)
        {
            if (input == null) throw new InvalidOperationException("Lease schedule payload is invalid.");
            var l = input.Liability; var r = input.RightOfUseAsset;
            return new[]
            {
                ("Opening lease liability", l.Opening), ("Lease liability additions", l.Additions),
                ("Lease liability interest accretion", l.InterestAccretion), ("Lease liability remeasurements", l.Remeasurements),
                ("Lease liability foreign exchange movement", l.ForeignExchangeMovement), ("Lease liability payments", l.Payments),
                ("Lease liability derecognitions", l.Derecognitions), ("Opening right-of-use asset", r.Opening),
                ("Right-of-use asset additions", r.Additions), ("Right-of-use asset remeasurements", r.Remeasurements),
                ("Right-of-use asset foreign exchange movement", r.ForeignExchangeMovement),
                ("Right-of-use asset depreciation", r.Depreciation), ("Right-of-use asset impairment", r.Impairment),
                ("Right-of-use asset disposals", r.Disposals)
            };
        }
        static IReadOnlyList<(string Caption, decimal Amount)> TaxMovements(TaxScheduleInput? input)
        {
            if (input == null) throw new InvalidOperationException("Tax schedule payload is invalid.");
            var x = input.CurrentTax;
            var currentTaxMovements = new[]
            {
                ("Opening current tax payable", x.OpeningPayable), ("Current tax expense movement", x.CurrentTaxExpense),
                ("Prior period tax adjustment", x.PriorPeriodAdjustment), ("Current tax paid", x.TaxPaid),
                ("Current tax withholding credits", x.WithholdingCredits)
            };
            var receivable = input.CurrentTaxReceivable
                ?? throw new InvalidOperationException("Current-tax receivable roll-forward is required.");
            var currentTaxReceivableMovements = new[]
            {
                ("Opening current tax receivable", receivable.OpeningReceivable),
                ("Additional current tax prepayments", receivable.AdditionalPrepayments),
                ("Current tax refunds received", receivable.RefundsReceived),
                ("Current tax receivable applied against payable", receivable.AppliedAgainstPayable)
            };
            var deferredTaxMovements = (input.DeferredTaxRollForwards ?? Array.Empty<DeferredTaxRollForward>())
                .SelectMany(row => new[]
                {
                    ($"Opening deferred tax asset {row.Jurisdiction}/{row.TaxAuthority}", row.OpeningDeferredTaxAsset),
                    ($"Deferred tax asset originations {row.Jurisdiction}/{row.TaxAuthority}", row.AssetOriginations),
                    ($"Deferred tax asset reversals {row.Jurisdiction}/{row.TaxAuthority}", row.AssetReversals),
                    ($"Deferred tax asset foreign exchange movement {row.Jurisdiction}/{row.TaxAuthority}", row.AssetForeignExchangeMovement),
                    ($"Opening deferred tax liability {row.Jurisdiction}/{row.TaxAuthority}", row.OpeningDeferredTaxLiability),
                    ($"Deferred tax liability originations {row.Jurisdiction}/{row.TaxAuthority}", row.LiabilityOriginations),
                    ($"Deferred tax liability reversals {row.Jurisdiction}/{row.TaxAuthority}", row.LiabilityReversals),
                    ($"Deferred tax liability foreign exchange movement {row.Jurisdiction}/{row.TaxAuthority}", row.LiabilityForeignExchangeMovement)
                });
            return currentTaxMovements.Concat(currentTaxReceivableMovements)
                .Concat(deferredTaxMovements).ToArray();
        }
        static IReadOnlyList<(string Caption, decimal Amount)> ActuarialMovements(ActuarialScheduleInput? input)
        {
            if (input == null) throw new InvalidOperationException("Actuarial schedule payload is invalid.");
            var o = input.Obligation; var p = input.PlanAssets;
            return new[]
            {
                ("Opening defined benefit obligation", o.OpeningObligation), ("Current service cost", o.CurrentServiceCost),
                ("Past service cost", o.PastServiceCost), ("Defined benefit interest cost", o.InterestCost),
                ("Actuarial obligation loss", o.ActuarialLoss), ("Actuarial obligation gain", o.ActuarialGain),
                ("Defined benefit benefits paid", o.BenefitsPaid), ("Defined benefit obligation foreign exchange movement", o.ForeignExchangeMovement),
                ("Opening plan assets", p.OpeningFairValue), ("Employer plan contributions", p.EmployerContributions),
                ("Employee plan contributions", p.EmployeeContributions), ("Plan asset interest income", p.InterestIncome),
                ("Plan asset remeasurement gain", p.RemeasurementGain), ("Plan asset remeasurement loss", p.RemeasurementLoss),
                ("Plan asset benefits paid", p.BenefitsPaid), ("Plan asset foreign exchange movement", p.ForeignExchangeMovement)
            };
        }
        static IReadOnlyList<(string Caption, decimal Amount)> FairValueMovements(FairValueScheduleInput? input)
        {
            if (input == null) throw new InvalidOperationException("Fair-value schedule payload is invalid.");
            var x = input.LevelThreeMovement;
            var assetMovements = new[]
            {
                ("Opening Level 3 fair value", x.Opening), ("Level 3 gains in profit or loss", x.GainsInProfitOrLoss),
                ("Level 3 gains in other comprehensive income", x.GainsInOtherComprehensiveIncome),
                ("Level 3 purchases", x.Purchases), ("Level 3 issues", x.Issues),
                ("Level 3 settlements", x.Settlements), ("Level 3 sales", x.Sales),
                ("Transfers into Level 3", x.TransfersIntoLevelThree), ("Transfers out of Level 3", x.TransfersOutOfLevelThree)
            };
            if (input.LevelThreeLiabilityMovement == null) return assetMovements;
            var liability = input.LevelThreeLiabilityMovement;
            var liabilityMovements = new[]
            {
                ("Opening Level 3 fair value liabilities", liability.Opening),
                ("Level 3 liability gains in profit or loss", liability.GainsInProfitOrLoss),
                ("Level 3 liability gains in other comprehensive income", liability.GainsInOtherComprehensiveIncome),
                ("Level 3 liability purchases", liability.Purchases),
                ("Level 3 liability issues", liability.Issues),
                ("Level 3 liability settlements", liability.Settlements),
                ("Level 3 liability sales", liability.Sales),
                ("Transfers into Level 3 liabilities", liability.TransfersIntoLevelThree),
                ("Transfers out of Level 3 liabilities", liability.TransfersOutOfLevelThree)
            };
            return assetMovements.Concat(liabilityMovements).ToArray();
        }
    }

    internal static SourceScheduleBasis? ResolveSourceScheduleBasis(string kind, JsonElement payload)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        return kind switch
        {
            "credit-loss" => payload.Deserialize<CreditLossRegisterInput>(options)?.Basis,
            "leases" => payload.Deserialize<LeaseScheduleInput>(options)?.Basis,
            "income-tax" => payload.Deserialize<TaxScheduleInput>(options)?.Basis,
            "employee-benefits" => payload.Deserialize<ActuarialScheduleInput>(options)?.Basis,
            "fair-value" => payload.Deserialize<FairValueScheduleInput>(options)?.Basis,
            _ => throw new InvalidOperationException($"Unsupported source register kind '{kind}'.")
        };
    }

    internal static async Task RequireScheduleLedgerBalancesAsync(ApexErpDbContext db, Guid company,
        DateTime end, SourceScheduleBasis basis, IReadOnlyList<(string Caption, decimal Amount)> amounts,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ScheduleLedgerReconciliation.ValidateMappings(basis.LedgerMappings, amounts);
        var mappings = basis.LedgerMappings;
        var ids = mappings.SelectMany(m => m.AccountIds).ToArray();
        using var scope = db.CrossTenantScope();
        var accounts = await db.GlAccounts.IgnoreQueryFilters().AsNoTracking()
            .Where(a => ids.Contains(a.Id) && a.CompanyId == company)
            .Select(a => a.Id).ToListAsync(ct);
        if (accounts.Count != ids.Length)
            throw new InvalidOperationException("A mapped ledger account is missing or belongs to another company.");
        var endExclusive = ReportingDates.EndExclusive(end);
        var sourceJournalIds = await db.JournalLines.IgnoreQueryFilters().AsNoTracking()
            .Where(line => ids.Contains(line.GlAccountId) && line.JournalEntry!.CompanyId == company &&
                (line.JournalEntry.Status == JournalStatus.Posted || line.JournalEntry.Status == JournalStatus.Reversed) &&
                line.JournalEntry.EntryDate < endExclusive)
            .Select(line => line.JournalEntryId).Distinct().ToArrayAsync(ct);
        await ReconciliationService.EnsureSelectedJournalReversalEvidenceAsync(
            db.JournalEntries, company, sourceJournalIds, ct,
            "Framework source schedule closing balances");
        var balances = await db.JournalLines.IgnoreQueryFilters().AsNoTracking()
            .Where(l => ids.Contains(l.GlAccountId) && l.JournalEntry!.CompanyId == company &&
                (l.JournalEntry.Status == JournalStatus.Posted || l.JournalEntry.Status == JournalStatus.Reversed) &&
                l.JournalEntry.EntryDate < endExclusive)
            .GroupBy(l => l.GlAccountId)
            .Select(g => new { AccountId = g.Key, Debit = g.Sum(l => l.BaseDebit), Credit = g.Sum(l => l.BaseCredit) })
            .ToListAsync(ct);
        ScheduleLedgerReconciliation.RequireBalances(mappings, amounts,
            balances.ToDictionary(b => b.AccountId, b => (b.Debit, b.Credit)));
    }

    private async Task<GroupNotesDisclosureResult> AttachExpectedCreditLossSchedulesAsync(
        Guid parentCompanyId, DateTime periodEnd, string jurisdictionCode, string frameworkCode,
        GroupNotesDisclosureResult notes, CancellationToken ct)
    {
        if (_frameworkAccountingRules == null)
            return notes with { EntitySchedules = notes.EntitySchedules.Select(x => x with
            {
                Notes = x.Notes with { ExpectedCreditLossScheduleStatus = "Framework accounting policy service is unavailable." }
            }).ToArray() };
        var normalizedFramework = frameworkCode.Trim().ToUpperInvariant().Replace('-', '_').Replace(' ', '_');
        if (normalizedFramework != "IFRS")
            return notes with { EntitySchedules = notes.EntitySchedules.Select(x => x with
            {
                Notes = x.Notes with { ExpectedCreditLossScheduleStatus =
                    "IFRS 9 provision-matrix calculation is not applicable to this selected group framework; apply the entity's own approved credit-loss model." }
            }).ToArray() };

        var companyIds = notes.EntitySchedules.Select(x => x.CompanyId).ToArray();
        Dictionary<Guid, (string Jurisdiction, string Framework)> profiles = new();
        var hasAnyProfiles = false;
        using (_db.CrossTenantScope())
        {
            var tenantId = await _db.Companies.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.Id == parentCompanyId).Select(x => x.TenantId).SingleOrDefaultAsync(ct);
            if (tenantId.HasValue)
            {
                var rows = await _db.TenantJurisdictions.IgnoreQueryFilters().AsNoTracking()
                    .Where(x => x.TenantId == tenantId.Value && x.CompanyId.HasValue &&
                        companyIds.Contains(x.CompanyId.Value)).ToListAsync(ct);
                hasAnyProfiles = rows.Count > 0;
                foreach (var group in rows.Where(x =>
                    string.Equals(x.ConfigurationStatus, "Verified", StringComparison.OrdinalIgnoreCase))
                    .GroupBy(x => x.CompanyId!.Value))
                {
                    var primary = group.Where(x => x.IsPrimary).ToArray();
                    var selected = primary.Length == 1 ? primary[0] :
                        primary.Length == 0 && group.Count() == 1 ? group.Single() : null;
                    if (selected != null)
                        profiles[group.Key] = (selected.CountryCode.Trim().ToUpperInvariant(),
                            selected.ReportingFramework.Trim().ToUpperInvariant().Replace('-', '_').Replace(' ', '_'));
                }
            }
        }

        var updated = new List<GroupEntityNotesDisclosure>();
        foreach (var entity in notes.EntitySchedules)
        {
            var jurisdiction = jurisdictionCode.Trim().ToUpperInvariant();
            var framework = normalizedFramework;
            if (hasAnyProfiles)
            {
                if (!profiles.TryGetValue(entity.CompanyId, out var profile))
                {
                    updated.Add(entity with { Notes = entity.Notes with
                    {
                        ExpectedCreditLossScheduleStatus = "No verified, unambiguous entity jurisdiction/framework profile; ECL schedule not executed."
                    }});
                    continue;
                }
                jurisdiction = profile.Jurisdiction;
                framework = profile.Framework;
            }
            if (framework != "IFRS")
            {
                updated.Add(entity with { Notes = entity.Notes with
                {
                    ExpectedCreditLossScheduleStatus = $"Entity framework {framework} requires its own approved credit-loss method; IFRS 9 ECL matrix was not applied."
                }});
                continue;
            }

            try
            {
                var policies = await _frameworkAccountingRules.ListGroupEntityPoliciesAsync(
                    parentCompanyId, entity.CompanyId, jurisdiction, framework, "financial-instruments", ct);
                var policy = policies.Where(x => x.Status == "Published" && x.ApprovedBy.HasValue &&
                        x.ApprovedAt.HasValue && x.PublishedAt.HasValue &&
                        x.EffectiveFrom.Date <= periodEnd.Date &&
                        (!x.EffectiveTo.HasValue || x.EffectiveTo.Value.Date >= periodEnd.Date) &&
                        FrameworkSourceScheduleEngine.IsEclProvisionMatrixSupported(x.FrameworkCode, x.TopicCode,
                            x.ExecutableTreatmentCode ?? string.Empty))
                    .OrderByDescending(x => x.IsLocalOverride).ThenByDescending(x => x.EffectiveFrom)
                    .ThenByDescending(x => x.Version).FirstOrDefault();
                if (policy == null || string.IsNullOrWhiteSpace(policy.TreatmentParametersJson))
                {
                    updated.Add(entity with { Notes = entity.Notes with
                    {
                        ExpectedCreditLossScheduleStatus = "No published, approved and effective IFRS 9 ECL provision matrix exists for this entity and reporting date."
                    }});
                    continue;
                }
                var parameters = JsonSerializer.Deserialize<EclPolicyTreatmentParameters>(
                    policy.TreatmentParametersJson, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                if (parameters?.Scenarios == null)
                {
                    updated.Add(entity with { Notes = entity.Notes with
                    {
                        ExpectedCreditLossScheduleStatus = "The published IFRS 9 ECL policy has no valid scenario matrix."
                    }});
                    continue;
                }
                var ecl = await _notes.CalculateReceivableExpectedCreditLossAsync(
                    entity.CompanyId, policy.RuleId, periodEnd, parameters.Scenarios, ct);
                updated.Add(entity with { Notes = entity.Notes with
                {
                    ExpectedCreditLossSchedule = ecl,
                    ExpectedCreditLossScheduleStatus = $"Executed from posted AR subledger ageing under approved policy {policy.RuleId} version {policy.Version}; source exposures total {ecl.GrossExposure:N2} {entity.FunctionalCurrency} and weighted lifetime ECL is {ecl.WeightedExpectedCreditLoss:N2}."
                }});
            }
            catch (InvalidOperationException ex)
            {
                updated.Add(entity with { Notes = entity.Notes with
                {
                    ExpectedCreditLossScheduleStatus = $"ECL schedule blocked: {ex.Message}"
                }});
            }
            catch (JsonException)
            {
                updated.Add(entity with { Notes = entity.Notes with
                {
                    ExpectedCreditLossScheduleStatus = "ECL schedule blocked: the published policy scenario matrix is malformed."
                }});
            }
        }
        var translatedAmounts = notes.TranslatedAmounts.ToList();
        var rateEvidence = notes.RateEvidence.ToList();
        var translationExceptions = notes.TranslationExceptions.ToList();
        var groupIds = updated.Select(x => x.CompanyId).ToArray();
        var endExclusive = ReportingDates.EndExclusive(periodEnd);
        List<ExchangeRate> rates;
        using (_db.CrossTenantScope())
        {
            rates = await _db.ExchangeRates.IgnoreQueryFilters()
                .Where(x => groupIds.Contains(x.CompanyId) && x.RateDate < endExclusive && x.Rate > 0m)
                .ToListAsync(ct);
        }
        foreach (var entity in updated.Where(x => x.Notes.ExpectedCreditLossSchedule != null))
        {
            var ecl = entity.Notes.ExpectedCreditLossSchedule!;
            var from = entity.FunctionalCurrency.Trim().ToUpperInvariant();
            var to = notes.PresentationCurrency.Trim().ToUpperInvariant();
            decimal appliedRate;
            if (from == to) appliedRate = 1m;
            else
            {
                var direct = rates.Where(x => x.CompanyId == entity.CompanyId &&
                    x.FromCurrency.Equals(from, StringComparison.OrdinalIgnoreCase) &&
                    x.ToCurrency.Equals(to, StringComparison.OrdinalIgnoreCase));
                var inverse = rates.Where(x => x.CompanyId == entity.CompanyId &&
                    x.FromCurrency.Equals(to, StringComparison.OrdinalIgnoreCase) &&
                    x.ToCurrency.Equals(from, StringComparison.OrdinalIgnoreCase));
                var selected = ExchangeRateResolver.SelectEffectiveRate(direct, inverse, periodEnd.Date);
                if (selected == null)
                {
                    translationExceptions.Add($"Expected credit loss allowance for {entity.CompanyName} has no effective {from}/{to} closing rate on or before {periodEnd:yyyy-MM-dd}; its group note amount was not translated.");
                    continue;
                }
                appliedRate = selected.IsInverse ? 1m / selected.Rate.Rate : selected.Rate.Rate;
                rateEvidence.Add(new GroupNoteRateEvidence(entity.CompanyId, entity.CompanyName,
                    from, to, periodEnd.Date, selected.Rate.RateDate.Date, selected.Rate.Rate,
                    appliedRate, selected.IsInverse, selected.Rate.IsManualOverride,
                    selected.Rate.RateSource, selected.Rate.SourceReference));
            }
            translatedAmounts.Add(new GroupNoteTranslatedAmount(entity.CompanyId, entity.CompanyName,
                "Expected credit loss allowance", "Weighted lifetime ECL provision matrix",
                from, periodEnd.Date, "Reporting-date closing rate",
                ecl.WeightedExpectedCreditLoss,
                Math.Round(ecl.WeightedExpectedCreditLoss * appliedRate, 6), appliedRate));
        }
        var consolidatedAmounts = translatedAmounts
            .GroupBy(x => new { x.Schedule, x.Description })
            .Select(group => new GroupNoteConsolidatedAmount(group.Key.Schedule, group.Key.Description,
                notes.PresentationCurrency, group.Sum(x => x.PresentationAmount),
                group.Select(x => x.CompanyId).Distinct().Count()))
            .OrderBy(x => x.Schedule).ThenBy(x => x.Description, StringComparer.Ordinal).ToArray();
        var disclosures = notes.ConsolidationDisclosures.ToList();
        if (translatedAmounts.Any(x => x.Schedule == "Expected credit loss allowance"))
            disclosures.Add("Approved entity-level IFRS 9 weighted lifetime ECL schedules are translated at the reporting-date closing rate and aggregated separately; source functional-currency calculations and applied rate evidence remain available for review.");
        return notes with
        {
            EntitySchedules = updated,
            TranslatedAmounts = translatedAmounts,
            RateEvidence = rateEvidence,
            TranslationExceptions = translationExceptions,
            ConsolidationDisclosures = disclosures,
            AmountsTranslatedToPresentationCurrency = notes.AmountsTranslatedToPresentationCurrency &&
                translationExceptions.Count == 0,
            ConsolidatedAmounts = consolidatedAmounts
        };
    }

    private async Task<IReadOnlyList<GroupQualitativeDisclosureChecklistLine>> BuildQualitativeDisclosureChecklistAsync(
        Guid parentCompanyId, GroupNotesDisclosureResult notes, string? frameworkCode, string? jurisdictionCode,
        CancellationToken ct)
    {
        var normalizedJurisdiction = string.IsNullOrWhiteSpace(jurisdictionCode)
            ? null
            : jurisdictionCode.Trim().ToUpperInvariant();
        var normalizedFramework = string.IsNullOrWhiteSpace(frameworkCode)
            ? null
            : frameworkCode.Trim().ToUpperInvariant().Replace('-', '_').Replace(' ', '_');
        bool IsApplicableFrameworkTemplate(string code, string? applicableFramework, string? applicableJurisdiction)
        {
            if (applicableFramework == null) return true;
            if (code == "PAAB-ADOPTION-REGISTER") return applicableJurisdiction == "ZW";
            if (code.StartsWith("GROUP-IFRS-SME", StringComparison.Ordinal) ||
                code.StartsWith("IFRS-SME", StringComparison.Ordinal))
                return applicableFramework == "IFRS_FOR_SME";
            if (code.StartsWith("GROUP-IFRS", StringComparison.Ordinal) ||
                code.StartsWith("IFRS-", StringComparison.Ordinal) || code.StartsWith("IAS-", StringComparison.Ordinal))
                return applicableFramework == "IFRS";
            if (code.StartsWith("US-GAAP-", StringComparison.Ordinal) || code.StartsWith("GROUP-US-GAAP-", StringComparison.Ordinal))
                return applicableFramework == "US_GAAP";
            if (code is "IPSAS-CASH-BASIS-PACK" or "GROUP-IPSAS-CASH-BASIS")
                return applicableFramework == "IPSAS_CASH";
            if (code.StartsWith("IPSAS-", StringComparison.Ordinal) || code.StartsWith("GROUP-IPSAS-", StringComparison.Ordinal))
                return applicableFramework == "IPSAS_ACCRUAL";
            return true;
        }
        var entityTemplates = new (string Code, string Title, bool Required, string Applicability)[]
        {
            ("BASIS-OF-PREPARATION", "Basis of preparation and accounting policies", true, "Required for every reporting entity"),
            ("SIGNIFICANT-JUDGEMENTS", "Significant accounting judgements", true, "Required where management has made material judgements"),
            ("ESTIMATION-UNCERTAINTY", "Sources of estimation uncertainty", true, "Required where estimates could materially affect carrying amounts"),
            ("GOING-CONCERN", "Going concern assessment", true, "Required for every reporting entity"),
            ("SUBSEQUENT-EVENTS", "Events after the reporting period", true, "Required for every reporting entity"),
            ("COMMITMENTS", "Capital and other commitments", true, "Required for every reporting entity"),
            ("CONTINGENCIES", "Contingent liabilities and assets", true, "Required for every reporting entity"),
            ("RELATED-PARTIES", "Related party relationships and transactions", true, "Required for every reporting entity"),
            ("REVENUE-DISAGGREGATION", "Revenue disaggregation and contract balances", false, "Assess against the effective revenue framework and materiality"),
            ("LEASES", "Lease arrangements and commitments", false, "Assess whether lease arrangements exist"),
            ("FINANCIAL-INSTRUMENTS-RISK", "Financial instrument and liquidity risk", false, "Assess financial instrument exposure and risk"),
            ("FAIR-VALUE", "Fair value measurements and hierarchy", false, "Assess whether fair value measurements are material"),
            ("INCOME-TAX", "Current and deferred income tax", false, "Assess under the entity's applicable tax framework"),
            ("EMPLOYEE-BENEFITS", "Employee benefit obligations", false, "Assess defined benefit and other employee obligations"),
            ("SEGMENTS", "Operating or service segments", false, "Assess the applicable framework's segment disclosure requirements"),
            ("CASH-COMPONENTS", "Cash and cash-equivalent components, eligibility and statement reconciliation", true, "Required: assess cash-equivalent eligibility, reconcile cash components to the statement of financial position and cash-flow statement, and retain the supporting account/instrument schedule"),
            ("CASH-RESTRICTIONS", "Restricted and unavailable cash", true, "IAS 7 requires disclosure of significant cash and cash-equivalent balances unavailable for use by the group; record the amounts and reasons or an evidenced confirmation that none exist"),
            ("IAS-7-SUPPLIER-FINANCE", "Supplier-finance arrangements, carrying amounts, provider payments and non-cash movements", true, "IFRS entities: assess IAS 7.44F–44H terms, opening/closing carrying amounts, provider-settled supplier amounts, due-date ranges and non-cash changes"),
            ("INVENTORY", "Inventory valuation and write-downs", false, "Assess inventory balances and net realisable value"),
            ("PPE", "Property, plant and equipment movements", false, "Assess material asset classes and measurement bases"),
            ("PAAB-ADOPTION-REGISTER", "Zimbabwe PAAB adoption and local pronouncement precedence", false, "Required for Zimbabwe entities; record the effective local instrument and any applicable Gazette pronouncements"),
            ("IPSAS-BUDGET-COMPARISON", "Approved budget, actual and reconciliation", false, "Assess for public-sector entities applying IPSAS 24"),
            ("IPSAS-NON-EXCHANGE-REVENUE", "Non-exchange revenue and transfer income", false, "Assess for public-sector entities with non-exchange transactions"),
            ("IPSAS-SERVICE-CONCESSIONS", "Service concession arrangements", false, "Assess for public-sector entities party to service concession arrangements"),
            ("IPSAS-HERITAGE-ASSETS", "Heritage assets", false, "Assess for public-sector entities holding heritage assets"),

            // Framework-specific entity disclosures are deliberately separate. The group
            // pack does not infer the reporting framework from a chart of accounts or a
            // company name; each item remains an applicability assessment until the entity's
            // effective reporting profile and materiality judgement are evidenced.
            ("IFRS-18-PRESENTATION-MPM", "IFRS 18 presentation, operating categories and MPM reconciliations", false, "IFRS entities: assess IFRS 18 effective-date applicability, operating categories, unusual items and management-defined performance measures"),
            ("IFRS-15-REVENUE", "IFRS 15 revenue disaggregation, contract balances and obligations", false, "IFRS entities: assess material customer contracts, performance obligations and contract asset/liability movements"),
            ("IFRS-16-LEASES", "IFRS 16 lease liabilities, right-of-use assets and maturity analysis", false, "IFRS entities: assess lease population, exemptions, variable payments and maturity disclosures"),
            ("IFRS-7-9-FINANCIAL-INSTRUMENTS", "IFRS 7/9 financial instrument classes, ECL and liquidity/market risk", false, "IFRS entities: assess classification, impairment, hedge accounting and quantitative risk disclosures"),
            ("IAS-12-INCOME-TAX", "IAS 12 current/deferred tax and uncertain tax positions", false, "IFRS entities: assess temporary differences, rate reconciliation and tax uncertainty"),
            ("IAS-19-EMPLOYEE-BENEFITS", "IAS 19 employee benefits and actuarial remeasurement", false, "IFRS entities: assess defined benefit obligations, plan assets, assumptions and sensitivity"),
            ("IFRS-3-10-BUSINESS-COMBINATIONS", "IFRS 3 business combinations and IFRS 10 control/consolidation", false, "IFRS groups: assess acquisition accounting, goodwill, NCI, structured entities and changes in control"),
            ("IFRS-SME-GROUP-AND-NOTES", "IFRS for SMEs group reporting and Section-specific disclosures", false, "IFRS for SMEs entities: assess Sections 9, 11/12, 17, 20, 23, 28, 29, 33 and 34 under the effective edition"),
            ("IFRS-SME-THIRD-EDITION-TRANSITION", "IFRS for SMEs third-edition transition and early-application disclosures", false, "IFRS for SMEs entities: assess effective date, transition method, permitted exceptions and early-application eligibility"),
            ("IFRS-SME-SECTION-34", "IFRS for SMEs specialised activities", false, "IFRS for SMEs entities: assess agriculture, extractive activities and service concessions where applicable"),
            ("US-GAAP-ASC-810-CONSOLIDATION", "ASC 810 consolidation, VIE and NCI disclosures", false, "US GAAP groups: assess voting-interest entities, variable-interest entities and consolidation conclusions"),
            ("US-GAAP-ASC-805-BUSINESS-COMBINATIONS", "ASC 805 business combinations and goodwill disclosures", false, "US GAAP groups: assess acquisition-date recognition, measurement-period adjustments and goodwill impairment"),
            ("US-GAAP-606-842-REVENUE-LEASES", "ASC 606 revenue and ASC 842 lease disclosures", false, "US GAAP entities: assess contract balances, disaggregation, lease maturity and expense disclosures"),
            ("US-GAAP-740-715-TAX-BENEFITS", "ASC 740 income taxes and ASC 715 employee benefits", false, "US GAAP entities: assess uncertain tax positions, deferred tax valuation allowances and benefit-plan obligations"),
            ("US-GAAP-820-850-FAIRVALUE-RELATEDPARTY", "ASC 820 fair value and ASC 850 related-party disclosures", false, "US GAAP entities: assess valuation hierarchy, related-party relationships and transactions"),
            ("IPSAS-35-36-38-GROUP", "IPSAS 35/36/38 controlled entities, associates and other interests", false, "Accrual IPSAS groups: assess control, investment entities, associates, joint arrangements and interests in other entities"),
            ("IPSAS-24-BUDGET", "IPSAS 24 original/final budget, actual and basis reconciliation", false, "IPSAS entities: assess approved budget presentation and reconciliation to financial-statement basis"),
            ("IPSAS-CASH-BASIS-PACK", "IPSAS cash-basis statement pack, controlled entities and third-party payments", false, "Cash-basis IPSAS entities: assess cash receipts/payments, comparatives, controlled entities, third-party payments and required notes"),
            ("IPSAS-41-FINANCIAL-INSTRUMENTS", "IPSAS 41 financial instruments and credit/liquidity risk", false, "IPSAS entities: assess classification, impairment and risk disclosures"),
            ("IPSAS-43-LEASES", "IPSAS 43 leases and transition disclosures", false, "IPSAS entities: assess lessee/right-of-use and lessor disclosures under effective adoption dates"),
            ("IPSAS-47-48-REVENUE-TRANSFERS", "IPSAS 47 revenue and IPSAS 48 transfer expenses", false, "IPSAS entities: assess exchange/non-exchange revenue, binding arrangements and transfer-provider obligations"),
            ("IPSAS-39-EMPLOYEE-BENEFITS", "IPSAS 39 employee benefits and actuarial disclosures", false, "IPSAS entities: assess defined benefit, multi-employer and other long-term employee obligations"),

            ("IFRS-13-FAIR-VALUE", "IFRS 13 fair value hierarchy and valuation disclosures", false, "IFRS entities: assess recurring/non-recurring measurements, hierarchy transfers and valuation inputs"),
            ("IFRS-SME-FAIR-VALUE", "IFRS for SMEs fair value measurements and financial instrument disclosures", false, "IFRS for SMEs entities: assess measurement requirements under the effective edition"),
            ("IPSAS-46-MEASUREMENT", "IPSAS 46 measurement bases and fair value disclosures", false, "IPSAS entities: assess measurement bases, valuation techniques and fair value hierarchy disclosures"),
            ("IPSAS-45-PPE", "IPSAS 45 property, plant and equipment", false, "IPSAS entities: assess asset classes, heritage/specialised assets, measurement and reconciliation")
        };
        var groupTemplates = new (string Code, string Title, bool Required, string Applicability)[]
        {
            ("GROUP-COMPOSITION", "Group structure, controlled entities and changes in composition", true, "Required for every consolidated group"),
            ("CONSOLIDATION-POLICIES", "Basis of consolidation and uniform accounting policies", true, "Required for every consolidated group"),
            ("NCI", "Non-controlling interests and ownership attribution", true, "Required for every consolidated group with non-wholly-owned interests"),
            ("FX-TRANSLATION", "Foreign operations, functional currencies and translation reserve", true, "Required where group entities have different functional currencies"),
            ("INTERCOMPANY-ELIMINATIONS", "Intra-group balances, transactions and unrealised profits", true, "Required for every consolidated group"),
            ("GROUP-DIVIDENDS", "Parent, non-controlling interest and intra-group distributions", true, "Required where distributions occurred or are material"),
            ("GROUP-IFRS10-CONTROL-NCI", "IFRS 10 control conclusions, investment entities, structured entities and NCI", false, "IFRS groups: assess control, substantive rights, de facto control, structured entities and NCI attribution"),
            ("GROUP-IFRS3-BUSINESS-COMBINATIONS", "IFRS 3 acquisition accounting, goodwill and measurement-period disclosures", false, "IFRS groups: assess acquisitions, disposals, contingent consideration, goodwill and measurement-period adjustments"),
            ("GROUP-IFRS-SME-SECTION9", "IFRS for SMEs Section 9 consolidated and combined financial statements", false, "IFRS for SMEs groups: assess control, consolidation exemptions and combined financial statements"),
            ("GROUP-US-GAAP-ASC810-VIE", "ASC 810 voting-interest entities, VIEs and primary-beneficiary conclusions", false, "US GAAP groups: assess VIE identification, primary beneficiary, restrictions and NCI"),
            ("GROUP-US-GAAP-ASC805", "ASC 805 acquisition method, goodwill and business-combination disclosures", false, "US GAAP groups: assess acquisition-date recognition, measurement-period adjustments and goodwill"),
            ("GROUP-IPSAS35-36-37", "IPSAS 35/36/37 controlled entities, associates and joint arrangements", false, "IPSAS groups: assess control, investment entities, associates and joint arrangements"),
            ("GROUP-IPSAS-CASH-BASIS", "IPSAS cash-basis controlled entities and third-party payments", false, "IPSAS cash-basis groups: assess controlled entities, cash receipts/payments, third-party payments and required notes")
        };
        groupTemplates = groupTemplates.Where(template => IsApplicableFrameworkTemplate(template.Code, normalizedFramework, normalizedJurisdiction)).ToArray();
        var entityIds = notes.EntitySchedules.Select(x => x.CompanyId).Distinct().ToArray();
        var entityProfiles = new Dictionary<Guid, (string Jurisdiction, string Framework)>();
        var hasAnyProfileRows = false;
        using (_db.CrossTenantScope())
        {
            var rootTenantId = await _db.Companies.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.Id == parentCompanyId).Select(x => x.TenantId).SingleOrDefaultAsync(ct);
            if (rootTenantId.HasValue)
            {
                var rows = await _db.TenantJurisdictions.IgnoreQueryFilters().AsNoTracking()
                    .Where(x => x.TenantId == rootTenantId.Value && x.CompanyId.HasValue &&
                        entityIds.Contains(x.CompanyId.Value))
                    .OrderByDescending(x => x.IsPrimary).ThenBy(x => x.CountryCode)
                    .ToListAsync(ct);
                hasAnyProfileRows = rows.Count > 0;
                var verifiedRows = rows.Where(x =>
                    string.Equals(x.ConfigurationStatus, "Verified", StringComparison.OrdinalIgnoreCase));
                foreach (var group in verifiedRows.GroupBy(x => x.CompanyId!.Value))
                {
                    var primaryProfiles = group.Where(x => x.IsPrimary).ToArray();
                    var selected = primaryProfiles.Length == 1
                        ? primaryProfiles[0]
                        : primaryProfiles.Length == 0 && group.Count() == 1
                            ? group.Single()
                            : null;
                    if (selected == null) continue;
                    entityProfiles[group.Key] = (
                        selected.CountryCode.Trim().ToUpperInvariant(),
                        selected.ReportingFramework.Trim().ToUpperInvariant().Replace('-', '_').Replace(' ', '_'));
                }
            }
        }
        var legacyProfileMode = entityProfiles.Count == 0 && !hasAnyProfileRows;
        var result = new List<GroupQualitativeDisclosureChecklistLine>();
        foreach (var entity in notes.EntitySchedules)
        {
            var hasEntityProfile = entityProfiles.TryGetValue(entity.CompanyId, out var entityProfile);
            var entityFramework = hasEntityProfile ? entityProfile.Framework :
                legacyProfileMode ? normalizedFramework : null;
            var entityJurisdiction = hasEntityProfile ? entityProfile.Jurisdiction :
                legacyProfileMode ? normalizedJurisdiction : null;
            var applicableEntityTemplates = entityTemplates.Where(template =>
                IsApplicableFrameworkTemplate(template.Code, entityFramework, entityJurisdiction)).ToArray();
            foreach (var template in applicableEntityTemplates)
            {
                var note = entity.Notes.OtherDisclosures.FirstOrDefault(x =>
                    x.NoteTitle.StartsWith($"[{template.Code}]", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(x.NoteBody));
                var notApplicable = note != null &&
                    note.NoteBody.TrimStart().StartsWith("Not applicable:", StringComparison.OrdinalIgnoreCase);
                var frameworkSpecific = template.Code == "PAAB-ADOPTION-REGISTER" ||
                    template.Code.StartsWith("IFRS-", StringComparison.Ordinal) ||
                    template.Code.StartsWith("IAS-", StringComparison.Ordinal) ||
                    template.Code.StartsWith("IFRS-SME-", StringComparison.Ordinal) ||
                    template.Code.StartsWith("US-GAAP-", StringComparison.Ordinal) ||
                    template.Code.StartsWith("IPSAS-", StringComparison.Ordinal);
                var sourceEvidence = ResolveEntityDisclosureEvidence(entity.Notes, template.Code,
                    notes.SourceScheduleEvidence.Where(x => x.CompanyId == entity.CompanyId).ToArray());
                var status = !hasEntityProfile && !legacyProfileMode && frameworkSpecific
                    ? "Jurisdiction/framework configuration required"
                    : note == null && sourceEvidence.Count > 0
                        ? "Source schedule available — disclosure narrative/reconciliation required"
                    : note == null ? (template.Required ? "Missing" : "Applicability review required")
                    : notApplicable ? "Not applicable — rationale recorded"
                    : sourceEvidence.Count > 0
                        ? "Provided — source evidence available; management review required"
                        : "Provided — management review required";
                result.Add(new GroupQualitativeDisclosureChecklistLine(entity.CompanyId, entity.CompanyName,
                    "Entity", template.Code, template.Title, template.Required, template.Applicability,
                    status, note?.Id)
                {
                    SourceEvidenceCount = sourceEvidence.Count,
                    SourceEvidenceStatus = sourceEvidence.Status
                });
            }
            if (entity.CompanyId == parentCompanyId)
            {
                foreach (var template in groupTemplates)
                {
                    var note = entity.Notes.OtherDisclosures.FirstOrDefault(x =>
                        x.NoteTitle.StartsWith($"[{template.Code}]", StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(x.NoteBody));
                    var notApplicable = note != null &&
                        note.NoteBody.TrimStart().StartsWith("Not applicable:", StringComparison.OrdinalIgnoreCase);
                    var status = note == null
                        ? (template.Required ? "Missing" : "Applicability review required")
                        : notApplicable ? "Not applicable — rationale recorded" : "Provided — management review required";
                    result.Add(new GroupQualitativeDisclosureChecklistLine(entity.CompanyId, entity.CompanyName,
                        "Group", template.Code, template.Title, template.Required,
                        template.Applicability, status, note?.Id));
                }
            }
        }
        return result;
    }

    private static (int Count, string Status) ResolveEntityDisclosureEvidence(
        NotesToFinancialStatementsResult notes, string disclosureCode,
        IReadOnlyList<GroupSourceScheduleEvidence> controlledSchedules)
    {
        int ControlledCount(params string[] kinds) =>
            controlledSchedules.Count(x => kinds.Contains(x.Kind, StringComparer.OrdinalIgnoreCase));
        string ControlledStatus(params string[] kinds)
        {
            var matches = controlledSchedules.Where(x => kinds.Contains(x.Kind, StringComparer.OrdinalIgnoreCase)).ToArray();
            return matches.Length == 0
                ? "No published controlled source register was executed for this disclosure topic."
                : $"Executed {matches.Length} published, company-scoped source register(s): {string.Join(", ", matches.Select(x => x.Kind).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))}. Source-to-ledger reconciliation and group translation evidence are retained separately; qualitative note review remains required.";
        }
        switch (disclosureCode)
        {
            case "LEASES":
                return (ControlledCount("leases"), ControlledStatus("leases"));
            case "INCOME-TAX":
                return (ControlledCount("income-tax"), ControlledStatus("income-tax"));
            case "EMPLOYEE-BENEFITS":
                return (ControlledCount("employee-benefits"), ControlledStatus("employee-benefits"));
            case "FAIR-VALUE":
                return (ControlledCount("fair-value"), ControlledStatus("fair-value"));
            case "CASH-COMPONENTS":
                return (0, "No approved, effective-dated cash-equivalent eligibility and cash-component reconciliation register is linked to this note. Assess maturity, convertibility, value risk and the statement-of-financial-position reconciliation.");
            case "CASH-RESTRICTIONS":
                return (0, "No structured restriction register is linked to this note. Management must disclose significant unavailable balances and reasons, or record an evidenced confirmation that none exist.");
            case "IAS-7-SUPPLIER-FINANCE":
                return (notes.SupplierFinanceArrangements.Count, notes.SupplierFinanceDisclosureStatus);
            case "PPE":
            case "IPSAS-45-PPE":
                return (notes.PropertyPlantEquipment.Count,
                    notes.PropertyPlantEquipment.Count == 0
                        ? "No fixed-asset movement schedule identified."
                        : notes.PpeMovementStatus + " Measurement and note review remain required.");
            case "INVENTORY":
                var inventoryCount = notes.Inventory.Count;
                var incompleteInventory = notes.Inventory.Count(x => !x.MovementHistoryComplete);
                return (inventoryCount, incompleteInventory > 0
                    ? $"Derived inventory schedule contains {incompleteInventory} item(s) with incomplete movement history."
                    : inventoryCount == 0
                        ? "No inventory movement schedule identified."
                        : "Derived from dated inventory movement layers; valuation and write-down review remain required.");
            case "RELATED-PARTIES":
                return (notes.RelatedPartyTransactions.Count,
                    notes.RelatedPartyTransactions.Count == 0
                        ? "No linked intra-group related-party transaction schedule identified; external related parties require separate assessment."
                        : "Derived from linked intercompany transactions; external related parties and completeness require separate assessment.");
            case "SEGMENTS":
                return (notes.SegmentReporting.Count,
                    notes.SegmentReporting.Count == 0
                        ? "No dimensional segment schedule identified."
                        : "Derived from configured reporting dimensions and posted segment activity; aggregation and CODM/service-segment assessment remain required.");
            case "REVENUE-DISAGGREGATION":
            case "IFRS-15-REVENUE":
                return (notes.SegmentReporting.Count,
                    notes.SegmentReporting.Count == 0
                        ? "No customer-contract disaggregation source schedule identified."
                        : "Segment revenue is available as supporting evidence only; customer-contract disaggregation and performance-obligation evidence are not inferred.");
            case "FINANCIAL-INSTRUMENTS-RISK":
            case "IFRS-7-9-FINANCIAL-INSTRUMENTS":
            case "IPSAS-41-FINANCIAL-INSTRUMENTS":
                var receivableAgeingRows = CountEvidenceRows(notes.TradeReceivablesAgeing);
                var payableAgeingRows = CountEvidenceRows(notes.TradePayablesAgeing);
                var ageingRows = receivableAgeingRows + payableAgeingRows;
                var eclEvidenceRows = notes.ExpectedCreditLossSchedule == null ? 0 : 1;
                var totalEvidenceRows = ageingRows + eclEvidenceRows;
                var eclStatus = notes.ExpectedCreditLossScheduleStatus;
                return (totalEvidenceRows, totalEvidenceRows == 0
                    ? $"No trade receivables/payables ageing or executable ECL schedule was available. {eclStatus} Instrument classification, maturity, concentration and market-risk evidence remains outstanding."
                    : $"Derived evidence includes {receivableAgeingRows} receivables-ageing row(s), {payableAgeingRows} payables-ageing row(s), and {eclEvidenceRows} approved ECL calculation(s). {eclStatus} Ageing/ECL does not establish instrument classification, contractual maturity analysis, concentration or market-risk sensitivity completeness.");
            case "IFRS-16-LEASES":
            case "IPSAS-43-LEASES":
                return (ControlledCount("leases"), ControlledStatus("leases") + " Lease-contract population completeness, exemptions, lessor accounting and contractual maturity narrative still require review.");
            case "IAS-12-INCOME-TAX":
                return (ControlledCount("income-tax"), ControlledStatus("income-tax") + " Tax-return, tax-payment, tax-basis and uncertain-tax-position completeness still require independent reconciliation.");
            case "IAS-19-EMPLOYEE-BENEFITS":
            case "IPSAS-39-EMPLOYEE-BENEFITS":
                return (ControlledCount("employee-benefits"), ControlledStatus("employee-benefits") + " Confirm the actuary's qualifications, valuation scope, plan-asset custody and benefit-payment completeness; payroll totals are not an actuarial valuation.");
            case "US-GAAP-606-842-REVENUE-LEASES":
                var leaseAndRevenueEvidence = notes.SegmentReporting.Count + ControlledCount("leases");
                return (leaseAndRevenueEvidence,
                    ControlledStatus("leases") + (notes.SegmentReporting.Count == 0
                        ? " No customer-contract disaggregation register is available; ASC 606 contract evidence remains outstanding."
                        : " Segment revenue is supporting evidence only; ASC 606 contract disaggregation and performance-obligation evidence remain outstanding."));
            case "US-GAAP-740-715-TAX-BENEFITS":
                var taxAndBenefits = ControlledCount("income-tax", "employee-benefits");
                return (taxAndBenefits, ControlledStatus("income-tax", "employee-benefits") + " ASC 740 uncertain-tax-position and ASC 715 plan-specific disclosure completeness remain subject to review.");
            case "IFRS-13-FAIR-VALUE":
            case "IFRS-SME-FAIR-VALUE":
            case "IPSAS-46-MEASUREMENT":
                return (ControlledCount("fair-value"), ControlledStatus("fair-value") +
                    " Confirm valuation methodology, significant unobservable inputs, hierarchy transfers and independent valuation review.");
            case "IFRS-SME-GROUP-AND-NOTES":
            case "IFRS-SME-THIRD-EDITION-TRANSITION":
            case "IFRS-SME-SECTION-34":
                var smeCount = ControlledCount("credit-loss", "leases", "income-tax", "employee-benefits", "fair-value");
                return (smeCount, ControlledStatus("credit-loss", "leases", "income-tax", "employee-benefits", "fair-value") +
                    " SME edition applicability, transition choices, eligibility and section-specific disclosures require accounting review.");
            case "US-GAAP-820-850-FAIRVALUE-RELATEDPARTY":
                var fairValueCount = ControlledCount("fair-value");
                return (notes.RelatedPartyTransactions.Count + fairValueCount,
                    ControlledStatus("fair-value") + (notes.RelatedPartyTransactions.Count == 0
                        ? " No linked intercompany related-party transaction schedule is available; external related parties require separate assessment."
                        : " Intercompany transactions provide related-party evidence only; external related-party completeness remains a separate assessment."));
            default:
                return (0, "No structured source schedule is linked to this disclosure topic; preparer evidence and applicability assessment are required.");
        }
    }

    private static int CountEvidenceRows(object? source) =>
        source is System.Collections.IEnumerable rows
            ? rows.Cast<object>().Count()
            : 0;

    private async Task<GroupChangesInEquityResult> BuildChangesInEquityAsync(
        DateTime periodStart, DateTime periodEnd, ConsolidationResult opening, ConsolidationResult closing,
        ConsolidatedIncomeStatementResult income, CancellationToken ct)
    {
        var openingOwners = opening.TotalGroupEquity;
        decimal closingOwners = closing.TotalGroupEquity;
        var openingNci = opening.TotalNonControllingInterest;
        decimal closingNci = closing.TotalNonControllingInterest;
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
                x.DeclarationDate >= ReportingDates.StartInclusive(periodStart) && x.DeclarationDate < ReportingDates.EndExclusive(periodEnd))
            .OrderBy(x => x.DeclarationDate).ThenBy(x => x.Id)
            .ToListAsync(ct);
        var declarationJournalIds = dividendRows.Where(x => x.DeclarationJournalEntryId.HasValue)
            .Select(x => x.DeclarationJournalEntryId!.Value).Distinct().ToList();
        var declarationJournals = declarationJournalIds.Count == 0
            ? new Dictionary<Guid, JournalEntry>()
            : await _db.JournalEntries.IgnoreQueryFilters()
                .Where(x => declarationJournalIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, ct);
        var declarationJournalLines = new List<(Guid JournalEntryId, decimal Debit, decimal Credit, string Currency)>();
        if (declarationJournalIds.Count > 0)
        {
            var lines = await _db.JournalLines.IgnoreQueryFilters()
                .Where(x => declarationJournalIds.Contains(x.JournalEntryId))
                .Select(x => new { x.JournalEntryId, x.Debit, x.Credit, x.Currency })
                .ToListAsync(ct);
            declarationJournalLines.AddRange(lines.Select(x =>
                (x.JournalEntryId, x.Debit, x.Credit, x.Currency)));
        }
        var matchedIntercompanyTransactions = await _db.IntercompanyTransactions.IgnoreQueryFilters()
            .Where(x => groupIds.Contains(x.FromCompanyId) && groupIds.Contains(x.ToCompanyId) &&
                x.TransactionDate >= ReportingDates.StartInclusive(periodStart) && x.TransactionDate < ReportingDates.EndExclusive(periodEnd) &&
                x.Status == IntercompanyStatus.Matched &&
                x.SourceJournalEntryId.HasValue && x.MirrorJournalEntryId.HasValue)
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
            var declarationLines = dividend.DeclarationJournalEntryId.HasValue
                ? declarationJournalLines.Where(x => x.JournalEntryId == dividend.DeclarationJournalEntryId.Value).ToList()
                : new List<(Guid JournalEntryId, decimal Debit, decimal Credit, string Currency)>();
            var hasPostedDeclaration = dividend.DeclarationJournalEntryId.HasValue &&
                declarationJournals.TryGetValue(dividend.DeclarationJournalEntryId.Value, out var declarationJournal) &&
                declarationJournal.CompanyId == dividend.CompanyId &&
                declarationJournal.Status == JournalStatus.Posted &&
                declarationJournal.EntryDate.Date == dividend.DeclarationDate.Date &&
                declarationLines.Count >= 2 &&
                declarationLines.All(x => x.Currency.Equals(dividend.Currency, StringComparison.OrdinalIgnoreCase)) &&
                Math.Abs(declarationLines.Sum(x => x.Debit) - dividend.Amount) <= 0.01m &&
                Math.Abs(declarationLines.Sum(x => x.Credit) - dividend.Amount) <= 0.01m;
            if (!hasPostedDeclaration)
                review.Add($"Dividend {dividend.Id} has no matching posted declaration journal on its declaration date; it is disclosed but excluded from attributed group equity distributions.");
            else
            {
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
                        else if (!matchedIntercompanyTransactions.Any(x =>
                            x.FromCompanyId == dividend.CompanyId && x.ToCompanyId == dividend.RecipientCompanyId.Value &&
                            x.TransactionDate.Date == dividend.DeclarationDate.Date &&
                            (x.SourceJournalEntryId == dividend.DeclarationJournalEntryId ||
                             x.MirrorJournalEntryId == dividend.DeclarationJournalEntryId) &&
                            x.Amount == dividend.Amount &&
                            x.Currency.Equals(dividend.Currency, StringComparison.OrdinalIgnoreCase)))
                            review.Add($"Intra-group dividend {dividend.Id} has no matched, journal-linked intercompany transaction for the same recipient, date, amount and currency; it was not treated as eliminated.");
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
            }

            dividends.Add(new GroupDividendDisclosure(dividend.CompanyId, dividend.DeclarationDate, dividend.Amount,
                currency, dividend.RecipientClassification, dividend.RecipientCompanyId,
                dividend.RecipientCompanyId.HasValue && groupCompanies.TryGetValue(dividend.RecipientCompanyId.Value, out var recipient)
                    ? recipient.Name : null,
                presentationAmount, appliedRate, rateDate, rateSource, rateReference, hasPostedDeclaration, eliminated));
        }
        // The consolidation engine allocates subsidiary net assets pro-rata. A dividend
        // explicitly paid only to NCI must instead reduce NCI by the full distribution. Reallocate
        // the parent's pro-rata share of that distribution from owners to NCI without changing
        // total group equity; missing ownership evidence blocks the schedule.
        decimal nciDistributionAttributionAdjustment = 0m;
        foreach (var dividend in dividends.Where(x =>
            x.RecipientClassification == DividendRecipientClassification.NonControllingInterests &&
            x.PresentationAmount.HasValue && x.HasPostedDeclaration && x.CompanyId != closing.ParentCompanyId &&
            x.RecipientCompanyId == null))
        {
            var ownership = ConsolidationService.CalculateEffectiveGroupOwnershipPercentage(
                group, closing.ParentCompanyId, dividend.CompanyId);
            if (!ownership.HasValue || ownership.Value < 0m || ownership.Value > 1m)
                review.Add($"NCI dividend {dividend.CompanyId} has no valid effective parent ownership percentage for attribution.");
            else
                nciDistributionAttributionAdjustment += dividend.PresentationAmount!.Value * ownership.Value;
        }
        closingOwners += nciDistributionAttributionAdjustment;
        closingNci -= nciDistributionAttributionAdjustment;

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
        // Do not derive "other" movements as a residual from closing equity. That makes the
        // reconciliation tautological and can hide unrecorded or misclassified equity activity.
        // Until a separately evidenced movement source is available for each reserve/transaction,
        // disclose no unsupported movement and let the unexplained difference fail reconciliation.
        const decimal otherOwners = 0m;
        const decimal otherNci = 0m;
        const decimal otherMovement = 0m;
        var expectedClosingTotal = openingTotal + income.NetProfit + ctaMovement +
            shareCapitalMovement - parentOwnerDistributions - nciDistributions;
        var difference = Math.Round(closingTotal - expectedClosingTotal, 6);
        if (difference != 0m)
            review.Add($"Group equity contains {difference.ToString("0.000000", System.Globalization.CultureInfo.InvariantCulture)} {closing.GroupPresentationCurrency} of movements not supported by independently evidenced equity transactions; the schedule is not reconciled.");

        var attributedCta = group.Where(x => x.Id != closing.ParentCompanyId)
            .Sum(subsidiary => closing.ForeignCurrencyTranslationReserveByCompany.GetValueOrDefault(subsidiary.Id) -
                opening.ForeignCurrencyTranslationReserveByCompany.GetValueOrDefault(subsidiary.Id));
        if (Math.Abs(ctaMovement - attributedCta) > 0.01m)
            review.Add("Entity-level translation-reserve contributions do not reconcile to the group CTA total within one cent; investigate consolidation eliminations and opening-rate evidence.");

        var attribution = new GroupEquityAttribution(openingOwners, income.ProfitAttributableToOwners,
            closingOwners, openingNci, income.NonControllingInterestShare, closingNci,
            ownersCtaMovement, nciCtaMovement, parentOwnerDistributions, nciDistributions,
            nciDistributionAttributionAdjustment, otherOwners, otherNci);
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
            nciDistributions, intraGroupDistributions, nciDistributionAttributionAdjustment, otherMovement, closingTotal,
            attribution, movements, dividends, difference == 0m, difference, review);
    }

    private async Task<GroupNotesDisclosureResult> BuildGroupNotesAsync(
        Guid parentCompanyId, DateTime periodStart, DateTime periodEnd, string presentationCurrency,
        CancellationToken ct)
    {
        var group = await _consolidation.GetGroupStructureAsync(parentCompanyId, ct);
        var groupIds = group.Select(x => x.Id).ToList();
        var names = group.Select(x => x.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var companyNames = group.ToDictionary(x => x.Id, x => x.Name);
        using var crossTenant = _db.CrossTenantScope();

        var schedules = new List<GroupEntityNotesDisclosure>();
        var exceptions = new List<string>();
        foreach (var company in group.OrderBy(x => x.Name))
        {
            NotesToFinancialStatementsResult source;
            try
            {
                source = await _notes.GetNotesAsync(company.Id, periodStart, periodEnd, ct);
            }
            catch (InvalidOperationException ex)
            {
                exceptions.Add($"Financial-statement notes for {company.Name} are incomplete: {ex.Message}");
                continue;
            }
            var externalRelatedParties = source.RelatedPartyTransactions
                .Where(x => !names.Contains(x.CounterpartyCompanyName)).ToList();
            schedules.Add(new GroupEntityNotesDisclosure(company.Id, company.Name,
                company.FunctionalCurrency.Trim().ToUpperInvariant(),
                source with { RelatedPartyTransactions = externalRelatedParties }));
        }

        var endExclusive = ReportingDates.EndExclusive(periodEnd);
        var fxRates = await _db.ExchangeRates.IgnoreQueryFilters()
            .Where(x => groupIds.Contains(x.CompanyId) && x.RateDate < endExclusive && x.Rate > 0m)
            .ToListAsync(ct);
        var translated = new List<GroupNoteTranslatedAmount>();
        var rateEvidence = new List<GroupNoteRateEvidence>();
        foreach (var entity in schedules)
        {
            var status = entity.Notes.SupplierFinanceDisclosureStatus;
            if (!status.StartsWith("Supplier-finance arrangements, AP source balances", StringComparison.Ordinal))
                exceptions.Add($"Supplier-finance disclosure for {entity.CompanyName} is incomplete: {status}");
            var ppeStatus = entity.Notes.PpeMovementStatus;
            if (!ppeStatus.StartsWith("PPE gross-cost, accumulated-depreciation and component-transfer movements reconcile",
                    StringComparison.Ordinal))
                exceptions.Add($"PPE movement disclosure for {entity.CompanyName} is incomplete: {ppeStatus}");
            foreach (var disclosure in entity.Notes.SupplierFinanceArrangements.Where(x => !x.IsComplete))
                exceptions.AddRange(disclosure.EvidenceExceptions.Select(reason =>
                    $"Supplier-finance arrangement {disclosure.ArrangementReference} for {entity.CompanyName}: {reason}"));
        }

        bool TryTranslate(Guid companyId, string companyName, string sourceCurrency, DateTime effectiveDate,
            decimal amount, string schedule, string description, string rateBasis)
        {
            if (amount == 0m) return true;
            var from = sourceCurrency.Trim().ToUpperInvariant();
            var to = presentationCurrency.Trim().ToUpperInvariant();
            decimal rate;
            if (from == to) rate = 1m;
            else
            {
                var direct = fxRates.Where(x => x.CompanyId == companyId &&
                    x.FromCurrency.Equals(from, StringComparison.OrdinalIgnoreCase) &&
                    x.ToCurrency.Equals(to, StringComparison.OrdinalIgnoreCase));
                var inverse = fxRates.Where(x => x.CompanyId == companyId &&
                    x.FromCurrency.Equals(to, StringComparison.OrdinalIgnoreCase) &&
                    x.ToCurrency.Equals(from, StringComparison.OrdinalIgnoreCase));
                var selected = ExchangeRateResolver.SelectEffectiveRate(direct, inverse, effectiveDate.Date);
                if (selected == null)
                {
                    exceptions.Add($"{schedule} for {companyName} ({description}) has no effective {from}/{to} exchange rate on or before {effectiveDate:yyyy-MM-dd}; the amount was not translated.");
                    return false;
                }
                rate = selected.IsInverse ? 1m / selected.Rate.Rate : selected.Rate.Rate;
                rateEvidence.Add(new GroupNoteRateEvidence(companyId, companyName, from, to,
                    effectiveDate.Date, selected.Rate.RateDate.Date, selected.Rate.Rate, rate,
                    selected.IsInverse, selected.Rate.IsManualOverride, selected.Rate.RateSource,
                    selected.Rate.SourceReference));
            }

            translated.Add(new GroupNoteTranslatedAmount(companyId, companyName, schedule, description,
                from, effectiveDate.Date, rateBasis, amount, Math.Round(amount * rate, 6), rate));
            return true;
        }

        foreach (var company in group)
        {
            var schedule = schedules.SingleOrDefault(x => x.CompanyId == company.Id);
            if (schedule == null) continue; // The source failure is already recorded in translation exceptions.
            var source = schedule.Notes;
            var functionalCurrency = company.FunctionalCurrency.Trim().ToUpperInvariant();

            // Reuse the notes service's validated, dated subledger ageing. This avoids a
            // second AR/AP movement reconstruction with different reversal and credit-note rules.
            // The subledgers first measure balances in functional currency; group notes then apply
            // the presentation-currency closing rate to those monetary balances.
            var arCandidates = await _db.ArInvoices.IgnoreQueryFilters()
                .Where(x => x.CompanyId == company.Id && x.InvoiceDate < endExclusive &&
                    (x.Status == InvoiceStatus.Posted || x.Status == InvoiceStatus.Partial ||
                     x.Status == InvoiceStatus.Paid || x.Status == InvoiceStatus.Cancelled))
                .Select(x => new { x.InvoiceNo, x.JournalEntryId }).ToListAsync(ct);
            var arJournalIds = arCandidates.Where(x => x.JournalEntryId.HasValue)
                .Select(x => x.JournalEntryId!.Value).Distinct().ToArray();
            var validArJournalIds = arJournalIds.Length == 0 ? new HashSet<Guid>() :
                (await _db.JournalEntries.IgnoreQueryFilters().AsNoTracking()
                    .Where(x => x.CompanyId == company.Id && arJournalIds.Contains(x.Id))
                    .Select(x => x.Id).ToListAsync(ct)).ToHashSet();
            foreach (var invoice in arCandidates.Where(x =>
                !x.JournalEntryId.HasValue || !validArJournalIds.Contains(x.JournalEntryId.Value)))
                exceptions.Add($"AR invoice {company.Name}/{invoice.InvoiceNo} lacks an eligible same-company posted source journal at the reporting date; translation is excluded.");

            var apCandidates = await _db.ApInvoices.IgnoreQueryFilters()
                .Where(x => x.CompanyId == company.Id && x.InvoiceDate < endExclusive &&
                    (x.Status == InvoiceStatus.Posted || x.Status == InvoiceStatus.Partial ||
                     x.Status == InvoiceStatus.Paid || x.Status == InvoiceStatus.Cancelled))
                .Select(x => new { x.InvoiceNo, x.JournalEntryId }).ToListAsync(ct);
            var apJournalIds = apCandidates.Where(x => x.JournalEntryId.HasValue)
                .Select(x => x.JournalEntryId!.Value).Distinct().ToArray();
            var validApJournalIds = apJournalIds.Length == 0 ? new HashSet<Guid>() :
                (await _db.JournalEntries.IgnoreQueryFilters().AsNoTracking()
                    .Where(x => x.CompanyId == company.Id && apJournalIds.Contains(x.Id))
                    .Select(x => x.Id).ToListAsync(ct)).ToHashSet();
            foreach (var invoice in apCandidates.Where(x =>
                !x.JournalEntryId.HasValue || !validApJournalIds.Contains(x.JournalEntryId.Value)))
                exceptions.Add($"AP invoice {company.Name}/{invoice.InvoiceNo} lacks an eligible same-company posted source journal at the reporting date; translation is excluded.");

            if (source.TradeReceivablesAgeing is IEnumerable<(Guid CustomerId, string CustomerName,
                decimal Current, decimal Days30, decimal Days60, decimal Days90Plus, decimal Total)> receivableAgeing)
            {
                foreach (var row in receivableAgeing)
                {
                    var buckets = new[]
                    {
                        ("Current", row.Current), ("1–30 days", row.Days30),
                        ("31–60 days", row.Days60), ("Over 60 days", row.Days90Plus)
                    };
                    foreach (var (caption, amount) in buckets.Where(x => x.Item2 != 0m))
                        TryTranslate(company.Id, company.Name, functionalCurrency, periodEnd, amount,
                            $"Trade receivables ageing - {caption}", row.CustomerName,
                            "Functional-currency monetary balance translated at group closing rate");
                }
            }
            else exceptions.Add($"AR ageing for {company.Name} is unavailable in the expected functional-currency schedule shape; group translation is excluded.");

            if (source.TradePayablesAgeing is IEnumerable<(Guid SupplierId, string SupplierName,
                decimal Current, decimal Days30, decimal Days60, decimal Days90Plus, decimal Total)> payableAgeing)
            {
                foreach (var row in payableAgeing)
                {
                    var buckets = new[]
                    {
                        ("Current", row.Current), ("1–30 days", row.Days30),
                        ("31–60 days", row.Days60), ("Over 60 days", row.Days90Plus)
                    };
                    foreach (var (caption, amount) in buckets.Where(x => x.Item2 != 0m))
                        TryTranslate(company.Id, company.Name, functionalCurrency, periodEnd, amount,
                            $"Trade payables ageing - {caption}", row.SupplierName,
                            "Functional-currency monetary balance translated at group closing rate");
                }
            }
            else exceptions.Add($"AP ageing for {company.Name} is unavailable in the expected functional-currency schedule shape; group translation is excluded.");

            foreach (var line in source.ShareCapital)
                TryTranslate(company.Id, company.Name, functionalCurrency, line.Date, line.Amount,
                    "Share capital", line.Description, "Transaction-date historical rate");

            // Inventory balances are reconstructed at the selected reporting date from dated
            // movements. FIFO retains remaining receipt layers; AVCO retains a rolling weighted
            // average of both functional cost and historical FX translation.
            var noteInventoryIds = source.Inventory.Select(x => x.ItemId).ToList();
            var inventoryItems = noteInventoryIds.Count == 0 ? new List<InventoryItem>() :
                await _db.InventoryItems.IgnoreQueryFilters()
                    .Where(x => x.CompanyId == company.Id && noteInventoryIds.Contains(x.Id))
                    .ToListAsync(ct);
            var inventoryMovements = noteInventoryIds.Count == 0 ? new List<InventoryMovement>() :
                await _db.InventoryMovements.IgnoreQueryFilters()
                    .Where(x => x.CompanyId == company.Id && noteInventoryIds.Contains(x.InventoryItemId) &&
                        x.MovementDate < endExclusive)
                    .OrderBy(x => x.MovementDate).ThenBy(x => x.Id)
                    .ToListAsync(ct);
            foreach (var item in inventoryItems)
            {
                var sourceItem = source.Inventory.Single(x => x.ItemId == item.Id);
                if (!sourceItem.MovementHistoryComplete)
                {
                    exceptions.Add($"Inventory movement history for {company.Name}/{item.Name} is incomplete at {periodEnd:yyyy-MM-dd}; the reporting-date balance is not translated.");
                    continue;
                }
                var movements = inventoryMovements.Where(x => x.InventoryItemId == item.Id).ToList();
                decimal quantity = 0m, functionalValue = 0m, translatedValue = 0m;
                var translationComplete = movements.Count > 0 || sourceItem.QuantityOnHand == 0m;

                if (item.ValuationMethod == ValuationMethod.FIFO)
                {
                    var layers = new List<(DateTime Date, decimal Quantity, decimal UnitCost)>();
                    foreach (var movement in movements)
                    {
                        if (movement.Quantity > 0m)
                            layers.Add((movement.MovementDate, movement.Quantity, movement.UnitCost));
                        else if (movement.Quantity < 0m)
                        {
                            var toIssue = Math.Abs(movement.Quantity);
                            for (var index = 0; index < layers.Count && toIssue > 0m;)
                            {
                                var layer = layers[index];
                                var consumed = Math.Min(layer.Quantity, toIssue);
                                layers[index] = (layer.Date, layer.Quantity - consumed, layer.UnitCost);
                                toIssue -= consumed;
                                if (layers[index].Quantity <= 0.000001m) layers.RemoveAt(index);
                                else index++;
                            }
                            if (toIssue > 0.000001m)
                            {
                                exceptions.Add($"FIFO inventory movement history for {company.Name}/{item.Name} contains an issue without sufficient dated receipt layers.");
                                translationComplete = false;
                                break;
                            }
                        }
                    }
                    quantity = layers.Sum(x => x.Quantity);
                    functionalValue = layers.Sum(x => x.Quantity * x.UnitCost);
                    if (Math.Abs(quantity - sourceItem.QuantityOnHand) > 0.000001m ||
                        Math.Abs(functionalValue - sourceItem.TotalValue) > 0.01m)
                    {
                        exceptions.Add($"FIFO inventory for {company.Name}/{item.Name} does not reconcile at {periodEnd:yyyy-MM-dd} (movement quantity/value {quantity:0.000000}/{functionalValue:0.000000}, note schedule {sourceItem.QuantityOnHand:0.000000}/{sourceItem.TotalValue:0.000000}); translation is not accepted.");
                        translationComplete = false;
                    }
                    if (translationComplete)
                    {
                        foreach (var layer in layers)
                            TryTranslate(company.Id, company.Name, functionalCurrency, layer.Date,
                                layer.Quantity * layer.UnitCost, "Inventory FIFO", item.Name,
                                "Historical FIFO cost-layer receipt-date rate");
                    }
                }
                else if (item.ValuationMethod == ValuationMethod.AVCO)
                {
                    foreach (var movement in movements)
                    {
                        if (movement.Quantity > 0m)
                        {
                            var receiptValue = movement.Quantity * movement.UnitCost;
                            functionalValue += receiptValue;
                            quantity += movement.Quantity;
                            if (TryTranslate(company.Id, company.Name, functionalCurrency, movement.MovementDate,
                                receiptValue, "Inventory AVCO receipt", item.Name,
                                "Receipt-date rate in rolling weighted-average cost history"))
                                translatedValue += translated[^1].PresentationAmount;
                            else translationComplete = false;
                        }
                        else if (movement.Quantity < 0m)
                        {
                            var issue = Math.Abs(movement.Quantity);
                            if (quantity <= 0m || issue > quantity + 0.000001m)
                            {
                                exceptions.Add($"AVCO inventory movement history for {company.Name}/{item.Name} contains an issue without sufficient dated receipts.");
                                translationComplete = false;
                                break;
                            }
                            var functionalAverage = functionalValue / quantity;
                            var translatedAverage = quantity == 0m ? 0m : translatedValue / quantity;
                            functionalValue -= issue * functionalAverage;
                            translatedValue -= issue * translatedAverage;
                            quantity -= issue;
                        }
                    }
                    if (Math.Abs(quantity - sourceItem.QuantityOnHand) > 0.000001m ||
                        Math.Abs(functionalValue - sourceItem.TotalValue) > 0.01m)
                    {
                        exceptions.Add($"AVCO inventory for {company.Name}/{item.Name} does not reconcile at {periodEnd:yyyy-MM-dd} (movement quantity/value {quantity:0.000000}/{functionalValue:0.000000}, note schedule {sourceItem.QuantityOnHand:0.000000}/{sourceItem.TotalValue:0.000000}); translation is not accepted.");
                        translationComplete = false;
                    }
                    if (translationComplete)
                        translated.Add(new GroupNoteTranslatedAmount(company.Id, company.Name,
                            "Inventory AVCO closing value", item.Name, functionalCurrency, periodEnd.Date,
                            "Rolling weighted-average of dated receipt rates after matching dated issues",
                            sourceItem.TotalValue, Math.Round(translatedValue, 6),
                            sourceItem.TotalValue == 0m ? 1m : Math.Round(translatedValue / sourceItem.TotalValue, 12)));
                }
                else
                    exceptions.Add($"Inventory for {company.Name}/{item.Name} uses {item.ValuationMethod}; no dated cost basis is available for reliable IAS 21 translation.");
            }

            // PPE non-monetary balances use historical cost or the latest fair-value measurement
            // date, while subsequent depreciation and revaluation movements use their own dates.
            var assets = await _db.FixedAssets.IgnoreQueryFilters()
                .Where(x => x.CompanyId == company.Id).ToListAsync(ct);
            var assetIds = assets.Select(x => x.Id).ToList();
            var revaluations = assetIds.Count == 0 ? new List<AssetRevaluation>() :
                await _db.AssetRevaluations.IgnoreQueryFilters()
                    .Where(x => x.CompanyId == company.Id && assetIds.Contains(x.FixedAssetId) &&
                        x.RevaluationDate < endExclusive)
                    .OrderBy(x => x.RevaluationDate).ToListAsync(ct);
            var depreciation = assetIds.Count == 0 ? new List<DepreciationEntry>() :
                await _db.DepreciationEntries.IgnoreQueryFilters()
                    .Where(x => x.CompanyId == company.Id && assetIds.Contains(x.FixedAssetId) &&
                        x.PeriodDate < endExclusive)
                    .ToListAsync(ct);
            var componentTransfers = await _db.FixedAssetComponentAllocations.IgnoreQueryFilters()
                .Where(x => x.CompanyId == company.Id && x.Status == "Posted" &&
                    x.AllocationDate >= ReportingDates.StartInclusive(periodStart) &&
                    x.AllocationDate < endExclusive)
                .OrderBy(x => x.AllocationDate).ThenBy(x => x.BatchId).ThenBy(x => x.ComponentAssetId)
                .ToListAsync(ct);
            var assetEventJournalIds = revaluations.Where(x => x.JournalEntryId.HasValue)
                .Select(x => x.JournalEntryId!.Value)
                .Concat(depreciation.Where(x => x.JournalEntryId.HasValue).Select(x => x.JournalEntryId!.Value))
                .Concat(componentTransfers.Where(x => x.JournalEntryId.HasValue).Select(x => x.JournalEntryId!.Value))
                .Distinct().ToList();
            var assetEventJournals = assetEventJournalIds.Count == 0
                ? new Dictionary<Guid, JournalEntry>()
                : await _db.JournalEntries.IgnoreQueryFilters()
                    .Where(x => assetEventJournalIds.Contains(x.Id))
                    .ToDictionaryAsync(x => x.Id, ct);
            bool IsPostedAssetEvent(Guid? journalId, DateTime eventDate) =>
                journalId.HasValue && assetEventJournals.TryGetValue(journalId.Value, out var journal) &&
                journal.CompanyId == company.Id && journal.Status == JournalStatus.Posted &&
                journal.EntryDate.Date == eventDate.Date;

            foreach (var revaluation in revaluations.Where(x => !IsPostedAssetEvent(x.JournalEntryId, x.RevaluationDate)))
                exceptions.Add($"PPE revaluation for {company.Name}/{revaluation.FixedAssetId} lacks a matching posted journal on the measurement date; the related note schedule is not accepted.");
            foreach (var charge in depreciation.Where(x => !IsPostedAssetEvent(x.JournalEntryId, x.PeriodDate)))
                exceptions.Add($"PPE depreciation for {company.Name}/{charge.FixedAssetId} lacks a matching posted journal on the depreciation date; the related note schedule is not accepted.");

            var ppeTranslatedLines = new List<GroupNoteTranslatedAmount>();
            decimal derivedPpeClosing = 0m;
            foreach (var asset in assets.Where(x => x.AcquisitionDate.Date <= periodEnd.Date &&
                (x.DisposalDate == null || x.DisposalDate.Value.Date > periodEnd.Date)))
            {
                var assetRevaluations = revaluations.Where(x => x.FixedAssetId == asset.Id).ToList();
                var latestRevaluation = assetRevaluations.LastOrDefault();
                var assetDepreciation = depreciation.Where(x => x.FixedAssetId == asset.Id &&
                    x.PeriodDate.Date <= periodEnd.Date &&
                    (latestRevaluation == null || x.PeriodDate.Date > latestRevaluation.RevaluationDate.Date)).ToList();
                if (assetRevaluations.Any(x => !IsPostedAssetEvent(x.JournalEntryId, x.RevaluationDate)) ||
                    assetDepreciation.Any(x => !IsPostedAssetEvent(x.JournalEntryId, x.PeriodDate)))
                    continue;
                decimal functionalBasis;
                decimal translatedBasis;
                if (latestRevaluation == null)
                {
                    functionalBasis = asset.AcquisitionCost;
                    if (!TryTranslate(company.Id, company.Name, functionalCurrency, asset.AcquisitionDate,
                        asset.AcquisitionCost, "Property, plant and equipment", asset.Name,
                        "Historical acquisition-date rate")) continue;
                    translatedBasis = translated[^1].PresentationAmount;
                }
                else
                {
                    functionalBasis = latestRevaluation.FairValue;
                    if (!TryTranslate(company.Id, company.Name, functionalCurrency, latestRevaluation.RevaluationDate,
                        latestRevaluation.FairValue, "Property, plant and equipment", asset.Name,
                        "Latest fair-value measurement-date rate")) continue;
                    translatedBasis = translated[^1].PresentationAmount;
                }

                var assetTranslationComplete = true;
                foreach (var charge in assetDepreciation)
                {
                    functionalBasis -= charge.Amount;
                    if (!TryTranslate(company.Id, company.Name, functionalCurrency, charge.PeriodDate,
                        -charge.Amount, "Property, plant and equipment depreciation", asset.Name,
                        "Depreciation transaction-date rate"))
                    {
                        assetTranslationComplete = false;
                        continue;
                    }
                    translatedBasis += translated[^1].PresentationAmount;
                }

                if (functionalBasis < asset.ResidualValue - 0.01m)
                {
                    exceptions.Add($"PPE carrying amount for {company.Name}/{asset.Name} falls below its residual value in the dated depreciation history; translation is not accepted.");
                    continue;
                }
                if (!assetTranslationComplete) continue;
                derivedPpeClosing += functionalBasis;
                ppeTranslatedLines.Add(new GroupNoteTranslatedAmount(company.Id, company.Name,
                    "Property, plant and equipment closing carrying amount", asset.Name,
                    functionalCurrency, periodEnd.Date, latestRevaluation == null
                        ? "Historical cost and dated depreciation rates"
                        : "Latest fair-value measurement rate and subsequent dated depreciation rates",
                    functionalBasis, Math.Round(translatedBasis, 6),
                    functionalBasis == 0m ? 1m : Math.Round(translatedBasis / functionalBasis, 12)));
            }

            var sourcePpeClosing = source.PropertyPlantEquipment.Sum(x => x.ClosingNbv);
            if (Math.Abs(derivedPpeClosing - sourcePpeClosing) > 0.01m)
                exceptions.Add($"PPE translated carrying amount for {company.Name} does not reconcile to the reporting-date PPE note schedule (derived {derivedPpeClosing:0.000000}, schedule {sourcePpeClosing:0.000000}); the translated carrying amount is not accepted.");
            else
                translated.AddRange(ppeTranslatedLines);

            foreach (var asset in assets)
            {
                if (asset.AcquisitionDate.Date >= periodStart.Date && asset.AcquisitionDate.Date <= periodEnd.Date)
                    TryTranslate(company.Id, company.Name, functionalCurrency, asset.AcquisitionDate,
                        asset.AcquisitionCost, "PPE additions", asset.Name,
                        "Historical acquisition-date rate");
                if (asset.DisposalDate.HasValue && asset.DisposalDate.Value.Date >= periodStart.Date &&
                    asset.DisposalDate.Value.Date <= periodEnd.Date)
                    TryTranslate(company.Id, company.Name, functionalCurrency, asset.AcquisitionDate,
                        -asset.AcquisitionCost, "PPE disposals at historical cost", asset.Name,
                        "Historical acquisition-date rate");
            }
            foreach (var revaluation in revaluations.Where(x =>
                x.RevaluationDate.Date >= periodStart.Date && x.RevaluationDate.Date <= periodEnd.Date))
                TryTranslate(company.Id, company.Name, functionalCurrency, revaluation.RevaluationDate,
                    revaluation.SurplusAmount, "PPE revaluation movement", revaluation.FixedAssetId.ToString(),
                    "Revaluation measurement-date rate");
            foreach (var charge in depreciation.Where(x =>
                x.PeriodDate.Date >= periodStart.Date && x.PeriodDate.Date <= periodEnd.Date))
                TryTranslate(company.Id, company.Name, functionalCurrency, charge.PeriodDate,
                    charge.Amount, "PPE depreciation movement", charge.FixedAssetId.ToString(),
                    "Depreciation transaction-date rate");

            foreach (var transfer in componentTransfers)
            {
                if (!transfer.JournalEntryId.HasValue ||
                    !assetEventJournals.TryGetValue(transfer.JournalEntryId.Value, out var transferJournal) ||
                    transferJournal.CompanyId != company.Id || transferJournal.Status != JournalStatus.Posted ||
                    transferJournal.Source != JournalSource.Assets ||
                    transferJournal.Reference != "ASSET-COMPONENT-ALLOC-" + transfer.BatchId.ToString("N") ||
                    transferJournal.EntryDate.Date != transfer.AllocationDate.Date)
                {
                    exceptions.Add($"PPE component transfer {transfer.BatchId} for {company.Name} lacks a matching posted Assets journal; transfer translation is not accepted.");
                    continue;
                }
                var parentName = assets.FirstOrDefault(x => x.Id == transfer.ParentAssetId)?.Name ?? transfer.ParentAssetId.ToString();
                var componentName = assets.FirstOrDefault(x => x.Id == transfer.ComponentAssetId)?.Name ?? transfer.ComponentAssetId.ToString();
                TryTranslate(company.Id, company.Name, functionalCurrency, transfer.AllocationDate,
                    transfer.AllocatedCost, "PPE component cost transfers in", componentName,
                    "Component transfer date; historical non-cash reallocation");
                TryTranslate(company.Id, company.Name, functionalCurrency, transfer.AllocationDate, -transfer.AllocatedCost,
                    "PPE component cost transfers out", parentName,
                    "Component transfer date; historical non-cash reallocation");
                if (transfer.AllocatedAccumulatedDepreciation != 0m)
                {
                    TryTranslate(company.Id, company.Name, functionalCurrency, transfer.AllocationDate,
                        transfer.AllocatedAccumulatedDepreciation, "PPE component accumulated depreciation transfers in",
                        componentName, "Component transfer date; historical non-cash reallocation");
                    TryTranslate(company.Id, company.Name, functionalCurrency, transfer.AllocationDate, -transfer.AllocatedAccumulatedDepreciation,
                        "PPE component accumulated depreciation transfers out", parentName,
                        "Component transfer date; historical non-cash reallocation");
                }
                if (transfer.AllocatedRevaluationSurplus != 0m)
                {
                    TryTranslate(company.Id, company.Name, functionalCurrency, transfer.AllocationDate, transfer.AllocatedRevaluationSurplus,
                        "PPE component revaluation surplus transfers in", componentName,
                        "Component transfer date; historical non-cash reallocation");
                    TryTranslate(company.Id, company.Name, functionalCurrency, transfer.AllocationDate, -transfer.AllocatedRevaluationSurplus,
                        "PPE component revaluation surplus transfers out", parentName,
                        "Component transfer date; historical non-cash reallocation");
                }
            }

            // Translate segment revenue/expense from the source journal lines, not the period totals.
            var segmentRows = await (
                from line in _db.JournalLines.IgnoreQueryFilters()
                join journal in _db.JournalEntries.IgnoreQueryFilters() on line.JournalEntryId equals journal.Id
                join account in _db.GlAccounts.IgnoreQueryFilters() on line.GlAccountId equals account.Id
                join costCentre in _db.CostCentres.IgnoreQueryFilters()
                    on line.CostCentreId equals (Guid?)costCentre.Id into centreMatches
                from costCentre in centreMatches.DefaultIfEmpty()
                join mappedSegment in _db.Segments.IgnoreQueryFilters()
                    on (costCentre == null ? (Guid?)null : costCentre.SegmentId) equals (Guid?)mappedSegment.Id into segmentMatches
                from segment in segmentMatches.DefaultIfEmpty()
                where journal.CompanyId == company.Id && account.CompanyId == company.Id &&
                    (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                    journal.Source != JournalSource.YearEnd &&
                    journal.EntryDate >= ReportingDates.StartInclusive(periodStart) &&
                    journal.EntryDate < endExclusive &&
                    (account.Type == GlAccountType.Income || account.Type == GlAccountType.Expense)
                select new
                {
                    SegmentId = costCentre == null || costCentre.CompanyId != company.Id ? null : costCentre.SegmentId,
                    SegmentName = segment == null ? null : segment.Name,
                    SegmentCompanyId = segment == null ? (Guid?)null : segment.CompanyId,
                    journal.EntryDate, account.Type, line.BaseDebit, line.BaseCredit
                }
            ).ToListAsync(ct);
            foreach (var row in segmentRows)
            {
                if (!row.SegmentId.HasValue || !row.SegmentCompanyId.HasValue ||
                    row.SegmentCompanyId.Value != company.Id || string.IsNullOrWhiteSpace(row.SegmentName))
                {
                    exceptions.Add($"Segment reporting for {company.Name} has a posted revenue/expense journal line assigned to a cost centre without a valid same-company segment mapping; the segment note is incomplete.");
                    continue;
                }
                var signed = row.Type == GlAccountType.Income
                    ? row.BaseCredit - row.BaseDebit
                    : row.BaseDebit - row.BaseCredit;
                TryTranslate(company.Id, company.Name, functionalCurrency, row.EntryDate, signed,
                    "Segment reporting", row.SegmentName + (row.Type == GlAccountType.Income ? " revenue" : " expense"),
                    "Underlying journal transaction-date rate");
            }
        }

        var intercompany = await _db.IntercompanyTransactions.IgnoreQueryFilters()
            .Where(x => groupIds.Contains(x.FromCompanyId) && groupIds.Contains(x.ToCompanyId) &&
                x.TransactionDate >= ReportingDates.StartInclusive(periodStart) && x.TransactionDate < ReportingDates.EndExclusive(periodEnd))
            .OrderBy(x => x.TransactionDate).ThenBy(x => x.Id)
            .Select(x => new
            {
                x.Id, x.TransactionDate, x.FromCompanyId, x.ToCompanyId,
                x.Description, x.Amount, x.Currency, x.Status,
                x.SourceJournalEntryId, x.MirrorJournalEntryId
            }).ToListAsync(ct);
        var intercompanyJournalIds = intercompany
            .SelectMany(x => new[] { x.SourceJournalEntryId, x.MirrorJournalEntryId })
            .Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToList();
        var intercompanyJournalEvidence = intercompanyJournalIds.Count == 0
            ? new Dictionary<Guid, (Guid CompanyId, JournalStatus Status)>()
            : await _db.JournalEntries.IgnoreQueryFilters()
                .Where(journal => intercompanyJournalIds.Contains(journal.Id))
                .Select(journal => new { journal.Id, journal.CompanyId, journal.Status })
                .ToDictionaryAsync(journal => journal.Id,
                    journal => (journal.CompanyId, journal.Status), ct);
        string ResolveIntercompanyJournalEvidence(Guid? journalId, Guid expectedCompanyId)
        {
            if (!journalId.HasValue) return "Missing link";
            if (!intercompanyJournalEvidence.TryGetValue(journalId.Value, out var evidence))
                return "Missing journal";
            if (evidence.CompanyId != expectedCompanyId) return "Wrong company";
            return evidence.Status is JournalStatus.Posted or JournalStatus.Reversed
                ? evidence.Status.ToString()
                : "Not posted";
        }

        var internalNotes = new List<GroupIntercompanyDisclosure>();
        foreach (var item in intercompany)
        {
            var sourceEvidenceStatus = ResolveIntercompanyJournalEvidence(
                item.SourceJournalEntryId, item.FromCompanyId);
            var mirrorEvidenceStatus = ResolveIntercompanyJournalEvidence(
                item.MirrorJournalEntryId, item.ToCompanyId);
            if (sourceEvidenceStatus is not ("Posted" or "Reversed") ||
                mirrorEvidenceStatus is not ("Posted" or "Reversed"))
                exceptions.Add($"Intra-group transaction {item.Id} lacks a valid same-company posted source/mirror journal pair (source: {sourceEvidenceStatus}; mirror: {mirrorEvidenceStatus}); its note disclosure remains an exception.");
            internalNotes.Add(new GroupIntercompanyDisclosure(item.Id, item.TransactionDate,
                companyNames.GetValueOrDefault(item.FromCompanyId, "Unknown group entity"),
                companyNames.GetValueOrDefault(item.ToCompanyId, "Unknown group entity"),
                item.Amount, item.Currency, item.Status.ToString())
            {
                SourceJournalEntryId = item.SourceJournalEntryId,
                MirrorJournalEntryId = item.MirrorJournalEntryId,
                SourceJournalEvidenceStatus = sourceEvidenceStatus,
                MirrorJournalEvidenceStatus = mirrorEvidenceStatus
            });
            TryTranslate(item.FromCompanyId, companyNames.GetValueOrDefault(item.FromCompanyId, "Unknown group entity"),
                item.Currency, item.TransactionDate, item.Amount, "Intra-group transaction disclosure",
                string.IsNullOrWhiteSpace(item.Description) ? item.Id.ToString() : item.Description,
                "Transaction-date rate");
        }

        var disclosures = new List<string>
        {
            "Intra-group related-party transactions are excluded from the group's external related-party schedules and are listed separately for consolidation review.",
            "Monetary receivable/payable ageing uses the reporting-date closing rate. Share capital, segment results, related-party transactions, PPE depreciation and revaluation movements use their dated transaction/measurement rates. FIFO inventory cost layers use receipt-date historical rates.",
            "Average/standard-cost inventory without remaining-stock cost-date allocation, PPE balances that fail asset-register reconciliation, and schedules lacking effective exchange-rate evidence remain explicit translation exceptions.",
            "The reporting framework, group accounting policies, acquisition accounting, material judgements, commitments, contingencies and subsequent events require management completion and independent review before issue."
        };
        if (exceptions.Count > 0)
            disclosures.Add("Group notes are not fully translated or complete. Review every translation exception and retain source functional-currency schedules alongside translated evidence.");

        var consolidatedAmounts = translated
            .GroupBy(x => new { x.Schedule, x.Description })
            .Select(group => new GroupNoteConsolidatedAmount(
                group.Key.Schedule, group.Key.Description, presentationCurrency,
                group.Sum(x => x.PresentationAmount),
                group.Select(x => x.CompanyId).Distinct().Count()))
            .OrderBy(x => x.Schedule).ThenBy(x => x.Description, StringComparer.Ordinal)
            .ToList();

        return new GroupNotesDisclosureResult(presentationCurrency, schedules, internalNotes, translated,
            rateEvidence, exceptions, disclosures, exceptions.Count == 0)
        {
            ConsolidatedAmounts = consolidatedAmounts
        };
    }
}
