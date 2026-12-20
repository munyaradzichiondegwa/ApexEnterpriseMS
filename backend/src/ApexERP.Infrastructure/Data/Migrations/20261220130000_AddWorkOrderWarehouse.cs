using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261220130000_AddWorkOrderWarehouse")]
public sealed partial class AddWorkOrderWarehouse : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "WarehouseId",
            table: "WorkOrders",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_WorkOrders_WarehouseId",
            table: "WorkOrders",
            column: "WarehouseId");

        migrationBuilder.AddForeignKey(
            name: "FK_WorkOrders_Warehouses_WarehouseId",
            table: "WorkOrders",
            column: "WarehouseId",
            principalTable: "Warehouses",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_WorkOrders_Warehouses_WarehouseId",
            table: "WorkOrders");

        migrationBuilder.DropIndex(
            name: "IX_WorkOrders_WarehouseId",
            table: "WorkOrders");

        migrationBuilder.DropColumn(
            name: "WarehouseId",
            table: "WorkOrders");
    }
}
