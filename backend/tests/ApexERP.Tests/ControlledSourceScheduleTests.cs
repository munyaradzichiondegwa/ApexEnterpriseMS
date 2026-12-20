using ApexERP.Application.Services;
using Xunit;

namespace ApexERP.Tests;

public sealed class ControlledSourceScheduleTests
{
    [Fact]
    public void Requires_matching_company_policy_period_and_separate_approver()
    {
        var company = Guid.NewGuid();
        var policy = Guid.NewGuid();
        var start = new DateTime(2026, 1, 1);
        var end = new DateTime(2026, 12, 31);
        var register = new ControlledScheduleRegister<int>(company, policy, start, end,
            "Published", Guid.NewGuid(), Guid.NewGuid(), "source-1", "ledger-1", 42);
        int Run(ControlledScheduleRegister<int> r) =>
            ControlledSourceSchedule.Execute(r, company, policy, start, end, x => x);
        Assert.Equal(42, Run(register));
        Assert.Throws<InvalidOperationException>(() => Run(register with { CompanyId = Guid.NewGuid() }));
        Assert.Throws<InvalidOperationException>(() => Run(register with { PolicyId = Guid.NewGuid() }));
        Assert.Throws<InvalidOperationException>(() => Run(register with { PeriodEnd = end.AddDays(-1) }));
        Assert.Throws<InvalidOperationException>(() => Run(register with { ApprovedBy = register.PreparedBy }));
        Assert.Throws<InvalidOperationException>(() => Run(register with { LedgerReconciliationReference = "" }));
        Assert.Throws<InvalidOperationException>(() => Run(register with { Status = "Draft" }));
    }
}
