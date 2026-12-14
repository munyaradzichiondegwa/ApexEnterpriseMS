#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
SCRIPT="$ROOT/scripts/provision-runtime-role.sh"
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
mkdir -p "$tmp/bin"

cat > "$tmp/bin/psql" <<'MOCK'
#!/usr/bin/env bash
set -euo pipefail
args="$*"
if [[ "$args" == *"SELECT current_database()"* ]]; then
  printf '%s\n' "$MOCK_TARGET"
elif [[ "$args" == *"SELECT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'apex_app')"* ]]; then
  printf 't\n'
else
  cat > "$MOCK_SQL_CAPTURE"
fi
MOCK
chmod +x "$tmp/bin/psql"

export PATH="$tmp/bin:$PATH"
export MOCK_SQL_CAPTURE="$tmp/provision.sql"
export MOCK_TARGET="neondb|neondb_owner|crimson-lab-38309546|br-broad-butterfly-adcwvczy"
export NEON_DIRECT_DATABASE_URL="postgresql://neondb_owner:masked@ep-test.c-2.us-east-1.aws.neon.tech/neondb?sslmode=require"
export PRODUCTION_MIGRATION_CONFIRMATION="APPLY_APEXERP_PRODUCTION_MIGRATIONS"
export APEX_RLS_CONTEXT_HMAC_KEY="ci-only-apexerp-rls-context-key-2026-12-11"

# The production path must accept only the exact direct Neon target and preserve an existing role password.
bash "$SCRIPT"
! grep -q 'ALTER ROLE apex_app' "$MOCK_SQL_CAPTURE"
grep -q 'CREATE ROLE apex_app' "$MOCK_SQL_CAPTURE"
grep -q 'WHERE NOT EXISTS' "$MOCK_SQL_CAPTURE"
grep -q 'runtime_password' "$MOCK_SQL_CAPTURE"
grep -q 'CREATE TABLE IF NOT EXISTS public."ApexRlsContextSigningKeys"' "$MOCK_SQL_CAPTURE"
grep -q 'REVOKE ALL ON TABLE public."__EFMigrationsHistory" FROM apex_app, PUBLIC' "$MOCK_SQL_CAPTURE"
key_table_line="$(grep -n 'CREATE TABLE IF NOT EXISTS public."ApexRlsContextSigningKeys"' "$MOCK_SQL_CAPTURE" | cut -d: -f1)"
key_seed_line="$(grep -n 'INSERT INTO public."ApexRlsContextSigningKeys"' "$MOCK_SQL_CAPTURE" | cut -d: -f1)"
[ "$key_table_line" -lt "$key_seed_line" ]

# Wrong branch and pooled endpoint are rejected before provisioning SQL executes.
export MOCK_TARGET="neondb|neondb_owner|crimson-lab-38309546|br-not-production"
if bash "$SCRIPT" > "$tmp/wrong-branch.log" 2>&1; then
  echo "FAIL: runtime-role provisioning accepted a non-production branch" >&2
  exit 1
fi
grep -q 'approved ApexERP production branch' "$tmp/wrong-branch.log"

export NEON_DIRECT_DATABASE_URL="postgresql://neondb_owner:masked@ep-test-pooler.c-2.us-east-1.aws.neon.tech/neondb?sslmode=require"
if bash "$SCRIPT" > "$tmp/pooler.log" 2>&1; then
  echo "FAIL: runtime-role provisioning accepted a pooled endpoint" >&2
  exit 1
fi
grep -q 'pooled Neon endpoint' "$tmp/pooler.log"

echo "PASS: managed Neon runtime-role provisioning is exact-branch/direct-endpoint guarded and does not reset an existing apex_app password."
