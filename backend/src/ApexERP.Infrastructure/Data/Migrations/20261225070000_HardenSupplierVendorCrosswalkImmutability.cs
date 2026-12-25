using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261225070000_HardenSupplierVendorCrosswalkImmutability")]
public sealed class HardenSupplierVendorCrosswalkImmutability : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // Migration 20261225060000 creates this index on clean installs. Older databases
        // may already have that migration recorded without the FK index, so reconcile it
        // idempotently here rather than creating a duplicate during a clean migration chain.
        migrationBuilder.Sql("""
            CREATE INDEX IF NOT EXISTS "IX_Suppliers_ProcurementVendorId"
            ON "Suppliers" ("ProcurementVendorId");
            """);

        migrationBuilder.Sql("""
            CREATE OR REPLACE FUNCTION fn_guard_supplier_procurement_vendor_link()
            RETURNS trigger LANGUAGE plpgsql AS $function$
            DECLARE
                v_vendor_company uuid;
            BEGIN
                -- Check an established link before handling NEW=NULL. Otherwise a caller
                -- could clear the vendor and all evidence together and bypass immutability.
                IF TG_OP = 'UPDATE' AND OLD."ProcurementVendorId" IS NOT NULL AND (
                    NEW."ProcurementVendorId" IS DISTINCT FROM OLD."ProcurementVendorId"
                    OR NEW."ProcurementVendorLinkedAtUtc" IS DISTINCT FROM OLD."ProcurementVendorLinkedAtUtc"
                    OR NEW."ProcurementVendorLinkedBy" IS DISTINCT FROM OLD."ProcurementVendorLinkedBy"
                    OR NEW."ProcurementVendorLinkReason" IS DISTINCT FROM OLD."ProcurementVendorLinkReason"
                    OR NEW."ProcurementVendorLinkEvidenceReference" IS DISTINCT FROM OLD."ProcurementVendorLinkEvidenceReference"
                ) THEN
                    RAISE EXCEPTION 'An established supplier procurement vendor crosswalk is immutable.';
                END IF;

                IF NEW."ProcurementVendorId" IS NULL THEN
                    IF NEW."ProcurementVendorLinkedAtUtc" IS NOT NULL
                       OR NEW."ProcurementVendorLinkedBy" IS NOT NULL
                       OR NEW."ProcurementVendorLinkReason" IS NOT NULL
                       OR NEW."ProcurementVendorLinkEvidenceReference" IS NOT NULL THEN
                        RAISE EXCEPTION 'Supplier procurement vendor link evidence cannot exist without a vendor link.';
                    END IF;
                    RETURN NEW;
                END IF;

                SELECT "CompanyId" INTO v_vendor_company
                FROM "Vendors" WHERE "Id" = NEW."ProcurementVendorId";

                IF NOT FOUND OR v_vendor_company IS DISTINCT FROM NEW."CompanyId" THEN
                    RAISE EXCEPTION 'The procurement vendor link must reference a vendor in the same company.';
                END IF;

                IF NEW."ProcurementVendorLinkedAtUtc" IS NULL
                   OR NEW."ProcurementVendorLinkedBy" IS NULL
                   OR length(btrim(COALESCE(NEW."ProcurementVendorLinkReason", ''))) < 20
                   OR length(btrim(COALESCE(NEW."ProcurementVendorLinkEvidenceReference", ''))) < 3 THEN
                    RAISE EXCEPTION 'A supplier procurement vendor link requires an actor, timestamp, reason and evidence reference.';
                END IF;

                RETURN NEW;
            END;
            $function$;
            """);

        // The original crosswalk migration created the guard function but omitted
        // the trigger binding. Attach it here so the database actually enforces
        // the immutability function on every supplier update.
        migrationBuilder.Sql("""
            DROP TRIGGER IF EXISTS "TR_Suppliers_ProcurementVendorLink" ON "Suppliers";
            CREATE TRIGGER "TR_Suppliers_ProcurementVendorLink"
            BEFORE INSERT OR UPDATE ON "Suppliers"
            FOR EACH ROW EXECUTE FUNCTION fn_guard_supplier_procurement_vendor_link();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER IF EXISTS "TR_Suppliers_ProcurementVendorLink" ON "Suppliers";
            """);

        migrationBuilder.Sql("""
            CREATE OR REPLACE FUNCTION fn_guard_supplier_procurement_vendor_link()
            RETURNS trigger LANGUAGE plpgsql AS $function$
            DECLARE
                v_vendor_company uuid;
            BEGIN
                -- Check an established link before handling NEW=NULL. Otherwise a caller
                -- could clear the vendor and all evidence together and bypass immutability.
                IF TG_OP = 'UPDATE' AND OLD."ProcurementVendorId" IS NOT NULL AND (
                    NEW."ProcurementVendorId" IS DISTINCT FROM OLD."ProcurementVendorId"
                    OR NEW."ProcurementVendorLinkedAtUtc" IS DISTINCT FROM OLD."ProcurementVendorLinkedAtUtc"
                    OR NEW."ProcurementVendorLinkedBy" IS DISTINCT FROM OLD."ProcurementVendorLinkedBy"
                    OR NEW."ProcurementVendorLinkReason" IS DISTINCT FROM OLD."ProcurementVendorLinkReason"
                    OR NEW."ProcurementVendorLinkEvidenceReference" IS DISTINCT FROM OLD."ProcurementVendorLinkEvidenceReference"
                ) THEN
                    RAISE EXCEPTION 'An established supplier procurement vendor crosswalk is immutable.';
                END IF;

                IF NEW."ProcurementVendorId" IS NULL THEN
                    IF NEW."ProcurementVendorLinkedAtUtc" IS NOT NULL
                       OR NEW."ProcurementVendorLinkedBy" IS NOT NULL
                       OR NEW."ProcurementVendorLinkReason" IS NOT NULL
                       OR NEW."ProcurementVendorLinkEvidenceReference" IS NOT NULL THEN
                        RAISE EXCEPTION 'Supplier procurement vendor link evidence cannot exist without a vendor link.';
                    END IF;
                    RETURN NEW;
                END IF;

                SELECT "CompanyId" INTO v_vendor_company
                FROM "Vendors" WHERE "Id" = NEW."ProcurementVendorId";

                IF NOT FOUND OR v_vendor_company IS DISTINCT FROM NEW."CompanyId" THEN
                    RAISE EXCEPTION 'The procurement vendor link must reference a vendor in the same company.';
                END IF;

                IF NEW."ProcurementVendorLinkedAtUtc" IS NULL
                   OR NEW."ProcurementVendorLinkedBy" IS NULL
                   OR length(btrim(COALESCE(NEW."ProcurementVendorLinkReason", ''))) < 20
                   OR length(btrim(COALESCE(NEW."ProcurementVendorLinkEvidenceReference", ''))) < 3 THEN
                    RAISE EXCEPTION 'A supplier procurement vendor link requires an actor, timestamp, reason and evidence reference.';
                END IF;

                RETURN NEW;
            END;
            $function$;

            """);
    }
}