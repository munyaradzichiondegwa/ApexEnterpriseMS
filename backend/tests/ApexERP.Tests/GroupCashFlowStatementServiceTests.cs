using ApexERP.Application.Services;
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

}
