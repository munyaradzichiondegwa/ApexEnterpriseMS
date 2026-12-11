-- Removes every RLS object installed by 002_row_level_security.sql.
-- Run only with the database-owner role and only after the API has been redeployed
-- with Security:RowLevelSecurity:Enabled=false. This is a full rollback, not a
-- selective policy edit: all public-table policies created by that script are removed.

BEGIN;

DO $apex$
DECLARE
    p record;
    t record;
BEGIN
    FOR p IN
        SELECT schemaname, tablename, policyname
        FROM pg_policies
        WHERE schemaname = current_schema()
          AND policyname IN (
              'apex_tenant_isolation',
              'apex_user_membership_access',
              'apex_global_read_only'
          )
    LOOP
        EXECUTE format(
            'DROP POLICY IF EXISTS %I ON %I.%I',
            p.policyname, p.schemaname, p.tablename
        );
    END LOOP;

    -- Include child tables, global reference tables, the migration-history table
    -- and the signing-key table; many have neither CompanyId nor TenantId.
    FOR t IN
        SELECT n.nspname, c.relname
        FROM pg_class c
        JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE n.nspname = current_schema()
          AND c.relkind IN ('r', 'p')
          AND (c.relrowsecurity OR c.relforcerowsecurity)
    LOOP
        EXECUTE format('ALTER TABLE %I.%I NO FORCE ROW LEVEL SECURITY', t.nspname, t.relname);
        EXECUTE format('ALTER TABLE %I.%I DISABLE ROW LEVEL SECURITY', t.nspname, t.relname);
    END LOOP;
END
$apex$;

DROP FUNCTION IF EXISTS public.apex_rls_allowed(uuid);
DROP FUNCTION IF EXISTS public.apex_rls_bypass_allowed();
DROP FUNCTION IF EXISTS public.apex_rls_context_valid();
DROP TABLE IF EXISTS public."ApexRlsContextSigningKeys";

COMMIT;
