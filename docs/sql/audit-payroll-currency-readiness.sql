-- Read-only readiness audit for the two payroll-currency migrations.
-- Run separately against each persistent environment before migration approval.
-- This script reports aggregate currency buckets only; it does not expose payroll,
-- employee, bank, or personal records and performs no schema/data modifications.

BEGIN TRANSACTION READ ONLY;

SELECT
    current_database() AS database_name,
    current_user AS audit_role,
    current_setting('server_version') AS postgres_version,
    current_setting('transaction_read_only') AS transaction_read_only;

SELECT
    table_schema,
    table_name,
    column_name,
    data_type,
    is_nullable,
    column_default
FROM information_schema.columns
WHERE table_schema = 'public'
  AND table_name = 'PayrollRuns'
  AND column_name = 'Currency';

DO $payroll_currency_audit$
DECLARE
    v_has_currency boolean;
    v_total bigint;
    v_nulls bigint;
    v_blanks bigint;
    v_migration text;
    v_applied boolean;
    v_bucket record;
BEGIN
    IF to_regclass('public."PayrollRuns"') IS NULL THEN
        RAISE NOTICE 'PayrollRuns table: NOT PRESENT';
    ELSE
        SELECT EXISTS (
            SELECT 1
            FROM information_schema.columns
            WHERE table_schema = 'public'
              AND table_name = 'PayrollRuns'
              AND column_name = 'Currency'
        ) INTO v_has_currency;

        IF NOT v_has_currency THEN
            RAISE NOTICE 'PayrollRuns.Currency: NOT PRESENT';
        ELSE
            EXECUTE
                'SELECT COUNT(*), ' ||
                'COUNT(*) FILTER (WHERE "Currency" IS NULL), ' ||
                'COUNT(*) FILTER (WHERE NULLIF(BTRIM("Currency"::text), '''') IS NULL) ' ||
                'FROM public."PayrollRuns"'
            INTO v_total, v_nulls, v_blanks;

            RAISE NOTICE 'PayrollRuns aggregate: total=%, null_currency=%, null_or_blank_currency=%',
                v_total, v_nulls, v_blanks;

            FOR v_bucket IN EXECUTE
                'SELECT COALESCE(NULLIF(UPPER(BTRIM("Currency"::text)), ''''), ''<NULL/BLANK>'') AS currency_bucket, ' ||
                'COUNT(*) AS row_count ' ||
                'FROM public."PayrollRuns" ' ||
                'GROUP BY 1 ORDER BY 1'
            LOOP
                RAISE NOTICE 'Payroll currency bucket: %; rows=%',
                    v_bucket.currency_bucket, v_bucket.row_count;
            END LOOP;
        END IF;
    END IF;

    IF to_regclass('public."__EFMigrationsHistory"') IS NULL THEN
        RAISE NOTICE 'EF migration history table: NOT PRESENT';
    ELSE
        FOREACH v_migration IN ARRAY ARRAY[
            '20261127220000_AddPayrollRunCurrency',
            '20261127260000_RequirePayrollRunCurrency'
        ]
        LOOP
            EXECUTE
                'SELECT EXISTS (SELECT 1 FROM public."__EFMigrationsHistory" WHERE "MigrationId" = $1)'
                INTO v_applied
                USING v_migration;

            RAISE NOTICE 'Migration %: %',
                v_migration,
                CASE WHEN v_applied THEN 'APPLIED' ELSE 'NOT APPLIED' END;
        END LOOP;
    END IF;
END
$payroll_currency_audit$;

COMMIT;
