using ApexERP.Application.Services;
using Xunit;

namespace ApexERP.Tests;

public sealed class FrameworkAccountingTreatmentEngineTests
{
    private static FrameworkAccountingPolicyRule Policy(
        string framework, string topic, string treatmentCode) =>
        new(
            RuleId: Guid.NewGuid(), CompanyId: Guid.NewGuid(), FrameworkCode: framework,
            JurisdictionCode: "GB", StandardEdition: "2025", Version: 1,
            TopicCode: topic, StandardReference: "Approved entity policy reference",
            EffectiveFrom: new DateTime(2025, 1, 1), EffectiveTo: null,
            RecognitionPolicy: "Recognition criteria approved for the entity and period.",
            MeasurementPolicy: "Measurement treatment approved for the entity and period.",
            PresentationPolicy: "Presentation classification approved for the entity and period.",
            DisclosureTemplateJson: "{}", PolicyRationale: "Documented accounting policy rationale.",
            SourceUrl: "https://www.example.org/accounting-policy", IsLocalOverride: false,
            LocalAuthority: null, LocalInstrumentReference: null, LocalPronouncementReference: null,
            Status: "Published", CreatedBy: Guid.NewGuid(), CreatedAt: new DateTime(2025, 1, 1),
            ReviewedBy: Guid.NewGuid(), ReviewedAt: new DateTime(2025, 1, 2),
            ApprovedBy: Guid.NewGuid(), ApprovedAt: new DateTime(2025, 1, 3),
            PublishedAt: new DateTime(2025, 1, 4),
            ExecutableTreatmentCode: treatmentCode, TreatmentParametersJson: "{\"roundingScale\":2,\"remeasurementPresentation\":\"oci\"}");

    [Theory]
    [InlineData("IFRS", "ifrs.inventory.lower-cost-nrv")]
    [InlineData("IFRS_FOR_SME", "ifrs-sme.inventory.lower-cost-nrv")]
    [InlineData("US_GAAP", "us-gaap.inventory.non-lifo.lower-cost-nrv")]
    [InlineData("IPSAS_ACCRUAL", "ipsas.inventory.exchange.lower-cost-nrv")]
    public void Inventory_treatments_recognise_and_measure_lower_of_cost_and_nrv(
        string framework, string treatmentCode)
    {
        var policy = Policy(framework, "inventory", treatmentCode);
        var result = FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2025, 12, 31),
            new FrameworkAccountingEngineInput(100m, "USD", ControlObtained: true,
                CostReliablyMeasurable: true, NetRealisableValue: 85m, InventoryValuationEvidenceReference: "INV-VALUATION-001"));

        Assert.True(result.Recognised);
        Assert.Equal(85m, result.MeasuredCarryingAmount);
        Assert.Equal(15m, result.ImpairmentLoss);
        Assert.Equal("Current assets — inventories", result.PresentationClassification);
        Assert.Contains("\"writeDown\":15", result.DisclosureScheduleJson);
    }

    [Fact]
    public void Inventory_is_not_recognised_without_control()
    {
        var result = FrameworkAccountingTreatmentEngine.Execute(
            Policy("IFRS", "inventory", "ifrs.inventory.lower-cost-nrv"),
            new DateTime(2025, 12, 31),
            new FrameworkAccountingEngineInput(100m, "USD", ControlObtained: false,
                CostReliablyMeasurable: true, NetRealisableValue: 85m, InventoryValuationEvidenceReference: "INV-VALUATION-001"));

        Assert.False(result.Recognised);
        Assert.Equal(0m, result.MeasuredCarryingAmount);
    }

    [Fact]
    public void US_GAAP_LIFO_inventory_fails_closed_in_the_non_LIFO_treatment()
    {
        var policy = Policy("US_GAAP", "inventory", "us-gaap.inventory.non-lifo.lower-cost-nrv");
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2025, 12, 31),
                new FrameworkAccountingEngineInput(100m, "USD", ControlObtained: true,
                    CostReliablyMeasurable: true, NetRealisableValue: 85m, InventoryValuationEvidenceReference: "INV-VALUATION-001",
                    InventoryCostingMethod: "LIFO")));
    }

    [Theory]
    [InlineData("IFRS", "ifrs.inventory.lower-cost-nrv")]
    [InlineData("IFRS_FOR_SME", "ifrs-sme.inventory.lower-cost-nrv")]
    [InlineData("US_GAAP", "us-gaap.inventory.non-lifo.lower-cost-nrv")]
    [InlineData("IPSAS_ACCRUAL", "ipsas.inventory.exchange.lower-cost-nrv")]
    public void Inventory_rejects_cost_formulas_without_an_executable_framework_treatment(
        string framework, string treatmentCode)
    {
        foreach (var unsupported in new[] { "Standard Cost", "Moving Average", "", "   " })
        {
            Assert.Throws<InvalidOperationException>(() =>
                FrameworkAccountingTreatmentEngine.Execute(
                    Policy(framework, "inventory", treatmentCode), new DateTime(2025, 12, 31),
                    new FrameworkAccountingEngineInput(100m, "USD", ControlObtained: true,
                        CostReliablyMeasurable: true, NetRealisableValue: 85m, InventoryValuationEvidenceReference: "INV-VALUATION-001",
                        InventoryCostingMethod: unsupported)));
        }
    }

    [Theory]
    [InlineData("FIFO")]
    [InlineData("Weighted Average")]
    [InlineData("Specific Identification")]
    public void Inventory_accepts_only_the_explicitly_supported_cost_formulas(string costingMethod)
    {
        var result = FrameworkAccountingTreatmentEngine.Execute(
            Policy("IFRS", "inventory", "ifrs.inventory.lower-cost-nrv"), new DateTime(2025, 12, 31),
            new FrameworkAccountingEngineInput(100m, "USD", ControlObtained: true,
                CostReliablyMeasurable: true, NetRealisableValue: 85m, InventoryValuationEvidenceReference: "INV-VALUATION-001",
                InventoryCostingMethod: costingMethod,
                InventorySpecificIdentificationJustified: costingMethod == "Specific Identification",
                InventorySpecificIdentificationEvidenceReference:
                    costingMethod == "Specific Identification" ? "PROJECT-SEGREGATION-001" : null));
        Assert.Equal(85m, result.MeasuredCarryingAmount);
    }

    [Fact]
    public void Inventory_specific_identification_requires_project_or_noninterchangeable_item_evidence()
    {
        var policy = Policy("IFRS", "inventory", "ifrs.inventory.lower-cost-nrv");
        var input = new FrameworkAccountingEngineInput(100m, "USD", ControlObtained: true,
            CostReliablyMeasurable: true, NetRealisableValue: 85m, InventoryValuationEvidenceReference: "INV-VALUATION-001",
            InventoryCostingMethod: "Specific Identification");
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2025, 12, 31), input));

        var evidenced = input with
        {
            InventorySpecificIdentificationJustified = true,
            InventorySpecificIdentificationEvidenceReference = "PROJECT-SEGREGATION-001"
        };
        var result = FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2025, 12, 31), evidenced);
        Assert.Equal(85m, result.MeasuredCarryingAmount);
        Assert.Contains("PROJECT-SEGREGATION-001", result.DisclosureScheduleJson);
    }

    [Fact]
    public void IPSAS_non_exchange_inventory_uses_current_replacement_cost()
    {
        var result = FrameworkAccountingTreatmentEngine.Execute(
            Policy("IPSAS_ACCRUAL", "inventory", "ipsas.inventory.nonexchange.lower-cost-current-replacement-cost"),
            new DateTime(2025, 12, 31),
            new FrameworkAccountingEngineInput(100m, "USD", ControlObtained: true,
                CostReliablyMeasurable: true, CurrentReplacementCost: 70m, InventoryValuationEvidenceReference: "IPSAS-REPLACEMENT-COST-001"));

        Assert.Equal(70m, result.MeasuredCarryingAmount);
        Assert.Equal(30m, result.ImpairmentLoss);
        Assert.Contains("current-replacement-cost", result.DisclosureScheduleJson);
    }

    [Theory]
    [InlineData("IFRS", "ifrs.ppe.cost-model.straight-line")]
    [InlineData("IFRS_FOR_SME", "ifrs-sme.ppe.cost-model.straight-line")]
    [InlineData("US_GAAP", "us-gaap.ppe.cost-model.straight-line")]
    [InlineData("IPSAS_ACCRUAL", "ipsas.ppe.cost-model.straight-line")]
    public void PPE_cost_model_calculates_straight_line_depreciation_and_carrying_amount(
        string framework, string treatmentCode)
    {
        var result = FrameworkAccountingTreatmentEngine.Execute(
            Policy(framework, "ppe", treatmentCode), new DateTime(2025, 12, 31),
            new FrameworkAccountingEngineInput(1200m, "USD",
                ProbableFutureBenefitsOrServicePotential: true,
                CostReliablyMeasurable: true, ResidualValue: 0m,
                UsefulLifeMonths: 120, ElapsedMonths: 12,
                AccumulatedDepreciation: 100m, ImpairmentLoss: 50m));

        Assert.True(result.Recognised);
        Assert.Equal(120m, result.PeriodDepreciation);
        Assert.Equal(50m, result.ImpairmentLoss);
        Assert.Equal(930m, result.MeasuredCarryingAmount);
        Assert.Equal("Non-current assets — property, plant and equipment", result.PresentationClassification);
    }

    [Theory]
    [InlineData("IFRS", "ifrs.provisions.best-estimate-present-value")]
    [InlineData("IFRS_FOR_SME", "ifrs-sme.provisions.best-estimate-present-value")]
    [InlineData("IPSAS_ACCRUAL", "ipsas.provisions.best-estimate-present-value")]
    public void Provision_treatments_measure_discounted_best_estimate_when_time_value_is_material(
        string framework, string treatmentCode)
    {
        var result = FrameworkAccountingTreatmentEngine.Execute(
            Policy(framework, "provisions", treatmentCode), new DateTime(2025, 12, 31),
            new FrameworkAccountingEngineInput(0m, "USD",
                CostReliablyMeasurable: true, PresentObligationExists: true,
                ProbableOutflow: true, ProvisionBestEstimate: 1000m,
                DiscountRate: 0.10m, SettlementYears: 2m, DiscountingMaterial: true));

        Assert.True(result.Recognised);
        Assert.Equal(826.45m, result.MeasuredCarryingAmount);
        Assert.Equal("Non-current liabilities — provisions", result.PresentationClassification);
        Assert.Contains("\"discountingApplied\":true", result.DisclosureScheduleJson);
    }

    [Fact]
    public void US_GAAP_provision_uses_undiscounted_probable_and_estimable_model()
    {
        var result = FrameworkAccountingTreatmentEngine.Execute(
            Policy("US_GAAP", "provisions", "us-gaap.provisions.probable-estimable-undiscounted"),
            new DateTime(2025, 12, 31),
            new FrameworkAccountingEngineInput(0m, "USD",
                CostReliablyMeasurable: true, UnderlyingConditionExists: true,
                ProbableOutflow: true, ProvisionBestEstimate: 1000m));

        Assert.True(result.Recognised);
        Assert.Equal(1000m, result.MeasuredCarryingAmount);
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingTreatmentEngine.Execute(
                Policy("US_GAAP", "provisions", "us-gaap.provisions.probable-estimable-undiscounted"),
                new DateTime(2025, 12, 31),
                new FrameworkAccountingEngineInput(0m, "USD",
                    CostReliablyMeasurable: true, UnderlyingConditionExists: true,
                    ProbableOutflow: true, ProvisionBestEstimate: 1000m,
                    DiscountRate: 0.10m, SettlementYears: 2m, DiscountingMaterial: true)));
    }

    [Fact]
    public void Provision_is_not_recognised_without_a_present_obligation()
    {
        var result = FrameworkAccountingTreatmentEngine.Execute(
            Policy("IFRS", "provisions", "ifrs.provisions.best-estimate-present-value"),
            new DateTime(2025, 12, 31),
            new FrameworkAccountingEngineInput(0m, "USD",
                CostReliablyMeasurable: true, PresentObligationExists: false,
                ProbableOutflow: true, ProvisionBestEstimate: 1000m));

        Assert.False(result.Recognised);
        Assert.Equal(0m, result.MeasuredCarryingAmount);
    }

    [Fact]
    public void Engine_rejects_unmapped_topics_instead_of_falling_back_to_narrative_policy()
    {
        var policy = Policy("IFRS", "revenue", "ifrs.revenue.general");
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2025, 12, 31),
                new FrameworkAccountingEngineInput(100m, "USD")));
    }

    [Theory]
    [InlineData("IFRS", "ifrs.revenue.ifrs15.performance-obligation")]
    [InlineData("IFRS_FOR_SME", "ifrs-sme.revenue.section23.performance-obligation")]
    [InlineData("US_GAAP", "us-gaap.revenue.asc606.performance-obligation")]
    [InlineData("IPSAS_ACCRUAL", "ipsas.revenue.ipsas47.exchange-performance-obligation")]
    public void Revenue_engine_recognises_over_time_and_reconciles_contract_asset(
        string framework, string treatmentCode)
    {
        var result = FrameworkAccountingTreatmentEngine.Execute(
            Policy(framework, "revenue", treatmentCode), new DateTime(2025, 12, 31),
            new FrameworkAccountingEngineInput(0m, "USD",
                ContractExists: true, CollectabilityProbable: true,
                PerformanceObligationSatisfied: true, OverTimeRecognition: true,
                ProgressPercentage: 50m, TransactionPrice: 1200m,
                BillingToDate: 500m, VariableConsiderationPresent: true,
                VariableConsiderationConstrained: true));

        Assert.True(result.Recognised);
        Assert.Equal(600m, result.RecognisedAmount);
        Assert.Equal(100m, result.ContractAsset);
        Assert.Equal(0m, result.ContractLiability);
        Assert.Equal(100m, result.MeasuredCarryingAmount);
        Assert.Contains("\"recognisedRevenue\":600", result.DisclosureScheduleJson);
    }

    [Fact]
    public void Revenue_engine_recognises_point_in_time_only_after_control_transfers()
    {
        var policy = Policy("IFRS", "revenue", "ifrs.revenue.ifrs15.performance-obligation");
        var result = FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2025, 12, 31),
            new FrameworkAccountingEngineInput(0m, "USD",
                ContractExists: true, CollectabilityProbable: true,
                PerformanceObligationSatisfied: true, ControlTransferred: true,
                TransactionPrice: 900m, BillingToDate: 1000m));

        Assert.True(result.Recognised);
        Assert.Equal(900m, result.RecognisedAmount);
        Assert.Equal(0m, result.ContractAsset);
        Assert.Equal(100m, result.ContractLiability);
    }

    [Fact]
    public void Revenue_engine_withholds_recognition_when_contract_or_collectability_gate_fails()
    {
        var policy = Policy("IFRS", "revenue", "ifrs.revenue.ifrs15.performance-obligation");
        var result = FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2025, 12, 31),
            new FrameworkAccountingEngineInput(0m, "USD",
                ContractExists: false, CollectabilityProbable: true,
                PerformanceObligationSatisfied: true, ControlTransferred: true,
                TransactionPrice: 900m, BillingToDate: 200m));

        Assert.False(result.Recognised);
        Assert.Equal(0m, result.RecognisedAmount);
        Assert.Equal(200m, result.ContractLiability);
    }

    [Fact]
    public void Revenue_engine_rejects_unconstrained_variable_consideration_and_invalid_progress()
    {
        var policy = Policy("IFRS", "revenue", "ifrs.revenue.ifrs15.performance-obligation");
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2025, 12, 31),
                new FrameworkAccountingEngineInput(0m, "USD", ContractExists: true,
                    CollectabilityProbable: true, PerformanceObligationSatisfied: true,
                    ControlTransferred: true, TransactionPrice: 900m, VariableConsiderationPresent: true,
                    VariableConsiderationConstrained: false)));
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2025, 12, 31),
                new FrameworkAccountingEngineInput(0m, "USD", ContractExists: true,
                    CollectabilityProbable: true, PerformanceObligationSatisfied: true,
                    OverTimeRecognition: true, ProgressPercentage: 101m,
                    TransactionPrice: 900m)));
    }

    [Theory]
    [InlineData("IFRS", "ifrs.leases.lessee.right-of-use")]
    [InlineData("IFRS_FOR_SME", "ifrs-sme.leases.finance-lease")]
    [InlineData("US_GAAP", "us-gaap.leases.finance-lease")]
    [InlineData("IPSAS_ACCRUAL", "ipsas.leases.lessee.right-of-use")]
    public void Lease_engine_measures_right_of_use_asset_and_amortised_lease_liability(
        string framework, string treatmentCode)
    {
        var result = FrameworkAccountingTreatmentEngine.Execute(
            Policy(framework, "leases", treatmentCode), new DateTime(2025, 12, 31),
            new FrameworkAccountingEngineInput(0m, "USD",
                LeaseMonthlyPayment: 100m, LeaseTermMonths: 60, LeaseElapsedMonths: 12,
                LeaseAnnualDiscountRate: 0.12m, LeaseInitialDirectCosts: 50m,
                LeaseIncentives: 10m, LeaseRestorationObligation: 20m,
                LeaseFinanceClassification: true));

        var monthlyRate = 0.01m;
        var growth = (decimal)Math.Pow((double)(1m + monthlyRate), 60);
        var initialLiability = Math.Round(100m * (1m - 1m / growth) / monthlyRate, 2);
        var liabilityAfterTwelve = Math.Round(initialLiability *
            (decimal)Math.Pow((double)(1m + monthlyRate), 12) -
            100m * ((decimal)Math.Pow((double)(1m + monthlyRate), 12) - 1m) / monthlyRate, 2);
        var initialRou = initialLiability + 50m + 20m - 10m;
        var expectedRou = initialRou - Math.Round(initialRou * 12m / 60m, 2);

        Assert.True(result.Recognised);
        Assert.Equal(expectedRou, result.RightOfUseAsset);
        Assert.Equal(liabilityAfterTwelve, result.LeaseLiability);
        Assert.Equal(result.RightOfUseAsset, result.MeasuredCarryingAmount);
        Assert.True(result.LeaseInterestExpense > 0m);
        Assert.Contains("\"currentLeaseLiability\"", result.DisclosureScheduleJson);
        Assert.Contains("\"nonCurrentLeaseLiability\"", result.DisclosureScheduleJson);
    }

    [Fact]
    public void Lease_engine_rejects_unclassified_operating_lease_for_sme_and_us_gaap()
    {
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingTreatmentEngine.Execute(
                Policy("IFRS_FOR_SME", "leases", "ifrs-sme.leases.finance-lease"),
                new DateTime(2025, 12, 31),
                new FrameworkAccountingEngineInput(0m, "USD",
                    LeaseMonthlyPayment: 100m, LeaseTermMonths: 36,
                    LeaseAnnualDiscountRate: 0.08m)));
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingTreatmentEngine.Execute(
                Policy("US_GAAP", "leases", "us-gaap.leases.finance-lease"),
                new DateTime(2025, 12, 31),
                new FrameworkAccountingEngineInput(0m, "USD",
                    LeaseMonthlyPayment: 100m, LeaseTermMonths: 36,
                    LeaseAnnualDiscountRate: 0.08m)));
    }

    [Fact]
    public void Lease_engine_fails_closed_for_exemptions_variable_payments_and_invalid_terms()
    {
        var policy = Policy("IFRS", "leases", "ifrs.leases.lessee.right-of-use");
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2025, 12, 31),
                new FrameworkAccountingEngineInput(0m, "USD", LeaseMonthlyPayment: 100m,
                    LeaseTermMonths: 36, LeaseAnnualDiscountRate: 0.08m,
                    LeaseExemptionApplied: true)));
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2025, 12, 31),
                new FrameworkAccountingEngineInput(0m, "USD", LeaseMonthlyPayment: 100m,
                    LeaseTermMonths: 36, LeaseAnnualDiscountRate: 0.08m,
                    LeaseVariablePayments: true)));
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2025, 12, 31),
                new FrameworkAccountingEngineInput(0m, "USD", LeaseMonthlyPayment: 100m,
                    LeaseTermMonths: 0, LeaseAnnualDiscountRate: 0.08m)));
    }


    [Theory]
    [InlineData("IFRS", "ifrs.impairment.ias36.recoverable-amount")]
    [InlineData("IFRS_FOR_SME", "ifrs-sme.impairment.section27.recoverable-amount")]
    [InlineData("IPSAS_ACCRUAL", "ipsas.impairment.ipsas21-26.recoverable-service-amount")]
    public void Impairment_engine_measures_recoverable_amount_for_ifrs_sme_and_ipsas(
        string framework, string treatmentCode)
    {
        var result = FrameworkAccountingTreatmentEngine.Execute(
            Policy(framework, "impairment", treatmentCode), new DateTime(2025, 12, 31),
            new FrameworkAccountingEngineInput(0m, "USD",
                ImpairmentCarryingAmount: 1000m,
                ImpairmentFairValueLessCostsOfDisposal: 700m,
                ImpairmentValueInUse: 750m,
                ImpairmentAssetIsCashGenerating: framework != "IPSAS_ACCRUAL"));

        Assert.True(result.Recognised);
        Assert.Equal(1000m, result.GrossCost);
        Assert.Equal(250m, result.ImpairmentLoss);
        Assert.Equal(750m, result.MeasuredCarryingAmount);
        Assert.Contains("\"recoverableAmount\":750", result.DisclosureScheduleJson);
    }

    [Fact]
    public void Us_gaap_impairment_applies_undiscounted_cash_flow_recoverability_screen()
    {
        var policy = Policy("US_GAAP", "impairment", "us-gaap.impairment.asc360.held-and-used");
        var passing = FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2025, 12, 31),
            new FrameworkAccountingEngineInput(0m, "USD", ImpairmentCarryingAmount: 1000m,
                ImpairmentUndiscountedCashFlows: 1100m, ImpairmentFairValue: 700m));
        Assert.Equal(0m, passing.ImpairmentLoss);
        Assert.Equal(1000m, passing.MeasuredCarryingAmount);

        var failing = FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2025, 12, 31),
            new FrameworkAccountingEngineInput(0m, "USD", ImpairmentCarryingAmount: 1000m,
                ImpairmentUndiscountedCashFlows: 900m, ImpairmentFairValue: 700m));
        Assert.Equal(300m, failing.ImpairmentLoss);
        Assert.Equal(700m, failing.MeasuredCarryingAmount);
    }

    [Fact]
    public void Impairment_engine_rejects_missing_and_negative_valuation_evidence()
    {
        var ifrs = Policy("IFRS", "impairment", "ifrs.impairment.ias36.recoverable-amount");
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingTreatmentEngine.Execute(ifrs, new DateTime(2025, 12, 31),
                new FrameworkAccountingEngineInput(0m, "USD", ImpairmentCarryingAmount: 1000m)));
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingTreatmentEngine.Execute(ifrs, new DateTime(2025, 12, 31),
                new FrameworkAccountingEngineInput(0m, "USD", ImpairmentCarryingAmount: 1000m,
                    ImpairmentFairValueLessCostsOfDisposal: -1m)));
        var us = Policy("US_GAAP", "impairment", "us-gaap.impairment.asc360.held-and-used");
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingTreatmentEngine.Execute(us, new DateTime(2025, 12, 31),
                new FrameworkAccountingEngineInput(0m, "USD", ImpairmentCarryingAmount: 1000m,
                    ImpairmentUndiscountedCashFlows: 900m)));
    }

    [Theory]
    [InlineData("IFRS", "ifrs.employee-benefits.ias19")]
    [InlineData("IFRS_FOR_SME", "ifrs-sme.employee-benefits.section28")]
    [InlineData("US_GAAP", "us-gaap.employee-benefits.asc715")]
    [InlineData("IPSAS_ACCRUAL", "ipsas.employee-benefits.ipsas39")]
    public void Employee_benefit_defined_contribution_is_recognised_for_service_rendered(
        string framework, string treatmentCode)
    {
        var result = FrameworkAccountingTreatmentEngine.Execute(
            Policy(framework, "employee-benefits", treatmentCode), new DateTime(2026, 12, 31),
            new FrameworkAccountingEngineInput(0m, "USD",
                EmployeeBenefitServiceRendered: true, EmployeeBenefitServiceEvidenceReference: "PAYROLL-SERVICE-2026-12", EmployeeBenefitCategory: "defined-contribution",
                EmployeeBenefitContribution: 125m));
        Assert.True(result.Recognised);
        Assert.Equal(125m, result.RecognisedAmount);
        Assert.Equal(125m, result.MeasuredCarryingAmount);
        Assert.Contains("defined-contribution", result.DisclosureScheduleJson);
        var capitalised = FrameworkAccountingTreatmentEngine.Execute(
            Policy(framework, "employee-benefits", treatmentCode), new DateTime(2026, 12, 31),
            new FrameworkAccountingEngineInput(0m, "USD",
                EmployeeBenefitServiceRendered: true, EmployeeBenefitServiceEvidenceReference: "PAYROLL-SERVICE-2026-12",
                EmployeeBenefitCategory: "defined-contribution", EmployeeBenefitContribution: 125m,
                EmployeeBenefitCapitalisedAmount: 40m, EmployeeBenefitCapitalisationTarget: "inventory",
                EmployeeBenefitCapitalisationEvidenceReference: "INVENTORY-LABOUR-ALLOCATION-2026"));
        Assert.Equal(85m, capitalised.RecognisedAmount);
        Assert.Equal(125m, capitalised.MeasuredCarryingAmount);
        Assert.Contains("capitalisedAmount", capitalised.DisclosureScheduleJson);
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingTreatmentEngine.Execute(
                Policy(framework, "employee-benefits", treatmentCode), new DateTime(2026, 12, 31),
                new FrameworkAccountingEngineInput(0m, "USD",
                    EmployeeBenefitServiceRendered: true, EmployeeBenefitServiceEvidenceReference: "PAYROLL-SERVICE-2026-12",
                    EmployeeBenefitCategory: "defined-contribution", EmployeeBenefitContribution: 125m,
                    EmployeeBenefitCapitalisedAmount: 150m, EmployeeBenefitCapitalisationTarget: "inventory",
                    EmployeeBenefitCapitalisationEvidenceReference: "INVALID-LABOUR-ALLOCATION")));
    }

    [Theory]
    [InlineData("IFRS", "ifrs.employee-benefits.ias19")]
    [InlineData("IFRS_FOR_SME", "ifrs-sme.employee-benefits.section28")]
    [InlineData("US_GAAP", "us-gaap.employee-benefits.asc715")]
    [InlineData("IPSAS_ACCRUAL", "ipsas.employee-benefits.ipsas39")]
    public void Employee_benefit_defined_benefit_requires_actuarial_evidence_and_measures_funded_status(
        string framework, string treatmentCode)
    {
        var policy = Policy(framework, "employee-benefits", treatmentCode);
        var common = new FrameworkAccountingEngineInput(0m, "USD",
            EmployeeBenefitServiceRendered: true, EmployeeBenefitServiceEvidenceReference: "PAYROLL-SERVICE-2026-12", EmployeeBenefitCategory: "defined-benefit",
            EmployeeBenefitDefinedBenefitObligation: 1211.2m, EmployeeBenefitPlanAssets: 915.6m,
            EmployeeBenefitCurrentServiceCost: 100m, EmployeeBenefitDiscountRate: 0.08m,
            EmployeeBenefitActuarialValuationReference: "ACT-VAL-2026-001",
            EmployeeBenefitActuarialValuationDate: new DateTime(2026, 12, 31), EmployeeBenefitReportingPeriodStart: new DateTime(2026, 1, 1), EmployeeBenefitActuarialRollForwardEvidenceReference: "ACTUARIAL-ROLL-FORWARD-2026-12",
            EmployeeBenefitNetInterest: 15.6m, EmployeeBenefitRemeasurement: -15m,
            EmployeeBenefitInterestCost: 81.2m, EmployeeBenefitExpectedReturnOnPlanAssets: 65.6m,
            EmployeeBenefitOpeningObligation: 1015m, EmployeeBenefitOpeningPlanAssets: 820m,
            EmployeeBenefitObligationBenefitsPaid: 0m, EmployeeBenefitPlanAssetBenefitsPaid: 0m,
            EmployeeBenefitEmployerContributions: 0m, EmployeeBenefitActualReturnOnPlanAssets: 95.6m,
            EmployeeBenefitPlanAssetInterestIncome: 65.6m, EmployeeBenefitObligationRemeasurement: 15m,
            EmployeeBenefitPlanAssetRemeasurement: 30m, EmployeeBenefitObligationFxMovement: 0m,
            EmployeeBenefitPlanAssetFxMovement: 0m, EmployeeBenefitObligationSettlementMovement: 0m,
            EmployeeBenefitPlanAssetSettlementMovement: 0m,
            EmployeeBenefitObligationRollforwardEvidenceReference: "DBO-ROLL-2026",
            EmployeeBenefitPlanAssetsRollforwardEvidenceReference: "PLAN-ASSET-ROLL-2026",
            EmployeeBenefitNetInterestEvidenceReference: "NET-INTEREST-2026",
            EmployeeBenefitPriorServiceCostAmortisation: 5m,
            EmployeeBenefitActuarialGainLossAmortisation: 3m,
            EmployeeBenefitActuarialValuationMethod: framework == "US_GAAP" ? "projected-benefit-obligation" : "projected-unit-credit",
            EmployeeBenefitActuaryName: "Independent Actuary", EmployeeBenefitActuaryCredential: "ACT-REG-001",
            EmployeeBenefitMortalityAssumptionReference: "MORTALITY-2026",
            EmployeeBenefitSalaryGrowthRate: 0.04m, EmployeeBenefitSalaryGrowthEvidenceReference: "SALARY-GROWTH-2026",
            EmployeeBenefitInflationRate: 0.03m, EmployeeBenefitInflationEvidenceReference: "INFLATION-2026",
            EmployeeBenefitDiscountRateEvidenceReference: "DISCOUNT-CURVE-2026",
            EmployeeBenefitCurrentPortion: 95.6m, EmployeeBenefitNonCurrentPortion: 200m,
            EmployeeBenefitSensitivityObligationIncrease1Pct: 75m,
            EmployeeBenefitSensitivityObligationDecrease1Pct: 68m,
            EmployeeBenefitSensitivityEvidenceReference: "ACTUARIAL-SENSITIVITY-2026",
            EmployeeBenefitSensitivityScenarios: SensitivityScenarios(75m, 68m),
            EmployeeBenefitMaturityAnalysis: MaturityAnalysis(1211.2m),
            EmployeeBenefitPlanAssetComposition: PlanAssetComposition(915.6m),
            EmployeeBenefitWeightedAverageDurationYears: 12.4m,
            EmployeeBenefitExpectedEmployerContributionsNextYear: 75m,
            EmployeeBenefitRiskNarrative: "The plan is exposed to longevity, salary growth, inflation, discount-rate and investment-return risks.",
            EmployeeBenefitAssetLiabilityMatchingStrategy: "Duration-matched government bonds and diversified growth assets are reviewed annually.",
            EmployeeBenefitFutureCashFlowEvidenceReference: "ACTUARIAL-CASH-FLOW-2026",
            EmployeeBenefitProjectedBenefitCashFlows: ProjectedBenefitCashFlows(1211.2m, 0.08m, new DateTime(2026, 12, 31)),
            EmployeeBenefitExpectedReturnRate: 0.08m,
            EmployeeBenefitExpectedReturnRateEvidenceReference: "EXPECTED-RETURN-CURVE-2026");
        var result = FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2026, 12, 31), common);
        Assert.True(result.Recognised);
        Assert.Equal(295.6m, result.MeasuredCarryingAmount);
        Assert.Equal(framework == "US_GAAP" ? 123.6m : 115.6m, result.RecognisedAmount);
        Assert.Equal(-15m, result.OtherComprehensiveIncome);
        Assert.Contains("ACT-VAL-2026-001", result.DisclosureScheduleJson);
        Assert.Contains("obligationRollforward", result.DisclosureScheduleJson);
        Assert.Contains("planAssetsRollforward", result.DisclosureScheduleJson);
        Assert.Contains("projectedBenefitPresentValue", result.DisclosureScheduleJson);

        var inconsistentCashFlows = common.EmployeeBenefitProjectedBenefitCashFlows!.ToArray();
        inconsistentCashFlows[0] = inconsistentCashFlows[0] with
        {
            ExpectedBenefitPayment = inconsistentCashFlows[0].ExpectedBenefitPayment + 100m
        };
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2026, 12, 31),
                common with { EmployeeBenefitProjectedBenefitCashFlows = inconsistentCashFlows }));

        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2026, 12, 31),
                common with { EmployeeBenefitInterestCost = 70m }));
        var inconsistentPlanAssetInterest = framework == "US_GAAP"
            ? common with { EmployeeBenefitExpectedReturnOnPlanAssets = 50m }
            : common with { EmployeeBenefitPlanAssetInterestIncome = 50m };
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2026, 12, 31),
                inconsistentPlanAssetInterest));
        if (framework == "US_GAAP")
            Assert.Throws<InvalidOperationException>(() =>
                FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2026, 12, 31),
                    common with { EmployeeBenefitExpectedReturnRateEvidenceReference = null }));
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2026, 12, 31),
                common with { EmployeeBenefitActuarialValuationReference = null }));
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2026, 12, 31),
                common with { EmployeeBenefitPlanAssets = 901m }));

        var planEventInput = common with
        {
            EmployeeBenefitPastServiceCost = 10m,
            EmployeeBenefitPastServiceCostEvidenceReference = "PLAN-AMENDMENT-PAST-SERVICE-COST",
            EmployeeBenefitPlanAmendmentOccurred = true,
            EmployeeBenefitPlanAmendmentEvidenceReference = "PLAN-AMENDMENT-APPROVAL",
            EmployeeBenefitSettlementOccurred = true,
            EmployeeBenefitSettlementGainLoss = 25m,
            EmployeeBenefitSettlementEvidenceReference = "PLAN-SETTLEMENT-APPROVAL",
            EmployeeBenefitObligationSettlementMovement = -10m,
            EmployeeBenefitObligationSettlementEvidenceReference = "DBO-SETTLEMENT-ROLLFORWARD",
            EmployeeBenefitNetPositionMovements = new[]
            {
                new EmployeeBenefitNetPositionMovement(new DateTime(2026, 12, 31), 0m, 0m, 0m,
                    "SETTLEMENT-MOVEMENT-2026-12", -10m, 0m)
            },
            EmployeeBenefitCurtailmentOccurred = true,
            EmployeeBenefitCurtailmentGainLoss = -5m,
            EmployeeBenefitCurtailmentEvidenceReference = "PLAN-CURTAILMENT-APPROVAL"
        };
        var planEventResult = FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2026, 12, 31), planEventInput);
        Assert.Equal(framework == "US_GAAP" ? 143.6m : 145.6m, planEventResult.RecognisedAmount);
        Assert.Contains("planEvents", planEventResult.DisclosureScheduleJson);
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2026, 12, 31),
                planEventInput with { EmployeeBenefitSettlementEvidenceReference = null }));

        var movementInput = common with
        {
            EmployeeBenefitDefinedBenefitObligation = 1160.2m,
            EmployeeBenefitPlanAssets = 968.6m,
            EmployeeBenefitCurrentPortion = 91.6m,
            EmployeeBenefitNonCurrentPortion = 100m,
            EmployeeBenefitNetInterest = 11.6m,
            EmployeeBenefitInterestCost = 80.2m,
            EmployeeBenefitExpectedReturnOnPlanAssets = 68.6m,
            EmployeeBenefitPlanAssetInterestIncome = 68.6m,
            EmployeeBenefitActualReturnOnPlanAssets = 98.6m,
            EmployeeBenefitEmployerContributions = 100m,
            EmployeeBenefitObligationBenefitsPaid = 50m,
            EmployeeBenefitPlanAssetBenefitsPaid = 50m,
            EmployeeBenefitMaturityAnalysis = MaturityAnalysis(1160.2m),
            EmployeeBenefitPlanAssetComposition = PlanAssetComposition(968.6m),
            EmployeeBenefitProjectedBenefitCashFlows = ProjectedBenefitCashFlows(1160.2m, 0.08m, new DateTime(2026, 12, 31)),
            EmployeeBenefitNetPositionMovements = new[]
            {
                new EmployeeBenefitNetPositionMovement(new DateTime(2026, 7, 2), 100m, 0m, 0m, "EMPLOYER-CONTRIBUTION-2026-07"),
                new EmployeeBenefitNetPositionMovement(new DateTime(2026, 10, 1), 0m, 50m, 50m, "BENEFIT-PAYMENTS-2026-10")
            }
        };
        var movementResult = FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2026, 12, 31), movementInput);
        Assert.Equal(11.6m, movementInput.EmployeeBenefitNetInterest);
        Assert.Equal(191.6m, movementResult.MeasuredCarryingAmount);
        Assert.Equal(framework == "US_GAAP" ? 119.6m : 111.6m, movementResult.RecognisedAmount);
        Assert.Contains("netPositionMovements", movementResult.DisclosureScheduleJson);
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2026, 12, 31),
                movementInput with { EmployeeBenefitNetPositionMovements = Array.Empty<EmployeeBenefitNetPositionMovement>() }));
    }

    [Fact]
    public void Employee_benefit_defined_benefit_surplus_requires_asset_ceiling_evidence()
    {
        var policy = Policy("IFRS", "employee-benefits", "ifrs.employee-benefits.ias19");
        var input = new FrameworkAccountingEngineInput(0m, "USD",
            EmployeeBenefitServiceRendered: true, EmployeeBenefitServiceEvidenceReference: "PAYROLL-SERVICE-2026-12", EmployeeBenefitCategory: "defined-benefit",
            EmployeeBenefitDefinedBenefitObligation: 800m, EmployeeBenefitPlanAssets: 1000m,
            EmployeeBenefitCurrentServiceCost: 50m, EmployeeBenefitNetInterest: -5.25m,
            EmployeeBenefitRemeasurement: 5m, EmployeeBenefitDiscountRate: 0.07m,
            EmployeeBenefitInterestCost: 48.73831776m, EmployeeBenefitOpeningObligation: 696.26168224m,
            EmployeeBenefitOpeningPlanAssets: 934.57943925m, EmployeeBenefitObligationBenefitsPaid: 0m,
            EmployeeBenefitPlanAssetBenefitsPaid: 0m, EmployeeBenefitEmployerContributions: 0m,
            EmployeeBenefitActualReturnOnPlanAssets: 65.42056075m, EmployeeBenefitPlanAssetInterestIncome: 65.42056075m,
            EmployeeBenefitObligationRemeasurement: 5m, EmployeeBenefitPlanAssetRemeasurement: 0m,
            EmployeeBenefitObligationFxMovement: 0m, EmployeeBenefitPlanAssetFxMovement: 0m,
            EmployeeBenefitObligationSettlementMovement: 0m, EmployeeBenefitPlanAssetSettlementMovement: 0m,
            EmployeeBenefitObligationRollforwardEvidenceReference: "DBO-SURPLUS-ROLL",
            EmployeeBenefitPlanAssetsRollforwardEvidenceReference: "ASSET-SURPLUS-ROLL",
            EmployeeBenefitNetInterestEvidenceReference: "NET-INTEREST-SURPLUS",
            EmployeeBenefitOpeningAssetCeiling: 75m,
            EmployeeBenefitAssetCeilingEvidenceReference: "ASSET-CEILING-ECONOMIC-BENEFIT-REPORT",
            EmployeeBenefitActuarialValuationReference: "ACT-VAL-SURPLUS",
            EmployeeBenefitActuarialValuationDate: new DateTime(2026, 12, 31), EmployeeBenefitReportingPeriodStart: new DateTime(2026, 1, 1), EmployeeBenefitActuarialRollForwardEvidenceReference: "ACTUARIAL-ROLL-FORWARD-2026-12",
            EmployeeBenefitActuarialValuationMethod: "projected-unit-credit",
            EmployeeBenefitActuaryName: "Independent Actuary", EmployeeBenefitActuaryCredential: "ACT-REG-001",
            EmployeeBenefitMortalityAssumptionReference: "MORTALITY-2026",
            EmployeeBenefitSalaryGrowthRate: 0.04m, EmployeeBenefitSalaryGrowthEvidenceReference: "SALARY-GROWTH-SURPLUS",
            EmployeeBenefitInflationRate: 0.03m, EmployeeBenefitInflationEvidenceReference: "INFLATION-SURPLUS",
            EmployeeBenefitDiscountRateEvidenceReference: "DISCOUNT-CURVE-SURPLUS",
            EmployeeBenefitCurrentPortion: -25m, EmployeeBenefitNonCurrentPortion: -50m,
            EmployeeBenefitSensitivityObligationIncrease1Pct: 75m,
            EmployeeBenefitSensitivityObligationDecrease1Pct: 68m,
            EmployeeBenefitSensitivityEvidenceReference: "ACTUARIAL-SENSITIVITY-SURPLUS",
            EmployeeBenefitSensitivityScenarios: SensitivityScenarios(75m, 68m),
            EmployeeBenefitMaturityAnalysis: MaturityAnalysis(800m),
            EmployeeBenefitPlanAssetComposition: PlanAssetComposition(1000m),
            EmployeeBenefitWeightedAverageDurationYears: 15m,
            EmployeeBenefitExpectedEmployerContributionsNextYear: 60m,
            EmployeeBenefitRiskNarrative: "The surplus remains exposed to longevity, salary, inflation and asset volatility risks.",
            EmployeeBenefitAssetLiabilityMatchingStrategy: "Plan assets are invested in a duration-aware diversified portfolio.",
            EmployeeBenefitFutureCashFlowEvidenceReference: "ACTUARIAL-CASH-FLOW-SURPLUS",
            EmployeeBenefitProjectedBenefitCashFlows: ProjectedBenefitCashFlows(800m, 0.07m, new DateTime(2026, 12, 31)));
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2026, 12, 31), input));
        var capped = FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2026, 12, 31),
            input with { EmployeeBenefitAssetCeiling = 75m, EmployeeBenefitAssetCeilingRemeasurement = 0m });
        Assert.Equal(-75m, capped.MeasuredCarryingAmount);
    }

    [Fact]
    public void Employee_benefit_short_term_requires_undiscounted_amount_and_service()
    {
        var policy = Policy("IFRS", "employee-benefits", "ifrs.employee-benefits.ias19");
        var input = new FrameworkAccountingEngineInput(0m, "USD",
            EmployeeBenefitServiceRendered: true, EmployeeBenefitServiceEvidenceReference: "PAYROLL-SERVICE-2026-12", EmployeeBenefitEstimateEvidenceReference: "BENEFIT-ESTIMATE-2026-12", EmployeeBenefitCategory: "short-term",
            EmployeeBenefitShortTermAmount: 450m, EmployeeBenefitShortTermSettlementMonths: 6);
        var result = FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2026, 12, 31), input);
        Assert.Equal(450m, result.MeasuredCarryingAmount);
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2026, 12, 31),
                input with { EmployeeBenefitServiceRendered = false }));
    }

    [Fact]
    public void Other_long_term_employee_benefits_recognise_remeasurement_in_profit_or_loss()
    {
        var policy = Policy("IFRS", "employee-benefits", "ifrs.employee-benefits.ias19");
        var input = new FrameworkAccountingEngineInput(0m, "USD",
            EmployeeBenefitServiceRendered: true, EmployeeBenefitServiceEvidenceReference: "PAYROLL-SERVICE-2026-12", EmployeeBenefitCategory: "other-long-term",
            EmployeeBenefitDefinedBenefitObligation: 500m, EmployeeBenefitPlanAssets: 0m,
            EmployeeBenefitCurrentServiceCost: 40m, EmployeeBenefitNetInterest: 30.42056075m,
            EmployeeBenefitRemeasurement: -5m, EmployeeBenefitDiscountRate: 0.07m,
            EmployeeBenefitInterestCost: 30.42056075m, EmployeeBenefitOpeningObligation: 434.57943925m,
            EmployeeBenefitOpeningPlanAssets: 0m, EmployeeBenefitObligationBenefitsPaid: 0m,
            EmployeeBenefitPlanAssetBenefitsPaid: 0m, EmployeeBenefitEmployerContributions: 0m,
            EmployeeBenefitActualReturnOnPlanAssets: 0m, EmployeeBenefitPlanAssetInterestIncome: 0m,
            EmployeeBenefitObligationRemeasurement: -5m, EmployeeBenefitPlanAssetRemeasurement: 0m,
            EmployeeBenefitObligationFxMovement: 0m, EmployeeBenefitPlanAssetFxMovement: 0m,
            EmployeeBenefitObligationSettlementMovement: 0m, EmployeeBenefitPlanAssetSettlementMovement: 0m,
            EmployeeBenefitObligationRollforwardEvidenceReference: "DBO-OTHER-LONG-TERM-ROLL",
            EmployeeBenefitPlanAssetsRollforwardEvidenceReference: "ASSET-OTHER-LONG-TERM-ROLL",
            EmployeeBenefitNetInterestEvidenceReference: "NET-INTEREST-OTHER-LONG-TERM",
            EmployeeBenefitActuarialValuationReference: "ACT-OTHER-LONG-TERM",
            EmployeeBenefitActuarialValuationDate: new DateTime(2026, 12, 31), EmployeeBenefitReportingPeriodStart: new DateTime(2026, 1, 1), EmployeeBenefitActuarialRollForwardEvidenceReference: "ACTUARIAL-ROLL-FORWARD-2026-12",
            EmployeeBenefitActuarialValuationMethod: "projected-unit-credit",
            EmployeeBenefitActuaryName: "Independent Actuary", EmployeeBenefitActuaryCredential: "ACT-REG-001",
            EmployeeBenefitMortalityAssumptionReference: "MORTALITY-2026",
            EmployeeBenefitSalaryGrowthRate: 0.04m, EmployeeBenefitSalaryGrowthEvidenceReference: "SALARY-GROWTH-OTHER-LONG-TERM",
            EmployeeBenefitInflationRate: 0.03m, EmployeeBenefitInflationEvidenceReference: "INFLATION-OTHER-LONG-TERM",
            EmployeeBenefitDiscountRateEvidenceReference: "DISCOUNT-CURVE-OTHER-LONG-TERM",
            EmployeeBenefitCurrentPortion: 100m, EmployeeBenefitNonCurrentPortion: 400m,
            EmployeeBenefitSensitivityObligationIncrease1Pct: 20m,
            EmployeeBenefitSensitivityObligationDecrease1Pct: 18m,
            EmployeeBenefitSensitivityEvidenceReference: "ACTUARIAL-SENSITIVITY-OTHER-LONG-TERM",
            EmployeeBenefitSensitivityScenarios: SensitivityScenarios(20m, 18m),
            EmployeeBenefitMaturityAnalysis: MaturityAnalysis(500m),
            EmployeeBenefitPlanAssetComposition: PlanAssetComposition(0m),
            EmployeeBenefitWeightedAverageDurationYears: 3.2m,
            EmployeeBenefitExpectedEmployerContributionsNextYear: 0m,
            EmployeeBenefitRiskNarrative: "The unfunded long-term benefit is exposed to salary, inflation, discount-rate and employee-retention assumptions.",
            EmployeeBenefitAssetLiabilityMatchingStrategy: "The entity funds expected payments directly from operating cash flows.",
            EmployeeBenefitFutureCashFlowEvidenceReference: "ACTUARIAL-CASH-FLOW-OTHER-LONG-TERM",
            EmployeeBenefitProjectedBenefitCashFlows: ProjectedBenefitCashFlows(500m, 0.07m, new DateTime(2026, 12, 31)));
        var result = FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2026, 12, 31), input);
        Assert.Equal(65.42m, result.RecognisedAmount);
        Assert.Equal(0m, result.OtherComprehensiveIncome);
    }

    [Fact]
    public void Termination_benefits_require_irrevocable_offer_or_recognised_restructuring()
    {
        var policy = Policy("IFRS", "employee-benefits", "ifrs.employee-benefits.ias19");
        var input = new FrameworkAccountingEngineInput(0m, "USD",
            EmployeeBenefitServiceRendered: false, EmployeeBenefitCategory: "termination",
            EmployeeBenefitTerminationAmount: 750m, EmployeeBenefitTerminationSettlementMonths: 6, EmployeeBenefitTerminationEvidenceReference: "TERMINATION-OFFER-2026-12");
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2026, 12, 31), input));
        var recognised = FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2026, 12, 31),
            input with { EmployeeBenefitTerminationOfferIrrevocable = true });
        Assert.Equal(750m, recognised.RecognisedAmount);
        Assert.Contains("Current termination-benefit", recognised.PresentationClassification);
    }

    [Fact]
    public void Long_term_termination_benefit_is_discounted_and_does_not_require_current_service()
    {
        var policy = Policy("IFRS", "employee-benefits", "ifrs.employee-benefits.ias19");
        var input = new FrameworkAccountingEngineInput(0m, "USD",
            EmployeeBenefitServiceRendered: false, EmployeeBenefitCategory: "termination",
            EmployeeBenefitTerminationAmount: 121m, EmployeeBenefitTerminationSettlementMonths: 24,
            EmployeeBenefitTerminationEvidenceReference: "TERMINATION-OFFER-2026-12",
            EmployeeBenefitDiscountRate: 0.10m, EmployeeBenefitTerminationOfferIrrevocable: true,
            EmployeeBenefitTerminationDiscountRateEvidenceReference: "GOVERNMENT-BOND-DISCOUNT-CURVE-2026");
        var result = FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2026, 12, 31), input);
        Assert.Equal(100m, result.RecognisedAmount);
        Assert.Contains("undiscountedTerminationBenefitAmount", result.DisclosureScheduleJson);
    }

    [Fact]
    public void Short_term_benefit_settled_after_twelve_months_is_not_classified_as_short_term()
    {
        var policy = Policy("IFRS", "employee-benefits", "ifrs.employee-benefits.ias19");
        var input = new FrameworkAccountingEngineInput(0m, "USD",
            EmployeeBenefitServiceRendered: true, EmployeeBenefitServiceEvidenceReference: "PAYROLL-SERVICE-2026-12", EmployeeBenefitEstimateEvidenceReference: "BENEFIT-ESTIMATE-2026-12", EmployeeBenefitCategory: "short-term",
            EmployeeBenefitShortTermAmount: 450m, EmployeeBenefitShortTermSettlementMonths: 13);
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2026, 12, 31), input));
    }

    [Fact]
    public void Multi_employer_defined_benefit_plan_without_reliable_allocation_uses_defined_contribution_fallback_and_discloses_funding()
    {
        var policy = Policy("IFRS", "employee-benefits", "ifrs.employee-benefits.ias19");
        var input = new FrameworkAccountingEngineInput(0m, "USD",
            EmployeeBenefitServiceRendered: true,
            EmployeeBenefitServiceEvidenceReference: "PAYROLL-SERVICE-MULTI-EMPLOYER",
            EmployeeBenefitCategory: "defined-benefit",
            EmployeeBenefitMultiEmployerPlan: true,
            EmployeeBenefitMultiEmployerClassification: "defined-benefit",
            EmployeeBenefitMultiEmployerReliableAllocationAvailable: false,
            EmployeeBenefitMultiEmployerContributionPayable: 40m,
            EmployeeBenefitMultiEmployerDeficitFundingObligation: 10m,
            EmployeeBenefitMultiEmployerEvidenceReference: "MULTI-EMPLOYER-PLAN-REPORT",
            EmployeeBenefitMultiEmployerInsufficientInformationReason: "Plan administrator cannot allocate obligations and assets by participating employer.",
            EmployeeBenefitMultiEmployerFundingArrangement: "Funded multi-employer occupational pension scheme.",
            EmployeeBenefitMultiEmployerContributionRateMethod: "Actuarially reviewed payroll percentage.",
            EmployeeBenefitMultiEmployerMinimumFundingRequirement: 8m,
            EmployeeBenefitMultiEmployerOtherEntityLiabilityDescription: "No joint and several liability for other employers.",
            EmployeeBenefitMultiEmployerDeficitAllocationTerms: "Deficit apportioned by participating employer payroll share.",
            EmployeeBenefitMultiEmployerWindUpWithdrawalTerms: "Withdrawal triggers settlement of the employer's allocated deficit.");
        var result = FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2026, 12, 31), input);
        Assert.Equal(50m, result.RecognisedAmount);
        Assert.Equal(50m, result.MeasuredCarryingAmount);
        Assert.Contains("MULTI-EMPLOYER-PLAN-REPORT", result.DisclosureScheduleJson);
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2026, 12, 31),
                input with { EmployeeBenefitMultiEmployerDeficitFundingObligation = null }));
    }

    private static IReadOnlyList<EmployeeBenefitProjectedBenefitCashFlow> ProjectedBenefitCashFlows(
        decimal presentValue, decimal annualDiscountRate, DateTime valuationDate) =>
        Enumerable.Range(1, 4).Select(year =>
        {
            var paymentDate = valuationDate.AddYears(year);
            var years = (paymentDate.Date - valuationDate.Date).TotalDays / 365d;
            var projectedPayment = Math.Round(presentValue / 4m *
                (decimal)Math.Pow(1d + (double)annualDiscountRate, years), 8);
            return new EmployeeBenefitProjectedBenefitCashFlow(paymentDate, projectedPayment,
                annualDiscountRate, $"PROJECTED-BENEFIT-CASH-FLOW-{year}");
        }).ToArray();

    private static IReadOnlyList<EmployeeBenefitActuarialSensitivity> SensitivityScenarios(decimal discountIncrease, decimal discountDecrease) =>
        new[]
        {
            new EmployeeBenefitActuarialSensitivity("discount-rate", "discount rate +1.0 percentage point",
                "discount rate -1.0 percentage point", discountIncrease, discountDecrease,
                "Projected unit credit sensitivity rerun", "Isolated shock; correlated assumptions held constant.",
                "ACTUARIAL-SENSITIVITY-DISCOUNT", "Methodology and assumptions consistent with prior period."),
            new EmployeeBenefitActuarialSensitivity("salary-growth", "salary growth +1.0 percentage point",
                "salary growth -1.0 percentage point", discountIncrease + 15m, Math.Max(0m, discountDecrease - 10m),
                "Projected salary scale sensitivity", "Does not model correlated inflation or promotion changes.",
                "ACTUARIAL-SENSITIVITY-SALARY", "No material method change; salary scale refreshed for current experience."),
            new EmployeeBenefitActuarialSensitivity("inflation", "inflation +1.0 percentage point",
                "inflation -1.0 percentage point", discountIncrease + 10m, Math.Max(0m, discountDecrease - 8m),
                "Inflation assumption sensitivity", "Independent shock; discount curve held constant.",
                "ACTUARIAL-SENSITIVITY-INFLATION", "No material method change; assumption updated to current market data."),
            new EmployeeBenefitActuarialSensitivity("mortality-longevity", "life expectancy increases by one year",
                "life expectancy decreases by one year", discountIncrease + 20m, Math.Max(0m, discountDecrease - 12m),
                "Mortality table and longevity sensitivity", "Scenario is not a forecast of actual mortality experience.",
                "ACTUARIAL-SENSITIVITY-MORTALITY", "Mortality basis reviewed against current actuarial experience.")
        };

    private static IReadOnlyList<EmployeeBenefitMaturityBand> MaturityAnalysis(decimal obligation) =>
        new[]
        {
            new EmployeeBenefitMaturityBand("less-than-one-year", Math.Round(obligation * 0.20m, 2),
                Math.Round(obligation * 0.22m, 2), "MATURITY-LESS-ONE-YEAR"),
            new EmployeeBenefitMaturityBand("one-to-five-years", Math.Round(obligation * 0.35m, 2),
                Math.Round(obligation * 0.42m, 2), "MATURITY-ONE-TO-FIVE-YEARS"),
            new EmployeeBenefitMaturityBand("over-five-years", Math.Round(obligation * 0.45m, 2),
                Math.Round(obligation * 0.70m, 2), "MATURITY-OVER-FIVE-YEARS")
        };

    private static IReadOnlyList<EmployeeBenefitPlanAssetClass> PlanAssetComposition(decimal assets) =>
        assets == 0m ? Array.Empty<EmployeeBenefitPlanAssetClass>() : new[]
        {
            new EmployeeBenefitPlanAssetClass("government-bonds", assets * 0.55m, "Fair value using observable market prices", "PLAN-ASSET-BONDS"),
            new EmployeeBenefitPlanAssetClass("equities", assets * 0.35m, "Fair value using quoted market prices", "PLAN-ASSET-EQUITIES"),
            new EmployeeBenefitPlanAssetClass("cash-and-deposits", assets * 0.10m, "Amortised cost approximates fair value", "PLAN-ASSET-CASH")
        };

    [Fact]
    public void Employee_benefit_termination_is_discounted_only_with_evidenced_long_term_rate()
    {
        var policy = Policy("IFRS", "employee-benefits", "ifrs.employee-benefits.ias19");
        var input = new FrameworkAccountingEngineInput(0m, "USD",
            EmployeeBenefitCategory: "termination",
            EmployeeBenefitTerminationOfferIrrevocable: true,
            EmployeeBenefitTerminationAmount: 1200m,
            EmployeeBenefitTerminationSettlementMonths: 24,
            EmployeeBenefitTerminationEvidenceReference: "IRREVOCABLE-TERMINATION-OFFER-2026",
            EmployeeBenefitDiscountRate: 0.10m);
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2026, 12, 31), input));
        var evidenced = input with
        {
            EmployeeBenefitTerminationDiscountRateEvidenceReference = "GOVERNMENT-BOND-DISCOUNT-CURVE-2026"
        };
        var result = FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2026, 12, 31), evidenced);
        Assert.True(result.Recognised);
        Assert.Equal(991.74m, result.MeasuredCarryingAmount);
        Assert.Contains("GOVERNMENT-BOND-DISCOUNT-CURVE-2026", result.DisclosureScheduleJson);
    }

    [Fact]
    public void Employee_benefit_multi_employer_plan_recognises_contribution_and_deficit_funding_obligation()
    {
        var policy = Policy("IFRS", "employee-benefits", "ifrs.employee-benefits.ias19");
        var input = new FrameworkAccountingEngineInput(0m, "USD",
            EmployeeBenefitServiceRendered: true,
            EmployeeBenefitServiceEvidenceReference: "MULTI-EMPLOYER-SERVICE-2026",
            EmployeeBenefitCategory: "defined-benefit",
            EmployeeBenefitMultiEmployerPlan: true,
            EmployeeBenefitMultiEmployerClassification: "defined-benefit",
            EmployeeBenefitMultiEmployerReliableAllocationAvailable: false,
            EmployeeBenefitMultiEmployerContributionPayable: 50m,
            EmployeeBenefitMultiEmployerDeficitFundingObligation: 25m,
            EmployeeBenefitMultiEmployerEvidenceReference: "MULTI-EMPLOYER-PLAN-REPORT",
            EmployeeBenefitMultiEmployerInsufficientInformationReason: "The plan administrator does not provide reliable entity-level actuarial allocation.",
            EmployeeBenefitMultiEmployerFundingArrangement: "Participating employers fund agreed deficit calls.",
            EmployeeBenefitMultiEmployerContributionRateMethod: "Payroll percentage",
            EmployeeBenefitMultiEmployerMinimumFundingRequirement: 10m,
            EmployeeBenefitMultiEmployerOtherEntityLiabilityDescription: "Other participating employers remain responsible for their own shares.",
            EmployeeBenefitMultiEmployerDeficitAllocationTerms: "Deficit calls are allocated by the plan's actuarial funding formula.",
            EmployeeBenefitMultiEmployerWindUpWithdrawalTerms: "Withdrawal requires settlement of the employer's allocated deficit share.");
        var result = FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2026, 12, 31), input);
        Assert.True(result.Recognised);
        Assert.Equal(75m, result.RecognisedAmount);
        Assert.Equal(75m, result.MeasuredCarryingAmount);
        Assert.Contains("deficitFundingObligation", result.DisclosureScheduleJson);
    }


    [Theory]
    [InlineData("IFRS", "ifrs.inventory.lower-cost-nrv")]
    [InlineData("IFRS_FOR_SME", "ifrs-sme.inventory.lower-cost-nrv")]
    [InlineData("US_GAAP", "us-gaap.inventory.non-lifo.lower-cost-nrv")]
    [InlineData("IPSAS_ACCRUAL", "ipsas.inventory.exchange.lower-cost-nrv")]
    public void Inventory_recognition_is_withheld_without_control_under_each_framework(
        string framework, string treatmentCode)
    {
        var result = FrameworkAccountingTreatmentEngine.Execute(
            Policy(framework, "inventory", treatmentCode), new DateTime(2026, 12, 31),
            new FrameworkAccountingEngineInput(100m, "USD", ControlObtained: false,
                CostReliablyMeasurable: true, NetRealisableValue: 80m));

        Assert.False(result.Recognised);
        Assert.Equal(0m, result.MeasuredCarryingAmount);
        Assert.Contains("\"recognised\":false", result.DisclosureScheduleJson);
    }

    [Theory]
    [InlineData("IFRS", "ifrs.inventory.lower-cost-nrv")]
    [InlineData("IFRS_FOR_SME", "ifrs-sme.inventory.lower-cost-nrv")]
    [InlineData("US_GAAP", "us-gaap.inventory.non-lifo.lower-cost-nrv")]
    [InlineData("IPSAS_ACCRUAL", "ipsas.inventory.exchange.lower-cost-nrv")]
    public void Inventory_measurement_fails_closed_without_framework_valuation_evidence(
        string framework, string treatmentCode)
    {
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingTreatmentEngine.Execute(
                Policy(framework, "inventory", treatmentCode), new DateTime(2026, 12, 31),
                new FrameworkAccountingEngineInput(100m, "USD", ControlObtained: true,
                    CostReliablyMeasurable: true, NetRealisableValue: 80m)));
    }

    [Theory]
    [InlineData("IFRS", "us-gaap.inventory.non-lifo.lower-cost-nrv")]
    [InlineData("IFRS_FOR_SME", "ifrs.inventory.lower-cost-nrv")]
    [InlineData("US_GAAP", "ipsas.inventory.exchange.lower-cost-nrv")]
    [InlineData("IPSAS_ACCRUAL", "ifrs-sme.inventory.lower-cost-nrv")]
    public void Inventory_engine_rejects_a_treatment_code_from_another_framework(
        string framework, string foreignTreatmentCode)
    {
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingTreatmentEngine.Execute(
                Policy(framework, "inventory", foreignTreatmentCode), new DateTime(2026, 12, 31),
                new FrameworkAccountingEngineInput(100m, "USD", ControlObtained: true,
                    CostReliablyMeasurable: true, NetRealisableValue: 80m)));
    }

    [Theory]
    [InlineData("IFRS", "ifrs.intangible.ias38.cost-model")]
    [InlineData("IFRS_FOR_SME", "ifrs-sme.intangible.section18.cost-model")]
    [InlineData("US_GAAP", "us-gaap.intangible.asc350.acquired-and-software")]
    [InlineData("IPSAS_ACCRUAL", "ipsas.intangible.ipsas31.cost-model")]
    public void Acquired_intangible_assets_are_recognised_amortised_and_disclosed_by_each_framework(
        string framework, string treatmentCode)
    {
        var result = FrameworkAccountingTreatmentEngine.Execute(
            Policy(framework, "intangible-assets", treatmentCode), new DateTime(2026, 12, 31),
            new FrameworkAccountingEngineInput(1200m, "USD",
                IntangibleAcquisitionType: "separately-acquired",
                IntangibleIdentifiable: true, IntangibleControl: true,
                IntangibleFutureBenefitsOrServicePotentialProbable: true,
                IntangibleCostReliablyMeasurable: true, IntangibleUsefulLifeMonths: 120,
                IntangibleElapsedMonths: 12, IntangibleAccumulatedAmortisation: 100m,
                IntangibleImpairmentLoss: 50m, IntangibleAmortisationMethod: "straight-line",
                IntangibleEvidenceReference: "INTANGIBLE-ACQUISITION-001"));

        Assert.True(result.Recognised);
        Assert.Equal(120m, result.PeriodDepreciation);
        Assert.Equal(50m, result.ImpairmentLoss);
        Assert.Equal(930m, result.MeasuredCarryingAmount);
        Assert.Equal("Non-current assets — identifiable intangible assets", result.PresentationClassification);
        Assert.Contains("INTANGIBLE-ACQUISITION-001", result.DisclosureScheduleJson);
    }

    [Theory]
    [InlineData("IFRS", "ifrs.intangible.ias38.cost-model")]
    [InlineData("IFRS_FOR_SME", "ifrs-sme.intangible.section18.cost-model")]
    [InlineData("US_GAAP", "us-gaap.intangible.asc350.acquired-and-software")]
    [InlineData("IPSAS_ACCRUAL", "ipsas.intangible.ipsas31.cost-model")]
    public void Internally_generated_research_is_expensed_under_each_framework(
        string framework, string treatmentCode)
    {
        var result = FrameworkAccountingTreatmentEngine.Execute(
            Policy(framework, "intangible-assets", treatmentCode), new DateTime(2026, 12, 31),
            new FrameworkAccountingEngineInput(500m, "USD",
                IntangibleAcquisitionType: "internally-generated-research",
                IntangibleIdentifiable: true, IntangibleControl: true,
                IntangibleFutureBenefitsOrServicePotentialProbable: true,
                IntangibleCostReliablyMeasurable: true, IntangibleUsefulLifeMonths: 60,
                IntangibleEvidenceReference: "RESEARCH-COST-001"));

        Assert.False(result.Recognised);
        Assert.Equal(0m, result.MeasuredCarryingAmount);
        Assert.Contains("internally-generated-research", result.DisclosureScheduleJson);
    }

    [Theory]
    [InlineData("IFRS", "ifrs.intangible.ias38.cost-model", true)]
    [InlineData("IFRS_FOR_SME", "ifrs-sme.intangible.section18.cost-model", false)]
    [InlineData("US_GAAP", "us-gaap.intangible.asc350.acquired-and-software", false)]
    [InlineData("IPSAS_ACCRUAL", "ipsas.intangible.ipsas31.cost-model", true)]
    public void Development_expenditure_follows_framework_specific_capitalisation_gates(
        string framework, string treatmentCode, bool expectedRecognition)
    {
        var result = FrameworkAccountingTreatmentEngine.Execute(
            Policy(framework, "intangible-assets", treatmentCode), new DateTime(2026, 12, 31),
            new FrameworkAccountingEngineInput(800m, "USD",
                IntangibleAcquisitionType: "internally-generated-development",
                IntangibleIdentifiable: true, IntangibleControl: true,
                IntangibleFutureBenefitsOrServicePotentialProbable: true,
                IntangibleCostReliablyMeasurable: true, IntangibleDevelopmentCriteriaMet: true,
                IntangibleDevelopmentEvidenceReference: "DEVELOPMENT-GATE-001",
                IntangibleUsefulLifeMonths: 80, IntangibleElapsedMonths: 8,
                IntangibleAmortisationMethod: "straight-line",
                IntangibleEvidenceReference: "DEVELOPMENT-COST-001"));

        Assert.Equal(expectedRecognition, result.Recognised);
        Assert.Equal(expectedRecognition ? 720m : 0m, result.MeasuredCarryingAmount);
        Assert.Contains("DEVELOPMENT-COST-001", result.DisclosureScheduleJson);
    }

    [Theory]
    [InlineData("IFRS", "ifrs.investment-property.ias40.model")]
    [InlineData("IFRS_FOR_SME", "ifrs-sme.investment-property.section16.model")]
    [InlineData("IPSAS_ACCRUAL", "ipsas.investment-property.ipsas16.model")]
    public void Fair_value_investment_property_uses_independently_reviewed_reporting_date_valuation(
        string framework, string treatmentCode)
    {
        var result = FrameworkAccountingTreatmentEngine.Execute(
            Policy(framework, "investment-property", treatmentCode), new DateTime(2026, 12, 31),
            new FrameworkAccountingEngineInput(1000m, "USD",
                InvestmentPropertyModel: "fair-value",
                InvestmentPropertyHeldForRentalOrCapitalAppreciation: true,
                InvestmentPropertyControlObtained: true,
                InvestmentPropertyCostReliablyMeasurable: true,
                InvestmentPropertyFairValue: 1125m,
                InvestmentPropertyValuationIndependentlyReviewed: true,
                InvestmentPropertyValuationEvidenceReference: "IP-VALUATION-001"));

        Assert.True(result.Recognised);
        Assert.Equal(1125m, result.MeasuredCarryingAmount);
        Assert.Equal(125m, result.RecognisedAmount);
        Assert.Contains("IP-VALUATION-001", result.DisclosureScheduleJson);
        Assert.Contains("investment property", result.PresentationClassification);
    }

    [Fact]
    public void US_GAAP_investment_property_uses_ASC970_cost_model_only_for_eligible_real_estate_entities()
    {
        var result = FrameworkAccountingTreatmentEngine.Execute(
            Policy("US_GAAP", "investment-property", "us-gaap.investment-property.asc970.real-estate-entity"),
            new DateTime(2026, 12, 31),
            new FrameworkAccountingEngineInput(1000m, "USD",
                InvestmentPropertyModel: "cost",
                InvestmentPropertyHeldForRentalOrCapitalAppreciation: true,
                InvestmentPropertyControlObtained: true,
                InvestmentPropertyCostReliablyMeasurable: true,
                InvestmentPropertyAccumulatedDepreciation: 50m,
                InvestmentPropertyUsefulLifeMonths: 120,
                InvestmentPropertyElapsedMonths: 12,
                InvestmentPropertyUsGaapRealEstateEntityEligible: true,
                InvestmentPropertyValuationEvidenceReference: "ASC970-REGISTER-001"));

        Assert.True(result.Recognised);
        Assert.Equal(850m, result.MeasuredCarryingAmount);
        Assert.Equal(100m, result.PeriodDepreciation);
    }

    [Theory]
    [InlineData("IFRS", "ifrs.investment-property.ias40.model")]
    [InlineData("IFRS_FOR_SME", "ifrs-sme.investment-property.section16.model")]
    [InlineData("US_GAAP", "us-gaap.investment-property.asc970.real-estate-entity")]
    [InlineData("IPSAS_ACCRUAL", "ipsas.investment-property.ipsas16.model")]
    public void Investment_property_fails_closed_without_control_or_valid_framework_valuation(
        string framework, string treatmentCode)
    {
        var input = new FrameworkAccountingEngineInput(1000m, "USD",
            InvestmentPropertyModel: "fair-value",
            InvestmentPropertyHeldForRentalOrCapitalAppreciation: true,
            InvestmentPropertyControlObtained: false,
            InvestmentPropertyCostReliablyMeasurable: true,
            InvestmentPropertyFairValue: 1100m,
            InvestmentPropertyValuationIndependentlyReviewed: true,
            InvestmentPropertyValuationEvidenceReference: "IP-VALUATION-NEGATIVE");
        if (framework == "US_GAAP")
            input = input with { InvestmentPropertyUsGaapRealEstateEntityEligible = true };
        if (framework == "US_GAAP")
            Assert.Throws<InvalidOperationException>(() => FrameworkAccountingTreatmentEngine.Execute(
                Policy(framework, "investment-property", treatmentCode), new DateTime(2026, 12, 31), input));
        else
        {
            var result = FrameworkAccountingTreatmentEngine.Execute(
                Policy(framework, "investment-property", treatmentCode), new DateTime(2026, 12, 31), input);
            Assert.False(result.Recognised);
            Assert.Equal(0m, result.MeasuredCarryingAmount);
        }
    }

    public static IEnumerable<object[]> BorrowingCostCases => new[]
    {
        new object[] { "IFRS", "ifrs.borrowing-costs.ias23.qualifying-asset", 100 },
        new object[] { "IFRS_FOR_SME", "ifrs-sme.borrowing-costs.section25.expense", 0 },
        new object[] { "US_GAAP", "us-gaap.borrowing-costs.asc835-20.qualifying-asset", 100 },
        new object[] { "IPSAS_ACCRUAL", "ipsas.borrowing-costs.ipsas5.qualifying-asset", 100 }
    };

    [Theory]
    [MemberData(nameof(BorrowingCostCases))]
    public void Borrowing_costs_follow_framework_specific_qualifying_asset_capitalisation(
        string framework, string treatmentCode, int expectedCapitalised)
    {
        var result = FrameworkAccountingTreatmentEngine.Execute(
            Policy(framework, "borrowing-costs", treatmentCode), new DateTime(2026, 12, 31),
            new FrameworkAccountingEngineInput(0m, "USD",
                BorrowingCostsTotalInterest: 100m,
                BorrowingCostsSpecificBorrowingInterest: 60m,
                BorrowingCostsTemporaryInvestmentIncome: 10m,
                BorrowingCostsWeightedAverageAccumulatedExpenditures: 500m,
                BorrowingCostsGeneralCapitalisationRate: 0.10m,
                BorrowingCostsQualifyingAsset: true,
                BorrowingCostsDirectlyAttributable: true,
                BorrowingCostsExpendituresIncurred: true,
                BorrowingCostsConstructionActivitiesInProgress: true,
                BorrowingCostsEvidenceReference: "BORROWING-COSTS-001"));

        Assert.Equal(expectedCapitalised > 0m, result.Recognised);
        Assert.Equal((decimal)expectedCapitalised, result.MeasuredCarryingAmount);
        Assert.Contains("borrowing-costs", result.DisclosureScheduleJson);
        Assert.Contains("BORROWING-COSTS-001", result.DisclosureScheduleJson);
    }

    [Theory]
    [InlineData("IFRS", "ifrs.borrowing-costs.ias23.qualifying-asset")]
    [InlineData("IFRS_FOR_SME", "ifrs-sme.borrowing-costs.section25.expense")]
    [InlineData("US_GAAP", "us-gaap.borrowing-costs.asc835-20.qualifying-asset")]
    [InlineData("IPSAS_ACCRUAL", "ipsas.borrowing-costs.ipsas5.qualifying-asset")]
    public void Borrowing_costs_are_not_capitalised_during_suspension_or_after_completion(
        string framework, string treatmentCode)
    {
        var result = FrameworkAccountingTreatmentEngine.Execute(
            Policy(framework, "borrowing-costs", treatmentCode), new DateTime(2026, 12, 31),
            new FrameworkAccountingEngineInput(0m, "USD",
                BorrowingCostsTotalInterest: 100m,
                BorrowingCostsSpecificBorrowingInterest: 100m,
                BorrowingCostsQualifyingAsset: true,
                BorrowingCostsDirectlyAttributable: true,
                BorrowingCostsExpendituresIncurred: true,
                BorrowingCostsConstructionActivitiesInProgress: true,
                BorrowingCostsSuspended: true,
                BorrowingCostsEvidenceReference: "BORROWING-COSTS-SUSPENDED"));

        Assert.False(result.Recognised);
        Assert.Equal(0m, result.MeasuredCarryingAmount);
        Assert.Contains("Finance costs", result.PresentationClassification);
    }

    [Fact]
    public void Borrowing_costs_reject_invalid_general_capitalisation_rate_and_unreconciled_investment_income()
    {
        var policy = Policy("IFRS", "borrowing-costs", "ifrs.borrowing-costs.ias23.qualifying-asset");
        var invalidRate = new FrameworkAccountingEngineInput(0m, "USD",
            BorrowingCostsTotalInterest: 100m, BorrowingCostsGeneralCapitalisationRate: 1.5m,
            BorrowingCostsEvidenceReference: "BORROWING-COSTS-INVALID");
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2026, 12, 31), invalidRate));
        var invalidOffset = invalidRate with
        {
            BorrowingCostsGeneralCapitalisationRate = 0.1m,
            BorrowingCostsSpecificBorrowingInterest = 10m,
            BorrowingCostsTemporaryInvestmentIncome = 20m
        };
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingTreatmentEngine.Execute(policy, new DateTime(2026, 12, 31), invalidOffset));
    }
}
