using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace ApexERP.Tests;

public sealed class TenantSessionRuntimeRoleIntegrationTests
{
    [PostgresFact]
    public async Task Rls_interceptor_assumes_apex_app_and_resets_role_before_connection_returns_to_pool()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var companyA1 = Guid.NewGuid();
        var companyA2 = Guid.NewGuid();
        var companyB = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.AddRange(
                new CustomerOrganisation { Id = tenantA, Name = "Runtime role tenant A" },
                new CustomerOrganisation { Id = tenantB, Name = "Runtime role tenant B" });
            seed.Companies.AddRange(
                new Company { Id = companyA1, TenantId = tenantA, Name = "Runtime role company A1", BaseCurrency = "USD", FunctionalCurrency = "USD" },
                new Company { Id = companyA2, TenantId = tenantA, Name = "Runtime role company A2", BaseCurrency = "USD", FunctionalCurrency = "USD" },
                new Company { Id = companyB, TenantId = tenantB, Name = "Runtime role company B", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.JobExecutions.Add(new JobExecution
            {
                CompanyId = companyB,
                JobCode = "tests.runtime-role-rls",
                RunKey = "2026-12-15",
                Status = "Succeeded"
            });
            await seed.SaveChangesAsync();
        }

        var rlsSql = ReadRepositoryFile("backend/database/hardening/002_row_level_security.sql");
        await db.ExecuteDatabaseAsync(rlsSql);

        // System bypass permits cross-tenant inspection, but child writes must still
        // preserve the parent/company relationship. The signed bypass is evaluated
        // by apex_rls_allowed; the parent EXISTS predicate remains mandatory in WITH CHECK.
        var childTables = new[]
        {
            "ApInvoiceLines", "ApPaymentAllocations", "ApPaymentRunItems", "ApprovalChainTiers",
            "ArInvoiceLines", "ArReceiptAllocations", "AssetVerificationScans", "BomLines",
            "GoodsReceiptLines", "GrantBudgetLines", "JournalLines", "PayrollLines",
            "PerformanceObligations", "PrepaymentScheduleLines", "PurchaseOrderLines",
            "RevenueScheduleLines", "SalesOrderLines", "SubAwardDisbursements", "WorkflowApprovals"
        };
        await using (var policyConnection = new NpgsqlConnection(db.ConnectionString))
        {
            await policyConnection.OpenAsync();
            await using var policyCommand = policyConnection.CreateCommand();
            policyCommand.CommandText = """
                SELECT count(*)
                FROM pg_policies
                WHERE schemaname = 'public'
                  AND policyname = 'apex_tenant_isolation'
                  AND tablename = ANY(@tables)
                  AND COALESCE(with_check, '') ILIKE '%EXISTS%'
                """;
            policyCommand.Parameters.AddWithValue("@tables", childTables);
            Assert.Equal(childTables.Length, Convert.ToInt32(await policyCommand.ExecuteScalarAsync()));
        }

        await db.SeedRlsContextSigningKeyAsync();
        await db.CreateReadOnlyRlsRoleAsync("apex_app");
        // The role helper intentionally starts SELECT-only. Grant the minimum
        // write permissions needed to exercise the scheduler's execution ledger.
        await db.ExecuteDatabaseAsync("""
            GRANT INSERT, UPDATE ON TABLE public."JobExecutions" TO apex_app
            """);
        // Preserve the owner-side SET ROLE path so the negative test proves it is rejected.
        await db.ExecuteDatabaseAsync("GRANT apex_app TO CURRENT_USER");
        const string runtimePassword = "runtime-role-only-test-password-2026-12";
        await db.ExecuteDatabaseAsync($"ALTER ROLE apex_app LOGIN PASSWORD '{runtimePassword}'");
        var runtimeConnectionString = new NpgsqlConnectionStringBuilder(db.ConnectionString)
        {
            Username = "apex_app",
            Password = runtimePassword,
            MinPoolSize = 1,
            MaxPoolSize = 1
        }.ConnectionString;

        var originalEnabled = TenantSession.Enabled;
        try
        {
            TenantSession.Enabled = true;
            TenantSession.ConfigureContextSigningKey(TestDb.RlsContextSigningKey);

            var options = new DbContextOptionsBuilder<ApexErpDbContext>()
                .UseNpgsql(runtimeConnectionString)
                .AddInterceptors(new TenantSessionInterceptor())
                .Options;

            var tenantBackendPid = -1;
            await using (var tenant = new ApexErpDbContext(options)
            {
                CurrentCompanyId = companyA1,
                CurrentTenantId = tenantA
            })
            {
                await tenant.Database.OpenConnectionAsync();
                var connection = tenant.Database.GetDbConnection();

                await using (var role = connection.CreateCommand())
                {
                    role.CommandText = "SELECT session_user || '|' || current_user";
                    Assert.Equal("apex_app|apex_app", (string?)await role.ExecuteScalarAsync());
                }

                await TenantSession.ValidateRuntimeRoleAsync(tenant);

                await using (var backend = connection.CreateCommand())
                {
                    backend.CommandText = "SELECT pg_backend_pid()";
                    tenantBackendPid = Convert.ToInt32(await backend.ExecuteScalarAsync());
                }

                var visibleCompanies = await tenant.Companies
                    .OrderBy(x => x.Name)
                    .Select(x => x.Id)
                    .ToListAsync();
                Assert.Equal(new[] { companyA1, companyA2 }.OrderBy(x => x).ToArray(),
                    visibleCompanies.OrderBy(x => x).ToArray());
                Assert.DoesNotContain(companyB, visibleCompanies);

                // ScheduledJobRunner persists its claim/result in JobExecutions. Prove
                // the direct runtime login can write that row under tenant context and
                // cannot read another tenant's execution, even when EF filters are bypassed.
                tenant.JobExecutions.Add(new JobExecution
                {
                    CompanyId = companyA1,
                    JobCode = "tests.runtime-role-rls",
                    RunKey = "2026-12-15",
                    Status = "Succeeded",
                    FinishedAt = DateTime.UtcNow,
                    Message = "tenant A execution"
                });
                await tenant.SaveChangesAsync();

                var tenantExecutions = await tenant.JobExecutions
                    .IgnoreQueryFilters()
                    .Where(x => x.JobCode == "tests.runtime-role-rls")
                    .Select(x => x.CompanyId)
                    .ToListAsync();
                Assert.Equal(new[] { companyA1 }, tenantExecutions);

                using (tenant.SystemAccessScope("integration test: verify signed system scope and restoration"))
                {
                    Assert.Equal(3, await tenant.Companies.IgnoreQueryFilters().CountAsync());
                    Assert.Equal(2, await tenant.JobExecutions.IgnoreQueryFilters()
                        .CountAsync(x => x.JobCode == "tests.runtime-role-rls"));
                }

                var restoredCompanies = await tenant.Companies.Select(x => x.Id).ToListAsync();
                Assert.Equal(new[] { companyA1, companyA2 }.OrderBy(x => x).ToArray(),
                    restoredCompanies.OrderBy(x => x).ToArray());

                await tenant.Database.CloseConnectionAsync();
            }

            // A direct apex_app login reuses the same physical pooled connection only after
            // the previous signed tenant/system context has been cleared.
            await using (var runtimeConnection = new NpgsqlConnection(runtimeConnectionString))
            {
                await runtimeConnection.OpenAsync();
                await using var resetCheck = runtimeConnection.CreateCommand();
                resetCheck.CommandText = """
                    SELECT pg_backend_pid(),
                           session_user || '|' || current_user,
                           current_setting('app.tenant_id', true),
                           current_setting('app.company_id', true),
                           current_setting('app.rls_bypass', true),
                           public.apex_rls_context_valid(),
                           public.apex_rls_bypass_allowed(),
                           (SELECT count(*) FROM public."Companies")
                    """;
                await using var reader = await resetCheck.ExecuteReaderAsync();
                Assert.True(await reader.ReadAsync());
                Assert.Equal(tenantBackendPid, reader.GetInt32(0));
                Assert.Equal("apex_app|apex_app", reader.GetString(1));
                Assert.True(reader.IsDBNull(2) || string.IsNullOrEmpty(reader.GetString(2)));
                Assert.True(reader.IsDBNull(3) || string.IsNullOrEmpty(reader.GetString(3)));
                Assert.True(reader.IsDBNull(4) || !string.Equals("on", reader.GetString(4), StringComparison.OrdinalIgnoreCase));
                Assert.False(reader.GetBoolean(5));
                Assert.False(reader.GetBoolean(6));
                Assert.Equal(0L, reader.GetInt64(7));
            }

            // An owner login that merely SET ROLE apex_app is rejected: RESET ROLE
            // could otherwise restore its privileged session identity and bypass RLS.
            var ownerOptions = new DbContextOptionsBuilder<ApexErpDbContext>()
                .UseNpgsql(db.ConnectionString)
                .AddInterceptors(new TenantSessionInterceptor())
                .Options;
            await using (var ownerContext = new ApexErpDbContext(ownerOptions)
            {
                CurrentCompanyId = companyA1,
                CurrentTenantId = tenantA
            })
            {
                var exception = await Assert.ThrowsAsync<InvalidOperationException>(
                    () => TenantSession.ValidateRuntimeRoleAsync(ownerContext));
                Assert.Contains("authenticate directly as apex_app", exception.Message);
            }

            // Closing the owner-authenticated connection must restore its original identity.
            await using var ownerConnection = new NpgsqlConnection(db.ConnectionString);
            await ownerConnection.OpenAsync();
            await using var ownerRole = ownerConnection.CreateCommand();
            ownerRole.CommandText = "SELECT current_user";
            var loginUser = new NpgsqlConnectionStringBuilder(db.ConnectionString).Username;
            Assert.Equal(loginUser, (string?)await ownerRole.ExecuteScalarAsync());
        }
        finally
        {
            TenantSession.Enabled = false;
            TenantSession.ConfigureContextSigningKey(null);
            TenantSession.Enabled = originalEnabled;
        }
    }

    private static string ReadRepositoryFile(string relativePath)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null)
        {
            var path = Path.Combine(directory.FullName, relativePath);
            if (File.Exists(path)) return File.ReadAllText(path);
            directory = directory.Parent;
        }
        throw new FileNotFoundException($"Repository file not found: {relativePath}");
    }
}
