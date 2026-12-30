using ApexERP.Application.Services;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class GovernanceFunctionalCurrencyIntegrationTests
{
    [PostgresFact]
    public async Task Materiality_thresholds_must_use_functional_currency_and_independent_approval()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var proposerId = Guid.NewGuid();
        var approverId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId,
                Name = "Governance materiality tenant"
            });
            seed.Companies.Add(new Company
            {
                Id = companyId,
                TenantId = tenantId,
                Name = "Governance materiality company",
                BaseCurrency = "USD",
                FunctionalCurrency = "USD"
            });
            seed.Roles.Add(new Role
            {
                Id = roleId,
                CompanyId = companyId,
                Name = "Finance Manager"
            });
            seed.Users.AddRange(
                new User
                {
                    Id = proposerId,
                    CompanyId = companyId,
                    Email = "materiality-proposer@example.test",
                    PasswordHash = "test-hash",
                    RoleId = roleId,
                    FirstName = "Materiality",
                    LastName = "Proposer",
                    IsActive = true
                },
                new User
                {
                    Id = approverId,
                    CompanyId = companyId,
                    Email = "materiality-approver@example.test",
                    PasswordHash = "test-hash",
                    RoleId = roleId,
                    FirstName = "Materiality",
                    LastName = "Approver",
                    IsActive = true
                });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, userId: proposerId, tenantId: tenantId);
        var service = new GovernanceService(context, new AuditService(context), new SettingsService(context));

        var wrongCurrency = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ProposeMaterialityAsync(companyId, 100m, 500m, 1000m, "EUR", proposerId));
        Assert.Contains("functional currency", wrongCurrency.Message, StringComparison.OrdinalIgnoreCase);

        var proposal = await service.ProposeMaterialityAsync(
            companyId, 100m, 500m, 1000m, "USD", proposerId);
        Assert.Equal("USD", proposal.Currency);

        var selfApproval = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ApproveMaterialityAsync(companyId, proposal.Id, proposerId));
        Assert.Contains("other than the proposer", selfApproval.Message, StringComparison.OrdinalIgnoreCase);

        var approved = await service.ApproveMaterialityAsync(companyId, proposal.Id, approverId);
        Assert.True(approved.IsActive);
        Assert.Equal(approverId, approved.ApprovedBy);
    }

    [PostgresFact]
    public async Task Approval_matrix_and_delegation_amount_limits_block_functional_currency_changes()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var delegatorId = Guid.NewGuid();
        var delegateId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId,
                Name = "Governance approval tenant"
            });
            seed.Companies.Add(new Company
            {
                Id = companyId,
                TenantId = tenantId,
                Name = "Governance approval company",
                BaseCurrency = "USD",
                FunctionalCurrency = "USD"
            });
            seed.Roles.Add(new Role
            {
                Id = roleId,
                CompanyId = companyId,
                Name = "Finance Manager"
            });
            seed.Users.AddRange(
                new User
                {
                    Id = delegatorId,
                    CompanyId = companyId,
                    Email = "delegator@example.test",
                    PasswordHash = "test-hash",
                    RoleId = roleId,
                    FirstName = "Finance",
                    LastName = "Delegator",
                    IsActive = true
                },
                new User
                {
                    Id = delegateId,
                    CompanyId = companyId,
                    Email = "delegate@example.test",
                    PasswordHash = "test-hash",
                    RoleId = roleId,
                    FirstName = "Finance",
                    LastName = "Delegate",
                    IsActive = true
                });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, userId: delegatorId, tenantId: tenantId);
        var service = new GovernanceService(context, new AuditService(context), new SettingsService(context));

        var tiers = await service.ReplaceTiersAsync(companyId, "ApPayment",
            new[]
            {
                new ApprovalMatrixTier { UpToAmount = 1000m, RequiredRoleName = "Finance Manager" },
                new ApprovalMatrixTier { UpToAmount = 5000m, RequiredRoleName = "Finance Manager" }
            }, delegatorId);
        Assert.Equal(2, tiers.Count);

        var start = new DateTime(2026, 12, 30);
        var delegation = await service.CreateDelegationAsync(companyId, delegatorId, delegateId,
            "ApPayment", 250m, start, start.AddDays(30), "Temporary finance approval cover",
            false, delegatorId);
        Assert.Equal(250m, delegation.MaxAmount);

        Assert.True(await CompanyAccountingConfigurationGuard.HasCurrencySensitiveActivityAsync(
            context, companyId));
    }
}
