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
            "ApSupplierCreditNotes", new[] { "CompanyId", "SupplierReturnId", "ApInvoiceId" }, unique: true);
        migrationBuilder.CreateIndex("IX_ApSupplierCreditNotes_CompanyId_SupplierId_Status_CreditNoteDate",
            "ApSupplierCreditNotes", new[] { "CompanyId", "SupplierId", "Status", "CreditNoteDate" });
        migrationBuilder.CreateIndex("IX_ApSupplierCreditNotes_ApInvoiceId", "ApSupplierCreditNotes", "ApInvoiceId");
        migrationBuilder.CreateIndex("IX_ApSupplierCreditNotes_ApControlAccountId", "ApSupplierCreditNotes", "ApControlAccountId");
        migrationBuilder.CreateIndex("IX_ApSupplierCreditNotes_SupplierId", "ApSupplierCreditNotes", "SupplierId");
        migrationBuilder.CreateIndex("IX_ApSupplierCreditNotes_SupplierReturnId", "ApSupplierCreditNotes", "SupplierReturnId");
        migrationBuilder.CreateIndex("IX_ApSupplierCreditNotes_WhtPayableAccountId", "ApSupplierCreditNotes", "WhtPayableAccountId");

        migrationBuilder.CreateIndex("IX_ApSupplierCreditNoteLines_CompanyId_SupplierReturnLineId",
            "ApSupplierCreditNoteLines", new[] { "CompanyId", "SupplierReturnLineId" }, unique: true);
        migrationBuilder.CreateIndex("IX_ApSupplierCreditNoteLines_CompanyId_ApSupplierCreditNoteId_ApInvoiceLineId",
            "ApSupplierCreditNoteLines", new[] { "CompanyId", "ApSupplierCreditNoteId", "ApInvoiceLineId" });
        migrationBuilder.CreateIndex("IX_ApSupplierCreditNoteLines_ApInvoiceLineId", "ApSupplierCreditNoteLines", "ApInvoiceLineId");
        migrationBuilder.CreateIndex("IX_ApSupplierCreditNoteLines_ApSupplierCreditNoteId", "ApSupplierCreditNoteLines", "ApSupplierCreditNoteId");
        migrationBuilder.CreateIndex("IX_ApSupplierCreditNoteLines_SourceVatTaxComponentId", "ApSupplierCreditNoteLines", "SourceVatTaxComponentId");
        migrationBuilder.CreateIndex("IX_ApSupplierCreditNoteLines_SupplierReturnLineId", "ApSupplierCreditNoteLines", "SupplierReturnLineId");

        migrationBuilder.CreateIndex("IX_ApSupplierCreditApplications_CompanyId_ApSupplierCreditNoteId_ApInvoiceId_ApplicationDate",
            "ApSupplierCreditApplications", new[] { "CompanyId", "ApSupplierCreditNoteId", "ApInvoiceId", "ApplicationDate" });
        migrationBuilder.CreateIndex("IX_ApSupplierCreditApplications_ApInvoiceId", "ApSupplierCreditApplications", "ApInvoiceId");
        migrationBuilder.CreateIndex("IX_ApSupplierCreditApplications_ApSupplierCreditNoteId", "ApSupplierCreditApplications", "ApSupplierCreditNoteId");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "ApSupplierCreditApplications");
        migrationBuilder.DropTable(name: "ApSupplierCreditNoteLines");
        migrationBuilder.DropTable(name: "ApSupplierCreditNotes");
    }
}
