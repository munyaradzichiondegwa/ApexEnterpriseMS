using ApexERP.Domain.Common;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace ApexERP.Tests;

[Collection("Authenticated API host")]
public sealed class OrganisationAuthenticatedApiIntegrationTests
{
    private const string JwtSecret = "ci-only-tenant-api-test-signing-key-0123456789-abcdef";
    private const string JwtIssuer = "ApexERP.Tests";

    private sealed class TenantApiFactory(string connectionString) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Default"] = connectionString,
                    ["Jwt:Secret"] = JwtSecret,
                    ["Jwt:Issuer"] = JwtIssuer,
                    ["Frontend:Origin"] = "http://localhost:3000",
                    ["Database:ApplyMigrationsOnStartup"] = "false",
                    ["Security:RowLevelSecurity:Enabled"] = "false",
                    ["Jobs:Enabled"] = "false"
                }));
            builder.ConfigureTestServices(services => services.RemoveAll<IHostedService>());
        }
    }

    [PostgresFact]
    public async Task Company_accounting_configuration_lock_serializes_same_company_but_not_other_companies()
    {
        await using var db = await TestDb.CreateAsync();
        var companyA = Guid.NewGuid();
        var companyB = Guid.NewGuid();
        await using var holder = db.NewContext(null);
        await using var sameCompanyWaiter = db.NewContext(null);
        await using var otherCompany = db.NewContext(null);
        await using var holderTransaction = await holder.Database.BeginTransactionAsync();
        await holder.AcquireCompanyAccountingConfigurationLockAsync(companyA);

        await using (var otherTransaction = await otherCompany.Database.BeginTransactionAsync())
        {
            await otherCompany.AcquireCompanyAccountingConfigurationLockAsync(companyB);
            await otherTransaction.CommitAsync();
        }

        var waiterStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = Task.Run(async () =>
        {
            await using var transaction = await sameCompanyWaiter.Database.BeginTransactionAsync();
            waiterStarted.TrySetResult(true);
            await sameCompanyWaiter.AcquireCompanyAccountingConfigurationLockAsync(companyA);
            await transaction.CommitAsync();
        });

        await waiterStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(150);
        Assert.False(waiting.IsCompleted);

        await holderTransaction.CommitAsync();
        await waiting.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [PostgresFact]
    public async Task Jurisdiction_configuration_cannot_bypass_posted_currency_or_fiscal_year_lock()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var journalId = Guid.NewGuid();
        var planId = Guid.NewGuid();
        const string permissions = "[\"*\"]";
        await using (var seed = db.NewContext(null))
        {
            seed.SubscriptionPlans.Add(new SubscriptionPlan
            {
                Id = planId, Code = "JURISDICTION-LOCK-TEST", Name = "Jurisdiction lock test",
                MaxSeats = 10, MaxCompanies = 5, ModuleCodesJson = permissions,
                Currency = "USD", IsActive = true
            });
            seed.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId, Name = "Jurisdiction lock tenant", IsActive = true
            });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Jurisdiction lock company",
                BaseCurrency = "USD", FunctionalCurrency = "USD", FiscalYearStartMonth = 1, IsActive = true
            });
            seed.Roles.Add(new Role
            {
                Id = roleId, CompanyId = companyId, Name = "Administrator",
                PermissionsJson = permissions, IsSystemRole = true
            });
            seed.Users.Add(new User
            {
                Id = userId, CompanyId = companyId, Email = "jurisdiction-lock@example.test",
                PasswordHash = "not-used-by-this-API-test", FirstName = "Tenant", LastName = "Administrator",
                RoleId = roleId, IsActive = true
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 1,
                StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 1, 31),
                Status = PeriodStatus.Open
            });
            await seed.SaveChangesAsync();
            seed.TenantSubscriptions.Add(new TenantSubscription
            {
                TenantId = tenantId, PlanId = planId, Status = "Active",
                StartsAt = DateTime.UtcNow.AddDays(-1), CurrentPeriodEndsAt = DateTime.UtcNow.AddDays(30)
            });
            await seed.SaveChangesAsync();
        }

        string AccessToken()
        {
            var claims = new[]
            {
                new Claim("sub", userId.ToString()),
                new Claim("tenant_id", tenantId.ToString()),
                new Claim("company_id", companyId.ToString()),
                new Claim("role_id", roleId.ToString()),
                new Claim("role", "Administrator"),
                new Claim("permissions", permissions)
            };
            var credentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSecret)),
                SecurityAlgorithms.HmacSha256);
            var jwt = new JwtSecurityToken(
                issuer: JwtIssuer, audience: JwtIssuer, claims: claims,
                notBefore: DateTime.UtcNow.AddMinutes(-1),
                expires: DateTime.UtcNow.AddMinutes(5),
                signingCredentials: credentials);
            return new JwtSecurityTokenHandler().WriteToken(jwt);
        }

        using var environment = new ApiHostTestEnvironment(new Dictionary<string, string?>
        {
            ["Jwt__Secret"] = JwtSecret,
            ["Jwt__Issuer"] = JwtIssuer,
            ["ConnectionStrings__Default"] = db.ConnectionString,
            ["Frontend__Origin"] = "http://localhost:3000",
            ["Database__ApplyMigrationsOnStartup"] = "false",
            ["Security__RowLevelSecurity__Enabled"] = "false",
            ["Jobs__Enabled"] = "false"
        });
        using var factory = new TenantApiFactory(db.ConnectionString);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", AccessToken());

        var fiscalYearChange = await client.PutAsJsonAsync("/api/v1/organisation/jurisdictions", new
        {
            CountryCode = "ZW", FunctionalCurrency = "USD", BaseCurrency = "USD",
            FiscalYearStartMonth = 7, ReportingFramework = "IPSAS", IsPrimary = true,
            CompanyId = companyId
        });
        Assert.Equal(HttpStatusCode.BadRequest, fiscalYearChange.StatusCode);
        var fiscalYearError = await fiscalYearChange.Content.ReadAsStringAsync();
        Assert.Contains("accounting periods or journal entries", fiscalYearError, StringComparison.OrdinalIgnoreCase);

        await using (var journalSeed = db.NewContext(companyId, userId, tenantId))
        {
            journalSeed.JournalEntries.Add(new JournalEntry
            {
                Id = journalId, CompanyId = companyId, PeriodId = periodId,
                EntryNo = "JE-JURISDICTION-LOCK", EntryDate = new DateTime(2026, 1, 15),
                Source = JournalSource.Manual, Description = "Posted journal currency lock evidence",
                Status = JournalStatus.Posted
            });
            await journalSeed.SaveChangesAsync();
        }

        var currencyChange = await client.PutAsJsonAsync("/api/v1/organisation/jurisdictions", new
        {
            CountryCode = "ZW", FunctionalCurrency = "ZWG", BaseCurrency = "USD",
            FiscalYearStartMonth = 1, ReportingFramework = "IPSAS", IsPrimary = true,
            CompanyId = companyId
        });
        Assert.Equal(HttpStatusCode.BadRequest, currencyChange.StatusCode);
        var currencyError = await currencyChange.Content.ReadAsStringAsync();
        Assert.Contains("cannot be changed once financial source records or journal entries exist", currencyError,
            StringComparison.OrdinalIgnoreCase);

        var baseCurrencyChange = await client.PutAsJsonAsync("/api/v1/organisation/jurisdictions", new
        {
            CountryCode = "ZW", FunctionalCurrency = "USD", BaseCurrency = "EUR",
            FiscalYearStartMonth = 1, ReportingFramework = "IPSAS", IsPrimary = true,
            CompanyId = companyId
        });
        Assert.Equal(HttpStatusCode.BadRequest, baseCurrencyChange.StatusCode);
        var baseCurrencyError = await baseCurrencyChange.Content.ReadAsStringAsync();
        Assert.Contains("base and functional currencies cannot be changed once financial source records or journal entries exist",
            baseCurrencyError, StringComparison.OrdinalIgnoreCase);

        var unchanged = await client.PutAsJsonAsync("/api/v1/organisation/jurisdictions", new
        {
            CountryCode = "ZW", FunctionalCurrency = "USD", BaseCurrency = "USD",
            FiscalYearStartMonth = 1, ReportingFramework = "IPSAS", IsPrimary = true,
            CompanyId = companyId
        });
        Assert.Equal(HttpStatusCode.OK, unchanged.StatusCode);

        await using var verify = db.NewContext(companyId, userId, tenantId);
        var company = await verify.Companies.SingleAsync(x => x.Id == companyId);
        Assert.Equal("USD", company.FunctionalCurrency);
        Assert.Equal("USD", company.BaseCurrency);
        Assert.Equal(1, company.FiscalYearStartMonth);
        Assert.Single(await verify.TenantJurisdictions.Where(x => x.CompanyId == companyId).ToListAsync());
    }

    [PostgresFact]
    public async Task Authenticated_organisation_API_lists_only_the_claimed_tenant_and_rejects_a_cross_tenant_company_switch()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantAId = Guid.NewGuid();
        var tenantBId = Guid.NewGuid();
        var companyAId = Guid.NewGuid();
        var companyA2Id = Guid.NewGuid();
        var companyBId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var roleAId = Guid.NewGuid();
        var roleBId = Guid.NewGuid();
        const string permissions = "[\"*\"]";
        var plan = new SubscriptionPlan
        {
            Code = "ORG-HTTP-TEST", Name = "Organisation HTTP test",
            MaxSeats = 10, MaxCompanies = 5, ModuleCodesJson = permissions,
            Currency = "USD", IsActive = true
        };

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.AddRange(
                new CustomerOrganisation { Id = tenantAId, Name = "Authenticated tenant A", IsActive = true },
                new CustomerOrganisation { Id = tenantBId, Name = "Authenticated tenant B", IsActive = true });
            seed.Companies.AddRange(
                new Company { Id = companyAId, TenantId = tenantAId, Name = "Tenant A primary", BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true },
                new Company { Id = companyA2Id, TenantId = tenantAId, Name = "Tenant A subsidiary", BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true },
                new Company { Id = companyBId, TenantId = tenantBId, Name = "Tenant B company", BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true });
            seed.Roles.AddRange(
                new Role { Id = roleAId, CompanyId = companyAId, Name = "Administrator", PermissionsJson = permissions, IsSystemRole = true },
                new Role { Id = roleBId, CompanyId = companyBId, Name = "Administrator", PermissionsJson = permissions, IsSystemRole = true });
            seed.Users.Add(new User
            {
                Id = userId, CompanyId = companyAId, Email = "organisation-http@example.test",
                PasswordHash = "not-used-by-this-API-test", FirstName = "Tenant", LastName = "Administrator",
                RoleId = roleAId, IsActive = true
            });
            seed.SubscriptionPlans.Add(plan);
            await seed.SaveChangesAsync();
            seed.TenantSubscriptions.Add(new TenantSubscription
            {
                TenantId = tenantAId, PlanId = plan.Id, Status = "Active",
                StartsAt = DateTime.UtcNow, CurrentPeriodEndsAt = DateTime.UtcNow.AddDays(30)
            });
            await seed.SaveChangesAsync();
        }

        string AccessToken(Guid tenantId, Guid companyId, Guid roleId)
        {
            var claims = new[]
            {
                new Claim("sub", userId.ToString()),
                new Claim("tenant_id", tenantId.ToString()),
                new Claim("company_id", companyId.ToString()),
                new Claim("role_id", roleId.ToString()),
                new Claim("role", "Administrator"),
                new Claim("permissions", permissions)
            };
            var credentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSecret)),
                SecurityAlgorithms.HmacSha256);
            var jwt = new JwtSecurityToken(
                issuer: JwtIssuer, audience: JwtIssuer, claims: claims,
                notBefore: DateTime.UtcNow.AddMinutes(-1),
                expires: DateTime.UtcNow.AddMinutes(5),
                signingCredentials: credentials);
            return new JwtSecurityTokenHandler().WriteToken(jwt);
        }

        using var environment = new ApiHostTestEnvironment(new Dictionary<string, string?>
        {
            ["Jwt__Secret"] = JwtSecret,
            ["Jwt__Issuer"] = JwtIssuer,
            ["ConnectionStrings__Default"] = db.ConnectionString,
            ["Frontend__Origin"] = "http://localhost:3000",
            ["Database__ApplyMigrationsOnStartup"] = "false",
            ["Security__RowLevelSecurity__Enabled"] = "false",
            ["Jobs__Enabled"] = "false"
        });
        using var factory = new TenantApiFactory(db.ConnectionString);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", AccessToken(tenantAId, companyAId, roleAId));

        var response = await client.GetAsync("/api/v1/organisation/companies");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var companies = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        var visibleIds = companies.EnumerateArray()
            .Select(x => x.GetProperty("id").GetGuid()).ToArray();
        Assert.Contains(companyAId, visibleIds);
        Assert.Contains(companyA2Id, visibleIds);
        Assert.DoesNotContain(companyBId, visibleIds);

        // Even a correctly signed token cannot switch to a different tenant's company
        // when the authenticated user's home company belongs to tenant A.
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", AccessToken(tenantBId, companyBId, roleBId));
        var crossTenant = await client.GetAsync("/api/v1/organisation/companies");
        Assert.Equal(HttpStatusCode.Unauthorized, crossTenant.StatusCode);
    }

    [PostgresFact]
    public async Task Creating_legal_entities_uses_active_company_currency_defaults_not_deployment_profile_properties()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var planId = Guid.NewGuid();
        var profileId = Guid.NewGuid();
        const string permissions = "[\"*\"]";

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId, Name = "Multi-entity currency defaults tenant", IsActive = true
            });
            seed.SubscriptionPlans.Add(new SubscriptionPlan
            {
                Id = planId, Code = "MULTI-ENTITY-CURRENCY", Name = "Multi-entity currency test",
                MaxSeats = 10, MaxCompanies = 5, ModuleCodesJson = permissions,
                Currency = "USD", IsActive = true
            });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Existing legal entity",
                BaseCurrency = "ZWG", FunctionalCurrency = "USD",
                FiscalYearStartMonth = 1, IsActive = true
            });
            seed.Roles.Add(new Role
            {
                Id = roleId, CompanyId = companyId, Name = "Administrator",
                PermissionsJson = permissions, IsSystemRole = true
            });
            seed.Users.Add(new User
            {
                Id = userId, CompanyId = companyId, Email = "multi-entity-currency@example.test",
                PasswordHash = "not-used-by-this-API-test", FirstName = "Tenant", LastName = "Administrator",
                RoleId = roleId, IsActive = true
            });
            seed.DeploymentProfiles.Add(new DeploymentProfile
            {
                Id = profileId, Code = "PRIVATE-CO", Name = "Private company",
                Sector = "PRIVATE", ConfigurationJson = "{\"features\":[\"general-ledger\"]}",
                Version = 1, ConfigurationSchemaVersion = 1, IsActive = true
            });
            seed.TenantOnboardings.Add(new TenantOnboarding
            {
                TenantId = tenantId, DeploymentProfileId = profileId, Status = "InProgress"
            });
            await seed.SaveChangesAsync();
            seed.TenantSubscriptions.Add(new TenantSubscription
            {
                TenantId = tenantId, PlanId = planId, Status = "Active",
                StartsAt = DateTime.UtcNow.AddDays(-1), CurrentPeriodEndsAt = DateTime.UtcNow.AddDays(30)
            });
            await seed.SaveChangesAsync();
        }

        string AccessToken()
        {
            var claims = new[]
            {
                new Claim("sub", userId.ToString()),
                new Claim("tenant_id", tenantId.ToString()),
                new Claim("company_id", companyId.ToString()),
                new Claim("role_id", roleId.ToString()),
                new Claim("role", "Administrator"),
                new Claim("permissions", permissions)
            };
            var credentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSecret)),
                SecurityAlgorithms.HmacSha256);
            var jwt = new JwtSecurityToken(
                issuer: JwtIssuer, audience: JwtIssuer, claims: claims,
                notBefore: DateTime.UtcNow.AddMinutes(-1),
                expires: DateTime.UtcNow.AddMinutes(5),
                signingCredentials: credentials);
            return new JwtSecurityTokenHandler().WriteToken(jwt);
        }

        using var environment = new ApiHostTestEnvironment(new Dictionary<string, string?>
        {
            ["Jwt__Secret"] = JwtSecret,
            ["Jwt__Issuer"] = JwtIssuer,
            ["ConnectionStrings__Default"] = db.ConnectionString,
            ["Frontend__Origin"] = "http://localhost:3000",
            ["Database__ApplyMigrationsOnStartup"] = "false",
            ["Security__RowLevelSecurity__Enabled"] = "false",
            ["Jobs__Enabled"] = "false"
        });
        using var factory = new TenantApiFactory(db.ConnectionString);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", AccessToken());

        var inherited = await client.PostAsJsonAsync("/api/v1/organisation/companies", new
        {
            Name = "Inherited currency subsidiary",
            RegistrationNo = "MULTI-ENTITY-001",
            FiscalYearStartMonth = 1
        });
        Assert.Equal(HttpStatusCode.Created, inherited.StatusCode);
        var inheritedBody = await inherited.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        var inheritedId = inheritedBody.GetProperty("id").GetGuid();

        var overridden = await client.PostAsJsonAsync("/api/v1/organisation/companies", new
        {
            Name = "Explicit currency subsidiary",
            RegistrationNo = "MULTI-ENTITY-002",
            Currency = "EUR",
            FunctionalCurrency = "GBP",
            FiscalYearStartMonth = 1
        });
        Assert.Equal(HttpStatusCode.Created, overridden.StatusCode);
        var overriddenBody = await overridden.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        var overriddenId = overriddenBody.GetProperty("id").GetGuid();

        await using var verify = db.NewContext(companyId, userId, tenantId);
        var inheritedCompany = await verify.Companies.IgnoreQueryFilters().SingleAsync(x => x.Id == inheritedId);
        Assert.Equal("ZWG", inheritedCompany.BaseCurrency);
        Assert.Equal("USD", inheritedCompany.FunctionalCurrency);

        var overriddenCompany = await verify.Companies.IgnoreQueryFilters().SingleAsync(x => x.Id == overriddenId);
        Assert.Equal("EUR", overriddenCompany.BaseCurrency);
        Assert.Equal("GBP", overriddenCompany.FunctionalCurrency);

        // The existing organisation screen sends only Currency. Preserve its historical
        // contract by applying a single supplied currency to both company currency fields.
        var singleCurrency = await client.PostAsJsonAsync("/api/v1/organisation/companies", new
        {
            Name = "Single currency subsidiary",
            RegistrationNo = "MULTI-ENTITY-003",
            Currency = "EUR",
            FiscalYearStartMonth = 1
        });
        Assert.Equal(HttpStatusCode.Created, singleCurrency.StatusCode);
        var singleCurrencyBody = await singleCurrency.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        var singleCurrencyId = singleCurrencyBody.GetProperty("id").GetGuid();
        var singleCurrencyCompany = await verify.Companies.IgnoreQueryFilters()
            .SingleAsync(x => x.Id == singleCurrencyId);
        Assert.Equal("EUR", singleCurrencyCompany.BaseCurrency);
        Assert.Equal("EUR", singleCurrencyCompany.FunctionalCurrency);
    }

}
