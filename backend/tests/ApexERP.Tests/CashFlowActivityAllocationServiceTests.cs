using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using Xunit;

namespace ApexERP.Tests;

public sealed class CashFlowActivityAllocationServiceTests
{
    [Fact]
    public void Resolve_AllocatesMixedOperatingAndFinancingCashJournalByCounterpartAmount()
    {
        var result = CashFlowActivityAllocationService.Resolve(
            new[]
            {
                ((CashFlowCategory?)CashFlowCategory.Financing, 90m, 0m),
                ((CashFlowCategory?)CashFlowCategory.Operating, 10m, 0m)
            }, -100m);

        Assert.True(result.IsValid, result.Exception);
        Assert.Equal(-90m, result.Amounts[CashFlowCategory.Financing]);
        Assert.Equal(-10m, result.Amounts[CashFlowCategory.Operating]);
        Assert.Equal(0m, result.Difference);
    }

    [Fact]
    public void Resolve_AllocatesMixedInvestingAndOperatingCashReceipt()
    {
        var result = CashFlowActivityAllocationService.Resolve(
            new[]
            {
                ((CashFlowCategory?)CashFlowCategory.Investing, 0m, 75m),
                ((CashFlowCategory?)CashFlowCategory.Operating, 0m, 25m)
            }, 100m);

        Assert.True(result.IsValid, result.Exception);
        Assert.Equal(75m, result.Amounts[CashFlowCategory.Investing]);
        Assert.Equal(25m, result.Amounts[CashFlowCategory.Operating]);
    }

    [Fact]
    public void Resolve_FailsClosed_WhenAnyCounterpartIsUnclassified()
    {
        var result = CashFlowActivityAllocationService.Resolve(
            new[]
            {
                ((CashFlowCategory?)CashFlowCategory.Operating, 100m, 0m),
                ((CashFlowCategory?)CashFlowCategory.NotApplicable, 0m, 0m)
            }, -100m);

        Assert.False(result.IsValid);
        Assert.Contains("no explicit", result.Exception, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Resolve_FailsClosed_WhenCounterpartAllocationDoesNotMatchCashMovement()
    {
        var result = CashFlowActivityAllocationService.Resolve(
            new[] { ((CashFlowCategory?)CashFlowCategory.Operating, 99m, 0m) }, -100m);

        Assert.False(result.IsValid);
        Assert.Equal(-1m, result.Difference);
    }

    [Fact]
    public void Resolve_UsesSixDecimalLedgerPrecision()
    {
        var result = CashFlowActivityAllocationService.Resolve(
            new[] { ((CashFlowCategory?)CashFlowCategory.Operating, 100m, 0m) }, -100.001m);

        Assert.False(result.IsValid);
        Assert.Equal(0.001m, result.Difference);
    }
}
