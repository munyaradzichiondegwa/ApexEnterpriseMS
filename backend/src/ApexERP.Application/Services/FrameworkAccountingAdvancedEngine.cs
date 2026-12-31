using System.Text.Json;

namespace ApexERP.Application.Services;

public sealed record GrantAccountingInput(
    string Role, string GrantNature, decimal AwardAmount, decimal CashReceived,
    decimal EligibleCostsIncurred, decimal RelatedExpenseRecognised,
    bool ReasonableAssuranceOfReceipt, bool ConditionsSatisfied,
    bool HasSubstantiveBarrier, bool HasRightOfReturnOrRelease,
    bool IsNotForProfitEntity, bool IsBindingArrangement,
    bool RecipientHasEnforceableObligations, decimal RecipientObligationProgressPercent,
    bool ResourceControlled, bool AmountReliablyMeasurable,
    decimal DeferredIncomeOpening, decimal AssetCost, int AssetUsefulLifeMonths,
    int AssetElapsedMonths, bool GrantRepayable, decimal RepaymentAmount,
    bool RepaymentConditionBreach, bool DonorRestrictionOnly,
    int AssetMonthsThisPeriod = 0, string AssetGrantPresentation = "deferred-income",
    decimal AssetDepreciationThisPeriod = 0m,
    string? Currency = null, string? GrantCashMovementEvidenceReference = null,
    bool CashMovementReconciledToGl = false,
    decimal GrantReceivableRecognisedThisPeriod = 0m,
    string? GrantReceivableEvidenceReference = null,
    bool GrantReceivableReconciledToArGl = false,
    string? GrantRepaymentEvidenceReference = null,
    bool GrantRepaymentReconciledToGl = false,
    string? RecipientObligationProgressEvidenceReference = null,
    decimal? RecipientPresentObligationAmount = null,
    string? RecipientPresentObligationEvidenceReference = null,
    decimal ProviderTransferExpenseRecognisedPriorPeriods = 0m,
    decimal ProviderTransferOpeningPrepayment = 0m,
    decimal ProviderTransferOpeningPayable = 0m,
    string? ProviderTransferOpeningBalanceEvidenceReference = null,
    bool ProviderHasPresentObligation = false,
    string? ProviderPresentObligationEvidenceReference = null,
    decimal ProviderTransferObligationAmount = 0m,
    bool ProviderAdvanceRecoverable = false,
    string? ProviderAdvanceRecoveryEvidenceReference = null,
    decimal GrantPreviouslyRecognisedAmount = 0m,
    decimal? GrantRelatedAssetCarryingAmountBeforeRepayment = null,
    decimal? GrantRelatedAccumulatedDepreciation = null,
    string? GrantRepaymentAssetDepreciationEvidenceReference = null,
    decimal ProviderTransferCashDisbursedPriorPeriods = 0m,
    string? ProviderTransferPriorDisbursementEvidenceReference = null,
    string? GrantPreviouslyRecognisedEvidenceReference = null,
    bool GrantPreviouslyRecognisedReconciledToGl = false,
    string? ProviderTransferPriorExpenseEvidenceReference = null,
    DateTime GrantAnnualReportingPeriodStart = default,
    bool IsPublicBusinessEntity = false,
    bool Asc832EarlyAdoptionApproved = false,
    bool FinancialStatementsNotYetIssued = false,
    string? Asc832EarlyAdoptionEvidenceReference = null,
    string? Asc832TransitionMethod = null,
    string? Asc832TransitionEvidenceReference = null,
    bool Asc832TransitionReconciliationComplete = false,
    string? Asc832TransitionAdjustmentEvidenceReference = null,
    string? GovernmentGrantScope = null,
    string? GovernmentGrantScopeEvidenceReference = null,
    string? GrantProbabilityAssessmentEvidenceReference = null,
    decimal GrantRelatedAssetCostsIncurredThisPeriod = 0m,
    string? GrantRelatedAssetCostEvidenceReference = null,
    bool TangibleNonmonetaryAssetGrant = false,
    decimal? TangibleNonmonetaryAssetFairValue = null,
    string? TangibleNonmonetaryAssetFairValueEvidenceReference = null,
    string? AssetCostEvidenceReference = null,
    bool GrantCompensatesPastCostsOrImmediateSupport = false,
    decimal PastEligibleCostsRecognised = 0m,
    string? PastEligibleCostsEvidenceReference = null,
    string GrantIncomePresentation = "other-income",
    bool Asc832ProbableComplianceWithConditions = false,
    bool Asc832ProbableGrantReceipt = false,
    string? Asc832ProbableComplianceEvidenceReference = null,
    string? Asc832ProbableReceiptEvidenceReference = null,
    string? ForgivableLoanEvidenceReference = null);

public sealed record FxAccountingInput(
    string Currency, string FunctionalCurrency, string PresentationCurrency,
    string ItemType, decimal ForeignCurrencyAmount, decimal FunctionalCarryingAmount,
    decimal TransactionDateRate, decimal ClosingRate, decimal OpeningRate, decimal HistoricalRate,
    decimal FairValueAtMeasurementDate, decimal FairValueDateRate,
    bool IsForeignOperation, decimal OpeningNetAssetsFunctional,
    decimal ClosingNetAssetsFunctional, decimal IncomeExpenseAtTransactionRates,
    decimal OwnerTransactionsAtTransactionRates, decimal OpeningCta, bool ExchangeabilityAssessmentComplete,
    bool RateEstimationMethodApproved, string RateEvidenceReference,
    bool IsNetInvestmentInForeignOperation = false, bool ConsolidatedStatements = false,
    bool UnderlyingFairValueGainRecognisedInOci = false,
    decimal? PresentationOpeningRate = null, decimal? PresentationClosingRate = null, decimal? PresentationHistoricalRate = null,
    decimal? PresentationFairValueRate = null, string? PresentationRateEvidenceReference = null,
    string? ForeignOperationTranslationEvidenceReference = null,
    string? ForeignOperationOpeningNetAssetsEvidenceReference = null,
    string? ForeignOperationClosingNetAssetsEvidenceReference = null,
    string? ForeignOperationIncomeExpenseEvidenceReference = null,
    string? ForeignOperationOwnerTransactionsEvidenceReference = null,
    decimal NciAttributionPercentage = 0m,
    bool IsSubsidiaryForeignOperation = false,
    decimal? DisposalPercentage = null,
    bool ControlLostOnDisposal = false,
    string? DisposalEvidenceReference = null,
    string? NetInvestmentMonetaryItemEvidenceReference = null);

public sealed record HyperinflationIndexPoint(DateTime Date, decimal Index);
public sealed record HyperinflationExposure(DateTime ExposureDate, decimal NetMonetaryPositionChange, string EvidenceReference);
public sealed record HyperinflationRestatementItem(string AccountCode, string ItemType, decimal Amount, DateTime MeasurementDate, string EvidenceReference);
public sealed record HighInflationRemeasurementItem(string AccountCode, string ItemType, decimal LocalCurrencyAmount, decimal HistoricalRate, decimal ClosingRate, decimal TransactionRate, decimal? PriorReportingCurrencyCarryingAmount = null, DateTime RateDate = default, string? RateEvidenceReference = null);
public sealed record HyperinflationAccountingInput(
    string FunctionalCurrency, string PriceIndexName, IReadOnlyList<HyperinflationIndexPoint> IndexPoints,
    IReadOnlyList<HyperinflationExposure> Exposures, decimal HistoricalCostAmount,
    DateTime HistoricalCostDate, decimal OpeningNetMonetaryPosition,
    bool EconomyAssessmentApproved, bool FunctionalCurrencyIsHyperinflationary,
    bool CurrentCostBasis, string IndexSourceReference,
    IReadOnlyList<HyperinflationRestatementItem>? RestatementItems = null,
    IReadOnlyList<HighInflationRemeasurementItem>? UsGaapRemeasurementItems = null,
    string ReportingCurrency = "USD",
    decimal? ThreeYearCumulativeInflationRate = null,
    bool PricesAndWagesIndexLinked = false,
    bool PublicPreferenceForStableCurrency = false,
    string? EconomyAssessmentEvidenceReference = null,
    DateTime PeriodStart = default,
    bool CompleteRemeasurementSchedule = false,
    bool ComparativeInformationRestated = false,
    bool StatementTotalsReconciled = false,
    string? SourceFingerprint = null,
    string? StatementReconciliationEvidenceReference = null,
    DateTime ComparativePeriodStart = default,
    DateTime ComparativePeriodEnd = default,
    IReadOnlyList<HyperinflationRestatementItem>? ComparativeRestatementItems = null,
    string? ComparativeSourceFingerprint = null,
    string? OpeningNetMonetaryPositionEvidenceReference = null);

public sealed record FirstTimeAdoptionAdjustment(
    string AccountCode, string AdjustmentType, string AccountNature, decimal PreviousFrameworkAmount,
    decimal FirstTimeAdoptionAmount, decimal EquityEffect, string ExemptionOrRequirementReference,
    string ExemptionRationale, string EvidenceReference, bool IndependentlyApproved);
public sealed record FirstTimeAdoptionComparativeAdjustment(
    string AccountCode, decimal PreviousFrameworkProfitOrLossAmount,
    decimal NewFrameworkProfitOrLossAmount, string StandardReference, string EvidenceReference,
    bool IndependentlyApproved = false, string? RequirementReference = null);
public sealed record FirstTimeAdoptionRequirementAssessment(
    string RequirementCode, string StandardParagraph, bool Applicable, string Outcome,
    bool OpeningAdjustmentRequired, bool ComparativeAdjustmentRequired,
    string Rationale, string EvidenceReference, bool IndependentlyApproved,
    Guid ApprovedBy, DateTime ApprovedAt);
public sealed record SmeRevenueContractTransition(
    string ContractReference, DateTime ContractStartDate, bool CompletedBeforeInitialApplication,
    decimal RevenueUnderPreviousPolicyForCurrentPeriod, decimal RevenueReportedForCurrentPeriod,
    string PreviousPolicyReference, string EvidenceReference, bool IndependentlyApproved);
public sealed record SmeConsolidationExceptionEvidence(
    bool EntityIsSubsidiary, bool ParentIsInvestmentEntity,
    bool ParentProducesFullIfrsCompliantFinancialStatements,
    bool ParentDoesNotConsolidateSubsidiaries,
    bool ParentMeasuresSubsidiariesAtFairValueThroughProfitOrLoss,
    string ParentName, string ParentPrincipalPlaceOfBusiness,
    string ParentCountryOfIncorporation, string EvidenceReference);

public sealed record FirstTimeAdoptionInput(
    string PreviousFramework, string NewFramework, DateTime TransitionDate,
    DateTime ComparativePeriodStart, DateTime ComparativePeriodEnd,
    decimal PreviousFrameworkOpeningEquity, decimal NewFrameworkOpeningEquity,
    decimal PreviousFrameworkComparativeProfitOrLoss, decimal NewFrameworkComparativeProfitOrLoss,
    IReadOnlyList<FirstTimeAdoptionAdjustment> OpeningAdjustments,
    IReadOnlyList<FirstTimeAdoptionComparativeAdjustment> ComparativeAdjustments,
    bool ExemptionScheduleComplete, bool ReconciliationToPreviousFrameworkComplete,
    string SourceFingerprint, string ApprovalReference,
    Guid PreparedBy, Guid ReviewedBy, Guid ApprovedBy,
    IReadOnlyList<FirstTimeAdoptionRequirementAssessment>? RequirementAssessments = null,
    string? PreviousStandardEdition = null,
    string? TargetStandardEdition = null,
    DateTime DateOfInitialApplication = default,
    bool EarlyApplicationApproved = false,
    bool EarlyApplicationDisclosed = false,
    string? RevenueTransitionMethod = null,
    IReadOnlyList<SmeRevenueContractTransition>? RevenueContractsInProgress = null,
    bool RevenueTransitionDisclosureComplete = false,
    string? RevenueTransitionDisclosureEvidenceReference = null,
    bool ConsolidationExceptionAssessmentComplete = false,
    string? ConsolidationExceptionAssessmentEvidenceReference = null,
    bool ConsolidationExceptionApplied = false,
    SmeConsolidationExceptionEvidence? ConsolidationExceptionEvidence = null);

public sealed record AccountingPolicyElection(
    string ElectionCode, string SelectedOption, IReadOnlyList<string> PermittedOptions,
    DateTime EffectiveFrom, string AuthorityReference, string EvidenceReference,
    Guid ApprovedBy, DateTime ApprovedAt, bool ConsistentlyApplied);

public sealed record AccountingPolicyTransitionInput(
    string ChangeType, string Reason, bool RequiredByNewStandard, bool MoreReliableAndRelevant,
    bool RetrospectiveApplicationPracticable, bool FirstTimeAdoption,
    decimal OpeningEquityBefore, decimal OpeningEquityAfter,
    decimal ComparativeProfitOrLossAsReported, decimal ComparativeProfitOrLossRestated,
    decimal CurrentProfitOrLossUnderOldPolicy, decimal CurrentProfitOrLossUnderNewPolicy,
    string PreviousPolicyReference, string NewPolicyReference,
    DateTime EffectiveDate, string EvidenceReference, Guid PreparedBy, Guid ReviewedBy, Guid ApprovedBy,
    IReadOnlyList<AccountingPolicyElection>? PolicyElections = null,
    DateTime? EarliestPracticableApplicationDate = null,
    string? ImpracticabilityReason = null,
    string? ImpracticabilityEvidenceReference = null,
    bool AccountingPoliciesDisclosureComplete = false);

public sealed record Ifrs18MainBusinessActivityDeclaration(
    string ActivityType, bool IsMainBusinessActivity, DateTime EffectiveFrom, DateTime? EffectiveTo,
    string JudgementReference, string EvidenceReference, Guid ApprovedBy, DateTime ApprovedAt);
public sealed record Ifrs18TransitionLine(
    string AccountCode, string AccountName, string PreviousCategory, string Ifrs18Category,
    decimal ComparativeAmount, bool MappingApproved, string EvidenceReference,
    string? MainBusinessActivityType = null, string? MainBusinessActivityJudgementReference = null,
    decimal? PreviouslyPresentedAmount = null, decimal? RestatedAmount = null,
    string? RestatementExplanation = null, string? RestatementEvidenceReference = null);
public sealed record Ifrs18ComparativeSubtotals(decimal OperatingProfit,
    decimal ProfitBeforeFinancingAndIncomeTax, decimal FinancingNet,
    decimal IncomeTax, decimal DiscontinuedOperations);
public sealed record Ifrs18MpmReconciliationLine(string MeasureName, decimal MpmAmount,
    string ClosestIfrsSubtotalCode, decimal ClosestIfrsSubtotalAmount,
    decimal ReconcilingItemsTotal, decimal TaxEffect, decimal NciEffect,
    string EvidenceReference, bool IndependentlyApproved,
    string? MeasurePurpose = null, string? CalculationMethodology = null,
    string? PublicCommunicationReference = null,
    string? TaxEffectEvidenceReference = null, string? NciEffectEvidenceReference = null);
public sealed record Ifrs18OperatingExpenseLine(string ExpenseCode, string Classification,
    decimal Amount, string EvidenceReference, bool MappingApproved);
public sealed record Ifrs18TransitionInput(
    DateTime FirstApplicationPeriodStart, DateTime FirstApplicationPeriodEnd,
    DateTime ComparativePeriodStart, DateTime ComparativePeriodEnd,
    IReadOnlyList<Ifrs18TransitionLine> ComparativeLines,
    decimal ComparativeProfitOrLossBefore, decimal ComparativeProfitOrLossAfter,
    bool MpmReconciliationComplete, bool RequiredNoteDisclosuresComplete,
    bool OperatingExpenseNatureFunctionComplete, bool AccountMappingsApproved,
    string SourceFingerprint, string ApprovalReference,
    Guid PreparedBy = default, Guid ReviewedBy = default, Guid ApprovedBy = default,
    bool EarlyApplicationApproved = false,
    Ifrs18ComparativeSubtotals? ComparativeSubtotals = null,
    bool HasManagementDefinedPerformanceMeasures = false,
    IReadOnlyList<Ifrs18MpmReconciliationLine>? MpmReconciliations = null,
    string? OperatingExpensePresentationMethod = null,
    decimal? TotalOperatingExpenses = null,
    IReadOnlyList<Ifrs18OperatingExpenseLine>? OperatingExpenseLines = null,
    IReadOnlyList<Ifrs18OperatingExpenseLine>? OperatingExpenseNatureLines = null,
    bool MainBusinessActivityAssessmentComplete = false,
    string? MainBusinessActivityAssessmentEvidenceReference = null,
    IReadOnlyList<Ifrs18MainBusinessActivityDeclaration>? MainBusinessActivityDeclarations = null,
    IReadOnlyList<FrameworkDisclosureEvidence>? TransitionDisclosureEvidence = null);

public sealed record StatementLineInput(string StatementCode, string LineCode, decimal Amount,
    bool MappingApproved, bool SourceReconciled, string SourceFingerprint);
public sealed record ComparativeStatementLineInput(string StatementCode, string LineCode, decimal Amount,
    bool MappingApproved, bool SourceReconciled, string SourceFingerprint);
public sealed record FrameworkDisclosureEvidence(string DisclosureCode, string Status, string EvidenceReference,
    string Rationale, Guid PreparedBy, Guid ReviewedBy, DateTime PreparedAt, DateTime ReviewedAt,
    DateTime PeriodStart = default, DateTime PeriodEnd = default, string? ScheduleJson = null,
    string? SourceFingerprint = null, bool SourceReconciledToGl = false,
    bool ComparativeInformationIncluded = false, bool ComparativeNotRequiredWithRationale = false,
    bool MaterialityAssessed = false, bool CrossReferencesComplete = false);
public sealed record PublicSectorBudgetComparisonLine(string BudgetLineCode, decimal OriginalBudget,
    decimal FinalBudget, decimal Actual, bool IsMaterialVariance, string VarianceExplanation,
    string ApprovedBudgetReference, string BudgetBasis, string EntityScopeReference, string TimingBasis);
public sealed record PublicSectorServicePerformanceLine(string ServiceCode, string OutputMeasure,
    decimal Target, decimal Actual, string Unit, string EvidenceReference, bool IndependentlyReviewed);
public sealed record FrameworkStatementPackInput(
    string FrameworkCode, DateTime PeriodStart, DateTime PeriodEnd, string Currency,
    IReadOnlyList<StatementLineInput> Lines, decimal TotalAssets, decimal TotalLiabilities,
    decimal TotalEquity, decimal OpeningCash, decimal ClosingCash, decimal NetCashMovement,
    decimal FxEffectOnCash, decimal OpeningEquity, decimal ClosingEquity,
    decimal TotalComprehensiveIncome, decimal OwnerTransactions,
    bool ComparativePeriodPresent, bool AccountingPoliciesNotePresent,
    bool MaterialJudgementsNotePresent, bool EstimationUncertaintyNotePresent,
    bool RelatedPartyNotePresent, bool CommitmentsContingenciesNotePresent,
    bool TaxNotePresent, bool CashFlowNotePresent, bool FrameworkSpecificNotesComplete,
    bool BudgetComparisonRequired, bool BudgetComparisonComplete,
    bool PublicSectorServicePerformanceDisclosuresComplete,
    string SourceFingerprint,
    IReadOnlyList<string>? PresentedStatementCodes = null,
    IReadOnlyList<string>? CompletedDisclosureCodes = null,
    bool MaterialityAssessmentComplete = false,
    bool DisclosureCrossReferencesComplete = false,
    bool SourceSchedulesReconciled = false,
    IReadOnlyList<PublicSectorBudgetComparisonLine>? PublicSectorBudgetLines = null,
    IReadOnlyList<PublicSectorServicePerformanceLine>? PublicSectorServicePerformanceLines = null,
    bool BudgetAccountingBasisReconciliationComplete = false,
    bool AppropriationToGlReconciliationComplete = false,
    IReadOnlyList<FrameworkDisclosureEvidence>? DisclosureEvidence = null,
    DateTime ComparativePeriodStart = default,
    DateTime ComparativePeriodEnd = default,
    IReadOnlyList<ComparativeStatementLineInput>? ComparativeLines = null,
    string? ComparativeSourceFingerprint = null);

public sealed record IpsasCashBasisThirdPartyPaymentLine(
    string PaymentReference, string PayingEntity, string Recipient, string Purpose,
    decimal Amount, string EvidenceReference, bool IncludedInStatement,
    string? InclusionExclusionReason = null);
public sealed record IpsasCashBasisExternalAssistanceLine(
    string Donor, string AssistanceType, decimal CashReceived, DateTime ReceiptDate,
    string EvidenceReference, bool Restricted, string? RestrictionTerms = null);
public sealed record IpsasCashBasisRestrictionCommitmentLine(
    string ItemType, string Description, decimal Amount, string Currency,
    DateTime? ExpectedSettlementDate, string EvidenceReference);
public sealed record IpsasCashBasisControlledEntityLine(
    string EntityCode, string EntityName, string ControlBasis, bool IncludedInReportingEntity,
    decimal CashReceipts, decimal CashPayments, string EvidenceReference,
    string? InclusionExclusionReason = null);
public sealed record IpsasCashBasisStatementPackInput(
    DateTime PeriodStart, DateTime PeriodEnd, string Currency,
    IReadOnlyList<StatementLineInput> Lines,
    decimal OpeningCash, decimal CashReceipts, decimal CashPayments, decimal ClosingCash,
    bool CashBalancesReconciled, string CashReconciliationEvidenceReference,
    bool BudgetComparisonRequired, bool BudgetComparisonComplete,
    IReadOnlyList<PublicSectorBudgetComparisonLine>? BudgetLines,
    IReadOnlyList<IpsasCashBasisThirdPartyPaymentLine>? ThirdPartyPayments,
    IReadOnlyList<IpsasCashBasisExternalAssistanceLine>? ExternalAssistance,
    IReadOnlyList<IpsasCashBasisControlledEntityLine>? ControlledEntities,
    bool ThirdPartyPaymentDisclosureComplete, bool ExternalAssistanceDisclosureComplete,
    bool ControlledEntitiesDisclosureComplete, bool AccountingPoliciesDisclosureComplete,
    string SourceFingerprint, string ApprovalReference, Guid PreparedBy, Guid ReviewedBy, Guid ApprovedBy,
    IReadOnlyList<FrameworkDisclosureEvidence>? DisclosureEvidence = null,
    DateTime ComparativePeriodStart = default, DateTime ComparativePeriodEnd = default,
    IReadOnlyList<ComparativeStatementLineInput>? ComparativeLines = null,
    string? ComparativeSourceFingerprint = null,
    IReadOnlyList<IpsasCashBasisRestrictionCommitmentLine>? RestrictionsAndCommitments = null);

public sealed record FrameworkAdvancedAccountingResult(
    string FrameworkCode, string TopicCode, string TreatmentCode, DateTime AsOfDate,
    bool Recognised, decimal RecognisedAmount, decimal CarryingAmount,
    decimal EquityAdjustment, decimal OtherComprehensiveIncome,
    decimal ExchangeDifference, bool Complete, string Presentation,
    string DisclosureScheduleJson, IReadOnlyList<string> Exceptions);

/// <summary>
/// Framework-specific advanced accounting calculations and release gates. Inputs must be
/// sourced from approved subledgers, valuation reports, effective-dated rate/index registers
/// and reviewed policy records. This engine does not infer missing accounting judgements.
/// </summary>
public static class FrameworkAccountingAdvancedEngine
{
    public static bool IsSupported(string framework, string topic, string treatmentCode) =>
        topic switch
        {
            "cash-basis-recognition" => framework == "IPSAS_CASH" && treatmentCode == "ipsas_cash.cash-basis.recognition",
            "cash-flows" => framework == "IPSAS_CASH" && treatmentCode == "ipsas_cash.cash-basis.cash-flow-statement",
            "controlled-entities" => framework == "IPSAS_CASH" && treatmentCode == "ipsas_cash.cash-basis.controlled-entities",
            "third-party-payments" => framework == "IPSAS_CASH" && treatmentCode == "ipsas_cash.cash-basis.third-party-payments",
            "disclosures" => framework == "IPSAS_CASH" && treatmentCode == "ipsas_cash.cash-basis.disclosures",
            "government-grants-transfers" =>
                (framework == "IFRS" && treatmentCode == "ifrs.grants.ias20.recipient") ||
                (framework == "IFRS_FOR_SME" && treatmentCode == "ifrs-sme.grants.section24.recipient") ||
                (framework == "US_GAAP" && (treatmentCode == "us-gaap.contributions.asc958-605.nfp-recipient" ||
                    treatmentCode == "us-gaap.grants.asc832.business-entity")) ||
                (framework == "IPSAS_ACCRUAL" && (treatmentCode is "ipsas.grants.ipsas47-recipient" or "ipsas.transfers.ipsas48-provider")),
            "foreign-currency" =>
                (framework == "IFRS" && treatmentCode == "ifrs.foreign-currency.ias21") ||
                (framework == "IFRS_FOR_SME" && treatmentCode == "ifrs-sme.foreign-currency.section30") ||
                (framework == "US_GAAP" && treatmentCode == "us-gaap.foreign-currency.asc830") ||
                (framework == "IPSAS_ACCRUAL" && treatmentCode == "ipsas.foreign-currency.ipsas4"),
            "hyperinflation" =>
                (framework == "IFRS" && treatmentCode == "ifrs.hyperinflation.ias29") ||
                (framework == "IFRS_FOR_SME" && treatmentCode == "ifrs-sme.hyperinflation.section31") ||
                (framework == "US_GAAP" && treatmentCode == "us-gaap.hyperinflation.asc830-highly-inflationary") ||
                (framework == "IPSAS_ACCRUAL" && treatmentCode == "ipsas.hyperinflation.ipsas10"),
            "accounting-policies-estimates-errors" =>
                treatmentCode == $"{framework.ToLowerInvariant()}.policy-transition.controlled",
            "first-time-adoption" => (framework is "IFRS" or "IFRS_FOR_SME" or "IPSAS_ACCRUAL") &&
                treatmentCode == $"{framework.ToLowerInvariant()}.first-time-adoption.controlled",
            "third-edition-transition" => framework == "IFRS_FOR_SME" &&
                treatmentCode == "ifrs-sme.transition.third-edition-2025",
            "ifrs18-transition" => framework == "IFRS" && treatmentCode == "ifrs.presentation.ifrs18-transition",
            "presentation" or "notes-disclosures" => treatmentCode == $"{framework.ToLowerInvariant()}.presentation.statement-pack",
            "public-sector-statements" => framework == "IPSAS_ACCRUAL" && treatmentCode == "ipsas_accrual.presentation.statement-pack",
            _ => false
        };

    public static FrameworkAdvancedAccountingResult Execute(
        FrameworkAccountingPolicyRule rule, DateTime asOfDate, object input)
    {
        if (!IsSupported(rule.FrameworkCode, rule.TopicCode, rule.ExecutableTreatmentCode ?? ""))
            throw new InvalidOperationException("No registered advanced treatment exists for this framework/topic/treatment code.");
        if (rule.Status != "Published" || rule.EffectiveFrom.Date > asOfDate.Date ||
            (rule.EffectiveTo.HasValue && rule.EffectiveTo.Value.Date < asOfDate.Date))
            throw new InvalidOperationException("The framework policy is not published and effective on the requested date.");
        return rule.TopicCode switch
        {
            "government-grants-transfers" => ExecuteGrant(rule, asOfDate, (GrantAccountingInput)input),
            "foreign-currency" => ExecuteForeignCurrency(rule, asOfDate, (FxAccountingInput)input),
            "hyperinflation" => ExecuteHyperinflation(rule, asOfDate, (HyperinflationAccountingInput)input),
            "accounting-policies-estimates-errors" => ExecutePolicyTransition(rule, asOfDate, (AccountingPolicyTransitionInput)input),
            "first-time-adoption" => ExecuteFirstTimeAdoption(rule, asOfDate, (FirstTimeAdoptionInput)input),
            "third-edition-transition" => ExecuteIfrsSmeThirdEditionTransition(rule, asOfDate, (FirstTimeAdoptionInput)input),
            "ifrs18-transition" when rule.FrameworkCode == "IFRS" => ExecuteIfrs18Transition(rule, asOfDate, (Ifrs18TransitionInput)input),
            "presentation" or "notes-disclosures" or "public-sector-statements" => ExecuteStatementPack(rule, asOfDate, (FrameworkStatementPackInput)input),
            "cash-basis-recognition" or "cash-flows" or "controlled-entities" or "third-party-payments" or "disclosures"
                when rule.FrameworkCode == "IPSAS_CASH" =>
                    ExecuteIpsasCashBasisStatementPack(rule, asOfDate, (IpsasCashBasisStatementPackInput)input),
            _ => throw new InvalidOperationException("No advanced executable treatment is registered for this framework/topic.")
        };
    }

    private static FrameworkAdvancedAccountingResult ExecuteGrant(
        FrameworkAccountingPolicyRule rule, DateTime date, GrantAccountingInput x)
    {
        if (x.AwardAmount <= 0 || x.CashReceived < 0 || x.EligibleCostsIncurred < 0 ||
            x.RelatedExpenseRecognised < 0 || x.RepaymentAmount < 0 || x.DeferredIncomeOpening < 0 ||
            x.GrantReceivableRecognisedThisPeriod < 0 ||
            x.AssetDepreciationThisPeriod < 0 || x.AssetMonthsThisPeriod < 0 ||
            x.ProviderTransferExpenseRecognisedPriorPeriods < 0m ||
            x.ProviderTransferCashDisbursedPriorPeriods < 0m ||
            x.GrantPreviouslyRecognisedAmount < 0m ||
            x.GrantRelatedAssetCarryingAmountBeforeRepayment < 0m ||
            x.GrantRelatedAccumulatedDepreciation < 0m ||
            x.ProviderTransferOpeningPrepayment < 0m || x.ProviderTransferOpeningPayable < 0m ||
            x.ProviderTransferObligationAmount < 0m ||
            (x.ProviderTransferOpeningPrepayment > 0m && x.ProviderTransferOpeningPayable > 0m) ||
            (x.RepaymentAmount > 0m && (!x.GrantRepayable || !x.RepaymentConditionBreach)) ||
            (x.RepaymentConditionBreach && x.GrantRepayable && x.RepaymentAmount <= 0m) ||
            x.RecipientObligationProgressPercent is < 0 or > 100)
            throw new InvalidOperationException("Grant values and obligation progress are invalid.");
        var framework = rule.FrameworkCode;
        if (x.Currency is not null) ValidateCurrency(x.Currency);
        if (x.CashReceived > 0m && (string.IsNullOrWhiteSpace(x.GrantCashMovementEvidenceReference) || !x.CashMovementReconciledToGl))
            throw new InvalidOperationException("Grant cash receipts/disbursements require source evidence and reconciliation to posted cash/receivable/payable GL entries.");
        if (x.GrantReceivableRecognisedThisPeriod > 0m &&
            (string.IsNullOrWhiteSpace(x.GrantReceivableEvidenceReference) || !x.GrantReceivableReconciledToArGl))
            throw new InvalidOperationException("Accrued grant receivables require source evidence and reconciliation to posted AR/GL entries.");
        if (x.RepaymentAmount > 0m &&
            (string.IsNullOrWhiteSpace(x.GrantRepaymentEvidenceReference) || !x.GrantRepaymentReconciledToGl))
            throw new InvalidOperationException("Grant repayment or recovery requires an evidenced repayment demand and reconciliation to the posted payable/cash reversal.");
        if (x.GrantPreviouslyRecognisedAmount > 0m &&
            (string.IsNullOrWhiteSpace(x.GrantPreviouslyRecognisedEvidenceReference) ||
             !x.GrantPreviouslyRecognisedReconciledToGl))
            throw new InvalidOperationException("Previously recognised grant revenue or transfer expense used in a repayment calculation must reconcile to posted GL history.");
        var role = x.Role.Trim().ToLowerInvariant();
        var nature = x.GrantNature.Trim().ToLowerInvariant();
        if (framework == "IPSAS_ACCRUAL" &&
            ((role == "recipient" && rule.ExecutableTreatmentCode != "ipsas.grants.ipsas47-recipient") ||
             (role == "provider" && rule.ExecutableTreatmentCode != "ipsas.transfers.ipsas48-provider")))
            throw new InvalidOperationException("IPSAS recipient revenue must use IPSAS 47 and transfer-provider expense must use IPSAS 48; these roles cannot share a treatment code.");
        if ((framework is "IFRS" or "IFRS_FOR_SME" or "US_GAAP") && role != "recipient")
            throw new InvalidOperationException("The selected grant treatment code is a recipient-side treatment; provider-side transfers require a separately applicable standard.");
        decimal recognised = 0, carrying = 0;
        var exceptions = new List<string>();
        var presentation = "";
        string basis;

        if (framework == "US_GAAP" && !x.IsNotForProfitEntity)
            return ExecuteAsc832BusinessGrant(rule, date, x);

        if (framework == "US_GAAP")
        {
            if (rule.ExecutableTreatmentCode != "us-gaap.contributions.asc958-605.nfp-recipient")
                throw new InvalidOperationException("ASC 958-605 contribution accounting is reserved for not-for-profit entities; business-entity government grants use ASC 832.");
            if (!x.IsNotForProfitEntity)
                throw new InvalidOperationException("ASC 958-605 contribution accounting is not a general business-entity government-grant model. A separately approved authoritative policy is required.");
            if (role != "recipient")
                throw new InvalidOperationException("This ASC 958-605 slice addresses recipient contributions only; provider-side government assistance requires a separately scoped authoritative policy.");
            var conditional = x.HasSubstantiveBarrier && x.HasRightOfReturnOrRelease;
            if (x.RepaymentConditionBreach && x.GrantRepayable)
            {
                var refundableAdvance = x.DeferredIncomeOpening + x.CashReceived;
                var advanceReduction = Math.Min(x.RepaymentAmount, refundableAdvance);
                var recognisedContributionReversal = x.RepaymentAmount - advanceReduction;
                if (recognisedContributionReversal > x.GrantPreviouslyRecognisedAmount)
                    throw new InvalidOperationException("ASC 958 contribution repayment exceeds the refundable advance and previously recognised contribution balance.");
                recognised = -recognisedContributionReversal;
                carrying = refundableAdvance - advanceReduction;
                basis = "Conditional contribution repayment first reduces the refundable advance liability; any excess reverses previously recognised contribution revenue as an expense.";
                presentation = carrying > 0m
                    ? "Remaining refundable advance liability after repayment"
                    : "Contribution reversal expense where repayment exceeds refundable advances";
            }
            else
            {
                if (conditional && x.DonorRestrictionOnly)
                    exceptions.Add("Donor restriction is not itself a substantive condition; assess the barrier and right-of-return/release separately.");
                if (conditional && !x.ConditionsSatisfied)
                {
                    recognised = 0;
                    carrying = x.DeferredIncomeOpening + x.CashReceived;
                    basis = "Conditional contribution: defer recognition until the substantive barrier is substantially met; cash received in advance is a refundable advance liability.";
                    presentation = "Refundable advance / conditional contribution liability";
                }
                else
                {
                    recognised = x.DeferredIncomeOpening + (x.CashReceived > 0 ? x.CashReceived : x.AwardAmount);
                    carrying = 0;
                    basis = "Unconditional contribution recognised when received or when an unconditional promise is made; donor restrictions affect classification and release, not whether a condition exists.";
                    presentation = "Contribution revenue, classified with donor restrictions as applicable";
                }
            }
        }
        else if (framework == "IFRS" || framework == "IFRS_FOR_SME")
        {
            if (role != "recipient")
                throw new InvalidOperationException("IAS 20 and the SME grant section address recipient accounting; provider-side transfers require a separately applicable expense standard.");
            if (x.RepaymentConditionBreach && x.GrantRepayable)
            {
                if (nature == "income" ||
                    nature == "asset" && x.AssetGrantPresentation.Trim().Equals("deferred-income", StringComparison.OrdinalIgnoreCase))
                {
                    var availableDeferred = x.DeferredIncomeOpening + x.CashReceived + x.GrantReceivableRecognisedThisPeriod;
                    var deferredReduction = Math.Min(x.RepaymentAmount, availableDeferred);
                    var immediateExpense = x.RepaymentAmount - deferredReduction;
                    if (immediateExpense > x.GrantPreviouslyRecognisedAmount)
                        throw new InvalidOperationException("Grant repayment exceeds the deferred-income balance and the amount of grant benefit previously recognised in profit or loss.");
                    recognised = -immediateExpense;
                    carrying = availableDeferred - deferredReduction;
                    basis = "Grant repayment first reduces unamortised deferred grant income; any excess is recognised immediately in profit or loss as required by the applicable grant presentation method.";
                    presentation = carrying > 0m
                        ? "Reduced deferred grant income liability after repayment"
                        : "Immediate repayment expense where repayment exceeds deferred grant income";
                }
                else if (nature == "asset" &&
                    x.AssetGrantPresentation.Trim().Equals("deduct-asset", StringComparison.OrdinalIgnoreCase))
                {
                    if (!x.GrantRelatedAssetCarryingAmountBeforeRepayment.HasValue ||
                        !x.GrantRelatedAccumulatedDepreciation.HasValue ||
                        x.GrantRelatedAccumulatedDepreciation.Value > x.RepaymentAmount ||
                        x.AssetUsefulLifeMonths <= 0 || x.AssetElapsedMonths < 0 ||
                        x.AssetElapsedMonths > x.AssetUsefulLifeMonths ||
                        string.IsNullOrWhiteSpace(x.GrantRepaymentAssetDepreciationEvidenceReference))
                        throw new InvalidOperationException("Repayment of an asset grant deducted from asset cost requires the asset carrying amount before repayment, cumulative grant-related depreciation, useful-life data and a reconciled depreciation schedule.");
                    var expectedGrantRelatedDepreciation = Math.Round(x.RepaymentAmount *
                        x.AssetElapsedMonths / x.AssetUsefulLifeMonths, 2, MidpointRounding.AwayFromZero);
                    if (Math.Round(x.GrantRelatedAccumulatedDepreciation.Value, 2, MidpointRounding.AwayFromZero) !=
                        expectedGrantRelatedDepreciation)
                        throw new InvalidOperationException("Cumulative grant-related depreciation must reconcile to the straight-line depreciation basis and elapsed useful life.");
                    recognised = -x.GrantRelatedAccumulatedDepreciation.Value;
                    carrying = x.GrantRelatedAssetCarryingAmountBeforeRepayment.Value +
                        x.RepaymentAmount - x.GrantRelatedAccumulatedDepreciation.Value -
                        x.AssetDepreciationThisPeriod;
                    if (carrying < 0m)
                        throw new InvalidOperationException("The reinstated asset carrying amount cannot be negative after grant repayment and depreciation catch-up.");
                    basis = "Repayment of an asset grant previously deducted from asset cost reinstates the grant amount in the asset carrying value and recognises cumulative additional depreciation immediately.";
                    presentation = "Reinstated asset carrying amount after grant repayment and cumulative depreciation catch-up";
                }
                else throw new InvalidOperationException("Asset grant repayment requires the original deferred-income or deduct-asset presentation method.");
            }
            else if (!x.ReasonableAssuranceOfReceipt)
            {
                basis = "No recognition until reasonable assurance exists that the entity will comply with attached conditions and receive the grant.";
                recognised = 0;
                carrying = x.CashReceived;
                presentation = "Advance received pending reasonable assurance";
            }
            else if (nature == "asset")
            {
                if (x.AssetCost <= 0 || x.AssetUsefulLifeMonths <= 0 ||
                    x.AssetElapsedMonths < 0 || x.AssetElapsedMonths > x.AssetUsefulLifeMonths)
                    throw new InvalidOperationException("Asset-related grant requires asset cost, useful life and elapsed-life evidence.");
                var assetPresentation = x.AssetGrantPresentation.Trim().ToLowerInvariant();
                if (assetPresentation == "deferred-income")
                {
                    var availableDeferred = x.DeferredIncomeOpening + x.CashReceived + x.GrantReceivableRecognisedThisPeriod;
                    var currentRelease = x.AwardAmount * x.AssetMonthsThisPeriod / x.AssetUsefulLifeMonths;
                    recognised = Math.Round(Math.Min(availableDeferred, currentRelease), 2, MidpointRounding.AwayFromZero);
                    carrying = Math.Max(0, availableDeferred - recognised);
                    basis = "Asset-related grant is released systematically over the asset's useful life; opening deferred income and current-period receipts reconcile to the closing deferred grant balance.";
                    presentation = "Deferred grant income released to profit or loss over the related asset's useful life";
                }
                else if (assetPresentation == "deduct-asset")
                {
                    var grantDeduction = Math.Min(x.AwardAmount, x.AssetCost);
                    recognised = 0;
                    carrying = Math.Max(0, x.AssetCost - grantDeduction - x.AssetDepreciationThisPeriod);
                    basis = "Asset-related grant is deducted in arriving at the carrying amount of the related asset; depreciation is calculated on the reduced depreciable base.";
                    presentation = "Grant deducted from related asset carrying amount; no separate deferred-income balance";
                }
                else throw new InvalidOperationException("Asset grant presentation must be deferred-income or deduct-asset.");
            }
            else if (nature == "income")
            {
                var availableDeferred = x.DeferredIncomeOpening + x.CashReceived + x.GrantReceivableRecognisedThisPeriod;
                recognised = Math.Min(availableDeferred, Math.Min(x.EligibleCostsIncurred, x.RelatedExpenseRecognised));
                carrying = Math.Max(0, availableDeferred - recognised);
                basis = "Income-related grants are recognised systematically in profit or loss over the periods in which eligible related expenses are recognised; opening deferred income, current receipts and earned grant income reconcile to the closing deferred balance.";
                presentation = "Other income or deduction from related expense under the approved consistent presentation policy";
            }
            else
                throw new InvalidOperationException("Grant nature must be asset or income under this treatment.");
        }
        else if (framework == "IPSAS_ACCRUAL")
        {
            if (role == "recipient")
            {
                if (x.RepaymentConditionBreach && x.GrantRepayable)
                {
                    if (!x.ResourceControlled || !x.AmountReliablyMeasurable ||
                        (x.IsBindingArrangement && (!x.RecipientHasEnforceableObligations ||
                            string.IsNullOrWhiteSpace(x.RecipientObligationProgressEvidenceReference))) ||
                        (!x.IsBindingArrangement && (!x.RecipientPresentObligationAmount.HasValue ||
                            x.RecipientPresentObligationAmount.Value < 0m ||
                            (x.RecipientPresentObligationAmount.Value > 0m &&
                             string.IsNullOrWhiteSpace(x.RecipientPresentObligationEvidenceReference)))))
                        throw new InvalidOperationException("IPSAS 47 repayment requires evidence of control, reliable measurement and the binding-arrangement or non-binding present-obligation basis.");
                    var unsatisfiedObligation = x.IsBindingArrangement
                        ? x.DeferredIncomeOpening + x.AwardAmount *
                            (100m - x.RecipientObligationProgressPercent) / 100m
                        : x.DeferredIncomeOpening + (x.RecipientPresentObligationAmount ?? 0m);
                    var liabilityReduction = Math.Min(x.RepaymentAmount, unsatisfiedObligation);
                    var revenueReversal = x.RepaymentAmount - liabilityReduction;
                    if (revenueReversal > x.GrantPreviouslyRecognisedAmount)
                        throw new InvalidOperationException("IPSAS 47 repayment exceeds unsatisfied obligations and previously recognised non-exchange revenue.");
                    recognised = -revenueReversal;
                    carrying = unsatisfiedObligation - liabilityReduction;
                    basis = "IPSAS 47 repayment first settles the unsatisfied binding-arrangement or present-obligation liability; any excess reverses previously recognised non-exchange revenue.";
                    presentation = carrying > 0m
                        ? "Remaining non-exchange transfer obligation after repayment"
                        : "Non-exchange revenue reversal where repayment exceeds the transfer liability";
                }
                else
                {
                if (!x.ResourceControlled || !x.AmountReliablyMeasurable)
                    throw new InvalidOperationException("IPSAS 47 non-exchange resource recognition requires control of a measurable resource.");
                if (x.IsBindingArrangement && !x.RecipientHasEnforceableObligations)
                    throw new InvalidOperationException("A binding arrangement must identify enforceable recipient obligations before applying the binding-arrangement revenue model.");
                if (x.IsBindingArrangement &&
                    string.IsNullOrWhiteSpace(x.RecipientObligationProgressEvidenceReference))
                    throw new InvalidOperationException("IPSAS 47 binding-arrangement revenue requires evidence of recipient performance against enforceable obligations.");
                if (!x.IsBindingArrangement &&
                    (!x.RecipientPresentObligationAmount.HasValue ||
                     x.RecipientPresentObligationAmount.Value < 0m ||
                     x.RecipientPresentObligationAmount.Value > x.AwardAmount ||
                     (x.RecipientPresentObligationAmount.Value > 0m &&
                      string.IsNullOrWhiteSpace(x.RecipientPresentObligationEvidenceReference))))
                    throw new InvalidOperationException("IPSAS 47 non-binding resource recognition requires the amount and evidence of any present obligation arising from the transferred resource.");
                recognised = x.IsBindingArrangement
                    ? x.AwardAmount * x.RecipientObligationProgressPercent / 100m
                    : x.AwardAmount - (x.RecipientPresentObligationAmount ?? 0m);
                carrying = Math.Max(0, x.AwardAmount - recognised);
                basis = x.IsBindingArrangement
                    ? "IPSAS 47 binding-arrangement revenue is recognised as enforceable recipient obligations are satisfied; unsatisfied obligations remain a liability."
                    : "IPSAS 47 non-binding non-exchange resources are recognised when controlled and measurable, subject to any present obligation that requires liability recognition.";
                presentation = x.IsBindingArrangement ? "Non-exchange revenue and liability for unsatisfied obligations" : "Non-exchange revenue; disclose restrictions and any present obligations";
                }
            }
            else if (role == "provider")
            {
                if (!x.IsBindingArrangement && x.RecipientHasEnforceableObligations)
                    throw new InvalidOperationException("Provider-side enforceable recipient obligations require a binding-arrangement assessment.");
                if (x.IsBindingArrangement && !x.RecipientHasEnforceableObligations)
                    throw new InvalidOperationException("IPSAS 48 binding-arrangement transfer requires enforceable recipient obligations.");
                if (x.IsBindingArrangement && string.IsNullOrWhiteSpace(x.RecipientObligationProgressEvidenceReference))
                    throw new InvalidOperationException("IPSAS 48 transfer expense requires independently evidenced recipient performance against enforceable obligations.");
                if (!x.IsBindingArrangement &&
                    (!x.ProviderHasPresentObligation ||
                     string.IsNullOrWhiteSpace(x.ProviderPresentObligationEvidenceReference) ||
                     x.ProviderTransferObligationAmount <= 0m))
                    throw new InvalidOperationException("IPSAS 48 non-binding transfers require evidence of the provider's present obligation and the amount of the transfer obligation.");
                if ((x.ProviderTransferOpeningPrepayment > 0m || x.ProviderTransferOpeningPayable > 0m) &&
                    string.IsNullOrWhiteSpace(x.ProviderTransferOpeningBalanceEvidenceReference))
                    throw new InvalidOperationException("Opening transfer prepayments/payables require a reconciled prior-period GL balance and evidence.");
                if (x.ProviderTransferExpenseRecognisedPriorPeriods > 0m &&
                    string.IsNullOrWhiteSpace(x.ProviderTransferPriorExpenseEvidenceReference))
                    throw new InvalidOperationException("Prior-period provider transfer expense must reconcile to posted GL expense history.");
                var cumulativeExpense = x.IsBindingArrangement
                    ? x.AwardAmount * x.RecipientObligationProgressPercent / 100m
                    : x.ProviderTransferObligationAmount;
                if (x.ProviderTransferExpenseRecognisedPriorPeriods > cumulativeExpense ||
                    x.RepaymentAmount > cumulativeExpense ||
                    x.RepaymentAmount > x.ProviderTransferCashDisbursedPriorPeriods + x.CashReceived ||
                    x.ProviderTransferCashDisbursedPriorPeriods > 0m &&
                    string.IsNullOrWhiteSpace(x.ProviderTransferPriorDisbursementEvidenceReference))
                    throw new InvalidOperationException("Prior-period transfer expense and repayment must reconcile to cumulative earned obligations and evidenced current/prior cash disbursements.");
                recognised = cumulativeExpense - x.RepaymentAmount -
                    x.ProviderTransferExpenseRecognisedPriorPeriods;
                var closingProviderNetPosition = x.ProviderTransferOpeningPrepayment -
                    x.ProviderTransferOpeningPayable + x.CashReceived - x.RepaymentAmount - recognised;
                if (closingProviderNetPosition > 0m &&
                    (!x.ProviderAdvanceRecoverable || string.IsNullOrWhiteSpace(x.ProviderAdvanceRecoveryEvidenceReference)))
                    throw new InvalidOperationException("A provider transfer advance can be recognised as an asset only where the provider has an evidenced enforceable right to recover or apply the advance against future recipient performance.");
                carrying = closingProviderNetPosition;
                presentation = closingProviderNetPosition > 0m
                    ? "Transfer prepayment/advance asset supported by an enforceable recovery right"
                    : closingProviderNetPosition < 0m
                        ? "Accrued transfer expense payable to the recipient"
                        : "No closing transfer prepayment or payable";
                basis = x.IsBindingArrangement
                    ? "IPSAS 48 binding-arrangement transfer expense is recognised as enforceable recipient obligations are satisfied; opening payable/prepayment, current disbursements and current-period expense reconcile to the closing transfer balance."
                    : "IPSAS 48 non-binding transfer expense is recognised when the provider has a present obligation; opening payable/prepayment, current disbursements and current-period expense reconcile to the closing transfer balance.";
            }
            else throw new InvalidOperationException("IPSAS transfer role must be recipient or provider.");
        }
        else throw new InvalidOperationException("No grant treatment is registered for this framework.");

        var complete = exceptions.Count == 0;
        var disclosure = new
        {
            standard = rule.StandardReference, edition = rule.StandardEdition, role, nature,
            award = x.AwardAmount, currency = x.Currency, cashReceived = x.CashReceived,
            grantCashMovementEvidenceReference = x.GrantCashMovementEvidenceReference, x.CashMovementReconciledToGl,
            x.GrantReceivableRecognisedThisPeriod, x.GrantReceivableEvidenceReference, x.GrantReceivableReconciledToArGl,
            conditions = new { x.ReasonableAssuranceOfReceipt, x.ConditionsSatisfied, x.HasSubstantiveBarrier,
                x.HasRightOfReturnOrRelease, x.IsBindingArrangement, x.RecipientHasEnforceableObligations,
                x.RecipientObligationProgressPercent, x.RecipientObligationProgressEvidenceReference,
                x.RecipientPresentObligationAmount, x.RecipientPresentObligationEvidenceReference,
                x.ProviderHasPresentObligation, x.ProviderPresentObligationEvidenceReference,
                x.ProviderTransferObligationAmount, x.DonorRestrictionOnly },
            measurement = new { recognised, deferredOrPrepaidBalance = carrying, x.EligibleCostsIncurred,
                x.RelatedExpenseRecognised, x.AssetCost, x.AssetUsefulLifeMonths, x.AssetElapsedMonths, x.AssetMonthsThisPeriod,
                x.AssetGrantPresentation, x.AssetDepreciationThisPeriod, x.DeferredIncomeOpening,
                x.GrantRepayable, x.RepaymentConditionBreach, x.RepaymentAmount, x.GrantRepaymentEvidenceReference,
                x.ProviderTransferExpenseRecognisedPriorPeriods, x.ProviderTransferOpeningPrepayment,
                x.ProviderTransferOpeningPayable, x.ProviderTransferOpeningBalanceEvidenceReference,
                x.ProviderAdvanceRecoverable, x.ProviderAdvanceRecoveryEvidenceReference,
                x.GrantPreviouslyRecognisedAmount, x.GrantRelatedAssetCarryingAmountBeforeRepayment,
                x.GrantRelatedAccumulatedDepreciation, x.GrantRepaymentAssetDepreciationEvidenceReference,
                x.ProviderTransferCashDisbursedPriorPeriods, x.ProviderTransferPriorDisbursementEvidenceReference,
                x.GrantPreviouslyRecognisedEvidenceReference, x.GrantPreviouslyRecognisedReconciledToGl,
                x.ProviderTransferPriorExpenseEvidenceReference },
            recognitionBasis = basis, presentation, exceptions
        };
        return Result(rule, date, recognised != 0, recognised, carrying, 0, 0, 0, complete, presentation, disclosure, exceptions);
    }

    private static FrameworkAdvancedAccountingResult ExecuteAsc832BusinessGrant(
        FrameworkAccountingPolicyRule rule, DateTime date, GrantAccountingInput x)
    {
        if (rule.ExecutableTreatmentCode != "us-gaap.grants.asc832.business-entity" || x.IsNotForProfitEntity ||
            !string.Equals(x.Role, "recipient", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("ASC 832 is available only to business-entity recipients; not-for-profit contributions remain under ASC 958-605.");
        if (x.GrantAnnualReportingPeriodStart == default)
            throw new InvalidOperationException("ASC 832 execution requires the reporting-period start date to test the effective date.");
        if (x.GovernmentGrantScope is not ("government-grant" or "forgivable-loan") ||
            string.IsNullOrWhiteSpace(x.GovernmentGrantScopeEvidenceReference) ||
            x.GovernmentGrantScope == "forgivable-loan" && string.IsNullOrWhiteSpace(x.ForgivableLoanEvidenceReference))
            throw new InvalidOperationException("ASC 832 applies to evidenced government grants and forgivable loans when forgiveness is probable; exclude income-tax items, below-market loan benefits, guarantees and exchange transactions.");
        var effectivePeriodStart = x.IsPublicBusinessEntity
            ? new DateTime(2028, 12, 16)
            : new DateTime(2029, 12, 16);
        if (x.GrantAnnualReportingPeriodStart.Date < effectivePeriodStart.Date &&
            (!x.Asc832EarlyAdoptionApproved || !x.FinancialStatementsNotYetIssued ||
             string.IsNullOrWhiteSpace(x.Asc832EarlyAdoptionEvidenceReference)))
            throw new InvalidOperationException("ASC 832 is not yet mandatory for this entity's reporting period; early adoption requires approval, evidence and financial statements not yet issued or made available for issuance.");
        if (x.Asc832EarlyAdoptionApproved &&
            (!x.FinancialStatementsNotYetIssued || string.IsNullOrWhiteSpace(x.Asc832EarlyAdoptionEvidenceReference)))
            throw new InvalidOperationException("ASC 832 early adoption requires evidence that the financial statements have not yet been issued or made available for issuance.");
        if (x.Asc832TransitionMethod is not ("modified-prospective" or "modified-retrospective" or "retrospective") ||
            string.IsNullOrWhiteSpace(x.Asc832TransitionEvidenceReference))
            throw new InvalidOperationException("ASC 832 adoption requires an approved modified-prospective, modified-retrospective or retrospective transition method with supporting evidence.");
        if (x.Asc832TransitionMethod != "modified-prospective" &&
            (!x.Asc832TransitionReconciliationComplete ||
             string.IsNullOrWhiteSpace(x.Asc832TransitionAdjustmentEvidenceReference)))
            throw new InvalidOperationException("Modified-retrospective and retrospective ASC 832 adoption require reconciled comparative and opening-retained-earnings adjustment evidence.");
        if (x.AwardAmount <= 0m || x.CashReceived < 0m || x.CashReceived > x.AwardAmount ||
            x.GrantReceivableRecognisedThisPeriod < 0m || x.GrantReceivableRecognisedThisPeriod > x.AwardAmount ||
            x.CashReceived + x.GrantReceivableRecognisedThisPeriod > x.AwardAmount ||
            x.DeferredIncomeOpening < 0m || x.DeferredIncomeOpening > x.AwardAmount ||
            x.RepaymentAmount < 0m || x.RepaymentAmount > x.AwardAmount ||
            x.PastEligibleCostsRecognised < 0m || x.GrantRelatedAssetCostsIncurredThisPeriod < 0m ||
            string.IsNullOrWhiteSpace(x.GrantProbabilityAssessmentEvidenceReference) ||
            string.IsNullOrWhiteSpace(x.Asc832ProbableComplianceEvidenceReference) ||
            string.IsNullOrWhiteSpace(x.Asc832ProbableReceiptEvidenceReference) ||
            (x.GrantReceivableRecognisedThisPeriod > 0m && !x.GrantReceivableReconciledToArGl))
            throw new InvalidOperationException("ASC 832 grant values, probability assessment, eligible cost evidence and receivable reconciliation are incomplete or invalid.");
        if (x.GrantNature is not ("asset" or "income"))
            throw new InvalidOperationException("ASC 832 grant nature must be asset or income.");
        if (x.TangibleNonmonetaryAssetGrant && x.GrantNature != "asset")
            throw new InvalidOperationException("ASC 832 tangible nonmonetary asset grants must be classified as asset-related grants.");
        if (x.GrantIncomePresentation is not ("other-income" or "offset-expense"))
            throw new InvalidOperationException("ASC 832 income-related grant presentation must be other-income or offset-expense.");
        var award = x.TangibleNonmonetaryAssetGrant
            ? x.TangibleNonmonetaryAssetFairValue ?? 0m
            : x.AwardAmount;
        if (x.TangibleNonmonetaryAssetGrant &&
            (award <= 0m || string.IsNullOrWhiteSpace(x.TangibleNonmonetaryAssetFairValueEvidenceReference) ||
             Math.Round(award, 2, MidpointRounding.AwayFromZero) != Math.Round(x.AwardAmount, 2, MidpointRounding.AwayFromZero)))
            throw new InvalidOperationException("A tangible nonmonetary government grant requires fair-value evidence and a grant amount reconciled to that fair value; disclose fair value even under cost accumulation.");
        if (x.CashReceived > 0m &&
            (string.IsNullOrWhiteSpace(x.GrantCashMovementEvidenceReference) || !x.CashMovementReconciledToGl))
            throw new InvalidOperationException("ASC 832 cash receipts require a posted cash/GL reconciliation reference.");
        if (x.GrantReceivableRecognisedThisPeriod > 0m &&
            (string.IsNullOrWhiteSpace(x.GrantReceivableEvidenceReference) ||
             !x.Asc832ProbableComplianceWithConditions || !x.Asc832ProbableGrantReceipt))
            throw new InvalidOperationException("An ASC 832 grant receivable requires evidence that both grant receipt and compliance are probable.");
        if (x.RepaymentAmount > 0m &&
            (!x.GrantRepayable || !x.RepaymentConditionBreach ||
             string.IsNullOrWhiteSpace(x.GrantRepaymentEvidenceReference) || !x.GrantRepaymentReconciledToGl))
            throw new InvalidOperationException("ASC 832 repayment requires an evidenced breach/repayment demand and posted GL reconciliation.");
        if (x.GrantPreviouslyRecognisedAmount > 0m &&
            (string.IsNullOrWhiteSpace(x.GrantPreviouslyRecognisedEvidenceReference) ||
             !x.GrantPreviouslyRecognisedReconciledToGl))
            throw new InvalidOperationException("Previously recognised grant benefits used in an ASC 832 repayment must reconcile to posted GL history.");

        decimal recognised = 0m, carrying = 0m, cashAdvanceLiability = 0m;
        string presentation, basis;
        var exceptions = new List<string>();
        if (x.RepaymentConditionBreach && x.GrantRepayable)
        {
            if (x.GrantNature == "asset" && x.AssetGrantPresentation == "cost-accumulation")
            {
                if (!x.GrantRelatedAssetCarryingAmountBeforeRepayment.HasValue ||
                    !x.GrantRelatedAccumulatedDepreciation.HasValue ||
                    x.AssetUsefulLifeMonths <= 0 || x.AssetElapsedMonths < 0 ||
                    x.AssetElapsedMonths > x.AssetUsefulLifeMonths ||
                    string.IsNullOrWhiteSpace(x.GrantRepaymentAssetDepreciationEvidenceReference))
                    throw new InvalidOperationException("ASC 832 cost-accumulation grant repayment requires the pre-repayment asset carrying amount, cumulative additional depreciation and a reconciled depreciation schedule.");
                var expectedCatchUpDepreciation = Math.Round(x.RepaymentAmount *
                    x.AssetElapsedMonths / x.AssetUsefulLifeMonths, 2, MidpointRounding.AwayFromZero);
                if (Math.Round(x.GrantRelatedAccumulatedDepreciation.Value, 2, MidpointRounding.AwayFromZero) != expectedCatchUpDepreciation)
                    throw new InvalidOperationException("ASC 832 repayment depreciation catch-up does not reconcile to the grant amount and elapsed asset life.");
                recognised = -x.GrantRelatedAccumulatedDepreciation.Value;
                carrying = x.GrantRelatedAssetCarryingAmountBeforeRepayment.Value + x.RepaymentAmount -
                    x.GrantRelatedAccumulatedDepreciation.Value - x.AssetDepreciationThisPeriod;
                if (carrying < 0m)
                    throw new InvalidOperationException("ASC 832 asset carrying amount cannot be negative after grant repayment and depreciation catch-up.");
                presentation = "Asset cost reinstatement and cumulative depreciation catch-up";
                basis = "ASC 832 repayment of a cost-accumulation asset grant increases the asset carrying amount and recognises the cumulative depreciation that would have been recognised without the grant.";
            }
            else
            {
                var availableDeferred = x.DeferredIncomeOpening + x.CashReceived + x.GrantReceivableRecognisedThisPeriod;
                var deferredReduction = Math.Min(x.RepaymentAmount, availableDeferred);
                var immediateExpense = x.RepaymentAmount - deferredReduction;
                if (immediateExpense > x.GrantPreviouslyRecognisedAmount)
                    throw new InvalidOperationException("ASC 832 grant repayment exceeds deferred income and the previously recognised grant benefit.");
                recognised = -immediateExpense;
                carrying = availableDeferred - deferredReduction;
                presentation = carrying > 0m
                    ? "Reduced deferred income liability after grant repayment"
                    : "Immediate earnings expense for repayment exceeding deferred income";
                basis = "ASC 832 repayment first reduces unamortised deferred income; any excess is recognised immediately in earnings.";
            }
        }
        else if (!x.Asc832ProbableComplianceWithConditions || !x.Asc832ProbableGrantReceipt)
        {
            if (x.GrantReceivableRecognisedThisPeriod > 0m)
                throw new InvalidOperationException("An ASC 832 grant receivable cannot be recognised unless both compliance with conditions and grant receipt are probable.");
            recognised = 0m;
            carrying = x.DeferredIncomeOpening + x.CashReceived;
            presentation = "Refundable advance liability pending probable grant receipt and compliance";
            basis = "No ASC 832 grant asset, income or receivable is recognised until receipt and compliance are probable and the related asset/income cost-recognition condition is met.";
        }
        else if (x.GrantNature == "asset")
        {
            var zeroCostNonmonetaryAccumulation = x.TangibleNonmonetaryAssetGrant &&
                x.AssetGrantPresentation == "cost-accumulation" && x.AssetCost == 0m;
            if ((!zeroCostNonmonetaryAccumulation && x.AssetCost <= 0m) ||
                x.AssetUsefulLifeMonths < 0 || x.GrantRelatedAssetCostsIncurredThisPeriod > x.AssetCost ||
                x.GrantRelatedAssetCostsIncurredThisPeriod > 0m &&
                string.IsNullOrWhiteSpace(x.GrantRelatedAssetCostEvidenceReference))
                throw new InvalidOperationException("ASC 832 asset grants require the related asset cost, current-period eligible asset costs and source evidence.");
            if (x.TangibleNonmonetaryAssetGrant && x.AssetGrantPresentation == "cost-accumulation" &&
                string.IsNullOrWhiteSpace(x.AssetCostEvidenceReference))
                throw new InvalidOperationException("A tangible nonmonetary asset grant under cost accumulation requires evidence of the entity's cost basis.");
            var assetGrantRecognisedThisPeriod = x.AssetCost > 0m
                ? Math.Min(award, Math.Round(award * x.GrantRelatedAssetCostsIncurredThisPeriod / x.AssetCost, 2, MidpointRounding.AwayFromZero))
                : 0m;
            if (!x.TangibleNonmonetaryAssetGrant &&
                x.CashReceived + x.GrantReceivableRecognisedThisPeriod < assetGrantRecognisedThisPeriod)
                throw new InvalidOperationException("ASC 832 asset grant recognition must reconcile to cash received and/or a recognised grant receivable as related asset costs are incurred.");
            if (x.GrantReceivableRecognisedThisPeriod > Math.Max(0m, assetGrantRecognisedThisPeriod - Math.Min(x.CashReceived, assetGrantRecognisedThisPeriod)))
                throw new InvalidOperationException("ASC 832 grant receivables cannot duplicate cash already received or exceed the earned grant amount.");
            if (x.AssetGrantPresentation == "deferred-income")
            {
                var availableDeferred = x.DeferredIncomeOpening + assetGrantRecognisedThisPeriod;
                cashAdvanceLiability = Math.Max(0m, x.CashReceived - assetGrantRecognisedThisPeriod);
                var currentRelease = x.AssetDepreciationThisPeriod > 0m && x.AssetCost > 0m
                    ? Math.Min(availableDeferred, Math.Round(x.AssetDepreciationThisPeriod * award / x.AssetCost, 2, MidpointRounding.AwayFromZero))
                    : Math.Min(availableDeferred, x.RelatedExpenseRecognised);
                recognised = Math.Min(availableDeferred, currentRelease);
                carrying = availableDeferred - recognised + cashAdvanceLiability;
                presentation = "Deferred income released to earnings as the related asset costs are expensed";
                basis = "ASC 832 recognises an asset-related grant on the balance sheet as related asset costs are incurred and releases deferred income systematically as the related depreciation or other expense is recognised.";
            }
            else if (x.AssetGrantPresentation == "cost-accumulation")
            {
                cashAdvanceLiability = Math.Max(0m, x.CashReceived - assetGrantRecognisedThisPeriod);
                recognised = 0m;
                carrying = x.AssetCost - assetGrantRecognisedThisPeriod - x.AssetDepreciationThisPeriod;
                presentation = "Asset carrying amount reduced under the cost-accumulation approach";
                basis = "ASC 832 reflects the grant in the asset cost basis; no separate grant income is recognised after the reduction, and depreciation is calculated on the reduced carrying amount.";
            }
            else throw new InvalidOperationException("ASC 832 asset-grant policy must be deferred-income or cost-accumulation.");
        }
        else
        {
            var available = x.DeferredIncomeOpening + x.CashReceived + x.GrantReceivableRecognisedThisPeriod;
            if (x.GrantCompensatesPastCostsOrImmediateSupport)
            {
                if (x.PastEligibleCostsRecognised <= 0m ||
                    string.IsNullOrWhiteSpace(x.PastEligibleCostsEvidenceReference))
                    throw new InvalidOperationException("ASC 832 immediate support or reimbursement of previously incurred costs requires the amount and evidence of those costs/support.");
                recognised = Math.Min(available, x.PastEligibleCostsRecognised);
            }
            else
            {
                recognised = Math.Min(available, Math.Min(x.EligibleCostsIncurred, x.RelatedExpenseRecognised));
            }
            carrying = available - recognised;
            presentation = x.GrantIncomePresentation == "offset-expense"
                ? "Grant income presented as a reduction of the related expense"
                : "Grant income presented separately in earnings";
            basis = x.GrantCompensatesPastCostsOrImmediateSupport
                ? "ASC 832 recognises grants compensating previously incurred expenses or providing immediate support with no future related costs in earnings when the grant recognition criteria are met."
                : "ASC 832 recognises income-related grants systematically and rationally over the periods in which the related expenses are recognised.";
        }
        var disclosure = new
        {
            standard = "ASC 832-10 (ASU 2025-10)", rule.StandardEdition,
            x.GrantAnnualReportingPeriodStart, effectivePeriodStart, x.IsPublicBusinessEntity,
            earlyAdoption = new { x.Asc832EarlyAdoptionApproved, x.FinancialStatementsNotYetIssued,
                x.Asc832EarlyAdoptionEvidenceReference },
            transition = new { x.Asc832TransitionMethod, x.Asc832TransitionEvidenceReference,
                x.Asc832TransitionReconciliationComplete, x.Asc832TransitionAdjustmentEvidenceReference },
            scope = new { x.GovernmentGrantScope, x.GovernmentGrantScopeEvidenceReference },
            probability = new
            {
                x.Asc832ProbableComplianceWithConditions, x.Asc832ProbableGrantReceipt,
                x.Asc832ProbableComplianceEvidenceReference, x.Asc832ProbableReceiptEvidenceReference,
                overallAssessmentEvidenceReference = x.GrantProbabilityAssessmentEvidenceReference,
                x.ForgivableLoanEvidenceReference
            },
            grant = new { awardAmount = award, x.TangibleNonmonetaryAssetGrant,
                x.TangibleNonmonetaryAssetFairValue, x.TangibleNonmonetaryAssetFairValueEvidenceReference,
                x.GrantNature, x.AssetGrantPresentation, x.GrantIncomePresentation },
            costs = new { x.EligibleCostsIncurred, x.RelatedExpenseRecognised,
                x.GrantRelatedAssetCostsIncurredThisPeriod, x.GrantRelatedAssetCostEvidenceReference,
                x.PastEligibleCostsRecognised, x.PastEligibleCostsEvidenceReference },
            repayment = new { x.RepaymentAmount, x.GrantRepaymentEvidenceReference,
                x.GrantRepaymentReconciledToGl, x.GrantPreviouslyRecognisedAmount,
                x.GrantPreviouslyRecognisedEvidenceReference },
            recognition = new { recognised, carrying, cashAdvanceLiability, x.CashReceived,
                x.GrantReceivableRecognisedThisPeriod, presentation, basis, exceptions }
        };
        return Result(rule, date, recognised != 0m, recognised, carrying, 0m, 0m, 0m,
            exceptions.Count == 0, presentation, disclosure, exceptions);
    }

    private static FrameworkAdvancedAccountingResult ExecuteForeignCurrency(
        FrameworkAccountingPolicyRule rule, DateTime date, FxAccountingInput x)
    {
        ValidateCurrency(x.Currency); ValidateCurrency(x.FunctionalCurrency); ValidateCurrency(x.PresentationCurrency);
        if (string.Equals(x.Currency, x.FunctionalCurrency, StringComparison.OrdinalIgnoreCase) ||
            x.TransactionDateRate <= 0 || x.ClosingRate <= 0 || x.OpeningRate <= 0 ||
            string.IsNullOrWhiteSpace(x.RateEvidenceReference))
            throw new InvalidOperationException("Foreign-currency accounting requires distinct transaction and functional currencies, positive applicable rates and source-rate evidence.");
        var item = x.ItemType.Trim().ToLowerInvariant();
        var framework = rule.FrameworkCode;
        if (framework == "US_GAAP" && !x.ExchangeabilityAssessmentComplete)
            throw new InvalidOperationException("ASC 830 translation requires a documented functional-currency and exchangeability assessment.");
        if (framework == "IFRS" && !x.ExchangeabilityAssessmentComplete)
            throw new InvalidOperationException("IAS 21 requires an exchangeability assessment; where exchangeability is lacking, an approved estimated spot-rate method and disclosures are required.");
        if (!x.ExchangeabilityAssessmentComplete && !x.RateEstimationMethodApproved)
            throw new InvalidOperationException("A lack-of-exchangeability rate cannot be used without an approved estimation method.");
        decimal amount, difference = 0, cta = 0, oci = 0;
        decimal? presentationAmount = null;
        decimal ownersCta = 0m, nciCta = 0m, reattributedToNci = 0m,
            reclassifiedCta = 0m, closingCtaMovement = 0m;
        string basis, presentation;
        if (item == "monetary")
        {
            amount = Math.Round(x.ForeignCurrencyAmount * x.ClosingRate, 2, MidpointRounding.AwayFromZero);
            difference = amount - x.FunctionalCarryingAmount;
            if (!string.Equals(x.PresentationCurrency, x.FunctionalCurrency, StringComparison.OrdinalIgnoreCase))
            {
                if (!x.PresentationClosingRate.HasValue || x.PresentationClosingRate.Value <= 0m || string.IsNullOrWhiteSpace(x.PresentationRateEvidenceReference))
                    throw new InvalidOperationException("Presentation translation of a monetary balance requires an evidenced reporting-date functional-to-presentation closing rate.");
                presentationAmount = Math.Round(amount * x.PresentationClosingRate.Value, 2, MidpointRounding.AwayFromZero);
            }
            if (x.IsNetInvestmentInForeignOperation && x.ConsolidatedStatements)
            {
                if (string.IsNullOrWhiteSpace(x.NetInvestmentMonetaryItemEvidenceReference))
                    throw new InvalidOperationException("OCI classification of a net-investment monetary item requires evidence that settlement is neither planned nor likely in the foreseeable future.");
                oci = difference;
                difference = 0m;
            }
            basis = "Foreign-currency monetary item is retranslated at the closing rate; exchange differences are recognised in profit or loss except for qualifying net-investment monetary items in consolidated financial statements, where the difference is recognised in OCI.";
            presentation = oci != 0m ? "Exchange difference on qualifying net-investment monetary item in OCI/foreign currency translation reserve" : "Monetary asset or liability at closing rate; exchange gain/loss in profit or loss";
        }
        else if (item == "non-monetary-historical-cost")
        {
            if (x.HistoricalRate <= 0m) throw new InvalidOperationException("Historical-cost measurement requires the transaction-date rate.");
            amount = Math.Round(x.ForeignCurrencyAmount * x.HistoricalRate, 2, MidpointRounding.AwayFromZero);
            if (!string.Equals(x.PresentationCurrency, x.FunctionalCurrency, StringComparison.OrdinalIgnoreCase))
            {
                if (!x.PresentationHistoricalRate.HasValue || x.PresentationHistoricalRate.Value <= 0m || string.IsNullOrWhiteSpace(x.PresentationRateEvidenceReference))
                    throw new InvalidOperationException("Historical-cost presentation translation requires the corresponding historical functional-to-presentation rate.");
                presentationAmount = Math.Round(amount * x.PresentationHistoricalRate.Value, 2, MidpointRounding.AwayFromZero);
            }
            basis = "Non-monetary item measured at historical cost retains the transaction-date exchange rate in functional currency; presentation translation uses the corresponding historical rate.";
            presentation = "Non-monetary asset/liability at historical transaction-date rate";
        }
        else if (item == "non-monetary-fair-value")
        {
            if (x.FairValueDateRate <= 0m) throw new InvalidOperationException("Fair-value measurement requires the rate at the valuation date.");
            amount = Math.Round(x.FairValueAtMeasurementDate * x.FairValueDateRate, 2, MidpointRounding.AwayFromZero);
            difference = amount - x.FunctionalCarryingAmount;
            if (!string.Equals(x.PresentationCurrency, x.FunctionalCurrency, StringComparison.OrdinalIgnoreCase))
            {
                if (!x.PresentationFairValueRate.HasValue || x.PresentationFairValueRate.Value <= 0m || string.IsNullOrWhiteSpace(x.PresentationRateEvidenceReference))
                    throw new InvalidOperationException("Fair-value presentation translation requires the corresponding valuation-date functional-to-presentation rate.");
                presentationAmount = Math.Round(amount * x.PresentationFairValueRate.Value, 2, MidpointRounding.AwayFromZero);
            }
            if (x.UnderlyingFairValueGainRecognisedInOci) { oci = difference; difference = 0m; }
            basis = "Non-monetary item measured at fair value uses the exchange rate at the date fair value was measured; the exchange component follows the underlying fair-value gain or loss presentation.";
            presentation = oci != 0m ? "Fair-value exchange component recognised in OCI with the underlying valuation" : "Fair-value-measured non-monetary item at valuation-date exchange rate";
        }
        else if (item == "foreign-operation")
        {
            if (!x.IsForeignOperation)
                throw new InvalidOperationException("Foreign-operation translation requires a verified foreign-operation scope.");
            if (x.NciAttributionPercentage is < 0m or > 100m ||
                string.IsNullOrWhiteSpace(x.ForeignOperationTranslationEvidenceReference) ||
                string.IsNullOrWhiteSpace(x.ForeignOperationOpeningNetAssetsEvidenceReference) ||
                string.IsNullOrWhiteSpace(x.ForeignOperationClosingNetAssetsEvidenceReference) ||
                string.IsNullOrWhiteSpace(x.ForeignOperationIncomeExpenseEvidenceReference) ||
                string.IsNullOrWhiteSpace(x.ForeignOperationOwnerTransactionsEvidenceReference) ||
                (x.DisposalPercentage.HasValue &&
                    (x.DisposalPercentage.Value <= 0m || x.DisposalPercentage.Value > 100m ||
                     string.IsNullOrWhiteSpace(x.DisposalEvidenceReference))) ||
                (!x.DisposalPercentage.HasValue && x.ControlLostOnDisposal) ||
                (x.ControlLostOnDisposal && x.DisposalPercentage != 100m) ||
                (!x.IsSubsidiaryForeignOperation && x.NciAttributionPercentage > 0m))
                throw new InvalidOperationException("Foreign-operation translation requires independently evidenced opening/closing net assets, transaction-rate income/expenses, owner transactions, valid NCI attribution and supported disposal controls.");
            var presentationRateRequired = !string.Equals(x.PresentationCurrency, x.FunctionalCurrency, StringComparison.OrdinalIgnoreCase);
            if (presentationRateRequired &&
                (!x.PresentationOpeningRate.HasValue || x.PresentationOpeningRate.Value <= 0m ||
                 !x.PresentationClosingRate.HasValue || x.PresentationClosingRate.Value <= 0m ||
                 string.IsNullOrWhiteSpace(x.PresentationRateEvidenceReference)))
                throw new InvalidOperationException("Foreign-operation translation requires separately evidenced opening and closing functional-to-presentation rates.");
            var openingRate = presentationRateRequired ? x.PresentationOpeningRate!.Value : x.OpeningRate;
            var closingRate = presentationRateRequired ? x.PresentationClosingRate!.Value : x.ClosingRate;
            var closingTranslated = x.ClosingNetAssetsFunctional * closingRate;
            var openingTranslated = x.OpeningNetAssetsFunctional * openingRate;
            var ctaMovement = Math.Round(closingTranslated - openingTranslated -
                x.IncomeExpenseAtTransactionRates - x.OwnerTransactionsAtTransactionRates,
                2, MidpointRounding.AwayFromZero);
            presentationAmount = closingTranslated;
            var closingCtaBeforeDisposal = x.OpeningCta + ctaMovement;
            nciCta = Math.Round(closingCtaBeforeDisposal * x.NciAttributionPercentage / 100m, 2, MidpointRounding.AwayFromZero);
            ownersCta = closingCtaBeforeDisposal - nciCta;
            if (x.DisposalPercentage.HasValue)
            {
                var disposalShare = Math.Round(ownersCta * x.DisposalPercentage.Value / 100m, 2, MidpointRounding.AwayFromZero);
                if (x.IsSubsidiaryForeignOperation && !x.ControlLostOnDisposal)
                {
                    reattributedToNci = disposalShare;
                    ownersCta -= disposalShare;
                    nciCta += disposalShare;
                }
                else
                {
                    reclassifiedCta = disposalShare;
                    ownersCta -= disposalShare;
                }
            }
            cta = x.ControlLostOnDisposal ? 0m : ownersCta + nciCta;
            closingCtaMovement = cta - x.OpeningCta;
            difference = ctaMovement;
            amount = Math.Round(closingTranslated, 2, MidpointRounding.AwayFromZero);
            basis = "Foreign-operation assets and liabilities are translated at closing rates and income/expenses at transaction-date rates; the resulting CTA is allocated to owners and NCI, reattributed on a subsidiary disposal without loss of control, or reclassified to profit or loss on disposal/loss of control.";
            presentation = x.ControlLostOnDisposal
                ? "Foreign operation disposed; parent-attributable cumulative CTA reclassified to profit or loss and NCI reserve derecognised"
                : "Foreign-operation translation reserve in OCI/equity";
        }
        else throw new InvalidOperationException("Foreign-currency item type is unsupported; choose monetary, non-monetary-historical-cost, non-monetary-fair-value or foreign-operation.");
        var disclosure = new
        {
            standard = rule.StandardReference, edition = rule.StandardEdition, item,
            currencies = new { x.Currency, x.FunctionalCurrency, x.PresentationCurrency },
            rates = new { x.TransactionDateRate, x.ClosingRate, x.OpeningRate, x.HistoricalRate, x.FairValueDateRate,
                x.PresentationOpeningRate, x.PresentationClosingRate,
                evidence = x.RateEvidenceReference, x.ExchangeabilityAssessmentComplete, x.RateEstimationMethodApproved },
            foreignCurrencyAmount = x.ForeignCurrencyAmount, functionalCarryingAmount = x.FunctionalCarryingAmount,
            translatedAmount = amount, presentationCurrencyAmount = presentationAmount,
            presentationRateEvidenceReference = x.PresentationRateEvidenceReference, exchangeDifference = difference, cta,
            foreignOperation = item == "foreign-operation" ? new
            {
                x.ForeignOperationTranslationEvidenceReference,
                x.ForeignOperationOpeningNetAssetsEvidenceReference,
                x.ForeignOperationClosingNetAssetsEvidenceReference,
                x.ForeignOperationIncomeExpenseEvidenceReference,
                x.ForeignOperationOwnerTransactionsEvidenceReference,
                x.NciAttributionPercentage, ownersCta, nciCta, reattributedToNci, reclassifiedCta,
                closingCtaMovement, x.DisposalPercentage, x.ControlLostOnDisposal, x.DisposalEvidenceReference
            } : null,
            recognitionBasis = basis, presentation
        };
        return Result(rule, date, true,
            item == "foreign-operation" ? reclassifiedCta : difference,
            presentationAmount ?? amount, item == "foreign-operation" ? cta : 0m,
            item == "foreign-operation" ? difference - reclassifiedCta : oci, difference, true, presentation, disclosure, []);
    }

    private static FrameworkAdvancedAccountingResult ExecuteHyperinflation(
        FrameworkAccountingPolicyRule rule, DateTime date, HyperinflationAccountingInput x)
    {
        ValidateCurrency(x.FunctionalCurrency);
        if (x.PeriodStart == default || x.PeriodStart.Date > date.Date ||
            !x.CompleteRemeasurementSchedule || string.IsNullOrWhiteSpace(x.SourceFingerprint) ||
            !x.StatementTotalsReconciled || string.IsNullOrWhiteSpace(x.StatementReconciliationEvidenceReference))
            throw new InvalidOperationException("Hyperinflation accounting requires a complete period-specific remeasurement schedule, source fingerprint and independently evidenced statement-total reconciliation.");
        if (rule.FrameworkCode != "US_GAAP" &&
            (!x.ComparativeInformationRestated || x.ComparativePeriodStart == default ||
             x.ComparativePeriodEnd == default || x.ComparativePeriodStart.Date > x.ComparativePeriodEnd.Date ||
             x.ComparativePeriodEnd.Date >= x.PeriodStart.Date ||
             x.ComparativeRestatementItems is null || x.ComparativeRestatementItems.Count == 0 ||
             string.IsNullOrWhiteSpace(x.ComparativeSourceFingerprint)))
            throw new InvalidOperationException("IAS 29/IPSAS 10 comparative financial information requires its own prior-period dated item schedule and must be restated into the current reporting-date measuring unit.");
        if (!x.EconomyAssessmentApproved || !x.FunctionalCurrencyIsHyperinflationary ||
            string.IsNullOrWhiteSpace(x.EconomyAssessmentEvidenceReference) ||
            !x.ThreeYearCumulativeInflationRate.HasValue || x.ThreeYearCumulativeInflationRate.Value < 0m ||
            (!x.PricesAndWagesIndexLinked && !x.PublicPreferenceForStableCurrency &&
             x.ThreeYearCumulativeInflationRate.Value < 1m))
            throw new InvalidOperationException("Hyperinflation accounting requires an approved, evidenced economy assessment with cumulative three-year inflation and documented price/wage index-linkage or stable-currency preference indicators.");
        if (rule.FrameworkCode == "US_GAAP" && x.ThreeYearCumulativeInflationRate.Value < 1m)
            throw new InvalidOperationException("ASC 830 highly-inflationary classification requires cumulative three-year inflation of approximately 100 percent or more; the economy assessment must be supported by current authoritative data.");

        if (rule.FrameworkCode == "US_GAAP")
        {
            ValidateCurrency(x.ReportingCurrency);
            if (string.Equals(x.FunctionalCurrency, x.ReportingCurrency, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("ASC 830 highly-inflationary remeasurement requires the local currency to be distinct from the reporting currency.");
            var items = x.UsGaapRemeasurementItems ?? Array.Empty<HighInflationRemeasurementItem>();
            if (items.Count == 0 || items.Any(i => string.IsNullOrWhiteSpace(i.AccountCode) ||
                string.IsNullOrWhiteSpace(i.RateEvidenceReference) ||
                i.ItemType is not ("monetary" or "non-monetary-historical-cost" or "income-statement") ||
                i.RateDate == default || i.RateDate.Date > date.Date ||
                i.ItemType == "monetary" && i.RateDate.Date != date.Date ||
                i.ItemType == "income-statement" && (i.RateDate.Date < x.PeriodStart.Date || i.RateDate.Date > date.Date) ||
                i.ItemType == "monetary" && (!i.PriorReportingCurrencyCarryingAmount.HasValue || i.ClosingRate <= 0m) ||
                i.ItemType == "non-monetary-historical-cost" && i.HistoricalRate <= 0m ||
                i.ItemType == "income-statement" && i.TransactionRate <= 0m))
                throw new InvalidOperationException("ASC 830 highly-inflationary remeasurement requires a complete item schedule, current rates for monetary items, historical rates for non-monetary items, transaction/average rates for income and expenses, and prior translated carrying amounts for monetary items.");
            if (items.GroupBy(i => i.AccountCode, StringComparer.Ordinal).Any(group => group.Count() > 1))
                throw new InvalidOperationException("ASC 830 remeasurement schedule contains duplicate account codes.");
            var translated = new List<object>();
            decimal totalTranslated = 0m, balanceSheetTotal = 0m, usMonetaryGainLoss = 0m;
            foreach (var item in items)
            {
                var rate = item.ItemType switch
                {
                    "monetary" => item.ClosingRate,
                    "non-monetary-historical-cost" => item.HistoricalRate,
                    "income-statement" => item.TransactionRate,
                    _ => throw new InvalidOperationException("Unsupported ASC 830 item type.")
                };
                var amount = Math.Round(item.LocalCurrencyAmount * rate, 2, MidpointRounding.AwayFromZero);
                if (item.ItemType == "monetary")
                    usMonetaryGainLoss += amount - item.PriorReportingCurrencyCarryingAmount!.Value;
                totalTranslated += amount;
                if (item.ItemType != "income-statement") balanceSheetTotal += amount;
                translated.Add(new { item.AccountCode, item.ItemType, item.LocalCurrencyAmount, rate,
                    item.RateDate, item.RateEvidenceReference, translatedAmount = amount, item.PriorReportingCurrencyCarryingAmount });
            }
            usMonetaryGainLoss = Math.Round(usMonetaryGainLoss, 2, MidpointRounding.AwayFromZero);
            var usDisclosure = new
            {
                standard = "ASC 830-10-45", x.ThreeYearCumulativeInflationRate,
                x.PricesAndWagesIndexLinked, x.PublicPreferenceForStableCurrency, x.EconomyAssessmentEvidenceReference,
                x.PeriodStart, x.CompleteRemeasurementSchedule, x.StatementTotalsReconciled,
                x.StatementReconciliationEvidenceReference, x.SourceFingerprint,
                functionalCurrencyTreatment = "reporting-currency-as-functional-currency",
                x.FunctionalCurrency, x.ReportingCurrency, remeasurement = translated,
                totalTranslatedBalanceAndActivity = totalTranslated,
                netMonetaryRemeasurementGainLoss = usMonetaryGainLoss,
                recognitionBasis = "For a foreign entity in a highly inflationary economy, the reporting currency is used as the functional currency. Monetary assets and liabilities use current exchange rates; non-monetary balances use historical rates; income and expenses use transaction-date rates or valid averages. Remeasurement gains and losses are recognised in income."
            };
            return Result(rule, date, true, usMonetaryGainLoss, balanceSheetTotal, 0, 0, usMonetaryGainLoss,
                true, "ASC 830 reporting-currency remeasurement; monetary remeasurement gain/loss in earnings",
                usDisclosure, []);
        }

        if (x.IndexPoints.Count < 2 ||
            string.IsNullOrWhiteSpace(x.IndexSourceReference) ||
            string.IsNullOrWhiteSpace(x.OpeningNetMonetaryPositionEvidenceReference) ||
            x.Exposures.Any(exposure => exposure.ExposureDate.Date < x.PeriodStart.Date ||
                exposure.ExposureDate.Date > date.Date || string.IsNullOrWhiteSpace(exposure.EvidenceReference)) ||
            x.Exposures.GroupBy(exposure => exposure.EvidenceReference, StringComparer.Ordinal)
                .Any(group => group.Count() > 1))
            throw new InvalidOperationException("IAS 29/IPSAS 10 restatement requires a supported opening net monetary position, dated movement schedule, general price-index history and authoritative source evidence.");
        var endIndex = x.IndexPoints.Where(p => p.Date.Date <= date.Date).OrderByDescending(p => p.Date).FirstOrDefault()
            ?? throw new InvalidOperationException("No general price index exists on or before the reporting date.");
        if (endIndex.Index <= 0 || x.IndexPoints.Any(point => point.Index <= 0 || point.Date.Date > date.Date) ||
            x.IndexPoints.GroupBy(point => point.Date.Date).Any(group => group.Count() > 1))
            throw new InvalidOperationException("General price-index points must be positive, unique by date and no later than the reporting date.");
        decimal RestatementIndex(DateTime sourceDate)
        {
            var point = x.IndexPoints.Where(p => p.Date.Date <= sourceDate.Date).OrderByDescending(p => p.Date).FirstOrDefault()
                ?? throw new InvalidOperationException($"No index point is available on or before {sourceDate:yyyy-MM-dd}.");
            if (point.Index <= 0 || sourceDate.Date > date.Date)
                throw new InvalidOperationException("Index point is invalid or post-dates the reporting period.");
            return endIndex.Index / point.Index;
        }
        var itemsToRestate = x.RestatementItems ?? Array.Empty<HyperinflationRestatementItem>();
        if (itemsToRestate.Count == 0 || itemsToRestate.Any(i => string.IsNullOrWhiteSpace(i.AccountCode) ||
            i.MeasurementDate == default || i.MeasurementDate.Date > date.Date ||
            string.IsNullOrWhiteSpace(i.EvidenceReference) ||
            i.ItemType is not ("non-monetary" or "current-cost" or "equity" or "income-expense" or "monetary")))
            throw new InvalidOperationException("IAS 29/IPSAS 10 restatement items require account codes, valid dates, non-negative amounts and supported monetary, non-monetary, equity or income-expense classifications.");
        if (itemsToRestate.GroupBy(i => i.AccountCode, StringComparer.Ordinal).Any(g => g.Count() > 1))
            throw new InvalidOperationException("A hyperinflation restatement schedule cannot contain duplicate account codes.");
        if (x.HistoricalCostAmount < 0m ||
            x.HistoricalCostAmount > 0m &&
            (x.HistoricalCostDate == default ||
             !itemsToRestate.Any(item => item.ItemType == "non-monetary" &&
                 item.MeasurementDate.Date == x.HistoricalCostDate.Date &&
                 Math.Round(item.Amount, 2, MidpointRounding.AwayFromZero) ==
                 Math.Round(x.HistoricalCostAmount, 2, MidpointRounding.AwayFromZero))))
            throw new InvalidOperationException("The historical-cost control amount and date must reconcile to an evidenced non-monetary item in the complete hyperinflation restatement schedule.");
        var restatedItems = itemsToRestate.Select(item => new
        {
            item.AccountCode, item.ItemType, originalAmount = item.Amount, item.MeasurementDate,
            factor = item.ItemType == "monetary" ? 1m : RestatementIndex(item.MeasurementDate),
            restatedAmount = Math.Round(item.ItemType == "monetary" ? item.Amount :
                item.Amount * RestatementIndex(item.MeasurementDate), 2, MidpointRounding.AwayFromZero)
        }).ToArray();
        var comparativeItems = x.ComparativeRestatementItems ?? Array.Empty<HyperinflationRestatementItem>();
        object[] comparativeRestatedItems = Array.Empty<object>();
        decimal comparativeRestatedTotal = 0m;
        if (rule.FrameworkCode != "US_GAAP")
        {
            if (comparativeItems.Count == 0 ||
                comparativeItems.Any(item => string.IsNullOrWhiteSpace(item.AccountCode) ||
                    item.MeasurementDate == default || item.MeasurementDate.Date < x.ComparativePeriodStart.Date ||
                    item.MeasurementDate.Date > x.ComparativePeriodEnd.Date ||
                    string.IsNullOrWhiteSpace(item.EvidenceReference) ||
                    item.ItemType is not ("non-monetary" or "current-cost" or "equity" or "income-expense" or "monetary")) ||
                comparativeItems.GroupBy(item => item.AccountCode, StringComparer.Ordinal).Any(group => group.Count() > 1))
                throw new InvalidOperationException("Comparative IAS 29/IPSAS 10 schedules require unique, evidenced prior-period statement lines with valid measurement dates and supported monetary, current-cost, non-monetary, equity or income/expense classifications.");
            comparativeRestatedItems = comparativeItems.Select(item =>
            {
                var factor = RestatementIndex(item.MeasurementDate);
                var restatedAmount = Math.Round(item.Amount * factor, 2, MidpointRounding.AwayFromZero);
                comparativeRestatedTotal += restatedAmount;
                return (object)new
                {
                    item.AccountCode, item.ItemType, originalAmount = item.Amount, item.MeasurementDate,
                    factor, restatedAmount, item.EvidenceReference
                };
            }).ToArray();
        }
        decimal monetaryGainLoss = -x.OpeningNetMonetaryPosition *
            (RestatementIndex(x.PeriodStart) - 1m);
        foreach (var exposure in x.Exposures)
        {
            if (exposure.ExposureDate.Date > date.Date)
                throw new InvalidOperationException("A monetary exposure movement cannot post-date the reporting period.");
            monetaryGainLoss += -exposure.NetMonetaryPositionChange *
                (RestatementIndex(exposure.ExposureDate) - 1m);
        }
        monetaryGainLoss = Math.Round(monetaryGainLoss, 2, MidpointRounding.AwayFromZero);
        var restatedTotal = restatedItems.Sum(i => i.restatedAmount);
        var basis = rule.FrameworkCode switch
        {
            "IFRS" => "IAS 29 restates non-monetary items, equity and performance amounts using a general price index into end-of-period measuring units; net monetary gain/loss is recognised in profit or loss.",
            "IFRS_FOR_SME" => "The SME hyperinflation section requires restatement of financial statements into end-of-period measuring units using a general price index and disclosure of the net monetary result.",
            "IPSAS_ACCRUAL" => "IPSAS 10 restates financial statements into the measuring unit current at the reporting date using a general price index and separately recognises the net monetary gain or loss.",
            _ => throw new InvalidOperationException("General-price-index hyperinflation treatment is not available for this framework.")
        };
        var disclosure = new
        {
            standard = rule.StandardReference, edition = rule.StandardEdition, x.FunctionalCurrency,
            x.ThreeYearCumulativeInflationRate, x.PricesAndWagesIndexLinked, x.PublicPreferenceForStableCurrency,
            x.EconomyAssessmentEvidenceReference, x.PeriodStart, x.CompleteRemeasurementSchedule,
            x.ComparativeInformationRestated, x.StatementTotalsReconciled, x.StatementReconciliationEvidenceReference,
            x.SourceFingerprint, x.PriceIndexName, indexSourceReference = x.IndexSourceReference, reportingDateIndex = endIndex.Index,
            restatedItems, totalRestatedAmount = restatedTotal,
            comparativePeriod = new { x.ComparativePeriodStart, x.ComparativePeriodEnd },
            comparativeSourceFingerprint = x.ComparativeSourceFingerprint,
            comparativeRestatedItems,
            openingNetMonetaryPosition = x.OpeningNetMonetaryPosition,
            openingNetMonetaryPositionEvidenceReference = x.OpeningNetMonetaryPositionEvidenceReference,
            netMonetaryPositionMovements = x.Exposures,
            netMonetaryPositionResult = monetaryGainLoss, x.CurrentCostBasis,
            comparativeInformationMustAlsoBeRestated = true, recognitionBasis = basis
        };
        return Result(rule, date, true, monetaryGainLoss, restatedTotal, 0, 0, monetaryGainLoss, true,
            "Restated non-monetary balances, equity and performance in end-of-period measuring units; net monetary result in profit or loss",
            disclosure, []);
    }

    private static FrameworkAdvancedAccountingResult ExecutePolicyTransition(
        FrameworkAccountingPolicyRule rule, DateTime date, AccountingPolicyTransitionInput x)
    {
        var type = x.ChangeType.Trim().ToLowerInvariant();
        if (x.EffectiveDate == default || x.EffectiveDate.Date > date.Date ||
            string.IsNullOrWhiteSpace(x.Reason) || string.IsNullOrWhiteSpace(x.EvidenceReference) ||
            string.IsNullOrWhiteSpace(x.PreviousPolicyReference) || string.IsNullOrWhiteSpace(x.NewPolicyReference) ||
            x.PreparedBy == Guid.Empty || x.ReviewedBy == Guid.Empty || x.ApprovedBy == Guid.Empty ||
            x.PreparedBy == x.ReviewedBy || x.PreparedBy == x.ApprovedBy || x.ReviewedBy == x.ApprovedBy ||
            !x.AccountingPoliciesDisclosureComplete)
            throw new InvalidOperationException("Policy transition requires an effective date, rationale, evidence, prior/new policy references and three distinct preparer, reviewer and approver identities.");
        if (type == "change-estimate")
        {
            var delta = x.CurrentProfitOrLossUnderNewPolicy - x.CurrentProfitOrLossUnderOldPolicy;
            return Result(rule, date, true, delta, delta, 0, 0, 0, true,
                "Current and future periods prospectively; no retrospective comparative restatement",
                new { x.ChangeType, x.Reason, x.EffectiveDate, currentPeriodEffect = delta,
                    futurePeriods = "Apply prospectively where affected", x.PreviousPolicyReference,
                    x.NewPolicyReference, x.EvidenceReference, approval = new { x.PreparedBy, x.ReviewedBy, x.ApprovedBy } }, []);
        }
        if (type is not ("change-policy" or "prior-period-error") || x.FirstTimeAdoption)
            throw new InvalidOperationException("Use the dedicated first-time-adoption engine for IFRS 1, IFRS for SMEs Section 35 or IPSAS 33; this transition engine handles policy changes and prior-period errors only.");
        if (type == "change-policy" && !x.RequiredByNewStandard && !x.MoreReliableAndRelevant)
            throw new InvalidOperationException("A voluntary accounting-policy change must provide more reliable and relevant information.");
        var elections = x.PolicyElections ?? Array.Empty<AccountingPolicyElection>();
        if (elections.GroupBy(e => e.ElectionCode, StringComparer.Ordinal).Any(g => g.Count() > 1) ||
            elections.Any(e => string.IsNullOrWhiteSpace(e.ElectionCode) ||
                string.IsNullOrWhiteSpace(e.SelectedOption) || e.PermittedOptions is null || e.PermittedOptions.Count == 0 ||
                e.PermittedOptions.Distinct(StringComparer.Ordinal).Count() != e.PermittedOptions.Count ||
                !e.PermittedOptions.Contains(e.SelectedOption, StringComparer.Ordinal) ||
                e.EffectiveFrom == default || e.EffectiveFrom.Date < x.EffectiveDate.Date ||
                e.EffectiveFrom.Date > date.Date || string.IsNullOrWhiteSpace(e.AuthorityReference) ||
                string.IsNullOrWhiteSpace(e.EvidenceReference) || e.ApprovedBy == Guid.Empty ||
                e.ApprovedBy == x.PreparedBy || e.ApprovedBy == x.ReviewedBy ||
                e.ApprovedAt == default || e.ApprovedAt.Date > e.EffectiveFrom.Date || !e.ConsistentlyApplied))
            throw new InvalidOperationException("Accounting-policy elections require a unique code, permitted selected option, effective date, authoritative reference, evidence, independent approval and consistent application.");
        if (!x.RetrospectiveApplicationPracticable)
        {
            if (!x.EarliestPracticableApplicationDate.HasValue ||
                x.EarliestPracticableApplicationDate.Value.Date < x.EffectiveDate.Date ||
                x.EarliestPracticableApplicationDate.Value.Date > date.Date ||
                string.IsNullOrWhiteSpace(x.ImpracticabilityReason) ||
                string.IsNullOrWhiteSpace(x.ImpracticabilityEvidenceReference))
                throw new InvalidOperationException("Where full retrospective application is impracticable, the entity must document why, retain evidence and apply the new policy or error correction from the earliest practicable date.");
            var prospectiveEffect = x.CurrentProfitOrLossUnderNewPolicy - x.CurrentProfitOrLossUnderOldPolicy;
            return Result(rule, date, true, prospectiveEffect, prospectiveEffect, 0, 0, 0, true,
                "Apply from the earliest practicable date; do not fabricate unavailable prior-period or opening-equity restatements",
                new
                {
                    x.ChangeType, x.Reason, x.RequiredByNewStandard, x.MoreReliableAndRelevant,
                    x.EffectiveDate, x.EarliestPracticableApplicationDate,
                    x.ImpracticabilityReason, x.ImpracticabilityEvidenceReference,
                    priorPeriodRestatement = "Not practicable; comparative and opening-equity effects are not asserted",
                    currentPeriodEffectFromEarliestPracticableDate = prospectiveEffect,
                    x.PreviousPolicyReference, x.NewPolicyReference,
                    approval = new { x.PreparedBy, x.ReviewedBy, x.ApprovedBy },
                    elections
                }, []);
        }
        var openingAdjustment = x.OpeningEquityAfter - x.OpeningEquityBefore;
        var comparativeAdjustment = x.ComparativeProfitOrLossRestated - x.ComparativeProfitOrLossAsReported;
        var disclosure = new
        {
            x.ChangeType, x.Reason, x.RequiredByNewStandard, x.MoreReliableAndRelevant,
            x.RetrospectiveApplicationPracticable, x.FirstTimeAdoption, x.EffectiveDate,
            openingEquityBefore = x.OpeningEquityBefore, openingEquityAfter = x.OpeningEquityAfter,
            openingEquityAdjustment = openingAdjustment,
            comparativeProfitOrLossAsReported = x.ComparativeProfitOrLossAsReported,
            comparativeProfitOrLossRestated = x.ComparativeProfitOrLossRestated,
            comparativeAdjustment, x.PreviousPolicyReference, x.NewPolicyReference, x.EvidenceReference,
            approval = new { x.PreparedBy, x.ReviewedBy, x.ApprovedBy },
            policyElections = elections
        };
        return Result(rule, date, true, comparativeAdjustment, openingAdjustment, openingAdjustment, 0, 0, true,
            "Retrospective comparative restatement and opening equity adjustment, subject to standard-specific transition exceptions",
            disclosure, []);
    }

    private static FrameworkAdvancedAccountingResult ExecuteIfrsSmeThirdEditionTransition(
        FrameworkAccountingPolicyRule rule, DateTime date, FirstTimeAdoptionInput x)
    {
        if (rule.FrameworkCode != "IFRS_FOR_SME" ||
            rule.ExecutableTreatmentCode != "ifrs-sme.transition.third-edition-2025" ||
            x.PreviousFramework != "IFRS_FOR_SME_2015" || x.NewFramework != "IFRS_FOR_SME" ||
            x.PreviousStandardEdition != "2015" || x.TargetStandardEdition != "2025")
            throw new InvalidOperationException("The SME edition-transition engine applies only to an entity moving from the 2015 second edition to the 2025 third edition.");
        if (x.DateOfInitialApplication == default ||
            x.DateOfInitialApplication.Date != x.ComparativePeriodEnd.Date.AddDays(1) ||
            x.TransitionDate.Date != x.ComparativePeriodStart.Date)
            throw new InvalidOperationException("The third-edition transition requires the date of initial application immediately after the full comparative period and the opening transition date at the start of that comparative period.");
        if (x.DateOfInitialApplication.Date < new DateTime(2027, 1, 1) &&
            (!x.EarlyApplicationApproved || !x.EarlyApplicationDisclosed))
            throw new InvalidOperationException("The third edition and November 2026 consolidation-exception amendment are effective from 1 January 2027; earlier application requires approval and explicit disclosure.");
        if (x.EarlyApplicationApproved && !x.EarlyApplicationDisclosed)
            throw new InvalidOperationException("Early application of the third edition must be disclosed in the financial statements.");
        if (x.RevenueTransitionMethod is not ("retrospective" or "prospective") ||
            !x.RevenueTransitionDisclosureComplete ||
            string.IsNullOrWhiteSpace(x.RevenueTransitionDisclosureEvidenceReference))
            throw new InvalidOperationException("Section 23 requires an approved retrospective or prospective transition election and complete contract-level transition disclosure evidence.");
        var revenueContracts = x.RevenueContractsInProgress ?? Array.Empty<SmeRevenueContractTransition>();
        using var smeTransitionParameters = JsonDocument.Parse(rule.TreatmentParametersJson ?? "{}");
        if (!smeTransitionParameters.RootElement.TryGetProperty("requiredTransitionRequirementCodes", out var smeRequiredCodesElement) ||
            smeRequiredCodesElement.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("The approved SME third-edition transition policy must contain a versioned requiredTransitionRequirementCodes matrix.");
        var smeRequiredCodes = smeRequiredCodesElement.EnumerateArray().Select(value => value.GetString() ?? "")
            .Where(value => value.Length > 0).ToHashSet(StringComparer.Ordinal);
        var mandatorySmeTransitionCodes = new[]
        {
            "opening-ppe", "opening-provision", "comparative-benefits",
            "sme-third-edition-section-9-control", "sme-third-edition-section-11-financial-instruments",
            "sme-third-edition-section-12-fair-value", "sme-third-edition-section-19-business-combinations",
            "sme-third-edition-section-23-revenue", "sme-third-edition-section-24-government-grants",
            "sme-third-edition-section-28-employee-benefits", "sme-third-edition-section-30-foreign-currency",
            "sme-third-edition-section-35-transition", "sme-third-edition-2026-consolidation-exception",
            "sme-third-edition-disclosure-completeness"
        };
        if (mandatorySmeTransitionCodes.Any(code => !smeRequiredCodes.Contains(code)))
            throw new InvalidOperationException("The SME third-edition transition matrix must assess the amended control, financial-instrument, fair-value, business-combination, revenue, grants, employee-benefit, foreign-currency, Section 35, consolidation-exception and disclosure requirements.");
        var revenueAssessment = (x.RequirementAssessments ?? Array.Empty<FirstTimeAdoptionRequirementAssessment>())
            .SingleOrDefault(assessment => assessment.RequirementCode == "sme-third-edition-section-23-revenue");
        if (revenueAssessment is null)
            throw new InvalidOperationException("The Section 23 transition election must reconcile to an independently approved comparative-revenue requirement assessment.");
        if (x.RevenueTransitionMethod == "prospective")
        {
            if (revenueContracts.Count == 0 ||
                revenueContracts.Any(contract => string.IsNullOrWhiteSpace(contract.ContractReference) ||
                    contract.ContractStartDate == default ||
                    contract.ContractStartDate.Date >= x.DateOfInitialApplication.Date ||
                    contract.CompletedBeforeInitialApplication ||
                    contract.RevenueUnderPreviousPolicyForCurrentPeriod < 0m ||
                    Math.Round(contract.RevenueUnderPreviousPolicyForCurrentPeriod, 2) !=
                    Math.Round(contract.RevenueReportedForCurrentPeriod, 2) ||
                    string.IsNullOrWhiteSpace(contract.PreviousPolicyReference) ||
                    string.IsNullOrWhiteSpace(contract.EvidenceReference) || !contract.IndependentlyApproved) ||
                revenueAssessment.Outcome != "transition-relief" ||
                revenueAssessment.ComparativeAdjustmentRequired ||
                x.ComparativeAdjustments.Any(adjustment => adjustment.RequirementReference == "comparative-revenue"))
                throw new InvalidOperationException("Prospective Section 23 transition must preserve the previous policy for every contract already in progress, disclose current-period revenue for those contracts, and not restate their comparative revenue.");
        }
        else if (revenueAssessment.Outcome != "applied" ||
            !(x.RequirementAssessments ?? Array.Empty<FirstTimeAdoptionRequirementAssessment>()).Any(assessment =>
                assessment.RequirementCode == "comparative-revenue" && assessment.Outcome == "applied" &&
                assessment.ComparativeAdjustmentRequired) ||
            !x.ComparativeAdjustments.Any(adjustment => adjustment.RequirementReference == "comparative-revenue"))
            throw new InvalidOperationException("Retrospective Section 23 transition requires approved comparative revenue adjustments under the revised revenue section.");
        if (!x.ConsolidationExceptionAssessmentComplete ||
            string.IsNullOrWhiteSpace(x.ConsolidationExceptionAssessmentEvidenceReference))
            throw new InvalidOperationException("Every SME applying the third edition must document and evidence its assessment of the 2026 consolidation exception.");
        if (x.ConsolidationExceptionApplied)
        {
            var exception = x.ConsolidationExceptionEvidence;
            if (exception is null || !exception.EntityIsSubsidiary || !exception.ParentIsInvestmentEntity ||
                !exception.ParentProducesFullIfrsCompliantFinancialStatements ||
                !exception.ParentDoesNotConsolidateSubsidiaries ||
                !exception.ParentMeasuresSubsidiariesAtFairValueThroughProfitOrLoss ||
                string.IsNullOrWhiteSpace(exception.ParentName) ||
                string.IsNullOrWhiteSpace(exception.ParentPrincipalPlaceOfBusiness) ||
                string.IsNullOrWhiteSpace(exception.ParentCountryOfIncorporation) ||
                string.IsNullOrWhiteSpace(exception.EvidenceReference))
                throw new InvalidOperationException("The consolidation exception requires evidence that the SME is a subsidiary of an investment entity parent applying full IFRS and measuring subsidiaries at fair value through profit or loss, plus the parent identity and location disclosures.");
            if (x.DateOfInitialApplication.Date < new DateTime(2027, 1, 1) && !x.EarlyApplicationApproved)
                throw new InvalidOperationException("The consolidation exception may be applied early only when the SME also applies the third edition early.");
        }
        else if (x.ConsolidationExceptionEvidence is not null)
            throw new InvalidOperationException("Consolidation-exception parent details cannot be included as an applied exception when the entity has not elected to apply it.");

        var transitionResult = ExecuteFirstTimeAdoption(rule, date, x);
        using var priorDisclosure = JsonDocument.Parse(transitionResult.DisclosureScheduleJson);
        var disclosure = new
        {
            previousStandardEdition = x.PreviousStandardEdition,
            targetStandardEdition = x.TargetStandardEdition,
            x.DateOfInitialApplication, x.EarlyApplicationApproved, x.EarlyApplicationDisclosed,
            revenueTransition = new
            {
                x.RevenueTransitionMethod, x.RevenueTransitionDisclosureComplete,
                x.RevenueTransitionDisclosureEvidenceReference, contractsInProgress = revenueContracts
            },
            consolidationException = new
            {
                x.ConsolidationExceptionAssessmentComplete,
                x.ConsolidationExceptionAssessmentEvidenceReference,
                applied = x.ConsolidationExceptionApplied,
                consolidatedFinancialStatementsRequired = !x.ConsolidationExceptionApplied,
                parent = x.ConsolidationExceptionApplied ? x.ConsolidationExceptionEvidence : null
            },
            firstTimeAdoption = priorDisclosure.RootElement
        };
        return Result(rule, date, transitionResult.Recognised, transitionResult.RecognisedAmount,
            transitionResult.CarryingAmount, transitionResult.EquityAdjustment,
            transitionResult.OtherComprehensiveIncome, transitionResult.ExchangeDifference,
            transitionResult.Complete, transitionResult.Presentation, disclosure,
            transitionResult.Exceptions);
    }

    private static FrameworkAdvancedAccountingResult ExecuteFirstTimeAdoption(
        FrameworkAccountingPolicyRule rule, DateTime date, FirstTimeAdoptionInput x)
    {
        var expectedFramework = rule.FrameworkCode;
        var supportedPreviousFrameworks = new HashSet<string>(StringComparer.Ordinal)
            { "LOCAL_GAAP", "IFRS", "IFRS_FOR_SME", "IFRS_FOR_SME_2015", "US_GAAP", "IPSAS_ACCRUAL", "IPSAS_CASH" };
        if (x.NewFramework != expectedFramework || !supportedPreviousFrameworks.Contains(x.PreviousFramework) ||
            x.PreviousFramework == expectedFramework)
            throw new InvalidOperationException("First-time adoption must identify a supported, distinct previous reporting framework and the selected target framework.");
        if (x.TransitionDate == default || x.TransitionDate.Date > date.Date ||
            x.ComparativePeriodStart.Date != x.TransitionDate.Date ||
            x.ComparativePeriodEnd.Date != x.TransitionDate.Date.AddYears(1).AddDays(-1) ||
            x.ComparativePeriodEnd.Date > date.Date ||
            x.OpeningAdjustments.Count == 0 || x.ComparativeAdjustments.Count == 0 ||
            !x.ExemptionScheduleComplete || !x.ReconciliationToPreviousFrameworkComplete ||
            string.IsNullOrWhiteSpace(rule.TreatmentParametersJson) ||
            string.IsNullOrWhiteSpace(x.SourceFingerprint) || string.IsNullOrWhiteSpace(x.ApprovalReference) ||
            x.PreparedBy == Guid.Empty || x.ReviewedBy == Guid.Empty || x.ApprovedBy == Guid.Empty ||
            x.PreparedBy == x.ReviewedBy || x.PreparedBy == x.ApprovedBy || x.ReviewedBy == x.ApprovedBy)
            throw new InvalidOperationException("First-time adoption requires a transition date, comparative period, complete approved exemption schedule, previous-framework reconciliations, source evidence and three distinct preparer/reviewer/approver identities.");
        using var transitionParameters = JsonDocument.Parse(rule.TreatmentParametersJson);
        if (!transitionParameters.RootElement.TryGetProperty("requiredTransitionRequirementCodes", out var requiredCodesElement) ||
            requiredCodesElement.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("The approved first-time-adoption policy must contain a versioned requiredTransitionRequirementCodes matrix.");
        var requiredCodes = requiredCodesElement.EnumerateArray().Select(value => value.GetString() ?? "")
            .Where(value => value.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        var assessments = x.RequirementAssessments ?? Array.Empty<FirstTimeAdoptionRequirementAssessment>();
        if (requiredCodes.Length == 0 || assessments.Count != requiredCodes.Length ||
            assessments.Select(item => item.RequirementCode).Distinct(StringComparer.Ordinal).Count() != assessments.Count ||
            requiredCodes.Except(assessments.Select(item => item.RequirementCode), StringComparer.Ordinal).Any() ||
            assessments.Any(item => !requiredCodes.Contains(item.RequirementCode, StringComparer.Ordinal) ||
                string.IsNullOrWhiteSpace(item.StandardParagraph) ||
                string.IsNullOrWhiteSpace(item.Outcome) || string.IsNullOrWhiteSpace(item.Rationale) ||
                string.IsNullOrWhiteSpace(item.EvidenceReference) || !item.IndependentlyApproved ||
                item.ApprovedBy == Guid.Empty || item.ApprovedBy == x.PreparedBy ||
                item.ApprovedBy == x.ReviewedBy || item.ApprovedAt == default || item.ApprovedAt.Date > date.Date ||
                (!item.Applicable && (item.Outcome != "not-applicable" ||
                    item.OpeningAdjustmentRequired || item.ComparativeAdjustmentRequired)) ||
                (item.Applicable && item.Outcome is not ("applied" or "transition-relief" or "no-adjustment"))))
            throw new InvalidOperationException("Every standard-edition transition requirement and exemption must have one independently approved applicability/outcome assessment, paragraph reference, rationale and evidence record.");
        foreach (var assessment in assessments)
        {
            var openingExists = x.OpeningAdjustments.Any(adjustment =>
                adjustment.ExemptionOrRequirementReference == assessment.RequirementCode);
            var comparativeExists = x.ComparativeAdjustments.Any(adjustment =>
                adjustment.RequirementReference == assessment.RequirementCode);
            if (assessment.OpeningAdjustmentRequired != openingExists ||
                assessment.ComparativeAdjustmentRequired != comparativeExists ||
                (assessment.Outcome == "not-applicable" && (openingExists || comparativeExists)))
                throw new InvalidOperationException($"First-time adoption requirement {assessment.RequirementCode} does not reconcile to its required opening/comparative adjustment schedule.");
        }
        var allowedAdjustmentTypes = new HashSet<string>(StringComparer.Ordinal)
            { "recognise", "derecognise", "reclassify", "remeasure" };
        if (x.OpeningAdjustments.Any(a => string.IsNullOrWhiteSpace(a.AccountCode) ||
            !allowedAdjustmentTypes.Contains(a.AdjustmentType) ||
            a.AccountNature is not ("asset" or "liability" or "equity") ||
            string.IsNullOrWhiteSpace(a.ExemptionOrRequirementReference) ||
            !requiredCodes.Contains(a.ExemptionOrRequirementReference, StringComparer.Ordinal) ||
            string.IsNullOrWhiteSpace(a.ExemptionRationale) ||
            string.IsNullOrWhiteSpace(a.EvidenceReference) || !a.IndependentlyApproved))
            throw new InvalidOperationException("Every opening adjustment requires a supported adjustment type and account nature, standard/exemption reference, rationale, evidence and independent approval.");
        foreach (var adjustment in x.OpeningAdjustments)
        {
            var difference = adjustment.FirstTimeAdoptionAmount - adjustment.PreviousFrameworkAmount;
            if (adjustment.AdjustmentType == "reclassify" &&
                (Math.Round(difference, 2) != 0m || Math.Round(adjustment.EquityEffect, 2) != 0m))
                throw new InvalidOperationException($"A first-time adoption reclassification must preserve the account balance and opening equity for account {adjustment.AccountCode}.");
            var expectedEquityEffect = adjustment.AccountNature == "liability" ? -difference : difference;
            if (Math.Round(expectedEquityEffect, 2) != Math.Round(adjustment.EquityEffect, 2))
                throw new InvalidOperationException($"First-time adoption equity effect does not reconcile for account {adjustment.AccountCode}.");
        }
        if (x.OpeningAdjustments.GroupBy(a => a.AccountCode, StringComparer.Ordinal).Any(g => g.Count() > 1))
            throw new InvalidOperationException("First-time adoption opening adjustments contain duplicate account codes.");
        if (x.ComparativeAdjustments.Any(a => string.IsNullOrWhiteSpace(a.AccountCode) ||
            string.IsNullOrWhiteSpace(a.StandardReference) || string.IsNullOrWhiteSpace(a.EvidenceReference) ||
            string.IsNullOrWhiteSpace(a.RequirementReference) ||
            !requiredCodes.Contains(a.RequirementReference, StringComparer.Ordinal) || !a.IndependentlyApproved))
            throw new InvalidOperationException("Every comparative adjustment requires an account, standard reference and evidence.");
        if (x.ComparativeAdjustments.GroupBy(a => a.AccountCode, StringComparer.Ordinal).Any(g => g.Count() > 1))
            throw new InvalidOperationException("First-time adoption comparative adjustments contain duplicate account codes.");
        var openingEquityAdjustment = x.NewFrameworkOpeningEquity - x.PreviousFrameworkOpeningEquity;
        var adjustmentScheduleEquityEffect = x.OpeningAdjustments.Sum(a => a.EquityEffect);
        if (Math.Round(openingEquityAdjustment, 2) != Math.Round(adjustmentScheduleEquityEffect, 2))
            throw new InvalidOperationException("The opening framework equity reconciliation does not agree to the sum of approved first-time adoption adjustments.");
        var comparativeAdjustment = x.NewFrameworkComparativeProfitOrLoss - x.PreviousFrameworkComparativeProfitOrLoss;
        var comparativeScheduleEffect = x.ComparativeAdjustments.Sum(a =>
            a.NewFrameworkProfitOrLossAmount - a.PreviousFrameworkProfitOrLossAmount);
        if (Math.Round(comparativeAdjustment, 2) != Math.Round(comparativeScheduleEffect, 2))
            throw new InvalidOperationException("The comparative profit-or-loss reconciliation does not agree to the approved adjustment schedule.");
        var disclosure = new
        {
            framework = expectedFramework, previousFramework = x.PreviousFramework,
            transitionDate = x.TransitionDate, comparativePeriod = new { x.ComparativePeriodStart, x.ComparativePeriodEnd },
            openingEquityReconciliation = new { x.PreviousFrameworkOpeningEquity, x.NewFrameworkOpeningEquity,
                adjustment = openingEquityAdjustment, scheduleEquityEffect = adjustmentScheduleEquityEffect,
                adjustments = x.OpeningAdjustments },
            comparativeProfitOrLossReconciliation = new { x.PreviousFrameworkComparativeProfitOrLoss,
                x.NewFrameworkComparativeProfitOrLoss, adjustment = comparativeAdjustment,
                scheduleEffect = comparativeScheduleEffect, adjustments = x.ComparativeAdjustments },
            x.ExemptionScheduleComplete, x.ReconciliationToPreviousFrameworkComplete,
            requiredTransitionRequirementCodes = requiredCodes, requirementAssessments = assessments,
            x.SourceFingerprint, x.ApprovalReference, approval = new { x.PreparedBy, x.ReviewedBy, x.ApprovedBy },
            transitionDisclosureComplete = true
        };
        return Result(rule, date, true, comparativeAdjustment, openingEquityAdjustment,
            openingEquityAdjustment, 0, 0, true,
            "First-time adoption opening statement of financial position and comparative reconciliations under the selected framework's transition standard",
            disclosure, []);
    }

    private static FrameworkAdvancedAccountingResult ExecuteIfrs18Transition(
        FrameworkAccountingPolicyRule rule, DateTime date, Ifrs18TransitionInput x)
    {
        if ((x.FirstApplicationPeriodStart < new DateTime(2027, 1, 1) && !x.EarlyApplicationApproved) ||
            x.ComparativePeriodEnd.Date != x.FirstApplicationPeriodStart.Date.AddDays(-1) ||
            x.ComparativePeriodStart.Date != x.FirstApplicationPeriodStart.Date.AddYears(-1) ||
            x.FirstApplicationPeriodEnd < x.FirstApplicationPeriodStart ||
            Math.Abs((x.FirstApplicationPeriodEnd - x.FirstApplicationPeriodStart).Days -
                (x.ComparativePeriodEnd - x.ComparativePeriodStart).Days) > 1 ||
            x.ComparativeLines.Count == 0 || string.IsNullOrWhiteSpace(x.SourceFingerprint) ||
            string.IsNullOrWhiteSpace(x.ApprovalReference) ||
            x.PreparedBy == Guid.Empty || x.ReviewedBy == Guid.Empty || x.ApprovedBy == Guid.Empty ||
            x.PreparedBy == x.ReviewedBy || x.PreparedBy == x.ApprovedBy || x.ReviewedBy == x.ApprovedBy)
            throw new InvalidOperationException("IFRS 18 transition requires the effective first-application annual period, immediately preceding comparative period, approved early application where relevant, source fingerprint, approval reference and three distinct preparer/reviewer/approver identities.");
        var allowedCategories = new HashSet<string>(StringComparer.Ordinal)
            { "Operating", "Investing", "Financing", "IncomeTax", "DiscontinuedOperations" };
        var allowedMainActivities = new HashSet<string>(StringComparer.Ordinal)
            { "investing-in-assets", "providing-financing-to-customers" };
        var mainBusinessActivities = x.MainBusinessActivityDeclarations ?? Array.Empty<Ifrs18MainBusinessActivityDeclaration>();
        if (!x.MainBusinessActivityAssessmentComplete ||
            string.IsNullOrWhiteSpace(x.MainBusinessActivityAssessmentEvidenceReference) ||
            mainBusinessActivities.Any(activity => !allowedMainActivities.Contains(activity.ActivityType) ||
                activity.EffectiveFrom == default || activity.EffectiveFrom.Date > x.FirstApplicationPeriodStart.Date ||
                activity.EffectiveTo.HasValue && (activity.EffectiveTo.Value.Date < x.FirstApplicationPeriodEnd.Date ||
                    activity.EffectiveTo.Value.Date < activity.EffectiveFrom.Date) ||
                string.IsNullOrWhiteSpace(activity.JudgementReference) ||
                string.IsNullOrWhiteSpace(activity.EvidenceReference) ||
                activity.ApprovedBy == Guid.Empty || activity.ApprovedBy == x.PreparedBy ||
                activity.ApprovedBy == x.ReviewedBy || activity.ApprovedBy == x.ApprovedBy ||
                activity.ApprovedAt == default || activity.ApprovedAt.Date > x.FirstApplicationPeriodStart.Date) ||
            mainBusinessActivities.GroupBy(activity => activity.ActivityType, StringComparer.Ordinal)
                .Any(group => group.Count() > 1))
            throw new InvalidOperationException("IFRS 18 requires an evidenced assessment of whether investing in assets or providing financing to customers is a main business activity; any declaration must be effective-dated and independently approved.");
        var mainActivityByType = mainBusinessActivities.Where(activity => activity.IsMainBusinessActivity)
            .ToDictionary(activity => activity.ActivityType, StringComparer.Ordinal);
        if (x.ComparativeLines.Any(l => !l.MappingApproved || string.IsNullOrWhiteSpace(l.EvidenceReference) ||
            string.IsNullOrWhiteSpace(l.AccountCode) || string.IsNullOrWhiteSpace(l.PreviousCategory) ||
            !l.PreviouslyPresentedAmount.HasValue || !l.RestatedAmount.HasValue ||
            l.ComparativeAmount != l.RestatedAmount.Value ||
            string.IsNullOrWhiteSpace(l.RestatementExplanation) ||
            string.IsNullOrWhiteSpace(l.RestatementEvidenceReference) ||
            !allowedCategories.Contains(l.Ifrs18Category) ||
            (l.MainBusinessActivityType is not null &&
                (!allowedMainActivities.Contains(l.MainBusinessActivityType) ||
                 l.Ifrs18Category != "Operating" ||
                 string.IsNullOrWhiteSpace(l.MainBusinessActivityJudgementReference) ||
                 !mainActivityByType.TryGetValue(l.MainBusinessActivityType, out var declaration) ||
                 !string.Equals(declaration.JudgementReference, l.MainBusinessActivityJudgementReference, StringComparison.Ordinal))) ||
            (l.Ifrs18Category == "Operating" && (l.PreviousCategory == "Investing" || l.PreviousCategory == "Financing") &&
                (l.MainBusinessActivityType is null || !mainActivityByType.ContainsKey(l.MainBusinessActivityType)))))
            throw new InvalidOperationException("Every comparative account line requires an approved IFRS 18 category and evidence; reclassifying investing/financing activity to operating requires a matching approved main-business-activity judgement.");
        if (x.ComparativeLines.GroupBy(l => l.AccountCode, StringComparer.Ordinal).Any(g => g.Count() > 1))
            throw new InvalidOperationException("The IFRS 18 comparative mapping contains duplicate account codes.");
        var before = x.ComparativeLines.Sum(line => line.PreviouslyPresentedAmount!.Value);
        var after = x.ComparativeLines.Sum(line => line.RestatedAmount!.Value);
        var beforeProfit = x.ComparativeProfitOrLossBefore;
        var afterProfit = x.ComparativeProfitOrLossAfter;
        var adjustments = x.ComparativeLines.GroupBy(line => new { line.PreviousCategory, line.Ifrs18Category })
            .Select(group => new
            {
                group.Key.PreviousCategory,
                group.Key.Ifrs18Category,
                PreviouslyPresentedAmount = group.Sum(line => line.PreviouslyPresentedAmount!.Value),
                RestatedAmount = group.Sum(line => line.RestatedAmount!.Value),
                AmountDifference = group.Sum(line => line.RestatedAmount!.Value - line.PreviouslyPresentedAmount!.Value),
                AccountCount = group.Count()
            }).ToArray();
        var lineLevelReconciliation = x.ComparativeLines.Select(line => new
        {
            line.AccountCode, line.AccountName, line.PreviousCategory, line.Ifrs18Category,
            PreviouslyPresentedAmount = line.PreviouslyPresentedAmount!.Value,
            RestatedAmount = line.RestatedAmount!.Value,
            AmountDifference = line.RestatedAmount!.Value - line.PreviouslyPresentedAmount!.Value,
            line.RestatementExplanation, line.RestatementEvidenceReference, line.EvidenceReference
        }).ToArray();
        var exceptions = new List<string>();
        var categoryAmounts = x.ComparativeLines.GroupBy(line => line.Ifrs18Category, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Sum(line => line.RestatedAmount!.Value), StringComparer.Ordinal);
        var priorCategoryAmounts = x.ComparativeLines.GroupBy(line => line.PreviousCategory, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Sum(line => line.PreviouslyPresentedAmount!.Value), StringComparer.Ordinal);
        decimal CategoryAmount(string category) => categoryAmounts.TryGetValue(category, out var amount) ? amount : 0m;
        var calculatedOperatingProfit = CategoryAmount("Operating");
        var calculatedProfitBeforeFinancingAndTax = calculatedOperatingProfit + CategoryAmount("Investing");
        var subtotals = x.ComparativeSubtotals;
        if (subtotals is null)
            exceptions.Add("IFRS 18 comparative operating profit and profit-before-financing-and-income-tax subtotals are not supplied.");
        else if (Math.Round(subtotals.OperatingProfit, 2) != Math.Round(calculatedOperatingProfit, 2) ||
            Math.Round(subtotals.ProfitBeforeFinancingAndIncomeTax, 2) != Math.Round(calculatedProfitBeforeFinancingAndTax, 2) ||
            Math.Round(subtotals.FinancingNet, 2) != Math.Round(CategoryAmount("Financing"), 2) ||
            Math.Round(subtotals.IncomeTax, 2) != Math.Round(CategoryAmount("IncomeTax"), 2) ||
            Math.Round(subtotals.DiscontinuedOperations, 2) != Math.Round(CategoryAmount("DiscontinuedOperations"), 2))
            exceptions.Add("IFRS 18 comparative operating, investing, financing, income-tax or discontinued-operation subtotals do not reconcile to the approved account-category mapping.");
        var mpmLines = x.MpmReconciliations ?? Array.Empty<Ifrs18MpmReconciliationLine>();
        if (x.HasManagementDefinedPerformanceMeasures &&
            (!x.MpmReconciliationComplete || mpmLines.Count == 0 ||
             mpmLines.Any(line => string.IsNullOrWhiteSpace(line.MeasureName) ||
                 string.IsNullOrWhiteSpace(line.ClosestIfrsSubtotalCode) ||
                 string.IsNullOrWhiteSpace(line.EvidenceReference) || !line.IndependentlyApproved ||
                 string.IsNullOrWhiteSpace(line.MeasurePurpose) ||
                 string.IsNullOrWhiteSpace(line.CalculationMethodology) ||
                 string.IsNullOrWhiteSpace(line.PublicCommunicationReference) ||
                 string.IsNullOrWhiteSpace(line.TaxEffectEvidenceReference) ||
                 string.IsNullOrWhiteSpace(line.NciEffectEvidenceReference) ||
                 Math.Round(line.MpmAmount - line.ClosestIfrsSubtotalAmount, 2) !=
                  Math.Round(line.ReconcilingItemsTotal + line.TaxEffect + line.NciEffect, 2))))
            exceptions.Add("Each management-defined performance measure requires an independently approved reconciliation to its closest IFRS subtotal, including reconciling items, tax and NCI effects.");
        if (!x.HasManagementDefinedPerformanceMeasures && mpmLines.Count > 0)
            exceptions.Add("MPM reconciliation lines were supplied although the reporting entity declared no management-defined performance measures.");
        if (mpmLines.GroupBy(line => line.MeasureName, StringComparer.Ordinal).Any(group => group.Count() > 1))
            exceptions.Add("IFRS 18 MPM names must be unique within the comparative reporting period.");
        var expenseLines = x.OperatingExpenseLines ?? Array.Empty<Ifrs18OperatingExpenseLine>();
        var expenseMethod = x.OperatingExpensePresentationMethod?.Trim().ToLowerInvariant();
        var mappedOperatingExpense = Math.Abs(x.ComparativeLines
            .Where(line => line.Ifrs18Category == "Operating" && line.RestatedAmount!.Value < 0m)
            .Sum(line => line.RestatedAmount!.Value));
        if (expenseMethod is not ("nature" or "function") || !x.TotalOperatingExpenses.HasValue ||
            x.TotalOperatingExpenses.Value < 0m || expenseLines.Count == 0 ||
            expenseLines.Any(line => string.IsNullOrWhiteSpace(line.ExpenseCode) ||
                line.Classification != expenseMethod || line.Amount < 0m ||
                string.IsNullOrWhiteSpace(line.EvidenceReference) || !line.MappingApproved) ||
            expenseLines.GroupBy(line => line.ExpenseCode, StringComparer.Ordinal).Any(group => group.Count() > 1) ||
            Math.Round(expenseLines.Sum(line => line.Amount), 2) != Math.Round(x.TotalOperatingExpenses.Value, 2) ||
            Math.Round(mappedOperatingExpense, 2) != Math.Round(x.TotalOperatingExpenses.Value, 2))
            exceptions.Add("IFRS 18 operating expenses require a complete approved analysis by nature or function, with source evidence and an exact reconciliation to the comparative operating expense total.");
        var expenseNatureLines = x.OperatingExpenseNatureLines ?? Array.Empty<Ifrs18OperatingExpenseLine>();
        if (expenseMethod == "function" &&
            (expenseNatureLines.Count == 0 ||
             expenseNatureLines.Any(line => string.IsNullOrWhiteSpace(line.ExpenseCode) ||
                 line.Classification != "nature" || line.Amount < 0m ||
                 string.IsNullOrWhiteSpace(line.EvidenceReference) || !line.MappingApproved) ||
             expenseNatureLines.GroupBy(line => line.ExpenseCode, StringComparer.Ordinal).Any(group => group.Count() > 1) ||
             Math.Round(expenseNatureLines.Sum(line => line.Amount), 2) != Math.Round(x.TotalOperatingExpenses ?? 0m, 2)))
            exceptions.Add("When operating expenses are presented by function, the required expense-by-nature note must be independently mapped, evidenced and reconciled to the operating expense total.");
        if (expenseMethod == "nature" && expenseNatureLines.Count > 0)
            exceptions.Add("An additional expense-by-nature schedule is not expected when the primary operating expense presentation is already by nature.");
        if (Math.Round(before, 2) != Math.Round(beforeProfit, 2))
            exceptions.Add("Previously presented comparative account-line amounts do not reconcile to the originally reported profit-or-loss amount.");
        if (Math.Round(after, 2) != Math.Round(afterProfit, 2))
            exceptions.Add("Restated comparative account-line amounts do not reconcile to the approved IFRS 18 comparative profit-or-loss total.");
        if (Math.Round(after, 2) != Math.Round(before, 2))
            exceptions.Add("IFRS 18 presentation transition must preserve total comparative profit or loss; recognition and measurement changes cannot be hidden in category reclassification.");
        if (Math.Round(categoryAmounts.Values.Sum(), 2) != Math.Round(after, 2))
            exceptions.Add("Restated IFRS 18 category amounts do not reconcile to the restated comparative profit-or-loss total.");
        if (x.HasManagementDefinedPerformanceMeasures && !x.MpmReconciliationComplete)
            exceptions.Add("Management-defined performance measure reconciliations are incomplete.");
        var transitionDisclosureEvidence = x.TransitionDisclosureEvidence ?? Array.Empty<FrameworkDisclosureEvidence>();
        var requiredTransitionDisclosureCodes = new[]
        {
            "ifrs18-comparative-category-reconciliation", "ifrs18-subtotal-reconciliation",
            "ifrs18-mpm-reconciliation", "ifrs18-operating-expense-analysis",
            "ifrs18-expense-by-nature", "ifrs18-main-business-activity",
            "ifrs18-transition-disclosures"
        };
        if (transitionDisclosureEvidence.GroupBy(item => item.DisclosureCode, StringComparer.Ordinal)
                .Any(group => group.Count() > 1) ||
            requiredTransitionDisclosureCodes.Any(code => transitionDisclosureEvidence.Count(item => item.DisclosureCode == code) != 1))
            exceptions.Add("IFRS 18 transition requires one separately evidenced schedule for each comparative, subtotal, MPM, operating-expense, main-business-activity and transition disclosure.");
        foreach (var item in transitionDisclosureEvidence)
        {
            var expectedStatus = item.DisclosureCode == "ifrs18-mpm-reconciliation" && !x.HasManagementDefinedPerformanceMeasures ||
                item.DisclosureCode == "ifrs18-expense-by-nature" && expenseMethod == "nature"
                ? "not-applicable" : "prepared";
            if (!requiredTransitionDisclosureCodes.Contains(item.DisclosureCode, StringComparer.Ordinal) ||
                item.Status != expectedStatus || string.IsNullOrWhiteSpace(item.EvidenceReference) ||
                string.IsNullOrWhiteSpace(item.Rationale) ||
                item.PreparedBy == Guid.Empty || item.ReviewedBy == Guid.Empty || item.PreparedBy == item.ReviewedBy ||
                item.PreparedAt == default || item.ReviewedAt == default ||
                item.PreparedAt.Date > date.Date || item.ReviewedAt.Date > date.Date || item.ReviewedAt < item.PreparedAt ||
                item.PeriodStart.Date != x.FirstApplicationPeriodStart.Date ||
                item.PeriodEnd.Date != x.FirstApplicationPeriodEnd.Date ||
                !ValidDisclosureSchedule(item.ScheduleJson) ||
                !string.Equals(item.SourceFingerprint, x.SourceFingerprint, StringComparison.Ordinal) ||
                !item.SourceReconciledToGl || !item.ComparativeInformationIncluded ||
                !item.MaterialityAssessed || !item.CrossReferencesComplete ||
                item.Status == "not-applicable" && !item.ComparativeNotRequiredWithRationale)
                exceptions.Add($"IFRS 18 disclosure evidence is incomplete, unreconciled or incorrectly classified for {item.DisclosureCode}.");
        }
        if (!x.RequiredNoteDisclosuresComplete) exceptions.Add("IFRS 18 required note disclosures are incomplete.");
        if (!x.OperatingExpenseNatureFunctionComplete) exceptions.Add("Operating expenses by nature/function and the required single-function presentation analysis are incomplete.");
        if (!x.AccountMappingsApproved) exceptions.Add("Not all account mappings have independent approval.");
        var disclosure = new
        {
            standard = "IFRS 18", firstApplicationPeriod = new { x.FirstApplicationPeriodStart, x.FirstApplicationPeriodEnd },
            comparativePeriod = new { x.ComparativePeriodStart, x.ComparativePeriodEnd },
            comparativeReconciliation = new { originallyReportedProfitOrLoss = beforeProfit,
                restatedProfitOrLoss = afterProfit, previouslyPresentedLineTotal = before,
                restatedLineTotal = after, adjustments, lineLevelReconciliation, priorCategoryAmounts,
                totalProfitOrLossPreserved = Math.Round(before, 2) == Math.Round(after, 2) },
            x.MpmReconciliationComplete, x.HasManagementDefinedPerformanceMeasures, mpmLines,
            x.MainBusinessActivityAssessmentComplete, x.MainBusinessActivityAssessmentEvidenceReference,
            mainBusinessActivities,
            comparativeSubtotals = new { supplied = subtotals, calculatedOperatingProfit,
                calculatedProfitBeforeFinancingAndTax, financingNet = CategoryAmount("Financing"),
                incomeTax = CategoryAmount("IncomeTax"), discontinuedOperations = CategoryAmount("DiscontinuedOperations") },
            operatingExpenseAnalysis = new { method = expenseMethod, x.TotalOperatingExpenses, lines = expenseLines,
                expenseByNatureWhenPresentedByFunction = expenseNatureLines },
            x.RequiredNoteDisclosuresComplete, transitionDisclosureEvidence,
            x.OperatingExpenseNatureFunctionComplete, x.AccountMappingsApproved,
            x.SourceFingerprint, x.ApprovalReference,
            approval = new { x.PreparedBy, x.ReviewedBy, x.ApprovedBy },
            x.EarlyApplicationApproved, retrospectiveApplication = true,
            exceptions
        };
        return Result(rule, date, true, after - beforeProfit, 0, 0, 0, 0, exceptions.Count == 0,
            "Comparative period restated for IFRS 18 presentation and disclosure; preserve reported total profit or loss",
            disclosure, exceptions);
    }

    private static bool ValidDisclosureSchedule(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.EnumerateObject().Any(property => HasMeaningfulDisclosureContent(property.Value));
        }
        catch (JsonException) { return false; }
    }

    private static bool DisclosureScheduleContainsFields(string? json, IReadOnlyList<string> requiredFields)
    {
        if (string.IsNullOrWhiteSpace(json) || requiredFields.Count == 0) return false;
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return false;
            return requiredFields.All(field =>
                document.RootElement.TryGetProperty(field, out var value) &&
                HasMeaningfulDisclosureContent(value));
        }
        catch (JsonException) { return false; }
    }

    private static bool HasMeaningfulDisclosureContent(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => !string.IsNullOrWhiteSpace(value.GetString()),
        JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => true,
        JsonValueKind.Array => value.EnumerateArray().Any(HasMeaningfulDisclosureContent),
        JsonValueKind.Object => value.EnumerateObject().Any(property => HasMeaningfulDisclosureContent(property.Value)),
        _ => false
    };

    private static FrameworkAdvancedAccountingResult ExecuteIpsasCashBasisStatementPack(
        FrameworkAccountingPolicyRule rule, DateTime date, IpsasCashBasisStatementPackInput x)
    {
        var exceptions = new List<string>();
        if (rule.FrameworkCode != "IPSAS_CASH" || x.PeriodStart.Date > x.PeriodEnd.Date ||
            x.PeriodEnd.Date != date.Date || string.IsNullOrWhiteSpace(x.Currency) || x.Currency.Length != 3 ||
            x.OpeningCash < 0m || x.CashReceipts < 0m || x.CashPayments < 0m || x.ClosingCash < 0m ||
            string.IsNullOrWhiteSpace(x.SourceFingerprint) || string.IsNullOrWhiteSpace(x.ApprovalReference) ||
            string.IsNullOrWhiteSpace(x.CashReconciliationEvidenceReference) || !x.CashBalancesReconciled ||
            x.PreparedBy == Guid.Empty || x.ReviewedBy == Guid.Empty || x.ApprovedBy == Guid.Empty ||
            x.PreparedBy == x.ReviewedBy || x.PreparedBy == x.ApprovedBy || x.ReviewedBy == x.ApprovedBy)
            throw new InvalidOperationException("IPSAS cash-basis reporting requires a valid period, currency, reconciled cash balances, source fingerprint, approval evidence and independent maker-checker identities.");
        ValidateCurrency(x.Currency);
        if (Math.Round(x.OpeningCash + x.CashReceipts - x.CashPayments, 2, MidpointRounding.AwayFromZero) !=
            Math.Round(x.ClosingCash, 2, MidpointRounding.AwayFromZero))
            exceptions.Add("Opening cash plus cash receipts less cash payments does not reconcile to closing cash.");

        var lines = x.Lines ?? Array.Empty<StatementLineInput>();
        const string statementCode = "statement-of-cash-receipts-and-payments";
        const string budgetStatement = "statement-of-comparison-of-budget-and-actual-amounts";
        if (lines.Count == 0 || lines.GroupBy(line => new { line.StatementCode, line.LineCode })
                .Any(group => group.Count() > 1) ||
            lines.Any(line => !line.MappingApproved || !line.SourceReconciled ||
                string.IsNullOrWhiteSpace(line.SourceFingerprint) ||
                !string.Equals(line.SourceFingerprint, x.SourceFingerprint, StringComparison.Ordinal) ||
                (line.Amount < 0m && line.LineCode != "NET_CASH_MOVEMENT") ||
                line.StatementCode != statementCode && !(x.BudgetComparisonRequired && line.StatementCode == budgetStatement)))
            exceptions.Add("Cash-basis statement lines must be unique, restricted to approved cash/budget statements, source-reconciled and fingerprinted; negative cash flow line amounts must be classified separately.");
        decimal? MappedAmount(string statementCode, string lineCode) =>
            lines.SingleOrDefault(line => line.StatementCode == statementCode && line.LineCode == lineCode)?.Amount;
        void RequireLine(string statementCode, string lineCode, decimal expected)
        {
            var actual = MappedAmount(statementCode, lineCode);
            if (!actual.HasValue || Math.Round(actual.Value, 2, MidpointRounding.AwayFromZero) !=
                Math.Round(expected, 2, MidpointRounding.AwayFromZero))
                exceptions.Add($"IPSAS cash-basis statement line {statementCode}/{lineCode} does not reconcile to the approved cash source register.");
        }
        if (!lines.Any(line => line.StatementCode == statementCode))
            exceptions.Add("The IPSAS cash-basis statement of cash receipts and payments is missing.");
        RequireLine(statementCode, "OPENING_CASH_BALANCE", x.OpeningCash);
        RequireLine(statementCode, "CASH_RECEIPTS", x.CashReceipts);
        RequireLine(statementCode, "CASH_PAYMENTS", x.CashPayments);
        RequireLine(statementCode, "NET_CASH_MOVEMENT", x.CashReceipts - x.CashPayments);
        RequireLine(statementCode, "CLOSING_CASH_BALANCE", x.ClosingCash);

        // Cash Basis IPSAS requires gross receipts and payments with appropriate
        // operational sub-classifications. Aggregate totals alone can conceal netting.
        var receiptSubclasses = lines.Where(line => line.StatementCode == statementCode &&
            line.LineCode.StartsWith("RECEIPT_", StringComparison.Ordinal)).ToArray();
        var paymentSubclasses = lines.Where(line => line.StatementCode == statementCode &&
            line.LineCode.StartsWith("PAYMENT_", StringComparison.Ordinal)).ToArray();
        if (receiptSubclasses.Length == 0 || receiptSubclasses.Any(line =>
                line.LineCode.Length <= "RECEIPT_".Length || line.Amount < 0m) ||
            Math.Round(receiptSubclasses.Sum(line => line.Amount), 2, MidpointRounding.AwayFromZero) !=
                Math.Round(x.CashReceipts, 2, MidpointRounding.AwayFromZero))
            exceptions.Add("Gross cash receipt subclasses (RECEIPT_*) must be separately classified and reconcile to total cash receipts.");
        if (paymentSubclasses.Length == 0 || paymentSubclasses.Any(line =>
                line.LineCode.Length <= "PAYMENT_".Length || line.Amount < 0m) ||
            Math.Round(paymentSubclasses.Sum(line => line.Amount), 2, MidpointRounding.AwayFromZero) !=
                Math.Round(x.CashPayments, 2, MidpointRounding.AwayFromZero))
            exceptions.Add("Gross cash payment subclasses (PAYMENT_*) must be separately classified and reconcile to total cash payments.");

        var comparativeLines = x.ComparativeLines ?? Array.Empty<ComparativeStatementLineInput>();
        if (x.ComparativePeriodStart.Date != x.PeriodStart.Date.AddYears(-1) ||
            x.ComparativePeriodEnd.Date != x.PeriodEnd.Date.AddYears(-1) ||
            string.IsNullOrWhiteSpace(x.ComparativeSourceFingerprint) || comparativeLines.Count == 0 ||
            comparativeLines.GroupBy(line => new { line.StatementCode, line.LineCode }).Any(group => group.Count() > 1) ||
            comparativeLines.Any(line => line.StatementCode != statementCode ||
                !line.MappingApproved || !line.SourceReconciled ||
                string.IsNullOrWhiteSpace(line.SourceFingerprint) ||
                !string.Equals(line.SourceFingerprint, x.ComparativeSourceFingerprint, StringComparison.Ordinal) ||
                (line.Amount < 0m && line.LineCode != "NET_CASH_MOVEMENT")))
            exceptions.Add("Cash-basis statements require the immediately preceding annual comparative period and a complete, reconciled comparative statement line population with matching source fingerprints.");
        var currentCashLineKeys = lines.Where(line => line.StatementCode == statementCode)
            .Select(line => line.LineCode).ToHashSet(StringComparer.Ordinal);
        var comparativeCashLineKeys = comparativeLines.Where(line => line.StatementCode == statementCode)
            .Select(line => line.LineCode).ToHashSet(StringComparer.Ordinal);
        if (!currentCashLineKeys.SetEquals(comparativeCashLineKeys))
            exceptions.Add("Cash-basis comparative line coverage must match the current cash statement line population.");
        decimal? ComparativeAmount(string lineCode) =>
            comparativeLines.SingleOrDefault(line => line.StatementCode == statementCode && line.LineCode == lineCode)?.Amount;
        var comparativeOpening = ComparativeAmount("OPENING_CASH_BALANCE");
        var comparativeReceipts = ComparativeAmount("CASH_RECEIPTS");
        var comparativePayments = ComparativeAmount("CASH_PAYMENTS");
        var comparativeClosing = ComparativeAmount("CLOSING_CASH_BALANCE");
        var comparativeMovement = ComparativeAmount("NET_CASH_MOVEMENT");
        if (!comparativeOpening.HasValue || !comparativeReceipts.HasValue || !comparativePayments.HasValue ||
            !comparativeClosing.HasValue || !comparativeMovement.HasValue ||
            Math.Round(comparativeOpening.Value + comparativeReceipts.Value - comparativePayments.Value, 2,
                MidpointRounding.AwayFromZero) != Math.Round(comparativeClosing.Value, 2, MidpointRounding.AwayFromZero) ||
            Math.Round(comparativeReceipts.Value - comparativePayments.Value, 2, MidpointRounding.AwayFromZero) !=
                Math.Round(comparativeMovement.Value, 2, MidpointRounding.AwayFromZero))
            exceptions.Add("Comparative cash receipts and payments do not reconcile to the comparative opening and closing cash balances.");
        var comparativeReceiptSubclasses = comparativeLines.Where(line =>
            line.StatementCode == statementCode && line.LineCode.StartsWith("RECEIPT_", StringComparison.Ordinal)).ToArray();
        var comparativePaymentSubclasses = comparativeLines.Where(line =>
            line.StatementCode == statementCode && line.LineCode.StartsWith("PAYMENT_", StringComparison.Ordinal)).ToArray();
        if (!comparativeReceipts.HasValue || comparativeReceiptSubclasses.Length == 0 ||
            comparativeReceiptSubclasses.Any(line => line.LineCode.Length <= "RECEIPT_".Length || line.Amount < 0m) ||
            Math.Round(comparativeReceiptSubclasses.Sum(line => line.Amount), 2, MidpointRounding.AwayFromZero) !=
                Math.Round(comparativeReceipts.Value, 2, MidpointRounding.AwayFromZero))
            exceptions.Add("Comparative gross cash receipt subclasses must reconcile to comparative total cash receipts.");
        if (!comparativePayments.HasValue || comparativePaymentSubclasses.Length == 0 ||
            comparativePaymentSubclasses.Any(line => line.LineCode.Length <= "PAYMENT_".Length || line.Amount < 0m) ||
            Math.Round(comparativePaymentSubclasses.Sum(line => line.Amount), 2, MidpointRounding.AwayFromZero) !=
                Math.Round(comparativePayments.Value, 2, MidpointRounding.AwayFromZero))
            exceptions.Add("Comparative gross cash payment subclasses must reconcile to comparative total cash payments.");

        var thirdParty = x.ThirdPartyPayments ?? Array.Empty<IpsasCashBasisThirdPartyPaymentLine>();
        if (!x.ThirdPartyPaymentDisclosureComplete ||
            thirdParty.Any(payment => payment.Amount <= 0m ||
                string.IsNullOrWhiteSpace(payment.PaymentReference) ||
                string.IsNullOrWhiteSpace(payment.PayingEntity) ||
                string.IsNullOrWhiteSpace(payment.Recipient) ||
                string.IsNullOrWhiteSpace(payment.Purpose) ||
                string.IsNullOrWhiteSpace(payment.EvidenceReference) ||
                (!payment.IncludedInStatement && string.IsNullOrWhiteSpace(payment.InclusionExclusionReason))) ||
            thirdParty.GroupBy(payment => payment.PaymentReference, StringComparer.Ordinal).Any(group => group.Count() > 1))
            exceptions.Add("Third-party payments made on behalf of the reporting entity require complete payor, recipient, purpose, amount and source evidence.");
        var thirdPartyIncluded = thirdParty.Where(payment => payment.IncludedInStatement).Sum(payment => payment.Amount);
        if (thirdPartyIncluded > 0m)
        {
            RequireLine(statementCode, "THIRD_PARTY_PAYMENTS_RECEIPTS", thirdPartyIncluded);
            RequireLine(statementCode, "THIRD_PARTY_PAYMENTS_PAYMENTS", thirdPartyIncluded);
            if (x.CashReceipts < thirdPartyIncluded || x.CashPayments < thirdPartyIncluded)
                exceptions.Add("Third-party payments included in the cash-basis statement must be reflected symmetrically in receipts and payments.");
        }

        var assistance = x.ExternalAssistance ?? Array.Empty<IpsasCashBasisExternalAssistanceLine>();
        if (!x.ExternalAssistanceDisclosureComplete ||
            assistance.Any(item => item.CashReceived < 0m || item.ReceiptDate.Date < x.PeriodStart.Date ||
                item.ReceiptDate.Date > x.PeriodEnd.Date || string.IsNullOrWhiteSpace(item.Donor) ||
                string.IsNullOrWhiteSpace(item.AssistanceType) || string.IsNullOrWhiteSpace(item.EvidenceReference) ||
                (item.Restricted && string.IsNullOrWhiteSpace(item.RestrictionTerms))))
            exceptions.Add("External assistance disclosures require donor, assistance type, reporting-period receipt amount, restrictions and source evidence.");
        if (assistance.Sum(item => item.CashReceived) > 0m)
        {
            RequireLine(statementCode, "EXTERNAL_ASSISTANCE_RECEIPTS", assistance.Sum(item => item.CashReceived));
            if (assistance.Sum(item => item.CashReceived) > x.CashReceipts)
                exceptions.Add("External assistance cash receipts exceed the total cash receipts reported in the statement.");
        }

        var controlled = x.ControlledEntities ?? Array.Empty<IpsasCashBasisControlledEntityLine>();
        if (!x.ControlledEntitiesDisclosureComplete ||
            controlled.Any(entity => string.IsNullOrWhiteSpace(entity.EntityCode) ||
                string.IsNullOrWhiteSpace(entity.EntityName) || string.IsNullOrWhiteSpace(entity.ControlBasis) ||
                entity.CashReceipts < 0m || entity.CashPayments < 0m ||
                string.IsNullOrWhiteSpace(entity.EvidenceReference) ||
                (!entity.IncludedInReportingEntity && string.IsNullOrWhiteSpace(entity.InclusionExclusionReason))) ||
            controlled.GroupBy(entity => entity.EntityCode, StringComparer.Ordinal).Any(group => group.Count() > 1))
            exceptions.Add("Controlled-entity cash-basis disclosures require a complete, evidenced population, explicit inclusion/exclusion decisions and consolidation scope.");
        var includedControlledEntities = controlled.Where(entity => entity.IncludedInReportingEntity).ToArray();
        if (includedControlledEntities.Length > 0)
        {
            RequireLine(statementCode, "CONTROLLED_ENTITY_CASH_RECEIPTS", includedControlledEntities.Sum(entity => entity.CashReceipts));
            RequireLine(statementCode, "CONTROLLED_ENTITY_CASH_PAYMENTS", includedControlledEntities.Sum(entity => entity.CashPayments));
            if (includedControlledEntities.Sum(entity => entity.CashReceipts) > x.CashReceipts ||
                includedControlledEntities.Sum(entity => entity.CashPayments) > x.CashPayments)
                exceptions.Add("Included controlled-entity cash receipts/payments exceed the consolidated reporting-entity totals.");
        }

        var restrictionsAndCommitments = x.RestrictionsAndCommitments ?? Array.Empty<IpsasCashBasisRestrictionCommitmentLine>();
        if (restrictionsAndCommitments.Any(item =>
                item.ItemType is not ("restriction" or "commitment") ||
                string.IsNullOrWhiteSpace(item.Description) || item.Amount < 0m ||
                string.IsNullOrWhiteSpace(item.Currency) || item.Currency.Length != 3 ||
                string.IsNullOrWhiteSpace(item.EvidenceReference) ||
                item.ItemType == "commitment" && !item.ExpectedSettlementDate.HasValue) ||
            restrictionsAndCommitments.GroupBy(item => $"{item.ItemType}|{item.Description}", StringComparer.Ordinal)
                .Any(group => group.Count() > 1))
            exceptions.Add("Cash-basis restrictions and commitments require unique types/descriptions, non-negative amounts, currency, evidence and settlement dates for commitments.");
        foreach (var item in restrictionsAndCommitments)
            if (item.Currency.Length == 3) ValidateCurrency(item.Currency);

        var budget = x.BudgetLines ?? Array.Empty<PublicSectorBudgetComparisonLine>();
        if (x.BudgetComparisonRequired)
        {
            if (!x.BudgetComparisonComplete || budget.Count == 0)
                exceptions.Add("An approved public budget requires a complete cash-basis budget-to-actual comparison schedule.");
            if (budget.Any(line => line.OriginalBudget < 0m || line.FinalBudget < 0m || line.Actual < 0m ||
                string.IsNullOrWhiteSpace(line.BudgetLineCode) || string.IsNullOrWhiteSpace(line.ApprovedBudgetReference) ||
                string.IsNullOrWhiteSpace(line.BudgetBasis) || string.IsNullOrWhiteSpace(line.EntityScopeReference) ||
                string.IsNullOrWhiteSpace(line.TimingBasis) ||
                (line.IsMaterialVariance && string.IsNullOrWhiteSpace(line.VarianceExplanation))) ||
                budget.GroupBy(line => line.BudgetLineCode, StringComparer.Ordinal).Any(group => group.Count() > 1))
                exceptions.Add("Cash-basis budget lines require unique approved original/final budgets, cash actuals, basis/entity/timing scope and explanations for material variances.");
            RequireLine(budgetStatement, "TOTAL_FINAL_BUDGET", budget.Sum(line => line.FinalBudget));
            RequireLine(budgetStatement, "TOTAL_ACTUAL", budget.Sum(line => line.Actual));
        }

        var requiredDisclosures = new[]
        {
            "cash-basis-accounting-policies", "cash-basis-cash-balances",
            "cash-basis-controlled-entities", "cash-basis-third-party-payments",
            "cash-basis-external-assistance", "cash-basis-budget-comparison",
            "cash-basis-restrictions-and-commitments"
        };
        var evidence = x.DisclosureEvidence ?? Array.Empty<FrameworkDisclosureEvidence>();
        if (evidence.Select(item => item.DisclosureCode).Distinct(StringComparer.Ordinal).Count() != evidence.Count ||
            requiredDisclosures.Any(code => !evidence.Any(item => item.DisclosureCode == code)))
            exceptions.Add("The cash-basis notes must include a distinct evidence record for each mandatory disclosure area.");
        foreach (var code in requiredDisclosures)
        {
            var matches = evidence.Where(value => value.DisclosureCode == code).ToArray();
            if (matches.Length != 1)
            {
                exceptions.Add($"Cash-basis disclosure {code} requires exactly one evidence record.");
                continue;
            }
            var item = matches[0];
            var notApplicable = item.Status == "not-applicable";
            if ((!notApplicable && item.Status != "prepared") ||
                (notApplicable && (code == "cash-basis-accounting-policies" || code == "cash-basis-cash-balances")) ||
                string.IsNullOrWhiteSpace(item.EvidenceReference) ||
                string.IsNullOrWhiteSpace(item.Rationale) || item.PreparedBy == Guid.Empty ||
                item.ReviewedBy == Guid.Empty || item.PreparedBy == item.ReviewedBy ||
                item.PreparedAt == default || item.ReviewedAt == default ||
                item.PreparedAt.Date > date.Date || item.ReviewedAt.Date > date.Date ||
                item.ReviewedAt < item.PreparedAt ||
                item.PeriodStart.Date != x.PeriodStart.Date || item.PeriodEnd.Date != x.PeriodEnd.Date ||
                !ValidDisclosureSchedule(item.ScheduleJson) || string.IsNullOrWhiteSpace(item.SourceFingerprint) ||
                !item.SourceReconciledToGl || (!item.ComparativeInformationIncluded &&
                    (!item.ComparativeNotRequiredWithRationale || string.IsNullOrWhiteSpace(item.Rationale))) ||
                !item.MaterialityAssessed || !item.CrossReferencesComplete)
                exceptions.Add($"Cash-basis disclosure {code} lacks reviewed, period-specific, reconciled schedule evidence or comparative treatment.");
            if (notApplicable && ((code == "cash-basis-third-party-payments" && thirdParty.Count > 0) ||
                (code == "cash-basis-external-assistance" && assistance.Count > 0) ||
                (code == "cash-basis-controlled-entities" && controlled.Count > 0) ||
                (code == "cash-basis-budget-comparison" && (x.BudgetComparisonRequired || budget.Count > 0)) ||
                (code == "cash-basis-restrictions-and-commitments" && restrictionsAndCommitments.Count > 0)))
                exceptions.Add($"Cash-basis disclosure {code} cannot be marked not applicable when related source transactions or statutory requirements exist.");
        }
        var disclosure = JsonSerializer.Serialize(new
        {
            standard = "Cash Basis IPSAS",
            periodStart = x.PeriodStart, periodEnd = x.PeriodEnd, x.Currency,
            openingCash = x.OpeningCash, cashReceipts = x.CashReceipts, cashPayments = x.CashPayments,
            closingCash = x.ClosingCash, cashReconciliationEvidenceReference = x.CashReconciliationEvidenceReference,
            thirdPartyPayments = thirdParty, externalAssistance = assistance, controlledEntities = controlled,
            restrictionsAndCommitments,
            budgetComparison = new { x.BudgetComparisonRequired, lines = budget },
            comparativePeriodStart = x.ComparativePeriodStart, comparativePeriodEnd = x.ComparativePeriodEnd,
            comparativeLines, comparativeSourceFingerprint = x.ComparativeSourceFingerprint,
            disclosures = evidence
        });
        return Result(rule, date, true, x.CashReceipts - x.CashPayments, x.ClosingCash,
            0m, 0m, 0m, exceptions.Count == 0, "Cash-basis statement of cash receipts and payments with notes and budget comparison",
            disclosure, exceptions);
    }

    private static FrameworkAdvancedAccountingResult ExecuteStatementPack(
        FrameworkAccountingPolicyRule rule, DateTime date, FrameworkStatementPackInput x)
    {
        if (x.FrameworkCode != rule.FrameworkCode || x.PeriodStart == default ||
            x.PeriodEnd < x.PeriodStart || string.IsNullOrWhiteSpace(x.Currency) ||
            string.IsNullOrWhiteSpace(x.SourceFingerprint))
            throw new InvalidOperationException("Statement pack requires matching framework, valid reporting period, currency and source fingerprint.");
        var exceptions = new List<string>();
        string[] requiredStatements = rule.FrameworkCode switch
        {
            "IFRS" or "IFRS_FOR_SME" => ["statement-of-financial-position", "statement-of-profit-or-loss-and-oci",
                "statement-of-changes-in-equity", "statement-of-cash-flows"],
            "US_GAAP" => ["balance-sheet", "income-statement", "statement-of-cash-flows", "statement-of-stockholders-equity"],
            "IPSAS_ACCRUAL" => ["statement-of-financial-position", "statement-of-financial-performance",
                "statement-of-changes-in-net-assets", "cash-flow-statement"],
            _ => throw new InvalidOperationException("No complete statement-set definition is registered for this framework.")
        };
        string[] requiredDisclosures = ["accounting-policies", "material-judgements", "estimation-uncertainty",
            "related-parties", "commitments-contingencies", "tax", "cash-and-cash-flows", "framework-specific"];
        var requiredDisclosureFields = new Dictionary<string, string[]>(StringComparer.Ordinal);
        if (rule.FrameworkCode == "IPSAS_ACCRUAL")
            requiredDisclosures = requiredDisclosures.Concat(new[]
            {
                "ipsas-budget-comparison", "ipsas-service-performance", "ipsas-non-exchange-revenue",
                "ipsas-social-benefits", "ipsas-service-concessions", "ipsas-heritage-assets",
                "ipsas-control-and-consolidation", "ipsas-public-sector-related-parties"
            }).ToArray();
        try
        {
            using var template = JsonDocument.Parse(rule.DisclosureTemplateJson);
            if (template.RootElement.ValueKind != JsonValueKind.Object)
                exceptions.Add("The approved statement/disclosure template must be a JSON object.");
            else
            {
                if (template.RootElement.TryGetProperty("requiredStatementCodes", out var statementCodes) &&
                    statementCodes.ValueKind == JsonValueKind.Array)
                {
                    var configuredCodes = statementCodes.EnumerateArray().ToArray();
                    var parsedCodes = configuredCodes.Where(value => value.ValueKind == JsonValueKind.String)
                        .Select(value => value.GetString() ?? string.Empty).ToArray();
                    if (configuredCodes.Length == 0 || parsedCodes.Length != configuredCodes.Length ||
                        parsedCodes.Any(string.IsNullOrWhiteSpace) ||
                        parsedCodes.Distinct(StringComparer.Ordinal).Count() != parsedCodes.Length)
                        exceptions.Add("requiredStatementCodes must be a non-empty array of unique, non-blank strings; invalid or duplicate entries cannot be silently ignored.");
                    else
                        requiredStatements = requiredStatements.Concat(parsedCodes)
                            .Distinct(StringComparer.Ordinal).ToArray();
                }
                else
                    exceptions.Add("The approved policy template does not define a valid requiredStatementCodes array.");
                if (template.RootElement.TryGetProperty("requiredDisclosureCodes", out var disclosureCodes) &&
                    disclosureCodes.ValueKind == JsonValueKind.Array)
                {
                    var configuredCodes = disclosureCodes.EnumerateArray().ToArray();
                    var parsedCodes = configuredCodes.Where(value => value.ValueKind == JsonValueKind.String)
                        .Select(value => value.GetString() ?? string.Empty).ToArray();
                    if (configuredCodes.Length == 0 || parsedCodes.Length != configuredCodes.Length ||
                        parsedCodes.Any(string.IsNullOrWhiteSpace) ||
                        parsedCodes.Distinct(StringComparer.Ordinal).Count() != parsedCodes.Length)
                        exceptions.Add("requiredDisclosureCodes must be a non-empty array of unique, non-blank strings; invalid or duplicate entries cannot be silently ignored.");
                    else
                        requiredDisclosures = requiredDisclosures.Concat(parsedCodes)
                            .Distinct(StringComparer.Ordinal).ToArray();
                }
                else
                    exceptions.Add("The approved policy template does not define a valid requiredDisclosureCodes array.");

                if (template.RootElement.TryGetProperty("requiredDisclosureFields", out var fieldMap))
                {
                    if (fieldMap.ValueKind != JsonValueKind.Object)
                        exceptions.Add("requiredDisclosureFields must be an object mapping disclosure codes to required field arrays.");
                    else
                    {
                        foreach (var fieldDefinition in fieldMap.EnumerateObject())
                        {
                            var fields = fieldDefinition.Value.ValueKind == JsonValueKind.Array
                                ? fieldDefinition.Value.EnumerateArray()
                                    .Select(value => value.ValueKind == JsonValueKind.String
                                        ? value.GetString() ?? string.Empty
                                        : string.Empty)
                                    .ToArray()
                                : Array.Empty<string>();
                            if (string.IsNullOrWhiteSpace(fieldDefinition.Name) ||
                                fields.Length == 0 || fields.Any(string.IsNullOrWhiteSpace) ||
                                fields.Distinct(StringComparer.Ordinal).Count() != fields.Length)
                            {
                                exceptions.Add($"Disclosure field schema for {fieldDefinition.Name} must contain unique, non-empty field names.");
                                continue;
                            }
                            requiredDisclosureFields[fieldDefinition.Name] = fields;
                        }
                    }
                }
            }
        }
        catch (JsonException)
        {
            exceptions.Add("The approved disclosure template is not valid JSON.");
        }
        var mandatoryFrameworkDisclosures = rule.FrameworkCode switch
        {
            "IFRS" => new[]
            {
                "ifrs-financial-instruments-classification-measurement", "ifrs-credit-risk-ecl",
                "ifrs-liquidity-risk-maturity", "ifrs-market-risk-sensitivity", "ifrs-fair-value-hierarchy",
                "ifrs-revenue-disaggregation-contract-balances", "ifrs-lease-maturity-and-expense",
                "ifrs-employee-benefit-plan-characteristics", "ifrs-employee-benefit-obligation-rollforward",
                "ifrs-actuarial-assumptions-sensitivity", "ifrs-employee-benefit-maturity",
                "ifrs-current-deferred-tax-reconciliation", "ifrs-ppe-class-movement",
                "ifrs-impairment-cgu-goodwill", "ifrs-provisions-movement-uncertainty",
                "ifrs-business-combinations-goodwill", "ifrs-consolidation-nci-restrictions",
                "ifrs-operating-segments", "ifrs-agriculture-biological-assets",
                "ifrs-government-grants-unfulfilled-conditions", "ifrs-investment-property-fair-value",
                "ifrs-intangible-assets-useful-life", "ifrs-foreign-currency-exchange-restrictions",
                "ifrs-hyperinflation-restatement-net-monetary-gain-loss",
                "ifrs-share-based-payment-arrangements", "ifrs-subsequent-events-going-concern",
                "ifrs-related-party-key-management", "ifrs-foreign-currency-exchange-differences",
                "ifrs-foreign-operation-translation-reserve", "ifrs-lack-of-exchangeability-estimated-rate-method",
                "ifrs-hyperinflation-price-index-and-cost-basis", "ifrs-hyperinflation-comparative-restatement",
                "ifrs18-operating-investing-financing-categories", "ifrs18-mpm-reconciliation-and-tax-nci-effects",
                "ifrs18-expense-by-nature-when-function-presented", "ifrs18-transition-comparative-restatement",
                "ifrs-policy-change-retrospective-restatement", "ifrs-estimate-changes-prospective-effects",
                "ifrs-prior-period-error-correction", "ifrs-first-time-adoption-exemptions-reconciliations"
            },
            "IFRS_FOR_SME" => new[]
            {
                "sme-financial-instruments-basic-and-complex", "sme-revenue-contracts",
                "sme-lease-classification-and-commitments", "sme-employee-benefits-defined-benefit",
                "sme-actuarial-assumptions-and-sensitivity", "sme-income-tax-current-deferred",
                "sme-ppe-and-investment-property", "sme-impairment-goodwill",
                "sme-provisions-contingencies", "sme-business-combinations-consolidation",
                "sme-foreign-currency-hyperinflation", "sme-government-grants-conditions",
                "sme-related-parties-key-management", "sme-share-based-payments",
                "sme-agriculture-biological-assets", "sme-subsequent-events-going-concern",
                "sme-accounting-estimates-errors-transitions", "sme-foreign-currency-exchange-differences",
                "sme-hyperinflation-price-index-and-comparatives", "sme-policy-change-and-error-correction",
                "sme-first-time-adoption-reconciliations", "sme-grant-conditions-and-unfulfilled-obligations"
            },
            "US_GAAP" => new[]
            {
                "usgaap-financial-instruments-credit-losses", "usgaap-fair-value-hierarchy",
                "usgaap-revenue-disaggregation-contract-balances", "usgaap-lease-costs-maturity",
                "usgaap-pension-obligation-plan-assets-assumptions", "usgaap-pension-cost-components",
                "usgaap-pension-sensitivity-and-future-cashflows", "usgaap-income-tax-rate-reconciliation",
                "usgaap-deferred-tax-valuation-allowance", "usgaap-ppe-depreciation-impairment",
                "usgaap-loss-contingencies", "usgaap-business-combinations-goodwill",
                "usgaap-consolidation-vie-nci", "usgaap-segment-reporting",
                "usgaap-foreign-currency-highly-inflationary", "usgaap-share-based-compensation",
                "usgaap-government-assistance-contributions", "usgaap-related-parties",
                "usgaap-subsequent-events-going-concern", "usgaap-employee-benefit-plan-status",
                "usgaap-foreign-currency-transaction-and-translation", "usgaap-highly-inflationary-remeasurement",
                "usgaap-contribution-conditions-restrictions-and-refunds", "usgaap-accounting-changes-errors-and-estimates"
            },
            "IPSAS_ACCRUAL" => new[]
            {
                "ipsas-budget-comparison", "ipsas-service-performance", "ipsas-non-exchange-revenue",
                "ipsas-transfer-expenses-binding-arrangements", "ipsas-social-benefits",
                "ipsas-service-concessions", "ipsas-heritage-assets", "ipsas-control-and-consolidation",
                "ipsas-public-sector-related-parties", "ipsas-public-sector-employee-benefits",
                "ipsas-public-sector-financial-instruments", "ipsas-public-sector-tax-and-transfers",
                "ipsas-public-sector-foreign-currency-hyperinflation",
                "ipsas-public-sector-provisions-contingencies", "ipsas-public-sector-inventory-ppe",
                "ipsas-public-sector-borrowing-costs", "ipsas-public-sector-segment-information",
                "ipsas-public-sector-events-after-reporting-date",
                "ipsas-public-sector-budget-to-actual-reconciliation", "ipsas47-recipient-binding-arrangements-and-obligations",
                "ipsas47-non-exchange-revenue-control-and-restrictions", "ipsas48-provider-binding-arrangements-and-transfer-expenses",
                "ipsas39-public-sector-actuarial-sensitivity-and-maturity", "ipsas4-foreign-currency-exchange-differences",
                "ipsas10-hyperinflation-price-index-and-comparative-restatement",
                "ipsas-public-sector-policy-transition-and-first-time-adoption"
            },
            _ => Array.Empty<string>()
        };
        requiredDisclosures = requiredDisclosures.Concat(mandatoryFrameworkDisclosures)
            .Distinct(StringComparer.Ordinal).ToArray();
        foreach (var schemaCode in requiredDisclosureFields.Keys.Where(code =>
                     !requiredDisclosures.Contains(code, StringComparer.Ordinal)))
            exceptions.Add($"Disclosure field schema for {schemaCode} must reference a required disclosure code.");
        if (rule.FrameworkCode == "IPSAS_ACCRUAL" && x.BudgetComparisonRequired)
            requiredStatements = requiredStatements.Append("statement-of-comparison-of-budget-and-actual-amounts").ToArray();
        if (requiredStatements.Length == 0 || requiredDisclosures.Length == 0)
            exceptions.Add("Approved statement and disclosure requirements cannot be empty.");
        var presentedStatements = (x.PresentedStatementCodes ?? x.Lines.Select(l => l.StatementCode).Distinct(StringComparer.Ordinal).ToArray())
            .ToHashSet(StringComparer.Ordinal);
        var missingStatements = requiredStatements.Where(code => !presentedStatements.Contains(code)).ToArray();
        if (missingStatements.Length > 0)
            exceptions.Add($"Required financial statements are missing: {string.Join(", ", missingStatements)}.");
        var completedDisclosures = (x.CompletedDisclosureCodes ?? Array.Empty<string>()).ToHashSet(StringComparer.Ordinal);
        if (x.Lines.GroupBy(line => new { line.StatementCode, line.LineCode }).Any(group => group.Count() > 1))
            exceptions.Add("Statement pack contains duplicate statement/line mappings; duplicate values cannot be silently aggregated.");
        if (x.Lines.Any(line => !requiredStatements.Contains(line.StatementCode, StringComparer.Ordinal)))
            exceptions.Add("Statement pack contains lines mapped to a statement code outside the approved framework template.");
        foreach (var statementCode in requiredStatements)
        {
            var statementLines = x.Lines.Where(line => line.StatementCode == statementCode).ToArray();
            if (statementLines.Length == 0)
                exceptions.Add($"Required statement {statementCode} has no mapped source lines.");
            if (statementLines.Any(line => !line.MappingApproved || !line.SourceReconciled ||
                string.IsNullOrWhiteSpace(line.SourceFingerprint)))
                exceptions.Add($"Statement {statementCode} contains an unapproved, unreconciled or untraceable source line.");
        }
        var positionStatement = rule.FrameworkCode == "US_GAAP" ? "balance-sheet" : "statement-of-financial-position";
        var performanceStatement = rule.FrameworkCode switch
        {
            "US_GAAP" => "income-statement",
            "IPSAS_ACCRUAL" => "statement-of-financial-performance",
            _ => "statement-of-profit-or-loss-and-oci"
        };
        var cashStatement = rule.FrameworkCode == "IPSAS_ACCRUAL" ? "cash-flow-statement" : "statement-of-cash-flows";
        var equityStatement = rule.FrameworkCode switch
        {
            "US_GAAP" => "statement-of-stockholders-equity",
            "IPSAS_ACCRUAL" => "statement-of-changes-in-net-assets",
            _ => "statement-of-changes-in-equity"
        };
        decimal? MappedAmount(string statementCode, string lineCode)
        {
            var matches = x.Lines.Where(line => line.StatementCode == statementCode && line.LineCode == lineCode).ToArray();
            // Duplicate mappings are reported above; do not throw or silently choose one.
            return matches.Length == 1 ? matches[0].Amount : null;
        }
        void RequireMappedAmount(string statementCode, string lineCode, decimal expectedAmount)
        {
            var actualAmount = MappedAmount(statementCode, lineCode);
            if (!actualAmount.HasValue ||
                Math.Round(actualAmount.Value, 2, MidpointRounding.AwayFromZero) !=
                Math.Round(expectedAmount, 2, MidpointRounding.AwayFromZero))
                exceptions.Add($"Statement line {statementCode}/{lineCode} does not reconcile to its approved framework reporting control total.");
        }
        RequireMappedAmount(positionStatement, "TOTAL_ASSETS", x.TotalAssets);
        RequireMappedAmount(positionStatement, "TOTAL_LIABILITIES", x.TotalLiabilities);
        RequireMappedAmount(positionStatement, "TOTAL_EQUITY", x.TotalEquity);
        RequireMappedAmount(cashStatement, "OPENING_CASH", x.OpeningCash);
        RequireMappedAmount(cashStatement, "NET_CASH_MOVEMENT", x.NetCashMovement);
        RequireMappedAmount(cashStatement, "FX_EFFECT_ON_CASH", x.FxEffectOnCash);
        RequireMappedAmount(cashStatement, "CLOSING_CASH", x.ClosingCash);
        RequireMappedAmount(equityStatement, "OPENING_EQUITY", x.OpeningEquity);
        RequireMappedAmount(equityStatement, "TOTAL_COMPREHENSIVE_INCOME", x.TotalComprehensiveIncome);
        RequireMappedAmount(equityStatement, "OWNER_TRANSACTIONS", x.OwnerTransactions);
        RequireMappedAmount(equityStatement, "CLOSING_EQUITY", x.ClosingEquity);
        if (rule.FrameworkCode != "US_GAAP")
            RequireMappedAmount(performanceStatement, "TOTAL_COMPREHENSIVE_INCOME", x.TotalComprehensiveIncome);

        var evidence = x.DisclosureEvidence ?? Array.Empty<FrameworkDisclosureEvidence>();
        completedDisclosures.UnionWith(evidence.Where(item => item.Status is "prepared" or "not-applicable")
            .Select(item => item.DisclosureCode));
        if (evidence.Any(item => !requiredDisclosures.Contains(item.DisclosureCode, StringComparer.Ordinal)))
            exceptions.Add("Disclosure evidence includes a code outside the approved framework-specific disclosure template.");
        foreach (var code in requiredDisclosures)
        {
            var entries = evidence.Where(item => item.DisclosureCode == code).ToArray();
            if (entries.Length != 1)
            {
                exceptions.Add($"Disclosure {code} requires exactly one prepared/not-applicable evidence record.");
                continue;
            }
            var item = entries[0];
            if (item.Status is not ("prepared" or "not-applicable") ||
                string.IsNullOrWhiteSpace(item.EvidenceReference) ||
                item.PreparedBy == Guid.Empty || item.ReviewedBy == Guid.Empty ||
                item.PreparedBy == item.ReviewedBy || item.PreparedAt == default ||
                item.ReviewedAt == default || item.PreparedAt > date || item.ReviewedAt > date ||
                item.ReviewedAt < item.PreparedAt ||
                item.Status == "not-applicable" && string.IsNullOrWhiteSpace(item.Rationale) ||
                item.PeriodStart.Date != x.PeriodStart.Date || item.PeriodEnd.Date != x.PeriodEnd.Date ||
                string.IsNullOrWhiteSpace(item.SourceFingerprint) ||
                !string.Equals(item.SourceFingerprint, x.SourceFingerprint, StringComparison.Ordinal) || !item.SourceReconciledToGl ||
                !item.MaterialityAssessed || !item.CrossReferencesComplete ||
                (!item.ComparativeInformationIncluded && !item.ComparativeNotRequiredWithRationale) ||
                !ValidDisclosureSchedule(item.ScheduleJson) ||
                requiredDisclosureFields.TryGetValue(code, out var requiredFields) &&
                    !DisclosureScheduleContainsFields(item.ScheduleJson, requiredFields))
                exceptions.Add($"Disclosure {code} has invalid evidence, unsupported status, missing rationale, period/source reconciliation, comparative information, materiality, cross-reference, required schedule fields or independent review.");
        }
        if (evidence.GroupBy(item => item.DisclosureCode, StringComparer.Ordinal).Any(group => group.Count() > 1))
            exceptions.Add("Disclosure evidence contains duplicate codes.");
        var missingDisclosures = requiredDisclosures.Where(code => !completedDisclosures.Contains(code)).ToArray();
        if (missingDisclosures.Length > 0)
            exceptions.Add($"Required notes/disclosures are missing from the completed disclosure register: {string.Join(", ", missingDisclosures)}.");
        if (!x.MaterialityAssessmentComplete)
            exceptions.Add("Disclosure materiality and aggregation/disaggregation assessment is incomplete.");
        if (!x.DisclosureCrossReferencesComplete)
            exceptions.Add("Cross-references between statement line items and supporting notes are incomplete.");
        if (!x.SourceSchedulesReconciled)
            exceptions.Add("Source schedules have not all been reconciled to the general ledger.");
        if (Math.Round(x.TotalAssets, 2) != Math.Round(x.TotalLiabilities + x.TotalEquity, 2))
            exceptions.Add("Statement of financial position does not balance.");
        if (Math.Round(x.TotalEquity, 2) != Math.Round(x.ClosingEquity, 2))
            exceptions.Add("Closing equity/net assets in the statement of changes does not agree to the statement of financial position.");
        if (Math.Round(x.ClosingCash, 2) != Math.Round(x.OpeningCash + x.NetCashMovement + x.FxEffectOnCash, 2))
            exceptions.Add("Cash flow does not reconcile opening to closing cash including FX effects.");
        if (Math.Round(x.ClosingEquity, 2) != Math.Round(x.OpeningEquity + x.TotalComprehensiveIncome + x.OwnerTransactions, 2))
            exceptions.Add("Changes in equity do not reconcile opening to closing equity.");
        var comparativeLines = x.ComparativeLines ?? Array.Empty<ComparativeStatementLineInput>();
        var currentPeriodDays = (x.PeriodEnd.Date - x.PeriodStart.Date).Days;
        var comparativePeriodDays = x.ComparativePeriodEnd == default || x.ComparativePeriodStart == default
            ? -1 : (x.ComparativePeriodEnd.Date - x.ComparativePeriodStart.Date).Days;
        if (!x.ComparativePeriodPresent || x.ComparativePeriodStart == default ||
            x.ComparativePeriodEnd == default || x.ComparativePeriodEnd.Date >= x.PeriodStart.Date ||
            comparativePeriodDays < 0 || Math.Abs(currentPeriodDays - comparativePeriodDays) > 1 ||
            string.IsNullOrWhiteSpace(x.ComparativeSourceFingerprint) || comparativeLines.Count == 0)
            exceptions.Add("Required comparative information requires a dated preceding comparative period, matching period length, source fingerprint and comparative statement-line schedules.");
        if (comparativeLines.GroupBy(line => new { line.StatementCode, line.LineCode })
                .Any(group => group.Count() > 1))
            exceptions.Add("Comparative statement lines contain duplicate statement/line mappings.");
        if (comparativeLines.Any(line => !requiredStatements.Contains(line.StatementCode, StringComparer.Ordinal) ||
            string.IsNullOrWhiteSpace(line.LineCode) || !line.MappingApproved || !line.SourceReconciled ||
            string.IsNullOrWhiteSpace(line.SourceFingerprint) ||
            !string.Equals(line.SourceFingerprint, x.ComparativeSourceFingerprint, StringComparison.Ordinal)))
            exceptions.Add("Comparative statement lines must use approved framework statement codes and carry reconciled, fingerprint-matched source evidence.");
        var currentLineKeys = x.Lines.Select(line => $"{line.StatementCode}|{line.LineCode}")
            .ToHashSet(StringComparer.Ordinal);
        var comparativeLineKeys = comparativeLines.Select(line => $"{line.StatementCode}|{line.LineCode}")
            .ToHashSet(StringComparer.Ordinal);
        if (!currentLineKeys.SetEquals(comparativeLineKeys))
            exceptions.Add("Comparative statement-line coverage does not match the current framework presentation mapping; missing and additional comparative lines must be explicitly represented.");
        decimal? ComparativeAmount(string statementCode, string lineCode)
        {
            var match = comparativeLines.SingleOrDefault(line =>
                line.StatementCode == statementCode && line.LineCode == lineCode);
            return match?.Amount;
        }
        var comparativePositionCode = rule.FrameworkCode == "US_GAAP" ? "balance-sheet" : "statement-of-financial-position";
        var comparativeCashCode = rule.FrameworkCode == "IPSAS_ACCRUAL" ? "cash-flow-statement" : "statement-of-cash-flows";
        var comparativeEquityCode = rule.FrameworkCode switch
        {
            "US_GAAP" => "statement-of-stockholders-equity",
            "IPSAS_ACCRUAL" => "statement-of-changes-in-net-assets",
            _ => "statement-of-changes-in-equity"
        };
        var comparativeAssets = ComparativeAmount(comparativePositionCode, "TOTAL_ASSETS");
        var comparativeLiabilities = ComparativeAmount(comparativePositionCode, "TOTAL_LIABILITIES");
        var comparativeEquity = ComparativeAmount(comparativePositionCode, "TOTAL_EQUITY");
        if (!comparativeAssets.HasValue || !comparativeLiabilities.HasValue || !comparativeEquity.HasValue ||
            Math.Round(comparativeAssets.Value, 2) != Math.Round(comparativeLiabilities.Value + comparativeEquity.Value, 2))
            exceptions.Add("Comparative statement of financial position is incomplete or does not balance.");
        var comparativeOpeningCash = ComparativeAmount(comparativeCashCode, "OPENING_CASH");
        var comparativeNetCash = ComparativeAmount(comparativeCashCode, "NET_CASH_MOVEMENT");
        var comparativeFxCash = ComparativeAmount(comparativeCashCode, "FX_EFFECT_ON_CASH");
        var comparativeClosingCash = ComparativeAmount(comparativeCashCode, "CLOSING_CASH");
        if (!comparativeOpeningCash.HasValue || !comparativeNetCash.HasValue ||
            !comparativeFxCash.HasValue || !comparativeClosingCash.HasValue ||
            Math.Round(comparativeClosingCash.Value, 2) != Math.Round(
                comparativeOpeningCash.Value + comparativeNetCash.Value + comparativeFxCash.Value, 2))
            exceptions.Add("Comparative cash flow does not reconcile opening to closing cash including FX effects.");
        var comparativeOpeningEquity = ComparativeAmount(comparativeEquityCode, "OPENING_EQUITY");
        var comparativeComprehensiveIncome = ComparativeAmount(comparativeEquityCode, "TOTAL_COMPREHENSIVE_INCOME");
        var comparativeOwnerTransactions = ComparativeAmount(comparativeEquityCode, "OWNER_TRANSACTIONS");
        var comparativeClosingEquity = ComparativeAmount(comparativeEquityCode, "CLOSING_EQUITY");
        if (!comparativeOpeningEquity.HasValue || !comparativeComprehensiveIncome.HasValue ||
            !comparativeOwnerTransactions.HasValue || !comparativeClosingEquity.HasValue ||
            Math.Round(comparativeClosingEquity.Value, 2) != Math.Round(
                comparativeOpeningEquity.Value + comparativeComprehensiveIncome.Value + comparativeOwnerTransactions.Value, 2))
            exceptions.Add("Comparative statement of changes in equity does not reconcile opening to closing equity.");

        if (!x.AccountingPoliciesNotePresent) exceptions.Add("Accounting policies note is missing.");
        if (!x.MaterialJudgementsNotePresent) exceptions.Add("Material judgements note is missing.");
        if (!x.EstimationUncertaintyNotePresent) exceptions.Add("Estimation uncertainty note is missing.");
        if (!x.RelatedPartyNotePresent) exceptions.Add("Related-party disclosures are missing.");
        if (!x.CommitmentsContingenciesNotePresent) exceptions.Add("Commitments and contingencies disclosures are missing.");
        if (!x.TaxNotePresent) exceptions.Add("Tax disclosure schedule is missing or not applicable with documented rationale.");
        if (!x.CashFlowNotePresent) exceptions.Add("Cash and cash-flow disclosure schedule is missing.");
        if (!x.FrameworkSpecificNotesComplete) exceptions.Add("Framework-specific notes and disclosure requirements are incomplete.");
        decimal budgetVarianceTotal = 0m;
        object[] budgetComparisonSchedule = Array.Empty<object>();
        if (x.BudgetComparisonRequired && !x.BudgetComparisonComplete)
            exceptions.Add("Required original/final budget comparison and basis reconciliation are incomplete.");
        if (rule.FrameworkCode == "IPSAS_ACCRUAL" && x.BudgetComparisonRequired)
        {
            var budgetLines = x.PublicSectorBudgetLines ?? Array.Empty<PublicSectorBudgetComparisonLine>();
            if (budgetLines.Count == 0 || budgetLines.Any(line =>
                string.IsNullOrWhiteSpace(line.BudgetLineCode) ||
                line.OriginalBudget < 0m || line.FinalBudget < 0m || line.Actual < 0m ||
                string.IsNullOrWhiteSpace(line.ApprovedBudgetReference) ||
                string.IsNullOrWhiteSpace(line.BudgetBasis) ||
                string.IsNullOrWhiteSpace(line.EntityScopeReference) ||
                string.IsNullOrWhiteSpace(line.TimingBasis) ||
                line.IsMaterialVariance && string.IsNullOrWhiteSpace(line.VarianceExplanation)) ||
                budgetLines.GroupBy(line => line.BudgetLineCode, StringComparer.Ordinal).Any(group => group.Count() != 1))
                exceptions.Add("IPSAS 24 budget comparison requires unique non-negative original/final budget and actual lines, approved evidence, comparable basis, entity/timing scope and explanations for material variances.");
            if (!x.BudgetAccountingBasisReconciliationComplete)
                exceptions.Add("IPSAS 24 budget-to-financial-statement accounting-basis reconciliation is incomplete.");
            if (!x.AppropriationToGlReconciliationComplete)
                exceptions.Add("Public-sector appropriation and expenditure balances are not reconciled to the general ledger.");
            if (budgetLines.Count > 0)
            {
                RequireMappedAmount("statement-of-comparison-of-budget-and-actual-amounts", "TOTAL_FINAL_BUDGET",
                    budgetLines.Sum(line => line.FinalBudget));
                RequireMappedAmount("statement-of-comparison-of-budget-and-actual-amounts", "TOTAL_ACTUAL",
                    budgetLines.Sum(line => line.Actual));
            }
            budgetVarianceTotal = budgetLines.Sum(line => line.Actual - line.FinalBudget);
            budgetComparisonSchedule = budgetLines.Select(line => (object)new
            {
                line.BudgetLineCode, line.OriginalBudget, line.FinalBudget, line.Actual,
                variance = line.Actual - line.FinalBudget, line.IsMaterialVariance,
                line.VarianceExplanation, line.ApprovedBudgetReference, line.BudgetBasis,
                line.EntityScopeReference, line.TimingBasis
            }).ToArray();
        }
        if (rule.FrameworkCode == "IPSAS_ACCRUAL" && !x.PublicSectorServicePerformanceDisclosuresComplete)
            exceptions.Add("IPSAS public-sector service-performance and accountability disclosures are incomplete.");
        var servicePerformance = x.PublicSectorServicePerformanceLines ?? Array.Empty<PublicSectorServicePerformanceLine>();
        if (rule.FrameworkCode == "IPSAS_ACCRUAL" && (servicePerformance.Count == 0 || servicePerformance.Any(line =>
            string.IsNullOrWhiteSpace(line.ServiceCode) || string.IsNullOrWhiteSpace(line.OutputMeasure) ||
            string.IsNullOrWhiteSpace(line.Unit) || string.IsNullOrWhiteSpace(line.EvidenceReference) ||
            line.Target < 0m || line.Actual < 0m || !line.IndependentlyReviewed)))
            exceptions.Add("Public-sector service-performance measures require non-negative targets/actuals, defined outputs, units, evidence and independent review.");
        if (rule.FrameworkCode == "IPSAS_ACCRUAL" && servicePerformance.GroupBy(line => line.ServiceCode, StringComparer.Ordinal).Any(group => group.Count() > 1))
            exceptions.Add("Public-sector service-performance schedule contains duplicate service codes.");
        if (x.Lines.Any(l => !l.MappingApproved || !l.SourceReconciled || string.IsNullOrWhiteSpace(l.SourceFingerprint)))
            exceptions.Add("One or more statement lines lack approved mapping, source reconciliation or provenance.");
        var disclosure = new
        {
            framework = rule.FrameworkCode, standardReference = rule.StandardReference,
            period = new { x.PeriodStart, x.PeriodEnd }, x.Currency, x.SourceFingerprint,
            statements = new { statementOfFinancialPosition = new { x.TotalAssets, x.TotalLiabilities, x.TotalEquity },
                cashFlow = new { x.OpeningCash, x.ClosingCash, x.NetCashMovement, x.FxEffectOnCash },
                changesInEquity = new { x.OpeningEquity, x.ClosingEquity, x.TotalComprehensiveIncome, x.OwnerTransactions } },
            requiredStatements, presentedStatements = presentedStatements.OrderBy(v => v, StringComparer.Ordinal),
            missingStatements, requiredDisclosures, completedDisclosures = completedDisclosures.OrderBy(v => v, StringComparer.Ordinal),
            missingDisclosures, disclosureEvidence = evidence, x.MaterialityAssessmentComplete, x.DisclosureCrossReferencesComplete, x.SourceSchedulesReconciled,
            lineCount = x.Lines.Count, mappedLineCount = x.Lines.Count(l => l.MappingApproved),
            sourceReconciledLineCount = x.Lines.Count(l => l.SourceReconciled),
            comparativePeriod = new { x.ComparativePeriodStart, x.ComparativePeriodEnd },
            comparativeSourceFingerprint = x.ComparativeSourceFingerprint,
            comparativeLineCount = comparativeLines.Count,
            comparativeMappedLineCount = comparativeLines.Count(line => line.MappingApproved),
            comparativeSourceReconciledLineCount = comparativeLines.Count(line => line.SourceReconciled),
            comparativeStatementTotals = new { assets = comparativeAssets, liabilities = comparativeLiabilities,
                equity = comparativeEquity, openingCash = comparativeOpeningCash, netCashMovement = comparativeNetCash,
                fxEffectOnCash = comparativeFxCash, closingCash = comparativeClosingCash,
                openingEquity = comparativeOpeningEquity, comprehensiveIncome = comparativeComprehensiveIncome,
                ownerTransactions = comparativeOwnerTransactions, closingEquity = comparativeClosingEquity },
            comparativeLines,
            notes = new { x.ComparativePeriodPresent, x.AccountingPoliciesNotePresent,
                x.MaterialJudgementsNotePresent, x.EstimationUncertaintyNotePresent, x.RelatedPartyNotePresent,
                x.CommitmentsContingenciesNotePresent, x.TaxNotePresent, x.CashFlowNotePresent,
                x.FrameworkSpecificNotesComplete, x.BudgetComparisonRequired, x.BudgetComparisonComplete,
                x.BudgetAccountingBasisReconciliationComplete, x.AppropriationToGlReconciliationComplete,
                x.PublicSectorServicePerformanceDisclosuresComplete },
            publicSectorBudget = new { lines = budgetComparisonSchedule, totalVariance = budgetVarianceTotal },
            publicSectorServicePerformance = servicePerformance,
            exceptions
        };
        return Result(rule, date, true, 0, x.TotalAssets, 0, 0, 0, exceptions.Count == 0,
            "Framework-specific five-statement pack with source-linked disclosure checklist; issuance blocked when any required reconciliation or note is incomplete",
            disclosure, exceptions);
    }

    private static FrameworkAdvancedAccountingResult Result(
        FrameworkAccountingPolicyRule rule, DateTime date, bool recognised, decimal recognisedAmount,
        decimal carrying, decimal equity, decimal oci, decimal exchangeDifference, bool complete,
        string presentation, object disclosure, IReadOnlyList<string> exceptions) =>
        new(rule.FrameworkCode, rule.TopicCode, rule.ExecutableTreatmentCode ?? "",
            date.Date, recognised, recognisedAmount, carrying, equity, oci, exchangeDifference,
            complete, presentation, JsonSerializer.Serialize(disclosure, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            exceptions);

    private static void ValidateCurrency(string currency)
    {
        if (string.IsNullOrWhiteSpace(currency) || currency.Length != 3 ||
            currency.Any(ch => ch < 'A' || ch > 'Z'))
            throw new InvalidOperationException("Currency codes must be uppercase ISO 4217 three-letter codes.");
    }
}
