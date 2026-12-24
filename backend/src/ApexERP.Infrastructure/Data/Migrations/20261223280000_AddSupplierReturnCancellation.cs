using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261223280000_AddSupplierReturnCancellation")]
public sealed class AddSupplierReturnCancellation : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "CancelledBy", table: "SupplierReturns",
            type: "uuid", nullable: true);
        migrationBuilder.AddColumn<DateTime>(
            name: "CancelledAt", table: "SupplierReturns",
            type: "timestamp with time zone", nullable: true);
        migrationBuilder.AddColumn<string>(
            name: "CancellationReason", table: "SupplierReturns",
            type: "text", nullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "CancelledBy", table: "SupplierReturns");
        migrationBuilder.DropColumn(name: "CancelledAt", table: "SupplierReturns");
        migrationBuilder.DropColumn(name: "CancellationReason", table: "SupplierReturns");
    }
}
