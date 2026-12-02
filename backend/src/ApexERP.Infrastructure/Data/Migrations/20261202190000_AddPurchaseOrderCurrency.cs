using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261202190000_AddPurchaseOrderCurrency")]
public sealed class AddPurchaseOrderCurrency : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Existing rows deliberately remain NULL: the historical contract denomination
        // cannot be reconstructed safely from a vendor's current master-data currency.
        migrationBuilder.AddColumn<string>(
            name: "Currency",
            table: "PurchaseOrders",
            type: "character varying(3)",
            maxLength: 3,
            nullable: true);

        migrationBuilder.Sql("""
            CREATE OR REPLACE FUNCTION fn_guard_purchase_order_currency()
            RETURNS trigger
            LANGUAGE plpgsql
            AS $
            BEGIN
                IF NEW."Currency" IS NOT NULL AND NEW."Currency" !~ '^[A-Z]{3}(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER IF EXISTS "TR_PurchaseOrders_CurrencyImmutable" ON "PurchaseOrders";
            DROP FUNCTION IF EXISTS fn_guard_purchase_order_currency();
            """);
        migrationBuilder.DropColumn(name: "Currency", table: "PurchaseOrders");
    }
}
 THEN
                    RAISE EXCEPTION 'Purchase order currency must be an uppercase three-letter ISO code.';
                END IF;

                IF TG_OP = 'UPDATE'
                   AND OLD."Currency" IS NOT NULL
                   AND NEW."Currency" IS DISTINCT FROM OLD."Currency" THEN
                    RAISE EXCEPTION 'Purchase order currency is immutable once recorded.';
                END IF;

                RETURN NEW;
            END;
            $;

            CREATE TRIGGER "TR_PurchaseOrders_CurrencyImmutable"
            BEFORE INSERT OR UPDATE ON "PurchaseOrders"
            FOR EACH ROW EXECUTE FUNCTION fn_guard_purchase_order_currency();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "Currency", table: "PurchaseOrders");
    }
}
