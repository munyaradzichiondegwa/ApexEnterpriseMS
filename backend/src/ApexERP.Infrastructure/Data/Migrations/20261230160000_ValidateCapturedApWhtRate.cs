using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations
{
    [DbContext(typeof(ApexErpDbContext))]
    [Migration("20261230160000_ValidateCapturedApWhtRate")]
    public partial class ValidateCapturedApWhtRate : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
CREATE OR REPLACE FUNCTION public.apex_validate_invoice_tax_component()
            RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            DECLARE
                v_invoice_company_id uuid;
                v_invoice_journal_entry_id uuid;
                v_invoice_status integer;
                v_invoice_date timestamptz;
                v_invoice_subtotal numeric;
                v_invoice_wht_amount numeric;
                v_supplier_id uuid;
                v_supplier_wht_rate numeric;
                v_invoice_line_tax_code_id uuid;
                v_invoice_line_subtotal numeric;
                v_invoice_line_vat numeric;
                v_mapping_tax_code_id uuid;
                v_mapping_tax_type integer;
                v_mapping_gl_account_id uuid;
                v_mapping_version integer;
                v_mapping_purpose text;
                v_mapping_status integer;
                v_mapping_effective_from timestamptz;
                v_mapping_effective_to timestamptz;
                v_journal_company_id uuid;
                v_journal_status integer;
                v_line_gl_account_id uuid;
                v_line_tax_code_id uuid;
                v_line_debit numeric;
                v_line_credit numeric;
                v_tax_code_rate numeric;
                v_tax_code_active boolean;
                v_tax_code_effective_from timestamptz;
                v_tax_code_effective_to timestamptz;
                v_component_total numeric;
                v_expected_purpose text;
            BEGIN
                IF NEW."InvoiceKind" = 'AR' THEN
                    SELECT i."CompanyId", i."JournalEntryId", i."Status", i."InvoiceDate"
                    INTO v_invoice_company_id, v_invoice_journal_entry_id, v_invoice_status, v_invoice_date
                    FROM public."ArInvoices" i
                    WHERE i."Id" = NEW."InvoiceId"
                    FOR UPDATE;

                    IF NOT FOUND OR v_invoice_company_id IS DISTINCT FROM NEW."CompanyId"
                       OR v_invoice_journal_entry_id IS DISTINCT FROM NEW."JournalEntryId"
                       OR v_invoice_status <> 1 THEN
                        RAISE EXCEPTION 'AR tax component must reference its posted invoice journal in the same company.'
                            USING ERRCODE = '23514';
                    END IF;

                    IF NEW."TaxType" <> 0 OR NEW."InvoiceLineId" IS NULL THEN
                        RAISE EXCEPTION 'AR tax components must represent VAT and reference an invoice line.'
                            USING ERRCODE = '23514';
                    END IF;

                    SELECT l."TaxCodeId", l."LineSubtotal", l."LineVat"
                    INTO v_invoice_line_tax_code_id, v_invoice_line_subtotal, v_invoice_line_vat
                    FROM public."ArInvoiceLines" l
                    WHERE l."Id" = NEW."InvoiceLineId"
                      AND l."ArInvoiceId" = NEW."InvoiceId"
                    FOR UPDATE;

                    IF NOT FOUND
                       OR v_invoice_line_tax_code_id IS DISTINCT FROM NEW."TaxCodeId"
                       OR v_invoice_line_subtotal IS DISTINCT FROM NEW."TaxableBase"
                       OR v_invoice_line_vat IS DISTINCT FROM NEW."Amount"
                       OR v_invoice_line_vat <= 0 THEN
                        RAISE EXCEPTION 'AR tax component must match the exact invoice-line tax code, base and VAT amount.'
                            USING ERRCODE = '23514';
                    END IF;

                    v_expected_purpose := 'AR-VAT-OUTPUT';

                ELSIF NEW."InvoiceKind" = 'AP' THEN
                    SELECT i."CompanyId", i."JournalEntryId", i."Status", i."InvoiceDate",
                           i."Subtotal", i."WhtAmount", i."SupplierId"
                    INTO v_invoice_company_id, v_invoice_journal_entry_id, v_invoice_status, v_invoice_date,
                         v_invoice_subtotal, v_invoice_wht_amount, v_supplier_id
                    FROM public."ApInvoices" i
                    WHERE i."Id" = NEW."InvoiceId"
                    FOR UPDATE;

                    IF NOT FOUND OR v_invoice_company_id IS DISTINCT FROM NEW."CompanyId"
                       OR v_invoice_journal_entry_id IS DISTINCT FROM NEW."JournalEntryId"
                       OR v_invoice_status <> 1 THEN
                        RAISE EXCEPTION 'AP tax component must reference its posted invoice journal in the same company.'
                            USING ERRCODE = '23514';
                    END IF;

                    IF NEW."TaxType" = 0 THEN
                        IF NEW."InvoiceLineId" IS NULL THEN
                            RAISE EXCEPTION 'AP VAT components must reference an invoice line.'
                                USING ERRCODE = '23514';
                        END IF;

                        SELECT l."TaxCodeId", l."LineSubtotal", l."LineVat"
                        INTO v_invoice_line_tax_code_id, v_invoice_line_subtotal, v_invoice_line_vat
                        FROM public."ApInvoiceLines" l
                        WHERE l."Id" = NEW."InvoiceLineId"
                          AND l."ApInvoiceId" = NEW."InvoiceId"
                        FOR UPDATE;

                        IF NOT FOUND
                           OR v_invoice_line_tax_code_id IS DISTINCT FROM NEW."TaxCodeId"
                           OR v_invoice_line_subtotal IS DISTINCT FROM NEW."TaxableBase"
                           OR v_invoice_line_vat IS DISTINCT FROM NEW."Amount"
                           OR v_invoice_line_vat <= 0 THEN
                            RAISE EXCEPTION 'AP VAT component must match the exact invoice-line tax code, base and VAT amount.'
                                USING ERRCODE = '23514';
                        END IF;

                        v_expected_purpose := 'AP-VAT-INPUT';

                    ELSIF NEW."TaxType" = 1 THEN
                        IF NEW."InvoiceLineId" IS NOT NULL THEN
                            RAISE EXCEPTION 'WHT tax components are invoice-level and cannot reference an AP invoice line.'
                                USING ERRCODE = '23514';
                        END IF;

                        -- The AP invoice captured its WHT amount when the draft was created.
                        -- Its tax component stores the effective captured rate; a later supplier
                        -- master-data edit must not rewrite or invalidate that historical invoice.
                        IF NEW."TaxableBase" IS DISTINCT FROM v_invoice_subtotal
                           OR NEW."Amount" IS DISTINCT FROM v_invoice_wht_amount
                           OR NEW."Rate" < 0
                           OR round(NEW."TaxableBase" * NEW."Rate", 6) IS DISTINCT FROM NEW."Amount" THEN
                            RAISE EXCEPTION 'AP WHT component must match the originating supplier rate and invoice totals.'
                                USING ERRCODE = '23514';
                        END IF;

                        v_expected_purpose := 'AP-WHT-PAYABLE';
                    ELSE
                        RAISE EXCEPTION 'AP invoice tax component type must be VAT or WHT.'
                            USING ERRCODE = '23514';
                    END IF;

                ELSE
                    RAISE EXCEPTION 'Invoice tax component kind must be AR or AP.'
                        USING ERRCODE = '23514';
                END IF;

                SELECT m."TaxCodeId", m."TaxType", m."GlAccountId", m."VersionNumber", m."Purpose",
                       m."Status", m."EffectiveFrom", m."EffectiveTo"
                INTO v_mapping_tax_code_id, v_mapping_tax_type, v_mapping_gl_account_id, v_mapping_version,
                     v_mapping_purpose, v_mapping_status, v_mapping_effective_from, v_mapping_effective_to
                FROM public."TaxAccountMappings" m
                WHERE m."Id" = NEW."TaxAccountMappingId"
                  AND m."CompanyId" = NEW."CompanyId"
                FOR SHARE;

                IF NOT FOUND
                   OR v_mapping_tax_code_id IS DISTINCT FROM NEW."TaxCodeId"
                   OR v_mapping_tax_type IS DISTINCT FROM NEW."TaxType"
                   OR v_mapping_gl_account_id IS DISTINCT FROM NEW."GlAccountId"
                   OR v_mapping_version IS DISTINCT FROM NEW."MappingVersionNumber"
                   OR v_mapping_purpose IS DISTINCT FROM v_expected_purpose
                   OR v_mapping_status <> 2
                   OR v_invoice_date < v_mapping_effective_from
                   OR (v_mapping_effective_to IS NOT NULL AND v_invoice_date >= v_mapping_effective_to) THEN
                    RAISE EXCEPTION 'Invoice tax component must match its exact approved, effective company-scoped tax mapping version.'
                        USING ERRCODE = '23514';
                END IF;

                IF NEW."TaxCodeId" IS NOT NULL THEN
                    SELECT t."Rate", t."IsActive", t."EffectiveFrom", t."EffectiveTo"
                    INTO v_tax_code_rate, v_tax_code_active, v_tax_code_effective_from, v_tax_code_effective_to
                    FROM public."TaxCodes" t
                    WHERE t."Id" = NEW."TaxCodeId"
                      AND t."CompanyId" = NEW."CompanyId"
                      AND t."Type" = NEW."TaxType"
                    FOR SHARE;

                    IF NOT FOUND OR NOT v_tax_code_active
                       OR v_invoice_date::date < v_tax_code_effective_from::date
                       OR (v_tax_code_effective_to IS NOT NULL
                           AND v_invoice_date::date > v_tax_code_effective_to::date)
                       OR v_tax_code_rate IS DISTINCT FROM NEW."Rate" THEN
                        RAISE EXCEPTION 'Invoice tax component must use an active, effective company tax code and its exact rate.'
                            USING ERRCODE = '23514';
                    END IF;
                ELSIF NEW."TaxType" <> 1 THEN
                    RAISE EXCEPTION 'VAT invoice tax components must identify a tax code.'
                        USING ERRCODE = '23514';
                END IF;

                IF NOT EXISTS (
                    SELECT 1 FROM public."GlAccounts" g
                    WHERE g."Id" = NEW."GlAccountId"
                      AND g."CompanyId" = NEW."CompanyId"
                ) THEN
                    RAISE EXCEPTION 'Invoice tax component GL account must belong to the same company.'
                        USING ERRCODE = '23514';
                END IF;

                SELECT j."CompanyId", j."Status"
                INTO v_journal_company_id, v_journal_status
                FROM public."JournalEntries" j
                WHERE j."Id" = NEW."JournalEntryId"
                FOR UPDATE;

                IF NOT FOUND OR v_journal_company_id IS DISTINCT FROM NEW."CompanyId"
                   OR v_journal_status <> 1 THEN
                    RAISE EXCEPTION 'Invoice tax component journal entry must be posted and belong to the same company.'
                        USING ERRCODE = '23514';
                END IF;

                SELECT l."GlAccountId", l."TaxCodeId", l."Debit", l."Credit"
                INTO v_line_gl_account_id, v_line_tax_code_id, v_line_debit, v_line_credit
                FROM public."JournalLines" l
                WHERE l."Id" = NEW."JournalLineId"
                  AND l."JournalEntryId" = NEW."JournalEntryId"
                FOR UPDATE;

                IF NOT FOUND
                   OR v_line_gl_account_id IS DISTINCT FROM NEW."GlAccountId"
                   OR v_line_tax_code_id IS DISTINCT FROM NEW."TaxCodeId" THEN
                    RAISE EXCEPTION 'Invoice tax component must reference the exact journal line, account and tax code.'
                        USING ERRCODE = '23514';
                END IF;

                SELECT COALESCE(SUM(c."Amount"), 0)
                INTO v_component_total
                FROM public."InvoiceTaxComponents" c
                WHERE c."CompanyId" = NEW."CompanyId"
                  AND c."InvoiceKind" = NEW."InvoiceKind"
                  AND c."InvoiceId" = NEW."InvoiceId"
                  AND c."JournalEntryId" = NEW."JournalEntryId"
                  AND c."JournalLineId" = NEW."JournalLineId";

                IF NEW."InvoiceKind" = 'AR' OR NEW."TaxType" = 1 THEN
                    IF v_line_credit - v_line_debit IS DISTINCT FROM v_component_total THEN
                        RAISE EXCEPTION 'Invoice tax components must reconcile exactly to the posted tax journal credit.'
                            USING ERRCODE = '23514';
                    END IF;
                ELSE
                    IF v_line_debit - v_line_credit IS DISTINCT FROM v_component_total THEN
                        RAISE EXCEPTION 'Invoice tax components must reconcile exactly to the posted VAT journal debit.'
                            USING ERRCODE = '23514';
                    END IF;
                END IF;

                RETURN NEW;
            END;
            $$;
""");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
CREATE OR REPLACE FUNCTION public.apex_validate_invoice_tax_component()
            RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            DECLARE
                v_invoice_company_id uuid;
                v_invoice_journal_entry_id uuid;
                v_invoice_status integer;
                v_invoice_date timestamptz;
                v_invoice_subtotal numeric;
                v_invoice_wht_amount numeric;
                v_supplier_id uuid;
                v_supplier_wht_rate numeric;
                v_invoice_line_tax_code_id uuid;
                v_invoice_line_subtotal numeric;
                v_invoice_line_vat numeric;
                v_mapping_tax_code_id uuid;
                v_mapping_tax_type integer;
                v_mapping_gl_account_id uuid;
                v_mapping_version integer;
                v_mapping_purpose text;
                v_mapping_status integer;
                v_mapping_effective_from timestamptz;
                v_mapping_effective_to timestamptz;
                v_journal_company_id uuid;
                v_journal_status integer;
                v_line_gl_account_id uuid;
                v_line_tax_code_id uuid;
                v_line_debit numeric;
                v_line_credit numeric;
                v_tax_code_rate numeric;
                v_tax_code_active boolean;
                v_tax_code_effective_from timestamptz;
                v_tax_code_effective_to timestamptz;
                v_component_total numeric;
                v_expected_purpose text;
            BEGIN
                IF NEW."InvoiceKind" = 'AR' THEN
                    SELECT i."CompanyId", i."JournalEntryId", i."Status", i."InvoiceDate"
                    INTO v_invoice_company_id, v_invoice_journal_entry_id, v_invoice_status, v_invoice_date
                    FROM public."ArInvoices" i
                    WHERE i."Id" = NEW."InvoiceId"
                    FOR UPDATE;

                    IF NOT FOUND OR v_invoice_company_id IS DISTINCT FROM NEW."CompanyId"
                       OR v_invoice_journal_entry_id IS DISTINCT FROM NEW."JournalEntryId"
                       OR v_invoice_status <> 1 THEN
                        RAISE EXCEPTION 'AR tax component must reference its posted invoice journal in the same company.'
                            USING ERRCODE = '23514';
                    END IF;

                    IF NEW."TaxType" <> 0 OR NEW."InvoiceLineId" IS NULL THEN
                        RAISE EXCEPTION 'AR tax components must represent VAT and reference an invoice line.'
                            USING ERRCODE = '23514';
                    END IF;

                    SELECT l."TaxCodeId", l."LineSubtotal", l."LineVat"
                    INTO v_invoice_line_tax_code_id, v_invoice_line_subtotal, v_invoice_line_vat
                    FROM public."ArInvoiceLines" l
                    WHERE l."Id" = NEW."InvoiceLineId"
                      AND l."ArInvoiceId" = NEW."InvoiceId"
                    FOR UPDATE;

                    IF NOT FOUND
                       OR v_invoice_line_tax_code_id IS DISTINCT FROM NEW."TaxCodeId"
                       OR v_invoice_line_subtotal IS DISTINCT FROM NEW."TaxableBase"
                       OR v_invoice_line_vat IS DISTINCT FROM NEW."Amount"
                       OR v_invoice_line_vat <= 0 THEN
                        RAISE EXCEPTION 'AR tax component must match the exact invoice-line tax code, base and VAT amount.'
                            USING ERRCODE = '23514';
                    END IF;

                    v_expected_purpose := 'AR-VAT-OUTPUT';

                ELSIF NEW."InvoiceKind" = 'AP' THEN
                    SELECT i."CompanyId", i."JournalEntryId", i."Status", i."InvoiceDate",
                           i."Subtotal", i."WhtAmount", i."SupplierId"
                    INTO v_invoice_company_id, v_invoice_journal_entry_id, v_invoice_status, v_invoice_date,
                         v_invoice_subtotal, v_invoice_wht_amount, v_supplier_id
                    FROM public."ApInvoices" i
                    WHERE i."Id" = NEW."InvoiceId"
                    FOR UPDATE;

                    IF NOT FOUND OR v_invoice_company_id IS DISTINCT FROM NEW."CompanyId"
                       OR v_invoice_journal_entry_id IS DISTINCT FROM NEW."JournalEntryId"
                       OR v_invoice_status <> 1 THEN
                        RAISE EXCEPTION 'AP tax component must reference its posted invoice journal in the same company.'
                            USING ERRCODE = '23514';
                    END IF;

                    IF NEW."TaxType" = 0 THEN
                        IF NEW."InvoiceLineId" IS NULL THEN
                            RAISE EXCEPTION 'AP VAT components must reference an invoice line.'
                                USING ERRCODE = '23514';
                        END IF;

                        SELECT l."TaxCodeId", l."LineSubtotal", l."LineVat"
                        INTO v_invoice_line_tax_code_id, v_invoice_line_subtotal, v_invoice_line_vat
                        FROM public."ApInvoiceLines" l
                        WHERE l."Id" = NEW."InvoiceLineId"
                          AND l."ApInvoiceId" = NEW."InvoiceId"
                        FOR UPDATE;

                        IF NOT FOUND
                           OR v_invoice_line_tax_code_id IS DISTINCT FROM NEW."TaxCodeId"
                           OR v_invoice_line_subtotal IS DISTINCT FROM NEW."TaxableBase"
                           OR v_invoice_line_vat IS DISTINCT FROM NEW."Amount"
                           OR v_invoice_line_vat <= 0 THEN
                            RAISE EXCEPTION 'AP VAT component must match the exact invoice-line tax code, base and VAT amount.'
                                USING ERRCODE = '23514';
                        END IF;

                        v_expected_purpose := 'AP-VAT-INPUT';

                    ELSIF NEW."TaxType" = 1 THEN
                        IF NEW."InvoiceLineId" IS NOT NULL THEN
                            RAISE EXCEPTION 'WHT tax components are invoice-level and cannot reference an AP invoice line.'
                                USING ERRCODE = '23514';
                        END IF;

                        SELECT s."WhtRate" INTO v_supplier_wht_rate
                        FROM public."Suppliers" s
                        WHERE s."Id" = v_supplier_id
                          AND s."CompanyId" = NEW."CompanyId"
                        FOR SHARE;

                        IF NOT FOUND
                           OR NEW."TaxableBase" IS DISTINCT FROM v_invoice_subtotal
                           OR NEW."Amount" IS DISTINCT FROM v_invoice_wht_amount
                           OR NEW."Rate" IS DISTINCT FROM v_supplier_wht_rate THEN
                            RAISE EXCEPTION 'AP WHT component must match the originating supplier rate and invoice totals.'
                                USING ERRCODE = '23514';
                        END IF;

                        v_expected_purpose := 'AP-WHT-PAYABLE';
                    ELSE
                        RAISE EXCEPTION 'AP invoice tax component type must be VAT or WHT.'
                            USING ERRCODE = '23514';
                    END IF;

                ELSE
                    RAISE EXCEPTION 'Invoice tax component kind must be AR or AP.'
                        USING ERRCODE = '23514';
                END IF;

                SELECT m."TaxCodeId", m."TaxType", m."GlAccountId", m."VersionNumber", m."Purpose",
                       m."Status", m."EffectiveFrom", m."EffectiveTo"
                INTO v_mapping_tax_code_id, v_mapping_tax_type, v_mapping_gl_account_id, v_mapping_version,
                     v_mapping_purpose, v_mapping_status, v_mapping_effective_from, v_mapping_effective_to
                FROM public."TaxAccountMappings" m
                WHERE m."Id" = NEW."TaxAccountMappingId"
                  AND m."CompanyId" = NEW."CompanyId"
                FOR SHARE;

                IF NOT FOUND
                   OR v_mapping_tax_code_id IS DISTINCT FROM NEW."TaxCodeId"
                   OR v_mapping_tax_type IS DISTINCT FROM NEW."TaxType"
                   OR v_mapping_gl_account_id IS DISTINCT FROM NEW."GlAccountId"
                   OR v_mapping_version IS DISTINCT FROM NEW."MappingVersionNumber"
                   OR v_mapping_purpose IS DISTINCT FROM v_expected_purpose
                   OR v_mapping_status <> 2
                   OR v_invoice_date < v_mapping_effective_from
                   OR (v_mapping_effective_to IS NOT NULL AND v_invoice_date >= v_mapping_effective_to) THEN
                    RAISE EXCEPTION 'Invoice tax component must match its exact approved, effective company-scoped tax mapping version.'
                        USING ERRCODE = '23514';
                END IF;

                IF NEW."TaxCodeId" IS NOT NULL THEN
                    SELECT t."Rate", t."IsActive", t."EffectiveFrom", t."EffectiveTo"
                    INTO v_tax_code_rate, v_tax_code_active, v_tax_code_effective_from, v_tax_code_effective_to
                    FROM public."TaxCodes" t
                    WHERE t."Id" = NEW."TaxCodeId"
                      AND t."CompanyId" = NEW."CompanyId"
                      AND t."Type" = NEW."TaxType"
                    FOR SHARE;

                    IF NOT FOUND OR NOT v_tax_code_active
                       OR v_invoice_date::date < v_tax_code_effective_from::date
                       OR (v_tax_code_effective_to IS NOT NULL
                           AND v_invoice_date::date > v_tax_code_effective_to::date)
                       OR v_tax_code_rate IS DISTINCT FROM NEW."Rate" THEN
                        RAISE EXCEPTION 'Invoice tax component must use an active, effective company tax code and its exact rate.'
                            USING ERRCODE = '23514';
                    END IF;
                ELSIF NEW."TaxType" <> 1 THEN
                    RAISE EXCEPTION 'VAT invoice tax components must identify a tax code.'
                        USING ERRCODE = '23514';
                END IF;

                IF NOT EXISTS (
                    SELECT 1 FROM public."GlAccounts" g
                    WHERE g."Id" = NEW."GlAccountId"
                      AND g."CompanyId" = NEW."CompanyId"
                ) THEN
                    RAISE EXCEPTION 'Invoice tax component GL account must belong to the same company.'
                        USING ERRCODE = '23514';
                END IF;

                SELECT j."CompanyId", j."Status"
                INTO v_journal_company_id, v_journal_status
                FROM public."JournalEntries" j
                WHERE j."Id" = NEW."JournalEntryId"
                FOR UPDATE;

                IF NOT FOUND OR v_journal_company_id IS DISTINCT FROM NEW."CompanyId"
                   OR v_journal_status <> 1 THEN
                    RAISE EXCEPTION 'Invoice tax component journal entry must be posted and belong to the same company.'
                        USING ERRCODE = '23514';
                END IF;

                SELECT l."GlAccountId", l."TaxCodeId", l."Debit", l."Credit"
                INTO v_line_gl_account_id, v_line_tax_code_id, v_line_debit, v_line_credit
                FROM public."JournalLines" l
                WHERE l."Id" = NEW."JournalLineId"
                  AND l."JournalEntryId" = NEW."JournalEntryId"
                FOR UPDATE;

                IF NOT FOUND
                   OR v_line_gl_account_id IS DISTINCT FROM NEW."GlAccountId"
                   OR v_line_tax_code_id IS DISTINCT FROM NEW."TaxCodeId" THEN
                    RAISE EXCEPTION 'Invoice tax component must reference the exact journal line, account and tax code.'
                        USING ERRCODE = '23514';
                END IF;

                SELECT COALESCE(SUM(c."Amount"), 0)
                INTO v_component_total
                FROM public."InvoiceTaxComponents" c
                WHERE c."CompanyId" = NEW."CompanyId"
                  AND c."InvoiceKind" = NEW."InvoiceKind"
                  AND c."InvoiceId" = NEW."InvoiceId"
                  AND c."JournalEntryId" = NEW."JournalEntryId"
                  AND c."JournalLineId" = NEW."JournalLineId";

                IF NEW."InvoiceKind" = 'AR' OR NEW."TaxType" = 1 THEN
                    IF v_line_credit - v_line_debit IS DISTINCT FROM v_component_total THEN
                        RAISE EXCEPTION 'Invoice tax components must reconcile exactly to the posted tax journal credit.'
                            USING ERRCODE = '23514';
                    END IF;
                ELSE
                    IF v_line_debit - v_line_credit IS DISTINCT FROM v_component_total THEN
                        RAISE EXCEPTION 'Invoice tax components must reconcile exactly to the posted VAT journal debit.'
                            USING ERRCODE = '23514';
                    END IF;
                END IF;

                RETURN NEW;
            END;
            $$;
""");
        }
    }
}
