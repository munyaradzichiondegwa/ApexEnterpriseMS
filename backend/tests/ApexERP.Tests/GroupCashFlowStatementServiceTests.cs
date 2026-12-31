using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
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

    [Theory]
    [InlineData(GlAccountType.Asset, CashFlowCategory.NotApplicable, true)]
    [InlineData(GlAccountType.Liability, CashFlowCategory.NotApplicable, true)]
    [InlineData(GlAccountType.Equity, CashFlowCategory.NotApplicable, true)]
    [InlineData(GlAccountType.Expense, CashFlowCategory.NotApplicable, false)]
    [InlineData(GlAccountType.Asset, CashFlowCategory.Operating, false)]
    [InlineData(GlAccountType.Asset, CashFlowCategory.Investing, false)]
    public void Group_non_cash_balance_sheet_movements_require_classification(
        GlAccountType accountType, CashFlowCategory category, bool expected)
    {
        Assert.Equal(expected,
            GroupCashFlowStatementService.IsUnclassifiedNonCashBalanceSheetMovement(accountType, category));
    }
    [Fact]
    public void Group_cash_flow_counts_depreciation_reversals_only_when_exact_and_unique()
    {
        var companyId = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid();
        var expenseAccountId = Guid.NewGuid();
        var original = new JournalEntry
        {
            Id = Guid.NewGuid(), CompanyId = companyId, Source = JournalSource.Assets,
            Reference = "DEP-001", EntryDate = new DateTime(2026, 3, 31),
            Status = JournalStatus.Reversed,
            Lines = new List<JournalLine>
            {
                new() { GlAccountId = expenseAccountId, Debit = 100m, BaseDebit = 100m, Currency = "USD", ExchangeRate = 1m },
                new() { GlAccountId = assetAccountId, Credit = 100m, BaseCredit = 100m, Currency = "USD", ExchangeRate = 1m }
            }
        };
        var reversal = new JournalEntry
        {
            Id = Guid.NewGuid(), CompanyId = companyId, Source = JournalSource.Assets,
            Reference = "DEP-001", EntryDate = new DateTime(2026, 4, 10),
            Status = JournalStatus.Posted, ReversalOfId = original.Id,
            Lines = original.Lines.Select(line => new JournalLine
            {
                GlAccountId = line.GlAccountId, Debit = line.Credit, Credit = line.Debit,
                BaseDebit = line.BaseCredit, BaseCredit = line.BaseDebit,
                Currency = line.Currency, ExchangeRate = line.ExchangeRate
            }).ToList()
        };

        var valid = GroupCashFlowStatementService.ResolveKnownDepreciationJournalIds(
            new[] { original, reversal }, new[] { original.Id },
            new DateTime(2026, 4, 1), new DateTime(2026, 5, 1));
        Assert.Contains(original.Id, valid);
        Assert.Contains(reversal.Id, valid);

        reversal.Lines.First().BaseCredit = 99m;
        var forged = GroupCashFlowStatementService.ResolveKnownDepreciationJournalIds(
            new[] { original, reversal }, new[] { original.Id },
            new DateTime(2026, 4, 1), new DateTime(2026, 5, 1));
        Assert.Empty(forged);
    }

    [Fact]
    public void Group_cash_flow_does_not_ignore_draft_reversal_siblings_on_posted_depreciation()
    {
        var companyId = Guid.NewGuid();
        var source = new JournalEntry
        {
            Id = Guid.NewGuid(), CompanyId = companyId, Source = JournalSource.Assets,
            Reference = "DEP-002", EntryDate = new DateTime(2026, 3, 31),
            Status = JournalStatus.Posted
        };
        var draftReversal = new JournalEntry
        {
            Id = Guid.NewGuid(), CompanyId = companyId, Source = JournalSource.Assets,
            Reference = "DEP-002", EntryDate = new DateTime(2026, 4, 2),
            Status = JournalStatus.Draft, ReversalOfId = source.Id
        };

        var known = GroupCashFlowStatementService.ResolveKnownDepreciationJournalIds(
            new[] { source, draftReversal }, new[] { source.Id },
            new DateTime(2026, 4, 1), new DateTime(2026, 5, 1));

        Assert.Empty(known);
    }


    [Theory]
    [InlineData(GlAccountType.Asset, CashFlowCategory.CashAndCashEquivalents, true)]
    [InlineData(GlAccountType.Asset, CashFlowCategory.NotApplicable, false)]
    [InlineData(GlAccountType.Asset, CashFlowCategory.Operating, false)]
    [InlineData(GlAccountType.Liability, CashFlowCategory.CashAndCashEquivalents, false)]
    public void Ias7_cash_equivalent_population_requires_asset_and_explicit_classification(
        GlAccountType accountType, CashFlowCategory category, bool expected)
    {
        var account = new GlAccount
        {
            Type = accountType,
            IsBankAccount = true,
            CashFlowCategory = category
        };
        Assert.Equal(expected, Ias7CashFlowCategoryResolver.IsCashAndCashEquivalentAccount(account));
    }

    [Theory]
    [InlineData(true, GlAccountType.Asset, CashFlowCategory.NotApplicable, true)]
    [InlineData(false, GlAccountType.Asset, CashFlowCategory.CashAndCashEquivalents, false)]
    [InlineData(false, GlAccountType.Liability, CashFlowCategory.CashAndCashEquivalents, true)]
    [InlineData(true, GlAccountType.Liability, CashFlowCategory.CashAndCashEquivalents, true)]
    [InlineData(true, GlAccountType.Asset, CashFlowCategory.Operating, true)]
    [InlineData(false, GlAccountType.Asset, CashFlowCategory.Operating, false)]
    public void Entity_and_group_cash_reports_share_invalid_cash_classification_detection(
        bool isBankAccount, GlAccountType accountType, CashFlowCategory category, bool expected)
    {
        var account = new GlAccount
        {
            IsBankAccount = isBankAccount,
            Type = accountType,
            CashFlowCategory = category
        };
        Assert.Equal(expected,
            Ias7CashFlowCategoryResolver.IsInvalidCashAndCashEquivalentAccount(account));
    }
}
