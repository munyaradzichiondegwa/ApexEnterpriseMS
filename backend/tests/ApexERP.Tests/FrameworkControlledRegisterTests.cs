using System.Text.Json;
using ApexERP.Application.Services;
using Xunit;

namespace ApexERP.Tests;

public sealed class FrameworkControlledRegisterTests
{
    [Fact]
    public void Published_lease_register_requires_matching_company_policy_and_period()
    {
        var company = Guid.NewGuid();
        var policyId = Guid.NewGuid();
        var start = new DateTime(2026, 1, 1);
        var end = new DateTime(2026, 12, 31);
        var basis = new SourceScheduleBasis(policyId, "USD", new[] { "lease-ledger" }, "Approved lease register")
        {
            LedgerMappings = new[]
            {
                new ScheduleLedgerMapping("Lease liability closing", new[] { Guid.NewGuid() }, true),
                new ScheduleLedgerMapping("Right-of-use asset closing", new[] { Guid.NewGuid() }, false)
            },
            MovementRateEvidence = new[]
            {
                new ScheduleMovementRateEvidence("Opening lease liability", start.AddDays(-1), 100m, "lease-ledger"),
                new ScheduleMovementRateEvidence("Lease liability payments", start, 10m, "lease-ledger"),
                new ScheduleMovementRateEvidence("Opening right-of-use asset", start.AddDays(-1), 100m, "lease-ledger"),
                new ScheduleMovementRateEvidence("Right-of-use asset depreciation", start, 10m, "lease-ledger")
            },
            MovementLedgerMappings = new[]
            {
                new ScheduleMovementLedgerMapping("Opening lease liability", new[] { Guid.NewGuid() }, true, 1),
                new ScheduleMovementLedgerMapping("Lease liability payments", new[] { Guid.NewGuid() }, true, -1) { JournalLineIds = new[] { Guid.NewGuid() } },
                new ScheduleMovementLedgerMapping("Opening right-of-use asset", new[] { Guid.NewGuid() }, false, 1),
                new ScheduleMovementLedgerMapping("Right-of-use asset depreciation", new[] { Guid.NewGuid() }, true, 1) { JournalLineIds = new[] { Guid.NewGuid() } }
            }
        };
        var schedule = new LeaseScheduleInput(basis,
            new LeaseLiabilityMovement(100, 0, 0, 0, 0, 10, 0, 90),
            new LeaseRightOfUseMovement(100, 0, 0, 10, 0, 0, 90),
            new[] { new LeaseMaturityBucket("year 1", 10) });
        var draft = new SourceRegisterDraft("IFRS", "ZW", "leases", policyId, start, end, "leases",
            "lease-register", "ledger-reconciliation", JsonSerializer.SerializeToElement(schedule));
        var register = new FrameworkSourceRegister(Guid.NewGuid(), company, draft, "Published",
            Guid.NewGuid(), start, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), end);
        var policy = new FrameworkAccountingPolicyRule(policyId, company, "IFRS", "ZW", "2026", 1,
            "leases", "IFRS 16", start, end, "", "", "", "", "", "", false, null, null, null,
            "Published", Guid.NewGuid(), start, Guid.NewGuid(), start, Guid.NewGuid(), start, start);
        var result = Assert.IsType<LeaseScheduleResult>(
            FrameworkAccountingRuleService.ExecutePublishedRegister(register, policy, company, start, end));
        Assert.True(result.Reconciled);
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingRuleService.ExecutePublishedRegister(register, policy, Guid.NewGuid(), start, end));
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingRuleService.ExecutePublishedRegister(register, policy, company, start, end.AddDays(-1)));
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingRuleService.ExecutePublishedRegister(register with { Status = "Draft" }, policy, company, start, end));
        Assert.Throws<InvalidOperationException>(() =>
            FrameworkAccountingRuleService.ExecutePublishedRegister(register, policy with { RuleId = Guid.NewGuid() }, company, start, end));
    }
}
