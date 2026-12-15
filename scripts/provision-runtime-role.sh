#!/usr/bin/env bash
# Idempotently provisions ApexERP's non-owner, non-superuser API database role.
# Creates apex_app only when absent; never resets an existing database password.
# Run after migrations and the RLS hardening script as the database owner.
set -eu
: "${APEX_RLS_CONTEXT_HMAC_KEY:?APEX_RLS_CONTEXT_HMAC_KEY is required}"
[ "${#APEX_RLS_CONTEXT_HMAC_KEY}" -ge 32 ] || { echo "[runtime-role] FAIL: APEX_RLS_CONTEXT_HMAC_KEY must contain at least 32 characters" >&2; exit 1; }

if [ -n "${NEON_DIRECT_DATABASE_URL:-}" ]; then
  : "${PRODUCTION_MIGRATION_CONFIRMATION:?Explicit production confirmation is required}"
  [ "$PRODUCTION_MIGRATION_CONFIRMATION" = "APPLY_APEXERP_PRODUCTION_MIGRATIONS" ] || { echo "[runtime-role] FAIL: production confirmation mismatch" >&2; exit 1; }
  case "$NEON_DIRECT_DATABASE_URL" in *neon.tech*) ;; *) echo "[runtime-role] FAIL: direct Neon hostname required" >&2; exit 1 ;; esac
  case "$NEON_DIRECT_DATABASE_URL" in *-pooler*) echo "[runtime-role] FAIL: pooled Neon endpoint is not permitted" >&2; exit 1 ;; esac
  case "$NEON_DIRECT_DATABASE_URL" in *sslmode=require*|*ssl=true*) ;; *) echo "[runtime-role] FAIL: TLS is required" >&2; exit 1 ;; esac
  actual_target="$(psql "$NEON_DIRECT_DATABASE_URL" -v ON_ERROR_STOP=1 --tuples-only --no-align --command "SELECT current_database() || '|' || current_user || '|' || current_setting('neon.project_id', true) || '|' || current_setting('neon.branch_id', true)")"
  expected_target="neondb|neondb_owner|crimson-lab-38309546|br-broad-butterfly-adcwvczy"
  [ "$actual_target" = "$expected_target" ] || { echo "[runtime-role] FAIL: direct Neon target does not match the approved ApexERP production branch" >&2; exit 1; }
  DB_NAME="neondb"
  OWNER_NAME="neondb_owner"
  PSQL=(psql "$NEON_DIRECT_DATABASE_URL" -v ON_ERROR_STOP=1)
else
  : "${PGHOST:?PGHOST is required}"
  : "${PGUSER:?PGUSER must be the schema/database owner}"
  : "${PGPASSWORD:?PGPASSWORD is required}"
  : "${PGDATABASE:?PGDATABASE is required}"
  DB_NAME="$PGDATABASE"
  OWNER_NAME="$PGUSER"
  PSQL=(psql -v ON_ERROR_STOP=1 --dbname="$PGDATABASE")
fi

ROLE_EXISTS="$("${PSQL[@]}" --tuples-only --no-align --command="SELECT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'apex_app')")"
if [ "$ROLE_EXISTS" != "t" ]; then
  : "${APEX_RUNTIME_PASSWORD:?APEX_RUNTIME_PASSWORD is required only when apex_app does not yet exist}"
  [ "${#APEX_RUNTIME_PASSWORD}" -ge 32 ] || { echo "[runtime-role] FAIL: initial APEX_RUNTIME_PASSWORD must contain at least 32 characters" >&2; exit 1; }
fi

"${PSQL[@]}" \
  --set=runtime_password="${APEX_RUNTIME_PASSWORD:-}" \
  --set=rls_context_key="$APEX_RLS_CONTEXT_HMAC_KEY" \
  --set=db_name="$DB_NAME" \
  --set=owner_name="$OWNER_NAME" <<'SQL'
SELECT format(
  'CREATE ROLE apex_app LOGIN PASSWORD %L NOSUPERUSER NOBYPASSRLS NOCREATEDB NOCREATEROLE NOREPLICATION',
  :'runtime_password')
WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'apex_app')
\gexec

GRANT CONNECT ON DATABASE :"db_name" TO apex_app;
-- The API must authenticate directly as apex_app; it must not rely on the owner's
-- ability to SET ROLE, because RESET ROLE could restore the privileged session identity.
-- Keep this explicit membership only for controlled owner-side verification/maintenance.
-- PostgreSQL 16 requires the SET option; inheritance and ADMIN remain disabled.
GRANT apex_app TO :"owner_name" WITH ADMIN FALSE, INHERIT FALSE, SET TRUE;
GRANT USAGE ON SCHEMA public TO apex_app;
-- Grant application CRUD only on application-owned tables. PostGIS spatial_ref_sys
-- is a Neon-managed global catalogue and must remain read-only to the API role.
DO $runtime_table_grants$
DECLARE
  table_row record;
  spatial_ref_owner text;
BEGIN
  FOR table_row IN
    SELECT schemaname, tablename
    FROM pg_tables
    WHERE schemaname = 'public'
      AND tablename <> 'spatial_ref_sys'
  LOOP
    EXECUTE format(
      'GRANT SELECT, INSERT, UPDATE, DELETE ON TABLE %I.%I TO apex_app',
      table_row.schemaname, table_row.tablename);
  END LOOP;

  IF to_regclass('public.spatial_ref_sys') IS NOT NULL THEN
    SELECT pg_get_userbyid(relowner) INTO spatial_ref_owner
    FROM pg_class WHERE oid = 'public.spatial_ref_sys'::regclass;

    IF has_table_privilege('apex_app', 'public.spatial_ref_sys', 'INSERT')
       OR has_table_privilege('apex_app', 'public.spatial_ref_sys', 'UPDATE')
       OR has_table_privilege('apex_app', 'public.spatial_ref_sys', 'DELETE')
       OR has_table_privilege('apex_app', 'public.spatial_ref_sys', 'TRUNCATE') THEN
      IF spatial_ref_owner = current_user OR pg_has_role(current_user, spatial_ref_owner, 'MEMBER') THEN
        EXECUTE 'REVOKE INSERT, UPDATE, DELETE, TRUNCATE, REFERENCES, TRIGGER ON TABLE public.spatial_ref_sys FROM apex_app';
      ELSE
        RAISE EXCEPTION 'Cannot revoke write access to Neon-managed spatial_ref_sys; provision apex_app as read-only before enabling RLS.';
      END IF;
    END IF;

    IF NOT has_table_privilege('apex_app', 'public.spatial_ref_sys', 'SELECT') THEN
      IF spatial_ref_owner = current_user OR pg_has_role(current_user, spatial_ref_owner, 'MEMBER') THEN
        EXECUTE 'GRANT SELECT ON TABLE public.spatial_ref_sys TO apex_app';
      ELSE
        RAISE EXCEPTION 'Cannot grant read access to Neon-managed spatial_ref_sys; provision apex_app with SELECT before enabling RLS.';
      END IF;
    END IF;
  END IF;
END
$runtime_table_grants$;
GRANT USAGE, SELECT ON ALL SEQUENCES IN SCHEMA public TO apex_app;
GRANT EXECUTE ON ALL FUNCTIONS IN SCHEMA public TO apex_app;
ALTER DEFAULT PRIVILEGES FOR ROLE :"owner_name" IN SCHEMA public
  GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO apex_app;
ALTER DEFAULT PRIVILEGES FOR ROLE :"owner_name" IN SCHEMA public
  GRANT USAGE, SELECT ON SEQUENCES TO apex_app;
ALTER DEFAULT PRIVILEGES FOR ROLE :"owner_name" IN SCHEMA public
  GRANT EXECUTE ON FUNCTIONS TO apex_app;

-- Neon Auth/Data API are not part of ApexERP's application authentication path.
-- Retire their legacy authenticated-role grants, including defaults, so the
-- disabled integration cannot retain or regain direct access to ERP tables.
DO $authenticated_role_cleanup$
DECLARE
  object_row record;
  function_row record;
BEGIN
  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'authenticated') THEN
    -- Revoke only explicit grants made by this owner (or on objects it owns).
    -- Neon-managed relations such as spatial_ref_sys can have a different owner.
    FOR object_row IN
      SELECT DISTINCT n.nspname, c.relname, c.relkind
      FROM pg_class c
      JOIN pg_namespace n ON n.oid = c.relnamespace
      CROSS JOIN LATERAL aclexplode(COALESCE(
        c.relacl,
        acldefault(CASE WHEN c.relkind = 'S' THEN 'S'::"char" ELSE 'r'::"char" END, c.relowner)
      )) a
      WHERE n.nspname = 'public'
        AND c.relkind IN ('r', 'p', 'v', 'm', 'f', 'S')
        AND a.grantee = (SELECT oid FROM pg_roles WHERE rolname = 'authenticated')
        AND (
          a.grantor = (SELECT oid FROM pg_roles WHERE rolname = current_user)
          OR c.relowner = (SELECT oid FROM pg_roles WHERE rolname = current_user)
        )
    LOOP
      IF object_row.relkind = 'S' THEN
        EXECUTE format('REVOKE ALL PRIVILEGES ON SEQUENCE %I.%I FROM authenticated', object_row.nspname, object_row.relname);
      ELSE
        EXECUTE format('REVOKE ALL PRIVILEGES ON TABLE %I.%I FROM authenticated', object_row.nspname, object_row.relname);
      END IF;
    END LOOP;

    FOR function_row IN
      SELECT DISTINCT n.nspname, p.proname, pg_get_function_identity_arguments(p.oid) AS identity_arguments
      FROM pg_proc p
      JOIN pg_namespace n ON n.oid = p.pronamespace
      CROSS JOIN LATERAL aclexplode(COALESCE(p.proacl, acldefault('f', p.proowner))) a
      WHERE n.nspname = 'public'
        AND a.grantee = (SELECT oid FROM pg_roles WHERE rolname = 'authenticated')
        AND (
          a.grantor = (SELECT oid FROM pg_roles WHERE rolname = current_user)
          OR p.proowner = (SELECT oid FROM pg_roles WHERE rolname = current_user)
        )
    LOOP
      EXECUTE format(
        'REVOKE ALL PRIVILEGES ON FUNCTION %I.%I(%s) FROM authenticated',
        function_row.nspname, function_row.proname, function_row.identity_arguments
      );
    END LOOP;

    EXECUTE format('ALTER DEFAULT PRIVILEGES FOR ROLE %I IN SCHEMA public REVOKE ALL ON TABLES FROM authenticated', current_user);
    EXECUTE format('ALTER DEFAULT PRIVILEGES FOR ROLE %I IN SCHEMA public REVOKE ALL ON SEQUENCES FROM authenticated', current_user);
    EXECUTE format('ALTER DEFAULT PRIVILEGES FOR ROLE %I IN SCHEMA public REVOKE ALL ON FUNCTIONS FROM authenticated', current_user);
  END IF;
END
$authenticated_role_cleanup$;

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
  IF NOT pg_has_role(current_user, 'apex_app', 'SET') THEN
    RAISE EXCEPTION 'The database connection role must be able to SET ROLE apex_app';
  END IF;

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

  IF to_regclass('public.spatial_ref_sys') IS NOT NULL AND (
       has_table_privilege('apex_app', 'public.spatial_ref_sys', 'INSERT')
       OR has_table_privilege('apex_app', 'public.spatial_ref_sys', 'UPDATE')
       OR has_table_privilege('apex_app', 'public.spatial_ref_sys', 'DELETE')
       OR has_table_privilege('apex_app', 'public.spatial_ref_sys', 'TRUNCATE')
  ) THEN
    RAISE EXCEPTION 'apex_app must have read-only access to the managed PostGIS spatial_ref_sys catalogue';
  END IF;

  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'authenticated') AND EXISTS (
    SELECT 1
    FROM pg_class c
    JOIN pg_namespace n ON n.oid = c.relnamespace
    CROSS JOIN LATERAL aclexplode(COALESCE(c.relacl, acldefault('r', c.relowner))) a
    WHERE n.nspname = 'public'
      AND c.relkind IN ('r', 'p', 'v', 'm', 'f')
      AND a.grantee = (SELECT oid FROM pg_roles WHERE rolname = 'authenticated')
      AND a.privilege_type IN ('SELECT', 'INSERT', 'UPDATE', 'DELETE', 'TRUNCATE', 'REFERENCES', 'TRIGGER')
  ) THEN
    RAISE EXCEPTION 'the retired authenticated role must not retain direct application-table grants';
  END IF;

  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'authenticated') AND EXISTS (
    SELECT 1
    FROM pg_class c
    JOIN pg_namespace n ON n.oid = c.relnamespace
    CROSS JOIN LATERAL aclexplode(COALESCE(c.relacl, acldefault('S', c.relowner))) a
    WHERE n.nspname = 'public'
      AND c.relkind = 'S'
      AND a.grantee = (SELECT oid FROM pg_roles WHERE rolname = 'authenticated')
      AND a.privilege_type IN ('USAGE', 'SELECT', 'UPDATE')
  ) THEN
    RAISE EXCEPTION 'the retired authenticated role must not retain direct sequence grants';
  END IF;

  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'authenticated') AND EXISTS (
    SELECT 1
    FROM pg_proc p
    JOIN pg_namespace n ON n.oid = p.pronamespace
    CROSS JOIN LATERAL aclexplode(COALESCE(p.proacl, acldefault('f', p.proowner))) a
    WHERE n.nspname = 'public'
      AND a.grantee = (SELECT oid FROM pg_roles WHERE rolname = 'authenticated')
      AND a.privilege_type = 'EXECUTE'
  ) THEN
    RAISE EXCEPTION 'the retired authenticated role must not retain explicit function grants';
  END IF;

  IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'authenticated') AND EXISTS (
    SELECT 1
    FROM pg_default_acl d
    CROSS JOIN LATERAL aclexplode(d.defaclacl) a
    WHERE d.defaclrole = (SELECT oid FROM pg_roles WHERE rolname = current_user)
      AND d.defaclnamespace = 'public'::regnamespace
      AND a.grantee = (SELECT oid FROM pg_roles WHERE rolname = 'authenticated')
  ) THEN
    RAISE EXCEPTION 'the retired authenticated role must not receive future public-schema default privileges';
  END IF;

  IF (SELECT count(*) FROM public."ApexRlsContextSigningKeys" WHERE "IsActive") <> 1 THEN
    RAISE EXCEPTION 'exactly one active RLS context signing key is required';
  END IF;
END $runtime_guard$;
SQL

echo "[runtime-role] PASS: apex_app remains non-owner, non-superuser and NOBYPASSRLS; existing password was not changed; RLS context key is seeded and unreadable by the runtime role."
