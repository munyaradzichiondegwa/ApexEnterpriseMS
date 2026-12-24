using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261221100000_AddInventoryCountAndTraceability")]
public sealed class AddInventoryCountAndTraceability : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(name: "RequiresLotTracking", table: "InventoryItems", type: "boolean", nullable: false, defaultValue: false);
        migrationBuilder.AddColumn<bool>(name: "RequiresSerialTracking", table: "InventoryItems", type: "boolean", nullable: false, defaultValue: false);
        migrationBuilder.AddColumn<bool>(name: "RequiresExpiryTracking", table: "InventoryItems", type: "boolean", nullable: false, defaultValue: false);

        migrationBuilder.CreateTable(
            name: "InventoryLotBalances",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                InventoryItemId = table.Column<Guid>(type: "uuid", nullable: false),
                WarehouseId = table.Column<Guid>(type: "uuid", nullable: true),
                LotNumber = table.Column<string>(type: "text", nullable: false),
                SerialNumber = table.Column<string>(type: "text", nullable: true),
                ExpiryDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                QuantityOnHand = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                UnitCost = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                SourceMovementId = table.Column<Guid>(type: "uuid", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table => table.PrimaryKey("PK_InventoryLotBalances", x => x.Id));

        migrationBuilder.CreateTable(
            name: "InventoryCounts",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                CountNumber = table.Column<string>(type: "text", nullable: false),
                WarehouseId = table.Column<Guid>(type: "uuid", nullable: true),
                CountDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                Status = table.Column<string>(type: "text", nullable: false),
                PreparedBy = table.Column<Guid>(type: "uuid", nullable: false),
                PostedBy = table.Column<Guid>(type: "uuid", nullable: true),
                PostedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table => table.PrimaryKey("PK_InventoryCounts", x => x.Id));

        migrationBuilder.CreateTable(
            name: "InventoryCountLines",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                InventoryCountId = table.Column<Guid>(type: "uuid", nullable: false),
                InventoryItemId = table.Column<Guid>(type: "uuid", nullable: false),
                InventoryLotBalanceId = table.Column<Guid>(type: "uuid", nullable: true),
                ExpectedQuantity = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                CountedQuantity = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                IsCounted = table.Column<bool>(type: "boolean", nullable: false),
                CountedBy = table.Column<Guid>(type: "uuid", nullable: true),
                CountedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                UnitCost = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                CountedLotNumber = table.Column<string>(type: "text", nullable: true),
                CountedSerialNumber = table.Column<string>(type: "text", nullable: true),
                CountedExpiryDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                AdjustmentMovementId = table.Column<Guid>(type: "uuid", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table => table.PrimaryKey("PK_InventoryCountLines", x => x.Id));

        migrationBuilder.CreateIndex(name: "IX_InventoryLotBalances_CompanyId_InventoryItemId_WarehouseId_LotNumber", table: "InventoryLotBalances", columns: new[] { "CompanyId", "InventoryItemId", "WarehouseId", "LotNumber" });
        migrationBuilder.CreateIndex(name: "IX_InventoryLotBalances_CompanyId_InventoryItemId_SerialNumber", table: "InventoryLotBalances", columns: new[] { "CompanyId", "InventoryItemId", "SerialNumber" }, unique: true, filter: "\"SerialNumber\" IS NOT NULL");
        migrationBuilder.CreateIndex(name: "IX_InventoryLotBalances_CompanyId_InventoryItemId_ExpiryDate", table: "InventoryLotBalances", columns: new[] { "CompanyId", "InventoryItemId", "ExpiryDate" });
        migrationBuilder.CreateIndex(name: "IX_InventoryCounts_CompanyId_CountNumber", table: "InventoryCounts", columns: new[] { "CompanyId", "CountNumber" }, unique: true);
        migrationBuilder.CreateIndex(name: "IX_InventoryCountLines_CompanyId_InventoryCountId_InventoryItemId_InventoryLotBalanceId", table: "InventoryCountLines", columns: new[] { "CompanyId", "InventoryCountId", "InventoryItemId", "InventoryLotBalanceId" });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "InventoryCountLines");
        migrationBuilder.DropTable(name: "InventoryCounts");
        migrationBuilder.DropTable(name: "InventoryLotBalances");
        migrationBuilder.DropColumn(name: "RequiresLotTracking", table: "InventoryItems");
        migrationBuilder.DropColumn(name: "RequiresSerialTracking", table: "InventoryItems");
        migrationBuilder.DropColumn(name: "RequiresExpiryTracking", table: "InventoryItems");
    }
}