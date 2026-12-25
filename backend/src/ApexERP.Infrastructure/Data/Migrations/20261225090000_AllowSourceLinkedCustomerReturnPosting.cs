using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable
namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261225090000_AllowSourceLinkedCustomerReturnPosting")]
public sealed class AllowSourceLinkedCustomerReturnPosting : Migration
{
    protected override void Up(MigrationBuilder m) => m.Sql("""
CREATE OR REPLACE FUNCTION fn_guard_customer_return_line_edit() RETURNS trigger
LANGUAGE plpgsql AS $fn$
DECLARE v_status text; v_return_id uuid;
BEGIN
    IF TG_OP='DELETE' THEN
        v_return_id := OLD."CustomerReturnId";
    ELSE
        v_return_id := NEW."CustomerReturnId";
    END IF;
    SELECT "Status" INTO v_status FROM "CustomerReturns" WHERE "Id"=v_return_id;
    -- Posting may attach the generated inventory movement, but cannot alter inspection evidence.
    IF TG_OP='UPDATE' AND v_status IN ('Inspected','Posted')
       AND OLD."InventoryMovementId" IS NULL AND NEW."InventoryMovementId" IS NOT NULL
       AND (to_jsonb(NEW) - 'InventoryMovementId' - 'UpdatedBy' - 'UpdatedAt') =
           (to_jsonb(OLD) - 'InventoryMovementId' - 'UpdatedBy' - 'UpdatedAt')
       AND EXISTS (SELECT 1 FROM "InventoryMovements" m
           WHERE m."Id"=NEW."InventoryMovementId" AND m."CompanyId"=NEW."CompanyId"
             AND m."CustomerReturnId"=NEW."CustomerReturnId" AND m."CustomerReturnLineId"=NEW."Id"
             AND m."MovementType"=7 AND m."Quantity"=NEW."QuantityAccepted"
             AND m."UnitCost"=NEW."UnitCost" AND m."WarehouseId"=NEW."WarehouseId")
    THEN RETURN NEW; END IF;
    IF v_status IN ('Inspected','Posted','Cancelled') THEN
        RAISE EXCEPTION 'Inspected, posted or cancelled return lines are immutable. status=%, oldMovement=%, newMovement=%, changed=%', v_status, OLD."InventoryMovementId", NEW."InventoryMovementId", (SELECT jsonb_object_agg(k, v) FROM jsonb_each(to_jsonb(NEW)) AS n(k,v) WHERE v IS DISTINCT FROM (to_jsonb(OLD)->k));
    END IF;
    IF v_status='Draft' AND TG_OP<>'DELETE' THEN
        IF NEW."InspectionStatus"<>'Pending' OR NEW."QuantityAccepted"<>0 OR
           NEW."QuantityRejected"<>0 OR NEW."CostOfSalesReversal"<>0 THEN
            RAISE EXCEPTION 'Inspection decisions cannot be recorded before the return is received.';
        END IF;
    END IF;
    IF v_status='Received' THEN
        IF TG_OP<>'UPDATE' THEN RAISE EXCEPTION 'Return lines cannot be added or deleted after physical receipt.'; END IF;
        IF NEW."CompanyId" IS DISTINCT FROM OLD."CompanyId"
           OR NEW."CustomerReturnId" IS DISTINCT FROM OLD."CustomerReturnId"
           OR NEW."DeliveryNoteLineId" IS DISTINCT FROM OLD."DeliveryNoteLineId"
           OR NEW."InventoryItemId" IS DISTINCT FROM OLD."InventoryItemId"
           OR NEW."SourceInventoryMovementId" IS DISTINCT FROM OLD."SourceInventoryMovementId"
           OR NEW."WarehouseId" IS DISTINCT FROM OLD."WarehouseId"
           OR NEW."QuantityReturned" IS DISTINCT FROM OLD."QuantityReturned"
           OR NEW."InventoryLotBalanceId" IS DISTINCT FROM OLD."InventoryLotBalanceId"
           OR NEW."InventoryMovementId" IS DISTINCT FROM OLD."InventoryMovementId"
           OR NEW."ArInvoiceLineId" IS DISTINCT FROM OLD."ArInvoiceLineId"
           OR NEW."UnitCost" IS DISTINCT FROM OLD."UnitCost" THEN
            RAISE EXCEPTION 'Received return source, quantity and valuation evidence cannot be changed during inspection.';
        END IF;
    END IF;
    IF TG_OP='DELETE' THEN RETURN OLD; END IF;
    RETURN NEW;
END;
$fn$;

""");

    protected override void Down(MigrationBuilder m) => m.Sql("""
CREATE OR REPLACE FUNCTION fn_guard_customer_return_line_edit() RETURNS trigger
LANGUAGE plpgsql AS $fn$
DECLARE v_status text; v_return_id uuid;
BEGIN
    IF TG_OP='DELETE' THEN
        v_return_id := OLD."CustomerReturnId";
    ELSE
        v_return_id := NEW."CustomerReturnId";
    END IF;
    SELECT "Status" INTO v_status FROM "CustomerReturns" WHERE "Id"=v_return_id;
    IF v_status IN ('Inspected','Posted','Cancelled') THEN
        RAISE EXCEPTION 'Inspected, posted or cancelled return lines are immutable.';
    END IF;
    IF v_status='Draft' AND TG_OP<>'DELETE' THEN
        IF NEW."InspectionStatus"<>'Pending' OR NEW."QuantityAccepted"<>0 OR
           NEW."QuantityRejected"<>0 OR NEW."CostOfSalesReversal"<>0 THEN
            RAISE EXCEPTION 'Inspection decisions cannot be recorded before the return is received.';
        END IF;
    END IF;
    IF v_status='Received' THEN
        IF TG_OP<>'UPDATE' THEN RAISE EXCEPTION 'Return lines cannot be added or deleted after physical receipt.'; END IF;
        IF NEW."CompanyId" IS DISTINCT FROM OLD."CompanyId"
           OR NEW."CustomerReturnId" IS DISTINCT FROM OLD."CustomerReturnId"
           OR NEW."DeliveryNoteLineId" IS DISTINCT FROM OLD."DeliveryNoteLineId"
           OR NEW."InventoryItemId" IS DISTINCT FROM OLD."InventoryItemId"
           OR NEW."SourceInventoryMovementId" IS DISTINCT FROM OLD."SourceInventoryMovementId"
           OR NEW."WarehouseId" IS DISTINCT FROM OLD."WarehouseId"
           OR NEW."QuantityReturned" IS DISTINCT FROM OLD."QuantityReturned"
           OR NEW."InventoryLotBalanceId" IS DISTINCT FROM OLD."InventoryLotBalanceId"
           OR NEW."InventoryMovementId" IS DISTINCT FROM OLD."InventoryMovementId"
           OR NEW."ArInvoiceLineId" IS DISTINCT FROM OLD."ArInvoiceLineId"
           OR NEW."UnitCost" IS DISTINCT FROM OLD."UnitCost" THEN
            RAISE EXCEPTION 'Received return source, quantity and valuation evidence cannot be changed during inspection.';
        END IF;
    END IF;
    IF TG_OP='DELETE' THEN RETURN OLD; END IF;
    RETURN NEW;
END;
$fn$;

""");
}
