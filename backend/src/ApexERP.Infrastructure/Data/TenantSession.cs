using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace ApexERP.Infrastructure.Data
{
    /// <summary>
    /// Stamps each PostgreSQL connection with a short-lived, HMAC-signed tenant context.
    /// PostgreSQL custom GUCs are user-settable, so RLS policies must never trust tenant,
    /// company, user or bypass values unless this signature validates against the private
    /// database signing-key table. System access is signed only while an explicit
    /// SystemAccessScope or CrossTenantScope is active.
    /// </summary>
    public static class TenantSession
    {
        private static byte[]? _contextSigningKey;
        private static readonly object SigningKeyLock = new();

        public static bool Enabled { get; set; }

        public static void ConfigureContextSigningKey(string? signingKey)
        {
            if (!Enabled)
            {
                lock (SigningKeyLock)
                {
                    if (_contextSigningKey is not null)
                        CryptographicOperations.ZeroMemory(_contextSigningKey);
                    _contextSigningKey = null;
                }
                return;
            }

            if (string.IsNullOrWhiteSpace(signingKey) || Encoding.UTF8.GetByteCount(signingKey) < 32)
                throw new InvalidOperationException(
                    "APEX_RLS_CONTEXT_HMAC_KEY must contain at least 32 UTF-8 bytes when PostgreSQL row-level security is enabled.");

            var replacement = Encoding.UTF8.GetBytes(signingKey);
            lock (SigningKeyLock)
            {
                if (_contextSigningKey is not null)
                    CryptographicOperations.ZeroMemory(_contextSigningKey);
                _contextSigningKey = replacement;
            }
        }

        private readonly record struct ContextValues(
            string CompanyId,
            string TenantId,
            string UserId,
            string Bypass,
            string ExpiresAt,
            string Signature);

        private static ContextValues ValuesFor(ApexErpDbContext db)
        {
            byte[] key;
            lock (SigningKeyLock)
                key = _contextSigningKey is null
                    ? throw new InvalidOperationException("The PostgreSQL RLS context-signing key has not been configured.")
                    : (byte[])_contextSigningKey.Clone();

            try
            {
                var company = db.CurrentCompanyId?.ToString("D") ?? string.Empty;
                var tenant = db.CurrentTenantId?.ToString("D") ?? string.Empty;
                var user = db.CurrentUserId?.ToString("D") ?? string.Empty;
                var bypass = db.AllowSystemAccess || db.AllowCrossTenant ? "on" : "off";
                var expires = DateTimeOffset.UtcNow.AddMinutes(30).ToUnixTimeSeconds()
                    .ToString(CultureInfo.InvariantCulture);
                var payload = string.Join("|", "v1", tenant, company, user, bypass, expires);
                var signature = Convert.ToHexString(
                    HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
                return new ContextValues(company, tenant, user, bypass, expires, signature);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }

        public const string Sql = """
            SELECT
                set_config('app.company_id', @c, false),
                set_config('app.tenant_id', @t, false),
                set_config('app.user_id', @u, false),
                set_config('app.rls_bypass', @b, false),
                set_config('app.context_expires_at', @e, false),
                set_config('app.context_signature', @s, false)
            """;

        // Session-scoped values are cleared before a pooled connection is returned.
        // A blank signature makes the connection fail closed even if a GUC reset fails.
        public const string ResetSql = """
            SELECT
                set_config('app.company_id', '', false),
                set_config('app.tenant_id', '', false),
                set_config('app.user_id', '', false),
                set_config('app.rls_bypass', 'off', false),
                set_config('app.context_expires_at', '', false),
                set_config('app.context_signature', '', false)
            """;

        internal static void Clear(DbConnection connection)
        {
            if (connection.State != ConnectionState.Open) return;
            try
            {
                using var cmd = connection.CreateCommand();
                cmd.CommandText = ResetSql;
                cmd.ExecuteNonQuery();
            }
            finally
            {
                using var resetRole = connection.CreateCommand();
                resetRole.CommandText = "RESET ROLE";
                resetRole.ExecuteNonQuery();
            }
        }

        internal static async Task ClearAsync(DbConnection connection)
        {
            if (connection.State != ConnectionState.Open) return;
            try
            {
                await using var cmd = connection.CreateCommand();
                cmd.CommandText = ResetSql;
                await cmd.ExecuteNonQueryAsync();
            }
            finally
            {
                await using var resetRole = connection.CreateCommand();
                resetRole.CommandText = "RESET ROLE";
                await resetRole.ExecuteNonQueryAsync();
            }
        }

        internal static void Apply(DbConnection connection, ApexErpDbContext db)
        {
            // The API must authenticate directly as the non-owner apex_app login.
            // SET ROLE establishes the effective request role; startup validation also
            // rejects a privileged session_user that could regain owner access via RESET ROLE.
            using (var runtimeRole = connection.CreateCommand())
            {
                runtimeRole.CommandText = "SET ROLE apex_app";
                runtimeRole.ExecuteNonQuery();
            }
            var values = ValuesFor(db);
            using var cmd = connection.CreateCommand();
            cmd.CommandText = Sql;
            AddParam(cmd, "@c", values.CompanyId);
            AddParam(cmd, "@t", values.TenantId);
            AddParam(cmd, "@u", values.UserId);
            AddParam(cmd, "@b", values.Bypass);
            AddParam(cmd, "@e", values.ExpiresAt);
            AddParam(cmd, "@s", values.Signature);
            cmd.ExecuteNonQuery();
        }

        internal static async Task ApplyAsync(DbConnection connection, ApexErpDbContext db, CancellationToken ct)
        {
            await using (var runtimeRole = connection.CreateCommand())
            {
                runtimeRole.CommandText = "SET ROLE apex_app";
                await runtimeRole.ExecuteNonQueryAsync(ct);
            }
            var values = ValuesFor(db);
            await using var cmd = connection.CreateCommand();
            cmd.CommandText = Sql;
            AddParam(cmd, "@c", values.CompanyId);
            AddParam(cmd, "@t", values.TenantId);
            AddParam(cmd, "@u", values.UserId);
            AddParam(cmd, "@b", values.Bypass);
            AddParam(cmd, "@e", values.ExpiresAt);
            AddParam(cmd, "@s", values.Signature);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        private static void AddParam(DbCommand cmd, string name, string value)
        {
            var parameter = cmd.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            cmd.Parameters.Add(parameter);
        }

        /// <summary>Re-signs the context after the company or cross-tenant flag changes mid-request.</summary>
        public static async Task RefreshAsync(ApexErpDbContext db, CancellationToken ct = default)
        {
            if (!Enabled) return;
            var values = ValuesFor(db);
            var sql = Sql.Replace("@c", "{0}", StringComparison.Ordinal)
                .Replace("@t", "{1}", StringComparison.Ordinal)
                .Replace("@u", "{2}", StringComparison.Ordinal)
                .Replace("@b", "{3}", StringComparison.Ordinal)
                .Replace("@e", "{4}", StringComparison.Ordinal)
                .Replace("@s", "{5}", StringComparison.Ordinal);
            await db.Database.ExecuteSqlRawAsync(sql,
                new object[] { values.CompanyId, values.TenantId, values.UserId, values.Bypass, values.ExpiresAt, values.Signature }, ct);
        }

        public static void RefreshSync(ApexErpDbContext db)
        {
            if (!Enabled) return;
            var values = ValuesFor(db);
            var sql = Sql.Replace("@c", "{0}", StringComparison.Ordinal)
                .Replace("@t", "{1}", StringComparison.Ordinal)
                .Replace("@u", "{2}", StringComparison.Ordinal)
                .Replace("@b", "{3}", StringComparison.Ordinal)
                .Replace("@e", "{4}", StringComparison.Ordinal)
                .Replace("@s", "{5}", StringComparison.Ordinal);
            db.Database.ExecuteSqlRaw(sql,
                values.CompanyId, values.TenantId, values.UserId, values.Bypass, values.ExpiresAt, values.Signature);
        }

        /// <summary>
        /// Verifies that an RLS-enabled API is running with a non-owner, non-BYPASSRLS
        /// identity; complete forced-RLS coverage; a valid signed context; and no ability
        /// to read the database-side signing key.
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
                                  'ApexRlsContextSigningKeys',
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
                                  AND all_tables.relname <> 'spatial_ref_sys'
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
                                    WHEN e.relname IN ('__EFMigrationsHistory', 'ApexRlsContextSigningKeys') THEN EXISTS (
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
                            )::bigint AS policy_gap_count,
                            (
                                SELECT COUNT(*)::bigint
                                FROM pg_policies p
                                WHERE p.schemaname = current_schema()
                                  AND (
                                      COALESCE(p.qual, '') ILIKE '%current_setting(''app.rls_bypass''%'
                                      OR COALESCE(p.with_check, '') ILIKE '%current_setting(''app.rls_bypass''%'
                                      OR (
                                          (
                                              COALESCE(p.qual, '') ILIKE '%current_setting(''app.tenant_id''%'
                                              OR COALESCE(p.with_check, '') ILIKE '%current_setting(''app.tenant_id''%'
                                              OR COALESCE(p.qual, '') ILIKE '%current_setting(''app.user_id''%'
                                              OR COALESCE(p.with_check, '') ILIKE '%current_setting(''app.user_id''%'
                                          )
                                          AND COALESCE(p.qual, '') NOT ILIKE '%apex_rls_context_valid()%'
                                          AND COALESCE(p.qual, '') NOT ILIKE '%apex_rls_allowed(%'
                                          AND COALESCE(p.with_check, '') NOT ILIKE '%apex_rls_context_valid()%'
                                          AND COALESCE(p.with_check, '') NOT ILIKE '%apex_rls_allowed(%'
                                      )
                                  )
                            ) AS context_policy_gap_count
                        FROM expected e
                        JOIN pg_class c ON c.oid = e.oid
                    )
                    SELECT (session_user = current_user) AS authenticated_as_runtime_role,
                           r.rolsuper,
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
                           coverage.policy_gap_count,
                           coverage.context_policy_gap_count,
                           public.apex_rls_context_valid() AS signed_context_valid,
                           has_table_privilege(current_user, 'public.""ApexRlsContextSigningKeys""', 'SELECT') AS can_read_context_key,
                           (
                               has_table_privilege(current_user, 'public.""__EFMigrationsHistory""', 'SELECT')
                               OR has_table_privilege(current_user, 'public.""__EFMigrationsHistory""', 'INSERT')
                               OR has_table_privilege(current_user, 'public.""__EFMigrationsHistory""', 'UPDATE')
                               OR has_table_privilege(current_user, 'public.""__EFMigrationsHistory""', 'DELETE')
                           ) AS has_migration_history_access,
                           CASE
                               WHEN to_regclass('public.spatial_ref_sys') IS NULL THEN false
                               ELSE NOT has_table_privilege(current_user, 'public.spatial_ref_sys', 'SELECT')
                           END AS missing_spatial_ref_sys_select,
                           CASE
                               WHEN to_regclass('public.spatial_ref_sys') IS NULL THEN false
                               ELSE (
                                   has_table_privilege(current_user, 'public.spatial_ref_sys', 'INSERT')
                                   OR has_table_privilege(current_user, 'public.spatial_ref_sys', 'UPDATE')
                                   OR has_table_privilege(current_user, 'public.spatial_ref_sys', 'DELETE')
                                   OR has_table_privilege(current_user, 'public.spatial_ref_sys', 'TRUNCATE')
                               )
                           END AS can_write_spatial_ref_sys
                    FROM pg_roles r
                    CROSS JOIN coverage
                    WHERE r.rolname = current_user";
                await using var reader = await command.ExecuteReaderAsync(ct);
                if (!await reader.ReadAsync(ct))
                    throw new InvalidOperationException("Unable to identify the PostgreSQL runtime role.");

                if (!reader.GetBoolean(0))
                    throw new InvalidOperationException(
                        "RLS requires the API to authenticate directly as apex_app; SET ROLE from a database-owner login is not sufficient.");

                if (reader.GetBoolean(1) || reader.GetBoolean(2) || reader.GetBoolean(3))
                    throw new InvalidOperationException(
                        "Row-level security requires a non-superuser runtime role that has no BYPASSRLS privilege and does not own protected tables.");

                var totalTableCount = reader.GetInt64(4);
                var expectedTableCount = reader.GetInt64(5);
                var protectedTableCount = reader.GetInt64(6);
                var unprotectedTableCount = reader.GetInt64(7);
                var policyGapCount = reader.GetInt64(8);
                var contextPolicyGapCount = reader.GetInt64(9);
                var signedContextValid = reader.GetBoolean(10);
                var canReadContextKey = reader.GetBoolean(11);
                var hasMigrationHistoryAccess = reader.GetBoolean(12);
                var missingSpatialRefSysSelect = reader.GetBoolean(13);
                var canWriteSpatialRefSys = reader.GetBoolean(14);

                if (missingSpatialRefSysSelect || canWriteSpatialRefSys)
                    throw new InvalidOperationException(
                        "The runtime role must have read-only access to the managed PostGIS spatial reference catalogue.");

                if (!signedContextValid || canReadContextKey || hasMigrationHistoryAccess)
                    throw new InvalidOperationException(
                        "The runtime role must present a valid signed RLS context and must not access the database-side signing key or EF migration history.");

                if (expectedTableCount == 0 ||
                    expectedTableCount != totalTableCount ||
                    protectedTableCount != expectedTableCount ||
                    unprotectedTableCount != 0 ||
                    policyGapCount != 0 ||
                    contextPolicyGapCount != 0)
                    throw new InvalidOperationException(
                        "Row-level security is enabled in configuration, but one or more tenant-owned, child, global-reference, signing-key, or migration-history tables are not covered by the required forced-RLS policy.");
            }
            finally
            {
                await db.Database.CloseConnectionAsync();
            }
        }
    }

    /// <summary>Runs on every connection open and stamps the signed tenant context before any query.</summary>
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
            TenantSession.RefreshSync(_db);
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
