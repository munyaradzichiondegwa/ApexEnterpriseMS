using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261224020000_GuardInventoryQuarantineStateTransitions")]
public sealed class GuardInventoryQuarantineStateTransitions : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            INSERT INTO "InventoryLotQuarantineEvents"
                ("Id", "InventoryLotBalanceId", "Action", "Reason", "Notes", "ActorId",
                 "OccurredAt", "CompanyId", "CreatedAt", "CreatedBy", "UpdatedAt", "UpdatedBy")
            SELECT gen_random_uuid(), lot."Id", 'Quarantined',
                   COALESCE(NULLIF(lot."QuarantineReason", ''), 'Legacy quarantine state imported during controlled migration'),
                   'Opening quarantine state backfilled by migration 20261224020000',
                   COALESCE(lot."QuarantinedBy", '00000000-0000-0000-0000-000000000000'::uuid),
                   COALESCE(lot."QuarantinedAt", lot."CreatedAt", CURRENT_TIMESTAMP),
                   lot."CompanyId", CURRENT_TIMESTAMP, NULL, NULL, NULL
            FROM "InventoryLotBalances" lot
            WHERE lot."IsQuarantined" = TRUE
              AND NOT EXISTS (
                  SELECT 1 FROM "InventoryLotQuarantineEvents" event
                  WHERE event."CompanyId" = lot."CompanyId"
                    AND event."InventoryLotBalanceId" = lot."Id"
                    AND event."Action" = 'Quarantined'
                    AND event."OccurredAt" >= COALESCE(lot."QuarantinedAt", lot."CreatedAt", CURRENT_TIMESTAMP)
              );

            CREATE OR REPLACE FUNCTION apex_guard_inventory_lot_quarantine_state_transition()
            RETURNS trigger AS $$
            DECLARE
                latest_action text;
                latest_actor uuid;
                latest_reason text;
                latest_notes text;
                latest_occurred_at timestamptz;
            BEGIN
                IF TG_OP = 'UPDATE' AND NEW."IsQuarantined" IS NOT DISTINCT FROM OLD."IsQuarantined" THEN
                    RETURN NEW;
                END IF;

                SELECT event."Action", event."ActorId", event."Reason", event."Notes", event."OccurredAt"
                  INTO latest_action, latest_actor, latest_reason, latest_notes, latest_occurred_at
                FROM "InventoryLotQuarantineEvents" event
                WHERE event."CompanyId" = NEW."CompanyId"
                  AND event."InventoryLotBalanceId" = NEW."Id"
                ORDER BY event."OccurredAt" DESC, event."Id" DESC
                LIMIT 1;

                IF NEW."IsQuarantined" THEN
                    IF latest_action IS DISTINCT FROM 'Quarantined'
                       OR latest_actor IS DISTINCT FROM NEW."QuarantinedBy"
                       OR latest_reason IS DISTINCT FROM NEW."QuarantineReason"
                       OR latest_occurred_at IS NULL
                       OR (NEW."QuarantinedAt" IS NOT NULL AND latest_occurred_at < NEW."QuarantinedAt" - INTERVAL '1 minute') THEN
                        RAISE EXCEPTION 'Inventory quarantine state requires matching append-only quarantine evidence in the same transaction';
                    END IF;
                ELSE
                    IF TG_OP = 'INSERT' THEN
                        RETURN NEW;
                    END IF;
                    IF latest_action IS DISTINCT FROM 'Released'
                       OR latest_actor IS NULL
                       OR latest_actor = OLD."QuarantinedBy"
                       OR latest_notes IS NULL
                       OR length(btrim(latest_notes)) = 0
                       OR latest_occurred_at IS NULL
                       OR (OLD."QuarantinedAt" IS NOT NULL AND latest_occurred_at < OLD."QuarantinedAt") THEN
                        RAISE EXCEPTION 'Inventory quarantine release requires independent append-only release evidence in the same transaction';
                    END IF;
                END IF;
                RETURN NEW;
            END;
            $$ LANGUAGE plpgsql;

            CREATE CONSTRAINT TRIGGER "CT_InventoryLotBalances_QuarantineEvidence"
            AFTER INSERT OR UPDATE ON "InventoryLotBalances"
            DEFERRABLE INITIALLY DEFERRED
            FOR EACH ROW
            EXECUTE FUNCTION apex_guard_inventory_lot_quarantine_state_transition();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER IF EXISTS "CT_InventoryLotBalances_QuarantineEvidence" ON "InventoryLotBalances";
            DROP FUNCTION IF EXISTS apex_guard_inventory_lot_quarantine_state_transition();
            """);
    }
}
