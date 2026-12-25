using System;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261224150000_AddSalesQuoteLifecycle")]
public sealed class AddSalesQuoteLifecycle : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "SalesQuotes",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                QuoteNo = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                CustomerId = table.Column<Guid>(type: "uuid", nullable: false),
                QuoteDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                ValidUntil = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CurrentVersion = table.Column<int>(type: "integer", nullable: false),
                Status = table.Column<string>(type: "character varying(24)", maxLength: 24, nullable: false),
                VersionsJson = table.Column<string>(type: "jsonb", nullable: false),
                ConvertedSalesOrderId = table.Column<Guid>(type: "uuid", nullable: true),
                SubmittedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                ApprovedBy = table.Column<Guid>(type: "uuid", nullable: true),
                ApprovedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                DecisionReason = table.Column<string>(type: "text", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_SalesQuotes", x => x.Id);
                table.CheckConstraint("CK_SalesQuotes_Version", "\"CurrentVersion\" >= 1");
                table.CheckConstraint("CK_SalesQuotes_Validity", "\"ValidUntil\" >= \"QuoteDate\"");
                table.CheckConstraint("CK_SalesQuotes_VersionsJson", "jsonb_typeof(\"VersionsJson\") = 'array' AND jsonb_array_length(\"VersionsJson\") = \"CurrentVersion\"");
                table.ForeignKey("FK_SalesQuotes_Customers_CustomerId", x => x.CustomerId, "Customers", "Id", onDelete: ReferentialAction.Restrict);
                table.ForeignKey("FK_SalesQuotes_SalesOrders_ConvertedSalesOrderId", x => x.ConvertedSalesOrderId, "SalesOrders", "Id", onDelete: ReferentialAction.Restrict);
            });

        migrationBuilder.CreateIndex("IX_SalesQuotes_CompanyId_QuoteNo", "SalesQuotes", new[] { "CompanyId", "QuoteNo" }, unique: true);
        migrationBuilder.CreateIndex("IX_SalesQuotes_CompanyId_CustomerId_Status", "SalesQuotes", new[] { "CompanyId", "CustomerId", "Status" });
        migrationBuilder.CreateIndex("IX_SalesQuotes_CustomerId", "SalesQuotes", "CustomerId");
        migrationBuilder.CreateIndex("IX_SalesQuotes_ConvertedSalesOrderId", "SalesQuotes", "ConvertedSalesOrderId");

        migrationBuilder.Sql("""
            DO $apex$
            BEGIN
                IF to_regprocedure('public.apex_rls_allowed(uuid)') IS NOT NULL THEN
                    ALTER TABLE "SalesQuotes" ENABLE ROW LEVEL SECURITY;
                    ALTER TABLE "SalesQuotes" FORCE ROW LEVEL SECURITY;
                    CREATE POLICY apex_tenant_isolation ON "SalesQuotes"
                        USING (public.apex_rls_bypass_allowed() OR public.apex_rls_allowed("CompanyId"))
                        WITH CHECK (public.apex_rls_allowed("CompanyId"));
                END IF;
            END $apex$;

            CREATE OR REPLACE FUNCTION fn_guard_sales_quote_company()
            RETURNS trigger LANGUAGE plpgsql AS $function$
            DECLARE v_company uuid;
            BEGIN
                SELECT "CompanyId" INTO v_company FROM "Customers" WHERE "Id" = NEW."CustomerId";
                IF NOT FOUND OR v_company IS DISTINCT FROM NEW."CompanyId" THEN
                    RAISE EXCEPTION 'Sales quote customer must belong to the same company.';
                END IF;
                IF NEW."ConvertedSalesOrderId" IS NOT NULL THEN
                    SELECT "CompanyId" INTO v_company FROM "SalesOrders" WHERE "Id" = NEW."ConvertedSalesOrderId";
                    IF NOT FOUND OR v_company IS DISTINCT FROM NEW."CompanyId" THEN
                        RAISE EXCEPTION 'Converted sales order must belong to the same company.';
                    END IF;
                END IF;
                RETURN NEW;
            END;
            $function$;
            CREATE TRIGGER TR_SalesQuotes_Company
                BEFORE INSERT OR UPDATE OF "CompanyId", "CustomerId", "ConvertedSalesOrderId"
                ON "SalesQuotes" FOR EACH ROW EXECUTE FUNCTION fn_guard_sales_quote_company();
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            DROP TRIGGER IF EXISTS TR_SalesQuotes_Company ON "SalesQuotes";
            DROP FUNCTION IF EXISTS fn_guard_sales_quote_company();
            DROP POLICY IF EXISTS apex_tenant_isolation ON "SalesQuotes";
            ALTER TABLE IF EXISTS "SalesQuotes" NO FORCE ROW LEVEL SECURITY;
            ALTER TABLE IF EXISTS "SalesQuotes" DISABLE ROW LEVEL SECURITY;
            """);
        migrationBuilder.DropTable(name: "SalesQuotes");
    }
}
