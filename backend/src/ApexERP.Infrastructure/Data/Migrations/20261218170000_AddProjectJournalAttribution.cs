using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261218170000_AddProjectJournalAttribution")]
public sealed class AddProjectJournalAttribution : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "ProjectId",
            table: "JournalLines",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_JournalLines_ProjectId",
            table: "JournalLines",
            column: "ProjectId");

        migrationBuilder.AddForeignKey(
            name: "FK_JournalLines_Projects_ProjectId",
            table: "JournalLines",
            column: "ProjectId",
            principalTable: "Projects",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_JournalLines_Projects_ProjectId",
            table: "JournalLines");

        migrationBuilder.DropIndex(
            name: "IX_JournalLines_ProjectId",
            table: "JournalLines");

        migrationBuilder.DropColumn(
            name: "ProjectId",
            table: "JournalLines");
    }
}
