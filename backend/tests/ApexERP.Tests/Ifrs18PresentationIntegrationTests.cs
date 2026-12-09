using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Xunit;

namespace ApexERP.Tests;

public sealed class Ifrs18PresentationIntegrationTests
{
    [PostgresFact]
    public async Task Presentation_mappings_are_explicit_company_scoped_and_incomplete_until_every_pl_account_is_classified()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var otherCompanyId = Guid.NewGuid();
        var preparer = Guid.NewGuid();
        var revenueId = Guid.NewGuid();
        var operatingExpenseId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "IFRS 18 Presentation Test Tenant" });
            seed.Companies.AddRange(
                new Company { Id = companyId, TenantId = tenantId, Name = "Presentation Test Company", BaseCurrency = "USD", FunctionalCurrency = "USD" },
                new Company { Id = otherCompanyId, TenantId = tenantId, Name = "Other Presentation Company", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = revenueId, CompanyId = companyId, Code = "4000", Name = "Sales", Type = GlAccountType.Income },
                new GlAccount { Id = operatingExpenseId, CompanyId = companyId, Code = "5000", Name = "Operating costs", Type = GlAccountType.Expense },
                new GlAccount { CompanyId = otherCompanyId, Code = "4000", Name = "Other company sales", Type = GlAccountType.Income });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, tenantId: tenantId);
        var service = new Ifrs18PresentationService(ctx, new AuditService(ctx));
        var initial = await service.GetMappingsAsync(companyId);
        Assert.Equal(2, initial.Count);
        Assert.All(initial, x => Assert.Null(x.Category));

        var incomplete = await service.GetPresentationAsync(companyId, new DateTime(2027, 1, 1), new DateTime(2027, 12, 31));
        Assert.False(incomplete.MappingComplete);
        Assert.Equal(2, incomplete.UnmappedAccounts.Count);
        Assert.Equal("Incomplete; classify every income and expense account", incomplete.Status);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SaveMappingsAsync(companyId, preparer,
            new Dictionary<Guid, string> { [revenueId] = Ifrs18PresentationCategories.Operating, [Guid.NewGuid()] = Ifrs18PresentationCategories.Investing }));

        var saved = await service.SaveMappingsAsync(companyId, preparer, new Dictionary<Guid, string>
        {
            [revenueId] = Ifrs18PresentationCategories.Operating,
            [operatingExpenseId] = Ifrs18PresentationCategories.Operating
        });
        Assert.Equal(2, saved.Count);
        Assert.All(saved, x => Assert.Equal(Ifrs18PresentationCategories.Operating, x.Category));

        var complete = await service.GetPresentationAsync(companyId, new DateTime(2027, 1, 1), new DateTime(2027, 12, 31));
        Assert.True(complete.MappingComplete);
        Assert.Empty(complete.UnmappedAccounts);
        Assert.Equal(2, complete.MappedProfitAndLossAccounts);
        Assert.Equal("USD", complete.Currency);
        Assert.Equal(0m, complete.OperatingProfitOrLoss);

        await using var otherContext = db.NewContext(otherCompanyId, tenantId: tenantId);
        var otherService = new Ifrs18PresentationService(otherContext, new AuditService(otherContext));
        var otherMappings = await otherService.GetMappingsAsync(otherCompanyId);
        Assert.Single(otherMappings);
        Assert.Null(Assert.Single(otherMappings).Category);
    }
}
