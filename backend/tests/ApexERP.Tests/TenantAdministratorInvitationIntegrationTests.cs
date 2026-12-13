using System.Security.Cryptography;
using System.Text;
using ApexERP.API.Controllers;
using ApexERP.Application.Security;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class TenantAdministratorInvitationIntegrationTests
{
    private sealed class TestEnvironment : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "ApexERP.Tests";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = "/";
        public string EnvironmentName { get; set; } = Environments.Development;
        public string WebRootPath { get; set; } = "/";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static string Hash(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static AuthController Controller(ApexErpDbContext db)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Auth:RefreshTokenCookieOnly"] = "true",
                ["Auth:CookieSameSite"] = "Strict"
            })
            .Build();
        var auth = new AuthService(db, new string('k', 64), "ApexERP.Tests");
        var controller = new AuthController(auth, config, new TestEnvironment(), db);
        controller.ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() };
        return controller;
    }

    private static async Task<(Guid TenantId, Guid CompanyId, string Token)> SeedInvitationAsync(
        TestDb db, int maximumSeats = 5, bool expired = false, bool existingSeat = false)
    {
        var tenant = new CustomerOrganisation { Name = "Invitation tenant" };
        var company = new Company
        {
            TenantId = tenant.Id, Name = "Invitation company",
            BaseCurrency = "USD", FunctionalCurrency = "USD"
        };
        var plan = new SubscriptionPlan
        {
            Code = $"INVITE-{Guid.NewGuid():N}"[..18], Name = "Invitation test plan",
            MaxSeats = maximumSeats, MaxCompanies = 1, ModuleCodesJson = "[\"*\"]",
            Currency = "USD", IsActive = true
        };
        var role = new Role
        {
            CompanyId = company.Id, Name = "Administrator", IsSystemRole = true,
            PermissionsJson = "[\"*\"]"
        };
        const string token = "one-time-initial-admin-token";
        var invitation = new TenantAdministratorInvitation
        {
            TenantId = tenant.Id, CompanyId = company.Id, Email = "admin@example.test",
            TokenHash = Hash(token), ExpiresAt = DateTime.UtcNow.AddHours(expired ? -1 : 48)
        };
        await using var seed = db.NewContext(null);
        seed.CustomerOrganisations.Add(tenant);
        seed.Companies.Add(company);
        seed.SubscriptionPlans.Add(plan);
        await seed.SaveChangesAsync();
        seed.Roles.Add(role);
        seed.TenantSubscriptions.Add(new TenantSubscription
        {
            TenantId = tenant.Id, PlanId = plan.Id, Status = "Trial",
            StartsAt = DateTime.UtcNow, TrialEndsAt = DateTime.UtcNow.AddDays(30),
            CurrentPeriodEndsAt = DateTime.UtcNow.AddDays(30)
        });
        seed.TenantOnboardings.Add(new TenantOnboarding { TenantId = tenant.Id, Status = "Provisioned" });
        seed.TenantAdministratorInvitations.Add(invitation);

        if (existingSeat)
        {
            var existingUser = new User
            {
                CompanyId = company.Id, Email = "existing@example.test",
                PasswordHash = AuthService.HashPassword("Existing!Password2026"),
                FirstName = "Existing", LastName = "Member", RoleId = role.Id, IsActive = true
            };
            seed.Users.Add(existingUser);
            await seed.SaveChangesAsync();
            seed.CompanyMemberships.Add(new CompanyMembership
            {
                CompanyId = company.Id, UserId = existingUser.Id, MembershipRole = "Administrator",
                RoleId = role.Id, IsActive = true, IsDefault = true, ValidFrom = DateTime.UtcNow
            });
        }

        await seed.SaveChangesAsync();
        return (tenant.Id, company.Id, token);
    }

    [PostgresFact]
    public async Task Initial_administrator_invitation_creates_user_membership_audit_and_session_once()
    {
        await using var db = await TestDb.CreateAsync();
        var seeded = await SeedInvitationAsync(db);
        await using var context = db.NewContext(null);
        var controller = Controller(context);

        var result = await controller.AcceptTenantAdministratorInvitation(
            new AcceptTenantAdministratorInvitationRequest(seeded.Token, "ADMIN@example.test",
                "Apex!Secure2026Password", "First", "Administrator"), CancellationToken.None);

        Assert.IsType<OkObjectResult>(result);
        var user = await context.Users.IgnoreQueryFilters().SingleAsync(x => x.Email == "admin@example.test");
        var membership = await context.CompanyMemberships.IgnoreQueryFilters()
            .SingleAsync(x => x.UserId == user.Id && x.CompanyId == seeded.CompanyId);
        var invitation = await context.TenantAdministratorInvitations
            .SingleAsync(x => x.TokenHash == Hash(seeded.Token));
        var onboarding = await context.TenantOnboardings.SingleAsync(x => x.TenantId == seeded.TenantId);

        Assert.True(membership.IsActive);
        Assert.Equal("Administrator", membership.MembershipRole);
        Assert.Equal(user.Id, invitation.AcceptedUserId);
        Assert.NotNull(invitation.AcceptedAt);
        Assert.Equal("AdministratorCreated", onboarding.Status);
        Assert.Contains(await context.PlatformAuditEvents.ToListAsync(),
            x => x.Action == "tenant.initial-administrator.accepted" && x.TenantId == seeded.TenantId);
        Assert.Single(await context.RefreshTokens.IgnoreQueryFilters().Where(x => x.UserId == user.Id).ToListAsync());

        var replay = await controller.AcceptTenantAdministratorInvitation(
            new AcceptTenantAdministratorInvitationRequest(seeded.Token, "admin@example.test",
                "Apex!Secure2026Password", "First", "Administrator"), CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(replay);
        Assert.Single(await context.Users.IgnoreQueryFilters().Where(x => x.Email == "admin@example.test").ToListAsync());
    }

    [PostgresFact]
    public async Task Expired_initial_administrator_invitation_cannot_create_an_account()
    {
        await using var db = await TestDb.CreateAsync();
        var seeded = await SeedInvitationAsync(db, expired: true);
        await using var context = db.NewContext(null);
        var result = await Controller(context).AcceptTenantAdministratorInvitation(
            new AcceptTenantAdministratorInvitationRequest(seeded.Token, "admin@example.test",
                "Apex!Secure2026Password", "First", "Administrator"), CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Empty(await context.Users.IgnoreQueryFilters().ToListAsync());
        Assert.Null((await context.TenantAdministratorInvitations.SingleAsync()).AcceptedAt);
    }

    [PostgresFact]
    public async Task Initial_administrator_invitation_respects_reserved_subscription_seats()
    {
        await using var db = await TestDb.CreateAsync();
        var seeded = await SeedInvitationAsync(db, maximumSeats: 1, existingSeat: true);
        await using var context = db.NewContext(null);
        var result = await Controller(context).AcceptTenantAdministratorInvitation(
            new AcceptTenantAdministratorInvitationRequest(seeded.Token, "admin@example.test",
                "Apex!Secure2026Password", "First", "Administrator"), CancellationToken.None);

        Assert.IsType<ConflictObjectResult>(result);
        Assert.Empty(await context.Users.IgnoreQueryFilters().Where(x => x.Email == "admin@example.test").ToListAsync());
        Assert.Null((await context.TenantAdministratorInvitations.SingleAsync()).AcceptedAt);
    }
}
