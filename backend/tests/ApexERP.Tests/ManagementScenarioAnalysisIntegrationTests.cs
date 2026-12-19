using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Xunit;

namespace ApexERP.Tests;

public sealed class ManagementScenarioAnalysisIntegrationTests
{
    [PostgresFact]
    public async Task Scenario_analysis_uses_company_scoped_trailing_posted_GL_actuals_and_compounds_explicit_assumptions()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var otherCompanyId = Guid.NewGuid();
        var revenueId = Guid.NewGuid();
        var expenseId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Scenario Tenant" });
            seed.Companies.AddRange(
                new Company { Id = companyId, TenantId = tenantId, Name = "Scenario Company", BaseCurrency = "USD", FunctionalCurrency = "USD" },
                new Company { Id = otherCompanyId, TenantId = tenantId, Name = "Other Scenario Company", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = revenueId, CompanyId = companyId, Code = "4000", Name = "Revenue", Type = GlAccountType.Income, Currency = "USD" },
                new GlAccount { Id = expenseId, CompanyId = companyId, Code = "5000", Name = "Operating Expense", Type = GlAccountType.Expense, Currency = "USD" });
            var months = new[] { new DateTime(2026, 10, 15), new DateTime(2026, 12, 15) };
            foreach (var date in months)
            {
                var journal = new JournalEntry
                {
                    CompanyId = companyId, PeriodId = Guid.NewGuid(), EntryNo = $"SCENARIO-{date:yyyyMM}",
                    EntryDate = date, Source = JournalSource.Manual, Status = JournalStatus.Posted
                };
                seed.JournalEntries.Add(journal);
                seed.JournalLines.AddRange(
                    new JournalLine { JournalEntryId = journal.Id, GlAccountId = revenueId, Credit = 1000m, BaseCredit = 1000m, Currency = "USD", ExchangeRate = 1m },
                    new JournalLine { JournalEntryId = journal.Id, GlAccountId = expenseId, Debit = 600m, BaseDebit = 600m, Currency = "USD", ExchangeRate = 1m });
            }
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var service = new ManagementScenarioAnalysisService(context);
        var result = await service.RunAsync(companyId, new ManagementScenarioAnalysisRequest(
            new DateTime(2026, 12, 18), 2,
            new[]
            {
                new ManagementScenarioAssumption("Base", 0m, 0m),
                new ManagementScenarioAssumption("Growth", 10m, 5m)
            }));
        Assert.Equal("USD", result.FunctionalCurrency);
        Assert.Equal(2000m, result.ActualRevenue);
        Assert.Equal(1200m, result.ActualOperatingExpense);
        Assert.Equal(2000m / 3m, result.AverageMonthlyRevenue);
        Assert.Equal(400m, result.AverageMonthlyOperatingExpense);
        Assert.Equal("company-wide", result.ActualsScope);
        var growth = result.Scenarios.Single(x => x.Name == "Growth");
        Assert.Equal(733.33m, growth.Months[0].ProjectedRevenue);
        Assert.Equal(420m, growth.Months[0].ProjectedOperatingExpense);
        Assert.Equal(806.67m, growth.Months[1].ProjectedRevenue);
        Assert.Equal(441m, growth.Months[1].ProjectedOperatingExpense);
        Assert.Equal(679m, growth.TotalProjectedOperatingResult);
        Assert.Equal(growth.TotalProjectedRevenue, growth.AccountProjections
            .Where(x => x.AccountType == GlAccountType.Income.ToString()).Sum(x => x.ProjectedAmount));
        Assert.Equal(growth.TotalProjectedOperatingExpense, growth.AccountProjections
            .Where(x => x.AccountType == GlAccountType.Expense.ToString()).Sum(x => x.ProjectedAmount));
        Assert.Equal(3, result.MonthlyActuals.Count);
        Assert.Equal(new DateTime(2026, 11, 1), result.MonthlyActuals[1].PeriodStart);
        Assert.Equal(0m, result.MonthlyActuals[1].Revenue);
        Assert.Equal(0m, result.MonthlyActuals[1].OperatingExpense);
        Assert.Equal(0m, result.MonthlyActuals[1].OperatingResult);
        await using var otherContext = db.NewContext(otherCompanyId, tenantId: tenantId);
        var otherService = new ManagementScenarioAnalysisService(otherContext);
        await Assert.ThrowsAsync<InvalidOperationException>(() => otherService.RunAsync(otherCompanyId,
            new ManagementScenarioAnalysisRequest(new DateTime(2026, 12, 18), 2,
                new[] { new ManagementScenarioAssumption("Base", 0m, 0m) })));
    }
}
