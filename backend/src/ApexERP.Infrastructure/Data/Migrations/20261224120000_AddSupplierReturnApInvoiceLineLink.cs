using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261224120000_AddSupplierReturnApInvoiceLineLink")]
public sealed class AddSupplierReturnApInvoiceLineLink : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "ApInvoiceLineId",
            table: "SupplierReturnLines",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_SupplierReturnLines_CompanyId_ApInvoiceLineId",
            table: "SupplierReturnLines",
            columns: new[] { "CompanyId", "ApInvoiceLineId" });

        migrationBuilder.AddForeignKey(
            name: "FK_SupplierReturnLines_ApInvoiceLines_ApInvoiceLineId",
            table: "SupplierReturnLines",
            column: "ApInvoiceLineId",
            principalTable: "ApInvoiceLines",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);

        migrationBuilder.Sql("""
            CREATE OR REPLACE FUNCTION fn_guard_supplier_return_ap_invoice_line_company()
            RETURNS trigger LANGUAGE plpgsql AS $function$
            DECLARE
                v_invoice_company uuid;
            BEGIN
                IF NEW."ApInvoiceLineId" IS NULL THEN
                    RETURN NEW;
                END IF;

                SELECT invoice."CompanyId" INTO v_invoice_company
                FROM "ApInvoiceLines" invoice_line
                JOIN "ApInvoices" invoice ON invoice."Id" = invoice_line."ApInvoiceId"
                WHERE invoice_line."Id" = NEW."ApInvoiceLineId";

                IF NOT FOUND OR v_invoice_company IS DISTINCT FROM NEW."CompanyId" THEN
                    RAISE EXCEPTION 'Supplier return AP invoice line must belong to the same company.';
                END IF;

                RETURN NEW;
            END;
            $function$;

            CREATE TRIGGER TR_SupplierReturnLines_ApInvoiceLineCompany
            BEFORE INSERT OR UPDATE OF "CompanyId", "ApInvoiceLineId"
            ON "SupplierReturnLines"
            FOR EACH ROW EXECUTE FUNCTION fn_guard_supplier_return_ap_invoice_line_company();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_SupplierReturnLines_ApInvoiceLines_ApInvoiceLineId",
            table: "SupplierReturnLines");
        migrationBuilder.DropIndex(
            name: "IX_SupplierReturnLines_CompanyId_ApInvoiceLineId",
            table: "SupplierReturnLines");
        migrationBuilder.Sql("""
            DROP TRIGGER IF EXISTS TR_SupplierReturnLines_ApInvoiceLineCompany ON "SupplierReturnLines";
            DROP FUNCTION IF EXISTS fn_guard_supplier_return_ap_invoice_line_company();
            """);
        migrationBuilder.DropColumn(
            name: "ApInvoiceLineId",
            table: "SupplierReturnLines");
    }
}