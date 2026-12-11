using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261211120000_EnforceIpsas24TaxReferentialIntegrity")]
public sealed class EnforceIpsas24TaxReferentialIntegrity : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            ALTER TABLE "TaxAccountMappings"
                ADD CONSTRAINT "FK_TaxAccountMappings_TaxCodes_TaxCodeId"
                FOREIGN KEY ("TaxCodeId") REFERENCES "TaxCodes" ("Id") ON DELETE RESTRICT DEFERRABLE INITIALLY DEFERRED;
            ALTER TABLE "TaxAccountMappings"
                ADD CONSTRAINT "FK_TaxAccountMappings_GlAccounts_GlAccountId"
                FOREIGN KEY ("GlAccountId") REFERENCES "GlAccounts" ("Id") ON DELETE RESTRICT DEFERRABLE INITIALLY DEFERRED;

            ALTER TABLE "PublicSectorTaxBudgetPolicies"
                ADD CONSTRAINT "FK_PublicSectorTaxBudgetPolicies_TaxCodes_TaxCodeId"
                FOREIGN KEY ("TaxCodeId") REFERENCES "TaxCodes" ("Id") ON DELETE RESTRICT DEFERRABLE INITIALLY DEFERRED;
            ALTER TABLE "PublicSectorTaxBudgetPolicies"
                ADD CONSTRAINT "FK_PublicSectorTaxBudgetPolicies_GlAccounts_BudgetGlAccountId"
                FOREIGN KEY ("BudgetGlAccountId") REFERENCES "GlAccounts" ("Id") ON DELETE RESTRICT DEFERRABLE INITIALLY DEFERRED;
            ALTER TABLE "PublicSectorTaxBudgetPolicies"
                ADD CONSTRAINT "FK_PublicSectorTaxBudgetPolicies_FundCentres_FundCentreId"
                FOREIGN KEY ("FundCentreId") REFERENCES "FundCentres" ("Id") ON DELETE RESTRICT DEFERRABLE INITIALLY DEFERRED;
            ALTER TABLE "PublicSectorTaxBudgetPolicies"
                ADD CONSTRAINT "FK_PublicSectorTaxBudgetPolicies_CostCentres_CostCentreId"
                FOREIGN KEY ("CostCentreId") REFERENCES "CostCentres" ("Id") ON DELETE RESTRICT DEFERRABLE INITIALLY DEFERRED;

            ALTER TABLE "InvoiceTaxComponents"
                ADD CONSTRAINT "FK_InvoiceTaxComponents_TaxCodes_TaxCodeId"
                FOREIGN KEY ("TaxCodeId") REFERENCES "TaxCodes" ("Id") ON DELETE RESTRICT DEFERRABLE INITIALLY DEFERRED;
            ALTER TABLE "InvoiceTaxComponents"
                ADD CONSTRAINT "FK_InvoiceTaxComponents_GlAccounts_GlAccountId"
                FOREIGN KEY ("GlAccountId") REFERENCES "GlAccounts" ("Id") ON DELETE RESTRICT DEFERRABLE INITIALLY DEFERRED;
            ALTER TABLE "InvoiceTaxComponents"
                ADD CONSTRAINT "FK_InvoiceTaxComponents_TaxAccountMappings_MappingId"
                FOREIGN KEY ("TaxAccountMappingId") REFERENCES "TaxAccountMappings" ("Id") ON DELETE RESTRICT DEFERRABLE INITIALLY DEFERRED;
            ALTER TABLE "InvoiceTaxComponents"
                ADD CONSTRAINT "FK_InvoiceTaxComponents_JournalEntries_JournalEntryId"
                FOREIGN KEY ("JournalEntryId") REFERENCES "JournalEntries" ("Id") ON DELETE RESTRICT DEFERRABLE INITIALLY DEFERRED;
            ALTER TABLE "InvoiceTaxComponents"
                ADD CONSTRAINT "FK_InvoiceTaxComponents_JournalLines_JournalLineId"
                FOREIGN KEY ("JournalLineId") REFERENCES "JournalLines" ("Id") ON DELETE RESTRICT DEFERRABLE INITIALLY DEFERRED;

            ALTER TABLE "SettlementComponentAllocations"
                ADD CONSTRAINT "FK_SettlementComponentAllocations_InvoiceTaxComponents_TaxComponentId"
                FOREIGN KEY ("TaxComponentId") REFERENCES "InvoiceTaxComponents" ("Id") ON DELETE RESTRICT DEFERRABLE INITIALLY DEFERRED;
            ALTER TABLE "JournalLines"
                ADD CONSTRAINT "FK_JournalLines_TaxCodes_TaxCodeId"
                FOREIGN KEY ("TaxCodeId") REFERENCES "TaxCodes" ("Id") ON DELETE RESTRICT DEFERRABLE INITIALLY DEFERRED;

            CREATE OR REPLACE FUNCTION public.apex_validate_tax_account_mapping()
            RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                IF NEW."TaxCodeId" IS NOT NULL AND NOT EXISTS (
                    SELECT 1 FROM public."TaxCodes" t
                    WHERE t."Id" = NEW."TaxCodeId"
                      AND t."CompanyId" = NEW."CompanyId"
                      AND t."Type" = NEW."TaxType"
                ) THEN
                    RAISE EXCEPTION 'Tax account mapping tax code must belong to the same company and tax type.'
                        USING ERRCODE = '23514';
                END IF;

                IF NOT EXISTS (
                    SELECT 1 FROM public."GlAccounts" g
                    WHERE g."Id" = NEW."GlAccountId"
                      AND g."CompanyId" = NEW."CompanyId"
                ) THEN
                    RAISE EXCEPTION 'Tax account mapping GL account must belong to the same company.'
                        USING ERRCODE = '23514';
                END IF;

                RETURN NEW;
            END;
            $$;

            CREATE CONSTRAINT TRIGGER "TR_TaxAccountMappings_ValidateReferences"
            AFTER INSERT OR UPDATE ON public."TaxAccountMappings"
            DEFERRABLE INITIALLY DEFERRED
            FOR EACH ROW EXECUTE FUNCTION public.apex_validate_tax_account_mapping();

            CREATE OR REPLACE FUNCTION public.apex_validate_tax_budget_policy()
            RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            BEGIN
                IF NEW."TaxCodeId" IS NOT NULL AND NOT EXISTS (
                    SELECT 1 FROM public."TaxCodes" t
                    WHERE t."Id" = NEW."TaxCodeId"
                      AND t."CompanyId" = NEW."CompanyId"
                      AND t."Type" = NEW."TaxType"
                ) THEN
                    RAISE EXCEPTION 'Tax budget policy tax code must belong to the same company and tax type.'
                        USING ERRCODE = '23514';
                END IF;

                IF NEW."BudgetGlAccountId" IS NOT NULL AND NOT EXISTS (
                    SELECT 1 FROM public."GlAccounts" g
                    WHERE g."Id" = NEW."BudgetGlAccountId"
                      AND g."CompanyId" = NEW."CompanyId"
                ) THEN
                    RAISE EXCEPTION 'Tax budget policy GL account must belong to the same company.'
                        USING ERRCODE = '23514';
                END IF;

                IF NEW."FundCentreId" IS NOT NULL AND NOT EXISTS (
                    SELECT 1 FROM public."FundCentres" f
                    WHERE f."Id" = NEW."FundCentreId"
                      AND f."CompanyId" = NEW."CompanyId"
                ) THEN
                    RAISE EXCEPTION 'Tax budget policy fund centre must belong to the same company.'
                        USING ERRCODE = '23514';
                END IF;

                IF NEW."CostCentreId" IS NOT NULL AND NOT EXISTS (
                    SELECT 1 FROM public."CostCentres" c
                    WHERE c."Id" = NEW."CostCentreId"
                      AND c."CompanyId" = NEW."CompanyId"
                ) THEN
                    RAISE EXCEPTION 'Tax budget policy cost centre must belong to the same company.'
                        USING ERRCODE = '23514';
                END IF;

                RETURN NEW;
            END;
            $$;

            CREATE CONSTRAINT TRIGGER "TR_PublicSectorTaxBudgetPolicies_ValidateReferences"
            AFTER INSERT OR UPDATE ON public."PublicSectorTaxBudgetPolicies"
            DEFERRABLE INITIALLY DEFERRED
            FOR EACH ROW EXECUTE FUNCTION public.apex_validate_tax_budget_policy();

            CREATE OR REPLACE FUNCTION public.apex_validate_journal_line_tax_code()
            RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            DECLARE
                v_company_id uuid;
            BEGIN
                IF NEW."TaxCodeId" IS NULL THEN
                    RETURN NEW;
                END IF;

                SELECT j."CompanyId" INTO v_company_id
                FROM public."JournalEntries" j
                WHERE j."Id" = NEW."JournalEntryId";

                IF NOT FOUND OR NOT EXISTS (
                    SELECT 1 FROM public."TaxCodes" t
                    WHERE t."Id" = NEW."TaxCodeId"
                      AND t."CompanyId" = v_company_id
                ) THEN
                    RAISE EXCEPTION 'Journal-line tax code must belong to the journal entry company.'
                        USING ERRCODE = '23514';
                END IF;

                RETURN NEW;
            END;
            $$;

            CREATE CONSTRAINT TRIGGER "TR_JournalLines_ValidateTaxCode"
            AFTER INSERT OR UPDATE ON public."JournalLines"
            DEFERRABLE INITIALLY DEFERRED
            FOR EACH ROW EXECUTE FUNCTION public.apex_validate_journal_line_tax_code();

            CREATE OR REPLACE FUNCTION public.apex_validate_invoice_tax_component()
            RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            DECLARE
                v_invoice_company_id uuid;
                v_mapping_tax_code_id uuid;
                v_mapping_tax_type integer;
                v_mapping_gl_account_id uuid;
                v_mapping_version integer;
                v_mapping_purpose text;
                v_journal_company_id uuid;
                v_line_gl_account_id uuid;
                v_line_tax_code_id uuid;
                v_expected_purpose text;
            BEGIN
                IF NEW."InvoiceKind" = 'AR' THEN
                    SELECT i."CompanyId" INTO v_invoice_company_id
                    FROM public."ArInvoices" i
                    WHERE i."Id" = NEW."InvoiceId"
                    FOR KEY SHARE;

                    IF NOT FOUND OR v_invoice_company_id IS DISTINCT FROM NEW."CompanyId" THEN
                        RAISE EXCEPTION 'AR tax component invoice must belong to the same company.'
                            USING ERRCODE = '23514';
                    END IF;

                    IF NEW."TaxType" <> 0 THEN
                        RAISE EXCEPTION 'AR invoice tax components may only represent VAT.'
                            USING ERRCODE = '23514';
                    END IF;

                    IF NEW."InvoiceLineId" IS NOT NULL AND NOT EXISTS (
                        SELECT 1 FROM public."ArInvoiceLines" l
                        WHERE l."Id" = NEW."InvoiceLineId"
                          AND l."ArInvoiceId" = NEW."InvoiceId"
                    ) THEN
                        RAISE EXCEPTION 'AR tax component invoice line must belong to the referenced AR invoice.'
                            USING ERRCODE = '23514';
                    END IF;

                    v_expected_purpose := 'AR-VAT-OUTPUT';
                ELSIF NEW."InvoiceKind" = 'AP' THEN
                    SELECT i."CompanyId" INTO v_invoice_company_id
                    FROM public."ApInvoices" i
                    WHERE i."Id" = NEW."InvoiceId"
                    FOR KEY SHARE;

                    IF NOT FOUND OR v_invoice_company_id IS DISTINCT FROM NEW."CompanyId" THEN
                        RAISE EXCEPTION 'AP tax component invoice must belong to the same company.'
                            USING ERRCODE = '23514';
                    END IF;

                    IF NEW."InvoiceLineId" IS NOT NULL AND NOT EXISTS (
                        SELECT 1 FROM public."ApInvoiceLines" l
                        WHERE l."Id" = NEW."InvoiceLineId"
                          AND l."ApInvoiceId" = NEW."InvoiceId"
                    ) THEN
                        RAISE EXCEPTION 'AP tax component invoice line must belong to the referenced AP invoice.'
                            USING ERRCODE = '23514';
                    END IF;

                    v_expected_purpose := CASE WHEN NEW."TaxType" = 0
                        THEN 'AP-VAT-INPUT' ELSE 'AP-WHT-PAYABLE' END;

                    IF NEW."TaxType" = 1 AND NEW."InvoiceLineId" IS NOT NULL THEN
                        RAISE EXCEPTION 'WHT tax components are invoice-level and cannot reference an AP invoice line.'
                            USING ERRCODE = '23514';
                    END IF;
                ELSE
                    RAISE EXCEPTION 'Invoice tax component kind must be AR or AP.'
                        USING ERRCODE = '23514';
                END IF;

                SELECT m."TaxCodeId", m."TaxType", m."GlAccountId", m."VersionNumber", m."Purpose"
                INTO v_mapping_tax_code_id, v_mapping_tax_type, v_mapping_gl_account_id, v_mapping_version, v_mapping_purpose
                FROM public."TaxAccountMappings" m
                WHERE m."Id" = NEW."TaxAccountMappingId"
                  AND m."CompanyId" = NEW."CompanyId"
                FOR KEY SHARE;

                IF NOT FOUND
                   OR v_mapping_tax_code_id IS DISTINCT FROM NEW."TaxCodeId"
                   OR v_mapping_tax_type IS DISTINCT FROM NEW."TaxType"
                   OR v_mapping_gl_account_id IS DISTINCT FROM NEW."GlAccountId"
                   OR v_mapping_version IS DISTINCT FROM NEW."MappingVersionNumber"
                   OR v_mapping_purpose IS DISTINCT FROM v_expected_purpose THEN
                    RAISE EXCEPTION 'Invoice tax component must match its exact company-scoped tax mapping version.'
                        USING ERRCODE = '23514';
                END IF;

                IF NEW."TaxCodeId" IS NOT NULL AND NOT EXISTS (
                    SELECT 1 FROM public."TaxCodes" t
                    WHERE t."Id" = NEW."TaxCodeId"
                      AND t."CompanyId" = NEW."CompanyId"
                      AND t."Type" = NEW."TaxType"
                ) THEN
                    RAISE EXCEPTION 'Invoice tax component tax code must belong to the same company and tax type.'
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

                SELECT j."CompanyId" INTO v_journal_company_id
                FROM public."JournalEntries" j
                WHERE j."Id" = NEW."JournalEntryId"
                FOR KEY SHARE;

                IF NOT FOUND OR v_journal_company_id IS DISTINCT FROM NEW."CompanyId" THEN
                    RAISE EXCEPTION 'Invoice tax component journal entry must belong to the same company.'
                        USING ERRCODE = '23514';
                END IF;

                SELECT l."GlAccountId", l."TaxCodeId"
                INTO v_line_gl_account_id, v_line_tax_code_id
                FROM public."JournalLines" l
                WHERE l."Id" = NEW."JournalLineId"
                  AND l."JournalEntryId" = NEW."JournalEntryId"
                FOR KEY SHARE;

                IF NOT FOUND
                   OR v_line_gl_account_id IS DISTINCT FROM NEW."GlAccountId"
                   OR v_line_tax_code_id IS DISTINCT FROM NEW."TaxCodeId" THEN
                    RAISE EXCEPTION 'Invoice tax component must reference the exact journal line, account and tax code.'
                        USING ERRCODE = '23514';
                END IF;

                RETURN NEW;
            END;
            $$;

            CREATE CONSTRAINT TRIGGER "TR_InvoiceTaxComponents_ValidateReferences"
            AFTER INSERT OR UPDATE ON public."InvoiceTaxComponents"
            DEFERRABLE INITIALLY DEFERRED
            FOR EACH ROW EXECUTE FUNCTION public.apex_validate_invoice_tax_component();

            CREATE OR REPLACE FUNCTION public.apex_validate_settlement_component_allocation()
            RETURNS trigger
            LANGUAGE plpgsql
            AS $$
            DECLARE
                v_allocation_invoice_id uuid;
                v_allocation_company_id uuid;
                v_invoice_company_id uuid;
                v_component_company_id uuid;
                v_component_invoice_id uuid;
                v_component_invoice_kind text;
                v_component_tax_type integer;
                v_bank_reconciled boolean;
                v_bank_journal_entry_id uuid;
            BEGIN
                IF NEW."SettlementKind" = 'AR' THEN
                    SELECT a."ArInvoiceId", r."CompanyId"
                    INTO v_allocation_invoice_id, v_allocation_company_id
                    FROM public."ArReceiptAllocations" a
                    JOIN public."ArReceipts" r ON r."Id" = a."ArReceiptId"
                    WHERE a."Id" = NEW."SettlementAllocationId"
                    FOR KEY SHARE OF a, r;

                    IF NOT FOUND
                       OR v_allocation_invoice_id IS DISTINCT FROM NEW."InvoiceId"
                       OR v_allocation_company_id IS DISTINCT FROM NEW."CompanyId" THEN
                        RAISE EXCEPTION 'AR settlement allocation must reference a receipt allocation for the same company and invoice.'
                            USING ERRCODE = '23514';
                    END IF;

                    SELECT i."CompanyId" INTO v_invoice_company_id
                    FROM public."ArInvoices" i WHERE i."Id" = NEW."InvoiceId" FOR KEY SHARE;
                    IF NOT FOUND OR v_invoice_company_id IS DISTINCT FROM NEW."CompanyId" THEN
                        RAISE EXCEPTION 'AR settlement invoice must belong to the same company.'
                            USING ERRCODE = '23514';
                    END IF;

                    IF NEW."InvoiceLineId" IS NOT NULL AND NOT EXISTS (
                        SELECT 1 FROM public."ArInvoiceLines" l
                        WHERE l."Id" = NEW."InvoiceLineId" AND l."ArInvoiceId" = NEW."InvoiceId"
                    ) THEN
                        RAISE EXCEPTION 'AR settlement invoice line must belong to the referenced invoice.'
                            USING ERRCODE = '23514';
                    END IF;

                    IF NEW."TaxComponentId" IS NOT NULL THEN
                        SELECT c."CompanyId", c."InvoiceId", c."InvoiceKind", c."TaxType"
                        INTO v_component_company_id, v_component_invoice_id, v_component_invoice_kind, v_component_tax_type
                        FROM public."InvoiceTaxComponents" c
                        WHERE c."Id" = NEW."TaxComponentId" FOR KEY SHARE;

                        IF NOT FOUND OR v_component_company_id IS DISTINCT FROM NEW."CompanyId"
                           OR v_component_invoice_id IS DISTINCT FROM NEW."InvoiceId"
                           OR v_component_invoice_kind IS DISTINCT FROM 'AR'
                           OR v_component_tax_type <> 0 THEN
                            RAISE EXCEPTION 'AR settlement tax component must be VAT for the same AR invoice and company.'
                                USING ERRCODE = '23514';
                        END IF;
                    END IF;

                ELSIF NEW."SettlementKind" = 'AP' THEN
                    SELECT a."ApInvoiceId", p."CompanyId"
                    INTO v_allocation_invoice_id, v_allocation_company_id
                    FROM public."ApPaymentAllocations" a
                    JOIN public."ApPayments" p ON p."Id" = a."ApPaymentId"
                    WHERE a."Id" = NEW."SettlementAllocationId"
                    FOR KEY SHARE OF a, p;

                    IF NOT FOUND
                       OR v_allocation_invoice_id IS DISTINCT FROM NEW."InvoiceId"
                       OR v_allocation_company_id IS DISTINCT FROM NEW."CompanyId" THEN
                        RAISE EXCEPTION 'AP settlement allocation must reference a payment allocation for the same company and invoice.'
                            USING ERRCODE = '23514';
                    END IF;

                    SELECT i."CompanyId" INTO v_invoice_company_id
                    FROM public."ApInvoices" i WHERE i."Id" = NEW."InvoiceId" FOR KEY SHARE;
                    IF NOT FOUND OR v_invoice_company_id IS DISTINCT FROM NEW."CompanyId" THEN
                        RAISE EXCEPTION 'AP settlement invoice must belong to the same company.'
                            USING ERRCODE = '23514';
                    END IF;

                    IF NEW."InvoiceLineId" IS NOT NULL AND NOT EXISTS (
                        SELECT 1 FROM public."ApInvoiceLines" l
                        WHERE l."Id" = NEW."InvoiceLineId" AND l."ApInvoiceId" = NEW."InvoiceId"
                    ) THEN
                        RAISE EXCEPTION 'AP settlement invoice line must belong to the referenced invoice.'
                            USING ERRCODE = '23514';
                    END IF;

                    IF NEW."TaxComponentId" IS NOT NULL THEN
                        SELECT c."CompanyId", c."InvoiceId", c."InvoiceKind", c."TaxType"
                        INTO v_component_company_id, v_component_invoice_id, v_component_invoice_kind, v_component_tax_type
                        FROM public."InvoiceTaxComponents" c
                        WHERE c."Id" = NEW."TaxComponentId" FOR KEY SHARE;

                        IF NOT FOUND OR v_component_company_id IS DISTINCT FROM NEW."CompanyId"
                           OR v_component_invoice_id IS DISTINCT FROM NEW."InvoiceId"
                           OR v_component_invoice_kind IS DISTINCT FROM 'AP'
                           OR v_component_tax_type <> 0 THEN
                            RAISE EXCEPTION 'AP settlement tax component must be VAT for the same AP invoice and company.'
                                USING ERRCODE = '23514';
                        END IF;
                    END IF;

                ELSIF NEW."SettlementKind" = 'TX' THEN
                    SELECT b."CompanyId", b."IsReconciled", b."JournalEntryId"
                    INTO v_allocation_company_id, v_bank_reconciled, v_bank_journal_entry_id
                    FROM public."BankTransactions" b
                    WHERE b."Id" = NEW."SettlementAllocationId"
                    FOR KEY SHARE;

                    IF NOT FOUND OR v_allocation_company_id IS DISTINCT FROM NEW."CompanyId"
                       OR NOT v_bank_reconciled OR v_bank_journal_entry_id IS NULL THEN
                        RAISE EXCEPTION 'Tax remittance allocation must reference a reconciled outgoing bank transaction in the same company.'
                            USING ERRCODE = '23514';
                    END IF;

                    SELECT i."CompanyId" INTO v_invoice_company_id
                    FROM public."ApInvoices" i WHERE i."Id" = NEW."InvoiceId" FOR KEY SHARE;
                    IF NOT FOUND OR v_invoice_company_id IS DISTINCT FROM NEW."CompanyId" THEN
                        RAISE EXCEPTION 'WHT remittance invoice must be an AP invoice in the same company.'
                            USING ERRCODE = '23514';
                    END IF;

                    SELECT c."CompanyId", c."InvoiceId", c."InvoiceKind", c."TaxType"
                    INTO v_component_company_id, v_component_invoice_id, v_component_invoice_kind, v_component_tax_type
                    FROM public."InvoiceTaxComponents" c
                    WHERE c."Id" = NEW."TaxComponentId" FOR KEY SHARE;

                    IF NOT FOUND OR v_component_company_id IS DISTINCT FROM NEW."CompanyId"
                       OR v_component_invoice_id IS DISTINCT FROM NEW."InvoiceId"
                       OR v_component_invoice_kind IS DISTINCT FROM 'AP'
                       OR v_component_tax_type <> 1 THEN
                        RAISE EXCEPTION 'Tax remittance must allocate the WHT component of the same AP invoice and company.'
                            USING ERRCODE = '23514';
                    END IF;

                ELSE
                    RAISE EXCEPTION 'Settlement kind must be AR, AP or TX.'
                        USING ERRCODE = '23514';
                END IF;

                RETURN NEW;
            END;
            $$;

            CREATE CONSTRAINT TRIGGER "TR_SettlementComponentAllocations_ValidateReferences"
            AFTER INSERT OR UPDATE ON public."SettlementComponentAllocations"
            DEFERRABLE INITIALLY DEFERRED
            FOR EACH ROW EXECUTE FUNCTION public.apex_validate_settlement_component_allocation();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER IF EXISTS "TR_SettlementComponentAllocations_ValidateReferences" ON public."SettlementComponentAllocations";
            DROP TRIGGER IF EXISTS "TR_InvoiceTaxComponents_ValidateReferences" ON public."InvoiceTaxComponents";
            DROP TRIGGER IF EXISTS "TR_JournalLines_ValidateTaxCode" ON public."JournalLines";
            DROP TRIGGER IF EXISTS "TR_PublicSectorTaxBudgetPolicies_ValidateReferences" ON public."PublicSectorTaxBudgetPolicies";
            DROP TRIGGER IF EXISTS "TR_TaxAccountMappings_ValidateReferences" ON public."TaxAccountMappings";

            DROP FUNCTION IF EXISTS public.apex_validate_settlement_component_allocation();
            DROP FUNCTION IF EXISTS public.apex_validate_invoice_tax_component();
            DROP FUNCTION IF EXISTS public.apex_validate_journal_line_tax_code();
            DROP FUNCTION IF EXISTS public.apex_validate_tax_budget_policy();
            DROP FUNCTION IF EXISTS public.apex_validate_tax_account_mapping();

            ALTER TABLE "SettlementComponentAllocations"
                DROP CONSTRAINT "FK_SettlementComponentAllocations_InvoiceTaxComponents_TaxComponentId";
            ALTER TABLE "InvoiceTaxComponents"
                DROP CONSTRAINT "FK_InvoiceTaxComponents_JournalLines_JournalLineId";
            ALTER TABLE "InvoiceTaxComponents"
                DROP CONSTRAINT "FK_InvoiceTaxComponents_JournalEntries_JournalEntryId";
            ALTER TABLE "InvoiceTaxComponents"
                DROP CONSTRAINT "FK_InvoiceTaxComponents_TaxAccountMappings_MappingId";
            ALTER TABLE "InvoiceTaxComponents"
                DROP CONSTRAINT "FK_InvoiceTaxComponents_GlAccounts_GlAccountId";
            ALTER TABLE "InvoiceTaxComponents"
                DROP CONSTRAINT "FK_InvoiceTaxComponents_TaxCodes_TaxCodeId";
            ALTER TABLE "PublicSectorTaxBudgetPolicies"
                DROP CONSTRAINT "FK_PublicSectorTaxBudgetPolicies_CostCentres_CostCentreId";
            ALTER TABLE "PublicSectorTaxBudgetPolicies"
                DROP CONSTRAINT "FK_PublicSectorTaxBudgetPolicies_FundCentres_FundCentreId";
            ALTER TABLE "PublicSectorTaxBudgetPolicies"
                DROP CONSTRAINT "FK_PublicSectorTaxBudgetPolicies_GlAccounts_BudgetGlAccountId";
            ALTER TABLE "PublicSectorTaxBudgetPolicies"
                DROP CONSTRAINT "FK_PublicSectorTaxBudgetPolicies_TaxCodes_TaxCodeId";
            ALTER TABLE "TaxAccountMappings"
                DROP CONSTRAINT "FK_TaxAccountMappings_GlAccounts_GlAccountId";
            ALTER TABLE "TaxAccountMappings"
                DROP CONSTRAINT "FK_TaxAccountMappings_TaxCodes_TaxCodeId";
            ALTER TABLE "JournalLines"
                DROP CONSTRAINT "FK_JournalLines_TaxCodes_TaxCodeId";
            """);
    }
}
