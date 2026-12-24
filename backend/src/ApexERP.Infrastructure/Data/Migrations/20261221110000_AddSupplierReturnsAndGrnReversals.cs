using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261221110000_AddSupplierReturnsAndGrnReversals")]
public sealed class AddSupplierReturnsAndGrnReversals : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(name: "InventoryMovementId", table: "GoodsReceiptLines", type: "uuid", nullable: true);
        migrationBuilder.AddColumn<string>(name: "LotNumber", table: "GoodsReceiptLines", type: "text", nullable: true);
        migrationBuilder.AddColumn<string>(name: "SerialNumber", table: "GoodsReceiptLines", type: "text", nullable: true);
        migrationBuilder.AddColumn<DateTime>(name: "ExpiryDate", table: "GoodsReceiptLines", type: "timestamp with time zone", nullable: true);
        migrationBuilder.CreateTable(
            name: "SupplierReturns",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                ReturnNumber = table.Column<string>(type: "text", nullable: false),
                GoodsReceiptId = table.Column<Guid>(type: "uuid", nullable: false),
                PurchaseOrderId = table.Column<Guid>(type: "uuid", nullable: false),
                ReturnDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                Reason = table.Column<string>(type: "text", nullable: false),
                Status = table.Column<string>(type: "text", nullable: false),
                IsFullGrnReversal = table.Column<bool>(type: "boolean", nullable: false),
                PreparedBy = table.Column<Guid>(type: "uuid", nullable: false),
                PostedBy = table.Column<Guid>(type: "uuid", nullable: true),
                PostedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table => table.PrimaryKey("PK_SupplierReturns", x => x.Id));

        migrationBuilder.CreateTable(
            name: "SupplierReturnLines",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                SupplierReturnId = table.Column<Guid>(type: "uuid", nullable: false),
                GoodsReceiptLineId = table.Column<Guid>(type: "uuid", nullable: false),
                InventoryItemId = table.Column<Guid>(type: "uuid", nullable: false),
                Quantity = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                UnitCost = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                InventoryMovementId = table.Column<Guid>(type: "uuid", nullable: true),
                JournalEntryId = table.Column<Guid>(type: "uuid", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table => table.PrimaryKey("PK_SupplierReturnLines", x => x.Id));

        migrationBuilder.CreateIndex(name: "IX_SupplierReturns_CompanyId_ReturnNumber",
            table: "SupplierReturns", columns: new[] { "CompanyId", "ReturnNumber" }, unique: true);
        migrationBuilder.CreateIndex(name: "IX_SupplierReturnLines_SupplierReturnId",
            table: "SupplierReturnLines", column: "SupplierReturnId");
        migrationBuilder.CreateIndex(name: "IX_SupplierReturnLines_CompanyId_SupplierReturnId_GoodsReceiptLineId",
            table: "SupplierReturnLines", columns: new[] { "CompanyId", "SupplierReturnId", "GoodsReceiptLineId" }, unique: true);
        migrationBuilder.AddForeignKey(name: "FK_SupplierReturnLines_SupplierReturns_SupplierReturnId",
            table: "SupplierReturnLines", column: "SupplierReturnId",
            principalTable: "SupplierReturns", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(name: "FK_SupplierReturnLines_SupplierReturns_SupplierReturnId", table: "SupplierReturnLines");
        migrationBuilder.DropTable(name: "SupplierReturnLines");
        migrationBuilder.DropTable(name: "SupplierReturns");
        migrationBuilder.DropColumn(name: "InventoryMovementId", table: "GoodsReceiptLines");
        migrationBuilder.DropColumn(name: "LotNumber", table: "GoodsReceiptLines");
        migrationBuilder.DropColumn(name: "SerialNumber", table: "GoodsReceiptLines");
        migrationBuilder.DropColumn(name: "ExpiryDate", table: "GoodsReceiptLines");
    }
}