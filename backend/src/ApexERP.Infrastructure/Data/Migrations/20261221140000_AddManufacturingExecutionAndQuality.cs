using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261221140000_AddManufacturingExecutionAndQuality")]
public sealed class AddManufacturingExecutionAndQuality : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<bool>(name: "RequiresRouting", table: "WorkOrders", type: "boolean", nullable: false, defaultValue: false);
        migrationBuilder.AddColumn<decimal>(name: "TotalReworkCost", table: "WorkOrders", type: "numeric(20,6)", nullable: false, defaultValue: 0m);
        migrationBuilder.AddColumn<decimal>(name: "TotalScrapCost", table: "WorkOrders", type: "numeric(20,6)", nullable: false, defaultValue: 0m);
        migrationBuilder.AddColumn<decimal>(name: "TotalScrapQuantity", table: "WorkOrders", type: "numeric(20,6)", nullable: false, defaultValue: 0m);
        migrationBuilder.AddColumn<decimal>(name: "StandardProductionCost", table: "WorkOrders", type: "numeric(20,6)", nullable: false, defaultValue: 0m);
        migrationBuilder.AddColumn<decimal>(name: "ProductionVariance", table: "WorkOrders", type: "numeric(20,6)", nullable: false, defaultValue: 0m);

        migrationBuilder.CreateTable(
            name: "ManufacturingWorkCentres",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                Code = table.Column<string>(type: "text", nullable: false),
                Name = table.Column<string>(type: "text", nullable: false),
                CapacityHoursPerDay = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                LabourRatePerHour = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                OverheadRatePerHour = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                CostCentreId = table.Column<Guid>(type: "uuid", nullable: true),
                IsActive = table.Column<bool>(type: "boolean", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table => table.PrimaryKey("PK_ManufacturingWorkCentres", x => x.Id));

        migrationBuilder.CreateTable(
            name: "WorkOrderRoutingOperations",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                WorkOrderId = table.Column<Guid>(type: "uuid", nullable: false),
                Sequence = table.Column<int>(type: "integer", nullable: false),
                WorkCentreId = table.Column<Guid>(type: "uuid", nullable: false),
                OperationName = table.Column<string>(type: "text", nullable: false),
                PlannedSetupHours = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                PlannedRunHours = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                ActualHours = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                ScheduledStart = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                ScheduledEnd = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                ActualStart = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                ActualEnd = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                OperatorId = table.Column<Guid>(type: "uuid", nullable: true),
                CompletedBy = table.Column<Guid>(type: "uuid", nullable: true),
                Status = table.Column<string>(type: "text", nullable: false),
                LabourCost = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                OverheadCost = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table => table.PrimaryKey("PK_WorkOrderRoutingOperations", x => x.Id));

        migrationBuilder.CreateTable(
            name: "ManufacturingInspections",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                WorkOrderId = table.Column<Guid>(type: "uuid", nullable: false),
                OperationId = table.Column<Guid>(type: "uuid", nullable: true),
                InspectionType = table.Column<string>(type: "text", nullable: false),
                InspectedQuantity = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                AcceptedQuantity = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                RejectedQuantity = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                ReworkQuantity = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                InspectionDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                InspectorId = table.Column<Guid>(type: "uuid", nullable: false),
                Result = table.Column<string>(type: "text", nullable: false),
                EvidenceReference = table.Column<string>(type: "text", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table => table.PrimaryKey("PK_ManufacturingInspections", x => x.Id));

        migrationBuilder.CreateTable(
            name: "ManufacturingScrapRecords",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                WorkOrderId = table.Column<Guid>(type: "uuid", nullable: false),
                OperationId = table.Column<Guid>(type: "uuid", nullable: true),
                Quantity = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                UnitCost = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                ScrapCost = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                ReasonCode = table.Column<string>(type: "text", nullable: false),
                Status = table.Column<string>(type: "text", nullable: false),
                PreparedBy = table.Column<Guid>(type: "uuid", nullable: false),
                ApprovedBy = table.Column<Guid>(type: "uuid", nullable: true),
                PostedBy = table.Column<Guid>(type: "uuid", nullable: true),
                PostedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                JournalEntryId = table.Column<Guid>(type: "uuid", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table => table.PrimaryKey("PK_ManufacturingScrapRecords", x => x.Id));

        migrationBuilder.CreateTable(
            name: "ManufacturingReworkRecords",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                WorkOrderId = table.Column<Guid>(type: "uuid", nullable: false),
                OperationId = table.Column<Guid>(type: "uuid", nullable: false),
                Quantity = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                ReworkCost = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                Reason = table.Column<string>(type: "text", nullable: false),
                Status = table.Column<string>(type: "text", nullable: false),
                PreparedBy = table.Column<Guid>(type: "uuid", nullable: false),
                ApprovedBy = table.Column<Guid>(type: "uuid", nullable: true),
                PostedBy = table.Column<Guid>(type: "uuid", nullable: true),
                PostedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                JournalEntryId = table.Column<Guid>(type: "uuid", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table => table.PrimaryKey("PK_ManufacturingReworkRecords", x => x.Id));

        migrationBuilder.CreateTable(
            name: "ManufacturingVariances",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                WorkOrderId = table.Column<Guid>(type: "uuid", nullable: false),
                StandardMaterialCost = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                ActualMaterialCost = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                StandardLabourCost = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                ActualLabourCost = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                StandardOverheadCost = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                ActualOverheadCost = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                ScrapCost = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                ReworkCost = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                TotalVariance = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                JournalEntryId = table.Column<Guid>(type: "uuid", nullable: true),
                PostedBy = table.Column<Guid>(type: "uuid", nullable: true),
                Status = table.Column<string>(type: "text", nullable: false),
                PostedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table => table.PrimaryKey("PK_ManufacturingVariances", x => x.Id));

        migrationBuilder.CreateIndex(name: "IX_ManufacturingWorkCentres_CompanyId_Code",
            table: "ManufacturingWorkCentres", columns: new[] { "CompanyId", "Code" }, unique: true);
        migrationBuilder.CreateIndex(name: "IX_WorkOrderRoutingOperations_CompanyId_WorkOrderId_Sequence",
            table: "WorkOrderRoutingOperations", columns: new[] { "CompanyId", "WorkOrderId", "Sequence" }, unique: true);
        migrationBuilder.CreateIndex(name: "IX_ManufacturingInspections_CompanyId_WorkOrderId_InspectionType_InspectionDate",
            table: "ManufacturingInspections", columns: new[] { "CompanyId", "WorkOrderId", "InspectionType", "InspectionDate" });
        migrationBuilder.CreateIndex(name: "IX_ManufacturingScrapRecords_CompanyId_WorkOrderId_Status",
            table: "ManufacturingScrapRecords", columns: new[] { "CompanyId", "WorkOrderId", "Status" });
        migrationBuilder.CreateIndex(name: "IX_ManufacturingReworkRecords_CompanyId_WorkOrderId_Status",
            table: "ManufacturingReworkRecords", columns: new[] { "CompanyId", "WorkOrderId", "Status" });
        migrationBuilder.CreateIndex(name: "IX_ManufacturingVariances_CompanyId_WorkOrderId",
            table: "ManufacturingVariances", columns: new[] { "CompanyId", "WorkOrderId" }, unique: true);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(name: "ManufacturingVariances");
        migrationBuilder.DropTable(name: "ManufacturingReworkRecords");
        migrationBuilder.DropTable(name: "ManufacturingScrapRecords");
        migrationBuilder.DropTable(name: "ManufacturingInspections");
        migrationBuilder.DropTable(name: "WorkOrderRoutingOperations");
        migrationBuilder.DropTable(name: "ManufacturingWorkCentres");
        migrationBuilder.DropColumn(name: "RequiresRouting", table: "WorkOrders");
        migrationBuilder.DropColumn(name: "TotalReworkCost", table: "WorkOrders");
        migrationBuilder.DropColumn(name: "TotalScrapCost", table: "WorkOrders");
        migrationBuilder.DropColumn(name: "TotalScrapQuantity", table: "WorkOrders");
        migrationBuilder.DropColumn(name: "StandardProductionCost", table: "WorkOrders");
        migrationBuilder.DropColumn(name: "ProductionVariance", table: "WorkOrders");
    }
}