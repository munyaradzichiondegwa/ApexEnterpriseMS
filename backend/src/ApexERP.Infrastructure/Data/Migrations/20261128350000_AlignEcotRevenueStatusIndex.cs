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
        migrationBuilder.DropIndex(
            name: "IX_ZimbabweElectronicCommerceRevenueRecords_CompanyId_OperatorId_TaxYear_TaxQuarter_Status",
            table: "ZimbabweElectronicCommerceRevenueRecords");

        migrationBuilder.CreateIndex(
            name: "IX_EcotRevenue_Company_Operator_Period_Status",
            table: "ZimbabweElectronicCommerceRevenueRecords",
            columns: new[] { "CompanyId", "OperatorId", "TaxYear", "TaxQuarter", "Status" });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_EcotRevenue_Company_Operator_Period_Status",
            table: "ZimbabweElectronicCommerceRevenueRecords");

        migrationBuilder.CreateIndex(
            name: "IX_ZimbabweElectronicCommerceRevenueRecords_CompanyId_OperatorId_TaxYear_TaxQuarter_Status",
            table: "ZimbabweElectronicCommerceRevenueRecords",
            columns: new[] { "CompanyId", "OperatorId", "TaxYear", "TaxQuarter", "Status" });
    }
}
