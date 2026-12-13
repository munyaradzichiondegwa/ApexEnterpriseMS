using System.Security.Claims;
using System.Text.Json;
using ApexERP.API.Controllers;
using ApexERP.API.Services;
using ApexERP.Application.Services;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class SubscriptionLifecycleGovernanceTests
{
    private sealed class NoopEmailDeliveryService : IEmailDeliveryService
    {
        public Task<bool> SendAsync(string recipient, string subject, string body, CancellationToken ct = default) =>
            Task.FromResult(false);
    }

    private static OrganisationManagementController Controller(ApexErpDbContext db, Guid tenantId, Guid companyId, Guid userId)
    {
        var claims = new[]
        {
            new Claim("tenant_id", tenantId.ToString()),
            new Claim("company_id", companyId.ToString()),
            new Claim("sub", userId.ToString()),
            new Claim(ClaimTypes.Role, "Administrator")
        };
        var controller = new OrganisationManagementController(db, new NoopEmailDeliveryService(), new AuditService(db));
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(claims, "subscription-test"))
            }
        };
        return controller;
    }

    [Theory]
    [InlineData("Trial", "Active", true)]
    [InlineData("Trial", "Suspended", true)]
    [InlineData("Trial", "Cancelled", true)]
    [InlineData("Active", "Suspended", true)]
    [InlineData("Active", "Cancelled", true)]
    [InlineData("Suspended", "Active", true)]
    [InlineData("Suspended", "Cancelled", true)]
    [InlineData("Active", "Trial", false)]
    [InlineData("Cancelled", "Active", false)]
    [InlineData("Cancelled", "Trial", false)]
    [InlineData("Cancelled", "Suspended", false)]
    [InlineData("Suspended", "Trial", false)]
    [InlineData("Unknown", "Active", false)]
    public void Subscription_status_transitions_follow_the_lifecycle_matrix(string current, string next, bool expected)
    {
        Assert.Equal(expected, PlatformAdministrationController.CanTransitionSubscriptionStatus(current, next));
    }

    [PostgresFact]
    public async Task Repeated_customer_renewal_requests_return_the_same_pending_job()
    {
        await using var db = await TestDb.CreateAsync();
        var tenant = new CustomerOrganisation { Name = "Renewal idempotency tenant" };
        var company = new Company
        {
            TenantId = tenant.Id, Name = "Renewal idempotency company",
            BaseCurrency = "USD", FunctionalCurrency = "USD"
        };
        var plan = new SubscriptionPlan
        {
            Code = "RENEWAL_IDEMPOTENCY", Name = "Renewal idempotency",
            MaxSeats = 10, MaxCompanies = 3, ModuleCodesJson = "[\"*\"]",
            Currency = "USD", IsActive = true
        };
        var userId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(tenant);
            seed.Companies.Add(company);
            seed.SubscriptionPlans.Add(plan);
            seed.TenantSubscriptions.Add(new TenantSubscription
            {
                TenantId = tenant.Id, PlanId = plan.Id, Status = "Active",
                StartsAt = DateTime.UtcNow.AddDays(-5), CurrentPeriodEndsAt = DateTime.UtcNow.AddDays(25)
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(company.Id, userId, tenant.Id);
        var api = Controller(ctx, tenant.Id, company.Id, userId);
        var first = Assert.IsType<AcceptedResult>(await api.RequestSubscriptionRenewal(CancellationToken.None));
        var second = Assert.IsType<AcceptedResult>(await api.RequestSubscriptionRenewal(CancellationToken.None));
        var firstBody = first.Value!;
        var secondBody = second.Value!;
        var firstId = firstBody.GetType().GetProperty("requestId")!.GetValue(firstBody);
        var secondId = secondBody.GetType().GetProperty("requestId")!.GetValue(secondBody);
        Assert.Equal(firstId, secondId);
        Assert.True((bool)secondBody.GetType().GetProperty("alreadyRequested")!.GetValue(secondBody)!);

        var jobs = await ctx.TenantLifecycleJobs.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenant.Id && x.JobType == "Renewal").ToListAsync();
        Assert.Single(jobs);
        var audit = await ctx.PlatformAuditEvents.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenant.Id && x.Action == "tenant.subscription.renewal-requested").ToListAsync();
        Assert.Single(audit);
    }

    [PostgresFact]
    public async Task Customer_plan_change_is_queued_with_immutable_effective_dated_metadata()
    {
        await using var db = await TestDb.CreateAsync();
        var tenant = new CustomerOrganisation { Name = "Plan change tenant" };
        var company = new Company
        {
            TenantId = tenant.Id, Name = "Plan change company",
            BaseCurrency = "USD", FunctionalCurrency = "USD"
        };
        var currentPlan = new SubscriptionPlan
        {
            Code = "PLAN_CHANGE_CURRENT", Name = "Current plan", MaxSeats = 10, MaxCompanies = 2,
            ModuleCodesJson = "[\"*\"]", Currency = "USD", IsActive = true, IsPubliclyAvailable = true
        };
        var targetPlan = new SubscriptionPlan
        {
            Code = "PLAN_CHANGE_TARGET", Name = "Target plan", MaxSeats = 25, MaxCompanies = 5,
            ModuleCodesJson = "[\"*\"]", Currency = "USD", IsActive = true, IsPubliclyAvailable = true
        };
        var periodEnd = DateTime.UtcNow.AddDays(20);
        var userId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(tenant);
            seed.Companies.Add(company);
            seed.SubscriptionPlans.AddRange(currentPlan, targetPlan);
            seed.TenantSubscriptions.Add(new TenantSubscription
            {
                TenantId = tenant.Id, PlanId = currentPlan.Id, Status = "Active",
                StartsAt = DateTime.UtcNow.AddDays(-10), CurrentPeriodEndsAt = periodEnd
            });
            await seed.SaveChangesAsync();
        }

        var effectiveAt = periodEnd.AddDays(2);
        await using var ctx = db.NewContext(company.Id, userId, tenant.Id);
        var api = Controller(ctx, tenant.Id, company.Id, userId);
        var result = Assert.IsType<AcceptedResult>(await api.RequestSubscriptionPlanChange(
            new SubscriptionPlanChangeRequest(targetPlan.Id, effectiveAt), CancellationToken.None));
        Assert.NotNull(result.Value);

        var job = await ctx.TenantLifecycleJobs.IgnoreQueryFilters()
            .SingleAsync(x => x.TenantId == tenant.Id && x.JobType == "PlanChange");
        Assert.Equal("Queued", job.Status);
        using var metadata = JsonDocument.Parse(job.ResultSummary!);
        Assert.Equal(targetPlan.Id, metadata.RootElement.GetProperty("planId").GetGuid());
        Assert.Equal(currentPlan.Id, metadata.RootElement.GetProperty("previousPlanId").GetGuid());
        Assert.Equal(effectiveAt, metadata.RootElement.GetProperty("effectiveAt").GetDateTime());

        var subscription = await ctx.TenantSubscriptions.SingleAsync(x => x.TenantId == tenant.Id);
        Assert.Equal(currentPlan.Id, subscription.PlanId); // Never apply the change before its effective date.
        var audit = await ctx.PlatformAuditEvents.IgnoreQueryFilters()
            .SingleAsync(x => x.TenantId == tenant.Id && x.Action == "tenant.subscription.plan-change-requested");
        Assert.Equal(userId, audit.ActorUserId);
    }
}
