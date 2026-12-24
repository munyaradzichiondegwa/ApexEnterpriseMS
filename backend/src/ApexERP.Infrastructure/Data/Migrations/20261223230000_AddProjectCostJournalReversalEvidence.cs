using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261223230000_AddProjectCostJournalReversalEvidence")]
public sealed class AddProjectCostJournalReversalEvidence : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "ReversalJournalEntryId",
            table: "ProjectCostJournals",
            type: "uuid",
            nullable: true);

        migrationBuilder.DropIndex(
            name: "IX_ProjectCostJournals_CompanyId_SourceType_SourceId",
            table: "ProjectCostJournals");

        migrationBuilder.CreateIndex(
            name: "IX_ProjectCostJournals_CompanyId_SourceType_SourceId",
            table: "ProjectCostJournals",
            columns: new[] { "CompanyId", "SourceType", "SourceId" },
            unique: true,
            filter: "\"Status\" <> 'Reversed'");

        migrationBuilder.CreateIndex(
            name: "IX_ProjectCostJournals_CompanyId_ReversalJournalEntryId",
            table: "ProjectCostJournals",
            columns: new[] { "CompanyId", "ReversalJournalEntryId" },
            unique: true,
            filter: "\"ReversalJournalEntryId\" IS NOT NULL");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_ProjectCostJournals_CompanyId_ReversalJournalEntryId",
            table: "ProjectCostJournals");
        migrationBuilder.DropIndex(
            name: "IX_ProjectCostJournals_CompanyId_SourceType_SourceId",
            table: "ProjectCostJournals");
        migrationBuilder.CreateIndex(
            name: "IX_ProjectCostJournals_CompanyId_SourceType_SourceId",
            table: "ProjectCostJournals",
            columns: new[] { "CompanyId", "SourceType", "SourceId" },
            unique: true);
        migrationBuilder.DropColumn(
            name: "ReversalJournalEntryId",
            table: "ProjectCostJournals");
    }
}
