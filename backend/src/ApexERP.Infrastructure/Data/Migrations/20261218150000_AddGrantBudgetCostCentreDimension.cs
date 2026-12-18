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

        migrationBuilder.CreateIndex(
            name: "UX_GrantBudgetLines_DimensionPeriod",
            table: "GrantBudgetLines",
            columns: new[] { "GrantId", "GlAccountId", "CostCentreId", "PeriodYear", "PeriodMonth" },
            unique: true,
            nullsDistinct: false);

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

        migrationBuilder.DropIndex(
            name: "UX_GrantBudgetLines_DimensionPeriod",
            table: "GrantBudgetLines");

        migrationBuilder.DropIndex(
            name: "IX_GrantBudgetLines_CostCentreId",
            table: "GrantBudgetLines");

        migrationBuilder.DropColumn(
            name: "CostCentreId",
            table: "GrantBudgetLines");
    }
}
