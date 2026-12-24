-- ApexERP PostgreSQL row-level security (APEXERP spec 10.3). OPT-IN.
-- Apply the tenant identity migration and complete the approved legacy tenant backfill before enabling this policy.
-- The API stamps tenant/company/user context and an HMAC signature on each connection.
-- Raw custom-GUC values are not trusted: every policy validates the signature before using them.
-- System access is available only inside an explicit SystemAccessScope or CrossTenantScope.
-- The API database role must not be a superuser and must not have BYPASSRLS.
--
-- Company rows are visible to the current tenant. Company-owned rows are visible only when
-- CompanyId is the selected company AND that company belongs to the current tenant.
-- CustomerOrganisations are visible only to their own tenant.
--
-- FORCE ROW LEVEL SECURITY applies policies to table owners as well. Superusers and roles with
-- BYPASSRLS remain exempt; use a separate elevated role for backups and controlled administration.

BEGIN;

CREATE EXTENSION IF NOT EXISTS pgcrypto;

-- The signing key is readable only by the database owner and the SECURITY DEFINER
-- validation function. The runtime role must never receive SELECT on this table.
CREATE TABLE IF NOT EXISTS public."ApexRlsContextSigningKeys" (
    "KeyId" text PRIMARY KEY,
    "Secret" bytea NOT NULL,
    "IsActive" boolean NOT NULL DEFAULT false,
    "CreatedAt" timestamp with time zone NOT NULL DEFAULT now()
);
CREATE UNIQUE INDEX IF NOT EXISTS "UX_ApexRlsContextSigningKeys_Active"
    ON public."ApexRlsContextSigningKeys" ("IsActive") WHERE "IsActive";
REVOKE ALL ON TABLE public."ApexRlsContextSigningKeys" FROM PUBLIC;

-- Reject weak or stale signing material before enabling any policy.
DO $apex$
BEGIN
    IF EXISTS (
        SELECT 1 FROM public."ApexRlsContextSigningKeys"
        WHERE octet_length("Secret") < 32
    ) THEN
        RAISE EXCEPTION 'RLS signing keys must contain at least 32 bytes; rotate the key before enabling RLS.';
    END IF;

    IF NOT EXISTS (
        SELECT 1 FROM pg_constraint
        WHERE conrelid = 'public."ApexRlsContextSigningKeys"'::regclass
          AND conname = 'CK_ApexRlsContextSigningKeys_SecretLength'
    ) THEN
        EXECUTE 'ALTER TABLE public."ApexRlsContextSigningKeys" ADD CONSTRAINT "CK_ApexRlsContextSigningKeys_SecretLength" CHECK (octet_length("Secret") >= 32)';
    END IF;
END
$apex$;

-- A runtime session can set custom GUCs, but cannot forge this HMAC. The signed
-- payload binds tenant, company, user, bypass state and expiry as one indivisible context.
CREATE OR REPLACE FUNCTION public.apex_rls_context_valid() RETURNS boolean
LANGUAGE plpgsql STABLE SECURITY DEFINER
SET search_path = pg_catalog, public AS $$
DECLARE
    tenant_value text := COALESCE(current_setting('app.tenant_id', true), '');
    company_value text := COALESCE(current_setting('app.company_id', true), '');
    user_value text := COALESCE(current_setting('app.user_id', true), '');
    bypass_value text := CASE WHEN COALESCE(current_setting('app.rls_bypass', true), 'off') = 'on' THEN 'on' ELSE 'off' END;
    expires_value text := COALESCE(current_setting('app.context_expires_at', true), '');
    supplied_signature text := COALESCE(current_setting('app.context_signature', true), '');
    signing_key bytea;
    payload text;
BEGIN
    IF supplied_signature = '' OR expires_value !~ '^[0-9]{1,12}$' THEN
        RETURN false;
    END IF;
    IF expires_value::bigint <= floor(extract(epoch FROM statement_timestamp()))::bigint THEN
        RETURN false;
    END IF;
    SELECT "Secret" INTO signing_key
    FROM public."ApexRlsContextSigningKeys"
    WHERE "IsActive"
    ORDER BY "CreatedAt" DESC
    LIMIT 1;
    IF signing_key IS NULL OR octet_length(signing_key) < 32 THEN
        RETURN false;
    END IF;
    payload := concat_ws('|', 'v1', tenant_value, company_value, user_value, bypass_value, expires_value);
    RETURN lower(supplied_signature) =
        encode(public.hmac(convert_to(payload, 'UTF8'), signing_key, 'sha256'), 'hex');
EXCEPTION WHEN OTHERS THEN
    RETURN false;
END;
$$;

CREATE OR REPLACE FUNCTION public.apex_rls_bypass_allowed() RETURNS boolean
LANGUAGE sql STABLE AS $$
    SELECT public.apex_rls_context_valid()
       AND COALESCE(current_setting('app.rls_bypass', true), 'off') = 'on'
$$;

CREATE OR REPLACE FUNCTION public.apex_rls_allowed(row_company uuid) RETURNS boolean
LANGUAGE sql STABLE AS $$
    SELECT public.apex_rls_context_valid()
        AND (
            public.apex_rls_bypass_allowed()
            OR (
                row_company IS NOT NULL
                AND row_company = nullif(current_setting('app.company_id', true), '')::uuid
                AND EXISTS (
                    SELECT 1
                    FROM "Companies" c
                    WHERE c."Id" = row_company
                      AND c."TenantId" = nullif(current_setting('app.tenant_id', true), '')::uuid
                )
            )
        )
$$;

-- These helpers participate in RLS policy evaluation. They are explicitly granted
-- to the dedicated runtime role below; PUBLIC must not receive an execution path
-- to the SECURITY DEFINER key-validation function or its policy helpers.
REVOKE ALL ON FUNCTION public.apex_rls_context_valid() FROM PUBLIC;
REVOKE ALL ON FUNCTION public.apex_rls_bypass_allowed() FROM PUBLIC;
REVOKE ALL ON FUNCTION public.apex_rls_allowed(uuid) FROM PUBLIC;

-- Tenant-level tables need direct policies. Companies must not call apex_rls_allowed here:
-- that function reads Companies, which would create an RLS policy recursion.
ALTER TABLE "Companies" ENABLE ROW LEVEL SECURITY;
ALTER TABLE "Companies" FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS apex_tenant_isolation ON "Companies";
CREATE POLICY apex_tenant_isolation ON "Companies"
    USING (
        public.apex_rls_bypass_allowed()
        OR (
            public.apex_rls_context_valid()
            AND "TenantId" IS NOT NULL
            AND "TenantId" = nullif(current_setting('app.tenant_id', true), '')::uuid
        )
    )
    WITH CHECK (
        public.apex_rls_bypass_allowed()
        OR (
            public.apex_rls_context_valid()
            AND "TenantId" IS NOT NULL
            AND "TenantId" = nullif(current_setting('app.tenant_id', true), '')::uuid
        )
    );

ALTER TABLE "CustomerOrganisations" ENABLE ROW LEVEL SECURITY;
ALTER TABLE "CustomerOrganisations" FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS apex_tenant_isolation ON "CustomerOrganisations";
CREATE POLICY apex_tenant_isolation ON "CustomerOrganisations"
    USING (
        public.apex_rls_bypass_allowed()
        OR (public.apex_rls_context_valid() AND "Id" = nullif(current_setting('app.tenant_id', true), '')::uuid)
    )
    WITH CHECK (
        public.apex_rls_bypass_allowed()
        OR (public.apex_rls_context_valid() AND "Id" = nullif(current_setting('app.tenant_id', true), '')::uuid)
    );

-- Every company-owned table receives the same company + tenant check.
DO $$
DECLARE t record;
BEGIN
    FOR t IN
        SELECT c.table_schema, c.table_name
        FROM information_schema.columns c
        JOIN information_schema.tables tb
          ON tb.table_schema = c.table_schema
         AND tb.table_name = c.table_name
         AND tb.table_type = 'BASE TABLE'
        WHERE c.column_name = 'CompanyId'
          AND c.table_schema = current_schema()
          AND c.data_type = 'uuid'
          AND c.table_name <> 'Users'
    LOOP
        EXECUTE format('ALTER TABLE %I.%I ENABLE ROW LEVEL SECURITY', t.table_schema, t.table_name);
        EXECUTE format('ALTER TABLE %I.%I FORCE ROW LEVEL SECURITY', t.table_schema, t.table_name);
        EXECUTE format('DROP POLICY IF EXISTS apex_tenant_isolation ON %I.%I', t.table_schema, t.table_name);
        IF EXISTS (
            SELECT 1 FROM information_schema.columns
            WHERE table_schema = t.table_schema AND table_name = t.table_name
              AND column_name = 'TenantId' AND data_type = 'uuid'
        ) THEN
            EXECUTE format(
                'CREATE POLICY apex_tenant_isolation ON %I.%I USING (public.apex_rls_bypass_allowed() OR (apex_rls_allowed("CompanyId") AND "TenantId" = nullif(current_setting(''app.tenant_id'', true), '''')::uuid)) WITH CHECK (public.apex_rls_bypass_allowed() OR (apex_rls_allowed("CompanyId") AND "TenantId" = nullif(current_setting(''app.tenant_id'', true), '''')::uuid))',
                t.table_schema, t.table_name);
        ELSE
            EXECUTE format(
                'CREATE POLICY apex_tenant_isolation ON %I.%I USING (apex_rls_allowed("CompanyId")) WITH CHECK (apex_rls_allowed("CompanyId"))',
                t.table_schema, t.table_name);
        END IF;
    END LOOP;
END $$;

-- Tenant-level records without a CompanyId are scoped directly to the signed tenant.
-- Global catalogues (plans, jurisdictions and deployment profiles) remain readable by design.
DO $$
DECLARE t record;
BEGIN
    FOR t IN
        SELECT c.table_schema, c.table_name
        FROM information_schema.columns c
        JOIN information_schema.tables tb
          ON tb.table_schema = c.table_schema
         AND tb.table_name = c.table_name
         AND tb.table_type = 'BASE TABLE'
        WHERE c.column_name = 'TenantId'
          AND c.table_schema = current_schema()
          AND c.data_type = 'uuid'
          AND c.table_name <> 'Companies'
          AND NOT EXISTS (
              SELECT 1 FROM information_schema.columns cc
              WHERE cc.table_schema = c.table_schema AND cc.table_name = c.table_name
                AND cc.column_name = 'CompanyId' AND cc.data_type = 'uuid'
          )
    LOOP
        EXECUTE format('ALTER TABLE %I.%I ENABLE ROW LEVEL SECURITY', t.table_schema, t.table_name);
        EXECUTE format('ALTER TABLE %I.%I FORCE ROW LEVEL SECURITY', t.table_schema, t.table_name);
        EXECUTE format('DROP POLICY IF EXISTS apex_tenant_isolation ON %I.%I', t.table_schema, t.table_name);
        EXECUTE format(
            'CREATE POLICY apex_tenant_isolation ON %I.%I USING (public.apex_rls_bypass_allowed() OR (public.apex_rls_context_valid() AND "TenantId" = nullif(current_setting(''app.tenant_id'', true), '''')::uuid)) WITH CHECK (public.apex_rls_bypass_allowed() OR (public.apex_rls_context_valid() AND "TenantId" = nullif(current_setting(''app.tenant_id'', true), '''')::uuid))',
            t.table_schema, t.table_name);
    END LOOP;
END $$;


-- A user identity remains anchored to its home company, but may be read in another
-- company only when the signed-in user has an active membership there. The app.user_id
-- value is stamped from the validated JWT by TenantSession; it is never accepted from a request.
ALTER TABLE "Users" ENABLE ROW LEVEL SECURITY;
ALTER TABLE "Users" FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS apex_tenant_isolation ON "Users";
DROP POLICY IF EXISTS apex_user_membership_access ON "Users";
CREATE POLICY apex_user_membership_access ON "Users"
    USING (
        public.apex_rls_bypass_allowed()
        OR apex_rls_allowed("CompanyId")
        OR EXISTS (
            SELECT 1 FROM "CompanyMemberships" m
            WHERE m."UserId" = "Users"."Id"
              AND public.apex_rls_context_valid()
              AND m."UserId" = nullif(current_setting('app.user_id', true), '')::uuid
              AND m."CompanyId" = nullif(current_setting('app.company_id', true), '')::uuid
              AND m."IsActive" = true
              AND (m."ValidFrom" IS NULL OR m."ValidFrom" <= now())
              AND (m."ValidTo" IS NULL OR m."ValidTo" > now())
        )
    )
    WITH CHECK (
        public.apex_rls_bypass_allowed()
        OR apex_rls_allowed("CompanyId")
    );

-- Child tables without a direct CompanyId inherit visibility from their required
-- parent. EF navigation filters alone do not protect direct SQL/table access.
DO $apex$
DECLARE r record;
BEGIN
    FOR r IN
        SELECT * FROM (VALUES
            ('ApInvoiceLines','ApInvoices','ApInvoiceId'),
            ('ApPaymentAllocations','ApPayments','ApPaymentId'),
            ('ApPaymentRunItems','ApPaymentRuns','ApPaymentRunId'),
            ('ApprovalChainTiers','ApprovalChains','ApprovalChainId'),
            ('ArInvoiceLines','ArInvoices','ArInvoiceId'),
            ('ArReceiptAllocations','ArReceipts','ArReceiptId'),
            ('AssetVerificationScans','AssetVerificationBatches','AssetVerificationBatchId'),
            ('BomLines','BomHeaders','BomHeaderId'),
            ('GoodsReceiptLines','GoodsReceipts','GoodsReceiptId'),
            ('GrantBudgetLines','Grants','GrantId'),
            ('JournalLines','JournalEntries','JournalEntryId'),
            ('PayrollLines','PayrollRuns','PayrollRunId'),
            ('PerformanceObligations','RevenueContracts','RevenueContractId'),
            ('PrepaymentScheduleLines','PrepaymentSchedules','PrepaymentScheduleId'),
            ('PurchaseOrderLines','PurchaseOrders','PurchaseOrderId'),
            ('RevenueScheduleLines','PerformanceObligations','PerformanceObligationId'),
            ('SalesOrderLines','SalesOrders','SalesOrderId'),
            ('DeliveryNotes','SalesOrders','SalesOrderId'),
            ('DeliveryNoteLines','DeliveryNotes','DeliveryNoteId'),
            ('SubAwardDisbursements','SubAwards','SubAwardId'),
            ('WorkflowApprovals','WorkflowRequests','WorkflowRequestId')
        ) AS x(child_table,parent_table,parent_key)
    LOOP
        EXECUTE format('ALTER TABLE %I ENABLE ROW LEVEL SECURITY', r.child_table);
        EXECUTE format('ALTER TABLE %I FORCE ROW LEVEL SECURITY', r.child_table);
        EXECUTE format('DROP POLICY IF EXISTS apex_tenant_isolation ON %I', r.child_table);

        -- WorkflowApprovals is company-owned after its scope migration. It must
        -- satisfy both its own company/tenant policy and the parent request's
        -- company scope; parent-only visibility would expose mismatched child
        -- CompanyId values through direct SQL.
        IF EXISTS (
            SELECT 1 FROM information_schema.columns
            WHERE table_schema = current_schema()
              AND table_name = r.child_table
              AND column_name = 'CompanyId'
              AND data_type = 'uuid'
        ) THEN
            EXECUTE format(
                'CREATE POLICY apex_tenant_isolation ON %I USING (public.apex_rls_bypass_allowed() OR (apex_rls_allowed("CompanyId") AND EXISTS (SELECT 1 FROM %I p WHERE p."Id" = %I.%I AND p."CompanyId" = %I."CompanyId"))) WITH CHECK (apex_rls_allowed("CompanyId") AND EXISTS (SELECT 1 FROM %I p WHERE p."Id" = %I.%I AND p."CompanyId" = %I."CompanyId")) ',
                r.child_table, r.parent_table, r.child_table, r.parent_key, r.child_table,
                r.parent_table, r.child_table, r.parent_key, r.child_table);
        ELSE
            EXECUTE format(
                'CREATE POLICY apex_tenant_isolation ON %I USING (public.apex_rls_bypass_allowed() OR EXISTS (SELECT 1 FROM %I p WHERE p."Id" = %I)) WITH CHECK (EXISTS (SELECT 1 FROM %I p WHERE p."Id" = %I))',
                r.child_table, r.parent_table, r.parent_key,
                r.parent_table, r.parent_key);
        END IF;
    END LOOP;
END $apex$;

-- Platform reference catalogues are readable by tenant applications but are
-- writable only by the separately controlled platform/database owner.
DO $apex$
DECLARE table_name text;
BEGIN
    FOREACH table_name IN ARRAY ARRAY['DeploymentProfiles','JurisdictionProfiles','SubscriptionPlans']
    LOOP
        IF to_regclass(format('public.%I', table_name)) IS NOT NULL THEN
            EXECUTE format('ALTER TABLE %I ENABLE ROW LEVEL SECURITY', table_name);
            EXECUTE format('ALTER TABLE %I FORCE ROW LEVEL SECURITY', table_name);
            EXECUTE format('DROP POLICY IF EXISTS apex_global_read_only ON %I', table_name);
            EXECUTE format('CREATE POLICY apex_global_read_only ON %I FOR SELECT USING (true)', table_name);
        END IF;
    END LOOP;
END $apex$;

-- Neon owns PostGIS spatial_ref_sys through its managed cloud_admin role, so the
-- application/database owner cannot alter that extension-owned relation or force RLS.
-- It is a global coordinate-system catalogue, not tenant data. Keep it globally
-- readable but strictly read-only to the API role, and validate that ACL invariant.
DO $apex$
DECLARE runtime_role text := 'apex_app';
BEGIN
    IF to_regclass('public.spatial_ref_sys') IS NOT NULL
       AND EXISTS (SELECT 1 FROM pg_roles WHERE rolname = runtime_role) THEN
        IF NOT has_table_privilege(runtime_role, 'public.spatial_ref_sys', 'SELECT') THEN
            RAISE EXCEPTION 'The runtime role must be able to read the PostGIS spatial reference catalogue.';
        END IF;
        IF has_table_privilege(runtime_role, 'public.spatial_ref_sys', 'INSERT')
           OR has_table_privilege(runtime_role, 'public.spatial_ref_sys', 'UPDATE')
           OR has_table_privilege(runtime_role, 'public.spatial_ref_sys', 'DELETE')
           OR has_table_privilege(runtime_role, 'public.spatial_ref_sys', 'TRUNCATE') THEN
            RAISE EXCEPTION 'The runtime role must have read-only access to the managed PostGIS spatial reference catalogue.';
        END IF;
    END IF;
END
$apex$;

-- Migration history is control-plane metadata. The runtime role has no policy
-- and therefore no access; migration tooling uses the separately privileged role.
ALTER TABLE "__EFMigrationsHistory" ENABLE ROW LEVEL SECURITY;
ALTER TABLE "__EFMigrationsHistory" FORCE ROW LEVEL SECURITY;

-- Signing material is control-plane metadata: force RLS and deliberately create
-- no policy. The SECURITY DEFINER validator is the only reader.
ALTER TABLE public."ApexRlsContextSigningKeys" ENABLE ROW LEVEL SECURITY;
ALTER TABLE public."ApexRlsContextSigningKeys" FORCE ROW LEVEL SECURITY;

-- The application role must never inspect or mutate migration history or signing material.
-- Migrations and controlled administration use the separate database-owner identity.
DO $apex$
DECLARE runtime_role text := 'apex_app';
BEGIN
    EXECUTE 'REVOKE ALL ON TABLE public."__EFMigrationsHistory" FROM PUBLIC';
    EXECUTE 'REVOKE ALL ON TABLE public."ApexRlsContextSigningKeys" FROM PUBLIC';

    IF EXISTS (
        SELECT 1
        FROM pg_proc p
        JOIN pg_namespace n ON n.oid = p.pronamespace
        CROSS JOIN LATERAL aclexplode(COALESCE(p.proacl, acldefault('f', p.proowner))) a
        WHERE n.nspname = 'public'
          AND p.proname IN ('apex_rls_context_valid', 'apex_rls_bypass_allowed', 'apex_rls_allowed')
          AND a.grantee = 0
          AND a.privilege_type = 'EXECUTE'
    ) THEN
        RAISE EXCEPTION 'RLS validation and policy helper functions must not be executable by PUBLIC';
    END IF;

    IF EXISTS (SELECT 1 FROM pg_roles WHERE rolname = runtime_role) THEN
        EXECUTE format('REVOKE ALL ON TABLE public."__EFMigrationsHistory" FROM %I', runtime_role);
        EXECUTE format('REVOKE ALL ON TABLE public."ApexRlsContextSigningKeys" FROM %I', runtime_role);
        EXECUTE format('GRANT EXECUTE ON FUNCTION public.apex_rls_context_valid() TO %I', runtime_role);
        EXECUTE format('GRANT EXECUTE ON FUNCTION public.apex_rls_bypass_allowed() TO %I', runtime_role);
        EXECUTE format('GRANT EXECUTE ON FUNCTION public.apex_rls_allowed(uuid) TO %I', runtime_role);
    END IF;
END
$apex$;

COMMIT;
