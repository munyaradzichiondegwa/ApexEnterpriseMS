using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261224010000_EnforceQuarantineEventCompanyScope")]
public sealed class EnforceQuarantineEventCompanyScope : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE OR REPLACE FUNCTION apex_validate_inventory_lot_quarantine_event_company()
            RETURNS trigger AS $$
            BEGIN
                IF NOT EXISTS (
                    SELECT 1
                    FROM "InventoryLotBalances" lot
                    WHERE lot."Id" = NEW."InventoryLotBalanceId"
                      AND lot."CompanyId" = NEW."CompanyId"
                ) THEN
                    RAISE EXCEPTION 'Inventory quarantine evidence must belong to the same company as its lot or serial balance';
                END IF;
                RETURN NEW;
            END;
            $$ LANGUAGE plpgsql;

            CREATE TRIGGER "TR_InventoryLotQuarantineEvents_ValidateCompany"
            BEFORE INSERT OR UPDATE OF "CompanyId", "InventoryLotBalanceId"
            ON "InventoryLotQuarantineEvents"
            FOR EACH ROW
            EXECUTE FUNCTION apex_validate_inventory_lot_quarantine_event_company();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER IF EXISTS "TR_InventoryLotQuarantineEvents_ValidateCompany"
                ON "InventoryLotQuarantineEvents";
            DROP FUNCTION IF EXISTS apex_validate_inventory_lot_quarantine_event_company();
            """);
    }
}
