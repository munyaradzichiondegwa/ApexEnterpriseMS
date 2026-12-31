using ApexERP.Application.Services;
using System.Text.Json;
using Xunit;

namespace ApexERP.Tests;

public sealed class FrameworkAccountingAdvancedEngineTests
{
    private static FrameworkAccountingPolicyRule Policy(string framework, string topic, string code)
    {
        var statements = framework switch
        {
            "IFRS" or "IFRS_FOR_SME" => new[] { "statement-of-financial-position", "statement-of-profit-or-loss-and-oci",
                "statement-of-changes-in-equity", "statement-of-cash-flows" },
            "US_GAAP" => new[] { "balance-sheet", "income-statement", "statement-of-cash-flows", "statement-of-stockholders-equity" },
            "IPSAS_ACCRUAL" => new[] { "statement-of-financial-position", "statement-of-financial-performance",
                "statement-of-changes-in-net-assets", "cash-flow-statement" },
            "IPSAS_CASH" => new[] { "statement-of-cash-receipts-and-payments" },
            _ => Array.Empty<string>()
        };
        var disclosures = new[] { "accounting-policies", "material-judgements", "estimation-uncertainty",
            "related-parties", "commitments-contingencies", "tax", "cash-and-cash-flows", "framework-specific",
            "ipsas-budget-comparison", "ipsas-service-performance", "ipsas-non-exchange-revenue",
            "ipsas-social-benefits", "ipsas-service-concessions", "ipsas-heritage-assets",
            "ipsas-control-and-consolidation", "ipsas-public-sector-related-parties" };
        var template = topic is "presentation" or "notes-disclosures" or "public-sector-statements"
            ? JsonSerializer.Serialize(new { requiredStatementCodes = statements, requiredDisclosureCodes = disclosures })
            : "{}";
        var treatmentParameters = topic == "third-edition-transition"
            ? JsonSerializer.Serialize(new { requiredTransitionRequirementCodes = new[]
                {
                    "opening-ppe", "opening-provision", "comparative-revenue", "comparative-benefits",
                    "sme-third-edition-section-9-control", "sme-third-edition-section-11-financial-instruments",
                    "sme-third-edition-section-12-fair-value", "sme-third-edition-section-19-business-combinations",
                    "sme-third-edition-section-23-revenue", "sme-third-edition-section-24-government-grants",
                    "sme-third-edition-section-28-employee-benefits", "sme-third-edition-section-30-foreign-currency",
                    "sme-third-edition-section-35-transition", "sme-third-edition-2026-consolidation-exception",
                    "sme-third-edition-disclosure-completeness"
                } })
            : topic == "first-time-adoption"
                ? JsonSerializer.Serialize(new { requiredTransitionRequirementCodes = new[]
                    { "opening-ppe", "opening-provision", "comparative-revenue", "comparative-benefits" } })
                : "{}";
        return new(Guid.NewGuid(), Guid.NewGuid(), framework, "GB", "2026", 1, topic, "Approved standard reference",
            new DateTime(2026, 1, 1), null, "Approved recognition policy with evidence.",
            "Approved measurement policy with evidence.", "Approved presentation policy with evidence.",
            template, "Documented policy rationale and applicability.", "https://www.example.org/standard",
            false, null, null, null, "Published", Guid.NewGuid(), DateTime.UtcNow,
            Guid.NewGuid(), DateTime.UtcNow, Guid.NewGuid(), DateTime.UtcNow, DateTime.UtcNow, code, treatmentParameters);
    }

    [Theory]
    [InlineData("IFRS", "ifrs.grants.ias20.recipient")]
    [InlineData("IFRS_FOR_SME", "ifrs-sme.grants.section24.recipient")]
    public void Income_grants_are_matched_to_related_expenses(string framework, string code)
    {
        var rule = Policy(framework, "government-grants-transfers", code);
        var input = new GrantAccountingInput("recipient", "income", 1000m, 1000m,
            600m, 550m, true, false, false, false, false, false, false, 0m,
            true, true, 0m, 0m, 0, 0, false, 0m, false, false,
            Currency: "USD", GrantCashMovementEvidenceReference: "GRANT-RECEIPT-001", CashMovementReconciledToGl: true);
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.Equal(550m, result.RecognisedAmount);
        Assert.Equal(450m, result.CarryingAmount);
        Assert.True(result.Complete, string.Join("; ", result.Exceptions));
        Assert.Contains("systematically", result.DisclosureScheduleJson);
    }

    [Fact]
    public void US_GAAP_conditional_nfp_contribution_is_deferred_until_barrier_is_met()
    {
        var rule = Policy("US_GAAP", "government-grants-transfers",
            "us-gaap.contributions.asc958-605.nfp-recipient");
        var input = new GrantAccountingInput("recipient", "income", 500m, 500m, 0m, 0m,
            false, false, true, true, true, false, false, 0m,
            true, true, 0m, 0m, 0, 0, false, 0m, false, false,
            Currency: "USD", GrantCashMovementEvidenceReference: "GRANT-RECEIPT-002", CashMovementReconciledToGl: true);
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.Equal(0m, result.RecognisedAmount);
        Assert.Equal(500m, result.CarryingAmount);
        Assert.Contains("Refundable advance", result.Presentation);
    }

    [Fact]
    public void US_GAAP_business_entity_grant_does_not_inherit_nfp_contribution_guidance()
    {
        var rule = Policy("US_GAAP", "government-grants-transfers",
            "us-gaap.contributions.asc958-605.nfp-recipient");
        var input = new GrantAccountingInput("recipient", "income", 500m, 500m, 0m, 0m,
            true, true, false, false, false, false, false, 0m,
            true, true, 0m, 0m, 0, 0, false, 0m, false, false,
            Currency: "USD", GrantCashMovementEvidenceReference: "GRANT-RECEIPT-003", CashMovementReconciledToGl: true);
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input));
    }

    private static GrantAccountingInput Asc832BusinessGrantInput(
        string nature = "income", string presentation = "deferred-income") =>
        new("recipient", nature, 500m, 500m, 300m, 300m,
            true, true, false, false, false, false, false, 0m,
            true, true, 0m, 1000m, 120, 12, false, 0m, false, false,
            AssetMonthsThisPeriod: 12, AssetDepreciationThisPeriod: 100m, AssetGrantPresentation: presentation,
            Currency: "USD", GrantCashMovementEvidenceReference: "ASC832-CASH-RECEIPT",
            CashMovementReconciledToGl: true, GrantAnnualReportingPeriodStart: new DateTime(2029, 1, 1),
            IsPublicBusinessEntity: true, Asc832TransitionMethod: "modified-prospective",
            Asc832TransitionEvidenceReference: "ASC832-TRANSITION-MEMO",
            GovernmentGrantScope: "government-grant",
            GovernmentGrantScopeEvidenceReference: "GOVERNMENT-GRANT-SCOPE-MEMO",
            GrantProbabilityAssessmentEvidenceReference: "ASC832-PROBABILITY-ASSESSMENT",
            Asc832ProbableComplianceWithConditions: true, Asc832ProbableGrantReceipt: true,
            Asc832ProbableComplianceEvidenceReference: "ASC832-COMPLIANCE-PROBABLE",
            Asc832ProbableReceiptEvidenceReference: "ASC832-RECEIPT-PROBABLE",
            GrantRelatedAssetCostsIncurredThisPeriod: 1000m,
            GrantRelatedAssetCostEvidenceReference: "ASC832-ASSET-COST-REGISTER");

    [Fact]
    public void ASC832_business_entity_income_grant_matches_related_expense_and_discloses_scope()
    {
        var rule = Policy("US_GAAP", "government-grants-transfers", "us-gaap.grants.asc832.business-entity");
        var input = Asc832BusinessGrantInput() with
        {
            GrantNature = "income", AssetCost = 0m, AssetUsefulLifeMonths = 0,
            AssetGrantPresentation = "deferred-income"
        };
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2029, 12, 31), input);
        Assert.Equal(300m, result.RecognisedAmount);
        Assert.Equal(200m, result.CarryingAmount);
        Assert.Contains("ASC 832-10", result.DisclosureScheduleJson);
        Assert.Contains("GOVERNMENT-GRANT-SCOPE-MEMO", result.DisclosureScheduleJson);
    }

    [Theory]
    [InlineData("deferred-income", 50, 450)]
    [InlineData("cost-accumulation", 0, 400)]
    public void ASC832_asset_grants_apply_deferred_income_or_cost_accumulation(
        string presentation, decimal expectedIncome, decimal expectedCarrying)
    {
        var rule = Policy("US_GAAP", "government-grants-transfers", "us-gaap.grants.asc832.business-entity");
        var input = Asc832BusinessGrantInput("asset", presentation);
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2029, 12, 31), input);
        Assert.Equal(expectedIncome, result.RecognisedAmount);
        Assert.Equal(expectedCarrying, result.CarryingAmount);
    }

    [Fact]
    public void ASC832_tangible_nonmonetary_grant_requires_fair_value_even_under_cost_accumulation()
    {
        var rule = Policy("US_GAAP", "government-grants-transfers", "us-gaap.grants.asc832.business-entity");
        var input = Asc832BusinessGrantInput("asset", "cost-accumulation") with
        {
            TangibleNonmonetaryAssetGrant = true,
            TangibleNonmonetaryAssetFairValue = 500m,
            TangibleNonmonetaryAssetFairValueEvidenceReference = "INDEPENDENT-ASSET-FAIR-VALUE",
            AssetCost = 0m, GrantRelatedAssetCostsIncurredThisPeriod = 0m,
            CashReceived = 0m, GrantCashMovementEvidenceReference = null,
            CashMovementReconciledToGl = false, AssetCostEvidenceReference = "ENTITY-ASSET-COST-BASIS", AssetDepreciationThisPeriod = 0m
        };
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2029, 12, 31), input);
        Assert.Equal(0m, result.CarryingAmount);
        Assert.Contains("INDEPENDENT-ASSET-FAIR-VALUE", result.DisclosureScheduleJson);
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2029, 12, 31),
                input with { TangibleNonmonetaryAssetFairValueEvidenceReference = null }));
    }

    [Fact]
    public void ASC832_early_adoption_and_transition_method_are_evidenced()
    {
        var rule = Policy("US_GAAP", "government-grants-transfers", "us-gaap.grants.asc832.business-entity");
        var input = Asc832BusinessGrantInput() with
        {
            GrantNature = "income", AssetCost = 0m, AssetUsefulLifeMonths = 0,
            AssetGrantPresentation = "deferred-income", GrantAnnualReportingPeriodStart = new DateTime(2028, 1, 1)
        };
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2028, 12, 31), input));
        var early = input with
        {
            Asc832EarlyAdoptionApproved = true, FinancialStatementsNotYetIssued = true,
            Asc832EarlyAdoptionEvidenceReference = "ASC832-EARLY-ADOPTION-APPROVAL"
        };
        Assert.True(FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2028, 12, 31), early).Complete);
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2028, 12, 31),
                early with { FinancialStatementsNotYetIssued = false }));
    }

    [Fact]
    public void ASC832_effective_date_uses_annual_fiscal_year_start_not_interim_period_start()
    {
        var rule = Policy("US_GAAP", "government-grants-transfers", "us-gaap.grants.asc832.business-entity");
        var nonPublicEntity = Asc832BusinessGrantInput() with
        {
            IsPublicBusinessEntity = false,
            GrantAnnualReportingPeriodStart = new DateTime(2029, 1, 1),
            GrantNature = "income", AssetCost = 0m, AssetUsefulLifeMonths = 0
        };
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2029, 12, 31), nonPublicEntity));
        var effectivePeriod = nonPublicEntity with
        {
            GrantAnnualReportingPeriodStart = new DateTime(2030, 1, 1)
        };
        Assert.True(FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2030, 12, 31), effectivePeriod).Complete);
    }

    [Fact]
    public void ASC832_forgivable_loan_is_treated_as_a_grant_only_when_forgiveness_is_probable()
    {
        var rule = Policy("US_GAAP", "government-grants-transfers", "us-gaap.grants.asc832.business-entity");
        var input = Asc832BusinessGrantInput() with
        {
            GovernmentGrantScope = "forgivable-loan",
            ForgivableLoanEvidenceReference = "GOVERNMENT-FORGIVENESS-TERMS",
            GrantNature = "income", AssetCost = 0m, AssetUsefulLifeMonths = 0
        };
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2029, 12, 31), input);
        Assert.Equal(300m, result.RecognisedAmount);
        Assert.Contains("GOVERNMENT-FORGIVENESS-TERMS", result.DisclosureScheduleJson);
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2029, 12, 31),
                input with { ForgivableLoanEvidenceReference = null }));
    }

    [Fact]
    public void ASC832_requires_separate_probability_of_compliance_and_receipt()
    {
        var rule = Policy("US_GAAP", "government-grants-transfers", "us-gaap.grants.asc832.business-entity");
        var input = Asc832BusinessGrantInput() with
        {
            GrantNature = "income", AssetCost = 0m, AssetUsefulLifeMonths = 0,
            Asc832ProbableComplianceWithConditions = false
        };
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2029, 12, 31), input);
        Assert.Equal(0m, result.RecognisedAmount);
        Assert.Equal(500m, result.CarryingAmount);
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2029, 12, 31),
                input with { CashReceived = 0m, GrantCashMovementEvidenceReference = null,
                    CashMovementReconciledToGl = false, GrantReceivableRecognisedThisPeriod = 100m,
                    GrantReceivableEvidenceReference = "ASC832-AR-RECEIVABLE",
                    GrantReceivableReconciledToArGl = true }));
    }

    [Fact]
    public void ASC832_modified_retrospective_transition_requires_reconciled_adjustments()
    {
        var rule = Policy("US_GAAP", "government-grants-transfers", "us-gaap.grants.asc832.business-entity");
        var input = Asc832BusinessGrantInput() with
        {
            GrantNature = "income", AssetCost = 0m, AssetUsefulLifeMonths = 0,
            Asc832TransitionMethod = "modified-retrospective"
        };
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2029, 12, 31), input));
        var reconciled = input with
        {
            Asc832TransitionReconciliationComplete = true,
            Asc832TransitionAdjustmentEvidenceReference = "ASC832-OPENING-RETAINED-EARNINGS-RECONCILIATION"
        };
        Assert.True(FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2029, 12, 31), reconciled).Complete);
    }

    [Fact]
    public void ASC832_income_grant_repayment_reduces_deferred_income_before_earnings()
    {
        var rule = Policy("US_GAAP", "government-grants-transfers", "us-gaap.grants.asc832.business-entity");
        var input = Asc832BusinessGrantInput() with
        {
            GrantNature = "income", AssetCost = 0m, AssetUsefulLifeMonths = 0,
            AssetGrantPresentation = "deferred-income", DeferredIncomeOpening = 300m,
            CashReceived = 0m, GrantCashMovementEvidenceReference = null,
            CashMovementReconciledToGl = false, RepaymentAmount = 350m,
            GrantRepayable = true, RepaymentConditionBreach = true,
            GrantRepaymentEvidenceReference = "ASC832-REPAYMENT-DEMAND",
            GrantRepaymentReconciledToGl = true, GrantPreviouslyRecognisedAmount = 50m,
            GrantPreviouslyRecognisedEvidenceReference = "ASC832-PRIOR-REVENUE-GL",
            GrantPreviouslyRecognisedReconciledToGl = true
        };
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2029, 12, 31), input);
        Assert.Equal(-50m, result.RecognisedAmount);
        Assert.Equal(0m, result.CarryingAmount);
    }

    [Fact]
    public void IPSAS_48_provider_transfer_expense_uses_binding_arrangement_obligation_progress()
    {
        var rule = Policy("IPSAS_ACCRUAL", "government-grants-transfers",
            "ipsas.transfers.ipsas48-provider");
        var input = new GrantAccountingInput("provider", "transfer", 1000m, 1000m, 0m, 0m,
            true, false, false, false, false, true, true, 40m,
            true, true, 0m, 0m, 0, 0, false, 0m, false, false,
            Currency: "USD", GrantCashMovementEvidenceReference: "TRANSFER-DISBURSEMENT-001", CashMovementReconciledToGl: true,
            RecipientObligationProgressEvidenceReference: "RECIPIENT-PERFORMANCE-REPORT-2026",
            ProviderAdvanceRecoverable: true, ProviderAdvanceRecoveryEvidenceReference: "BINDING-AGREEMENT-RECOVERY-CLAUSE");
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.Equal(400m, result.RecognisedAmount);
        Assert.Equal(600m, result.CarryingAmount);
    }

    [Theory]
    [InlineData("IFRS", "ifrs.foreign-currency.ias21")]
    [InlineData("IFRS_FOR_SME", "ifrs-sme.foreign-currency.section30")]
    [InlineData("US_GAAP", "us-gaap.foreign-currency.asc830")]
    [InlineData("IPSAS_ACCRUAL", "ipsas.foreign-currency.ipsas4")]
    public void Foreign_currency_monetary_items_retranslate_at_closing_rate(
        string framework, string code)
    {
        var rule = Policy(framework, "foreign-currency", code);
        var input = new FxAccountingInput("USD", "ZWL", "ZWL", "monetary", 100m,
            25000m, 250m, 300m, 250m, 250m, 0m, 300m, false, 0m, 0m, 0m, 0m, 0m,
            true, true, "RATE-2026-12-31");
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.Equal(5000m, result.ExchangeDifference);
        Assert.Equal(30000m, result.CarryingAmount);
        Assert.Contains("closing rate", result.DisclosureScheduleJson);
    }

    [Fact]
    public void Historical_cost_non_monetary_item_is_not_retranslated_at_closing_rate()
    {
        var rule = Policy("IFRS", "foreign-currency", "ifrs.foreign-currency.ias21");
        var input = new FxAccountingInput("USD", "ZWL", "ZWL", "non-monetary-historical-cost",
            100m, 25000m, 250m, 300m, 250m, 250m, 0m, 300m, false, 0m, 0m, 0m, 0m, 0m,
            true, true, "RATE-HISTORICAL");
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.Equal(25000m, result.CarryingAmount);
        Assert.Equal(0m, result.ExchangeDifference);
    }

    [Fact]
    public void IAS29_restates_historical_cost_and_computes_net_monetary_position_result()
    {
        var rule = Policy("IFRS", "hyperinflation", "ifrs.hyperinflation.ias29");
        var input = new HyperinflationAccountingInput("ZWL", "CPI",
            new[] { new HyperinflationIndexPoint(new DateTime(2024, 1, 1), 80m),
                    new HyperinflationIndexPoint(new DateTime(2025, 1, 1), 100m),
                    new HyperinflationIndexPoint(new DateTime(2026, 1, 1), 200m),
                    new HyperinflationIndexPoint(new DateTime(2026, 12, 31), 250m) },
            new[] { new HyperinflationExposure(new DateTime(2026, 1, 1), 25m, "MONETARY-EXPOSURE-MOVEMENT-2026") },
            1000m, new DateTime(2025, 1, 1), 100m, true, true, false, "ZIMSTAT-CPI-2026-12",
            RestatementItems: new[] { new HyperinflationRestatementItem("PPE", "non-monetary", 1000m,
                new DateTime(2025, 1, 1), "PPE-REGISTER-2025") },
            ThreeYearCumulativeInflationRate: 1.5m, EconomyAssessmentEvidenceReference: "ECONOMY-ASSESSMENT-2026",
            PeriodStart: new DateTime(2025, 1, 1), CompleteRemeasurementSchedule: true,
            ComparativeInformationRestated: true, ComparativePeriodStart: new DateTime(2024, 1, 1),
            ComparativePeriodEnd: new DateTime(2024, 12, 31),
            ComparativeRestatementItems: new[] { new HyperinflationRestatementItem("PPE-COMP", "non-monetary", 800m,
                new DateTime(2024, 1, 1), "PPE-COMP-2024") },
            ComparativeSourceFingerprint: "IAS29-COMPARATIVE-SOURCE-SHA",
            OpeningNetMonetaryPositionEvidenceReference: "OPENING-NET-MONETARY-POSITION-2025",
            StatementTotalsReconciled: true, SourceFingerprint: "IAS29-SOURCE-SHA", StatementReconciliationEvidenceReference: "IAS29-STATEMENT-RECON-2026");
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.Equal(2500m, result.CarryingAmount);
        Assert.Equal(-156.25m, result.RecognisedAmount);
        Assert.True(result.Complete);
    }

    [Fact]
    public void US_GAAP_hyperinflation_is_not_misapplied_as_IAS29_restatement()
    {
        var rule = Policy("US_GAAP", "hyperinflation", "us-gaap.hyperinflation.asc830-highly-inflationary");
        var input = new HyperinflationAccountingInput("ARS", "CPI",
            new[] { new HyperinflationIndexPoint(new DateTime(2024, 1, 1), 80m),
                    new HyperinflationIndexPoint(new DateTime(2025, 1, 1), 100m),
                    new HyperinflationIndexPoint(new DateTime(2026, 12, 31), 250m) },
            new[] { new HyperinflationExposure(new DateTime(2026, 1, 1), 25m, "MONETARY-EXPOSURE-MOVEMENT-2026") },
            1000m, new DateTime(2025, 1, 1), 100m, true, true, false, "CPI-2026",
            ThreeYearCumulativeInflationRate: 1.5m, EconomyAssessmentEvidenceReference: "ECONOMY-ASSESSMENT-2026",
            PeriodStart: new DateTime(2025, 1, 1), CompleteRemeasurementSchedule: true,
            StatementTotalsReconciled: true, SourceFingerprint: "ASC830-NEGATIVE-SHA",
            StatementReconciliationEvidenceReference: "ASC830-NEGATIVE-RECON");
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input));
    }

    [Fact]
    public void Policy_transition_requires_three_way_independent_approval_and_reconciles_opening_equity()
    {
        var rule = Policy("IFRS", "accounting-policies-estimates-errors",
            "ifrs.policy-transition.controlled");
        var input = new AccountingPolicyTransitionInput("change-policy", "New standard requires retrospective application.",
            true, false, true, false, 1000m, 1150m, 200m, 225m, 250m, 260m,
            "IAS8-PREVIOUS", "IFRS-NEW", new DateTime(2026, 1, 1), "POLICY-MEMO-1",
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            AccountingPoliciesDisclosureComplete: true);
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.Equal(150m, result.EquityAdjustment);
        Assert.Equal(25m, result.RecognisedAmount);
        Assert.True(result.Complete);
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31),
                input with { ApprovedBy = input.PreparedBy }));
    }

    [Fact]
    public void Accounting_policy_election_requires_permitted_option_and_pre_effective_independent_approval()
    {
        var rule = Policy("IFRS", "accounting-policies-estimates-errors",
            "ifrs.policy-transition.controlled");
        var input = new AccountingPolicyTransitionInput("change-policy",
            "Required transition to the approved expected-credit-loss measurement election.",
            true, false, true, false, 1000m, 1100m, 1000m, 1050m, 500m, 550m,
            "IAS39-POLICY", "IFRS9-POLICY", new DateTime(2026, 1, 1), "POLICY-CHANGE-EVIDENCE",
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            PolicyElections: new[]
            {
                new AccountingPolicyElection("ECL-TRANSITION", "simplified-approach",
                    new[] { "simplified-approach", "general-approach" },
                    new DateTime(2026, 1, 1), "IFRS9-TRANSITION-REQUIREMENT",
                    "ECL-ELECTION-MEMO-2025", Guid.NewGuid(), new DateTime(2025, 12, 20), true)
            },
            AccountingPoliciesDisclosureComplete: true);
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.True(result.Complete);
        Assert.Equal(50m, result.RecognisedAmount);
        var lateApproval = input with
        {
            PolicyElections = input.PolicyElections!.Select(e => e with
            {
                ApprovedAt = new DateTime(2026, 1, 2)
            }).ToArray()
        };
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), lateApproval));
    }

    [Fact]
    public void Policy_transition_applies_estimates_prospectively_and_controls_voluntary_policy_changes()
    {
        var rule = Policy("IFRS", "accounting-policies-estimates-errors",
            "ifrs.policy-transition.controlled");
        var preparer = Guid.NewGuid();
        var reviewer = Guid.NewGuid();
        var approver = Guid.NewGuid();
        var estimate = new AccountingPolicyTransitionInput("change-estimate",
            "Updated expected credit loss estimate using new observable customer information.",
            false, false, true, false, 500m, 500m, 100m, 100m, 40m, 65m,
            "ECL-POLICY-2025", "ECL-ESTIMATE-2026", new DateTime(2026, 1, 1),
            "ECL-ESTIMATE-REPORT-2026", preparer, reviewer, approver,
            AccountingPoliciesDisclosureComplete: true);
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), estimate);
        Assert.True(result.Complete);
        Assert.Equal(25m, result.RecognisedAmount);
        Assert.Equal(0m, result.EquityAdjustment);
        Assert.Contains("prospectively", result.Presentation);

        var voluntaryPolicyChange = estimate with
        {
            ChangeType = "change-policy",
            RequiredByNewStandard = false,
            MoreReliableAndRelevant = false
        };
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), voluntaryPolicyChange));
    }

    [Fact]
    public void Policy_transition_supports_evidenced_earliest_practicable_application()
    {
        var rule = Policy("IFRS", "accounting-policies-estimates-errors",
            "ifrs.policy-transition.controlled");
        var input = new AccountingPolicyTransitionInput("change-policy",
            "Retrospective application is impracticable because the prior-period source records cannot be reconstructed.",
            false, true, false, false, 1000m, 1000m, 200m, 200m, 250m, 270m,
            "IAS8-PREVIOUS", "IFRS-NEW", new DateTime(2026, 1, 1), "POLICY-IMPRacticABILITY-MEMO",
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            EarliestPracticableApplicationDate: new DateTime(2026, 7, 1),
            ImpracticabilityReason: "Source records for the comparative period are irretrievable after documented recovery attempts.",
            ImpracticabilityEvidenceReference: "ARCHIVE-RECOVERY-REPORT-2026",
            AccountingPoliciesDisclosureComplete: true);
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.True(result.Complete);
        Assert.Equal(20m, result.RecognisedAmount);
        Assert.Equal(0m, result.EquityAdjustment);
        Assert.Contains("earliestPracticableApplicationDate", result.DisclosureScheduleJson);
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31),
                input with { ImpracticabilityEvidenceReference = null }));
    }

    [Fact]
    public void IFRS18_transition_requires_approved_comparative_mappings_and_complete_disclosures()
    {
        var rule = Policy("IFRS", "ifrs18-transition", "ifrs.presentation.ifrs18-transition");
        var lines = Ifrs18TransitionLines();
        var notePreparer = Guid.NewGuid();
        var noteReviewer = Guid.NewGuid();
        var transitionDisclosureCodes = new[]
        {
            "ifrs18-comparative-category-reconciliation", "ifrs18-subtotal-reconciliation",
            "ifrs18-mpm-reconciliation", "ifrs18-operating-expense-analysis",
            "ifrs18-expense-by-nature", "ifrs18-main-business-activity",
            "ifrs18-transition-disclosures"
        };
        var transitionEvidence = transitionDisclosureCodes.Select(code =>
        {
            var notApplicable = code is "ifrs18-mpm-reconciliation" or "ifrs18-expense-by-nature";
            return new FrameworkDisclosureEvidence(code, notApplicable ? "not-applicable" : "prepared",
                $"EVIDENCE-{code}", notApplicable ? "No MPM is communicated and expenses are presented by nature." : "Approved and reconciled IFRS 18 transition schedule.",
                notePreparer, noteReviewer, new DateTime(2027, 1, 1), new DateTime(2027, 1, 2),
                new DateTime(2027, 1, 1), new DateTime(2027, 12, 31),
                "{\"schedule\":\"complete\"}", "SHA256-REPORT", true, true, notApplicable, true, true);
        }).ToArray();
        var input = new Ifrs18TransitionInput(new DateTime(2027, 1, 1), new DateTime(2027, 12, 31),
            new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), lines,
            900m, 900m, true, true, true, true, "SHA256-REPORT", "IFRS18-TRANSITION-APPROVAL", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            ComparativeSubtotals: new Ifrs18ComparativeSubtotals(1000m, 1000m, -100m, 0m, 0m),
            MainBusinessActivityAssessmentComplete: true,
            MainBusinessActivityAssessmentEvidenceReference: "MAIN-BUSINESS-ACTIVITY-ASSESSMENT-2027",
            MainBusinessActivityDeclarations: Array.Empty<Ifrs18MainBusinessActivityDeclaration>(),
            OperatingExpensePresentationMethod: "nature", TotalOperatingExpenses: 300m,
            OperatingExpenseLines: new[] { new Ifrs18OperatingExpenseLine("ADMIN", "nature", 300m, "EXPENSE-NOTE-2026", true) },
            TransitionDisclosureEvidence: transitionEvidence);
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2027, 12, 31), input);
        Assert.True(result.Complete, string.Join("; ", result.Exceptions));
        Assert.Equal(0m, result.RecognisedAmount);
        Assert.Contains("totalProfitOrLossPreserved", result.DisclosureScheduleJson);
        Assert.Contains("lineLevelReconciliation", result.DisclosureScheduleJson);
        var restatedLines = lines.Select(line => line.AccountCode switch
        {
            "4000" => line with { ComparativeAmount = 1290m, RestatedAmount = 1290m },
            "5000" => line with { ComparativeAmount = -290m, RestatedAmount = -290m },
            _ => line
        }).ToArray();
        var lineRestatement = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2027, 12, 31),
            input with { ComparativeLines = restatedLines, TotalOperatingExpenses = 290m,
                OperatingExpenseLines = new[] { new Ifrs18OperatingExpenseLine("ADMIN", "nature", 290m, "EXPENSE-NOTE-2026", true) } });
        Assert.True(lineRestatement.Complete, string.Join("; ", lineRestatement.Exceptions));
        Assert.Contains("amountDifference", lineRestatement.DisclosureScheduleJson);
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2027, 12, 31),
                input with { ComparativeLines = lines.Select(line => line.AccountCode == "4000"
                    ? line with { RestatementEvidenceReference = null } : line).ToArray() }));
        var incomplete = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2027, 12, 31),
            input with { RequiredNoteDisclosuresComplete = false });
        Assert.False(incomplete.Complete);
        Assert.NotEmpty(incomplete.Exceptions);
        var financingAsOperating = input with
        {
            ComparativeLines = new[]
            {
                lines[0], lines[1],
                lines[2] with
                {
                    Ifrs18Category = "Operating",
                    MainBusinessActivityType = "providing-financing-to-customers",
                    MainBusinessActivityJudgementReference = "MAIN-FINANCE-ACTIVITY-2027"
                }
            },
            ComparativeSubtotals = new Ifrs18ComparativeSubtotals(900m, 900m, 0m, 0m, 0m),
            TotalOperatingExpenses = 400m,
            OperatingExpenseLines = new[] { new Ifrs18OperatingExpenseLine("ADMIN", "nature", 400m, "EXPENSE-NOTE-2026", true) },
            MainBusinessActivityDeclarations = new[]
            {
                new Ifrs18MainBusinessActivityDeclaration("providing-financing-to-customers", true,
                    new DateTime(2027, 1, 1), null, "MAIN-FINANCE-ACTIVITY-2027",
                    "MAIN-FINANCE-ACTIVITY-APPROVAL", Guid.NewGuid(), new DateTime(2027, 1, 1))
            }
        };
        var mainActivityResult = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2027, 12, 31), financingAsOperating);
        Assert.True(mainActivityResult.Complete, string.Join("; ", mainActivityResult.Exceptions));
        var missingMainActivityJudgement = financingAsOperating with
        {
            MainBusinessActivityDeclarations = Array.Empty<Ifrs18MainBusinessActivityDeclaration>()
        };
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2027, 12, 31), missingMainActivityJudgement));
    }

    [Theory]
    [InlineData("IFRS")]
    [InlineData("IFRS_FOR_SME")]
    [InlineData("US_GAAP")]
    [InlineData("IPSAS_ACCRUAL")]
    public void Statement_pack_requires_balanced_statements_and_complete_notes(string framework)
    {
        var rule = Policy(framework, "presentation", $"{framework.ToLowerInvariant()}.presentation.statement-pack");
        var statementCodes = framework switch
        {
            "IFRS" or "IFRS_FOR_SME" => new[] { "statement-of-financial-position", "statement-of-profit-or-loss-and-oci",
                "statement-of-changes-in-equity", "statement-of-cash-flows" },
            "US_GAAP" => new[] { "balance-sheet", "income-statement", "statement-of-cash-flows", "statement-of-stockholders-equity" },
            "IPSAS_ACCRUAL" => new[] { "statement-of-financial-position", "statement-of-financial-performance",
                "statement-of-changes-in-net-assets", "cash-flow-statement" },
            _ => Array.Empty<string>()
        };
        var disclosureCodes = new[] { "accounting-policies", "material-judgements", "estimation-uncertainty",
            "related-parties", "commitments-contingencies", "tax", "cash-and-cash-flows", "framework-specific" };
        disclosureCodes = FrameworkDisclosures(framework, disclosureCodes);
        using (var template = System.Text.Json.JsonDocument.Parse(rule.DisclosureTemplateJson))
        {
            if (template.RootElement.TryGetProperty("requiredDisclosureCodes", out var templateCodes) &&
                templateCodes.ValueKind == System.Text.Json.JsonValueKind.Array)
                disclosureCodes = disclosureCodes.Concat(templateCodes.EnumerateArray()
                    .Select(value => value.GetString() ?? string.Empty)
                    .Where(value => value.Length > 0).ToArray())
                    .Distinct(StringComparer.Ordinal).ToArray();
            if (template.RootElement.TryGetProperty("requiredStatementCodes", out var templateStatements) &&
                templateStatements.ValueKind == System.Text.Json.JsonValueKind.Array)
                statementCodes = statementCodes.Concat(templateStatements.EnumerateArray()
                    .Select(value => value.GetString() ?? string.Empty)
                    .Where(value => value.Length > 0).ToArray())
                    .Distinct(StringComparer.Ordinal).ToArray();
        }
        var lines = StatementLines(framework, statementCodes, 1000m, 600m, 400m,
            100m, 150m, 40m, 10m, 350m, 400m, 60m, -10m);
        var input = new FrameworkStatementPackInput(framework, new DateTime(2026, 1, 1),
            new DateTime(2026, 12, 31), "USD", lines,
            1000m, 600m, 400m, 100m, 150m, 40m, 10m,
            350m, 400m, 60m, -10m, true, true, true, true, true, true, true,
            true, true, true, false, true, "PACK-SHA",
            statementCodes, disclosureCodes, true, true, true, DisclosureEvidence: DisclosureEvidence(disclosureCodes, "PACK-SHA"), ComparativePeriodStart: new DateTime(2025, 1, 1),
            ComparativePeriodEnd: new DateTime(2025, 12, 31),
            ComparativeLines: ComparativeStatementLines(lines),
            ComparativeSourceFingerprint: "COMPARATIVE-SOURCE-SHA",
            PublicSectorServicePerformanceLines: new[] { new PublicSectorServicePerformanceLine("SERVICE-1", "Services delivered", 100m, 95m, "units", "SERVICE-EVIDENCE", true) });
        input = input with { BudgetComparisonRequired = false };
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.True(result.Complete, string.Join("; ", result.Exceptions));

        var fieldSchemaRule = rule with
        {
            DisclosureTemplateJson = JsonSerializer.Serialize(new
            {
                requiredStatementCodes = statementCodes,
                requiredDisclosureCodes = disclosureCodes,
                requiredDisclosureFields = new Dictionary<string, string[]>
                {
                    ["framework-specific"] = ["applicabilityAssessment", "sourceScheduleReference"]
                }
            })
        };
        var fieldEvidence = input.DisclosureEvidence!.ToArray();
        var frameworkSpecificIndex = Array.FindIndex(fieldEvidence, item => item.DisclosureCode == "framework-specific");
        Assert.True(frameworkSpecificIndex >= 0);
        fieldEvidence[frameworkSpecificIndex] = fieldEvidence[frameworkSpecificIndex] with
        {
            ScheduleJson = """{"applicabilityAssessment":"Applicable and assessed","sourceScheduleReference":"FRAMEWORK-NOTE-001"}"""
        };
        var fieldSchemaPass = FrameworkAccountingAdvancedEngine.Execute(fieldSchemaRule,
            new DateTime(2026, 12, 31), input with { DisclosureEvidence = fieldEvidence });
        Assert.True(fieldSchemaPass.Complete, string.Join("; ", fieldSchemaPass.Exceptions));

        fieldEvidence[frameworkSpecificIndex] = fieldEvidence[frameworkSpecificIndex] with
        {
            ScheduleJson = """{"applicabilityAssessment":"Applicable and assessed"}"""
        };
        var missingRequiredDisclosureField = FrameworkAccountingAdvancedEngine.Execute(fieldSchemaRule,
            new DateTime(2026, 12, 31), input with { DisclosureEvidence = fieldEvidence });
        Assert.False(missingRequiredDisclosureField.Complete);
        Assert.Contains(missingRequiredDisclosureField.Exceptions,
            issue => issue.Contains("required schedule fields"));

        var invalidFieldSchemaRule = fieldSchemaRule with
        {
            DisclosureTemplateJson = JsonSerializer.Serialize(new
            {
                requiredStatementCodes = statementCodes,
                requiredDisclosureCodes = disclosureCodes,
                requiredDisclosureFields = new Dictionary<string, string[]>
                {
                    ["not-a-required-disclosure"] = ["sourceReference"]
                }
            })
        };
        var invalidFieldSchema = FrameworkAccountingAdvancedEngine.Execute(invalidFieldSchemaRule,
            new DateTime(2026, 12, 31), input with { DisclosureEvidence = fieldEvidence });
        Assert.False(invalidFieldSchema.Complete);
        Assert.Contains(invalidFieldSchema.Exceptions,
            issue => issue.Contains("must reference a required disclosure code"));

        var emptyFieldSchemaRule = fieldSchemaRule with
        {
            DisclosureTemplateJson = JsonSerializer.Serialize(new
            {
                requiredStatementCodes = statementCodes,
                requiredDisclosureCodes = disclosureCodes,
                requiredDisclosureFields = new Dictionary<string, string[]>
                {
                    ["framework-specific"] = Array.Empty<string>()
                }
            })
        };
        var emptyFieldSchema = FrameworkAccountingAdvancedEngine.Execute(emptyFieldSchemaRule,
            new DateTime(2026, 12, 31), input with { DisclosureEvidence = fieldEvidence });
        Assert.False(emptyFieldSchema.Complete);
        Assert.Contains(emptyFieldSchema.Exceptions,
            issue => issue.Contains("unique, non-empty field names"));

        var nonStringFieldSchemaRule = fieldSchemaRule with
        {
            DisclosureTemplateJson = JsonSerializer.Serialize(new
            {
                requiredStatementCodes = statementCodes,
                requiredDisclosureCodes = disclosureCodes,
                requiredDisclosureFields = new Dictionary<string, object[]>
                {
                    ["framework-specific"] = new object[] { "scheduleTitle", 17 }
                }
            })
        };
        var nonStringFieldSchema = FrameworkAccountingAdvancedEngine.Execute(nonStringFieldSchemaRule,
            new DateTime(2026, 12, 31), input with { DisclosureEvidence = fieldEvidence });
        Assert.False(nonStringFieldSchema.Complete);
        Assert.Contains(nonStringFieldSchema.Exceptions,
            issue => issue.Contains("unique, non-empty field names"));

        var malformedDisclosureCodesRule = rule with
        {
            DisclosureTemplateJson = JsonSerializer.Serialize(new
            {
                requiredStatementCodes = statementCodes,
                requiredDisclosureCodes = new object[] { "framework-specific", 17 }
            })
        };
        var malformedDisclosureCodes = FrameworkAccountingAdvancedEngine.Execute(
            malformedDisclosureCodesRule, new DateTime(2026, 12, 31), input);
        Assert.False(malformedDisclosureCodes.Complete);
        Assert.Contains(malformedDisclosureCodes.Exceptions,
            issue => issue.Contains("requiredDisclosureCodes must be a non-empty array of unique, non-blank strings"));

        var duplicateDisclosureCodesRule = rule with
        {
            DisclosureTemplateJson = JsonSerializer.Serialize(new
            {
                requiredStatementCodes = statementCodes,
                requiredDisclosureCodes = new[] { "framework-specific", "framework-specific" }
            })
        };
        var duplicateDisclosureCodes = FrameworkAccountingAdvancedEngine.Execute(
            duplicateDisclosureCodesRule, new DateTime(2026, 12, 31), input);
        Assert.False(duplicateDisclosureCodes.Complete);
        Assert.Contains(duplicateDisclosureCodes.Exceptions,
            issue => issue.Contains("requiredDisclosureCodes must be a non-empty array of unique, non-blank strings"));

        var duplicateStatementCodesRule = rule with
        {
            DisclosureTemplateJson = JsonSerializer.Serialize(new
            {
                requiredStatementCodes = new[] { statementCodes[0], statementCodes[0] },
                requiredDisclosureCodes = disclosureCodes
            })
        };
        var duplicateStatementCodes = FrameworkAccountingAdvancedEngine.Execute(
            duplicateStatementCodesRule, new DateTime(2026, 12, 31), input);
        Assert.False(duplicateStatementCodes.Complete);
        Assert.Contains(duplicateStatementCodes.Exceptions,
            issue => issue.Contains("requiredStatementCodes must be a non-empty array of unique, non-blank strings"));

        var emptyStatementCodesRule = rule with
        {
            DisclosureTemplateJson = JsonSerializer.Serialize(new
            {
                requiredStatementCodes = Array.Empty<string>(),
                requiredDisclosureCodes = disclosureCodes
            })
        };
        var emptyStatementCodes = FrameworkAccountingAdvancedEngine.Execute(
            emptyStatementCodesRule, new DateTime(2026, 12, 31), input);
        Assert.False(emptyStatementCodes.Complete);
        Assert.Contains(emptyStatementCodes.Exceptions,
            issue => issue.Contains("requiredStatementCodes must be a non-empty array of unique, non-blank strings"));

        var mismatchedLine = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31),
            input with { Lines = StatementLines(framework, statementCodes, 999m, 600m, 400m,
                100m, 150m, 40m, 10m, 350m, 400m, 60m, -10m) });
        Assert.False(mismatchedLine.Complete);
        Assert.Contains(mismatchedLine.Exceptions, issue => issue.Contains("TOTAL_ASSETS"));
        var incomplete = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31),
            input with { FrameworkSpecificNotesComplete = false });
        Assert.False(incomplete.Complete);
        Assert.Contains(incomplete.Exceptions, x => x.Contains("Framework-specific notes"));
        var missingComparative = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31),
            input with { ComparativeLines = Array.Empty<ComparativeStatementLineInput>() });
        Assert.False(missingComparative.Complete);
        Assert.Contains(missingComparative.Exceptions, issue => issue.Contains("comparative information"));
        var incompleteComparativeMapping = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31),
            input with { ComparativeLines = ComparativeStatementLines(lines).Skip(1).ToArray() });
        Assert.False(incompleteComparativeMapping.Complete);
        Assert.Contains(incompleteComparativeMapping.Exceptions, issue => issue.Contains("Comparative statement-line coverage"));
        var unbalancedComparative = ComparativeStatementLines(lines)
            .Select(line => line.LineCode == "TOTAL_EQUITY" &&
                line.StatementCode == (framework == "US_GAAP" ? "balance-sheet" : "statement-of-financial-position")
                ? line with { Amount = line.Amount + 1m } : line).ToArray();
        var badComparativePosition = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31),
            input with { ComparativeLines = unbalancedComparative });
        Assert.False(badComparativePosition.Complete);
        Assert.Contains(badComparativePosition.Exceptions, issue => issue.Contains("Comparative statement of financial position"));
        var unbalancedComparativeCash = ComparativeStatementLines(lines)
            .Select(line => line.LineCode == "CLOSING_CASH" ? line with { Amount = line.Amount + 1m } : line).ToArray();
        var badComparativeCash = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31),
            input with { ComparativeLines = unbalancedComparativeCash });
        Assert.False(badComparativeCash.Complete);
        Assert.Contains(badComparativeCash.Exceptions, issue => issue.Contains("Comparative cash flow"));
    }

    [Fact]
    public void IPSAS_statement_pack_requires_budget_and_public_sector_disclosures()
    {
        var rule = Policy("IPSAS_ACCRUAL", "presentation", "ipsas_accrual.presentation.statement-pack");
        var statements = new[] { "statement-of-financial-position", "statement-of-financial-performance",
            "statement-of-changes-in-net-assets", "cash-flow-statement", "statement-of-comparison-of-budget-and-actual-amounts" };
        var disclosures = new[] { "accounting-policies", "material-judgements", "estimation-uncertainty",
            "related-parties", "commitments-contingencies", "tax", "cash-and-cash-flows", "framework-specific",
            "ipsas-budget-comparison", "ipsas-service-performance", "ipsas-non-exchange-revenue",
            "ipsas-social-benefits", "ipsas-service-concessions", "ipsas-heritage-assets",
            "ipsas-control-and-consolidation", "ipsas-public-sector-related-parties" };
        disclosures = FrameworkDisclosures("IPSAS_ACCRUAL", disclosures);
        var lines = StatementLines("IPSAS_ACCRUAL", statements, 1000m, 600m, 400m,
            100m, 150m, 40m, 10m, 350m, 400m, 60m, -10m, sourceFingerprint: "IPSAS-PACK");
        var input = new FrameworkStatementPackInput("IPSAS_ACCRUAL", new DateTime(2026, 1, 1),
            new DateTime(2026, 12, 31), "USD", lines,
            1000m, 600m, 400m, 100m, 150m, 40m, 10m, 350m, 400m, 60m, -10m,
            true, true, true, true, true, true, true, true, true, true, true, false, "IPSAS-PACK",
            statements, disclosures, true, true, true, DisclosureEvidence: DisclosureEvidence(disclosures, "IPSAS-PACK"), ComparativePeriodStart: new DateTime(2025, 1, 1),
            ComparativePeriodEnd: new DateTime(2025, 12, 31),
            ComparativeLines: ComparativeStatementLines(lines),
            ComparativeSourceFingerprint: "COMPARATIVE-SOURCE-SHA");
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.False(result.Complete);
        Assert.Contains(result.Exceptions, x => x.Contains("budget comparison"));
        Assert.Contains(result.Exceptions, x => x.Contains("service-performance"));
        var duplicate = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31),
            input with { Lines = lines.Concat(new[] { lines.First(line => line.LineCode == "TOTAL_ASSETS") }).ToArray() });
        Assert.False(duplicate.Complete);
        Assert.Contains(duplicate.Exceptions, x => x.Contains("duplicate statement/line"));
    }
    [Fact]
    public void Foreign_operation_translation_reserve_reconciles_opening_rate_income_and_owner_transactions()
    {
        var rule = Policy("IFRS", "foreign-currency", "ifrs.foreign-currency.ias21");
        var input = new FxAccountingInput("USD", "ZWL", "USD", "foreign-operation",
            0m, 0m, 2.4m, 2.5m, 2.0m, 2.0m, 0m, 2.5m, true,
            1000m, 1500m, 1000m, 200m, 100m, true, true, "FOREIGN-OP-TRANSLATION",
            PresentationOpeningRate: 2.0m, PresentationClosingRate: 2.5m,
            PresentationRateEvidenceReference: "FOREIGN-OP-USD-RATES",
            ForeignOperationTranslationEvidenceReference: "FOREIGN-OP-TRANSLATION-APPROVAL",
            ForeignOperationOpeningNetAssetsEvidenceReference: "FOREIGN-OP-OPENING-NET-ASSETS",
            ForeignOperationClosingNetAssetsEvidenceReference: "FOREIGN-OP-CLOSING-NET-ASSETS",
            ForeignOperationIncomeExpenseEvidenceReference: "FOREIGN-OP-INCOME-EXPENSE",
            ForeignOperationOwnerTransactionsEvidenceReference: "FOREIGN-OP-OWNER-TRANSACTIONS",
            NciAttributionPercentage: 20m, IsSubsidiaryForeignOperation: true);
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.Equal(650m, result.EquityAdjustment);
        Assert.Equal(550m, result.OtherComprehensiveIncome);
        Assert.Equal(550m, result.ExchangeDifference);
    }


    [Fact]
    public void Foreign_operation_partial_subsidiary_disposal_without_loss_of_control_reattributes_cta_to_nci()
    {
        var rule = Policy("IFRS", "foreign-currency", "ifrs.foreign-currency.ias21");
        var input = new FxAccountingInput("USD", "ZWL", "USD", "foreign-operation",
            0m, 0m, 2.4m, 2.5m, 2.0m, 2.0m, 0m, 2.5m, true,
            1000m, 1500m, 1000m, 200m, 100m, true, true, "FOREIGN-OP-TRANSLATION",
            PresentationOpeningRate: 2m, PresentationClosingRate: 2.5m,
            PresentationRateEvidenceReference: "FOREIGN-OP-PRESENTATION-RATES",
            ForeignOperationTranslationEvidenceReference: "FOREIGN-OP-APPROVAL",
            ForeignOperationOpeningNetAssetsEvidenceReference: "OPENING-NET-ASSETS",
            ForeignOperationClosingNetAssetsEvidenceReference: "CLOSING-NET-ASSETS",
            ForeignOperationIncomeExpenseEvidenceReference: "INCOME-EXPENSE-TRANSLATION",
            ForeignOperationOwnerTransactionsEvidenceReference: "OWNER-TRANSACTIONS",
            NciAttributionPercentage: 20m, IsSubsidiaryForeignOperation: true,
            DisposalPercentage: 10m, DisposalEvidenceReference: "PARTIAL-DISPOSAL-APPROVAL");
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.Equal(650m, result.EquityAdjustment);
        Assert.Equal(550m, result.OtherComprehensiveIncome);
        Assert.Equal(0m, result.RecognisedAmount);
        Assert.Contains("reattributedToNci", result.DisclosureScheduleJson);
    }

    [Fact]
    public void Foreign_operation_loss_of_control_reclassifies_parent_cta_to_profit_or_loss()
    {
        var rule = Policy("IFRS", "foreign-currency", "ifrs.foreign-currency.ias21");
        var input = new FxAccountingInput("USD", "ZWL", "USD", "foreign-operation",
            0m, 0m, 2.4m, 2.5m, 2.0m, 2.0m, 0m, 2.5m, true,
            1000m, 1500m, 1000m, 200m, 100m, true, true, "FOREIGN-OP-TRANSLATION",
            PresentationOpeningRate: 2m, PresentationClosingRate: 2.5m,
            PresentationRateEvidenceReference: "FOREIGN-OP-PRESENTATION-RATES",
            ForeignOperationTranslationEvidenceReference: "FOREIGN-OP-APPROVAL",
            ForeignOperationOpeningNetAssetsEvidenceReference: "OPENING-NET-ASSETS",
            ForeignOperationClosingNetAssetsEvidenceReference: "CLOSING-NET-ASSETS",
            ForeignOperationIncomeExpenseEvidenceReference: "INCOME-EXPENSE-TRANSLATION",
            ForeignOperationOwnerTransactionsEvidenceReference: "OWNER-TRANSACTIONS",
            NciAttributionPercentage: 20m, IsSubsidiaryForeignOperation: true,
            DisposalPercentage: 100m, ControlLostOnDisposal: true,
            DisposalEvidenceReference: "LOSS-OF-CONTROL-APPROVAL");
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.Equal(0m, result.EquityAdjustment);
        Assert.Equal(30m, result.OtherComprehensiveIncome);
        Assert.Equal(520m, result.RecognisedAmount);
        Assert.Contains("controlLostOnDisposal", result.DisclosureScheduleJson);
    }

    [Fact]
    public void Grant_income_release_reconciles_opening_deferred_income_and_current_receipts()
    {
        var rule = Policy("IFRS", "government-grants-transfers", "ifrs.grants.ias20.recipient");
        var input = new GrantAccountingInput("recipient", "income", 1000m, 100m, 250m, 200m,
            true, false, false, false, false, false, false, 0m,
            true, true, 400m, 0m, 0, 0, false, 0m, false, false,
            Currency: "USD", GrantCashMovementEvidenceReference: "GRANT-RECEIPT-004", CashMovementReconciledToGl: true);
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.Equal(200m, result.RecognisedAmount);
        Assert.Equal(300m, result.CarryingAmount);
    }

    [Fact]
    public void Asset_grant_deferred_income_release_is_periodised_and_rolls_forward()
    {
        var rule = Policy("IFRS", "government-grants-transfers", "ifrs.grants.ias20.recipient");
        var input = new GrantAccountingInput("recipient", "asset", 1200m, 0m, 0m, 0m,
            true, false, false, false, false, false, false, 0m,
            true, true, 1200m, 2000m, 120, 24, false, 0m, false, false,
            AssetMonthsThisPeriod: 12);
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.Equal(120m, result.RecognisedAmount);
        Assert.Equal(1080m, result.CarryingAmount);
    }

    [Fact]
    public void US_GAAP_highly_inflationary_entity_uses_ASC830_reporting_currency_remeasurement()
    {
        var rule = Policy("US_GAAP", "hyperinflation", "us-gaap.hyperinflation.asc830-highly-inflationary");
        var input = new HyperinflationAccountingInput("ARS", "CPI",
            Array.Empty<HyperinflationIndexPoint>(), Array.Empty<HyperinflationExposure>(),
            0m, default, 0m, true, true, false, "ASC830-HIGH-INFLATION",
            UsGaapRemeasurementItems: new[]
            {
                new HighInflationRemeasurementItem("CASH", "monetary", 100m, 0m, 3m, 0m, 250m, new DateTime(2026, 12, 31), "RATE-ARS-USD-CLOSE"),
                new HighInflationRemeasurementItem("PPE", "non-monetary-historical-cost", 100m, 2m, 3m, 0m, null, new DateTime(2026, 12, 31), "RATE-ARS-USD-HIST"),
                new HighInflationRemeasurementItem("REVENUE", "income-statement", 50m, 0m, 0m, 2.5m, null, new DateTime(2026, 12, 31), "RATE-ARS-USD-AVG")
            }, ReportingCurrency: "USD", ThreeYearCumulativeInflationRate: 1.2m, EconomyAssessmentEvidenceReference: "ECONOMY-ASSESSMENT-ASC830",
             PeriodStart: new DateTime(2026, 1, 1), CompleteRemeasurementSchedule: true,
             StatementTotalsReconciled: true, SourceFingerprint: "ASC830-SOURCE-SHA",
             StatementReconciliationEvidenceReference: "ASC830-STATEMENT-RECON");
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.Equal(50m, result.RecognisedAmount);
        Assert.Equal(500m, result.CarryingAmount);
        Assert.Contains("reporting-currency-as-functional-currency", result.DisclosureScheduleJson);
    }

    [Fact]
    public void IAS29_restates_multiple_non_monetary_equity_and_performance_items()
    {
        var rule = Policy("IFRS", "hyperinflation", "ifrs.hyperinflation.ias29");
        var input = new HyperinflationAccountingInput("ZWL", "CPI",
            new[] { new HyperinflationIndexPoint(new DateTime(2024, 1, 1), 80m),
                    new HyperinflationIndexPoint(new DateTime(2024, 12, 31), 90m),
                    new HyperinflationIndexPoint(new DateTime(2025, 1, 1), 100m),
                    new HyperinflationIndexPoint(new DateTime(2026, 1, 1), 200m),
                    new HyperinflationIndexPoint(new DateTime(2026, 12, 31), 250m) },
            new[] { new HyperinflationExposure(new DateTime(2026, 1, 1), 25m, "MONETARY-EXPOSURE-MOVEMENT-2026") },
            0m, default, 100m, true, true, false, "ZIMSTAT-CPI-2026",
            RestatementItems: new[]
            {
                new HyperinflationRestatementItem("PPE", "non-monetary", 1000m, new DateTime(2025, 1, 1), "PPE-REGISTER-2025"),
                new HyperinflationRestatementItem("EQUITY", "equity", 500m, new DateTime(2026, 1, 1), "EQUITY-ROLLFORWARD-2026"),
                new HyperinflationRestatementItem("CASH", "monetary", 200m, new DateTime(2026, 1, 1), "CASH-LEDGER-2026"),
                new HyperinflationRestatementItem("CURRENT-COST-ASSET", "current-cost", 100m, new DateTime(2026, 1, 1), "CURRENT-COST-VALUATION-2026")
            }, ThreeYearCumulativeInflationRate: 1.5m, EconomyAssessmentEvidenceReference: "ECONOMY-ASSESSMENT-2026",
            PeriodStart: new DateTime(2025, 1, 1), CompleteRemeasurementSchedule: true,
            ComparativeInformationRestated: true, ComparativePeriodStart: new DateTime(2024, 1, 1),
            ComparativePeriodEnd: new DateTime(2024, 12, 31),
            ComparativeRestatementItems: new[]
            {
                new HyperinflationRestatementItem("PPE-COMP", "non-monetary", 900m,
                    new DateTime(2024, 12, 31), "PPE-COMP-2024"),
                new HyperinflationRestatementItem("CASH-COMP", "monetary", 200m,
                    new DateTime(2024, 12, 31), "CASH-COMP-2024"),
                new HyperinflationRestatementItem("CURRENT-COST-COMP", "current-cost", 300m,
                    new DateTime(2024, 12, 31), "CURRENT-COST-COMP-2024")
            },
            ComparativeSourceFingerprint: "IAS29-MULTI-COMPARATIVE-SOURCE-SHA",
            OpeningNetMonetaryPositionEvidenceReference: "OPENING-NET-MONETARY-POSITION-MULTI",
            StatementTotalsReconciled: true, SourceFingerprint: "IAS29-MULTI-SHA", StatementReconciliationEvidenceReference: "IAS29-MULTI-RECON");
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.Equal(3450m, result.CarryingAmount);
        using var disclosure = JsonDocument.Parse(result.DisclosureScheduleJson);
        var currentCost = disclosure.RootElement.GetProperty("restatedItems").EnumerateArray()
            .Single(item => item.GetProperty("accountCode").GetString() == "CURRENT-COST-ASSET");
        Assert.Equal(1.25m, currentCost.GetProperty("factor").GetDecimal());
        Assert.Equal(125m, currentCost.GetProperty("restatedAmount").GetDecimal());
        var comparativeCash = disclosure.RootElement.GetProperty("comparativeRestatedItems").EnumerateArray()
            .Single(item => item.GetProperty("accountCode").GetString() == "CASH-COMP");
        Assert.Equal(250m / 90m, comparativeCash.GetProperty("factor").GetDecimal());
        Assert.Equal(555.56m, comparativeCash.GetProperty("restatedAmount").GetDecimal());
        Assert.Equal(3888.89m, disclosure.RootElement.GetProperty("comparativeRestatedItems").EnumerateArray().Sum(item => item.GetProperty("restatedAmount").GetDecimal()));
        Assert.Contains("restatedItems", result.DisclosureScheduleJson);
        Assert.Contains("comparativeRestatedItems", result.DisclosureScheduleJson);
        Assert.Contains("CURRENT-COST-ASSET", result.DisclosureScheduleJson);
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31),
                input with { ComparativeRestatementItems = Array.Empty<HyperinflationRestatementItem>() }));
    }

    [Fact]
    public void IPSAS_public_sector_pack_reconciles_budget_appropriation_and_service_performance()
    {
        var rule = Policy("IPSAS_ACCRUAL", "public-sector-statements",
            "ipsas_accrual.presentation.statement-pack");
        var statements = new[] { "statement-of-financial-position", "statement-of-financial-performance",
            "statement-of-changes-in-net-assets", "cash-flow-statement", "statement-of-comparison-of-budget-and-actual-amounts" };
        var disclosures = new[] { "accounting-policies", "material-judgements", "estimation-uncertainty",
            "related-parties", "commitments-contingencies", "tax", "cash-and-cash-flows", "framework-specific",
            "ipsas-budget-comparison", "ipsas-service-performance", "ipsas-non-exchange-revenue",
            "ipsas-social-benefits", "ipsas-service-concessions", "ipsas-heritage-assets",
            "ipsas-control-and-consolidation", "ipsas-public-sector-related-parties" };
        disclosures = FrameworkDisclosures("IPSAS_ACCRUAL", disclosures);
        var budget = new[]
        {
            new PublicSectorBudgetComparisonLine("VOTE-01", 1000m, 1200m, 1150m, false, "",
                "APPROVED-BUDGET-2026", "cash-to-accrual-reconciliation-ref-1", "MDAs-in-scope", "FY-2026")
        };
        var service = new[]
        {
            new PublicSectorServicePerformanceLine("HEALTH-01", "Primary care visits", 10000m, 9500m,
                "visits", "SERVICE-REPORT-2026", true)
        };
        var lines = StatementLines("IPSAS_ACCRUAL", statements, 1000m, 600m, 400m,
            100m, 150m, 40m, 10m, 350m, 400m, 60m, -10m, budget, "IPSAS-PUBLIC-SECTOR");
        var input = new FrameworkStatementPackInput("IPSAS_ACCRUAL", new DateTime(2026, 1, 1),
            new DateTime(2026, 12, 31), "USD", lines, 1000m, 600m, 400m,
            100m, 150m, 40m, 10m, 350m, 400m, 60m, -10m,
            true, true, true, true, true, true, true, true, true, true, true, true, "IPSAS-PUBLIC-SECTOR",
            statements, disclosures, true, true, true, budget, service, true, true, DisclosureEvidence: DisclosureEvidence(disclosures, "IPSAS-PUBLIC-SECTOR"), ComparativePeriodStart: new DateTime(2025, 1, 1),
            ComparativePeriodEnd: new DateTime(2025, 12, 31),
            ComparativeLines: ComparativeStatementLines(lines),
            ComparativeSourceFingerprint: "COMPARATIVE-SOURCE-SHA");
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.True(result.Complete);
        Assert.Contains("totalVariance", result.DisclosureScheduleJson);
        Assert.Contains("Primary care visits", result.DisclosureScheduleJson);
    }

    [Fact]
    public void Foreign_currency_liability_preserves_signed_remeasurement_and_net_investment_oci()
    {
        var rule = Policy("IFRS", "foreign-currency", "ifrs.foreign-currency.ias21");
        var liability = new FxAccountingInput("USD", "ZWL", "ZWL", "monetary",
            -100m, -25000m, 250m, 300m, 250m, 250m, 0m, 300m, false,
            0m, 0m, 0m, 0m, 0m, true, true, "FX-LIABILITY");
        var pnl = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), liability);
        Assert.Equal(-5000m, pnl.RecognisedAmount);
        Assert.Equal(-30000m, pnl.CarryingAmount);

        var netInvestment = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31),
            liability with { IsNetInvestmentInForeignOperation = true, ConsolidatedStatements = true,
                NetInvestmentMonetaryItemEvidenceReference = "NET-INVESTMENT-SETTLEMENT-NOT-PLANNED" });
        Assert.Equal(0m, netInvestment.RecognisedAmount);
        Assert.Equal(-5000m, netInvestment.OtherComprehensiveIncome);
    }

    [Fact]
    public void Advanced_engine_rejects_framework_role_and_treatment_code_mismatch()
    {
        Assert.True(FrameworkAccountingAdvancedEngine.IsSupported("IPSAS_ACCRUAL",
            "government-grants-transfers", "ipsas.grants.ipsas47-recipient"));
        var wrongRolePolicy = Policy("IPSAS_ACCRUAL", "government-grants-transfers",
            "ipsas.grants.ipsas47-recipient");
        var input = new GrantAccountingInput("provider", "transfer", 100m, 100m, 0m, 0m,
            true, false, false, false, false, true, true, 100m,
            true, true, 0m, 0m, 0, 0, false, 0m, false, false,
            Currency: "USD", GrantCashMovementEvidenceReference: "DISB-1", CashMovementReconciledToGl: true);
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingAdvancedEngine.Execute(wrongRolePolicy, new DateTime(2026, 12, 31), input));
    }

    [Fact]
    public void Monetary_item_is_first_remeasured_in_functional_currency_then_translated_to_presentation_currency()
    {
        var rule = Policy("IFRS", "foreign-currency", "ifrs.foreign-currency.ias21");
        var input = new FxAccountingInput("EUR", "USD", "GBP", "monetary", 100m,
            90m, 0.90m, 1.00m, 0.95m, 0.90m, 0m, 1m, false,
            0m, 0m, 0m, 0m, 0m, true, true, "EUR-USD-CLOSE",
            PresentationClosingRate: 0.80m, PresentationRateEvidenceReference: "USD-GBP-CLOSE");
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.Equal(80m, result.CarryingAmount);
        Assert.Equal(10m, result.ExchangeDifference);
        Assert.Contains("presentationCurrencyAmount", result.DisclosureScheduleJson);
        Assert.Contains("USD-GBP-CLOSE", result.DisclosureScheduleJson);
    }

    [Fact]
    public void Foreign_currency_presentation_requires_a_separate_evidenced_translation_rate()
    {
        var rule = Policy("IFRS", "foreign-currency", "ifrs.foreign-currency.ias21");
        var input = new FxAccountingInput("EUR", "USD", "GBP", "monetary", 100m,
            90m, 0.90m, 1.00m, 0.95m, 0.90m, 0m, 1m, false,
            0m, 0m, 0m, 0m, 0m, true, true, "EUR-USD-CLOSE");
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input));
    }

    [Fact]
    public void IFRS_first_time_adoption_reconciles_opening_equity_and_comparative_profit_or_loss()
    {
        var rule = Policy("IFRS", "first-time-adoption", "ifrs.first-time-adoption.controlled");
        var preparer = Guid.NewGuid();
        var reviewer = Guid.NewGuid();
        var approver = Guid.NewGuid();
        var input = new FirstTimeAdoptionInput("LOCAL_GAAP", "IFRS",
            new DateTime(2026, 1, 1), new DateTime(2026, 1, 1), new DateTime(2026, 12, 31),
            1000m, 1150m, 500m, 550m,
            new[]
            {
                new FirstTimeAdoptionAdjustment("PPE", "remeasure", "asset", 1000m, 1200m, 200m,
                    "opening-ppe", "Fair value deemed-cost election approved.", "PPE-VALUATION-2026", true),
                new FirstTimeAdoptionAdjustment("PROVISION", "remeasure", "liability", 200m, 250m, -50m,
                    "opening-provision", "Provision measurement aligned to IFRS recognition and measurement.", "PROVISION-ACTUARY-2026", true)
            },
            new[]
            {
                new FirstTimeAdoptionComparativeAdjustment("REVENUE", 2000m, 2100m, "IFRS15", "REVENUE-RECON-2026", true, "comparative-revenue"),
                new FirstTimeAdoptionComparativeAdjustment("EXPENSE", -1500m, -1550m, "IAS19", "EXPENSE-RECON-2026", true, "comparative-benefits")
            },
            true, true, "IFRS1-SOURCE-SHA", "IFRS1-APPROVAL", preparer, reviewer, approver,
            RequirementAssessments: FirstTimeAdoptionAssessments("IFRS", preparer, reviewer, new DateTime(2026, 12, 31)));
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.Equal(150m, result.EquityAdjustment);
        Assert.Equal(50m, result.RecognisedAmount);
        Assert.True(result.Complete, string.Join("; ", result.Exceptions));
        Assert.Contains("openingEquityReconciliation", result.DisclosureScheduleJson);
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31),
                input with { RequirementAssessments = input.RequirementAssessments!.Take(3).ToArray() }));
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31),
                input with { NewFrameworkOpeningEquity = 1200m }));
    }

    [Fact]
    public void Voluntary_accounting_policy_election_requires_permitted_option_and_consistent_application()
    {
        var rule = Policy("IFRS", "accounting-policies-estimates-errors",
            "ifrs.policy-transition.controlled");
        var preparer = Guid.NewGuid();
        var reviewer = Guid.NewGuid();
        var approver = Guid.NewGuid();
        var election = new AccountingPolicyElection("PPE-MEASUREMENT", "revaluation",
            new[] { "cost", "revaluation" }, new DateTime(2026, 1, 1),
            "IAS 16.29", "BOARD-POLICY-APPROVAL-2026", approver,
            new DateTime(2025, 12, 15), true);
        var input = new AccountingPolicyTransitionInput("change-policy",
            "Voluntary change provides more reliable and relevant information.",
            false, true, true, false, 1000m, 1020m, 200m, 205m, 250m, 255m,
            "IAS16-COST", "IAS16-REVALUATION", new DateTime(2026, 1, 1),
            "POLICY-ELECTION-MEMO", preparer, reviewer, approver,
            PolicyElections: new[] { election }, AccountingPoliciesDisclosureComplete: true);
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.True(result.Complete);
        Assert.Contains("PPE-MEASUREMENT", result.DisclosureScheduleJson);
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31),
                input with { PolicyElections = new[] { election with { ConsistentlyApplied = false } } }));
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31),
                input with { PolicyElections = new[] { election with { SelectedOption = "fair-value" } } }));
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31),
                input with { PolicyElections = new[] { election with { ApprovedAt = new DateTime(2026, 1, 2) } } }));
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31),
                input with { PolicyElections = new[] { election, election } }));
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31),
                input with { PolicyElections = new[] { election with { EvidenceReference = string.Empty } } }));
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31),
                input with { PolicyElections = new[] { election with { AuthorityReference = string.Empty } } }));
    }

    [Fact]
    public void IPSAS_cash_basis_statement_reconciles_comparatives_budget_third_party_payments_and_notes()
    {
        var rule = Policy("IPSAS_CASH", "cash-basis-recognition", "ipsas_cash.cash-basis.recognition");
        var statement = "statement-of-cash-receipts-and-payments";
        var budgetStatement = "statement-of-comparison-of-budget-and-actual-amounts";
        var lines = new[]
        {
            new StatementLineInput(statement, "OPENING_CASH_BALANCE", 100m, true, true, "IPSAS-CASH-SOURCE-SHA"),
            new StatementLineInput(statement, "CASH_RECEIPTS", 200m, true, true, "IPSAS-CASH-SOURCE-SHA"),
            new StatementLineInput(statement, "CASH_PAYMENTS", 120m, true, true, "IPSAS-CASH-SOURCE-SHA"),
            new StatementLineInput(statement, "NET_CASH_MOVEMENT", 80m, true, true, "IPSAS-CASH-SOURCE-SHA"),
            new StatementLineInput(statement, "CLOSING_CASH_BALANCE", 180m, true, true, "IPSAS-CASH-SOURCE-SHA"),
            new StatementLineInput(statement, "RECEIPT_TAXES_AND_FEES", 130m, true, true, "IPSAS-CASH-SOURCE-SHA"),
            new StatementLineInput(statement, "RECEIPT_EXTERNAL_ASSISTANCE", 50m, true, true, "IPSAS-CASH-SOURCE-SHA"),
            new StatementLineInput(statement, "RECEIPT_THIRD_PARTY_PAYMENTS", 20m, true, true, "IPSAS-CASH-SOURCE-SHA"),
            new StatementLineInput(statement, "PAYMENT_PAYROLL_AND_OPERATIONS", 60m, true, true, "IPSAS-CASH-SOURCE-SHA"),
            new StatementLineInput(statement, "PAYMENT_SUPPLIERS_AND_CAPITAL", 40m, true, true, "IPSAS-CASH-SOURCE-SHA"),
            new StatementLineInput(statement, "PAYMENT_THIRD_PARTY_PAYMENTS", 20m, true, true, "IPSAS-CASH-SOURCE-SHA"),
            new StatementLineInput(statement, "THIRD_PARTY_PAYMENTS_RECEIPTS", 20m, true, true, "IPSAS-CASH-SOURCE-SHA"),
            new StatementLineInput(statement, "THIRD_PARTY_PAYMENTS_PAYMENTS", 20m, true, true, "IPSAS-CASH-SOURCE-SHA"),
            new StatementLineInput(statement, "EXTERNAL_ASSISTANCE_RECEIPTS", 50m, true, true, "IPSAS-CASH-SOURCE-SHA"),
            new StatementLineInput(statement, "CONTROLLED_ENTITY_CASH_RECEIPTS", 80m, true, true, "IPSAS-CASH-SOURCE-SHA"),
            new StatementLineInput(statement, "CONTROLLED_ENTITY_CASH_PAYMENTS", 40m, true, true, "IPSAS-CASH-SOURCE-SHA"),
            new StatementLineInput(budgetStatement, "TOTAL_FINAL_BUDGET", 1200m, true, true, "IPSAS-CASH-SOURCE-SHA"),
            new StatementLineInput(budgetStatement, "TOTAL_ACTUAL", 1150m, true, true, "IPSAS-CASH-SOURCE-SHA")
        };
        var budget = new[]
        {
            new PublicSectorBudgetComparisonLine("VOTE-01", 1000m, 1200m, 1150m, true,
                "Delayed donor disbursement reduced cash receipts against the final budget.",
                "APPROVED-CASH-BUDGET-2026", "cash basis", "central-government-entities", "FY-2026")
        };
        var thirdParty = new[]
        {
            new IpsasCashBasisThirdPartyPaymentLine("TP-001", "Donor A", "Hospital B",
                "Medical supplies paid directly on behalf of the ministry", 20m, "TP-EVIDENCE-001", true)
        };
        var assistance = new[]
        {
            new IpsasCashBasisExternalAssistanceLine("Donor A", "Project assistance", 50m,
                new DateTime(2026, 8, 1), "EXTERNAL-ASSISTANCE-001", true, "Restricted to the approved project.")
        };
        var controlled = new[]
        {
            new IpsasCashBasisControlledEntityLine("HOSPITAL-B", "Hospital B",
                "Statutory control and governing board appointment", true, 80m, 40m, "CONTROL-EVIDENCE-001")
        };
        var disclosures = DisclosureEvidence(new[]
        {
            "cash-basis-accounting-policies", "cash-basis-cash-balances",
            "cash-basis-controlled-entities", "cash-basis-third-party-payments",
            "cash-basis-external-assistance", "cash-basis-budget-comparison",
            "cash-basis-restrictions-and-commitments"
        }, "IPSAS-CASH-SOURCE-SHA");
        var comparativeLines = new[]
        {
            new ComparativeStatementLineInput(statement, "OPENING_CASH_BALANCE", 80m, true, true, "IPSAS-CASH-COMPARATIVE-SHA"),
            new ComparativeStatementLineInput(statement, "CASH_RECEIPTS", 180m, true, true, "IPSAS-CASH-COMPARATIVE-SHA"),
            new ComparativeStatementLineInput(statement, "CASH_PAYMENTS", 110m, true, true, "IPSAS-CASH-COMPARATIVE-SHA"),
            new ComparativeStatementLineInput(statement, "NET_CASH_MOVEMENT", 70m, true, true, "IPSAS-CASH-COMPARATIVE-SHA"),
            new ComparativeStatementLineInput(statement, "CLOSING_CASH_BALANCE", 150m, true, true, "IPSAS-CASH-COMPARATIVE-SHA"),
            new ComparativeStatementLineInput(statement, "RECEIPT_TAXES_AND_FEES", 130m, true, true, "IPSAS-CASH-COMPARATIVE-SHA"),
            new ComparativeStatementLineInput(statement, "RECEIPT_EXTERNAL_ASSISTANCE", 30m, true, true, "IPSAS-CASH-COMPARATIVE-SHA"),
            new ComparativeStatementLineInput(statement, "RECEIPT_THIRD_PARTY_PAYMENTS", 20m, true, true, "IPSAS-CASH-COMPARATIVE-SHA"),
            new ComparativeStatementLineInput(statement, "PAYMENT_PAYROLL_AND_OPERATIONS", 60m, true, true, "IPSAS-CASH-COMPARATIVE-SHA"),
            new ComparativeStatementLineInput(statement, "PAYMENT_SUPPLIERS_AND_CAPITAL", 40m, true, true, "IPSAS-CASH-COMPARATIVE-SHA"),
            new ComparativeStatementLineInput(statement, "PAYMENT_THIRD_PARTY_PAYMENTS", 10m, true, true, "IPSAS-CASH-COMPARATIVE-SHA"),
            new ComparativeStatementLineInput(statement, "THIRD_PARTY_PAYMENTS_RECEIPTS", 10m, true, true, "IPSAS-CASH-COMPARATIVE-SHA"),
            new ComparativeStatementLineInput(statement, "THIRD_PARTY_PAYMENTS_PAYMENTS", 10m, true, true, "IPSAS-CASH-COMPARATIVE-SHA"),
            new ComparativeStatementLineInput(statement, "EXTERNAL_ASSISTANCE_RECEIPTS", 30m, true, true, "IPSAS-CASH-COMPARATIVE-SHA"),
            new ComparativeStatementLineInput(statement, "CONTROLLED_ENTITY_CASH_RECEIPTS", 60m, true, true, "IPSAS-CASH-COMPARATIVE-SHA"),
            new ComparativeStatementLineInput(statement, "CONTROLLED_ENTITY_CASH_PAYMENTS", 30m, true, true, "IPSAS-CASH-COMPARATIVE-SHA")
        };
        var input = new IpsasCashBasisStatementPackInput(new DateTime(2026, 1, 1),
            new DateTime(2026, 12, 31), "USD", lines, 100m, 200m, 120m, 180m,
            true, "BANK-RECONCILIATION-2026", true, true, budget, thirdParty, assistance, controlled,
            true, true, true, true, "IPSAS-CASH-SOURCE-SHA", "IPSAS-CASH-APPROVAL",
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), disclosures,
            new DateTime(2025, 1, 1), new DateTime(2025, 12, 31), comparativeLines,
            "IPSAS-CASH-COMPARATIVE-SHA");
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.True(result.Complete, string.Join("; ", result.Exceptions));
        Assert.Equal(180m, result.CarryingAmount);
        Assert.Contains("cash-basis-budget-comparison", result.DisclosureScheduleJson);

        var missingReceiptBreakdown = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31),
            input with { Lines = input.Lines.Where(line => !line.LineCode.StartsWith("RECEIPT_", StringComparison.Ordinal)).ToArray() });
        Assert.False(missingReceiptBreakdown.Complete);
        Assert.Contains(missingReceiptBreakdown.Exceptions, message => message.Contains("Gross cash receipt subclasses"));

        var incompletePaymentBreakdown = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31),
            input with { Lines = input.Lines.Where(line => !line.LineCode.StartsWith("PAYMENT_", StringComparison.Ordinal))
                .Append(new StatementLineInput(statement, "PAYMENT_OPERATING_EXPENDITURE", 119m, true, true, "IPSAS-CASH-SOURCE-SHA"))
                .ToArray() });
        Assert.False(incompletePaymentBreakdown.Complete);
        Assert.Contains(incompletePaymentBreakdown.Exceptions, message => message.Contains("Gross cash payment subclasses"));

        var mismatchedGrossReceiptBreakdown = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31),
            input with { Lines = input.Lines.Select(line => line.LineCode == "RECEIPT_TAXES_AND_FEES"
                ? line with { Amount = 129m } : line).ToArray() });
        Assert.False(mismatchedGrossReceiptBreakdown.Complete);

        var incomplete = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31),
            input with { CashPayments = 121m });
        Assert.False(incomplete.Complete);
    }

    private static StatementLineInput[] StatementLines(string framework, IEnumerable<string> statementCodes,
        decimal totalAssets, decimal totalLiabilities, decimal totalEquity,
        decimal openingCash, decimal closingCash, decimal netCashMovement, decimal fxEffectOnCash,
        decimal openingEquity, decimal closingEquity, decimal totalComprehensiveIncome, decimal ownerTransactions,
        IEnumerable<PublicSectorBudgetComparisonLine>? budgetLines = null,
        string sourceFingerprint = "PACK-SHA")
    {
        var position = framework == "US_GAAP" ? "balance-sheet" : "statement-of-financial-position";
        var performance = framework switch
        {
            "US_GAAP" => "income-statement",
            "IPSAS_ACCRUAL" => "statement-of-financial-performance",
            _ => "statement-of-profit-or-loss-and-oci"
        };
        var cash = framework == "IPSAS_ACCRUAL" ? "cash-flow-statement" : "statement-of-cash-flows";
        var equity = framework switch
        {
            "US_GAAP" => "statement-of-stockholders-equity",
            "IPSAS_ACCRUAL" => "statement-of-changes-in-net-assets",
            _ => "statement-of-changes-in-equity"
        };
        var result = new List<StatementLineInput>();
        void Add(string statement, string line, decimal amount) =>
            result.Add(new StatementLineInput(statement, line, amount, true, true, sourceFingerprint));
        foreach (var statement in statementCodes)
        {
            if (statement == position)
            {
                Add(statement, "TOTAL_ASSETS", totalAssets);
                Add(statement, "TOTAL_LIABILITIES", totalLiabilities);
                Add(statement, "TOTAL_EQUITY", totalEquity);
            }
            else if (statement == cash)
            {
                Add(statement, "OPENING_CASH", openingCash);
                Add(statement, "NET_CASH_MOVEMENT", netCashMovement);
                Add(statement, "FX_EFFECT_ON_CASH", fxEffectOnCash);
                Add(statement, "CLOSING_CASH", closingCash);
            }
            else if (statement == equity)
            {
                Add(statement, "OPENING_EQUITY", openingEquity);
                Add(statement, "TOTAL_COMPREHENSIVE_INCOME", totalComprehensiveIncome);
                Add(statement, "OWNER_TRANSACTIONS", ownerTransactions);
                Add(statement, "CLOSING_EQUITY", closingEquity);
            }
            else if (statement == performance && framework != "US_GAAP")
                Add(statement, "TOTAL_COMPREHENSIVE_INCOME", totalComprehensiveIncome);
            else if (statement == "statement-of-comparison-of-budget-and-actual-amounts" &&
                budgetLines != null && budgetLines.Any())
            {
                Add(statement, "TOTAL_FINAL_BUDGET", budgetLines.Sum(line => line.FinalBudget));
                Add(statement, "TOTAL_ACTUAL", budgetLines.Sum(line => line.Actual));
            }
            else
                Add(statement, "TOTAL", 0m);
        }
        return result.ToArray();
    }

    private static ComparativeStatementLineInput[] ComparativeStatementLines(IEnumerable<StatementLineInput> currentLines) =>
        currentLines.Select(line => new ComparativeStatementLineInput(
            line.StatementCode, line.LineCode, Math.Round(line.Amount * 0.9m, 2),
            true, true, "COMPARATIVE-SOURCE-SHA")).ToArray();

    private static FirstTimeAdoptionRequirementAssessment[] FirstTimeAdoptionAssessments(
        string framework, Guid preparer, Guid reviewer, DateTime approvedAt)
    {
        var standard = framework switch
        {
            "IFRS" => "IFRS 1",
            "IFRS_FOR_SME" => "Section 35",
            "IPSAS_ACCRUAL" => "IPSAS 33",
            _ => throw new InvalidOperationException("No first-time-adoption matrix for this framework.")
        };
        return new[]
        {
            new FirstTimeAdoptionRequirementAssessment("opening-ppe", $"{standard}.10", true, "applied",
                true, false, "PPE deemed-cost and measurement elections assessed and applied where eligible.",
                "PPE-TRANSITION-ASSESSMENT", true, Guid.NewGuid(), approvedAt),
            new FirstTimeAdoptionRequirementAssessment("opening-provision", $"{standard}.11", true, "applied",
                true, false, "Opening obligation recognition and measurement assessed against the transition standard.",
                "PROVISION-TRANSITION-ASSESSMENT", true, Guid.NewGuid(), approvedAt),
            new FirstTimeAdoptionRequirementAssessment("comparative-revenue", $"{standard}.21", true, "applied",
                false, true, "Comparative revenue recognition and measurement reconciled under the target framework.",
                "REVENUE-TRANSITION-ASSESSMENT", true, Guid.NewGuid(), approvedAt),
            new FirstTimeAdoptionRequirementAssessment("comparative-benefits", $"{standard}.22", true, "applied",
                false, true, "Comparative employee-benefit amounts reconciled under the target framework.",
                "BENEFITS-TRANSITION-ASSESSMENT", true, Guid.NewGuid(), approvedAt)
        };
    }

    private static FrameworkDisclosureEvidence[] Ifrs18TransitionDisclosureEvidence(
        string sourceFingerprint, DateTime periodStart, DateTime periodEnd,
        bool hasManagementDefinedPerformanceMeasures, string expenseMethod)
    {
        var preparer = Guid.NewGuid();
        var reviewer = Guid.NewGuid();
        var codes = new[]
        {
            "ifrs18-comparative-category-reconciliation", "ifrs18-subtotal-reconciliation",
            "ifrs18-mpm-reconciliation", "ifrs18-operating-expense-analysis",
            "ifrs18-expense-by-nature", "ifrs18-main-business-activity",
            "ifrs18-transition-disclosures"
        };
        return codes.Select(code =>
        {
            var notApplicable = code == "ifrs18-mpm-reconciliation" && !hasManagementDefinedPerformanceMeasures ||
                code == "ifrs18-expense-by-nature" && expenseMethod == "nature";
            return new FrameworkDisclosureEvidence(code, notApplicable ? "not-applicable" : "prepared",
                $"EVIDENCE-{code}", notApplicable ? "The disclosure is not applicable to the selected MPM or expense-presentation facts." :
                    "Prepared from the approved IFRS 18 comparative and disclosure schedules.",
                preparer, reviewer, periodStart, periodStart.AddDays(1), periodStart, periodEnd,
                "{\"schedule\":\"complete\"}", sourceFingerprint, true, true,
                notApplicable, true, true);
        }).ToArray();
    }

    private static Ifrs18TransitionLine[] Ifrs18TransitionLines() => new[]
    {
        new Ifrs18TransitionLine("4000", "Sales", "Revenue", "Operating", 1300m, true, "GL-4000",
            PreviouslyPresentedAmount: 1300m, RestatedAmount: 1300m,
            RestatementExplanation: "No recognition or measurement change; line mapped to the IFRS 18 operating category.",
            RestatementEvidenceReference: "IFRS18-RESTATEMENT-4000"),
        new Ifrs18TransitionLine("5000", "Operating expenses", "Operating expenses", "Operating", -300m, true, "GL-5000",
            PreviouslyPresentedAmount: -300m, RestatedAmount: -300m,
            RestatementExplanation: "No recognition or measurement change; line retained in the IFRS 18 operating category.",
            RestatementEvidenceReference: "IFRS18-RESTATEMENT-5000"),
        new Ifrs18TransitionLine("6000", "Finance costs", "Financing", "Financing", -100m, true, "GL-6000",
            PreviouslyPresentedAmount: -100m, RestatedAmount: -100m,
            RestatementExplanation: "No recognition or measurement change; line retained in the IFRS 18 financing category.",
            RestatementEvidenceReference: "IFRS18-RESTATEMENT-6000")
    };

    private static string[] FrameworkDisclosures(string framework, IEnumerable<string> existing)
    {
        var additional = framework switch
        {
            "IFRS" => new[] { "ifrs-financial-instruments-classification-measurement", "ifrs-credit-risk-ecl",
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
                "ifrs-prior-period-error-correction", "ifrs-first-time-adoption-exemptions-reconciliations" },
            "IFRS_FOR_SME" => new[] { "sme-financial-instruments-basic-and-complex", "sme-revenue-contracts",
                "sme-lease-classification-and-commitments", "sme-employee-benefits-defined-benefit",
                "sme-actuarial-assumptions-and-sensitivity", "sme-income-tax-current-deferred",
                "sme-ppe-and-investment-property", "sme-impairment-goodwill",
                "sme-provisions-contingencies", "sme-business-combinations-consolidation",
                "sme-foreign-currency-hyperinflation", "sme-government-grants-conditions",
                "sme-related-parties-key-management", "sme-share-based-payments",
                "sme-agriculture-biological-assets", "sme-subsequent-events-going-concern",
                "sme-accounting-estimates-errors-transitions", "sme-foreign-currency-exchange-differences",
                "sme-hyperinflation-price-index-and-comparatives", "sme-policy-change-and-error-correction",
                "sme-first-time-adoption-reconciliations", "sme-grant-conditions-and-unfulfilled-obligations" },
            "US_GAAP" => new[] { "usgaap-financial-instruments-credit-losses", "usgaap-fair-value-hierarchy",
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
                "usgaap-contribution-conditions-restrictions-and-refunds", "usgaap-accounting-changes-errors-and-estimates" },
            "IPSAS_ACCRUAL" => new[] { "ipsas-budget-comparison", "ipsas-service-performance",
                "ipsas-non-exchange-revenue", "ipsas-transfer-expenses-binding-arrangements",
                "ipsas-social-benefits", "ipsas-service-concessions", "ipsas-heritage-assets",
                "ipsas-control-and-consolidation", "ipsas-public-sector-related-parties",
                "ipsas-public-sector-employee-benefits", "ipsas-public-sector-financial-instruments",
                "ipsas-public-sector-tax-and-transfers", "ipsas-public-sector-foreign-currency-hyperinflation",
                "ipsas-public-sector-provisions-contingencies", "ipsas-public-sector-inventory-ppe",
                "ipsas-public-sector-borrowing-costs", "ipsas-public-sector-segment-information",
                "ipsas-public-sector-events-after-reporting-date",
                "ipsas-public-sector-budget-to-actual-reconciliation", "ipsas47-recipient-binding-arrangements-and-obligations",
                "ipsas47-non-exchange-revenue-control-and-restrictions", "ipsas48-provider-binding-arrangements-and-transfer-expenses",
                "ipsas39-public-sector-actuarial-sensitivity-and-maturity", "ipsas4-foreign-currency-exchange-differences",
                "ipsas10-hyperinflation-price-index-and-comparative-restatement",
                "ipsas-public-sector-policy-transition-and-first-time-adoption" },
            _ => Array.Empty<string>()
        };
        return existing.Concat(additional).Distinct(StringComparer.Ordinal).ToArray();
    }

    private static IReadOnlyList<FrameworkDisclosureEvidence> DisclosureEvidence(IEnumerable<string> codes, string sourceFingerprint) =>
        codes.Select(code => new FrameworkDisclosureEvidence(code, "prepared", $"DISCLOSURE-{code}",
            "Prepared from reconciled source schedules and applicable framework requirements.",
            Guid.NewGuid(), Guid.NewGuid(), new DateTime(2026, 12, 30), new DateTime(2026, 12, 31),
            new DateTime(2026, 1, 1), new DateTime(2026, 12, 31),
            "{\"schedule\":\"prepared\",\"amount\":100}", $"{sourceFingerprint}",
            true, true, false, true, true)).ToArray();

    [Fact]
    public void Accrued_grant_receivable_requires_AR_evidence_and_rolls_into_deferred_income()
    {
        var rule = Policy("IFRS", "government-grants-transfers", "ifrs.grants.ias20.recipient");
        var input = new GrantAccountingInput("recipient", "income", 1000m, 0m, 250m, 200m,
            true, false, false, false, false, false, false, 0m,
            true, true, 0m, 0m, 0, 0, false, 0m, false, false,
            Currency: "USD", GrantReceivableRecognisedThisPeriod: 300m,
            GrantReceivableEvidenceReference: "AR-GRANT-RECEIVABLE-001", GrantReceivableReconciledToArGl: true);
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.Equal(200m, result.RecognisedAmount);
        Assert.Equal(100m, result.CarryingAmount);
        Assert.Contains("AR-GRANT-RECEIVABLE-001", result.DisclosureScheduleJson);
    }

    [Fact]
    public void IFRS18_function_expense_presentation_requires_reconciled_nature_analysis()
    {
        var rule = Policy("IFRS", "ifrs18-transition", "ifrs.presentation.ifrs18-transition");
        var lines = Ifrs18TransitionLines();
        var input = new Ifrs18TransitionInput(new DateTime(2027, 1, 1), new DateTime(2027, 12, 31),
            new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), lines,
            900m, 900m, true, true, true, true, "SHA256-REPORT", "IFRS18-TRANSITION-APPROVAL",
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            ComparativeSubtotals: new Ifrs18ComparativeSubtotals(1000m, 1000m, -100m, 0m, 0m),
            MainBusinessActivityAssessmentComplete: true,
            MainBusinessActivityAssessmentEvidenceReference: "MAIN-BUSINESS-ACTIVITY-ASSESSMENT-2027",
            MainBusinessActivityDeclarations: Array.Empty<Ifrs18MainBusinessActivityDeclaration>(),
            OperatingExpensePresentationMethod: "function", TotalOperatingExpenses: 300m,
            OperatingExpenseLines: new[] { new Ifrs18OperatingExpenseLine("ADMIN", "function", 300m, "FUNCTION-EXPENSE-2026", true) },
            TransitionDisclosureEvidence: Ifrs18TransitionDisclosureEvidence("SHA256-REPORT", new DateTime(2027, 1, 1), new DateTime(2027, 12, 31), false, "function"));
        var incomplete = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2027, 12, 31), input);
        Assert.False(incomplete.Complete);
        Assert.Contains(incomplete.Exceptions, issue => issue.Contains("expense-by-nature"));
        var complete = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2027, 12, 31),
            input with { OperatingExpenseNatureLines = new[]
            {
                new Ifrs18OperatingExpenseLine("EMPLOYEE-BENEFITS", "nature", 200m, "NATURE-EMPLOYEE-2026", true),
                new Ifrs18OperatingExpenseLine("DEPRECIATION", "nature", 100m, "NATURE-DEPRECIATION-2026", true)
            } });
        Assert.True(complete.Complete, string.Join("; ", complete.Exceptions));
    }

    [Fact]
    public void IFRS18_entities_without_management_defined_performance_measures_do_not_need_an_MPM_reconciliation()
    {
        var rule = Policy("IFRS", "ifrs18-transition", "ifrs.presentation.ifrs18-transition");
        var lines = Ifrs18TransitionLines();
        var input = new Ifrs18TransitionInput(new DateTime(2027, 1, 1), new DateTime(2027, 12, 31),
            new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), lines,
            900m, 900m, false, true, true, true, "SHA256-REPORT", "IFRS18-TRANSITION-APPROVAL",
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            ComparativeSubtotals: new Ifrs18ComparativeSubtotals(1000m, 1000m, -100m, 0m, 0m),
            MainBusinessActivityAssessmentComplete: true,
            MainBusinessActivityAssessmentEvidenceReference: "MAIN-BUSINESS-ACTIVITY-ASSESSMENT-2027",
            MainBusinessActivityDeclarations: Array.Empty<Ifrs18MainBusinessActivityDeclaration>(),
            OperatingExpensePresentationMethod: "nature", TotalOperatingExpenses: 300m,
            OperatingExpenseLines: new[] { new Ifrs18OperatingExpenseLine("ADMIN", "nature", 300m, "EXPENSE-NOTE-2026", true) },
            TransitionDisclosureEvidence: Ifrs18TransitionDisclosureEvidence("SHA256-REPORT", new DateTime(2027, 1, 1), new DateTime(2027, 12, 31), false, "nature"));
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2027, 12, 31), input);
        Assert.True(result.Complete, string.Join("; ", result.Exceptions));
    }

    [Fact]
    public void Statement_pack_rejects_disclosure_schedule_without_period_matched_GL_and_comparative_evidence()
    {
        var rule = Policy("IFRS", "notes-disclosures", "ifrs.presentation.statement-pack");
        var statements = new[] { "statement-of-financial-position", "statement-of-profit-or-loss-and-oci",
            "statement-of-changes-in-equity", "statement-of-cash-flows" };
        var disclosures = FrameworkDisclosures("IFRS", new[] { "accounting-policies", "material-judgements",
            "estimation-uncertainty", "related-parties", "commitments-contingencies", "tax",
            "cash-and-cash-flows", "framework-specific" });
        var lines = StatementLines("IFRS", statements, 1000m, 600m, 400m,
            100m, 150m, 40m, 10m, 350m, 400m, 60m, -10m, sourceFingerprint: "IFRS-DISCLOSURE-FAIL");
        var evidence = DisclosureEvidence(disclosures, "IFRS-DISCLOSURE-FAIL").Select(item => item with
        {
            SourceReconciledToGl = false,
            ComparativeInformationIncluded = false,
            ComparativeNotRequiredWithRationale = false
        }).ToArray();
        var input = new FrameworkStatementPackInput("IFRS", new DateTime(2026, 1, 1),
            new DateTime(2026, 12, 31), "USD", lines, 1000m, 600m, 400m,
            100m, 150m, 40m, 10m, 350m, 400m, 60m, -10m,
            true, true, true, true, true, true, true, true, true, false, false, false,
            "IFRS-DISCLOSURE-FAIL", statements, disclosures, true, true, true,
            DisclosureEvidence: evidence, ComparativePeriodStart: new DateTime(2025, 1, 1),
            ComparativePeriodEnd: new DateTime(2025, 12, 31),
            ComparativeLines: ComparativeStatementLines(lines),
            ComparativeSourceFingerprint: "COMPARATIVE-SOURCE-SHA");
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.False(result.Complete);
        Assert.Contains(result.Exceptions, message => message.Contains("period/source reconciliation"));

        var validEvidence = DisclosureEvidence(disclosures, "IFRS-DISCLOSURE-FAIL").ToArray();
        foreach (var invalid in new[]
        {
            validEvidence[0] with { SourceFingerprint = "OTHER-LEDGER" },
            validEvidence[0] with { ScheduleJson = "{}" },
            validEvidence[0] with { ScheduleJson = """{"schedule":""}""" },
            validEvidence[0] with { ScheduleJson = """{"items":[]}""" },
            validEvidence[0] with { ScheduleJson = """{"schedule":null}""" },
            validEvidence[0] with { ScheduleJson = """{"schedule":{"lines":[]}}""" }
        })
        {
            var changed = validEvidence.ToArray();
            changed[0] = invalid;
            var rejected = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31),
                input with { DisclosureEvidence = changed });
            Assert.False(rejected.Complete);
            Assert.Contains(rejected.Exceptions, message => message.Contains("period/source reconciliation"));
        }
    }

    [Fact]
    public void IPSAS_statement_pack_requires_actual_budget_and_service_performance_evidence_not_flags_alone()
    {
        var rule = Policy("IPSAS_ACCRUAL", "public-sector-statements",
            "ipsas_accrual.presentation.statement-pack");
        var statements = new[] { "statement-of-financial-position", "statement-of-financial-performance",
            "statement-of-changes-in-net-assets", "cash-flow-statement",
            "statement-of-comparison-of-budget-and-actual-amounts" };
        var disclosures = FrameworkDisclosures("IPSAS_ACCRUAL", new[] { "accounting-policies",
            "material-judgements", "estimation-uncertainty", "related-parties", "commitments-contingencies",
            "tax", "cash-and-cash-flows", "framework-specific", "ipsas-budget-comparison",
            "ipsas-service-performance", "ipsas-non-exchange-revenue", "ipsas-social-benefits",
            "ipsas-service-concessions", "ipsas-heritage-assets", "ipsas-control-and-consolidation",
            "ipsas-public-sector-related-parties" });
        var lines = StatementLines("IPSAS_ACCRUAL", statements, 1000m, 600m, 400m,
            100m, 150m, 40m, 10m, 350m, 400m, 60m, -10m, sourceFingerprint: "IPSAS-EMPTY-EVIDENCE");
        var input = new FrameworkStatementPackInput("IPSAS_ACCRUAL", new DateTime(2026, 1, 1),
            new DateTime(2026, 12, 31), "USD", lines, 1000m, 600m, 400m,
            100m, 150m, 40m, 10m, 350m, 400m, 60m, -10m,
            true, true, true, true, true, true, true, true, true, true, true, true,
            "IPSAS-EMPTY-EVIDENCE", statements, disclosures, true, true, true,
            Array.Empty<PublicSectorBudgetComparisonLine>(), Array.Empty<PublicSectorServicePerformanceLine>(),
            true, true, DisclosureEvidence: DisclosureEvidence(disclosures, "IPSAS-EMPTY-EVIDENCE"), ComparativePeriodStart: new DateTime(2025, 1, 1),
            ComparativePeriodEnd: new DateTime(2025, 12, 31),
            ComparativeLines: ComparativeStatementLines(lines),
            ComparativeSourceFingerprint: "COMPARATIVE-SOURCE-SHA");
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.False(result.Complete);
        Assert.Contains(result.Exceptions, message => message.Contains("IPSAS 24 budget comparison"));
        Assert.Contains(result.Exceptions, message => message.Contains("service-performance measures"));
    }

    [Theory]
    [InlineData("IFRS_FOR_SME", "ifrs-sme.foreign-currency.section30")]
    [InlineData("US_GAAP", "us-gaap.foreign-currency.asc830")]
    [InlineData("IPSAS_ACCRUAL", "ipsas.foreign-currency.ipsas4")]
    public void Foreign_currency_monetary_remeasurement_is_registered_for_each_non_IFRS_framework(
        string framework, string treatmentCode)
    {
        var rule = Policy(framework, "foreign-currency", treatmentCode);
        var input = new FxAccountingInput("EUR", "USD", "USD", "monetary", 100m,
            90m, 0.90m, 1.00m, 0.95m, 0.90m, 0m, 1m, false,
            0m, 0m, 0m, 0m, 0m, true, true, $"FX-{framework}-MONETARY");
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.Equal(100m, result.CarryingAmount);
        Assert.Equal(10m, result.ExchangeDifference);
        Assert.True(result.Complete);
    }

    [Theory]
    [InlineData("IFRS_FOR_SME", "ifrs-sme.hyperinflation.section31")]
    [InlineData("IPSAS_ACCRUAL", "ipsas.hyperinflation.ipsas10")]
    public void General_price_index_hyperinflation_is_registered_for_SME_and_IPSAS(
        string framework, string treatmentCode)
    {
        var rule = Policy(framework, "hyperinflation", treatmentCode);
        var input = new HyperinflationAccountingInput("ZWL", "CPI",
            new[] { new HyperinflationIndexPoint(new DateTime(2024, 1, 1), 80m),
                    new HyperinflationIndexPoint(new DateTime(2025, 1, 1), 100m),
                    new HyperinflationIndexPoint(new DateTime(2026, 12, 31), 250m) },
            new[] { new HyperinflationExposure(new DateTime(2026, 1, 1), 25m, $"MONETARY-EXPOSURE-MOVEMENT-{framework}") },
            1000m, new DateTime(2025, 1, 1), 100m, true, true, false, $"INDEX-{framework}",
            RestatementItems: new[] { new HyperinflationRestatementItem("PPE", "non-monetary", 1000m,
                new DateTime(2025, 1, 1), $"PPE-REGISTER-{framework}") },
            ThreeYearCumulativeInflationRate: 1.5m, EconomyAssessmentEvidenceReference: $"ECONOMY-{framework}",
            PeriodStart: new DateTime(2025, 1, 1), CompleteRemeasurementSchedule: true,
            ComparativeInformationRestated: true, ComparativePeriodStart: new DateTime(2024, 1, 1),
            ComparativePeriodEnd: new DateTime(2024, 12, 31),
            ComparativeRestatementItems: new[] { new HyperinflationRestatementItem("PPE-COMP", "non-monetary", 800m,
                new DateTime(2024, 1, 1), $"PPE-COMP-{framework}") },
            ComparativeSourceFingerprint: $"COMPARATIVE-SOURCE-{framework}",
            OpeningNetMonetaryPositionEvidenceReference: $"OPENING-NET-MONETARY-POSITION-{framework}",
            StatementTotalsReconciled: true, SourceFingerprint: $"SOURCE-{framework}", StatementReconciliationEvidenceReference: $"RECON-{framework}");
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.Equal(2500m, result.CarryingAmount);
        Assert.True(result.Complete);
    }

    [Theory]
    [InlineData("IFRS_FOR_SME", "ifrs_for_sme.first-time-adoption.controlled")]
    [InlineData("IPSAS_ACCRUAL", "ipsas_accrual.first-time-adoption.controlled")]
    public void First_time_adoption_reconciles_for_SME_and_accrual_IPSAS(
        string framework, string treatmentCode)
    {
        var rule = Policy(framework, "first-time-adoption", treatmentCode);
        var preparer = Guid.NewGuid();
        var reviewer = Guid.NewGuid();
        var approver = Guid.NewGuid();
        var input = new FirstTimeAdoptionInput("LOCAL_GAAP", framework,
            new DateTime(2026, 1, 1), new DateTime(2026, 1, 1), new DateTime(2026, 12, 31),
            1000m, 1150m, 500m, 550m,
            new[]
            {
                new FirstTimeAdoptionAdjustment("PPE", "remeasure", "asset", 1000m, 1200m, 200m,
                    "opening-ppe", "Approved deemed-cost or measurement adjustment.", "PPE-VALUATION-2026", true),
                new FirstTimeAdoptionAdjustment("PROVISION", "remeasure", "liability", 200m, 250m, -50m,
                    "opening-provision", "Approved obligation measurement adjustment.", "PROVISION-VALUATION-2026", true)
            },
            new[]
            {
                new FirstTimeAdoptionComparativeAdjustment("REVENUE", 2000m, 2100m, "REVENUE-STANDARD", "REVENUE-RECON-2026", true, "comparative-revenue"),
                new FirstTimeAdoptionComparativeAdjustment("EXPENSE", -1500m, -1550m, "BENEFITS-STANDARD", "EXPENSE-RECON-2026", true, "comparative-benefits")
            },
            true, true, "FRAMEWORK-TRANSITION-SOURCE-SHA", "FRAMEWORK-TRANSITION-APPROVAL",
            preparer, reviewer, approver,
            RequirementAssessments: FirstTimeAdoptionAssessments(framework, preparer, reviewer, new DateTime(2026, 12, 31)));
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.Equal(150m, result.EquityAdjustment);
        Assert.Equal(50m, result.RecognisedAmount);
        Assert.True(result.Complete);
    }

    private static FirstTimeAdoptionRequirementAssessment[] SmeThirdEditionTransitionAssessments(
        Guid preparer, Guid reviewer, DateTime approvedAt, bool revenueRetrospective)
    {
        return new[]
        {
            new FirstTimeAdoptionRequirementAssessment("opening-ppe", "IFRS for SMEs 35.9–35.10", true, "applied",
                true, false, "PPE transition recognition and measurement reliefs assessed.", "SME-PPE-TRANSITION", true, Guid.NewGuid(), approvedAt),
            new FirstTimeAdoptionRequirementAssessment("opening-provision", "IFRS for SMEs 35.7", true, "applied",
                true, false, "Opening obligations remeasured under the third edition.", "SME-PROVISION-TRANSITION", true, Guid.NewGuid(), approvedAt),
            new FirstTimeAdoptionRequirementAssessment("sme-third-edition-section-23-revenue", "IFRS for SMEs Appendix A, A27–A36", true,
                revenueRetrospective ? "applied" : "transition-relief", false, false,
                revenueRetrospective ? "Section 23 is applied retrospectively; the comparative adjustment is separately reconciled to the comparative-revenue schedule." :
                    "Section 23 prospective election preserves the previous policy for contracts already in progress.",
                "SME-REVENUE-TRANSITION-ASSESSMENT", true, Guid.NewGuid(), approvedAt),
            new FirstTimeAdoptionRequirementAssessment("comparative-revenue", "IFRS for SMEs Section 23", true,
                revenueRetrospective ? "applied" : "transition-relief", false, revenueRetrospective,
                revenueRetrospective ? "Comparative contract revenue is restated under the third edition." :
                    "Comparative revenue is not restated under the prospective transition election.",
                "SME-COMPARATIVE-REVENUE-TRANSITION-ASSESSMENT", true, Guid.NewGuid(), approvedAt),
            new FirstTimeAdoptionRequirementAssessment("comparative-benefits", "IFRS for SMEs Section 28", true, "applied",
                false, true, "Comparative employee benefit amounts reconciled under the third edition.",
                "SME-BENEFITS-TRANSITION-ASSESSMENT", true, Guid.NewGuid(), approvedAt),
            new FirstTimeAdoptionRequirementAssessment("sme-third-edition-section-9-control", "IFRS for SMEs Section 9", true, "no-adjustment",
                false, false, "Control model and consolidation perimeter changes assessed; no opening adjustment arises for this entity.",
                "SME-SECTION9-TRANSITION-ASSESSMENT", true, Guid.NewGuid(), approvedAt),
            new FirstTimeAdoptionRequirementAssessment("sme-third-edition-section-11-financial-instruments", "IFRS for SMEs Section 11", true, "no-adjustment",
                false, false, "Basic financial instrument transition assessment completed; no difference identified.",
                "SME-SECTION11-TRANSITION-ASSESSMENT", true, Guid.NewGuid(), approvedAt),
            new FirstTimeAdoptionRequirementAssessment("sme-third-edition-section-12-fair-value", "IFRS for SMEs Section 12", true, "transition-relief",
                false, false, "New fair value measurement requirements applied prospectively under the transition provisions.",
                "SME-SECTION12-TRANSITION-ASSESSMENT", true, Guid.NewGuid(), approvedAt),
            new FirstTimeAdoptionRequirementAssessment("sme-third-edition-section-19-business-combinations", "IFRS for SMEs Section 19", true, "transition-relief",
                false, false, "Pre-transition business combinations are not restated except for any specifically identified contingent-consideration adjustment.",
                "SME-SECTION19-TRANSITION-ASSESSMENT", true, Guid.NewGuid(), approvedAt),
            new FirstTimeAdoptionRequirementAssessment("sme-third-edition-section-24-government-grants", "IFRS for SMEs Section 24", true, "no-adjustment",
                false, false, "Government-grant conditions and unfulfilled obligations assessed under the third edition.",
                "SME-SECTION24-TRANSITION-ASSESSMENT", true, Guid.NewGuid(), approvedAt),
            new FirstTimeAdoptionRequirementAssessment("sme-third-edition-section-28-employee-benefits", "IFRS for SMEs Section 28", true, "no-adjustment",
                false, false, "Section 28 applicability is assessed separately; comparative employee-benefit movements are reconciled through the comparative-benefits schedule.",
                "SME-SECTION28-TRANSITION-ASSESSMENT", true, Guid.NewGuid(), approvedAt),
            new FirstTimeAdoptionRequirementAssessment("sme-third-edition-section-30-foreign-currency", "IFRS for SMEs Section 30", true, "no-adjustment",
                false, false, "Foreign-currency and hyperinflation transition impacts assessed; no additional opening adjustment identified.",
                "SME-SECTION30-TRANSITION-ASSESSMENT", true, Guid.NewGuid(), approvedAt),
            new FirstTimeAdoptionRequirementAssessment("sme-third-edition-section-35-transition", "IFRS for SMEs Section 35", true, "applied",
                false, false, "Transition explanation and reconciliation disclosures are complete.",
                "SME-SECTION35-TRANSITION-DISCLOSURE", true, Guid.NewGuid(), approvedAt),
            new FirstTimeAdoptionRequirementAssessment("sme-third-edition-2026-consolidation-exception", "November 2026 Consolidation Exception amendment", true,
                revenueRetrospective ? "no-adjustment" : "applied", false, false,
                "The investment-entity-parent exception has been assessed and applied only where eligibility evidence is complete.",
                "SME-CONSOLIDATION-EXCEPTION-ASSESSMENT", true, Guid.NewGuid(), approvedAt),
            new FirstTimeAdoptionRequirementAssessment("sme-third-edition-disclosure-completeness", "IFRS for SMEs 2025 topic-specific disclosures", true, "applied",
                false, false, "Topic-specific transition and comparative disclosure completeness has been reviewed.",
                "SME-THIRD-EDITION-DISCLOSURE-COMPLETENESS", true, Guid.NewGuid(), approvedAt)
        };
    }

    private static FirstTimeAdoptionInput SmeThirdEditionTransitionInput(bool revenueRetrospective = false)
    {
        var preparer = Guid.NewGuid();
        var reviewer = Guid.NewGuid();
        var approvedAt = new DateTime(2027, 12, 31);
        var comparativeAdjustments = revenueRetrospective
            ? new[]
            {
                new FirstTimeAdoptionComparativeAdjustment("REVENUE", 2000m, 2100m, "IFRS for SMEs Section 23",
                    "SME-REVENUE-RESTATEMENT", true, "comparative-revenue"),
                new FirstTimeAdoptionComparativeAdjustment("BENEFITS", -1500m, -1450m, "IFRS for SMEs Section 28",
                    "SME-BENEFITS-RESTATEMENT", true, "comparative-benefits")
            }
            : new[]
            {
                new FirstTimeAdoptionComparativeAdjustment("BENEFITS", -1500m, -1450m, "IFRS for SMEs Section 28",
                    "SME-BENEFITS-RESTATEMENT", true, "comparative-benefits")
            };
        return new FirstTimeAdoptionInput("IFRS_FOR_SME_2015", "IFRS_FOR_SME",
            new DateTime(2026, 1, 1), new DateTime(2026, 1, 1), new DateTime(2026, 12, 31),
            1000m, 1150m, 500m, revenueRetrospective ? 650m : 550m,
            new[]
            {
                new FirstTimeAdoptionAdjustment("PPE", "remeasure", "asset", 1000m, 1200m, 200m,
                    "opening-ppe", "Third-edition transition measurement and exemption assessed.", "SME-PPE-OPENING-2026", true),
                new FirstTimeAdoptionAdjustment("PROVISION", "remeasure", "liability", 200m, 250m, -50m,
                    "opening-provision", "Third-edition transition obligation recognition and measurement assessed.", "SME-PROVISION-OPENING-2026", true)
            },
            comparativeAdjustments, true, true, "SME-THIRD-EDITION-SOURCE-SHA", "SME-THIRD-EDITION-APPROVAL",
            preparer, reviewer, Guid.NewGuid(),
            RequirementAssessments: SmeThirdEditionTransitionAssessments(preparer, reviewer, approvedAt, revenueRetrospective),
            PreviousStandardEdition: "2015", TargetStandardEdition: "2025",
            DateOfInitialApplication: new DateTime(2027, 1, 1),
            RevenueTransitionMethod: revenueRetrospective ? "retrospective" : "prospective",
            RevenueContractsInProgress: revenueRetrospective ? Array.Empty<SmeRevenueContractTransition>() :
                new[] { new SmeRevenueContractTransition("CUSTOMER-CONTRACT-2026-07", new DateTime(2026, 7, 1),
                    false, 300m, 300m, "IFRS-SME-2015-SECTION23", "CONTRACT-REVENUE-ROLLFORWARD", true) },
            RevenueTransitionDisclosureComplete: true,
            RevenueTransitionDisclosureEvidenceReference: "SME-REVENUE-TRANSITION-NOTE",
            ConsolidationExceptionAssessmentComplete: true,
            ConsolidationExceptionAssessmentEvidenceReference: "SME-CONSOLIDATION-EXCEPTION-ASSESSMENT",
            ConsolidationExceptionApplied: !revenueRetrospective,
            ConsolidationExceptionEvidence: revenueRetrospective ? null :
                new SmeConsolidationExceptionEvidence(true, true, true, true, true,
                    "Example Investment Entity Ltd", "London, United Kingdom", "United Kingdom",
                    "PARENT-FULL-IFRS-INVESTMENT-ENTITY-REPORTS"));
    }

    [Fact]
    public void SME_third_edition_transition_supports_prospective_revenue_and_2026_consolidation_exception()
    {
        var rule = Policy("IFRS_FOR_SME", "third-edition-transition", "ifrs-sme.transition.third-edition-2025")
            with { StandardEdition = "2025" };
        var input = SmeThirdEditionTransitionInput();
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2027, 12, 31), input);
        Assert.True(result.Complete, string.Join("; ", result.Exceptions));
        Assert.Equal(150m, result.EquityAdjustment);
        Assert.Equal(50m, result.RecognisedAmount);
        Assert.Contains("prospective", result.DisclosureScheduleJson);
        Assert.Contains("Example Investment Entity Ltd", result.DisclosureScheduleJson);
        Assert.Contains("consolidatedFinancialStatementsRequired", result.DisclosureScheduleJson);
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2027, 12, 31),
                input with { RevenueContractsInProgress = new[] {
                    input.RevenueContractsInProgress![0] with { RevenueReportedForCurrentPeriod = 250m } } }));
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2027, 12, 31),
                input with { ConsolidationExceptionEvidence = null }));
    }

    [Fact]
    public void SME_third_edition_transition_supports_retrospective_revenue_election()
    {
        var rule = Policy("IFRS_FOR_SME", "third-edition-transition", "ifrs-sme.transition.third-edition-2025")
            with { StandardEdition = "2025" };
        var input = SmeThirdEditionTransitionInput(revenueRetrospective: true);
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2027, 12, 31), input);
        Assert.True(result.Complete, string.Join("; ", result.Exceptions));
        Assert.Equal(150m, result.EquityAdjustment);
        Assert.Equal(150m, result.RecognisedAmount);
        Assert.Contains("retrospective", result.DisclosureScheduleJson);
    }

    [Fact]
    public void SME_third_edition_transition_requires_early_application_disclosure_and_parent_eligibility()
    {
        var rule = Policy("IFRS_FOR_SME", "third-edition-transition", "ifrs-sme.transition.third-edition-2025")
            with { StandardEdition = "2025" };
        var input = SmeThirdEditionTransitionInput() with
        {
            TransitionDate = new DateTime(2025, 1, 1),
            ComparativePeriodStart = new DateTime(2025, 1, 1),
            ComparativePeriodEnd = new DateTime(2025, 12, 31),
            DateOfInitialApplication = new DateTime(2026, 1, 1),
            RequirementAssessments = SmeThirdEditionTransitionAssessments(Guid.NewGuid(), Guid.NewGuid(),
                new DateTime(2026, 12, 31), revenueRetrospective: false),
            RevenueContractsInProgress = new[] { new SmeRevenueContractTransition("CUSTOMER-CONTRACT-2025-07",
                new DateTime(2025, 7, 1), false, 300m, 300m, "IFRS-SME-2015-SECTION23",
                "CONTRACT-REVENUE-ROLLFORWARD-2025", true) }
        };
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input));
        var early = input with { EarlyApplicationApproved = true, EarlyApplicationDisclosed = true };
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31),
                early with { ConsolidationExceptionEvidence = early.ConsolidationExceptionEvidence! with {
                    ParentMeasuresSubsidiariesAtFairValueThroughProfitOrLoss = false } }));
    }

    [Fact]
    public void IFRS18_MPM_requires_measure_purpose_methodology_public_communication_and_tax_NCI_evidence()
    {
        var rule = Policy("IFRS", "ifrs18-transition", "ifrs.presentation.ifrs18-transition");
        var lines = Ifrs18TransitionLines();
        var input = new Ifrs18TransitionInput(new DateTime(2027, 1, 1), new DateTime(2027, 12, 31),
            new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), lines,
            900m, 900m, true, true, true, true, "SHA256-MPM", "IFRS18-MPM-APPROVAL",
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            ComparativeSubtotals: new Ifrs18ComparativeSubtotals(1000m, 1000m, -100m, 0m, 0m),
            HasManagementDefinedPerformanceMeasures: true,
            MainBusinessActivityAssessmentComplete: true,
            MainBusinessActivityAssessmentEvidenceReference: "MAIN-BUSINESS-ACTIVITY-ASSESSMENT-2027",
            MainBusinessActivityDeclarations: Array.Empty<Ifrs18MainBusinessActivityDeclaration>(),
            MpmReconciliations: new[]
            {
                new Ifrs18MpmReconciliationLine("Adjusted operating profit", 1050m,
                    "operating-profit", 1000m, 70m, -15m, -5m, "MPM-RECON-2026", true,
                    "Measure used by management to explain underlying operating performance.",
                    "Operating profit adjusted for specified restructuring and acquisition costs.",
                    "Investor presentation dated 15 February 2027.",
                    "MPM-TAX-EFFECT-WORKPAPER", "MPM-NCI-EFFECT-WORKPAPER")
            },
            OperatingExpensePresentationMethod: "nature", TotalOperatingExpenses: 300m,
            OperatingExpenseLines: new[] { new Ifrs18OperatingExpenseLine("ADMIN", "nature", 300m, "EXPENSE-NOTE-2026", true) },
            TransitionDisclosureEvidence: Ifrs18TransitionDisclosureEvidence("SHA256-MPM", new DateTime(2027, 1, 1), new DateTime(2027, 12, 31), true, "nature"));
        var complete = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2027, 12, 31), input);
        Assert.True(complete.Complete, string.Join("; ", complete.Exceptions));
        var incomplete = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2027, 12, 31),
            input with { MpmReconciliations = new[]
            {
                new Ifrs18MpmReconciliationLine("Adjusted operating profit", 1050m,
                    "operating-profit", 1000m, 70m, -15m, -5m, "MPM-RECON-2026", true)
            } });
        Assert.False(incomplete.Complete);
        Assert.Contains(incomplete.Exceptions, message => message.Contains("management-defined performance measure"));
    }


    [Fact]
    public void IAS20_income_grant_repayment_reduces_deferred_income_before_expense()
    {
        var rule = Policy("IFRS", "government-grants-transfers", "ifrs.grants.ias20.recipient");
        var input = new GrantAccountingInput("recipient", "income", 1000m, 0m, 0m, 0m,
            true, false, false, false, false, false, false, 0m,
            true, true, 100m, 0m, 0, 0, true, 150m, true, false,
            GrantRepaymentEvidenceReference: "IAS20-REPAYMENT-150", GrantRepaymentReconciledToGl: true,
            GrantPreviouslyRecognisedAmount: 50m,
            GrantPreviouslyRecognisedEvidenceReference: "IAS20-PRIOR-GRANT-RECOGNITION",
            GrantPreviouslyRecognisedReconciledToGl: true);
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.Equal(-50m, result.RecognisedAmount);
        Assert.Equal(0m, result.CarryingAmount);
        Assert.Contains("deferred grant income", result.Presentation);
    }

    [Fact]
    public void IAS20_asset_grant_deduction_repayment_reinstates_asset_and_catches_up_depreciation()
    {
        var rule = Policy("IFRS", "government-grants-transfers", "ifrs.grants.ias20.recipient");
        var input = new GrantAccountingInput("recipient", "asset", 1000m, 0m, 0m, 0m,
            true, false, false, false, false, false, false, 0m,
            true, true, 0m, 2000m, 120, 24, true, 1000m, true, false,
            AssetGrantPresentation: "deduct-asset", AssetMonthsThisPeriod: 12,
            AssetDepreciationThisPeriod: 300m,
            GrantRepaymentEvidenceReference: "IAS20-ASSET-REPAYMENT-1000", GrantRepaymentReconciledToGl: true,
            GrantRelatedAssetCarryingAmountBeforeRepayment: 1500m,
            GrantRelatedAccumulatedDepreciation: 200m,
            GrantRepaymentAssetDepreciationEvidenceReference: "IAS20-ASSET-DEPRECIATION-ROLLFORWARD");
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.Equal(-200m, result.RecognisedAmount);
        Assert.Equal(2000m, result.CarryingAmount);
    }

    [Fact]
    public void IPSAS47_recipient_repayment_settles_unsatisfied_obligation_before_reversing_revenue()
    {
        var rule = Policy("IPSAS_ACCRUAL", "government-grants-transfers", "ipsas.grants.ipsas47-recipient");
        var input = new GrantAccountingInput("recipient", "income", 1000m, 0m, 0m, 0m,
            true, false, false, false, false, true, true, 50m,
            true, true, 0m, 0m, 0, 0, true, 300m, true, false,
            GrantRepaymentEvidenceReference: "IPSAS47-REPAYMENT-300", GrantRepaymentReconciledToGl: true,
            RecipientObligationProgressEvidenceReference: "IPSAS47-PERFORMANCE-50PCT");
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.Equal(0m, result.RecognisedAmount);
        Assert.Equal(200m, result.CarryingAmount);
    }

    [Fact]
    public void IPSAS48_provider_repayment_reduces_transfer_expense_and_reconciles_cash()
    {
        var rule = Policy("IPSAS_ACCRUAL", "government-grants-transfers", "ipsas.transfers.ipsas48-provider");
        var input = new GrantAccountingInput("provider", "transfer", 1000m, 100m, 0m, 0m,
            true, false, false, false, false, true, true, 40m,
            true, true, 0m, 0m, 0, 0, true, 50m, true, false,
            Currency: "USD", GrantCashMovementEvidenceReference: "IPSAS48-DISBURSEMENT-100",
            CashMovementReconciledToGl: true,
            RecipientObligationProgressEvidenceReference: "IPSAS48-PERFORMANCE-40PCT",
            ProviderTransferExpenseRecognisedPriorPeriods: 300m,
            ProviderTransferPriorExpenseEvidenceReference: "IPSAS48-PRIOR-EXPENSE-GL",
            GrantRepaymentEvidenceReference: "IPSAS48-RECOVERY-50", GrantRepaymentReconciledToGl: true,
            ProviderTransferCashDisbursedPriorPeriods: 300m,
            ProviderTransferPriorDisbursementEvidenceReference: "IPSAS48-PRIOR-DISBURSEMENTS-2025");
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.Equal(50m, result.RecognisedAmount);
        Assert.Equal(0m, result.CarryingAmount);
    }

    [Fact]
    public void ASC958_conditional_contribution_refund_reduces_advance_before_reversing_revenue()
    {
        var rule = Policy("US_GAAP", "government-grants-transfers", "us-gaap.contributions.asc958-605.nfp-recipient");
        var input = new GrantAccountingInput("recipient", "income", 1000m, 100m, 0m, 0m,
            true, false, false, false, true, false, false, 0m,
            true, true, 0m, 0m, 0, 0, true, 100m, true, true,
            GrantRepaymentEvidenceReference: "ASC958-REFUND-100", GrantRepaymentReconciledToGl: true,
            GrantCashMovementEvidenceReference: "ASC958-CASH-REFUND-100", CashMovementReconciledToGl: true);
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.Equal(0m, result.RecognisedAmount);
        Assert.Equal(0m, result.CarryingAmount);
    }

    [Fact]
    public void IPSAS47_nonbinding_recipient_resource_recognition_separates_present_obligation()
    {
        var rule = Policy("IPSAS_ACCRUAL", "government-grants-transfers",
            "ipsas.grants.ipsas47-recipient");
        var input = new GrantAccountingInput("recipient", "income", 1000m, 1000m,
            0m, 0m, true, true, false, false, false, false, false, 0m,
            true, true, 0m, 0m, 0, 0, false, 0m, false, false,
            Currency: "USD", GrantCashMovementEvidenceReference: "IPSAS47-CASH-RECEIPT",
            CashMovementReconciledToGl: true, RecipientPresentObligationAmount: 250m,
            RecipientPresentObligationEvidenceReference: "IPSAS47-PRESENT-OBLIGATION-REPORT");
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.Equal(750m, result.RecognisedAmount);
        Assert.Equal(250m, result.CarryingAmount);
        Assert.Contains("recipientPresentObligationAmount", result.DisclosureScheduleJson);
        Assert.True(result.Complete);
    }

    [Fact]
    public void IPSAS48_provider_transfer_requires_performance_evidence_and_reconciles_opening_and_closing_balance()
    {
        var rule = Policy("IPSAS_ACCRUAL", "government-grants-transfers",
            "ipsas.transfers.ipsas48-provider");
        var input = new GrantAccountingInput("provider", "transfer", 1000m, 300m, 0m, 0m,
            true, false, false, false, false, true, true, 60m,
            true, true, 0m, 0m, 0, 0, false, 0m, false, false,
            Currency: "USD", GrantCashMovementEvidenceReference: "IPSAS48-DISBURSEMENT-300",
            CashMovementReconciledToGl: true, RecipientObligationProgressEvidenceReference: "RECIPIENT-PERFORMANCE-60PCT",
            ProviderTransferExpenseRecognisedPriorPeriods: 200m,
            ProviderTransferPriorExpenseEvidenceReference: "IPSAS48-PRIOR-EXPENSE-GL",
            ProviderTransferOpeningPayable: 100m,
            ProviderTransferOpeningBalanceEvidenceReference: "OPENING-TRANSFER-PAYABLE-2026");
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.Equal(400m, result.RecognisedAmount);
        Assert.Equal(-200m, result.CarryingAmount);
        Assert.Contains("Accrued transfer expense payable", result.Presentation);
    }

    [Fact]
    public void IPSAS48_nonbinding_provider_transfer_requires_present_obligation_evidence()
    {
        var rule = Policy("IPSAS_ACCRUAL", "government-grants-transfers",
            "ipsas.transfers.ipsas48-provider");
        var input = new GrantAccountingInput("provider", "transfer", 500m, 0m, 0m, 0m,
            true, false, false, false, false, false, false, 0m,
            true, true, 0m, 0m, 0, 0, false, 0m, false, false,
            Currency: "USD", ProviderHasPresentObligation: true,
            ProviderPresentObligationEvidenceReference: "PRESENT-OBLIGATION-DECISION",
            ProviderTransferObligationAmount: 500m);
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.Equal(500m, result.RecognisedAmount);
        Assert.Equal(-500m, result.CarryingAmount);
    }

    [Fact]
    public void IFRS_first_time_adoption_reconciles_opening_equity_and_comparative_profit()
    {
        var rule = Policy("IFRS", "first-time-adoption", "ifrs.first-time-adoption.controlled");
        var preparer = Guid.NewGuid();
        var reviewer = Guid.NewGuid();
        var approver = Guid.NewGuid();
        var input = new FirstTimeAdoptionInput("LOCAL_GAAP", "IFRS",
            new DateTime(2025, 1, 1), new DateTime(2025, 1, 1), new DateTime(2025, 12, 31),
            5000m, 5200m, 800m, 850m,
            new[]
            {
                new FirstTimeAdoptionAdjustment("PPE", "remeasure", "asset", 1000m, 1100m, 100m,
                    "opening-ppe", "Eligible PPE deemed-cost exemption applied consistently.",
                    "PPE-VALUATION-2025", true),
                new FirstTimeAdoptionAdjustment("PROVISION", "remeasure", "liability", 300m, 200m, 100m,
                    "opening-provision", "Provision recognised under IFRS recognition criteria.",
                    "PROVISION-MEASUREMENT-2025", true)
            },
            new[]
            {
                new FirstTimeAdoptionComparativeAdjustment("REVENUE", 1000m, 1030m, "IFRS15", "REVENUE-TRANSITION-2025", true, "comparative-revenue"),
                new FirstTimeAdoptionComparativeAdjustment("EXPENSE", 500m, 520m, "IAS19", "BENEFIT-TRANSITION-2025", true, "comparative-benefits")
            },
            true, true, "IFRS1-SOURCE-SHA", "IFRS1-TRANSITION-APPROVAL",
            preparer, reviewer, approver,
            RequirementAssessments: FirstTimeAdoptionAssessments("IFRS", preparer, reviewer, new DateTime(2025, 12, 31)));
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.True(result.Complete);
        Assert.Equal(50m, result.RecognisedAmount);
        Assert.Equal(200m, result.EquityAdjustment);
        Assert.Contains("openingEquityReconciliation", result.DisclosureScheduleJson);
        Assert.Contains("comparativeProfitOrLossReconciliation", result.DisclosureScheduleJson);
    }

    [Fact]
    public void IPSAS_cash_basis_pack_reconciles_cash_comparatives_budget_and_required_notes()
    {
        var rule = Policy("IPSAS_CASH", "cash-flows", "ipsas_cash.cash-basis.cash-flow-statement");
        var statement = "statement-of-cash-receipts-and-payments";
        var budgetStatement = "statement-of-comparison-of-budget-and-actual-amounts";
        var lines = new[]
        {
            new StatementLineInput(statement, "OPENING_CASH_BALANCE", 100m, true, true, "IPSAS-CASH-SOURCE"),
            new StatementLineInput(statement, "CASH_RECEIPTS", 100m, true, true, "IPSAS-CASH-SOURCE"),
            new StatementLineInput(statement, "RECEIPT_GENERAL", 100m, true, true, "IPSAS-CASH-SOURCE"),
            new StatementLineInput(statement, "CASH_PAYMENTS", 50m, true, true, "IPSAS-CASH-SOURCE"),
            new StatementLineInput(statement, "PAYMENT_OPERATING", 50m, true, true, "IPSAS-CASH-SOURCE"),
            new StatementLineInput(statement, "NET_CASH_MOVEMENT", 50m, true, true, "IPSAS-CASH-SOURCE"),
            new StatementLineInput(statement, "CLOSING_CASH_BALANCE", 150m, true, true, "IPSAS-CASH-SOURCE"),
            new StatementLineInput(statement, "THIRD_PARTY_PAYMENTS_RECEIPTS", 20m, true, true, "IPSAS-CASH-SOURCE"),
            new StatementLineInput(statement, "THIRD_PARTY_PAYMENTS_PAYMENTS", 20m, true, true, "IPSAS-CASH-SOURCE"),
            new StatementLineInput(statement, "EXTERNAL_ASSISTANCE_RECEIPTS", 50m, true, true, "IPSAS-CASH-SOURCE"),
            new StatementLineInput(statement, "CONTROLLED_ENTITY_CASH_RECEIPTS", 40m, true, true, "IPSAS-CASH-SOURCE"),
            new StatementLineInput(statement, "CONTROLLED_ENTITY_CASH_PAYMENTS", 30m, true, true, "IPSAS-CASH-SOURCE"),
            new StatementLineInput(budgetStatement, "TOTAL_FINAL_BUDGET", 120m, true, true, "IPSAS-CASH-SOURCE"),
            new StatementLineInput(budgetStatement, "TOTAL_ACTUAL", 100m, true, true, "IPSAS-CASH-SOURCE")
        };
        var comparative = new[]
        {
            new ComparativeStatementLineInput(statement, "OPENING_CASH_BALANCE", 80m, true, true, "IPSAS-CASH-COMP"),
            new ComparativeStatementLineInput(statement, "CASH_RECEIPTS", 70m, true, true, "IPSAS-CASH-COMP"),
            new ComparativeStatementLineInput(statement, "RECEIPT_GENERAL", 70m, true, true, "IPSAS-CASH-COMP"),
            new ComparativeStatementLineInput(statement, "CASH_PAYMENTS", 50m, true, true, "IPSAS-CASH-COMP"),
            new ComparativeStatementLineInput(statement, "PAYMENT_OPERATING", 50m, true, true, "IPSAS-CASH-COMP"),
            new ComparativeStatementLineInput(statement, "NET_CASH_MOVEMENT", 20m, true, true, "IPSAS-CASH-COMP"),
            new ComparativeStatementLineInput(statement, "CLOSING_CASH_BALANCE", 100m, true, true, "IPSAS-CASH-COMP"),
            new ComparativeStatementLineInput(statement, "THIRD_PARTY_PAYMENTS_RECEIPTS", 10m, true, true, "IPSAS-CASH-COMP"),
            new ComparativeStatementLineInput(statement, "THIRD_PARTY_PAYMENTS_PAYMENTS", 10m, true, true, "IPSAS-CASH-COMP"),
            new ComparativeStatementLineInput(statement, "EXTERNAL_ASSISTANCE_RECEIPTS", 20m, true, true, "IPSAS-CASH-COMP"),
            new ComparativeStatementLineInput(statement, "CONTROLLED_ENTITY_CASH_RECEIPTS", 30m, true, true, "IPSAS-CASH-COMP"),
            new ComparativeStatementLineInput(statement, "CONTROLLED_ENTITY_CASH_PAYMENTS", 25m, true, true, "IPSAS-CASH-COMP")
        };
        var budget = new[] { new PublicSectorBudgetComparisonLine("VOTE-01", 100m, 120m, 100m,
            false, "", "APPROVED-CASH-BUDGET-2026", "cash-basis", "ENTITY-01", "FY-2026") };
        var preparer = Guid.NewGuid();
        var reviewer = Guid.NewGuid();
        var approver = Guid.NewGuid();
        var disclosureCodes = new[]
        {
            "cash-basis-accounting-policies", "cash-basis-cash-balances",
            "cash-basis-controlled-entities", "cash-basis-third-party-payments",
            "cash-basis-external-assistance", "cash-basis-budget-comparison",
            "cash-basis-restrictions-and-commitments"
        };
        var disclosureEvidence = disclosureCodes.Select(code => new FrameworkDisclosureEvidence(
            code, "prepared", $"EVIDENCE-{code}", "Reviewed cash-basis disclosure schedule.",
            preparer, reviewer, new DateTime(2026, 12, 30), new DateTime(2026, 12, 31),
            new DateTime(2026, 1, 1), new DateTime(2026, 12, 31),
            "{\"schedule\":\"complete\"}", $"SOURCE-{code}", true, true, false, true, true)).ToArray();
        var input = new IpsasCashBasisStatementPackInput(
            new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), "USD", lines,
            100m, 100m, 50m, 150m, true, "CASH-RECON-2026",
            true, true, budget,
            new[]
            {
                new IpsasCashBasisThirdPartyPaymentLine("TP-001", "Treasury", "Hospital", "Supplier payment on behalf", 20m, "TP-EVIDENCE-001", true),
                new IpsasCashBasisThirdPartyPaymentLine("TP-002", "Donor", "Clinic", "Direct payment not included in cash statement", 5m, "TP-EVIDENCE-002", false,
                    "Payment was made directly to the supplier and is disclosed separately.")
            },
            new[] { new IpsasCashBasisExternalAssistanceLine("Donor A", "Grant", 50m, new DateTime(2026, 6, 30), "ASSISTANCE-EVIDENCE-001", true, "Restricted to primary care services.") },
            new[]
            {
                new IpsasCashBasisControlledEntityLine("ENTITY-01", "Controlled Entity", "Control through governing board", true, 40m, 30m, "CONTROL-EVIDENCE-001"),
                new IpsasCashBasisControlledEntityLine("ENTITY-02", "Excluded Controlled Entity", "Control assessment concluded exclusion is permitted", false, 0m, 0m,
                    "CONTROL-EVIDENCE-002", "Excluded under the documented IPSAS cash-basis reporting-entity criteria.")
            },
            true, true, true, true, "IPSAS-CASH-SOURCE", "IPSAS-CASH-APPROVAL",
            preparer, reviewer, approver, disclosureEvidence,
            new DateTime(2025, 1, 1), new DateTime(2025, 12, 31), comparative, "IPSAS-CASH-COMP",
            RestrictionsAndCommitments: new[]
            {
                new IpsasCashBasisRestrictionCommitmentLine("restriction", "Donor-restricted cash", 50m, "USD",
                    null, "DONOR-RESTRICTION-TERMS-2026"),
                new IpsasCashBasisRestrictionCommitmentLine("commitment", "Approved hospital equipment contract", 25m, "USD",
                    new DateTime(2027, 3, 31), "HOSPITAL-COMMITMENT-REGISTER-2026")
            });
        var result = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31), input);
        Assert.True(result.Complete);
        Assert.Equal(50m, result.RecognisedAmount);
        Assert.Contains("Cash Basis IPSAS", result.DisclosureScheduleJson);
        var duplicateEvidence = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31),
            input with { DisclosureEvidence = disclosureEvidence.Concat(new[] { disclosureEvidence[0] }).ToArray() });
        Assert.False(duplicateEvidence.Complete);
        Assert.Contains(duplicateEvidence.Exceptions, x => x.Contains("exactly one evidence record"));

        var invalid = FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31),
            input with { Lines = lines.Select(line => line.LineCode == "CASH_PAYMENTS"
                ? line with { Amount = line.Amount + 1m } : line).ToArray() });
        Assert.False(invalid.Complete);
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingAdvancedEngine.Execute(rule, new DateTime(2026, 12, 31),
                input with { CashBalancesReconciled = false }));
    }


    [Theory]
    [InlineData("IFRS", "ifrs-sme.grants.section24.recipient")]
    [InlineData("IFRS_FOR_SME", "ifrs.grants.ias20.recipient")]
    [InlineData("US_GAAP", "ipsas.grants.ipsas47-recipient")]
    [InlineData("IPSAS_ACCRUAL", "us-gaap.contributions.asc958-605.nfp-recipient")]
    public void Every_framework_rejects_another_frameworks_grant_treatment_code(
        string framework, string foreignTreatmentCode)
    {
        var policy = Policy(framework, "government-grants-transfers", foreignTreatmentCode);
        Assert.False(FrameworkAccountingAdvancedEngine.IsSupported(
            framework, "government-grants-transfers", foreignTreatmentCode));
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingAdvancedEngine.Execute(policy, new DateTime(2026, 12, 31), new object()));
    }

    [Theory]
    [InlineData("IFRS", "ifrs.grants.ias20.recipient")]
    [InlineData("IFRS_FOR_SME", "ifrs-sme.grants.section24.recipient")]
    [InlineData("US_GAAP", "us-gaap.grants.asc832.business-entity")]
    [InlineData("IPSAS_ACCRUAL", "ipsas.grants.ipsas47-recipient")]
    public void Grant_disclosure_execution_is_rejected_when_policy_is_not_effective_on_reporting_date(
        string framework, string treatmentCode)
    {
        var policy = Policy(framework, "government-grants-transfers", treatmentCode) with
        {
            EffectiveFrom = new DateTime(2027, 1, 1)
        };
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingAdvancedEngine.Execute(policy, new DateTime(2026, 12, 31), new object()));
    }
}
