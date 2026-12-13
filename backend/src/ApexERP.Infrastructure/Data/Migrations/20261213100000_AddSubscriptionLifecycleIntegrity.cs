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
        migrationBuilder.AddCheckConstraint(
            name: "CK_TenantSubscriptions_PendingPlanSchedule",
            table: "TenantSubscriptions",
            sql: "(\"PendingPlanId\" IS NULL) = (\"PendingPlanEffectiveAt\" IS NULL) AND (\"PendingPlanId\" IS NOT NULL OR (\"PendingSeatOverride\" IS NULL AND \"PendingCompanyOverride\" IS NULL))");
        migrationBuilder.AddCheckConstraint(
            name: "CK_TenantSubscriptions_PendingSeatOverride",
            table: "TenantSubscriptions",
            sql: "\"PendingSeatOverride\" IS NULL OR \"PendingSeatOverride\" > 0");
        migrationBuilder.AddCheckConstraint(
            name: "CK_TenantSubscriptions_PendingCompanyOverride",
            table: "TenantSubscriptions",
            sql: "\"PendingCompanyOverride\" IS NULL OR \"PendingCompanyOverride\" > 0");
        migrationBuilder.AddCheckConstraint(
            name: "CK_TenantLifecycleJobs_RenewalIdempotencyKey",
            table: "TenantLifecycleJobs",
            sql: "\"IdempotencyKey\" IS NULL OR (\"JobType\" = 'Renewal' AND length(\"IdempotencyKey\") BETWEEN 8 AND 128 AND \"IdempotencyKey\" ~ '^[A-Za-z0-9_.:-]+
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropCheckConstraint("CK_TenantLifecycleJobs_RenewalIdempotencyKey", "TenantLifecycleJobs");
        migrationBuilder.DropCheckConstraint("CK_TenantSubscriptions_PendingCompanyOverride", "TenantSubscriptions");
        migrationBuilder.DropCheckConstraint("CK_TenantSubscriptions_PendingSeatOverride", "TenantSubscriptions");
        migrationBuilder.DropCheckConstraint("CK_TenantSubscriptions_PendingPlanSchedule", "TenantSubscriptions");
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
)");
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
