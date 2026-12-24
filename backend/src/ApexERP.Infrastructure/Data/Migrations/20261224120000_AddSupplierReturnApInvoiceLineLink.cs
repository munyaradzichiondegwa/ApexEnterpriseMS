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
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_SupplierReturnLines_ApInvoiceLines_ApInvoiceLineId",
            table: "SupplierReturnLines");
        migrationBuilder.DropIndex(
            name: "IX_SupplierReturnLines_CompanyId_ApInvoiceLineId",
            table: "SupplierReturnLines");
        migrationBuilder.DropColumn(
            name: "ApInvoiceLineId",
            table: "SupplierReturnLines");
    }
}