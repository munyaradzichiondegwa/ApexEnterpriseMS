using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddCustomerOrganisationTenantFoundation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "TenantId",
                table: "Companies",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CustomerOrganisations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Name = table.Column<string>(type: "text", nullable: false),
                    LegalName = table.Column<string>(type: "text", nullable: true),
                    RegistrationNumber = table.Column<string>(type: "text", nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CustomerOrganisations", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Companies_TenantId",
                table: "Companies",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_CustomerOrganisations_RegistrationNumber",
                table: "CustomerOrganisations",
                column: "RegistrationNumber");

            migrationBuilder.AddForeignKey(
                name: "FK_Companies_CustomerOrganisations_TenantId",
                table: "Companies",
                column: "TenantId",
                principalTable: "CustomerOrganisations",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // Explicitly provision the four legacy customer organisations confirmed by the
            // platform owner. ParentCompanyId is deliberately not used as a tenant inference rule.
            // A clean database with none of these legacy IDs is unaffected. The scalar preflight
            // raises division-by-zero for a partial set or any existing assignment; EF's migration
            // transaction then rolls back the complete schema change.
            migrationBuilder.Sql("""
                SELECT 1 / CASE
                    WHEN COUNT(*) = 0 THEN 1
                    WHEN COUNT(*) = 4 AND BOOL_AND("TenantId" IS NULL) THEN 1
                    ELSE 0
                END
                FROM "Companies"
                WHERE "Id" IN (
                    'af4b0522-e4cb-4e34-bfdc-dcdc270d22ac',
                    '2c1eca55-a7cd-4436-aaea-873141e74b39',
                    '2187ef65-1c47-4f65-8541-1b543e377b70',
                    '591c3f64-d2a7-40d0-8067-a06bd977667d'
                );
                """);

            migrationBuilder.Sql("""
                INSERT INTO "CustomerOrganisations"
                    ("Id", "Name", "LegalName", "RegistrationNumber", "IsActive", "CreatedAt")
                SELECT v."Id", v."Name", v."LegalName", NULL, TRUE, now()
                FROM (VALUES
                    ('8e6a1d1a-1a1a-4e1a-8a1a-000000000001'::uuid, 'NevTech Technology', 'NevTech Technology', 'af4b0522-e4cb-4e34-bfdc-dcdc270d22ac'::uuid),
                    ('8e6a1d1a-1a1a-4e1a-8a1a-000000000002'::uuid, 'RMZ', 'RMZ', '2c1eca55-a7cd-4436-aaea-873141e74b39'::uuid),
                    ('8e6a1d1a-1a1a-4e1a-8a1a-000000000003'::uuid, 'Smith Holdings', 'Smith Holdings', '2187ef65-1c47-4f65-8541-1b543e377b70'::uuid),
                    ('8e6a1d1a-1a1a-4e1a-8a1a-000000000004'::uuid, 'Starnet', 'Starnet', '591c3f64-d2a7-40d0-8067-a06bd977667d'::uuid)
                ) AS v("Id", "Name", "LegalName", "CompanyId")
                INNER JOIN "Companies" c ON c."Id" = v."CompanyId"
                WHERE (SELECT COUNT(*) FROM "Companies" WHERE "Id" IN (
                    'af4b0522-e4cb-4e34-bfdc-dcdc270d22ac',
                    '2c1eca55-a7cd-4436-aaea-873141e74b39',
                    '2187ef65-1c47-4f65-8541-1b543e377b70',
                    '591c3f64-d2a7-40d0-8067-a06bd977667d'
                )) = 4;
                """);

            migrationBuilder.Sql("""
                UPDATE "Companies" AS c
                SET "TenantId" = v."TenantId"
                FROM (VALUES
                    ('af4b0522-e4cb-4e34-bfdc-dcdc270d22ac'::uuid, '8e6a1d1a-1a1a-4e1a-8a1a-000000000001'::uuid),
                    ('2c1eca55-a7cd-4436-aaea-873141e74b39'::uuid, '8e6a1d1a-1a1a-4e1a-8a1a-000000000002'::uuid),
                    ('2187ef65-1c47-4f65-8541-1b543e377b70'::uuid, '8e6a1d1a-1a1a-4e1a-8a1a-000000000003'::uuid),
                    ('591c3f64-d2a7-40d0-8067-a06bd977667d'::uuid, '8e6a1d1a-1a1a-4e1a-8a1a-000000000004'::uuid)
                ) AS v("CompanyId", "TenantId")
                WHERE c."Id" = v."CompanyId"
                  AND c."TenantId" IS NULL
                  AND (SELECT COUNT(*) FROM "Companies" WHERE "Id" IN (
                    'af4b0522-e4cb-4e34-bfdc-dcdc270d22ac',
                    '2c1eca55-a7cd-4436-aaea-873141e74b39',
                    '2187ef65-1c47-4f65-8541-1b543e377b70',
                    '591c3f64-d2a7-40d0-8067-a06bd977667d'
                  )) = 4;
                """);

            migrationBuilder.Sql("""
                SELECT 1 / CASE
                    WHEN COUNT(*) = 0 THEN 1
                    WHEN COUNT(*) = 4 AND COUNT("TenantId") = 4
                         AND COUNT(DISTINCT "TenantId") = 4 THEN 1
                    ELSE 0
                END
                FROM "Companies"
                WHERE "Id" IN (
                    'af4b0522-e4cb-4e34-bfdc-dcdc270d22ac',
                    '2c1eca55-a7cd-4436-aaea-873141e74b39',
                    '2187ef65-1c47-4f65-8541-1b543e377b70',
                    '591c3f64-d2a7-40d0-8067-a06bd977667d'
                );
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Companies_CustomerOrganisations_TenantId",
                table: "Companies");

            migrationBuilder.DropTable(
                name: "CustomerOrganisations");

            migrationBuilder.DropIndex(
                name: "IX_Companies_TenantId",
                table: "Companies");

            migrationBuilder.DropColumn(
                name: "TenantId",
                table: "Companies");
        }
    }
}
