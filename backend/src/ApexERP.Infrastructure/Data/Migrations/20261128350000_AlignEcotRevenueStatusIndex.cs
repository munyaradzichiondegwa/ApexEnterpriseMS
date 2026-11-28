using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261128350000_AlignEcotRevenueStatusIndex")]
public sealed class AlignEcotRevenueStatusIndex : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // The preceding ECOT migration creates this concise index name. Rename it to
        // the final model name; do not drop a generated long name that PostgreSQL may
        // truncate and collide with the adjacent source-reference index.
        migrationBuilder.RenameIndex(
            name: "IX_EcotRevenue_OperatorPeriodStatus",
            table: "ZimbabweElectronicCommerceRevenueRecords",
            newName: "IX_EcotRevenue_Company_Operator_Period_Status");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.RenameIndex(
            name: "IX_EcotRevenue_Company_Operator_Period_Status",
            table: "ZimbabweElectronicCommerceRevenueRecords",
            newName: "IX_EcotRevenue_OperatorPeriodStatus");
    }
}
