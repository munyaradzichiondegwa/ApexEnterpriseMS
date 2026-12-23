using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261223290000_AddRoutingOperationOutputQuantity")]
public sealed class AddRoutingOperationOutputQuantity : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<decimal>(
            name: "ActualOutputQuantity",
            table: "WorkOrderRoutingOperations",
            type: "numeric(20,6)",
            nullable: false,
            defaultValue: 0m);

        // Historical completed operations did not persist output quantities. The released
        // work-order quantity is the only source-backed historical quantity available; all
        // new completions must record and reconcile their measured output explicitly.
        migrationBuilder.Sql("""
            UPDATE "WorkOrderRoutingOperations" AS operation
            SET "ActualOutputQuantity" = work_order."QtyToProduce"
            FROM "WorkOrders" AS work_order
            WHERE work_order."Id" = operation."WorkOrderId"
              AND work_order."CompanyId" = operation."CompanyId"
              AND operation."Status" = 'Completed';
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "ActualOutputQuantity",
            table: "WorkOrderRoutingOperations");
    }
}
