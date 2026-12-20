using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261218180000_AddWorkOrderProjectAttribution")]
public sealed class AddWorkOrderProjectAttribution : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "ProjectId",
            table: "WorkOrders",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_WorkOrders_ProjectId",
            table: "WorkOrders",
            column: "ProjectId");

        migrationBuilder.AddForeignKey(
            name: "FK_WorkOrders_Projects_ProjectId",
            table: "WorkOrders",
            column: "ProjectId",
            principalTable: "Projects",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_WorkOrders_Projects_ProjectId",
            table: "WorkOrders");

        migrationBuilder.DropIndex(
            name: "IX_WorkOrders_ProjectId",
            table: "WorkOrders");

        migrationBuilder.DropColumn(
            name: "ProjectId",
            table: "WorkOrders");
    }
}
