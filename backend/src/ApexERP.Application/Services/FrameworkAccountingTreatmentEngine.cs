using System.Text.Json;

namespace ApexERP.Application.Services;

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
    bool VariableConsiderationConstrained = false);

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
    decimal ContractLiability = 0m);

/// <summary>
/// Deterministic first-slice framework engine. Only the explicit framework/topic treatment
/// codes listed here are executable; all other topics fail closed. This engine does not
/// establish complete framework compliance or replace independent accounting review.
/// </summary>
public static class FrameworkAccountingTreatmentEngine
{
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

    private static readonly HashSet<string> ProvisionTreatments = new(StringComparer.Ordinal)
    {
        "ifrs.provisions.best-estimate-present-value",
        "ifrs-sme.provisions.best-estimate-present-value",
        "us-gaap.provisions.probable-estimable-undiscounted",
        "ipsas.provisions.best-estimate-present-value"
    };

    private static readonly HashSet<string> PpeTreatments = new(StringComparer.Ordinal)
    {
        "ifrs.ppe.cost-model.straight-line",
        "ifrs-sme.ppe.cost-model.straight-line",
        "us-gaap.ppe.cost-model.straight-line",
        "ipsas.ppe.cost-model.straight-line"
    };

    public static bool IsSupported(string framework, string topic, string treatmentCode) =>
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
        topic == "provisions" && ProvisionTreatments.Contains(treatmentCode) &&
            ((framework == "IFRS" && treatmentCode.StartsWith("ifrs.", StringComparison.Ordinal)) ||
             (framework == "IFRS_FOR_SME" && treatmentCode.StartsWith("ifrs-sme.", StringComparison.Ordinal)) ||
             (framework == "US_GAAP" && treatmentCode.StartsWith("us-gaap.", StringComparison.Ordinal)) ||
             (framework == "IPSAS_ACCRUAL" && treatmentCode.StartsWith("ipsas.", StringComparison.Ordinal))) ||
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
        var contractAsset = 0m;
        var contractLiability = 0m;
        var presentation = string.Empty;
        object disclosure;

        if (rule.TopicCode == "inventory")
        {
            recognised = input.ControlObtained && input.CostReliablyMeasurable;
            recognitionBasis = "Recognise inventory when control has been obtained and cost can be measured reliably; the entity must evidence the applicable framework-specific control and cost conclusions.";
            presentation = "Current assets — inventories";
            if (recognised)
            {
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
                    var costingMethod = input.InventoryCostingMethod.Trim();
                    if (rule.FrameworkCode != "US_GAAP" &&
                        string.Equals(costingMethod, "LIFO", StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("LIFO is not supported by the selected framework's inventory costing treatment.");
                    if (rule.FrameworkCode == "US_GAAP" &&
                        (string.Equals(costingMethod, "LIFO", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(costingMethod, "Retail", StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidOperationException("US GAAP LIFO and retail-method inventory are outside this non-LIFO lower-of-cost-and-NRV treatment; use a separately validated lower-of-cost-or-market treatment.");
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
            recognised, recognitionBasis, input.Cost, depreciation, impairment,
            carryingAmount, presentation, input.Currency.Trim().ToUpperInvariant(),
            JsonSerializer.Serialize(disclosure, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
            "Executable calculation for this explicitly mapped topic only. It is not a complete framework engine, statutory compliance opinion or independent accounting certification.",
            recognisedAmount, contractAsset, contractLiability);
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
