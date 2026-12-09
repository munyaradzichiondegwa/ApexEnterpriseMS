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
            // A fresh database with none of these legacy company IDs remains unaffected.
            migrationBuilder.Sql("""
                DO $
                DECLARE
                    legacy_company_count integer;
                BEGIN
                    SELECT COUNT(*) INTO legacy_company_count
                    FROM "Companies"
                    WHERE "Id" IN (
                        'af4b0522-e4cb-4e34-bfdc-dcdc270d22ac',
                        '2c1eca55-a7cd-4436-aaea-873141e74b39',
                        '2187ef65-1c47-4f65-8541-1b543e377b70',
                        '591c3f64-d2a7-40d0-8067-a06bd977667d'
                    );

                    IF legacy_company_count NOT IN (0, 4) THEN
                        RAISE EXCEPTION 'Legacy tenant assignment expected either zero or all four approved companies; found %', legacy_company_count;
                    END IF;

                    IF legacy_company_count = 4 THEN
                        IF EXISTS (
                            SELECT 1 FROM "Companies"
                            WHERE "Id" IN (
                                'af4b0522-e4cb-4e34-bfdc-dcdc270d22ac',
                                '2c1eca55-a7cd-4436-aaea-873141e74b39',
                                '2187ef65-1c47-4f65-8541-1b543e377b70',
                                '591c3f64-d2a7-40d0-8067-a06bd977667d'
                            )
                            AND "TenantId" IS NOT NULL
                        ) THEN
                            RAISE EXCEPTION 'Legacy tenant assignment refuses to overwrite an existing company tenant';
                        END IF;

                        INSERT INTO "CustomerOrganisations"
                            ("Id", "Name", "LegalName", "RegistrationNumber", "IsActive", "CreatedAt")
                        VALUES
                            ('8e6a1d1a-1a1a-4e1a-8a1a-000000000001', 'NevTech Technology', 'NevTech Technology', NULL, TRUE, now()),
                            ('8e6a1d1a-1a1a-4e1a-8a1a-000000000002', 'RMZ', 'RMZ', NULL, TRUE, now()),
                            ('8e6a1d1a-1a1a-4e1a-8a1a-000000000003', 'Smith Holdings', 'Smith Holdings', NULL, TRUE, now()),
                            ('8e6a1d1a-1a1a-4e1a-8a1a-000000000004', 'Starnet', 'Starnet', NULL, TRUE, now());

                        UPDATE "Companies"
                        SET "TenantId" = CASE "Id"
                            WHEN 'af4b0522-e4cb-4e34-bfdc-dcdc270d22ac' THEN '8e6a1d1a-1a1a-4e1a-8a1a-000000000001'::uuid
                            WHEN '2c1eca55-a7cd-4436-aaea-873141e74b39' THEN '8e6a1d1a-1a1a-4e1a-8a1a-000000000002'::uuid
                            WHEN '2187ef65-1c47-4f65-8541-1b543e377b70' THEN '8e6a1d1a-1a1a-4e1a-8a1a-000000000003'::uuid
                            WHEN '591c3f64-d2a7-40d0-8067-a06bd977667d' THEN '8e6a1d1a-1a1a-4e1a-8a1a-000000000004'::uuid
                        END
                        WHERE "Id" IN (
                            'af4b0522-e4cb-4e34-bfdc-dcdc270d22ac',
                            '2c1eca55-a7cd-4436-aaea-873141e74b39',
                            '2187ef65-1c47-4f65-8541-1b543e377b70',
                            '591c3f64-d2a7-40d0-8067-a06bd977667d'
                        );

                        IF (SELECT COUNT(DISTINCT "TenantId") FROM "Companies"
                            WHERE "Id" IN (
                                'af4b0522-e4cb-4e34-bfdc-dcdc270d22ac',
                                '2c1eca55-a7cd-4436-aaea-873141e74b39',
                                '2187ef65-1c47-4f65-8541-1b543e377b70',
                                '591c3f64-d2a7-40d0-8067-a06bd977667d'
                            )) <> 4 THEN
                            RAISE EXCEPTION 'Legacy tenant assignment did not produce four distinct tenants';
                        END IF;
                    END IF;
                END $;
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
