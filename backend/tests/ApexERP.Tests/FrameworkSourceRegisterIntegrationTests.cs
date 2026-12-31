using System.Text.Json;
using ApexERP.Application.Services;
using ApexERP.Domain.Entities;
using ApexERP.Domain.Common;
using Xunit;

namespace ApexERP.Tests;

public sealed class FrameworkSourceRegisterIntegrationTests
{
    [PostgresFact]
    public async Task Register_requires_independent_actors_and_is_scoped_to_company()
    {
        await using var db = await TestDb.CreateAsync();
        var tenant = Guid.NewGuid();
        var company = Guid.NewGuid();
        var other = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenant, Name = "Register tenant" });
            foreach (var id in new[] { company, other })
                seed.Companies.Add(new Company { Id = id, TenantId = tenant, Name = "Register " + id,
                    BaseCurrency = "USD", FunctionalCurrency = "USD" });
            await seed.SaveChangesAsync();
        }
        await using var context = db.NewContext(company, tenantId: tenant);
        var leaseLiabilityId = Guid.NewGuid();
        var rouAssetId = Guid.NewGuid();
        var cashId = Guid.NewGuid();
        var paymentLineId = Guid.NewGuid();
        var depreciationLineId = Guid.NewGuid();
        var openingJournalId = Guid.NewGuid();
        var paymentJournalId = Guid.NewGuid();
        var depreciationJournalId = Guid.NewGuid();
        context.GlAccounts.AddRange(
            new GlAccount { Id = leaseLiabilityId, CompanyId = company, Code = "2500", Name = "Lease liability", Type = GlAccountType.Liability, Currency = "USD" },
            new GlAccount { Id = rouAssetId, CompanyId = company, Code = "1600", Name = "Right-of-use asset", Type = GlAccountType.Asset, Currency = "USD" },
            new GlAccount { Id = cashId, CompanyId = company, Code = "1000", Name = "Cash", Type = GlAccountType.Asset, Currency = "USD" },
            new GlAccount { CompanyId = company, Code = "6100", Name = "Lease depreciation", Type = GlAccountType.Expense, Currency = "USD" });
        context.JournalEntries.AddRange(
            new JournalEntry { Id = openingJournalId, CompanyId = company, PeriodId = Guid.NewGuid(), EntryNo = "REG-LEASE-OPEN", EntryDate = new DateTime(2025, 12, 31), Source = JournalSource.Manual, Status = JournalStatus.Posted },
            new JournalEntry { Id = paymentJournalId, CompanyId = company, PeriodId = Guid.NewGuid(), EntryNo = "REG-LEASE-PAY", EntryDate = new DateTime(2026, 6, 30), Source = JournalSource.Manual, Status = JournalStatus.Posted },
            new JournalEntry { Id = depreciationJournalId, CompanyId = company, PeriodId = Guid.NewGuid(), EntryNo = "REG-LEASE-DEP", EntryDate = new DateTime(2026, 12, 31), Source = JournalSource.Manual, Status = JournalStatus.Posted });
        context.JournalLines.AddRange(
            new JournalLine { JournalEntryId = openingJournalId, GlAccountId = leaseLiabilityId, Credit = 100m, BaseCredit = 100m, Currency = "USD", ExchangeRate = 1m },
            new JournalLine { JournalEntryId = openingJournalId, GlAccountId = rouAssetId, Debit = 100m, BaseDebit = 100m, Currency = "USD", ExchangeRate = 1m },
            new JournalLine { Id = paymentLineId, JournalEntryId = paymentJournalId, GlAccountId = leaseLiabilityId, Debit = 10m, BaseDebit = 10m, Currency = "USD", ExchangeRate = 1m },
            new JournalLine { JournalEntryId = paymentJournalId, GlAccountId = cashId, Credit = 10m, BaseCredit = 10m, Currency = "USD", ExchangeRate = 1m },
            new JournalLine { Id = depreciationLineId, JournalEntryId = depreciationJournalId, GlAccountId = rouAssetId, Credit = 10m, BaseCredit = 10m, Currency = "USD", ExchangeRate = 1m },
            new JournalLine { JournalEntryId = depreciationJournalId, GlAccountId = context.GlAccounts.Local.Single(x => x.Name == "Lease depreciation").Id, Debit = 10m, BaseDebit = 10m, Currency = "USD", ExchangeRate = 1m });
        await context.SaveChangesAsync();
        var service = new FrameworkAccountingRuleService(context, new AuditService(context));
        var maker = Guid.NewGuid(); var reviewer = Guid.NewGuid(); var approver = Guid.NewGuid(); var publisher = Guid.NewGuid();
        var start = new DateTime(2026, 1, 1); var end = new DateTime(2026, 12, 31);
        var policy = await service.CreateDraftAsync(company, maker, new FrameworkAccountingPolicyDraftRequest(
            "IFRS", "ZW", "2026", "leases", "IFRS 16", 1, start, end,
            "Recognise leases under the approved policy.", "Measure using approved lease terms.",
            "Present lease balances separately.", """{"requiredSchedules":["lease balances"]}""",
            "Approved entity accounting policy for leases.", "https://www.ifrs.org/"));
        await service.ReviewAsync(company, "ZW", "IFRS", "leases", 1, reviewer);
        await service.ApproveAsync(company, "ZW", "IFRS", "leases", 1, approver);
        await service.PublishAsync(company, "ZW", "IFRS", "leases", 1, publisher);
        var basis = new SourceScheduleBasis(policy.RuleId, "USD", new[] { "lease-source" }, "Reconciled lease schedule")
        {
            LedgerMappings = new[]
            {
                new ScheduleLedgerMapping("Lease liability closing", new[] { leaseLiabilityId }, true),
                new ScheduleLedgerMapping("Right-of-use asset closing", new[] { rouAssetId }, false)
            },
            MovementRateEvidence = new[]
            {
                new ScheduleMovementRateEvidence("Opening lease liability", start.AddDays(-1), 100m, "lease-source"),
                new ScheduleMovementRateEvidence("Lease liability payments", start, 10m, "lease-source"),
                new ScheduleMovementRateEvidence("Opening right-of-use asset", start.AddDays(-1), 100m, "lease-source"),
                new ScheduleMovementRateEvidence("Right-of-use asset depreciation", start, 10m, "lease-source")
            },
            MovementLedgerMappings = new[]
            {
                new ScheduleMovementLedgerMapping("Opening lease liability", new[] { leaseLiabilityId }, true, 1),
                new ScheduleMovementLedgerMapping("Lease liability payments", new[] { leaseLiabilityId }, true, -1) { JournalLineIds = new[] { paymentLineId } },
                new ScheduleMovementLedgerMapping("Opening right-of-use asset", new[] { rouAssetId }, false, 1),
                new ScheduleMovementLedgerMapping("Right-of-use asset depreciation", new[] { rouAssetId }, false, -1) { JournalLineIds = new[] { depreciationLineId } }
            }
        };
        var schedule = new LeaseScheduleInput(basis, new LeaseLiabilityMovement(100, 0, 0, 0, 0, 10, 0, 90),
            new LeaseRightOfUseMovement(100, 0, 0, 10, 0, 0, 90), new[] { new LeaseMaturityBucket("year 1", 10) });
        var draft = new SourceRegisterDraft("IFRS", "ZW", "leases", policy.RuleId, start, end, "leases",
            "source", "ledger", JsonSerializer.SerializeToElement(schedule));
        var register = await service.CreateSourceRegisterAsync(company, maker, draft);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.AdvanceSourceRegisterAsync(company, register.Id, maker, "Reviewed"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.AdvanceSourceRegisterAsync(company, register.Id, reviewer, "Published"));
        await service.AdvanceSourceRegisterAsync(company, register.Id, reviewer, "Reviewed");
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.AdvanceSourceRegisterAsync(company, register.Id, reviewer, "Approved"));
        await service.AdvanceSourceRegisterAsync(company, register.Id, approver, "Approved");
        await service.AdvanceSourceRegisterAsync(company, register.Id, publisher, "Published");
        Assert.Single(await service.ListSourceRegistersAsync(company));
        Assert.Empty(await service.ListSourceRegistersAsync(other));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.AdvanceSourceRegisterAsync(other, register.Id, Guid.NewGuid(), "Reviewed"));
        var duplicate = await service.CreateSourceRegisterAsync(company, maker, draft);
        await service.AdvanceSourceRegisterAsync(company, duplicate.Id, reviewer, "Reviewed");
        await service.AdvanceSourceRegisterAsync(company, duplicate.Id, approver, "Approved");
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.AdvanceSourceRegisterAsync(company, duplicate.Id, publisher, "Published"));
    }
    [PostgresFact]
    public async Task Group_note_schedule_movements_reconcile_exact_company_GL_lines_and_reject_foreign_accounts()
    {
        await using var db = await TestDb.CreateAsync();
        var tenant = Guid.NewGuid();
        var otherTenant = Guid.NewGuid();
        var company = Guid.NewGuid();
        var otherCompany = Guid.NewGuid();
        var liabilityId = Guid.NewGuid();
        var rouAssetId = Guid.NewGuid();
        var cashId = Guid.NewGuid();
        var depreciationId = Guid.NewGuid();
        var depreciationExpenseId = Guid.NewGuid();
        var fxGainId = Guid.NewGuid();
        var otherLiabilityId = Guid.NewGuid();
        var openingJournalId = Guid.NewGuid();
        var paymentJournalId = Guid.NewGuid();
        var paymentReversalJournalId = Guid.NewGuid();
        var payment2JournalId = Guid.NewGuid();
        var depreciationJournalId = Guid.NewGuid();
        var fxJournalId = Guid.NewGuid();
        var paymentLineId = Guid.NewGuid();
        var paymentReversalLineId = Guid.NewGuid();
        var paymentLine2Id = Guid.NewGuid();
        var depreciationLineId = Guid.NewGuid();
        var fxMovementLineId = Guid.NewGuid();
        var start = new DateTime(2026, 10, 1);
        var end = new DateTime(2026, 12, 31);

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.AddRange(
                new CustomerOrganisation { Id = tenant, Name = "Movement ledger tenant" },
                new CustomerOrganisation { Id = otherTenant, Name = "Foreign movement tenant" });
            seed.Companies.AddRange(
                new Company { Id = company, TenantId = tenant, Name = "Movement company", BaseCurrency = "USD", FunctionalCurrency = "USD" },
                new Company { Id = otherCompany, TenantId = otherTenant, Name = "Foreign movement company", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = liabilityId, CompanyId = company, Code = "2500", Name = "Lease liability", Type = GlAccountType.Liability, Currency = "USD" },
                new GlAccount { Id = rouAssetId, CompanyId = company, Code = "1600", Name = "Right of use asset", Type = GlAccountType.Asset, Currency = "USD" },
                new GlAccount { Id = cashId, CompanyId = company, Code = "1000", Name = "Cash", Type = GlAccountType.Asset, Currency = "USD" },
                new GlAccount { Id = depreciationId, CompanyId = company, Code = "1650", Name = "Accumulated depreciation", Type = GlAccountType.Asset, Currency = "USD" },
                new GlAccount { Id = depreciationExpenseId, CompanyId = company, Code = "6100", Name = "Depreciation expense", Type = GlAccountType.Expense, Currency = "USD" },
                new GlAccount { Id = fxGainId, CompanyId = company, Code = "7100", Name = "Lease FX gain", Type = GlAccountType.Income, Currency = "USD" },
                new GlAccount { Id = otherLiabilityId, CompanyId = otherCompany, Code = "2500", Name = "Foreign lease liability", Type = GlAccountType.Liability, Currency = "USD" });
            seed.JournalEntries.AddRange(
                new JournalEntry { Id = openingJournalId, CompanyId = company, PeriodId = Guid.NewGuid(), EntryNo = "LEASE-OPEN", EntryDate = new DateTime(2026, 9, 30), Source = JournalSource.Manual, Status = JournalStatus.Posted },
                new JournalEntry { Id = paymentJournalId, CompanyId = company, PeriodId = Guid.NewGuid(), EntryNo = "LEASE-PAY", EntryDate = new DateTime(2026, 10, 15), Source = JournalSource.Manual, Status = JournalStatus.Reversed, Reference = "LEASE-PAY" },
                new JournalEntry { Id = paymentReversalJournalId, CompanyId = company, PeriodId = Guid.NewGuid(), EntryNo = "LEASE-PAY-REV", EntryDate = new DateTime(2026, 10, 15), Source = JournalSource.Manual, Status = JournalStatus.Posted, Reference = "LEASE-PAY", ReversalOfId = paymentJournalId },
                new JournalEntry { Id = payment2JournalId, CompanyId = company, PeriodId = Guid.NewGuid(), EntryNo = "LEASE-PAY-2", EntryDate = new DateTime(2026, 10, 15), Source = JournalSource.Manual, Status = JournalStatus.Posted, Reference = "LEASE-PAY-2" },
                new JournalEntry { Id = depreciationJournalId, CompanyId = company, PeriodId = Guid.NewGuid(), EntryNo = "LEASE-DEP", EntryDate = new DateTime(2026, 11, 30), Source = JournalSource.Manual, Status = JournalStatus.Posted },
                new JournalEntry { Id = fxJournalId, CompanyId = company, PeriodId = Guid.NewGuid(), EntryNo = "LEASE-FX", EntryDate = new DateTime(2026, 12, 15), Source = JournalSource.Manual, Status = JournalStatus.Posted });
            seed.JournalLines.AddRange(
                new JournalLine { Id = Guid.NewGuid(), JournalEntryId = openingJournalId, GlAccountId = liabilityId, Credit = 100m, BaseCredit = 100m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { Id = Guid.NewGuid(), JournalEntryId = openingJournalId, GlAccountId = rouAssetId, Debit = 100m, BaseDebit = 100m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { Id = paymentLineId, JournalEntryId = paymentJournalId, GlAccountId = liabilityId, Debit = 10m, BaseDebit = 10m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { Id = Guid.NewGuid(), JournalEntryId = paymentJournalId, GlAccountId = cashId, Credit = 10m, BaseCredit = 10m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { Id = paymentReversalLineId, JournalEntryId = paymentReversalJournalId, GlAccountId = liabilityId, Credit = 10m, BaseCredit = 10m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { Id = Guid.NewGuid(), JournalEntryId = paymentReversalJournalId, GlAccountId = cashId, Debit = 10m, BaseDebit = 10m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { Id = paymentLine2Id, JournalEntryId = payment2JournalId, GlAccountId = liabilityId, Debit = 5m, BaseDebit = 5m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { Id = Guid.NewGuid(), JournalEntryId = payment2JournalId, GlAccountId = cashId, Credit = 5m, BaseCredit = 5m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { Id = depreciationLineId, JournalEntryId = depreciationJournalId, GlAccountId = depreciationId, Credit = 10m, BaseCredit = 10m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { Id = Guid.NewGuid(), JournalEntryId = depreciationJournalId, GlAccountId = depreciationExpenseId, Debit = 10m, BaseDebit = 10m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { Id = fxMovementLineId, JournalEntryId = fxJournalId, GlAccountId = rouAssetId, Debit = 5m, BaseDebit = 5m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { Id = Guid.NewGuid(), JournalEntryId = fxJournalId, GlAccountId = fxGainId, Credit = 5m, BaseCredit = 5m, Currency = "USD", ExchangeRate = 1m });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(company, tenantId: tenant);
        var basis = new SourceScheduleBasis(Guid.NewGuid(), "USD", new[] { "LEASE-WP-001" }, "Lease movement reconciliation")
        {
            MovementLedgerMappings = new[]
            {
                new ScheduleMovementLedgerMapping("Opening lease liability", new[] { liabilityId }, true, 1),
                new ScheduleMovementLedgerMapping("Lease liability payments", new[] { liabilityId }, true, -1)
                    { JournalLineIds = new[] { paymentLineId, paymentLine2Id } },
                new ScheduleMovementLedgerMapping("Opening right-of-use asset", new[] { rouAssetId }, false, 1),
                new ScheduleMovementLedgerMapping("Right-of-use asset depreciation", new[] { depreciationId }, true, 1)
                    { JournalLineIds = new[] { depreciationLineId } },
                new ScheduleMovementLedgerMapping("Right-of-use asset foreign exchange movement", new[] { rouAssetId }, false, 1)
                    { JournalLineIds = new[] { fxMovementLineId } }
            },
            MovementRateEvidence = new[]
            {
                new ScheduleMovementRateEvidence("Opening lease liability", start.AddDays(-1), 100m, "LEASE-WP-001"),
                new ScheduleMovementRateEvidence("Lease liability payments", new DateTime(2026, 10, 15), 5m, "LEASE-WP-001"),
                new ScheduleMovementRateEvidence("Opening right-of-use asset", start.AddDays(-1), 100m, "LEASE-WP-001"),
                new ScheduleMovementRateEvidence("Right-of-use asset depreciation", new DateTime(2026, 11, 30), 10m, "LEASE-WP-001"),
                new ScheduleMovementRateEvidence("Right-of-use asset foreign exchange movement", new DateTime(2026, 12, 15), 5m, "LEASE-WP-001")
            }
        };
        var schedule = new LeaseScheduleInput(basis,
            new LeaseLiabilityMovement(100m, 0m, 0m, 0m, 0m, 5m, 0m, 95m),
            new LeaseRightOfUseMovement(100m, 0m, 0m, 10m, 0m, 0m, 95m) { ForeignExchangeMovement = 5m },
            new[] { new LeaseMaturityBucket("year 1", 10m) });
        var payload = System.Text.Json.JsonSerializer.SerializeToElement(schedule,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        var validator = typeof(GroupFinancialStatementPackService).GetMethod(
            "RequireScheduleMovementLedgerBalancesAsync", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(validator);

        var rateValidator = typeof(GroupFinancialStatementPackService).GetMethod(
            "RequireScheduleMovementRateEvidence", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(rateValidator);
        rateValidator!.Invoke(null, new object[] { "leases", payload, basis, start, end });

        var validTask = Assert.IsAssignableFrom<Task>(validator!.Invoke(null,
            new object[] { context, company, start, end, "leases", payload, basis, CancellationToken.None }));
        await validTask;

        var foreignBasis = basis with
        {
            MovementLedgerMappings = basis.MovementLedgerMappings.Select(mapping =>
                mapping.Caption == "Opening lease liability"
                    ? mapping with { AccountIds = new[] { otherLiabilityId } }
                    : mapping).ToArray()
        };
        var foreignTask = Assert.IsAssignableFrom<Task>(validator.Invoke(null,
            new object[] { context, company, start, end, "leases", payload, foreignBasis, CancellationToken.None }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => foreignTask);

        var missingLineBasis = basis with
        {
            MovementLedgerMappings = basis.MovementLedgerMappings.Select(mapping =>
                mapping.Caption == "Lease liability payments"
                    ? mapping with { JournalLineIds = new[] { Guid.NewGuid() } }
                    : mapping).ToArray()
        };
        var missingLineTask = Assert.IsAssignableFrom<Task>(validator.Invoke(null,
            new object[] { context, company, start, end, "leases", payload, missingLineBasis, CancellationToken.None }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => missingLineTask);
    }

}
