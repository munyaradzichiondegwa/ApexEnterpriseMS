using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using Xunit;

namespace ApexERP.Tests;

public sealed class Ifrs18CashFlowCategoryAdjustmentTests
{

    private static Ifrs18ProfitOrLossPresentation SpecialNaturePresentation(
        Guid accountId, DateTime start, DateTime end, params string[] categories)
    {
        var userId = Guid.NewGuid();
        var profile = new Ifrs18BusinessActivityProfileRecord(
            Guid.NewGuid(), true, false,
            "Investment in assets is a main business activity.",
            new[] { "BOARD-POLICY-001" },
            "Customer financing is not a main business activity.",
            new[] { "BUSINESS-MODEL-001" },
            start, end, "Approved", userId, start, Guid.NewGuid(), start);
        var accountLines = categories.Select(category =>
            new Ifrs18AccountPresentationLine(accountId, "6100", "Interest expense", category, 100m)).ToArray();
        return new Ifrs18ProfitOrLossPresentation(
            Guid.NewGuid(), start, end, "USD",
            new[] { new Ifrs18PresentationLine(categories.FirstOrDefault() ?? Ifrs18PresentationCategories.Operating, 100m) },
            accountLines, 100m, 100m, 100m, 100m, 0m, 100m,
            1, 1, Array.Empty<Ifrs18AccountMapping>(), true, "Complete",
            profile, "Approved", "ias7-special-nature-test");
    }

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
    public void Capitalised_interest_paid_is_financing_for_an_entity_without_a_specified_main_business_activity()
    {
        var expenseId = Guid.NewGuid();
        var capitalisedInterestLiabilityId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var expense = new GlAccount
        {
            Id = expenseId, CompanyId = companyId, Code = "6100",
            Name = "Interest expense", Type = GlAccountType.Expense,
            CashFlowCategory = CashFlowCategory.InterestPaid
        };
        var capitalisedInterest = new GlAccount
        {
            Id = capitalisedInterestLiabilityId, CompanyId = companyId, Code = "2150",
            Name = "Capitalised interest payable", Type = GlAccountType.Liability,
            CashFlowCategory = CashFlowCategory.CapitalisedInterestPaid
        };
        var presentation = SpecialNaturePresentation(expenseId,
            new DateTime(2027, 1, 1), new DateTime(2027, 12, 31),
            Ifrs18PresentationCategories.Financing);
        presentation = presentation with
        {
            BusinessActivityProfile = presentation.BusinessActivityProfile! with
            {
                InvestsInAssetsAsMainBusinessActivity = false,
                ProvidesFinancingToCustomersAsMainBusinessActivity = false
            }
        };

        var result = Ias7CashFlowCategoryResolver.Resolve(
            new[] { expense, capitalisedInterest }, new DateTime(2027, 6, 30),
            presentation, requireIfrs18Profile: true);

        Assert.Equal(CashFlowCategory.Financing, result.Categories[capitalisedInterestLiabilityId]);
        Assert.Empty(result.Exceptions);
    }

    [Fact]
    public void Capitalised_interest_paid_follows_the_single_related_ifrs18_interest_expense_category()
    {
        var expenseId = Guid.NewGuid();
        var capitalisedInterestLiabilityId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var expense = new GlAccount
        {
            Id = expenseId, CompanyId = companyId, Code = "6100",
            Name = "Interest expense", Type = GlAccountType.Expense,
            CashFlowCategory = CashFlowCategory.InterestPaid
        };
        var capitalisedInterest = new GlAccount
        {
            Id = capitalisedInterestLiabilityId, CompanyId = companyId, Code = "2150",
            Name = "Capitalised interest payable", Type = GlAccountType.Liability,
            CashFlowCategory = CashFlowCategory.CapitalisedInterestPaid
        };
        var presentation = SpecialNaturePresentation(expenseId,
            new DateTime(2027, 1, 1), new DateTime(2027, 12, 31),
            Ifrs18PresentationCategories.Financing);

        var result = Ias7CashFlowCategoryResolver.Resolve(
            new[] { expense, capitalisedInterest }, new DateTime(2027, 6, 30),
            presentation, requireIfrs18Profile: true);

        Assert.Equal(CashFlowCategory.Financing, result.Categories[capitalisedInterestLiabilityId]);
        Assert.Empty(result.Exceptions);

        var conflictingPolicy = presentation with
        {
            BusinessActivityProfile = presentation.BusinessActivityProfile! with
            {
                InterestPaidCashFlowCategory = Ifrs18PresentationCategories.Operating
            }
        };
        var rejected = Ias7CashFlowCategoryResolver.Resolve(
            new[] { expense, capitalisedInterest }, new DateTime(2027, 6, 30),
            conflictingPolicy, requireIfrs18Profile: true);

        Assert.Equal(CashFlowCategory.NotApplicable, rejected.Categories[capitalisedInterestLiabilityId]);
        Assert.Contains(rejected.Exceptions, x => x.Contains("conflicts", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Ias7_special_nature_requires_presentation_to_cover_the_journal_date()
    {
        var accountId = Guid.NewGuid();
        var account = new GlAccount
        {
            Id = accountId, CompanyId = Guid.NewGuid(), Code = "6100",
            Name = "Interest expense", Type = GlAccountType.Expense,
            CashFlowCategory = CashFlowCategory.InterestPaid
        };
        var presentation = SpecialNaturePresentation(accountId,
            new DateTime(2027, 1, 1), new DateTime(2027, 3, 31),
            Ifrs18PresentationCategories.Operating);

        var result = Ias7CashFlowCategoryResolver.Resolve(
            new[] { account }, new DateTime(2027, 4, 1), presentation);

        Assert.Equal(CashFlowCategory.NotApplicable, result.Categories[accountId]);
        Assert.Contains(result.Exceptions, x => x.Contains("covering the cash-flow date", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Ias7_special_nature_fails_closed_for_overlapping_ifrs18_segments_without_throwing()
    {
        var accountId = Guid.NewGuid();
        var account = new GlAccount
        {
            Id = accountId, CompanyId = Guid.NewGuid(), Code = "6100",
            Name = "Interest expense", Type = GlAccountType.Expense,
            CashFlowCategory = CashFlowCategory.InterestPaid
        };
        var first = SpecialNaturePresentation(accountId,
            new DateTime(2027, 1, 1), new DateTime(2027, 6, 30),
            Ifrs18PresentationCategories.Operating);
        var second = SpecialNaturePresentation(accountId,
            new DateTime(2027, 4, 1), new DateTime(2027, 12, 31),
            Ifrs18PresentationCategories.Financing);
        var presentation = first with
        {
            PeriodStart = new DateTime(2027, 1, 1),
            PeriodEnd = new DateTime(2027, 12, 31),
            Segments = new[] { first, second }
        };

        var result = Ias7CashFlowCategoryResolver.Resolve(
            new[] { account }, new DateTime(2027, 5, 1), presentation);

        Assert.Equal(CashFlowCategory.NotApplicable, result.Categories[accountId]);
        Assert.Contains(result.Exceptions, x => x.Contains("covering the cash-flow date", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Ias7_special_nature_fails_closed_for_duplicate_ifrs18_account_mappings()
    {
        var accountId = Guid.NewGuid();
        var account = new GlAccount
        {
            Id = accountId, CompanyId = Guid.NewGuid(), Code = "6100",
            Name = "Interest expense", Type = GlAccountType.Expense,
            CashFlowCategory = CashFlowCategory.InterestPaid
        };
        var presentation = SpecialNaturePresentation(accountId,
            new DateTime(2027, 1, 1), new DateTime(2027, 12, 31),
            Ifrs18PresentationCategories.Operating, Ifrs18PresentationCategories.Financing);

        var result = Ias7CashFlowCategoryResolver.Resolve(
            new[] { account }, new DateTime(2027, 5, 1), presentation);

        Assert.Equal(CashFlowCategory.NotApplicable, result.Categories[accountId]);
        Assert.Contains(result.Exceptions, x => x.Contains("missing or ambiguous", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Ias7_special_nature_rejects_an_approved_profile_outside_its_effective_dates()
    {
        var accountId = Guid.NewGuid();
        var account = new GlAccount
        {
            Id = accountId, CompanyId = Guid.NewGuid(), Code = "6100",
            Name = "Interest expense", Type = GlAccountType.Expense,
            CashFlowCategory = CashFlowCategory.InterestPaid
        };
        var presentation = SpecialNaturePresentation(accountId,
            new DateTime(2027, 1, 1), new DateTime(2027, 12, 31),
            Ifrs18PresentationCategories.Operating);
        presentation = presentation with
        {
            BusinessActivityProfile = presentation.BusinessActivityProfile! with
            {
                EffectiveTo = new DateTime(2027, 4, 30)
            }
        };

        var result = Ias7CashFlowCategoryResolver.Resolve(
            new[] { account }, new DateTime(2027, 5, 1), presentation);

        Assert.Equal(CashFlowCategory.NotApplicable, result.Categories[accountId]);
        Assert.Contains(result.Exceptions, x => x.Contains("effective", StringComparison.OrdinalIgnoreCase));
    }

}
