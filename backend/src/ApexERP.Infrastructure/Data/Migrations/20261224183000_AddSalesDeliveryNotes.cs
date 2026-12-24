using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations
{
    public partial class AddSalesDeliveryNotes : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(name: "SalesOrderId", table: "InventoryMovements", type: "uuid", nullable: true);
            migrationBuilder.AddColumn<Guid>(name: "DeliveryNoteId", table: "InventoryMovements", type: "uuid", nullable: true);
            migrationBuilder.AddColumn<Guid>(name: "DeliveryNoteLineId", table: "InventoryMovements", type: "uuid", nullable: true);

            migrationBuilder.CreateTable(
                name: "DeliveryNotes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    NoteNumber = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    SalesOrderId = table.Column<Guid>(type: "uuid", nullable: false),
                    DispatchDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    WarehouseId = table.Column<Guid>(type: "uuid", nullable: true),
                    Status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    Carrier = table.Column<string>(type: "text", nullable: true),
                    VehicleReference = table.Column<string>(type: "text", nullable: true),
                    RecipientName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    SignedBy = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    SignedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    EvidenceReference = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    PostedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    PostedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DeliveryNotes", x => x.Id);
                    table.ForeignKey("FK_DeliveryNotes_SalesOrders_SalesOrderId", x => x.SalesOrderId, "SalesOrders", "Id", onDelete: ReferentialAction.Restrict);
                    table.ForeignKey("FK_DeliveryNotes_Warehouses_WarehouseId", x => x.WarehouseId, "Warehouses", "Id", onDelete: ReferentialAction.Restrict);
                    table.CheckConstraint("CK_DeliveryNotes_Status", "\"Status\" IN ('Draft', 'Posted', 'Cancelled')");
                    table.CheckConstraint("CK_DeliveryNotes_PostedEvidence", "\"Status\" <> 'Posted' OR (length(trim(\"RecipientName\")) > 0 AND length(trim(coalesce(\"SignedBy\", ''))) > 0 AND \"SignedAt\" IS NOT NULL AND length(trim(coalesce(\"EvidenceReference\", ''))) > 0 AND \"PostedAt\" IS NOT NULL AND \"PostedBy\" IS NOT NULL)");
                });

            migrationBuilder.CreateTable(
                name: "DeliveryNoteLines",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    DeliveryNoteId = table.Column<Guid>(type: "uuid", nullable: false),
                    SalesOrderLineId = table.Column<Guid>(type: "uuid", nullable: false),
                    InventoryItemId = table.Column<Guid>(type: "uuid", nullable: false),
                    Quantity = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                    InventoryMovementId = table.Column<Guid>(type: "uuid", nullable: true),
                    CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                    UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DeliveryNoteLines", x => x.Id);
                    table.ForeignKey("FK_DeliveryNoteLines_DeliveryNotes_DeliveryNoteId", x => x.DeliveryNoteId, "DeliveryNotes", "Id", onDelete: ReferentialAction.Cascade);
                    table.ForeignKey("FK_DeliveryNoteLines_SalesOrderLines_SalesOrderLineId", x => x.SalesOrderLineId, "SalesOrderLines", "Id", onDelete: ReferentialAction.Restrict);
                    table.ForeignKey("FK_DeliveryNoteLines_InventoryItems_InventoryItemId", x => x.InventoryItemId, "InventoryItems", "Id", onDelete: ReferentialAction.Restrict);
                    table.CheckConstraint("CK_DeliveryNoteLines_Quantity", "\"Quantity\" > 0");
                });

            migrationBuilder.CreateIndex("IX_InventoryMovements_SalesOrderId", "InventoryMovements", "SalesOrderId");
            migrationBuilder.CreateIndex("IX_InventoryMovements_DeliveryNoteId", "InventoryMovements", "DeliveryNoteId");
            migrationBuilder.CreateIndex("IX_InventoryMovements_DeliveryNoteLineId", "InventoryMovements", "DeliveryNoteLineId");
            migrationBuilder.CreateIndex("IX_DeliveryNotes_SalesOrderId", "DeliveryNotes", "SalesOrderId");
            migrationBuilder.CreateIndex("IX_DeliveryNotes_WarehouseId", "DeliveryNotes", "WarehouseId");
            migrationBuilder.CreateIndex("IX_DeliveryNotes_CompanyId_NoteNumber", "DeliveryNotes", new[] { "CompanyId", "NoteNumber" }, unique: true);
            migrationBuilder.CreateIndex("IX_DeliveryNotes_CompanyId_SalesOrderId_Status", "DeliveryNotes", new[] { "CompanyId", "SalesOrderId", "Status" });
            migrationBuilder.CreateIndex("IX_DeliveryNoteLines_DeliveryNoteId", "DeliveryNoteLines", "DeliveryNoteId");
            migrationBuilder.CreateIndex("IX_DeliveryNoteLines_SalesOrderLineId", "DeliveryNoteLines", "SalesOrderLineId");
            migrationBuilder.CreateIndex("IX_DeliveryNoteLines_InventoryItemId", "DeliveryNoteLines", "InventoryItemId");
            migrationBuilder.CreateIndex("IX_DeliveryNoteLines_CompanyId_SalesOrderLineId_DeliveryNoteId", "DeliveryNoteLines", new[] { "CompanyId", "SalesOrderLineId", "DeliveryNoteId" }, unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_InventoryMovements_SalesOrders_SalesOrderId",
                table: "InventoryMovements",
                column: "SalesOrderId",
                principalTable: "SalesOrders",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
            migrationBuilder.AddForeignKey(
                name: "FK_InventoryMovements_DeliveryNotes_DeliveryNoteId",
                table: "InventoryMovements",
                column: "DeliveryNoteId",
                principalTable: "DeliveryNotes",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
            migrationBuilder.AddForeignKey(
                name: "FK_InventoryMovements_DeliveryNoteLines_DeliveryNoteLineId",
                table: "InventoryMovements",
                column: "DeliveryNoteLineId",
                principalTable: "DeliveryNoteLines",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql("""
CREATE OR REPLACE FUNCTION fn_guard_posted_delivery_note() RETURNS trigger
LANGUAGE plpgsql AS $fn$
BEGIN
    IF OLD."Status" = 'Posted' THEN
        RAISE EXCEPTION 'Posted delivery notes are immutable.' USING ERRCODE = 'P0001';
    END IF;
    IF TG_OP = 'UPDATE' AND NEW."Status" = 'Posted' AND OLD."Status" <> 'Posted' THEN
        IF NOT EXISTS (SELECT 1 FROM "DeliveryNoteLines" l WHERE l."DeliveryNoteId" = NEW."Id") OR
           EXISTS (
               SELECT 1 FROM "DeliveryNoteLines" l
               LEFT JOIN "InventoryMovements" m ON m."Id" = l."InventoryMovementId"
               WHERE l."DeliveryNoteId" = NEW."Id"
                 AND (m."Id" IS NULL OR m."DeliveryNoteId" <> NEW."Id"
                      OR m."DeliveryNoteLineId" <> l."Id" OR m."SalesOrderId" <> NEW."SalesOrderId"
                      OR m."Quantity" <> -l."Quantity" OR m."MovementType" <> 1)
           ) THEN
            RAISE EXCEPTION 'A delivery note cannot be posted without its exact inventory issue for every line.' USING ERRCODE = 'P0001';
        END IF;
    END IF;
    IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
    RETURN NEW;
END;
$fn$;
CREATE TRIGGER "TR_DeliveryNotes_PostedImmutable"
BEFORE UPDATE OR DELETE ON "DeliveryNotes"
FOR EACH ROW EXECUTE FUNCTION fn_guard_posted_delivery_note();

CREATE OR REPLACE FUNCTION fn_guard_posted_delivery_note_line() RETURNS trigger
LANGUAGE plpgsql AS $fn$
DECLARE note_status text;
BEGIN
    IF TG_OP IN ('UPDATE', 'DELETE') THEN
        SELECT "Status" INTO note_status FROM "DeliveryNotes" WHERE "Id" = OLD."DeliveryNoteId";
        IF note_status = 'Posted' THEN
            RAISE EXCEPTION 'Lines on posted delivery notes are immutable.' USING ERRCODE = 'P0001';
        END IF;
    END IF;
    IF TG_OP IN ('INSERT', 'UPDATE') THEN
        SELECT "Status" INTO note_status FROM "DeliveryNotes" WHERE "Id" = NEW."DeliveryNoteId";
        IF note_status = 'Posted' THEN
            RAISE EXCEPTION 'Lines on posted delivery notes are immutable.' USING ERRCODE = 'P0001';
        END IF;
    END IF;
    IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
    RETURN NEW;
END;
$fn$;
CREATE TRIGGER "TR_DeliveryNoteLines_PostedImmutable"
BEFORE INSERT OR UPDATE OR DELETE ON "DeliveryNoteLines"
FOR EACH ROW EXECUTE FUNCTION fn_guard_posted_delivery_note_line();
""");

        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""DROP TRIGGER IF EXISTS "TR_DeliveryNoteLines_PostedImmutable" ON "DeliveryNoteLines"; DROP TRIGGER IF EXISTS "TR_DeliveryNotes_PostedImmutable" ON "DeliveryNotes"; DROP FUNCTION IF EXISTS fn_guard_posted_delivery_note_line(); DROP FUNCTION IF EXISTS fn_guard_posted_delivery_note();""");
            migrationBuilder.DropForeignKey("FK_InventoryMovements_DeliveryNoteLines_DeliveryNoteLineId", "InventoryMovements");
            migrationBuilder.DropForeignKey("FK_InventoryMovements_DeliveryNotes_DeliveryNoteId", "InventoryMovements");
            migrationBuilder.DropForeignKey("FK_InventoryMovements_SalesOrders_SalesOrderId", "InventoryMovements");
            migrationBuilder.DropTable("DeliveryNoteLines");
            migrationBuilder.DropTable("DeliveryNotes");
            migrationBuilder.DropIndex("IX_InventoryMovements_DeliveryNoteLineId", "InventoryMovements");
            migrationBuilder.DropIndex("IX_InventoryMovements_DeliveryNoteId", "InventoryMovements");
            migrationBuilder.DropIndex("IX_InventoryMovements_SalesOrderId", "InventoryMovements");
            migrationBuilder.DropColumn("DeliveryNoteLineId", "InventoryMovements");
            migrationBuilder.DropColumn("DeliveryNoteId", "InventoryMovements");
            migrationBuilder.DropColumn("SalesOrderId", "InventoryMovements");
        }
    }
}
