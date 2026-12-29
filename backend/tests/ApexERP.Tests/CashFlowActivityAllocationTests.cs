using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using Xunit;

namespace ApexERP.Tests;

public sealed class CashFlowActivityAllocationTests
{
    [Fact]
    public void Mixed_activity_journal_is_allocated_to_each_exact_activity()
    {
        var result = CashFlowActivityAllocationService.Resolve(
            new[]
            {
                ((CashFlowCategory?)CashFlowCategory.Operating, 10m, 0m),
                ((CashFlowCategory?)CashFlowCategory.Financing, 90m, 0m)
            },
            -100m);

        Assert.True(result.IsValid);
        Assert.Equal(0m, result.Difference);
        Assert.Equal(-10m, result.Amounts[CashFlowCategory.Operating]);
        Assert.Equal(-90m, result.Amounts[CashFlowCategory.Financing]);
        Assert.Equal(-100m, result.Amounts.Values.Sum());
    }

    [Fact]
    public void Mixed_activity_journal_supports_investing_receipts_and_operating_receipts()
    {
        var result = CashFlowActivityAllocationService.Resolve(
            new[]
            {
                ((CashFlowCategory?)CashFlowCategory.Operating, 0m, 40m),
                ((CashFlowCategory?)CashFlowCategory.Investing, 0m, 60m)
            },
            100m);

        Assert.True(result.IsValid);
        Assert.Equal(40m, result.Amounts[CashFlowCategory.Operating]);
        Assert.Equal(60m, result.Amounts[CashFlowCategory.Investing]);
    }

    [Fact]
    public void Mixed_activity_journal_fails_closed_when_classified_legs_do_not_tie_to_cash()
    {
        var result = CashFlowActivityAllocationService.Resolve(
            new[]
            {
                ((CashFlowCategory?)CashFlowCategory.Operating, 10m, 0m),
                ((CashFlowCategory?)CashFlowCategory.Financing, 80m, 0m)
            },
            -100m);

        Assert.False(result.IsValid);
        Assert.Equal(-10m, result.Difference);
        Assert.NotNull(result.Exception);
    }

    [Fact]
    public void Mixed_activity_journal_fails_closed_when_any_counterpart_is_unclassified()
    {
        var result = CashFlowActivityAllocationService.Resolve(
            new[]
            {
                ((CashFlowCategory?)CashFlowCategory.Investing, 75m, 0m),
                ((CashFlowCategory?)CashFlowCategory.NotApplicable, 25m, 0m)
            },
            -100m);

        Assert.False(result.IsValid);
        Assert.NotNull(result.Exception);
    }
}
