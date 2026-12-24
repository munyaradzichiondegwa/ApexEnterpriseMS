using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261223260000_AddFixedAssetDisposalJournalEvidence")]
public sealed class AddFixedAssetDisposalJournalEvidence : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "DisposalJournalEntryId",
            table: "FixedAssets",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_FixedAssets_CompanyId_DisposalJournalEntryId",
            table: "FixedAssets",
            columns: new[] { "CompanyId", "DisposalJournalEntryId" },
            unique: true,
            filter: "\"DisposalJournalEntryId\" IS NOT NULL");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_FixedAssets_CompanyId_DisposalJournalEntryId",
            table: "FixedAssets");
        migrationBuilder.DropColumn(
            name: "DisposalJournalEntryId",
            table: "FixedAssets");
    }
}
