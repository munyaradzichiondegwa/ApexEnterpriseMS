using ApexERP.Application.Services;
using Xunit;

namespace ApexERP.Tests;

public sealed class FrameworkSourceScheduleEngineTests
{
    private static SourceScheduleBasis Basis() =>
        new(Guid.NewGuid(), "USD", new[] { "GL-TRIAL-BALANCE-2026", "SUBLEDGER-EXPORT-2026",
            "ACT-2026-001", "ACT-2026-001-SENS", "PRICE-2026-12-31", "CURVE-2026-12-31",
            "CURVE-2026-12-31-L", "VALUATION-2026-12-31", "VALUATION-2026-12-31-L",
            "TAX-RECOVERABILITY-2026", "TAX-LOSS-UTILISATION-2026", "TAX-CREDIT-REGISTER-2026",
            "TAX-RATE-ZW-2026", "TAX-RATE-US-2026", "TAX-RATE-CURRENT-2026" },
            "Approved IFRS measurement policy; reporting date 31 December 2026");

    [Fact]
    public void Source_schedule_engine_advertises_each_supported_framework_credit_loss_treatment()
    {
        Assert.True(FrameworkSourceScheduleEngine.IsSupported(
            "IFRS", "financial-instruments", "ifrs.financial-instruments.ifrs9-ecl-provision-matrix"));
        Assert.True(FrameworkSourceScheduleEngine.IsSupported(
            "IFRS", "financial-instruments", "ifrs9.credit-loss.general"));
        Assert.True(FrameworkSourceScheduleEngine.IsSupported(
            "IFRS", "financial-instruments", "ifrs9.credit-loss.simplified-lifetime"));
        Assert.True(FrameworkSourceScheduleEngine.IsSupported(
            "US_GAAP", "financial-instruments", "us-gaap.credit-loss.cecl-lifetime"));
        Assert.True(FrameworkSourceScheduleEngine.IsSupported(
            "IFRS_FOR_SME", "financial-instruments", "sme.credit-loss.objective-evidence-incurred"));
        Assert.True(FrameworkSourceScheduleEngine.IsSupported(
            "IPSAS_ACCRUAL", "financial-instruments", "ipsas.credit-loss.general"));
        Assert.False(FrameworkSourceScheduleEngine.IsSupported(
            "IPSAS_CASH", "financial-instruments", "ipsas.credit-loss.general"));
        Assert.False(FrameworkSourceScheduleEngine.IsSupported(
            "US_GAAP", "leases", "us-gaap.credit-loss.cecl-lifetime"));
    }

    [Fact]
    public void Ecl_schedule_weights_forward_looking_scenarios_and_rejects_incomplete_ageing_bands()
    {
        var receivables = new[]
        {
            new EclReceivable("AR-1", "CUST-1", 0, 100m),
            new EclReceivable("AR-2", "CUST-2", 35, 50m)
        };
        var scenarios = new[]
        {
            new EclScenario("Base", 70m, new[] { new EclAgeingBand(0, 30, 1m), new EclAgeingBand(31, int.MaxValue, 10m) }),
            new EclScenario("Downside", 30m, new[] { new EclAgeingBand(0, 30, 2m), new EclAgeingBand(31, int.MaxValue, 20m) })
        };

        var result = FrameworkSourceScheduleEngine.CalculateExpectedCreditLoss(Basis(), receivables, scenarios);

        Assert.Equal(150m, result.GrossExposure);
        Assert.Equal(6m, result.Scenarios[0].ExpectedLoss);
        Assert.Equal(12m, result.Scenarios[1].ExpectedLoss);
        Assert.Equal(7.8m, result.WeightedExpectedCreditLoss);
        Assert.Equal(5.2m, result.CoveragePercent);
        var gap = new[] { scenarios[0] with { Bands = new[] {
            new EclAgeingBand(0, 30, 1m), new EclAgeingBand(32, int.MaxValue, 10m) } } };
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkSourceScheduleEngine.CalculateExpectedCreditLoss(Basis(), receivables, gap));
        var missingLeadingDays = new[] { scenarios[0] with
            { Bands = new[] { new EclAgeingBand(1, int.MaxValue, 10m) } } };
        var missingTrailingDays = new[] { scenarios[0] with
            { Bands = new[] { new EclAgeingBand(0, 90, 1m) } } };
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkSourceScheduleEngine.CalculateExpectedCreditLoss(Basis(), receivables, missingLeadingDays));
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkSourceScheduleEngine.CalculateExpectedCreditLoss(Basis(), receivables, missingTrailingDays));
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkSourceScheduleEngine.CalculateExpectedCreditLoss(Basis(), null!, scenarios));
    }

    [Fact]
    public void Ecl_accepts_a_reconciled_zero_exposure_population_without_inventing_receivables()
    {
        var scenarios = new[]
        {
            new EclScenario("Base", 100m,
                new[] { new EclAgeingBand(0, int.MaxValue, 2m) })
        };
        var result = FrameworkSourceScheduleEngine.CalculateExpectedCreditLoss(
            Basis(), Array.Empty<EclReceivable>(), scenarios);
        Assert.Equal(0m, result.GrossExposure);
        Assert.Equal(0m, result.WeightedExpectedCreditLoss);
        Assert.Equal(0m, result.CoveragePercent);
    }

    [Fact]
    public void Ecl_requires_approved_policy_source_evidence_and_scenario_weights_to_total_one_hundred()
    {
        var receivables = new[] { new EclReceivable("AR-1", "CUST-1", 0, 100m) };
        var scenario = new[] { new EclScenario("Base", 90m,
            new[] { new EclAgeingBand(0, int.MaxValue, 2m) }) };
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkSourceScheduleEngine.CalculateExpectedCreditLoss(
                new SourceScheduleBasis(Guid.Empty, "USD", new[] { "AR-1" }, "Approved matrix"),
                receivables, scenario));
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkSourceScheduleEngine.CalculateExpectedCreditLoss(Basis(), receivables, scenario));
    }

    [Fact]
    public void Lease_schedule_reconciles_liability_rou_asset_and_undiscounted_maturity_cashflows()
    {
        var basis = Basis();
        var input = new LeaseScheduleInput(basis,
            new LeaseLiabilityMovement(1000m, 100m, 50m, 20m, -5m, 150m, 0m, 1015m),
            new LeaseRightOfUseMovement(900m, 100m, 20m, 80m, 10m, 0m, 935m)
                { ForeignExchangeMovement = 5m },
            new[] { new LeaseMaturityBucket("Within one year", 400m),
                new LeaseMaturityBucket("After one year", 700m) });

        var result = FrameworkSourceScheduleEngine.ReconcileLeaseSchedule(input);

        Assert.True(result.Reconciled);
        Assert.Equal(1015m, result.CalculatedLiability);
        Assert.Equal(935m, result.CalculatedRightOfUseAsset);
        Assert.Equal(1100m, result.UndiscountedMaturities);
        Assert.Equal(basis.SourceEvidenceReferences, result.SourceEvidenceReferences);
        var mismatch = input with { Liability = input.Liability with { ClosingReported = 1000m } };
        Assert.False(FrameworkSourceScheduleEngine.ReconcileLeaseSchedule(mismatch).Reconciled);
    }

    [Fact]
    public void Tax_schedule_reconciles_current_tax_and_keeps_deferred_tax_by_jurisdiction_and_authority()
    {
        var basis = Basis();
        Assert.Contains("GL-TRIAL-BALANCE-2026", basis.SourceEvidenceReferences);
        Assert.Contains("SUBLEDGER-EXPORT-2026", basis.SourceEvidenceReferences);
        var input = new TaxScheduleInput(basis, 1000m, 100m, 50m, 200m, 40m, 10m, 25m, 12.5m,
            new CurrentTaxRollForward(40m, 207.5m, 0m, 100m, 10m, 137.5m),
            new[]
            {
                new TaxTemporaryDifference("ZW", "ZIMRA", "USD", "Deductible temporary difference",
                    100m, 25m, true, 20m, 0m, 5m)
                    {
                        SourceReference = "GL-TRIAL-BALANCE-2026",
                        ProbableFutureTaxableProfit = true,
                        RecoverabilityEvidenceReference = "TAX-RECOVERABILITY-2026",
                        TaxRateEvidenceReference = "TAX-RATE-ZW-2026"
                    },
                new TaxTemporaryDifference("ZW", "ZIMRA", "USD", "Taxable temporary difference",
                    80m, 25m, false, 0m, 20m, 0m)
                    { SourceReference = "GL-TRIAL-BALANCE-2026", TaxRateEvidenceReference = "TAX-RATE-ZW-2026" },
                new TaxTemporaryDifference("US", "IRS", "USD", "US taxable temporary difference",
                    40m, 21m, false, 0m, 8.4m, 0m)
                    { SourceReference = "SUBLEDGER-EXPORT-2026", TaxRateEvidenceReference = "TAX-RATE-US-2026" }
            })
        {
            TaxLossUtilisationEvidenceReference = "TAX-LOSS-UTILISATION-2026",
            TaxCreditEvidenceReference = "TAX-CREDIT-REGISTER-2026",
            CurrentTaxRateEvidenceReference = "TAX-RATE-CURRENT-2026",
            DeferredTaxRollForwards = new[]
            {
                new DeferredTaxRollForward("ZW", "ZIMRA", "USD",
                    15m, 5m, 0m, 0m, 20m,
                    15m, 5m, 0m, 0m, 20m),
                new DeferredTaxRollForward("US", "IRS", "USD",
                    0m, 0m, 0m, 0m, 0m,
                    8.4m, 0m, 0m, 0m, 8.4m)
            }
        };

        var result = FrameworkSourceScheduleEngine.CalculateTaxSchedule(input);

        Assert.Equal(880m, result.TaxableProfit);
        Assert.Equal(207.5m, result.CalculatedCurrentTax);
        Assert.Equal(0m, result.CurrentTaxExpenseDifference);
        Assert.True(result.CurrentTaxReconciled);
        Assert.Equal(137.5m, result.CurrentTaxPayableClosing);
        Assert.Equal(2, result.DeferredTax.Count);
        Assert.Equal(20m, result.DeferredTax.Single(x => x.Jurisdiction == "ZW").DeferredTaxLiability);
        Assert.Equal(8.4m, result.DeferredTax.Single(x => x.Jurisdiction == "US").DeferredTaxLiability);
        Assert.True(result.DeferredTaxEvidenceComplete);
        var missingRollForward = input with { DeferredTaxRollForwards = Array.Empty<DeferredTaxRollForward>() };
        Assert.False(FrameworkSourceScheduleEngine.CalculateTaxSchedule(missingRollForward).DeferredTaxEvidenceComplete);
        var mismatchedRollForward = input with
        {
            DeferredTaxRollForwards = input.DeferredTaxRollForwards.Select(x =>
                x.Jurisdiction == "ZW" ? x with { ClosingDeferredTaxLiabilityReported = 19m } : x).ToArray()
        };
        Assert.False(FrameworkSourceScheduleEngine.CalculateTaxSchedule(mismatchedRollForward).DeferredTaxEvidenceComplete);
        Assert.Equal(basis.SourceEvidenceReferences, result.SourceEvidenceReferences);
        var missingTemporaryDifferenceEvidence = input with
        {
            TemporaryDifferences = input.TemporaryDifferences.Select(x =>
                x with { SourceReference = "UNLINKED-TAX-SOURCE" }).ToArray()
        };
        Assert.False(FrameworkSourceScheduleEngine.CalculateTaxSchedule(missingTemporaryDifferenceEvidence)
            .DeferredTaxEvidenceComplete);
        var missingTaxRateEvidence = input with
        {
            TemporaryDifferences = input.TemporaryDifferences.Select(x => x with
                { TaxRateEvidenceReference = "UNLINKED-TAX-RATE" }).ToArray()
        };
        Assert.False(FrameworkSourceScheduleEngine.CalculateTaxSchedule(missingTaxRateEvidence)
            .DeferredTaxEvidenceComplete);
        var missingRecoverabilityEvidence = input with
        {
            TemporaryDifferences = input.TemporaryDifferences.Select(x => x.IsDeductible
                ? x with { RecoverabilityEvidenceReference = "UNLINKED-RECOVERABILITY" }
                : x).ToArray()
        };
        Assert.False(FrameworkSourceScheduleEngine.CalculateTaxSchedule(missingRecoverabilityEvidence)
            .DeferredTaxEvidenceComplete);
        var unsupportedRecoverabilityAssessment = input with
        {
            TemporaryDifferences = input.TemporaryDifferences.Select(x => x.IsDeductible
                ? x with { ProbableFutureTaxableProfit = false }
                : x).ToArray()
        };
        Assert.False(FrameworkSourceScheduleEngine.CalculateTaxSchedule(unsupportedRecoverabilityAssessment)
            .DeferredTaxEvidenceComplete);
        var mismatch = input with { CurrentTax = input.CurrentTax with { ClosingPayableReported = 150m } };
        Assert.False(FrameworkSourceScheduleEngine.CalculateTaxSchedule(mismatch).CurrentTaxReconciled);
        var missingTaxLossEvidence = input with { TaxLossUtilisationEvidenceReference = null };
        Assert.False(FrameworkSourceScheduleEngine.CalculateTaxSchedule(missingTaxLossEvidence).CurrentTaxReconciled);
        var missingTaxCreditEvidence = input with { TaxCreditEvidenceReference = "UNLINKED-TAX-CREDITS" };
        Assert.False(FrameworkSourceScheduleEngine.CalculateTaxSchedule(missingTaxCreditEvidence).CurrentTaxReconciled);
        var missingCurrentTaxRateEvidence = input with { CurrentTaxRateEvidenceReference = null };
        Assert.False(FrameworkSourceScheduleEngine.CalculateTaxSchedule(missingCurrentTaxRateEvidence).CurrentTaxReconciled);
    }

    [Fact]
    public void Tax_schedule_accepts_no_temporary_differences_only_with_explicit_evidenced_nil_assessment()
    {
        var basis = Basis();
        var input = new TaxScheduleInput(basis, 1000m, 0m, 0m, 0m, 0m, 0m, 25m, 0m,
            new CurrentTaxRollForward(0m, 250m, 0m, 100m, 0m, 150m),
            Array.Empty<TaxTemporaryDifference>())
        {
            CurrentTaxRateEvidenceReference = "TAX-RATE-CURRENT-2026"
        };

        var unconfirmed = FrameworkSourceScheduleEngine.CalculateTaxSchedule(input);
        Assert.False(unconfirmed.DeferredTaxEvidenceComplete);

        var confirmed = FrameworkSourceScheduleEngine.CalculateTaxSchedule(input with
        {
            NoTemporaryDifferencesConfirmed = true,
            NoTemporaryDifferencesEvidenceReference = "GL-TRIAL-BALANCE-2026"
        });
        Assert.True(confirmed.DeferredTaxEvidenceComplete);
        Assert.Empty(confirmed.DeferredTax);

        var unsupportedReference = FrameworkSourceScheduleEngine.CalculateTaxSchedule(input with
        {
            NoTemporaryDifferencesConfirmed = true,
            NoTemporaryDifferencesEvidenceReference = "UNLINKED-NIL-ASSESSMENT"
        });
        Assert.False(unsupportedReference.DeferredTaxEvidenceComplete);

        var contradictory = FrameworkSourceScheduleEngine.CalculateTaxSchedule(input with
        {
            NoTemporaryDifferencesConfirmed = true,
            NoTemporaryDifferencesEvidenceReference = "GL-TRIAL-BALANCE-2026",
            TemporaryDifferences = new[]
            {
                new TaxTemporaryDifference("ZW", "ZIMRA", "USD", "Taxable temporary difference",
                    100m, 25m, false, 0m, 25m, 0m) { SourceReference = "GL-TRIAL-BALANCE-2026" }
            }
        });
        Assert.False(contradictory.DeferredTaxEvidenceComplete);
    }

    [Fact]
    public void Current_tax_overpayments_are_reconciled_as_a_separate_current_tax_asset()
    {
        var basis = Basis();
        var input = new TaxScheduleInput(basis, 800m, 0m, 0m, 0m, 0m, 0m, 25m, 0m,
            new CurrentTaxRollForward(100m, 200m, 0m, 250m, 10m, 40m),
            Array.Empty<TaxTemporaryDifference>())
        {
            CurrentTaxReceivable = new CurrentTaxReceivableRollForward(10m, 40m, 5m, 10m, 35m),
            NoTemporaryDifferencesConfirmed = true,
            NoTemporaryDifferencesEvidenceReference = "GL-TRIAL-BALANCE-2026",
            CurrentTaxRateEvidenceReference = "TAX-RATE-CURRENT-2026"
        };

        var result = FrameworkSourceScheduleEngine.CalculateTaxSchedule(input);
        Assert.True(result.CurrentTaxReconciled);
        Assert.True(result.CurrentTaxReceivableReconciled);
        Assert.Equal(40m, result.CurrentTaxPayableClosing);
        Assert.Equal(35m, result.CurrentTaxReceivableClosing);
        Assert.Equal(0m, result.CurrentTaxReceivableDifference);

        var mismatch = input with
        {
            CurrentTaxReceivable = input.CurrentTaxReceivable with { ClosingReceivableReported = 36m }
        };
        var mismatchResult = FrameworkSourceScheduleEngine.CalculateTaxSchedule(mismatch);
        Assert.False(mismatchResult.CurrentTaxReceivableReconciled);
        Assert.False(mismatchResult.CurrentTaxReconciled);

        var unsupportedOffset = input with
        {
            CurrentTaxReceivable = input.CurrentTaxReceivable with { AppliedAgainstPayable = 11m }
        };
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkSourceScheduleEngine.CalculateTaxSchedule(unsupportedOffset));
    }

    [Fact]
    public void Actuarial_schedule_reconciles_obligation_and_plan_assets_and_requires_actuary_sensitivity_evidence()
    {
        var basis = Basis();
        var input = new ActuarialScheduleInput(basis, "Independent Actuary", "ACT-2026-001",
            new DateTime(2026, 12, 31),
            new ActuarialObligationMovement(1000m, 100m, 40m, 50m, 20m, 10m, 30m, 0m, 1170m),
            new PlanAssetMovement(800m, 50m, 10m, 40m, 20m, 5m, 30m, 0m, 885m),
            new[] { new ActuarialSensitivity("Discount rate", 1170m, 1100m, 1250m, "ACT-2026-001-SENS") });

        var result = FrameworkSourceScheduleEngine.ReconcileActuarialSchedule(input);

        Assert.True(result.Reconciled);
        Assert.Equal(1170m, result.CalculatedObligation);
        Assert.Equal(885m, result.CalculatedPlanAssets);
        Assert.Equal(285m, result.NetDefinedBenefitLiability);
        Assert.Equal(basis.SourceEvidenceReferences, result.SourceEvidenceReferences);
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkSourceScheduleEngine.ReconcileActuarialSchedule(input with { Sensitivities = Array.Empty<ActuarialSensitivity>() }));
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkSourceScheduleEngine.ReconcileActuarialSchedule(input with
            {
                Basis = basis with { SourceEvidenceReferences = new[] { "GL-TRIAL-BALANCE-2026" } }
            }));
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkSourceScheduleEngine.ReconcileActuarialSchedule(input with
            {
                Sensitivities = new[]
                {
                    input.Sensitivities[0],
                    input.Sensitivities[0] with
                    {
                        ActuaryReference = "ACT-2026-001-SENS-DUPLICATE"
                    }
                }
            }));
    }

    [Fact]
    public void Fair_value_schedule_checks_hierarchy_evidence_and_level_three_rollforward()
    {
        var basis = Basis();
        var input = new FairValueScheduleInput(basis,
            new[]
            {
                new FairValueMeasurement("FV-1", "Listed shares", 50m, "USD", 1,
                    "Unadjusted quoted active-market price", "Quoted closing price", true, "PRICE-2026-12-31"),
                new FairValueMeasurement("FV-2", "Observable bond", 30m, "USD", 2,
                    "Discounted cash flow", "Observable yield curve and credit spread", true, "CURVE-2026-12-31"),
                new FairValueMeasurement("FV-2-L", "Observable derivative liability", 10m, "USD", 2,
                    "Discounted cash flow", "Observable yield curve and credit spread", true, "CURVE-2026-12-31-L") { IsLiability = true },
                new FairValueMeasurement("FV-3", "Unlisted investment", 20m, "USD", 3,
                    "Discounted cash flow", "Unobservable growth and discount assumptions", false, "VALUATION-2026-12-31"),
                new FairValueMeasurement("FV-3-L", "Unlisted derivative liability", 6m, "USD", 3,
                    "Discounted cash flow", "Unobservable volatility and credit assumptions", false, "VALUATION-2026-12-31-L")
                    { IsLiability = true }
            },
            new LevelThreeMovement(15m, 2m, 1m, 5m, 0m, 3m, 0m, 0m, 0m, 20m))
            {
                LevelThreeLiabilityMovement = new LevelThreeMovement(5m, 1m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 6m)
            };

        var result = FrameworkSourceScheduleEngine.ReconcileFairValueSchedule(input);

        Assert.True(result.Reconciled);
        Assert.True(result.HierarchyEvidenceComplete);
        Assert.Equal(50m, result.LevelOneTotal);
        Assert.Equal(40m, result.LevelTwoTotal);
        Assert.Equal(30m, result.LevelTwoAssets);
        Assert.Equal(10m, result.LevelTwoLiabilities);
        Assert.Equal(50m, result.LevelOneAssets);
        Assert.Equal(0m, result.LevelOneLiabilities);
        Assert.Equal(26m, result.LevelThreeTotal);
        Assert.Equal(20m, result.LevelThreeAssets);
        Assert.Equal(6m, result.LevelThreeLiabilities);
        Assert.Equal(6m, result.LevelThreeLiabilityCalculatedClosing);
        Assert.Equal(0m, result.LevelThreeLiabilityDifference);
        Assert.Equal(20m, result.LevelThreeCalculatedClosing);
        Assert.Equal(basis.SourceEvidenceReferences, result.SourceEvidenceReferences);
        var missingLiabilityMovement = input with { LevelThreeLiabilityMovement = null };
        var missingLiabilityResult = FrameworkSourceScheduleEngine.ReconcileFairValueSchedule(missingLiabilityMovement);
        Assert.False(missingLiabilityResult.HierarchyEvidenceComplete);
        Assert.False(missingLiabilityResult.Reconciled);
        var incomplete = input with { Measurements = new[] { input.Measurements[0] with { InputsObservable = false } ,
            input.Measurements[1], input.Measurements[2], input.Measurements[3] } };
        Assert.False(FrameworkSourceScheduleEngine.ReconcileFairValueSchedule(incomplete).HierarchyEvidenceComplete);
        var unlinkedValuation = input with
        {
            Basis = basis with { SourceEvidenceReferences = new[] { "GL-TRIAL-BALANCE-2026" } }
        };
        Assert.False(FrameworkSourceScheduleEngine.ReconcileFairValueSchedule(unlinkedValuation).HierarchyEvidenceComplete);
    }

    [Fact]
    public void Source_schedules_reject_duplicate_instrument_and_maturity_evidence()
    {
        var basis = Basis();
        var measurement = new FairValueMeasurement("FV-1", "Listed shares", 50m, "USD", 1,
            "Quoted active-market price", "Closing price", true, "PRICE-1");
        var fairValue = new FairValueScheduleInput(basis,
            new[] { measurement, measurement with { InstrumentReference = " fv-1 " } },
            new LevelThreeMovement(0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m));
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkSourceScheduleEngine.ReconcileFairValueSchedule(fairValue));

        var lease = new LeaseScheduleInput(basis,
            new LeaseLiabilityMovement(100m, 0m, 0m, 0m, 0m, 0m, 0m, 100m),
            new LeaseRightOfUseMovement(100m, 0m, 0m, 0m, 0m, 0m, 100m),
            new[] { new LeaseMaturityBucket("Within one year", 100m),
                new LeaseMaturityBucket(" within one year ", 100m) });
        Assert.Throws<InvalidOperationException>(() => FrameworkSourceScheduleEngine.ReconcileLeaseSchedule(lease));
        Assert.Throws<InvalidOperationException>(() => FrameworkSourceScheduleEngine.ReconcileLeaseSchedule(
            lease with { Maturities = Array.Empty<LeaseMaturityBucket>() }));
    }

    [Fact]
    public void Controlled_source_schedules_reject_null_measurement_sections_without_null_reference_failures()
    {
        var basis = Basis();
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkSourceScheduleEngine.ReconcileLeaseSchedule(null!));
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkSourceScheduleEngine.CalculateTaxSchedule(
                new TaxScheduleInput(basis, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, null!, Array.Empty<TaxTemporaryDifference>())));
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkSourceScheduleEngine.ReconcileActuarialSchedule(
                new ActuarialScheduleInput(basis, "Actuary", "VAL-1", new DateTime(2026, 12, 31),
                    null!, new PlanAssetMovement(0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 0m),
                    new[] { new ActuarialSensitivity("Discount rate", 0m, 0m, 0m, "VAL-1-SENS") })));
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkSourceScheduleEngine.ReconcileFairValueSchedule(
                new FairValueScheduleInput(basis, Array.Empty<FairValueMeasurement>(), null!)));
    }

    [Fact]
    public void Ecl_rejects_null_scenarios_and_bands_as_invalid_evidence()
    {
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkSourceScheduleEngine.CalculateExpectedCreditLoss(Basis(),
                Array.Empty<EclReceivable>(), new EclScenario[] { null! }));
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkSourceScheduleEngine.CalculateExpectedCreditLoss(Basis(),
                Array.Empty<EclReceivable>(), new[] { new EclScenario("Base", 100m, new EclAgeingBand[] { null! }) }));
    }
}
