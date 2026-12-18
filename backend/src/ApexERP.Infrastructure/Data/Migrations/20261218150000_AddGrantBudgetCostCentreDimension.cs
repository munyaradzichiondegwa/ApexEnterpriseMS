using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261218150000_AddGrantBudgetCostCentreDimension")]
public sealed class AddGrantBudgetCostCentreDimension : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "CostCentreId",
            table: "GrantBudgetLines",
            type: "uuid",
            nullable: true);

        // The new composite index starts with GrantId and replaces the redundant FK-only index.
        migrationBuilder.DropIndex(
            name: "IX_GrantBudgetLines_GrantId",
            table: "GrantBudgetLines");

        migrationBuilder.Sql("""
            CREATE UNIQUE INDEX "UX_GrantBudgetLines_DimensionPeriod"
            ON "GrantBudgetLines" ("GrantId", "GlAccountId", "CostCentreId", "PeriodYear", "PeriodMonth")
            NULLS NOT DISTINCT;
            """);

        migrationBuilder.CreateIndex(
            name: "IX_GrantBudgetLines_CostCentreId",
            table: "GrantBudgetLines",
            column: "CostCentreId");

        migrationBuilder.AddForeignKey(
            name: "FK_GrantBudgetLines_CostCentres_CostCentreId",
            table: "GrantBudgetLines",
            column: "CostCentreId",
            principalTable: "CostCentres",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_GrantBudgetLines_CostCentres_CostCentreId",
            table: "GrantBudgetLines");

        migrationBuilder.Sql("""DROP INDEX IF EXISTS "UX_GrantBudgetLines_DimensionPeriod";""");

        migrationBuilder.DropIndex(
            name: "IX_GrantBudgetLines_CostCentreId",
            table: "GrantBudgetLines");

        migrationBuilder.DropColumn(
            name: "CostCentreId",
            table: "GrantBudgetLines");

        migrationBuilder.CreateIndex(
            name: "IX_GrantBudgetLines_GrantId",
            table: "GrantBudgetLines",
            column: "GrantId");
    }
}
