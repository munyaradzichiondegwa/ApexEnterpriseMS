using ApexERP.Application.Services;
using Xunit;

namespace ApexERP.Tests;

public sealed class GroupFrameworkDisclosureEvidenceTests
{
    [Fact]
    public void Financial_instrument_disclosure_counts_real_ageing_rows_without_claiming_ECL_or_risk_completeness()
    {
        var receivables = new List<(Guid CustomerId, string CustomerName, decimal Current,
            decimal Days30, decimal Days60, decimal Days90Plus, decimal Total)>
        {
            (Guid.NewGuid(), "Customer A", 100m, 20m, 0m, 0m, 120m)
        };
        var payables = new List<(Guid SupplierId, string SupplierName, decimal Current,
            decimal Days30, decimal Days60, decimal Days90Plus, decimal Total)>
        {
            (Guid.NewGuid(), "Supplier A", 60m, 10m, 5m, 0m, 75m)
        };
        var notes = new NotesToFinancialStatementsResult(
            "Accrual basis", [], [], receivables, payables, [], [], [], []);

        var evidence = Resolve(notes, "IFRS-7-9-FINANCIAL-INSTRUMENTS");

        Assert.Equal(2, evidence.Count);
        Assert.Contains("1 receivables-ageing row(s)", evidence.Status, StringComparison.Ordinal);
        Assert.Contains("1 payables-ageing row(s)", evidence.Status, StringComparison.Ordinal);
        Assert.Contains("Ageing/ECL does not establish instrument classification", evidence.Status, StringComparison.Ordinal);
        Assert.Contains("market-risk sensitivity completeness", evidence.Status, StringComparison.Ordinal);
        Assert.Contains("market-risk sensitivity completeness", evidence.Status, StringComparison.Ordinal);
    }

    [Fact]
    public void Lease_tax_and_actuarial_disclosures_do_not_inherit_unrelated_GL_or_payroll_evidence()
    {
        var notes = new NotesToFinancialStatementsResult(
            "Accrual basis", [], [], new List<(Guid, string, decimal, decimal, decimal, decimal, decimal)>(),
            new List<(Guid, string, decimal, decimal, decimal, decimal, decimal)>(), [], [], [], []);

        var lease = Resolve(notes, "IFRS-16-LEASES");
        var tax = Resolve(notes, "IAS-12-INCOME-TAX");
        var benefits = Resolve(notes, "IAS-19-EMPLOYEE-BENEFITS");

        Assert.Equal(0, lease.Count);
        Assert.Contains("No published controlled source register", lease.Status, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, tax.Count);
        Assert.Contains("No published controlled source register", tax.Status, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, benefits.Count);
        Assert.Contains("No published controlled source register", benefits.Status, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Group_note_source_register_dispatch_resolves_each_supported_schedule_basis()
    {
        var policyId = Guid.NewGuid();
        var basis = new SourceScheduleBasis(policyId, "USD", new[] { "source-evidence" }, "Approved measurement");
        var liability = new LeaseLiabilityMovement(0, 0, 0, 0, 0, 0, 0, 0);
        var rou = new LeaseRightOfUseMovement(0, 0, 0, 0, 0, 0, 0);
        var currentTax = new CurrentTaxRollForward(0, 0, 0, 0, 0, 0);
        var obligation = new ActuarialObligationMovement(0, 0, 0, 0, 0, 0, 0, 0, 0);
        var planAssets = new PlanAssetMovement(0, 0, 0, 0, 0, 0, 0, 0, 0);
        var levelThree = new LevelThreeMovement(0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        var schedules = new (string Kind, object Payload)[]
        {
            ("credit-loss", new CreditLossRegisterInput(basis, "cecl-lifetime", "approved", Array.Empty<CreditLossExposure>())
                { RollForward = new CreditLossAllowanceRollForward(0m, 0m, 0m, 0m, 0m, "source-evidence") }),
            ("leases", new LeaseScheduleInput(basis, liability, rou, new[] { new LeaseMaturityBucket("year 1", 0) })),
            ("income-tax", new TaxScheduleInput(basis, 0, 0, 0, 0, 0, 0, 0, 0, currentTax, Array.Empty<TaxTemporaryDifference>())),
            ("employee-benefits", new ActuarialScheduleInput(basis, "Actuary", "VAL-1", new DateTime(2026, 12, 31),
                obligation, planAssets, new[] { new ActuarialSensitivity("discount rate", 0, 0, 0, "ACT-1") })),
            ("fair-value", new FairValueScheduleInput(basis, Array.Empty<FairValueMeasurement>(), levelThree))
        };
        var resolver = typeof(GroupFinancialStatementPackService).GetMethod(
            "ResolveSourceScheduleBasis", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(resolver);

        foreach (var schedule in schedules)
        {
            var payload = System.Text.Json.JsonSerializer.SerializeToElement(schedule.Payload,
                new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
            var resolved = Assert.IsType<SourceScheduleBasis>(resolver!.Invoke(null, new object[] { schedule.Kind, payload }));
            Assert.Equal(policyId, resolved.ApprovedPolicyRuleId);
            Assert.Equal("USD", resolved.Currency);
            Assert.Equal(new[] { "source-evidence" }, resolved.SourceEvidenceReferences);
        }
    }

    [Fact]
    public void Group_note_source_register_dispatch_rejects_unknown_schedule_kinds()
    {
        var payload = System.Text.Json.JsonSerializer.SerializeToElement(new { });
        var resolver = typeof(GroupFinancialStatementPackService).GetMethod(
            "ResolveSourceScheduleBasis", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(resolver);
        var error = Assert.Throws<System.Reflection.TargetInvocationException>(() =>
            resolver!.Invoke(null, new object[] { "unknown", payload }));
        Assert.IsType<InvalidOperationException>(error.InnerException);
    }


    [Fact]
    public void Controlled_schedule_movement_resolver_exposes_each_nonzero_movement_for_dated_translation()
    {
        var basis = new SourceScheduleBasis(Guid.NewGuid(), "USD", new[] { "source-evidence" }, "Approved measurement");
        var lease = new LeaseScheduleInput(basis,
            new LeaseLiabilityMovement(100m, 20m, 5m, 0m, 0m, 10m, 0m, 115m),
            new LeaseRightOfUseMovement(90m, 20m, 0m, 10m, 0m, 0m, 102m)
                { ForeignExchangeMovement = 2m },
            new[] { new LeaseMaturityBucket("year 1", 10m) });
        var payload = System.Text.Json.JsonSerializer.SerializeToElement(lease,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        var resolver = typeof(GroupFinancialStatementPackService).GetMethod(
            "ResolveScheduleMovementAmounts", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(resolver);

        var movements = Assert.IsAssignableFrom<IReadOnlyList<(string Caption, decimal Amount)>>(
            resolver!.Invoke(null, new object[] { "leases", payload }));
        Assert.Contains(movements, x => x.Caption == "Opening lease liability" && x.Amount == 100m);
        Assert.Contains(movements, x => x.Caption == "Lease liability additions" && x.Amount == 20m);
        Assert.Contains(movements, x => x.Caption == "Lease liability payments" && x.Amount == 10m);
        Assert.Contains(movements, x => x.Caption == "Opening right-of-use asset" && x.Amount == 90m);
        Assert.Contains(movements, x => x.Caption == "Right-of-use asset depreciation" && x.Amount == 10m);
        Assert.Contains(movements, x => x.Caption == "Right-of-use asset foreign exchange movement" && x.Amount == 2m);
        Assert.DoesNotContain(movements, x => x.Caption == "Lease liability remeasurements");
    }


    [Fact]
    public void Group_schedule_movement_translation_requires_complete_amount_matched_and_dated_FX_evidence()
    {
        var start = new DateTime(2026, 10, 1);
        var end = new DateTime(2026, 12, 31);
        var basis = new SourceScheduleBasis(Guid.NewGuid(), "ZWL", new[] { "source-evidence" },
            "Approved measurement")
        {
            MovementRateEvidence = new[]
            {
                new ScheduleMovementRateEvidence("Opening lease liability", start.AddDays(-1), 100m, "source-evidence"),
                new ScheduleMovementRateEvidence("Lease liability additions", start, 20m, "source-evidence"),
                new ScheduleMovementRateEvidence("Lease liability interest accretion", start, 5m, "source-evidence"),
                new ScheduleMovementRateEvidence("Lease liability payments", start, 10m, "source-evidence"),
                new ScheduleMovementRateEvidence("Opening right-of-use asset", start.AddDays(-1), 90m, "source-evidence"),
                new ScheduleMovementRateEvidence("Right-of-use asset additions", start, 20m, "source-evidence"),
                new ScheduleMovementRateEvidence("Right-of-use asset depreciation", start, 10m, "source-evidence")
            }
        };
        var lease = new LeaseScheduleInput(basis,
            new LeaseLiabilityMovement(100m, 20m, 5m, 0m, 0m, 10m, 0m, 115m),
            new LeaseRightOfUseMovement(90m, 20m, 0m, 10m, 0m, 0m, 100m),
            new[] { new LeaseMaturityBucket("year 1", 10m) });
        var payload = System.Text.Json.JsonSerializer.SerializeToElement(lease,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        var validator = typeof(GroupFinancialStatementPackService).GetMethod(
            "RequireScheduleMovementRateEvidence", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(validator);

        validator!.Invoke(null, new object[] { "leases", payload, basis, start, end });
        var missingEvidence = basis with { MovementRateEvidence = Array.Empty<ScheduleMovementRateEvidence>() };
        var error = Assert.Throws<System.Reflection.TargetInvocationException>(() =>
            validator.Invoke(null, new object[] { "leases", payload, missingEvidence, start, end }));
        Assert.IsType<InvalidOperationException>(error.InnerException);
    }


    [Fact]
    public void Framework_disclosure_evidence_counts_published_controlled_source_registers_by_kind()
    {
        var notes = new NotesToFinancialStatementsResult(
            "Accrual basis", [], [], new List<(Guid, string, decimal, decimal, decimal, decimal, decimal)>(),
            new List<(Guid, string, decimal, decimal, decimal, decimal, decimal)>(), [], [], [], []);
        var companyId = Guid.NewGuid();
        var controlled = new[]
        {
            new GroupSourceScheduleEvidence(companyId, Guid.NewGuid(), Guid.NewGuid(), "leases", "USD", "LEASE-SOURCE", "LEASE-GL", new object()),
            new GroupSourceScheduleEvidence(companyId, Guid.NewGuid(), Guid.NewGuid(), "income-tax", "USD", "TAX-SOURCE", "TAX-GL", new object()),
            new GroupSourceScheduleEvidence(companyId, Guid.NewGuid(), Guid.NewGuid(), "employee-benefits", "USD", "ACTUARY-SOURCE", "BENEFIT-GL", new object()),
            new GroupSourceScheduleEvidence(companyId, Guid.NewGuid(), Guid.NewGuid(), "fair-value", "USD", "VALUATION-SOURCE", "FV-GL", new object())
        };

        Assert.Equal(1, Resolve(notes, "IFRS-16-LEASES", controlled).Count);
        Assert.Equal(1, Resolve(notes, "IAS-12-INCOME-TAX", controlled).Count);
        Assert.Equal(1, Resolve(notes, "IAS-19-EMPLOYEE-BENEFITS", controlled).Count);
        Assert.Equal(1, Resolve(notes, "IFRS-13-FAIR-VALUE", controlled).Count);
        Assert.Equal(1, Resolve(notes, "IFRS-SME-FAIR-VALUE", controlled).Count);
        Assert.Equal(1, Resolve(notes, "IPSAS-46-MEASUREMENT", controlled).Count);
        Assert.Equal(4, Resolve(notes, "IFRS-SME-GROUP-AND-NOTES", controlled).Count);
        Assert.Equal(2, Resolve(notes, "US-GAAP-740-715-TAX-BENEFITS", controlled).Count);
        Assert.Equal(1, Resolve(notes, "US-GAAP-820-850-FAIRVALUE-RELATEDPARTY", controlled).Count);
    }


    [Fact]
    public void Controlled_schedule_movements_require_complete_explicit_GL_mappings_and_signs()
    {
        var basis = new SourceScheduleBasis(Guid.NewGuid(), "USD", new[] { "source-evidence" }, "Approved measurement")
        {
            MovementLedgerMappings = new[]
            {
                new ScheduleMovementLedgerMapping("Opening lease liability", new[] { Guid.NewGuid() }, true, 1),
                new ScheduleMovementLedgerMapping("Lease liability payments", new[] { Guid.NewGuid() }, true, -1) { JournalLineIds = new[] { Guid.NewGuid() } },
                new ScheduleMovementLedgerMapping("Opening right-of-use asset", new[] { Guid.NewGuid() }, false, 1),
                new ScheduleMovementLedgerMapping("Right-of-use asset depreciation", new[] { Guid.NewGuid() }, true, 1) { JournalLineIds = new[] { Guid.NewGuid() } }
            }
        };
        var lease = new LeaseScheduleInput(basis,
            new LeaseLiabilityMovement(100m, 0m, 0m, 0m, 0m, 10m, 0m, 90m),
            new LeaseRightOfUseMovement(100m, 0m, 0m, 10m, 0m, 0m, 90m),
            new[] { new LeaseMaturityBucket("year 1", 10m) });
        var payload = System.Text.Json.JsonSerializer.SerializeToElement(lease,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        var validator = typeof(GroupFinancialStatementPackService).GetMethod(
            "RequireScheduleMovementLedgerMappings", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(validator);

        validator!.Invoke(null, new object[] { "leases", payload, basis });
        var missing = basis with { MovementLedgerMappings = Array.Empty<ScheduleMovementLedgerMapping>() };
        var error = Assert.Throws<System.Reflection.TargetInvocationException>(() =>
            validator.Invoke(null, new object[] { "leases", payload, missing }));
        Assert.IsType<InvalidOperationException>(error.InnerException);
        var unlinkedPeriodMovements = basis with
        {
            MovementLedgerMappings = basis.MovementLedgerMappings.Select(mapping =>
                mapping.Caption.StartsWith("Opening ", StringComparison.Ordinal)
                    ? mapping : mapping with { JournalLineIds = Array.Empty<Guid>() }).ToArray()
        };
        var unlinkedError = Assert.Throws<System.Reflection.TargetInvocationException>(() =>
            validator.Invoke(null, new object[] { "leases", payload, unlinkedPeriodMovements }));
        Assert.IsType<InvalidOperationException>(unlinkedError.InnerException);
    }


    [Fact]
    public void Tax_actuarial_and_fair_value_source_movements_are_exposed_for_individual_FX_and_GL_reconciliation()
    {
        var basis = new SourceScheduleBasis(Guid.NewGuid(), "USD", new[] { "schedule-source" }, "Approved measurement");
        var taxBasis = basis with
        {
            MovementRateEvidence = new[]
            {
                new ScheduleMovementRateEvidence("Opening current tax payable", new DateTime(2026, 9, 30), 40m, "schedule-source"),
                new ScheduleMovementRateEvidence("Current tax expense movement", new DateTime(2026, 10, 15), 207.5m, "schedule-source"),
                new ScheduleMovementRateEvidence("Current tax paid", new DateTime(2026, 11, 15), 100m, "schedule-source"),
                new ScheduleMovementRateEvidence("Current tax withholding credits", new DateTime(2026, 12, 15), 10m, "schedule-source"),
                new ScheduleMovementRateEvidence("Opening current tax receivable", new DateTime(2026, 9, 30), 10m, "schedule-source"),
                new ScheduleMovementRateEvidence("Additional current tax prepayments", new DateTime(2026, 10, 15), 40m, "schedule-source"),
                new ScheduleMovementRateEvidence("Current tax refunds received", new DateTime(2026, 11, 15), 5m, "schedule-source"),
                new ScheduleMovementRateEvidence("Current tax receivable applied against payable", new DateTime(2026, 12, 15), 10m, "schedule-source"),
                new ScheduleMovementRateEvidence("Opening deferred tax asset ZW/ZIMRA", new DateTime(2026, 9, 30), 15m, "schedule-source"),
                new ScheduleMovementRateEvidence("Deferred tax asset originations ZW/ZIMRA", new DateTime(2026, 10, 15), 5m, "schedule-source"),
                new ScheduleMovementRateEvidence("Deferred tax asset foreign exchange movement ZW/ZIMRA", new DateTime(2026, 12, 15), 2m, "schedule-source"),
                new ScheduleMovementRateEvidence("Opening deferred tax liability ZW/ZIMRA", new DateTime(2026, 9, 30), 10m, "schedule-source"),
                new ScheduleMovementRateEvidence("Deferred tax liability originations ZW/ZIMRA", new DateTime(2026, 10, 15), 5m, "schedule-source"),
                new ScheduleMovementRateEvidence("Deferred tax liability foreign exchange movement ZW/ZIMRA", new DateTime(2026, 12, 15), 1m, "schedule-source")
            },
            MovementLedgerMappings = new[]
            {
                new ScheduleMovementLedgerMapping("Opening current tax payable", new[] { Guid.NewGuid() }, true, 1),
                new ScheduleMovementLedgerMapping("Current tax expense movement", new[] { Guid.NewGuid() }, false, 1) { JournalLineIds = new[] { Guid.NewGuid() } },
                new ScheduleMovementLedgerMapping("Current tax paid", new[] { Guid.NewGuid() }, true, -1) { JournalLineIds = new[] { Guid.NewGuid() } },
                new ScheduleMovementLedgerMapping("Current tax withholding credits", new[] { Guid.NewGuid() }, true, -1) { JournalLineIds = new[] { Guid.NewGuid() } },
                new ScheduleMovementLedgerMapping("Opening current tax receivable", new[] { Guid.NewGuid() }, false, 1),
                new ScheduleMovementLedgerMapping("Additional current tax prepayments", new[] { Guid.NewGuid() }, false, 1) { JournalLineIds = new[] { Guid.NewGuid() } },
                new ScheduleMovementLedgerMapping("Current tax refunds received", new[] { Guid.NewGuid() }, false, -1) { JournalLineIds = new[] { Guid.NewGuid() } },
                new ScheduleMovementLedgerMapping("Current tax receivable applied against payable", new[] { Guid.NewGuid() }, false, -1) { JournalLineIds = new[] { Guid.NewGuid() } },
                new ScheduleMovementLedgerMapping("Opening deferred tax asset ZW/ZIMRA", new[] { Guid.NewGuid() }, false, 1),
                new ScheduleMovementLedgerMapping("Deferred tax asset originations ZW/ZIMRA", new[] { Guid.NewGuid() }, false, 1) { JournalLineIds = new[] { Guid.NewGuid() } },
                new ScheduleMovementLedgerMapping("Deferred tax asset foreign exchange movement ZW/ZIMRA", new[] { Guid.NewGuid() }, false, 1) { JournalLineIds = new[] { Guid.NewGuid() } },
                new ScheduleMovementLedgerMapping("Opening deferred tax liability ZW/ZIMRA", new[] { Guid.NewGuid() }, true, 1),
                new ScheduleMovementLedgerMapping("Deferred tax liability originations ZW/ZIMRA", new[] { Guid.NewGuid() }, true, 1) { JournalLineIds = new[] { Guid.NewGuid() } },
                new ScheduleMovementLedgerMapping("Deferred tax liability foreign exchange movement ZW/ZIMRA", new[] { Guid.NewGuid() }, true, 1) { JournalLineIds = new[] { Guid.NewGuid() } }
            }
        };
        var fairValueBasis = basis with
        {
            MovementRateEvidence = new[]
            {
                new ScheduleMovementRateEvidence("Opening Level 3 fair value", new DateTime(2026, 9, 30), 15m, "schedule-source"),
                new ScheduleMovementRateEvidence("Level 3 gains in profit or loss", new DateTime(2026, 10, 15), 2m, "schedule-source"),
                new ScheduleMovementRateEvidence("Level 3 gains in other comprehensive income", new DateTime(2026, 10, 20), 1m, "schedule-source"),
                new ScheduleMovementRateEvidence("Level 3 purchases", new DateTime(2026, 11, 5), 5m, "schedule-source"),
                new ScheduleMovementRateEvidence("Level 3 settlements", new DateTime(2026, 12, 1), 3m, "schedule-source"),
                new ScheduleMovementRateEvidence("Opening Level 3 fair value liabilities", new DateTime(2026, 9, 30), 5m, "schedule-source"),
                new ScheduleMovementRateEvidence("Level 3 liability gains in profit or loss", new DateTime(2026, 10, 15), 1m, "schedule-source")
            }
        };
        var schedules = new (string Kind, object Payload)[]
        {
            ("income-tax", new TaxScheduleInput(taxBasis, 1000m, 100m, 50m, 200m, 40m, 10m, 25m, 12.5m,
                new CurrentTaxRollForward(40m, 207.5m, 0m, 100m, 10m, 137.5m),
                Array.Empty<TaxTemporaryDifference>())
            {
                CurrentTaxReceivable = new CurrentTaxReceivableRollForward(10m, 40m, 5m, 10m, 35m),
                DeferredTaxRollForwards = new[]
                {
                    new DeferredTaxRollForward("ZW", "ZIMRA", "USD",
                        15m, 5m, 0m, 2m, 22m,
                        10m, 5m, 0m, 1m, 16m)
                }
            }),
            ("employee-benefits", new ActuarialScheduleInput(basis, "Independent Actuary", "ACT-2026-001",
                new DateTime(2026, 12, 31),
                new ActuarialObligationMovement(1000m, 100m, 40m, 50m, 20m, 10m, 30m, 0m, 1170m),
                new PlanAssetMovement(800m, 50m, 10m, 40m, 20m, 5m, 30m, 0m, 885m),
                new[] { new ActuarialSensitivity("Discount rate", 1170m, 1100m, 1250m, "ACT-2026-001-SENS") })),
            ("fair-value", new FairValueScheduleInput(basis,
                new[]
                {
                    new FairValueMeasurement("FV-3", "Unlisted investment", 20m, "USD", 3,
                        "Discounted cash flow", "Unobservable growth and discount assumptions", false, "VALUATION-2026-12-31"),
                    new FairValueMeasurement("FV-3-L", "Unlisted derivative liability", 6m, "USD", 3,
                        "Discounted cash flow", "Unobservable volatility and credit assumptions", false, "VALUATION-2026-12-31-L")
                        { IsLiability = true }
                },
                new LevelThreeMovement(15m, 2m, 1m, 5m, 0m, 3m, 0m, 0m, 0m, 20m))
                {
                    LevelThreeLiabilityMovement = new LevelThreeMovement(5m, 1m, 0m, 0m, 0m, 0m, 0m, 0m, 0m, 6m)
                })
        };
        var resolver = typeof(GroupFinancialStatementPackService).GetMethod(
            "ResolveScheduleMovementAmounts", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(resolver);

        var taxPayload = System.Text.Json.JsonSerializer.SerializeToElement(schedules[0].Payload,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        var tax = Assert.IsAssignableFrom<IReadOnlyList<(string Caption, decimal Amount)>>(
            resolver!.Invoke(null, new object[] { schedules[0].Kind, taxPayload }));
        Assert.Contains(tax, x => x.Caption == "Opening current tax payable" && x.Amount == 40m);
        Assert.Contains(tax, x => x.Caption == "Current tax expense movement" && x.Amount == 207.5m);
        Assert.Contains(tax, x => x.Caption == "Current tax paid" && x.Amount == 100m);
        Assert.Contains(tax, x => x.Caption == "Opening current tax receivable" && x.Amount == 10m);
        Assert.Contains(tax, x => x.Caption == "Additional current tax prepayments" && x.Amount == 40m);
        Assert.Contains(tax, x => x.Caption == "Current tax refunds received" && x.Amount == 5m);
        Assert.Contains(tax, x => x.Caption == "Current tax receivable applied against payable" && x.Amount == 10m);
        Assert.Contains(tax, x => x.Caption == "Opening deferred tax asset ZW/ZIMRA" && x.Amount == 15m);
        Assert.Contains(tax, x => x.Caption == "Deferred tax asset foreign exchange movement ZW/ZIMRA" && x.Amount == 2m);
        Assert.Contains(tax, x => x.Caption == "Opening deferred tax liability ZW/ZIMRA" && x.Amount == 10m);
        Assert.Contains(tax, x => x.Caption == "Deferred tax liability foreign exchange movement ZW/ZIMRA" && x.Amount == 1m);
        var taxRateValidator = typeof(GroupFinancialStatementPackService).GetMethod(
            "RequireScheduleMovementRateEvidence", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        var taxLedgerValidator = typeof(GroupFinancialStatementPackService).GetMethod(
            "RequireScheduleMovementLedgerMappings", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(taxRateValidator);
        Assert.NotNull(taxLedgerValidator);
        taxRateValidator!.Invoke(null, new object[] { "income-tax", taxPayload, taxBasis,
            new DateTime(2026, 10, 1), new DateTime(2026, 12, 31) });
        taxLedgerValidator!.Invoke(null, new object[] { "income-tax", taxPayload, taxBasis });

        var actuarialPayload = System.Text.Json.JsonSerializer.SerializeToElement(schedules[1].Payload,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        var actuarial = Assert.IsAssignableFrom<IReadOnlyList<(string Caption, decimal Amount)>>(
            resolver.Invoke(null, new object[] { schedules[1].Kind, actuarialPayload }));
        Assert.Contains(actuarial, x => x.Caption == "Opening defined benefit obligation" && x.Amount == 1000m);
        Assert.Contains(actuarial, x => x.Caption == "Current service cost" && x.Amount == 100m);
        Assert.Contains(actuarial, x => x.Caption == "Opening plan assets" && x.Amount == 800m);
        Assert.Contains(actuarial, x => x.Caption == "Employer plan contributions" && x.Amount == 50m);

        var fairValuePayload = System.Text.Json.JsonSerializer.SerializeToElement(schedules[2].Payload,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        var fairValue = Assert.IsAssignableFrom<IReadOnlyList<(string Caption, decimal Amount)>>(
            resolver.Invoke(null, new object[] { schedules[2].Kind, fairValuePayload }));
        Assert.Contains(fairValue, x => x.Caption == "Opening Level 3 fair value" && x.Amount == 15m);
        Assert.Contains(fairValue, x => x.Caption == "Level 3 gains in profit or loss" && x.Amount == 2m);
        Assert.Contains(fairValue, x => x.Caption == "Level 3 purchases" && x.Amount == 5m);
        Assert.Contains(fairValue, x => x.Caption == "Opening Level 3 fair value liabilities" && x.Amount == 5m);
        Assert.Contains(fairValue, x => x.Caption == "Level 3 liability gains in profit or loss" && x.Amount == 1m);
        var rateValidator = typeof(GroupFinancialStatementPackService).GetMethod(
            "RequireScheduleMovementRateEvidence", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(rateValidator);
        rateValidator!.Invoke(null, new object[] { "fair-value", fairValuePayload, fairValueBasis,
            new DateTime(2026, 10, 1), new DateTime(2026, 12, 31) });
    }

    private static (int Count, string Status) Resolve(NotesToFinancialStatementsResult notes, string code,
        IReadOnlyList<GroupSourceScheduleEvidence>? controlledSchedules = null)
    {
        var method = typeof(GroupFinancialStatementPackService).GetMethod(
            "ResolveEntityDisclosureEvidence",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(method);
        var result = method!.Invoke(null, new object[] { notes, code, controlledSchedules ?? Array.Empty<GroupSourceScheduleEvidence>() });
        Assert.NotNull(result);
        var resultType = result!.GetType();
        return (
            (int)resultType.GetField("Item1")!.GetValue(result)!,
            (string)resultType.GetField("Item2")!.GetValue(result)!
        );
    }
}
