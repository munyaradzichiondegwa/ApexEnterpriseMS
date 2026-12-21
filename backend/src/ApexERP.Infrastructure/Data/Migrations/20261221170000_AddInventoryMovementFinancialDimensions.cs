using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261221170000_AddInventoryMovementFinancialDimensions")]
public sealed class AddInventoryMovementFinancialDimensions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "CostCentreId",
            table: "InventoryMovements",
            type: "uuid",
            nullable: true);
        migrationBuilder.AddColumn<Guid>(
            name: "ProjectId",
            table: "InventoryMovements",
            type: "uuid",
            nullable: true);
        migrationBuilder.AddColumn<Guid>(
            name: "FundCentreId",
            table: "InventoryMovements",
            type: "uuid",
            nullable: true);
        migrationBuilder.AddColumn<Guid>(
            name: "GrantId",
            table: "InventoryMovements",
            type: "uuid",
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "CostCentreId", table: "InventoryMovements");
        migrationBuilder.DropColumn(name: "ProjectId", table: "InventoryMovements");
        migrationBuilder.DropColumn(name: "FundCentreId", table: "InventoryMovements");
        migrationBuilder.DropColumn(name: "GrantId", table: "InventoryMovements");
    }
}
