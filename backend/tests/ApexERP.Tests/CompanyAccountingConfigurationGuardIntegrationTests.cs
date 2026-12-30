using ApexERP.Application.Services;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class CompanyAccountingConfigurationGuardIntegrationTests
{
    [PostgresFact]
    public async Task Functional_currency_change_is_blocked_by_currency_denominated_control_register_without_journals()
    {
        await using var db = await TestDb.CreateAsync();
        var configuredCompanyId = Guid.NewGuid();
        var emptyCompanyId = Guid.NewGuid();
        var budgetedProjectCompanyId = Guid.NewGuid();
        var zeroBudgetProjectCompanyId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.AddRange(
                new Company
                {
                    Id = configuredCompanyId,
                    Name = "Materiality register company",
                    FunctionalCurrency = "USD",
                    BaseCurrency = "USD",
                    IsActive = true
                },
                new Company
                {
                    Id = emptyCompanyId,
                    Name = "Empty currency company",
                    FunctionalCurrency = "USD",
                    BaseCurrency = "USD",
                    IsActive = true
                },
                new Company
                {
                    Id = budgetedProjectCompanyId,
                    Name = "Budgeted project company",
                    FunctionalCurrency = "USD",
                    BaseCurrency = "USD",
                    IsActive = true
                },
                new Company
                {
                    Id = zeroBudgetProjectCompanyId,
                    Name = "Zero-budget project company",
                    FunctionalCurrency = "USD",
                    BaseCurrency = "USD",
                    IsActive = true
                });
            seed.MaterialityConfigurations.Add(new MaterialityConfiguration
            {
                CompanyId = configuredCompanyId,
                Version = 1,
                Currency = "USD",
                MediumThreshold = 1000m,
                HighThreshold = 10000m,
                CriticalThreshold = 100000m,
                EffectiveFrom = new DateTime(2026, 1, 1),
                IsActive = true
            });
            seed.Projects.AddRange(
                new Project
                {
                    CompanyId = budgetedProjectCompanyId, ProjectNo = "CFG-BUDGETED",
                    Name = "Budgeted project", StartDate = new DateTime(2026, 1, 1),
                    Budget = 1000m, Status = ProjectStatus.Active
                },
                new Project
                {
                    CompanyId = zeroBudgetProjectCompanyId, ProjectNo = "CFG-ZERO",
                    Name = "Zero-budget project", StartDate = new DateTime(2026, 1, 1),
                    Budget = 0m, Status = ProjectStatus.Active
                });

            await seed.SaveChangesAsync();
        }

        await using var verify = db.NewContext(null);
        Assert.Empty(await verify.JournalEntries.IgnoreQueryFilters()
            .Where(x => x.CompanyId == configuredCompanyId).ToListAsync());

        Assert.True(await CompanyAccountingConfigurationGuard.HasCurrencySensitiveActivityAsync(
            verify, configuredCompanyId));
        Assert.True(await CompanyAccountingConfigurationGuard.HasCurrencySensitiveActivityAsync(
            verify, budgetedProjectCompanyId));
        Assert.False(await CompanyAccountingConfigurationGuard.HasCurrencySensitiveActivityAsync(
            verify, zeroBudgetProjectCompanyId));
        Assert.False(await CompanyAccountingConfigurationGuard.HasCurrencySensitiveActivityAsync(
            verify, emptyCompanyId));
    }
}
