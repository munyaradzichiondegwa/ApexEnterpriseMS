using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261218120000_ProtectFinancialStatementReportSnapshots")]
public sealed class ProtectFinancialStatementReportSnapshots : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER IF EXISTS trg_ifrs18_expense_snapshot_immutable ON "CompanySettings";
            DROP FUNCTION IF EXISTS fn_prevent_ifrs18_expense_snapshot_mutation();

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

            CREATE TRIGGER trg_reporting_snapshot_immutable
            BEFORE UPDATE OR DELETE ON "CompanySettings"
            FOR EACH ROW EXECUTE FUNCTION fn_prevent_reporting_snapshot_mutation();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DO $guard$
            BEGIN
                IF EXISTS (
                    SELECT 1 FROM "CompanySettings"
                    WHERE "Key" LIKE 'reporting.financial-statement-snapshot.v1.%'
                ) THEN
                    RAISE EXCEPTION 'Cannot remove immutable reporting snapshot protection while financial statement snapshots exist'
                        USING ERRCODE = '23514';
                END IF;
            END;
            $guard$;

            DROP TRIGGER IF EXISTS trg_reporting_snapshot_immutable ON "CompanySettings";
            DROP FUNCTION IF EXISTS fn_prevent_reporting_snapshot_mutation();

            CREATE OR REPLACE FUNCTION fn_prevent_ifrs18_expense_snapshot_mutation()
            RETURNS trigger LANGUAGE plpgsql AS $snapshot$
            BEGIN
                IF OLD."Key" LIKE 'reporting.ifrs18.expense-disclosure-snapshot.v1.%' THEN
                    RAISE EXCEPTION 'IFRS 18 disclosure snapshots are append-only and cannot be updated or deleted'
                        USING ERRCODE = '23514';
                END IF;
                IF TG_OP = 'UPDATE' AND NEW."Key" LIKE 'reporting.ifrs18.expense-disclosure-snapshot.v1.%' THEN
                    RAISE EXCEPTION 'IFRS 18 disclosure snapshots are append-only and cannot be updated or deleted'
                        USING ERRCODE = '23514';
                END IF;
                IF TG_OP = 'DELETE' THEN
                    RETURN OLD;
                END IF;
                RETURN NEW;
            END;
            $snapshot$;

            CREATE TRIGGER trg_ifrs18_expense_snapshot_immutable
            BEFORE UPDATE OR DELETE ON "CompanySettings"
            FOR EACH ROW EXECUTE FUNCTION fn_prevent_ifrs18_expense_snapshot_mutation();
            """);
    }
}
