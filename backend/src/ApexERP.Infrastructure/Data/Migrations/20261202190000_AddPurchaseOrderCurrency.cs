using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261202190000_AddPurchaseOrderCurrency")]
public sealed class AddPurchaseOrderCurrency : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Existing rows deliberately remain NULL: the historical contract denomination
        // cannot be reconstructed safely from a vendor's current master-data currency.
        migrationBuilder.AddColumn<string>(
            name: "Currency",
            table: "PurchaseOrders",
            type: "character varying(3)",
            maxLength: 3,
            nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "Currency", table: "PurchaseOrders");
    }
}
