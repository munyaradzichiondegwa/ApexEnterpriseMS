#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT
export PSQL_CAPTURE="$TMP/sql"
export PSQL_TARGET="neondb|neondb_owner|crimson-lab-38309546|br-broad-butterfly-adcwvczy"
mkdir -p "$TMP/bin"
cat > "$TMP/bin/psql" <<'MOCK'
#!/usr/bin/env bash
case " $* " in
  *" --command "*)
    printf '%s' "$PSQL_TARGET"
    ;;
  *)
    printf '%s\n' "$*" > "$PSQL_CAPTURE.args"
    cat > "$PSQL_CAPTURE"
    ;;
esac
MOCK
chmod +x "$TMP/bin/psql"
export PATH="$TMP/bin:$PATH"
export NEON_DIRECT_DATABASE_URL="postgresql://rls-owner:masked@ep-apex.neon.tech/neondb?sslmode=require"
export APEX_RLS_CONTEXT_HMAC_KEY="0123456789abcdef0123456789abcdef0123456789abcdef"
export PRODUCTION_RLS_PREPARATION_CONFIRMATION="PREPARE_APEXERP_PRODUCTION_RLS_PREREQUISITES"

bash "$ROOT/scripts/prepare-production-rls-prerequisites.sh"
grep -q 'COPY apex_rls_key_stage ("KeyId", "Secret", "IsActive")' "$PSQL_CAPTURE"
grep -q 'FROM STDIN WITH (FORMAT csv)' "$PSQL_CAPTURE"
grep -Fq 'active-v1","\\x' "$PSQL_CAPTURE"
if grep -Fq "$APEX_RLS_CONTEXT_HMAC_KEY" "$PSQL_CAPTURE" "$PSQL_CAPTURE.args"; then
  echo "Signing key must not appear in SQL text or process arguments." >&2
  exit 1
fi
grep -q 'CREATE TABLE IF NOT EXISTS public."ApexRlsContextSigningKeys"' "$PSQL_CAPTURE"
grep -q 'REVOKE ALL ON TABLE public."__EFMigrationsHistory" FROM apex_app, PUBLIC' "$PSQL_CAPTURE"
grep -q 'REVOKE ALL ON TABLE public."ApexRlsContextSigningKeys" FROM apex_app, PUBLIC' "$PSQL_CAPTURE"
if grep -Eqi 'ENABLE[[:space:]]+ROW[[:space:]]+LEVEL[[:space:]]+SECURITY|FORCE[[:space:]]+ROW[[:space:]]+LEVEL[[:space:]]+SECURITY' "$PSQL_CAPTURE"; then
  echo "Prerequisite staging must never enable or force RLS." >&2
  exit 1
fi

# A wrong Neon target must be rejected before any SQL is sent.
rm -f "$PSQL_CAPTURE"
export PSQL_TARGET="neondb|neondb_owner|wrong-project|wrong-branch"
if bash "$ROOT/scripts/prepare-production-rls-prerequisites.sh" >/dev/null 2>&1; then
  echo "Wrong Neon target was accepted." >&2
  exit 1
fi
[[ ! -e "$PSQL_CAPTURE" ]] || { echo "SQL was sent to a mismatched target." >&2; exit 1; }

# Weak keys and missing explicit confirmation must fail before connecting.
export PSQL_TARGET="neondb|neondb_owner|crimson-lab-38309546|br-broad-butterfly-adcwvczy"
export APEX_RLS_CONTEXT_HMAC_KEY="too-short"
if bash "$ROOT/scripts/prepare-production-rls-prerequisites.sh" >/dev/null 2>&1; then
  echo "Weak signing key was accepted." >&2
  exit 1
fi
export APEX_RLS_CONTEXT_HMAC_KEY="0123456789abcdef0123456789abcdef0123456789abcdef"
unset PRODUCTION_RLS_PREPARATION_CONFIRMATION
if bash "$ROOT/scripts/prepare-production-rls-prerequisites.sh" >/dev/null 2>&1; then
  echo "Missing production confirmation was accepted." >&2
  exit 1
fi

echo "[rls-prerequisites-test] PASS: exact target, TLS, strong key and explicit confirmation are required; no RLS activation is performed."
