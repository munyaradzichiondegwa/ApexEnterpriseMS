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


    [Fact]
    public void Cash_flow_classification_requires_one_explicit_counterpart_category()
    {
        Assert.Null(GroupCashFlowStatementService.ResolveCashCategory(Array.Empty<CashFlowCategory>()));
        Assert.Equal(CashFlowCategory.Operating, GroupCashFlowStatementService.ResolveCashCategory(
            new[] { CashFlowCategory.Operating, CashFlowCategory.Operating }));
        Assert.Null(GroupCashFlowStatementService.ResolveCashCategory(
            new[] { CashFlowCategory.Investing, CashFlowCategory.NotApplicable }));
        Assert.Null(GroupCashFlowStatementService.ResolveCashCategory(
            new[] { CashFlowCategory.Operating, CashFlowCategory.Financing }));
        Assert.Equal(CashFlowCategory.Financing, GroupCashFlowStatementService.ResolveCashCategory(
            new[] { CashFlowCategory.Financing }));
    }

    [Fact]
    public void Non_cash_disclosure_accepts_investing_and_financing_but_rejects_operating_or_unclassified_legs()
    {
        Assert.True(GroupCashFlowStatementService.AreNonCashDisclosureCategoriesClassifiable(
            new[] { CashFlowCategory.Investing }));
        Assert.True(GroupCashFlowStatementService.AreNonCashDisclosureCategoriesClassifiable(
            new[] { CashFlowCategory.Financing }));
        Assert.True(GroupCashFlowStatementService.AreNonCashDisclosureCategoriesClassifiable(
            new[] { CashFlowCategory.Investing, CashFlowCategory.Financing }));
        Assert.False(GroupCashFlowStatementService.AreNonCashDisclosureCategoriesClassifiable(
            new[] { CashFlowCategory.Operating }));
        Assert.False(GroupCashFlowStatementService.AreNonCashDisclosureCategoriesClassifiable(
            new[] { CashFlowCategory.Investing, CashFlowCategory.NotApplicable }));
        Assert.False(GroupCashFlowStatementService.AreNonCashDisclosureCategoriesClassifiable(
            Array.Empty<CashFlowCategory>()));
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
