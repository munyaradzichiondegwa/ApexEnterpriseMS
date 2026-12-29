using ApexERP.Application.Services;
using Xunit;

namespace ApexERP.Tests;

public class RealisedFxSettlementTests
{
    [Theory]
    [InlineData(true, 120, 20)]
    [InlineData(false, 120, -20)]
    [InlineData(true, 80, -20)]
    [InlineData(false, 80, 20)]
    public void GainSignDependsOnMonetaryItem(bool receivable, int cash, int gain)
    {
        var result = RealisedFxSettlement.Calculate(100, 100, 100, cash / 100m, receivable);
        Assert.Equal((decimal)gain, result.Gain);
        Assert.Equal(100m, result.CarryingReleased);
    }

    [Fact]
    public void PartialAndFinalSettlementReleaseExactCarryingIncludingRevaluation()
    {
        var first = RealisedFxSettlement.Calculate(3, 1.000001m, 1, 0.5m, true);
        var last = RealisedFxSettlement.Calculate(2, 1.000001m - first.CarryingReleased, 2, 0.5m, true);
        Assert.Equal(1.000001m, first.CarryingReleased + last.CarryingReleased);
        Assert.Equal(0.499999m, first.Gain + last.Gain);
    }

    [Fact]
    public void RejectsOverAllocationAndInvalidRate()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => RealisedFxSettlement.Calculate(10, 12, 11, 1, true));
        Assert.Throws<ArgumentOutOfRangeException>(() => RealisedFxSettlement.Calculate(10, 12, 1, 0, false));
        Assert.Throws<ArgumentException>(() => RealisedFxSettlement.Calculate(10, 12.0000001m, 1, 1, true));
    }

    [Fact]
    public void Original_source_carrying_rejects_even_a_one_cent_mismatch_at_six_decimal_precision()
    {
        FxSettlementPosting.ValidateOriginalSourceCarrying(100m, 1m, 100m, "INV-STRICT-001");
        Assert.Throws<InvalidOperationException>(() =>
            FxSettlementPosting.ValidateOriginalSourceCarrying(100m, 1m, 100.01m, "INV-STRICT-001"));
        Assert.Throws<InvalidOperationException>(() =>
            FxSettlementPosting.ValidateOriginalSourceCarrying(100m, 1m, 100.000001m, "INV-STRICT-001"));
    }

}
