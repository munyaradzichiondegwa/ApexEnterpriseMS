using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261128360000_AddPublicSectorGoodsReceiptAcceptance")]
public sealed class AddPublicSectorGoodsReceiptAcceptance : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "PublicSectorGoodsReceiptAcceptances",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                GoodsReceiptLineId = table.Column<Guid>(type: "uuid", nullable: false),
                AcceptedQuantity = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                RejectedQuantity = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                AcceptedBy = table.Column<Guid>(type: "uuid", nullable: false),
                AcceptedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                EvidenceReference = table.Column<string>(type: "text", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_PublicSectorGoodsReceiptAcceptances", x => x.Id);
                table.ForeignKey("FK_PublicSectorGoodsReceiptAcceptance_GoodsReceiptLine",
                    x => x.GoodsReceiptLineId, "GoodsReceiptLines", "Id",
                    onDelete: ReferentialAction.Restrict);
                table.CheckConstraint("CK_PublicSectorGoodsReceiptAcceptance_Evidence",
                    "\"AcceptedQuantity\" >= 0 AND \"RejectedQuantity\" >= 0 AND \"AcceptedQuantity\" + \"RejectedQuantity\" > 0 AND length(trim(\"EvidenceReference\")) > 0 AND \"AcceptedBy\" <> '00000000-0000-0000-0000-000000000000'");
            });

        migrationBuilder.CreateIndex(
            name: "UX_PublicSectorGoodsReceiptAcceptance_Line",
            table: "PublicSectorGoodsReceiptAcceptances",
            columns: new[] { "CompanyId", "GoodsReceiptLineId" },
            unique: true);
        migrationBuilder.CreateIndex(
            name: "IX_PublicSectorGoodsReceiptAcceptances_GoodsReceiptLineId",
            table: "PublicSectorGoodsReceiptAcceptances",
            column: "GoodsReceiptLineId");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "PublicSectorGoodsReceiptAcceptances");
    }
}
