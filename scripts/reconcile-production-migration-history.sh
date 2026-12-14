#!/usr/bin/env bash
# Reconcile only schema effects that are already present on an isolated production restore.
# This script must never be run against the live Neon branch.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"

fail() { echo "[migration-reconcile] FAIL: $*" >&2; exit 1; }
: "${PGHOST:?PGHOST is required}"
: "${PGUSER:?PGUSER is required}"
: "${PGPASSWORD:?PGPASSWORD is required}"
: "${PGDATABASE:?PGDATABASE is required}"
: "${MIGRATION_REHEARSAL_CONFIRMATION:?Explicit isolated-restore confirmation is required}"
: "${MIGRATION_REHEARSAL_DB_OWNER:?Expected database owner is required}"

[[ "$PGDATABASE" == "apexerp_restore" ]] || fail "database must be the isolated apexerp_restore database"
[[ "$PGHOST" == "localhost" || "$PGHOST" == "127.0.0.1" ]] || fail "only a loopback PostgreSQL endpoint is permitted"
[[ "$MIGRATION_REHEARSAL_CONFIRMATION" == "RESTORED_PRODUCTION_COPY_ONLY" ]] || fail "confirmation does not identify a restored production copy"

actual_user="$(psql --no-psqlrc --set=ON_ERROR_STOP=1 --tuples-only --no-align --host "$PGHOST" --port "${PGPORT:-5432}" --username "$PGUSER" --dbname "$PGDATABASE" --command 'SELECT current_user')"
[[ "$actual_user" == "$MIGRATION_REHEARSAL_DB_OWNER" ]] || fail "connected role does not match the declared rehearsal database owner"

expected_migration_ids="$(jq -c '[.migrations[].migrationId]' "$ROOT/docs/release-evidence/migration-operation-inventory-2026-12-13.json")"
expected_migration_count="$(jq -r '.migrationIdCount' "$ROOT/docs/release-evidence/migration-operation-inventory-2026-12-13.json")"
actual_inventory_count="$(jq -r '.migrations | length' "$ROOT/docs/release-evidence/migration-operation-inventory-2026-12-13.json")"
[[ "$expected_migration_count" =~ ^[0-9]+$ && "$expected_migration_count" == "$actual_inventory_count" ]] || fail "migration inventory count is invalid or inconsistent"

psql --no-psqlrc --set=ON_ERROR_STOP=1 \
    --set=expected_migration_ids="$expected_migration_ids" \
    --host "$PGHOST" --port "${PGPORT:-5432}" --username "$PGUSER" --dbname "$PGDATABASE" <<'SQL'
BEGIN;

CREATE TEMP TABLE expected_migration_ids ("MigrationId" text PRIMARY KEY);
INSERT INTO pg_temp.expected_migration_ids ("MigrationId")
SELECT jsonb_array_elements_text(:'expected_migration_ids'::jsonb);

CREATE FUNCTION pg_temp.assert_column(
    p_table text,
    p_column text,
    p_data_type text,
    p_nullable text,
    p_default_contains text DEFAULT NULL,
    p_max_length integer DEFAULT NULL,
    p_expect_no_default boolean DEFAULT false
) RETURNS void
LANGUAGE plpgsql
AS $function$
DECLARE actual record;
BEGIN
    SELECT data_type, is_nullable, column_default, character_maximum_length
    INTO actual
    FROM information_schema.columns
    WHERE table_schema = 'public'
      AND table_name = p_table
      AND column_name = p_column;

    IF NOT FOUND THEN
        RAISE EXCEPTION 'Migration reconciliation: required column %.% is absent.', p_table, p_column;
    END IF;
    IF actual.data_type IS DISTINCT FROM p_data_type
       OR actual.is_nullable IS DISTINCT FROM p_nullable THEN
        RAISE EXCEPTION 'Migration reconciliation: %.% has type/nullability %/%, expected %/%.',
            p_table, p_column, actual.data_type, actual.is_nullable, p_data_type, p_nullable;
    END IF;
    IF p_default_contains IS NOT NULL
       AND position(p_default_contains IN coalesce(actual.column_default, '')) = 0 THEN
        RAISE EXCEPTION 'Migration reconciliation: %.% has unexpected default %.',
            p_table, p_column, actual.column_default;
    END IF;
    IF p_max_length IS NOT NULL
       AND actual.character_maximum_length IS DISTINCT FROM p_max_length THEN
        RAISE EXCEPTION 'Migration reconciliation: %.% has length %, expected %.',
            p_table, p_column, actual.character_maximum_length, p_max_length;
    END IF;
    IF p_expect_no_default AND actual.column_default IS NOT NULL THEN
        RAISE EXCEPTION 'Migration reconciliation: %.% unexpectedly has default %.',
            p_table, p_column, actual.column_default;
    END IF;
END
$function$;

CREATE FUNCTION pg_temp.assert_fk(
    p_name text,
    p_table regclass,
    p_referenced_table regclass
) RETURNS void
LANGUAGE plpgsql
AS $function$
DECLARE matches integer;
BEGIN
    SELECT count(*) INTO matches
    FROM pg_constraint
    WHERE conname = p_name
      AND conrelid = p_table
      AND confrelid = p_referenced_table
      AND contype = 'f'
      AND confdeltype = 'r'
      AND NOT condeferrable
      AND convalidated;
    IF matches <> 1 THEN
        RAISE EXCEPTION 'Migration reconciliation: FK % is absent or has an unexpected definition.', p_name;
    END IF;
END
$function$;

CREATE FUNCTION pg_temp.assert_index(
    p_name text,
    p_table regclass,
    p_column text
) RETURNS void
LANGUAGE plpgsql
AS $function$
DECLARE matches integer;
BEGIN
    SELECT count(*) INTO matches
    FROM pg_index i
    JOIN pg_class idx ON idx.oid = i.indexrelid
    WHERE idx.relname = p_name
      AND i.indrelid = p_table
      AND i.indisvalid
      AND i.indisready
      AND i.indnkeyatts = 1
      AND i.indnatts = 1
      AND position(quote_ident(p_column) IN pg_get_indexdef(i.indexrelid)) > 0;
    IF matches <> 1 THEN
        RAISE EXCEPTION 'Migration reconciliation: index % on %.% is absent or invalid.',
            p_name, p_table::text, p_column;
    END IF;
END
$function$;

DO $reconcile$
DECLARE
    history_count integer;
    expected_count integer;
    invalid_payroll_rows integer;
    mismatched_invoice_references integer;
    function_definition text;
BEGIN
    IF current_database() <> 'apexerp_restore' THEN
        RAISE EXCEPTION 'Migration reconciliation is permitted only on apexerp_restore.';
    END IF;

    SELECT count(*) INTO history_count FROM public."__EFMigrationsHistory";
    SELECT count(*) INTO expected_count FROM pg_temp.expected_migration_ids;
    IF history_count < 10 OR history_count > expected_count OR (history_count > 10 AND history_count < 19) THEN
        RAISE EXCEPTION 'Expected the reviewed 10-row baseline or a migration history between 19 and % rows; found % rows.',
            expected_count, history_count;
    END IF;

    IF history_count > 10 THEN
        IF EXISTS (
            SELECT 1 FROM public."__EFMigrationsHistory" h
            WHERE NOT EXISTS (SELECT 1 FROM pg_temp.expected_migration_ids e WHERE e."MigrationId" = h."MigrationId")
               OR h."ProductVersion" <> '8.0.10'
        ) THEN
            RAISE EXCEPTION 'Recorded migration history contains an unknown ID or unexpected EF product version.';
        END IF;
        IF history_count = expected_count AND (
            EXISTS (SELECT "MigrationId" FROM pg_temp.expected_migration_ids EXCEPT SELECT "MigrationId" FROM public."__EFMigrationsHistory")
            OR EXISTS (SELECT "MigrationId" FROM public."__EFMigrationsHistory" EXCEPT SELECT "MigrationId" FROM pg_temp.expected_migration_ids)
        ) THEN
            RAISE EXCEPTION 'The complete migration history differs from the exact reviewed source inventory.';
        END IF;
    ELSIF history_count = 10 THEN
        IF EXISTS (
            SELECT "MigrationId" FROM pg_temp.expected_migration_ids
            EXCEPT
            SELECT "MigrationId" FROM public."__EFMigrationsHistory"
        ) OR EXISTS (
            SELECT "MigrationId" FROM public."__EFMigrationsHistory"
            EXCEPT
            SELECT "MigrationId" FROM pg_temp.expected_migration_ids
        ) OR EXISTS (
            SELECT 1 FROM public."__EFMigrationsHistory"
            WHERE "ProductVersion" <> '8.0.10'
        ) THEN
            RAISE EXCEPTION 'The complete production migration history differs from the exact reviewed source inventory.';
        END IF;
    ELSE
        IF EXISTS (
            SELECT 1
            FROM (VALUES
                ('20260709065443_InitialCreate'),
                ('20261024120000_AuditHardeningPhase1And2'),
                ('20261105120000_AppendOnlyDatabaseGuards'),
                ('20261124084104_ControlsAndAutomation'),
                ('20261126165020_AddCustomerOrganisationTenantFoundation'),
                ('20261127120000_AddEnterprisePlatformFoundation'),
                ('20261127130000_BackfillApprovedLegacyTenantProvisioning'),
                ('20261127190000_AddMonetaryAccountClassification'),
                ('20261128320000_AddZimbabweTaxpayerTin'),
                ('20261202170000_ProcurementLifecycleEvents')
            ) expected("MigrationId")
            WHERE NOT EXISTS (
                SELECT 1 FROM public."__EFMigrationsHistory" h
                WHERE h."MigrationId" = expected."MigrationId"
                  AND h."ProductVersion" = '8.0.10'
            )
        ) THEN
            RAISE EXCEPTION 'The existing production migration-history baseline differs from the reviewed 10-row baseline.';
        END IF;

        IF EXISTS (
            SELECT 1 FROM public."__EFMigrationsHistory"
            WHERE "MigrationId" IN (
                '20261127170000_AddDepartmentActiveState',
                '20261127220000_AddPayrollRunCurrency',
                '20261127230000_AddTaxCodeEffectiveEndDate',
                '20261127250000_AddVendorEligibilityControls',
                '20261127260000_RequirePayrollRunCurrency',
                '20261128060000_AddIpsas24SettlementSources',
                '20261128120000_PersistArApTaxPostingAccounts',
                '20261128230000_AddIpsas24InvoiceLineCostCentres',
                '20261202190000_AddPurchaseOrderCurrency'
            )
        ) THEN
            RAISE EXCEPTION 'One or more effect-present migrations are already recorded; reconcile the baseline again before continuing.';
        END IF;
    END IF;

    -- These two migrations deliberately refuse to infer historical currency.
    -- Production currently has no payroll-run rows, so their recorded state is
    -- consistent with the migration's fail-closed precondition.
    SELECT count(*) INTO invalid_payroll_rows FROM public."PayrollRuns";
    IF invalid_payroll_rows <> 0 THEN
        RAISE EXCEPTION 'PayrollRuns contains % rows; the historical currency migration precondition is not met.', invalid_payroll_rows;
    END IF;

    PERFORM pg_temp.assert_column('Departments', 'IsActive', 'boolean', 'NO', 'true');
    PERFORM pg_temp.assert_column('PayrollRuns', 'Currency', 'text', 'NO', 'USD');
    PERFORM pg_temp.assert_column('TaxCodes', 'EffectiveTo', 'timestamp with time zone', 'YES', NULL, NULL, true);
    PERFORM pg_temp.assert_column('Vendors', 'IsBlacklisted', 'boolean', 'NO', 'false');
    PERFORM pg_temp.assert_column('Vendors', 'BlacklistedReason', 'text', 'YES', NULL, NULL, true);
    PERFORM pg_temp.assert_column('Vendors', 'TaxClearanceValidTo', 'timestamp with time zone', 'YES', NULL, NULL, true);
    PERFORM pg_temp.assert_column('Vendors', 'RegistrationValidTo', 'timestamp with time zone', 'YES', NULL, NULL, true);

    PERFORM pg_temp.assert_column('ArInvoices', 'FundCentreId', 'uuid', 'YES', NULL, NULL, true);
    PERFORM pg_temp.assert_column('ArInvoices', 'VatOutputAccountId', 'uuid', 'YES', NULL, NULL, true);
    PERFORM pg_temp.assert_column('ApInvoices', 'FundCentreId', 'uuid', 'YES', NULL, NULL, true);
    PERFORM pg_temp.assert_column('ApInvoices', 'VatInputAccountId', 'uuid', 'YES', NULL, NULL, true);
    PERFORM pg_temp.assert_column('ApInvoices', 'WhtPayableAccountId', 'uuid', 'YES', NULL, NULL, true);
    PERFORM pg_temp.assert_column('ArInvoiceLines', 'CostCentreId', 'uuid', 'YES', NULL, NULL, true);
    PERFORM pg_temp.assert_column('ApInvoiceLines', 'CostCentreId', 'uuid', 'YES', NULL, NULL, true);

    PERFORM pg_temp.assert_fk(
        'FK_ArInvoices_FundCentres_FundCentreId',
        'public."ArInvoices"'::regclass, 'public."FundCentres"'::regclass);
    PERFORM pg_temp.assert_fk(
        'FK_ArInvoiceLines_CostCentres_CostCentreId',
        'public."ArInvoiceLines"'::regclass, 'public."CostCentres"'::regclass);
    PERFORM pg_temp.assert_fk(
        'FK_ApInvoiceLines_CostCentres_CostCentreId',
        'public."ApInvoiceLines"'::regclass, 'public."CostCentres"'::regclass);
    PERFORM pg_temp.assert_index(
        'IX_ArInvoices_FundCentreId', 'public."ArInvoices"'::regclass, 'FundCentreId');
    PERFORM pg_temp.assert_index(
        'IX_ArInvoiceLines_CostCentreId', 'public."ArInvoiceLines"'::regclass, 'CostCentreId');
    PERFORM pg_temp.assert_index(
        'IX_ApInvoiceLines_CostCentreId', 'public."ApInvoiceLines"'::regclass, 'CostCentreId');

    PERFORM pg_temp.assert_column('PurchaseOrders', 'Currency', 'character varying', 'YES', NULL, 3, true);
    IF NOT EXISTS (
        SELECT 1 FROM pg_trigger
        WHERE tgrelid = 'public."PurchaseOrders"'::regclass
          AND tgname = 'TR_PurchaseOrders_CurrencyImmutable'
          AND NOT tgisinternal
    ) THEN
        RAISE EXCEPTION 'Migration reconciliation: PurchaseOrders currency trigger is absent.';
    END IF;
    SELECT pg_get_functiondef('public.fn_guard_purchase_order_currency()'::regprocedure)
    INTO function_definition;
    IF position('^[A-Z][A-Z][A-Z]$' IN function_definition) = 0
       OR position('immutable once recorded' IN lower(function_definition)) = 0 THEN
        RAISE EXCEPTION 'Migration reconciliation: PurchaseOrders currency guard function differs from the reviewed definition.';
    END IF;

    -- Re-run the migration's data preflight against current production data.
    SELECT
        (SELECT count(*) FROM public."ArInvoices" i
         LEFT JOIN public."FundCentres" f ON f."Id" = i."FundCentreId"
         WHERE i."FundCentreId" IS NOT NULL
           AND (f."Id" IS NULL OR f."CompanyId" IS DISTINCT FROM i."CompanyId"))
      + (SELECT count(*) FROM public."ApInvoices" i
         LEFT JOIN public."FundCentres" f ON f."Id" = i."FundCentreId"
         WHERE i."FundCentreId" IS NOT NULL
           AND (f."Id" IS NULL OR f."CompanyId" IS DISTINCT FROM i."CompanyId"))
      + (SELECT count(*) FROM public."ArInvoices" i
         LEFT JOIN public."GlAccounts" g ON g."Id" = i."VatOutputAccountId"
         WHERE i."VatOutputAccountId" IS NOT NULL
           AND (g."Id" IS NULL OR g."CompanyId" IS DISTINCT FROM i."CompanyId"))
      + (SELECT count(*) FROM public."ApInvoices" i
         LEFT JOIN public."GlAccounts" g ON g."Id" = i."VatInputAccountId"
         WHERE i."VatInputAccountId" IS NOT NULL
           AND (g."Id" IS NULL OR g."CompanyId" IS DISTINCT FROM i."CompanyId"))
      + (SELECT count(*) FROM public."ApInvoices" i
         LEFT JOIN public."GlAccounts" g ON g."Id" = i."WhtPayableAccountId"
         WHERE i."WhtPayableAccountId" IS NOT NULL
           AND (g."Id" IS NULL OR g."CompanyId" IS DISTINCT FROM i."CompanyId"))
      + (SELECT count(*) FROM public."ArInvoiceLines" l
         JOIN public."ArInvoices" i ON i."Id" = l."ArInvoiceId"
         LEFT JOIN public."CostCentres" c ON c."Id" = l."CostCentreId"
         WHERE l."CostCentreId" IS NOT NULL
           AND (c."Id" IS NULL OR c."CompanyId" IS DISTINCT FROM i."CompanyId"))
      + (SELECT count(*) FROM public."ApInvoiceLines" l
         JOIN public."ApInvoices" i ON i."Id" = l."ApInvoiceId"
         LEFT JOIN public."CostCentres" c ON c."Id" = l."CostCentreId"
         WHERE l."CostCentreId" IS NOT NULL
           AND (c."Id" IS NULL OR c."CompanyId" IS DISTINCT FROM i."CompanyId"))
    INTO mismatched_invoice_references;

    IF mismatched_invoice_references <> 0 THEN
        RAISE EXCEPTION 'Invoice company-scope preflight found % invalid references.', mismatched_invoice_references;
    END IF;
END
$reconcile$;

DO $record_legacy_effects$
DECLARE history_count integer;
BEGIN
    SELECT count(*) INTO history_count FROM public."__EFMigrationsHistory";
    IF history_count = 10 THEN
        INSERT INTO public."__EFMigrationsHistory" ("MigrationId", "ProductVersion")
        VALUES
            ('20261127170000_AddDepartmentActiveState', '8.0.10'),
            ('20261127220000_AddPayrollRunCurrency', '8.0.10'),
            ('20261127230000_AddTaxCodeEffectiveEndDate', '8.0.10'),
            ('20261127250000_AddVendorEligibilityControls', '8.0.10'),
            ('20261127260000_RequirePayrollRunCurrency', '8.0.10'),
            ('20261128060000_AddIpsas24SettlementSources', '8.0.10'),
            ('20261128120000_PersistArApTaxPostingAccounts', '8.0.10'),
            ('20261128230000_AddIpsas24InvoiceLineCostCentres', '8.0.10'),
            ('20261202190000_AddPurchaseOrderCurrency', '8.0.10');
    END IF;
END
$record_legacy_effects$;

DO $verify$
DECLARE actual_count integer; expected_count integer;
BEGIN
    SELECT count(*) INTO actual_count FROM public."__EFMigrationsHistory";
    SELECT count(*) INTO expected_count FROM pg_temp.expected_migration_ids;
    IF actual_count < 19 OR actual_count > expected_count THEN
        RAISE EXCEPTION 'Migration reconciliation produced an unexpected history count: % (expected 19 through %).',
            actual_count, expected_count;
    END IF;
END
$verify$;

COMMIT;
SQL

echo "[migration-reconcile] PASS: schema effects were verified; the legacy baseline was reconciled only when required, and a complete migration history was left unchanged."
