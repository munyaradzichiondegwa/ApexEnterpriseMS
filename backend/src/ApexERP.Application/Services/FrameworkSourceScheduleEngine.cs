using ApexERP.Domain.Common;

namespace ApexERP.Application.Services;

public sealed record ScheduleMovementRateEvidence(
    string Caption, DateTime EffectiveDate, decimal Amount, string SourceReference);

public sealed record SourceScheduleBasis(Guid ApprovedPolicyRuleId, string Currency,
    IReadOnlyList<string> SourceEvidenceReferences, string MeasurementBasis)
{
    // Captions match the executable schedule's closing balances; account IDs are
    // explicitly approved with the register, never inferred from account names.
    public IReadOnlyList<ScheduleLedgerMapping> LedgerMappings { get; init; } = Array.Empty<ScheduleLedgerMapping>();
    // Every non-zero source movement must carry its own dated FX evidence for group translation.
    // Opening balances use the opening-rate date; period movements use their evidenced transaction date.
    public IReadOnlyList<ScheduleMovementRateEvidence> MovementRateEvidence { get; init; } =
        Array.Empty<ScheduleMovementRateEvidence>();
    public IReadOnlyList<ScheduleMovementLedgerMapping> MovementLedgerMappings { get; init; } =
        Array.Empty<ScheduleMovementLedgerMapping>();
}
public sealed record ScheduleLedgerMapping(string Caption, IReadOnlyList<Guid> AccountIds, bool CreditBalance);
public sealed record ScheduleMovementLedgerMapping(
    string Caption, IReadOnlyList<Guid> AccountIds, bool CreditBalance, int LedgerSign)
{
    // Period movements identify their exact posted journal lines; opening balances are cumulative.
    public IReadOnlyList<Guid> JournalLineIds { get; init; } = Array.Empty<Guid>();
    // Income-tax cash flows default to operating; use another activity only when the
    // related tax cash flow is specifically identifiable with investing or financing.
    public CashFlowCategory? CashFlowActivityCategory { get; init; }
}

public sealed record EclAgeingBand(int FromDays, int ToDays, decimal LossRatePercent);
public sealed record EclReceivable(string SourceId, string CustomerReference, int DaysPastDue, decimal Exposure);
public sealed record EclScenario(string Name, decimal WeightPercent, IReadOnlyList<EclAgeingBand> Bands);
public sealed record EclScenarioResult(string Scenario, decimal WeightPercent, decimal ExpectedLoss);
public sealed record EclScheduleResult(decimal GrossExposure, IReadOnlyList<EclScenarioResult> Scenarios,
    decimal WeightedExpectedCreditLoss, decimal CoveragePercent, string MeasurementBasis)
{
    public IReadOnlyList<string> SourceEvidenceReferences { get; init; } = Array.Empty<string>();
}
public sealed record EclPolicyTreatmentParameters(IReadOnlyList<EclScenario> Scenarios);

public sealed record LeaseLiabilityMovement(decimal Opening, decimal Additions, decimal InterestAccretion,
    decimal Remeasurements, decimal ForeignExchangeMovement, decimal Payments, decimal Derecognitions,
    decimal ClosingReported);
public sealed record LeaseRightOfUseMovement(decimal Opening, decimal Additions, decimal Remeasurements,
    decimal Depreciation, decimal Impairment, decimal Disposals, decimal ClosingReported)
{
    // ROU assets also require a separately evidenced functional-currency movement.
    public decimal ForeignExchangeMovement { get; init; }
}
public sealed record LeaseMaturityBucket(string Period, decimal UndiscountedPayments);
public sealed record LeaseScheduleInput(SourceScheduleBasis Basis, LeaseLiabilityMovement Liability,
    LeaseRightOfUseMovement RightOfUseAsset, IReadOnlyList<LeaseMaturityBucket> Maturities);
public sealed record LeaseScheduleResult(decimal CalculatedLiability, decimal LiabilityDifference,
    decimal CalculatedRightOfUseAsset, decimal RightOfUseDifference, decimal UndiscountedMaturities,
    bool Reconciled)
{
    public IReadOnlyList<string> SourceEvidenceReferences { get; init; } = Array.Empty<string>();
}

public sealed record TaxTemporaryDifference(string Jurisdiction, string TaxAuthority, string Currency,
    string Description, decimal TaxBaseDifference, decimal EnactedRatePercent, bool IsDeductible,
    decimal RecognisedDeferredTaxAsset, decimal RecognisedDeferredTaxLiability,
    decimal UnrecognisedAmount)
{
    public string SourceReference { get; init; } = string.Empty;
    /// <summary>IAS 12 recoverability assessment for any recognised deferred-tax asset.</summary>
    public bool ProbableFutureTaxableProfit { get; init; }
    /// <summary>Controlled forecast or taxable-temporary-difference evidence supporting DTA recoverability.</summary>
    public string RecoverabilityEvidenceReference { get; init; } = string.Empty;
    /// <summary>Enacted or substantively enacted tax-law source supporting the rate at the reporting date.</summary>
    public string TaxRateEvidenceReference { get; init; } = string.Empty;
}
public sealed record CurrentTaxRollForward(decimal OpeningPayable, decimal CurrentTaxExpense,
    decimal PriorPeriodAdjustment, decimal TaxPaid, decimal WithholdingCredits, decimal ClosingPayableReported);
/// <summary>Current-tax overpayments and prepayments recognised as a separate current tax asset.</summary>
public sealed record CurrentTaxReceivableRollForward(decimal OpeningReceivable, decimal AdditionalPrepayments,
    decimal RefundsReceived, decimal AppliedAgainstPayable, decimal ClosingReceivableReported);
public sealed record DeferredTaxRollForward(
    string Jurisdiction, string TaxAuthority, string Currency,
    decimal OpeningDeferredTaxAsset, decimal AssetOriginations, decimal AssetReversals,
    decimal AssetForeignExchangeMovement, decimal ClosingDeferredTaxAssetReported,
    decimal OpeningDeferredTaxLiability, decimal LiabilityOriginations, decimal LiabilityReversals,
    decimal LiabilityForeignExchangeMovement, decimal ClosingDeferredTaxLiabilityReported);
public sealed record TaxScheduleInput(SourceScheduleBasis Basis, decimal AccountingProfitBeforeTax,
    decimal PermanentAdditions, decimal PermanentDeductions, decimal TaxLossUtilised,
    decimal TemporaryDifferenceAdditions, decimal TemporaryDifferenceDeductions,
    decimal TaxRatePercent, decimal TaxCredits, CurrentTaxRollForward CurrentTax,
    IReadOnlyList<TaxTemporaryDifference> TemporaryDifferences)
{
    public IReadOnlyList<DeferredTaxRollForward> DeferredTaxRollForwards { get; init; } =
        Array.Empty<DeferredTaxRollForward>();
    public CurrentTaxReceivableRollForward CurrentTaxReceivable { get; init; } =
        new(0m, 0m, 0m, 0m, 0m);
    /// <summary>Explicitly confirms that the entity assessed and found no temporary differences for the period.</summary>
    public bool NoTemporaryDifferencesConfirmed { get; init; }
    /// <summary>Evidence reference supporting the documented nil temporary-difference assessment.</summary>
    public string? NoTemporaryDifferencesEvidenceReference { get; init; }
    /// <summary>Controlled tax-loss carryforward schedule supporting any utilisation in the current-tax computation.</summary>
    public string? TaxLossUtilisationEvidenceReference { get; init; }
    /// <summary>Controlled tax-credit schedule supporting credits deducted from current tax.</summary>
    public string? TaxCreditEvidenceReference { get; init; }
    /// <summary>Enacted or substantively enacted current-tax rate evidence for the reporting period.</summary>
    public string? CurrentTaxRateEvidenceReference { get; init; }
}
public sealed record DeferredTaxJurisdictionResult(string Jurisdiction, string TaxAuthority, string Currency,
    decimal GrossDeferredTaxAsset, decimal UnrecognisedAmount, decimal NetDeferredTaxAsset,
    decimal DeferredTaxLiability);
public sealed record TaxScheduleResult(decimal TaxableProfit, decimal CalculatedCurrentTax,
    decimal CurrentTaxExpenseDifference, decimal CurrentTaxDifference,
    IReadOnlyList<DeferredTaxJurisdictionResult> DeferredTax,
    bool CurrentTaxReconciled, bool DeferredTaxEvidenceComplete)
{
    public IReadOnlyList<string> SourceEvidenceReferences { get; init; } = Array.Empty<string>();
    public decimal CurrentTaxPayableClosing { get; init; }
    public decimal CurrentTaxReceivableClosing { get; init; }
    public decimal CurrentTaxReceivableDifference { get; init; }
    public bool CurrentTaxReceivableReconciled { get; init; }
}

public sealed record ActuarialObligationMovement(decimal OpeningObligation, decimal CurrentServiceCost,
    decimal PastServiceCost, decimal InterestCost, decimal ActuarialLoss, decimal ActuarialGain,
    decimal BenefitsPaid, decimal ForeignExchangeMovement, decimal ClosingObligationReported);
public sealed record PlanAssetMovement(decimal OpeningFairValue, decimal EmployerContributions,
    decimal EmployeeContributions, decimal InterestIncome, decimal RemeasurementGain,
    decimal RemeasurementLoss, decimal BenefitsPaid, decimal ForeignExchangeMovement,
    decimal ClosingFairValueReported);
public sealed record ActuarialSensitivity(string Assumption, decimal BaseObligation,
    decimal IncreaseScenarioObligation, decimal DecreaseScenarioObligation, string ActuaryReference);
public sealed record ActuarialScheduleInput(SourceScheduleBasis Basis, string ActuaryName,
    string ValuationReference, DateTime ValuationDate, ActuarialObligationMovement Obligation,
    PlanAssetMovement PlanAssets, IReadOnlyList<ActuarialSensitivity> Sensitivities);
public sealed record ActuarialScheduleResult(decimal CalculatedObligation, decimal ObligationDifference,
    decimal CalculatedPlanAssets, decimal PlanAssetDifference, decimal NetDefinedBenefitLiability,
    IReadOnlyList<ActuarialSensitivity> Sensitivities, bool Reconciled)
{
    public IReadOnlyList<string> SourceEvidenceReferences { get; init; } = Array.Empty<string>();
}

public sealed record FairValueMeasurement(string InstrumentReference, string Description,
    decimal FairValue, string Currency, int HierarchyLevel, string ValuationTechnique,
    string SignificantInputs, bool InputsObservable, string ValuationSourceReference)
{
    // Fair-value hierarchy disclosures and ledger controls distinguish assets from liabilities.
    public bool IsLiability { get; init; }
}
public sealed record LevelThreeMovement(decimal Opening, decimal GainsInProfitOrLoss,
    decimal GainsInOtherComprehensiveIncome, decimal Purchases, decimal Issues, decimal Settlements,
    decimal Sales, decimal TransfersIntoLevelThree, decimal TransfersOutOfLevelThree,
    decimal ClosingReported);
public sealed record FairValueScheduleInput(SourceScheduleBasis Basis,
    IReadOnlyList<FairValueMeasurement> Measurements, LevelThreeMovement LevelThreeMovement)
{
    public LevelThreeMovement? LevelThreeLiabilityMovement { get; init; }
}
public sealed record FairValueScheduleResult(decimal LevelOneTotal, decimal LevelTwoTotal,
    decimal LevelThreeTotal, decimal LevelThreeCalculatedClosing, decimal LevelThreeDifference,
    int MeasurementCount, bool HierarchyEvidenceComplete, bool Reconciled)
{
    public IReadOnlyList<string> SourceEvidenceReferences { get; init; } = Array.Empty<string>();
    public decimal LevelOneAssets { get; init; }
    public decimal LevelOneLiabilities { get; init; }
    public decimal LevelTwoAssets { get; init; }
    public decimal LevelTwoLiabilities { get; init; }
    public decimal LevelThreeAssets { get; init; }
    public decimal LevelThreeLiabilities { get; init; }
    public decimal LevelThreeLiabilityCalculatedClosing { get; init; }
    public decimal LevelThreeLiabilityDifference { get; init; }
}

/// <summary>
/// Calculates structured schedule mechanics using a caller-supplied policy identifier and source
/// references. It validates reconciliations and evidence boundaries, but does not itself retrieve or
/// authenticate those records; callers must resolve the approved policy and source evidence first.
/// It does not invent loss rates, actuarial valuations, tax law, lease cash flows or fair-value inputs.
/// </summary>
public static class FrameworkSourceScheduleEngine
{
    public static bool IsSupported(string framework, string topic, string treatmentCode) =>
        (framework == "IFRS" && topic == "financial-instruments" &&
            treatmentCode == "ifrs.financial-instruments.ifrs9-ecl-provision-matrix") ||
        FrameworkCreditLossModel.IsSupported(framework, topic, treatmentCode);

    // The provision-matrix schedule is a distinct IFRS 9 simplified-approach
    // mechanism. General IFRS 9, CECL, SME and IPSAS credit-loss models are
    // implemented by FrameworkCreditLossModel and must not be routed here.
    public static bool IsEclProvisionMatrixSupported(string framework, string topic, string treatmentCode) =>
        framework == "IFRS" && topic == "financial-instruments" &&
        treatmentCode == "ifrs.financial-instruments.ifrs9-ecl-provision-matrix";

    public static void ValidateEclPolicyScenarios(IReadOnlyList<EclScenario> scenarios) =>
        _ = CalculateExpectedCreditLoss(
            new SourceScheduleBasis(Guid.NewGuid(), "XTS", new[] { "POLICY-VALIDATION" }, "Approved IFRS 9 provision matrix validation only (XTS is a test currency, not a posting currency)"),
            new[] { new EclReceivable("POLICY-VALIDATION", "POLICY", 0, 0m) }, scenarios);

    public static EclScheduleResult CalculateExpectedCreditLoss(SourceScheduleBasis basis,
        IReadOnlyList<EclReceivable> receivables, IReadOnlyList<EclScenario> scenarios)
    {
        ValidateBasis(basis);
        if (scenarios == null || scenarios.Count == 0)
            throw new InvalidOperationException("ECL requires an approved forward-looking scenario matrix; a reconciled zero-exposure population is valid.");
        if (receivables == null || receivables.Any(x => x == null ||
            string.IsNullOrWhiteSpace(x.SourceId) || string.IsNullOrWhiteSpace(x.CustomerReference) ||
            x.DaysPastDue < 0 || x.Exposure < 0m) ||
            receivables.Select(x => x.SourceId).Distinct(StringComparer.Ordinal).Count() != receivables.Count)
            throw new InvalidOperationException("ECL source exposures must be supplied and have unique source IDs, customer references, non-negative days past due and non-negative exposure.");
        if (scenarios.Any(x => x == null) || scenarios.Any(x => string.IsNullOrWhiteSpace(x.Name) || x.WeightPercent <= 0m ||
            x.Bands == null || x.Bands.Count == 0 || x.Bands.Any(b => b == null)) ||
            scenarios.Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != scenarios.Count ||
            scenarios.Sum(x => x.WeightPercent) != 100m)
            throw new InvalidOperationException("ECL scenarios require unique names, positive weights and weights totalling exactly 100 percent.");
        var results = new List<EclScenarioResult>();
        foreach (var scenario in scenarios)
        {
            var bands = scenario.Bands.OrderBy(x => x.FromDays).ToArray();
            if (bands[0].FromDays != 0 || bands[^1].ToDays != int.MaxValue ||
                bands.Any(x => x.FromDays < 0 || x.ToDays < x.FromDays ||
                    x.LossRatePercent < 0m || x.LossRatePercent > 100m) ||
                bands.Zip(bands.Skip(1), (a, b) => b.FromDays <= a.ToDays ||
                    (a.ToDays != int.MaxValue && b.FromDays != a.ToDays + 1)).Any(x => x))
                throw new InvalidOperationException($"ECL scenario '{scenario.Name}' must cover all non-negative ageing days with valid, non-overlapping, continuous bands.");
            decimal loss = 0m;
            foreach (var receivable in receivables)
            {
                var band = bands.SingleOrDefault(x => receivable.DaysPastDue >= x.FromDays && receivable.DaysPastDue <= x.ToDays)
                    ?? throw new InvalidOperationException($"ECL scenario '{scenario.Name}' does not cover {receivable.DaysPastDue} days past due.");
                loss += receivable.Exposure * band.LossRatePercent / 100m;
            }
            results.Add(new EclScenarioResult(scenario.Name, scenario.WeightPercent,
                Math.Round(loss, 2, MidpointRounding.ToEven)));
        }
        var gross = receivables.Sum(x => x.Exposure);
        var weighted = Math.Round(results.Sum(x => x.ExpectedLoss * x.WeightPercent / 100m), 2, MidpointRounding.ToEven);
        return new EclScheduleResult(gross, results, weighted,
            gross == 0m ? 0m : Math.Round(weighted / gross * 100m, 4, MidpointRounding.ToEven),
            basis.MeasurementBasis)
        {
            SourceEvidenceReferences = basis.SourceEvidenceReferences
        };
    }

    public static LeaseScheduleResult ReconcileLeaseSchedule(LeaseScheduleInput input)
    {
        if (input == null || input.Basis == null || input.Liability == null || input.RightOfUseAsset == null)
            throw new InvalidOperationException("Lease schedule, policy basis, liability and right-of-use movements are required.");
        ValidateBasis(input.Basis);
        var l = input.Liability;
        var r = input.RightOfUseAsset;
        if (new[] { l.Opening, l.Additions, l.InterestAccretion, l.Payments, l.Derecognitions,
            l.ClosingReported, r.Opening, r.Additions, r.Depreciation, r.Impairment,
            r.Disposals, r.ClosingReported }.Any(x => x < 0m) ||
            input.Maturities == null || input.Maturities.Count == 0 || input.Maturities.Any(x => x == null || string.IsNullOrWhiteSpace(x.Period) || x.UndiscountedPayments < 0m) ||
            input.Maturities.Select(x => x.Period.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != input.Maturities.Count)
            throw new InvalidOperationException("Lease roll-forward amounts and contractual maturity cash flows must be non-negative; use signed movement fields for credits or FX gains.");
        var liability = l.Opening + l.Additions + l.InterestAccretion + l.Remeasurements +
            l.ForeignExchangeMovement - l.Payments - l.Derecognitions;
        var rou = r.Opening + r.Additions + r.Remeasurements + r.ForeignExchangeMovement -
            r.Depreciation - r.Impairment - r.Disposals;
        if (liability < 0m || rou < 0m)
            throw new InvalidOperationException("Lease liability and right-of-use carrying amounts cannot be negative.");
        var liabilityDifference = Math.Round(liability - l.ClosingReported, 2, MidpointRounding.ToEven);
        var rouDifference = Math.Round(rou - r.ClosingReported, 2, MidpointRounding.ToEven);
        return new LeaseScheduleResult(liability, liabilityDifference, rou, rouDifference,
            input.Maturities.Sum(x => x.UndiscountedPayments),
            Math.Abs(liabilityDifference) <= 0.01m && Math.Abs(rouDifference) <= 0.01m)
        {
            SourceEvidenceReferences = input.Basis.SourceEvidenceReferences
        };
    }

    public static TaxScheduleResult CalculateTaxSchedule(TaxScheduleInput input)
    {
        if (input == null || input.Basis == null || input.CurrentTax == null)
            throw new InvalidOperationException("Tax schedule, policy basis and current-tax roll-forward are required.");
        ValidateBasis(input.Basis);
        if (input.TaxRatePercent < 0m || input.TaxRatePercent > 100m || input.TaxCredits < 0m ||
            input.TaxLossUtilised < 0m || input.PermanentAdditions < 0m || input.PermanentDeductions < 0m ||
            input.TemporaryDifferenceAdditions < 0m || input.TemporaryDifferenceDeductions < 0m ||
            input.TemporaryDifferences == null || input.DeferredTaxRollForwards == null)
            throw new InvalidOperationException("Tax rates, credits, losses and permanent-difference inputs must be non-negative and rates cannot exceed 100 percent.");
        var taxable = input.AccountingProfitBeforeTax + input.PermanentAdditions -
            input.PermanentDeductions + input.TemporaryDifferenceAdditions -
            input.TemporaryDifferenceDeductions - input.TaxLossUtilised;
        var currentTax = Math.Max(0m, taxable * input.TaxRatePercent / 100m - input.TaxCredits);
        var roll = input.CurrentTax;
        var receivable = input.CurrentTaxReceivable
            ?? throw new InvalidOperationException("A current-tax receivable roll-forward is required, including an explicit zero balance where no tax asset exists.");
        if (new[] { roll.OpeningPayable, roll.CurrentTaxExpense, roll.TaxPaid, roll.WithholdingCredits, roll.ClosingPayableReported,
                receivable.OpeningReceivable, receivable.AdditionalPrepayments, receivable.RefundsReceived,
                receivable.AppliedAgainstPayable, receivable.ClosingReceivableReported }.Any(x => x < 0m))
            throw new InvalidOperationException("Current-tax payable, receivable, expense, payment, refund, credit and closing amounts must be non-negative.");
        if (receivable.AppliedAgainstPayable > roll.WithholdingCredits)
            throw new InvalidOperationException("Current-tax receivable applied against payable cannot exceed the total current-tax credits applied to the payable roll-forward.");
        var currentTaxEvidenceComplete =
            (input.TaxLossUtilised == 0m ||
                (!string.IsNullOrWhiteSpace(input.TaxLossUtilisationEvidenceReference) &&
                 input.Basis.SourceEvidenceReferences.Contains(
                     input.TaxLossUtilisationEvidenceReference, StringComparer.Ordinal))) &&
            (input.TaxCredits == 0m ||
                (!string.IsNullOrWhiteSpace(input.TaxCreditEvidenceReference) &&
                 input.Basis.SourceEvidenceReferences.Contains(
                     input.TaxCreditEvidenceReference, StringComparer.Ordinal))) &&
            (input.TaxRatePercent == 0m ||
                (!string.IsNullOrWhiteSpace(input.CurrentTaxRateEvidenceReference) &&
                 input.Basis.SourceEvidenceReferences.Contains(
                     input.CurrentTaxRateEvidenceReference, StringComparer.Ordinal)));
        var currentExpenseDifference = Math.Round(currentTax - roll.CurrentTaxExpense, 2, MidpointRounding.ToEven);
        var currentClosing = roll.OpeningPayable + roll.CurrentTaxExpense + roll.PriorPeriodAdjustment -
            roll.TaxPaid - roll.WithholdingCredits;
        var currentDifference = Math.Round(currentClosing - roll.ClosingPayableReported, 2, MidpointRounding.ToEven);
        var currentReceivableClosing = receivable.OpeningReceivable + receivable.AdditionalPrepayments -
            receivable.RefundsReceived - receivable.AppliedAgainstPayable;
        var currentReceivableDifference = Math.Round(
            currentReceivableClosing - receivable.ClosingReceivableReported, 2, MidpointRounding.ToEven);
        var currentReceivableReconciled = currentReceivableClosing >= 0m &&
            Math.Abs(currentReceivableDifference) <= 0.01m;
        var deferred = new List<DeferredTaxJurisdictionResult>();
        var hasTemporaryDifferences = input.TemporaryDifferences.Count > 0;
        var nilAssessmentEvidenceValid = !hasTemporaryDifferences &&
            input.NoTemporaryDifferencesConfirmed &&
            !string.IsNullOrWhiteSpace(input.NoTemporaryDifferencesEvidenceReference) &&
            input.Basis.SourceEvidenceReferences.Contains(
                input.NoTemporaryDifferencesEvidenceReference, StringComparer.Ordinal) &&
            input.DeferredTaxRollForwards.Count == 0;
        var complete = hasTemporaryDifferences || nilAssessmentEvidenceValid;
        if (hasTemporaryDifferences && input.NoTemporaryDifferencesConfirmed)
            complete = false;
        foreach (var group in input.TemporaryDifferences.GroupBy(x =>
            (x.Jurisdiction, x.TaxAuthority, x.Currency)))
        {
            if (group.Any(x => string.IsNullOrWhiteSpace(x.Jurisdiction) || string.IsNullOrWhiteSpace(x.TaxAuthority) ||
                string.IsNullOrWhiteSpace(x.Currency) || x.Currency.Trim().Length != 3 ||
                string.IsNullOrWhiteSpace(x.Description) ||
                x.EnactedRatePercent < 0m || x.EnactedRatePercent > 100m || x.UnrecognisedAmount < 0m))
                throw new InvalidOperationException("Deferred-tax differences require a jurisdiction, tax authority, currency, description and enacted rate.");
            if (group.Any(x => string.IsNullOrWhiteSpace(x.SourceReference) ||
                !input.Basis.SourceEvidenceReferences.Contains(x.SourceReference, StringComparer.Ordinal) ||
                string.IsNullOrWhiteSpace(x.TaxRateEvidenceReference) ||
                !input.Basis.SourceEvidenceReferences.Contains(x.TaxRateEvidenceReference, StringComparer.Ordinal)))
                complete = false;
            decimal dta = 0m, dtl = 0m, unrecognised = 0m;
            foreach (var item in group)
            {
                var calculated = Math.Abs(item.TaxBaseDifference) * item.EnactedRatePercent / 100m;
                if (item.IsDeductible)
                {
                    dta += calculated;
                    unrecognised += item.UnrecognisedAmount;
                    if (item.RecognisedDeferredTaxAsset < 0m || item.RecognisedDeferredTaxLiability != 0m)
                        throw new InvalidOperationException("Deductible temporary differences must map to deferred tax assets, not deferred tax liabilities.");
                    if (item.RecognisedDeferredTaxAsset > 0m &&
                        (!item.ProbableFutureTaxableProfit ||
                         string.IsNullOrWhiteSpace(item.RecoverabilityEvidenceReference) ||
                         !input.Basis.SourceEvidenceReferences.Contains(
                             item.RecoverabilityEvidenceReference, StringComparer.Ordinal)))
                        complete = false;
                }
                else
                {
                    dtl += calculated;
                    if (item.RecognisedDeferredTaxLiability < 0m || item.RecognisedDeferredTaxAsset != 0m ||
                        item.UnrecognisedAmount != 0m)
                        throw new InvalidOperationException("Taxable temporary differences must map to deferred tax liabilities; unrecognised deferred tax asset amounts apply only to deductible differences.");
                }
            }
            var reportedDta = group.Where(x => x.IsDeductible).Sum(x => x.RecognisedDeferredTaxAsset);
            var reportedDtl = group.Where(x => !x.IsDeductible).Sum(x => x.RecognisedDeferredTaxLiability);
            if (Math.Abs(reportedDta - Math.Max(0m, dta - unrecognised)) > 0.01m ||
                Math.Abs(reportedDtl - dtl) > 0.01m || unrecognised > dta + 0.01m) complete = false;
            deferred.Add(new DeferredTaxJurisdictionResult(group.Key.Jurisdiction, group.Key.TaxAuthority,
                group.Key.Currency, dta, unrecognised, Math.Max(0m, dta - unrecognised), dtl));
        }

        var deferredRollForwards = input.DeferredTaxRollForwards;
        if (deferredRollForwards.Any(x => x == null) ||
            deferredRollForwards.GroupBy(x => (x.Jurisdiction, x.TaxAuthority, x.Currency))
                .Any(x => x.Count() != 1) ||
            deferredRollForwards.Count != deferred.Count)
            complete = false;
        foreach (var closing in deferred)
        {
            var matching = deferredRollForwards.Where(x => x != null &&
                x.Jurisdiction == closing.Jurisdiction &&
                x.TaxAuthority == closing.TaxAuthority &&
                string.Equals(x.Currency, closing.Currency, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matching.Length != 1) { complete = false; continue; }
            var movement = matching[0];
            var nonNegativeAmounts = new[]
            {
                movement.OpeningDeferredTaxAsset, movement.AssetOriginations, movement.AssetReversals,
                movement.ClosingDeferredTaxAssetReported, movement.OpeningDeferredTaxLiability,
                movement.LiabilityOriginations, movement.LiabilityReversals,
                movement.ClosingDeferredTaxLiabilityReported
            };
            if (string.IsNullOrWhiteSpace(movement.Jurisdiction) ||
                string.IsNullOrWhiteSpace(movement.TaxAuthority) ||
                string.IsNullOrWhiteSpace(movement.Currency) ||
                !movement.Currency.Equals(closing.Currency, StringComparison.OrdinalIgnoreCase) ||
                nonNegativeAmounts.Any(x => x < 0m))
            {
                complete = false;
                continue;
            }
            var calculatedAsset = movement.OpeningDeferredTaxAsset + movement.AssetOriginations -
                movement.AssetReversals + movement.AssetForeignExchangeMovement;
            var calculatedLiability = movement.OpeningDeferredTaxLiability + movement.LiabilityOriginations -
                movement.LiabilityReversals + movement.LiabilityForeignExchangeMovement;
            if (calculatedAsset < 0m || calculatedLiability < 0m ||
                Math.Abs(calculatedAsset - movement.ClosingDeferredTaxAssetReported) > 0.01m ||
                Math.Abs(calculatedLiability - movement.ClosingDeferredTaxLiabilityReported) > 0.01m ||
                Math.Abs(movement.ClosingDeferredTaxAssetReported - closing.NetDeferredTaxAsset) > 0.01m ||
                Math.Abs(movement.ClosingDeferredTaxLiabilityReported - closing.DeferredTaxLiability) > 0.01m)
                complete = false;
        }

        return new TaxScheduleResult(taxable, Math.Round(currentTax, 2, MidpointRounding.ToEven),
            currentExpenseDifference, currentDifference, deferred,
            Math.Abs(currentExpenseDifference) <= 0.01m && Math.Abs(currentDifference) <= 0.01m &&
                currentClosing >= 0m && currentReceivableReconciled && currentTaxEvidenceComplete, complete)
        {
            SourceEvidenceReferences = input.Basis.SourceEvidenceReferences,
            CurrentTaxPayableClosing = currentClosing,
            CurrentTaxReceivableClosing = currentReceivableClosing,
            CurrentTaxReceivableDifference = currentReceivableDifference,
            CurrentTaxReceivableReconciled = currentReceivableReconciled
        };
    }

    public static ActuarialScheduleResult ReconcileActuarialSchedule(ActuarialScheduleInput input)
    {
        if (input == null || input.Basis == null || input.Obligation == null || input.PlanAssets == null)
            throw new InvalidOperationException("Actuarial schedule, policy basis, obligation and plan-asset movements are required.");
        ValidateBasis(input.Basis);
        if (string.IsNullOrWhiteSpace(input.ActuaryName) || string.IsNullOrWhiteSpace(input.ValuationReference) ||
            input.ValuationDate == default || input.Sensitivities == null || input.Sensitivities.Count == 0 ||
            !input.Basis.SourceEvidenceReferences.Contains(input.ValuationReference, StringComparer.Ordinal) ||
            input.Sensitivities.Any(x => x == null || string.IsNullOrWhiteSpace(x.ActuaryReference) ||
                !input.Basis.SourceEvidenceReferences.Contains(x.ActuaryReference, StringComparer.Ordinal)))
            throw new InvalidOperationException("A named actuary, dated valuation and every sensitivity output must resolve to the controlled register source evidence.");
        var o = input.Obligation;
        var p = input.PlanAssets;
        if (new[] { o.OpeningObligation, o.CurrentServiceCost, o.PastServiceCost, o.InterestCost,
            o.ActuarialLoss, o.ActuarialGain, o.BenefitsPaid, o.ClosingObligationReported,
            p.OpeningFairValue, p.EmployerContributions, p.EmployeeContributions, p.InterestIncome,
            p.RemeasurementGain, p.RemeasurementLoss, p.BenefitsPaid, p.ClosingFairValueReported }.Any(x => x < 0m))
            throw new InvalidOperationException("Actuarial roll-forward components must be non-negative; represent gains and losses in their dedicated fields.");
        if (input.Sensitivities.Any(x => string.IsNullOrWhiteSpace(x.Assumption) ||
            string.IsNullOrWhiteSpace(x.ActuaryReference) || x.BaseObligation < 0m ||
            x.IncreaseScenarioObligation < 0m || x.DecreaseScenarioObligation < 0m ||
            Math.Abs(x.BaseObligation - input.Obligation.ClosingObligationReported) > 0.01m) ||
            input.Sensitivities.Select(x => x.Assumption.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase).Count() != input.Sensitivities.Count)
            throw new InvalidOperationException("Actuarial sensitivity outputs require unique named assumptions, consistent base obligations and actuary source references.");
        var obligation = o.OpeningObligation + o.CurrentServiceCost + o.PastServiceCost + o.InterestCost +
            o.ActuarialLoss - o.ActuarialGain - o.BenefitsPaid + o.ForeignExchangeMovement;
        var assets = p.OpeningFairValue + p.EmployerContributions + p.EmployeeContributions + p.InterestIncome +
            p.RemeasurementGain - p.RemeasurementLoss - p.BenefitsPaid + p.ForeignExchangeMovement;
        if (obligation < 0m || assets < 0m)
            throw new InvalidOperationException("Actuarial obligation and plan-asset closing balances cannot be negative.");
        var obligationDifference = Math.Round(obligation - o.ClosingObligationReported, 2, MidpointRounding.ToEven);
        var assetDifference = Math.Round(assets - p.ClosingFairValueReported, 2, MidpointRounding.ToEven);
        return new ActuarialScheduleResult(obligation, obligationDifference, assets, assetDifference,
            Math.Round(obligation - assets, 2, MidpointRounding.ToEven), input.Sensitivities,
            Math.Abs(obligationDifference) <= 0.01m && Math.Abs(assetDifference) <= 0.01m)
        {
            SourceEvidenceReferences = input.Basis.SourceEvidenceReferences
        };
    }

    public static FairValueScheduleResult ReconcileFairValueSchedule(FairValueScheduleInput input)
    {
        if (input == null || input.Basis == null || input.LevelThreeMovement == null)
            throw new InvalidOperationException("Fair-value schedule, policy basis and Level 3 asset roll-forward are required.");
        ValidateBasis(input.Basis);
        if (input.Measurements == null || input.Measurements.Count == 0 || input.Measurements.Any(x => x == null) ||
            input.Measurements.Select(x => x.InstrumentReference?.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != input.Measurements.Count)
            throw new InvalidOperationException("Fair-value measurement requires unique instrument-level valuation evidence.");
        var complete = input.Measurements.All(x => !string.IsNullOrWhiteSpace(x.InstrumentReference) &&
            !string.IsNullOrWhiteSpace(x.Description) && !string.IsNullOrWhiteSpace(x.Currency) &&
            !string.IsNullOrWhiteSpace(x.ValuationTechnique) && !string.IsNullOrWhiteSpace(x.SignificantInputs) &&
            !string.IsNullOrWhiteSpace(x.ValuationSourceReference) &&
            input.Basis.SourceEvidenceReferences.Contains(x.ValuationSourceReference, StringComparer.Ordinal) &&
            x.FairValue >= 0m && x.Currency.Equals(input.Basis.Currency, StringComparison.OrdinalIgnoreCase) &&
            x.HierarchyLevel is >= 1 and <= 3 &&
            (x.HierarchyLevel == 1 ? x.InputsObservable &&
                x.ValuationTechnique.Contains("quoted", StringComparison.OrdinalIgnoreCase) :
             x.HierarchyLevel == 2 ? x.InputsObservable : !x.InputsObservable));
        var level3 = input.LevelThreeMovement;
        var liabilityMovement = input.LevelThreeLiabilityMovement;
        var levelThree = input.Measurements.Where(x => x.HierarchyLevel == 3).ToArray();
        var levelThreeAssets = levelThree.Where(x => !x.IsLiability).ToArray();
        var levelThreeLiabilities = levelThree.Where(x => x.IsLiability).ToArray();
        ValidateLevelThreeMovement(level3);
        if (levelThreeLiabilities.Length > 0 && liabilityMovement == null) complete = false;
        if (liabilityMovement != null) ValidateLevelThreeMovement(liabilityMovement);

        var calculatedLevel3 = CalculateLevelThreeClosing(level3);
        var difference = Math.Round(calculatedLevel3 - level3.ClosingReported, 2, MidpointRounding.ToEven);
        var calculatedLiabilityLevel3 = liabilityMovement == null ? 0m :
            CalculateLevelThreeClosing(liabilityMovement);
        var liabilityDifference = liabilityMovement == null ? 0m :
            Math.Round(calculatedLiabilityLevel3 - liabilityMovement.ClosingReported, 2, MidpointRounding.ToEven);
        var level3Total = levelThree.Sum(x => x.FairValue);
        if (Math.Abs(levelThreeAssets.Sum(x => x.FairValue) - level3.ClosingReported) > 0.01m ||
            (liabilityMovement == null
                ? levelThreeLiabilities.Length > 0
                : Math.Abs(levelThreeLiabilities.Sum(x => x.FairValue) - liabilityMovement.ClosingReported) > 0.01m))
            complete = false;
        var levelOne = input.Measurements.Where(x => x.HierarchyLevel == 1).ToArray();
        var levelTwo = input.Measurements.Where(x => x.HierarchyLevel == 2).ToArray();
        var liabilityRollForwardReconciled = liabilityMovement == null
            ? levelThreeLiabilities.Length == 0 : Math.Abs(liabilityDifference) <= 0.01m;
        return new FairValueScheduleResult(levelOne.Sum(x => x.FairValue),
            levelTwo.Sum(x => x.FairValue), level3Total,
            calculatedLevel3, difference, input.Measurements.Count, complete,
            complete && Math.Abs(difference) <= 0.01m && liabilityRollForwardReconciled)
        {
            SourceEvidenceReferences = input.Basis.SourceEvidenceReferences,
            LevelOneAssets = levelOne.Where(x => !x.IsLiability).Sum(x => x.FairValue),
            LevelOneLiabilities = levelOne.Where(x => x.IsLiability).Sum(x => x.FairValue),
            LevelTwoAssets = levelTwo.Where(x => !x.IsLiability).Sum(x => x.FairValue),
            LevelTwoLiabilities = levelTwo.Where(x => x.IsLiability).Sum(x => x.FairValue),
            LevelThreeAssets = levelThreeAssets.Sum(x => x.FairValue),
            LevelThreeLiabilities = levelThreeLiabilities.Sum(x => x.FairValue),
            LevelThreeLiabilityCalculatedClosing = calculatedLiabilityLevel3,
            LevelThreeLiabilityDifference = liabilityDifference
        };

        static void ValidateLevelThreeMovement(LevelThreeMovement movement)
        {
            if (new[] { movement.Opening, movement.Purchases, movement.Issues, movement.Settlements,
                movement.Sales, movement.TransfersIntoLevelThree, movement.TransfersOutOfLevelThree,
                movement.ClosingReported }.Any(x => x < 0m))
                throw new InvalidOperationException("Level 3 opening, closing and movement amounts must be non-negative; gains and losses must be signed in the gain/loss fields.");
        }

        static decimal CalculateLevelThreeClosing(LevelThreeMovement movement) =>
            movement.Opening + movement.GainsInProfitOrLoss + movement.GainsInOtherComprehensiveIncome +
            movement.Purchases + movement.Issues - movement.Settlements - movement.Sales +
            movement.TransfersIntoLevelThree - movement.TransfersOutOfLevelThree;
    }

    private static void ValidateBasis(SourceScheduleBasis basis)
    {
        if (basis == null || basis.ApprovedPolicyRuleId == Guid.Empty || string.IsNullOrWhiteSpace(basis.Currency) ||
            basis.Currency.Trim().Length != 3 || string.IsNullOrWhiteSpace(basis.MeasurementBasis) ||
            basis.SourceEvidenceReferences == null || basis.SourceEvidenceReferences.Count == 0 ||
            basis.SourceEvidenceReferences.Any(x => string.IsNullOrWhiteSpace(x)))
            throw new InvalidOperationException("A published approved policy reference, three-character currency, measurement basis and source evidence references are mandatory.");
    }
}
