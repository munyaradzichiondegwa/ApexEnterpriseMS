using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations
{
    [DbContext(typeof(ApexErpDbContext))]
    [Migration("20261230190000_AddSupplierFinanceDisclosureRegister")]
    public partial class AddSupplierFinanceDisclosureRegister : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SupplierFinanceArrangements",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ArrangementReference = table.Column<string>(type: "text", nullable: false),
                    FinanceProviderName = table.Column<string>(type: "text", nullable: false),
                    TermsAndConditions = table.Column<string>(type: "text", nullable: false),
                    SecurityAndGuarantees = table.Column<string>(type: "text", nullable: true),
                    EffectiveFrom = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    EffectiveTo = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupplierFinanceArrangements", x => x.Id);
                    table.ForeignKey("FK_SupplierFinanceArrangements_Companies_CompanyId", x => x.CompanyId, "Companies", "Id", onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SupplierFinanceLiabilities",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    ArrangementId = table.Column<Guid>(type: "uuid", nullable: false),
                    ApInvoiceId = table.Column<Guid>(type: "uuid", nullable: false),
                    EntityPaymentDueDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    StatementOfFinancialPositionLineItem = table.Column<string>(type: "text", nullable: false),
                    EvidenceReference = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupplierFinanceLiabilities", x => x.Id);
                    table.ForeignKey("FK_SupplierFinanceLiabilities_Arrangements", x => x.ArrangementId, "SupplierFinanceArrangements", "Id", onDelete: ReferentialAction.Restrict);
                    table.ForeignKey("FK_SupplierFinanceLiabilities_ApInvoices", x => x.ApInvoiceId, "ApInvoices", "Id", onDelete: ReferentialAction.Restrict);
                    table.ForeignKey("FK_SupplierFinanceLiabilities_Companies", x => x.CompanyId, "Companies", "Id", onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "SupplierFinanceProviderPayments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    SupplierFinanceLiabilityId = table.Column<Guid>(type: "uuid", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                    PaymentDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ProviderReference = table.Column<string>(type: "text", nullable: false),
                    EvidenceReference = table.Column<string>(type: "text", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SupplierFinanceProviderPayments", x => x.Id);
                    table.ForeignKey("FK_SupplierFinanceProviderPayments_Liabilities", x => x.SupplierFinanceLiabilityId, "SupplierFinanceLiabilities", "Id", onDelete: ReferentialAction.Restrict);
                    table.ForeignKey("FK_SupplierFinanceProviderPayments_Companies", x => x.CompanyId, "Companies", "Id", onDelete: ReferentialAction.Restrict);
                    table.CheckConstraint("CK_SupplierFinanceProviderPayments_Amount", "\"Amount\" > 0");
                });

            migrationBuilder.CreateIndex("IX_SupplierFinanceArrangements_CompanyId", "SupplierFinanceArrangements", "CompanyId");
            migrationBuilder.CreateIndex("IX_SupplierFinanceArrangements_CompanyId_ArrangementReference", "SupplierFinanceArrangements", new[] { "CompanyId", "ArrangementReference" }, unique: true);
            migrationBuilder.CreateIndex("IX_SupplierFinanceLiabilities_ArrangementId", "SupplierFinanceLiabilities", "ArrangementId");
            migrationBuilder.CreateIndex("IX_SupplierFinanceLiabilities_ApInvoiceId", "SupplierFinanceLiabilities", "ApInvoiceId");
            migrationBuilder.CreateIndex("IX_SupplierFinanceLiabilities_CompanyId", "SupplierFinanceLiabilities", "CompanyId");
            migrationBuilder.CreateIndex("IX_SupplierFinanceLiabilities_CompanyId_ApInvoiceId", "SupplierFinanceLiabilities", new[] { "CompanyId", "ApInvoiceId" }, unique: true);
            migrationBuilder.CreateIndex("IX_SupplierFinanceLiabilities_CompanyId_ArrangementId", "SupplierFinanceLiabilities", new[] { "CompanyId", "ArrangementId" });
            migrationBuilder.CreateIndex("IX_SupplierFinanceProviderPayments_CompanyId", "SupplierFinanceProviderPayments", "CompanyId");
            migrationBuilder.CreateIndex("IX_SupplierFinanceProviderPayments_SupplierFinanceLiabilityId", "SupplierFinanceProviderPayments", "SupplierFinanceLiabilityId");
            migrationBuilder.CreateIndex("IX_SupplierFinanceProviderPayments_CompanyId_SupplierFinanceLiabilityId_ProviderReference", "SupplierFinanceProviderPayments", new[] { "CompanyId", "SupplierFinanceLiabilityId", "ProviderReference" }, unique: true);

            migrationBuilder.Sql("""
CREATE OR REPLACE FUNCTION fn_guard_supplier_finance_company()
RETURNS trigger LANGUAGE plpgsql AS $function$
DECLARE v_company uuid; v_invoice_total numeric; v_invoice_wht numeric;
BEGIN
  IF TG_TABLE_NAME = 'SupplierFinanceLiabilities' THEN
    SELECT "CompanyId" INTO v_company FROM "SupplierFinanceArrangements" WHERE "Id" = NEW."ArrangementId";
    IF NOT FOUND OR v_company IS DISTINCT FROM NEW."CompanyId" THEN
      RAISE EXCEPTION 'Supplier-finance arrangement must belong to the same company.';
    END IF;
    SELECT "CompanyId", "Total", "WhtAmount" INTO v_company, v_invoice_total, v_invoice_wht
      FROM "ApInvoices" WHERE "Id" = NEW."ApInvoiceId";
    IF NOT FOUND OR v_company IS DISTINCT FROM NEW."CompanyId" THEN
      RAISE EXCEPTION 'Supplier-finance AP invoice must belong to the same company.';
    END IF;
    IF NEW."EntityPaymentDueDate" < (SELECT "DueDate" FROM "ApInvoices" WHERE "Id" = NEW."ApInvoiceId") THEN
      RAISE EXCEPTION 'Entity payment due date cannot precede the supplier invoice due date.';
    END IF;
  ELSIF TG_TABLE_NAME = 'SupplierFinanceProviderPayments' THEN
    SELECT "CompanyId" INTO v_company FROM "SupplierFinanceLiabilities" WHERE "Id" = NEW."SupplierFinanceLiabilityId";
    IF NOT FOUND OR v_company IS DISTINCT FROM NEW."CompanyId" THEN
      RAISE EXCEPTION 'Supplier-finance liability must belong to the same company.';
    END IF;
    IF NEW."Amount" <= 0 THEN RAISE EXCEPTION 'Provider payment amount must be positive.'; END IF;
    SELECT i."Total", i."WhtAmount" INTO v_invoice_total, v_invoice_wht
      FROM "ApInvoices" i JOIN "SupplierFinanceLiabilities" l ON l."ApInvoiceId" = i."Id"
      WHERE l."Id" = NEW."SupplierFinanceLiabilityId";
    IF (SELECT COALESCE(SUM(p."Amount"),0) FROM "SupplierFinanceProviderPayments" p
        WHERE p."CompanyId" = NEW."CompanyId" AND p."SupplierFinanceLiabilityId" = NEW."SupplierFinanceLiabilityId"
          AND p."Id" <> NEW."Id") + NEW."Amount" > v_invoice_total - v_invoice_wht + 0.000001 THEN
      RAISE EXCEPTION 'Cumulative provider payments cannot exceed the supplier payable amount.';
    END IF;
  END IF;
  RETURN NEW;
END;
$function$;
CREATE TRIGGER trg_supplier_finance_liability_company
BEFORE INSERT OR UPDATE ON "SupplierFinanceLiabilities"
FOR EACH ROW EXECUTE FUNCTION fn_guard_supplier_finance_company();
CREATE TRIGGER trg_supplier_finance_provider_payment_company
BEFORE INSERT OR UPDATE ON "SupplierFinanceProviderPayments"
FOR EACH ROW EXECUTE FUNCTION fn_guard_supplier_finance_company();
""");
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS trg_supplier_finance_provider_payment_company ON \"SupplierFinanceProviderPayments\"; DROP TRIGGER IF EXISTS trg_supplier_finance_liability_company ON \"SupplierFinanceLiabilities\"; DROP FUNCTION IF EXISTS fn_guard_supplier_finance_company();");
            migrationBuilder.DropTable(name: "SupplierFinanceProviderPayments");
            migrationBuilder.DropTable(name: "SupplierFinanceLiabilities");
            migrationBuilder.DropTable(name: "SupplierFinanceArrangements");
        }
    }
}