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
                v_component_tax_code_id uuid;
                v_component_amount numeric;
                v_component_gl_account_id uuid;
                v_component_mapping_id uuid;
                v_component_mapping_version integer;
                v_mapping_status integer;
                v_mapping_tax_type integer;
                v_mapping_tax_code_id uuid;
                v_mapping_gl_account_id uuid;
                v_mapping_version integer;
                v_mapping_purpose text;
                v_bank_reconciled boolean;
                v_bank_journal_entry_id uuid;
                v_bank_transaction_date timestamptz;
                v_bank_debit numeric;
                v_bank_credit numeric;
                v_bank_account_id uuid;
                v_bank_account_company_id uuid;
                v_bank_gl_account_id uuid;
                v_bank_currency text;
                v_bank_journal_company_id uuid;
                v_bank_journal_status integer;
                v_bank_leg numeric;
                v_remittance_total numeric;
                v_component_total numeric;
                v_invoice_currency text;
                v_invoice_date timestamptz;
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
                    IF NEW."ComponentKind" <> 1 OR NEW."TaxComponentId" IS NULL OR NEW."InvoiceLineId" IS NOT NULL THEN
                        RAISE EXCEPTION 'WHT remittance must allocate a tax component, not an invoice line.'
                            USING ERRCODE = '23514';
                    END IF;

                    -- Lock both the bank movement and tax component. The locks serialize direct-SQL
                    -- remittance attempts as well as API requests, so cumulative limits cannot race.
                    SELECT b."CompanyId", b."IsReconciled", b."JournalEntryId",
                           b."TransactionDate", b."Debit", b."Credit", b."BankAccountId"
                    INTO v_allocation_company_id, v_bank_reconciled, v_bank_journal_entry_id,
                         v_bank_transaction_date, v_bank_debit, v_bank_credit, v_bank_account_id
                    FROM public."BankTransactions" b
                    WHERE b."Id" = NEW."SettlementAllocationId"
                    FOR UPDATE;

                    IF NOT FOUND OR v_allocation_company_id IS DISTINCT FROM NEW."CompanyId"
                       OR NOT v_bank_reconciled OR v_bank_journal_entry_id IS NULL
                       OR v_bank_debit <= 0 OR v_bank_credit <> 0 THEN
                        RAISE EXCEPTION 'Tax remittance allocation must reference a reconciled outgoing debit-only bank transaction in the same company.'
                            USING ERRCODE = '23514';
                    END IF;

                    SELECT j."CompanyId", j."Status"
                    INTO v_bank_journal_company_id, v_bank_journal_status
                    FROM public."JournalEntries" j
                    WHERE j."Id" = v_bank_journal_entry_id
                    FOR KEY SHARE;

                    IF NOT FOUND OR v_bank_journal_company_id IS DISTINCT FROM NEW."CompanyId"
                       OR v_bank_journal_status <> 1 THEN
                        RAISE EXCEPTION 'WHT remittance bank transaction must link to a posted journal in the same company.'
                            USING ERRCODE = '23514';
                    END IF;

                    SELECT a."CompanyId", a."GlAccountId", a."Currency"
                    INTO v_bank_account_company_id, v_bank_gl_account_id, v_bank_currency
                    FROM public."BankAccounts" a
                    WHERE a."Id" = v_bank_account_id
                    FOR KEY SHARE;

                    IF NOT FOUND OR v_bank_account_company_id IS DISTINCT FROM NEW."CompanyId" THEN
                        RAISE EXCEPTION 'WHT remittance bank account must belong to the same company.'
                            USING ERRCODE = '23514';
                    END IF;

                    SELECT COALESCE(SUM(l."Credit" - l."Debit"), 0)
                    INTO v_bank_leg
                    FROM public."JournalLines" l
                    WHERE l."JournalEntryId" = v_bank_journal_entry_id
                      AND l."GlAccountId" = v_bank_gl_account_id;

                    IF v_bank_leg <> v_bank_debit THEN
                        RAISE EXCEPTION 'WHT remittance bank-account journal credit must reconcile exactly to the outgoing bank transaction.'
                            USING ERRCODE = '23514';
                    END IF;

                    SELECT i."CompanyId", i."Currency", i."InvoiceDate"
                    INTO v_invoice_company_id, v_invoice_currency, v_invoice_date
                    FROM public."ApInvoices" i
                    WHERE i."Id" = NEW."InvoiceId"
                    FOR KEY SHARE;

                    IF NOT FOUND OR v_invoice_company_id IS DISTINCT FROM NEW."CompanyId"
                       OR v_invoice_currency IS DISTINCT FROM v_bank_currency THEN
                        RAISE EXCEPTION 'WHT remittance invoice must be an AP invoice in the same company and currency as the remittance bank account.'
                            USING ERRCODE = '23514';
                    END IF;

                    SELECT c."CompanyId", c."InvoiceId", c."InvoiceKind", c."TaxType",
                           c."TaxCodeId", c."Amount", c."GlAccountId",
                           c."TaxAccountMappingId", c."MappingVersionNumber"
                    INTO v_component_company_id, v_component_invoice_id, v_component_invoice_kind,
                         v_component_tax_type, v_component_tax_code_id, v_component_amount,
                         v_component_gl_account_id, v_component_mapping_id, v_component_mapping_version
                    FROM public."InvoiceTaxComponents" c
                    WHERE c."Id" = NEW."TaxComponentId"
                    FOR UPDATE;

                    IF NOT FOUND OR v_component_company_id IS DISTINCT FROM NEW."CompanyId"
                       OR v_component_invoice_id IS DISTINCT FROM NEW."InvoiceId"
                       OR v_component_invoice_kind IS DISTINCT FROM 'AP'
                       OR v_component_tax_type <> 1 OR v_component_tax_code_id IS NOT NULL THEN
                        RAISE EXCEPTION 'Tax remittance must allocate the code-less WHT component of the same AP invoice and company.'
                            USING ERRCODE = '23514';
                    END IF;

                    SELECT m."Status", m."TaxType", m."TaxCodeId", m."GlAccountId",
                           m."VersionNumber", m."Purpose"
                    INTO v_mapping_status, v_mapping_tax_type, v_mapping_tax_code_id,
                         v_mapping_gl_account_id, v_mapping_version, v_mapping_purpose
                    FROM public."TaxAccountMappings" m
                    WHERE m."Id" = v_component_mapping_id
                      AND m."CompanyId" = NEW."CompanyId"
                    FOR KEY SHARE;

                    IF NOT FOUND OR v_mapping_status <> 2
                       OR v_mapping_tax_type <> 1 OR v_mapping_tax_code_id IS NOT NULL
                       OR v_mapping_gl_account_id IS DISTINCT FROM v_component_gl_account_id
                       OR v_mapping_version <> v_component_mapping_version
                       OR v_mapping_purpose IS DISTINCT FROM 'AP-WHT-PAYABLE'
                       OR v_invoice_date < (SELECT m."EffectiveFrom" FROM public."TaxAccountMappings" m WHERE m."Id" = v_component_mapping_id)
                       OR EXISTS (SELECT 1 FROM public."TaxAccountMappings" m
                           WHERE m."Id" = v_component_mapping_id
                             AND m."EffectiveTo" IS NOT NULL AND v_invoice_date >= m."EffectiveTo") THEN
                        RAISE EXCEPTION 'WHT remittance requires the exact approved, effective AP-WHT-PAYABLE mapping version.'
                            USING ERRCODE = '23514';
                    END IF;

                    IF NOT EXISTS (
                        SELECT 1 FROM public."PublicSectorTaxBudgetPolicies" p
                        WHERE p."CompanyId" = NEW."CompanyId"
                          AND p."TaxType" = 1 AND p."TaxCodeId" IS NULL
                          AND p."Status" = 2
                          AND p."EffectiveFrom" <= v_bank_transaction_date
                          AND (p."EffectiveTo" IS NULL OR p."EffectiveTo" > v_bank_transaction_date)
                    ) THEN
                        RAISE EXCEPTION 'An approved effective WHT budget-treatment policy is required for the remittance date.'
                            USING ERRCODE = '23514';
                    END IF;

                    SELECT COALESCE(SUM(s."AmountApplied"), 0)
                    INTO v_component_total
                    FROM public."SettlementComponentAllocations" s
                    WHERE s."CompanyId" = NEW."CompanyId"
                      AND s."SettlementKind" = 'TX'
                      AND s."TaxComponentId" = NEW."TaxComponentId";

                    IF v_component_total > v_component_amount THEN
                        RAISE EXCEPTION 'Cumulative WHT remittances cannot exceed the original tax component amount.'
                            USING ERRCODE = '23514';
                    END IF;

                    SELECT COALESCE(SUM(s."AmountApplied"), 0)
                    INTO v_remittance_total
                    FROM public."SettlementComponentAllocations" s
                    WHERE s."CompanyId" = NEW."CompanyId"
                      AND s."SettlementKind" = 'TX'
                      AND s."SettlementAllocationId" = NEW."SettlementAllocationId";

                    IF v_remittance_total <> v_bank_debit THEN
                        RAISE EXCEPTION 'WHT remittance component allocations must reconcile exactly to the outgoing bank transaction amount.'
                            USING ERRCODE = '23514';
                    END IF;

                    IF EXISTS (
                        SELECT 1
                        FROM (
                            SELECT c."GlAccountId", SUM(s."AmountApplied") AS allocated_amount
                            FROM public."SettlementComponentAllocations" s
                            JOIN public."InvoiceTaxComponents" c ON c."Id" = s."TaxComponentId"
                            WHERE s."CompanyId" = NEW."CompanyId"
                              AND s."SettlementKind" = 'TX'
                              AND s."SettlementAllocationId" = NEW."SettlementAllocationId"
                            GROUP BY c."GlAccountId"
                        ) allocation_by_account
                        WHERE (
                            SELECT COUNT(*) FROM public."JournalLines" l
                            WHERE l."JournalEntryId" = v_bank_journal_entry_id
                              AND l."GlAccountId" = allocation_by_account."GlAccountId"
                              AND l."Debit" > l."Credit"
                        ) <> 1
                        OR (
                            SELECT COALESCE(SUM(l."Debit" - l."Credit"), 0)
                            FROM public."JournalLines" l
                            WHERE l."JournalEntryId" = v_bank_journal_entry_id
                              AND l."GlAccountId" = allocation_by_account."GlAccountId"
                        ) <> allocation_by_account.allocated_amount
                    ) THEN
                        RAISE EXCEPTION 'Each WHT payable GL account allocation must reconcile exactly to one debit journal line.'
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

            -- These rows are accounting evidence, not editable master data. Approved
            -- configuration versions and posted tax/settlement evidence are immutable
            -- even when a writer bypasses EF Core and uses SQL directly.
            CREATE OR REPLACE FUNCTION public.apex_guard_ipsas24_tax_evidence_mutation()
            RETURNS trigger
            LANGUAGE plpgsql
            AS $apex_guard$
            BEGIN
                IF TG_TABLE_NAME IN ('InvoiceTaxComponents', 'SettlementComponentAllocations') THEN
                    RAISE EXCEPTION '% rows are immutable accounting evidence and cannot be updated or deleted.', TG_TABLE_NAME
                        USING ERRCODE = '23514';
                END IF;

                IF TG_TABLE_NAME IN ('TaxAccountMappings', 'PublicSectorTaxBudgetPolicies')
                   AND OLD."Status" = 2 THEN
                    RAISE EXCEPTION 'Approved % versions are immutable; create a new version instead.', TG_TABLE_NAME
                        USING ERRCODE = '23514';
                END IF;

                IF TG_OP = 'DELETE' THEN
                    RETURN OLD;
                END IF;
                RETURN NEW;
            END;
            $apex_guard$;

            CREATE TRIGGER "TR_InvoiceTaxComponents_Immutable"
            BEFORE UPDATE OR DELETE ON public."InvoiceTaxComponents"
            FOR EACH ROW EXECUTE FUNCTION public.apex_guard_ipsas24_tax_evidence_mutation();

            CREATE TRIGGER "TR_SettlementComponentAllocations_Immutable"
            BEFORE UPDATE OR DELETE ON public."SettlementComponentAllocations"
            FOR EACH ROW EXECUTE FUNCTION public.apex_guard_ipsas24_tax_evidence_mutation();

            CREATE TRIGGER "TR_TaxAccountMappings_ApprovedImmutable"
            BEFORE UPDATE OR DELETE ON public."TaxAccountMappings"
            FOR EACH ROW EXECUTE FUNCTION public.apex_guard_ipsas24_tax_evidence_mutation();

            CREATE TRIGGER "TR_PublicSectorTaxBudgetPolicies_ApprovedImmutable"
            BEFORE UPDATE OR DELETE ON public."PublicSectorTaxBudgetPolicies"
            FOR EACH ROW EXECUTE FUNCTION public.apex_guard_ipsas24_tax_evidence_mutation();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER IF EXISTS "TR_PublicSectorTaxBudgetPolicies_ApprovedImmutable" ON public."PublicSectorTaxBudgetPolicies";
            DROP TRIGGER IF EXISTS "TR_TaxAccountMappings_ApprovedImmutable" ON public."TaxAccountMappings";
            DROP TRIGGER IF EXISTS "TR_SettlementComponentAllocations_Immutable" ON public."SettlementComponentAllocations";
            DROP TRIGGER IF EXISTS "TR_InvoiceTaxComponents_Immutable" ON public."InvoiceTaxComponents";
            DROP TRIGGER IF EXISTS "TR_SettlementComponentAllocations_ValidateReferences" ON public."SettlementComponentAllocations";
            DROP TRIGGER IF EXISTS "TR_InvoiceTaxComponents_ValidateReferences" ON public."InvoiceTaxComponents";
            DROP TRIGGER IF EXISTS "TR_JournalLines_ValidateTaxCode" ON public."JournalLines";
            DROP TRIGGER IF EXISTS "TR_PublicSectorTaxBudgetPolicies_ValidateReferences" ON public."PublicSectorTaxBudgetPolicies";
            DROP TRIGGER IF EXISTS "TR_TaxAccountMappings_ValidateReferences" ON public."TaxAccountMappings";

            DROP FUNCTION IF EXISTS public.apex_guard_ipsas24_tax_evidence_mutation();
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
