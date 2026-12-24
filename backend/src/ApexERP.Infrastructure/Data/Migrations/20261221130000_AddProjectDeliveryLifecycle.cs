using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ApexERP.Infrastructure.Data.Migrations;

[DbContext(typeof(ApexErpDbContext))]
[Migration("20261221130000_AddProjectDeliveryLifecycle")]
public sealed class AddProjectDeliveryLifecycle : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<Guid>(name: "ProjectId", table: "ArInvoiceLines", type: "uuid", nullable: true);
        migrationBuilder.CreateTable(
            name: "ProjectResourcePlans",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                ResourceType = table.Column<string>(type: "text", nullable: false),
                ResourceName = table.Column<string>(type: "text", nullable: false),
                EmployeeId = table.Column<Guid>(type: "uuid", nullable: true),
                InventoryItemId = table.Column<Guid>(type: "uuid", nullable: true),
                VendorId = table.Column<Guid>(type: "uuid", nullable: true),
                WarehouseId = table.Column<Guid>(type: "uuid", nullable: true),
                UnitOfMeasure = table.Column<string>(type: "text", nullable: false),
                PlannedQuantity = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                PlannedUnitCost = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                ActualQuantity = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                ActualCost = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                StartDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                EndDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                Status = table.Column<string>(type: "text", nullable: false),
                PreparedBy = table.Column<Guid>(type: "uuid", nullable: false),
                ApprovedBy = table.Column<Guid>(type: "uuid", nullable: true),
                ApprovedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CompletedBy = table.Column<Guid>(type: "uuid", nullable: true),
                CompletedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                Notes = table.Column<string>(type: "text", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table => table.PrimaryKey("PK_ProjectResourcePlans", x => x.Id));

        migrationBuilder.CreateTable(
            name: "ProjectMilestones",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                MilestoneNumber = table.Column<string>(type: "text", nullable: false),
                Name = table.Column<string>(type: "text", nullable: false),
                Description = table.Column<string>(type: "text", nullable: true),
                DueDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                Amount = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                Currency = table.Column<string>(type: "text", nullable: false),
                ExchangeRate = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                RevenueAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                ArControlAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                VatControlAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                VatOutputAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                TaxCodeId = table.Column<Guid>(type: "uuid", nullable: true),
                Status = table.Column<string>(type: "text", nullable: false),
                PreparedBy = table.Column<Guid>(type: "uuid", nullable: false),
                ApprovedBy = table.Column<Guid>(type: "uuid", nullable: true),
                ApprovedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                InvoiceId = table.Column<Guid>(type: "uuid", nullable: true),
                BilledBy = table.Column<Guid>(type: "uuid", nullable: true),
                BilledAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table => table.PrimaryKey("PK_ProjectMilestones", x => x.Id));

        migrationBuilder.CreateTable(
            name: "ProjectCostJournals",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                JournalEntryId = table.Column<Guid>(type: "uuid", nullable: true),
                DebitAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                CreditAccountId = table.Column<Guid>(type: "uuid", nullable: false),
                SourceType = table.Column<string>(type: "text", nullable: false),
                SourceId = table.Column<Guid>(type: "uuid", nullable: false),
                CostDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                Amount = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                Status = table.Column<string>(type: "text", nullable: false),
                PreparedBy = table.Column<Guid>(type: "uuid", nullable: false),
                PostedBy = table.Column<Guid>(type: "uuid", nullable: true),
                PostedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table => table.PrimaryKey("PK_ProjectCostJournals", x => x.Id));

        migrationBuilder.CreateTable(
            name: "ProjectCloseouts",
            columns: table => new
            {
                Id = table.Column<Guid>(type: "uuid", nullable: false),
                CompanyId = table.Column<Guid>(type: "uuid", nullable: false),
                ProjectId = table.Column<Guid>(type: "uuid", nullable: false),
                Status = table.Column<string>(type: "text", nullable: false),
                PreparedBy = table.Column<Guid>(type: "uuid", nullable: false),
                PreparedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                ApprovedBy = table.Column<Guid>(type: "uuid", nullable: true),
                ApprovedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                ClosedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                OpenTaskCount = table.Column<int>(type: "integer", nullable: false),
                UnapprovedTimesheetCount = table.Column<int>(type: "integer", nullable: false),
                OpenResourcePlanCount = table.Column<int>(type: "integer", nullable: false),
                UnbilledMilestoneCount = table.Column<int>(type: "integer", nullable: false),
                UnreconciledCostCount = table.Column<int>(type: "integer", nullable: false),
                TotalActualCost = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                TotalBilled = table.Column<decimal>(type: "numeric(20,6)", nullable: false),
                EvidenceJson = table.Column<string>(type: "text", nullable: false),
                Notes = table.Column<string>(type: "text", nullable: true),
                CreatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                CreatedBy = table.Column<Guid>(type: "uuid", nullable: true),
                UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                UpdatedBy = table.Column<Guid>(type: "uuid", nullable: true)
            },
            constraints: table => table.PrimaryKey("PK_ProjectCloseouts", x => x.Id));

        migrationBuilder.CreateIndex(name: "IX_ProjectCostJournals_CompanyId_SourceType_SourceId",
            table: "ProjectCostJournals", columns: new[] { "CompanyId", "SourceType", "SourceId" }, unique: true);
        migrationBuilder.CreateIndex(name: "IX_ProjectResourcePlans_CompanyId_ProjectId_Status",
            table: "ProjectResourcePlans", columns: new[] { "CompanyId", "ProjectId", "Status" });
        migrationBuilder.CreateIndex(name: "IX_ProjectMilestones_CompanyId_ProjectId_MilestoneNumber",
            table: "ProjectMilestones", columns: new[] { "CompanyId", "ProjectId", "MilestoneNumber" }, unique: true);
        migrationBuilder.CreateIndex(name: "IX_ProjectCostJournals_CompanyId_JournalEntryId",
            table: "ProjectCostJournals", columns: new[] { "CompanyId", "JournalEntryId" }, unique: true);
        migrationBuilder.CreateIndex(name: "IX_ProjectCostJournals_CompanyId_ProjectId_CostDate",
            table: "ProjectCostJournals", columns: new[] { "CompanyId", "ProjectId", "CostDate" });
        migrationBuilder.CreateIndex(name: "IX_ProjectCloseouts_CompanyId_ProjectId_Status",
            table: "ProjectCloseouts", columns: new[] { "CompanyId", "ProjectId", "Status" });
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(name: "ProjectId", table: "ArInvoiceLines");
        migrationBuilder.DropTable(name: "ProjectCloseouts");
        migrationBuilder.DropTable(name: "ProjectCostJournals");
        migrationBuilder.DropTable(name: "ProjectMilestones");
        migrationBuilder.DropTable(name: "ProjectResourcePlans");
    }
}