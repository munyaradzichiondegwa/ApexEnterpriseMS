using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261223220000_AddInventoryLotQuarantineControls")]
public sealed class AddInventoryLotQuarantineControls : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(
            name: "IsQuarantined", table: "InventoryLotBalances",
            type: "boolean", nullable: false, defaultValue: false);
        migrationBuilder.AddColumn<string>(
            name: "QuarantineReason", table: "InventoryLotBalances",
            type: "text", nullable: true);
        migrationBuilder.AddColumn<DateTime>(
            name: "QuarantinedAt", table: "InventoryLotBalances",
            type: "timestamp with time zone", nullable: true);
        migrationBuilder.AddColumn<Guid>(
            name: "QuarantinedBy", table: "InventoryLotBalances",
            type: "uuid", nullable: true);

        migrationBuilder.CreateTable(
            name: "InventoryLotQuarantineEvents",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                InventoryLotBalanceId = table.Column<Guid>(type: "uuid", nullable: false),
                Action = table.Column<string>(type: "text", nullable: false),
                Reason = table.Column<string>(type: "text", nullable: false),
                Notes = table.Column<string>(type: "text", nullable: true),
                ActorId = table.Column<Guid>(type: "uuid", nullable: false),
                OccurredAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_InventoryLotQuarantineEvents", x => x.Id);
            });

        migrationBuilder.CreateIndex(
            name: "IX_InventoryLotQuarantineEvents_CompanyId_InventoryLotBalanceId_OccurredAt",
            table: "InventoryLotQuarantineEvents",
            columns: new[] { "CompanyId", "InventoryLotBalanceId", "OccurredAt" });

        migrationBuilder.Sql("""
            DROP TRIGGER IF EXISTS trg_inventory_quarantine_events_append_only ON "InventoryLotQuarantineEvents";
            CREATE TRIGGER trg_inventory_quarantine_events_append_only
                BEFORE UPDATE OR DELETE ON "InventoryLotQuarantineEvents"
                FOR EACH ROW EXECUTE FUNCTION apex_block_audit_changes();
            DROP TRIGGER IF EXISTS trg_inventory_quarantine_events_no_truncate ON "InventoryLotQuarantineEvents";
            CREATE TRIGGER trg_inventory_quarantine_events_no_truncate
                BEFORE TRUNCATE ON "InventoryLotQuarantineEvents"
                FOR EACH STATEMENT EXECUTE FUNCTION apex_block_audit_changes();
            """);

        // If tenant RLS has already been enabled on this database, protect the new
        // company-owned evidence table immediately rather than waiting for a manual
        // re-run of the hardening script. Fresh installs also receive the policy
        // from backend/database/hardening/002_row_level_security.sql.
        migrationBuilder.Sql("""
            DO $apex$
            BEGIN
                IF to_regprocedure('public.apex_rls_allowed(uuid)') IS NOT NULL THEN
                    ALTER TABLE "InventoryLotQuarantineEvents" ENABLE ROW LEVEL SECURITY;
                    ALTER TABLE "InventoryLotQuarantineEvents" FORCE ROW LEVEL SECURITY;
                    DROP POLICY IF EXISTS apex_tenant_isolation ON "InventoryLotQuarantineEvents";
                    CREATE POLICY apex_tenant_isolation ON "InventoryLotQuarantineEvents"
                        USING (apex_rls_allowed("CompanyId"))
                        WITH CHECK (apex_rls_allowed("CompanyId"));
                END IF;
            END
            $apex$;
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER IF EXISTS trg_inventory_quarantine_events_no_truncate ON "InventoryLotQuarantineEvents";
            DROP TRIGGER IF EXISTS trg_inventory_quarantine_events_append_only ON "InventoryLotQuarantineEvents";
            DROP POLICY IF EXISTS apex_tenant_isolation ON "InventoryLotQuarantineEvents";
            ALTER TABLE "InventoryLotQuarantineEvents" NO FORCE ROW LEVEL SECURITY;
            ALTER TABLE "InventoryLotQuarantineEvents" DISABLE ROW LEVEL SECURITY;
            """);
        migrationBuilder.DropTable(name: "InventoryLotQuarantineEvents");
        migrationBuilder.DropColumn(name: "IsQuarantined", table: "InventoryLotBalances");
        migrationBuilder.DropColumn(name: "QuarantineReason", table: "InventoryLotBalances");
        migrationBuilder.DropColumn(name: "QuarantinedAt", table: "InventoryLotBalances");
        migrationBuilder.DropColumn(name: "QuarantinedBy", table: "InventoryLotBalances");
    }
}
