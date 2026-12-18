using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261218190000_AddProcurementProjectAttribution")]
public sealed class AddProcurementProjectAttribution : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "ProjectId",
            table: "PurchaseOrders",
            type: "uuid",
            nullable: true);
        migrationBuilder.AddColumn<Guid>(
            name: "ProjectId",
            table: "ApInvoices",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_PurchaseOrders_ProjectId",
            table: "PurchaseOrders",
            column: "ProjectId");
        migrationBuilder.CreateIndex(
            name: "IX_ApInvoices_ProjectId",
            table: "ApInvoices",
            column: "ProjectId");

        migrationBuilder.AddForeignKey(
            name: "FK_PurchaseOrders_Projects_ProjectId",
            table: "PurchaseOrders",
            column: "ProjectId",
            principalTable: "Projects",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
        migrationBuilder.AddForeignKey(
            name: "FK_ApInvoices_Projects_ProjectId",
            table: "ApInvoices",
            column: "ProjectId",
            principalTable: "Projects",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_PurchaseOrders_Projects_ProjectId",
            table: "PurchaseOrders");
        migrationBuilder.DropForeignKey(
            name: "FK_ApInvoices_Projects_ProjectId",
            table: "ApInvoices");

        migrationBuilder.DropIndex(
            name: "IX_PurchaseOrders_ProjectId",
            table: "PurchaseOrders");
        migrationBuilder.DropIndex(
            name: "IX_ApInvoices_ProjectId",
            table: "ApInvoices");

        migrationBuilder.DropColumn(name: "ProjectId", table: "PurchaseOrders");
        migrationBuilder.DropColumn(name: "ProjectId", table: "ApInvoices");
    }
}
