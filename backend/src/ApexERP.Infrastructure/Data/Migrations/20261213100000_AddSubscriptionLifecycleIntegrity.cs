using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Infrastructure;
using ApexERP.Infrastructure.Data;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261213100000_AddSubscriptionLifecycleIntegrity")]
public sealed class AddSubscriptionLifecycleIntegrity : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(
            name: "PendingPlanId", table: "TenantSubscriptions", type: "uuid", nullable: true);
        migrationBuilder.AddColumn<DateTime>(
            name: "PendingPlanEffectiveAt", table: "TenantSubscriptions",
            type: "timestamp with time zone", nullable: true);
        migrationBuilder.AddColumn<int>(
            name: "PendingSeatOverride", table: "TenantSubscriptions", type: "integer", nullable: true);
        migrationBuilder.AddColumn<int>(
            name: "PendingCompanyOverride", table: "TenantSubscriptions", type: "integer", nullable: true);
        migrationBuilder.AddColumn<string>(
            name: "IdempotencyKey", table: "TenantLifecycleJobs", type: "text", nullable: true);

        migrationBuilder.CreateIndex(
            name: "IX_TenantSubscriptions_PendingPlanId",
            table: "TenantSubscriptions", column: "PendingPlanId");
        migrationBuilder.CreateIndex(
            name: "IX_TenantLifecycleJobs_TenantId_JobType_IdempotencyKey",
            table: "TenantLifecycleJobs",
            columns: new[] { "TenantId", "JobType", "IdempotencyKey" },
            unique: true,
            filter: "\"IdempotencyKey\" IS NOT NULL");
        migrationBuilder.AddForeignKey(
            name: "FK_TenantSubscriptions_SubscriptionPlans_PendingPlanId",
            table: "TenantSubscriptions", column: "PendingPlanId",
            principalTable: "SubscriptionPlans", principalColumn: "Id",
            onDelete: ReferentialAction.Restrict);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(
            name: "FK_TenantSubscriptions_SubscriptionPlans_PendingPlanId",
            table: "TenantSubscriptions");
        migrationBuilder.DropIndex(
            name: "IX_TenantSubscriptions_PendingPlanId", table: "TenantSubscriptions");
        migrationBuilder.DropIndex(
            name: "IX_TenantLifecycleJobs_TenantId_JobType_IdempotencyKey",
            table: "TenantLifecycleJobs");
        migrationBuilder.DropColumn(name: "PendingPlanId", table: "TenantSubscriptions");
        migrationBuilder.DropColumn(name: "PendingPlanEffectiveAt", table: "TenantSubscriptions");
        migrationBuilder.DropColumn(name: "PendingSeatOverride", table: "TenantSubscriptions");
        migrationBuilder.DropColumn(name: "PendingCompanyOverride", table: "TenantSubscriptions");
        migrationBuilder.DropColumn(name: "IdempotencyKey", table: "TenantLifecycleJobs");
    }
}
