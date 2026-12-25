using System;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261224190000_AddCustomerReturnLifecycle")]
public sealed class AddCustomerReturnLifecycle : Migration
{
    protected override void Up(MigrationBuilder m)
    {
        m.AddColumn<Guid?>(name: "SalesOrderLineId", table: "ArInvoiceLines", type: "uuid", nullable: true);
        m.AddColumn<Guid>(name: "CustomerReturnId", table: "ArCreditNotes", type: "uuid", nullable: true);
        m.AddColumn<Guid>(name: "CustomerReturnId", table: "InventoryMovements", type: "uuid", nullable: true);
        m.AddColumn<Guid>(name: "CustomerReturnLineId", table: "InventoryMovements", type: "uuid", nullable: true);

        m.CreateTable(name: "CustomerReturns", columns: t => new
        {
            Id = t.Column<Guid>(type: "uuid", nullable: false),
            ReturnNumber = t.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
            SalesOrderId = t.Column<Guid>(type: "uuid", nullable: false),
            DeliveryNoteId = t.Column<Guid>(type: "uuid", nullable: false),
            CustomerId = t.Column<Guid>(type: "uuid", nullable: false),
            ReturnDate = t.Column<DateTime>(type: "timestamp with time zone", nullable: false),
            Reason = t.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
            Status = t.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
            PreparedBy = t.Column<Guid>(type: "uuid", nullable: false),
            ReceivedBy = t.Column<Guid>(type: "uuid", nullable: true),
            ReceivedAt = t.Column<DateTime>(type: "timestamp with time zone", nullable: true),
            InspectedBy = t.Column<Guid>(type: "uuid", nullable: true),
            InspectedAt = t.Column<DateTime>(type: "timestamp with time zone", nullable: true),
            PostedBy = t.Column<Guid>(type: "uuid", nullable: true),
            PostedAt = t.Column<DateTime>(type: "timestamp with time zone", nullable: true),
            CompanyId = t.Column<Guid>(type: "uuid", nullable: false),
            CreatedAt = t.Column<DateTime>(type: "timestamp with time zone", nullable: false),
            UpdatedAt = t.Column<DateTime>(type: "timestamp with time zone", nullable: true),
            CreatedBy = t.Column<Guid>(type: "uuid", nullable: true),
            UpdatedBy = t.Column<Guid>(type: "uuid", nullable: true)
        }, constraints: t =>
        {
            t.PrimaryKey("PK_CustomerReturns", x => x.Id);
            t.ForeignKey("FK_CustomerReturns_SalesOrders_SalesOrderId", x => x.SalesOrderId, "SalesOrders", "Id", onDelete: ReferentialAction.Restrict);
            t.ForeignKey("FK_CustomerReturns_DeliveryNotes_DeliveryNoteId", x => x.DeliveryNoteId, "DeliveryNotes", "Id", onDelete: ReferentialAction.Restrict);
            t.ForeignKey("FK_CustomerReturns_Customers_CustomerId", x => x.CustomerId, "Customers", "Id", onDelete: ReferentialAction.Restrict);
            t.CheckConstraint("CK_CustomerReturns_Status", "\"Status\" IN ('Draft','Received','Inspected','Posted','Cancelled')");
            t.CheckConstraint("CK_CustomerReturns_ReceivedEvidence", "\"Status\" NOT IN ('Received','Inspected','Posted') OR (\"ReceivedBy\" IS NOT NULL AND \"ReceivedAt\" IS NOT NULL)");
            t.CheckConstraint("CK_CustomerReturns_InspectionEvidence", "\"Status\" NOT IN ('Inspected','Posted') OR (\"InspectedBy\" IS NOT NULL AND \"InspectedAt\" IS NOT NULL)");
            t.CheckConstraint("CK_CustomerReturns_PostedEvidence", "\"Status\" <> 'Posted' OR (\"PostedBy\" IS NOT NULL AND \"PostedAt\" IS NOT NULL)");
        });

        m.CreateTable(name: "CustomerReturnLines", columns: t => new
        {
            Id = t.Column<Guid>(type: "uuid", nullable: false),
            CustomerReturnId = t.Column<Guid>(type: "uuid", nullable: false),
            DeliveryNoteLineId = t.Column<Guid>(type: "uuid", nullable: false),
            InventoryItemId = t.Column<Guid>(type: "uuid", nullable: false),
            SourceInventoryMovementId = t.Column<Guid>(type: "uuid", nullable: false),
            WarehouseId = t.Column<Guid>(type: "uuid", nullable: true),
            QuantityReturned = t.Column<decimal>(type: "numeric(20,6)", nullable: false),
            QuantityAccepted = t.Column<decimal>(type: "numeric(20,6)", nullable: false),
            QuantityRejected = t.Column<decimal>(type: "numeric(20,6)", nullable: false),
            InspectionStatus = t.Column<string>(type: "text", nullable: false),
            Disposition = t.Column<string>(type: "text", nullable: false),
            InspectionNotes = t.Column<string>(type: "text", nullable: true),
            InventoryLotBalanceId = t.Column<Guid>(type: "uuid", nullable: true),
            InventoryMovementId = t.Column<Guid>(type: "uuid", nullable: true),
            UnitCost = t.Column<decimal>(type: "numeric(20,6)", nullable: false),
            CostOfSalesReversal = t.Column<decimal>(type: "numeric(20,6)", nullable: false),
            ArInvoiceLineId = t.Column<Guid>(type: "uuid", nullable: true),
            CompanyId = t.Column<Guid>(type: "uuid", nullable: false),
            CreatedAt = t.Column<DateTime>(type: "timestamp with time zone", nullable: false),
            UpdatedAt = t.Column<DateTime>(type: "timestamp with time zone", nullable: true),
            CreatedBy = t.Column<Guid>(type: "uuid", nullable: true),
            UpdatedBy = t.Column<Guid>(type: "uuid", nullable: true)
        }, constraints: t =>
        {
            t.PrimaryKey("PK_CustomerReturnLines", x => x.Id);
            t.ForeignKey("FK_CustomerReturnLines_CustomerReturns_CustomerReturnId", x => x.CustomerReturnId, "CustomerReturns", "Id", onDelete: ReferentialAction.Cascade);
            t.ForeignKey("FK_CustomerReturnLines_DeliveryNoteLines_DeliveryNoteLineId", x => x.DeliveryNoteLineId, "DeliveryNoteLines", "Id", onDelete: ReferentialAction.Restrict);
            t.ForeignKey("FK_CustomerReturnLines_InventoryItems_InventoryItemId", x => x.InventoryItemId, "InventoryItems", "Id", onDelete: ReferentialAction.Restrict);
            t.ForeignKey("FK_CustomerReturnLines_InventoryMovements_SourceInventoryMovementId", x => x.SourceInventoryMovementId, "InventoryMovements", "Id", onDelete: ReferentialAction.Restrict);
            t.ForeignKey("FK_CustomerReturnLines_Warehouses_WarehouseId", x => x.WarehouseId, "Warehouses", "Id", onDelete: ReferentialAction.Restrict);
            t.ForeignKey("FK_CustomerReturnLines_InventoryLotBalances_InventoryLotBalanceId", x => x.InventoryLotBalanceId, "InventoryLotBalances", "Id", onDelete: ReferentialAction.Restrict);
            t.ForeignKey("FK_CustomerReturnLines_ArInvoiceLines_ArInvoiceLineId", x => x.ArInvoiceLineId, "ArInvoiceLines", "Id", onDelete: ReferentialAction.Restrict);
            t.CheckConstraint("CK_CustomerReturnLines_Quantity", "\"QuantityReturned\" > 0 AND \"QuantityAccepted\" >= 0 AND \"QuantityRejected\" >= 0 AND \"QuantityAccepted\" + \"QuantityRejected\" <= \"QuantityReturned\"");
            t.CheckConstraint("CK_CustomerReturnLines_Cost", "\"UnitCost\" >= 0 AND \"CostOfSalesReversal\" >= 0");
            t.CheckConstraint("CK_CustomerReturnLines_InspectionStatus", "\"InspectionStatus\" IN ('Pending','Accepted','Partial','Rejected')");
            t.CheckConstraint("CK_CustomerReturnLines_Disposition", "\"Disposition\" IN ('Quarantine','Restock','Rework','Scrap','ReturnToCustomer')");
        });

        m.CreateTable(name: "ArCreditNoteLines", columns: t => new
        {
            Id = t.Column<Guid>(type: "uuid", nullable: false),
            ArCreditNoteId = t.Column<Guid>(type: "uuid", nullable: false),
            CustomerReturnLineId = t.Column<Guid>(type: "uuid", nullable: false),
            ArInvoiceLineId = t.Column<Guid>(type: "uuid", nullable: false),
            Quantity = t.Column<decimal>(type: "numeric(20,6)", nullable: false),
            NetAmount = t.Column<decimal>(type: "numeric(20,6)", nullable: false),
            VatAmount = t.Column<decimal>(type: "numeric(20,6)", nullable: false),
            TotalAmount = t.Column<decimal>(type: "numeric(20,6)", nullable: false),
            CompanyId = t.Column<Guid>(type: "uuid", nullable: false),
            CreatedAt = t.Column<DateTime>(type: "timestamp with time zone", nullable: false),
            UpdatedAt = t.Column<DateTime>(type: "timestamp with time zone", nullable: true),
            CreatedBy = t.Column<Guid>(type: "uuid", nullable: true),
            UpdatedBy = t.Column<Guid>(type: "uuid", nullable: true)
        }, constraints: t =>
        {
            t.PrimaryKey("PK_ArCreditNoteLines", x => x.Id);
            t.ForeignKey("FK_ArCreditNoteLines_ArCreditNotes_ArCreditNoteId", x => x.ArCreditNoteId, "ArCreditNotes", "Id", onDelete: ReferentialAction.Cascade);
            t.ForeignKey("FK_ArCreditNoteLines_CustomerReturnLines_CustomerReturnLineId", x => x.CustomerReturnLineId, "CustomerReturnLines", "Id", onDelete: ReferentialAction.Restrict);
            t.ForeignKey("FK_ArCreditNoteLines_ArInvoiceLines_ArInvoiceLineId", x => x.ArInvoiceLineId, "ArInvoiceLines", "Id", onDelete: ReferentialAction.Restrict);
            t.CheckConstraint("CK_ArCreditNoteLines_Amounts", "\"Quantity\" > 0 AND \"NetAmount\" >= 0 AND \"VatAmount\" >= 0 AND \"TotalAmount\" = \"NetAmount\" + \"VatAmount\"");
        });

        m.CreateIndex("IX_CustomerReturns_CompanyId_ReturnNumber", "CustomerReturns", new[] { "CompanyId", "ReturnNumber" }, unique: true);
        m.CreateIndex("IX_CustomerReturns_CompanyId_DeliveryNoteId_Status", "CustomerReturns", new[] { "CompanyId", "DeliveryNoteId", "Status" });
        m.CreateIndex("IX_CustomerReturns_SalesOrderId", "CustomerReturns", "SalesOrderId");
        m.CreateIndex("IX_CustomerReturns_DeliveryNoteId", "CustomerReturns", "DeliveryNoteId");
        m.CreateIndex("IX_CustomerReturns_CustomerId", "CustomerReturns", "CustomerId");
        m.CreateIndex("IX_CustomerReturnLines_CompanyId_DeliveryNoteLineId", "CustomerReturnLines", new[] { "CompanyId", "DeliveryNoteLineId" });
        m.CreateIndex("IX_CustomerReturnLines_CustomerReturnId", "CustomerReturnLines", "CustomerReturnId");
        m.CreateIndex("IX_CustomerReturnLines_DeliveryNoteLineId", "CustomerReturnLines", "DeliveryNoteLineId");
        m.CreateIndex("IX_CustomerReturnLines_InventoryItemId", "CustomerReturnLines", "InventoryItemId");
        m.CreateIndex("IX_CustomerReturnLines_SourceInventoryMovementId", "CustomerReturnLines", "SourceInventoryMovementId");
        m.CreateIndex("IX_CustomerReturnLines_WarehouseId", "CustomerReturnLines", "WarehouseId");
        m.CreateIndex("IX_CustomerReturnLines_InventoryLotBalanceId", "CustomerReturnLines", "InventoryLotBalanceId");
        m.CreateIndex("IX_CustomerReturnLines_ArInvoiceLineId", "CustomerReturnLines", "ArInvoiceLineId");
        m.CreateIndex("IX_ArCreditNoteLines_CompanyId_CustomerReturnLineId", "ArCreditNoteLines", new[] { "CompanyId", "CustomerReturnLineId" });
        m.CreateIndex("IX_ArCreditNoteLines_ArCreditNoteId", "ArCreditNoteLines", "ArCreditNoteId");
        m.CreateIndex("IX_ArCreditNoteLines_ArInvoiceLineId", "ArCreditNoteLines", "ArInvoiceLineId");
        m.CreateIndex("IX_ArInvoiceLines_SalesOrderLineId", "ArInvoiceLines", "SalesOrderLineId");
        m.CreateIndex("IX_ArInvoiceLines_ArInvoiceId_SalesOrderLineId", "ArInvoiceLines", new[] { "ArInvoiceId", "SalesOrderLineId" }, unique: true, filter: "\"SalesOrderLineId\" IS NOT NULL");
        m.CreateIndex("IX_ArCreditNotes_CustomerReturnId", "ArCreditNotes", "CustomerReturnId");
        m.CreateIndex("IX_InventoryMovements_CustomerReturnId", "InventoryMovements", "CustomerReturnId");
        m.CreateIndex("IX_InventoryMovements_CustomerReturnLineId", "InventoryMovements", "CustomerReturnLineId");

        m.AddForeignKey("FK_ArInvoiceLines_SalesOrderLines_SalesOrderLineId", "ArInvoiceLines", "SalesOrderLineId", "SalesOrderLines", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
        m.AddForeignKey("FK_ArCreditNotes_CustomerReturns_CustomerReturnId", "ArCreditNotes", "CustomerReturnId", "CustomerReturns", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
        m.AddForeignKey("FK_InventoryMovements_CustomerReturns_CustomerReturnId", "InventoryMovements", "CustomerReturnId", "CustomerReturns", principalColumn: "Id", onDelete: ReferentialAction.Restrict);
        m.AddForeignKey("FK_InventoryMovements_CustomerReturnLines_CustomerReturnLineId", "InventoryMovements", "CustomerReturnLineId", "CustomerReturnLines", principalColumn: "Id", onDelete: ReferentialAction.Restrict);

        m.Sql("""
CREATE OR REPLACE FUNCTION fn_guard_ar_invoice_sales_order_line() RETURNS trigger
LANGUAGE plpgsql AS $fn$
DECLARE v_invoice_company uuid; v_invoice_customer uuid; v_order_company uuid; v_order_customer uuid; v_order_item uuid;
BEGIN
    IF NEW."SalesOrderLineId" IS NULL THEN RETURN NEW; END IF;
    SELECT i."CompanyId",i."CustomerId",o."CompanyId",o."CustomerId",sl."InventoryItemId"
      INTO v_invoice_company,v_invoice_customer,v_order_company,v_order_customer,v_order_item
      FROM "ArInvoices" i
      JOIN "SalesOrderLines" sl ON sl."Id"=NEW."SalesOrderLineId"
      JOIN "SalesOrders" o ON o."Id"=sl."SalesOrderId"
     WHERE i."Id"=NEW."ArInvoiceId";
    IF v_invoice_company IS NULL OR v_order_company IS DISTINCT FROM v_invoice_company
       OR v_order_customer IS DISTINCT FROM v_invoice_customer
       OR NEW."InventoryItemId" IS DISTINCT FROM v_order_item THEN
        RAISE EXCEPTION 'AR invoice line sales-order source must belong to the same company and customer as the invoice.';
    END IF;
    RETURN NEW;
END;
$fn$;
CREATE TRIGGER "TR_ArInvoiceLines_SalesOrderSource"
BEFORE INSERT OR UPDATE OF "ArInvoiceId","SalesOrderLineId","InventoryItemId" ON "ArInvoiceLines"
FOR EACH ROW EXECUTE FUNCTION fn_guard_ar_invoice_sales_order_line();

CREATE OR REPLACE FUNCTION fn_guard_customer_return_header() RETURNS trigger
LANGUAGE plpgsql AS $fn$
DECLARE v_order_customer uuid; v_note_order uuid; v_note_customer uuid; v_note_status text;
BEGIN
    SELECT "CustomerId" INTO v_order_customer FROM "SalesOrders" WHERE "Id" = NEW."SalesOrderId" AND "CompanyId" = NEW."CompanyId";
    SELECT "SalesOrderId","Status" INTO v_note_order,v_note_status FROM "DeliveryNotes" WHERE "Id" = NEW."DeliveryNoteId" AND "CompanyId" = NEW."CompanyId";
    SELECT "CustomerId" INTO v_note_customer FROM "SalesOrders" WHERE "Id" = v_note_order AND "CompanyId" = NEW."CompanyId";
    IF v_order_customer IS NULL OR v_note_order IS DISTINCT FROM NEW."SalesOrderId" OR v_note_customer IS DISTINCT FROM NEW."CustomerId"
       OR v_order_customer IS DISTINCT FROM NEW."CustomerId" OR v_note_status IS DISTINCT FROM 'Posted' THEN
        RAISE EXCEPTION 'Customer return must reference the posted delivery note, order and customer in the same company.';
    END IF;
    RETURN NEW;
END;
$fn$;
CREATE TRIGGER "TR_CustomerReturns_Source" BEFORE INSERT OR UPDATE OF "CompanyId","SalesOrderId","DeliveryNoteId","CustomerId"
ON "CustomerReturns" FOR EACH ROW EXECUTE FUNCTION fn_guard_customer_return_header();

CREATE OR REPLACE FUNCTION fn_guard_customer_return_line_source() RETURNS trigger
LANGUAGE plpgsql AS $fn$
DECLARE
    v_note_id uuid; v_item_id uuid; v_delivery_qty numeric; v_returned numeric; v_parent_note uuid;
    v_order_invoice uuid; v_requires_trace boolean; v_source_company uuid; v_source_line uuid;
    v_source_item uuid; v_source_type integer; v_source_qty numeric; v_source_warehouse uuid;
    v_source_reference text; v_source_cost numeric; v_returned_source numeric;
    v_sales_order_line uuid; v_order_qty numeric; v_returned_order numeric; v_parent_order uuid; v_line_order uuid; v_line_item uuid; v_order_delivered numeric;
BEGIN
    PERFORM pg_advisory_xact_lock(hashtextextended(NEW."DeliveryNoteLineId"::text, 0));
    PERFORM pg_advisory_xact_lock(hashtextextended(NEW."SourceInventoryMovementId"::text, 1));
    SELECT l."DeliveryNoteId",l."InventoryItemId",l."Quantity",l."SalesOrderLineId" INTO v_note_id,v_item_id,v_delivery_qty,v_sales_order_line
      FROM "DeliveryNoteLines" l JOIN "DeliveryNotes" n ON n."Id"=l."DeliveryNoteId"
     WHERE l."Id"=NEW."DeliveryNoteLineId" AND l."CompanyId"=NEW."CompanyId"
       AND n."CompanyId"=NEW."CompanyId" AND n."Status"='Posted';
    SELECT "DeliveryNoteId","SalesOrderId" INTO v_parent_note,v_parent_order FROM "CustomerReturns"
     WHERE "Id"=NEW."CustomerReturnId" AND "CompanyId"=NEW."CompanyId";
    IF NOT FOUND OR v_note_id IS DISTINCT FROM v_parent_note OR v_item_id IS DISTINCT FROM NEW."InventoryItemId" THEN
        RAISE EXCEPTION 'Return line must reference the exact item and line from its posted delivery note.';
    END IF;

    SELECT "CompanyId","DeliveryNoteLineId","InventoryItemId","MovementType","Quantity","WarehouseId","Reference","UnitCost"
      INTO v_source_company,v_source_line,v_source_item,v_source_type,v_source_qty,v_source_warehouse,v_source_reference,v_source_cost
      FROM "InventoryMovements" WHERE "Id"=NEW."SourceInventoryMovementId";
    IF v_source_company IS DISTINCT FROM NEW."CompanyId" OR v_source_line IS DISTINCT FROM NEW."DeliveryNoteLineId"
       OR v_source_item IS DISTINCT FROM NEW."InventoryItemId" OR v_source_type IS DISTINCT FROM 1
       OR v_source_qty>=0 OR v_source_warehouse IS DISTINCT FROM NEW."WarehouseId"
       OR v_source_cost IS DISTINCT FROM NEW."UnitCost" THEN
        RAISE EXCEPTION 'Return line must identify the exact same-company original sale issue movement, warehouse and unit cost.';
    END IF;

    SELECT ("RequiresLotTracking" OR "RequiresSerialTracking" OR "RequiresExpiryTracking") INTO v_requires_trace
      FROM "InventoryItems" WHERE "Id"=NEW."InventoryItemId" AND "CompanyId"=NEW."CompanyId";
    IF v_requires_trace IS NULL THEN RAISE EXCEPTION 'Returned inventory item must belong to the same company.'; END IF;
    IF v_requires_trace AND NEW."InventoryLotBalanceId" IS NULL THEN
        RAISE EXCEPTION 'Lot-, serial- and expiry-controlled returns must retain the original traceability balance.';
    END IF;
    IF NEW."InventoryLotBalanceId" IS NOT NULL AND NOT EXISTS (
        SELECT 1 FROM "InventoryLotBalances" b
        WHERE b."Id"=NEW."InventoryLotBalanceId" AND b."CompanyId"=NEW."CompanyId"
          AND b."InventoryItemId"=NEW."InventoryItemId" AND b."WarehouseId" IS NOT DISTINCT FROM NEW."WarehouseId"
          AND right(v_source_reference, length('|TRACE:'||replace(b."Id"::text,'-',''))) = '|TRACE:'||replace(b."Id"::text,'-','')
    ) THEN
        RAISE EXCEPTION 'The selected lot or serial must be evidenced on the exact original delivery-line issue movement.';
    END IF;
    IF NEW."InventoryLotBalanceId" IS NULL AND v_source_reference LIKE '%|TRACE:%' THEN
        RAISE EXCEPTION 'The original issue is trace-linked; its exact lot or serial must be selected on the return.';
    END IF;
    IF NEW."WarehouseId" IS NOT NULL AND NOT EXISTS (
        SELECT 1 FROM "Warehouses" w WHERE w."Id"=NEW."WarehouseId" AND w."CompanyId"=NEW."CompanyId"
    ) THEN RAISE EXCEPTION 'Customer return warehouse must belong to the same company.'; END IF;

    SELECT COALESCE(SUM(x."QuantityReturned"),0) INTO v_returned_source
      FROM "CustomerReturnLines" x JOIN "CustomerReturns" r ON r."Id"=x."CustomerReturnId"
     WHERE x."SourceInventoryMovementId"=NEW."SourceInventoryMovementId"
       AND x."CompanyId"=NEW."CompanyId" AND r."Status"<>'Cancelled' AND x."Id"<>NEW."Id";
    IF v_returned_source+NEW."QuantityReturned">(-v_source_qty) THEN
        RAISE EXCEPTION 'Cumulative customer returns cannot exceed the quantity on the exact source inventory issue movement.';
    END IF;
    SELECT COALESCE(SUM(x."QuantityReturned"),0) INTO v_returned
      FROM "CustomerReturnLines" x JOIN "CustomerReturns" r ON r."Id"=x."CustomerReturnId"
     WHERE x."DeliveryNoteLineId"=NEW."DeliveryNoteLineId" AND x."CompanyId"=NEW."CompanyId"
       AND r."Status"<>'Cancelled' AND x."Id"<>NEW."Id";
    IF v_returned+NEW."QuantityReturned">v_delivery_qty THEN
        RAISE EXCEPTION 'Cumulative customer returns cannot exceed the original dispatched delivery quantity.';
    END IF;
    PERFORM pg_advisory_xact_lock(hashtextextended(v_sales_order_line::text, 3));
    SELECT "SalesOrderId","InventoryItemId","Quantity" INTO v_line_order,v_line_item,v_order_qty
      FROM "SalesOrderLines" WHERE "Id"=v_sales_order_line;
    IF v_line_order IS DISTINCT FROM v_parent_order OR v_line_item IS DISTINCT FROM NEW."InventoryItemId"
       OR v_order_qty IS NULL OR v_delivery_qty>v_order_qty THEN
        RAISE EXCEPTION 'Delivery line must match an item and quantity on the return sales order.';
    END IF;
    SELECT COALESCE(SUM(dl."Quantity"),0) INTO v_order_delivered
      FROM "DeliveryNoteLines" dl JOIN "DeliveryNotes" dn ON dn."Id"=dl."DeliveryNoteId"
     WHERE dl."SalesOrderLineId"=v_sales_order_line AND dl."CompanyId"=NEW."CompanyId"
       AND dn."CompanyId"=NEW."CompanyId" AND dn."Status"='Posted';
    IF v_order_delivered>v_order_qty THEN
        RAISE EXCEPTION 'Cumulative posted deliveries exceed the original sales-order line quantity.';
    END IF;
    SELECT COALESCE(SUM(x."QuantityReturned"),0) INTO v_returned_order
      FROM "CustomerReturnLines" x
      JOIN "DeliveryNoteLines" dl ON dl."Id"=x."DeliveryNoteLineId"
      JOIN "CustomerReturns" r ON r."Id"=x."CustomerReturnId"
     WHERE dl."SalesOrderLineId"=v_sales_order_line AND x."CompanyId"=NEW."CompanyId"
       AND r."Status"<>'Cancelled' AND x."Id"<>NEW."Id";
    IF v_order_qty IS NULL OR v_returned_order+NEW."QuantityReturned">v_order_qty THEN
        RAISE EXCEPTION 'Cumulative returns across all deliveries cannot exceed the original sales-order line quantity.';
    END IF;
    IF NEW."ArInvoiceLineId" IS NOT NULL THEN
        SELECT o."ArInvoiceId" INTO v_order_invoice
          FROM "CustomerReturns" r JOIN "SalesOrders" o ON o."Id"=r."SalesOrderId" AND o."CompanyId"=r."CompanyId"
         WHERE r."Id"=NEW."CustomerReturnId" AND r."CompanyId"=NEW."CompanyId";
        IF v_order_invoice IS NULL OR NOT EXISTS (
            SELECT 1 FROM "ArInvoiceLines" il
             WHERE il."Id"=NEW."ArInvoiceLineId" AND il."ArInvoiceId"=v_order_invoice
               AND il."InventoryItemId"=NEW."InventoryItemId"
               AND il."SalesOrderLineId"=(SELECT dl."SalesOrderLineId" FROM "DeliveryNoteLines" dl WHERE dl."Id"=NEW."DeliveryNoteLineId")
        ) THEN
            RAISE EXCEPTION 'Return invoice line must match the original sales order invoice and returned item.';
        END IF;
    END IF;
    RETURN NEW;
END;
$fn$;
CREATE TRIGGER "TR_CustomerReturnLines_SourceQuantity"
BEFORE INSERT OR UPDATE OF "CustomerReturnId","DeliveryNoteLineId","InventoryItemId","QuantityReturned"
ON "CustomerReturnLines" FOR EACH ROW EXECUTE FUNCTION fn_guard_customer_return_line_source();

CREATE OR REPLACE FUNCTION fn_guard_customer_return_line_company() RETURNS trigger
LANGUAGE plpgsql AS $fn$
DECLARE v_company uuid;
BEGIN
    SELECT "CompanyId" INTO v_company FROM "CustomerReturns" WHERE "Id"=NEW."CustomerReturnId";
    IF v_company IS DISTINCT FROM NEW."CompanyId" THEN RAISE EXCEPTION 'Customer return line and header company mismatch.'; END IF;
    RETURN NEW;
END;
$fn$;
CREATE TRIGGER "TR_CustomerReturnLines_Company" BEFORE INSERT OR UPDATE OF "CompanyId","CustomerReturnId"
ON "CustomerReturnLines" FOR EACH ROW EXECUTE FUNCTION fn_guard_customer_return_line_company();

CREATE OR REPLACE FUNCTION fn_guard_ar_credit_note_return_line() RETURNS trigger
LANGUAGE plpgsql AS $fn$
DECLARE v_cn_company uuid; v_cn_return uuid; v_cn_invoice uuid; v_cn_customer uuid; v_cn_status text; v_return_customer uuid; v_invoice_customer uuid; v_line_company uuid; v_line_return uuid; v_return_invoice_line uuid; v_accepted numeric; v_already numeric; v_return_status text; v_invoice_qty numeric; v_already_invoice numeric;
BEGIN
    PERFORM pg_advisory_xact_lock(hashtextextended(NEW."CustomerReturnLineId"::text, 1));
    PERFORM pg_advisory_xact_lock(hashtextextended(NEW."ArInvoiceLineId"::text, 4));
    SELECT "CompanyId","CustomerReturnId","ArInvoiceId","CustomerId","Status"
      INTO v_cn_company,v_cn_return,v_cn_invoice,v_cn_customer,v_cn_status
      FROM "ArCreditNotes" WHERE "Id"=NEW."ArCreditNoteId";
    IF v_cn_status IS DISTINCT FROM 'Draft' THEN RAISE EXCEPTION 'Credit note lines may only be prepared while the credit note is Draft.'; END IF;
    IF EXISTS (SELECT 1 FROM "ArCreditNotes" n WHERE n."CompanyId"=NEW."CompanyId"
        AND n."ArInvoiceId"=v_cn_invoice AND n."CustomerReturnId" IS NULL
        AND n."Status" NOT IN ('Cancelled','Rejected')) THEN
        RAISE EXCEPTION 'An aggregate credit note without line source evidence exists for this invoice; return-linked credits are blocked until reconciled.';
    END IF;
    SELECT "CompanyId","CustomerReturnId","ArInvoiceLineId","QuantityAccepted" INTO v_line_company,v_line_return,v_return_invoice_line,v_accepted FROM "CustomerReturnLines" WHERE "Id"=NEW."CustomerReturnLineId";
    SELECT "Status","CustomerId" INTO v_return_status,v_return_customer FROM "CustomerReturns" WHERE "Id"=v_line_return AND "CompanyId"=NEW."CompanyId";
    SELECT "CustomerId" INTO v_invoice_customer FROM "ArInvoices" WHERE "Id"=v_cn_invoice AND "CompanyId"=NEW."CompanyId";
    IF v_return_status NOT IN ('Inspected','Posted') THEN RAISE EXCEPTION 'A customer return must be inspected before it can be credited.'; END IF;
    IF v_cn_customer IS DISTINCT FROM v_return_customer OR v_cn_customer IS DISTINCT FROM v_invoice_customer THEN
        RAISE EXCEPTION 'Credit note customer must match the original invoice and customer return.';
    END IF;
    IF v_cn_company IS DISTINCT FROM NEW."CompanyId" OR v_line_company IS DISTINCT FROM NEW."CompanyId"
       OR v_cn_return IS DISTINCT FROM v_line_return OR v_return_invoice_line IS DISTINCT FROM NEW."ArInvoiceLineId"
       OR NOT EXISTS (SELECT 1 FROM "ArInvoiceLines" l WHERE l."Id"=NEW."ArInvoiceLineId" AND l."ArInvoiceId"=v_cn_invoice) THEN
        RAISE EXCEPTION 'Credit note line must match the same-company return and original AR invoice line.';
    END IF;
    SELECT COALESCE(SUM(cl."Quantity"),0) INTO v_already
      FROM "ArCreditNoteLines" cl JOIN "ArCreditNotes" cn ON cn."Id"=cl."ArCreditNoteId"
     WHERE cl."CustomerReturnLineId"=NEW."CustomerReturnLineId" AND cl."Id"<>NEW."Id"
       AND cn."CompanyId"=NEW."CompanyId" AND cn."Status" NOT IN ('Cancelled','Rejected');
    IF v_already+NEW."Quantity">v_accepted THEN RAISE EXCEPTION 'Cumulative credited quantity exceeds accepted returned quantity.'; END IF;
    SELECT "Quantity" INTO v_invoice_qty FROM "ArInvoiceLines" WHERE "Id"=NEW."ArInvoiceLineId";
    SELECT COALESCE(SUM(cl."Quantity"),0) INTO v_already_invoice
      FROM "ArCreditNoteLines" cl JOIN "ArCreditNotes" cn ON cn."Id"=cl."ArCreditNoteId"
     WHERE cl."ArInvoiceLineId"=NEW."ArInvoiceLineId" AND cl."Id"<>NEW."Id"
       AND cn."CompanyId"=NEW."CompanyId" AND cn."Status" NOT IN ('Cancelled','Rejected');
    IF v_invoice_qty IS NULL OR v_already_invoice+NEW."Quantity">v_invoice_qty THEN
        RAISE EXCEPTION 'Cumulative credit quantities cannot exceed the original invoice line quantity.';
    END IF;
    RETURN NEW;
END;
$fn$;
CREATE TRIGGER "TR_ArCreditNoteLines_SourceQuantity" BEFORE INSERT OR UPDATE
ON "ArCreditNoteLines" FOR EACH ROW EXECUTE FUNCTION fn_guard_ar_credit_note_return_line();

CREATE OR REPLACE FUNCTION fn_guard_posted_customer_return() RETURNS trigger
LANGUAGE plpgsql AS $fn$
BEGIN
    IF OLD."Status"='Posted' THEN RAISE EXCEPTION 'Posted customer returns are immutable.'; END IF;
    IF TG_OP='DELETE' AND OLD."Status"<>'Draft' THEN RAISE EXCEPTION 'Only draft customer returns may be deleted.'; END IF;
    IF TG_OP='DELETE' THEN RETURN OLD; END IF;
    IF NEW."Status"<>OLD."Status" THEN
        IF OLD."Status"='Draft' AND NEW."Status" NOT IN ('Received','Cancelled') THEN
            RAISE EXCEPTION 'Draft customer returns may only be received or cancelled.';
        ELSIF OLD."Status"='Received' AND NEW."Status"<>'Inspected' THEN
            RAISE EXCEPTION 'Received customer returns must pass inspection before posting.';
        ELSIF OLD."Status"='Inspected' AND NEW."Status"<>'Posted' THEN
            RAISE EXCEPTION 'Inspected customer returns may only be posted.';
        ELSIF OLD."Status" IN ('Cancelled','Posted') THEN
            RAISE EXCEPTION 'Cancelled or posted customer returns cannot transition.';
        END IF;
    END IF;
    IF NEW."Status"='Received' AND NOT EXISTS (
        SELECT 1 FROM "CustomerReturnLines" l WHERE l."CustomerReturnId"=NEW."Id" AND l."CompanyId"=NEW."CompanyId"
    ) THEN RAISE EXCEPTION 'A customer return cannot be received without lines.'; END IF;
    IF NEW."Status" IN ('Inspected','Posted') AND EXISTS (
        SELECT 1 FROM "CustomerReturnLines" l WHERE l."CustomerReturnId"=NEW."Id" AND l."CompanyId"=NEW."CompanyId"
          AND (l."InspectionStatus"='Pending' OR l."QuantityAccepted"+l."QuantityRejected"<>l."QuantityReturned")
    ) THEN RAISE EXCEPTION 'Every customer return line must have a complete, reconciled inspection before posting.'; END IF;
    RETURN NEW;
END;
$fn$;
CREATE TRIGGER "TR_CustomerReturns_Immutable" BEFORE UPDATE OR DELETE
ON "CustomerReturns" FOR EACH ROW EXECUTE FUNCTION fn_guard_posted_customer_return();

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
CREATE TRIGGER "TR_CustomerReturnLines_ImmutableAfterInspection" BEFORE INSERT OR UPDATE OR DELETE
ON "CustomerReturnLines" FOR EACH ROW EXECUTE FUNCTION fn_guard_customer_return_line_edit();

CREATE OR REPLACE FUNCTION fn_guard_customer_return_inventory_movement() RETURNS trigger
LANGUAGE plpgsql AS $fn$
DECLARE v_company uuid; v_return uuid; v_item uuid; v_accepted numeric; v_cost numeric; v_disposition text; v_status text; v_trace uuid; v_used numeric; v_line_warehouse uuid; v_source_costcentre uuid; v_source_project uuid; v_source_fund uuid; v_source_grant uuid;
BEGIN
    IF NEW."MovementType"=7 THEN
        IF NEW."CustomerReturnId" IS NULL OR NEW."CustomerReturnLineId" IS NULL THEN
            RAISE EXCEPTION 'Customer-return movement type requires both source identifiers.';
        END IF;
        PERFORM pg_advisory_xact_lock(hashtextextended(NEW."CustomerReturnLineId"::text, 2));
        SELECT l."CompanyId",l."CustomerReturnId",l."InventoryItemId",l."QuantityAccepted",l."UnitCost",l."Disposition",r."Status",l."InventoryLotBalanceId",l."WarehouseId",src."CostCentreId",src."ProjectId",src."FundCentreId",src."GrantId"
          INTO v_company,v_return,v_item,v_accepted,v_cost,v_disposition,v_status,v_trace,v_line_warehouse,v_source_costcentre,v_source_project,v_source_fund,v_source_grant
          FROM "CustomerReturnLines" l JOIN "CustomerReturns" r ON r."Id"=l."CustomerReturnId"
          JOIN "InventoryMovements" src ON src."Id"=l."SourceInventoryMovementId"
         WHERE l."Id"=NEW."CustomerReturnLineId";
        IF v_company IS DISTINCT FROM NEW."CompanyId" OR v_return IS DISTINCT FROM NEW."CustomerReturnId"
           OR v_item IS DISTINCT FROM NEW."InventoryItemId" OR v_status IS DISTINCT FROM 'Inspected'
           OR v_accepted<=0 OR v_disposition NOT IN ('Restock','Quarantine','Rework')
           OR NEW."Quantity"<=0 OR NEW."UnitCost"<>v_cost
           OR NEW."WarehouseId" IS DISTINCT FROM v_line_warehouse
           OR NEW."CostCentreId" IS DISTINCT FROM v_source_costcentre
           OR NEW."ProjectId" IS DISTINCT FROM v_source_project
           OR NEW."FundCentreId" IS DISTINCT FROM v_source_fund
           OR NEW."GrantId" IS DISTINCT FROM v_source_grant
           OR NEW."Reference" IS DISTINCT FROM ('CR-'||replace(NEW."CustomerReturnId"::text,'-','')||'-'||replace(NEW."CustomerReturnLineId"::text,'-','')) THEN
            RAISE EXCEPTION 'Customer-return inventory movement must match the inspected return line, cost, quantity and source.';
        END IF;
        IF v_trace IS NOT NULL AND NOT EXISTS (
            SELECT 1 FROM "InventoryLotBalances" b WHERE b."Id"=v_trace AND b."CompanyId"=NEW."CompanyId"
              AND b."InventoryItemId"=NEW."InventoryItemId" AND b."WarehouseId" IS NOT DISTINCT FROM NEW."WarehouseId"
        ) THEN RAISE EXCEPTION 'Customer-return inventory movement must restore the exact original traceability balance and warehouse.'; END IF;
        SELECT COALESCE(SUM("Quantity"),0) INTO v_used FROM "InventoryMovements"
         WHERE "CustomerReturnLineId"=NEW."CustomerReturnLineId" AND "CompanyId"=NEW."CompanyId" AND "Id"<>NEW."Id";
        IF v_used+NEW."Quantity">v_accepted THEN RAISE EXCEPTION 'Customer-return stock receipts exceed the inspected accepted quantity.'; END IF;
    ELSIF NEW."CustomerReturnId" IS NOT NULL OR NEW."CustomerReturnLineId" IS NOT NULL THEN
        RAISE EXCEPTION 'Customer-return movement links require the CustomerReturn movement type.';
    END IF;
    RETURN NEW;
END;
$fn$;
CREATE TRIGGER "TR_InventoryMovements_CustomerReturnSource"
BEFORE INSERT OR UPDATE OF "CompanyId","InventoryItemId","MovementType","Quantity","UnitCost","Reference","WarehouseId","CustomerReturnId","CustomerReturnLineId"
ON "InventoryMovements" FOR EACH ROW EXECUTE FUNCTION fn_guard_customer_return_inventory_movement();

CREATE OR REPLACE FUNCTION fn_guard_customer_return_posted_inventory() RETURNS trigger
LANGUAGE plpgsql AS $fn$
DECLARE v_line record; v_received numeric;
BEGIN
    IF OLD."Status"='Inspected' AND NEW."Status"='Posted' THEN
        FOR v_line IN SELECT * FROM "CustomerReturnLines"
            WHERE "CustomerReturnId"=NEW."Id" AND "CompanyId"=NEW."CompanyId"
        LOOP
            IF v_line."QuantityAccepted">0 AND v_line."Disposition" IN ('Restock','Quarantine','Rework') THEN
                SELECT COALESCE(SUM("Quantity"),0) INTO v_received FROM "InventoryMovements"
                 WHERE "CompanyId"=NEW."CompanyId" AND "CustomerReturnLineId"=v_line."Id"
                   AND "CustomerReturnId"=NEW."Id" AND "MovementType"=7;
                IF v_received<>v_line."QuantityAccepted" OR
                   v_line."CostOfSalesReversal"<>ROUND(v_line."QuantityAccepted"*v_line."UnitCost",6) THEN
                    RAISE EXCEPTION 'Return cannot be posted until every accepted stock quantity and its original-cost reversal are reconciled.';
                END IF;
            ELSIF EXISTS (SELECT 1 FROM "InventoryMovements" WHERE "CustomerReturnLineId"=v_line."Id") THEN
                RAISE EXCEPTION 'Scrapped or rejected return quantities cannot be received into available inventory.';
            END IF;
        END LOOP;
    END IF;
    RETURN NEW;
END;
$fn$;
CREATE TRIGGER "TR_CustomerReturns_PostedInventoryReconciled"
BEFORE UPDATE OF "Status" ON "CustomerReturns"
FOR EACH ROW EXECUTE FUNCTION fn_guard_customer_return_posted_inventory();

CREATE OR REPLACE FUNCTION fn_guard_customer_return_journal() RETURNS trigger
LANGUAGE plpgsql AS $fn$
DECLARE v_source_journal uuid; v_source_company uuid; v_cogs_account uuid; v_cogs_count integer;
        v_asset_account uuid; v_asset_count integer; v_debit numeric; v_credit numeric; v_amount numeric; v_journal_company uuid; v_journal_status integer;
BEGIN
    IF NEW."MovementType"=7 THEN
        IF NEW."JournalEntryId" IS NULL THEN RAISE EXCEPTION 'Customer-return inventory movements require a posted GL journal.'; END IF;
        SELECT src."JournalEntryId",src."CompanyId"
          INTO v_source_journal,v_source_company
          FROM "CustomerReturnLines" rl
          JOIN "InventoryMovements" src ON src."Id"=rl."SourceInventoryMovementId"
         WHERE rl."Id"=NEW."CustomerReturnLineId" AND rl."CompanyId"=NEW."CompanyId";
        IF v_source_journal IS NULL OR v_source_company IS DISTINCT FROM NEW."CompanyId" THEN
            RAISE EXCEPTION 'Customer-return journal must retain the original sale issue journal as its source.';
        END IF;
        SELECT "CompanyId","Status" INTO v_journal_company,v_journal_status
          FROM "JournalEntries" WHERE "Id"=NEW."JournalEntryId";
        IF v_journal_company IS DISTINCT FROM NEW."CompanyId" OR v_journal_status<>1 THEN
            RAISE EXCEPTION 'Customer-return inventory reversal must reference a posted same-company journal.';
        END IF;
        SELECT COUNT(*) INTO v_cogs_count FROM "JournalLines"
         WHERE "JournalEntryId"=v_source_journal AND "Debit">0;
        SELECT "GlAccountId" INTO v_cogs_account FROM "JournalLines"
         WHERE "JournalEntryId"=v_source_journal AND "Debit">0 LIMIT 1;
        IF v_cogs_count<>1 OR v_cogs_account IS NULL THEN
            RAISE EXCEPTION 'Original sale issue journal must identify exactly one COGS debit account.';
        END IF;
        SELECT COUNT(*) INTO v_asset_count FROM "JournalLines"
         WHERE "JournalEntryId"=v_source_journal AND "Credit">0;
        SELECT "GlAccountId" INTO v_asset_account FROM "JournalLines"
         WHERE "JournalEntryId"=v_source_journal AND "Credit">0 LIMIT 1;
        IF v_asset_count<>1 OR v_asset_account IS NULL THEN
            RAISE EXCEPTION 'Original sale issue journal must identify exactly one inventory asset credit account.';
        END IF;
        v_amount := ROUND(NEW."Quantity"*NEW."UnitCost",6);
        SELECT COALESCE(SUM("Debit"),0) INTO v_debit FROM "JournalLines"
         WHERE "JournalEntryId"=NEW."JournalEntryId" AND "GlAccountId"=v_asset_account;
        SELECT COALESCE(SUM("Credit"),0) INTO v_credit FROM "JournalLines"
         WHERE "JournalEntryId"=NEW."JournalEntryId" AND "GlAccountId"=v_cogs_account;
        IF v_debit<>v_amount OR v_credit<>v_amount THEN
            RAISE EXCEPTION 'Customer-return journal must debit inventory and credit the exact original COGS account for the original issue cost.';
        END IF;
    END IF;
    RETURN NEW;
END;
$fn$;
CREATE TRIGGER "TR_InventoryMovements_CustomerReturnJournal"
BEFORE INSERT OR UPDATE OF "JournalEntryId" ON "InventoryMovements"
FOR EACH ROW EXECUTE FUNCTION fn_guard_customer_return_journal();

CREATE OR REPLACE FUNCTION fn_guard_ar_credit_note_line_delete() RETURNS trigger
LANGUAGE plpgsql AS $fn$
DECLARE v_status text;
BEGIN
    SELECT "Status" INTO v_status FROM "ArCreditNotes" WHERE "Id"=OLD."ArCreditNoteId" AND "CompanyId"=OLD."CompanyId";
    IF v_status IS DISTINCT FROM 'Draft' THEN
        RAISE EXCEPTION 'Credit note lines cannot be deleted after approval.';
    END IF;
    RETURN OLD;
END;
$fn$;
CREATE TRIGGER "TR_ArCreditNoteLines_DeleteDraftOnly"
BEFORE DELETE ON "ArCreditNoteLines"
FOR EACH ROW EXECUTE FUNCTION fn_guard_ar_credit_note_line_delete();

CREATE OR REPLACE FUNCTION fn_guard_return_credit_note_posting() RETURNS trigger
LANGUAGE plpgsql AS $fn$
DECLARE v_lines numeric; v_amount numeric;
BEGIN
    IF NEW."CustomerReturnId" IS NOT NULL AND NEW."Status"='Posted' AND OLD."Status"<>'Posted' THEN
        IF EXISTS (SELECT 1 FROM "ArCreditNotes" n WHERE n."CompanyId"=NEW."CompanyId"
            AND n."ArInvoiceId"=NEW."ArInvoiceId" AND n."CustomerReturnId" IS NULL
            AND n."Status" NOT IN ('Cancelled','Rejected')) THEN
            RAISE EXCEPTION 'An aggregate credit note without line source evidence exists for this invoice; return-linked credit posting is blocked.';
        END IF;
        SELECT COALESCE(SUM("TotalAmount"),0) INTO v_lines FROM "ArCreditNoteLines"
         WHERE "ArCreditNoteId"=NEW."Id" AND "CompanyId"=NEW."CompanyId";
        IF v_lines<=0 OR v_lines<>NEW."Amount" THEN
            RAISE EXCEPTION 'A return-linked credit note must post with source lines that reconcile exactly to its header amount.';
        END IF;
        IF EXISTS (
            SELECT 1 FROM "ArCreditNoteLines" cl
            JOIN "CustomerReturnLines" rl ON rl."Id"=cl."CustomerReturnLineId"
            WHERE cl."ArCreditNoteId"=NEW."Id" AND rl."CustomerReturnId"<>NEW."CustomerReturnId"
        ) THEN RAISE EXCEPTION 'Credit note lines must all belong to the linked customer return.'; END IF;
    END IF;
    RETURN NEW;
END;
$fn$;
CREATE TRIGGER "TR_ArCreditNotes_ReturnPosting"
BEFORE UPDATE OF "Status","Amount","CustomerReturnId" ON "ArCreditNotes"
FOR EACH ROW EXECUTE FUNCTION fn_guard_return_credit_note_posting();
""");
    }

    protected override void Down(MigrationBuilder m)
    {
        m.Sql("""
DROP TRIGGER IF EXISTS "TR_InventoryMovements_CustomerReturnJournal" ON "InventoryMovements";
DROP TRIGGER IF EXISTS "TR_CustomerReturns_PostedInventoryReconciled" ON "CustomerReturns";
DROP TRIGGER IF EXISTS "TR_InventoryMovements_CustomerReturnSource" ON "InventoryMovements";
DROP TRIGGER IF EXISTS "TR_ArCreditNoteLines_DeleteDraftOnly" ON "ArCreditNoteLines";
DROP TRIGGER IF EXISTS "TR_ArCreditNotes_ReturnPosting" ON "ArCreditNotes";
DROP TRIGGER IF EXISTS "TR_ArInvoiceLines_SalesOrderSource" ON "ArInvoiceLines";
DROP TRIGGER IF EXISTS "TR_CustomerReturnLines_ImmutableAfterInspection" ON "CustomerReturnLines";
DROP TRIGGER IF EXISTS "TR_CustomerReturns_Immutable" ON "CustomerReturns";
DROP TRIGGER IF EXISTS "TR_ArCreditNoteLines_SourceQuantity" ON "ArCreditNoteLines";
DROP TRIGGER IF EXISTS "TR_CustomerReturnLines_Company" ON "CustomerReturnLines";
DROP TRIGGER IF EXISTS "TR_CustomerReturnLines_SourceQuantity" ON "CustomerReturnLines";
DROP TRIGGER IF EXISTS "TR_CustomerReturns_Source" ON "CustomerReturns";
DROP FUNCTION IF EXISTS fn_guard_customer_return_journal();
DROP FUNCTION IF EXISTS fn_guard_customer_return_posted_inventory();
DROP FUNCTION IF EXISTS fn_guard_customer_return_inventory_movement();
DROP FUNCTION IF EXISTS fn_guard_ar_credit_note_line_delete();
DROP FUNCTION IF EXISTS fn_guard_return_credit_note_posting();
DROP FUNCTION IF EXISTS fn_guard_ar_invoice_sales_order_line();
DROP FUNCTION IF EXISTS fn_guard_customer_return_line_edit();
DROP FUNCTION IF EXISTS fn_guard_posted_customer_return();
DROP FUNCTION IF EXISTS fn_guard_ar_credit_note_return_line();
DROP FUNCTION IF EXISTS fn_guard_customer_return_line_company();
DROP FUNCTION IF EXISTS fn_guard_customer_return_line_source();
DROP FUNCTION IF EXISTS fn_guard_customer_return_header();
""");
        m.DropForeignKey("FK_InventoryMovements_CustomerReturnLines_CustomerReturnLineId", "InventoryMovements");
        m.DropForeignKey("FK_ArInvoiceLines_SalesOrderLines_SalesOrderLineId", "ArInvoiceLines");
        m.DropForeignKey("FK_CustomerReturnLines_Warehouses_WarehouseId", "CustomerReturnLines");
        m.DropForeignKey("FK_CustomerReturnLines_InventoryMovements_SourceInventoryMovementId", "CustomerReturnLines");
        m.DropForeignKey("FK_InventoryMovements_CustomerReturns_CustomerReturnId", "InventoryMovements");
        m.DropForeignKey("FK_ArCreditNotes_CustomerReturns_CustomerReturnId", "ArCreditNotes");
        m.DropTable("ArCreditNoteLines");
        m.DropTable("CustomerReturnLines");
        m.DropTable("CustomerReturns");
        m.DropIndex("IX_InventoryMovements_CustomerReturnLineId", "InventoryMovements");
        m.DropIndex("IX_InventoryMovements_CustomerReturnId", "InventoryMovements");
        m.DropIndex("IX_ArCreditNotes_CustomerReturnId", "ArCreditNotes");
        m.DropIndex("IX_ArInvoiceLines_ArInvoiceId_SalesOrderLineId", "ArInvoiceLines");
        m.DropIndex("IX_ArInvoiceLines_SalesOrderLineId", "ArInvoiceLines");
        m.DropColumn("SalesOrderLineId", "ArInvoiceLines");
        m.DropColumn("CustomerReturnLineId", "InventoryMovements");
        m.DropColumn("CustomerReturnId", "InventoryMovements");
        m.DropColumn("CustomerReturnId", "ArCreditNotes");
    }
}
