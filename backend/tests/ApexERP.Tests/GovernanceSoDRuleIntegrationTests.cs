using ApexERP.Application.Security;
using ApexERP.Application.Services;
using ApexERP.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class GovernanceSoDRuleIntegrationTests
{
    [PostgresFact]
    public async Task SoD_permission_pair_is_unique_even_when_submitted_in_reverse_order_or_different_case()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId, Name = "Governance tenant", IsActive = true
            });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Governance company", IsActive = true
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var service = new GovernanceService(context, new AuditService(context), new SettingsService(context));

        var created = await service.AddRuleAsync(companyId,
            Permissions.GlJournalsPost, Permissions.GlJournalsApprove,
            "Independent posting and approval", null);

        Assert.Equal(Permissions.GlJournalsPost, created.PermissionA);
        Assert.Equal(Permissions.GlJournalsApprove, created.PermissionB);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.AddRuleAsync(companyId,
            Permissions.GlJournalsApprove.ToUpperInvariant(),
            Permissions.GlJournalsPost.ToUpperInvariant(),
            "Duplicate rule submitted in reverse", null));
        Assert.Equal(1, await context.SoDConflictRules.CountAsync(x => x.CompanyId == companyId));
    }
}
