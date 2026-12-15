#!/usr/bin/env bash
# Executes the staged RLS prerequisite script against the isolated CI PostgreSQL
# database. A narrow psql shim supplies the approved target identity, then forwards
# SQL to the local fixture so the production-target guard remains unchanged.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
REAL_PSQL="$(command -v psql)"
TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT
mkdir -p "$TMP/bin"

cat > "$TMP/bin/psql" <<'MOCK'
#!/usr/bin/env bash
case " $* " in
  *" --command "*)
    printf '%s' "neondb|neondb_owner|crimson-lab-38309546|br-broad-butterfly-adcwvczy"
    exit 0
    ;;
esac
shift
exec "$REAL_PSQL" -h localhost -U apexerp -d apexerp_ci "$@"
MOCK
chmod +x "$TMP/bin/psql"

export REAL_PSQL
export PATH="$TMP/bin:$PATH"
export NEON_DIRECT_DATABASE_URL="postgresql://rls-owner:masked@ep-apex.neon.tech/neondb?sslmode=require"
export APEX_RLS_CONTEXT_HMAC_KEY="ci-only-apexerp-rls-context-key-2026-12-15"
export PRODUCTION_RLS_PREPARATION_CONFIRMATION="PREPARE_APEXERP_PRODUCTION_RLS_PREREQUISITES"

# Match the direct-login credential used by the subsequent API boot test.
"$REAL_PSQL" -h localhost -U apexerp -d apexerp_ci -v ON_ERROR_STOP=1 \
  -c "CREATE ROLE apex_app LOGIN PASSWORD 'ci_app_only_password_0123456789_abcdef'"

bash "$ROOT/scripts/prepare-production-rls-prerequisites.sh"
bash "$ROOT/scripts/prepare-production-rls-prerequisites.sh"

result="$("$REAL_PSQL" -h localhost -U apexerp -d apexerp_ci -At -F '|' -v ON_ERROR_STOP=1 -c "
SELECT
  (SELECT count(*) FROM public.\"ApexRlsContextSigningKeys\"
   WHERE \"KeyId\"='active-v1' AND \"IsActive\" AND octet_length(\"Secret\")=length('ci-only-apexerp-rls-context-key-2026-12-15'))::text,
  CASE WHEN has_table_privilege('apex_app','public.\"ApexRlsContextSigningKeys\"','SELECT') THEN 1 ELSE 0 END,
  CASE WHEN has_table_privilege('apex_app','public.\"__EFMigrationsHistory\"','SELECT') THEN 1 ELSE 0 END,
  (SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace
   WHERE n.nspname='public' AND c.relkind IN ('r','p')
     AND c.relname<>'spatial_ref_sys' AND (c.relrowsecurity OR c.relforcerowsecurity))::text
")"
[[ "$result" == "1|0|0|0" ]] || {
  echo "Unexpected staged RLS prerequisite state: $result" >&2
  exit 1
}

echo "[rls-prerequisites-postgres-test] PASS: key is seeded once, runtime cannot read key or migration history, and no RLS policy was activated."
