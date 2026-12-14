using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Infrastructure;
using ApexERP.Infrastructure.Data;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261213110000_VersionDeploymentProfileApplications")]
public sealed class VersionDeploymentProfileApplications : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "Version", table: "DeploymentProfiles", type: "integer",
            nullable: false, defaultValue: 1);
        migrationBuilder.AddColumn<int>(
            name: "ConfigurationSchemaVersion", table: "DeploymentProfiles", type: "integer",
            nullable: false, defaultValue: 1);

        migrationBuilder.DropIndex(
            name: "IX_DeploymentProfiles_Code", table: "DeploymentProfiles");
        migrationBuilder.CreateIndex(
            name: "IX_DeploymentProfiles_Code_Version",
            table: "DeploymentProfiles",
            columns: new[] { "Code", "Version" },
            unique: true);

        migrationBuilder.AddColumn<int>(
            name: "AppliedDeploymentProfileVersion", table: "TenantOnboardings",
            type: "integer", nullable: true);
        migrationBuilder.AddColumn<string>(
            name: "AppliedDeploymentProfileConfigurationSha256", table: "TenantOnboardings",
            type: "text", nullable: true);
        migrationBuilder.AddColumn<DateTime>(
            name: "AppliedDeploymentProfileAt", table: "TenantOnboardings",
            type: "timestamp with time zone", nullable: true);

        migrationBuilder.Sql("""
            UPDATE "TenantOnboardings" AS onboarding
            SET "AppliedDeploymentProfileVersion" = profile."Version"
            FROM "DeploymentProfiles" AS profile
            WHERE onboarding."DeploymentProfileId" = profile."Id";
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Downgrade to the pre-versioned unique-Code model is safe only when no
        // profile family has more than one version. Never delete tenant-selected versions.
        migrationBuilder.Sql("""
            DO $$
            BEGIN
                IF EXISTS (
                    SELECT 1 FROM "DeploymentProfiles"
                    GROUP BY "Code"
                    HAVING count(*) > 1
                ) THEN
                    RAISE EXCEPTION 'Cannot downgrade deployment profile versioning while multiple versions exist for a profile code.';
                END IF;
            END $$;
            """);

        migrationBuilder.DropColumn(
            name: "AppliedDeploymentProfileAt", table: "TenantOnboardings");
        migrationBuilder.DropColumn(
            name: "AppliedDeploymentProfileConfigurationSha256", table: "TenantOnboardings");
        migrationBuilder.DropColumn(
            name: "AppliedDeploymentProfileVersion", table: "TenantOnboardings");

        migrationBuilder.DropIndex(
            name: "IX_DeploymentProfiles_Code_Version", table: "DeploymentProfiles");
        migrationBuilder.CreateIndex(
            name: "IX_DeploymentProfiles_Code",
            table: "DeploymentProfiles",
            column: "Code",
            unique: true);

        migrationBuilder.DropColumn(name: "ConfigurationSchemaVersion", table: "DeploymentProfiles");
        migrationBuilder.DropColumn(name: "Version", table: "DeploymentProfiles");
    }
}
