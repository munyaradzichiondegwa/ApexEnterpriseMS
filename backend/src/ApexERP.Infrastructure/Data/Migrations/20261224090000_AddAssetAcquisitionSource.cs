using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261224090000_AddAssetAcquisitionSource")]
public sealed class AddAssetAcquisitionSource : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(name: "AcquisitionJournalLineId", table: "FixedAssets", type: "uuid", nullable: true);
        migrationBuilder.CreateIndex(name: "IX_FixedAssets_CompanyId_AcquisitionJournalLineId", table: "FixedAssets",
            columns: new[] { "CompanyId", "AcquisitionJournalLineId" }, unique: true,
            filter: "\"AcquisitionJournalLineId\" IS NOT NULL");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(name: "IX_FixedAssets_CompanyId_AcquisitionJournalLineId", table: "FixedAssets");
        migrationBuilder.DropColumn(name: "AcquisitionJournalLineId", table: "FixedAssets");
    }
}
