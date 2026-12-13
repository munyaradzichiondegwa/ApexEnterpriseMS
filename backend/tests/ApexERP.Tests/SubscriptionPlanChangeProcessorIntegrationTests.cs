using ApexERP.API.Services;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ApexERP.Tests;

public sealed class SubscriptionPlanChangeProcessorIntegrationTests
{
    [PostgresFact]
    public async Task Effective_plan_change_is_applied_once_and_audited()
    {
        await using var testDb = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var subscriptionId = Guid.NewGuid();
        var oldPlanId = Guid.NewGuid();
        var newPlanId = Guid.NewGuid();

        await using (var seed = testDb.NewContext(null, tenantId: tenantId))
        {
            using var system = seed.SystemAccessScope("test: seed subscription plan change");
            seed.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId, Name = "Subscription change test tenant", IsActive = true
            });
            seed.SubscriptionPlans.AddRange(
                new SubscriptionPlan { Id = oldPlanId, Code = "TEST-OLD", Name = "Old", MaxSeats = 5, MaxCompanies = 1, ModuleCodesJson = "[]", Currency = "USD", IsActive = true },
                new SubscriptionPlan { Id = newPlanId, Code = "TEST-NEW", Name = "New", MaxSeats = 10, MaxCompanies = 3, ModuleCodesJson = "[]", Currency = "USD", IsActive = true });
            seed.TenantSubscriptions.Add(new TenantSubscription
            {
                Id = subscriptionId, TenantId = tenantId, PlanId = oldPlanId, Status = "Active",
                StartsAt = DateTime.UtcNow.AddDays(-10), CurrentPeriodEndsAt = DateTime.UtcNow.AddDays(20),
                PendingPlanId = newPlanId, PendingPlanEffectiveAt = DateTime.UtcNow.AddMinutes(-1),
                PendingSeatOverride = 12, PendingCompanyOverride = 4
            });
            await seed.SaveChangesAsync();
        }

        var services = new ServiceCollection();
        services.AddDbContext<ApexErpDbContext>(options => options.UseNpgsql(testDb.ConnectionString));
        using var provider = services.BuildServiceProvider();
        var processor = new TenantSubscriptionChangeProcessor(
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<TenantSubscriptionChangeProcessor>.Instance);

        await processor.ProcessDueChangesAsync(CancellationToken.None);
        await processor.ProcessDueChangesAsync(CancellationToken.None);

        await using var verify = testDb.NewContext(null, tenantId: tenantId);
        using var verifyScope = verify.SystemAccessScope("test: verify subscription plan change");
        var subscription = await verify.TenantSubscriptions.SingleAsync(x => x.Id == subscriptionId);
        Assert.Equal(newPlanId, subscription.PlanId);
        Assert.Equal(12, subscription.SeatOverride);
        Assert.Equal(4, subscription.CompanyOverride);
        Assert.Null(subscription.PendingPlanId);
        Assert.Null(subscription.PendingPlanEffectiveAt);
        Assert.Null(subscription.PendingSeatOverride);
        Assert.Null(subscription.PendingCompanyOverride);
        var audit = await verify.PlatformAuditEvents.SingleAsync(x =>
            x.Action == "subscription.plan-change.applied" && x.TargetId == subscriptionId.ToString());
        Assert.Equal(tenantId, audit.TenantId);
        Assert.Contains(oldPlanId.ToString(), audit.DetailsJson);
        Assert.Contains(newPlanId.ToString(), audit.DetailsJson);
    }

    [PostgresFact]
    public async Task Renewal_idempotency_key_database_constraint_rejects_invalid_values()
    {
        await using var testDb = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        await using var db = testDb.NewContext(null, tenantId: tenantId);
        using var system = db.SystemAccessScope("test: verify renewal idempotency key check");
        db.CustomerOrganisations.Add(new CustomerOrganisation
        {
            Id = tenantId, Name = "Renewal key validation tenant", IsActive = true
        });
        await db.SaveChangesAsync();
        db.TenantLifecycleJobs.Add(new TenantLifecycleJob
        {
            TenantId = tenantId, JobType = "Renewal", Status = "AwaitingProvider",
            RequestedBy = "test", IdempotencyKey = "invalid renewal key"
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }

    [PostgresFact]
    public async Task Renewal_idempotency_key_is_unique_per_tenant_and_job_type()
    {
        await using var testDb = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        await using var db = testDb.NewContext(null, tenantId: tenantId);
        using var system = db.SystemAccessScope("test: verify renewal idempotency constraint");
        db.CustomerOrganisations.Add(new CustomerOrganisation
        {
            Id = tenantId, Name = "Renewal idempotency test tenant", IsActive = true
        });
        await db.SaveChangesAsync();

        db.TenantLifecycleJobs.Add(new TenantLifecycleJob
        {
            TenantId = tenantId, JobType = "Renewal", Status = "AwaitingProvider",
            RequestedBy = "test", IdempotencyKey = "renewal-test-0001"
        });
        await db.SaveChangesAsync();

        db.TenantLifecycleJobs.Add(new TenantLifecycleJob
        {
            TenantId = tenantId, JobType = "Renewal", Status = "AwaitingProvider",
            RequestedBy = "test", IdempotencyKey = "renewal-test-0001"
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
    }
}
