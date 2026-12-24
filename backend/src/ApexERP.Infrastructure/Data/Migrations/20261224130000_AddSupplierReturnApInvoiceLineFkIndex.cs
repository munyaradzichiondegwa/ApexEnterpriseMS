using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261224130000_AddSupplierReturnApInvoiceLineFkIndex")]
public sealed class AddSupplierReturnApInvoiceLineFkIndex : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_SupplierReturnLines_ApInvoiceLineId",
            table: "SupplierReturnLines",
            column: "ApInvoiceLineId");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_SupplierReturnLines_ApInvoiceLineId",
            table: "SupplierReturnLines");
    }
}
