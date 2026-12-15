#!/usr/bin/env bash
# Stage the database-side RLS signing key and remove runtime access to control-plane
# metadata WITHOUT enabling RLS. Run only against the explicitly guarded Neon target.
# The API feature flag must remain false until the separate activation operation.
set -euo pipefail

fail() { echo "[rls-prerequisites] FAIL: $*" >&2; exit 1; }

: "${NEON_DIRECT_DATABASE_URL:?NEON_DIRECT_DATABASE_URL is required}"
: "${APEX_RLS_CONTEXT_HMAC_KEY:?APEX_RLS_CONTEXT_HMAC_KEY is required}"
: "${PRODUCTION_RLS_PREPARATION_CONFIRMATION:?Explicit production preparation confirmation is required}"
[[ "${PRODUCTION_RLS_PREPARATION_CONFIRMATION}" == "PREPARE_APEXERP_PRODUCTION_RLS_PREREQUISITES" ]] \
  || fail "production preparation confirmation mismatch"
[[ "${#APEX_RLS_CONTEXT_HMAC_KEY}" -ge 32 ]] \
  || fail "APEX_RLS_CONTEXT_HMAC_KEY must contain at least 32 characters"

case "$NEON_DIRECT_DATABASE_URL" in
  *neon.tech*) ;;
  *) fail "direct Neon hostname required" ;;
esac
case "$NEON_DIRECT_DATABASE_URL" in
  *-pooler*) fail "pooled Neon endpoint is not permitted" ;;
esac
case "$NEON_DIRECT_DATABASE_URL" in
  *sslmode=require*|*ssl=true*) ;;
  *) fail "TLS is required" ;;
esac

PSQL=(psql "$NEON_DIRECT_DATABASE_URL" --no-psqlrc --set=ON_ERROR_STOP=1)
actual_target="$("${PSQL[@]}" --tuples-only --no-align --command \
  "SELECT current_database() || '|' || current_user || '|' || current_setting('neon.project_id', true) || '|' || current_setting('neon.branch_id', true)")"
expected_target="neondb|neondb_owner|crimson-lab-38309546|br-broad-butterfly-adcwvczy"
[[ "$actual_target" == "$expected_target" ]] || fail "direct Neon target does not match the approved ApexERP production branch"

# Convert the secret to hex in memory and stream it as COPY data over the TLS
# connection. PostgreSQL statement logs receive the COPY command, not the row data.
key_hex="$(printf '%s' "$APEX_RLS_CONTEXT_HMAC_KEY" | od -An -v -tx1 | tr -d ' \n')"
[[ "${#key_hex}" -ge 64 && $((${#key_hex} % 2)) -eq 0 ]] || fail "signing key encoding is invalid"

{
  cat <<'SQL'
BEGIN;

DO $preflight$
BEGIN
  IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'apex_app' AND rolcanlogin
                 AND NOT rolsuper AND NOT rolbypassrls
                 AND NOT rolcreatedb AND NOT rolcreaterole) THEN
    RAISE EXCEPTION 'apex_app must exist as a least-privilege LOGIN role before RLS preparation';
  END IF;

  IF EXISTS (
    SELECT 1 FROM pg_class c
    JOIN pg_namespace n ON n.oid = c.relnamespace
    WHERE n.nspname = 'public' AND c.relkind IN ('r','p')
      AND c.relname <> 'spatial_ref_sys' AND c.relrowsecurity
  ) THEN
    RAISE EXCEPTION 'RLS is already enabled on a public application table; use the controlled activation/repair procedure, not prerequisite staging';
  END IF;

  IF EXISTS (
    SELECT 1 FROM pg_class c
    JOIN pg_namespace n ON n.oid = c.relnamespace
    WHERE n.nspname = 'public' AND c.relkind IN ('r','p')
      AND c.relname <> 'spatial_ref_sys' AND c.relforcerowsecurity
  ) THEN
    RAISE EXCEPTION 'FORCE RLS is already enabled on a public application table; refuse partial-state preparation';
  END IF;
END
$preflight$;

CREATE TABLE IF NOT EXISTS public."ApexRlsContextSigningKeys" (
  "KeyId" text PRIMARY KEY,
  "Secret" bytea NOT NULL,
  "IsActive" boolean NOT NULL DEFAULT false,
  "CreatedAt" timestamp with time zone NOT NULL DEFAULT now()
);

DO $constraint$
BEGIN
  IF NOT EXISTS (
    SELECT 1 FROM pg_constraint
    WHERE conrelid = 'public."ApexRlsContextSigningKeys"'::regclass
      AND conname = 'CK_ApexRlsContextSigningKeys_SecretLength'
  ) THEN
    ALTER TABLE public."ApexRlsContextSigningKeys"
      ADD CONSTRAINT "CK_ApexRlsContextSigningKeys_SecretLength"
      CHECK (octet_length("Secret") >= 32);
  END IF;
END
$constraint$;

CREATE UNIQUE INDEX IF NOT EXISTS "UX_ApexRlsContextSigningKeys_Active"
  ON public."ApexRlsContextSigningKeys" ("IsActive") WHERE "IsActive";

CREATE TEMP TABLE apex_rls_key_stage (
  "KeyId" text PRIMARY KEY,
  "Secret" bytea NOT NULL,
  "IsActive" boolean NOT NULL
) ON COMMIT DROP;

COPY apex_rls_key_stage ("KeyId", "Secret", "IsActive")
FROM STDIN WITH (FORMAT csv);
SQL
  printf '"active-v1","\\x%s",true\n' "$key_hex"
  printf '\\.\n'
  cat <<'SQL'
UPDATE public."ApexRlsContextSigningKeys"
SET "IsActive" = false
WHERE "KeyId" <> 'active-v1';

INSERT INTO public."ApexRlsContextSigningKeys" ("KeyId", "Secret", "IsActive", "CreatedAt")
SELECT "KeyId", "Secret", "IsActive", now()
FROM apex_rls_key_stage
ON CONFLICT ("KeyId") DO UPDATE
SET "Secret" = EXCLUDED."Secret",
    "IsActive" = EXCLUDED."IsActive",
    "CreatedAt" = now();

REVOKE ALL ON TABLE public."ApexRlsContextSigningKeys" FROM apex_app, PUBLIC;
REVOKE ALL ON TABLE public."__EFMigrationsHistory" FROM apex_app, PUBLIC;

DO $postflight$
BEGIN
  IF (SELECT count(*) FROM public."ApexRlsContextSigningKeys"
      WHERE "IsActive" AND octet_length("Secret") >= 32) <> 1 THEN
    RAISE EXCEPTION 'exactly one active signing key of at least 32 bytes is required';
  END IF;

  IF has_table_privilege('apex_app', 'public."ApexRlsContextSigningKeys"', 'SELECT') THEN
    RAISE EXCEPTION 'apex_app must not read RLS signing material';
  END IF;

  IF has_table_privilege('apex_app', 'public."__EFMigrationsHistory"', 'SELECT')
     OR has_table_privilege('apex_app', 'public."__EFMigrationsHistory"', 'INSERT')
     OR has_table_privilege('apex_app', 'public."__EFMigrationsHistory"', 'UPDATE')
     OR has_table_privilege('apex_app', 'public."__EFMigrationsHistory"', 'DELETE') THEN
    RAISE EXCEPTION 'apex_app must not access EF migration history';
  END IF;

  IF EXISTS (
    SELECT 1 FROM pg_class c
    JOIN pg_namespace n ON n.oid = c.relnamespace
    WHERE n.nspname = 'public' AND c.relkind IN ('r','p')
      AND c.relname <> 'spatial_ref_sys' AND (c.relrowsecurity OR c.relforcerowsecurity)
  ) THEN
    RAISE EXCEPTION 'prerequisite staging must not enable or force RLS';
  END IF;
END
$postflight$;

COMMIT;
\echo '[rls-prerequisites] PASS: signing key staged; runtime control-plane access revoked; production RLS remains disabled.'
SQL
} | "${PSQL[@]}"
