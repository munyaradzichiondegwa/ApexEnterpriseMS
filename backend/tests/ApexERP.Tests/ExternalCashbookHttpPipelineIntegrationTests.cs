using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ApexERP.Application.Security;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace ApexERP.Tests;

/// <summary>
/// Runs the actual API host so JWT validation, tenant membership, subscription entitlement,
/// permission filters and company scoping are exercised together rather than calling controllers directly.
/// </summary>
public sealed class ExternalCashbookHttpPipelineIntegrationTests
{
    private const string Issuer = "ApexERP.IntegrationTests";
    private const string JwtSecret = "ApexERP-HTTP-Integration-Test-Secret-Key-Only-Do-Not-Use-In-Production-2026";

    [PostgresFact]
    public async Task Http_pipeline_enforces_authentication_permissions_and_legal_entity_scope()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyAId = Guid.NewGuid();
        var companyBId = Guid.NewGuid();
        var batchId = Guid.NewGuid();
        var planId = Guid.NewGuid();
        var roleAId = Guid.NewGuid();
        var roleBId = Guid.NewGuid();
        var noPermissionRoleId = Guid.NewGuid();
        var userAId = Guid.NewGuid();
        var userBId = Guid.NewGuid();
        var noPermissionUserId = Guid.NewGuid();
        var now = DateTime.UtcNow;
        var permissionJson = JsonSerializer.Serialize(new[] { Permissions.PublicSectorBudgetOverride });
        var noPermissionJson = "[]";
        var bytes = Encoding.UTF8.GetBytes("HTTP pipeline fixture");
        var fingerprint = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId, Name = "HTTP pipeline tenant", IsActive = true
            });
            seed.Companies.AddRange(
                new Company
                {
                    Id = companyAId, TenantId = tenantId, Name = "Legal entity A",
                    BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true
                },
                new Company
                {
                    Id = companyBId, TenantId = tenantId, Name = "Legal entity B",
                    BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true
                });
            seed.Roles.AddRange(
                new Role
                {
                    Id = roleAId, CompanyId = companyAId,
                    Name = "Cashbook reader A", PermissionsJson = permissionJson, IsSystemRole = false
                },
                new Role
                {
                    Id = roleBId, CompanyId = companyBId,
                    Name = "Cashbook reader B", PermissionsJson = permissionJson, IsSystemRole = false
                },
                new Role
                {
                    Id = noPermissionRoleId, CompanyId = companyAId,
                    Name = "Cashbook no permission", PermissionsJson = noPermissionJson, IsSystemRole = false
                });
            seed.Users.AddRange(
                TestUser(userAId, companyAId, roleAId, "entity-a"),
                TestUser(userBId, companyBId, roleBId, "entity-b"),
                TestUser(noPermissionUserId, companyAId, noPermissionRoleId, "no-permission"));
            seed.SubscriptionPlans.Add(new SubscriptionPlan
            {
                Id = planId, Code = "HTTP-TEST", Name = "HTTP test plan",
                Description = "Isolated API integration test plan",
                MaxSeats = 10, MaxCompanies = 5,
                ModuleCodesJson = JsonSerializer.Serialize(new[] { "ipsas24" }),
                Currency = "USD", IsActive = true, IsPubliclyAvailable = false
            });
            seed.TenantSubscriptions.Add(new TenantSubscription
            {
                TenantId = tenantId, PlanId = planId, Status = "Active",
                StartsAt = now.AddDays(-1), CurrentPeriodEndsAt = now.AddDays(30)
            });
            seed.TenantOnboardings.Add(new TenantOnboarding
            {
                TenantId = tenantId, Status = "Completed",
                CompletedStepsJson = "[\"company\",\"users\",\"subscription\"]",
                CompletedAt = now
            });
            seed.ExternalCashbookImportBatches.Add(new ExternalCashbookImportBatch
            {
                Id = batchId, CompanyId = companyAId,
                SourceSystemCode = "IFMIS", SourceSystemName = "IFMIS",
                SourceLedgerIdentifier = "LEDGER-HTTP", SourceAccountCode = "CASH-HTTP",
                StatementReference = "HTTP-STATEMENT-001", Currency = "USD",
                CreditsIncreaseBalance = true,
                PeriodStart = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                PeriodEnd = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc),
                OpeningBalance = 100m, ClosingBalance = 110m,
                TotalDebits = 0m, TotalCredits = 10m, TransactionCount = 1,
                OriginalFileName = "http-test.csv", MediaType = "text/csv",
                ParserVersion = "apex-ipsas24-cashbook-v1",
                Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
                ByteLength = bytes.LongLength, OriginalBytes = bytes,
                UploadedBy = userAId, UploadedAt = now,
                Status = ExternalCashbookImportStatus.PendingIndependentReview,
                CreatedBy = userAId
            });
            seed.ExternalCashbookImportedTransactions.Add(new ExternalCashbookImportedTransaction
            {
                CompanyId = companyAId, ImportBatchId = batchId,
                ExternalTransactionId = "HTTP-1", TransactionDate = now.Date,
                PostingDate = now.Date, SourceDocumentReference = "HTTP-REF-001",
                Description = "HTTP scope fixture", Debit = 0m, Credit = 10m,
                Currency = "USD", ExternalAccountCode = "CASH-HTTP",
                SourceLineNumber = 2, TransactionFingerprint = fingerprint,
                Status = ExternalCashbookTransactionStatus.Imported, CreatedBy = userAId
            });
            await seed.SaveChangesAsync();
        }

        using var factory = new TestApiFactory(db.ConnectionString);
        using var client = factory.CreateClient();
        var path = $"/api/v1/ipsas24/external-cashbooks/imports/{batchId:D}";

        using (var unauthenticated = await client.GetAsync(path))
            Assert.Equal(HttpStatusCode.Unauthorized, unauthenticated.StatusCode);

        using (var companyAResponse = await GetWithTokenAsync(client, path,
            CreateToken(userAId, companyAId, tenantId, roleAId, "Cashbook reader A", permissionJson)))
            Assert.Equal(HttpStatusCode.OK, companyAResponse.StatusCode);

        // Company B belongs to the same customer organisation, but a company switch must not
        // expose company A's import batch.
        using (var companyBResponse = await GetWithTokenAsync(client, path,
            CreateToken(userBId, companyBId, tenantId, roleBId, "Cashbook reader B", permissionJson)))
            Assert.Equal(HttpStatusCode.NotFound, companyBResponse.StatusCode);

        using (var deniedResponse = await GetWithTokenAsync(client, path,
            CreateToken(noPermissionUserId, companyAId, tenantId, noPermissionRoleId,
                "Cashbook no permission", noPermissionJson)))
            Assert.Equal(HttpStatusCode.Forbidden, deniedResponse.StatusCode);

        // Exercise the write endpoint through the real authorization filter as well.
        // A missing bearer token is rejected before the action, a same-tenant company
        // switch cannot act on another entity's batch, and a user without the permission
        // cannot submit the batch for review.
        var submitReviewPath = $"/api/v1/ipsas24/external-cashbooks/imports/{batchId:D}/submit-review";
        using (var unauthenticatedPost = await client.PostAsync(submitReviewPath, content: null))
            Assert.Equal(HttpStatusCode.Unauthorized, unauthenticatedPost.StatusCode);

        using (var companyBPost = await PostWithTokenAsync(client, submitReviewPath,
            CreateToken(userBId, companyBId, tenantId, roleBId, "Cashbook reader B", permissionJson)))
            Assert.Equal(HttpStatusCode.NotFound, companyBPost.StatusCode);

        using (var deniedPost = await PostWithTokenAsync(client, submitReviewPath,
            CreateToken(noPermissionUserId, companyAId, tenantId, noPermissionRoleId,
                "Cashbook no permission", noPermissionJson)))
            Assert.Equal(HttpStatusCode.Forbidden, deniedPost.StatusCode);
    }

    private static User TestUser(Guid id, Guid companyId, Guid roleId, string suffix) => new()
    {
        Id = id, CompanyId = companyId, RoleId = roleId,
        Email = $"http-pipeline.{suffix}@example.test", PasswordHash = "test-only",
        FirstName = "HTTP", LastName = suffix, IsActive = true
    };

    private static async Task<HttpResponseMessage> GetWithTokenAsync(HttpClient client, string path, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> PostWithTokenAsync(HttpClient client, string path, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private static string CreateToken(
        Guid userId, Guid companyId, Guid tenantId, Guid roleId, string roleName, string permissionsJson)
    {
        var claims = new[]
        {
            new Claim(JwtRegisteredClaimNames.Sub, userId.ToString("D")),
            new Claim("company_id", companyId.ToString("D")),
            new Claim("tenant_id", tenantId.ToString("D")),
            new Claim("role_id", roleId.ToString("D")),
            new Claim("role", roleName),
            new Claim("permissions", permissionsJson)
        };
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSecret));
        var token = new JwtSecurityToken(
            issuer: Issuer, audience: Issuer, claims: claims,
            notBefore: DateTime.UtcNow.AddMinutes(-1),
            expires: DateTime.UtcNow.AddMinutes(10),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private sealed class TestApiFactory : WebApplicationFactory<Program>
    {
        private readonly string _connectionString;
        private readonly string? _previousJwtSecret;
        private readonly string? _previousConnectionString;
        private readonly string? _previousJwtIssuer;
        private readonly string? _previousJwtAudience;

        public TestApiFactory(string connectionString)
        {
            _connectionString = connectionString;
            // Minimal-host startup validates configuration before ConfigureWebHost callbacks
            // are applied. Supply the required values through the same environment provider
            // used by production, then restore the process environment when the host is disposed.
            _previousJwtSecret = Environment.GetEnvironmentVariable("Jwt__Secret");
            _previousConnectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Default");
            _previousJwtIssuer = Environment.GetEnvironmentVariable("Jwt__Issuer");
            _previousJwtAudience = Environment.GetEnvironmentVariable("Jwt__Audience");
            Environment.SetEnvironmentVariable("Jwt__Secret", JwtSecret);
            Environment.SetEnvironmentVariable("ConnectionStrings__Default", _connectionString);
            Environment.SetEnvironmentVariable("Jwt__Issuer", Issuer);
            Environment.SetEnvironmentVariable("Jwt__Audience", Issuer);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (!disposing) return;
            Environment.SetEnvironmentVariable("Jwt__Secret", _previousJwtSecret);
            Environment.SetEnvironmentVariable("ConnectionStrings__Default", _previousConnectionString);
            Environment.SetEnvironmentVariable("Jwt__Issuer", _previousJwtIssuer);
            Environment.SetEnvironmentVariable("Jwt__Audience", _previousJwtAudience);
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, configuration) =>
            {
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Default"] = _connectionString,
                    ["Jwt:Secret"] = JwtSecret,
                    ["Jwt:Issuer"] = Issuer,
                    ["Jwt:Audience"] = Issuer,
                    ["Frontend:Origin"] = "http://localhost:3000",
                    ["Database:ApplyMigrationsOnStartup"] = "false",
                    ["Security:RowLevelSecurity:Enabled"] = "false",
                    ["Jobs:Enabled"] = "false"
                });
            });
            builder.ConfigureServices(services =>
            {
                var hosted = services.Where(x => x.ServiceType == typeof(IHostedService) &&
                    x.ImplementationType?.Name is "TenantLifecycleDispatcher" or "ScheduledJobRunner").ToArray();
                foreach (var descriptor in hosted) services.Remove(descriptor);
            });
        }
    }
}
