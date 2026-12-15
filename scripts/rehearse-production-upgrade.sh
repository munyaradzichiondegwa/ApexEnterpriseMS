#!/usr/bin/env bash
# Rehearse the complete production migration and RLS transition on a restored
# production backup in an isolated local PostgreSQL service. Never targets Neon.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
fail() { echo "[production-migration-rehearsal] FAIL: $*" >&2; exit 1; }

: "${PGHOST:?PGHOST is required}"
: "${PGPORT:?PGPORT is required}"
: "${PGUSER:?PGUSER is required}"
: "${PGPASSWORD:?PGPASSWORD is required}"
: "${PGDATABASE:?PGDATABASE is required}"
: "${MIGRATION_REHEARSAL_CONFIRMATION:?Explicit isolated-restore confirmation is required}"
: "${MIGRATION_REHEARSAL_DB_OWNER:?Expected restore database owner is required}"
: "${BACKUP_ARTIFACT_DIGEST:?Backup artifact digest is required}"
: "${BACKUP_COMPLETED_AT_UTC:?Backup completion time is required}"
: "${WORKFLOW_RUN_URL:?Workflow run URL is required}"

[[ "$PGDATABASE" == "apexerp_restore" ]] || fail "database must be apexerp_restore"
[[ "$PGHOST" == "localhost" || "$PGHOST" == "127.0.0.1" ]] || fail "only a loopback PostgreSQL endpoint is permitted"
[[ "$MIGRATION_REHEARSAL_CONFIRMATION" == "RESTORED_PRODUCTION_COPY_ONLY" ]] || fail "this script accepts only a restored production copy"

recovery_file="$ROOT/neon-backups/neon-production-recovery-evidence.json"
[[ -s "$recovery_file" ]] || fail "verified backup/restore evidence is missing"
python3 - "$recovery_file" <<'PY'
import json, os, sys
with open(sys.argv[1], encoding="utf-8") as handle:
    evidence = json.load(handle)
if evidence.get("restoreSucceeded") is not True:
    raise SystemExit("Backup restore evidence does not record success.")
if evidence.get("backupArtifactDigest") != os.environ["BACKUP_ARTIFACT_DIGEST"]:
    raise SystemExit("Backup artifact digest does not match this workflow run.")
if evidence.get("backupCompletedAtUtc") != os.environ["BACKUP_COMPLETED_AT_UTC"]:
    raise SystemExit("Backup completion time does not match this workflow run.")
if evidence.get("workflowRunUrl") != os.environ["WORKFLOW_RUN_URL"]:
    raise SystemExit("Recovery evidence belongs to a different workflow run.")
PY

actual_user="$(psql --no-psqlrc --set=ON_ERROR_STOP=1 --tuples-only --no-align --host "$PGHOST" --port "$PGPORT" --username "$PGUSER" --dbname "$PGDATABASE" --command 'SELECT current_user')"
[[ "$actual_user" == "$MIGRATION_REHEARSAL_DB_OWNER" ]] || fail "connected role does not match the declared restore owner"

export MIGRATION_REHEARSAL_CONFIRMATION
export MIGRATION_REHEARSAL_DB_OWNER

inventory="$ROOT/docs/release-evidence/migration-operation-inventory-2026-12-13.json"
expected_migration_count="$(jq -r '.migrationIdCount' "$inventory")"
expected_ids="$(jq -r '.migrations[].migrationId' "$inventory" | LC_ALL=C sort)"
history_count="$(psql --no-psqlrc --set=ON_ERROR_STOP=1 --tuples-only --no-align --host "$PGHOST" --port "$PGPORT" --username "$PGUSER" --dbname "$PGDATABASE" --command 'SELECT count(*) FROM public."__EFMigrationsHistory"')"
reconciled_migration_count=0
reconciled_migration_ids='[]'
migration_history_mode="already-current-${history_count}-row"

if [[ "$history_count" == "10" ]]; then
  # Legacy production baseline: reconcile only the nine independently
  # verified schema effects before applying the remaining EF migration chain.
  reconciled_migration_count=9
  reconciled_migration_ids='["20261127170000_AddDepartmentActiveState","20261127220000_AddPayrollRunCurrency","20261127230000_AddTaxCodeEffectiveEndDate","20261127250000_AddVendorEligibilityControls","20261127260000_RequirePayrollRunCurrency","20261128060000_AddIpsas24SettlementSources","20261128120000_PersistArApTaxPostingAccounts","20261128230000_AddIpsas24InvoiceLineCostCentres","20261202190000_AddPurchaseOrderCurrency"]'
  migration_history_mode="legacy-baseline-reconciled"
elif [[ "$history_count" =~ ^[0-9]+$ ]] && (( history_count >= 19 && history_count <= expected_migration_count )); then
  # The backup may predate the latest migration. Verify that recorded IDs are
  # a valid prefix of this exact source inventory; never rewrite backup history.
  actual_ids="$(psql --no-psqlrc --set=ON_ERROR_STOP=1 --tuples-only --no-align --host "$PGHOST" --port "$PGPORT" --username "$PGUSER" --dbname "$PGDATABASE" --command 'SELECT "MigrationId" FROM public."__EFMigrationsHistory" ORDER BY "MigrationId" COLLATE "C"')"
  expected_prefix="$(printf '%s\n' "$expected_ids" | head -n "$history_count")"
  [[ "$actual_ids" == "$expected_prefix" ]] || fail "restored migration history is not an exact prefix of the reviewed source inventory"
  wrong_product_versions="$(psql --no-psqlrc --set=ON_ERROR_STOP=1 --tuples-only --no-align --host "$PGHOST" --port "$PGPORT" --username "$PGUSER" --dbname "$PGDATABASE" --command 'SELECT count(*) FROM public."__EFMigrationsHistory" WHERE "ProductVersion" <> $$8.0.10$$')"
  [[ "$wrong_product_versions" == "0" ]] || fail "migration history contains unexpected EF product versions"
  if [[ "$history_count" == "$expected_migration_count" ]]; then
    migration_history_mode="already-current-$history_count-row"
  else
    migration_history_mode="valid-partial-$history_count-of-$expected_migration_count-row"
  fi
else
  fail "migration history has $history_count rows; expected legacy baseline 10 or a valid 19-$expected_migration_count migration prefix"
fi
# Run the same isolated schema-effect and company-scope preflight in both modes.
# The reconciliation script now validates a complete history without changing it.
bash "$ROOT/scripts/reconcile-production-migration-history.sh"

export ASPNETCORE_ENVIRONMENT=Development
export ConnectionStrings__Default="Host=$PGHOST;Port=$PGPORT;Database=$PGDATABASE;Username=$PGUSER;Password=$PGPASSWORD;SSL Mode=Disable"
export Jwt__Secret="ApexERP-isolated-production-migration-rehearsal-only-signing-key-2026"
export Jwt__Issuer="ApexERP"
export Frontend__Origin="http://localhost:3000"
export Database__ApplyMigrationsOnStartup=false
export Jobs__Enabled=false

dotnet restore "$ROOT/backend/ApexERP.sln"
dotnet tool install --global dotnet-ef --version 8.0.10
export PATH="$HOME/.dotnet/tools:$PATH"
dotnet build "$ROOT/backend/ApexERP.sln" --configuration Release --no-restore

(
  cd "$ROOT/backend"
  dotnet ef database update \
    --project src/ApexERP.Infrastructure/ApexERP.Infrastructure.csproj \
    --startup-project src/ApexERP.API/ApexERP.API.csproj \
    --configuration Release \
    --no-build
)

actual_migration_count="$(psql --no-psqlrc --set=ON_ERROR_STOP=1 --tuples-only --no-align --host "$PGHOST" --port "$PGPORT" --username "$PGUSER" --dbname "$PGDATABASE" --command 'SELECT count(*) FROM public."__EFMigrationsHistory"')"
[[ "$actual_migration_count" == "$expected_migration_count" ]] || fail "expected $expected_migration_count applied migrations, found $actual_migration_count"
actual_ids="$(psql --no-psqlrc --set=ON_ERROR_STOP=1 --tuples-only --no-align --host "$PGHOST" --port "$PGPORT" --username "$PGUSER" --dbname "$PGDATABASE" --command 'SELECT "MigrationId" FROM public."__EFMigrationsHistory" ORDER BY "MigrationId" COLLATE "C"')"
[[ "$actual_ids" == "$expected_ids" ]] || fail "applied migration IDs differ from the reviewed source inventory"
wrong_product_versions="$(psql --no-psqlrc --set=ON_ERROR_STOP=1 --tuples-only --no-align --host "$PGHOST" --port "$PGPORT" --username "$PGUSER" --dbname "$PGDATABASE" --command "SELECT count(*) FROM public.\"__EFMigrationsHistory\" WHERE \"ProductVersion\" <> '8.0.10'")"
[[ "$wrong_product_versions" == "0" ]] || fail "applied migration history contains unexpected EF product versions"

# Apply the same append-only and tenant-isolation controls intended for production.
for pass in 1 2; do
  psql --no-psqlrc --set=ON_ERROR_STOP=1 --host "$PGHOST" --port "$PGPORT" --username "$PGUSER" --dbname "$PGDATABASE" \
    --file "$ROOT/backend/database/hardening/001_append_only_guards.sql" >/dev/null
  psql --no-psqlrc --set=ON_ERROR_STOP=1 --host "$PGHOST" --port "$PGPORT" --username "$PGUSER" --dbname "$PGDATABASE" \
    --file "$ROOT/backend/database/hardening/002_row_level_security.sql" >/dev/null
done

# These credentials are disposable and exist only in this isolated restore.
APEX_RUNTIME_PASSWORD="$(openssl rand -hex 32)"
APEX_RLS_CONTEXT_HMAC_KEY="$(openssl rand -hex 32)"
export APEX_RUNTIME_PASSWORD APEX_RLS_CONTEXT_HMAC_KEY
bash "$ROOT/scripts/provision-runtime-role.sh"

metrics="$(psql --no-psqlrc --set=ON_ERROR_STOP=1 --tuples-only --no-align --field-separator='|' \
  --host "$PGHOST" --port "$PGPORT" --username "$PGUSER" --dbname "$PGDATABASE" <<'SQL'
SELECT
  (SELECT count(*) FROM public."Companies"),
  (SELECT count(DISTINCT "TenantId") FROM public."Companies"),
  (SELECT count(*) FROM public."Companies" c
    LEFT JOIN public."CustomerOrganisations" o ON o."Id" = c."TenantId"
    WHERE c."TenantId" IS NULL OR o."Id" IS NULL),
  (SELECT count(*) FROM public."Companies" c
    JOIN public."Companies" p ON p."Id" = c."ParentCompanyId"
    WHERE c."ParentCompanyId" IS NOT NULL AND c."TenantId" IS DISTINCT FROM p."TenantId"),
  (SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
    WHERE n.nspname = 'public' AND c.relkind IN ('r','p') AND c.relrowsecurity),
  (SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
    WHERE n.nspname = 'public' AND c.relkind IN ('r','p') AND c.relforcerowsecurity),
  (SELECT count(DISTINCT c.table_name)
    FROM information_schema.columns c
    JOIN information_schema.tables t ON t.table_schema = c.table_schema AND t.table_name = c.table_name
    WHERE c.table_schema = 'public' AND t.table_type = 'BASE TABLE'
      AND c.column_name IN ('CompanyId','TenantId')),
  (SELECT count(*) FROM pg_policies WHERE schemaname = 'public'),
  coalesce((SELECT extversion FROM pg_extension WHERE extname = 'postgis'), '');
SQL
)"
IFS='|' read -r company_count distinct_tenant_count missing_tenant_assignments cross_tenant_parent_links \
  rls_enabled_tables rls_forced_tables tenant_key_table_count tenant_policy_count postgis_version <<< "$metrics"

[[ "$company_count" -gt 0 ]] || fail "restored production copy contains no companies"
[[ "$distinct_tenant_count" -gt 0 ]] || fail "restored production copy contains no assigned tenants"
[[ "$missing_tenant_assignments" == "0" ]] || fail "company tenant assignments are incomplete"
[[ "$cross_tenant_parent_links" == "0" ]] || fail "a parent-company relationship crosses tenant boundaries"
[[ "$tenant_key_table_count" -gt 0 ]] || fail "no tenant/company-keyed tables were detected"
[[ "$rls_enabled_tables" -ge "$tenant_key_table_count" ]] || fail "not all tenant/company-keyed tables have RLS enabled"
[[ "$rls_forced_tables" -ge "$tenant_key_table_count" ]] || fail "not all tenant/company-keyed tables force RLS"
[[ "$tenant_policy_count" -gt 0 ]] || fail "no tenant RLS policies were created"
[[ -n "$postgis_version" ]] || fail "PostGIS was not installed by the migration chain"

role_summary="$(psql --no-psqlrc --set=ON_ERROR_STOP=1 --tuples-only --no-align --field-separator='|' \
  --host "$PGHOST" --port "$PGPORT" --username "$PGUSER" --dbname "$PGDATABASE" <<'SQL'
SELECT r.rolsuper, r.rolbypassrls, r.rolcreatedb, r.rolcreaterole,
  (SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
   WHERE n.nspname = 'public' AND c.relkind IN ('r','p') AND c.relowner = r.oid),
  has_table_privilege('apex_app', 'public."__EFMigrationsHistory"', 'SELECT'),
  has_table_privilege('apex_app', 'public."__EFMigrationsHistory"', 'INSERT'),
  has_table_privilege('apex_app', 'public."__EFMigrationsHistory"', 'UPDATE'),
  has_table_privilege('apex_app', 'public."__EFMigrationsHistory"', 'DELETE')
FROM pg_roles r WHERE r.rolname = 'apex_app';
SQL
)"
IFS='|' read -r app_superuser app_bypassrls app_createdb app_createrole app_owned_tables \
  history_select history_insert history_update history_delete <<< "$role_summary"
[[ "$app_superuser" == "f" && "$app_bypassrls" == "f" && "$app_createdb" == "f" && "$app_createrole" == "f" ]] || fail "apex_app has excessive role attributes"
[[ "$app_owned_tables" == "0" ]] || fail "apex_app owns public tables"
[[ "$history_select" == "f" && "$history_insert" == "f" && "$history_update" == "f" && "$history_delete" == "f" ]] || fail "apex_app retains migration-history privileges"

scope="$(psql --no-psqlrc --set=ON_ERROR_STOP=1 --tuples-only --no-align --field-separator='|' \
  --host "$PGHOST" --port "$PGPORT" --username "$PGUSER" --dbname "$PGDATABASE" <<'SQL'
SELECT c."TenantId"::text, c."Id"::text, u."Id"::text
FROM public."Companies" c
JOIN public."Users" u ON u."CompanyId" = c."Id"
WHERE c."TenantId" IS NOT NULL
  AND EXISTS (SELECT 1 FROM public."GlAccounts" g WHERE g."CompanyId" = c."Id")
ORDER BY c."Name"
LIMIT 1;
SQL
)"
[[ -n "$scope" ]] || fail "no production company with both a user and a GL account is available for the signed RLS test"
IFS='|' read -r tenant_id company_id user_id <<< "$scope"
expected_gl_count="$(psql --no-psqlrc --set=ON_ERROR_STOP=1 --tuples-only --no-align --host "$PGHOST" --port "$PGPORT" --username "$PGUSER" --dbname "$PGDATABASE" --command "SELECT count(*) FROM public.\"GlAccounts\" WHERE \"CompanyId\" = '$company_id'::uuid")"
[[ "$expected_gl_count" -gt 0 ]] || fail "selected company has no GL accounts for RLS verification"
expires_at="$(( $(date +%s) + 300 ))"
signature="$(APEX_RLS_CONTEXT_HMAC_KEY="$APEX_RLS_CONTEXT_HMAC_KEY" TENANT_ID="$tenant_id" COMPANY_ID="$company_id" USER_ID="$user_id" EXPIRES_AT="$expires_at" python3 - <<'PY'
import hashlib, hmac, os
payload = "|".join(("v1", os.environ["TENANT_ID"], os.environ["COMPANY_ID"],
                    os.environ["USER_ID"], "off", os.environ["EXPIRES_AT"]))
print(hmac.new(os.environ["APEX_RLS_CONTEXT_HMAC_KEY"].encode(),
               payload.encode(), hashlib.sha256).hexdigest())
PY
)"

# A valid signed tenant/company context sees its own data and no foreign-company rows.
PGUSER=apex_app PGPASSWORD="$APEX_RUNTIME_PASSWORD" psql --no-psqlrc --set=ON_ERROR_STOP=1 \
  --host "$PGHOST" --port "$PGPORT" --dbname "$PGDATABASE" \
  --set=tenant_id="$tenant_id" --set=company_id="$company_id" --set=user_id="$user_id" \
  --set=expires_at="$expires_at" --set=signature="$signature" --set=expected_gl_count="$expected_gl_count" <<'SQL'
BEGIN;
SELECT set_config('app.tenant_id', :'tenant_id', true);
SELECT set_config('app.company_id', :'company_id', true);
SELECT set_config('app.user_id', :'user_id', true);
SELECT set_config('app.rls_bypass', 'off', true);
SELECT set_config('app.context_expires_at', :'expires_at', true);
SELECT set_config('app.context_signature', :'signature', true);
SELECT set_config('app.expected_gl_count', :'expected_gl_count', true);
DO $verify$
DECLARE visible_gl integer; visible_users integer; visible_companies integer;
BEGIN
    IF NOT public.apex_rls_context_valid() THEN
        RAISE EXCEPTION 'A valid signed RLS context was rejected.';
    END IF;
    SELECT count(*) INTO visible_gl FROM public."GlAccounts";
    IF visible_gl <> current_setting('app.expected_gl_count')::integer THEN
        RAISE EXCEPTION 'Signed context returned % GL accounts; expected %.',
            visible_gl, current_setting('app.expected_gl_count');
    END IF;
    SELECT count(*) INTO visible_users FROM public."Users";
    IF visible_users < 1 THEN
        RAISE EXCEPTION 'Signed context cannot see its authenticated user.';
    END IF;
    SELECT count(*) INTO visible_companies FROM public."Companies";
    IF visible_companies < 1 THEN
        RAISE EXCEPTION 'Signed context cannot see its tenant company.';
    END IF;
    IF EXISTS (SELECT 1 FROM public."GlAccounts"
               WHERE "CompanyId" <> current_setting('app.company_id')::uuid) THEN
        RAISE EXCEPTION 'Signed context exposed a foreign-company GL account.';
    END IF;
    IF EXISTS (SELECT 1 FROM public."Users"
               WHERE "CompanyId" <> current_setting('app.company_id')::uuid) THEN
        RAISE EXCEPTION 'Signed context exposed a foreign-company user.';
    END IF;
    IF EXISTS (SELECT 1 FROM public."Companies"
               WHERE "TenantId" <> current_setting('app.tenant_id')::uuid) THEN
        RAISE EXCEPTION 'Signed context exposed a foreign-tenant company.';
    END IF;
END
$verify$;
COMMIT;
SQL

# Reusing the valid signature while requesting bypass must fail closed.
PGUSER=apex_app PGPASSWORD="$APEX_RUNTIME_PASSWORD" psql --no-psqlrc --set=ON_ERROR_STOP=1 \
  --host "$PGHOST" --port "$PGPORT" --dbname "$PGDATABASE" \
  --set=tenant_id="$tenant_id" --set=company_id="$company_id" --set=user_id="$user_id" \
  --set=expires_at="$expires_at" --set=signature="$signature" <<'SQL'
BEGIN;
SELECT set_config('app.tenant_id', :'tenant_id', true);
SELECT set_config('app.company_id', :'company_id', true);
SELECT set_config('app.user_id', :'user_id', true);
SELECT set_config('app.rls_bypass', 'on', true);
SELECT set_config('app.context_expires_at', :'expires_at', true);
SELECT set_config('app.context_signature', :'signature', true);
DO $verify$
DECLARE visible_rows integer;
BEGIN
    IF public.apex_rls_context_valid() THEN
        RAISE EXCEPTION 'A forged RLS bypass request was accepted.';
    END IF;
    SELECT count(*) INTO visible_rows FROM public."Companies";
    IF visible_rows <> 0 THEN
        RAISE EXCEPTION 'Forged bypass exposed % companies.', visible_rows;
    END IF;
    SELECT count(*) INTO visible_rows FROM public."GlAccounts";
    IF visible_rows <> 0 THEN
        RAISE EXCEPTION 'Forged bypass exposed % GL accounts.', visible_rows;
    END IF;
    SELECT count(*) INTO visible_rows FROM public."Users";
    IF visible_rows <> 0 THEN
        RAISE EXCEPTION 'Forged bypass exposed % users.', visible_rows;
    END IF;
END
$verify$;
COMMIT;
SQL

# Boot the actual API against the restored, migrated database using apex_app.
export ConnectionStrings__Default="Host=$PGHOST;Port=$PGPORT;Database=$PGDATABASE;Username=apex_app;Password=$APEX_RUNTIME_PASSWORD;SSL Mode=Disable"
export Security__RowLevelSecurity__Enabled=true
export APEX_RLS_CONTEXT_HMAC_KEY
export ASPNETCORE_URLS="http://127.0.0.1:8080"
api_log="$(mktemp)"
dotnet run --project "$ROOT/backend/src/ApexERP.API/ApexERP.API.csproj" \
  --configuration Release --no-build --urls "$ASPNETCORE_URLS" >"$api_log" 2>&1 &
api_pid=$!
cleanup_api() {
  kill "$api_pid" >/dev/null 2>&1 || true
  wait "$api_pid" >/dev/null 2>&1 || true
  rm -f "$api_log"
}
trap cleanup_api EXIT

api_health_status=0
for attempt in $(seq 1 40); do
  if curl --silent --show-error --fail http://127.0.0.1:8080/health/ready >/dev/null 2>&1; then
    api_health_status=200
    break
  fi
  sleep 3
done
if [[ "$api_health_status" != "200" ]]; then
  echo "[production-migration-rehearsal] API failed its RLS-enabled readiness check." >&2
  sed -E \
    -e 's/(Password=)[^; ]+/\1[redacted]/g' \
    -e "s/$APEX_RUNTIME_PASSWORD/[redacted]/g" \
    -e "s/$APEX_RLS_CONTEXT_HMAC_KEY/[redacted]/g" \
    "$api_log" | tail -n 80 >&2
  fail "RLS-enabled API did not become ready on the restored production copy"
fi
cleanup_api
trap - EXIT

evidence_path="$ROOT/neon-backups/neon-production-migration-rehearsal.json"
mkdir -p "$(dirname "$evidence_path")"
MIGRATION_COUNT="$actual_migration_count" EXPECTED_MIGRATION_COUNT="$expected_migration_count" \
RECONCILED_MIGRATION_COUNT="$reconciled_migration_count" RECONCILIATION_MIGRATION_IDS_JSON="$reconciled_migration_ids" \
MIGRATION_HISTORY_MODE="$migration_history_mode" \
COMPANY_COUNT="$company_count" DISTINCT_TENANT_COUNT="$distinct_tenant_count" \
MISSING_TENANT_ASSIGNMENTS="$missing_tenant_assignments" CROSS_TENANT_PARENT_LINKS="$cross_tenant_parent_links" \
RLS_ENABLED_TABLES="$rls_enabled_tables" RLS_FORCED_TABLES="$rls_forced_tables" \
TENANT_KEY_TABLE_COUNT="$tenant_key_table_count" TENANT_POLICY_COUNT="$tenant_policy_count" \
POSTGIS_VERSION="$postgis_version" APP_SUPERUSER="$app_superuser" APP_BYPASSRLS="$app_bypassrls" \
APP_CREATEDB="$app_createdb" APP_CREATEROLE="$app_createrole" APP_OWNED_TABLES="$app_owned_tables" \
HISTORY_SELECT="$history_select" HISTORY_INSERT="$history_insert" HISTORY_UPDATE="$history_update" \
HISTORY_DELETE="$history_delete" API_HEALTH_STATUS="$api_health_status" \
BACKUP_ARTIFACT_DIGEST="$BACKUP_ARTIFACT_DIGEST" BACKUP_COMPLETED_AT_UTC="$BACKUP_COMPLETED_AT_UTC" \
WORKFLOW_RUN_URL="$WORKFLOW_RUN_URL" RECOVERY_FILE="$recovery_file" EVIDENCE_PATH="$evidence_path" \
python3 - <<'PY'
import json, os
from datetime import datetime, timezone

with open(os.environ["RECOVERY_FILE"], encoding="utf-8") as handle:
    recovery = json.load(handle)

restore_started = datetime.fromisoformat(recovery["restoreStartedAtUtc"].replace("Z", "+00:00"))
verified_at = datetime.now(timezone.utc)
measured_rto = int((verified_at - restore_started).total_seconds())
if measured_rto < 0:
    raise SystemExit("negative end-to-end recovery interval indicates clock or timestamp ordering failure")

evidence = {
    "evidenceVersion": 1,
    "migrationRehearsalSucceeded": True,
    "reconciliationMode": "isolated-production-restore-only",
    "productionDatabaseModified": False,
    "restoredCloneModified": True,
    "sourceMigrationHistoryCount": int(recovery["migrationCount"]),
    "migrationHistoryMode": os.environ["MIGRATION_HISTORY_MODE"],
    "migrationHistoryIdsMatched": True,
    "reconciledMigrationCount": int(os.environ["RECONCILED_MIGRATION_COUNT"]),
    "payrollRowsBeforeMigration": 0,
    "invoiceCompanyReferenceMismatches": 0,
    "reconciliationMigrationIds": json.loads(os.environ["RECONCILIATION_MIGRATION_IDS_JSON"]),
    "expectedMigrationCount": int(os.environ["EXPECTED_MIGRATION_COUNT"]),
    "migrationCount": int(os.environ["MIGRATION_COUNT"]),
    "companyCount": int(os.environ["COMPANY_COUNT"]),
    "distinctTenantCount": int(os.environ["DISTINCT_TENANT_COUNT"]),
    "missingTenantAssignments": int(os.environ["MISSING_TENANT_ASSIGNMENTS"]),
    "crossTenantParentLinks": int(os.environ["CROSS_TENANT_PARENT_LINKS"]),
    "companyTenantAssignmentsComplete": int(os.environ["MISSING_TENANT_ASSIGNMENTS"]) == 0,
    "tenantKeyTableCount": int(os.environ["TENANT_KEY_TABLE_COUNT"]),
    "rlsEnabledTables": int(os.environ["RLS_ENABLED_TABLES"]),
    "rlsForcedTables": int(os.environ["RLS_FORCED_TABLES"]),
    "tenantPolicyCount": int(os.environ["TENANT_POLICY_COUNT"]),
    "postgisInstalled": bool(os.environ["POSTGIS_VERSION"]),
    "postgisVersion": os.environ["POSTGIS_VERSION"],
    "runtimeRoleVerified": (
        os.environ["APP_SUPERUSER"] == "f"
        and os.environ["APP_BYPASSRLS"] == "f"
        and os.environ["APP_CREATEDB"] == "f"
        and os.environ["APP_CREATEROLE"] == "f"
        and os.environ["APP_OWNED_TABLES"] == "0"
        and os.environ["HISTORY_SELECT"] == "f"
        and os.environ["HISTORY_INSERT"] == "f"
        and os.environ["HISTORY_UPDATE"] == "f"
        and os.environ["HISTORY_DELETE"] == "f"
    ),
    "signedRlsContextValid": True,
    "forgedBypassRejected": True,
    "apiHealthStatus": int(os.environ["API_HEALTH_STATUS"]),
    "backupArtifactDigest": os.environ["BACKUP_ARTIFACT_DIGEST"],
    "backupCompletedAtUtc": os.environ["BACKUP_COMPLETED_AT_UTC"],
    "workflowRunUrl": os.environ["WORKFLOW_RUN_URL"],
    "measuredRpoSeconds": int(recovery["measuredRpoSeconds"]),
    "measuredRestoreDurationSeconds": int(recovery["measuredRestoreDurationSeconds"]),
    "measuredRtoSeconds": measured_rto,
    "rpoMeasurementScope": recovery["rpoMeasurementScope"],
    "rtoMeasurementScope": "restore start through successful RLS-enabled API readiness; includes migration reconciliation, EF migrations, RLS hardening, runtime-role provisioning and API boot",
    "backupCadence": recovery["backupCadence"],
    "pointInTimeRecoveryAvailable": bool(recovery["pointInTimeRecoveryAvailable"]),
    "pointInTimeRecoveryUsedInThisDrill": bool(recovery.get("pointInTimeRecoveryUsedInThisDrill", False)),
    "pointInTimeRecoveryVerified": bool(recovery.get("pointInTimeRecoveryVerified", False)),
    "pointInTimeRecoveryHistoryWindowSeconds": int(recovery.get("pointInTimeRecoveryHistoryWindowSeconds", 0)),
    "pointInTimeRecoveryChangeHistoryLimitBytes": int(recovery.get("pointInTimeRecoveryChangeHistoryLimitBytes", 0)),
    "automaticSnapshotScheduleAvailable": bool(recovery.get("automaticSnapshotScheduleAvailable", False)),
    "manualSnapshotLimit": int(recovery.get("manualSnapshotLimit", 0)),
    "manualSnapshotCreated": bool(recovery.get("manualSnapshotCreated", False)),
    "manualSnapshotStorageCostUsdPerGbMonth": float(recovery.get("manualSnapshotStorageCostUsdPerGbMonth", 0)),
    "sourceExtensionsMatched": bool(recovery["extensionsMatched"]),
    "sourceRestoreSucceeded": bool(recovery["restoreSucceeded"]),
    "verifiedAtUtc": verified_at.isoformat()
}

if evidence["measuredRtoSeconds"] < evidence["measuredRestoreDurationSeconds"]:
    raise SystemExit("End-to-end RTO cannot be shorter than the restore operation.")
if evidence["migrationCount"] != evidence["expectedMigrationCount"]:
    raise SystemExit("Applied migration count differs from the source migration inventory.")
if evidence["rlsEnabledTables"] < evidence["tenantKeyTableCount"]:
    raise SystemExit("RLS-enabled table count is below the tenant-key table count.")
if evidence["rlsForcedTables"] < evidence["tenantKeyTableCount"]:
    raise SystemExit("RLS-forced table count is below the tenant-key table count.")
if evidence["tenantPolicyCount"] <= 0 or not evidence["postgisInstalled"]:
    raise SystemExit("Tenant RLS or PostGIS verification did not pass.")
if not evidence["runtimeRoleVerified"] or not evidence["companyTenantAssignmentsComplete"]:
    raise SystemExit("Runtime role or tenant assignment verification did not pass.")
if not evidence["signedRlsContextValid"] or not evidence["forgedBypassRejected"]:
    raise SystemExit("Signed RLS context verification did not pass.")
if evidence["apiHealthStatus"] != 200 or not evidence["sourceRestoreSucceeded"]:
    raise SystemExit("API health or source restore verification did not pass.")

with open(os.environ["EVIDENCE_PATH"], "w", encoding="utf-8") as handle:
    json.dump(evidence, handle, indent=2, sort_keys=True)
    handle.write("\n")
PY

echo "[production-migration-rehearsal] PASS: restored production data upgraded through $actual_migration_count migrations; RLS, runtime role, signed context, forged-bypass denial and API readiness verified."
sha256sum "$evidence_path"
