using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using Xunit;

namespace ApexERP.Tests;

public sealed class PeriodisedGrantBudgetReportingIntegrationTests
{
    [PostgresFact]
    public async Task Grant_budget_report_matches_monthly_budget_to_posted_grant_tagged_actuals_in_selected_period()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var donorId = Guid.NewGuid();
        var grantId = Guid.NewGuid();
        var expenseId = Guid.NewGuid();
        var febPeriodId = Guid.NewGuid();
        var marPeriodId = Guid.NewGuid();
        var aprPeriodId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Periodised grant reporting company",
                BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true
            });
            seed.Customers.Add(new Customer
            {
                Id = donorId, CompanyId = companyId, Code = "DONOR-01",
                Name = "Periodised reporting donor", Currency = "USD", IsActive = true
            });
            seed.Grants.Add(new Grant
            {
                Id = grantId, CompanyId = companyId, GrantNo = "GRANT-2026-01",
                Title = "Periodised grant", DonorCustomerId = donorId,
                AwardAmount = 10000m, Currency = "USD",
                StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 12, 31),
                IndirectCostRatePct = 0m, RestrictionsJson = "{}", EnforceRestriction = true,
                Status = GrantStatus.Active
            });
            seed.GlAccounts.Add(new GlAccount
            {
                Id = expenseId, CompanyId = companyId, Code = "6100",
                Name = "Grant programme expenditure", Type = GlAccountType.Expense,
                Currency = "USD", IsActive = true
            });
            seed.AccountingPeriods.AddRange(
                new AccountingPeriod { Id = febPeriodId, CompanyId = companyId, Year = 2026, PeriodNo = 2, StartDate = new DateTime(2026, 2, 1), EndDate = new DateTime(2026, 2, 28) },
                new AccountingPeriod { Id = marPeriodId, CompanyId = companyId, Year = 2026, PeriodNo = 3, StartDate = new DateTime(2026, 3, 1), EndDate = new DateTime(2026, 3, 31) },
                new AccountingPeriod { Id = aprPeriodId, CompanyId = companyId, Year = 2026, PeriodNo = 4, StartDate = new DateTime(2026, 4, 1), EndDate = new DateTime(2026, 4, 30) });
            seed.GrantBudgetLines.AddRange(
                new GrantBudgetLine { Id = Guid.NewGuid(), GrantId = grantId, GlAccountId = expenseId, PeriodYear = 2026, PeriodMonth = 2, BudgetAmount = 100m },
                new GrantBudgetLine { Id = Guid.NewGuid(), GrantId = grantId, GlAccountId = expenseId, PeriodYear = 2026, PeriodMonth = 3, BudgetAmount = 200m },
                new GrantBudgetLine { Id = Guid.NewGuid(), GrantId = grantId, GlAccountId = expenseId, PeriodYear = 2026, PeriodMonth = 4, BudgetAmount = 300m });

            var feb = new JournalEntry
            {
                CompanyId = companyId, PeriodId = febPeriodId, EntryNo = "GRANT-FEB",
                EntryDate = new DateTime(2026, 2, 15), Source = JournalSource.Manual, Status = JournalStatus.Posted
            };
            var mar = new JournalEntry
            {
                CompanyId = companyId, PeriodId = marPeriodId, EntryNo = "GRANT-MAR",
                EntryDate = new DateTime(2026, 3, 31, 23, 59, 0), Source = JournalSource.Manual, Status = JournalStatus.Posted
            };
            var apr = new JournalEntry
            {
                CompanyId = companyId, PeriodId = aprPeriodId, EntryNo = "GRANT-APR",
                EntryDate = new DateTime(2026, 4, 1), Source = JournalSource.Manual, Status = JournalStatus.Posted
            };
            seed.JournalEntries.AddRange(feb, mar, apr);
            seed.JournalLines.AddRange(
                new JournalLine { JournalEntryId = feb.Id, GlAccountId = expenseId, Debit = 80m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 80m, GrantId = grantId },
                new JournalLine { JournalEntryId = mar.Id, GlAccountId = expenseId, Debit = 250m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 250m, GrantId = grantId },
                new JournalLine { JournalEntryId = apr.Id, GlAccountId = expenseId, Debit = 400m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 400m, GrantId = grantId });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId);
        var service = new BudgetPerformanceReportingService(
            context, null!, null!, null!);
        var report = await service.GetGrantPeriodAsync(
            companyId, grantId, new DateTime(2026, 2, 1), new DateTime(2026, 3, 31));

        Assert.Equal("grant", report.Scope);
        Assert.Equal(new DateTime(2026, 2, 1), report.PeriodStart);
        Assert.Equal(new DateTime(2026, 3, 31), report.PeriodEnd);
        Assert.True(report.Comparable);
        var line = Assert.Single(report.Lines);
        Assert.Equal("6100", line.AccountCode);
        Assert.Equal(300m, line.Budget);
        Assert.Equal(330m, line.Actual);
        Assert.Equal(-30m, line.Variance);
        Assert.True(line.OverBudget);
        Assert.Equal(300m, report.TotalBudget);
        Assert.Equal(330m, report.TotalActual);
        Assert.Equal(-30m, report.TotalVariance);
    }

    [PostgresFact]
    public async Task Grant_period_report_does_not_prorate_annual_budget_into_partial_year()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var donorId = Guid.NewGuid();
        var grantId = Guid.NewGuid();
        var expenseId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Annual grant budget reporting company",
                BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true
            });
            seed.Customers.Add(new Customer
            {
                Id = donorId, CompanyId = companyId, Code = "DONOR-02",
                Name = "Annual budget donor", Currency = "USD", IsActive = true
            });
            seed.Grants.Add(new Grant
            {
                Id = grantId, CompanyId = companyId, GrantNo = "GRANT-ANNUAL",
                Title = "Annual grant", DonorCustomerId = donorId,
                AwardAmount = 5000m, Currency = "USD",
                StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 12, 31),
                IndirectCostRatePct = 0m, RestrictionsJson = "{}", EnforceRestriction = true,
                Status = GrantStatus.Active
            });
            seed.GlAccounts.Add(new GlAccount
            {
                Id = expenseId, CompanyId = companyId, Code = "6200",
                Name = "Annual programme expenditure", Type = GlAccountType.Expense,
                Currency = "USD", IsActive = true
            });
            seed.GrantBudgetLines.Add(new GrantBudgetLine
            {
                Id = Guid.NewGuid(), GrantId = grantId, GlAccountId = expenseId,
                PeriodYear = 2026, PeriodMonth = null, BudgetAmount = 1200m
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId);
        var service = new BudgetPerformanceReportingService(context, null!, null!, null!);
        var report = await service.GetGrantPeriodAsync(
            companyId, grantId, new DateTime(2026, 1, 1), new DateTime(2026, 3, 31));

        Assert.False(report.Comparable);
        Assert.Equal(0m, report.TotalBudget);
        var excluded = Assert.Single(report.Lines);
        Assert.Equal("6200", excluded.AccountCode);
        Assert.Equal(0m, excluded.Budget);
        Assert.Contains("cannot be prorated", report.BasisNote, StringComparison.OrdinalIgnoreCase);
    }
}
