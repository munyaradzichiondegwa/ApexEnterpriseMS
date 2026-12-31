using ApexERP.Tests;
using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Cryptography;
using System.Text;
using ApexERP.Application.Security;
using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Xunit;

namespace ApexERP.Tests
{
    /// <summary>
    /// Integration tests against a REAL PostgreSQL database. They run only when APEX_TEST_DB is set to a connection string
    /// whose user may create databases and roles (CREATEDB and CREATEROLE, or a superuser; for example "Host=localhost;Username=postgres;Password=...;Database=postgres");
    /// otherwise they are skipped. Each test creates a throw-away database, applies the repository's real EF migrations to it
    /// (so these tests also prove the migrations apply), and drops it afterwards.
    /// </summary>
    public sealed class PostgresFactAttribute : FactAttribute
    {
        public const string EnvironmentVariable = "APEX_TEST_DB";

        public PostgresFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(EnvironmentVariable)))
                Skip = $"Set {EnvironmentVariable} to a PostgreSQL connection string to run the integration tests.";
        }
    }

    internal sealed class TestDb : IAsyncDisposable
    {
        private readonly string _serverConnection;
        private readonly string _name;
        private string? _rlsRole;
        public string ConnectionString { get; }

        private TestDb(string serverConnection, string name)
        {
            _serverConnection = serverConnection;
            _name = name;
            ConnectionString = new NpgsqlConnectionStringBuilder(serverConnection) { Database = name }.ConnectionString;
        }

        public static async Task<TestDb> CreateAsync(string? targetMigration = null)
        {
            var server = Environment.GetEnvironmentVariable(PostgresFactAttribute.EnvironmentVariable)!;
            var name = "apex_it_" + Guid.NewGuid().ToString("N");
            await Execute(server, $"CREATE DATABASE \"{name}\"");

            var db = new TestDb(server, name);
            try
            {
                await using var ctx = db.NewContext(null);
                await ctx.Database.GetService<IMigrator>().MigrateAsync(targetMigration);  // apply the real migration chain or stop at a requested baseline
                return db;
            }
            catch
            {
                await db.DisposeAsync();            // do not leave an orphaned database when migration fails
                throw;
            }
        }

        /// <summary>A context scoped to one company (null = no tenant, which must see nothing).</summary>
        public ApexErpDbContext NewContext(Guid? companyId, Guid? userId = null, Guid? tenantId = null)
        {
            var options = new DbContextOptionsBuilder<ApexErpDbContext>().UseNpgsql(ConnectionString).Options;
            return new ApexErpDbContext(options)
            {
                CurrentCompanyId = companyId,
                CurrentTenantId = tenantId,
                CurrentUserId = userId
            };
        }

        public async Task ExecuteDatabaseAsync(string sql) => await Execute(ConnectionString, sql);

        public async Task CreateReadOnlyRlsRoleAsync(string role)
        {
            _rlsRole = role;
            await Execute(_serverConnection, $"CREATE ROLE \"{role}\" NOLOGIN NOBYPASSRLS");
            await Execute(_serverConnection, $"GRANT CONNECT ON DATABASE \"{_name}\" TO \"{role}\"");
            await Execute(ConnectionString, $"GRANT USAGE ON SCHEMA public TO \"{role}\"");
            await Execute(ConnectionString, $"GRANT SELECT ON ALL TABLES IN SCHEMA public TO \"{role}\"");
            await Execute(ConnectionString, $"REVOKE ALL ON TABLE public.\"ApexRlsContextSigningKeys\" FROM \"{role}\"");
            await Execute(ConnectionString, $"REVOKE ALL ON TABLE public.\"__EFMigrationsHistory\" FROM \"{role}\"");
            await Execute(ConnectionString, $"GRANT EXECUTE ON FUNCTION public.apex_rls_context_valid() TO \"{role}\"");
            await Execute(ConnectionString, $"GRANT EXECUTE ON FUNCTION public.apex_rls_bypass_allowed() TO \"{role}\"");
            await Execute(ConnectionString, $"GRANT EXECUTE ON FUNCTION public.apex_rls_allowed(uuid) TO \"{role}\"");
        }

        public async Task CreateRuntimeRlsRoleBeforeHardeningAsync(string role)
        {
            _rlsRole = role;
            await Execute(_serverConnection, $"CREATE ROLE \"{role}\" NOLOGIN NOBYPASSRLS");
            await Execute(_serverConnection, $"GRANT CONNECT ON DATABASE \"{_name}\" TO \"{role}\"");
            var login = new NpgsqlConnectionStringBuilder(_serverConnection).Username;
            await Execute(_serverConnection, $"GRANT \"{role}\" TO \"{login}\" WITH ADMIN FALSE, INHERIT FALSE, SET TRUE");
            await Execute(ConnectionString, $"GRANT USAGE ON SCHEMA public TO \"{role}\"");
            // Simulate the current production runtime grants. The hardening script
            // must revoke access to migration history and signing material.
            await Execute(ConnectionString, $"GRANT SELECT ON ALL TABLES IN SCHEMA public TO \"{role}\"");
        }

        public async Task<bool> ConnectionUserCanSetRoleAsync(string role)
        {
            var login = new NpgsqlConnectionStringBuilder(_serverConnection).Username;
            await using var connection = new NpgsqlConnection(_serverConnection);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = @"
                SELECT COALESCE((
                    SELECT m.set_option AND NOT m.inherit_option AND NOT m.admin_option
                    FROM pg_auth_members m
                    JOIN pg_roles granted ON granted.oid = m.roleid
                    JOIN pg_roles member ON member.oid = m.member
                    WHERE granted.rolname = @role
                      AND member.rolname = @login
                ), false)";
            if (string.IsNullOrWhiteSpace(login))
                throw new InvalidOperationException("The PostgreSQL test connection must specify a login role.");
            command.Parameters.AddWithValue("@role", role);
            command.Parameters.AddWithValue("@login", login);
            return (bool)(await command.ExecuteScalarAsync())!;
        }

        internal const string RlsContextSigningKey = "ci-only-apexerp-rls-context-key-2026-12-11";

        public async Task SeedRlsContextSigningKeyAsync()
        {
            await Execute(ConnectionString, $"""
                UPDATE public."ApexRlsContextSigningKeys"
                SET "IsActive" = false
                WHERE "KeyId" <> 'ci-test';
                INSERT INTO public."ApexRlsContextSigningKeys" ("KeyId", "Secret", "IsActive", "CreatedAt")
                VALUES ('ci-test', convert_to('{RlsContextSigningKey}', 'UTF8'), true, now())
                ON CONFLICT ("KeyId") DO UPDATE
                SET "Secret" = EXCLUDED."Secret", "IsActive" = true, "CreatedAt" = now();
                """);
        }

        internal static async Task SetRlsContextAsync(
            NpgsqlConnection connection, Guid? tenant, Guid? company, Guid? user = null, bool bypass = false)
        {
            var tenantValue = tenant?.ToString("D") ?? string.Empty;
            var companyValue = company?.ToString("D") ?? string.Empty;
            var userValue = user?.ToString("D") ?? string.Empty;
            var bypassValue = bypass ? "on" : "off";
            var expiresValue = DateTimeOffset.UtcNow.AddMinutes(30).ToUnixTimeSeconds()
                .ToString(CultureInfo.InvariantCulture);
            var payload = string.Join("|", "v1", tenantValue, companyValue, userValue, bypassValue, expiresValue);
            var signature = Convert.ToHexString(HMACSHA256.HashData(
                Encoding.UTF8.GetBytes(RlsContextSigningKey), Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();

            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT set_config('app.company_id', @company, false),
                       set_config('app.tenant_id', @tenant, false),
                       set_config('app.user_id', @user, false),
                       set_config('app.rls_bypass', @bypass, false),
                       set_config('app.context_expires_at', @expires, false),
                       set_config('app.context_signature', @signature, false)
                """;
            command.Parameters.AddWithValue("@company", companyValue);
            command.Parameters.AddWithValue("@tenant", tenantValue);
            command.Parameters.AddWithValue("@user", userValue);
            command.Parameters.AddWithValue("@bypass", bypassValue);
            command.Parameters.AddWithValue("@expires", expiresValue);
            command.Parameters.AddWithValue("@signature", signature);
            await command.ExecuteNonQueryAsync();
        }

        public async ValueTask DisposeAsync()
        {
            NpgsqlConnection.ClearAllPools();
            await Execute(_serverConnection, $"DROP DATABASE IF EXISTS \"{_name}\" WITH (FORCE)");
            if (_rlsRole != null)
            {
                // The RLS runtime-role test grants membership to the database login.
                // Dropping the test database removes database-local grants, but role
                // membership is cluster-wide and must be revoked before the role drops.
                var loginRole = new NpgsqlConnectionStringBuilder(_serverConnection).Username;
                await Execute(_serverConnection, $"REVOKE \"{_rlsRole}\" FROM \"{loginRole}\"");
                await Execute(_serverConnection, $"DROP ROLE IF EXISTS \"{_rlsRole}\"");
            }
        }

        private static async Task Execute(string connectionString, string sql)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync();
        }
    }

    public class PostgresIntegrationTests
    {
        private static readonly DateTime Oct15 = new(2026, 10, 15, 0, 0, 0, DateTimeKind.Utc);

        private static GlPostingService Gl(ApexErpDbContext db, bool allowSelfApproval = false) =>
            new(db, new AuditService(db), new JournalControlOptions { AllowSelfApproval = allowSelfApproval });

        private static GlLineRequest Dr(Guid account, decimal amount, Guid? fund = null, Guid? grant = null, Guid? costCentre = null) =>
            new(account, amount, 0m, "USD", 1m, costCentre, "test", fund, grant);

        private static GlLineRequest Cr(Guid account, decimal amount, Guid? fund = null, Guid? grant = null, Guid? costCentre = null) =>
            new(account, 0m, amount, "USD", 1m, costCentre, "test", fund, grant);

        private static async Task<(Guid Cash, Guid Revenue)> SeedAccountsAsync(TestDb db, Guid company)
        {
            await using var ctx = db.NewContext(company);
            var cash = new GlAccount { CompanyId = company, Code = "1000", Name = "Cash", Type = GlAccountType.Asset };
            var revenue = new GlAccount { CompanyId = company, Code = "4000", Name = "Revenue", Type = GlAccountType.Income };
            ctx.GlAccounts.AddRange(cash, revenue);
            await ctx.SaveChangesAsync();
            return (cash.Id, revenue.Id);
        }

        private static async Task<JournalEntry> PostAsync(TestDb db, Guid company, DateTime date, params GlLineRequest[] lines)
        {
            await using var ctx = db.NewContext(company);
            return await Gl(ctx).PostAsync(company, date, JournalSource.Manual, "test", null, lines);
        }

        [PostgresFact]
        public async Task Payroll_currency_migration_fails_closed_when_existing_payroll_rows_are_present()
        {
            await using var db = await TestDb.CreateAsync(
                "20261127210000_AddWorkflowApprovalAmountAndFundCentre");

            var payrollId = Guid.NewGuid();
            var companyId = Guid.NewGuid();
            await db.ExecuteDatabaseAsync($"""
                INSERT INTO public."PayrollRuns"
                    ("Id", "PeriodMonth", "PeriodYear", "Status", "CreatedAt", "CompanyId")
                VALUES
                    ('{payrollId}', 1, 2026, 0, NOW(), '{companyId}');
                """);

            await using (var ctx = db.NewContext(null))
            {
                var exception = await Assert.ThrowsAsync<PostgresException>(
                    () => ctx.Database.MigrateAsync());
                Assert.Equal("P0001", exception.SqlState);
                Assert.Contains("PayrollRuns contains existing rows", exception.MessageText);
            }

            await using var connection = new NpgsqlConnection(db.ConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT COUNT(*)
                FROM information_schema.columns
                WHERE table_schema = 'public'
                  AND table_name = 'PayrollRuns'
                  AND column_name = 'Currency';
                """;
            var columnCount = Convert.ToInt64(await command.ExecuteScalarAsync());
            Assert.Equal(0L, columnCount);
        }

        // ---- Customer organisation isolation: a tenant can see its companies, never another customer's -------------------------------

        [PostgresFact]
        public async Task Customer_organisation_filter_only_exposes_companies_owned_by_the_current_tenant()
        {
            await using var db = await TestDb.CreateAsync();
            var tenantA = Guid.NewGuid();
            var tenantB = Guid.NewGuid();
            var companyA1 = Guid.NewGuid();
            var companyA2 = Guid.NewGuid();
            var companyB1 = Guid.NewGuid();
            var memberUserId = Guid.NewGuid();
            var unrelatedUserId = Guid.NewGuid();

            await using (var seed = db.NewContext(null))
            {
                seed.CustomerOrganisations.AddRange(
                    new CustomerOrganisation { Id = tenantA, Name = "Tenant A" },
                    new CustomerOrganisation { Id = tenantB, Name = "Tenant B" });
                seed.Companies.AddRange(
                    new Company { Id = companyA1, TenantId = tenantA, Name = "A - Parent" },
                    new Company { Id = companyA2, TenantId = tenantA, Name = "A - Subsidiary", ParentCompanyId = companyA1 },
                    new Company { Id = companyB1, TenantId = tenantB, Name = "B - Company" });
                await seed.SaveChangesAsync();
            }

            await using (var noTenant = db.NewContext(null))
            {
                Assert.Empty(await noTenant.CustomerOrganisations.ToListAsync());
                Assert.Empty(await noTenant.Companies.ToListAsync());
            }

            await using (var tenantContext = db.NewContext(companyA1, tenantId: tenantA))
            {
                var organisations = await tenantContext.CustomerOrganisations.ToListAsync();
                var companies = await tenantContext.Companies.OrderBy(c => c.Name).ToListAsync();

                Assert.Single(organisations);
                Assert.Equal(tenantA, organisations[0].Id);
                Assert.Equal(new[] { companyA1, companyA2 }, companies.Select(c => c.Id).ToArray());
                Assert.DoesNotContain(companies, c => c.TenantId == tenantB);
            }

            await using (var otherTenant = db.NewContext(companyB1, tenantId: tenantB))
            {
                Assert.Single(await otherTenant.Companies.ToListAsync());
                Assert.Equal(tenantB, (await otherTenant.Companies.SingleAsync()).TenantId);
            }
        }

        [PostgresFact]
        public async Task External_group_parent_requires_recorded_consent_without_expanding_visible_company_graph()
        {
            await using var db = await TestDb.CreateAsync();
            var tenantA = Guid.NewGuid();
            var tenantB = Guid.NewGuid();
            var caller = Guid.NewGuid();
            var tenantAChild = Guid.NewGuid();
            var childWithExternalParent = Guid.NewGuid();
            var consentingParent = Guid.NewGuid();
            var unlinkedParent = Guid.NewGuid();
            var cyclicParent = Guid.NewGuid();
            var foreignChild = Guid.NewGuid();

            await using (var seed = db.NewContext(null))
            {
                seed.CustomerOrganisations.AddRange(
                    new CustomerOrganisation { Id = tenantA, Name = "Group tenant A" },
                    new CustomerOrganisation { Id = tenantB, Name = "Group tenant B" });
                seed.Companies.AddRange(
                    new Company { Id = caller, TenantId = tenantA, Name = "Independent customer" },
                    new Company { Id = tenantAChild, TenantId = tenantA, Name = "Tenant A subsidiary", ParentCompanyId = caller },
                    new Company { Id = childWithExternalParent, TenantId = tenantA, Name = "Tenant child with external parent", ParentCompanyId = consentingParent },
                    new Company { Id = consentingParent, TenantId = tenantB, Name = "Consenting parent" },
                    new Company { Id = unlinkedParent, TenantId = tenantB, Name = "Unlinked parent" },
                    new Company { Id = cyclicParent, TenantId = tenantB, Name = "Cyclic parent", ParentCompanyId = caller },
                    new Company { Id = foreignChild, TenantId = tenantB, Name = "Foreign child", ParentCompanyId = caller });
                seed.Customers.Add(new Customer
                {
                    CompanyId = consentingParent,
                    Code = "LINK-CALLER",
                    Name = "Caller company",
                    LinkedCompanyId = caller
                });
                await seed.SaveChangesAsync();
            }

            await using var context = db.NewContext(caller, tenantId: tenantA);
            var scope = new GroupScopeService(context);

            var visible = await scope.GetVisibleCompanyIdsAsync(caller);
            Assert.Equal(new[] { caller, tenantAChild }.OrderBy(x => x).ToArray(), visible.OrderBy(x => x).ToArray());
            Assert.DoesNotContain(consentingParent, visible);
            Assert.DoesNotContain(foreignChild, visible);

            var consolidation = new ConsolidationService(context, new ReportingService(context), scope);
            var consolidatedGroup = await consolidation.GetGroupStructureAsync(caller);
            Assert.Equal(new[] { caller, tenantAChild }.OrderBy(x => x).ToArray(), consolidatedGroup.Select(x => x.Id).OrderBy(x => x).ToArray());

            await using var childContext = db.NewContext(childWithExternalParent, tenantId: tenantA);
            var childScope = new GroupScopeService(childContext);
            var childVisible = await childScope.GetVisibleCompanyIdsAsync(childWithExternalParent);
            Assert.Equal(new[] { childWithExternalParent }, childVisible.OrderBy(x => x).ToArray());
            Assert.DoesNotContain(consentingParent, childVisible);

            Assert.Null(await scope.ValidateStructureChangeAsync(caller, caller, consentingParent));

            var consentError = await scope.ValidateStructureChangeAsync(caller, caller, unlinkedParent);
            Assert.NotNull(consentError);
            Assert.Contains("has not registered", consentError);

            var cycleError = await scope.ValidateStructureChangeAsync(caller, caller, cyclicParent);
            Assert.NotNull(cycleError);
            Assert.Contains("circular", cycleError);
        }

        [PostgresFact]
        public async Task Tenant_capacity_lock_requires_a_transaction_and_serialises_same_tenant_purpose()
        {
            await using var db = await TestDb.CreateAsync();
            var tenantId = Guid.NewGuid();
            var key = $"{tenantId:N}:seat-limit";

            await using var first = db.NewContext(null);
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => first.AcquireTenantCapacityLockAsync(tenantId, "seat-limit"));

            await using var firstTransaction = await first.Database.BeginTransactionAsync();
            await first.AcquireTenantCapacityLockAsync(tenantId, "seat-limit");

            await using var second = db.NewContext(null);
            await using var secondTransaction = await second.Database.BeginTransactionAsync();
            await using (var command = new NpgsqlCommand(
                "SELECT pg_try_advisory_xact_lock(hashtextextended(@key, 0))",
                (NpgsqlConnection)second.Database.GetDbConnection(),
                (NpgsqlTransaction)second.Database.CurrentTransaction!.GetDbTransaction()))
            {
                command.Parameters.AddWithValue("key", key);
                var acquired = (bool)(await command.ExecuteScalarAsync())!;
                Assert.False(acquired); // another transaction holds the same tenant/purpose lock
            }

            await secondTransaction.RollbackAsync();
            await firstTransaction.CommitAsync();

            await using var third = db.NewContext(null);
            await using var thirdTransaction = await third.Database.BeginTransactionAsync();
            await third.AcquireTenantCapacityLockAsync(tenantId, "seat-limit");
            await thirdTransaction.CommitAsync();
        }

        // ---- PostgreSQL RLS: exercise policies as a non-owner, non-BYPASSRLS role -------------------------------

        [PostgresFact]
        public async Task Row_level_security_fails_closed_and_enforces_tenant_and_company_boundaries()
        {
            await using var db = await TestDb.CreateAsync();
            var tenantA = Guid.NewGuid();
            var tenantB = Guid.NewGuid();
            var companyA1 = Guid.NewGuid();
            var companyA2 = Guid.NewGuid();
            var companyB1 = Guid.NewGuid();
            var memberUserId = Guid.NewGuid();
            var unrelatedUserId = Guid.NewGuid();
            Guid cashA1Id;
            Guid cashB1Id;

            await using (var seed = db.NewContext(null))
            {
                seed.CustomerOrganisations.AddRange(
                    new CustomerOrganisation { Id = tenantA, Name = "RLS Tenant A" },
                    new CustomerOrganisation { Id = tenantB, Name = "RLS Tenant B" });
                seed.Companies.AddRange(
                    new Company { Id = companyA1, TenantId = tenantA, Name = "RLS A1" },
                    new Company { Id = companyA2, TenantId = tenantA, Name = "RLS A2" },
                    new Company { Id = companyB1, TenantId = tenantB, Name = "RLS B1" });
                var homeRole = new Role { CompanyId = companyA1, Name = "Home role", IsSystemRole = true, PermissionsJson = "[\"*\"]" };
                var subsidiaryRole = new Role { CompanyId = companyA2, Name = "Subsidiary role", IsSystemRole = true, PermissionsJson = "[\"*\"]" };
                seed.Roles.AddRange(homeRole, subsidiaryRole);
                seed.Users.AddRange(
                    new User { Id = memberUserId, CompanyId = companyA1, Email = "rls-member@example.com", PasswordHash = "test", FirstName = "RLS", LastName = "Member", RoleId = homeRole.Id, IsActive = true },
                    new User { Id = unrelatedUserId, CompanyId = companyA1, Email = "rls-unrelated@example.com", PasswordHash = "test", FirstName = "RLS", LastName = "Unrelated", RoleId = homeRole.Id, IsActive = true });
                seed.CompanyMemberships.Add(new CompanyMembership
                {
                    CompanyId = companyA2, UserId = memberUserId, RoleId = subsidiaryRole.Id,
                    MembershipRole = "Subsidiary role", IsActive = true, ValidFrom = DateTime.UtcNow
                });

                // WorkflowApprovals has its own CompanyId and a parent WorkflowRequest.
                // Seed both cross-company mismatches so RLS must enforce both scopes.
                var workflowA = new WorkflowRequest
                {
                    CompanyId = companyA1, RequestType = "RlsProbe", ReferenceId = Guid.NewGuid(),
                    ReferenceTable = "RlsProbe", SubmittedBy = memberUserId
                };
                var workflowB = new WorkflowRequest
                {
                    CompanyId = companyB1, RequestType = "RlsProbe", ReferenceId = Guid.NewGuid(),
                    ReferenceTable = "RlsProbe", SubmittedBy = memberUserId
                };
                seed.WorkflowRequests.AddRange(workflowA, workflowB);
                seed.WorkflowApprovals.AddRange(
                    new WorkflowApproval
                    {
                        CompanyId = companyA1, WorkflowRequestId = workflowA.Id,
                        Tier = 1, ApproverId = memberUserId, Approved = true
                    },
                    new WorkflowApproval
                    {
                        CompanyId = companyB1, WorkflowRequestId = workflowA.Id,
                        Tier = 1, ApproverId = memberUserId, Approved = true
                    },
                    new WorkflowApproval
                    {
                        CompanyId = companyA1, WorkflowRequestId = workflowB.Id,
                        Tier = 1, ApproverId = memberUserId, Approved = true
                    });
                var plan = new SubscriptionPlan { Id = Guid.NewGuid(), Code = "RLS-TEST", Name = "RLS test", MaxSeats = 10, MaxCompanies = 5, ModuleCodesJson = "[\"*\"]", Currency = "USD", IsActive = true };
                seed.SubscriptionPlans.Add(plan);
                seed.TenantSubscriptions.AddRange(
                    new TenantSubscription { TenantId = tenantA, PlanId = plan.Id, Status = "Active" },
                    new TenantSubscription { TenantId = tenantB, PlanId = plan.Id, Status = "Active" });
                seed.TenantJurisdictions.AddRange(
                    new TenantJurisdiction { TenantId = tenantA, CompanyId = companyA1, CountryCode = "ZW", FunctionalCurrency = "ZWG" },
                    new TenantJurisdiction { TenantId = tenantA, CompanyId = companyA2, CountryCode = "ZW", FunctionalCurrency = "ZWG" },
                    new TenantJurisdiction { TenantId = tenantB, CompanyId = companyB1, CountryCode = "ZW", FunctionalCurrency = "ZWG" });
                var cashA1 = new GlAccount { CompanyId = companyA1, Code = "RLS1000", Name = "A1 Cash", Type = GlAccountType.Asset };
                var cashA2 = new GlAccount { CompanyId = companyA2, Code = "RLS1000", Name = "A2 Cash", Type = GlAccountType.Asset };
                var cashB1 = new GlAccount { CompanyId = companyB1, Code = "RLS1000", Name = "B1 Cash", Type = GlAccountType.Asset };
                seed.GlAccounts.AddRange(cashA1, cashA2, cashB1);
                await seed.SaveChangesAsync();
                cashA1Id = cashA1.Id;
                cashB1Id = cashB1.Id;
                seed.AuditEvidenceReferences.AddRange(
                    new AuditEvidenceReference { CompanyId = companyA1, EntityType = "JournalEntry", EntityId = Guid.NewGuid(), FileName = "a1.pdf", ContentType = "application/pdf", Content = new byte[] { 1 }, SizeBytes = 1, Sha256 = "A1" },
                    new AuditEvidenceReference { CompanyId = companyA2, EntityType = "JournalEntry", EntityId = Guid.NewGuid(), FileName = "a2.pdf", ContentType = "application/pdf", Content = new byte[] { 2 }, SizeBytes = 1, Sha256 = "A2" },
                    new AuditEvidenceReference { CompanyId = companyB1, EntityType = "JournalEntry", EntityId = Guid.NewGuid(), FileName = "b1.pdf", ContentType = "application/pdf", Content = new byte[] { 3 }, SizeBytes = 1, Sha256 = "B1" });
                seed.JobExecutions.AddRange(
                    new JobExecution { CompanyId = companyA1, JobCode = "rls.probe", RunKey = "A1" },
                    new JobExecution { CompanyId = companyA2, JobCode = "rls.probe", RunKey = "A2" },
                    new JobExecution { CompanyId = companyB1, JobCode = "rls.probe", RunKey = "B1" });
                seed.TenantLifecycleJobs.AddRange(
                    new TenantLifecycleJob { TenantId = tenantA, JobType = "RLS probe", RequestedBy = "test", Status = "Queued" },
                    new TenantLifecycleJob { TenantId = tenantB, JobType = "RLS probe", RequestedBy = "test", Status = "Queued" });
                await seed.SaveChangesAsync();
            }

            // Seed one balanced journal in each tenant before enabling RLS. The same
            // parent/child rows are queried directly as a non-owner NOBYPASSRLS role.
            await PostAsync(db, companyA1, Oct15, Dr(cashA1Id, 10m), Cr(cashA1Id, 10m));
            await PostAsync(db, companyB1, Oct15, Dr(cashB1Id, 20m), Cr(cashB1Id, 20m));

            var rlsSql = ReadRepositoryFile("backend/database/hardening/002_row_level_security.sql");
            await db.ExecuteDatabaseAsync(rlsSql);
            await db.SeedRlsContextSigningKeyAsync();

            var role = "apex_rls_" + Guid.NewGuid().ToString("N");
            await db.CreateReadOnlyRlsRoleAsync(role);

            await using var connection = new NpgsqlConnection(db.ConnectionString);
            await connection.OpenAsync();
            try
            {
                await using (var setRole = connection.CreateCommand())
                {
                    setRole.CommandText = $"SET ROLE \"{role}\"";
                    await setRole.ExecuteNonQueryAsync();
                }

                async Task<long> CountAsync(string table)
                {
                    await using var command = connection.CreateCommand();
                    command.CommandText = $"SELECT COUNT(*) FROM \"{table}\"";
                    return (long)(await command.ExecuteScalarAsync())!;
                }

                Task SetContextAsync(Guid? tenant, Guid? company, Guid? user = null, bool bypass = false) =>
                    TestDb.SetRlsContextAsync(connection, tenant, company, user, bypass);

                // A normal application role is not the table owner, is not a superuser and cannot bypass RLS.
                await using (var roleCheck = connection.CreateCommand())
                {
                    roleCheck.CommandText = "SELECT rolsuper, rolbypassrls FROM pg_roles WHERE rolname = current_user";
                    await using var reader = await roleCheck.ExecuteReaderAsync();
                    Assert.True(await reader.ReadAsync());
                    Assert.False(reader.GetBoolean(0));
                    Assert.False(reader.GetBoolean(1));
                }

                Assert.Equal(0L, await CountAsync("Companies"));
                Assert.Equal(0L, await CountAsync("CustomerOrganisations"));
                Assert.Equal(0L, await CountAsync("GlAccounts"));
                Assert.Equal(0L, await CountAsync("JournalEntries"));
                Assert.Equal(0L, await CountAsync("JournalLines"));
                Assert.Equal(0L, await CountAsync("WorkflowApprovals"));
                Assert.Equal(0L, await CountAsync("TenantSubscriptions"));
                Assert.Equal(0L, await CountAsync("TenantJurisdictions"));
                Assert.Equal(0L, await CountAsync("AuditEvidenceReferences"));
                Assert.Equal(0L, await CountAsync("JobExecutions"));
                Assert.Equal(0L, await CountAsync("TenantLifecycleJobs"));

                // Setting a raw bypass GUC must not create a valid signed system context.
                await using (var forgedBypass = connection.CreateCommand())
                {
                    forgedBypass.CommandText = "SELECT set_config('app.rls_bypass', 'on', false)";
                    await forgedBypass.ExecuteNonQueryAsync();
                }
                Assert.Equal(0L, await CountAsync("Companies"));

                await SetContextAsync(tenantA, companyA1);

                // Changing tenant or company GUCs after signing invalidates the complete context.
                await using (var forgedTenant = connection.CreateCommand())
                {
                    forgedTenant.CommandText = "SELECT set_config('app.tenant_id', @tenant, false)";
                    forgedTenant.Parameters.AddWithValue("@tenant", tenantB.ToString("D"));
                    await forgedTenant.ExecuteNonQueryAsync();
                }
                Assert.Equal(0L, await CountAsync("Companies"));

                await SetContextAsync(tenantA, companyA1);
                await using (var forgedCompany = connection.CreateCommand())
                {
                    forgedCompany.CommandText = "SELECT set_config('app.company_id', @company, false)";
                    forgedCompany.Parameters.AddWithValue("@company", companyB1.ToString("D"));
                    await forgedCompany.ExecuteNonQueryAsync();
                }
                Assert.Equal(0L, await CountAsync("GlAccounts"));

                await SetContextAsync(tenantA, companyA1);
                Assert.Equal(2L, await CountAsync("Companies"));                 // all legal entities in this tenant
                Assert.Equal(1L, await CountAsync("CustomerOrganisations"));    // only this tenant
                Assert.Equal(1L, await CountAsync("GlAccounts"));                // only the selected company
                Assert.Equal(1L, await CountAsync("JournalEntries"));            // parent is tenant/company scoped
                Assert.Equal(2L, await CountAsync("JournalLines"));              // child rows inherit the parent scope
                Assert.Equal(1L, await CountAsync("WorkflowApprovals"));           // child and parent company scopes must both match
                Assert.Equal(1L, await CountAsync("TenantSubscriptions"));      // tenant-only records follow tenant identity
                Assert.Equal(1L, await CountAsync("TenantJurisdictions"));      // tenant + selected company
                Assert.Equal(1L, await CountAsync("AuditEvidenceReferences"));    // uploaded file bytes are company-scoped
                Assert.Equal(1L, await CountAsync("JobExecutions"));               // scheduled-job execution records are company-scoped
                Assert.Equal(1L, await CountAsync("TenantLifecycleJobs"));         // platform worker queue is tenant-scoped

                await SetContextAsync(tenantA, companyA2);
                Assert.Equal(2L, await CountAsync("Companies"));
                Assert.Equal(1L, await CountAsync("CustomerOrganisations"));
                Assert.Equal(1L, await CountAsync("GlAccounts"));                // company A2 only
                Assert.Equal(0L, await CountAsync("JournalEntries"));
                Assert.Equal(0L, await CountAsync("JournalLines"));
                Assert.Equal(0L, await CountAsync("WorkflowApprovals"));
                Assert.Equal(1L, await CountAsync("TenantSubscriptions"));
                Assert.Equal(1L, await CountAsync("TenantJurisdictions"));
                Assert.Equal(1L, await CountAsync("AuditEvidenceReferences"));
                Assert.Equal(1L, await CountAsync("JobExecutions"));
                Assert.Equal(1L, await CountAsync("TenantLifecycleJobs"));

                // A user can see their own identity in another company only while an active membership exists.
                await SetContextAsync(tenantA, companyA2, memberUserId);
                Assert.Equal(1L, await CountAsync("Users"));
                await SetContextAsync(tenantA, companyA2, unrelatedUserId);
                Assert.Equal(0L, await CountAsync("Users"));
                await using (var admin = db.NewContext(null))
                {
                    var membership = await admin.CompanyMemberships.IgnoreQueryFilters()
                        .SingleAsync(x => x.CompanyId == companyA2 && x.UserId == memberUserId);
                    membership.IsActive = false;
                    membership.ValidTo = DateTime.UtcNow;
                    await admin.SaveChangesAsync();
                }
                await SetContextAsync(tenantA, companyA2, memberUserId);
                Assert.Equal(0L, await CountAsync("Users"));

                await SetContextAsync(tenantB, companyA1);
                Assert.Equal(1L, await CountAsync("Companies"));                 // tenant B only
                Assert.Equal(1L, await CountAsync("CustomerOrganisations"));
                Assert.Equal(0L, await CountAsync("GlAccounts"));                // A1 does not belong to tenant B
                Assert.Equal(0L, await CountAsync("JournalEntries"));
                Assert.Equal(0L, await CountAsync("JournalLines"));
                Assert.Equal(0L, await CountAsync("WorkflowApprovals"));
                Assert.Equal(1L, await CountAsync("TenantSubscriptions"));
                Assert.Equal(0L, await CountAsync("TenantJurisdictions"));
                Assert.Equal(0L, await CountAsync("AuditEvidenceReferences"));
                Assert.Equal(0L, await CountAsync("JobExecutions"));
                Assert.Equal(1L, await CountAsync("TenantLifecycleJobs")); // tenant B's own platform job remains visible even though selected company is not in tenant B

                await SetContextAsync(null, null, bypass: true);
                Assert.Equal(3L, await CountAsync("Companies"));
                Assert.Equal(2L, await CountAsync("CustomerOrganisations"));
                Assert.Equal(3L, await CountAsync("GlAccounts"));
                Assert.Equal(3L, await CountAsync("WorkflowApprovals"));
                Assert.Equal(2L, await CountAsync("TenantSubscriptions"));
                Assert.Equal(3L, await CountAsync("TenantJurisdictions"));
                Assert.Equal(3L, await CountAsync("AuditEvidenceReferences"));
                Assert.Equal(3L, await CountAsync("JobExecutions"));
                Assert.Equal(2L, await CountAsync("TenantLifecycleJobs"));

                await using var flags = connection.CreateCommand();
                flags.CommandText = @"SELECT COUNT(*), bool_and(relrowsecurity), bool_and(relforcerowsecurity)
                    FROM pg_class
                    WHERE relname IN ('Companies', 'CustomerOrganisations', 'GlAccounts', 'AuditEvidenceReferences', 'JobExecutions', 'TenantLifecycleJobs')";
                await using var flagReader = await flags.ExecuteReaderAsync();
                Assert.True(await flagReader.ReadAsync());
                Assert.Equal(6L, flagReader.GetInt64(0));
                Assert.True(flagReader.GetBoolean(1));
                Assert.True(flagReader.GetBoolean(2));
            }
            finally
            {
                await using var reset = connection.CreateCommand();
                reset.CommandText = "RESET ROLE";
                await reset.ExecuteNonQueryAsync();
                NpgsqlConnection.ClearPool(connection);
            }
        }

        [PostgresFact]
        public async Task Rls_runtime_validation_and_full_rollback_cover_every_public_table()
        {
            await using var db = await TestDb.CreateAsync();
            var runtimeRole = "apex_rls_runtime_" + Guid.NewGuid().ToString("N");
            await db.CreateRuntimeRlsRoleBeforeHardeningAsync(runtimeRole);
            Assert.True(await db.ConnectionUserCanSetRoleAsync(runtimeRole));

            var enableSql = ReadRepositoryFile("backend/database/hardening/002_row_level_security.sql")
                .Replace("'apex_app'", $"'{runtimeRole}'", StringComparison.Ordinal);
            await db.ExecuteDatabaseAsync(enableSql);
            await db.SeedRlsContextSigningKeyAsync();

            var shortKey = await Assert.ThrowsAsync<PostgresException>(() =>
                db.ExecuteDatabaseAsync("""
                    INSERT INTO public."ApexRlsContextSigningKeys" ("KeyId", "Secret", "IsActive", "CreatedAt")
                    VALUES ('short-key-negative-test', convert_to('too-short', 'UTF8'), false, now());
                    """));
            Assert.Contains("CK_ApexRlsContextSigningKeys_SecretLength", shortKey.MessageText);

            var tenantId = Guid.NewGuid();
            var companyId = Guid.NewGuid();
            var userId = Guid.NewGuid();
            await using (var runtimeContext = db.NewContext(companyId, userId, tenantId))
            {
                await runtimeContext.Database.OpenConnectionAsync();
                var connection = (NpgsqlConnection)runtimeContext.Database.GetDbConnection();
                await TestDb.SetRlsContextAsync(connection, tenantId, companyId, userId);

                await using (var setRole = connection.CreateCommand())
                {
                    setRole.CommandText = "SET ROLE \"" + runtimeRole + "\"";
                    await setRole.ExecuteNonQueryAsync();
                }

                var ownerLoginRejected = await Assert.ThrowsAsync<InvalidOperationException>(
                    () => TenantSession.ValidateRuntimeRoleAsync(runtimeContext));
                Assert.Contains("authenticate directly as apex_app", ownerLoginRejected.Message);

                await using (var functionAcl = connection.CreateCommand())
                {
                    functionAcl.CommandText = """
                        SELECT
                            count(DISTINCT p.oid) AS helper_function_count,
                            count(*) FILTER (WHERE a.grantee = 0 AND a.privilege_type = 'EXECUTE') AS public_execute_grants,
                            bool_and(has_function_privilege(current_user, p.oid, 'EXECUTE')) AS runtime_execute_granted
                        FROM pg_proc p
                        JOIN pg_namespace n ON n.oid = p.pronamespace
                        CROSS JOIN LATERAL aclexplode(COALESCE(p.proacl, acldefault('f', p.proowner))) a
                        WHERE n.nspname = 'public'
                          AND p.proname IN ('apex_rls_context_valid', 'apex_rls_bypass_allowed', 'apex_rls_allowed')
                        """;
                    await using var aclReader = await functionAcl.ExecuteReaderAsync();
                    Assert.True(await aclReader.ReadAsync());
                    Assert.Equal(3L, aclReader.GetInt64(0));
                    Assert.Equal(0L, aclReader.GetInt64(1));
                    Assert.True(aclReader.GetBoolean(2));
                }

                await using (var resetRole = connection.CreateCommand())
                {
                    resetRole.CommandText = "RESET ROLE";
                    await resetRole.ExecuteNonQueryAsync();
                }
                await runtimeContext.Database.CloseConnectionAsync();
            }

            await db.ExecuteDatabaseAsync(
                ReadRepositoryFile("backend/database/hardening/002_row_level_security_disable.sql"));

            async Task<long> ScalarAsync(string sql)
            {
                await using var connection = new NpgsqlConnection(db.ConnectionString);
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = sql;
                return Convert.ToInt64(await command.ExecuteScalarAsync());
            }

            Assert.Equal(0L, await ScalarAsync("""
                SELECT COUNT(*)
                FROM pg_class c
                JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE n.nspname = 'public'
                  AND c.relkind IN ('r', 'p')
                  AND (c.relrowsecurity OR c.relforcerowsecurity);
                """));
            Assert.Equal(0L, await ScalarAsync(
                "SELECT COUNT(*) FROM pg_policies WHERE schemaname = 'public';"));
            Assert.Equal(0L, await ScalarAsync("""
                SELECT COUNT(*)
                FROM pg_proc p
                JOIN pg_namespace n ON n.oid = p.pronamespace
                WHERE n.nspname = 'public'
                  AND p.proname IN ('apex_rls_context_valid', 'apex_rls_bypass_allowed', 'apex_rls_allowed');
                """));
            Assert.Equal(0L, await ScalarAsync("""
                SELECT CASE WHEN to_regclass('public."ApexRlsContextSigningKeys"') IS NULL THEN 0 ELSE 1 END;
                """));
            Assert.Equal(0L, await ScalarAsync("""
                SELECT CASE WHEN c.relrowsecurity OR c.relforcerowsecurity THEN 1 ELSE 0 END
                FROM pg_class c
                WHERE c.oid = 'public."__EFMigrationsHistory"'::regclass;
                """));
            Assert.Equal(0L, await ScalarAsync($"""
                SELECT CASE WHEN has_table_privilege('{runtimeRole}', 'public."__EFMigrationsHistory"', 'SELECT')
                    THEN 1 ELSE 0 END;
                """));
        }

        private static string ReadRepositoryFile(string relativePath)
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory != null)
            {
                var candidate = Path.Combine(directory.FullName, relativePath.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(candidate)) return File.ReadAllText(candidate);
                directory = directory.Parent;
            }

            throw new FileNotFoundException($"Could not locate repository file '{relativePath}'.");
        }

        // ---- audit finding 9: tenant isolation fails closed ------------------------------------------------------------

        [PostgresFact]
        public async Task Tenant_filter_fails_closed_and_isolates_companies()
        {
            await using var db = await TestDb.CreateAsync();
            var a = Guid.NewGuid();
            var b = Guid.NewGuid();
            await SeedAccountsAsync(db, a);
            await SeedAccountsAsync(db, b);

            await using (var noTenant = db.NewContext(null))
                Assert.Empty(await noTenant.GlAccounts.ToListAsync());

            await using (var asA = db.NewContext(a))
            {
                var visible = await asA.GlAccounts.ToListAsync();
                Assert.Equal(2, visible.Count);
                Assert.All(visible, x => Assert.Equal(a, x.CompanyId));
            }

            await using (var everything = db.NewContext(null))
                Assert.Equal(4, await everything.GlAccounts.IgnoreQueryFilters().CountAsync());   // only an explicit opt-in sees all tenants
        }

        [PostgresFact]
        public async Task Journal_lines_are_scoped_through_their_required_journal_entry()
        {
            await using var db = await TestDb.CreateAsync();
            var companyA = Guid.NewGuid();
            var companyB = Guid.NewGuid();
            var (cashA, revenueA) = await SeedAccountsAsync(db, companyA);
            var (cashB, revenueB) = await SeedAccountsAsync(db, companyB);

            var entryA = await PostAsync(db, companyA, Oct15, Dr(cashA, 25m), Cr(revenueA, 25m));
            var entryB = await PostAsync(db, companyB, Oct15, Dr(cashB, 40m), Cr(revenueB, 40m));

            await using (var noCompany = db.NewContext(null))
            {
                Assert.Empty(await noCompany.JournalLines.ToListAsync());
                Assert.Empty(await noCompany.JournalEntries.Include(x => x.Lines).ToListAsync());
            }

            await using (var asA = db.NewContext(companyA))
            {
                var lines = await asA.JournalLines.Include(x => x.JournalEntry).ToListAsync();
                Assert.Equal(2, lines.Count);
                Assert.All(lines, line => Assert.Equal(companyA, line.JournalEntry!.CompanyId));
                var entries = await asA.JournalEntries.Include(x => x.Lines).ToListAsync();
                Assert.Single(entries);
                Assert.Equal(entryA.Id, entries[0].Id);
                Assert.Equal(2, entries[0].Lines.Count);
                Assert.DoesNotContain(lines, line => line.JournalEntryId == entryB.Id);
            }

            await using (var asB = db.NewContext(companyB))
            {
                var lines = await asB.JournalLines.Include(x => x.JournalEntry).ToListAsync();
                Assert.Equal(2, lines.Count);
                Assert.All(lines, line => Assert.Equal(companyB, line.JournalEntry!.CompanyId));
                var entries = await asB.JournalEntries.Include(x => x.Lines).ToListAsync();
                Assert.Single(entries);
                Assert.Equal(entryB.Id, entries[0].Id);
                Assert.Equal(2, entries[0].Lines.Count);
                Assert.DoesNotContain(lines, line => line.JournalEntryId == entryA.Id);
            }
        }

        // ---- audit finding 5: concurrency-safe numbering ---------------------------------------------------------------

        [PostgresFact]
        public async Task Concurrent_postings_receive_unique_gapless_journal_numbers()
        {
            await using var db = await TestDb.CreateAsync();
            var company = Guid.NewGuid();
            var (cash, revenue) = await SeedAccountsAsync(db, company);

            // 8 requests at once, 5 postings each, none of them pre-creating the period or number.
            await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
            {
                for (var i = 0; i < 5; i++)
                {
                    await using var ctx = db.NewContext(company);
                    await Gl(ctx).PostAsync(company, Oct15, JournalSource.Manual, "load", null, new[] { Dr(cash, 10m), Cr(revenue, 10m) });
                }
            }));

            await using var check = db.NewContext(company);
            var numbers = (await check.JournalEntries.Select(j => j.EntryNo).ToListAsync()).OrderBy(n => n).ToList();
            Assert.Equal(Enumerable.Range(1, 40).Select(n => $"JE-202610-{n:D5}").ToList(), numbers);
            Assert.Equal(1, await check.AccountingPeriods.CountAsync());
            Assert.Equal(400m, (await check.GlAccounts.SingleAsync(a => a.Id == cash)).CurrentBalance);   // atomic balance increments: none lost
        }

        // ---- audit findings 4 and 6: atomic, single, tag-preserving reversal --------------------------------------------

        [PostgresFact]
        public async Task Reversal_keeps_dimension_tags_and_can_happen_only_once()
        {
            await using var db = await TestDb.CreateAsync();
            var company = Guid.NewGuid();
            var (cash, revenue) = await SeedAccountsAsync(db, company);
            var fund = Guid.NewGuid();
            var grant = Guid.NewGuid();
            var costCentre = Guid.NewGuid();
            var donor = Guid.NewGuid();
            await using (var dimensions = db.NewContext(company))
            {
                dimensions.Customers.Add(new Customer
                {
                    Id = donor, CompanyId = company, Code = "DONOR-REVERSAL",
                    Name = "Reversal test donor", Currency = "USD"
                });
                dimensions.FundCentres.Add(new FundCentre
                {
                    Id = fund, CompanyId = company, Code = "VOTE-REVERSAL",
                    Name = "Reversal test vote", Level = FundCentreLevel.Vote,
                    FinancialYear = 2026, AppropriationAmount = 1000m
                });
                dimensions.Grants.Add(new Grant
                {
                    Id = grant, CompanyId = company, GrantNo = "GRANT-REVERSAL",
                    Title = "Reversal test grant", DonorCustomerId = donor,
                    AwardAmount = 1000m, Currency = "USD",
                    StartDate = Oct15.AddDays(-1), EndDate = Oct15.AddDays(30),
                    Status = GrantStatus.Active
                });
                dimensions.CostCentres.Add(new CostCentre
                {
                    Id = costCentre, CompanyId = company, Code = "CC-REVERSAL",
                    Name = "Reversal test cost centre", IsActive = true
                });
                await dimensions.SaveChangesAsync();
            }

            var original = await PostAsync(db, company, Oct15, Dr(cash, 50m, fund, grant, costCentre), Cr(revenue, 50m, fund, grant, costCentre));

            JournalEntry reversal;
            await using (var ctx = db.NewContext(company))
                reversal = await Gl(ctx).ReverseAsync(company, original.Id, Oct15.AddDays(1), "entered in error");

            await using var check = db.NewContext(company);
            var reloaded = await check.JournalEntries.Include(j => j.Lines).SingleAsync(j => j.Id == reversal.Id);
            Assert.Equal(original.Id, reloaded.ReversalOfId);
            Assert.All(reloaded.Lines, l =>
            {
                Assert.Equal(fund, l.FundCentreId);
                Assert.Equal(grant, l.GrantId);
                Assert.Equal(costCentre, l.CostCentreId);
            });
            var cashLine = reloaded.Lines.Single(l => l.GlAccountId == cash);
            Assert.Equal(0m, cashLine.Debit);
            Assert.Equal(50m, cashLine.Credit);
            Assert.Equal(JournalStatus.Reversed, (await check.JournalEntries.SingleAsync(j => j.Id == original.Id)).Status);
            Assert.Equal(0m, (await check.GlAccounts.SingleAsync(a => a.Id == cash)).CurrentBalance);

            await using (var again = db.NewContext(company))
                await Assert.ThrowsAsync<InvalidOperationException>(() => Gl(again).ReverseAsync(company, original.Id, Oct15.AddDays(2), "twice"));
            Assert.Equal(1, await check.JournalEntries.CountAsync(j => j.ReversalOfId == original.Id));
        }

        [PostgresFact]
        public async Task A_failed_reversal_leaves_nothing_behind()
        {
            await using var db = await TestDb.CreateAsync();
            var company = Guid.NewGuid();
            var (cash, revenue) = await SeedAccountsAsync(db, company);

            var original = await PostAsync(db, company, new DateTime(2026, 9, 10, 0, 0, 0, DateTimeKind.Utc), Dr(cash, 50m), Cr(revenue, 50m));
            await PostAsync(db, company, new DateTime(2026, 10, 5, 0, 0, 0, DateTimeKind.Utc), Dr(cash, 1m), Cr(revenue, 1m));   // creates the October period

            await using (var ctx = db.NewContext(company))
            {
                var october = await ctx.AccountingPeriods.SingleAsync(p => p.Year == 2026 && p.PeriodNo == 10);
                await Gl(ctx).ClosePeriodAsync(company, october.Id, Guid.NewGuid());
            }

            await using (var ctx = db.NewContext(company))
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    Gl(ctx).ReverseAsync(company, original.Id, new DateTime(2026, 10, 20, 0, 0, 0, DateTimeKind.Utc), "too late"));

            await using var check = db.NewContext(company);
            Assert.Equal(JournalStatus.Posted, (await check.JournalEntries.SingleAsync(j => j.Id == original.Id)).Status);
            Assert.Equal(0, await check.JournalEntries.CountAsync(j => j.ReversalOfId != null));
            Assert.Equal(51m, (await check.GlAccounts.SingleAsync(a => a.Id == cash)).CurrentBalance);   // unchanged by the failed attempt
        }

        // ---- audit finding 3 (and the reversed-original / fiscal-year follow-ups): reports --------------------------------

        [PostgresFact]
        public async Task Reports_include_inactive_accounts_and_reversed_originals_and_always_balance()
        {
            await using var db = await TestDb.CreateAsync();
            var company = Guid.NewGuid();
            var (cash, revenue) = await SeedAccountsAsync(db, company);

            await PostAsync(db, company, new DateTime(2025, 3, 15, 0, 0, 0, DateTimeKind.Utc), Dr(cash, 300m), Cr(revenue, 300m));   // prior year, never closed
            var reversed = await PostAsync(db, company, new DateTime(2026, 4, 10, 0, 0, 0, DateTimeKind.Utc), Dr(cash, 100m), Cr(revenue, 100m));
            await using (var ctx = db.NewContext(company))
                await Gl(ctx).ReverseAsync(company, reversed.Id, new DateTime(2026, 4, 11, 0, 0, 0, DateTimeKind.Utc), "customer cancelled");
            await PostAsync(db, company, new DateTime(2026, 5, 2, 0, 0, 0, DateTimeKind.Utc), Dr(cash, 40m), Cr(revenue, 40m));

            await using (var ctx = db.NewContext(company))                      // deactivate AFTER it has history
            {
                var account = await ctx.GlAccounts.SingleAsync(a => a.Id == revenue);
                account.IsActive = false;
                await ctx.SaveChangesAsync();
            }

            await using var reporting = db.NewContext(company);
            var asOf = new DateTime(2026, 10, 25, 0, 0, 0, DateTimeKind.Utc);
            var reports = new ReportingService(reporting);

            var trialBalance = await reports.GetTrialBalanceAsync(company, asOf);
            Assert.Equal(340m, trialBalance.Single(l => l.Code == "1000").Debit);          // 300 + (100 - 100) + 40
            Assert.Equal(340m, trialBalance.Single(l => l.Code == "4000").Credit);         // inactive account still reported
            Assert.Equal(trialBalance.Sum(l => l.Debit), trialBalance.Sum(l => l.Credit));

            var incomeStatement = await reports.GetIncomeStatementAsync(company, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), asOf);
            Assert.Equal(40m, incomeStatement.TotalIncome);                                // the reversed 100 nets to zero

            var balanceSheet = await reports.GetBalanceSheetAsync(company, asOf);
            Assert.True(balanceSheet.IsBalanced, $"Balance sheet difference {balanceSheet.Difference}");
            Assert.Equal(300m, balanceSheet.Equity.Single(l => l.Code == "RE-PY").Credit);
            Assert.Equal(40m, balanceSheet.Equity.Single(l => l.Code == "RE-YTD").Credit);

            var integrity = await reports.GetIntegrityCheckAsync(company, asOf);
            Assert.True(integrity.TrialBalanceBalanced);
            Assert.Equal(0, integrity.UnbalancedPostedJournals);

            await using var posting = db.NewContext(company);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                Gl(posting).PostAsync(company, asOf, JournalSource.Manual, "to inactive", null, new[] { Dr(cash, 1m), Cr(revenue, 1m) }));
        }

        // ---- audit finding 2 / phase 2: approval workflow ----------------------------------------------------------------

        [PostgresFact]
        public async Task Manual_journals_need_a_different_approver_and_follow_the_lifecycle()
        {
            await using var db = await TestDb.CreateAsync();
            var company = Guid.NewGuid();
            var (cash, revenue) = await SeedAccountsAsync(db, company);
            var preparer = Guid.NewGuid();
            var approver = Guid.NewGuid();

            JournalEntry draft;
            await using (var ctx = db.NewContext(company, preparer))
                draft = await Gl(ctx).CreateDraftAsync(company, preparer, Oct15, "sale", "REF-1", new[] { Dr(cash, 100m), Cr(revenue, 100m) });
            Assert.Equal(JournalStatus.Draft, draft.Status);
            Assert.StartsWith("DR-", draft.EntryNo);

            await using (var ctx = db.NewContext(company, preparer)) await Gl(ctx).SubmitAsync(company, preparer, draft.Id);

            await using (var ctx = db.NewContext(company, preparer))
                await Assert.ThrowsAsync<InvalidOperationException>(() => Gl(ctx).ApproveAsync(company, preparer, draft.Id, null));   // segregation of duties
            await using (var ctx = db.NewContext(company, approver))
                await Assert.ThrowsAsync<InvalidOperationException>(() => Gl(ctx).PostApprovedAsync(company, approver, draft.Id));    // not approved yet

            await using (var ctx = db.NewContext(company, approver)) await Gl(ctx).ApproveAsync(company, approver, draft.Id, "ok");

            JournalEntry posted;
            await using (var ctx = db.NewContext(company, approver)) posted = await Gl(ctx).PostApprovedAsync(company, approver, draft.Id);
            Assert.Equal(JournalStatus.Posted, posted.Status);
            Assert.StartsWith("JE-", posted.EntryNo);

            await using (var ctx = db.NewContext(company, approver))
                Assert.Equal(posted.EntryNo, (await Gl(ctx).PostApprovedAsync(company, approver, draft.Id)).EntryNo);   // repeat is a no-op

            await using var check = db.NewContext(company);
            Assert.Equal(100m, (await check.GlAccounts.SingleAsync(a => a.Id == cash)).CurrentBalance);                   // posted exactly once
            var history = await Gl(check).GetJournalHistoryAsync(company, draft.Id);
            Assert.Equal(new[] { "Journal.DraftCreated", "Journal.Submitted", "Journal.Approved", "Journal.Posted" }, history.Select(h => h.Action).ToArray());
        }

        [PostgresFact]
        public async Task A_period_with_unposted_journals_cannot_close_and_a_closed_period_accepts_no_postings()
        {
            await using var db = await TestDb.CreateAsync();
            var company = Guid.NewGuid();
            var (cash, revenue) = await SeedAccountsAsync(db, company);
            var user = Guid.NewGuid();

            JournalEntry draft;
            await using (var ctx = db.NewContext(company, user))
                draft = await Gl(ctx).CreateDraftAsync(company, user, Oct15, "pending", null, new[] { Dr(cash, 5m), Cr(revenue, 5m) });

            Guid periodId;
            await using (var ctx = db.NewContext(company)) periodId = (await ctx.AccountingPeriods.SingleAsync(p => p.Year == 2026 && p.PeriodNo == 10)).Id;

            await using (var ctx = db.NewContext(company, user))
            {
                var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Gl(ctx).ClosePeriodAsync(company, periodId, user));
                Assert.Contains("unposted", ex.Message);
            }

            await using (var ctx = db.NewContext(company, user)) await Gl(ctx).CancelAsync(company, user, draft.Id, "not needed");
            await using (var ctx = db.NewContext(company, user)) await Gl(ctx).ClosePeriodAsync(company, periodId, user);

            await using (var ctx = db.NewContext(company))
            {
                var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    Gl(ctx).PostAsync(company, Oct15, JournalSource.Manual, "late", null, new[] { Dr(cash, 1m), Cr(revenue, 1m) }));
                Assert.Contains("cannot accept new postings", ex.Message);
            }

            await using (var ctx = db.NewContext(company, user)) await Gl(ctx).ReopenPeriodAsync(company, periodId, user, "correction needed");
            await PostAsync(db, company, Oct15, Dr(cash, 1m), Cr(revenue, 1m));   // accepted again
        }

        [PostgresFact]
        public async Task Period_close_cannot_bypass_mandatory_checklist_when_legacy_setting_is_disabled_or_unset()
        {
            await using var db = await TestDb.CreateAsync();
            var company = Guid.NewGuid();
            var (cash, revenue) = await SeedAccountsAsync(db, company);
            await PostAsync(db, company, Oct15, Dr(cash, 25m), Cr(revenue, 25m));

            await using var ctx = db.NewContext(company);
            var period = await ctx.AccountingPeriods.SingleAsync(p => p.Year == 2026 && p.PeriodNo == 10);
            var close = new PeriodCloseService(ctx, new SettingsService(ctx), new AuditService(ctx));
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => close.AssertReadyAsync(company, period.Id));
            Assert.Contains("mandatory period-close controls are incomplete", error.Message);
            Assert.Equal(12, await ctx.PeriodCloseTasks.CountAsync(t => t.CompanyId == company && t.PeriodId == period.Id));

            // A legacy/partially-created checklist must be backfilled, not treated as complete evidence.
            var partialPeriod = new AccountingPeriod { CompanyId = company, Year = 2026, PeriodNo = 9,
                StartDate = new DateTime(2026, 9, 1), EndDate = new DateTime(2026, 9, 30), Status = PeriodStatus.Open };
            ctx.AccountingPeriods.Add(partialPeriod);
            ctx.PeriodCloseTasks.Add(new PeriodCloseTask { CompanyId = company, PeriodId = partialPeriod.Id,
                Code = "MANAGER_CERTIFICATION", Description = "Finance manager certifies the period", IsAutomatic = false, SortOrder = 1 });
            await ctx.SaveChangesAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() => close.AssertReadyAsync(company, partialPeriod.Id));
            var partialTasks = await ctx.PeriodCloseTasks.Where(t => t.CompanyId == company && t.PeriodId == partialPeriod.Id).ToListAsync();
            Assert.Equal(12, partialTasks.Count);
            Assert.Contains(partialTasks, t => t.Code == "TRIAL_BALANCE_BALANCES" && t.IsAutomatic);
            Assert.Contains(partialTasks, t => t.Code == "SUBLEDGERS_RECONCILED" && t.IsAutomatic);
        }

        // ---- immutability and database safeguards -------------------------------------------------------------------------

        [PostgresFact]
        public async Task Posted_history_cannot_be_edited_and_the_database_rejects_bad_lines()
        {
            await using var db = await TestDb.CreateAsync();
            var company = Guid.NewGuid();
            var (cash, revenue) = await SeedAccountsAsync(db, company);
            var posted = await PostAsync(db, company, Oct15, Dr(cash, 25m), Cr(revenue, 25m));

            await using (var ctx = db.NewContext(company))
            {
                var journal = await ctx.JournalEntries.SingleAsync(j => j.Id == posted.Id);
                journal.Description = "tampered";
                await Assert.ThrowsAsync<InvalidOperationException>(() => ctx.SaveChangesAsync());
            }
            await using (var ctx = db.NewContext(company))
            {
                var line = await ctx.JournalLines.FirstAsync(l => l.JournalEntryId == posted.Id);
                line.Debit = 1m;
                await Assert.ThrowsAsync<InvalidOperationException>(() => ctx.SaveChangesAsync());
            }
            await using (var ctx = db.NewContext(company))
            {
                ctx.JournalEntries.Remove(await ctx.JournalEntries.SingleAsync(j => j.Id == posted.Id));
                await Assert.ThrowsAsync<InvalidOperationException>(() => ctx.SaveChangesAsync());
            }
            await using (var ctx = db.NewContext(company))
            {
                var audit = await ctx.AuditLogs.FirstAsync();
                audit.Action = "rewritten";
                await Assert.ThrowsAsync<InvalidOperationException>(() => ctx.SaveChangesAsync());
            }

            // Bypass the application entirely: the database itself refuses a negative line and a second reversal.
            await using (var ctx = db.NewContext(company))
            {
                ctx.JournalLines.Add(new JournalLine { JournalEntryId = posted.Id, GlAccountId = cash, Debit = -5m, Credit = 0m, Currency = "USD", ExchangeRate = 1m });
                await Assert.ThrowsAsync<DbUpdateException>(() => ctx.SaveChangesAsync());
            }
        }
        // ---- IPSAS 24 tax provenance: posted invoices retain the exact validated tax GL accounts -----------------------

        [PostgresFact]
        public async Task AR_and_AP_postings_retain_company_scoped_tax_control_accounts()
        {
            await using var db = await TestDb.CreateAsync();
            var company = Guid.NewGuid();
            var accounts = new Dictionary<string, GlAccount>
            {
                ["ar"] = new() { CompanyId = company, Code = "1100", Name = "AR Control", Type = GlAccountType.Asset },
                ["ap"] = new() { CompanyId = company, Code = "2000", Name = "AP Control", Type = GlAccountType.Liability },
                ["income"] = new() { CompanyId = company, Code = "4000", Name = "Revenue", Type = GlAccountType.Income },
                ["expense"] = new() { CompanyId = company, Code = "5000", Name = "Expense", Type = GlAccountType.Expense },
                ["vatOut"] = new() { CompanyId = company, Code = "2100", Name = "VAT Output", Type = GlAccountType.Liability },
                ["vatIn"] = new() { CompanyId = company, Code = "1300", Name = "VAT Input", Type = GlAccountType.Asset },
                ["wht"] = new() { CompanyId = company, Code = "2230", Name = "WHT Payable", Type = GlAccountType.Liability }
            };
            var customerId = Guid.NewGuid();
            var supplierId = Guid.NewGuid();
            var taxCodeId = Guid.NewGuid();
            await using (var seed = db.NewContext(company))
            {
                seed.Companies.Add(new Company
                {
                    Id = company, Name = "Tax settlement allocation company",
                    BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true
                });
                seed.GlAccounts.AddRange(accounts.Values);
                seed.Customers.Add(new Customer { Id = customerId, CompanyId = company, Code = "C001", Name = "Test customer" });
                seed.Suppliers.Add(new Supplier { Id = supplierId, CompanyId = company, Code = "S001", Name = "Test supplier", WhtApplicable = true, WhtRate = 0.10m });
                seed.TaxCodes.Add(new TaxCode
                {
                    Id = taxCodeId, CompanyId = company, Code = "VAT15", Name = "VAT 15%", Rate = 0.15m,
                    Type = TaxType.VAT, IsActive = true, EffectiveFrom = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
                });
                var mappingStart = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
                seed.TaxAccountMappings.AddRange(
                    new TaxAccountMapping { CompanyId = company, TaxType = TaxType.VAT, Purpose = "AR-VAT-OUTPUT", TaxCodeId = taxCodeId, GlAccountId = accounts["vatOut"].Id, VersionNumber = 1, EffectiveFrom = mappingStart, Status = TaxConfigurationStatus.Approved, SubmittedBy = Guid.NewGuid(), SubmittedAt = mappingStart, ApprovedBy = Guid.NewGuid(), ApprovedAt = mappingStart },
                    new TaxAccountMapping { CompanyId = company, TaxType = TaxType.VAT, Purpose = "AP-VAT-INPUT", TaxCodeId = taxCodeId, GlAccountId = accounts["vatIn"].Id, VersionNumber = 1, EffectiveFrom = mappingStart, Status = TaxConfigurationStatus.Approved, SubmittedBy = Guid.NewGuid(), SubmittedAt = mappingStart, ApprovedBy = Guid.NewGuid(), ApprovedAt = mappingStart },
                    new TaxAccountMapping { CompanyId = company, TaxType = TaxType.WHT, Purpose = "AP-WHT-PAYABLE", TaxCodeId = null, GlAccountId = accounts["wht"].Id, VersionNumber = 1, EffectiveFrom = mappingStart, Status = TaxConfigurationStatus.Approved, SubmittedBy = Guid.NewGuid(), SubmittedAt = mappingStart, ApprovedBy = Guid.NewGuid(), ApprovedAt = mappingStart });
                await seed.SaveChangesAsync();
            }

            Guid arInvoiceId;
            await using (var ctx = db.NewContext(company))
            {
                var ar = new ArService(ctx, Gl(ctx));
                var invoice = await ar.CreateInvoiceAsync(company, customerId, Oct15, "USD", 1m,
                    new[] { new ArInvoiceLineRequest("Service", 1m, 100m, taxCodeId, accounts["income"].Id) },
                    accounts["vatOut"].Id);
                arInvoiceId = invoice.Id;
                await ar.PostInvoiceAsync(company, invoice.Id, accounts["ar"].Id, accounts["vatOut"].Id);
            }

            Guid apInvoiceId;
            await using (var ctx = db.NewContext(company))
            {
                var ap = new ApService(ctx, Gl(ctx));
                var invoice = await ap.CreateInvoiceAsync(company, supplierId, Oct15, "USD", 1m,
                    new[] { new ApInvoiceLineRequest("Supplies", 1m, 100m, taxCodeId, accounts["expense"].Id) });
                apInvoiceId = invoice.Id;
                await ap.PostInvoiceAsync(company, invoice.Id, accounts["ap"].Id, accounts["vatIn"].Id, accounts["wht"].Id);
            }

            await using (var verify = db.NewContext(company))
            {
                var arInvoice = await verify.ArInvoices.SingleAsync(x => x.Id == arInvoiceId);
                Assert.Equal(accounts["vatOut"].Id, arInvoice.VatOutputAccountId);
                var apInvoice = await verify.ApInvoices.SingleAsync(x => x.Id == apInvoiceId);
                Assert.Equal(accounts["vatIn"].Id, apInvoice.VatInputAccountId);
                Assert.Equal(accounts["wht"].Id, apInvoice.WhtPayableAccountId);
                var arTaxComponent = await verify.InvoiceTaxComponents.SingleAsync(x => x.InvoiceKind == "AR" && x.InvoiceId == arInvoiceId);
                var arTaxJournalLine = await verify.JournalLines.SingleAsync(x => x.Id == arTaxComponent.JournalLineId);
                Assert.Equal(taxCodeId, arTaxJournalLine.TaxCodeId);
                Assert.Equal(arTaxComponent.GlAccountId, arTaxJournalLine.GlAccountId);
                Assert.Equal(1, arTaxComponent.MappingVersionNumber);
                var apVatComponent = await verify.InvoiceTaxComponents.SingleAsync(x => x.InvoiceKind == "AP" && x.InvoiceId == apInvoiceId && x.TaxType == TaxType.VAT);
                var apWhtComponent = await verify.InvoiceTaxComponents.SingleAsync(x => x.InvoiceKind == "AP" && x.InvoiceId == apInvoiceId && x.TaxType == TaxType.WHT);
                Assert.Equal(taxCodeId, (await verify.JournalLines.SingleAsync(x => x.Id == apVatComponent.JournalLineId)).TaxCodeId);
                Assert.Null((await verify.JournalLines.SingleAsync(x => x.Id == apWhtComponent.JournalLineId)).TaxCodeId);
                Assert.Equal(accounts["wht"].Id, apWhtComponent.GlAccountId);
            }
        }

        [PostgresFact]
        public async Task Tax_bearing_AR_receipts_and_AP_payments_require_explicit_partial_component_allocations()
        {
            await using var db = await TestDb.CreateAsync();
            var company = Guid.NewGuid();
            var tenantId = Guid.NewGuid();
            var otherCompany = Guid.NewGuid();
            var customerId = Guid.NewGuid();
            var wrongCustomerId = Guid.NewGuid();
            var otherCustomerId = Guid.NewGuid();
            var supplierId = Guid.NewGuid();
            var taxCodeId = Guid.NewGuid();
            var otherTaxCodeId = Guid.NewGuid();
            var otherGlAccountId = Guid.NewGuid();
            var arMappingId = Guid.NewGuid();
            var apMappingId = Guid.NewGuid();
            var whtMappingId = Guid.NewGuid();
            var policyId = Guid.NewGuid();
            var whtPolicyId = Guid.NewGuid();
            var bankAccountId = Guid.NewGuid();
            Guid arAllocationId;
            Guid apAllocationId;
            Guid arSettlementComponentId;
            Guid arJournalEntryId;
            Guid arJournalLineId;
            var accounts = new Dictionary<string, GlAccount>
            {
                ["bank"] = new() { CompanyId = company, Code = "1000", Name = "Bank", Type = GlAccountType.Asset },
                ["ar"] = new() { CompanyId = company, Code = "1100", Name = "AR Control", Type = GlAccountType.Asset },
                ["ap"] = new() { CompanyId = company, Code = "2000", Name = "AP Control", Type = GlAccountType.Liability },
                ["income1"] = new() { CompanyId = company, Code = "4000", Name = "Revenue One", Type = GlAccountType.Income },
                ["income2"] = new() { CompanyId = company, Code = "4100", Name = "Revenue Two", Type = GlAccountType.Income },
                ["expense1"] = new() { CompanyId = company, Code = "5000", Name = "Expense One", Type = GlAccountType.Expense },
                ["expense2"] = new() { CompanyId = company, Code = "5100", Name = "Expense Two", Type = GlAccountType.Expense },
                ["vatOut"] = new() { CompanyId = company, Code = "2100", Name = "VAT Output", Type = GlAccountType.Liability },
                ["vatIn"] = new() { CompanyId = company, Code = "1300", Name = "VAT Input", Type = GlAccountType.Asset },
                ["wht"] = new() { CompanyId = company, Code = "2230", Name = "WHT Payable", Type = GlAccountType.Liability }
            };
            var effectiveFrom = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            await using (var seed = db.NewContext(company, tenantId: tenantId))
            {
                seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Tax settlement tenant" });
                seed.Companies.Add(new Company
                {
                    Id = company, TenantId = tenantId, Name = "Tax settlement component allocation",
                    BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true
                });
                seed.GlAccounts.AddRange(accounts.Values);
                seed.BankAccounts.Add(new BankAccount
                {
                    Id = bankAccountId, CompanyId = company, Name = "Operating bank",
                    AccountNo = "BANK-001", BankName = "Test Bank", Currency = "USD",
                    GlAccountId = accounts["bank"].Id, CurrentBalance = 1000m
                });
                seed.Customers.AddRange(
                    new Customer { Id = customerId, CompanyId = company, Code = "C-TAX", Name = "Tax customer" },
                    new Customer { Id = wrongCustomerId, CompanyId = company, Code = "C-WRONG", Name = "Different customer" });
                seed.Suppliers.Add(new Supplier
                {
                    Id = supplierId, CompanyId = company, Code = "S-TAX", Name = "Tax supplier",
                    WhtApplicable = true, WhtRate = 0.10m
                });
                seed.TaxCodes.Add(new TaxCode
                {
                    Id = taxCodeId, CompanyId = company, Code = "VAT15", Name = "VAT 15%",
                    Rate = 0.15m, Type = TaxType.VAT, IsActive = true, EffectiveFrom = effectiveFrom
                });
                seed.TaxAccountMappings.AddRange(
                    new TaxAccountMapping
                    {
                        Id = arMappingId, CompanyId = company, TaxType = TaxType.VAT, Purpose = "AR-VAT-OUTPUT",
                        TaxCodeId = taxCodeId, GlAccountId = accounts["vatOut"].Id, VersionNumber = 1,
                        EffectiveFrom = effectiveFrom, Status = TaxConfigurationStatus.Approved,
                        SubmittedBy = Guid.NewGuid(), SubmittedAt = effectiveFrom,
                        ApprovedBy = Guid.NewGuid(), ApprovedAt = effectiveFrom
                    },
                    new TaxAccountMapping
                    {
                        Id = apMappingId, CompanyId = company, TaxType = TaxType.VAT, Purpose = "AP-VAT-INPUT",
                        TaxCodeId = taxCodeId, GlAccountId = accounts["vatIn"].Id, VersionNumber = 1,
                        EffectiveFrom = effectiveFrom, Status = TaxConfigurationStatus.Approved,
                        SubmittedBy = Guid.NewGuid(), SubmittedAt = effectiveFrom,
                        ApprovedBy = Guid.NewGuid(), ApprovedAt = effectiveFrom
                    },
                    new TaxAccountMapping
                    {
                        Id = whtMappingId, CompanyId = company, TaxType = TaxType.WHT, Purpose = "AP-WHT-PAYABLE",
                        TaxCodeId = null, GlAccountId = accounts["wht"].Id, VersionNumber = 1,
                        EffectiveFrom = effectiveFrom, Status = TaxConfigurationStatus.Approved,
                        SubmittedBy = Guid.NewGuid(), SubmittedAt = effectiveFrom,
                        ApprovedBy = Guid.NewGuid(), ApprovedAt = effectiveFrom
                    });
                seed.PublicSectorTaxBudgetPolicies.AddRange(
                    new PublicSectorTaxBudgetPolicy
                    {
                        Id = policyId, CompanyId = company, TaxType = TaxType.VAT, TaxCodeId = taxCodeId,
                        Treatment = TaxBudgetTreatment.IncludeInBudgetActual, VersionNumber = 1,
                        EffectiveFrom = effectiveFrom, Status = TaxConfigurationStatus.Approved,
                        SubmittedBy = Guid.NewGuid(), SubmittedAt = effectiveFrom,
                        ApprovedBy = Guid.NewGuid(), ApprovedAt = effectiveFrom
                    },
                    new PublicSectorTaxBudgetPolicy
                    {
                        Id = whtPolicyId, CompanyId = company, TaxType = TaxType.WHT, TaxCodeId = null,
                        Treatment = TaxBudgetTreatment.ExcludeFromBudgetActual, VersionNumber = 1,
                        EffectiveFrom = effectiveFrom, Status = TaxConfigurationStatus.Approved,
                        SubmittedBy = Guid.NewGuid(), SubmittedAt = effectiveFrom,
                        ApprovedBy = Guid.NewGuid(), ApprovedAt = effectiveFrom
                    });
                await seed.SaveChangesAsync();
            }

            await using (var otherSeed = db.NewContext(otherCompany))
            {
                otherSeed.GlAccounts.Add(new GlAccount
                {
                    Id = otherGlAccountId, CompanyId = otherCompany, Code = "2100",
                    Name = "Other-company VAT account", Type = GlAccountType.Liability
                });
                otherSeed.Customers.Add(new Customer { Id = otherCustomerId, CompanyId = otherCompany, Code = "C-OTHER", Name = "Other company customer" });
                otherSeed.TaxCodes.Add(new TaxCode
                {
                    Id = otherTaxCodeId, CompanyId = otherCompany, Code = "VAT15",
                    Name = "Other-company VAT 15%", Rate = 0.15m, Type = TaxType.VAT,
                    IsActive = true, EffectiveFrom = effectiveFrom
                });
                await otherSeed.SaveChangesAsync();
            }

            Guid arInvoiceId;
            Guid arLine1Id;
            Guid arLine2Id;
            Guid arInvoiceId2;
            Guid arLine1Id2;
            Guid arLine2Id2;
            await using (var ctx = db.NewContext(company, tenantId: tenantId))
            {
                var ar = new ArService(ctx, Gl(ctx));
                var invoice = await ar.CreateInvoiceAsync(company, customerId, Oct15, "USD", 1m,
                    new[]
                    {
                        new ArInvoiceLineRequest("Revenue one", 1m, 100m, taxCodeId, accounts["income1"].Id),
                        new ArInvoiceLineRequest("Revenue two", 1m, 100m, taxCodeId, accounts["income2"].Id)
                    }, accounts["vatOut"].Id);
                arInvoiceId = invoice.Id;
                arLine1Id = invoice.Lines.First(x => x.GlAccountId == accounts["income1"].Id).Id;
                arLine2Id = invoice.Lines.First(x => x.GlAccountId == accounts["income2"].Id).Id;
                await ar.PostInvoiceAsync(company, invoice.Id, accounts["ar"].Id, accounts["vatOut"].Id);
                var second = await ar.CreateInvoiceAsync(company, customerId, Oct15.AddDays(1), "USD", 1m,
                    new[]
                    {
                        new ArInvoiceLineRequest("Revenue one second", 1m, 100m, taxCodeId, accounts["income1"].Id),
                        new ArInvoiceLineRequest("Revenue two second", 1m, 100m, taxCodeId, accounts["income2"].Id)
                    }, accounts["vatOut"].Id);
                arInvoiceId2 = second.Id;
                arLine1Id2 = second.Lines.First(x => x.GlAccountId == accounts["income1"].Id).Id;
                arLine2Id2 = second.Lines.First(x => x.GlAccountId == accounts["income2"].Id).Id;
                await ar.PostInvoiceAsync(company, second.Id, accounts["ar"].Id, accounts["vatOut"].Id);
            }

            Guid apInvoiceId;
            Guid apLine1Id;
            Guid apLine2Id;
            Guid apInvoiceId2;
            Guid apLine1Id2;
            Guid apLine2Id2;
            await using (var ctx = db.NewContext(company, tenantId: tenantId))
            {
                var ap = new ApService(ctx, Gl(ctx));
                var invoice = await ap.CreateInvoiceAsync(company, supplierId, Oct15, "USD", 1m,
                    new[]
                    {
                        new ApInvoiceLineRequest("Expense one", 1m, 100m, taxCodeId, accounts["expense1"].Id),
                        new ApInvoiceLineRequest("Expense two", 1m, 100m, taxCodeId, accounts["expense2"].Id)
                    });
                apInvoiceId = invoice.Id;
                apLine1Id = invoice.Lines.First(x => x.GlAccountId == accounts["expense1"].Id).Id;
                apLine2Id = invoice.Lines.First(x => x.GlAccountId == accounts["expense2"].Id).Id;
                Assert.Equal(20m, invoice.WhtAmount);
                Assert.Equal(210m, invoice.Outstanding);
                await ap.PostInvoiceAsync(company, invoice.Id, accounts["ap"].Id, accounts["vatIn"].Id, accounts["wht"].Id);
                var second = await ap.CreateInvoiceAsync(company, supplierId, Oct15.AddDays(1), "USD", 1m,
                    new[]
                    {
                        new ApInvoiceLineRequest("Expense one second", 1m, 100m, taxCodeId, accounts["expense1"].Id),
                        new ApInvoiceLineRequest("Expense two second", 1m, 100m, taxCodeId, accounts["expense2"].Id)
                    });
                apInvoiceId2 = second.Id;
                apLine1Id2 = second.Lines.First(x => x.GlAccountId == accounts["expense1"].Id).Id;
                apLine2Id2 = second.Lines.First(x => x.GlAccountId == accounts["expense2"].Id).Id;
                Assert.Equal(210m, second.Outstanding);
                await ap.PostInvoiceAsync(company, second.Id, accounts["ap"].Id, accounts["vatIn"].Id, accounts["wht"].Id);
            }

            Guid arVat1;
            Guid arVat2;
            Guid apVat1;
            Guid apVat2;
            Guid apWht;
            Guid arVat1b;
            Guid arVat2b;
            Guid apVat1b;
            Guid apVat2b;
            await using (var verify = db.NewContext(company, tenantId: tenantId))
            {
                var arTaxes = await verify.InvoiceTaxComponents.Where(x => x.InvoiceKind == "AR" && x.InvoiceId == arInvoiceId).ToListAsync();
                var apTaxes = await verify.InvoiceTaxComponents.Where(x => x.InvoiceKind == "AP" && x.InvoiceId == apInvoiceId).ToListAsync();
                var arTaxEvidence = arTaxes.Single(x => x.InvoiceLineId == arLine1Id);
                arVat1 = arTaxEvidence.Id;
                arJournalEntryId = arTaxEvidence.JournalEntryId;
                arJournalLineId = arTaxEvidence.JournalLineId;
                arVat2 = arTaxes.Single(x => x.InvoiceLineId == arLine2Id).Id;
                apVat1 = apTaxes.Single(x => x.InvoiceLineId == apLine1Id && x.TaxType == TaxType.VAT).Id;
                apVat2 = apTaxes.Single(x => x.InvoiceLineId == apLine2Id && x.TaxType == TaxType.VAT).Id;
                apWht = apTaxes.Single(x => x.TaxType == TaxType.WHT).Id;
                var arTaxes2 = await verify.InvoiceTaxComponents.Where(x => x.InvoiceKind == "AR" && x.InvoiceId == arInvoiceId2).ToListAsync();
                var apTaxes2 = await verify.InvoiceTaxComponents.Where(x => x.InvoiceKind == "AP" && x.InvoiceId == apInvoiceId2).ToListAsync();
                arVat1b = arTaxes2.Single(x => x.InvoiceLineId == arLine1Id2).Id;
                arVat2b = arTaxes2.Single(x => x.InvoiceLineId == arLine2Id2).Id;
                apVat1b = apTaxes2.Single(x => x.InvoiceLineId == apLine1Id2 && x.TaxType == TaxType.VAT).Id;
                apVat2b = apTaxes2.Single(x => x.InvoiceLineId == apLine2Id2 && x.TaxType == TaxType.VAT).Id;
            }

            await using (var ctx = db.NewContext(company, tenantId: tenantId))
            {
                var ar = new ArService(ctx, Gl(ctx));
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    ar.ReceiveAndAllocateAsync(company, wrongCustomerId, Oct15, "USD", 1m,
                        PaymentMethod.BankTransfer, "AR-WRONG-CUSTOMER", accounts["bank"].Id,
                        accounts["ar"].Id, new Dictionary<Guid, decimal> { [arInvoiceId] = 1m }));
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    ar.ReceiveAndAllocateAsync(company, customerId, Oct15, "USD", 0m,
                        PaymentMethod.BankTransfer, "AR-NON-POSITIVE", accounts["bank"].Id,
                        accounts["ar"].Id, new Dictionary<Guid, decimal> { [arInvoiceId] = 0m }));
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    ar.ReceiveAndAllocateAsync(company, customerId, Oct15, "USD", 116m,
                        PaymentMethod.BankTransfer, "AR-UNAPPLIED-CASH", accounts["bank"].Id,
                        accounts["ar"].Id, new Dictionary<Guid, decimal> { [arInvoiceId] = 115m }));
                var noEvidence = new Dictionary<Guid, decimal> { [arInvoiceId] = 115m };
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    ar.ReceiveAndAllocateAsync(company, customerId, Oct15, "USD", 115m,
                        PaymentMethod.BankTransfer, "AR-TAX-PARTIAL-MISSING", accounts["bank"].Id,
                        accounts["ar"].Id, noEvidence));
            }
            await using (var ctx = db.NewContext(company, tenantId: tenantId))
            {
                var ar = new ArService(ctx, Gl(ctx));
                var allocations = new Dictionary<Guid, decimal> { [arInvoiceId] = 115m, [arInvoiceId2] = 115m };
                var components = new[]
                {
                    new SettlementComponentInput(arInvoiceId, arLine1Id, null, 50m),
                    new SettlementComponentInput(arInvoiceId, null, arVat1, 7.5m),
                    new SettlementComponentInput(arInvoiceId, arLine2Id, null, 50m),
                    new SettlementComponentInput(arInvoiceId, null, arVat2, 7.5m),
                    new SettlementComponentInput(arInvoiceId2, arLine1Id2, null, 50m),
                    new SettlementComponentInput(arInvoiceId2, null, arVat1b, 7.5m),
                    new SettlementComponentInput(arInvoiceId2, arLine2Id2, null, 50m),
                    new SettlementComponentInput(arInvoiceId2, null, arVat2b, 7.5m)
                };
                await ar.ReceiveAndAllocateAsync(company, customerId, Oct15.AddDays(1), "USD", 230m,
                    PaymentMethod.BankTransfer, "AR-TAX-MULTI-INVOICE", accounts["bank"].Id,
                    accounts["ar"].Id, allocations, componentAllocations: components);
            }

            await using (var ctx = db.NewContext(company, tenantId: tenantId))
            {
                var audit = new AuditService(ctx);
                var settings = new SettingsService(ctx);
                var governance = new GovernanceService(ctx, audit, settings);
                var ap = new ApService(ctx, Gl(ctx));
                var controls = new ApControlsService(ctx, ap, governance, settings, audit);
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    controls.CreateRunAsync(company, Oct15, "USD", accounts["bank"].Id, accounts["ap"].Id,
                        new[] { (apInvoiceId, 105m) }, Guid.NewGuid()));
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    ap.PayAndAllocateAsync(company, supplierId, Oct15, "USD", 106m,
                        PaymentMethod.BankTransfer, accounts["bank"].Id, accounts["ap"].Id,
                        new Dictionary<Guid, decimal> { [apInvoiceId] = 105m }));
                var noEvidence = new Dictionary<Guid, decimal> { [apInvoiceId] = 105m };
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    ap.PayAndAllocateAsync(company, supplierId, Oct15, "USD", 105m,
                        PaymentMethod.BankTransfer, accounts["bank"].Id, accounts["ap"].Id, noEvidence));
            }
            await using (var ctx = db.NewContext(company, tenantId: tenantId))
            {
                var ap = new ApService(ctx, Gl(ctx));
                var allocations = new Dictionary<Guid, decimal> { [apInvoiceId] = 105m, [apInvoiceId2] = 105m };
                var components = new[]
                {
                    new SettlementComponentInput(apInvoiceId, apLine1Id, null, 50m),
                    new SettlementComponentInput(apInvoiceId, null, apVat1, 7.5m),
                    new SettlementComponentInput(apInvoiceId, apLine2Id, null, 40m),
                    new SettlementComponentInput(apInvoiceId, null, apVat2, 7.5m),
                    new SettlementComponentInput(apInvoiceId2, apLine1Id2, null, 50m),
                    new SettlementComponentInput(apInvoiceId2, null, apVat1b, 7.5m),
                    new SettlementComponentInput(apInvoiceId2, apLine2Id2, null, 40m),
                    new SettlementComponentInput(apInvoiceId2, null, apVat2b, 7.5m)
                };
                await ap.PayAndAllocateAsync(company, supplierId, Oct15.AddDays(1), "USD", 210m,
                    PaymentMethod.BankTransfer, accounts["bank"].Id, accounts["ap"].Id,
                    allocations, componentAllocations: components);
            }

            await using (var verify = db.NewContext(company, tenantId: tenantId))
            {
                var arAllocation = await verify.ArReceiptAllocations.SingleAsync(x => x.ArInvoiceId == arInvoiceId);
                arAllocationId = arAllocation.Id;
                var arComponents = await verify.SettlementComponentAllocations.Where(x =>
                    x.CompanyId == company && x.SettlementKind == "AR" &&
                    x.SettlementAllocationId == arAllocation.Id).ToListAsync();
                arSettlementComponentId = arComponents.First(x => x.ComponentKind == SettlementComponentKind.InvoiceLine).Id;
                Assert.Equal(115m, arComponents.Sum(x => x.AmountApplied));
                Assert.Equal(2, arComponents.Count(x => x.ComponentKind == SettlementComponentKind.InvoiceLine));
                Assert.Equal(2, arComponents.Count(x => x.ComponentKind == SettlementComponentKind.TaxComponent));
                var receiptId = await verify.ArReceiptAllocations.Where(a => a.ArInvoiceId == arInvoiceId).Select(a => a.ArReceiptId).SingleAsync();
                Assert.Equal(2, await verify.ArReceiptAllocations.CountAsync(x => x.ArReceiptId == receiptId));

                var apAllocation = await verify.ApPaymentAllocations.SingleAsync(x => x.ApInvoiceId == apInvoiceId);
                apAllocationId = apAllocation.Id;
                var apComponents = await verify.SettlementComponentAllocations.Where(x =>
                    x.CompanyId == company && x.SettlementKind == "AP" &&
                    x.SettlementAllocationId == apAllocation.Id).ToListAsync();
                Assert.Equal(105m, apComponents.Sum(x => x.AmountApplied));
                Assert.Equal(2, apComponents.Count(x => x.ComponentKind == SettlementComponentKind.InvoiceLine));
                Assert.Equal(2, apComponents.Count(x => x.ComponentKind == SettlementComponentKind.TaxComponent));
                var paymentId = await verify.ApPaymentAllocations.Where(a => a.ApInvoiceId == apInvoiceId).Select(a => a.ApPaymentId).SingleAsync();
                Assert.Equal(2, await verify.ApPaymentAllocations.CountAsync(x => x.ApPaymentId == paymentId));
                Assert.DoesNotContain(apComponents, x => x.TaxComponentId == apWht);
            }

            // Approved mappings, budget policies, posted tax components and settlement
            // evidence remain immutable after their valid source relationships exist.
            await using (var ctx = db.NewContext(company, tenantId: tenantId))
            {
                var mapping = await ctx.TaxAccountMappings.SingleAsync(x => x.Id == arMappingId);
                mapping.GlAccountId = accounts["vatIn"].Id;
                await Assert.ThrowsAsync<InvalidOperationException>(() => ctx.SaveChangesAsync());
            }
            await using (var ctx = db.NewContext(company, tenantId: tenantId))
            {
                var policy = await ctx.PublicSectorTaxBudgetPolicies.SingleAsync(x => x.Id == policyId);
                policy.Treatment = TaxBudgetTreatment.ExcludeFromBudgetActual;
                await Assert.ThrowsAsync<InvalidOperationException>(() => ctx.SaveChangesAsync());
            }
            await using (var ctx = db.NewContext(company, tenantId: tenantId))
            {
                var component = await ctx.InvoiceTaxComponents.SingleAsync(x => x.Id == arVat1);
                component.Amount = 16m;
                await Assert.ThrowsAsync<InvalidOperationException>(() => ctx.SaveChangesAsync());
            }
            await using (var ctx = db.NewContext(company, tenantId: tenantId))
            {
                var allocation = await ctx.SettlementComponentAllocations.SingleAsync(x => x.Id == arSettlementComponentId);
                allocation.AmountApplied = 11m;
                await Assert.ThrowsAsync<InvalidOperationException>(() => ctx.SaveChangesAsync());
            }

            async Task AssertTaxIntegrityRejectedAsync(string sql)
            {
                var error = await Assert.ThrowsAsync<PostgresException>(() => db.ExecuteDatabaseAsync(sql));
                Assert.Equal("23514", error.SqlState);
            }

            // Database triggers enforce the same immutability boundary as EF Core; direct
            // SQL cannot rewrite approved tax versions or posted tax/settlement evidence.
            await AssertTaxIntegrityRejectedAsync($"""
                UPDATE public."TaxAccountMappings"
                SET "GlAccountId" = '{accounts["vatIn"].Id}'
                WHERE "Id" = '{arMappingId}';
                """);

            await AssertTaxIntegrityRejectedAsync($"""
                DELETE FROM public."PublicSectorTaxBudgetPolicies"
                WHERE "Id" = '{policyId}';
                """);

            await AssertTaxIntegrityRejectedAsync($"""
                UPDATE public."InvoiceTaxComponents"
                SET "Amount" = 16
                WHERE "Id" = '{arVat1}';
                """);

            await AssertTaxIntegrityRejectedAsync($"""
                DELETE FROM public."SettlementComponentAllocations"
                WHERE "Id" = '{arSettlementComponentId}';
                """);

            await AssertTaxIntegrityRejectedAsync($"""
                INSERT INTO public."TaxAccountMappings"
                    ("Id", "CompanyId", "TaxType", "Purpose", "TaxCodeId", "GlAccountId",
                     "VersionNumber", "EffectiveFrom", "Status", "CreatedAt")
                VALUES
                    ('{Guid.NewGuid()}', '{company}', 0, 'AR-VAT-OUTPUT', '{taxCodeId}',
                     '{otherGlAccountId}', 2, '2026-01-01T00:00:00Z', 0, NOW());
                """);

            await AssertTaxIntegrityRejectedAsync($"""
                INSERT INTO public."PublicSectorTaxBudgetPolicies"
                    ("Id", "CompanyId", "TaxType", "TaxCodeId", "Treatment", "VersionNumber",
                     "EffectiveFrom", "Status", "CreatedAt")
                VALUES
                    ('{Guid.NewGuid()}', '{company}', 0, '{otherTaxCodeId}', 0, 2,
                     '2026-01-01T00:00:00Z', 0, NOW());
                """);

            await AssertTaxIntegrityRejectedAsync($"""
                INSERT INTO public."InvoiceTaxComponents"
                    ("Id", "CompanyId", "InvoiceKind", "InvoiceId", "InvoiceLineId", "TaxCodeId",
                     "TaxType", "TaxableBase", "Rate", "Amount", "GlAccountId", "TaxAccountMappingId",
                     "MappingVersionNumber", "JournalEntryId", "JournalLineId", "CreatedAt")
                VALUES
                    ('{Guid.NewGuid()}', '{company}', 'AP', '{arInvoiceId}', NULL, '{taxCodeId}',
                     0, 100, 0.15, 15, '{accounts["vatOut"].Id}', '{arMappingId}', 1,
                     '{arJournalEntryId}', '{arJournalLineId}', NOW());
                """);

            await AssertTaxIntegrityRejectedAsync($"""
                INSERT INTO public."InvoiceTaxComponents"
                    ("Id", "CompanyId", "InvoiceKind", "InvoiceId", "InvoiceLineId", "TaxCodeId",
                     "TaxType", "TaxableBase", "Rate", "Amount", "GlAccountId", "TaxAccountMappingId",
                     "MappingVersionNumber", "JournalEntryId", "JournalLineId", "CreatedAt")
                VALUES
                    ('{Guid.NewGuid()}', '{company}', 'AR', '{arInvoiceId}', '{apLine1Id}', '{taxCodeId}',
                     0, 100, 0.15, 15, '{accounts["vatOut"].Id}', '{arMappingId}', 1,
                     '{arJournalEntryId}', '{arJournalLineId}', NOW());
                """);

            await AssertTaxIntegrityRejectedAsync($"""
                INSERT INTO public."SettlementComponentAllocations"
                    ("Id", "CompanyId", "SettlementKind", "SettlementAllocationId", "InvoiceId",
                     "ComponentKind", "InvoiceLineId", "TaxComponentId", "AmountApplied", "CreatedAt")
                VALUES
                    ('{Guid.NewGuid()}', '{company}', 'AR', '{apAllocationId}', '{arInvoiceId}',
                     1, NULL, '{arVat1}', 1, NOW());
                """);

            await AssertTaxIntegrityRejectedAsync($"""
                INSERT INTO public."SettlementComponentAllocations"
                    ("Id", "CompanyId", "SettlementKind", "SettlementAllocationId", "InvoiceId",
                     "ComponentKind", "InvoiceLineId", "TaxComponentId", "AmountApplied", "CreatedAt")
                VALUES
                    ('{Guid.NewGuid()}', '{company}', 'TX', '{apAllocationId}', '{apInvoiceId}',
                     1, NULL, '{apWht}', 1, NOW());
                """);

            async Task<Guid> SeedWhtRemittanceBankTransactionAsync(
                decimal journalAmount, decimal debit, decimal credit, string reference)
            {
                await using var ctx = db.NewContext(company, tenantId: tenantId);
                var journal = await Gl(ctx).PostAsync(company, Oct15, JournalSource.Manual,
                    "WHT remittance", reference,
                    new[] { Dr(accounts["wht"].Id, journalAmount), Cr(accounts["bank"].Id, journalAmount) });
                var transaction = new BankTransaction
                {
                    CompanyId = company, BankAccountId = bankAccountId, TransactionDate = Oct15,
                    Description = "ZIMRA WHT remittance", Debit = debit, Credit = credit,
                    Reference = reference, IsReconciled = true, JournalEntryId = journal.Id
                };
                ctx.BankTransactions.Add(transaction);
                await ctx.SaveChangesAsync();
                return transaction.Id;
            }

            // A remittance must be a debit-only outgoing movement, tied to a posted journal,
            // exactly balanced to the bank GL credit and the WHT payable GL debit.
            var incompleteRemittanceId = await SeedWhtRemittanceBankTransactionAsync(
                20m, 20m, 0m, "WHT-REMIT-INCOMPLETE");
            await AssertTaxIntegrityRejectedAsync($"""
                INSERT INTO public."SettlementComponentAllocations"
                    ("Id", "CompanyId", "SettlementKind", "SettlementAllocationId", "InvoiceId",
                     "ComponentKind", "InvoiceLineId", "TaxComponentId", "AmountApplied", "CreatedAt")
                VALUES
                    ('{Guid.NewGuid()}', '{company}', 'TX', '{incompleteRemittanceId}', '{apInvoiceId}',
                     1, NULL, '{apWht}', 19, NOW());
                """);

            var validRemittanceId = await SeedWhtRemittanceBankTransactionAsync(
                20m, 20m, 0m, "WHT-REMIT-VALID");
            await db.ExecuteDatabaseAsync($"""
                INSERT INTO public."SettlementComponentAllocations"
                    ("Id", "CompanyId", "SettlementKind", "SettlementAllocationId", "InvoiceId",
                     "ComponentKind", "InvoiceLineId", "TaxComponentId", "AmountApplied", "CreatedAt")
                VALUES
                    ('{Guid.NewGuid()}', '{company}', 'TX', '{validRemittanceId}', '{apInvoiceId}',
                     1, NULL, '{apWht}', 20, NOW());
                """);
            await using (var verifyRemittance = db.NewContext(company, tenantId: tenantId))
            {
                var remittance = await verifyRemittance.SettlementComponentAllocations.SingleAsync(x =>
                    x.SettlementKind == "TX" && x.SettlementAllocationId == validRemittanceId);
                Assert.Equal(apWht, remittance.TaxComponentId);
                Assert.Equal(20m, remittance.AmountApplied);
            }

            var incomingRemittanceId = await SeedWhtRemittanceBankTransactionAsync(
                20m, 0m, 20m, "WHT-REMIT-INCOMING");
            await AssertTaxIntegrityRejectedAsync($"""
                INSERT INTO public."SettlementComponentAllocations"
                    ("Id", "CompanyId", "SettlementKind", "SettlementAllocationId", "InvoiceId",
                     "ComponentKind", "InvoiceLineId", "TaxComponentId", "AmountApplied", "CreatedAt")
                VALUES
                    ('{Guid.NewGuid()}', '{company}', 'TX', '{incomingRemittanceId}', '{apInvoiceId}',
                     1, NULL, '{apWht}', 20, NOW());
                """);

            var overAllocationId = await SeedWhtRemittanceBankTransactionAsync(
                1m, 1m, 0m, "WHT-REMIT-OVERALLOC");
            await AssertTaxIntegrityRejectedAsync($"""
                INSERT INTO public."SettlementComponentAllocations"
                    ("Id", "CompanyId", "SettlementKind", "SettlementAllocationId", "InvoiceId",
                     "ComponentKind", "InvoiceLineId", "TaxComponentId", "AmountApplied", "CreatedAt")
                VALUES
                    ('{Guid.NewGuid()}', '{company}', 'TX', '{overAllocationId}', '{apInvoiceId}',
                     1, NULL, '{apWht}', 1, NOW());
                """);
        }

        [PostgresFact]
        public async Task AR_VAT_posting_rejects_wrong_type_or_foreign_company_tax_accounts()
        {
            await using var db = await TestDb.CreateAsync();
            var company = Guid.NewGuid();
            var otherCompany = Guid.NewGuid();
            var income = new GlAccount { CompanyId = company, Code = "4000", Name = "Revenue", Type = GlAccountType.Income };
            var arControl = new GlAccount { CompanyId = company, Code = "1100", Name = "AR Control", Type = GlAccountType.Asset };
            var foreignVat = new GlAccount { CompanyId = otherCompany, Code = "2100", Name = "Foreign VAT", Type = GlAccountType.Liability };
            var customer = new Customer { CompanyId = company, Code = "C001", Name = "Test customer" };
            var tax = new TaxCode { CompanyId = company, Code = "VAT15", Name = "VAT 15%", Rate = 0.15m, Type = TaxType.VAT, IsActive = true, EffectiveFrom = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) };
            await using (var seed = db.NewContext(null))
            {
                seed.GlAccounts.AddRange(income, arControl, foreignVat);
                seed.Customers.Add(customer);
                seed.TaxCodes.Add(tax);
                await seed.SaveChangesAsync();
            }

            Guid invoiceId;
            await using (var ctx = db.NewContext(company))
            {
                var ar = new ArService(ctx, Gl(ctx));
                var invoice = await ar.CreateInvoiceAsync(company, customer.Id, Oct15, "USD", 1m,
                    new[] { new ArInvoiceLineRequest("Service", 1m, 100m, tax.Id, income.Id) }, income.Id);
                invoiceId = invoice.Id;
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    ar.PostInvoiceAsync(company, invoice.Id, arControl.Id, income.Id));
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    ar.PostInvoiceAsync(company, invoice.Id, arControl.Id, foreignVat.Id));
            }

            await using (var verify = db.NewContext(company))
            {
                var invoice = await verify.ArInvoices.SingleAsync(x => x.Id == invoiceId);
                Assert.Equal(InvoiceStatus.Draft, invoice.Status);
                Assert.Null(invoice.VatOutputAccountId);
                Assert.Null(invoice.JournalEntryId);
            }
        }


        [PostgresFact]
        public async Task Dswt_filing_snapshot_is_idempotent_evidence_backed_and_payload_immutable()
        {
            await using var db = await TestDb.CreateAsync();
            var tenantId = Guid.NewGuid();
            var company = new Company
            {
                TenantId = tenantId,
                Name = "DSWT filing workflow company",
                BaseCurrency = "USD",
                FunctionalCurrency = "USD"
            };

            await using (var seed = db.NewContext(null))
            {
                seed.CustomerOrganisations.Add(new CustomerOrganisation
                {
                    Id = tenantId,
                    Name = "DSWT filing workflow tenant"
                });
                seed.Companies.Add(company);
                await seed.SaveChangesAsync();
            }

            await using var ctx = db.NewContext(company.Id, tenantId: tenantId);
            var persisted = await ctx.Companies.SingleAsync(x => x.Id == company.Id);
            persisted.ZimbabweTaxpayerTin = "TIN-FILING-123";
            ctx.ZimbabweDswtWithholdingRecords.Add(new ZimbabweDswtWithholdingRecord
            {
                CompanyId = company.Id,
                PaymentReference = "INTERMEDIARY-DSWT-001",
                IntermediaryName = "Zimbabwe Bank",
                SupplierName = "Foreign Cloud Ltd",
                SupplierCountryCode = "US",
                Currency = "USD",
                GrossPaymentAmount = 100m,
                WithholdingRate = 0.155m,
                WithheldAmount = 15.50m,
                SupplierRemittanceAmount = 84.50m,
                ServiceKind = ZimbabweDigitalServiceKind.ElectronicService,
                SupplierVatStatus = ZimbabweSupplierVatStatus.NotRegistered,
                PaymentRoute = ZimbabweDigitalPaymentRoute.ZimbabweIntermediary,
                ConsumedInZimbabwe = true,
                WithheldAt = new DateTime(2026, 11, 10, 9, 0, 0, DateTimeKind.Utc),
                TaxPeriodYear = 2026,
                TaxPeriodMonth = 11,
                EvidenceReference = "evidence://intermediary/001"
            });
            await ctx.SaveChangesAsync();

            var audit = new AuditService(ctx);
            var register = new ZimbabweDswtWithholdingRegisterService(ctx, audit);
            var workflow = new ZimbabweDswtFilingWorkflowService(ctx, register, audit);
            var request = new ZimbabweDswtFilingPreparationRequest(2026, 11, 1, "TIN-FILING-123");

            var first = await workflow.PrepareAsync(company.Id, request);
            var repeated = await workflow.PrepareAsync(company.Id, request);
            Assert.Equal(first.Id, repeated.Id);
            Assert.Equal(first.PayloadSha256, repeated.PayloadSha256);
            Assert.Equal(64, first.PayloadSha256.Length);
            Assert.Equal(64, first.IdempotencyKey.Length);
            Assert.Equal(ZimbabweDswtFilingStatus.Prepared, first.Status);

            var submittedAt = new DateTime(2026, 11, 28, 10, 0, 0, DateTimeKind.Utc);
            await workflow.MarkSubmittedAsync(company.Id, first.Id,
                new ZimbabweDswtFilingSubmissionRequest(submittedAt, "TARMS-REF-001", "evidence://submission/001"));
            var acknowledgedAt = submittedAt.AddMinutes(5);
            var acknowledged = await workflow.RecordAcknowledgementAsync(company.Id, first.Id,
                new ZimbabweDswtFilingAcknowledgementRequest(
                    acknowledgedAt, true, "TARMS-ACK-001", "evidence://ack/001"));
            Assert.Equal(ZimbabweDswtFilingStatus.Acknowledged, acknowledged.Status);
            Assert.Equal(15.50m, acknowledged.TaxAmount);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                workflow.ConfirmPaymentAsync(company.Id, first.Id,
                    new ZimbabweDswtFilingPaymentRequest(
                        acknowledgedAt.AddDays(1), "ZIMRA-PAY-001", 15m, "USD", "evidence://payment/wrong")));
            var paid = await workflow.ConfirmPaymentAsync(company.Id, first.Id,
                new ZimbabweDswtFilingPaymentRequest(
                    acknowledgedAt.AddDays(1), "ZIMRA-PAY-001", 15.50m, "USD", "evidence://payment/001"));
            Assert.Equal(ZimbabweDswtFilingStatus.PaymentConfirmed, paid.Status);
            Assert.Equal("ZIMRA-PAY-001", paid.PaymentReference);

            first.PayloadJson = "{}";
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => ctx.SaveChangesAsync());
            Assert.Contains("immutable", error.Message.ToLowerInvariant());
        }

        [PostgresFact]
        public async Task Dswt_monthly_return_requires_company_tin_and_rejects_a_mismatched_tin()
        {
            await using var db = await TestDb.CreateAsync();
            var tenantId = Guid.NewGuid();
            var company = new Company
            {
                TenantId = tenantId,
                Name = "DSWT TIN test company",
                BaseCurrency = "USD",
                FunctionalCurrency = "USD"
            };

            await using (var seed = db.NewContext(null))
            {
                seed.CustomerOrganisations.Add(new CustomerOrganisation
                {
                    Id = tenantId,
                    Name = "DSWT TIN test tenant"
                });
                seed.Companies.Add(company);
                await seed.SaveChangesAsync();
            }

            await using var ctx = db.NewContext(company.Id, tenantId: tenantId);

            var service = new ZimbabweDswtWithholdingRegisterService(ctx, new AuditService(ctx));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.GenerateMonthlyReturnSummaryAsync(company.Id, 2026, 11, "TIN-123456"));

            var persistedCompany = await ctx.Companies.SingleAsync(x => x.Id == company.Id);
            persistedCompany.ZimbabweTaxpayerTin = "TIN-123456";
            await ctx.SaveChangesAsync();

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.GenerateMonthlyReturnSummaryAsync(company.Id, 2026, 11, "TIN-654321"));

            var summary = await service.GenerateMonthlyReturnSummaryAsync(
                company.Id, 2026, 11, " tin-123456 ");
            Assert.Equal("TIN-123456", summary.TaxpayerTin);
            Assert.Equal("DSWT TIN test company", summary.TaxpayerName);
            Assert.Equal(0, summary.PaymentCount);
        }


public async Task Legacy_customer_organisation_migration_assigns_four_confirmed_companies_to_distinct_tenants()
        {
            // Reproduce the real legacy state: stop immediately before the tenant foundation,
            // insert the four pre-existing companies, then apply the repository migrations.
            await using var db = await TestDb.CreateAsync(
                "20261124084104_ControlsAndAutomation");

            var nevtech = Guid.Parse("af4b0522-e4cb-4e34-bfdc-dcdc270d22ac");
            var rmz = Guid.Parse("2c1eca55-a7cd-4436-aaea-873141e74b39");
            var smith = Guid.Parse("2187ef65-1c47-4f65-8541-1b543e377b70");
            var starnet = Guid.Parse("591c3f64-d2a7-40d0-8067-a06bd977667d");

            await db.ExecuteDatabaseAsync($"""
                INSERT INTO public."Companies"
                    ("Id", "Name", "BaseCurrency", "FunctionalCurrency", "FiscalYearStartMonth",
                     "Timezone", "IsActive", "AccountingBasis", "IsPublicSectorEntity",
                     "IsNgoEntity", "CreatedAt", "ParentCompanyId")
                VALUES
                    ('{nevtech}', 'NevTech Technology', 'USD', 'USD', 1, 'Africa/Harare', TRUE, 0, FALSE, FALSE, NOW(), '{nevtech}'),
                    ('{rmz}', 'RMZ', 'USD', 'USD', 1, 'Africa/Harare', TRUE, 0, FALSE, FALSE, NOW(), NULL),
                    ('{smith}', 'Smith Holdings ', 'USD', 'USD', 1, 'Africa/Harare', TRUE, 0, FALSE, FALSE, NOW(), NULL),
                    ('{starnet}', 'Starnet', 'USD', 'USD', 1, 'Africa/Harare', TRUE, 0, FALSE, FALSE, NOW(), NULL);
                """);
            await db.ExecuteDatabaseAsync($"""
                INSERT INTO public."Roles" ("Id","Name","PermissionsJson","IsSystemRole","CreatedAt","CompanyId")
                VALUES
                    ('10000000-0000-4000-8000-000000000001','Administrator','["*"]',TRUE,NOW(),'{nevtech}'),
                    ('10000000-0000-4000-8000-000000000002','Administrator','["*"]',TRUE,NOW(),'{rmz}'),
                    ('10000000-0000-4000-8000-000000000003','Administrator','["*"]',TRUE,NOW(),'{smith}'),
                    ('10000000-0000-4000-8000-000000000004','Administrator','["*"]',TRUE,NOW(),'{starnet}');

                INSERT INTO public."Users"
                    ("Id","Email","PasswordHash","RoleId","IsActive","TotpEnabled","FirstName","LastName","CreatedAt","CompanyId")
                VALUES
                    ('20000000-0000-4000-8000-000000000001','nevtech-admin@example.invalid','synthetic-hash-1','10000000-0000-4000-8000-000000000001',TRUE,FALSE,'Test','Admin',NOW(),'{nevtech}'),
                    ('20000000-0000-4000-8000-000000000002','rmz-admin@example.invalid','synthetic-hash-2','10000000-0000-4000-8000-000000000002',TRUE,FALSE,'Test','Admin',NOW(),'{rmz}'),
                    ('20000000-0000-4000-8000-000000000003','smith-admin@example.invalid','synthetic-hash-3','10000000-0000-4000-8000-000000000003',TRUE,FALSE,'Test','Admin',NOW(),'{smith}'),
                    ('20000000-0000-4000-8000-000000000004','starnet-admin@example.invalid','synthetic-hash-4','10000000-0000-4000-8000-000000000004',TRUE,FALSE,'Test','Admin',NOW(),'{starnet}');
                """);

            await using (var migrate = db.NewContext(null))
                await migrate.Database.MigrateAsync();

            await using var verify = db.NewContext(null);
            var companies = await verify.Companies.IgnoreQueryFilters()
                .OrderBy(c => c.Name)
                .Select(c => new { c.Id, c.Name, c.TenantId, c.ParentCompanyId })
                .ToListAsync();
            var tenants = await verify.CustomerOrganisations.IgnoreQueryFilters()
                .OrderBy(t => t.Name)
                .Select(t => new { t.Id, t.Name, t.IsActive })
                .ToListAsync();

            Assert.Equal(4, companies.Count);
            Assert.Equal(4, tenants.Count);
            Assert.Equal(4, companies.Select(c => c.TenantId).Distinct().Count());
            Assert.All(companies, c => Assert.Contains(tenants, t => t.Id == c.TenantId && t.IsActive));
            Assert.Equal(nevtech, companies.Single(c => c.Id == nevtech).ParentCompanyId);
            Assert.Equal("Smith Holdings ", companies.Single(c => c.Id == smith).Name);
            Assert.Equal(new[] { "NevTech Technology", "RMZ", "Smith Holdings", "Starnet" },
                tenants.Select(t => t.Name).ToArray());

            var memberships = await verify.CompanyMemberships.IgnoreQueryFilters().ToListAsync();
            Assert.Equal(4, memberships.Count);
            Assert.All(memberships, m => Assert.True(m.IsActive && m.IsDefault));
            Assert.Equal(4, memberships.Select(m => m.CompanyId).Distinct().Count());

            var subscriptions = await verify.TenantSubscriptions.IgnoreQueryFilters().ToListAsync();
            Assert.Equal(4, subscriptions.Count);
            Assert.All(subscriptions, s =>
            {
                Assert.Equal("Trial", s.Status);
                Assert.True(s.TrialEndsAt.HasValue && s.TrialEndsAt.Value > DateTime.UtcNow);
                Assert.True(s.CurrentPeriodEndsAt.HasValue && s.CurrentPeriodEndsAt.Value > DateTime.UtcNow);
                Assert.Equal(0, s.SeatOverride);
                Assert.Equal(0, s.CompanyOverride);
            });
            var trialPlan = await verify.SubscriptionPlans.IgnoreQueryFilters().SingleAsync(p => p.Code == "TRIAL");
            Assert.Equal(5, trialPlan.MaxSeats);
            Assert.Equal(1, trialPlan.MaxCompanies);
            Assert.Equal("[\"*\"]", trialPlan.ModuleCodesJson);

            var onboardings = await verify.TenantOnboardings.IgnoreQueryFilters().ToListAsync();
            Assert.Equal(4, onboardings.Count);
            Assert.All(onboardings, o => Assert.Equal("AdministratorCreated", o.Status));

            var preservedHashes = await verify.Users.IgnoreQueryFilters().OrderBy(u => u.Email)
                .Select(u => u.PasswordHash).ToArrayAsync();
            Assert.Equal(new[] { "synthetic-hash-1", "synthetic-hash-2", "synthetic-hash-3", "synthetic-hash-4" }, preservedHashes);
        }

public async Task Login_issues_tenant_claims_and_preserves_the_existing_password_hash()
        {
            await using var db = await TestDb.CreateAsync();
            var tenantId = Guid.NewGuid();
            var companyId = Guid.NewGuid();
            var roleId = Guid.NewGuid();
            var userId = Guid.NewGuid();
            const string password = "Integration-Test-Password-2026!";
            const string email = "legacy-admin@tenant-test.invalid";
            var originalHash = AuthService.HashPassword(password);

            await using (var seed = db.NewContext(null))
            {
                seed.CustomerOrganisations.Add(new CustomerOrganisation
                {
                    Id = tenantId, Name = "Tenant Login Test", IsActive = true
                });
                seed.Companies.Add(new Company
                {
                    Id = companyId, TenantId = tenantId, Name = "Tenant Login Test Company",
                    BaseCurrency = "ZWG", FunctionalCurrency = "ZWG", IsActive = true
                });
                seed.Roles.Add(new Role
                {
                    Id = roleId, CompanyId = companyId, Name = "Administrator",
                    IsSystemRole = true, PermissionsJson = "[]"
                });
                seed.Users.Add(new User
                {
                    Id = userId, CompanyId = companyId, RoleId = roleId, Email = email,
                    PasswordHash = originalHash, FirstName = "Integration", LastName = "Administrator",
                    IsActive = true
                });
                await seed.SaveChangesAsync();
            }

            const string jwtSecret = "integration-test-signing-secret-at-least-32-bytes";
            await using (var loginContext = db.NewContext(null))
            {
                var auth = new AuthService(loginContext, jwtSecret, "ApexERP.IntegrationTests");
                var result = await auth.LoginAsync(email, password);
                Assert.Equal("ZWG", result.FunctionalCurrency);
                var token = new JwtSecurityTokenHandler().ReadJwtToken(result.AccessToken);

                Assert.Equal(userId.ToString(), token.Claims.Single(c => c.Type == "sub").Value);
                Assert.Equal(companyId.ToString(), token.Claims.Single(c => c.Type == "company_id").Value);
                Assert.Equal(tenantId.ToString(), token.Claims.Single(c => c.Type == "tenant_id").Value);
            }

            await using var verify = db.NewContext(null);
            var stored = await verify.Users.IgnoreQueryFilters().SingleAsync(u => u.Id == userId);
            Assert.Equal(originalHash, stored.PasswordHash);
        }

public async Task Legacy_customer_organisation_migration_fails_closed_for_a_partial_legacy_company_set()
        {
            await using var db = await TestDb.CreateAsync(
                "20261124084104_ControlsAndAutomation");

            var companyId = Guid.Parse("af4b0522-e4cb-4e34-bfdc-dcdc270d22ac");
            await db.ExecuteDatabaseAsync($"""
                INSERT INTO public."Companies"
                    ("Id", "Name", "BaseCurrency", "FunctionalCurrency", "FiscalYearStartMonth",
                     "Timezone", "IsActive", "AccountingBasis", "IsPublicSectorEntity",
                     "IsNgoEntity", "CreatedAt", "ParentCompanyId")
                VALUES
                    ('{companyId}', 'NevTech Technology', 'USD', 'USD', 1, 'Africa/Harare', TRUE, 0, FALSE, FALSE, NOW(), '{companyId}');
                """);

            await using (var migrate = db.NewContext(null))
            {
                var exception = await Assert.ThrowsAsync<PostgresException>(
                    () => migrate.Database.MigrateAsync());
                Assert.Equal("22012", exception.SqlState);
            }

            // Earlier schema migrations remain applied; the failed data migration itself
            // must leave no partial tenant rows or company assignments.
            await using var verify = new NpgsqlConnection(db.ConnectionString);
            await verify.OpenAsync();
            await using var command = verify.CreateCommand();
            command.CommandText = """
                SELECT
                    (SELECT COUNT(*) FROM "CustomerOrganisations") AS tenant_count,
                    (SELECT COUNT(*) FROM "Companies" WHERE "TenantId" IS NOT NULL) AS assigned_company_count,
                    (SELECT COUNT(*) FROM "__EFMigrationsHistory"
                     WHERE "MigrationId" = '20261126165020_AddCustomerOrganisationTenantFoundation') AS tenant_schema_migration_count,
                    (SELECT COUNT(*) FROM "__EFMigrationsHistory"
                     WHERE "MigrationId" = '20261127120000_AddEnterprisePlatformFoundation') AS enterprise_schema_migration_count,
                    (SELECT COUNT(*) FROM "__EFMigrationsHistory"
                     WHERE "MigrationId" = '20261127130000_BackfillApprovedLegacyTenantProvisioning') AS tenant_backfill_migration_count;
                """;
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal(0L, reader.GetInt64(0));
            Assert.Equal(0L, reader.GetInt64(1));
            Assert.Equal(1L, reader.GetInt64(2));
            Assert.Equal(1L, reader.GetInt64(3));
            Assert.Equal(0L, reader.GetInt64(4));
        }


        [PostgresFact]
        public async Task Tax_mapping_versions_enforce_unique_null_tax_code_keys()
        {
            await using var db = await TestDb.CreateAsync();
            var tenantId = Guid.NewGuid();
            var companyId = Guid.NewGuid();
            var accountId = Guid.NewGuid();

            await using (var seed = db.NewContext(null))
            {
                seed.CustomerOrganisations.Add(new CustomerOrganisation
                {
                    Id = tenantId,
                    Name = "Tax mapping uniqueness tenant"
                });
                seed.Companies.Add(new Company
                {
                    Id = companyId,
                    TenantId = tenantId,
                    Name = "Tax mapping uniqueness company",
                    BaseCurrency = "USD",
                    FunctionalCurrency = "USD"
                });
                seed.GlAccounts.Add(new GlAccount
                {
                    Id = accountId, CompanyId = companyId, Code = "2230",
                    Name = "WHT Payable", Type = GlAccountType.Liability
                });
                await seed.SaveChangesAsync();
            }
            await db.ExecuteDatabaseAsync($"""
                INSERT INTO public."TaxAccountMappings"
                    ("Id", "CompanyId", "TaxType", "Purpose", "TaxCodeId", "GlAccountId",
                     "VersionNumber", "EffectiveFrom", "Status", "CreatedAt")
                VALUES
                    ('{Guid.NewGuid()}', '{companyId}', 1, 'AP-WHT-PAYABLE', NULL,
                     '{accountId}', 1, '2026-01-01T00:00:00Z', 0, NOW());
                """);

            var duplicateMapping = await Assert.ThrowsAsync<PostgresException>(() =>
                db.ExecuteDatabaseAsync($"""
                    INSERT INTO public."TaxAccountMappings"
                        ("Id", "CompanyId", "TaxType", "Purpose", "TaxCodeId", "GlAccountId",
                         "VersionNumber", "EffectiveFrom", "Status", "CreatedAt")
                    VALUES
                        ('{Guid.NewGuid()}', '{companyId}', 1, 'AP-WHT-PAYABLE', NULL,
                         '{accountId}', 1, '2026-01-01T00:00:00Z', 0, NOW());
                    """));
            Assert.Equal("23505", duplicateMapping.SqlState);

            await db.ExecuteDatabaseAsync($"""
                INSERT INTO public."PublicSectorTaxBudgetPolicies"
                    ("Id", "CompanyId", "TaxType", "TaxCodeId", "Treatment", "VersionNumber",
                     "EffectiveFrom", "Status", "CreatedAt")
                VALUES
                    ('{Guid.NewGuid()}', '{companyId}', 1, NULL, 0, 1,
                     '2026-01-01T00:00:00Z', 0, NOW());
                """);

            var duplicatePolicy = await Assert.ThrowsAsync<PostgresException>(() =>
                db.ExecuteDatabaseAsync($"""
                    INSERT INTO public."PublicSectorTaxBudgetPolicies"
                        ("Id", "CompanyId", "TaxType", "TaxCodeId", "Treatment", "VersionNumber",
                         "EffectiveFrom", "Status", "CreatedAt")
                    VALUES
                        ('{Guid.NewGuid()}', '{companyId}', 1, NULL, 0, 1,
                         '2026-01-01T00:00:00Z', 0, NOW());
                    """));
            Assert.Equal("23505", duplicatePolicy.SqlState);
        }

        [PostgresFact]
        public async Task Ipsas24_settlement_source_migration_rolls_back_its_own_foreign_key_name()
        {
            await using var db = await TestDb.CreateAsync();
            await using var ctx = db.NewContext(null);
            var migrator = ctx.Database.GetService<IMigrator>();

            await migrator.MigrateAsync("20261128040000_AddIpsas24BudgetExecutionActuals");

            await using var connection = new NpgsqlConnection(db.ConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT
                    (SELECT COUNT(*) FROM information_schema.columns
                     WHERE table_schema = 'public' AND table_name = 'ArInvoices'
                       AND column_name = 'FundCentreId'),
                    (SELECT COUNT(*) FROM pg_constraint
                     WHERE conname = 'FK_ArInvoices_FundCentres_FundCentreId');
                """;
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal(0L, reader.GetInt64(0));
            Assert.Equal(0L, reader.GetInt64(1));
        }

        [PostgresFact]
        public async Task Ipsas24_budget_reconciliation_migration_restores_the_original_index_on_rollback()
        {
            await using var db = await TestDb.CreateAsync();
            await using var ctx = db.NewContext(null);
            var migrator = ctx.Database.GetService<IMigrator>();

            await migrator.MigrateAsync("20261128240000_AddIpsas24TaxAllocationControls");

            await using var connection = new NpgsqlConnection(db.ConnectionString);
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT
                    (SELECT COUNT(*) FROM pg_indexes
                     WHERE schemaname = 'public'
                       AND indexname = 'UX_PublicSectorBudgetRecon_SourceScope'),
                    (SELECT COUNT(*) FROM pg_indexes
                     WHERE schemaname = 'public'
                       AND indexname = 'UX_PublicSectorBudgetRecon_Description');
                """;
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal(0L, reader.GetInt64(0));
            Assert.Equal(1L, reader.GetInt64(1));
        }


        [PostgresFact]
        public async Task Payroll_leave_employee_lock_serializes_overlapping_request_checks()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var employeeId = Guid.NewGuid();
            var userId = Guid.NewGuid();
            await using (var seed = db.NewContext(companyId, userId))
            {
                seed.Companies.Add(new Company { Id = companyId, Name = "Payroll leave lock test" });
                seed.Employees.Add(new Employee
                {
                    Id = employeeId, CompanyId = companyId, EmployeeNo = "LEAVE-001",
                    FirstName = "Test", LastName = "Employee", StartDate = DateTime.SpecifyKind(new DateTime(2026, 1, 1), DateTimeKind.Utc),
                    BasicSalary = 1000m, Currency = "USD", LeaveDaysBalance = 22
                });
                await seed.SaveChangesAsync();
            }

            var lockKey = $"employee-activity:{companyId:N}:{employeeId:N}";
            await using var first = db.NewContext(companyId, userId);
            await using var firstTransaction = await first.Database.BeginTransactionAsync();
            await first.AcquireTransactionLockAsync(lockKey);
            first.LeaveRequests.Add(new LeaveRequest
            {
                CompanyId = companyId, EmployeeId = employeeId,
                StartDate = DateTime.SpecifyKind(new DateTime(2026, 12, 21), DateTimeKind.Utc), EndDate = DateTime.SpecifyKind(new DateTime(2026, 12, 23), DateTimeKind.Utc),
                Days = 3, LeaveType = "Annual", Status = WorkflowStatus.Pending, CreatedBy = userId
            });
            await first.SaveChangesAsync();

            await using var second = db.NewContext(companyId, Guid.NewGuid());
            var secondCheck = Task.Run(async () =>
            {
                await using var secondTransaction = await second.Database.BeginTransactionAsync();
                await second.AcquireTransactionLockAsync(lockKey);
                var overlap = await second.LeaveRequests.AnyAsync(x => x.CompanyId == companyId &&
                    x.EmployeeId == employeeId && x.Status != WorkflowStatus.Rejected &&
                    x.Status != WorkflowStatus.Cancelled && x.StartDate <= DateTime.SpecifyKind(new DateTime(2026, 12, 23), DateTimeKind.Utc) &&
                    x.EndDate >= DateTime.SpecifyKind(new DateTime(2026, 12, 21), DateTimeKind.Utc));
                await secondTransaction.RollbackAsync();
                return overlap;
            });

            await firstTransaction.CommitAsync();
            Assert.True(await secondCheck);
        }


        [PostgresFact]
        public async Task Payroll_employee_lifecycle_lock_serializes_status_and_salary_changes()
        {
            await using var db = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var employeeId = Guid.NewGuid();
            await using (var seed = db.NewContext(null))
            {
                seed.Companies.Add(new Company { Id = companyId, Name = "Employee lifecycle lock test" });
                await seed.SaveChangesAsync();
            }
            await using (var seed = db.NewContext(companyId, Guid.NewGuid()))
            {
                seed.Employees.Add(new Employee
                {
                    Id = employeeId, CompanyId = companyId, EmployeeNo = "LIFE-001",
                    FirstName = "Lifecycle", LastName = "Employee",
                    StartDate = DateTime.SpecifyKind(new DateTime(2026, 1, 1), DateTimeKind.Utc),
                    BasicSalary = 1000m, Currency = "USD", IsActive = true
                });
                await seed.SaveChangesAsync();
            }

            var lockKey = $"employee-activity:{companyId:N}:{employeeId:N}";
            await using var first = db.NewContext(companyId, Guid.NewGuid());
            await using var firstTransaction = await first.Database.BeginTransactionAsync();
            await first.AcquireTransactionLockAsync(lockKey);
            var employee = await first.Employees.SingleAsync(x => x.Id == employeeId);
            employee.BasicSalary = 1250m;
            await first.SaveChangesAsync();

            await using var second = db.NewContext(companyId, Guid.NewGuid());
            var secondCheck = Task.Run(async () =>
            {
                await using var transaction = await second.Database.BeginTransactionAsync();
                await second.AcquireTransactionLockAsync(lockKey);
                var current = await second.Employees.SingleAsync(x => x.Id == employeeId);
                var salary = current.BasicSalary;
                await transaction.RollbackAsync();
                return salary;
            });

            await firstTransaction.CommitAsync();
            Assert.Equal(1250m, await secondCheck);
        }

        [PostgresFact]
        public async Task Payroll_employee_queries_are_scoped_to_the_selected_company()
        {
            await using var db = await TestDb.CreateAsync();
            var companyA = Guid.NewGuid();
            var companyB = Guid.NewGuid();
            await using (var companies = db.NewContext(null))
            {
                companies.Companies.AddRange(
                    new Company { Id = companyA, Name = "Payroll tenant A" },
                    new Company { Id = companyB, Name = "Payroll tenant B" });
                await companies.SaveChangesAsync();
            }
            await using (var tenantA = db.NewContext(companyA))
            {
                var employeeA = new Employee { CompanyId = companyA, EmployeeNo = "A-001", FirstName = "Tenant", LastName = "A",
                    StartDate = DateTime.SpecifyKind(new DateTime(2026, 1, 1), DateTimeKind.Utc), BasicSalary = 1000m, Currency = "USD" };
                tenantA.Employees.Add(employeeA);
                tenantA.Departments.Add(new Department { CompanyId = companyA, Name = "A Department" });
                tenantA.LeaveRequests.Add(new LeaveRequest { CompanyId = companyA, EmployeeId = employeeA.Id,
                    StartDate = DateTime.SpecifyKind(new DateTime(2026, 12, 21), DateTimeKind.Utc),
                    EndDate = DateTime.SpecifyKind(new DateTime(2026, 12, 22), DateTimeKind.Utc), Days = 2 });
                await tenantA.SaveChangesAsync();
            }
            await using (var tenantB = db.NewContext(companyB))
            {
                var employeeB = new Employee { CompanyId = companyB, EmployeeNo = "B-001", FirstName = "Tenant", LastName = "B",
                    StartDate = DateTime.SpecifyKind(new DateTime(2026, 1, 1), DateTimeKind.Utc), BasicSalary = 1000m, Currency = "USD" };
                tenantB.Employees.Add(employeeB);
                tenantB.Departments.Add(new Department { CompanyId = companyB, Name = "B Department" });
                tenantB.LeaveRequests.Add(new LeaveRequest { CompanyId = companyB, EmployeeId = employeeB.Id,
                    StartDate = DateTime.SpecifyKind(new DateTime(2026, 12, 21), DateTimeKind.Utc),
                    EndDate = DateTime.SpecifyKind(new DateTime(2026, 12, 22), DateTimeKind.Utc), Days = 2 });
                await tenantB.SaveChangesAsync();
            }

            await using var companyAContext = db.NewContext(companyA);
            var visible = await companyAContext.Employees.OrderBy(x => x.EmployeeNo).ToListAsync();
            Assert.Single(visible);
            Assert.Equal("A-001", visible[0].EmployeeNo);
            Assert.Equal(new[] { "A Department" }, await companyAContext.Departments.Select(x => x.Name).ToArrayAsync());
            Assert.Equal(1, await companyAContext.LeaveRequests.CountAsync());
            Assert.All(await companyAContext.LeaveRequests.ToListAsync(), x => Assert.Equal(companyA, x.CompanyId));
        }

        [PostgresFact]
        public async Task Payroll_runs_and_included_lines_are_scoped_to_the_selected_company()
        {
            await using var db = await TestDb.CreateAsync();
            var companyA = Guid.NewGuid();
            var companyB = Guid.NewGuid();
            await using (var companies = db.NewContext(null))
            {
                companies.Companies.AddRange(
                    new Company { Id = companyA, Name = "Payroll run tenant A" },
                    new Company { Id = companyB, Name = "Payroll run tenant B" });
                await companies.SaveChangesAsync();
            }

            var employeeAId = Guid.NewGuid();
            var employeeBId = Guid.NewGuid();
            foreach (var (companyId, employeeId, employeeNo, basicPay) in new[]
            {
                (companyA, employeeAId, "RUN-A-001", 1000m),
                (companyB, employeeBId, "RUN-B-001", 2000m)
            })
            {
                await using var tenant = db.NewContext(companyId, Guid.NewGuid());
                var employee = new Employee
                {
                    Id = employeeId, CompanyId = companyId, EmployeeNo = employeeNo,
                    FirstName = "Payroll", LastName = "Employee",
                    StartDate = DateTime.SpecifyKind(new DateTime(2026, 1, 1), DateTimeKind.Utc),
                    BasicSalary = basicPay, Currency = "USD", IsActive = true
                };
                var run = new PayrollRun
                {
                    Id = Guid.NewGuid(), CompanyId = companyId, PeriodMonth = 12, PeriodYear = 2026,
                    Currency = "USD", Status = PayrollRunStatus.Draft
                };
                run.Lines.Add(new PayrollLine
                {
                    Id = Guid.NewGuid(), EmployeeId = employeeId, BasicPay = basicPay,
                    Allowances = 0m, GrossPay = basicPay, Paye = 100m, NssaEmployee = 45m,
                    NssaEmployer = 45m, AidsLevy = 3m, OtherDeductions = 0m, NetPay = basicPay - 148m
                });
                tenant.Employees.Add(employee);
                tenant.PayrollRuns.Add(run);
                await tenant.SaveChangesAsync();
            }

            await using var companyAContext = db.NewContext(companyA);
            var visibleRuns = await companyAContext.PayrollRuns.Include(x => x.Lines).ToListAsync();
            Assert.Single(visibleRuns);
            Assert.Equal(companyA, visibleRuns[0].CompanyId);
            Assert.Single(visibleRuns[0].Lines);
            Assert.Equal(employeeAId, visibleRuns[0].Lines.Single().EmployeeId);
            Assert.DoesNotContain(visibleRuns.SelectMany(x => x.Lines), x => x.EmployeeId == employeeBId);
        }


        [PostgresFact]
        public async Task Period_close_requires_exact_period_end_reconciliations_and_independent_signoff()
        {
            await using var db = await TestDb.CreateAsync();
            var company = Guid.NewGuid();
            var preparer = Guid.NewGuid();
            var reviewer = Guid.NewGuid();
            var periodEnd = new DateTime(2026, 10, 31, 0, 0, 0, DateTimeKind.Utc);
            var periodId = Guid.NewGuid();

            await using var context = db.NewContext(company, preparer);
            context.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId,
                CompanyId = company,
                Year = 2026,
                PeriodNo = 10,
                StartDate = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc),
                EndDate = periodEnd,
                Status = PeriodStatus.Open
            });

            // A signed-off reconciliation for a later date must not satisfy this period's close.
            foreach (var area in ReconciliationService.Areas)
            {
                context.ReconciliationRuns.Add(new ReconciliationRun
                {
                    CompanyId = company,
                    Area = area,
                    AsOfDate = periodEnd.AddDays(1),
                    SubledgerTotal = 100m,
                    GlTotal = 100m,
                    Difference = 0m,
                    Status = "SignedOff",
                    RunBy = preparer,
                    SignedOffBy = reviewer,
                    SignedOffAt = periodEnd.AddDays(2)
                });
            }
            await context.SaveChangesAsync();

            var audit = new AuditService(context);
            var close = new PeriodCloseService(context, new SettingsService(context), audit);
            var tasks = await close.EnsureChecklistAsync(company, periodId);
            var reconciliationTask = tasks.Single(t => t.Code == "SUBLEDGERS_RECONCILED");
            Assert.Equal("Blocked", reconciliationTask.Status);
            Assert.Contains("no reconciliation run exists", reconciliationTask.Note);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                close.WaiveAsync(company, reconciliationTask.Id, reviewer, "Period-end reconciliation evidence is missing."));

            // Correct the as-of date, but an unsigned reconciliation still cannot clear the gate.
            var runs = await context.ReconciliationRuns.Where(r => r.CompanyId == company).ToListAsync();
            foreach (var run in runs)
            {
                run.AsOfDate = periodEnd;
                run.Status = "Reconciled";
                run.SignedOffBy = null;
                run.SignedOffAt = null;
            }
            await context.SaveChangesAsync();

            tasks = await close.EvaluateAsync(company, periodId);
            reconciliationTask = tasks.Single(t => t.Code == "SUBLEDGERS_RECONCILED");
            Assert.Equal("Blocked", reconciliationTask.Status);
            Assert.Contains("independent reviewer sign-off is outstanding", reconciliationTask.Note);

            // Only a separate reviewer-signed reconciliation for the exact period end clears the gate.
            foreach (var run in runs)
            {
                run.Status = "SignedOff";
                run.SignedOffBy = reviewer;
                run.SignedOffAt = periodEnd.AddDays(2);
            }
            await context.SaveChangesAsync();

            tasks = await close.EvaluateAsync(company, periodId);
            reconciliationTask = tasks.Single(t => t.Code == "SUBLEDGERS_RECONCILED");
            Assert.Equal("Done", reconciliationTask.Status);
            Assert.Equal("All areas reconciled and independently signed off.", reconciliationTask.Note);
        }

        [PostgresFact]
        public async Task A_closed_period_can_be_permanently_locked_with_reason_and_cannot_then_be_reopened()
        {
            await using var db = await TestDb.CreateAsync();
            var company = Guid.NewGuid();
            var user = Guid.NewGuid();
            var periodId = Guid.NewGuid();
            var cashId = Guid.NewGuid();
            var incomeId = Guid.NewGuid();
            await using var context = db.NewContext(company, user);
            context.GlAccounts.AddRange(
                new GlAccount { Id = cashId, CompanyId = company, Code = "1000", Name = "Cash", Type = GlAccountType.Asset },
                new GlAccount { Id = incomeId, CompanyId = company, Code = "4000", Name = "Income", Type = GlAccountType.Income });
            context.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = company, Year = 2026, PeriodNo = 10,
                StartDate = new DateTime(2026, 10, 1, 0, 0, 0, DateTimeKind.Utc),
                EndDate = new DateTime(2026, 10, 31, 0, 0, 0, DateTimeKind.Utc),
                Status = PeriodStatus.Open
            });
            await context.SaveChangesAsync();

            var gl = new GlPostingService(context, new AuditService(context), new JournalControlOptions());
            var closed = await gl.ClosePeriodAsync(company, periodId, user);
            Assert.Equal(PeriodStatus.Closed, closed.Status);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                gl.LockPeriodAsync(company, periodId, user, " "));
            var locked = await gl.LockPeriodAsync(company, periodId, user, "Year-end review approved; period is final.");
            Assert.Equal(PeriodStatus.Locked, locked.Status);

            var reopen = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                gl.ReopenPeriodAsync(company, periodId, user, "Late correction requested."));
            Assert.Contains("locked period cannot be reopened", reopen.Message);

            var audit = await context.AuditLogs.Where(a => a.CompanyId == company && a.EntityId == periodId).ToListAsync();
            Assert.Contains(audit, a => a.Action == "Period.Closed");
            Assert.Contains(audit, a => a.Action == "Period.Locked");

            await Assert.ThrowsAsync<InvalidOperationException>(() => gl.PostAsync(company,
                new DateTime(2026, 10, 31, 12, 0, 0, DateTimeKind.Utc), JournalSource.Manual, "Late posting", "LOCKED-PERIOD-TEST",
                new[] { new GlLineRequest(cashId, 10m, 0m, "USD", 1m), new GlLineRequest(incomeId, 0m, 10m, "USD", 1m) }, postedBy: user));
        }
        [PostgresFact]
        public async Task Fiscal_year_close_transfers_profit_to_configured_retained_earnings_and_preserves_opening_balances()
        {
            await using var db = await TestDb.CreateAsync();
            var tenantId = Guid.NewGuid();
            var companyId = Guid.NewGuid();
            var userId = Guid.NewGuid();
            var cashId = Guid.NewGuid();
            var incomeId = Guid.NewGuid();
            var expenseId = Guid.NewGuid();
            var retainedId = Guid.NewGuid();
            await using var context = db.NewContext(companyId, userId, tenantId);
            context.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Fiscal Close Test Tenant" });
            context.Companies.Add(new Company { Id = companyId, TenantId = tenantId, Name = "Fiscal Close Test Company",
                BaseCurrency = "USD", FunctionalCurrency = "USD", FiscalYearStartMonth = 4 });
            await context.SaveChangesAsync();

            var audit = new AuditService(context);
            var gl = new GlPostingService(context, audit, new JournalControlOptions());
            var fiscal = new FiscalYearCloseService(context, gl, audit);
            var prepared = await fiscal.EnsureFiscalYearPeriodsAsync(companyId, userId, new DateTime(2027, 3, 31, 0, 0, 0, DateTimeKind.Utc));
            Assert.Equal(new DateTime(2026, 4, 1), prepared.FiscalYearStart.Date);
            Assert.Equal(new DateTime(2027, 3, 31), prepared.FiscalYearEnd.Date);
            Assert.Equal(12, prepared.Periods.Count);
            Assert.Equal(Enumerable.Range(0, 12).Select(i => new DateTime(2026, 4, 1).AddMonths(i).Month), prepared.Periods.Select(p => p.PeriodNo));

            context.GlAccounts.AddRange(
                new GlAccount { Id = cashId, CompanyId = companyId, Code = "1000", Name = "Cash", Type = GlAccountType.Asset, Currency = "USD" },
                new GlAccount { Id = incomeId, CompanyId = companyId, Code = "4000", Name = "Sales", Type = GlAccountType.Income, Currency = "USD" },
                new GlAccount { Id = expenseId, CompanyId = companyId, Code = "5000", Name = "Rent", Type = GlAccountType.Expense, Currency = "USD" },
                new GlAccount { Id = retainedId, CompanyId = companyId, Code = "3000", Name = "Retained Earnings", Type = GlAccountType.Equity, Currency = "USD" });
            await context.SaveChangesAsync();

            // A prior-year P&L balance must be cleared before this fiscal year can close.
            context.AccountingPeriods.Add(new AccountingPeriod { CompanyId = companyId, Year = 2026, PeriodNo = 3,
                StartDate = new DateTime(2026, 3, 1), EndDate = new DateTime(2026, 3, 31), Status = PeriodStatus.Open });
            await context.SaveChangesAsync();
            var priorYearJournal = await gl.PostAsync(companyId, new DateTime(2026, 3, 15, 12, 0, 0, DateTimeKind.Utc), JournalSource.Manual, "Prior-year sales", "FY-PRIOR-SALES",
                new[] { new GlLineRequest(cashId, 20m, 0m, "USD", 1m), new GlLineRequest(incomeId, 0m, 20m, "USD", 1m) }, postedBy: userId);

            await gl.PostAsync(companyId, new DateTime(2026, 4, 15, 12, 0, 0, DateTimeKind.Utc), JournalSource.Manual, "Sales receipt", "FY-TEST-SALES",
                new[] { new GlLineRequest(cashId, 100m, 0m, "USD", 1m), new GlLineRequest(incomeId, 0m, 100m, "USD", 1m) });
            var attributedJournal = await context.JournalEntries.SingleAsync(x => x.Reference == "FY-TEST-SALES");
            Assert.Equal(userId, attributedJournal.CreatedBy);
            var attributedAudit = await context.AuditLogs.SingleAsync(x =>
                x.EntityId == attributedJournal.Id && x.Action == "Journal.Posted");
            Assert.Equal(userId, attributedAudit.UserId);
            await gl.PostAsync(companyId, new DateTime(2026, 4, 16, 12, 0, 0, DateTimeKind.Utc), JournalSource.Manual, "Rent payment", "FY-TEST-RENT",
                new[] { new GlLineRequest(expenseId, 30m, 0m, "USD", 1m), new GlLineRequest(cashId, 0m, 30m, "USD", 1m) }, postedBy: userId);

            for (var i = 0; i < 11; i++) prepared.Periods[i].Status = i == 0 ? PeriodStatus.Closed : PeriodStatus.Locked;
            await context.SaveChangesAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() => fiscal.CloseFiscalYearAsync(companyId, userId, new DateTime(2027, 3, 31, 0, 0, 0, DateTimeKind.Utc)));

            await fiscal.ConfigureRetainedEarningsAccountAsync(companyId, userId, retainedId);
            await Assert.ThrowsAsync<InvalidOperationException>(() => fiscal.CloseFiscalYearAsync(companyId, userId, new DateTime(2027, 3, 31, 0, 0, 0, DateTimeKind.Utc)));
            await gl.ReverseAsync(companyId, priorYearJournal.Id, new DateTime(2026, 3, 16, 12, 0, 0, DateTimeKind.Utc), "Clear prior-year P&L balance", userId: userId);
            var incomeAccount = await context.GlAccounts.SingleAsync(a => a.Id == incomeId);
            incomeAccount.AllowedSourcesCsv = "Manual";
            await context.SaveChangesAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() => fiscal.CloseFiscalYearAsync(companyId, userId, new DateTime(2027, 3, 31, 0, 0, 0, DateTimeKind.Utc)));
            incomeAccount.AllowedSourcesCsv = null;
            await context.SaveChangesAsync();
            var result = await fiscal.CloseFiscalYearAsync(companyId, userId, new DateTime(2027, 3, 31, 0, 0, 0, DateTimeKind.Utc));
            Assert.False(result.AlreadyClosed);
            Assert.NotNull(result.ClosingJournal);
            Assert.Equal(JournalSource.YearEnd, result.ClosingJournal!.Source);
            Assert.Equal("FY-CLOSE:20260401:20270331", result.ClosingJournal.Reference);
            Assert.Equal(3, result.ClosingJournal.Lines.Count);
            Assert.Contains(result.ClosingJournal.Lines, l => l.GlAccountId == incomeId && l.Debit == 100m && l.Credit == 0m);
            Assert.Contains(result.ClosingJournal.Lines, l => l.GlAccountId == expenseId && l.Credit == 30m && l.Debit == 0m);
            Assert.Contains(result.ClosingJournal.Lines, l => l.GlAccountId == retainedId && l.Credit == 70m && l.Debit == 0m);

            var repeat = await fiscal.CloseFiscalYearAsync(companyId, userId, new DateTime(2027, 3, 31, 0, 0, 0, DateTimeKind.Utc));
            Assert.True(repeat.AlreadyClosed);
            Assert.Equal(result.ClosingJournal.Id, repeat.ClosingJournal!.Id);

            var draftCloseReversal = new JournalEntry
            {
                CompanyId = companyId, PeriodId = result.ClosingJournal.PeriodId,
                EntryNo = "FY-CLOSE-DRAFT-REV", EntryDate = new DateTime(2027, 3, 31),
                Source = JournalSource.YearEnd, Reference = result.ClosingJournal.Reference,
                Status = JournalStatus.Draft, ReversalOfId = result.ClosingJournal.Id
            };
            context.JournalEntries.Add(draftCloseReversal);
            await context.SaveChangesAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() => fiscal.CloseFiscalYearAsync(
                companyId, userId, new DateTime(2027, 3, 31, 0, 0, 0, DateTimeKind.Utc)));
            context.JournalEntries.Remove(draftCloseReversal);
            await context.SaveChangesAsync();

            await Assert.ThrowsAsync<InvalidOperationException>(() => gl.PostAsync(companyId,
                new DateTime(2027, 3, 30, 12, 0, 0, DateTimeKind.Utc), JournalSource.Manual, "Late year-end posting", "AFTER-FY-CLOSE",
                new[] { new GlLineRequest(cashId, 1m, 0m, "USD", 1m), new GlLineRequest(incomeId, 0m, 1m, "USD", 1m) }, postedBy: userId));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                gl.ReverseAsync(companyId, result.ClosingJournal.Id, new DateTime(2027, 3, 31, 0, 0, 0, DateTimeKind.Utc), "reverse year-end close", userId: userId));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                gl.ReopenPeriodAsync(companyId, prepared.Periods[0].Id, userId, "Reopen completed fiscal year."));

            var opening = await fiscal.GetOpeningBalanceContinuityAsync(companyId, new DateTime(2027, 4, 1, 0, 0, 0, DateTimeKind.Utc));
            Assert.True(opening.IsBalanced);
            Assert.Equal(0m, opening.NetDebitDifference);
            Assert.Contains(opening.Accounts, a => a.AccountId == cashId && a.NetDebitBalance == 70m);
            Assert.Contains(opening.Accounts, a => a.AccountId == retainedId && a.NetDebitBalance == -70m);
            Assert.DoesNotContain(opening.Accounts, a => a.AccountId == incomeId || a.AccountId == expenseId);

            var reporting = new ReportingService(context);
            var incomeStatement = await reporting.GetIncomeStatementAsync(companyId,
                new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc), new DateTime(2027, 3, 31, 0, 0, 0, DateTimeKind.Utc));
            Assert.Equal(100m, incomeStatement.TotalIncome);
            Assert.Equal(30m, incomeStatement.TotalExpense);
            Assert.Equal(70m, incomeStatement.NetProfit);
            var trialBalance = await reporting.GetTrialBalanceAsync(companyId, new DateTime(2027, 3, 31, 0, 0, 0, DateTimeKind.Utc));
            Assert.Equal(0m, trialBalance.Single(line => line.Code == "4000").Credit);
            Assert.Equal(0m, trialBalance.Single(line => line.Code == "4000").Debit);
            Assert.Equal(0m, trialBalance.Single(line => line.Code == "5000").Credit);
            Assert.Equal(0m, trialBalance.Single(line => line.Code == "5000").Debit);
            Assert.True((await reporting.GetBalanceSheetAsync(companyId, new DateTime(2027, 3, 31, 0, 0, 0, DateTimeKind.Utc))).IsBalanced);

            var closeChecklist = new PeriodCloseService(context, new SettingsService(context), audit);
            var tasks = await closeChecklist.EnsureChecklistAsync(companyId, prepared.Periods[11].Id);
            var yearEndTask = tasks.Single(t => t.Code == "YEAR_END_CLOSE_JOURNAL");
            Assert.Equal("Done", yearEndTask.Status);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                closeChecklist.WaiveAsync(companyId, yearEndTask.Id, userId, "The year-end transfer should be bypassed."));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                closeChecklist.AssertReadyAsync(companyId, prepared.Periods[11].Id));

            // Supply exact period-end reconciliation evidence with independent sign-off for all six sub-ledgers.
            var reviewerId = Guid.NewGuid();
            foreach (var area in ReconciliationService.Areas)
                context.ReconciliationRuns.Add(new ReconciliationRun
                {
                    CompanyId = companyId, Area = area, AsOfDate = prepared.Periods[11].EndDate.Date,
                    SubledgerTotal = 0m, GlTotal = 0m, Difference = 0m, Status = "SignedOff",
                    RunBy = userId, SignedOffBy = reviewerId, SignedOffAt = DateTime.UtcNow
                });
            await context.SaveChangesAsync();

            tasks = await closeChecklist.EnsureChecklistAsync(companyId, prepared.Periods[11].Id);
            Assert.All(tasks.Where(t => t.IsAutomatic), task => Assert.Equal("Done", task.Status));
            var depreciation = tasks.Single(t => t.Code == "DEPRECIATION_REVIEWED");
            await closeChecklist.CompleteManualAsync(companyId, depreciation.Id, userId, "Depreciation register reviewed and reconciled to the posted fixed-asset schedule.");
            var certification = tasks.Single(t => t.Code == "MANAGER_CERTIFICATION");
            await closeChecklist.CompleteManualAsync(companyId, certification.Id, reviewerId, "Finance manager certifies the year-end close evidence and ledger integrity.", canCertify: true);
            await closeChecklist.AssertReadyAsync(companyId, prepared.Periods[11].Id);

            var closedFinalPeriod = await gl.ClosePeriodAsync(companyId, prepared.Periods[11].Id, userId);
            Assert.Equal(PeriodStatus.Closed, closedFinalPeriod.Status);
            var lockedFinalPeriod = await gl.LockPeriodAsync(companyId, prepared.Periods[11].Id, userId, "Year-end close checklist certified and approved.");
            Assert.Equal(PeriodStatus.Locked, lockedFinalPeriod.Status);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                gl.ReopenPeriodAsync(companyId, prepared.Periods[11].Id, userId, "Attempt to reopen final locked fiscal-year period."));
        }

        [PostgresFact]
        public async Task Fiscal_year_close_and_retained_earnings_configuration_are_company_scoped()
        {
            await using var db = await TestDb.CreateAsync();
            var tenantA = Guid.NewGuid(); var tenantB = Guid.NewGuid();
            var companyA = Guid.NewGuid(); var companyB = Guid.NewGuid();
            var user = Guid.NewGuid(); var accountA = Guid.NewGuid();
            await using (var a = db.NewContext(companyA, user, tenantA))
            {
                a.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantA, Name = "Tenant A" });
                a.Companies.Add(new Company { Id = companyA, TenantId = tenantA, Name = "Company A", FiscalYearStartMonth = 1 });
                a.GlAccounts.Add(new GlAccount { Id = accountA, CompanyId = companyA, Code = "3000", Name = "Retained Earnings", Type = GlAccountType.Equity });
                await a.SaveChangesAsync();
                var audit = new AuditService(a);
                var service = new FiscalYearCloseService(a, new GlPostingService(a, audit, new JournalControlOptions()), audit);
                await service.ConfigureRetainedEarningsAccountAsync(companyA, user, accountA);
            }
            await using (var b = db.NewContext(companyB, user, tenantB))
            {
                b.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantB, Name = "Tenant B" });
                b.Companies.Add(new Company { Id = companyB, TenantId = tenantB, Name = "Company B", FiscalYearStartMonth = 1 });
                await b.SaveChangesAsync();
                var audit = new AuditService(b);
                var service = new FiscalYearCloseService(b, new GlPostingService(b, audit, new JournalControlOptions()), audit);
                await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.GetRetainedEarningsAccountAsync(companyA));
                Assert.Null(await service.GetRetainedEarningsAccountAsync(companyB));
            }
        }

        [PostgresFact]
        public async Task Concurrent_checklist_initialization_does_not_duplicate_tasks()
        {
            await using var db = await TestDb.CreateAsync();
            var company = Guid.NewGuid();
            var periodId = Guid.NewGuid();
            await using (var seed = db.NewContext(company))
            {
                seed.AccountingPeriods.Add(new AccountingPeriod
                {
                    Id = periodId, CompanyId = company, Year = 2026, PeriodNo = 10,
                    StartDate = new DateTime(2026, 10, 1), EndDate = new DateTime(2026, 10, 31),
                    Status = PeriodStatus.Open
                });
                await seed.SaveChangesAsync();
            }

            async Task InitializeAsync()
            {
                await using var context = db.NewContext(company, Guid.NewGuid());
                var service = new PeriodCloseService(context, new SettingsService(context), new AuditService(context));
                await service.EnsureChecklistAsync(company, periodId);
            }

            await Task.WhenAll(InitializeAsync(), InitializeAsync());
            await using var verify = db.NewContext(company);
            var tasks = await verify.PeriodCloseTasks.Where(t => t.CompanyId == company && t.PeriodId == periodId).ToListAsync();
            Assert.Equal(12, tasks.Count);
            Assert.All(tasks.GroupBy(t => t.Code), group => Assert.Single(group));
        }

        [PostgresFact]
        public async Task Manager_cannot_certify_using_stale_automatic_task_status()
        {
            await using var db = await TestDb.CreateAsync();
            var company = Guid.NewGuid();
            var user = Guid.NewGuid();
            var periodId = Guid.NewGuid();
            await using var context = db.NewContext(company, user);
            context.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = company, Year = 2026, PeriodNo = 10,
                StartDate = new DateTime(2026, 10, 1), EndDate = new DateTime(2026, 10, 31),
                Status = PeriodStatus.Open
            });
            var automatic = new PeriodCloseTask { CompanyId = company, PeriodId = periodId,
                Code = "UNKNOWN_AUTOMATIC", IsAutomatic = true, Status = "Done" };
            var certification = new PeriodCloseTask { CompanyId = company, PeriodId = periodId,
                Code = "MANAGER_CERTIFICATION", IsAutomatic = false, Status = "Open" };
            context.PeriodCloseTasks.AddRange(automatic, certification);
            await context.SaveChangesAsync();
            var close = new PeriodCloseService(context, new SettingsService(context), new AuditService(context));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                close.CompleteManualAsync(company, certification.Id, user, "Review complete", true));
            Assert.Equal("Blocked", automatic.Status);
            Assert.Equal("Open", certification.Status);
        }
    }
}


namespace ApexERP.Tests
{

    /// <summary>
    /// Concurrency acceptance for transaction-scoped advisory locks used by the
    /// Group, Exceptions and Public Sector mutation workflows. These tests run
    /// only against real PostgreSQL, never the in-memory provider.
    /// </summary>
    public sealed class EnterpriseConcurrencyPostgresAcceptanceTests
    {
        [PostgresFact]
        public async Task Group_exception_and_public_sector_lock_keys_serialize_concurrent_transactions()
        {
            await using var database = await TestDb.CreateAsync();
            var tenantId = Guid.NewGuid();
            var companyId = Guid.NewGuid();
            var sourceId = Guid.NewGuid();
            var lockKeys = new[]
            {
                $"group-structure:{tenantId:N}",
                $"exception-state:{companyId:N}:{sourceId:N}",
                $"public-sector-budget-version:{companyId:N}:2026:{PublicSectorBudgetVersionKind.Revised}"
            };

            foreach (var key in lockKeys)
                await AssertLockSerializesAsync(database, key);
        }

        private static async Task AssertLockSerializesAsync(TestDb database, string key)
        {
            await using var first = database.NewContext(null);
            await using var firstTransaction = await first.Database.BeginTransactionAsync();
            await first.AcquireTransactionLockAsync(key);

            var secondEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondAcquired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondTask = Task.Run(async () =>
            {
                await using var second = database.NewContext(null);
                await using var secondTransaction = await second.Database.BeginTransactionAsync();
                secondEntered.SetResult();
                await second.AcquireTransactionLockAsync(key);
                secondAcquired.SetResult();
                await secondTransaction.CommitAsync();
            });

            await secondEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await Task.Delay(150);
            Assert.False(secondAcquired.Task.IsCompleted);
            await firstTransaction.CommitAsync();
            await secondAcquired.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await secondTask.WaitAsync(TimeSpan.FromSeconds(10));
        }

        [PostgresFact]
        public async Task Concurrent_exception_raises_refresh_one_open_source_record_instead_of_duplicating_it()
        {
            await using var database = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var sourceId = Guid.NewGuid();

            await using (var seed = database.NewContext(null))
            {
                seed.Companies.Add(new Company { Id = companyId, Name = "Exception raise concurrency acceptance" });
                await seed.SaveChangesAsync();
            }

            async Task RaiseAsync(string message)
            {
                await using var context = database.NewContext(companyId, Guid.NewGuid());
                await using var transaction = await context.Database.BeginTransactionAsync();
                var service = new ExceptionQueueService(context, new AuditService(context));
                await service.RaiseAsync(companyId, ExceptionCategory.Other, "ConcurrentSource", sourceId,
                    message, Guid.NewGuid());
                await context.SaveChangesAsync();
                await transaction.CommitAsync();
            }

            await Task.WhenAll(RaiseAsync("First concurrent failure"), RaiseAsync("Second concurrent failure"));

            await using var verify = database.NewContext(companyId);
            var open = await verify.ExceptionItems.IgnoreQueryFilters()
                .Where(x => x.CompanyId == companyId && x.SourceType == "ConcurrentSource" &&
                    x.SourceId == sourceId && x.Status == ExceptionStatus.Open).ToListAsync();
            var item = Assert.Single(open);
            Assert.Equal(1, item.RetryCount);
            Assert.Contains(item.Message, new[] { "First concurrent failure", "Second concurrent failure" });
        }

        [PostgresFact]
        public async Task Concurrent_exception_closure_commits_exactly_one_terminal_transition_and_audit_event()
        {
            await using var database = await TestDb.CreateAsync();
            var companyId = Guid.NewGuid();
            var exceptionId = Guid.NewGuid();
            var actorA = Guid.NewGuid();
            var actorB = Guid.NewGuid();

            await using (var seed = database.NewContext(companyId))
            {
                seed.Companies.Add(new Company { Id = companyId, Name = "Exception concurrency acceptance" });
                seed.ExceptionItems.Add(new ExceptionItem
                {
                    Id = exceptionId,
                    CompanyId = companyId,
                    Category = ExceptionCategory.Other,
                    SourceType = "ConcurrencyAcceptance",
                    SourceId = Guid.NewGuid(),
                    Message = "Concurrent close acceptance",
                    Status = ExceptionStatus.Open
                });
                await seed.SaveChangesAsync();
            }

            async Task<bool> CloseAsync(Guid actor)
            {
                await using var context = database.NewContext(companyId, actor);
                var service = new ExceptionQueueService(context, new AuditService(context));
                try
                {
                    await service.CloseAsync(companyId, exceptionId, actor, ExceptionStatus.Resolved,
                        "Accepted after concurrent close test.");
                    return true;
                }
                catch (InvalidOperationException)
                {
                    return false;
                }
            }

            var outcomes = await Task.WhenAll(CloseAsync(actorA), CloseAsync(actorB));
            Assert.Single(outcomes.Where(x => x));

            await using var verify = database.NewContext(companyId);
            var persisted = await verify.ExceptionItems.IgnoreQueryFilters().SingleAsync(x => x.Id == exceptionId);
            Assert.Equal(ExceptionStatus.Resolved, persisted.Status);
            Assert.NotNull(persisted.ResolvedAt);
            Assert.NotNull(persisted.ResolvedBy);
            Assert.Equal("Accepted after concurrent close test.", persisted.ResolutionNote);
            Assert.Single(await verify.AuditLogs.IgnoreQueryFilters()
                .Where(x => x.CompanyId == companyId && x.EntityId == exceptionId &&
                    x.Action == "Exception.Resolved").ToListAsync());
        }
        [PostgresFact]
        public async Task Close_rechecks_waived_automatic_controls_and_invalidates_stale_certification()
        {
            await using var db = await TestDb.CreateAsync();
            var company = Guid.NewGuid();
            var periodId = Guid.NewGuid();
            var user = Guid.NewGuid();
            await using var context = db.NewContext(company, user);
            context.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = company, Year = 2026, PeriodNo = 10,
                StartDate = new DateTime(2026, 10, 1), EndDate = new DateTime(2026, 10, 31),
                Status = PeriodStatus.Open
            });
            var automatic = new PeriodCloseTask
            {
                CompanyId = company, PeriodId = periodId, Code = "UNKNOWN_AUTOMATIC",
                IsAutomatic = true, Status = "Waived"
            };
            var certification = new PeriodCloseTask
            {
                CompanyId = company, PeriodId = periodId, Code = "MANAGER_CERTIFICATION",
                IsAutomatic = false, Status = "Done", CompletedBy = user, CompletedAt = DateTime.UtcNow
            };
            context.PeriodCloseTasks.AddRange(automatic, certification);
            await context.SaveChangesAsync();
            var close = new PeriodCloseService(context, new SettingsService(context), new AuditService(context));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                close.WaiveAsync(company, certification.Id, user, "Manager certification cannot be bypassed."));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                close.WaiveAsync(company, automatic.Id, user, "Automatic controls cannot be bypassed."));
            await close.EvaluateAsync(company, periodId);
            Assert.Equal("Blocked", automatic.Status);
            Assert.Equal("Open", certification.Status);
            Assert.Null(certification.CompletedBy);
            Assert.Null(certification.CompletedAt);
        }

    }

}
