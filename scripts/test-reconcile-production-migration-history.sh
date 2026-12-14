#!/usr/bin/env bash
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
: "${PGHOST:?PGHOST is required}"
: "${PGUSER:?PGUSER is required}"
: "${PGPASSWORD:?PGPASSWORD is required}"
PGPORT="${PGPORT:-5432}"
export PGPORT

[[ "$PGHOST" == "localhost" || "$PGHOST" == "127.0.0.1" ]] || {
  echo "FAIL: reconciliation fixture must use loopback PostgreSQL" >&2; exit 1;
}
[[ "${PGDATABASE:-postgres}" == "postgres" ]] || {
  echo "FAIL: fixture bootstrap must connect to the postgres maintenance database" >&2; exit 1;
}

cleanup() {
  dropdb --if-exists --maintenance-db=postgres --host "$PGHOST" --port "$PGPORT" --username "$PGUSER" apexerp_restore >/dev/null 2>&1 || true
}
trap cleanup EXIT

cleanup
createdb --maintenance-db=postgres --host "$PGHOST" --port "$PGPORT" --username "$PGUSER" --owner "$PGUSER" apexerp_restore

psql --no-psqlrc --set=ON_ERROR_STOP=1 --host "$PGHOST" --port "$PGPORT" --username "$PGUSER" --dbname apexerp_restore <<'SQL'
CREATE TABLE public."__EFMigrationsHistory" (
    "MigrationId" varchar(150) PRIMARY KEY,
    "ProductVersion" varchar(32) NOT NULL
);
INSERT INTO public."__EFMigrationsHistory" ("MigrationId", "ProductVersion") VALUES
    ('20260709065443_InitialCreate', '8.0.10'),
    ('20261024120000_AuditHardeningPhase1And2', '8.0.10'),
    ('20261105120000_AppendOnlyDatabaseGuards', '8.0.10'),
    ('20261124084104_ControlsAndAutomation', '8.0.10'),
    ('20261126165020_AddCustomerOrganisationTenantFoundation', '8.0.10'),
    ('20261127120000_AddEnterprisePlatformFoundation', '8.0.10'),
    ('20261127130000_BackfillApprovedLegacyTenantProvisioning', '8.0.10'),
    ('20261127190000_AddMonetaryAccountClassification', '8.0.10'),
    ('20261128320000_AddZimbabweTaxpayerTin', '8.0.10'),
    ('20261202170000_ProcurementLifecycleEvents', '8.0.10');

CREATE TABLE public."Companies" ("Id" uuid PRIMARY KEY, "TenantId" uuid NOT NULL);
CREATE TABLE public."Departments" ("Id" uuid PRIMARY KEY, "IsActive" boolean NOT NULL DEFAULT true);
CREATE TABLE public."PayrollRuns" ("Id" uuid PRIMARY KEY, "Currency" text NOT NULL DEFAULT 'USD');
CREATE TABLE public."TaxCodes" (
    "Id" uuid PRIMARY KEY,
    "EffectiveFrom" timestamptz NOT NULL,
    "EffectiveTo" timestamptz NULL
);
CREATE TABLE public."Vendors" (
    "Id" uuid PRIMARY KEY,
    "IsBlacklisted" boolean NOT NULL DEFAULT false,
    "BlacklistedReason" text NULL,
    "TaxClearanceValidTo" timestamptz NULL,
    "RegistrationValidTo" timestamptz NULL
);
CREATE TABLE public."FundCentres" ("Id" uuid PRIMARY KEY, "CompanyId" uuid NOT NULL);
CREATE TABLE public."CostCentres" ("Id" uuid PRIMARY KEY, "CompanyId" uuid NOT NULL);
CREATE TABLE public."GlAccounts" ("Id" uuid PRIMARY KEY, "CompanyId" uuid NOT NULL);
CREATE TABLE public."ArInvoices" (
    "Id" uuid PRIMARY KEY, "CompanyId" uuid NOT NULL, "FundCentreId" uuid NULL,
    "VatOutputAccountId" uuid NULL
);
CREATE TABLE public."ApInvoices" (
    "Id" uuid PRIMARY KEY, "CompanyId" uuid NOT NULL, "FundCentreId" uuid NULL,
    "VatInputAccountId" uuid NULL, "WhtPayableAccountId" uuid NULL
);
CREATE TABLE public."ArInvoiceLines" (
    "Id" uuid PRIMARY KEY, "ArInvoiceId" uuid NOT NULL, "CostCentreId" uuid NULL
);
CREATE TABLE public."ApInvoiceLines" (
    "Id" uuid PRIMARY KEY, "ApInvoiceId" uuid NOT NULL, "CostCentreId" uuid NULL
);
CREATE TABLE public."PurchaseOrders" ("Id" uuid PRIMARY KEY, "Currency" varchar(3) NULL);

ALTER TABLE public."ArInvoices"
    ADD CONSTRAINT "FK_ArInvoices_FundCentres_FundCentreId"
    FOREIGN KEY ("FundCentreId") REFERENCES public."FundCentres" ("Id") ON DELETE RESTRICT;
ALTER TABLE public."ArInvoiceLines"
    ADD CONSTRAINT "FK_ArInvoiceLines_CostCentres_CostCentreId"
    FOREIGN KEY ("CostCentreId") REFERENCES public."CostCentres" ("Id") ON DELETE RESTRICT;
ALTER TABLE public."ApInvoiceLines"
    ADD CONSTRAINT "FK_ApInvoiceLines_CostCentres_CostCentreId"
    FOREIGN KEY ("CostCentreId") REFERENCES public."CostCentres" ("Id") ON DELETE RESTRICT;

CREATE INDEX "IX_ArInvoices_FundCentreId" ON public."ArInvoices" ("FundCentreId");
CREATE INDEX "IX_ArInvoiceLines_CostCentreId" ON public."ArInvoiceLines" ("CostCentreId");
CREATE INDEX "IX_ApInvoiceLines_CostCentreId" ON public."ApInvoiceLines" ("CostCentreId");

CREATE OR REPLACE FUNCTION public.fn_guard_purchase_order_currency()
RETURNS trigger
LANGUAGE plpgsql
AS $proc$
BEGIN
    IF NEW."Currency" IS NOT NULL
       AND NEW."Currency" !~ '^[A-Z][A-Z][A-Z]$' THEN
        RAISE EXCEPTION 'Purchase order currency must be an uppercase three-letter ISO code.';
    END IF;
    IF TG_OP = 'UPDATE'
       AND OLD."Currency" IS NOT NULL
       AND NEW."Currency" IS DISTINCT FROM OLD."Currency" THEN
        RAISE EXCEPTION 'Purchase order currency is immutable once recorded.';
    END IF;
    RETURN NEW;
END;
$proc$;
CREATE TRIGGER "TR_PurchaseOrders_CurrencyImmutable"
BEFORE INSERT OR UPDATE ON public."PurchaseOrders"
FOR EACH ROW EXECUTE FUNCTION public.fn_guard_purchase_order_currency();

INSERT INTO public."Companies" ("Id", "TenantId") VALUES
    ('00000000-0000-0000-0000-000000000001', '00000000-0000-0000-0000-000000000011'),
    ('00000000-0000-0000-0000-000000000002', '00000000-0000-0000-0000-000000000012');
INSERT INTO public."FundCentres" ("Id", "CompanyId")
VALUES ('00000000-0000-0000-0000-000000000021', '00000000-0000-0000-0000-000000000001');
INSERT INTO public."CostCentres" ("Id", "CompanyId")
VALUES ('00000000-0000-0000-0000-000000000031', '00000000-0000-0000-0000-000000000001');
INSERT INTO public."GlAccounts" ("Id", "CompanyId")
VALUES ('00000000-0000-0000-0000-000000000041', '00000000-0000-0000-0000-000000000001');
INSERT INTO public."ArInvoices" ("Id", "CompanyId", "FundCentreId", "VatOutputAccountId")
VALUES ('00000000-0000-0000-0000-000000000051', '00000000-0000-0000-0000-000000000001',
        '00000000-0000-0000-0000-000000000021', '00000000-0000-0000-0000-000000000041');
INSERT INTO public."ApInvoices" ("Id", "CompanyId", "FundCentreId", "VatInputAccountId", "WhtPayableAccountId")
VALUES ('00000000-0000-0000-0000-000000000061', '00000000-0000-0000-0000-000000000001',
        '00000000-0000-0000-0000-000000000021', '00000000-0000-0000-0000-000000000041',
        '00000000-0000-0000-0000-000000000041');
INSERT INTO public."ArInvoiceLines" ("Id", "ArInvoiceId", "CostCentreId")
VALUES ('00000000-0000-0000-0000-000000000071', '00000000-0000-0000-0000-000000000051',
        '00000000-0000-0000-0000-000000000031');
INSERT INTO public."ApInvoiceLines" ("Id", "ApInvoiceId", "CostCentreId")
VALUES ('00000000-0000-0000-0000-000000000081', '00000000-0000-0000-0000-000000000061',
        '00000000-0000-0000-0000-000000000031');
SQL

export PGDATABASE=apexerp_restore
export MIGRATION_REHEARSAL_CONFIRMATION=RESTORED_PRODUCTION_COPY_ONLY
export MIGRATION_REHEARSAL_DB_OWNER="$PGUSER"

psql --no-psqlrc --set=ON_ERROR_STOP=1 --host "$PGHOST" --port "$PGPORT" --username "$PGUSER" --dbname "$PGDATABASE" \
  --command 'DROP INDEX public."IX_ArInvoices_FundCentreId"'

if bash "$ROOT/scripts/reconcile-production-migration-history.sh" > /tmp/apexerp-reconcile-negative.log 2>&1; then
  echo "FAIL: migration reconciliation accepted a missing production index" >&2
  cat /tmp/apexerp-reconcile-negative.log >&2
  exit 1
fi

history_after_rejection="$(psql --no-psqlrc --tuples-only --no-align --host "$PGHOST" --port "$PGPORT" --username "$PGUSER" --dbname "$PGDATABASE" --command 'SELECT count(*) FROM public."__EFMigrationsHistory"')"
[[ "$history_after_rejection" == "10" ]] || {
  echo "FAIL: failed reconciliation changed migration history (found $history_after_rejection rows)" >&2
  exit 1
}

psql --no-psqlrc --set=ON_ERROR_STOP=1 --host "$PGHOST" --port "$PGPORT" --username "$PGUSER" --dbname "$PGDATABASE" \
  --command 'CREATE INDEX "IX_ArInvoices_FundCentreId" ON public."ArInvoices" ("FundCentreId")'

# The payroll currency migration must not be reconciled when historical runs exist.
psql --no-psqlrc --set=ON_ERROR_STOP=1 --host "$PGHOST" --port "$PGPORT" --username "$PGUSER" --dbname "$PGDATABASE" \
  --command "INSERT INTO public.\"PayrollRuns\" (\"Id\",\"Currency\") VALUES ('00000000-0000-0000-0000-000000000091','USD')"
if bash "$ROOT/scripts/reconcile-production-migration-history.sh" > /tmp/apexerp-reconcile-payroll.log 2>&1; then
  echo "FAIL: reconciliation accepted populated historical payroll runs" >&2
  exit 1
fi
grep -q 'PayrollRuns contains 1 rows' /tmp/apexerp-reconcile-payroll.log
psql --no-psqlrc --set=ON_ERROR_STOP=1 --host "$PGHOST" --port "$PGPORT" --username "$PGUSER" --dbname "$PGDATABASE" \
  --command 'DELETE FROM public."PayrollRuns"'
history_after_payroll_rejection="$(psql --no-psqlrc --tuples-only --no-align --host "$PGHOST" --port "$PGPORT" --username "$PGUSER" --dbname "$PGDATABASE" --command 'SELECT count(*) FROM public."__EFMigrationsHistory"')"
[[ "$history_after_payroll_rejection" == "10" ]] || { echo "FAIL: payroll rejection changed migration history" >&2; exit 1; }

# A cross-company posting-account reference must also stop reconciliation.
psql --no-psqlrc --set=ON_ERROR_STOP=1 --host "$PGHOST" --port "$PGPORT" --username "$PGUSER" --dbname "$PGDATABASE" \
  --command "UPDATE public.\"GlAccounts\" SET \"CompanyId\" = '00000000-0000-0000-0000-000000000002'"
if bash "$ROOT/scripts/reconcile-production-migration-history.sh" > /tmp/apexerp-reconcile-company.log 2>&1; then
  echo "FAIL: reconciliation accepted a cross-company invoice account reference" >&2
  exit 1
fi
grep -q 'Invoice company-scope preflight found' /tmp/apexerp-reconcile-company.log
psql --no-psqlrc --set=ON_ERROR_STOP=1 --host "$PGHOST" --port "$PGPORT" --username "$PGUSER" --dbname "$PGDATABASE" \
  --command "UPDATE public.\"GlAccounts\" SET \"CompanyId\" = '00000000-0000-0000-0000-000000000001'"
history_after_company_rejection="$(psql --no-psqlrc --tuples-only --no-align --host "$PGHOST" --port "$PGPORT" --username "$PGUSER" --dbname "$PGDATABASE" --command 'SELECT count(*) FROM public."__EFMigrationsHistory"')"
[[ "$history_after_company_rejection" == "10" ]] || { echo "FAIL: company-scope rejection changed migration history" >&2; exit 1; }

bash "$ROOT/scripts/reconcile-production-migration-history.sh"

history_after_success="$(psql --no-psqlrc --tuples-only --no-align --host "$PGHOST" --port "$PGPORT" --username "$PGUSER" --dbname "$PGDATABASE" --command 'SELECT count(*) FROM public."__EFMigrationsHistory"')"
[[ "$history_after_success" == "19" ]] || {
  echo "FAIL: expected 19 history rows after successful legacy reconciliation, found $history_after_success" >&2
  exit 1
}

# A restored production backup can be one migration behind. Validate the
# exact inventory prefix without modifying its history before testing the
# complete history below.
while IFS= read -r migration_id; do
  psql --no-psqlrc --set=ON_ERROR_STOP=1 --host "$PGHOST" --port "$PGPORT" --username "$PGUSER" --dbname "$PGDATABASE" \
    --command "INSERT INTO public.\\"__EFMigrationsHistory\\" (\\"MigrationId\\",\\"ProductVersion\\") VALUES ('$migration_id','8.0.10') ON CONFLICT (\\"MigrationId\\") DO NOTHING" >/dev/null
done < <(jq -r '.migrations[:-1][].migrationId' "$ROOT/docs/release-evidence/migration-operation-inventory-2026-12-13.json")
expected_partial_count="$(($(jq -r '.migrationIdCount' "$ROOT/docs/release-evidence/migration-operation-inventory-2026-12-13.json") - 1))"
history_before_partial_validation="$(psql --no-psqlrc --tuples-only --no-align --host "$PGHOST" --port "$PGPORT" --username "$PGUSER" --dbname "$PGDATABASE" --command 'SELECT count(*) FROM public."__EFMigrationsHistory"')"
[[ "$history_before_partial_validation" == "$expected_partial_count" ]] || { echo "FAIL: partial migration fixture count is incorrect" >&2; exit 1; }
bash "$ROOT/scripts/reconcile-production-migration-history.sh"
history_after_partial_validation="$(psql --no-psqlrc --tuples-only --no-align --host "$PGHOST" --port "$PGPORT" --username "$PGUSER" --dbname "$PGDATABASE" --command 'SELECT count(*) FROM public."__EFMigrationsHistory"')"
[[ "$history_after_partial_validation" == "$history_before_partial_validation" ]] || { echo "FAIL: partial migration-history validation changed existing rows" >&2; exit 1; }

# Complete history is then tested without rewriting any existing row.
while IFS= read -r migration_id; do
  [[ "$migration_id" =~ ^[0-9]{14}_[A-Za-z0-9_]+$ ]] || {
    echo "FAIL: invalid migration ID in reviewed inventory" >&2; exit 1;
  }
  psql --no-psqlrc --set=ON_ERROR_STOP=1 --host "$PGHOST" --port "$PGPORT" --username "$PGUSER" --dbname "$PGDATABASE" \
    --command "INSERT INTO public.\"__EFMigrationsHistory\" (\"MigrationId\",\"ProductVersion\") VALUES ('$migration_id','8.0.10') ON CONFLICT (\"MigrationId\") DO NOTHING" >/dev/null
done < <(jq -r '.migrations[].migrationId' "$ROOT/docs/release-evidence/migration-operation-inventory-2026-12-13.json")

history_before_complete_validation="$(psql --no-psqlrc --tuples-only --no-align --host "$PGHOST" --port "$PGPORT" --username "$PGUSER" --dbname "$PGDATABASE" --command 'SELECT count(*) FROM public."__EFMigrationsHistory"')"
expected_complete_count="$(jq -r '.migrationIdCount' "$ROOT/docs/release-evidence/migration-operation-inventory-2026-12-13.json")"
[[ "$history_before_complete_validation" == "$expected_complete_count" ]] || {
  echo "FAIL: complete migration fixture does not match inventory count" >&2; exit 1;
}
bash "$ROOT/scripts/reconcile-production-migration-history.sh"
history_after_complete_validation="$(psql --no-psqlrc --tuples-only --no-align --host "$PGHOST" --port "$PGPORT" --username "$PGUSER" --dbname "$PGDATABASE" --command 'SELECT count(*) FROM public."__EFMigrationsHistory"')"
[[ "$history_after_complete_validation" == "$history_before_complete_validation" ]] || {
  echo "FAIL: complete migration-history validation changed the existing rows" >&2; exit 1;
}

echo "PASS: legacy reconciliation, partial-prefix and complete inventory history validation, missing schema effects, populated payroll history and cross-company references are all fail-closed and isolated."
