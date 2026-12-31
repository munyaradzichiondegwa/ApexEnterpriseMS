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
                DO $migration$
                BEGIN
                    IF EXISTS (
                        SELECT 1
                        FROM "SupplierFinanceProviderPayments"
                        GROUP BY "CompanyId", "SupplierFinanceLiabilityId", lower("ProviderReference")
                        HAVING COUNT(*) > 1
                    ) THEN
                        RAISE EXCEPTION 'Cannot enforce case-insensitive supplier-finance provider-reference uniqueness: existing case-only duplicates must be reconciled against provider evidence before retrying.';
                    END IF;
                END;
                $migration$;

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