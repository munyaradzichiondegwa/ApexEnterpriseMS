using System;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261127140000_EnforceCompanyTenantAssignment")]
public sealed class EnforceCompanyTenantAssignment : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $tenant$
            BEGIN
                IF NOT EXISTS (SELECT 1 FROM public."Companies") THEN
                    RAISE EXCEPTION 'Cannot enforce tenant ownership: no legal entities exist.';
                END IF;
                IF EXISTS (
                    SELECT 1 FROM public."Companies" c
                    LEFT JOIN public."CustomerOrganisations" t ON t."Id" = c."TenantId"
                    WHERE c."TenantId" IS NULL OR t."Id" IS NULL
                ) THEN
                    RAISE EXCEPTION 'Cannot enforce tenant ownership: every company must have a valid CustomerOrganisation tenant.';
                END IF;
                IF NOT EXISTS (
                    SELECT 1 FROM pg_constraint
                    WHERE conrelid='public."Companies"'::regclass
                      AND conname='FK_Companies_CustomerOrganisations_TenantId'
                      AND contype='f'
                      AND pg_get_constraintdef(oid)='FOREIGN KEY ("TenantId") REFERENCES "CustomerOrganisations"("Id") ON DELETE RESTRICT'
                ) THEN
                    RAISE EXCEPTION 'Company tenant foreign key is missing or differs from the approved tenant foundation.';
                END IF;
            END
            $tenant$;
            """);
        migrationBuilder.AlterColumn<Guid>(
            name: "TenantId",
            table: "Companies",
            type: "uuid",
            nullable: false,
            oldClrType: typeof(Guid?),
            oldType: "uuid",
            oldNullable: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<Guid?>(
            name: "TenantId",
            table: "Companies",
            type: "uuid",
            nullable: true,
            oldClrType: typeof(Guid),
            oldType: "uuid");
    }
}
