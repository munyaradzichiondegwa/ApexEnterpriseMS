-- ApexERP production migration-history reconciliation.
-- This script applies no DDL. It records only nine migrations after verifying their exact
-- live effects and the approved company-to-tenant backfill. Run as the Neon database owner.
BEGIN;
DO $reconcile$
DECLARE
    v_baseline_ids text[] := ARRAY[
        '20260709065443_InitialCreate',
        '20261024120000_AuditHardeningPhase1And2',
        '20261105120000_AppendOnlyDatabaseGuards',
        '20261124084104_ControlsAndAutomation',
        '20261126165020_AddCustomerOrganisationTenantFoundation',
        '20261127120000_AddEnterprisePlatformFoundation',
        '20261127130000_BackfillApprovedLegacyTenantProvisioning',
        '20261127190000_AddMonetaryAccountClassification',
        '20261128320000_AddZimbabweTaxpayerTin',
        '20261202170000_ProcurementLifecycleEvents'
    ];
    v_reconciled_ids text[] := ARRAY[
        '20261127170000_AddDepartmentActiveState',
        '20261127220000_AddPayrollRunCurrency',
        '20261127230000_AddTaxCodeEffectiveEndDate',
        '20261127250000_AddVendorEligibilityControls',
        '20261127260000_RequirePayrollRunCurrency',
        '20261128060000_AddIpsas24SettlementSources',
        '20261128120000_PersistArApTaxPostingAccounts',
        '20261128230000_AddIpsas24InvoiceLineCostCentres',
        '20261202190000_AddPurchaseOrderCurrency'
    ];
    v_allowed_ids text[];
    v_product_version text;
    v_expected record;
    v_actual record;
    v_index_definition text;
    v_constraint_definition text;
    v_function_definition text;
    v_trigger_definition text;
BEGIN
    PERFORM pg_advisory_xact_lock(hashtextextended('apexerp-production-migration-history-reconciliation', 0));
    IF to_regclass('public."__EFMigrationsHistory"') IS NULL THEN
        RAISE EXCEPTION 'EF migration history table is missing; refusing reconciliation.';
    END IF;

    v_allowed_ids := v_baseline_ids || v_reconciled_ids;
    SELECT min("ProductVersion") INTO v_product_version FROM public."__EFMigrationsHistory";
    IF v_product_version IS DISTINCT FROM '8.0.10'
       OR EXISTS (SELECT 1 FROM public."__EFMigrationsHistory" WHERE "ProductVersion" <> v_product_version) THEN
        RAISE EXCEPTION 'Unexpected EF ProductVersion in migration history; expected 8.0.10.';
    END IF;
    IF EXISTS (SELECT 1 FROM public."__EFMigrationsHistory" h WHERE NOT (h."MigrationId" = ANY(v_allowed_ids))) THEN
        RAISE EXCEPTION 'Unexpected migration-history row exists; refusing to infer or rewrite migration state.';
    END IF;
    IF (SELECT count(*) FROM public."__EFMigrationsHistory" h WHERE h."MigrationId" = ANY(v_baseline_ids)) <> array_length(v_baseline_ids, 1) THEN
        RAISE EXCEPTION 'The ten approved baseline migration rows are not all present.';
    END IF;

    IF NOT EXISTS (SELECT 1 FROM public."Companies") THEN
        RAISE EXCEPTION 'No legal entities found; tenant assignment preflight is inconclusive.';
    END IF;
    IF EXISTS (
        SELECT 1 FROM public."Companies" c
        LEFT JOIN public."CustomerOrganisations" t ON t."Id" = c."TenantId"
        WHERE c."TenantId" IS NULL OR t."Id" IS NULL
    ) THEN
        RAISE EXCEPTION 'A company has no authoritative CustomerOrganisation tenant assignment.';
    END IF;
    IF NOT EXISTS (
        SELECT 1 FROM information_schema.columns
        WHERE table_schema='public' AND table_name='Companies' AND column_name='TenantId' AND data_type='uuid'
    ) OR NOT EXISTS (
        SELECT 1 FROM pg_constraint
        WHERE conrelid='public."Companies"'::regclass AND conname='FK_Companies_CustomerOrganisations_TenantId'
          AND contype='f'
          AND pg_get_constraintdef(oid)='FOREIGN KEY ("TenantId") REFERENCES "CustomerOrganisations"("Id") ON DELETE RESTRICT'
    ) OR NOT EXISTS (
        SELECT 1 FROM pg_indexes
        WHERE schemaname='public' AND tablename='Companies' AND indexname='IX_Companies_TenantId'
          AND indexdef='CREATE INDEX "IX_Companies_TenantId" ON public."Companies" USING btree ("TenantId")'
    ) THEN
        RAISE EXCEPTION 'Company tenant column, FK or index does not match the approved tenant foundation.';
    END IF;

    IF NOT EXISTS (SELECT 1 FROM public."__EFMigrationsHistory" WHERE "MigrationId"='20261127220000_AddPayrollRunCurrency')
       AND EXISTS (SELECT 1 FROM public."PayrollRuns") THEN
        RAISE EXCEPTION 'PayrollRuns contains historical rows; currency migration requires a separate approved backfill.';
    END IF;

    FOR v_expected IN
        SELECT * FROM (VALUES
            ('Departments','IsActive','boolean',NULL::integer,'NO','true'),
            ('PayrollRuns','Currency','text',NULL::integer,'NO','''USD''::text'),
            ('TaxCodes','EffectiveTo','timestamp with time zone',NULL::integer,'YES',NULL::text),
            ('Vendors','IsBlacklisted','boolean',NULL::integer,'NO','false'),
            ('Vendors','BlacklistedReason','text',NULL::integer,'YES',NULL::text),
            ('Vendors','TaxClearanceValidTo','timestamp with time zone',NULL::integer,'YES',NULL::text),
            ('Vendors','RegistrationValidTo','timestamp with time zone',NULL::integer,'YES',NULL::text),
            ('ArInvoices','FundCentreId','uuid',NULL::integer,'YES',NULL::text),
            ('ArInvoices','VatOutputAccountId','uuid',NULL::integer,'YES',NULL::text),
            ('ApInvoices','VatInputAccountId','uuid',NULL::integer,'YES',NULL::text),
            ('ApInvoices','WhtPayableAccountId','uuid',NULL::integer,'YES',NULL::text),
            ('ArInvoiceLines','CostCentreId','uuid',NULL::integer,'YES',NULL::text),
            ('ApInvoiceLines','CostCentreId','uuid',NULL::integer,'YES',NULL::text),
            ('PurchaseOrders','Currency','character varying',3,'YES',NULL::text)
        ) AS expected(table_name,column_name,data_type,character_maximum_length,is_nullable,column_default)
    LOOP
        SELECT c.data_type,c.character_maximum_length,c.is_nullable,c.column_default
        INTO v_actual
        FROM information_schema.columns c
        WHERE c.table_schema='public' AND c.table_name=v_expected.table_name AND c.column_name=v_expected.column_name;
        IF NOT FOUND THEN
            RAISE EXCEPTION 'Required pre-existing column %.% is missing.',v_expected.table_name,v_expected.column_name;
        END IF;
        IF v_actual.data_type IS DISTINCT FROM v_expected.data_type
           OR COALESCE(v_actual.character_maximum_length,-1) IS DISTINCT FROM COALESCE(v_expected.character_maximum_length,-1)
           OR v_actual.is_nullable IS DISTINCT FROM v_expected.is_nullable
           OR v_actual.column_default IS DISTINCT FROM v_expected.column_default THEN
            RAISE EXCEPTION 'Existing column %.% differs from migration definition.',v_expected.table_name,v_expected.column_name;
        END IF;
    END LOOP;

    FOR v_expected IN
        SELECT * FROM (VALUES
            ('IX_ArInvoices_FundCentreId','CREATE INDEX "IX_ArInvoices_FundCentreId" ON public."ArInvoices" USING btree ("FundCentreId")'),
            ('IX_ArInvoiceLines_CostCentreId','CREATE INDEX "IX_ArInvoiceLines_CostCentreId" ON public."ArInvoiceLines" USING btree ("CostCentreId")'),
            ('IX_ApInvoiceLines_CostCentreId','CREATE INDEX "IX_ApInvoiceLines_CostCentreId" ON public."ApInvoiceLines" USING btree ("CostCentreId")')
        ) AS expected(index_name,index_definition)
    LOOP
        SELECT indexdef INTO v_index_definition FROM pg_indexes WHERE schemaname='public' AND indexname=v_expected.index_name;
        IF v_index_definition IS DISTINCT FROM v_expected.index_definition THEN
            RAISE EXCEPTION 'Index % is missing or differs from the migration definition.',v_expected.index_name;
        END IF;
    END LOOP;

    FOR v_expected IN
        SELECT * FROM (VALUES
            ('FK_ArInvoices_FundCentres_FundCentreId','ArInvoices','FOREIGN KEY ("FundCentreId") REFERENCES "FundCentres"("Id") ON DELETE RESTRICT'),
            ('FK_ArInvoiceLines_CostCentres_CostCentreId','ArInvoiceLines','FOREIGN KEY ("CostCentreId") REFERENCES "CostCentres"("Id") ON DELETE RESTRICT'),
            ('FK_ApInvoiceLines_CostCentres_CostCentreId','ApInvoiceLines','FOREIGN KEY ("CostCentreId") REFERENCES "CostCentres"("Id") ON DELETE RESTRICT')
        ) AS expected(constraint_name,table_name,constraint_definition)
    LOOP
        SELECT pg_get_constraintdef(oid) INTO v_constraint_definition
        FROM pg_constraint
        WHERE conname=v_expected.constraint_name
          AND conrelid=format('public.%I',v_expected.table_name)::regclass
          AND contype='f';
        IF v_constraint_definition IS DISTINCT FROM v_expected.constraint_definition THEN
            RAISE EXCEPTION 'Foreign key % is missing or differs from the migration definition.',v_expected.constraint_name;
        END IF;
    END LOOP;

    SELECT pg_get_functiondef(to_regprocedure('public.fn_guard_purchase_order_currency()')) INTO v_function_definition;
    IF v_function_definition IS NULL
       OR position('NEW."Currency" !~' IN v_function_definition)=0
       OR position('OLD."Currency" IS NOT NULL' IN v_function_definition)=0
       OR position('NEW."Currency" IS DISTINCT FROM OLD."Currency"' IN v_function_definition)=0
       OR position('RETURN NEW;' IN v_function_definition)=0 THEN
        RAISE EXCEPTION 'Purchase-order currency guard function is missing or differs from the migration control.';
    END IF;

    SELECT pg_get_triggerdef(t.oid) INTO v_trigger_definition
    FROM pg_trigger t JOIN pg_class c ON c.oid=t.tgrelid JOIN pg_namespace n ON n.oid=c.relnamespace
    WHERE n.nspname='public' AND c.relname='PurchaseOrders'
      AND t.tgname='TR_PurchaseOrders_CurrencyImmutable' AND NOT t.tgisinternal;
    IF v_trigger_definition IS NULL
       OR position('BEFORE INSERT OR UPDATE' IN v_trigger_definition)=0
       OR position('fn_guard_purchase_order_currency()' IN v_trigger_definition)=0 THEN
        RAISE EXCEPTION 'Purchase-order currency immutability trigger is missing or misconfigured.';
    END IF;

    INSERT INTO public."__EFMigrationsHistory" ("MigrationId","ProductVersion")
    SELECT x.migration_id,v_product_version
    FROM unnest(v_reconciled_ids) AS x(migration_id)
    WHERE NOT EXISTS (SELECT 1 FROM public."__EFMigrationsHistory" h WHERE h."MigrationId"=x.migration_id);

    IF (SELECT count(*) FROM public."__EFMigrationsHistory") <> 19 THEN
        RAISE EXCEPTION 'Expected 19 migration-history rows after verified reconciliation; found %.',
            (SELECT count(*) FROM public."__EFMigrationsHistory");
    END IF;

    RAISE NOTICE 'Verified existing schema effects and recorded exactly nine migration rows. No DDL was applied.';
END
$reconcile$;
COMMIT;
