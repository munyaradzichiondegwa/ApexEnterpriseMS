#!/usr/bin/env bash
# Idempotently provisions ApexERP's non-owner, non-superuser API database role.
# Run after migrations as the database owner on every deployment.
set -euo pipefail
: "${PGHOST:?PGHOST is required}"
: "${PGUSER:?PGUSER must be the schema/database owner}"
: "${PGPASSWORD:?PGPASSWORD is required}"
: "${PGDATABASE:?PGDATABASE is required}"
: "${APEX_RUNTIME_PASSWORD:?APEX_RUNTIME_PASSWORD is required}"
[[ "${#APEX_RUNTIME_PASSWORD}" -ge 32 ]] || { echo "[runtime-role] FAIL: APEX_RUNTIME_PASSWORD must contain at least 32 characters" >&2; exit 1; }

psql -v ON_ERROR_STOP=1 --set=runtime_password="$APEX_RUNTIME_PASSWORD" --set=db_name="$PGDATABASE" --set=owner_name="$PGUSER" <<'SQL'
SELECT format(
  'CREATE ROLE apex_app LOGIN PASSWORD %L NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION',
  :'runtime_password')
WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'apex_app')
\gexec

SELECT format(
  'ALTER ROLE apex_app LOGIN PASSWORD %L NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION',
  :'runtime_password')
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

DO $runtime_guard$
BEGIN
  IF EXISTS (
    SELECT 1 FROM pg_roles
    WHERE rolname = 'apex_app'
      AND (rolsuper OR rolbypassrls OR rolcreatedb OR rolcreaterole)
  ) THEN
    RAISE EXCEPTION 'apex_app must remain non-superuser, NOBYPASSRLS, NOCREATEDB and NOCREATEROLE';
  END IF;
END $runtime_guard$;
SQL

echo "[runtime-role] PASS: apex_app provisioned as a non-owner, non-superuser, NOBYPASSRLS runtime role."
