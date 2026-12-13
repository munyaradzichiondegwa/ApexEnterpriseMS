using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261211130000_EnforceInvoiceCompanyScopedReferences")]
public sealed class EnforceInvoiceCompanyScopedReferences : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $$
            BEGIN
                IF EXISTS (
                    SELECT 1 FROM public."ArInvoices" i
                    LEFT JOIN public."FundCentres" f ON f."Id" = i."FundCentreId"
                    WHERE i."FundCentreId" IS NOT NULL
                      AND (f."Id" IS NULL OR f."CompanyId" IS DISTINCT FROM i."CompanyId")
                ) THEN
                    RAISE EXCEPTION 'AR invoices contain missing or cross-company fund-centre references.';
                END IF;

                IF EXISTS (
                    SELECT 1 FROM public."ApInvoices" i
                    LEFT JOIN public."FundCentres" f ON f."Id" = i."FundCentreId"
                    WHERE i."FundCentreId" IS NOT NULL
                      AND (f."Id" IS NULL OR f."CompanyId" IS DISTINCT FROM i."CompanyId")
                ) THEN
                    RAISE EXCEPTION 'AP invoices contain missing or cross-company fund-centre references.';
                END IF;

                IF EXISTS (
                    SELECT 1 FROM public."ArInvoices" i
                    LEFT JOIN public."GlAccounts" g ON g."Id" = i."VatOutputAccountId"
                    WHERE i."VatOutputAccountId" IS NOT NULL
                      AND (g."Id" IS NULL OR g."CompanyId" IS DISTINCT FROM i."CompanyId")
                ) THEN
                    RAISE EXCEPTION 'AR invoices contain missing or cross-company VAT-output account references.';
                END IF;

                IF EXISTS (
                    SELECT 1 FROM public."ApInvoices" i
                    LEFT JOIN public."GlAccounts" g ON g."Id" = i."VatInputAccountId"
                    WHERE i."VatInputAccountId" IS NOT NULL
                      AND (g."Id" IS NULL OR g."CompanyId" IS DISTINCT FROM i."CompanyId")
                ) THEN
                    RAISE EXCEPTION 'AP invoices contain missing or cross-company VAT-input account references.';
                END IF;

                IF EXISTS (
                    SELECT 1 FROM public."ApInvoices" i
                    LEFT JOIN public."GlAccounts" g ON g."Id" = i."WhtPayableAccountId"
                    WHERE i."WhtPayableAccountId" IS NOT NULL
                      AND (g."Id" IS NULL OR g."CompanyId" IS DISTINCT FROM i."CompanyId")
                ) THEN
                    RAISE EXCEPTION 'AP invoices contain missing or cross-company WHT-payable account references.';
                END IF;

                IF EXISTS (
                    SELECT 1 FROM public."ArInvoiceLines" l
                    JOIN public."ArInvoices" i ON i."Id" = l."ArInvoiceId"
                    LEFT JOIN public."CostCentres" c ON c."Id" = l."CostCentreId"
                    WHERE l."CostCentreId" IS NOT NULL
                      AND (c."Id" IS NULL OR c."CompanyId" IS DISTINCT FROM i."CompanyId")
                ) THEN
                    RAISE EXCEPTION 'AR invoice lines contain missing or cross-company cost-centre references.';
                END IF;

                IF EXISTS (
                    SELECT 1 FROM public."ApInvoiceLines" l
                    JOIN public."ApInvoices" i ON i."Id" = l."ApInvoiceId"
                    LEFT JOIN public."CostCentres" c ON c."Id" = l."CostCentreId"
                    WHERE l."CostCentreId" IS NOT NULL
                      AND (c."Id" IS NULL OR c."CompanyId" IS DISTINCT FROM i."CompanyId")
                ) THEN
                    RAISE EXCEPTION 'AP invoice lines contain missing or cross-company cost-centre references.';
                END IF;
            END $$;

            ALTER TABLE public."ApInvoices"
                ADD CONSTRAINT "FK_ApInvoices_FundCentres_FundCentreId"
                FOREIGN KEY ("FundCentreId") REFERENCES public."FundCentres" ("Id")
                ON DELETE RESTRICT DEFERRABLE INITIALLY DEFERRED;

            ALTER TABLE public."ArInvoices"
                ADD CONSTRAINT "FK_ArInvoices_GlAccounts_VatOutputAccountId"
                FOREIGN KEY ("VatOutputAccountId") REFERENCES public."GlAccounts" ("Id")
                ON DELETE RESTRICT DEFERRABLE INITIALLY DEFERRED;

            ALTER TABLE public."ApInvoices"
                ADD CONSTRAINT "FK_ApInvoices_GlAccounts_VatInputAccountId"
                FOREIGN KEY ("VatInputAccountId") REFERENCES public."GlAccounts" ("Id")
                ON DELETE RESTRICT DEFERRABLE INITIALLY DEFERRED;

            ALTER TABLE public."ApInvoices"
                ADD CONSTRAINT "FK_ApInvoices_GlAccounts_WhtPayableAccountId"
                FOREIGN KEY ("WhtPayableAccountId") REFERENCES public."GlAccounts" ("Id")
                ON DELETE RESTRICT DEFERRABLE INITIALLY DEFERRED;

            CREATE INDEX "IX_ApInvoices_FundCentreId" ON public."ApInvoices" ("FundCentreId");
            CREATE INDEX "IX_ArInvoices_VatOutputAccountId" ON public."ArInvoices" ("VatOutputAccountId");
            CREATE INDEX "IX_ApInvoices_VatInputAccountId" ON public."ApInvoices" ("VatInputAccountId");
            CREATE INDEX "IX_ApInvoices_WhtPayableAccountId" ON public."ApInvoices" ("WhtPayableAccountId");

            CREATE OR REPLACE FUNCTION public.apex_validate_ar_invoice_company_references()
            RETURNS trigger
            LANGUAGE plpgsql
            AS $fn$
            DECLARE
                reference_company uuid;
            BEGIN
                IF NEW."FundCentreId" IS NOT NULL THEN
                    SELECT f."CompanyId" INTO reference_company
                    FROM public."FundCentres" f
                    WHERE f."Id" = NEW."FundCentreId"
                    FOR SHARE;
                    IF NOT FOUND THEN
                        RAISE EXCEPTION 'AR invoice fund centre does not exist.'
                            USING ERRCODE = '23503';
                    END IF;
                    IF reference_company IS DISTINCT FROM NEW."CompanyId" THEN
                        RAISE EXCEPTION 'AR invoice fund centre must belong to the invoice company.'
                            USING ERRCODE = '23514';
                    END IF;
                END IF;

                IF NEW."VatOutputAccountId" IS NOT NULL THEN
                    SELECT g."CompanyId" INTO reference_company
                    FROM public."GlAccounts" g
                    WHERE g."Id" = NEW."VatOutputAccountId"
                    FOR SHARE;
                    IF NOT FOUND THEN
                        RAISE EXCEPTION 'AR invoice VAT-output account does not exist.'
                            USING ERRCODE = '23503';
                    END IF;
                    IF reference_company IS DISTINCT FROM NEW."CompanyId" THEN
                        RAISE EXCEPTION 'AR invoice VAT-output account must belong to the invoice company.'
                            USING ERRCODE = '23514';
                    END IF;
                END IF;
                RETURN NEW;
            END;
            $fn$;

            CREATE OR REPLACE FUNCTION public.apex_validate_ap_invoice_company_references()
            RETURNS trigger
            LANGUAGE plpgsql
            AS $fn$
            DECLARE
                reference_company uuid;
            BEGIN
                IF NEW."FundCentreId" IS NOT NULL THEN
                    SELECT f."CompanyId" INTO reference_company
                    FROM public."FundCentres" f
                    WHERE f."Id" = NEW."FundCentreId"
                    FOR SHARE;
                    IF NOT FOUND THEN
                        RAISE EXCEPTION 'AP invoice fund centre does not exist.'
                            USING ERRCODE = '23503';
                    END IF;
                    IF reference_company IS DISTINCT FROM NEW."CompanyId" THEN
                        RAISE EXCEPTION 'AP invoice fund centre must belong to the invoice company.'
                            USING ERRCODE = '23514';
                    END IF;
                END IF;

                IF NEW."VatInputAccountId" IS NOT NULL THEN
                    SELECT g."CompanyId" INTO reference_company
                    FROM public."GlAccounts" g
                    WHERE g."Id" = NEW."VatInputAccountId"
                    FOR SHARE;
                    IF NOT FOUND THEN
                        RAISE EXCEPTION 'AP invoice VAT-input account does not exist.'
                            USING ERRCODE = '23503';
                    END IF;
                    IF reference_company IS DISTINCT FROM NEW."CompanyId" THEN
                        RAISE EXCEPTION 'AP invoice VAT-input account must belong to the invoice company.'
                            USING ERRCODE = '23514';
                    END IF;
                END IF;

                IF NEW."WhtPayableAccountId" IS NOT NULL THEN
                    SELECT g."CompanyId" INTO reference_company
                    FROM public."GlAccounts" g
                    WHERE g."Id" = NEW."WhtPayableAccountId"
                    FOR SHARE;
                    IF NOT FOUND THEN
                        RAISE EXCEPTION 'AP invoice WHT-payable account does not exist.'
                            USING ERRCODE = '23503';
                    END IF;
                    IF reference_company IS DISTINCT FROM NEW."CompanyId" THEN
                        RAISE EXCEPTION 'AP invoice WHT-payable account must belong to the invoice company.'
                            USING ERRCODE = '23514';
                    END IF;
                END IF;
                RETURN NEW;
            END;
            $fn$;

            CREATE OR REPLACE FUNCTION public.apex_validate_ar_invoice_line_cost_centre_company()
            RETURNS trigger
            LANGUAGE plpgsql
            AS $fn$
            DECLARE
                invoice_company uuid;
                cost_centre_company uuid;
            BEGIN
                IF NEW."CostCentreId" IS NULL THEN
                    RETURN NEW;
                END IF;

                SELECT i."CompanyId" INTO invoice_company
                FROM public."ArInvoices" i
                WHERE i."Id" = NEW."ArInvoiceId"
                FOR SHARE;
                IF NOT FOUND THEN
                    RAISE EXCEPTION 'AR invoice line parent invoice does not exist.'
                        USING ERRCODE = '23503';
                END IF;

                SELECT c."CompanyId" INTO cost_centre_company
                FROM public."CostCentres" c
                WHERE c."Id" = NEW."CostCentreId"
                FOR SHARE;
                IF NOT FOUND THEN
                    RAISE EXCEPTION 'AR invoice line cost centre does not exist.'
                        USING ERRCODE = '23503';
                END IF;

                IF cost_centre_company IS DISTINCT FROM invoice_company THEN
                    RAISE EXCEPTION 'AR invoice line cost centre must belong to the parent invoice company.'
                        USING ERRCODE = '23514';
                END IF;
                RETURN NEW;
            END;
            $fn$;

            CREATE OR REPLACE FUNCTION public.apex_validate_ap_invoice_line_cost_centre_company()
            RETURNS trigger
            LANGUAGE plpgsql
            AS $fn$
            DECLARE
                invoice_company uuid;
                cost_centre_company uuid;
            BEGIN
                IF NEW."CostCentreId" IS NULL THEN
                    RETURN NEW;
                END IF;

                SELECT i."CompanyId" INTO invoice_company
                FROM public."ApInvoices" i
                WHERE i."Id" = NEW."ApInvoiceId"
                FOR SHARE;
                IF NOT FOUND THEN
                    RAISE EXCEPTION 'AP invoice line parent invoice does not exist.'
                        USING ERRCODE = '23503';
                END IF;

                SELECT c."CompanyId" INTO cost_centre_company
                FROM public."CostCentres" c
                WHERE c."Id" = NEW."CostCentreId"
                FOR SHARE;
                IF NOT FOUND THEN
                    RAISE EXCEPTION 'AP invoice line cost centre does not exist.'
                        USING ERRCODE = '23503';
                END IF;

                IF cost_centre_company IS DISTINCT FROM invoice_company THEN
                    RAISE EXCEPTION 'AP invoice line cost centre must belong to the parent invoice company.'
                        USING ERRCODE = '23514';
                END IF;
                RETURN NEW;
            END;
            $fn$;

            CREATE TRIGGER "TR_ArInvoices_ValidateCompanyReferences"
                BEFORE INSERT OR UPDATE OF "CompanyId", "FundCentreId", "VatOutputAccountId"
                ON public."ArInvoices"
                FOR EACH ROW EXECUTE FUNCTION public.apex_validate_ar_invoice_company_references();

            CREATE TRIGGER "TR_ApInvoices_ValidateCompanyReferences"
                BEFORE INSERT OR UPDATE OF "CompanyId", "FundCentreId", "VatInputAccountId", "WhtPayableAccountId"
                ON public."ApInvoices"
                FOR EACH ROW EXECUTE FUNCTION public.apex_validate_ap_invoice_company_references();

            CREATE TRIGGER "TR_ArInvoiceLines_ValidateCostCentreCompany"
                BEFORE INSERT OR UPDATE OF "ArInvoiceId", "CostCentreId"
                ON public."ArInvoiceLines"
                FOR EACH ROW EXECUTE FUNCTION public.apex_validate_ar_invoice_line_cost_centre_company();

            CREATE TRIGGER "TR_ApInvoiceLines_ValidateCostCentreCompany"
                BEFORE INSERT OR UPDATE OF "ApInvoiceId", "CostCentreId"
                ON public."ApInvoiceLines"
                FOR EACH ROW EXECUTE FUNCTION public.apex_validate_ap_invoice_line_cost_centre_company();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER IF EXISTS "TR_ApInvoiceLines_ValidateCostCentreCompany" ON public."ApInvoiceLines";
            DROP TRIGGER IF EXISTS "TR_ArInvoiceLines_ValidateCostCentreCompany" ON public."ArInvoiceLines";
            DROP TRIGGER IF EXISTS "TR_ApInvoices_ValidateCompanyReferences" ON public."ApInvoices";
            DROP TRIGGER IF EXISTS "TR_ArInvoices_ValidateCompanyReferences" ON public."ArInvoices";

            DROP FUNCTION IF EXISTS public.apex_validate_ap_invoice_line_cost_centre_company();
            DROP FUNCTION IF EXISTS public.apex_validate_ar_invoice_line_cost_centre_company();
            DROP FUNCTION IF EXISTS public.apex_validate_ap_invoice_company_references();
            DROP FUNCTION IF EXISTS public.apex_validate_ar_invoice_company_references();

            ALTER TABLE public."ApInvoices" DROP CONSTRAINT IF EXISTS "FK_ApInvoices_GlAccounts_WhtPayableAccountId";
            ALTER TABLE public."ApInvoices" DROP CONSTRAINT IF EXISTS "FK_ApInvoices_GlAccounts_VatInputAccountId";
            ALTER TABLE public."ArInvoices" DROP CONSTRAINT IF EXISTS "FK_ArInvoices_GlAccounts_VatOutputAccountId";
            ALTER TABLE public."ApInvoices" DROP CONSTRAINT IF EXISTS "FK_ApInvoices_FundCentres_FundCentreId";

            DROP INDEX IF EXISTS public."IX_ApInvoices_WhtPayableAccountId";
            DROP INDEX IF EXISTS public."IX_ApInvoices_VatInputAccountId";
            DROP INDEX IF EXISTS public."IX_ArInvoices_VatOutputAccountId";
            DROP INDEX IF EXISTS public."IX_ApInvoices_FundCentreId";
            """);
    }
}
