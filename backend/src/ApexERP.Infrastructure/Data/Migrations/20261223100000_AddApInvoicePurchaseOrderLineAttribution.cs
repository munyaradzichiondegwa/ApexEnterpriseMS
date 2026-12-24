using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261223100000_AddApInvoicePurchaseOrderLineAttribution")]
public sealed class AddApInvoicePurchaseOrderLineAttribution : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "PurchaseOrderLineId",
            table: "ApInvoiceLines",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_ApInvoiceLines_PurchaseOrderLineId",
            table: "ApInvoiceLines",
            column: "PurchaseOrderLineId");

        migrationBuilder.AddForeignKey(
            name: "FK_ApInvoiceLines_PurchaseOrderLines_PurchaseOrderLineId",
            table: "ApInvoiceLines",
            column: "PurchaseOrderLineId",
            principalTable: "PurchaseOrderLines",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_ApInvoiceLines_PurchaseOrderLines_PurchaseOrderLineId",
            table: "ApInvoiceLines");
        migrationBuilder.DropIndex(
            name: "IX_ApInvoiceLines_PurchaseOrderLineId",
            table: "ApInvoiceLines");
        migrationBuilder.DropColumn(
            name: "PurchaseOrderLineId",
            table: "ApInvoiceLines");
    }
}
