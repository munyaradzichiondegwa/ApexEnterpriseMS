using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261223210000_AddManufacturingStandardCostSnapshots")]
public sealed class AddManufacturingStandardCostSnapshots : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<decimal>(
            name: "StandardUnitCost",
            table: "BomLines",
            type: "numeric(20,6)",
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.AddColumn<decimal>(
            name: "StandardLabourRatePerHour",
            table: "WorkOrderRoutingOperations",
            type: "numeric(20,6)",
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.AddColumn<decimal>(
            name: "StandardOverheadRatePerHour",
            table: "WorkOrderRoutingOperations",
            type: "numeric(20,6)",
            nullable: false,
            defaultValue: 0m);

        // Preserve a deterministic baseline for existing BOM versions and scheduled routes.
        migrationBuilder.Sql("""
            UPDATE "BomLines" AS line
            SET "StandardUnitCost" = item."AverageCost"
            FROM "InventoryItems" AS item
            WHERE item."Id" = line."ComponentItemId"
              AND item."CompanyId" = (SELECT bom."CompanyId" FROM "BomHeaders" AS bom WHERE bom."Id" = line."BomHeaderId");
            """);

        migrationBuilder.Sql("""
            UPDATE "WorkOrderRoutingOperations" AS operation
            SET "StandardLabourRatePerHour" = centre."LabourRatePerHour",
                "StandardOverheadRatePerHour" = centre."OverheadRatePerHour"
            FROM "ManufacturingWorkCentres" AS centre
            WHERE centre."Id" = operation."WorkCentreId"
              AND centre."CompanyId" = operation."CompanyId";
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "StandardUnitCost", table: "BomLines");
        migrationBuilder.DropColumn(name: "StandardLabourRatePerHour", table: "WorkOrderRoutingOperations");
        migrationBuilder.DropColumn(name: "StandardOverheadRatePerHour", table: "WorkOrderRoutingOperations");
    }
}
