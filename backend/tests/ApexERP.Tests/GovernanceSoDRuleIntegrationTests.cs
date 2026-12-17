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

    [PostgresFact]
    public async Task Concurrent_reversed_SoD_rule_submissions_create_one_rule_and_one_audit_event()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Governance concurrency company",
                BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true
            });
            await seed.SaveChangesAsync();
        }

        async Task<bool> AddAsync(string permissionA, string permissionB, string reason)
        {
            await using var context = db.NewContext(companyId);
            var service = new GovernanceService(context, new AuditService(context), new SettingsService(context));
            try
            {
                await service.AddRuleAsync(companyId, permissionA, permissionB, reason, Guid.NewGuid());
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        var outcomes = await Task.WhenAll(
            AddAsync(Permissions.GlJournalsPost, Permissions.GlJournalsApprove, "Independent posting and approval"),
            AddAsync(Permissions.GlJournalsApprove.ToUpperInvariant(), Permissions.GlJournalsPost.ToUpperInvariant(),
                "Reverse order concurrent duplicate"));

        Assert.Single(outcomes.Where(x => x));
        Assert.Single(outcomes.Where(x => !x));

        await using var verify = db.NewContext(companyId);
        var rule = Assert.Single(await verify.SoDConflictRules.Where(x => x.CompanyId == companyId).ToListAsync());
        Assert.NotEqual(rule.PermissionA, rule.PermissionB);
        Assert.Single(await verify.AuditLogs.Where(x =>
            x.CompanyId == companyId && x.EntityId == rule.Id && x.Action == "SoD.RuleAdded").ToListAsync());
    }
}
