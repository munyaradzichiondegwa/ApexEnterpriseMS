using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations
{
    [DbContext(typeof(ApexErpDbContext))]
    [Migration("20261231210000_EnforceCaseInsensitiveSupplierFinanceProviderReference")]
    public sealed class EnforceCaseInsensitiveSupplierFinanceProviderReference : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SupplierFinanceProviderPayments_CompanyId_SupplierFinanceLiabilityId_ProviderReference",
                table: "SupplierFinanceProviderPayments");

            migrationBuilder.Sql("""
                CREATE UNIQUE INDEX "UX_SupplierFinanceProviderPayments_CompanyId_LiabilityId_ProviderReference_CI"
                ON "SupplierFinanceProviderPayments"
                    ("CompanyId", "SupplierFinanceLiabilityId", lower("ProviderReference"));
                """);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP INDEX IF EXISTS "UX_SupplierFinanceProviderPayments_CompanyId_LiabilityId_ProviderReference_CI";
                """);

            migrationBuilder.CreateIndex(
                name: "IX_SupplierFinanceProviderPayments_CompanyId_SupplierFinanceLiabilityId_ProviderReference",
                table: "SupplierFinanceProviderPayments",
                columns: new[] { "CompanyId", "SupplierFinanceLiabilityId", "ProviderReference" },
                unique: true);
        }
    }
}