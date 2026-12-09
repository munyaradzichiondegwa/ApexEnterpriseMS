using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ApexERP.Infrastructure.Data;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261127220000_AddPayrollRunCurrency")]
public sealed class AddPayrollRunCurrency : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // A NOT NULL DEFAULT would silently label every pre-existing payroll run
        // as USD. Fail closed until historical currency has been reconciled and
        // the operator has applied an explicitly reviewed remediation.
        migrationBuilder.Sql(
            """
            DO $payroll_currency_preflight$
            BEGIN
                IF EXISTS (SELECT 1 FROM public."PayrollRuns" LIMIT 1) THEN
                    RAISE EXCEPTION USING
                        ERRCODE = 'P0001',
                        MESSAGE = 'Payroll currency migration blocked: PayrollRuns contains existing rows. Reconcile historical currency from authoritative records and apply an approved environment-specific remediation before retrying.';
                END IF;
            END
            $payroll_currency_preflight$;
            """);

        migrationBuilder.AddColumn<string>(
            name: "Currency",
            table: "PayrollRuns",
            type: "text",
            nullable: false,
            defaultValue: "USD");
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "Currency", table: "PayrollRuns");
    }
}
