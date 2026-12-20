using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261218150000_ProtectReportIssuanceEvents")]
public sealed class ProtectReportIssuanceEvents : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE OR REPLACE FUNCTION fn_prevent_reporting_snapshot_mutation()
            RETURNS trigger LANGUAGE plpgsql AS $snapshot$
            BEGIN
                IF OLD."Key" LIKE 'reporting.%snapshot.v1.%'
                   OR OLD."Key" LIKE 'reporting.statement-pack-issuance-event.v1.%' THEN
                    RAISE EXCEPTION 'Reporting snapshots and issuance evidence are append-only and cannot be updated or deleted'
                        USING ERRCODE = '23514';
                END IF;
                IF TG_OP = 'UPDATE' AND (
                    NEW."Key" LIKE 'reporting.%snapshot.v1.%'
                    OR NEW."Key" LIKE 'reporting.statement-pack-issuance-event.v1.%'
                ) THEN
                    RAISE EXCEPTION 'Reporting snapshots and issuance evidence are append-only and cannot be updated or deleted'
                        USING ERRCODE = '23514';
                END IF;
                IF TG_OP = 'DELETE' THEN
                    RETURN OLD;
                END IF;
                RETURN NEW;
            END;
            $snapshot$;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $guard$
            BEGIN
                IF EXISTS (
                    SELECT 1 FROM "CompanySettings"
                    WHERE "Key" LIKE 'reporting.statement-pack-issuance-event.v1.%'
                ) THEN
                    RAISE EXCEPTION 'Cannot remove immutable report issuance evidence protection while issuance events exist'
                        USING ERRCODE = '23514';
                END IF;
            END;
            $guard$;

            CREATE OR REPLACE FUNCTION fn_prevent_reporting_snapshot_mutation()
            RETURNS trigger LANGUAGE plpgsql AS $snapshot$
            BEGIN
                IF OLD."Key" LIKE 'reporting.%snapshot.v1.%' THEN
                    RAISE EXCEPTION 'Reporting snapshots are append-only and cannot be updated or deleted'
                        USING ERRCODE = '23514';
                END IF;
                IF TG_OP = 'UPDATE' AND NEW."Key" LIKE 'reporting.%snapshot.v1.%' THEN
                    RAISE EXCEPTION 'Reporting snapshots are append-only and cannot be updated or deleted'
                        USING ERRCODE = '23514';
                END IF;
                IF TG_OP = 'DELETE' THEN
                    RETURN OLD;
                END IF;
                RETURN NEW;
            END;
            $snapshot$;
            """);
    }
}
