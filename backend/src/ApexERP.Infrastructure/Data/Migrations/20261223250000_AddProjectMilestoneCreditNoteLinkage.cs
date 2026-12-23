using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261223250000_AddProjectMilestoneCreditNoteLinkage")]
public sealed class AddProjectMilestoneCreditNoteLinkage : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<decimal>(
            name: "CreditedAmount",
            table: "ProjectMilestones",
            type: "numeric(20,6)",
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.CreateTable(
            name: "ProjectMilestoneCredits",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectMilestoneId = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectMilestoneBillingId = table.Column<Guid>(type: "uuid", nullable: false),
                CreditNoteId = table.Column<Guid>(type: "uuid", nullable: false),
                InvoiceId = table.Column<Guid>(type: "uuid", nullable: false),
                Amount = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                LinkedBy = table.Column<Guid>(type: "uuid", nullable: false),
                LinkedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table => table.PrimaryKey("PK_ProjectMilestoneCredits", x => x.Id));

        migrationBuilder.CreateIndex(
            name: "IX_ProjectMilestoneCredits_CompanyId_CreditNoteId",
            table: "ProjectMilestoneCredits",
            columns: new[] { "CompanyId", "CreditNoteId" },
            unique: true);

        migrationBuilder.CreateIndex(
            name: "IX_ProjectMilestoneCredits_CompanyId_ProjectMilestoneId_LinkedAt",
            table: "ProjectMilestoneCredits",
            columns: new[] { "CompanyId", "ProjectMilestoneId", "LinkedAt" });

        migrationBuilder.CreateIndex(
            name: "IX_ProjectMilestoneCredits_CompanyId_ProjectMilestoneBillingId",
            table: "ProjectMilestoneCredits",
            columns: new[] { "CompanyId", "ProjectMilestoneBillingId" });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "ProjectMilestoneCredits");
        migrationBuilder.DropColumn(name: "CreditedAmount", table: "ProjectMilestones");
    }
}
