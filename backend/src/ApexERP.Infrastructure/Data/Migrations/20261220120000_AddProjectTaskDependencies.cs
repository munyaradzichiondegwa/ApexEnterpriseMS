using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261220120000_AddProjectTaskDependencies")]
public sealed partial class AddProjectTaskDependencies : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "PredecessorTaskId",
            table: "ProjectTasks",
            type: "uuid",
            nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_ProjectTasks_PredecessorTaskId",
            table: "ProjectTasks",
            column: "PredecessorTaskId");

        migrationBuilder.AddForeignKey(
            name: "FK_ProjectTasks_ProjectTasks_PredecessorTaskId",
            table: "ProjectTasks",
            column: "PredecessorTaskId",
            principalTable: "ProjectTasks",
            principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_ProjectTasks_ProjectTasks_PredecessorTaskId",
            table: "ProjectTasks");

        migrationBuilder.DropIndex(
            name: "IX_ProjectTasks_PredecessorTaskId",
            table: "ProjectTasks");

        migrationBuilder.DropColumn(
            name: "PredecessorTaskId",
            table: "ProjectTasks");
    }
}
