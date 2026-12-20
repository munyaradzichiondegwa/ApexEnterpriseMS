using System.Text.Json;
using ApexERP.Application.Services;
using ApexERP.Domain.Entities;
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
                new ScheduleLedgerMapping("Lease liability closing", new[] { Guid.NewGuid() }, true),
                new ScheduleLedgerMapping("Right-of-use asset closing", new[] { Guid.NewGuid() }, false)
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
                new ScheduleMovementLedgerMapping("Opening lease liability", new[] { Guid.NewGuid() }, true, 1),
                new ScheduleMovementLedgerMapping("Lease liability payments", new[] { Guid.NewGuid() }, true, -1) { JournalLineIds = new[] { Guid.NewGuid() } },
                new ScheduleMovementLedgerMapping("Opening right-of-use asset", new[] { Guid.NewGuid() }, false, 1),
                new ScheduleMovementLedgerMapping("Right-of-use asset depreciation", new[] { Guid.NewGuid() }, true, 1) { JournalLineIds = new[] { Guid.NewGuid() } }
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
}
