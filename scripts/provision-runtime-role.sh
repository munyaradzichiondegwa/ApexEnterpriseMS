#!/usr/bin/env bash
# Idempotently provisions ApexERP's non-owner, non-superuser API database role.
# Creates apex_app only when absent; never resets an existing database password.
# Run after migrations and the RLS hardening script as the database owner.
set -eu
: "${PGHOST:?PGHOST is required}"
: "${PGUSER:?PGUSER must be the schema/database owner}"
: "${PGPASSWORD:?PGPASSWORD is required}"
: "${PGDATABASE:?PGDATABASE is required}"
: "${APEX_RLS_CONTEXT_HMAC_KEY:?APEX_RLS_CONTEXT_HMAC_KEY is required}"
[ "${#APEX_RLS_CONTEXT_HMAC_KEY}" -ge 32 ] || { echo "[runtime-role] FAIL: APEX_RLS_CONTEXT_HMAC_KEY must contain at least 32 characters" >&2; exit 1; }

ROLE_EXISTS="$(psql -v ON_ERROR_STOP=1 --tuples-only --no-align --dbname="$PGDATABASE" --command="SELECT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'apex_app')")"
if [ "$ROLE_EXISTS" != "t" ]; then
  : "${APEX_RUNTIME_PASSWORD:?APEX_RUNTIME_PASSWORD is required only when apex_app does not yet exist}"
  [ "${#APEX_RUNTIME_PASSWORD}" -ge 32 ] || { echo "[runtime-role] FAIL: initial APEX_RUNTIME_PASSWORD must contain at least 32 characters" >&2; exit 1; }
fi

psql -v ON_ERROR_STOP=1 \
  --set=runtime_password="${APEX_RUNTIME_PASSWORD:-}" \
  --set=rls_context_key="$APEX_RLS_CONTEXT_HMAC_KEY" \
  --set=db_name="$PGDATABASE" \
  --set=owner_name="$PGUSER" <<'SQL'
SELECT format(
  'CREATE ROLE apex_app LOGIN PASSWORD %L NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION',
  :'runtime_password')
WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'apex_app')
\gexec

GRANT CONNECT ON DATABASE :"db_name" TO apex_app;
GRANT USAGE ON SCHEMA public TO apex_app;
GRANT SELECT, INSERT, UPDATE, DELETE ON ALL TABLES IN SCHEMA public TO apex_app;
GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO apex_app;
GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA public TO apex_app;
ALTER DEFAULT PRIVILEGES FOR ROLE :"owner_name" IN SCHEMA public
  GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO apex_app;
ALTER DEFAULT PRIVILEGES FOR ROLE :"owner_name" IN SCHEMA public
  GRANT USAGE, SELECT ON SEQUENCES TO apex_app;
ALTER DEFAULT PRIVILEGES FOR ROLE :"owner_name" IN SCHEMA public
  GRANT EXECUTE ON FUNCTIONS TO apex_app;

-- Migration history is control-plane metadata. The runtime API never applies
-- migrations and must not inspect or mutate the EF history table, even when RLS
-- is temporarily disabled for a controlled schema operation.
REVOKE ALL ON TABLE public."__EFMigrationsHistory" FROM apex_app, PUBLIC;

-- The HMAC key is control-plane material. It is intentionally excluded from the
-- runtime role's otherwise broad table grants and is read only by the validator.
UPDATE public."ApexRlsContextSigningKeys"
SET "IsActive" = false
WHERE "KeyId" <> 'active-v1';

INSERT INTO public."ApexRlsContextSigningKeys" ("KeyId", "Secret", "IsActive", "CreatedAt")
VALUES ('active-v1', convert_to(:'rls_context_key', 'UTF8'), true, now())
ON CONFLICT ("KeyId") DO UPDATE
SET "Secret" = EXCLUDED."Secret",
    "IsActive" = true,
    "CreatedAt" = now();

REVOKE ALL ON TABLE public."ApexRlsContextSigningKeys" FROM apex_app, PUBLIC;

DO $runtime_guard$
BEGIN
  IF EXISTS (
    SELECT 1 FROM pg_roles
    WHERE rolname = 'apex_app'
      AND (rolsuper OR rolbypassrls OR rolcreatedb OR rolcreaterole)
  ) THEN
    RAISE EXCEPTION 'apex_app must remain non-superuser, NOBYPASSRLS, NOCREATEDB and NOCREATEROLE';
  END IF;

  IF has_table_privilege('apex_app', 'public."ApexRlsContextSigningKeys"', 'SELECT') THEN
    RAISE EXCEPTION 'apex_app must not be able to read the RLS context signing key';
  END IF;

  IF has_table_privilege('apex_app', 'public."__EFMigrationsHistory"', 'SELECT')
     OR has_table_privilege('apex_app', 'public."__EFMigrationsHistory"', 'INSERT')
     OR has_table_privilege('apex_app', 'public."__EFMigrationsHistory"', 'UPDATE')
     OR has_table_privilege('apex_app', 'public."__EFMigrationsHistory"', 'DELETE') THEN
    RAISE EXCEPTION 'apex_app must not access EF migration history';
  END IF;

  IF (SELECT count(*) FROM public."ApexRlsContextSigningKeys" WHERE "IsActive") <> 1 THEN
    RAISE EXCEPTION 'exactly one active RLS context signing key is required';
  END IF;
END $runtime_guard$;
SQL

echo "[runtime-role] PASS: apex_app remains non-owner, non-superuser and NOBYPASSRLS; existing password was not changed; RLS context key is seeded and unreadable by the runtime role."
