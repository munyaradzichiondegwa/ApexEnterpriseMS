using System;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261224140000_AddApSupplierCreditLifecycle")]
public sealed class AddApSupplierCreditLifecycle : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ApSupplierCreditNotes",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                CreditNoteNo = table.Column<string>(type: "text", nullable: false),
                SupplierId = table.Column<Guid>(type: "uuid", nullable: false),
                SupplierReturnId = table.Column<Guid>(type: "uuid", nullable: false),
                ApInvoiceId = table.Column<Guid>(type: "uuid", nullable: false),
                CreditNoteDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                Currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                ExchangeRate = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                Subtotal = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                VatAmount = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                WhtAmount = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                Total = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                SupplierCreditAmount = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                CreditBalance = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                ApControlAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                WhtPayableAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                SourceWhtTaxComponentId = table.Column<Guid>(type: "uuid", nullable: true),
                FundCentreId = table.Column<Guid>(type: "uuid", nullable: true),
                GrantId = table.Column<Guid>(type: "uuid", nullable: true),
                ProjectId = table.Column<Guid>(type: "uuid", nullable: true),
                JournalEntryId = table.Column<Guid>(type: "uuid", nullable: true),
                ReversalJournalEntryId = table.Column<Guid>(type: "uuid", nullable: true),
                ReversedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                ReversedBy = table.Column<Guid>(type: "uuid", nullable: true),
                ReversalReason = table.Column<string>(type: "text", nullable: true),
                Status = table.Column<int>(type: "integer", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ApSupplierCreditNotes", x => x.Id);
                table.CheckConstraint("CK_ApSupplierCreditNotes_Amounts",
                    "\"Subtotal\" >= 0 AND \"VatAmount\" >= 0 AND \"WhtAmount\" >= 0 AND \"Total\" = \"Subtotal\" + \"VatAmount\" AND \"SupplierCreditAmount\" = \"Total\" - \"WhtAmount\" AND \"CreditBalance\" >= 0 AND \"CreditBalance\" <= \"SupplierCreditAmount\"");
                table.CheckConstraint("CK_ApSupplierCreditNotes_Wht", "\"WhtAmount\" <= \"Total\"");
                table.ForeignKey("FK_ApSupplierCreditNotes_ApInvoices_ApInvoiceId", x => x.ApInvoiceId, "ApInvoices", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_ApSupplierCreditNotes_GlAccounts_ApControlAccountId", x => x.ApControlAccountId, "GlAccounts", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_ApSupplierCreditNotes_GlAccounts_WhtPayableAccountId", x => x.WhtPayableAccountId, "GlAccounts", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_ApSupplierCreditNotes_InvoiceTaxComponents_SourceWhtTaxComponentId", x => x.SourceWhtTaxComponentId, "InvoiceTaxComponents", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_ApSupplierCreditNotes_FundCentres_FundCentreId", x => x.FundCentreId, "FundCentres", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_ApSupplierCreditNotes_Grants_GrantId", x => x.GrantId, "Grants", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_ApSupplierCreditNotes_Projects_ProjectId", x => x.ProjectId, "Projects", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_ApSupplierCreditNotes_JournalEntries_JournalEntryId", x => x.JournalEntryId, "JournalEntries", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_ApSupplierCreditNotes_JournalEntries_ReversalJournalEntryId", x => x.ReversalJournalEntryId, "JournalEntries", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_ApSupplierCreditNotes_SupplierReturns_SupplierReturnId", x => x.SupplierReturnId, "SupplierReturns", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_ApSupplierCreditNotes_Suppliers_SupplierId", x => x.SupplierId, "Suppliers", "Id", onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "ApSupplierCreditNoteLines",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                ApSupplierCreditNoteId = table.Column<Guid>(type: "uuid", nullable: false),
                SupplierReturnLineId = table.Column<Guid>(type: "uuid", nullable: false),
                ApInvoiceLineId = table.Column<Guid>(type: "uuid", nullable: false),
                SourceVatTaxComponentId = table.Column<Guid>(type: "uuid", nullable: true),
                Quantity = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                Subtotal = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                VatAmount = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                WhtAmount = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                GrniAmount = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                PriceVarianceAmount = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                ExpenseOrAssetAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                GrniAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                PriceVarianceAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                VatInputAccountId = table.Column<Guid>(type: "uuid", nullable: true),
                TaxCodeId = table.Column<Guid>(type: "uuid", nullable: true),
                CostCentreId = table.Column<Guid>(type: "uuid", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ApSupplierCreditNoteLines", x => x.Id);
                table.CheckConstraint("CK_ApSupplierCreditNoteLines_Amounts",
                    "\"Quantity\" > 0 AND \"Subtotal\" >= 0 AND \"VatAmount\" >= 0 AND \"WhtAmount\" >= 0 AND \"GrniAmount\" >= 0");
                table.ForeignKey("FK_ApSupplierCreditNoteLines_ApInvoiceLines_ApInvoiceLineId", x => x.ApInvoiceLineId, "ApInvoiceLines", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_ApSupplierCreditNoteLines_ApSupplierCreditNotes_ApSupplierCreditNoteId", x => x.ApSupplierCreditNoteId, "ApSupplierCreditNotes", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_ApSupplierCreditNoteLines_InvoiceTaxComponents_SourceVatTaxComponentId", x => x.SourceVatTaxComponentId, "InvoiceTaxComponents", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_ApSupplierCreditNoteLines_SupplierReturnLines_SupplierReturnLineId", x => x.SupplierReturnLineId, "SupplierReturnLines", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_ApSupplierCreditNoteLines_CostCentres_CostCentreId", x => x.CostCentreId, "CostCentres", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_ApSupplierCreditNoteLines_GlAccounts_ExpenseOrAssetAccountId", x => x.ExpenseOrAssetAccountId, "GlAccounts", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_ApSupplierCreditNoteLines_GlAccounts_GrniAccountId", x => x.GrniAccountId, "GlAccounts", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_ApSupplierCreditNoteLines_GlAccounts_PriceVarianceAccountId", x => x.PriceVarianceAccountId, "GlAccounts", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_ApSupplierCreditNoteLines_GlAccounts_VatInputAccountId", x => x.VatInputAccountId, "GlAccounts", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_ApSupplierCreditNoteLines_TaxCodes_TaxCodeId", x => x.TaxCodeId, "TaxCodes", "Id", onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateTable(
            name: "ApSupplierCreditApplications",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                ApSupplierCreditNoteId = table.Column<Guid>(type: "uuid", nullable: false),
                ApInvoiceId = table.Column<Guid>(type: "uuid", nullable: false),
                AppliedAmount = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                ApplicationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                ReversedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                ReversedBy = table.Column<Guid>(type: "uuid", nullable: true),
                ReversalReason = table.Column<string>(type: "text", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ApSupplierCreditApplications", x => x.Id);
                table.CheckConstraint("CK_ApSupplierCreditApplications_Amount", "\"AppliedAmount\" > 0");
                table.ForeignKey("FK_ApSupplierCreditApplications_ApInvoices_ApInvoiceId", x => x.ApInvoiceId, "ApInvoices", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_ApSupplierCreditApplications_ApSupplierCreditNotes_ApSupplierCreditNoteId", x => x.ApSupplierCreditNoteId, "ApSupplierCreditNotes", "Id", onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex("IX_ApSupplierCreditNotes_CompanyId_CreditNoteNo",
            "ApSupplierCreditNotes", new[] { "CompanyId", "CreditNoteNo" }, unique: true);
        migrationBuilder.CreateIndex("IX_ApSupplierCreditNotes_CompanyId_SupplierReturnId_ApInvoiceId",
            "ApSupplierCreditNotes", new[] { "CompanyId", "SupplierReturnId", "ApInvoiceId" });
        migrationBuilder.CreateIndex("IX_ApSupplierCreditNotes_CompanyId_SupplierId_Status_CreditNoteDate",
            "ApSupplierCreditNotes", new[] { "CompanyId", "SupplierId", "Status", "CreditNoteDate" });
        migrationBuilder.CreateIndex("IX_ApSupplierCreditNotes_ApInvoiceId", "ApSupplierCreditNotes", "ApInvoiceId");
        migrationBuilder.CreateIndex("IX_ApSupplierCreditNotes_ApControlAccountId", "ApSupplierCreditNotes", "ApControlAccountId");
        migrationBuilder.CreateIndex("IX_ApSupplierCreditNotes_SupplierId", "ApSupplierCreditNotes", "SupplierId");
        migrationBuilder.CreateIndex("IX_ApSupplierCreditNotes_SupplierReturnId", "ApSupplierCreditNotes", "SupplierReturnId");
        migrationBuilder.CreateIndex("IX_ApSupplierCreditNotes_WhtPayableAccountId", "ApSupplierCreditNotes", "WhtPayableAccountId");
        migrationBuilder.CreateIndex("IX_ApSupplierCreditNotes_SourceWhtTaxComponentId", "ApSupplierCreditNotes", "SourceWhtTaxComponentId");
        migrationBuilder.CreateIndex("IX_ApSupplierCreditNotes_FundCentreId", "ApSupplierCreditNotes", "FundCentreId");
        migrationBuilder.CreateIndex("IX_ApSupplierCreditNotes_GrantId", "ApSupplierCreditNotes", "GrantId");
        migrationBuilder.CreateIndex("IX_ApSupplierCreditNotes_ProjectId", "ApSupplierCreditNotes", "ProjectId");
        migrationBuilder.CreateIndex("IX_ApSupplierCreditNotes_JournalEntryId", "ApSupplierCreditNotes", "JournalEntryId");
        migrationBuilder.CreateIndex("IX_ApSupplierCreditNotes_ReversalJournalEntryId", "ApSupplierCreditNotes", "ReversalJournalEntryId");

        migrationBuilder.CreateIndex("IX_ApSupplierCreditNoteLines_CompanyId_SupplierReturnLineId",
            "ApSupplierCreditNoteLines", new[] { "CompanyId", "SupplierReturnLineId" });
        migrationBuilder.CreateIndex("IX_ApSupplierCreditNoteLines_CompanyId_ApSupplierCreditNoteId_ApInvoiceLineId",
            "ApSupplierCreditNoteLines", new[] { "CompanyId", "ApSupplierCreditNoteId", "ApInvoiceLineId" });
        migrationBuilder.CreateIndex("IX_ApSupplierCreditNoteLines_ApInvoiceLineId", "ApSupplierCreditNoteLines", "ApInvoiceLineId");
        migrationBuilder.CreateIndex("IX_ApSupplierCreditNoteLines_ApSupplierCreditNoteId", "ApSupplierCreditNoteLines", "ApSupplierCreditNoteId");
        migrationBuilder.CreateIndex("IX_ApSupplierCreditNoteLines_SourceVatTaxComponentId", "ApSupplierCreditNoteLines", "SourceVatTaxComponentId");
        migrationBuilder.CreateIndex("IX_ApSupplierCreditNoteLines_SupplierReturnLineId", "ApSupplierCreditNoteLines", "SupplierReturnLineId");
        migrationBuilder.CreateIndex("IX_ApSupplierCreditNoteLines_CostCentreId", "ApSupplierCreditNoteLines", "CostCentreId");
        migrationBuilder.CreateIndex("IX_ApSupplierCreditNoteLines_ExpenseOrAssetAccountId", "ApSupplierCreditNoteLines", "ExpenseOrAssetAccountId");
        migrationBuilder.CreateIndex("IX_ApSupplierCreditNoteLines_GrniAccountId", "ApSupplierCreditNoteLines", "GrniAccountId");
        migrationBuilder.CreateIndex("IX_ApSupplierCreditNoteLines_PriceVarianceAccountId", "ApSupplierCreditNoteLines", "PriceVarianceAccountId");
        migrationBuilder.CreateIndex("IX_ApSupplierCreditNoteLines_VatInputAccountId", "ApSupplierCreditNoteLines", "VatInputAccountId");
        migrationBuilder.CreateIndex("IX_ApSupplierCreditNoteLines_TaxCodeId", "ApSupplierCreditNoteLines", "TaxCodeId");

        migrationBuilder.CreateIndex("IX_ApSupplierCreditApplications_CompanyId_ApSupplierCreditNoteId_ApInvoiceId_ApplicationDate",
            "ApSupplierCreditApplications", new[] { "CompanyId", "ApSupplierCreditNoteId", "ApInvoiceId", "ApplicationDate" });
        migrationBuilder.CreateIndex("IX_ApSupplierCreditApplications_ApInvoiceId", "ApSupplierCreditApplications", "ApInvoiceId");
        migrationBuilder.CreateIndex("IX_ApSupplierCreditApplications_ApSupplierCreditNoteId", "ApSupplierCreditApplications", "ApSupplierCreditNoteId");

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

            CREATE TRIGGER TR_ApSupplierCreditNotes_Company
            BEFORE INSERT OR UPDATE OF "CompanyId", "SupplierId", "SupplierReturnId", "ApInvoiceId", "ApControlAccountId", "WhtPayableAccountId", "SourceWhtTaxComponentId", "FundCentreId", "GrantId", "ProjectId", "JournalEntryId", "ReversalJournalEntryId", "Status"
            ON "ApSupplierCreditNotes"
            FOR EACH ROW EXECUTE FUNCTION fn_guard_ap_supplier_credit_note_company();

            CREATE OR REPLACE FUNCTION fn_guard_ap_supplier_credit_note_line_source()
            RETURNS trigger LANGUAGE plpgsql AS $function$
            DECLARE
                v_note_company uuid;
                v_note_return_id uuid;
                v_note_invoice_id uuid;
                v_return_company uuid;
                v_return_id uuid;
                v_return_invoice_line_id uuid;
                v_line_company uuid;
                v_line_invoice_id uuid;
                v_tax_company uuid;
                v_tax_kind text;
                v_tax_invoice_id uuid;
                v_tax_type integer;
                v_cost_centre_company uuid;
                v_account_company uuid;
            BEGIN
                SELECT "CompanyId", "SupplierReturnId", "ApInvoiceId"
                    INTO v_note_company, v_note_return_id, v_note_invoice_id
                    FROM "ApSupplierCreditNotes" WHERE "Id" = NEW."ApSupplierCreditNoteId";
                IF NOT FOUND OR v_note_company IS DISTINCT FROM NEW."CompanyId" THEN
                    RAISE EXCEPTION 'AP supplier credit note line header must belong to the same company.';
                END IF;
                SELECT "CompanyId", "SupplierReturnId", "ApInvoiceLineId"
                    INTO v_return_company, v_return_id, v_return_invoice_line_id
                    FROM "SupplierReturnLines" WHERE "Id" = NEW."SupplierReturnLineId";
                IF NOT FOUND OR v_return_company IS DISTINCT FROM NEW."CompanyId" OR
                    v_return_invoice_line_id IS DISTINCT FROM NEW."ApInvoiceLineId" OR
                    v_return_id IS DISTINCT FROM v_note_return_id THEN
                    RAISE EXCEPTION 'AP supplier credit note line must match its exact same-company supplier return line.';
                END IF;
                IF EXISTS (
                    SELECT 1 FROM "ApSupplierCreditNoteLines" l
                    JOIN "ApSupplierCreditNotes" n ON n."Id" = l."ApSupplierCreditNoteId"
                    WHERE l."CompanyId" = NEW."CompanyId" AND l."SupplierReturnLineId" = NEW."SupplierReturnLineId"
                      AND n."Status" <> 2 AND l."Id" <> NEW."Id"
                ) THEN
                    RAISE EXCEPTION 'A supplier return line may have only one active AP supplier credit-note attribution.';
                END IF;
                SELECT i."CompanyId", l."ApInvoiceId" INTO v_line_company, v_line_invoice_id
                    FROM "ApInvoiceLines" l
                    JOIN "ApInvoices" i ON i."Id" = l."ApInvoiceId"
                    WHERE l."Id" = NEW."ApInvoiceLineId";
                IF NOT FOUND OR v_line_company IS DISTINCT FROM NEW."CompanyId" OR
                    v_line_invoice_id IS DISTINCT FROM v_note_invoice_id THEN
                    RAISE EXCEPTION 'AP supplier credit note line must reference the exact source invoice in the same company.';
                END IF;
                IF NEW."SourceVatTaxComponentId" IS NOT NULL THEN
                    SELECT "CompanyId", "InvoiceKind", "InvoiceId", "TaxType"
                        INTO v_tax_company, v_tax_kind, v_tax_invoice_id, v_tax_type
                        FROM "InvoiceTaxComponents" WHERE "Id" = NEW."SourceVatTaxComponentId";
                    IF NOT FOUND OR v_tax_company IS DISTINCT FROM NEW."CompanyId" OR
                        v_tax_kind IS DISTINCT FROM 'AP' OR v_tax_invoice_id IS DISTINCT FROM v_note_invoice_id OR
                        v_tax_type IS DISTINCT FROM 0 THEN
                        RAISE EXCEPTION 'AP supplier credit VAT source must belong to the same source invoice and company.';
                    END IF;
                END IF;
                IF NEW."CostCentreId" IS NOT NULL THEN
                    SELECT "CompanyId" INTO v_cost_centre_company FROM "CostCentres" WHERE "Id" = NEW."CostCentreId";
                    IF NOT FOUND OR v_cost_centre_company IS DISTINCT FROM NEW."CompanyId" THEN
                        RAISE EXCEPTION 'AP supplier credit note cost centre must belong to the same company.';
                    END IF;
                END IF;
                SELECT "CompanyId" INTO v_account_company FROM "GlAccounts" WHERE "Id" = NEW."ExpenseOrAssetAccountId";
                IF NOT FOUND OR v_account_company IS DISTINCT FROM NEW."CompanyId" THEN
                    RAISE EXCEPTION 'AP supplier credit note expense/asset account must belong to the same company.';
                END IF;
                IF NEW."GrniAccountId" IS NOT NULL THEN
                    SELECT "CompanyId" INTO v_account_company FROM "GlAccounts" WHERE "Id" = NEW."GrniAccountId";
                    IF NOT FOUND OR v_account_company IS DISTINCT FROM NEW."CompanyId" THEN
                        RAISE EXCEPTION 'AP supplier credit note GRNI account must belong to the same company.';
                    END IF;
                END IF;
                IF NEW."PriceVarianceAccountId" IS NOT NULL THEN
                    SELECT "CompanyId" INTO v_account_company FROM "GlAccounts" WHERE "Id" = NEW."PriceVarianceAccountId";
                    IF NOT FOUND OR v_account_company IS DISTINCT FROM NEW."CompanyId" THEN
                        RAISE EXCEPTION 'AP supplier credit note PPV account must belong to the same company.';
                    END IF;
                END IF;
                IF NEW."VatInputAccountId" IS NOT NULL THEN
                    SELECT "CompanyId" INTO v_account_company FROM "GlAccounts" WHERE "Id" = NEW."VatInputAccountId";
                    IF NOT FOUND OR v_account_company IS DISTINCT FROM NEW."CompanyId" THEN
                        RAISE EXCEPTION 'AP supplier credit note VAT account must belong to the same company.';
                    END IF;
                END IF;
                IF NEW."TaxCodeId" IS NOT NULL AND NOT EXISTS (
                    SELECT 1 FROM "TaxCodes" t WHERE t."Id" = NEW."TaxCodeId" AND t."CompanyId" = NEW."CompanyId"
                ) THEN
                    RAISE EXCEPTION 'AP supplier credit note tax code must belong to the same company.';
                END IF;
                RETURN NEW;
            END;
            $function$;

            CREATE TRIGGER TR_ApSupplierCreditNoteLines_SourceCompany
            BEFORE INSERT OR UPDATE OF "CompanyId", "ApSupplierCreditNoteId", "SupplierReturnLineId", "ApInvoiceLineId", "SourceVatTaxComponentId", "CostCentreId", "ExpenseOrAssetAccountId", "GrniAccountId", "PriceVarianceAccountId", "VatInputAccountId", "TaxCodeId"
            ON "ApSupplierCreditNoteLines"
            FOR EACH ROW EXECUTE FUNCTION fn_guard_ap_supplier_credit_note_line_source();

            CREATE OR REPLACE FUNCTION fn_guard_ap_supplier_credit_application_company()
            RETURNS trigger LANGUAGE plpgsql AS $function$
            DECLARE
                v_company uuid;
                v_supplier uuid;
                v_currency text;
            BEGIN
                SELECT "CompanyId", "SupplierId", "Currency"
                    INTO v_company, v_supplier, v_currency
                    FROM "ApSupplierCreditNotes" WHERE "Id" = NEW."ApSupplierCreditNoteId";
                IF NOT FOUND OR v_company IS DISTINCT FROM NEW."CompanyId" THEN
                    RAISE EXCEPTION 'AP supplier credit application note must belong to the same company.';
                END IF;
                IF NOT EXISTS (SELECT 1 FROM "ApInvoices" i
                    WHERE i."Id" = NEW."ApInvoiceId" AND i."CompanyId" = NEW."CompanyId"
                      AND i."SupplierId" = v_supplier AND upper(i."Currency") = upper(v_currency)) THEN
                    RAISE EXCEPTION 'AP supplier credit application invoice must belong to the same supplier, company and currency.';
                END IF;
                RETURN NEW;
            END;
            $function$;

            CREATE TRIGGER TR_ApSupplierCreditApplications_Company
            BEFORE INSERT OR UPDATE OF "CompanyId", "ApSupplierCreditNoteId", "ApInvoiceId"
            ON "ApSupplierCreditApplications"
            FOR EACH ROW EXECUTE FUNCTION fn_guard_ap_supplier_credit_application_company();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER IF EXISTS TR_ApSupplierCreditApplications_Company ON "ApSupplierCreditApplications";
            DROP FUNCTION IF EXISTS fn_guard_ap_supplier_credit_application_company();
            DROP TRIGGER IF EXISTS TR_ApSupplierCreditNoteLines_SourceCompany ON "ApSupplierCreditNoteLines";
            DROP FUNCTION IF EXISTS fn_guard_ap_supplier_credit_note_line_source();
            DROP TRIGGER IF EXISTS TR_ApSupplierCreditNotes_Company ON "ApSupplierCreditNotes";
            DROP FUNCTION IF EXISTS fn_guard_ap_supplier_credit_note_company();
            """);
        migrationBuilder.DropTable(name: "ApSupplierCreditApplications");
        migrationBuilder.DropTable(name: "ApSupplierCreditNoteLines");
        migrationBuilder.DropTable(name: "ApSupplierCreditNotes");
    }
}
