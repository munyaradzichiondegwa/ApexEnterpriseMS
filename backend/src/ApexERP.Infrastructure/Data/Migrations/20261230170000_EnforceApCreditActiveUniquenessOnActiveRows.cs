using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations
{
    [DbContext(typeof(ApexErpDbContext))]
    [Migration("20261230170000_EnforceApCreditActiveUniquenessOnActiveRows")]
    public partial class EnforceApCreditActiveUniquenessOnActiveRows : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
CREATE OR REPLACE FUNCTION fn_guard_ap_supplier_credit_note_company()
            RETURNS trigger LANGUAGE plpgsql AS $function$
            DECLARE v_company uuid;
            BEGIN
                SELECT "CompanyId" INTO v_company FROM "Suppliers" WHERE "Id" = NEW."SupplierId";
                IF NOT FOUND OR v_company IS DISTINCT FROM NEW."CompanyId" THEN
                    RAISE EXCEPTION 'AP supplier credit note supplier must belong to the same company.';
                END IF;
                SELECT "CompanyId" INTO v_company FROM "SupplierReturns" WHERE "Id" = NEW."SupplierReturnId";
                IF NOT FOUND OR v_company IS DISTINCT FROM NEW."CompanyId" THEN
                    RAISE EXCEPTION 'AP supplier credit note return must belong to the same company.';
                END IF;
                SELECT "CompanyId" INTO v_company FROM "ApInvoices" WHERE "Id" = NEW."ApInvoiceId";
                IF NOT FOUND OR v_company IS DISTINCT FROM NEW."CompanyId" THEN
                    RAISE EXCEPTION 'AP supplier credit note source invoice must belong to the same company.';
                END IF;
                SELECT "CompanyId" INTO v_company FROM "GlAccounts" WHERE "Id" = NEW."ApControlAccountId";
                IF NOT FOUND OR v_company IS DISTINCT FROM NEW."CompanyId" THEN
                    RAISE EXCEPTION 'AP supplier credit note control account must belong to the same company.';
                END IF;
                IF NEW."Status" <> 2 AND EXISTS (SELECT 1 FROM "ApSupplierCreditNotes" n
                    WHERE n."CompanyId" = NEW."CompanyId" AND n."SupplierReturnId" = NEW."SupplierReturnId"
                      AND n."ApInvoiceId" = NEW."ApInvoiceId" AND n."Status" <> 2 AND n."Id" <> NEW."Id") THEN
                    RAISE EXCEPTION 'Only one active AP supplier credit note is allowed per supplier return and source invoice.';
                END IF;
                IF NEW."WhtPayableAccountId" IS NOT NULL THEN
                    SELECT "CompanyId" INTO v_company FROM "GlAccounts" WHERE "Id" = NEW."WhtPayableAccountId";
                    IF NOT FOUND OR v_company IS DISTINCT FROM NEW."CompanyId" THEN
                        RAISE EXCEPTION 'AP supplier credit note WHT account must belong to the same company.';
                    END IF;
                END IF;
                IF NEW."JournalEntryId" IS NOT NULL THEN
                    SELECT "CompanyId" INTO v_company FROM "JournalEntries" WHERE "Id" = NEW."JournalEntryId";
                    IF NOT FOUND OR v_company IS DISTINCT FROM NEW."CompanyId" THEN
                        RAISE EXCEPTION 'AP supplier credit note journal must belong to the same company.';
                    END IF;
                END IF;
                IF NEW."ReversalJournalEntryId" IS NOT NULL THEN
                    SELECT "CompanyId" INTO v_company FROM "JournalEntries" WHERE "Id" = NEW."ReversalJournalEntryId";
                    IF NOT FOUND OR v_company IS DISTINCT FROM NEW."CompanyId" THEN
                        RAISE EXCEPTION 'AP supplier credit note reversal journal must belong to the same company.';
                    END IF;
                END IF;
                IF NEW."SourceWhtTaxComponentId" IS NOT NULL AND NOT EXISTS (
                    SELECT 1 FROM "InvoiceTaxComponents" t
                    WHERE t."Id" = NEW."SourceWhtTaxComponentId" AND t."CompanyId" = NEW."CompanyId"
                      AND t."InvoiceKind" = 'AP' AND t."InvoiceId" = NEW."ApInvoiceId" AND t."TaxType" = 1
                ) THEN
                    RAISE EXCEPTION 'AP supplier credit note WHT source must be the same-company source invoice WHT component.';
                END IF;
                IF NEW."FundCentreId" IS NOT NULL AND NOT EXISTS (
                    SELECT 1 FROM "FundCentres" f WHERE f."Id" = NEW."FundCentreId" AND f."CompanyId" = NEW."CompanyId"
                ) THEN
                    RAISE EXCEPTION 'AP supplier credit note fund centre must belong to the same company.';
                END IF;
                IF NEW."GrantId" IS NOT NULL AND NOT EXISTS (
                    SELECT 1 FROM "Grants" g WHERE g."Id" = NEW."GrantId" AND g."CompanyId" = NEW."CompanyId"
                ) THEN
                    RAISE EXCEPTION 'AP supplier credit note grant must belong to the same company.';
                END IF;
                IF NEW."ProjectId" IS NOT NULL AND NOT EXISTS (
                    SELECT 1 FROM "Projects" p WHERE p."Id" = NEW."ProjectId" AND p."CompanyId" = NEW."CompanyId"
                ) THEN
                    RAISE EXCEPTION 'AP supplier credit note project must belong to the same company.';
                END IF;
                RETURN NEW;
            END;
            $function$;
""");
            // The trigger provides descriptive integrity errors; the filtered unique index is the
            // concurrency-safe backstop when two independent sessions create credits simultaneously.
            migrationBuilder.Sql("""
DROP INDEX IF EXISTS "IX_ApSupplierCreditNotes_CompanyId_SupplierReturnId_ApInvoiceId";
CREATE UNIQUE INDEX "IX_ApSupplierCreditNotes_CompanyId_SupplierReturnId_ApInvoiceId"
    ON "ApSupplierCreditNotes" ("CompanyId", "SupplierReturnId", "ApInvoiceId")
    WHERE "Status" <> 2;
""");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
CREATE OR REPLACE FUNCTION fn_guard_ap_supplier_credit_note_company()
            RETURNS trigger LANGUAGE plpgsql AS $function$
            DECLARE v_company uuid;
            BEGIN
                SELECT "CompanyId" INTO v_company FROM "Suppliers" WHERE "Id" = NEW."SupplierId";
                IF NOT FOUND OR v_company IS DISTINCT FROM NEW."CompanyId" THEN
                    RAISE EXCEPTION 'AP supplier credit note supplier must belong to the same company.';
                END IF;
                SELECT "CompanyId" INTO v_company FROM "SupplierReturns" WHERE "Id" = NEW."SupplierReturnId";
                IF NOT FOUND OR v_company IS DISTINCT FROM NEW."CompanyId" THEN
                    RAISE EXCEPTION 'AP supplier credit note return must belong to the same company.';
                END IF;
                SELECT "CompanyId" INTO v_company FROM "ApInvoices" WHERE "Id" = NEW."ApInvoiceId";
                IF NOT FOUND OR v_company IS DISTINCT FROM NEW."CompanyId" THEN
                    RAISE EXCEPTION 'AP supplier credit note source invoice must belong to the same company.';
                END IF;
                SELECT "CompanyId" INTO v_company FROM "GlAccounts" WHERE "Id" = NEW."ApControlAccountId";
                IF NOT FOUND OR v_company IS DISTINCT FROM NEW."CompanyId" THEN
                    RAISE EXCEPTION 'AP supplier credit note control account must belong to the same company.';
                END IF;
                IF EXISTS (SELECT 1 FROM "ApSupplierCreditNotes" n
                    WHERE n."CompanyId" = NEW."CompanyId" AND n."SupplierReturnId" = NEW."SupplierReturnId"
                      AND n."ApInvoiceId" = NEW."ApInvoiceId" AND n."Status" <> 2 AND n."Id" <> NEW."Id") THEN
                    RAISE EXCEPTION 'Only one active AP supplier credit note is allowed per supplier return and source invoice.';
                END IF;
                IF NEW."WhtPayableAccountId" IS NOT NULL THEN
                    SELECT "CompanyId" INTO v_company FROM "GlAccounts" WHERE "Id" = NEW."WhtPayableAccountId";
                    IF NOT FOUND OR v_company IS DISTINCT FROM NEW."CompanyId" THEN
                        RAISE EXCEPTION 'AP supplier credit note WHT account must belong to the same company.';
                    END IF;
                END IF;
                IF NEW."JournalEntryId" IS NOT NULL THEN
                    SELECT "CompanyId" INTO v_company FROM "JournalEntries" WHERE "Id" = NEW."JournalEntryId";
                    IF NOT FOUND OR v_company IS DISTINCT FROM NEW."CompanyId" THEN
                        RAISE EXCEPTION 'AP supplier credit note journal must belong to the same company.';
                    END IF;
                END IF;
                IF NEW."ReversalJournalEntryId" IS NOT NULL THEN
                    SELECT "CompanyId" INTO v_company FROM "JournalEntries" WHERE "Id" = NEW."ReversalJournalEntryId";
                    IF NOT FOUND OR v_company IS DISTINCT FROM NEW."CompanyId" THEN
                        RAISE EXCEPTION 'AP supplier credit note reversal journal must belong to the same company.';
                    END IF;
                END IF;
                IF NEW."SourceWhtTaxComponentId" IS NOT NULL AND NOT EXISTS (
                    SELECT 1 FROM "InvoiceTaxComponents" t
                    WHERE t."Id" = NEW."SourceWhtTaxComponentId" AND t."CompanyId" = NEW."CompanyId"
                      AND t."InvoiceKind" = 'AP' AND t."InvoiceId" = NEW."ApInvoiceId" AND t."TaxType" = 1
                ) THEN
                    RAISE EXCEPTION 'AP supplier credit note WHT source must be the same-company source invoice WHT component.';
                END IF;
                IF NEW."FundCentreId" IS NOT NULL AND NOT EXISTS (
                    SELECT 1 FROM "FundCentres" f WHERE f."Id" = NEW."FundCentreId" AND f."CompanyId" = NEW."CompanyId"
                ) THEN
                    RAISE EXCEPTION 'AP supplier credit note fund centre must belong to the same company.';
                END IF;
                IF NEW."GrantId" IS NOT NULL AND NOT EXISTS (
                    SELECT 1 FROM "Grants" g WHERE g."Id" = NEW."GrantId" AND g."CompanyId" = NEW."CompanyId"
                ) THEN
                    RAISE EXCEPTION 'AP supplier credit note grant must belong to the same company.';
                END IF;
                IF NEW."ProjectId" IS NOT NULL AND NOT EXISTS (
                    SELECT 1 FROM "Projects" p WHERE p."Id" = NEW."ProjectId" AND p."CompanyId" = NEW."CompanyId"
                ) THEN
                    RAISE EXCEPTION 'AP supplier credit note project must belong to the same company.';
                END IF;
                RETURN NEW;
            END;
            $function$;
""");
            migrationBuilder.Sql("""
DROP INDEX IF EXISTS "IX_ApSupplierCreditNotes_CompanyId_SupplierReturnId_ApInvoiceId";
CREATE INDEX "IX_ApSupplierCreditNotes_CompanyId_SupplierReturnId_ApInvoiceId"
    ON "ApSupplierCreditNotes" ("CompanyId", "SupplierReturnId", "ApInvoiceId");
""");
        }
    }
}
