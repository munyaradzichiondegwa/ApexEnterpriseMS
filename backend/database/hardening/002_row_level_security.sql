-- ApexERP PostgreSQL row-level security (APEXERP spec 10.3). OPT-IN.
-- Apply the tenant identity migration and complete the approved legacy tenant backfill before enabling this policy.
-- The API must stamp app.tenant_id and app.company_id for an authenticated tenant request.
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

CREATE OR REPLACE FUNCTION apex_rls_allowed(row_company uuid) RETURNS boolean
LANGUAGE sql STABLE AS $$
    SELECT coalesce(current_setting('app.rls_bypass', true), '') = 'on'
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
$$;

-- Tenant-level tables need direct policies. Companies must not call apex_rls_allowed here:
-- that function reads Companies, which would create an RLS policy recursion.
ALTER TABLE "Companies" ENABLE ROW LEVEL SECURITY;
ALTER TABLE "Companies" FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS apex_tenant_isolation ON "Companies";
CREATE POLICY apex_tenant_isolation ON "Companies"
    USING (
        coalesce(current_setting('app.rls_bypass', true), '') = 'on'
        OR (
            "TenantId" IS NOT NULL
            AND "TenantId" = nullif(current_setting('app.tenant_id', true), '')::uuid
        )
    )
    WITH CHECK (
        coalesce(current_setting('app.rls_bypass', true), '') = 'on'
        OR (
            "TenantId" IS NOT NULL
            AND "TenantId" = nullif(current_setting('app.tenant_id', true), '')::uuid
        )
    );

ALTER TABLE "CustomerOrganisations" ENABLE ROW LEVEL SECURITY;
ALTER TABLE "CustomerOrganisations" FORCE ROW LEVEL SECURITY;
DROP POLICY IF EXISTS apex_tenant_isolation ON "CustomerOrganisations";
CREATE POLICY apex_tenant_isolation ON "CustomerOrganisations"
    USING (
        coalesce(current_setting('app.rls_bypass', true), '') = 'on'
        OR "Id" = nullif(current_setting('app.tenant_id', true), '')::uuid
    )
    WITH CHECK (
        coalesce(current_setting('app.rls_bypass', true), '') = 'on'
        OR "Id" = nullif(current_setting('app.tenant_id', true), '')::uuid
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
                'CREATE POLICY apex_tenant_isolation ON %I.%I USING (coalesce(current_setting(''app.rls_bypass'', true), '''') = ''on'' OR (apex_rls_allowed("CompanyId") AND "TenantId" = nullif(current_setting(''app.tenant_id'', true), '''')::uuid)) WITH CHECK (coalesce(current_setting(''app.rls_bypass'', true), '''') = ''on'' OR (apex_rls_allowed("CompanyId") AND "TenantId" = nullif(current_setting(''app.tenant_id'', true), '''')::uuid))',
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
            'CREATE POLICY apex_tenant_isolation ON %I.%I USING (coalesce(current_setting(''app.rls_bypass'', true), '''') = ''on'' OR "TenantId" = nullif(current_setting(''app.tenant_id'', true), '''')::uuid) WITH CHECK (coalesce(current_setting(''app.rls_bypass'', true), '''') = ''on'' OR "TenantId" = nullif(current_setting(''app.tenant_id'', true), '''')::uuid)',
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
        coalesce(current_setting('app.rls_bypass', true), '') = 'on'
        OR apex_rls_allowed("CompanyId")
        OR EXISTS (
            SELECT 1 FROM "CompanyMemberships" m
            WHERE m."UserId" = "Users"."Id"
              AND m."UserId" = nullif(current_setting('app.user_id', true), '')::uuid
              AND m."CompanyId" = nullif(current_setting('app.company_id', true), '')::uuid
              AND m."IsActive" = true
              AND (m."ValidFrom" IS NULL OR m."ValidFrom" <= now())
              AND (m."ValidTo" IS NULL OR m."ValidTo" > now())
        )
    )
    WITH CHECK (
        coalesce(current_setting('app.rls_bypass', true), '') = 'on'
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
                'CREATE POLICY apex_tenant_isolation ON %I USING (coalesce(current_setting(''app.rls_bypass'', true), '''') = ''on'' OR (apex_rls_allowed("CompanyId") AND EXISTS (SELECT 1 FROM %I p WHERE p."Id" = %I.%I AND p."CompanyId" = %I."CompanyId"))) WITH CHECK (coalesce(current_setting(''app.rls_bypass'', true), '''') = ''on'' OR (apex_rls_allowed("CompanyId") AND EXISTS (SELECT 1 FROM %I p WHERE p."Id" = %I.%I AND p."CompanyId" = %I."CompanyId"))) ',
                r.child_table, r.parent_table, r.child_table, r.parent_key, r.child_table,
                r.parent_table, r.child_table, r.parent_key, r.child_table);
        ELSE
            EXECUTE format(
                'CREATE POLICY apex_tenant_isolation ON %I USING (EXISTS (SELECT 1 FROM %I p WHERE p."Id" = %I)) WITH CHECK (EXISTS (SELECT 1 FROM %I p WHERE p."Id" = %I))',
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
        EXECUTE format('ALTER TABLE %I ENABLE ROW LEVEL SECURITY', table_name);
        EXECUTE format('ALTER TABLE %I FORCE ROW LEVEL SECURITY', table_name);
        EXECUTE format('DROP POLICY IF EXISTS apex_global_read_only ON %I', table_name);
        EXECUTE format('CREATE POLICY apex_global_read_only ON %I FOR SELECT USING (true)', table_name);
    END LOOP;
END $apex$;

-- Migration history is control-plane metadata. The runtime role has no policy
-- and therefore no access; migration tooling uses the separately privileged role.
ALTER TABLE "__EFMigrationsHistory" ENABLE ROW LEVEL SECURITY;
ALTER TABLE "__EFMigrationsHistory" FORCE ROW LEVEL SECURITY;

COMMIT;
