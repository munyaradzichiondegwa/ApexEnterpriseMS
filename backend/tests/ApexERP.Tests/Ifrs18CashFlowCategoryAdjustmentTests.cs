using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using Xunit;

namespace ApexERP.Tests;

public sealed class Ifrs18CashFlowCategoryAdjustmentTests
{
    private static Ifrs18ProfitOrLossPresentation Segment(
        Guid accountId, DateTime start, DateTime end, string category)
    {
        var line = new Ifrs18AccountPresentationLine(accountId, "4100", "P&L account", category, 100m);
        return new Ifrs18ProfitOrLossPresentation(
            Guid.NewGuid(), start, end, "USD",
            new[] { new Ifrs18PresentationLine(category, 100m) },
            new[] { line }, 100m, 100m, 100m, 100m, 0m, 100m,
            1, 1, Array.Empty<Ifrs18AccountMapping>(), true, "Complete",
            null, "NotRequired", "source-fingerprint");
    }

    [Fact]
    public void Account_category_is_resolved_using_the_effective_segment_for_the_journal_date()
    {
        var accountId = Guid.NewGuid();
        var first = Segment(accountId, new DateTime(2027, 1, 1), new DateTime(2027, 3, 31),
            Ifrs18PresentationCategories.Operating);
        var second = Segment(accountId, new DateTime(2027, 4, 1), new DateTime(2027, 12, 31),
            Ifrs18PresentationCategories.Financing);
        var presentation = first with
        {
            PeriodEnd = new DateTime(2027, 12, 31),
            Segments = new[] { first, second }
        };

        Assert.Equal(Ifrs18PresentationCategories.Operating,
            CashFlowStatementService.ResolveIfrs18AccountCategory(
                presentation, accountId, new DateTime(2027, 2, 15)));
        Assert.Equal(Ifrs18PresentationCategories.Financing,
            CashFlowStatementService.ResolveIfrs18AccountCategory(
                presentation, accountId, new DateTime(2027, 8, 15)));
        Assert.Null(CashFlowStatementService.ResolveIfrs18AccountCategory(
            presentation, accountId, new DateTime(2026, 12, 31)));
    }

    [Fact]
    public void Indirect_method_adjusts_pnl_when_ifrs18_category_and_ias7_cash_activity_differ()
    {
        var adjustment = CashFlowStatementService.CalculateIfrs18CashFlowPnlAdjustment(
            new[]
            {
                ((string?)Ifrs18PresentationCategories.Operating, CashFlowCategory.Financing, 10m, 0m),
                ((string?)Ifrs18PresentationCategories.Financing, CashFlowCategory.Operating, 0m, 20m),
                ((string?)Ifrs18PresentationCategories.Operating, CashFlowCategory.Operating, 5m, 0m),
                ((string?)Ifrs18PresentationCategories.IncomeTax, CashFlowCategory.Operating, 7m, 0m)
            });

        Assert.Equal(30m, adjustment);
    }

    [Fact]
    public void Income_tax_expense_is_added_back_only_when_its_cash_flow_is_operating()
    {
        var adjustment = CashFlowStatementService.CalculateIfrs18OperatingTaxExpenseAddBack(
            new[]
            {
                ((string?)Ifrs18PresentationCategories.IncomeTax, CashFlowCategory.Operating, 20m, 0m),
                ((string?)Ifrs18PresentationCategories.IncomeTax, CashFlowCategory.Operating, 0m, 5m),
                ((string?)Ifrs18PresentationCategories.IncomeTax, CashFlowCategory.Financing, 10m, 0m),
                ((string?)Ifrs18PresentationCategories.Operating, CashFlowCategory.Operating, 50m, 0m)
            });

        Assert.Equal(15m, adjustment);
    }
}
