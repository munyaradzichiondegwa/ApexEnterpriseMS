using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261221120000_AddFixedAssetComponentAllocations")]
public sealed class AddFixedAssetComponentAllocations : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "FixedAssetComponentAllocations",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                BatchId = table.Column<Guid>(type: "uuid", nullable: false),
                ParentAssetId = table.Column<Guid>(type: "uuid", nullable: false),
                ComponentAssetId = table.Column<Guid>(type: "uuid", nullable: false),
                AllocatedCost = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                AllocatedAccumulatedDepreciation = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                AllocationDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                Reason = table.Column<string>(type: "text", nullable: false),
                Status = table.Column<string>(type: "text", nullable: false),
                PreparedBy = table.Column<Guid>(type: "uuid", nullable: false),
                PreparedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                PostedBy = table.Column<Guid>(type: "uuid", nullable: true),
                PostedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                JournalEntryId = table.Column<Guid>(type: "uuid", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table => table.PrimaryKey("PK_FixedAssetComponentAllocations", x => x.Id));

        migrationBuilder.CreateIndex(name: "IX_FixedAssetComponentAllocations_CompanyId_BatchId_ComponentAssetId",
            table: "FixedAssetComponentAllocations",
            columns: new[] { "CompanyId", "BatchId", "ComponentAssetId" }, unique: true);
        migrationBuilder.CreateIndex(name: "IX_FixedAssetComponentAllocations_CompanyId_ParentAssetId_Status",
            table: "FixedAssetComponentAllocations",
            columns: new[] { "CompanyId", "ParentAssetId", "Status" });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "FixedAssetComponentAllocations");
    }
}