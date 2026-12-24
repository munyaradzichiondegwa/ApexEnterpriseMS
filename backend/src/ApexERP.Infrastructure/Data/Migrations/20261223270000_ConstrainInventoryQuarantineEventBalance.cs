using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261223270000_ConstrainInventoryQuarantineEventBalance")]
public sealed class ConstrainInventoryQuarantineEventBalance : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_InventoryLotQuarantineEvents_InventoryLotBalanceId",
            table: "InventoryLotQuarantineEvents",
            column: "InventoryLotBalanceId");

        migrationBuilder.AddForeignKey(
            name: "FK_InventoryLotQuarantineEvents_InventoryLotBalances_InventoryLotBalanceId",
            table: "InventoryLotQuarantineEvents",
            column: "InventoryLotBalanceId",
            principalTable: "InventoryLotBalances",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_InventoryLotQuarantineEvents_InventoryLotBalances_InventoryLotBalanceId",
            table: "InventoryLotQuarantineEvents");

        migrationBuilder.DropIndex(
            name: "IX_InventoryLotQuarantineEvents_InventoryLotBalanceId",
            table: "InventoryLotQuarantineEvents");
    }
}
