using ApexERP.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace ApexERP.Tests;

public sealed class RowLevelSecuritySystemBypassIntegrityIntegrationTests
{
    [PostgresFact]
    public async Task System_bypass_can_inspect_mismatched_children_but_cannot_insert_them()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var companyA = Guid.NewGuid();
        var companyB = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var workflowAId = Guid.NewGuid();
        var workflowBId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.AddRange(
                new CustomerOrganisation { Id = tenantA, Name = "RLS system test tenant A" },
                new CustomerOrganisation { Id = tenantB, Name = "RLS system test tenant B" });
            seed.Companies.AddRange(
                new Company { Id = companyA, TenantId = tenantA, Name = "RLS system company A", BaseCurrency = "USD", FunctionalCurrency = "USD" },
                new Company { Id = companyB, TenantId = tenantB, Name = "RLS system company B", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.Roles.Add(new Role
            {
                Id = roleId, CompanyId = companyA, Name = "RLS system role",
                PermissionsJson = "[]", IsSystemRole = false
            });
            seed.Users.Add(new User
            {
                Id = userId, CompanyId = companyA, RoleId = roleId,
                Email = "rls-system@example.test", PasswordHash = "test-only",
                FirstName = "RLS", LastName = "System", IsActive = true
            });
            seed.WorkflowRequests.AddRange(
                new WorkflowRequest
                {
                    Id = workflowAId, CompanyId = companyA, RequestType = "RlsSystemProbe",
                    ReferenceId = Guid.NewGuid(), ReferenceTable = "RlsSystemProbe",
                    SubmittedBy = userId
                },
                new WorkflowRequest
                {
                    Id = workflowBId, CompanyId = companyB, RequestType = "RlsSystemProbe",
                    ReferenceId = Guid.NewGuid(), ReferenceTable = "RlsSystemProbe",
                    SubmittedBy = userId
                });
            seed.WorkflowApprovals.AddRange(
                new WorkflowApproval
                {
                    CompanyId = companyA, WorkflowRequestId = workflowAId,
                    Tier = 1, ApproverId = userId, Approved = true
                },
                new WorkflowApproval
                {
                    CompanyId = companyA, WorkflowRequestId = workflowBId,
                    Tier = 1, ApproverId = userId, Approved = true
                });
            await seed.SaveChangesAsync();
        }

        var rlsSql = ReadRepositoryFile("backend/database/hardening/002_row_level_security.sql");
        await db.ExecuteDatabaseAsync(rlsSql);
        await db.SeedRlsContextSigningKeyAsync();
        var role = "apex_rls_system_" + Guid.NewGuid().ToString("N");
        await db.CreateReadOnlyRlsRoleAsync(role);
        await db.ExecuteDatabaseAsync($"GRANT INSERT ON TABLE \"WorkflowApprovals\" TO \"{role}\"");

        await using var connection = new NpgsqlConnection(db.ConnectionString);
        await connection.OpenAsync();
        try
        {
            await using (var setRole = connection.CreateCommand())
            {
                setRole.CommandText = $"SET ROLE \"{role}\"";
                await setRole.ExecuteNonQueryAsync();
            }
            // An ordinary runtime role can set a custom GUC, but that must not
            // manufacture a valid cross-tenant system context.
            await using (var forgedBypass = connection.CreateCommand())
            {
                forgedBypass.CommandText = "SELECT set_config('app.rls_bypass', 'on', false)";
                await forgedBypass.ExecuteNonQueryAsync();
            }

            await using (var count = connection.CreateCommand())
            {
                count.CommandText = "SELECT COUNT(*) FROM \"WorkflowApprovals\"";
                Assert.Equal(0L, Convert.ToInt64(await count.ExecuteScalarAsync()));
            }

            // Only the server-side signing key can authorize a system-bypass context.
            await TestDb.SetRlsContextAsync(connection, null, null, null, bypass: true);
            await using (var count = connection.CreateCommand())
            {
                count.CommandText = "SELECT COUNT(*) FROM \"WorkflowApprovals\"";
                Assert.Equal(2L, Convert.ToInt64(await count.ExecuteScalarAsync()));
            }

            await using var invalidInsert = connection.CreateCommand();
            invalidInsert.CommandText = """
                INSERT INTO "WorkflowApprovals"
                    ("Id", "CompanyId", "WorkflowRequestId", "Tier", "ApproverId", "Approved",
                     "Comments", "DecidedAt", "CreatedAt", "CreatedBy")
                VALUES
                    (@id, @company, @workflow, 2, @approver, TRUE,
                     'System bypass must not bypass child-parent company integrity',
                     NOW(), NOW(), @approver);
                """;
            invalidInsert.Parameters.AddWithValue("@id", Guid.NewGuid());
            invalidInsert.Parameters.AddWithValue("@company", companyA);
            invalidInsert.Parameters.AddWithValue("@workflow", workflowBId);
            invalidInsert.Parameters.AddWithValue("@approver", userId);
            var error = await Assert.ThrowsAsync<PostgresException>(
                () => invalidInsert.ExecuteNonQueryAsync());
            Assert.Equal("42501", error.SqlState);
        }
        finally
        {
            await using var reset = connection.CreateCommand();
            reset.CommandText = "RESET ROLE";
            await reset.ExecuteNonQueryAsync();
            NpgsqlConnection.ClearPool(connection);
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
