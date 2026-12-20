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
    public void IFRS_9_general_and_simplified_approaches_use_their_distinct_expected_loss_horizons()
    {
        var exposure = Exposure();
        Assert.Equal(2m, FrameworkCreditLossModel.Calculate(
            Policy("IFRS", "ifrs9-general"), new[] { exposure }).Allowance);
        Assert.Equal(12m, FrameworkCreditLossModel.Calculate(
            Policy("IFRS", "ifrs9-general"), new[] { exposure with { SignificantCreditRiskIncrease = true } }).Allowance);
        Assert.Equal(12m, FrameworkCreditLossModel.Calculate(
            Policy("IFRS", "ifrs9-simplified-lifetime"), new[] { exposure }).Allowance);
        Assert.Equal("ifrs9-general", FrameworkCreditLossModel.MethodFor("IFRS"));
        Assert.Equal("ifrs9-general", FrameworkCreditLossModel.MethodFor("IFRS", "ifrs9.credit-loss.general"));
        Assert.Equal("ifrs9-simplified-lifetime", FrameworkCreditLossModel.MethodFor("IFRS", "ifrs9.credit-loss.simplified-lifetime"));
        Assert.Equal("IFRS", FrameworkCreditLossModel.FrameworkForMethod("ifrs9-simplified-lifetime"));
        Assert.True(FrameworkCreditLossModel.IsSupported("IFRS", "financial-instruments", "ifrs9.credit-loss.general"));
        Assert.True(FrameworkCreditLossModel.IsSupported("IFRS", "financial-instruments", "ifrs9.credit-loss.simplified-lifetime"));
        Assert.True(FrameworkCreditLossModel.IsSupported("IFRS", "financial-instruments",
            "ifrs.financial-instruments.ifrs9-ecl-provision-matrix"));
        Assert.Equal("ifrs9-simplified-lifetime", FrameworkCreditLossModel.MethodFor("IFRS",
            "ifrs.financial-instruments.ifrs9-ecl-provision-matrix"));
        Assert.True(FrameworkAccountingRuleService.IsCreditLossPolicyMethodConsistent(
            "IFRS", "financial-instruments", "ifrs.financial-instruments.ifrs9-ecl-provision-matrix",
            "ifrs9-simplified-lifetime"));
        Assert.False(FrameworkAccountingRuleService.IsCreditLossPolicyMethodConsistent(
            "IFRS", "financial-instruments", "ifrs.financial-instruments.ifrs9-ecl-provision-matrix",
            "ifrs9-general"));
        Assert.False(FrameworkAccountingRuleService.IsCreditLossPolicyMethodConsistent(
            "US_GAAP", "financial-instruments", "us-gaap.credit-loss.cecl-lifetime",
            "ifrs9-simplified-lifetime"));
        Assert.True(FrameworkSourceScheduleEngine.IsSupported("IFRS", "financial-instruments",
            "ifrs.financial-instruments.ifrs9-ecl-provision-matrix"));
        Assert.True(FrameworkSourceScheduleEngine.IsEclProvisionMatrixSupported("IFRS", "financial-instruments",
            "ifrs.financial-instruments.ifrs9-ecl-provision-matrix"));
        Assert.False(FrameworkSourceScheduleEngine.IsEclProvisionMatrixSupported("IFRS", "financial-instruments",
            "ifrs9.credit-loss.general"));
        Assert.False(FrameworkSourceScheduleEngine.IsEclProvisionMatrixSupported("US_GAAP", "financial-instruments",
            "us-gaap.credit-loss.cecl-lifetime"));
    }

    [Fact]
    public void Allowance_rollforward_derives_impairment_charge_and_rejects_unreconciled_or_unsupported_evidence()
    {
        var measured = FrameworkCreditLossModel.Calculate(Policy("US_GAAP", "cecl-lifetime"),
            new[] { Exposure() });
        var rollForward = new CreditLossAllowanceRollForward(5m, 1m, 2m, 0.5m, 12m, "ECL-WP-2026");
        var result = FrameworkCreditLossModel.ReconcileAllowanceRollForward(
            rollForward, measured.Allowance, new[] { "ECL-WP-2026" });

        Assert.Equal(5m, result.OpeningAllowance);
        Assert.Equal(5.5m, result.ImpairmentCharge);
        Assert.Equal(1m, result.WriteOffs);
        Assert.Equal(2m, result.Recoveries);
        Assert.Equal(0.5m, result.ForeignExchangeMovement);
        Assert.Equal(12m, result.CalculatedClosingAllowance);
        Assert.Equal(0m, result.ClosingAllowanceDifference);

        Assert.Throws<InvalidOperationException>(() => FrameworkCreditLossModel.ReconcileAllowanceRollForward(
            rollForward with { ClosingAllowanceReported = 11m }, measured.Allowance, new[] { "ECL-WP-2026" }));
        Assert.Throws<InvalidOperationException>(() => FrameworkCreditLossModel.ReconcileAllowanceRollForward(
            rollForward, measured.Allowance, new[] { "different-source" }));
        Assert.Throws<InvalidOperationException>(() => FrameworkCreditLossModel.ReconcileAllowanceRollForward(
            rollForward with { WriteOffs = -1m }, measured.Allowance, new[] { "ECL-WP-2026" }));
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
