using ApexERP.Application.Services;
using Xunit;

namespace ApexERP.Tests;

public sealed class FrameworkCreditLossModelTests
{
    private static CreditLossModelPolicy Policy(string framework, string method) =>
        new(Guid.NewGuid(), framework, method, "approved-policy-1");
    private static CreditLossExposure Exposure(bool objective = false, bool increased = false) =>
        new("AR-1", "USD", 100m, objective, increased, 2m, 12m, 7m, "valuation-1");

    [Fact]
    public void Methods_use_distinct_measurement_bases()
    {
        Assert.Equal(12m, FrameworkCreditLossModel.Calculate(Policy("US_GAAP", "cecl-lifetime"), new[] { Exposure() }).Allowance);
        Assert.Equal(0m, FrameworkCreditLossModel.Calculate(Policy("IFRS_FOR_SME", "objective-evidence-incurred"), new[] { Exposure() }).Allowance);
        Assert.Equal(7m, FrameworkCreditLossModel.Calculate(Policy("IFRS_FOR_SME", "objective-evidence-incurred"), new[] { Exposure(true) }).Allowance);
        Assert.Equal(2m, FrameworkCreditLossModel.Calculate(Policy("IPSAS_ACCRUAL", "ipsas41-general"), new[] { Exposure() }).Allowance);
        Assert.Equal(12m, FrameworkCreditLossModel.Calculate(Policy("IPSAS_ACCRUAL", "ipsas41-general"), new[] { Exposure(false, true) }).Allowance);
    }

    [Fact]
    public void Rejects_cross_framework_and_duplicate_or_unbounded_sources()
    {
        var policy = Policy("US_GAAP", "cecl-lifetime");
        Assert.Throws<InvalidOperationException>(() => FrameworkCreditLossModel.Calculate(policy with { Method = "ipsas41-general" }, new[] { Exposure() }));
        Assert.Throws<InvalidOperationException>(() => FrameworkCreditLossModel.Calculate(policy, new[] { Exposure(), Exposure() }));
        Assert.Throws<InvalidOperationException>(() => FrameworkCreditLossModel.Calculate(policy, new[] { Exposure() with { LifetimeLoss = 101m } }));
        Assert.Throws<InvalidOperationException>(() => FrameworkCreditLossModel.Calculate(policy with { ApprovedPolicyId = Guid.Empty }, new[] { Exposure() }));
    }
}
