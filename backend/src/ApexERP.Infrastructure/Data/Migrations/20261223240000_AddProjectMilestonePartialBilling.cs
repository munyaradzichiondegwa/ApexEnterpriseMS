using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261223240000_AddProjectMilestonePartialBilling")]
public sealed class AddProjectMilestonePartialBilling : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<decimal>(
            name: "BilledAmount",
            table: "ProjectMilestones",
            type: "numeric(20,6)",
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.Sql("""
            UPDATE "ProjectMilestones"
            SET "BilledAmount" = "Amount"
            WHERE "Status" = 'Billed';
            """);

        migrationBuilder.CreateTable(
            name: "ProjectMilestoneBillings",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectMilestoneId = table.Column<Guid>(type: "uuid", nullable: false),
                InvoiceId = table.Column<Guid>(type: "uuid", nullable: false),
                Amount = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                BilledBy = table.Column<Guid>(type: "uuid", nullable: false),
                BilledAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table => table.PrimaryKey("PK_ProjectMilestoneBillings", x => x.Id));

        migrationBuilder.CreateIndex(
            name: "IX_ProjectMilestoneBillings_CompanyId_InvoiceId",
            table: "ProjectMilestoneBillings",
            columns: new[] { "CompanyId", "InvoiceId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_ProjectMilestoneBillings_CompanyId_ProjectMilestoneId_BilledAt",
            table: "ProjectMilestoneBillings",
            columns: new[] { "CompanyId", "ProjectMilestoneId", "BilledAt" });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "ProjectMilestoneBillings");
        migrationBuilder.DropColumn(name: "BilledAmount", table: "ProjectMilestones");
    }
}
