#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
SCRIPT="$ROOT/scripts/reconcile-managed-neon-production-migration-history.sh"
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
mkdir -p "$tmp/bin"

cat > "$tmp/bin/psql" <<'MOCK'
#!/usr/bin/env bash
set -euo pipefail
args="$*"
if [[ "$args" == *"SELECT json_build_object"* ]]; then
  cat "$MOCK_TARGET_JSON"
elif [[ "$args" == *'SELECT count(*) FROM public."__EFMigrationsHistory"'* ]]; then
  printf '%s\n' "$MOCK_HISTORY_COUNT"
else
  cat > "$MOCK_SQL_CAPTURE"
fi
MOCK
chmod +x "$tmp/bin/psql"

cat > "$tmp/target.json" <<'JSON'
{
  "database":"neondb",
  "role":"neondb_owner",
  "projectId":"crimson-lab-38309546",
  "branchId":"br-broad-butterfly-adcwvczy",
  "serverVersionNum":"180007",
  "historyCount":10,
  "publicTableCount":132,
  "rlsEnabledCount":0,
  "rlsForcedCount":0,
  "policyCount":0,
  "postgisInstalled":false,
  "companyCount":4,
  "distinctTenantCount":4,
  "missingTenantCount":0,
  "crossTenantParentCount":0,
  "apexAppRole":{
    "login":true,"superuser":false,"bypassRls":false,
    "createDb":false,"createRole":false,"ownedPublicTables":0
  }
}
JSON

export PATH="$tmp/bin:$PATH"
export MOCK_TARGET_JSON="$tmp/target.json"
export MOCK_SQL_CAPTURE="$tmp/sql-capture.txt"
export NEON_DIRECT_DATABASE_URL="postgresql://neondb_owner:masked@ep-test.c-2.us-east-1.aws.neon.tech/neondb?sslmode=require"
export PRODUCTION_MIGRATION_CONFIRMATION="APPLY_APEXERP_PRODUCTION_MIGRATIONS"

# A dry run executes the complete preflight and reconciliation transaction, then rolls it back.
export PRODUCTION_MIGRATION_DRY_RUN=true
export MOCK_HISTORY_COUNT=10
bash "$SCRIPT"
grep -q 'ROLLBACK;' "$MOCK_SQL_CAPTURE"
grep -q 'COMMIT;' "$MOCK_SQL_CAPTURE"
grep -q '\\if :dry_run' "$MOCK_SQL_CAPTURE"

# The apply path commits only after the same guarded preflight and verifies 19 history rows.
export PRODUCTION_MIGRATION_DRY_RUN=false
export MOCK_HISTORY_COUNT=19
bash "$SCRIPT"
grep -q '\\else' "$MOCK_SQL_CAPTURE"

# A wrong Neon branch must fail before the reconciliation transaction is sent to psql.
jq '.branchId="br-not-production"' "$tmp/target.json" > "$tmp/wrong-branch.json"
export MOCK_TARGET_JSON="$tmp/wrong-branch.json"
if bash "$SCRIPT" > "$tmp/wrong-branch.log" 2>&1; then
  echo "FAIL: wrong Neon branch was accepted" >&2
  exit 1
fi
grep -q 'approved production snapshot' "$tmp/wrong-branch.log"

# Pooler endpoints and missing explicit confirmation must fail closed before any SQL.
export MOCK_TARGET_JSON="$tmp/target.json"
export NEON_DIRECT_DATABASE_URL="postgresql://neondb_owner:masked@ep-test-pooler.c-2.us-east-1.aws.neon.tech/neondb?sslmode=require"
if bash "$SCRIPT" > "$tmp/pooler.log" 2>&1; then
  echo "FAIL: pooled Neon endpoint was accepted" >&2
  exit 1
fi
grep -q 'direct, unpooled' "$tmp/pooler.log"

export NEON_DIRECT_DATABASE_URL="postgresql://neondb_owner:masked@ep-test.c-2.us-east-1.aws.neon.tech/neondb?sslmode=require"
unset PRODUCTION_MIGRATION_CONFIRMATION
if bash "$SCRIPT" > "$tmp/no-confirmation.log" 2>&1; then
  echo "FAIL: missing production confirmation was accepted" >&2
  exit 1
fi

echo "PASS: managed Neon reconciliation requires the exact production branch, direct TLS connection and explicit confirmation; dry-run rolls back; apply commits only after verified preflight."
