#!/usr/bin/env bash
# Controlled production release: reconcile the known pre-existing migration effects,
# apply the repository migration chain, enable RLS, and provision the existing runtime role.
# The script is restricted to the approved Neon project/branch and never resets a password.
set -euo pipefail

fail() { echo "[managed-neon-release] FAIL: $*" >&2; exit 1; }
APPLY_RLS="${APPLY_RLS:-true}"
: "$NEON_DIRECT_DATABASE_URL"
: "$PRODUCTION_MIGRATION_CONFIRMATION"
[ "$PRODUCTION_MIGRATION_CONFIRMATION" = "APPLY_APEXERP_PRODUCTION_MIGRATIONS" ] || fail "production migration confirmation mismatch"
[ "$APPLY_RLS" = "true" ] || [ "$APPLY_RLS" = "false" ] || fail "APPLY_RLS must be true or false"
if [ "$APPLY_RLS" = "true" ]; then
  : "${APEX_RLS_CONTEXT_HMAC_KEY:?APEX_RLS_CONTEXT_HMAC_KEY is required when APPLY_RLS=true}"
  key_length="$(printf '%s' "$APEX_RLS_CONTEXT_HMAC_KEY" | wc -c | tr -d ' ')"
  [ "$key_length" -ge 32 ] || fail "APEX_RLS_CONTEXT_HMAC_KEY must contain at least 32 characters"
fi
# EF design-time host configuration only; the generated signing key is ephemeral and never deployed.
JWT_SECRET="${JWT_SECRET:-$(openssl rand -hex 64)}"
FRONTEND_ORIGIN="${FRONTEND_ORIGIN:-https://apexerp.invalid}"
case "$NEON_DIRECT_DATABASE_URL" in *neon.tech*) ;; *) fail "only the direct Neon endpoint is permitted" ;; esac
case "$NEON_DIRECT_DATABASE_URL" in *-pooler*) fail "only the direct, unpooled Neon endpoint is permitted" ;; esac
case "$NEON_DIRECT_DATABASE_URL" in *sslmode=require*|*ssl=true*) ;; *) fail "Neon TLS is required" ;; esac

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
INVENTORY="$ROOT/docs/release-evidence/migration-operation-inventory-2026-12-13.json"
[ -f "$INVENTORY" ] || fail "migration operation inventory is missing"

export NEON_DIRECT_DATABASE_URL PRODUCTION_MIGRATION_CONFIRMATION
export ASPNETCORE_ENVIRONMENT=Production
export ConnectionStrings__Default="$NEON_DIRECT_DATABASE_URL"
export Jwt__Secret="$JWT_SECRET"
export Jwt__Issuer=ApexERP
export Frontend__Origin="$FRONTEND_ORIGIN"
export Database__ApplyMigrationsOnStartup=false
export Jobs__Enabled=false
export Security__RowLevelSecurity__Enabled=false

scalar() {
  psql "$NEON_DIRECT_DATABASE_URL" --no-psqlrc --set=ON_ERROR_STOP=1 --tuples-only --no-align --command "$1"
}

actual_target="$(scalar "SELECT current_database() || '|' || current_user || '|' || current_setting('neon.project_id', true) || '|' || current_setting('neon.branch_id', true)")"
expected_target="neondb|neondb_owner|crimson-lab-38309546|br-broad-butterfly-adcwvczy"
[ "$actual_target" = "$expected_target" ] || fail "connection is not the approved ApexERP production Neon branch"

history_count="$(scalar 'SELECT count(*) FROM public."__EFMigrationsHistory"')"
expected_migration_count="$(jq -r '.migrationIdCount' "$INVENTORY")"
if [ "$history_count" = "10" ]; then
  echo "[managed-neon-release] Reconciling the nine schema effects already present in the approved production snapshot."
  export PRODUCTION_MIGRATION_DRY_RUN=true
  bash "$ROOT/scripts/reconcile-managed-neon-production-migration-history.sh"
  export PRODUCTION_MIGRATION_DRY_RUN=false
  bash "$ROOT/scripts/reconcile-managed-neon-production-migration-history.sh"
elif [[ "$history_count" =~ ^[0-9]+$ ]] && (( history_count >= 19 && history_count <= expected_migration_count )); then
  echo "[managed-neon-release] Existing history is beyond the guarded baseline; checking all recorded IDs before resuming EF migrations."
else
  fail "unexpected migration-history row count $history_count; expected 10 for baseline or 19-$expected_migration_count for an interrupted/reconciled release"
fi

expected_ids="$ROOT/.apexerp-expected-migrations.txt"
actual_ids="$ROOT/.apexerp-actual-migrations.txt"
trap 'rm -f "$expected_ids" "$actual_ids"' EXIT
jq -r '.migrations[].migrationId' "$INVENTORY" > "$expected_ids"
scalar 'SELECT "MigrationId" FROM public."__EFMigrationsHistory" ORDER BY "MigrationId"' > "$actual_ids"
if comm -23 <(sort "$actual_ids") <(sort "$expected_ids") | grep -q .; then
  fail "production migration history contains IDs that are not in the current repository inventory"
fi

dotnet tool install --global dotnet-ef --version 8.0.10
export PATH="$HOME/.dotnet/tools:$PATH"
dotnet restore "$ROOT/backend/ApexERP.sln"
dotnet build "$ROOT/backend/ApexERP.sln" --configuration Release --no-restore
dotnet ef database update \
  --project "$ROOT/backend/src/ApexERP.Infrastructure" \
  --startup-project "$ROOT/backend/src/ApexERP.API" \
  --context ApexErpDbContext \
  --configuration Release \
  --no-build

scalar 'SELECT "MigrationId" FROM public."__EFMigrationsHistory" ORDER BY "MigrationId"' > "$actual_ids"
if ! diff -u <(sort "$expected_ids") <(sort "$actual_ids"); then
  fail "production migration history does not exactly match the repository's migration inventory after EF migration"
fi

if [ "$APPLY_RLS" = "true" ]; then
  echo "[managed-neon-release] Applying append-only and tenant/company RLS hardening."
  psql "$NEON_DIRECT_DATABASE_URL" --no-psqlrc --set=ON_ERROR_STOP=1 --file "$ROOT/backend/database/hardening/001_append_only_guards.sql"
  psql "$NEON_DIRECT_DATABASE_URL" --no-psqlrc --set=ON_ERROR_STOP=1 --file "$ROOT/backend/database/hardening/002_row_level_security.sql"

  echo "[managed-neon-release] Provisioning the existing apex_app role without changing its password."
  export APEX_RLS_CONTEXT_HMAC_KEY
  bash "$ROOT/scripts/provision-runtime-role.sh"
fi

if [ "$APPLY_RLS" = "true" ]; then
verify_query="$(cat <<'SQL'
SELECT json_build_object(
  'database', current_database(),
  'role', current_user,
  'projectId', current_setting('neon.project_id', true),
  'branchId', current_setting('neon.branch_id', true),
  'migrationCount', (SELECT count(*) FROM public."__EFMigrationsHistory"),
  'companyCount', (SELECT count(*) FROM public."Companies"),
  'distinctTenantCount', (SELECT count(DISTINCT "TenantId") FROM public."Companies"),
  'missingTenantCount', (SELECT count(*) FROM public."Companies" WHERE "TenantId" IS NULL),
  'crossTenantParentCount', (SELECT count(*) FROM public."Companies" child JOIN public."Companies" parent ON parent."Id"=child."ParentCompanyId" WHERE child."TenantId" IS DISTINCT FROM parent."TenantId"),
  'postgisInstalled', EXISTS (SELECT 1 FROM pg_extension WHERE extname='postgis'),
  'publicTableCount', (SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace WHERE n.nspname='public' AND c.relkind IN ('r','p') AND c.relname <> 'spatial_ref_sys'),
  'rlsEnabledCount', (SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace WHERE n.nspname='public' AND c.relkind IN ('r','p') AND c.relname <> 'spatial_ref_sys' AND c.relrowsecurity),
  'rlsForcedCount', (SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace WHERE n.nspname='public' AND c.relkind IN ('r','p') AND c.relname <> 'spatial_ref_sys' AND c.relforcerowsecurity),
  'policyCount', (SELECT count(*) FROM pg_policies WHERE schemaname='public'),
  'activeSigningKeys', (SELECT count(*) FROM public."ApexRlsContextSigningKeys" WHERE "IsActive"),
  'apexAppRole', (SELECT json_build_object(
    'login', r.rolcanlogin, 'superuser', r.rolsuper, 'bypassRls', r.rolbypassrls,
    'createDb', r.rolcreatedb, 'createRole', r.rolcreaterole,
    'ownedRlsTables', (SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace WHERE n.nspname='public' AND c.relrowsecurity AND c.relowner=r.oid),
    'historyRead', has_table_privilege('apex_app', 'public."__EFMigrationsHistory"', 'SELECT'),
    'historyInsert', has_table_privilege('apex_app', 'public."__EFMigrationsHistory"', 'INSERT'),
    'historyUpdate', has_table_privilege('apex_app', 'public."__EFMigrationsHistory"', 'UPDATE'),
    'historyDelete', has_table_privilege('apex_app', 'public."__EFMigrationsHistory"', 'DELETE'),
    'keyRead', has_table_privilege('apex_app', 'public."ApexRlsContextSigningKeys"', 'SELECT'),
    'keyInsert', has_table_privilege('apex_app', 'public."ApexRlsContextSigningKeys"', 'INSERT'),
    'keyUpdate', has_table_privilege('apex_app', 'public."ApexRlsContextSigningKeys"', 'UPDATE'),
    'keyDelete', has_table_privilege('apex_app', 'public."ApexRlsContextSigningKeys"', 'DELETE'),
    'spatialRead', CASE WHEN to_regclass('public.spatial_ref_sys') IS NULL THEN false ELSE has_table_privilege('apex_app', 'public.spatial_ref_sys', 'SELECT') END,
    'spatialWrite', CASE WHEN to_regclass('public.spatial_ref_sys') IS NULL THEN false ELSE (
      has_table_privilege('apex_app', 'public.spatial_ref_sys', 'INSERT') OR
      has_table_privilege('apex_app', 'public.spatial_ref_sys', 'UPDATE') OR
      has_table_privilege('apex_app', 'public.spatial_ref_sys', 'DELETE') OR
      has_table_privilege('apex_app', 'public.spatial_ref_sys', 'TRUNCATE')
    ) END
  ) FROM pg_roles r WHERE r.rolname='apex_app')
)::text;
SQL
)"
verify_json="$(psql "$NEON_DIRECT_DATABASE_URL" --no-psqlrc --set=ON_ERROR_STOP=1 --tuples-only --no-align --command "$verify_query")"
jq -e --argjson expected_count "$expected_migration_count" '
  .database == "neondb" and .role == "neondb_owner" and
  .projectId == "crimson-lab-38309546" and .branchId == "br-broad-butterfly-adcwvczy" and
  .migrationCount == $expected_count and .companyCount == 4 and .distinctTenantCount == 4 and
  .missingTenantCount == 0 and .crossTenantParentCount == 0 and
  .postgisInstalled == true and .publicTableCount > 0 and
  .rlsEnabledCount == .publicTableCount and .rlsForcedCount == .publicTableCount and
  .policyCount > 0 and .activeSigningKeys == 1 and
  .apexAppRole.login == true and .apexAppRole.superuser == false and
  .apexAppRole.bypassRls == false and .apexAppRole.createDb == false and
  .apexAppRole.createRole == false and .apexAppRole.ownedRlsTables == 0 and
  .apexAppRole.historyRead == false and .apexAppRole.historyInsert == false and
  .apexAppRole.historyUpdate == false and .apexAppRole.historyDelete == false and
  .apexAppRole.keyRead == false and .apexAppRole.keyInsert == false and
  .apexAppRole.keyUpdate == false and .apexAppRole.keyDelete == false and
  .apexAppRole.spatialRead == true and
  .apexAppRole.spatialWrite == false
' <<<"$verify_json" >/dev/null || fail "post-migration production verification failed; do not deploy the application"

echo "[managed-neon-release] PASS: all $expected_migration_count migrations are present; PostGIS is installed; four authoritative tenant assignments are intact."
else
verify_query="$(cat <<'SQL'
SELECT json_build_object(
  'database', current_database(),
  'role', current_user,
  'projectId', current_setting('neon.project_id', true),
  'branchId', current_setting('neon.branch_id', true),
  'migrationCount', (SELECT count(*) FROM public."__EFMigrationsHistory"),
  'companyCount', (SELECT count(*) FROM public."Companies"),
  'distinctTenantCount', (SELECT count(DISTINCT "TenantId") FROM public."Companies"),
  'missingTenantCount', (SELECT count(*) FROM public."Companies" WHERE "TenantId" IS NULL),
  'crossTenantParentCount', (SELECT count(*) FROM public."Companies" child JOIN public."Companies" parent ON parent."Id"=child."ParentCompanyId" WHERE child."TenantId" IS DISTINCT FROM parent."TenantId"),
  'postgisInstalled', EXISTS (SELECT 1 FROM pg_extension WHERE extname='postgis')
)::text;
SQL
)"
verify_json="$(psql "$NEON_DIRECT_DATABASE_URL" --no-psqlrc --set=ON_ERROR_STOP=1 --tuples-only --no-align --command "$verify_query")"
jq -e --argjson expected_count "$expected_migration_count" '
  .database == "neondb" and .role == "neondb_owner" and
  .projectId == "crimson-lab-38309546" and .branchId == "br-broad-butterfly-adcwvczy" and
  .migrationCount == $expected_count and .companyCount == 4 and .distinctTenantCount == 4 and
  .missingTenantCount == 0 and .crossTenantParentCount == 0 and .postgisInstalled == true
' <<<"$verify_json" >/dev/null || fail "schema-only production migration verification failed"
echo "[managed-neon-release] PASS: all $expected_migration_count migrations are present; PostGIS is installed; four authoritative tenant assignments are intact. RLS activation remains a separate operation."
fi
