using System.Reflection;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using System.Security.Claims;
using ApexERP.API.Controllers;
using ApexERP.API.Authorization;
using ApexERP.API.Services;
using ApexERP.Application.Security;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

[Collection("Authenticated API host")]
public sealed class PlatformAdministrationIntegrationTests
{
    private sealed class NoopEmailDeliveryService : IEmailDeliveryService
    {
        public Task<bool> SendAsync(string recipient, string subject, string body, CancellationToken ct = default) =>
            Task.FromResult(false);
    }

    private sealed class TestEnvironment : IWebHostEnvironment
    {
        public string ApplicationName { get; set; } = "ApexERP.Tests";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = "/";
        public string EnvironmentName { get; set; } = Environments.Development;
        public string WebRootPath { get; set; } = "/";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
    }

    private static PlatformAdministrationController Controller(ApexErpDbContext db, Guid actorId)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>()).Build();
        var controller = new PlatformAdministrationController(
            db, null!, new NoopEmailDeliveryService(), configuration, new TestEnvironment());
        var claims = new[]
        {
            new Claim("sub", actorId.ToString()),
            new Claim("platform_admin", "true")
        };
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(claims, "platform-integration-test"))
            }
        };
        return controller;
    }

    [Fact]
    public void Platform_controller_requires_the_separate_platform_bearer_policy()
    {
        var authorize = Assert.Single(typeof(PlatformAdministrationController)
            .GetCustomAttributes<AuthorizeAttribute>());
        Assert.Equal("PlatformAdmin", authorize.Policy);
        Assert.Equal("PlatformBearer", authorize.AuthenticationSchemes);
        Assert.True(typeof(PlatformAdministrationController)
            .IsDefined(typeof(ModulePermissionExemptAttribute), inherit: false));
    }

    [PostgresFact]
    public async Task Platform_plan_creation_validates_inputs_rejects_duplicates_and_writes_control_plane_audit()
    {
        await using var db = await TestDb.CreateAsync();
        var actorId = Guid.NewGuid();
        await using var context = db.NewContext(null);
        var controller = Controller(context, actorId);

        var invalid = await controller.CreatePlan(new CreatePlanRequest(
            " ", "X", null, 0, 0, new[] { "gl" }, -1m, "US1", true), CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(invalid);
        Assert.DoesNotContain(await context.SubscriptionPlans.IgnoreQueryFilters().ToListAsync(),
            x => x.Code == "STARTER");

        var request = new CreatePlanRequest(
            "starter", "Starter", "Acceptance plan", 10, 2,
            new[] { "gl", "ar", "payroll" }, 25m, "zwg", true);
        var created = Assert.IsType<CreatedResult>(
            await controller.CreatePlan(request, CancellationToken.None));
        var duplicate = await controller.CreatePlan(request, CancellationToken.None);
        Assert.IsType<ConflictObjectResult>(duplicate);

        var plan = await context.SubscriptionPlans.IgnoreQueryFilters()
            .SingleAsync(x => x.Code == "STARTER");
        Assert.Equal("ZWG", plan.Currency);
        Assert.Equal(25m, plan.MonthlyPrice);
        Assert.Equal(10, plan.MaxSeats);
        Assert.Equal(2, plan.MaxCompanies);
        var audit = await context.PlatformAuditEvents.IgnoreQueryFilters()
            .SingleAsync(x => x.TargetType == "SubscriptionPlan" && x.TargetId == plan.Id.ToString());
        Assert.Equal("subscription-plan.created", audit.Action);
        Assert.Equal(actorId, audit.ActorUserId);
        Assert.NotNull(created.Location);
    }

    [PostgresFact]
    public async Task Tenant_provisioning_creates_isolated_company_subscription_invitation_and_audit()
    {
        await using var db = await TestDb.CreateAsync();
        var actorId = Guid.NewGuid();
        var plan = new SubscriptionPlan
        {
            Code = "PROVISION-TEST", Name = "Provisioning plan", MaxSeats = 10,
            MaxCompanies = 3, ModuleCodesJson = "[\"gl\",\"ar\"]",
            Currency = "USD", IsActive = true
        };
        await using (var seed = db.NewContext(null))
        {
            seed.SubscriptionPlans.Add(plan);
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(null);
        var result = Assert.IsType<CreatedResult>(await Controller(context, actorId).ProvisionTenant(
            new ProvisionTenantRequest("Provisioned tenant", "Provisioned legal name",
                "Provisioned company", "ADMIN@example.test", plan.Id,
                TrialDays: 14, FiscalYearStartMonth: 4, Currency: "ZWG",
                TimeZone: "Africa/Harare", Sector: "Public Sector"),
            CancellationToken.None));

        var payload = System.Text.Json.JsonSerializer.SerializeToElement(result.Value);
        var tenantId = payload.GetProperty("tenantId").GetGuid();
        var companyId = payload.GetProperty("companyId").GetGuid();
        Assert.False(payload.GetProperty("invitationEmailSent").GetBoolean());
        Assert.True(payload.GetProperty("invitationToken").GetString()?.Length > 20);

        var tenant = await context.CustomerOrganisations.IgnoreQueryFilters()
            .SingleAsync(x => x.Id == tenantId);
        var company = await context.Companies.IgnoreQueryFilters()
            .SingleAsync(x => x.Id == companyId);
        Assert.Equal("Provisioned tenant", tenant.Name);
        Assert.Equal(tenantId, company.TenantId);
        Assert.Equal("ZWG", company.BaseCurrency);
        Assert.Equal("ZWG", company.FunctionalCurrency);
        Assert.Equal(4, company.FiscalYearStartMonth);
        Assert.Equal("Africa/Harare", company.Timezone);
        Assert.Equal("Public Sector", company.Sector);

        Assert.Single(await context.Roles.IgnoreQueryFilters()
            .Where(x => x.CompanyId == companyId && x.Name == "Administrator").ToListAsync());
        Assert.Single(await context.TenantSubscriptions.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId && x.PlanId == plan.Id && x.Status == "Trial").ToListAsync());
        Assert.Single(await context.TenantOnboardings.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId && x.Status == "Provisioned").ToListAsync());
        Assert.Single(await context.TenantAdministratorInvitations.IgnoreQueryFilters()
            .Where(x => x.TenantId == tenantId && x.CompanyId == companyId &&
                x.Email == "admin@example.test" && x.ExpiresAt > DateTime.UtcNow).ToListAsync());
        Assert.Contains(await context.PlatformAuditEvents.IgnoreQueryFilters().ToListAsync(),
            x => x.TenantId == tenantId && x.Action == "tenant.provisioned" &&
                x.ActorUserId == actorId);

        var otherTenant = new CustomerOrganisation { Name = "Unrelated tenant" };
        var otherCompany = new Company
        {
            TenantId = otherTenant.Id, Name = "Unrelated company",
            BaseCurrency = "USD", FunctionalCurrency = "USD"
        };
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(otherTenant);
            seed.Companies.Add(otherCompany);
            await seed.SaveChangesAsync();
        }

        await using var tenantContext = db.NewContext(otherCompany.Id, tenantId: otherTenant.Id);
        Assert.DoesNotContain(await tenantContext.Companies.ToListAsync(), x => x.Id == companyId);
        Assert.DoesNotContain(await tenantContext.CustomerOrganisations.ToListAsync(), x => x.Id == tenantId);
    }

    [PostgresFact]
    public async Task Invalid_tenant_provisioning_request_fails_before_creating_any_tenant_records()
    {
        await using var db = await TestDb.CreateAsync();
        var actorId = Guid.NewGuid();
        await using var context = db.NewContext(null);

        var result = await Controller(context, actorId).ProvisionTenant(
            new ProvisionTenantRequest("Valid Organisation", "Legal Name",
                "Valid Company", "not-an-email", Guid.NewGuid()),
            CancellationToken.None);

        Assert.IsType<BadRequestObjectResult>(result);
        Assert.Empty(await context.CustomerOrganisations.IgnoreQueryFilters().ToListAsync());
        Assert.Empty(await context.Companies.IgnoreQueryFilters().ToListAsync());
        Assert.Empty(await context.PlatformAuditEvents.IgnoreQueryFilters().ToListAsync());
    }

    private sealed class PlatformApiFactory(string connectionString, string platformPublicKeyPem)
        : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Default"] = connectionString,
                    ["Jwt:Secret"] = "ci-only-platform-api-test-signing-key-0123456789-abcdef",
                    ["Jwt:Issuer"] = "ApexERP.Tests",
                    ["Frontend:Origin"] = "http://localhost:3000",
                    ["PlatformJwt:Issuer"] = "ApexERP.Platform",
                    ["PlatformJwt:Audience"] = "ApexERP.Platform.Api",
                    ["PlatformJwt:PublicKeyPem"] = platformPublicKeyPem,
                    ["Database:ApplyMigrationsOnStartup"] = "false",
                    ["Security:RowLevelSecurity:Enabled"] = "false",
                    ["Jobs:Enabled"] = "false"
                }));
            builder.ConfigureTestServices(services => services.RemoveAll<IHostedService>());
        }
    }

    [PostgresFact]
    public async Task Platform_HTTP_API_rejects_tenant_super_admin_and_accepts_only_the_dedicated_platform_identity()
    {
        await using var db = await TestDb.CreateAsync();
        using var rsa = RSA.Create(2048);
        var publicKeyPem = rsa.ExportSubjectPublicKeyInfoPem();
        var signingCredentials = new SigningCredentials(new RsaSecurityKey(rsa), SecurityAlgorithms.RsaSha256);
        string Token(params Claim[] claims)
        {
            var jwt = new JwtSecurityToken(
                issuer: "ApexERP.Platform", audience: "ApexERP.Platform.Api",
                claims: claims, notBefore: DateTime.UtcNow.AddMinutes(-1),
                expires: DateTime.UtcNow.AddMinutes(5), signingCredentials: signingCredentials);
            return new JwtSecurityTokenHandler().WriteToken(jwt);
        }

        var tenantSuperAdminToken = Token(
            new Claim("sub", Guid.NewGuid().ToString()),
            new Claim("role", "SUPER_ADMIN"),
            new Claim("tenant_id", Guid.NewGuid().ToString()),
            new Claim("company_id", Guid.NewGuid().ToString()));
        var platformToken = Token(
            new Claim("sub", Guid.NewGuid().ToString()),
            new Claim("platform_admin", "true"));

        using var environment = new ApiHostTestEnvironment(new Dictionary<string, string?>
        {
            ["Jwt__Secret"] = "ci-only-platform-api-test-signing-key-0123456789-abcdef",
            ["Jwt__Issuer"] = "ApexERP.Tests",
            ["ConnectionStrings__Default"] = db.ConnectionString,
            ["Frontend__Origin"] = "http://localhost:3000",
            ["PlatformJwt__Issuer"] = "ApexERP.Platform",
            ["PlatformJwt__Audience"] = "ApexERP.Platform.Api",
            ["PlatformJwt__PublicKeyPem"] = publicKeyPem,
            ["Database__ApplyMigrationsOnStartup"] = "false",
            ["Security__RowLevelSecurity__Enabled"] = "false",
            ["Jobs__Enabled"] = "false"
        });
        using var factory = new PlatformApiFactory(db.ConnectionString, publicKeyPem);
        using var client = factory.CreateClient();

        var request = new CreatePlanRequest(
            "HTTP-PLATFORM", "HTTP Platform Plan", "Dedicated control-plane acceptance",
            5, 2, new[] { "gl", "ar" }, 10m, "USD", true);

        var anonymous = await client.PostAsJsonAsync("/api/platform/plans", request);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", tenantSuperAdminToken);
        var tenantAdmin = await client.PostAsJsonAsync("/api/platform/plans", request);
        Assert.Equal(HttpStatusCode.Unauthorized, tenantAdmin.StatusCode);

        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", platformToken);
        var platformAdmin = await client.PostAsJsonAsync("/api/platform/plans", request);
        Assert.Equal(HttpStatusCode.Created, platformAdmin.StatusCode);

        await using var verify = db.NewContext(null);
        var plan = await verify.SubscriptionPlans.IgnoreQueryFilters()
            .SingleAsync(x => x.Code == "HTTP-PLATFORM");
        Assert.Equal("HTTP Platform Plan", plan.Name);
        Assert.Single(await verify.PlatformAuditEvents.IgnoreQueryFilters()
            .Where(x => x.TargetType == "SubscriptionPlan" && x.TargetId == plan.Id.ToString())
            .ToListAsync());
    }
}
