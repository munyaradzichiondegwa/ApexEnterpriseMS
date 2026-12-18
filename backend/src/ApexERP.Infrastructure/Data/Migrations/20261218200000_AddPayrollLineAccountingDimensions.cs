using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261218200000_AddPayrollLineAccountingDimensions")]
public sealed class AddPayrollLineAccountingDimensions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "ProjectId", table: "AccrualSchedules");

        migrationBuilder.AddColumn<Guid>(name: "CostCentreId", table: "PayrollLines", type: "uuid", nullable: true);
        migrationBuilder.AddColumn<Guid>(name: "FundCentreId", table: "PayrollLines", type: "uuid", nullable: true);
        migrationBuilder.AddColumn<Guid>(name: "GrantId", table: "PayrollLines", type: "uuid", nullable: true);
        migrationBuilder.AddColumn<Guid>(name: "ProjectId", table: "PayrollLines", type: "uuid", nullable: true);
        migrationBuilder.AddColumn<Guid>(name: "ProjectId", table: "Departments", type: "uuid", nullable: true);

        migrationBuilder.CreateIndex(name: "IX_PayrollLines_CostCentreId", table: "PayrollLines", column: "CostCentreId");
        migrationBuilder.CreateIndex(name: "IX_PayrollLines_FundCentreId", table: "PayrollLines", column: "FundCentreId");
        migrationBuilder.CreateIndex(name: "IX_PayrollLines_GrantId", table: "PayrollLines", column: "GrantId");
        migrationBuilder.CreateIndex(name: "IX_PayrollLines_ProjectId", table: "PayrollLines", column: "ProjectId");
        migrationBuilder.CreateIndex(name: "IX_Departments_ProjectId", table: "Departments", column: "ProjectId");

        migrationBuilder.AddForeignKey(name: "FK_PayrollLines_CostCentres_CostCentreId", table: "PayrollLines",
            column: "CostCentreId", principalTable: "CostCentres", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
        migrationBuilder.AddForeignKey(name: "FK_PayrollLines_FundCentres_FundCentreId", table: "PayrollLines",
            column: "FundCentreId", principalTable: "FundCentres", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
        migrationBuilder.AddForeignKey(name: "FK_PayrollLines_Grants_GrantId", table: "PayrollLines",
            column: "GrantId", principalTable: "Grants", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
        migrationBuilder.AddForeignKey(name: "FK_PayrollLines_Projects_ProjectId", table: "PayrollLines",
            column: "ProjectId", principalTable: "Projects", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
        migrationBuilder.AddForeignKey(name: "FK_Departments_Projects_ProjectId", table: "Departments",
            column: "ProjectId", principalTable: "Projects", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(name: "FK_Departments_Projects_ProjectId", table: "Departments");
        migrationBuilder.DropForeignKey(name: "FK_PayrollLines_Projects_ProjectId", table: "PayrollLines");
        migrationBuilder.DropForeignKey(name: "FK_PayrollLines_CostCentres_CostCentreId", table: "PayrollLines");
        migrationBuilder.DropForeignKey(name: "FK_PayrollLines_FundCentres_FundCentreId", table: "PayrollLines");
        migrationBuilder.DropForeignKey(name: "FK_PayrollLines_Grants_GrantId", table: "PayrollLines");

        migrationBuilder.DropIndex(name: "IX_Departments_ProjectId", table: "Departments");
        migrationBuilder.DropIndex(name: "IX_PayrollLines_ProjectId", table: "PayrollLines");
        migrationBuilder.DropIndex(name: "IX_PayrollLines_CostCentreId", table: "PayrollLines");
        migrationBuilder.DropIndex(name: "IX_PayrollLines_FundCentreId", table: "PayrollLines");
        migrationBuilder.DropIndex(name: "IX_PayrollLines_GrantId", table: "PayrollLines");

        migrationBuilder.DropColumn(name: "ProjectId", table: "Departments");
        migrationBuilder.DropColumn(name: "ProjectId", table: "PayrollLines");
        migrationBuilder.DropColumn(name: "CostCentreId", table: "PayrollLines");
        migrationBuilder.DropColumn(name: "FundCentreId", table: "PayrollLines");
        migrationBuilder.DropColumn(name: "GrantId", table: "PayrollLines");

        migrationBuilder.AddColumn<Guid>(name: "ProjectId", table: "AccrualSchedules", type: "uuid", nullable: true);
    }
}
