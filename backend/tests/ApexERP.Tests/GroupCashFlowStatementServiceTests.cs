using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using Xunit;

namespace ApexERP.Tests;

public sealed class GroupCashFlowStatementServiceTests
{
    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public void Intercompany_cash_journal_pair_must_match_transaction_from_and_to_companies(
        bool firstMatches, bool secondMatches, bool expected)
    {
        var fromCompany = Guid.NewGuid();
        var toCompany = Guid.NewGuid();
        var actualFirst = firstMatches ? fromCompany : Guid.NewGuid();
        var actualSecond = secondMatches ? toCompany : Guid.NewGuid();
        var method = typeof(GroupCashFlowStatementService).GetMethod(
            "JournalPairMatchesCounterparties",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(method);

        var result = Assert.IsType<bool>(method!.Invoke(null,
            new object[] { actualFirst, actualSecond, fromCompany, toCompany }));
        Assert.Equal(expected, result);
    }
    [Fact]
    public void Same_company_is_not_a_valid_intercompany_counterparty_pair()
    {
        var company = Guid.NewGuid();
        var method = typeof(GroupCashFlowStatementService).GetMethod(
            "JournalPairMatchesCounterparties",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(method);
        var result = Assert.IsType<bool>(method!.Invoke(null,
            new object[] { company, company, company, company }));
        Assert.False(result);
    }


    [Theory]
    [InlineData(new CashFlowCategory[] { }, null)]
    [InlineData(new[] { CashFlowCategory.Operating, CashFlowCategory.Operating }, CashFlowCategory.Operating)]
    [InlineData(new[] { CashFlowCategory.Investing, CashFlowCategory.NotApplicable }, null)]
    [InlineData(new[] { CashFlowCategory.Operating, CashFlowCategory.Financing }, null)]
    [InlineData(new[] { CashFlowCategory.Financing }, CashFlowCategory.Financing)]
    public void Cash_flow_classification_requires_one_explicit_counterpart_category(
        CashFlowCategory[] categories, CashFlowCategory? expected)
    {
        var method = typeof(GroupCashFlowStatementService).GetMethod(
            "ResolveCashCategory", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(method);
        var actual = method!.Invoke(null, new object[] { categories });
        Assert.Equal(expected, actual is null ? null : (CashFlowCategory?)actual);
    }

    [Theory]
    [InlineData(CashFlowCategory.Investing, true)]
    [InlineData(CashFlowCategory.Financing, true)]
    [InlineData(CashFlowCategory.Operating, false)]
    [InlineData(CashFlowCategory.NotApplicable, false)]
    public void Non_cash_group_disclosure_requires_investing_or_financing_classification(
        CashFlowCategory category, bool expected)
    {
        Assert.Equal(expected,
            GroupCashFlowStatementService.IsNonCashDisclosureClassifiable(category));
    }

    [Fact]
    public void Non_cash_group_disclosure_rejects_missing_classification()
    {
        Assert.False(GroupCashFlowStatementService.IsNonCashDisclosureClassifiable(null));
    }

    [Fact]
    public void Group_non_cash_investing_and_financing_amount_is_not_double_counted()
    {
        var amount = GroupCashFlowStatementService.CalculateNonCashInvestingFinancingAmount(
            new[]
            {
                ((CashFlowCategory?)CashFlowCategory.Investing, 100m, 0m),
                ((CashFlowCategory?)CashFlowCategory.Financing, 0m, 100m),
                ((CashFlowCategory?)CashFlowCategory.Operating, 50m, 50m)
            });

        Assert.Equal(100m, amount);
    }

    [Fact]
    public void Group_non_cash_amount_excludes_operating_only_movements()
    {
        var amount = GroupCashFlowStatementService.CalculateNonCashInvestingFinancingAmount(
            new[]
            {
                ((CashFlowCategory?)CashFlowCategory.Operating, 80m, 80m)
            });

        Assert.Equal(0m, amount);
    }
}
