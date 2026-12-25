using System.Text.Json;

namespace ApexERP.Application.Services;

public sealed record EmployeeBenefitActuarialSensitivity(
    string AssumptionCode, string IncreaseScenario, string DecreaseScenario,
    decimal IncreaseScenarioObligation, decimal DecreaseScenarioObligation,
    string Methodology, string Limitations, string EvidenceReference,
    string PriorPeriodChangeExplanation);
public sealed record EmployeeBenefitMaturityBand(
    string TimeBand, decimal DiscountedObligation, decimal UndiscountedExpectedPayments,
    string EvidenceReference);
public sealed record EmployeeBenefitPlanAssetClass(
    string AssetClass, decimal FairValue, string ValuationBasis, string EvidenceReference);
public sealed record EmployeeBenefitProjectedBenefitCashFlow(
    DateTime PaymentDate, decimal ExpectedBenefitPayment, decimal DiscountRate, string EvidenceReference);
public sealed record EmployeeBenefitNetPositionMovement(
    DateTime MovementDate, decimal EmployerContribution, decimal ObligationBenefitsPaid,
    decimal PlanAssetBenefitsPaid, string EvidenceReference,
    decimal ObligationSettlementMovement = 0m, decimal PlanAssetSettlementMovement = 0m);

public sealed record FrameworkAccountingEngineInput(
    decimal Cost,
    string Currency,
    bool ControlObtained = false,
    bool ProbableFutureBenefitsOrServicePotential = false,
    bool CostReliablyMeasurable = false,
    decimal? NetRealisableValue = null,
    decimal? CurrentReplacementCost = null,
    decimal ResidualValue = 0m,
    int UsefulLifeMonths = 0,
    int ElapsedMonths = 0,
    decimal AccumulatedDepreciation = 0m,
    decimal ImpairmentLoss = 0m,
    string InventoryCostingMethod = "FIFO",
    bool PresentObligationExists = false,
    bool ProbableOutflow = false,
    decimal? ProvisionBestEstimate = null,
    decimal DiscountRate = 0m,
    decimal SettlementYears = 0m,
    bool DiscountingMaterial = false,
    bool UnderlyingConditionExists = false,
    bool ContractExists = false,
    bool CollectabilityProbable = false,
    bool PerformanceObligationSatisfied = false,
    bool OverTimeRecognition = false,
    bool ControlTransferred = false,
    decimal ProgressPercentage = 0m,
    decimal TransactionPrice = 0m,
    decimal BillingToDate = 0m,
    bool VariableConsiderationPresent = false,
    bool VariableConsiderationConstrained = false,
    decimal LeaseMonthlyPayment = 0m,
    int LeaseTermMonths = 0,
    int LeaseElapsedMonths = 0,
    decimal LeaseAnnualDiscountRate = 0m,
    decimal LeaseInitialDirectCosts = 0m,
    decimal LeaseIncentives = 0m,
    decimal LeaseRestorationObligation = 0m,
    bool LeaseFinanceClassification = false,
    bool LeaseExemptionApplied = false,
    bool LeasePurchaseOptionExerciseProbable = false,
    bool LeaseVariablePayments = false,
    decimal ImpairmentCarryingAmount = 0m,
    decimal? ImpairmentFairValueLessCostsOfDisposal = null,
    decimal? ImpairmentValueInUse = null,
    decimal? ImpairmentUndiscountedCashFlows = null,
    decimal? ImpairmentFairValue = null,
    bool ImpairmentAssetIsCashGenerating = true,
    bool EmployeeBenefitServiceRendered = false,
    string EmployeeBenefitCategory = "defined-contribution",
    decimal EmployeeBenefitContribution = 0m,
    decimal? EmployeeBenefitShortTermAmount = null,
    decimal? EmployeeBenefitDefinedBenefitObligation = null,
    decimal? EmployeeBenefitPlanAssets = null,
    decimal? EmployeeBenefitCurrentServiceCost = null,
    decimal? EmployeeBenefitPastServiceCost = null,
    decimal? EmployeeBenefitNetInterest = null,
    decimal? EmployeeBenefitRemeasurement = null,
    decimal? EmployeeBenefitInterestCost = null,
    decimal? EmployeeBenefitExpectedReturnOnPlanAssets = null,
    decimal? EmployeeBenefitPriorServiceCostAmortisation = null,
    decimal? EmployeeBenefitActuarialGainLossAmortisation = null,
    decimal? EmployeeBenefitAssetCeiling = null,
    decimal EmployeeBenefitDiscountRate = 0m,
    string? EmployeeBenefitActuarialValuationReference = null,
    DateTime? EmployeeBenefitActuarialValuationDate = null,
    string? EmployeeBenefitActuarialValuationMethod = null,
    string? EmployeeBenefitActuaryName = null,
    string? EmployeeBenefitActuaryCredential = null,
    string? EmployeeBenefitMortalityAssumptionReference = null,
    decimal? EmployeeBenefitSalaryGrowthRate = null,
    decimal? EmployeeBenefitInflationRate = null,
    decimal? EmployeeBenefitCurrentPortion = null,
    decimal? EmployeeBenefitNonCurrentPortion = null,
    decimal? EmployeeBenefitSensitivityObligationIncrease1Pct = null,
    decimal? EmployeeBenefitSensitivityObligationDecrease1Pct = null,
    bool EmployeeBenefitTerminationOfferIrrevocable = false,
    bool EmployeeBenefitTerminationRestructuringRecognised = false,
    decimal? EmployeeBenefitTerminationAmount = null,
    int? EmployeeBenefitTerminationSettlementMonths = null,
    int? EmployeeBenefitShortTermSettlementMonths = null,
    string? EmployeeBenefitServiceEvidenceReference = null,
    string? EmployeeBenefitEstimateEvidenceReference = null,
    string? EmployeeBenefitTerminationEvidenceReference = null,
    string? EmployeeBenefitActuarialRollForwardEvidenceReference = null,
    bool EmployeeBenefitMultiEmployerPlan = false,
    string? EmployeeBenefitMultiEmployerClassification = null,
    bool EmployeeBenefitMultiEmployerReliableAllocationAvailable = false,
    decimal? EmployeeBenefitMultiEmployerContributionPayable = null,
    decimal? EmployeeBenefitMultiEmployerDeficitFundingObligation = null,
    string? EmployeeBenefitMultiEmployerEvidenceReference = null,
    string? EmployeeBenefitSalaryGrowthEvidenceReference = null,
    string? EmployeeBenefitInflationEvidenceReference = null,
    string? EmployeeBenefitDiscountRateEvidenceReference = null,
    string? EmployeeBenefitMultiEmployerInsufficientInformationReason = null,
    string? EmployeeBenefitMultiEmployerFundingArrangement = null,
    string? EmployeeBenefitMultiEmployerContributionRateMethod = null,
    decimal? EmployeeBenefitMultiEmployerMinimumFundingRequirement = null,
    string? EmployeeBenefitMultiEmployerOtherEntityLiabilityDescription = null,
    string? EmployeeBenefitMultiEmployerDeficitAllocationTerms = null,
    string? EmployeeBenefitMultiEmployerWindUpWithdrawalTerms = null,
    decimal? EmployeeBenefitOpeningObligation = null,
    decimal? EmployeeBenefitOpeningPlanAssets = null,
    decimal? EmployeeBenefitObligationBenefitsPaid = null,
    decimal? EmployeeBenefitPlanAssetBenefitsPaid = null,
    decimal? EmployeeBenefitEmployerContributions = null,
    decimal? EmployeeBenefitActualReturnOnPlanAssets = null,
    decimal? EmployeeBenefitPlanAssetInterestIncome = null,
    decimal? EmployeeBenefitObligationRemeasurement = null,
    decimal? EmployeeBenefitPlanAssetRemeasurement = null,
    decimal? EmployeeBenefitObligationFxMovement = null,
    decimal? EmployeeBenefitPlanAssetFxMovement = null,
    decimal? EmployeeBenefitObligationSettlementMovement = null,
    decimal? EmployeeBenefitPlanAssetSettlementMovement = null,
    string? EmployeeBenefitObligationRollforwardEvidenceReference = null,
    string? EmployeeBenefitPlanAssetsRollforwardEvidenceReference = null,
    string? EmployeeBenefitNetInterestEvidenceReference = null,
    string? EmployeeBenefitSensitivityEvidenceReference = null,
    string? EmployeeBenefitAssetCeilingEvidenceReference = null,
    IReadOnlyList<EmployeeBenefitActuarialSensitivity>? EmployeeBenefitSensitivityScenarios = null,
    IReadOnlyList<EmployeeBenefitMaturityBand>? EmployeeBenefitMaturityAnalysis = null,
    IReadOnlyList<EmployeeBenefitPlanAssetClass>? EmployeeBenefitPlanAssetComposition = null,
    decimal? EmployeeBenefitWeightedAverageDurationYears = null,
    decimal? EmployeeBenefitExpectedEmployerContributionsNextYear = null,
    string? EmployeeBenefitRiskNarrative = null,
    string? EmployeeBenefitAssetLiabilityMatchingStrategy = null,
    string? EmployeeBenefitFutureCashFlowEvidenceReference = null,
    string? EmployeeBenefitTerminationDiscountRateEvidenceReference = null,
    IReadOnlyList<EmployeeBenefitProjectedBenefitCashFlow>? EmployeeBenefitProjectedBenefitCashFlows = null,
    decimal? EmployeeBenefitExpectedReturnRate = null,
    string? EmployeeBenefitExpectedReturnRateEvidenceReference = null,
    string? EmployeeBenefitPastServiceCostEvidenceReference = null,
    bool EmployeeBenefitPlanAmendmentOccurred = false,
    string? EmployeeBenefitPlanAmendmentEvidenceReference = null,
    bool EmployeeBenefitSettlementOccurred = false,
    decimal? EmployeeBenefitSettlementGainLoss = null,
    string? EmployeeBenefitSettlementEvidenceReference = null,
    bool EmployeeBenefitCurtailmentOccurred = false,
    decimal? EmployeeBenefitCurtailmentGainLoss = null,
    string? EmployeeBenefitCurtailmentEvidenceReference = null,
    string? EmployeeBenefitObligationSettlementEvidenceReference = null,
    string? EmployeeBenefitPlanAssetSettlementEvidenceReference = null,
    decimal EmployeeBenefitCapitalisedAmount = 0m,
    string? EmployeeBenefitCapitalisationTarget = null,
    string? EmployeeBenefitCapitalisationEvidenceReference = null,
    decimal? EmployeeBenefitOpeningAssetCeiling = null,
    decimal? EmployeeBenefitAssetCeilingRemeasurement = null,
    DateTime EmployeeBenefitReportingPeriodStart = default,
    IReadOnlyList<EmployeeBenefitNetPositionMovement>? EmployeeBenefitNetPositionMovements = null,
    string? IntangibleAcquisitionType = null,
    bool IntangibleIdentifiable = false,
    bool IntangibleControl = false,
    bool IntangibleFutureBenefitsOrServicePotentialProbable = false,
    bool IntangibleCostReliablyMeasurable = false,
    bool IntangibleDevelopmentCriteriaMet = false,
    string? IntangibleDevelopmentEvidenceReference = null,
    bool IntangibleSoftwareTechnologicalFeasibilityReached = false,
    bool IntangibleSoftwareApplicationDevelopmentStage = false,
    int IntangibleUsefulLifeMonths = 0,
    bool IntangibleIndefiniteUsefulLife = false,
    int IntangibleElapsedMonths = 0,
    decimal IntangibleResidualValue = 0m,
    decimal IntangibleAccumulatedAmortisation = 0m,
    decimal IntangibleImpairmentLoss = 0m,
    string? IntangibleAmortisationMethod = null,
    bool IntangibleAnnualImpairmentAssessmentComplete = false,
    string? IntangibleAnnualImpairmentEvidenceReference = null,
    string? IntangibleResidualValueEvidenceReference = null,
    string? IntangibleEvidenceReference = null,
    string? InvestmentPropertyModel = null,
    bool InvestmentPropertyHeldForRentalOrCapitalAppreciation = false,
    bool InvestmentPropertyControlObtained = false,
    bool InvestmentPropertyCostReliablyMeasurable = false,
    decimal? InvestmentPropertyFairValue = null,
    decimal InvestmentPropertyAccumulatedDepreciation = 0m,
    decimal InvestmentPropertyImpairmentLoss = 0m,
    int InvestmentPropertyUsefulLifeMonths = 0,
    int InvestmentPropertyElapsedMonths = 0,
    decimal InvestmentPropertyResidualValue = 0m,
    bool InvestmentPropertyValuationIndependentlyReviewed = false,
    string? InvestmentPropertyValuationEvidenceReference = null,
    bool InvestmentPropertyUsGaapRealEstateEntityEligible = false,
    decimal BorrowingCostsTotalInterest = 0m,
    decimal BorrowingCostsSpecificBorrowingInterest = 0m,
    decimal BorrowingCostsTemporaryInvestmentIncome = 0m,
    decimal BorrowingCostsWeightedAverageAccumulatedExpenditures = 0m,
    decimal BorrowingCostsGeneralCapitalisationRate = 0m,
    bool BorrowingCostsQualifyingAsset = false,
    bool BorrowingCostsDirectlyAttributable = false,
    bool BorrowingCostsExpendituresIncurred = false,
    bool BorrowingCostsConstructionActivitiesInProgress = false,
    bool BorrowingCostsSuspended = false,
    bool BorrowingCostsSubstantiallyComplete = false,
    string? BorrowingCostsEvidenceReference = null,
    bool InventorySpecificIdentificationJustified = false,
    string? InventorySpecificIdentificationEvidenceReference = null,
    string? InventoryValuationEvidenceReference = null);

public sealed record FrameworkAccountingExecutionResult(
    Guid PolicyRuleId,
    string FrameworkCode,
    string JurisdictionCode,
    string TopicCode,
    string StandardReference,
    DateTime AsOfDate,
    string TreatmentCode,
    bool Recognised,
    string RecognitionBasis,
    decimal GrossCost,
    decimal PeriodDepreciation,
    decimal ImpairmentLoss,
    decimal MeasuredCarryingAmount,
    string PresentationClassification,
    string Currency,
    string DisclosureScheduleJson,
    string ValidationBoundary,
    decimal RecognisedAmount = 0m,
    decimal ContractAsset = 0m,
    decimal ContractLiability = 0m,
    decimal RightOfUseAsset = 0m,
    decimal LeaseLiability = 0m,
    decimal LeaseInterestExpense = 0m,
    decimal OtherComprehensiveIncome = 0m);

/// <summary>
/// Deterministic first-slice framework engine. Only the explicit framework/topic treatment
/// codes listed here are executable; all other topics fail closed. This engine does not
/// establish complete framework compliance or replace independent accounting review.
/// </summary>
public static class FrameworkAccountingTreatmentEngine
{
    private static readonly HashSet<string> BorrowingCostTreatments = new(StringComparer.Ordinal)
    {
        "ifrs.borrowing-costs.ias23.qualifying-asset",
        "ifrs-sme.borrowing-costs.section25.expense",
        "us-gaap.borrowing-costs.asc835-20.qualifying-asset",
        "ipsas.borrowing-costs.ipsas5.qualifying-asset"
    };

    private static readonly HashSet<string> IntangibleTreatments = new(StringComparer.Ordinal)
    {
        "ifrs.intangible.ias38.cost-model",
        "ifrs-sme.intangible.section18.cost-model",
        "us-gaap.intangible.asc350.acquired-and-software",
        "ipsas.intangible.ipsas31.cost-model"
    };

    private static readonly HashSet<string> InvestmentPropertyTreatments = new(StringComparer.Ordinal)
    {
        "ifrs.investment-property.ias40.model",
        "ifrs-sme.investment-property.section16.model",
        "us-gaap.investment-property.asc970.real-estate-entity",
        "ipsas.investment-property.ipsas16.model"
    };

    private static readonly HashSet<string> InventoryTreatments = new(StringComparer.Ordinal)
    {
        "ifrs.inventory.lower-cost-nrv",
        "ifrs-sme.inventory.lower-cost-nrv",
        "us-gaap.inventory.non-lifo.lower-cost-nrv",
        "ipsas.inventory.exchange.lower-cost-nrv",
        "ipsas.inventory.nonexchange.lower-cost-current-replacement-cost"
    };

    private static readonly HashSet<string> RevenueTreatments = new(StringComparer.Ordinal)
    {
        "ifrs.revenue.ifrs15.performance-obligation",
        "ifrs-sme.revenue.section23.performance-obligation",
        "us-gaap.revenue.asc606.performance-obligation",
        "ipsas.revenue.ipsas47.exchange-performance-obligation"
    };

    private static readonly HashSet<string> LeaseTreatments = new(StringComparer.Ordinal)
    {
        "ifrs.leases.lessee.right-of-use",
        "ifrs-sme.leases.finance-lease",
        "us-gaap.leases.finance-lease",
        "ipsas.leases.lessee.right-of-use"
    };

    private static readonly HashSet<string> ImpairmentTreatments = new(StringComparer.Ordinal)
    {
        "ifrs.impairment.ias36.recoverable-amount",
        "ifrs-sme.impairment.section27.recoverable-amount",
        "us-gaap.impairment.asc360.held-and-used",
        "ipsas.impairment.ipsas21-26.recoverable-service-amount"
    };

    private static readonly HashSet<string> ProvisionTreatments = new(StringComparer.Ordinal)
    {
        "ifrs.provisions.best-estimate-present-value",
        "ifrs-sme.provisions.best-estimate-present-value",
        "us-gaap.provisions.probable-estimable-undiscounted",
        "ipsas.provisions.best-estimate-present-value"
    };

    private static readonly HashSet<string> EmployeeBenefitTreatments = new(StringComparer.Ordinal)
    {
        "ifrs.employee-benefits.ias19",
        "ifrs-sme.employee-benefits.section28",
        "us-gaap.employee-benefits.asc715",
        "ipsas.employee-benefits.ipsas39"
    };

    private static readonly HashSet<string> PpeTreatments = new(StringComparer.Ordinal)
    {
        "ifrs.ppe.cost-model.straight-line",
        "ifrs-sme.ppe.cost-model.straight-line",
        "us-gaap.ppe.cost-model.straight-line",
        "ipsas.ppe.cost-model.straight-line"
    };

    public static bool IsSupported(string framework, string topic, string treatmentCode) =>
        topic == "borrowing-costs" && BorrowingCostTreatments.Contains(treatmentCode) &&
            ((framework == "IFRS" && treatmentCode == "ifrs.borrowing-costs.ias23.qualifying-asset") ||
             (framework == "IFRS_FOR_SME" && treatmentCode == "ifrs-sme.borrowing-costs.section25.expense") ||
             (framework == "US_GAAP" && treatmentCode == "us-gaap.borrowing-costs.asc835-20.qualifying-asset") ||
             (framework == "IPSAS_ACCRUAL" && treatmentCode == "ipsas.borrowing-costs.ipsas5.qualifying-asset")) ||
        topic == "intangible-assets" && IntangibleTreatments.Contains(treatmentCode) &&
            ((framework == "IFRS" && treatmentCode == "ifrs.intangible.ias38.cost-model") ||
             (framework == "IFRS_FOR_SME" && treatmentCode == "ifrs-sme.intangible.section18.cost-model") ||
             (framework == "US_GAAP" && treatmentCode == "us-gaap.intangible.asc350.acquired-and-software") ||
             (framework == "IPSAS_ACCRUAL" && treatmentCode == "ipsas.intangible.ipsas31.cost-model")) ||
        topic == "investment-property" && InvestmentPropertyTreatments.Contains(treatmentCode) &&
            ((framework == "IFRS" && treatmentCode == "ifrs.investment-property.ias40.model") ||
             (framework == "IFRS_FOR_SME" && treatmentCode == "ifrs-sme.investment-property.section16.model") ||
             (framework == "US_GAAP" && treatmentCode == "us-gaap.investment-property.asc970.real-estate-entity") ||
             (framework == "IPSAS_ACCRUAL" && treatmentCode == "ipsas.investment-property.ipsas16.model")) ||
        topic == "inventory" && InventoryTreatments.Contains(treatmentCode) &&
            ((framework == "IFRS" && treatmentCode.StartsWith("ifrs.", StringComparison.Ordinal)) ||
             (framework == "IFRS_FOR_SME" && treatmentCode.StartsWith("ifrs-sme.", StringComparison.Ordinal)) ||
             (framework == "US_GAAP" && treatmentCode.StartsWith("us-gaap.", StringComparison.Ordinal)) ||
             (framework == "IPSAS_ACCRUAL" && treatmentCode.StartsWith("ipsas.inventory.", StringComparison.Ordinal))) ||
        topic == "revenue" && RevenueTreatments.Contains(treatmentCode) &&
            ((framework == "IFRS" && treatmentCode.StartsWith("ifrs.revenue.", StringComparison.Ordinal)) ||
             (framework == "IFRS_FOR_SME" && treatmentCode.StartsWith("ifrs-sme.revenue.", StringComparison.Ordinal)) ||
             (framework == "US_GAAP" && treatmentCode.StartsWith("us-gaap.revenue.", StringComparison.Ordinal)) ||
             (framework == "IPSAS_ACCRUAL" && treatmentCode.StartsWith("ipsas.revenue.", StringComparison.Ordinal))) ||
        topic == "leases" && LeaseTreatments.Contains(treatmentCode) &&
            ((framework == "IFRS" && treatmentCode == "ifrs.leases.lessee.right-of-use") ||
             (framework == "IFRS_FOR_SME" && treatmentCode == "ifrs-sme.leases.finance-lease") ||
             (framework == "US_GAAP" && treatmentCode == "us-gaap.leases.finance-lease") ||
             (framework == "IPSAS_ACCRUAL" && treatmentCode == "ipsas.leases.lessee.right-of-use")) ||
        topic == "impairment" && ImpairmentTreatments.Contains(treatmentCode) &&
            ((framework == "IFRS" && treatmentCode.StartsWith("ifrs.impairment.", StringComparison.Ordinal)) ||
             (framework == "IFRS_FOR_SME" && treatmentCode.StartsWith("ifrs-sme.impairment.", StringComparison.Ordinal)) ||
             (framework == "US_GAAP" && treatmentCode.StartsWith("us-gaap.impairment.", StringComparison.Ordinal)) ||
             (framework == "IPSAS_ACCRUAL" && treatmentCode.StartsWith("ipsas.impairment.", StringComparison.Ordinal))) ||
        topic == "provisions" && ProvisionTreatments.Contains(treatmentCode) &&
            ((framework == "IFRS" && treatmentCode.StartsWith("ifrs.", StringComparison.Ordinal)) ||
             (framework == "IFRS_FOR_SME" && treatmentCode.StartsWith("ifrs-sme.", StringComparison.Ordinal)) ||
             (framework == "US_GAAP" && treatmentCode.StartsWith("us-gaap.", StringComparison.Ordinal)) ||
             (framework == "IPSAS_ACCRUAL" && treatmentCode.StartsWith("ipsas.", StringComparison.Ordinal))) ||
        topic == "employee-benefits" && EmployeeBenefitTreatments.Contains(treatmentCode) &&
            ((framework == "IFRS" && treatmentCode == "ifrs.employee-benefits.ias19") ||
             (framework == "IFRS_FOR_SME" && treatmentCode == "ifrs-sme.employee-benefits.section28") ||
             (framework == "US_GAAP" && treatmentCode == "us-gaap.employee-benefits.asc715") ||
             (framework == "IPSAS_ACCRUAL" && treatmentCode == "ipsas.employee-benefits.ipsas39")) ||
        topic == "ppe" && PpeTreatments.Contains(treatmentCode) &&
            ((framework == "IFRS" && treatmentCode.StartsWith("ifrs.", StringComparison.Ordinal)) ||
             (framework == "IFRS_FOR_SME" && treatmentCode.StartsWith("ifrs-sme.", StringComparison.Ordinal)) ||
             (framework == "US_GAAP" && treatmentCode.StartsWith("us-gaap.", StringComparison.Ordinal)) ||
             (framework == "IPSAS_ACCRUAL" && treatmentCode.StartsWith("ipsas.", StringComparison.Ordinal)));

    public static FrameworkAccountingExecutionResult Execute(
        FrameworkAccountingPolicyRule rule, DateTime asOfDate, FrameworkAccountingEngineInput input)
    {
        if (string.IsNullOrWhiteSpace(rule.ExecutableTreatmentCode) ||
            !IsSupported(rule.FrameworkCode, rule.TopicCode, rule.ExecutableTreatmentCode))
            throw new InvalidOperationException("No executable treatment is registered for this framework/topic policy.");
        if (rule.Status != "Published" || rule.EffectiveFrom.Date > asOfDate.Date ||
            (rule.EffectiveTo.HasValue && rule.EffectiveTo.Value.Date < asOfDate.Date))
            throw new InvalidOperationException("The executable accounting policy is not published and effective on the requested date.");
        if (input.Cost < 0m || string.IsNullOrWhiteSpace(input.Currency) ||
            input.Currency.Trim().Length != 3 || input.Currency.Trim().Any(ch => ch < 'A' || ch > 'Z') ||
            input.AccumulatedDepreciation < 0m || input.ImpairmentLoss < 0m)
            throw new InvalidOperationException("Accounting source values require non-negative costs and a valid three-letter currency.");

        var scale = ReadRoundingScale(rule.TreatmentParametersJson);
        var recognised = false;
        var recognitionBasis = string.Empty;
        var depreciation = 0m;
        var impairment = 0m;
        var carryingAmount = 0m;
        var recognisedAmount = 0m;
        var grossCost = input.Cost;
        var contractAsset = 0m;
        var contractLiability = 0m;
        var rightOfUseAsset = 0m;
        var leaseLiability = 0m;
        var leaseInterestExpense = 0m;
        var otherComprehensiveIncome = 0m;
        var presentation = string.Empty;
        object disclosure;

        if (rule.TopicCode == "borrowing-costs")
        {
            if (input.BorrowingCostsTotalInterest < 0m ||
                input.BorrowingCostsSpecificBorrowingInterest < 0m ||
                input.BorrowingCostsTemporaryInvestmentIncome < 0m ||
                input.BorrowingCostsWeightedAverageAccumulatedExpenditures < 0m ||
                input.BorrowingCostsGeneralCapitalisationRate < 0m ||
                input.BorrowingCostsGeneralCapitalisationRate > 1m ||
                input.BorrowingCostsTemporaryInvestmentIncome > input.BorrowingCostsSpecificBorrowingInterest ||
                string.IsNullOrWhiteSpace(input.BorrowingCostsEvidenceReference))
                throw new InvalidOperationException("Borrowing-cost measurement requires non-negative evidenced interest, eligible expenditure, an effective capitalisation rate and valid investment-income offsets.");
            var qualifyingAsset = input.BorrowingCostsQualifyingAsset &&
                input.BorrowingCostsDirectlyAttributable && input.BorrowingCostsExpendituresIncurred &&
                input.BorrowingCostsConstructionActivitiesInProgress &&
                !input.BorrowingCostsSuspended && !input.BorrowingCostsSubstantiallyComplete;
            var capitalised = 0m;
            if (rule.FrameworkCode != "IFRS_FOR_SME" && qualifyingAsset)
            {
                var specificNet = Math.Max(0m,
                    input.BorrowingCostsSpecificBorrowingInterest - input.BorrowingCostsTemporaryInvestmentIncome);
                var general = input.BorrowingCostsWeightedAverageAccumulatedExpenditures *
                    input.BorrowingCostsGeneralCapitalisationRate;
                capitalised = Math.Round(Math.Min(input.BorrowingCostsTotalInterest,
                    specificNet + general), scale, MidpointRounding.AwayFromZero);
            }
            var expensed = Math.Round(input.BorrowingCostsTotalInterest - capitalised,
                scale, MidpointRounding.AwayFromZero);
            recognised = capitalised > 0m;
            recognisedAmount = capitalised;
            carryingAmount = capitalised;
            presentation = capitalised > 0m
                ? "Qualifying asset cost — capitalised borrowing costs"
                : "Finance costs — borrowing costs expensed";
            recognitionBasis = rule.FrameworkCode == "IFRS_FOR_SME"
                ? "IFRS for SMEs Section 25 expenses all borrowing costs as incurred; no borrowing cost is capitalised under this treatment."
                : "Capitalise only borrowing costs directly attributable to an evidenced qualifying asset while acquisition or construction activities are active; suspend capitalisation during extended interruption and cease when substantially all activities necessary to prepare the asset are complete.";
            disclosure = new
            {
                topic = "borrowing-costs",
                currency = input.Currency.Trim().ToUpperInvariant(),
                recognition = new { capitalised = capitalised > 0m, qualifyingAsset,
                    directlyAttributable = input.BorrowingCostsDirectlyAttributable,
                    expendituresIncurred = input.BorrowingCostsExpendituresIncurred,
                    constructionActivitiesInProgress = input.BorrowingCostsConstructionActivitiesInProgress,
                    suspended = input.BorrowingCostsSuspended,
                    substantiallyComplete = input.BorrowingCostsSubstantiallyComplete,
                    basis = recognitionBasis },
                measurement = new { totalInterestIncurred = input.BorrowingCostsTotalInterest,
                    specificBorrowingInterest = input.BorrowingCostsSpecificBorrowingInterest,
                    temporaryInvestmentIncome = input.BorrowingCostsTemporaryInvestmentIncome,
                    weightedAverageAccumulatedExpenditures = input.BorrowingCostsWeightedAverageAccumulatedExpenditures,
                    generalCapitalisationRate = input.BorrowingCostsGeneralCapitalisationRate,
                    capitalisedBorrowingCosts = capitalised, expensedBorrowingCosts = expensed },
                presentation,
                evidenceReference = input.BorrowingCostsEvidenceReference,
                policyReference = rule.StandardReference, policyEdition = rule.StandardEdition, policyVersion = rule.Version
            };
        }
        else if (rule.TopicCode == "intangible-assets")
        {
            var acquisitionType = input.IntangibleAcquisitionType?.Trim().ToLowerInvariant();
            var allowedTypes = new HashSet<string>(StringComparer.Ordinal)
            {
                "separately-acquired", "business-combination", "internally-generated-research",
                "internally-generated-development", "internal-use-software", "software-to-be-sold"
            };
            if (acquisitionType == null || !allowedTypes.Contains(acquisitionType) ||
                input.IntangibleUsefulLifeMonths < 0 || input.IntangibleElapsedMonths < 0 ||
                input.IntangibleAccumulatedAmortisation < 0m || input.IntangibleImpairmentLoss < 0m ||
                input.IntangibleResidualValue < 0m || input.IntangibleResidualValue > input.Cost ||
                input.IntangibleAccumulatedAmortisation + input.IntangibleImpairmentLoss > input.Cost ||
                string.IsNullOrWhiteSpace(input.IntangibleEvidenceReference))
                throw new InvalidOperationException("Intangible accounting requires an identified acquisition/development route, valid useful-life and carrying-value inputs, and source evidence.");
            if (input.IntangibleIndefiniteUsefulLife && input.IntangibleUsefulLifeMonths != 0 ||
                !input.IntangibleIndefiniteUsefulLife && input.IntangibleUsefulLifeMonths <= 0 ||
                input.IntangibleElapsedMonths > input.IntangibleUsefulLifeMonths && !input.IntangibleIndefiniteUsefulLife)
                throw new InvalidOperationException("A finite intangible useful life must be positive with elapsed months within that life; an indefinite life must not carry a finite amortisation term.");
            var isResearch = acquisitionType == "internally-generated-research";
            var isDevelopment = acquisitionType is "internally-generated-development" or "internal-use-software" or "software-to-be-sold";
            var isSoftware = acquisitionType is "internal-use-software" or "software-to-be-sold";
            var developmentEligible = false;
            if (rule.FrameworkCode == "IFRS" || rule.FrameworkCode == "IPSAS_ACCRUAL")
                developmentEligible = isDevelopment && input.IntangibleDevelopmentCriteriaMet &&
                    !string.IsNullOrWhiteSpace(input.IntangibleDevelopmentEvidenceReference);
            else if (rule.FrameworkCode == "US_GAAP")
                developmentEligible = acquisitionType == "internal-use-software"
                    ? input.IntangibleSoftwareApplicationDevelopmentStage
                    : acquisitionType == "software-to-be-sold" && input.IntangibleSoftwareTechnologicalFeasibilityReached;
            // IFRS for SMEs Section 18 expenses internally generated research and development.
            var acquired = acquisitionType is "separately-acquired" or "business-combination";
            recognised = input.IntangibleIdentifiable && input.IntangibleControl &&
                input.IntangibleFutureBenefitsOrServicePotentialProbable && input.IntangibleCostReliablyMeasurable &&
                (acquired || developmentEligible);
            if (isResearch || (isDevelopment && !developmentEligible))
                recognised = false;
            if (rule.FrameworkCode == "US_GAAP" && isSoftware &&
                string.IsNullOrWhiteSpace(input.IntangibleDevelopmentEvidenceReference))
                throw new InvalidOperationException("US GAAP software capitalization requires stage-specific technological-feasibility or application-development evidence.");
            if (input.IntangibleIndefiniteUsefulLife && (!input.IntangibleAnnualImpairmentAssessmentComplete ||
                string.IsNullOrWhiteSpace(input.IntangibleAnnualImpairmentEvidenceReference)))
                throw new InvalidOperationException("An indefinite-lived intangible requires a documented, evidenced annual impairment assessment before a complete carrying amount can be reported.");
            if (recognised && !input.IntangibleIndefiniteUsefulLife &&
                !string.Equals(input.IntangibleAmortisationMethod, "straight-line", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("This executable intangible treatment supports only an evidenced straight-line finite-life amortisation schedule; other methods require a separately validated treatment.");
            if (recognised && input.IntangibleResidualValue > 0m &&
                string.IsNullOrWhiteSpace(input.IntangibleResidualValueEvidenceReference))
                throw new InvalidOperationException("A non-zero intangible residual value requires specific evidence of the residual-value basis.");
            if (recognised)
            {
                var amortisation = input.IntangibleIndefiniteUsefulLife ? 0m :
                    Math.Round((input.Cost - input.IntangibleResidualValue) *
                        Math.Min(input.IntangibleElapsedMonths, input.IntangibleUsefulLifeMonths) /
                        input.IntangibleUsefulLifeMonths, scale, MidpointRounding.AwayFromZero);
                depreciation = amortisation;
                impairment = Math.Round(input.IntangibleImpairmentLoss, scale, MidpointRounding.AwayFromZero);
                carryingAmount = Math.Max(input.IntangibleResidualValue,
                    Math.Round(input.Cost - input.IntangibleAccumulatedAmortisation - amortisation - impairment,
                        scale, MidpointRounding.AwayFromZero));
                recognisedAmount = input.Cost;
            }
            presentation = "Non-current assets — identifiable intangible assets";
            recognitionBasis = rule.FrameworkCode == "IFRS_FOR_SME"
                ? "Separately acquired and business-combination intangible assets are recognised when identifiable, controlled, probable to generate benefits and reliably measurable; internally generated research and development expenditure is expensed under the selected Section 18 policy."
                : rule.FrameworkCode == "US_GAAP"
                    ? "Acquired identifiable intangibles are recognised at the applicable acquisition measurement; internal research and development is expensed except qualifying software costs after the evidenced technological-feasibility or application-development threshold."
                    : "An identifiable controlled intangible is recognised when future economic benefits or service potential are probable and cost is reliably measurable; internally generated research is expensed and development is capitalised only when all approved recognition criteria are evidenced.";
            disclosure = new
            {
                topic = "intangible-assets",
                currency = input.Currency.Trim().ToUpperInvariant(),
                acquisitionType,
                recognition = new { recognised, identifiable = input.IntangibleIdentifiable, control = input.IntangibleControl,
                    benefitsOrServicePotentialProbable = input.IntangibleFutureBenefitsOrServicePotentialProbable,
                    costReliablyMeasurable = input.IntangibleCostReliablyMeasurable,
                    developmentCriteriaMet = input.IntangibleDevelopmentCriteriaMet,
                    softwareTechnologicalFeasibilityReached = input.IntangibleSoftwareTechnologicalFeasibilityReached,
                    softwareApplicationDevelopmentStage = input.IntangibleSoftwareApplicationDevelopmentStage,
                    basis = recognitionBasis },
                measurement = new { model = "cost", grossCost = input.Cost, usefulLifeMonths = input.IntangibleUsefulLifeMonths,
                    indefiniteUsefulLife = input.IntangibleIndefiniteUsefulLife, amortisationMethod = input.IntangibleAmortisationMethod,
                    accumulatedAmortisation = input.IntangibleAccumulatedAmortisation, periodAmortisation = depreciation,
                    impairmentLoss = impairment, residualValue = input.IntangibleResidualValue, carryingAmount },
                presentation,
                evidenceReference = input.IntangibleEvidenceReference,
                developmentEvidenceReference = input.IntangibleDevelopmentEvidenceReference,
                residualValueEvidenceReference = input.IntangibleResidualValueEvidenceReference,
                annualImpairmentEvidenceReference = input.IntangibleAnnualImpairmentEvidenceReference,
                policyReference = rule.StandardReference, policyEdition = rule.StandardEdition, policyVersion = rule.Version
            };
        }
        else if (rule.TopicCode == "investment-property")
        {
            var model = input.InvestmentPropertyModel?.Trim().ToLowerInvariant();
            if (model is not ("fair-value" or "cost") ||
                input.InvestmentPropertyAccumulatedDepreciation < 0m || input.InvestmentPropertyImpairmentLoss < 0m ||
                input.InvestmentPropertyResidualValue < 0m || input.InvestmentPropertyResidualValue > input.Cost ||
                string.IsNullOrWhiteSpace(input.InvestmentPropertyValuationEvidenceReference))
                throw new InvalidOperationException("Investment property requires an approved cost or fair-value model, valid accumulated depreciation/impairment inputs and valuation evidence.");
            if (rule.FrameworkCode == "US_GAAP" && !input.InvestmentPropertyUsGaapRealEstateEntityEligible)
                throw new InvalidOperationException("The ASC 970 investment-property treatment is limited to qualifying real-estate entities; do not apply an IFRS-style investment-property category to general US GAAP entities.");
            if (rule.FrameworkCode == "US_GAAP" && model == "fair-value")
                throw new InvalidOperationException("This ASC 970 treatment uses the applicable cost/depreciation model; fair-value investment-property accounting is not assumed under US GAAP.");
            if (model == "fair-value" &&
                (!input.InvestmentPropertyFairValue.HasValue || input.InvestmentPropertyFairValue.Value < 0m ||
                 !input.InvestmentPropertyValuationIndependentlyReviewed))
                throw new InvalidOperationException("Fair-value investment property requires a non-negative independently reviewed reporting-date valuation.");
            if (model == "cost" && (input.InvestmentPropertyUsefulLifeMonths <= 0 ||
                input.InvestmentPropertyElapsedMonths < 0 ||
                input.InvestmentPropertyElapsedMonths > input.InvestmentPropertyUsefulLifeMonths))
                throw new InvalidOperationException("Cost-model investment property requires a positive useful life and elapsed months within that life.");
            recognised = input.InvestmentPropertyControlObtained &&
                input.InvestmentPropertyHeldForRentalOrCapitalAppreciation &&
                input.InvestmentPropertyCostReliablyMeasurable;
            if (recognised)
            {
                if (model == "fair-value")
                {
                    carryingAmount = Math.Round(input.InvestmentPropertyFairValue!.Value, scale, MidpointRounding.AwayFromZero);
                    recognisedAmount = carryingAmount - input.Cost;
                }
                else
                {
                    depreciation = Math.Round((input.Cost - input.InvestmentPropertyResidualValue) *
                        input.InvestmentPropertyElapsedMonths / input.InvestmentPropertyUsefulLifeMonths,
                        scale, MidpointRounding.AwayFromZero);
                    impairment = Math.Round(input.InvestmentPropertyImpairmentLoss, scale, MidpointRounding.AwayFromZero);
                    carryingAmount = Math.Max(input.InvestmentPropertyResidualValue,
                        Math.Round(input.Cost - input.InvestmentPropertyAccumulatedDepreciation - depreciation - impairment,
                            scale, MidpointRounding.AwayFromZero));
                    recognisedAmount = input.Cost;
                }
            }
            presentation = "Non-current assets — investment property";
            recognitionBasis = "Recognise property held to earn rentals or for capital appreciation when the entity controls the property and cost is reliably measurable; owner-occupied property and inventory held for sale are outside this treatment.";
            disclosure = new
            {
                topic = "investment-property", currency = input.Currency.Trim().ToUpperInvariant(),
                recognition = new { recognised, control = input.InvestmentPropertyControlObtained,
                    heldForRentalOrCapitalAppreciation = input.InvestmentPropertyHeldForRentalOrCapitalAppreciation,
                    costReliablyMeasurable = input.InvestmentPropertyCostReliablyMeasurable, basis = recognitionBasis },
                measurement = new { model, initialCost = input.Cost, fairValue = input.InvestmentPropertyFairValue,
                    accumulatedDepreciation = input.InvestmentPropertyAccumulatedDepreciation,
                    periodDepreciation = depreciation, impairmentLoss = impairment,
                    residualValue = input.InvestmentPropertyResidualValue, carryingAmount },
                valuationIndependentlyReviewed = input.InvestmentPropertyValuationIndependentlyReviewed,
                valuationEvidenceReference = input.InvestmentPropertyValuationEvidenceReference,
                presentation,
                policyReference = rule.StandardReference, policyEdition = rule.StandardEdition, policyVersion = rule.Version
            };
        }
        else if (rule.TopicCode == "inventory")
        {
            recognised = input.ControlObtained && input.CostReliablyMeasurable;
            recognitionBasis = "Recognise inventory when control has been obtained and cost can be measured reliably; the entity must evidence the applicable framework-specific control and cost conclusions.";
            presentation = "Current assets — inventories";
            if (recognised)
            {
                if (string.IsNullOrWhiteSpace(input.InventoryValuationEvidenceReference))
                    throw new InvalidOperationException("Inventory measurement requires dated source evidence for the reporting-date NRV or current replacement cost.");
                decimal comparisonCeiling;
                if (rule.ExecutableTreatmentCode == "ipsas.inventory.nonexchange.lower-cost-current-replacement-cost")
                {
                    comparisonCeiling = input.CurrentReplacementCost
                        ?? throw new InvalidOperationException("IPSAS non-exchange inventory requires a documented current replacement cost.");
                    if (comparisonCeiling < 0m)
                        throw new InvalidOperationException("Current replacement cost cannot be negative.");
                }
                else
                {
                    comparisonCeiling = input.NetRealisableValue
                        ?? throw new InvalidOperationException("Inventory measurement requires a documented net realisable value.");
                    if (comparisonCeiling < 0m)
                        throw new InvalidOperationException("Net realisable value cannot be negative.");
                    var costingMethod = input.InventoryCostingMethod?.Trim();
                    if (rule.FrameworkCode != "US_GAAP" &&
                        string.Equals(costingMethod, "LIFO", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("LIFO is not supported by the selected framework's inventory costing treatment.");
                    if (rule.FrameworkCode == "US_GAAP" &&
                        (string.Equals(costingMethod, "LIFO", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(costingMethod, "Retail", StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidOperationException("US GAAP LIFO and retail-method inventory are outside this non-LIFO lower-of-cost-and-NRV treatment; use a separately validated lower-of-cost-or-market treatment.");
                    if (string.IsNullOrWhiteSpace(costingMethod) ||
                        !(string.Equals(costingMethod, "FIFO", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(costingMethod, "Weighted Average", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(costingMethod, "Weighted-Average", StringComparison.OrdinalIgnoreCase) ||
                          string.Equals(costingMethod, "Specific Identification", StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidOperationException("This inventory treatment requires an explicitly supported FIFO, weighted-average or specific-identification cost formula; other cost formulas require a separately validated treatment.");
                    if (string.Equals(costingMethod, "Specific Identification", StringComparison.OrdinalIgnoreCase) &&
                        (!input.InventorySpecificIdentificationJustified ||
                         string.IsNullOrWhiteSpace(input.InventorySpecificIdentificationEvidenceReference)))
                        throw new InvalidOperationException("Specific identification requires evidence that inventory items are not ordinarily interchangeable or are segregated for specific projects.");
                }

                carryingAmount = Math.Round(Math.Min(input.Cost, comparisonCeiling), scale, MidpointRounding.AwayFromZero);
                impairment = Math.Round(Math.Max(0m, input.Cost - carryingAmount), scale, MidpointRounding.AwayFromZero);
            }
            disclosure = new
            {
                topic = "inventories",
                currency = input.Currency.Trim().ToUpperInvariant(),
                recognition = new { recognised, basis = recognitionBasis },
                measurement = new
                {
                    cost = input.Cost,
                    comparisonBasis = rule.ExecutableTreatmentCode.Contains("nonexchange", StringComparison.Ordinal)
                        ? "current-replacement-cost" : "net-realisable-value",
                    netRealisableValue = input.NetRealisableValue,
                    currentReplacementCost = input.CurrentReplacementCost,
                    valuationEvidenceReference = input.InventoryValuationEvidenceReference,
                    costingMethod = input.InventoryCostingMethod,
                    specificIdentificationJustified = input.InventorySpecificIdentificationJustified,
                    specificIdentificationEvidenceReference = input.InventorySpecificIdentificationEvidenceReference,
                    carryingAmount,
                    writeDown = impairment
                },
                presentation,
                policyReference = rule.StandardReference,
                policyEdition = rule.StandardEdition,
                policyVersion = rule.Version
            };
        }
        else if (rule.TopicCode == "ppe")
        {
            recognised = input.ProbableFutureBenefitsOrServicePotential && input.CostReliablyMeasurable;
            recognitionBasis = "Recognise property, plant and equipment when future economic benefits or service potential are probable and cost can be measured reliably.";
            presentation = "Non-current assets — property, plant and equipment";
            if (recognised)
            {
                if (input.ResidualValue < 0m || input.ResidualValue > input.Cost ||
                    input.UsefulLifeMonths <= 0 || input.ElapsedMonths < 0)
                    throw new InvalidOperationException("PPE cost-model measurement requires residual value within cost and a positive useful life with non-negative elapsed months.");
                var depreciableAmount = input.Cost - input.ResidualValue;
                var months = Math.Min(input.ElapsedMonths, input.UsefulLifeMonths);
                depreciation = Math.Round(depreciableAmount * months / input.UsefulLifeMonths, scale, MidpointRounding.AwayFromZero);
                impairment = Math.Round(input.ImpairmentLoss, scale, MidpointRounding.AwayFromZero);
                carryingAmount = Math.Max(input.ResidualValue,
                    Math.Round(input.Cost - input.AccumulatedDepreciation - depreciation - impairment, scale, MidpointRounding.AwayFromZero));
            }
            disclosure = new
            {
                topic = "property-plant-and-equipment",
                currency = input.Currency.Trim().ToUpperInvariant(),
                recognition = new { recognised, basis = recognitionBasis },
                measurement = new
                {
                    model = "cost",
                    depreciationMethod = "straight-line",
                    grossCost = input.Cost,
                    residualValue = input.ResidualValue,
                    usefulLifeMonths = input.UsefulLifeMonths,
                    elapsedMonths = input.ElapsedMonths,
                    openingAccumulatedDepreciation = input.AccumulatedDepreciation,
                    periodDepreciation = depreciation,
                    impairmentLoss = impairment,
                    closingCarryingAmount = carryingAmount
                },
                presentation,
                policyReference = rule.StandardReference,
                policyEdition = rule.StandardEdition,
                policyVersion = rule.Version
            };
        }
        else if (rule.TopicCode == "revenue")
        {
            if (input.TransactionPrice <= 0m || input.BillingToDate < 0m ||
                input.ProgressPercentage < 0m || input.ProgressPercentage > 100m)
                throw new InvalidOperationException("Revenue measurement requires a positive transaction price, non-negative billings and progress from 0 to 100 percent.");
            if (input.VariableConsiderationPresent && !input.VariableConsiderationConstrained)
                throw new InvalidOperationException("Variable consideration must be constrained by approved evidence before it is included in the executable transaction price.");
            var transferCriteriaMet = input.PerformanceObligationSatisfied &&
                (input.OverTimeRecognition ? input.ProgressPercentage > 0m : input.ControlTransferred);
            recognised = input.ContractExists && input.CollectabilityProbable && transferCriteriaMet;
            recognitionBasis = rule.FrameworkCode == "IPSAS_ACCRUAL"
                ? "IPSAS 47 exchange-revenue recognition requires an enforceable arrangement, probable inflow and satisfaction of the applicable performance obligation; the approved policy determines the applicable transfer-of-control or over-time assessment."
                : "Revenue is recognised only for an evidenced customer contract when collectability is probable and the performance obligation is satisfied by transfer of control, either over time using the approved progress measure or at a point in time.";
            presentation = "Revenue from contracts with customers";
            if (recognised)
            {
                recognisedAmount = Math.Round(input.TransactionPrice *
                    (input.OverTimeRecognition ? input.ProgressPercentage / 100m : 1m),
                    scale, MidpointRounding.AwayFromZero);
                contractAsset = Math.Max(0m, Math.Round(recognisedAmount - input.BillingToDate,
                    scale, MidpointRounding.AwayFromZero));
                contractLiability = Math.Max(0m, Math.Round(input.BillingToDate - recognisedAmount,
                    scale, MidpointRounding.AwayFromZero));
                carryingAmount = contractAsset;
            }
            else
            {
                recognisedAmount = 0m;
                contractAsset = 0m;
                contractLiability = input.BillingToDate;
                carryingAmount = 0m;
            }
            disclosure = new
            {
                topic = "revenue-from-contracts-with-customers",
                currency = input.Currency.Trim().ToUpperInvariant(),
                contract = new { exists = input.ContractExists, collectabilityProbable = input.CollectabilityProbable },
                performanceObligation = new
                {
                    satisfied = input.PerformanceObligationSatisfied,
                    recognisedOverTime = input.OverTimeRecognition,
                    controlTransferred = input.ControlTransferred,
                    progressPercentage = input.ProgressPercentage
                },
                transactionPrice = input.TransactionPrice,
                variableConsiderationPresent = input.VariableConsiderationPresent,
                variableConsiderationConstrained = input.VariableConsiderationConstrained,
                recognition = new { recognised, basis = recognitionBasis },
                recognisedRevenue = recognisedAmount,
                billingsToDate = input.BillingToDate,
                contractAsset,
                contractLiability,
                presentation,
                policyReference = rule.StandardReference,
                policyEdition = rule.StandardEdition,
                policyVersion = rule.Version
            };
        }
        else if (rule.TopicCode == "leases")
        {
            if (input.LeaseExemptionApplied || input.LeasePurchaseOptionExerciseProbable || input.LeaseVariablePayments)
                throw new InvalidOperationException("This fixed-payment lessee treatment excludes short-term/low-value exemptions, probable purchase-option exercise, and variable/index-linked payments; use a separately validated treatment.");
            if ((rule.FrameworkCode is "IFRS_FOR_SME" or "US_GAAP") && !input.LeaseFinanceClassification)
                throw new InvalidOperationException("The selected framework treatment is limited to finance leases; operating-lease classification requires a separately validated treatment.");
            if (input.LeaseMonthlyPayment <= 0m || input.LeaseTermMonths is < 1 or > 1200 ||
                input.LeaseElapsedMonths < 0 || input.LeaseElapsedMonths > input.LeaseTermMonths ||
                input.LeaseAnnualDiscountRate < 0m || input.LeaseAnnualDiscountRate >= 1m ||
                input.LeaseInitialDirectCosts < 0m || input.LeaseIncentives < 0m ||
                input.LeaseRestorationObligation < 0m)
                throw new InvalidOperationException("Lease measurement requires positive fixed monthly payments, a term of 1–1,200 months, valid elapsed months, a discount rate below 100%, and non-negative direct costs, incentives and restoration obligations.");

            var monthlyRate = input.LeaseAnnualDiscountRate / 12m;
            var growth = (decimal)Math.Pow((double)(1m + monthlyRate), input.LeaseTermMonths);
            var initialLiability = monthlyRate == 0m
                ? input.LeaseMonthlyPayment * input.LeaseTermMonths
                : input.LeaseMonthlyPayment * (1m - 1m / growth) / monthlyRate;
            initialLiability = Math.Round(initialLiability, scale, MidpointRounding.AwayFromZero);
            var initialRouAsset = Math.Round(initialLiability + input.LeaseInitialDirectCosts +
                input.LeaseRestorationObligation - input.LeaseIncentives, scale, MidpointRounding.AwayFromZero);
            if (initialRouAsset <= 0m)
                throw new InvalidOperationException("The initial right-of-use asset must be positive after direct costs, restoration obligations and lease incentives.");

            leaseLiability = LeaseLiabilityAfterMonths(initialLiability, input.LeaseMonthlyPayment,
                monthlyRate, input.LeaseElapsedMonths, scale);
            var accumulatedRouDepreciation = Math.Round(initialRouAsset *
                input.LeaseElapsedMonths / input.LeaseTermMonths, scale, MidpointRounding.AwayFromZero);
            rightOfUseAsset = Math.Max(0m, initialRouAsset - accumulatedRouDepreciation);
            depreciation = input.LeaseElapsedMonths == 0 ? 0m :
                Math.Round(initialRouAsset / input.LeaseTermMonths, scale, MidpointRounding.AwayFromZero);
            var openingLiabilityForPeriod = LeaseLiabilityAfterMonths(initialLiability,
                input.LeaseMonthlyPayment, monthlyRate, Math.Max(0, input.LeaseElapsedMonths - 1), scale);
            leaseInterestExpense = input.LeaseElapsedMonths == 0 ? 0m :
                Math.Round(openingLiabilityForPeriod * monthlyRate, scale, MidpointRounding.AwayFromZero);

            var remainingMonths = input.LeaseTermMonths - input.LeaseElapsedMonths;
            var nextTwelveMonths = Math.Min(12, remainingMonths);
            var liabilityAfterNextTwelve = LeaseLiabilityAfterMonths(leaseLiability,
                input.LeaseMonthlyPayment, monthlyRate, nextTwelveMonths, scale);
            var currentLiability = Math.Max(0m, Math.Round(leaseLiability -
                liabilityAfterNextTwelve, scale, MidpointRounding.AwayFromZero));
            var nonCurrentLiability = Math.Max(0m, Math.Round(leaseLiability -
                currentLiability, scale, MidpointRounding.AwayFromZero));
            recognised = true;
            recognitionBasis = rule.FrameworkCode == "IFRS_FOR_SME" || rule.FrameworkCode == "US_GAAP"
                ? "Recognise a lessee finance lease at commencement using the present value of fixed lease payments; this executable slice does not cover operating leases."
                : "Recognise a lessee right-of-use asset and lease liability at commencement using the present value of fixed lease payments; this executable slice excludes recognition exemptions and variable payments.";
            presentation = "Non-current assets — right-of-use assets; current and non-current lease liabilities";
            carryingAmount = rightOfUseAsset;
            disclosure = new
            {
                topic = "leases",
                currency = input.Currency.Trim().ToUpperInvariant(),
                recognition = new { recognised, basis = recognitionBasis, commencementRecognition = true },
                measurement = new
                {
                    model = "fixed-payment-lessee-right-of-use",
                    paymentTiming = "month-end-in-arrears",
                    monthlyPayment = input.LeaseMonthlyPayment,
                    leaseTermMonths = input.LeaseTermMonths,
                    elapsedMonths = input.LeaseElapsedMonths,
                    annualDiscountRateNominal = input.LeaseAnnualDiscountRate,
                    monthlyDiscountRate = monthlyRate,
                    initialLeaseLiability = initialLiability,
                    initialRightOfUseAsset = initialRouAsset,
                    initialDirectCosts = input.LeaseInitialDirectCosts,
                    leaseIncentives = input.LeaseIncentives,
                    restorationObligationAtCommencement = input.LeaseRestorationObligation,
                    accumulatedDepreciation = accumulatedRouDepreciation,
                    periodDepreciation = depreciation,
                    closingRightOfUseAsset = rightOfUseAsset,
                    cumulativeInterestExpense = leaseInterestExpense,
                    closingLeaseLiability = leaseLiability,
                    currentLeaseLiability = currentLiability,
                    nonCurrentLeaseLiability = nonCurrentLiability
                },
                presentation,
                policyReference = rule.StandardReference,
                policyEdition = rule.StandardEdition,
                policyVersion = rule.Version
            };
        }
        else if (rule.TopicCode == "impairment")
        {
            var carryingBeforeTest = input.ImpairmentCarryingAmount;
            if (carryingBeforeTest <= 0m)
                throw new InvalidOperationException("Impairment testing requires a positive pre-test carrying amount.");
            if (input.ImpairmentFairValueLessCostsOfDisposal < 0m ||
                input.ImpairmentValueInUse < 0m ||
                input.ImpairmentUndiscountedCashFlows < 0m ||
                input.ImpairmentFairValue < 0m)
                throw new InvalidOperationException("Impairment valuation inputs cannot be negative.");

            decimal recoverableAmount;
            if (rule.FrameworkCode == "US_GAAP")
            {
                if (!input.ImpairmentUndiscountedCashFlows.HasValue ||
                    !input.ImpairmentFairValue.HasValue)
                    throw new InvalidOperationException("US GAAP ASC 360 held-and-used impairment requires documented undiscounted cash flows and fair value.");
                var passesRecoverability = input.ImpairmentUndiscountedCashFlows.Value >= carryingBeforeTest;
                recoverableAmount = passesRecoverability
                    ? carryingBeforeTest : input.ImpairmentFairValue.Value;
                impairment = passesRecoverability ? 0m :
                    Math.Round(Math.Max(0m, carryingBeforeTest - recoverableAmount), scale, MidpointRounding.AwayFromZero);
                recognitionBasis = "US GAAP ASC 360 applies the undiscounted-cash-flow recoverability screen to held-and-used long-lived assets; only when the screen fails is the impairment measured as carrying amount less fair value.";
            }
            else
            {
                if (!input.ImpairmentFairValueLessCostsOfDisposal.HasValue &&
                    !input.ImpairmentValueInUse.HasValue)
                    throw new InvalidOperationException("The selected framework impairment test requires documented fair value less costs of disposal and/or value in use/service potential.");
                recoverableAmount = Math.Max(input.ImpairmentFairValueLessCostsOfDisposal ?? 0m,
                    input.ImpairmentValueInUse ?? 0m);
                impairment = Math.Round(Math.Max(0m, carryingBeforeTest - recoverableAmount),
                    scale, MidpointRounding.AwayFromZero);
                recognitionBasis = rule.FrameworkCode == "IPSAS_ACCRUAL"
                    ? input.ImpairmentAssetIsCashGenerating
                        ? "IPSAS 26 cash-generating asset impairment compares carrying amount with recoverable amount, the higher of fair value less costs of disposal and value in use."
                        : "IPSAS 21 non-cash-generating asset impairment compares carrying amount with recoverable service amount, using fair value less costs of disposal and value in use/service potential."
                    : "The impairment loss is the excess of the asset's carrying amount over recoverable amount, the higher of fair value less costs of disposal and value in use.";
            }

            recognised = true;
            grossCost = carryingBeforeTest;
            carryingAmount = Math.Max(0m, Math.Round(carryingBeforeTest - impairment,
                scale, MidpointRounding.AwayFromZero));
            presentation = "Impairment loss — statement of financial performance, subject to asset-specific revaluation presentation requirements";
            disclosure = new
            {
                topic = "asset-impairment",
                currency = input.Currency.Trim().ToUpperInvariant(),
                framework = rule.FrameworkCode,
                assetIsCashGenerating = input.ImpairmentAssetIsCashGenerating,
                measurementModel = rule.FrameworkCode == "US_GAAP"
                    ? "asc360-undiscounted-cash-flow-recoverability-then-fair-value"
                    : rule.FrameworkCode == "IPSAS_ACCRUAL" && !input.ImpairmentAssetIsCashGenerating
                        ? "ipsas21-recoverable-service-amount"
                        : "recoverable-amount-higher-of-fvlcd-and-value-in-use",
                carryingAmountBeforeTest = carryingBeforeTest,
                fairValueLessCostsOfDisposal = input.ImpairmentFairValueLessCostsOfDisposal,
                valueInUseOrServicePotential = input.ImpairmentValueInUse,
                undiscountedCashFlows = input.ImpairmentUndiscountedCashFlows,
                fairValue = input.ImpairmentFairValue,
                recoverableAmount,
                impairmentLoss = impairment,
                closingCarryingAmount = carryingAmount,
                recognition = new { recognised, basis = recognitionBasis },
                presentation,
                policyReference = rule.StandardReference,
                policyEdition = rule.StandardEdition,
                policyVersion = rule.Version
            };
        }
        else if (rule.TopicCode == "employee-benefits")
        {
            var category = input.EmployeeBenefitCategory.Trim().ToLowerInvariant();
            var allowedCapitalisationTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                { "inventory", "ppe", "intangible", "project-wip", "qualifying-asset" };
            if (input.EmployeeBenefitCapitalisedAmount > 0m &&
                (!allowedCapitalisationTargets.Contains(input.EmployeeBenefitCapitalisationTarget ?? string.Empty) ||
                 string.IsNullOrWhiteSpace(input.EmployeeBenefitCapitalisationEvidenceReference)))
                throw new InvalidOperationException("Employee-benefit capitalisation requires an eligible asset target and source-backed allocation evidence.");
            if (input.EmployeeBenefitContribution < 0m || input.EmployeeBenefitDiscountRate <= -1m)
                throw new InvalidOperationException("Employee-benefit contributions must be non-negative and discount rates must be greater than -100% so the discount factor remains positive.");
            if (category != "termination" && (!input.EmployeeBenefitServiceRendered ||
                string.IsNullOrWhiteSpace(input.EmployeeBenefitServiceEvidenceReference)))
                throw new InvalidOperationException("Employee-benefit accrual requires employee-service evidence and confirmation that the related service was rendered.");

            if (input.EmployeeBenefitMultiEmployerPlan &&
                (input.EmployeeBenefitMultiEmployerClassification is not ("defined-contribution" or "defined-benefit") ||
                 string.IsNullOrWhiteSpace(input.EmployeeBenefitMultiEmployerEvidenceReference)))
                throw new InvalidOperationException("Multi-employer plan classification and plan evidence are required.");
            if (input.EmployeeBenefitMultiEmployerPlan &&
                ((input.EmployeeBenefitMultiEmployerClassification == "defined-benefit" && category != "defined-benefit") ||
                 (input.EmployeeBenefitMultiEmployerClassification == "defined-contribution" && category != "defined-contribution")))
                throw new InvalidOperationException("The employee-benefit category must agree with the multi-employer plan's documented defined-benefit or defined-contribution classification.");
            if (input.EmployeeBenefitMultiEmployerPlan &&
                input.EmployeeBenefitMultiEmployerClassification == "defined-benefit" &&
                !input.EmployeeBenefitMultiEmployerReliableAllocationAvailable)
            {
                if (!input.EmployeeBenefitMultiEmployerContributionPayable.HasValue ||
                    input.EmployeeBenefitMultiEmployerContributionPayable.Value < 0m ||
                    !input.EmployeeBenefitMultiEmployerDeficitFundingObligation.HasValue ||
                    input.EmployeeBenefitMultiEmployerDeficitFundingObligation.Value < 0m ||
                    string.IsNullOrWhiteSpace(input.EmployeeBenefitMultiEmployerInsufficientInformationReason) ||
                    string.IsNullOrWhiteSpace(input.EmployeeBenefitMultiEmployerFundingArrangement) ||
                    string.IsNullOrWhiteSpace(input.EmployeeBenefitMultiEmployerContributionRateMethod) ||
                    !input.EmployeeBenefitMultiEmployerMinimumFundingRequirement.HasValue ||
                    input.EmployeeBenefitMultiEmployerMinimumFundingRequirement.Value < 0m ||
                    string.IsNullOrWhiteSpace(input.EmployeeBenefitMultiEmployerOtherEntityLiabilityDescription) ||
                    string.IsNullOrWhiteSpace(input.EmployeeBenefitMultiEmployerDeficitAllocationTerms) ||
                    string.IsNullOrWhiteSpace(input.EmployeeBenefitMultiEmployerWindUpWithdrawalTerms))
                    throw new InvalidOperationException("A multi-employer defined-benefit plan accounted for as defined contribution requires the entity's contribution payable and any contractual deficit-funding obligation.");
                recognised = true;
                recognisedAmount = Math.Round(input.EmployeeBenefitMultiEmployerContributionPayable.Value +
                    input.EmployeeBenefitMultiEmployerDeficitFundingObligation.Value, scale, MidpointRounding.AwayFromZero);
                carryingAmount = recognisedAmount;
                if (input.EmployeeBenefitCapitalisedAmount > input.EmployeeBenefitMultiEmployerContributionPayable.Value)
                    throw new InvalidOperationException("Capitalised multi-employer contribution cost cannot exceed the contribution payable; deficit-funding obligations are expensed.");
                recognisedAmount = Math.Round(recognisedAmount - input.EmployeeBenefitCapitalisedAmount,
                    scale, MidpointRounding.AwayFromZero);
                presentation = "Multi-employer plan contribution payable, capitalised eligible service cost and separately recognised contractual deficit-funding obligation";
                recognitionBasis = "The multi-employer defined-benefit plan is accounted for as a defined-contribution plan because sufficient information is not available to allocate the defined-benefit obligation and plan assets reliably. Disclose the plan's defined-benefit nature and available deficit/surplus information.";
                disclosure = new
                {
                    topic = "employee-benefits", category, multiEmployerPlan = true,
                    planClassification = input.EmployeeBenefitMultiEmployerClassification,
                    reliableAllocationAvailable = false,
                    contributionPayable = input.EmployeeBenefitMultiEmployerContributionPayable,
                    deficitFundingObligation = input.EmployeeBenefitMultiEmployerDeficitFundingObligation,
                    totalRecognisedExpense = recognisedAmount,
                    totalLiability = carryingAmount,
                    capitalisedAmount = input.EmployeeBenefitCapitalisedAmount,
                    capitalisationTarget = input.EmployeeBenefitCapitalisationTarget,
                    capitalisationEvidenceReference = input.EmployeeBenefitCapitalisationEvidenceReference,
                    insufficientInformationReason = input.EmployeeBenefitMultiEmployerInsufficientInformationReason,
                    fundingArrangement = input.EmployeeBenefitMultiEmployerFundingArrangement,
                    contributionRateMethod = input.EmployeeBenefitMultiEmployerContributionRateMethod,
                    minimumFundingRequirement = input.EmployeeBenefitMultiEmployerMinimumFundingRequirement,
                    liabilityForOtherParticipatingEntities = input.EmployeeBenefitMultiEmployerOtherEntityLiabilityDescription,
                    deficitAllocationTerms = input.EmployeeBenefitMultiEmployerDeficitAllocationTerms,
                    windUpAndWithdrawalTerms = input.EmployeeBenefitMultiEmployerWindUpWithdrawalTerms,
                    planEvidenceReference = input.EmployeeBenefitMultiEmployerEvidenceReference,
                    policyReference = rule.StandardReference, policyEdition = rule.StandardEdition,
                    policyVersion = rule.Version, recognitionBasis, presentation
                };
            }
            else if (category == "defined-contribution")
            {
                if (input.EmployeeBenefitCapitalisedAmount > input.EmployeeBenefitContribution ||
                    input.EmployeeBenefitCapitalisedAmount > 0m &&
                    (string.IsNullOrWhiteSpace(input.EmployeeBenefitCapitalisationTarget) ||
                     string.IsNullOrWhiteSpace(input.EmployeeBenefitCapitalisationEvidenceReference)))
                    throw new InvalidOperationException("Capitalised employee contributions cannot exceed the service cost and require an evidenced inventory, PPE, project-WIP or other eligible asset allocation.");
                recognised = true;
                carryingAmount = Math.Round(input.EmployeeBenefitContribution, scale, MidpointRounding.AwayFromZero);
                recognisedAmount = Math.Round(input.EmployeeBenefitContribution - input.EmployeeBenefitCapitalisedAmount,
                    scale, MidpointRounding.AwayFromZero);
                recognitionBasis = "Recognise the contribution payable as an expense and liability as employees render service, unless another applicable standard requires or permits capitalisation.";
                presentation = "Employee-benefit expense and current employee-benefit payable";
                disclosure = new
                {
                    topic = "employee-benefits", category,
                    currency = input.Currency.Trim().ToUpperInvariant(),
                    serviceRendered = true, serviceEvidenceReference = input.EmployeeBenefitServiceEvidenceReference,
                    contributionPayable = carryingAmount,
                    capitalisedAmount = input.EmployeeBenefitCapitalisedAmount,
                    capitalisationTarget = input.EmployeeBenefitCapitalisationTarget,
                    capitalisationEvidenceReference = input.EmployeeBenefitCapitalisationEvidenceReference,
                    expenseRecognised = recognisedAmount, recognitionBasis,
                    policyReference = rule.StandardReference, policyEdition = rule.StandardEdition,
                    policyVersion = rule.Version
                };
            }
            else if (category == "short-term")
            {
                if (!input.EmployeeBenefitShortTermAmount.HasValue || input.EmployeeBenefitShortTermAmount.Value < 0m ||
                    string.IsNullOrWhiteSpace(input.EmployeeBenefitEstimateEvidenceReference) ||
                    !input.EmployeeBenefitShortTermSettlementMonths.HasValue ||
                    input.EmployeeBenefitShortTermSettlementMonths.Value < 0 ||
                    input.EmployeeBenefitShortTermSettlementMonths.Value > 12)
                    throw new InvalidOperationException("Short-term benefits require an evidenced undiscounted estimate expected to be settled within 12 months after the reporting period.");
                if (input.EmployeeBenefitCapitalisedAmount > input.EmployeeBenefitShortTermAmount.Value ||
                    input.EmployeeBenefitCapitalisedAmount > 0m &&
                    (string.IsNullOrWhiteSpace(input.EmployeeBenefitCapitalisationTarget) ||
                     string.IsNullOrWhiteSpace(input.EmployeeBenefitCapitalisationEvidenceReference)))
                    throw new InvalidOperationException("Capitalised short-term benefits cannot exceed the service amount and require an evidenced eligible asset allocation.");
                recognised = true;
                carryingAmount = Math.Round(input.EmployeeBenefitShortTermAmount.Value, scale, MidpointRounding.AwayFromZero);
                recognisedAmount = Math.Round(input.EmployeeBenefitShortTermAmount.Value - input.EmployeeBenefitCapitalisedAmount,
                    scale, MidpointRounding.AwayFromZero);
                recognitionBasis = "Recognise short-term employee benefits when service is rendered and measure the expected settlement amount without discounting.";
                presentation = "Current employee-benefit expense and payable";
                disclosure = new
                {
                    topic = "employee-benefits", category,
                    currency = input.Currency.Trim().ToUpperInvariant(),
                    serviceRendered = true, serviceEvidenceReference = input.EmployeeBenefitServiceEvidenceReference,
                    estimateEvidenceReference = input.EmployeeBenefitEstimateEvidenceReference,
                    undiscountedSettlementAmount = carryingAmount,
                    capitalisedAmount = input.EmployeeBenefitCapitalisedAmount,
                    capitalisationTarget = input.EmployeeBenefitCapitalisationTarget,
                    capitalisationEvidenceReference = input.EmployeeBenefitCapitalisationEvidenceReference,
                    settlementMonths = input.EmployeeBenefitShortTermSettlementMonths,
                    expenseRecognised = recognisedAmount, recognitionBasis,
                    policyReference = rule.StandardReference, policyEdition = rule.StandardEdition,
                    policyVersion = rule.Version
                };
            }
            else if (category == "termination")
            {
                if (input.EmployeeBenefitCapitalisedAmount > 0m ||
                    (!input.EmployeeBenefitTerminationOfferIrrevocable && !input.EmployeeBenefitTerminationRestructuringRecognised) ||
                    !input.EmployeeBenefitTerminationAmount.HasValue || input.EmployeeBenefitTerminationAmount.Value < 0m ||
                    !input.EmployeeBenefitTerminationSettlementMonths.HasValue || input.EmployeeBenefitTerminationSettlementMonths.Value < 0 ||
                    string.IsNullOrWhiteSpace(input.EmployeeBenefitTerminationEvidenceReference) ||
                    input.EmployeeBenefitTerminationSettlementMonths.Value > 12 &&
                    (input.EmployeeBenefitDiscountRate <= 0m ||
                     string.IsNullOrWhiteSpace(input.EmployeeBenefitTerminationDiscountRateEvidenceReference)))
                    throw new InvalidOperationException("Termination benefits require an irrevocable offer or recognised restructuring, a supported settlement estimate and timing; benefits settled beyond 12 months require a positive, evidenced discount rate.");
                recognised = true;
                var terminationMonths = input.EmployeeBenefitTerminationSettlementMonths.Value;
                var terminationDiscountFactor = terminationMonths > 12 && input.EmployeeBenefitDiscountRate > 0m
                    ? (decimal)Math.Pow((double)(1m + input.EmployeeBenefitDiscountRate), (double)terminationMonths / 12d)
                    : 1m;
                recognisedAmount = Math.Round(input.EmployeeBenefitTerminationAmount.Value / terminationDiscountFactor,
                    scale, MidpointRounding.AwayFromZero);
                carryingAmount = recognisedAmount;
                presentation = terminationMonths <= 12
                    ? "Current termination-benefit expense and payable" : "Non-current termination-benefit expense and payable";
                recognitionBasis = "Recognise termination benefits at the earlier of the date the entity can no longer withdraw the offer and the date it recognises a related restructuring cost."; 
                disclosure = new { topic = "employee-benefits", category,
                    terminationEvidenceReference = input.EmployeeBenefitTerminationEvidenceReference,
                    terminationOfferIrrevocable = input.EmployeeBenefitTerminationOfferIrrevocable,
                    restructuringRecognised = input.EmployeeBenefitTerminationRestructuringRecognised,
                    undiscountedTerminationBenefitAmount = input.EmployeeBenefitTerminationAmount,
                    discountRate = input.EmployeeBenefitDiscountRate,
                    discountRateEvidenceReference = input.EmployeeBenefitTerminationDiscountRateEvidenceReference,
                    recognisedTerminationBenefitAmount = recognisedAmount,
                    settlementMonths = input.EmployeeBenefitTerminationSettlementMonths,
                    recognitionBasis, presentation, policyReference = rule.StandardReference,
                    policyEdition = rule.StandardEdition, policyVersion = rule.Version };
            }
            else if (category is "defined-benefit" or "other-long-term")
            {
                if (string.IsNullOrWhiteSpace(input.EmployeeBenefitActuarialValuationReference) ||
                    !input.EmployeeBenefitActuarialValuationDate.HasValue ||
                    input.EmployeeBenefitActuarialValuationDate.Value.Date > asOfDate.Date ||
                    input.EmployeeBenefitActuarialValuationDate.Value.Date < asOfDate.Date &&
                    string.IsNullOrWhiteSpace(input.EmployeeBenefitActuarialRollForwardEvidenceReference) ||
                    !input.EmployeeBenefitDefinedBenefitObligation.HasValue ||
                    !input.EmployeeBenefitPlanAssets.HasValue ||
                    input.EmployeeBenefitDefinedBenefitObligation.Value < 0m ||
                    input.EmployeeBenefitPlanAssets.Value < 0m ||
                    !input.EmployeeBenefitCurrentServiceCost.HasValue ||
                    input.EmployeeBenefitCurrentServiceCost.Value < 0m ||
                    string.IsNullOrWhiteSpace(input.EmployeeBenefitActuarialValuationMethod) ||
                    string.IsNullOrWhiteSpace(input.EmployeeBenefitActuaryName) ||
                    string.IsNullOrWhiteSpace(input.EmployeeBenefitActuaryCredential) ||
                    string.IsNullOrWhiteSpace(input.EmployeeBenefitMortalityAssumptionReference) ||
                    string.IsNullOrWhiteSpace(input.EmployeeBenefitDiscountRateEvidenceReference) ||
                    !input.EmployeeBenefitSalaryGrowthRate.HasValue || string.IsNullOrWhiteSpace(input.EmployeeBenefitSalaryGrowthEvidenceReference) ||
                    !input.EmployeeBenefitInflationRate.HasValue || string.IsNullOrWhiteSpace(input.EmployeeBenefitInflationEvidenceReference) ||
                    !input.EmployeeBenefitCurrentPortion.HasValue || !input.EmployeeBenefitNonCurrentPortion.HasValue ||
                    ((rule.FrameworkCode is "IFRS" or "IPSAS_ACCRUAL") &&
                     (!input.EmployeeBenefitSensitivityObligationIncrease1Pct.HasValue ||
                      !input.EmployeeBenefitSensitivityObligationDecrease1Pct.HasValue ||
                      string.IsNullOrWhiteSpace(input.EmployeeBenefitSensitivityEvidenceReference))) ||
                    (rule.FrameworkCode == "US_GAAP" &&
                     (!input.EmployeeBenefitExpectedReturnRate.HasValue ||
                      input.EmployeeBenefitExpectedReturnRate.Value < 0m ||
                      string.IsNullOrWhiteSpace(input.EmployeeBenefitExpectedReturnRateEvidenceReference))))
                    throw new InvalidOperationException("Defined-benefit accounting requires a dated actuarial valuation, named and credentialled actuary, method, mortality assumptions, obligation and plan assets, current/non-current settlement split, sensitivity analysis and current service cost.");
                if (input.EmployeeBenefitDiscountRate <= -1m ||
                    (input.EmployeeBenefitAssetCeiling.HasValue && input.EmployeeBenefitAssetCeiling.Value < 0m) ||
                    (input.EmployeeBenefitSalaryGrowthRate.HasValue && input.EmployeeBenefitSalaryGrowthRate.Value <= -1m) ||
                    (input.EmployeeBenefitInflationRate.HasValue && input.EmployeeBenefitInflationRate.Value <= -1m) ||
                    (input.EmployeeBenefitMultiEmployerPlan && input.EmployeeBenefitMultiEmployerClassification != "defined-benefit") ||
                    (input.EmployeeBenefitMultiEmployerPlan && !input.EmployeeBenefitMultiEmployerReliableAllocationAvailable && category == "defined-benefit"))
                    throw new InvalidOperationException("Defined-benefit discount, salary-growth and inflation assumptions must preserve positive discount/index factors; any asset-ceiling amount must be non-negative.");
                var expectedMethod = rule.FrameworkCode == "US_GAAP" ? "projected-benefit-obligation" : "projected-unit-credit";
                if (!string.Equals(input.EmployeeBenefitActuarialValuationMethod, expectedMethod, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"The selected framework requires the approved actuarial method {expectedMethod}.");
                var projectedBenefitCashFlows = input.EmployeeBenefitProjectedBenefitCashFlows ??
                    Array.Empty<EmployeeBenefitProjectedBenefitCashFlow>();
                if (projectedBenefitCashFlows.Count < 2 ||
                    projectedBenefitCashFlows.Any(flow => flow.PaymentDate.Date <= input.EmployeeBenefitActuarialValuationDate.Value.Date ||
                        flow.ExpectedBenefitPayment <= 0m || flow.DiscountRate <= -1m ||
                        string.IsNullOrWhiteSpace(flow.EvidenceReference)) ||
                    projectedBenefitCashFlows.GroupBy(flow => flow.PaymentDate.Date).Any(group => group.Count() > 1))
                    throw new InvalidOperationException("Defined-benefit measurement requires a complete, dated projected-benefit cash-flow schedule with positive payments, evidenced discount rates and unique payment dates.");
                var projectedBenefitPresentValue = projectedBenefitCashFlows.Sum(flow =>
                {
                    var years = (flow.PaymentDate.Date - input.EmployeeBenefitActuarialValuationDate.Value.Date).TotalDays / 365d;
                    return (decimal)((double)flow.ExpectedBenefitPayment /
                        Math.Pow(1d + (double)flow.DiscountRate, years));
                });
                if (Math.Round(projectedBenefitPresentValue, scale, MidpointRounding.AwayFromZero) !=
                    Math.Round(input.EmployeeBenefitDefinedBenefitObligation.Value, scale, MidpointRounding.AwayFromZero))
                    throw new InvalidOperationException("The independently evidenced projected-benefit cash-flow present value does not reconcile to the actuarially reported defined-benefit obligation.");
                var requiredRollforwardValues = new[]
                {
                    input.EmployeeBenefitOpeningObligation, input.EmployeeBenefitOpeningPlanAssets,
                    input.EmployeeBenefitObligationBenefitsPaid, input.EmployeeBenefitPlanAssetBenefitsPaid,
                    input.EmployeeBenefitEmployerContributions, input.EmployeeBenefitActualReturnOnPlanAssets,
                    input.EmployeeBenefitObligationRemeasurement, input.EmployeeBenefitPlanAssetRemeasurement,
                    input.EmployeeBenefitObligationFxMovement, input.EmployeeBenefitPlanAssetFxMovement,
                    input.EmployeeBenefitObligationSettlementMovement, input.EmployeeBenefitPlanAssetSettlementMovement,
                    input.EmployeeBenefitInterestCost
                };
                if (requiredRollforwardValues.Any(value => !value.HasValue) ||
                    new[] { input.EmployeeBenefitOpeningObligation!.Value, input.EmployeeBenefitOpeningPlanAssets!.Value,
                        input.EmployeeBenefitObligationBenefitsPaid!.Value, input.EmployeeBenefitPlanAssetBenefitsPaid!.Value,
                        input.EmployeeBenefitEmployerContributions!.Value, input.EmployeeBenefitInterestCost!.Value }
                        .Any(value => value < 0m) ||
                    string.IsNullOrWhiteSpace(input.EmployeeBenefitObligationRollforwardEvidenceReference) ||
                    string.IsNullOrWhiteSpace(input.EmployeeBenefitPlanAssetsRollforwardEvidenceReference))
                    throw new InvalidOperationException("Defined-benefit accounting requires opening and closing obligation/plan-asset values, service/interest costs, contributions, benefits paid, actual asset returns, remeasurement, FX and settlement movements, plus separate roll-forward evidence.");
                var hasObligationSettlementMovement = input.EmployeeBenefitObligationSettlementMovement.GetValueOrDefault() != 0m;
                var hasPlanAssetSettlementMovement = input.EmployeeBenefitPlanAssetSettlementMovement.GetValueOrDefault() != 0m;
                if ((input.EmployeeBenefitPastServiceCost.GetValueOrDefault() != 0m ||
                     input.EmployeeBenefitPlanAmendmentOccurred) &&
                    (!input.EmployeeBenefitPastServiceCost.HasValue ||
                     string.IsNullOrWhiteSpace(input.EmployeeBenefitPastServiceCostEvidenceReference) ||
                     !input.EmployeeBenefitPlanAmendmentOccurred ||
                     string.IsNullOrWhiteSpace(input.EmployeeBenefitPlanAmendmentEvidenceReference)))
                    throw new InvalidOperationException("A defined-benefit plan amendment and past-service cost require separately evidenced approval and measurement.");
                if ((input.EmployeeBenefitSettlementOccurred ||
                     input.EmployeeBenefitSettlementGainLoss.GetValueOrDefault() != 0m ||
                     hasObligationSettlementMovement || hasPlanAssetSettlementMovement) &&
                    (!input.EmployeeBenefitSettlementOccurred ||
                     !input.EmployeeBenefitSettlementGainLoss.HasValue ||
                     string.IsNullOrWhiteSpace(input.EmployeeBenefitSettlementEvidenceReference) ||
                     hasObligationSettlementMovement && string.IsNullOrWhiteSpace(input.EmployeeBenefitObligationSettlementEvidenceReference) ||
                     hasPlanAssetSettlementMovement && string.IsNullOrWhiteSpace(input.EmployeeBenefitPlanAssetSettlementEvidenceReference)))
                    throw new InvalidOperationException("Benefit settlements require an evidenced settlement gain/loss and separate obligation/plan-asset settlement movement evidence.");
                if ((input.EmployeeBenefitCurtailmentOccurred ||
                     input.EmployeeBenefitCurtailmentGainLoss.GetValueOrDefault() != 0m) &&
                    (!input.EmployeeBenefitCurtailmentOccurred ||
                     !input.EmployeeBenefitCurtailmentGainLoss.HasValue ||
                     string.IsNullOrWhiteSpace(input.EmployeeBenefitCurtailmentEvidenceReference)))
                    throw new InvalidOperationException("Benefit curtailments require an evidenced curtailment gain or loss.");
                var obligationRollforward = input.EmployeeBenefitOpeningObligation.Value +
                    input.EmployeeBenefitCurrentServiceCost.Value + input.EmployeeBenefitInterestCost.Value +
                    (input.EmployeeBenefitPastServiceCost ?? 0m) + input.EmployeeBenefitObligationRemeasurement.GetValueOrDefault() +
                    input.EmployeeBenefitObligationFxMovement.GetValueOrDefault() + input.EmployeeBenefitObligationSettlementMovement.GetValueOrDefault() -
                    input.EmployeeBenefitObligationBenefitsPaid.GetValueOrDefault();
                var planAssetRollforward = input.EmployeeBenefitOpeningPlanAssets.Value +
                    input.EmployeeBenefitEmployerContributions.GetValueOrDefault() + input.EmployeeBenefitActualReturnOnPlanAssets.GetValueOrDefault() +
                    input.EmployeeBenefitPlanAssetFxMovement.GetValueOrDefault() + input.EmployeeBenefitPlanAssetSettlementMovement.GetValueOrDefault() -
                    input.EmployeeBenefitPlanAssetBenefitsPaid.GetValueOrDefault();
                if (Math.Round(obligationRollforward, scale, MidpointRounding.AwayFromZero) !=
                    Math.Round(input.EmployeeBenefitDefinedBenefitObligation.Value, scale, MidpointRounding.AwayFromZero) ||
                    Math.Round(planAssetRollforward, scale, MidpointRounding.AwayFromZero) !=
                    Math.Round(input.EmployeeBenefitPlanAssets.Value, scale, MidpointRounding.AwayFromZero))
                    throw new InvalidOperationException("The actuarial defined-benefit obligation and plan-asset roll-forwards do not reconcile to their independently valued closing balances.");
                if (input.EmployeeBenefitReportingPeriodStart == default ||
                    input.EmployeeBenefitReportingPeriodStart.Date >= asOfDate.Date)
                    throw new InvalidOperationException("Defined-benefit interest calculations require an explicit reporting-period start date before the reporting date.");
                var reportingPeriodDays = (decimal)(asOfDate.Date - input.EmployeeBenefitReportingPeriodStart.Date).TotalDays;
                var netPositionMovements = input.EmployeeBenefitNetPositionMovements ??
                    Array.Empty<EmployeeBenefitNetPositionMovement>();
                if (netPositionMovements.Any(movement => movement.MovementDate.Date < input.EmployeeBenefitReportingPeriodStart.Date ||
                    movement.MovementDate.Date > asOfDate.Date || movement.EmployerContribution < 0m ||
                    movement.ObligationBenefitsPaid < 0m || movement.PlanAssetBenefitsPaid < 0m ||
                    string.IsNullOrWhiteSpace(movement.EvidenceReference)) ||
                    netPositionMovements.GroupBy(movement => movement.EvidenceReference, StringComparer.Ordinal)
                        .Any(group => group.Count() > 1) ||
                    Math.Round(netPositionMovements.Sum(movement => movement.EmployerContribution), scale,
                        MidpointRounding.AwayFromZero) != Math.Round(input.EmployeeBenefitEmployerContributions.GetValueOrDefault(), scale,
                        MidpointRounding.AwayFromZero) ||
                    Math.Round(netPositionMovements.Sum(movement => movement.ObligationBenefitsPaid), scale,
                        MidpointRounding.AwayFromZero) != Math.Round(input.EmployeeBenefitObligationBenefitsPaid.GetValueOrDefault(), scale,
                        MidpointRounding.AwayFromZero) ||
                    Math.Round(netPositionMovements.Sum(movement => movement.PlanAssetBenefitsPaid), scale,
                        MidpointRounding.AwayFromZero) != Math.Round(input.EmployeeBenefitPlanAssetBenefitsPaid.GetValueOrDefault(), scale,
                        MidpointRounding.AwayFromZero) ||
                    Math.Round(netPositionMovements.Sum(movement => movement.ObligationSettlementMovement), scale,
                        MidpointRounding.AwayFromZero) != Math.Round(input.EmployeeBenefitObligationSettlementMovement.GetValueOrDefault(), scale,
                        MidpointRounding.AwayFromZero) ||
                    Math.Round(netPositionMovements.Sum(movement => movement.PlanAssetSettlementMovement), scale,
                        MidpointRounding.AwayFromZero) != Math.Round(input.EmployeeBenefitPlanAssetSettlementMovement.GetValueOrDefault(), scale,
                        MidpointRounding.AwayFromZero))
                    throw new InvalidOperationException("Dated employee-benefit contributions and benefit payments must reconcile exactly to the obligation and plan-asset roll-forward totals.");
                decimal RemainingPeriodFraction(DateTime movementDate) =>
                    (decimal)(asOfDate.Date - movementDate.Date).TotalDays / reportingPeriodDays;
                var weightedObligationBenefitsPaid = netPositionMovements.Sum(movement =>
                    movement.ObligationBenefitsPaid * RemainingPeriodFraction(movement.MovementDate));
                var weightedObligationSettlementMovements = netPositionMovements.Sum(movement =>
                    movement.ObligationSettlementMovement * RemainingPeriodFraction(movement.MovementDate));
                var weightedPlanAssetMovements = netPositionMovements.Sum(movement =>
                    (movement.EmployerContribution - movement.PlanAssetBenefitsPaid +
                     movement.PlanAssetSettlementMovement) * RemainingPeriodFraction(movement.MovementDate));
                var expectedInterestCost = Math.Round((input.EmployeeBenefitOpeningObligation.Value -
                    weightedObligationBenefitsPaid + weightedObligationSettlementMovements) * input.EmployeeBenefitDiscountRate,
                    scale, MidpointRounding.AwayFromZero);
                if (Math.Round(input.EmployeeBenefitInterestCost.Value, scale, MidpointRounding.AwayFromZero) != expectedInterestCost)
                    throw new InvalidOperationException("Defined-benefit interest cost must reconcile to the opening obligation and the approved discount rate for the reporting period.");
                decimal? expectedPlanAssetInterest;
                if (rule.FrameworkCode == "US_GAAP")
                {
                    if (!input.EmployeeBenefitExpectedReturnRate.HasValue ||
                        input.EmployeeBenefitExpectedReturnRate.Value < 0m ||
                        string.IsNullOrWhiteSpace(input.EmployeeBenefitExpectedReturnRateEvidenceReference))
                        throw new InvalidOperationException("US GAAP expected return on plan assets requires a supported, evidenced expected-return assumption.");
                    expectedPlanAssetInterest = Math.Round((input.EmployeeBenefitOpeningPlanAssets.Value +
                        weightedPlanAssetMovements) * input.EmployeeBenefitExpectedReturnRate.Value,
                        scale, MidpointRounding.AwayFromZero);
                }
                else
                {
                    expectedPlanAssetInterest = Math.Round((input.EmployeeBenefitOpeningPlanAssets.Value +
                        weightedPlanAssetMovements) * input.EmployeeBenefitDiscountRate,
                        scale, MidpointRounding.AwayFromZero);
                }
                var expectedPlanAssetInterestAmount = rule.FrameworkCode == "US_GAAP"
                    ? input.EmployeeBenefitExpectedReturnOnPlanAssets
                    : input.EmployeeBenefitPlanAssetInterestIncome;
                if (!expectedPlanAssetInterestAmount.HasValue ||
                    Math.Round(expectedPlanAssetInterestAmount.Value, scale, MidpointRounding.AwayFromZero) !=
                    Math.Round(expectedPlanAssetInterest.Value, scale, MidpointRounding.AwayFromZero))
                    throw new InvalidOperationException("Plan-asset interest income or expected return must reconcile to opening plan assets and the framework-specific rate assumption.");
                var expectedPlanAssetInterestForActualReturn = expectedPlanAssetInterestAmount;
                if (!expectedPlanAssetInterestForActualReturn.HasValue ||
                    Math.Round(input.EmployeeBenefitActualReturnOnPlanAssets.GetValueOrDefault() -
                        expectedPlanAssetInterestForActualReturn.Value - input.EmployeeBenefitPlanAssetRemeasurement.GetValueOrDefault(), scale,
                        MidpointRounding.AwayFromZero) != 0m)
                    throw new InvalidOperationException("Actual plan-asset return must reconcile to the framework-specific interest/expected-return component and the separately identified remeasurement.");
                decimal assetCeilingInterest = 0m;
                if (rule.FrameworkCode != "US_GAAP")
                {
                    if (!input.EmployeeBenefitPlanAssetInterestIncome.HasValue ||
                        !input.EmployeeBenefitNetInterest.HasValue ||
                        string.IsNullOrWhiteSpace(input.EmployeeBenefitNetInterestEvidenceReference))
                        throw new InvalidOperationException("IFRS/SME/IPSAS net interest requires separately evidenced opening obligation, plan-asset and asset-ceiling interest components.");
                    var openingNetPosition = input.EmployeeBenefitOpeningObligation.Value -
                        input.EmployeeBenefitOpeningPlanAssets.Value;
                    decimal ApplyOpeningAssetCeiling(decimal netPosition)
                    {
                        if (netPosition >= 0m) return netPosition;
                        if (!input.EmployeeBenefitOpeningAssetCeiling.HasValue ||
                            input.EmployeeBenefitOpeningAssetCeiling.Value < 0m ||
                            string.IsNullOrWhiteSpace(input.EmployeeBenefitAssetCeilingEvidenceReference))
                            throw new InvalidOperationException("An opening or movement-created defined-benefit surplus requires an evidenced opening asset ceiling to calculate net interest.");
                        return -Math.Min(-netPosition, input.EmployeeBenefitOpeningAssetCeiling.Value);
                    }
                    var expectedNetInterest = ApplyOpeningAssetCeiling(openingNetPosition) *
                        input.EmployeeBenefitDiscountRate;
                    var runningNetPosition = openingNetPosition;
                    foreach (var movement in netPositionMovements.OrderBy(movement => movement.MovementDate))
                    {
                        var beforeMovement = ApplyOpeningAssetCeiling(runningNetPosition);
                        runningNetPosition += -movement.EmployerContribution -
                            movement.ObligationBenefitsPaid + movement.PlanAssetBenefitsPaid +
                            movement.ObligationSettlementMovement - movement.PlanAssetSettlementMovement;
                        var afterMovement = ApplyOpeningAssetCeiling(runningNetPosition);
                        expectedNetInterest += (afterMovement - beforeMovement) *
                            input.EmployeeBenefitDiscountRate * (decimal)RemainingPeriodFraction(movement.MovementDate);
                    }
                    expectedNetInterest = Math.Round(expectedNetInterest, scale, MidpointRounding.AwayFromZero);
                    if (input.EmployeeBenefitAssetCeiling.HasValue &&
                        (!input.EmployeeBenefitAssetCeilingRemeasurement.HasValue ||
                         string.IsNullOrWhiteSpace(input.EmployeeBenefitAssetCeilingEvidenceReference)))
                        throw new InvalidOperationException("A closing asset-ceiling restriction requires a separately evidenced asset-ceiling remeasurement.");
                    assetCeilingInterest = Math.Round(expectedNetInterest -
                        (input.EmployeeBenefitInterestCost.Value - input.EmployeeBenefitPlanAssetInterestIncome!.Value),
                        scale, MidpointRounding.AwayFromZero);
                    if (Math.Round(input.EmployeeBenefitInterestCost.Value -
                        input.EmployeeBenefitPlanAssetInterestIncome.Value + assetCeilingInterest,
                        scale, MidpointRounding.AwayFromZero) != expectedNetInterest ||
                        Math.Round(input.EmployeeBenefitNetInterest.Value, scale, MidpointRounding.AwayFromZero) !=
                        expectedNetInterest)
                        throw new InvalidOperationException("Net interest must reconcile to the opening recognised net defined-benefit liability/asset, including the opening asset-ceiling effect.");
                }
                var netRemeasurement = input.EmployeeBenefitObligationRemeasurement.GetValueOrDefault() -
                    input.EmployeeBenefitPlanAssetRemeasurement.GetValueOrDefault() +
                    input.EmployeeBenefitAssetCeilingRemeasurement.GetValueOrDefault();
                if (!input.EmployeeBenefitRemeasurement.HasValue ||
                    Math.Round(netRemeasurement, scale, MidpointRounding.AwayFromZero) !=
                    Math.Round(input.EmployeeBenefitRemeasurement.Value, scale, MidpointRounding.AwayFromZero))
                    throw new InvalidOperationException("The net actuarial remeasurement must reconcile to the obligation remeasurement less the plan-asset remeasurement.");

                var netPosition = input.EmployeeBenefitDefinedBenefitObligation.Value - input.EmployeeBenefitPlanAssets.Value;
                if ((input.EmployeeBenefitSensitivityObligationIncrease1Pct.HasValue &&
                     input.EmployeeBenefitSensitivityObligationIncrease1Pct.Value < 0m) ||
                    (input.EmployeeBenefitSensitivityObligationDecrease1Pct.HasValue &&
                     input.EmployeeBenefitSensitivityObligationDecrease1Pct.Value < 0m))
                    throw new InvalidOperationException("Actuarial sensitivity amounts cannot be negative.");
                var sensitivityScenarios = input.EmployeeBenefitSensitivityScenarios ?? Array.Empty<EmployeeBenefitActuarialSensitivity>();
                var sensitivityRequired = rule.FrameworkCode is "IFRS" or "IPSAS_ACCRUAL";
                var requiredSensitivityAssumptions = sensitivityRequired
                    ? new[] { "discount-rate", "salary-growth", "inflation", "mortality-longevity" }
                    : Array.Empty<string>();
                if (sensitivityScenarios.Select(scenario => scenario.AssumptionCode).Distinct(StringComparer.Ordinal).Count() != sensitivityScenarios.Count ||
                    requiredSensitivityAssumptions.Any(required => !sensitivityScenarios.Any(scenario => scenario.AssumptionCode == required)) ||
                    sensitivityScenarios.Any(scenario => string.IsNullOrWhiteSpace(scenario.IncreaseScenario) ||
                        string.IsNullOrWhiteSpace(scenario.DecreaseScenario) || scenario.IncreaseScenarioObligation < 0m ||
                        scenario.DecreaseScenarioObligation < 0m || string.IsNullOrWhiteSpace(scenario.Methodology) ||
                        string.IsNullOrWhiteSpace(scenario.Limitations) || string.IsNullOrWhiteSpace(scenario.EvidenceReference) ||
                        string.IsNullOrWhiteSpace(scenario.PriorPeriodChangeExplanation)))
                    throw new InvalidOperationException("Actuarial sensitivity schedules contain duplicate, incomplete or unsupported assumption scenarios.");
                if (sensitivityRequired && string.IsNullOrWhiteSpace(input.EmployeeBenefitSensitivityEvidenceReference))
                    throw new InvalidOperationException("IAS 19/IPSAS 39 require evidenced sensitivity analyses for significant actuarial assumptions.");
                var discountSensitivity = sensitivityScenarios.SingleOrDefault(scenario => scenario.AssumptionCode == "discount-rate");
                if (discountSensitivity != null &&
                    (!input.EmployeeBenefitSensitivityObligationIncrease1Pct.HasValue ||
                     !input.EmployeeBenefitSensitivityObligationDecrease1Pct.HasValue ||
                     discountSensitivity.IncreaseScenarioObligation != input.EmployeeBenefitSensitivityObligationIncrease1Pct.Value ||
                     discountSensitivity.DecreaseScenarioObligation != input.EmployeeBenefitSensitivityObligationDecrease1Pct.Value))
                    throw new InvalidOperationException("The discount-rate sensitivity note must reconcile to the actuarial report's approved one-percentage-point sensitivity amounts.");
                var maturityBands = input.EmployeeBenefitMaturityAnalysis ?? Array.Empty<EmployeeBenefitMaturityBand>();
                var requiredMaturityBands = new[] { "less-than-one-year", "one-to-five-years", "over-five-years" };
                if (requiredMaturityBands.Any(required => !maturityBands.Any(band => band.TimeBand == required)) ||
                    maturityBands.Select(band => band.TimeBand).Distinct(StringComparer.Ordinal).Count() != maturityBands.Count ||
                    maturityBands.Any(band => band.DiscountedObligation < 0m || band.UndiscountedExpectedPayments < 0m ||
                        string.IsNullOrWhiteSpace(band.EvidenceReference)) ||
                    Math.Round(maturityBands.Sum(band => band.DiscountedObligation), scale, MidpointRounding.AwayFromZero) !=
                        Math.Round(input.EmployeeBenefitDefinedBenefitObligation.Value, scale, MidpointRounding.AwayFromZero) ||
                    !input.EmployeeBenefitWeightedAverageDurationYears.HasValue || input.EmployeeBenefitWeightedAverageDurationYears.Value <= 0m ||
                    !input.EmployeeBenefitExpectedEmployerContributionsNextYear.HasValue ||
                    input.EmployeeBenefitExpectedEmployerContributionsNextYear.Value < 0m ||
                    string.IsNullOrWhiteSpace(input.EmployeeBenefitRiskNarrative) ||
                    string.IsNullOrWhiteSpace(input.EmployeeBenefitAssetLiabilityMatchingStrategy) ||
                    string.IsNullOrWhiteSpace(input.EmployeeBenefitFutureCashFlowEvidenceReference))
                    throw new InvalidOperationException("Defined-benefit disclosure requires a complete, evidenced maturity analysis, weighted-average duration, next-year contribution estimate, plan-risk narrative and asset-liability matching strategy.");
                var planAssetClasses = input.EmployeeBenefitPlanAssetComposition ?? Array.Empty<EmployeeBenefitPlanAssetClass>();
                if (input.EmployeeBenefitPlanAssets.Value > 0m &&
                    (planAssetClasses.Count == 0 ||
                     planAssetClasses.Any(asset => asset.FairValue < 0m || string.IsNullOrWhiteSpace(asset.AssetClass) ||
                         string.IsNullOrWhiteSpace(asset.ValuationBasis) || string.IsNullOrWhiteSpace(asset.EvidenceReference)) ||
                     planAssetClasses.GroupBy(asset => asset.AssetClass, StringComparer.Ordinal).Any(group => group.Count() > 1) ||
                     Math.Round(planAssetClasses.Sum(asset => asset.FairValue), scale, MidpointRounding.AwayFromZero) !=
                         Math.Round(input.EmployeeBenefitPlanAssets.Value, scale, MidpointRounding.AwayFromZero)))
                    throw new InvalidOperationException("Plan-asset classes must be disaggregated, evidenced and reconcile exactly to the fair value of plan assets.");
                if (input.EmployeeBenefitPlanAssets.Value == 0m && planAssetClasses.Count > 0)
                    throw new InvalidOperationException("An unfunded plan cannot report plan-asset classes.");
                decimal periodExpense;
                decimal remeasurement;
                if (rule.FrameworkCode == "US_GAAP")
                {
                    if (!input.EmployeeBenefitInterestCost.HasValue ||
                        !input.EmployeeBenefitExpectedReturnOnPlanAssets.HasValue ||
                        !input.EmployeeBenefitPriorServiceCostAmortisation.HasValue ||
                        !input.EmployeeBenefitActuarialGainLossAmortisation.HasValue ||
                        new[] { input.EmployeeBenefitInterestCost.Value, input.EmployeeBenefitExpectedReturnOnPlanAssets.Value }.Any(x => x < 0m))
                        throw new InvalidOperationException("US GAAP ASC 715 pension-cost calculation requires separately evidenced interest cost, expected return on plan assets, prior-service-cost amortisation and actuarial gain/loss amortisation.");
                    periodExpense = input.EmployeeBenefitCurrentServiceCost.Value +
                        input.EmployeeBenefitInterestCost.Value -
                        input.EmployeeBenefitExpectedReturnOnPlanAssets.Value +
                        input.EmployeeBenefitPriorServiceCostAmortisation.Value +
                        input.EmployeeBenefitActuarialGainLossAmortisation.Value +
                        input.EmployeeBenefitSettlementGainLoss.GetValueOrDefault() +
                        input.EmployeeBenefitCurtailmentGainLoss.GetValueOrDefault();
                    remeasurement = input.EmployeeBenefitRemeasurement ?? 0m;
                    recognitionBasis = "US GAAP ASC 715 defined-benefit pension cost is calculated from service cost, interest cost, expected return on plan assets and applicable amortisation components; funded-status recognition requires the applicable ASC 715 policy and valuation evidence.";
                }
                else
                {
                    if (!input.EmployeeBenefitNetInterest.HasValue ||
                        !input.EmployeeBenefitRemeasurement.HasValue)
                        throw new InvalidOperationException("The selected defined-benefit treatment requires separately evidenced net interest (which may be income on a net asset) and actuarial remeasurement from the valuation report.");
                    periodExpense = input.EmployeeBenefitCurrentServiceCost.Value +
                        (input.EmployeeBenefitPastServiceCost ?? 0m) + input.EmployeeBenefitNetInterest.Value +
                        input.EmployeeBenefitSettlementGainLoss.GetValueOrDefault() +
                        input.EmployeeBenefitCurtailmentGainLoss.GetValueOrDefault();
                    remeasurement = input.EmployeeBenefitRemeasurement.Value;
                    recognitionBasis = "Defined-benefit measurement uses the actuarially determined present value of the obligation less fair value of plan assets; service cost, net interest and remeasurement are separately identified under the selected framework policy.";
                }
                var assetCeiling = input.EmployeeBenefitAssetCeiling;
                if (netPosition < 0m && (!assetCeiling.HasValue || assetCeiling.Value < 0m ||
                    string.IsNullOrWhiteSpace(input.EmployeeBenefitAssetCeilingEvidenceReference)))
                    throw new InvalidOperationException("A defined-benefit surplus requires an evidenced asset-ceiling assessment; an unbounded net asset is not recognised.");
                var recognisedPosition = netPosition < 0m ? -Math.Min(-netPosition, assetCeiling!.Value) : netPosition;
                if (Math.Round(input.EmployeeBenefitCurrentPortion.Value + input.EmployeeBenefitNonCurrentPortion.Value, scale) != Math.Round(recognisedPosition, scale))
                    throw new InvalidOperationException("Current and non-current employee-benefit portions must reconcile to the recognised net position after the asset-ceiling restriction.");
                if (input.EmployeeBenefitCapitalisedAmount > input.EmployeeBenefitCurrentServiceCost.Value)
                    throw new InvalidOperationException("Capitalised defined-benefit cost cannot exceed current service cost; net interest, remeasurement and settlement/curtailment amounts are not capitalised by this treatment.");
                periodExpense -= input.EmployeeBenefitCapitalisedAmount;
                var remeasurementPresentation = ReadRemeasurementPresentation(rule.TreatmentParametersJson, rule.FrameworkCode);
                if (category == "other-long-term" || remeasurementPresentation == "profit-or-loss")
                    periodExpense += remeasurement;
                else
                    otherComprehensiveIncome = remeasurement;
                recognised = true;
                recognisedAmount = Math.Round(periodExpense, scale, MidpointRounding.AwayFromZero);
                carryingAmount = Math.Round(recognisedPosition, scale, MidpointRounding.AwayFromZero);
                presentation = recognisedPosition >= 0m
                    ? $"Employee-benefit liability — current {input.EmployeeBenefitCurrentPortion.Value}; non-current {input.EmployeeBenefitNonCurrentPortion.Value}"
                    : $"Net defined-benefit asset subject to the asset ceiling — current {input.EmployeeBenefitCurrentPortion.Value}; non-current {input.EmployeeBenefitNonCurrentPortion.Value}";
                disclosure = new
                {
                    topic = "employee-benefits", category,
                    currency = input.Currency.Trim().ToUpperInvariant(),
                    actuarialValuation = new { reference = input.EmployeeBenefitActuarialValuationReference,
                        projectedBenefitCashFlows, projectedBenefitPresentValue,
                        obligationRollforwardEvidenceReference = input.EmployeeBenefitObligationRollforwardEvidenceReference,
                        planAssetsRollforwardEvidenceReference = input.EmployeeBenefitPlanAssetsRollforwardEvidenceReference,
                        netInterestEvidenceReference = input.EmployeeBenefitNetInterestEvidenceReference,
                        assetCeilingInterest, input.EmployeeBenefitOpeningAssetCeiling,
                        input.EmployeeBenefitAssetCeilingRemeasurement,
                        input.EmployeeBenefitAssetCeilingEvidenceReference,
                        reportingPeriodStart = input.EmployeeBenefitReportingPeriodStart,
                        netPositionMovements, weightedObligationBenefitsPaid, weightedPlanAssetMovements,
                        capitalisedAmount = input.EmployeeBenefitCapitalisedAmount,
                        capitalisationTarget = input.EmployeeBenefitCapitalisationTarget,
                        capitalisationEvidenceReference = input.EmployeeBenefitCapitalisationEvidenceReference,
                        rollForwardEvidenceReference = input.EmployeeBenefitActuarialRollForwardEvidenceReference,
                        valuationDate = input.EmployeeBenefitActuarialValuationDate, discountRate = input.EmployeeBenefitDiscountRate,
                        method = input.EmployeeBenefitActuarialValuationMethod, actuary = input.EmployeeBenefitActuaryName,
                        credential = input.EmployeeBenefitActuaryCredential, mortalityAssumptions = input.EmployeeBenefitMortalityAssumptionReference,
                        salaryGrowthRate = input.EmployeeBenefitSalaryGrowthRate, inflationRate = input.EmployeeBenefitInflationRate },
                    obligationRollforward = new { opening = input.EmployeeBenefitOpeningObligation,
                        currentServiceCost = input.EmployeeBenefitCurrentServiceCost, interestCost = input.EmployeeBenefitInterestCost,
                        pastServiceCost = input.EmployeeBenefitPastServiceCost, benefitsPaid = input.EmployeeBenefitObligationBenefitsPaid,
                        remeasurement = input.EmployeeBenefitObligationRemeasurement, fxMovement = input.EmployeeBenefitObligationFxMovement,
                        settlementMovement = input.EmployeeBenefitObligationSettlementMovement,
                        closing = input.EmployeeBenefitDefinedBenefitObligation },
                    planAssetsRollforward = new { opening = input.EmployeeBenefitOpeningPlanAssets,
                        employerContributions = input.EmployeeBenefitEmployerContributions,
                        actualReturn = input.EmployeeBenefitActualReturnOnPlanAssets,
                        interestOrExpectedReturn = expectedPlanAssetInterestForActualReturn,
                        expectedReturnRate = input.EmployeeBenefitExpectedReturnRate,
                        expectedReturnRateEvidenceReference = input.EmployeeBenefitExpectedReturnRateEvidenceReference,
                        remeasurement = input.EmployeeBenefitPlanAssetRemeasurement,
                        benefitsPaid = input.EmployeeBenefitPlanAssetBenefitsPaid,
                        fxMovement = input.EmployeeBenefitPlanAssetFxMovement,
                        settlementMovement = input.EmployeeBenefitPlanAssetSettlementMovement,
                        closing = input.EmployeeBenefitPlanAssets },
                    fundedStatus = new { definedBenefitObligation = input.EmployeeBenefitDefinedBenefitObligation,
                        fairValueOfPlanAssets = input.EmployeeBenefitPlanAssets, netPosition, assetCeiling,
                        recognisedNetPosition = recognisedPosition,
                        currentPortion = input.EmployeeBenefitCurrentPortion,
                        nonCurrentPortion = input.EmployeeBenefitNonCurrentPortion },
                    periodCost = new { serviceCost = input.EmployeeBenefitCurrentServiceCost,
                        pastServiceCost = input.EmployeeBenefitPastServiceCost, netInterest = input.EmployeeBenefitNetInterest,
                        interestCost = input.EmployeeBenefitInterestCost,
                        expectedReturnOnPlanAssets = input.EmployeeBenefitExpectedReturnOnPlanAssets,
                        priorServiceCostAmortisation = input.EmployeeBenefitPriorServiceCostAmortisation,
                        actuarialGainLossAmortisation = input.EmployeeBenefitActuarialGainLossAmortisation,
                        expenseRecognised = recognisedAmount },
                    remeasurement = new { amount = remeasurement, framework = rule.FrameworkCode,
                        presentation = category == "other-long-term" ? "profit-or-loss" : remeasurementPresentation,
                        recognisedInOtherComprehensiveIncome = otherComprehensiveIncome },
                    planEvents = new
                    {
                        input.EmployeeBenefitPlanAmendmentOccurred,
                        input.EmployeeBenefitPlanAmendmentEvidenceReference,
                        input.EmployeeBenefitPastServiceCost,
                        input.EmployeeBenefitPastServiceCostEvidenceReference,
                        input.EmployeeBenefitSettlementOccurred,
                        input.EmployeeBenefitSettlementGainLoss,
                        input.EmployeeBenefitSettlementEvidenceReference,
                        input.EmployeeBenefitObligationSettlementMovement,
                        input.EmployeeBenefitObligationSettlementEvidenceReference,
                        input.EmployeeBenefitPlanAssetSettlementMovement,
                        input.EmployeeBenefitPlanAssetSettlementEvidenceReference,
                        input.EmployeeBenefitCurtailmentOccurred,
                        input.EmployeeBenefitCurtailmentGainLoss,
                        input.EmployeeBenefitCurtailmentEvidenceReference,
                        movements = netPositionMovements
                    },
                    sensitivity = new { obligationIncreaseOnePercent = input.EmployeeBenefitSensitivityObligationIncrease1Pct,
                        obligationDecreaseOnePercent = input.EmployeeBenefitSensitivityObligationDecrease1Pct,
                        evidenceReference = input.EmployeeBenefitSensitivityEvidenceReference },
                    assetCeilingEvidenceReference = input.EmployeeBenefitAssetCeilingEvidenceReference,
                    recognitionBasis, presentation,
                    policyReference = rule.StandardReference, policyEdition = rule.StandardEdition,
                    policyVersion = rule.Version
                };
            }
            else
                throw new InvalidOperationException("Employee-benefit category must be defined-contribution, short-term, defined-benefit, other-long-term or termination.");
        }
        else if (rule.TopicCode == "provisions")
        {
            if (input.SettlementYears < 0m || input.DiscountRate < 0m || input.DiscountRate >= 1m)
                throw new InvalidOperationException("Provision measurement requires a non-negative settlement horizon and a discount rate from zero up to, but not including, 100%.");
            if (input.PresentObligationExists && input.ProbableOutflow &&
                (!input.ProvisionBestEstimate.HasValue || input.ProvisionBestEstimate.Value <= 0m))
                throw new InvalidOperationException("A recognised provision requires a documented positive best estimate.");
            if (rule.FrameworkCode == "US_GAAP" && input.DiscountingMaterial)
                throw new InvalidOperationException("This US GAAP provision treatment is the undiscounted probable-and-estimable model; discounted loss contingencies require a separately validated topic treatment.");
            if (rule.FrameworkCode == "US_GAAP" && input.SettlementYears > 0m && input.DiscountRate > 0m)
                throw new InvalidOperationException("This US GAAP provision treatment does not apply discounting; configure a separately validated treatment for an explicitly discountable obligation.");
            recognised = (rule.FrameworkCode == "US_GAAP"
                    ? input.UnderlyingConditionExists
                    : input.PresentObligationExists) &&
                input.ProbableOutflow && input.CostReliablyMeasurable &&
                input.ProvisionBestEstimate.HasValue;
            recognitionBasis = rule.FrameworkCode == "US_GAAP"
                ? "Recognise a loss contingency when the loss is probable and reasonably estimable; the legal obligation and estimation evidence must be documented."
                : "Recognise a provision when a present legal or constructive obligation exists, an outflow is probable, and a reliable best estimate can be made.";
            presentation = input.SettlementYears <= 1m
                ? "Current liabilities — provisions"
                : "Non-current liabilities — provisions";
            if (recognised)
            {
                var estimate = input.ProvisionBestEstimate!.Value;
                var discount = rule.FrameworkCode != "US_GAAP" && input.DiscountingMaterial &&
                    input.SettlementYears > 0m && input.DiscountRate > 0m;
                carryingAmount = Math.Round(discount
                    ? estimate / (decimal)Math.Pow((double)(1m + input.DiscountRate), (double)input.SettlementYears)
                    : estimate, scale, MidpointRounding.AwayFromZero);
            }
            disclosure = new
            {
                topic = "provisions-and-contingencies",
                currency = input.Currency.Trim().ToUpperInvariant(),
                recognition = new { recognised, presentObligation = input.PresentObligationExists,
                    underlyingCondition = input.UnderlyingConditionExists,
                    probableOutflow = input.ProbableOutflow, reliablyMeasurable = input.CostReliablyMeasurable,
                    basis = recognitionBasis },
                measurement = new { bestEstimate = input.ProvisionBestEstimate,
                    discountRate = input.DiscountRate, settlementYears = input.SettlementYears,
                    discountingApplied = recognised && rule.FrameworkCode != "US_GAAP" &&
                        input.DiscountingMaterial && input.SettlementYears > 0m && input.DiscountRate > 0m,
                    recognisedProvision = carryingAmount },
                presentation,
                policyReference = rule.StandardReference,
                policyEdition = rule.StandardEdition,
                policyVersion = rule.Version
            };
        }
        else
        {
            throw new InvalidOperationException("This topic has no executable accounting engine.");
        }

        return new FrameworkAccountingExecutionResult(
            rule.RuleId, rule.FrameworkCode, rule.JurisdictionCode, rule.TopicCode,
            rule.StandardReference, asOfDate.Date, rule.ExecutableTreatmentCode,
            recognised, recognitionBasis, grossCost, depreciation, impairment,
            carryingAmount, presentation, input.Currency.Trim().ToUpperInvariant(),
            JsonSerializer.Serialize(disclosure, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            "Executable calculation for this explicitly mapped topic only. It is not a complete framework engine, statutory compliance opinion or independent accounting certification.",
            recognisedAmount, contractAsset, contractLiability,
            rightOfUseAsset, leaseLiability, leaseInterestExpense, otherComprehensiveIncome);
    }

    private static string ReadRemeasurementPresentation(string? parametersJson, string framework)
    {
        var defaultPresentation = framework is "IFRS" or "IPSAS_ACCRUAL" or "US_GAAP" ? "oci" : "profit-or-loss";
        if (string.IsNullOrWhiteSpace(parametersJson)) return defaultPresentation;
        using var document = JsonDocument.Parse(parametersJson);
        if (!document.RootElement.TryGetProperty("remeasurementPresentation", out var value)) return defaultPresentation;
        var selected = value.GetString()?.Trim().ToLowerInvariant();
        return selected is "oci" or "profit-or-loss"
            ? selected
            : throw new InvalidOperationException("remeasurementPresentation must be oci or profit-or-loss.");
    }

    private static decimal LeaseLiabilityAfterMonths(decimal openingLiability, decimal monthlyPayment,
        decimal monthlyRate, int months, int scale)
    {
        if (months <= 0) return Math.Round(openingLiability, scale, MidpointRounding.AwayFromZero);
        var growth = (decimal)Math.Pow((double)(1m + monthlyRate), months);
        var payments = monthlyRate == 0m
            ? monthlyPayment * months
            : monthlyPayment * (growth - 1m) / monthlyRate;
        return Math.Max(0m, Math.Round(openingLiability * growth - payments,
            scale, MidpointRounding.AwayFromZero));
    }

    private static int ReadRoundingScale(string? parametersJson)
    {
        if (string.IsNullOrWhiteSpace(parametersJson)) return 2;
        using var document = JsonDocument.Parse(parametersJson);
        if (document.RootElement.TryGetProperty("roundingScale", out var scaleElement))
        {
            if (!scaleElement.TryGetInt32(out var scale) || scale is < 0 or > 6)
                throw new InvalidOperationException("Treatment roundingScale must be an integer between 0 and 6.");
            return scale;
        }
        return 2;
    }
}
