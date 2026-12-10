using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261210110000_ProtectIfrs18ExpenseDisclosureSnapshots")]
public sealed class ProtectIfrs18ExpenseDisclosureSnapshots : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE OR REPLACE FUNCTION fn_prevent_ifrs18_expense_snapshot_mutation()
            RETURNS trigger LANGUAGE plpgsql AS $snapshot$
            BEGIN
                IF OLD."Key" LIKE 'reporting.ifrs18.expense-disclosure-snapshot.v1.%' THEN
                    RAISE EXCEPTION 'IFRS 18 disclosure snapshots are append-only and cannot be updated or deleted'
                        USING ERRCODE = '23514';
                END IF;
                IF TG_OP = 'UPDATE' THEN
                    IF NEW."Key" LIKE 'reporting.ifrs18.expense-disclosure-snapshot.v1.%' THEN
                        RAISE EXCEPTION 'IFRS 18 disclosure snapshots are append-only and cannot be updated or deleted'
                            USING ERRCODE = '23514';
                    END IF;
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

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER IF EXISTS trg_ifrs18_expense_snapshot_immutable ON "CompanySettings";
            DROP FUNCTION IF EXISTS fn_prevent_ifrs18_expense_snapshot_mutation();
            """);
    }
}
