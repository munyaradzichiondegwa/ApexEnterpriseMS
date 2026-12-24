using System;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261224160000_HardenSalesQuoteLifecycle")]
public sealed class HardenSalesQuoteLifecycle : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddCheckConstraint("CK_SalesQuotes_Status", "SalesQuotes", "\\"Status\\" IN ('Draft', 'PendingApproval', 'Approved', 'Rejected', 'Converted')");
        migrationBuilder.AddCheckConstraint("CK_SalesQuotes_Conversion", "SalesQuotes", "(\\"Status\\" = 'Converted') = (\\"ConvertedSalesOrderId\\" IS NOT NULL)");
        migrationBuilder.AddCheckConstraint("CK_SalesQuotes_Approval", "SalesQuotes", "(\\"Status\\" IN ('Approved', 'Converted') AND \\"ApprovedBy\\" IS NOT NULL AND \\"ApprovedAt\\" IS NOT NULL) OR (\\"Status\\" NOT IN ('Approved', 'Converted') AND \\"ApprovedBy\\" IS NULL AND \\"ApprovedAt\\" IS NULL)");
        migrationBuilder.AddCheckConstraint("CK_SalesQuotes_Submission", "SalesQuotes", "(\\"Status\\" = 'Draft' AND \\"SubmittedAt\\" IS NULL) OR (\\"Status\\" <> 'Draft' AND \\"SubmittedAt\\" IS NOT NULL)");
        migrationBuilder.AddCheckConstraint("CK_SalesQuotes_IndependentApproval", "SalesQuotes", "\\"ApprovedBy\\" IS NULL OR \\"CreatedBy\\" IS NULL OR \\"ApprovedBy\\" <> \\"CreatedBy\\"");
        migrationBuilder.AddCheckConstraint("CK_SalesQuotes_RejectionReason", "SalesQuotes", "\\"Status\\" <> 'Rejected' OR length(trim(coalesce(\\"DecisionReason\\", ''))) > 0");

        migrationBuilder.Sql("""
            CREATE OR REPLACE FUNCTION fn_guard_sales_quote_versions()
            RETURNS trigger LANGUAGE plpgsql AS $function$
            DECLARE v_index integer;
            BEGIN
                IF TG_OP = 'DELETE' THEN
                    RAISE EXCEPTION 'Sales quotes cannot be deleted; preserve the commercial audit trail.';
                END IF;
                IF OLD."CurrentVersion" <> jsonb_array_length(OLD."VersionsJson") OR
                   NEW."CurrentVersion" <> jsonb_array_length(NEW."VersionsJson") OR
                   NEW."CurrentVersion" < OLD."CurrentVersion" OR
                   NEW."CurrentVersion" > OLD."CurrentVersion" + 1 THEN
                    RAISE EXCEPTION 'Sales quote versions must be appended one at a time.';
                END IF;
                IF OLD."CurrentVersion" > 0 THEN
                    FOR v_index IN 0..OLD."CurrentVersion" - 1 LOOP
                        IF NEW."VersionsJson" -> v_index IS DISTINCT FROM OLD."VersionsJson" -> v_index THEN
                            RAISE EXCEPTION 'Existing sales quote version snapshots are immutable.';
                        END IF;
                    END LOOP;
                END IF;
                RETURN NEW;
            END;
            $function$;
            CREATE TRIGGER TR_SalesQuotes_Versions
                BEFORE UPDATE OF "CurrentVersion", "VersionsJson" OR DELETE
                ON "SalesQuotes" FOR EACH ROW EXECUTE FUNCTION fn_guard_sales_quote_versions();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER IF EXISTS TR_SalesQuotes_Versions ON "SalesQuotes";
            DROP FUNCTION IF EXISTS fn_guard_sales_quote_versions();
            """);
        migrationBuilder.DropCheckConstraint("CK_SalesQuotes_RejectionReason", "SalesQuotes");
        migrationBuilder.DropCheckConstraint("CK_SalesQuotes_IndependentApproval", "SalesQuotes");
        migrationBuilder.DropCheckConstraint("CK_SalesQuotes_Submission", "SalesQuotes");
        migrationBuilder.DropCheckConstraint("CK_SalesQuotes_Approval", "SalesQuotes");
        migrationBuilder.DropCheckConstraint("CK_SalesQuotes_Conversion", "SalesQuotes");
        migrationBuilder.DropCheckConstraint("CK_SalesQuotes_Status", "SalesQuotes");
    }
}
