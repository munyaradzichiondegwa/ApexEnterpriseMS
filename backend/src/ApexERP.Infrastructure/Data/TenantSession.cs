using System.Data;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace ApexERP.Infrastructure.Data
{
    /// <summary>
    /// Optional PostgreSQL row-level security (APEXERP spec 10.3). When Security:RowLevelSecurity:Enabled is true, every database
    /// connection is told which customer organisation and company the request belongs to ("app.tenant_id" and
    /// "app.company_id") and whether it is a system context
    /// ("app.rls_bypass" = on only inside an explicit <see cref="SystemAccessScope"/> or <see cref="CrossTenantScope"/>). The
    /// policies in backend/database/hardening/002_row_level_security.sql then make the database itself refuse rows from other
    /// companies, even if application code forgot a filter. Off by default; the application-level query filters always apply.
    /// </summary>
    public static class TenantSession
    {
        public static bool Enabled { get; set; }

        internal static (string CompanyId, string TenantId, string UserId, string Bypass) ValuesFor(ApexErpDbContext db) =>
            (db.CurrentCompanyId?.ToString() ?? string.Empty,
             db.CurrentTenantId?.ToString() ?? string.Empty,
             db.CurrentUserId?.ToString() ?? string.Empty,
             db.AllowSystemAccess || db.AllowCrossTenant ? "on" : "off");

        public const string Sql = "SELECT set_config('app.company_id', @c, false), set_config('app.tenant_id', @t, false), set_config('app.user_id', @u, false), set_config('app.rls_bypass', @b, false)";

        // Settings are session-scoped because ordinary read requests are not wrapped in transactions.
        // The interceptor re-stamps every pooled connection checkout and clears the session before it
        // is returned to Npgsql's pool, so a previous request's identity or bypass cannot survive reuse.
        public const string ResetSql = "SELECT set_config('app.company_id', '', false), set_config('app.tenant_id', '', false), set_config('app.user_id', '', false), set_config('app.rls_bypass', 'off', false)";

        internal static void Clear(DbConnection connection)
        {
            if (connection.State != ConnectionState.Open) return;
            using var cmd = connection.CreateCommand();
            cmd.CommandText = ResetSql;
            cmd.ExecuteNonQuery();
        }

        internal static async Task ClearAsync(DbConnection connection)
        {
            if (connection.State != ConnectionState.Open) return;
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = ResetSql;
            await cmd.ExecuteNonQueryAsync();
        }

        internal static void Apply(DbConnection connection, ApexErpDbContext db)
        {
            var (company, tenant, user, bypass) = ValuesFor(db);
            using var cmd = connection.CreateCommand();
            cmd.CommandText = Sql;
            AddParam(cmd, "@c", company); AddParam(cmd, "@t", tenant); AddParam(cmd, "@u", user); AddParam(cmd, "@b", bypass);
            cmd.ExecuteNonQuery();
        }

        internal static async Task ApplyAsync(DbConnection connection, ApexErpDbContext db, CancellationToken ct)
        {
            var (company, tenant, user, bypass) = ValuesFor(db);
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = Sql;
            AddParam(cmd, "@c", company); AddParam(cmd, "@t", tenant); AddParam(cmd, "@u", user); AddParam(cmd, "@b", bypass);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        private static void AddParam(DbCommand cmd, string name, string value)
        {
            var p = cmd.CreateParameter(); p.ParameterName = name; p.Value = value; cmd.Parameters.Add(p);
        }

        /// <summary>Re-sends the settings on the connection already in use (after the company or cross-tenant flag changed mid-request).</summary>
        public static async Task RefreshAsync(ApexErpDbContext db, CancellationToken ct = default)
        {
            if (!Enabled) return;
            var (company, tenant, user, bypass) = ValuesFor(db);
            await db.Database.ExecuteSqlRawAsync(Sql.Replace("@c", "{0}").Replace("@t", "{1}").Replace("@u", "{2}").Replace("@b", "{3}"), new object[] { company, tenant, user, bypass }, ct);
        }

        public static void RefreshSync(ApexErpDbContext db)
        {
            if (!Enabled) return;
            var (company, tenant, user, bypass) = ValuesFor(db);
            db.Database.ExecuteSqlRaw(Sql.Replace("@c", "{0}").Replace("@t", "{1}").Replace("@u", "{2}").Replace("@b", "{3}"), company, tenant, user, bypass);
        }

        /// <summary>
        /// Verifies that an RLS-enabled API is running with a least-privilege database identity.
        /// The runtime role must not be superuser, have BYPASSRLS, own protected tables, or run
        /// against a schema where the tenant-level RLS policies are missing.
        /// </summary>
        public static async Task ValidateRuntimeRoleAsync(ApexErpDbContext db, CancellationToken ct = default)
        {
            await db.Database.OpenConnectionAsync(ct);
            try
            {
                await using var command = db.Database.GetDbConnection().CreateCommand();
                command.CommandText = @"
                    WITH expected AS (
                        SELECT c.oid, c.relname
                        FROM pg_class c
                        JOIN pg_namespace n ON n.oid = c.relnamespace
                        WHERE n.nspname = current_schema()
                          AND c.relkind IN ('r', 'p')
                          AND (
                              c.relname IN (
                                  'Companies', 'CustomerOrganisations', 'Users', '__EFMigrationsHistory',
                                  'DeploymentProfiles', 'JurisdictionProfiles', 'SubscriptionPlans',
                                  'ApInvoiceLines', 'ApPaymentAllocations', 'ApPaymentRunItems',
                                  'ApprovalChainTiers', 'ArInvoiceLines', 'ArReceiptAllocations',
                                  'AssetVerificationScans', 'BomLines', 'GoodsReceiptLines',
                                  'GrantBudgetLines', 'JournalLines', 'PayrollLines',
                                  'PerformanceObligations', 'PrepaymentScheduleLines',
                                  'PurchaseOrderLines', 'RevenueScheduleLines', 'SalesOrderLines',
                                  'SubAwardDisbursements', 'WorkflowApprovals'
                              )
                              OR EXISTS (
                                  SELECT 1
                                  FROM information_schema.columns col
                                  WHERE col.table_schema = n.nspname
                                    AND col.table_name = c.relname
                                    AND col.column_name IN ('CompanyId', 'TenantId')
                                    AND col.data_type = 'uuid'
                              )
                          )
                    ),
                    coverage AS (
                        SELECT
                            (
                                SELECT COUNT(*)::bigint
                                FROM pg_class all_tables
                                JOIN pg_namespace all_ns ON all_ns.oid = all_tables.relnamespace
                                WHERE all_ns.nspname = current_schema()
                                  AND all_tables.relkind IN ('r', 'p')
                            ) AS total_table_count,
                            COUNT(*)::bigint AS expected_table_count,
                            COUNT(*) FILTER (
                                WHERE c.relrowsecurity AND c.relforcerowsecurity
                            )::bigint AS protected_table_count,
                            COUNT(*) FILTER (
                                WHERE NOT c.relrowsecurity OR NOT c.relforcerowsecurity
                            )::bigint AS unprotected_table_count,
                            COUNT(*) FILTER (
                                WHERE CASE
                                    WHEN e.relname = '__EFMigrationsHistory' THEN EXISTS (
                                        SELECT 1 FROM pg_policies p
                                        WHERE p.schemaname = current_schema()
                                          AND p.tablename = e.relname
                                    )
                                    WHEN e.relname IN ('DeploymentProfiles', 'JurisdictionProfiles', 'SubscriptionPlans') THEN NOT EXISTS (
                                        SELECT 1 FROM pg_policies p
                                        WHERE p.schemaname = current_schema()
                                          AND p.tablename = e.relname
                                          AND p.policyname = 'apex_global_read_only'
                                          AND p.cmd = 'SELECT'
                                          AND p.qual = 'true'
                                    )
                                    WHEN e.relname = 'Users' THEN NOT EXISTS (
                                        SELECT 1 FROM pg_policies p
                                        WHERE p.schemaname = current_schema()
                                          AND p.tablename = e.relname
                                          AND p.policyname = 'apex_user_membership_access'
                                          AND p.cmd = 'ALL'
                                          AND p.qual IS NOT NULL
                                          AND p.with_check IS NOT NULL
                                    )
                                    ELSE NOT EXISTS (
                                        SELECT 1 FROM pg_policies p
                                        WHERE p.schemaname = current_schema()
                                          AND p.tablename = e.relname
                                          AND p.policyname = 'apex_tenant_isolation'
                                          AND p.cmd = 'ALL'
                                          AND p.qual IS NOT NULL
                                          AND p.with_check IS NOT NULL
                                    )
                                END
                            )::bigint AS policy_gap_count
                        FROM expected e
                        JOIN pg_class c ON c.oid = e.oid
                    )
                    SELECT r.rolsuper,
                           r.rolbypassrls,
                           EXISTS (
                               SELECT 1
                               FROM pg_class c
                               JOIN pg_namespace n ON n.oid = c.relnamespace
                               WHERE n.nspname = current_schema()
                                 AND c.relrowsecurity
                                 AND c.relowner = r.oid
                           ) AS owns_rls_table,
                           coverage.total_table_count,
                           coverage.expected_table_count,
                           coverage.protected_table_count,
                           coverage.unprotected_table_count,
                           coverage.policy_gap_count
                    FROM pg_roles r
                    CROSS JOIN coverage
                    WHERE r.rolname = current_user";
                await using var reader = await command.ExecuteReaderAsync(ct);
                if (!await reader.ReadAsync(ct))
                    throw new InvalidOperationException("Unable to identify the PostgreSQL runtime role.");

                if (reader.GetBoolean(0) || reader.GetBoolean(1) || reader.GetBoolean(2))
                    throw new InvalidOperationException(
                        "Row-level security requires a non-superuser runtime role that has no BYPASSRLS privilege and does not own protected tables.");

                var totalTableCount = reader.GetInt64(3);
                var expectedTableCount = reader.GetInt64(4);
                var protectedTableCount = reader.GetInt64(5);
                var unprotectedTableCount = reader.GetInt64(6);
                var policyGapCount = reader.GetInt64(7);
                if (expectedTableCount == 0 ||
                    expectedTableCount != totalTableCount ||
                    protectedTableCount != expectedTableCount ||
                    unprotectedTableCount != 0 ||
                    policyGapCount != 0)
                    throw new InvalidOperationException(
                        "Row-level security is enabled in configuration, but one or more tenant-owned, child, global-reference, or migration-history tables are not covered by the required forced-RLS policy.");
            }
            finally
            {
                await db.Database.CloseConnectionAsync();
            }
        }
    }

    /// <summary>Runs on every connection open and stamps the tenant settings before any query.</summary>
    public sealed class TenantSessionInterceptor : DbConnectionInterceptor
    {
        public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
        {
            if (TenantSession.Enabled && eventData.Context is ApexErpDbContext db) TenantSession.Apply(connection, db);
        }

        public override async Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            if (TenantSession.Enabled && eventData.Context is ApexErpDbContext db) await TenantSession.ApplyAsync(connection, db, cancellationToken);
        }

        public override InterceptionResult ConnectionClosing(DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
        {
            if (TenantSession.Enabled && eventData.Context is ApexErpDbContext) TenantSession.Clear(connection);
            return result;
        }

        public override async ValueTask<InterceptionResult> ConnectionClosingAsync(DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
        {
            if (TenantSession.Enabled && eventData.Context is ApexErpDbContext) await TenantSession.ClearAsync(connection);
            return result;
        }
    }

    /// <summary>Marks a block of code that must read across companies. Disposing restores the caller's own company scope.</summary>
    public sealed class CrossTenantScope : IDisposable
    {
        private readonly ApexErpDbContext _db;
        private readonly bool _previous;

        public CrossTenantScope(ApexErpDbContext db)
        {
            _db = db; _previous = db.AllowCrossTenant;
            if (!_previous) { db.AllowCrossTenant = true; TenantSession.RefreshSync(db); }
        }

        public void Dispose()
        {
            if (_previous) return;
            _db.AllowCrossTenant = false;
            TenantSession.RefreshSync(_db);
        }
    }

    /// <summary>
    /// Grants a narrowly scoped, explicitly named platform operation access to rows across tenant boundaries.
    /// This replaces the unsafe assumption that a missing company identity automatically means system access.
    /// </summary>
    public sealed class SystemAccessScope : IDisposable
    {
        private readonly ApexErpDbContext _db;
        private readonly bool _previous;
        private readonly string? _previousReason;

        public SystemAccessScope(ApexErpDbContext db, string reason)
        {
            if (string.IsNullOrWhiteSpace(reason))
                throw new ArgumentException("A system-access reason is required.", nameof(reason));

            _db = db;
            _previous = db.AllowSystemAccess;
            _previousReason = db.SystemAccessReason;
            db.AllowSystemAccess = true;
            db.SystemAccessReason = reason;
            TenantSession.RefreshSync(db);
        }

        public void Dispose()
        {
            _db.AllowSystemAccess = _previous;
            _db.SystemAccessReason = _previousReason;
            TenantSession.RefreshSync(_db);
        }
    }

    public static class CrossTenantExtensions
    {
        public static CrossTenantScope CrossTenantScope(this ApexErpDbContext db) => new(db);
        public static SystemAccessScope SystemAccessScope(this ApexErpDbContext db, string reason) => new(db, reason);
    }
}
