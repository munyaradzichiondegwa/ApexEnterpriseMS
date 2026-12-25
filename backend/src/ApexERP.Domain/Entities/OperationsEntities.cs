using System;
using System.Collections.Generic;
using ApexERP.Domain.Common;

namespace ApexERP.Domain.Entities
{
    // ---------- Supply Chain & Procurement ----------

    public class Vendor : TenantEntity
    {
        public string Code { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string? Contact { get; set; }
        public string? Email { get; set; }
        public string? Phone { get; set; }
        public string? Address { get; set; }
        public string Currency { get; set; } = "USD";
        public string? BankDetailsJson { get; set; }
        public bool IsApproved { get; set; }
        public bool IsBlacklisted { get; set; }
        public string? BlacklistedReason { get; set; }
        public DateTime? TaxClearanceValidTo { get; set; }
        public DateTime? RegistrationValidTo { get; set; }
        public string? Category { get; set; }
    }

    public class PurchaseOrder : TenantEntity
    {
        public string PoNo { get; set; } = string.Empty;
        public Guid VendorId { get; set; }
        public DateTime IssueDate { get; set; }
        public DateTime? ExpectedDelivery { get; set; }
        public PurchaseOrderStatus Status { get; set; } = PurchaseOrderStatus.Draft;
        public decimal Total { get; set; }
        /// <summary>Immutable currency copied from the vendor at PO creation. Null identifies legacy POs whose denomination has not been reconciled.</summary>
        public string? Currency { get; set; }
        public Guid? ApprovedBy { get; set; }

        /// <summary>Public Sector (Module 16): fund centre this PO commits budget against.
        /// Required for public-sector entities; null for standard commercial procurement.</summary>
        public Guid? FundCentreId { get; set; }
        /// <summary>Project receiving the procurement commitment, receipt and linked AP invoice cost.</summary>
        public Guid? ProjectId { get; set; }
        /// <summary>Grants & NGO (Module 15): tags this procurement to a specific grant.</summary>
        public Guid? GrantId { get; set; }

        public ICollection<PurchaseOrderLine> Lines { get; set; } = new List<PurchaseOrderLine>();
    }

    public class PurchaseOrderLine : BaseEntity
    {
        public Guid PurchaseOrderId { get; set; }
        public Guid InventoryItemId { get; set; }
        public decimal QuantityOrdered { get; set; }
        public decimal QuantityReceived { get; set; }
        public decimal UnitCost { get; set; }
        public decimal LineTotal { get; set; }
    }

    public class GoodsReceipt : TenantEntity
    {
        public string GrnNo { get; set; } = string.Empty;
        public Guid PurchaseOrderId { get; set; }
        public DateTime ReceiptDate { get; set; }
        public Guid? WarehouseId { get; set; }
        public string? Notes { get; set; }

        public ICollection<GoodsReceiptLine> Lines { get; set; } = new List<GoodsReceiptLine>();
    }

    public class GoodsReceiptLine : BaseEntity
    {
        public Guid GoodsReceiptId { get; set; }
        public Guid PurchaseOrderLineId { get; set; }
        public Guid InventoryItemId { get; set; }
        public decimal QuantityReceived { get; set; }
        public decimal UnitCost { get; set; }
        public Guid? InventoryMovementId { get; set; }
        public string? LotNumber { get; set; }
        public string? SerialNumber { get; set; }
        public DateTime? ExpiryDate { get; set; }
    }

    // ---------- Supplier returns and GRN reversals ----------

    public class SupplierReturn : TenantEntity
    {
        public string ReturnNumber { get; set; } = string.Empty;
        public Guid GoodsReceiptId { get; set; }
        public Guid PurchaseOrderId { get; set; }
        public DateTime ReturnDate { get; set; }
        public string Reason { get; set; } = string.Empty;
        public string Status { get; set; } = "Draft";
        public bool IsFullGrnReversal { get; set; }
        public Guid PreparedBy { get; set; }
        public Guid? PostedBy { get; set; }
        public DateTime? PostedAt { get; set; }
        public Guid? CancelledBy { get; set; }
        public DateTime? CancelledAt { get; set; }
        public string? CancellationReason { get; set; }
        public ICollection<SupplierReturnLine> Lines { get; set; } = new List<SupplierReturnLine>();
    }

    public class SupplierReturnLine : TenantEntity
    {
        public Guid SupplierReturnId { get; set; }
        public Guid GoodsReceiptLineId { get; set; }
        public Guid InventoryItemId { get; set; }
        public decimal Quantity { get; set; }
        public decimal UnitCost { get; set; }
        public Guid? InventoryMovementId { get; set; }
        public Guid? JournalEntryId { get; set; }
        /// <summary>Separate GRNI-to-PPV journal for AVCO returns where carrying cost differs from receipt price.</summary>
        /// <summary>Exact posted AP invoice line being credited when returned goods were invoiced.</summary>
        public Guid? ApInvoiceLineId { get; set; }
        public Guid? PriceVarianceJournalEntryId { get; set; }
    }

    // ---------- CRM & Sales ----------

    public class CrmLead : TenantEntity
    {
        public string Name { get; set; } = string.Empty;
        public string? Email { get; set; }
        public string? Phone { get; set; }
        public string? CompanyName { get; set; }
        public string? Source { get; set; }
        public LeadStatus Status { get; set; } = LeadStatus.New;
        public Guid? AssignedTo { get; set; }
        public decimal ValueEstimate { get; set; }
        public string? Notes { get; set; }
    }

    /// <summary>Customer quotation aggregate with immutable, append-only version snapshots.</summary>
    public class SalesQuote : TenantEntity
    {
        public string QuoteNo { get; set; } = string.Empty;
        public Guid CustomerId { get; set; }
        public DateTime QuoteDate { get; set; }
        public DateTime ValidUntil { get; set; }
        public int CurrentVersion { get; set; } = 1;
        public string Status { get; set; } = "Draft";
        public string VersionsJson { get; set; } = "[]";
        public Guid? ConvertedSalesOrderId { get; set; }
        public DateTime? SubmittedAt { get; set; }
        public Guid? ApprovedBy { get; set; }
        public DateTime? ApprovedAt { get; set; }
        public string? DecisionReason { get; set; }
    }

    public class SalesOrder : TenantEntity
    {
        public string OrderNo { get; set; } = string.Empty;
        public Guid CustomerId { get; set; }
        public DateTime OrderDate { get; set; }
        /// <summary>Immutable transaction currency captured from the customer when the order is created; null only for legacy orders.</summary>
        public string? Currency { get; set; }
        public SalesOrderStatus Status { get; set; } = SalesOrderStatus.Draft;
        public decimal Total { get; set; }
        public Guid? ArInvoiceId { get; set; }

        public ICollection<SalesOrderLine> Lines { get; set; } = new List<SalesOrderLine>();
    }

    public class SalesOrderLine : BaseEntity
    {
        public Guid SalesOrderId { get; set; }
        public Guid InventoryItemId { get; set; }
        public decimal Quantity { get; set; }
        public decimal UnitPrice { get; set; }
        public decimal LineTotal { get; set; }
    }

    /// <summary>Dispatch document for a sales order. Posted notes are immutable source evidence for stock issues.</summary>
    public class DeliveryNote : TenantEntity
    {
        public string NoteNumber { get; set; } = string.Empty;
        public Guid SalesOrderId { get; set; }
        public DateTime DispatchDate { get; set; }
        public Guid? WarehouseId { get; set; }
        public string Status { get; set; } = "Draft";
        public string? Carrier { get; set; }
        public string? VehicleReference { get; set; }
        public string RecipientName { get; set; } = string.Empty;
        public string? SignedBy { get; set; }
        public DateTime? SignedAt { get; set; }
        public string? EvidenceReference { get; set; }
        public Guid? PostedBy { get; set; }
        public DateTime? PostedAt { get; set; }
        public ICollection<DeliveryNoteLine> Lines { get; set; } = new List<DeliveryNoteLine>();
    }

    public class DeliveryNoteLine : TenantEntity
    {
        public Guid DeliveryNoteId { get; set; }
        public Guid SalesOrderLineId { get; set; }
        public Guid InventoryItemId { get; set; }
        public decimal Quantity { get; set; }
        public Guid? InventoryMovementId { get; set; }
    }

    /// <summary>Customer return against posted dispatch evidence; financial credit and stock disposition are separate stages.</summary>
    public class CustomerReturn : TenantEntity
    {
        public string ReturnNumber { get; set; } = string.Empty;
        public Guid SalesOrderId { get; set; }
        public Guid DeliveryNoteId { get; set; }
        public Guid CustomerId { get; set; }
        public DateTime ReturnDate { get; set; }
        public string Reason { get; set; } = string.Empty;
        public string Status { get; set; } = "Draft";
        public Guid PreparedBy { get; set; }
        public Guid? ReceivedBy { get; set; }
        public DateTime? ReceivedAt { get; set; }
        public Guid? InspectedBy { get; set; }
        public DateTime? InspectedAt { get; set; }
        public Guid? PostedBy { get; set; }
        public DateTime? PostedAt { get; set; }
        public ICollection<CustomerReturnLine> Lines { get; set; } = new List<CustomerReturnLine>();
    }

    public class CustomerReturnLine : TenantEntity
    {
        public Guid CustomerReturnId { get; set; }
        public Guid DeliveryNoteLineId { get; set; }
        public Guid InventoryItemId { get; set; }
        public Guid SourceInventoryMovementId { get; set; }
        public Guid? WarehouseId { get; set; }
        public decimal QuantityReturned { get; set; }
        public decimal QuantityAccepted { get; set; }
        public decimal QuantityRejected { get; set; }
        public string InspectionStatus { get; set; } = "Pending";
        public string Disposition { get; set; } = "Quarantine";
        public string? InspectionNotes { get; set; }
        public Guid? InventoryLotBalanceId { get; set; }
        public Guid? InventoryMovementId { get; set; }
        public decimal UnitCost { get; set; }
        public decimal CostOfSalesReversal { get; set; }
        public Guid? ArInvoiceLineId { get; set; }
    }

    // ---------- Manufacturing & Production ----------

    public class BomHeader : TenantEntity
    {
        public Guid FinishedItemId { get; set; }
        public int Version { get; set; } = 1;
        public DateTime EffectiveDate { get; set; }
        public decimal StandardBatchQty { get; set; } = 1;
        public BomStatus Status { get; set; } = BomStatus.Draft;

        public ICollection<BomLine> Lines { get; set; } = new List<BomLine>();
    }

    public class BomLine : BaseEntity
    {
        public Guid BomHeaderId { get; set; }
        public Guid ComponentItemId { get; set; }
        public decimal QtyPerUnit { get; set; }
        public string UnitOfMeasure { get; set; } = "EA";
        public decimal ScrapFactor { get; set; } // e.g. 0.05 = 5% scrap allowance
        /// <summary>Frozen component standard cost per unit captured when the BOM is activated.</summary>
        public decimal StandardUnitCost { get; set; }
    }

    public class WorkOrder : TenantEntity
    {
        public string WoNo { get; set; } = string.Empty;
        public Guid BomHeaderId { get; set; }
        public decimal QtyToProduce { get; set; }
        public decimal QtyProduced { get; set; }
        public DateTime? ScheduledStart { get; set; }
        public DateTime? ScheduledEnd { get; set; }
        public DateTime? ActualStart { get; set; }
        public DateTime? ActualEnd { get; set; }
        public WorkOrderStatus Status { get; set; } = WorkOrderStatus.Draft;
        public Guid? CostCentreId { get; set; }
        public Guid? WarehouseId { get; set; }
        /// <summary>Optional project receiving direct attribution for production material, labour and overhead postings.</summary>
        public Guid? ProjectId { get; set; }
        public decimal TotalMaterialCost { get; set; }
        public decimal TotalLabourCost { get; set; }
        public decimal TotalOverheadCost { get; set; }
        public bool RequiresRouting { get; set; }
        public decimal TotalReworkCost { get; set; }
        public decimal TotalScrapCost { get; set; }
        public decimal TotalScrapQuantity { get; set; }
        public decimal StandardProductionCost { get; set; }
        public decimal ProductionVariance { get; set; }
    }

    public class ManufacturingWorkCentre : TenantEntity
    {
        public string Code { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public decimal CapacityHoursPerDay { get; set; }
        public decimal LabourRatePerHour { get; set; }
        public decimal OverheadRatePerHour { get; set; }
        public Guid? CostCentreId { get; set; }
        public bool IsActive { get; set; } = true;
    }

    public class WorkOrderRoutingOperation : TenantEntity
    {
        public Guid WorkOrderId { get; set; }
        public int Sequence { get; set; }
        public Guid WorkCentreId { get; set; }
        public string OperationName { get; set; } = string.Empty;
        public decimal PlannedSetupHours { get; set; }
        public decimal PlannedRunHours { get; set; }
        /// <summary>Frozen standard rates at the time the operation is scheduled.</summary>
        public decimal StandardLabourRatePerHour { get; set; }
        public decimal StandardOverheadRatePerHour { get; set; }
        public decimal ActualHours { get; set; }
        /// <summary>Physical quantity completed by this operation; reconciled to the preceding stage.</summary>
        public decimal ActualOutputQuantity { get; set; }
        public DateTime ScheduledStart { get; set; }
        public DateTime ScheduledEnd { get; set; }
        public DateTime? ActualStart { get; set; }
        public DateTime? ActualEnd { get; set; }
        public Guid? OperatorId { get; set; }
        public Guid? CompletedBy { get; set; }
        public string Status { get; set; } = "Planned";
        public decimal LabourCost { get; set; }
        public decimal OverheadCost { get; set; }
    }

    public class ManufacturingInspection : TenantEntity
    {
        public Guid WorkOrderId { get; set; }
        public Guid? OperationId { get; set; }
        public string InspectionType { get; set; } = "Final";
        public decimal InspectedQuantity { get; set; }
        public decimal AcceptedQuantity { get; set; }
        public decimal RejectedQuantity { get; set; }
        public decimal ReworkQuantity { get; set; }
        public DateTime InspectionDate { get; set; }
        public Guid InspectorId { get; set; }
        public string Result { get; set; } = string.Empty;
        public string? EvidenceReference { get; set; }
    }

    public class ManufacturingScrapRecord : TenantEntity
    {
        public Guid WorkOrderId { get; set; }
        public Guid? OperationId { get; set; }
        public decimal Quantity { get; set; }
        public decimal UnitCost { get; set; }
        public decimal ScrapCost { get; set; }
        public string ReasonCode { get; set; } = string.Empty;
        public string Status { get; set; } = "Draft";
        public Guid PreparedBy { get; set; }
        public Guid? ApprovedBy { get; set; }
        public Guid? PostedBy { get; set; }
        public DateTime? PostedAt { get; set; }
        public Guid? JournalEntryId { get; set; }
    }

    public class ManufacturingReworkRecord : TenantEntity
    {
        public Guid WorkOrderId { get; set; }
        public Guid OperationId { get; set; }
        public decimal Quantity { get; set; }
        public decimal ReworkCost { get; set; }
        public string Reason { get; set; } = string.Empty;
        public string Status { get; set; } = "Draft";
        public Guid PreparedBy { get; set; }
        public Guid? ApprovedBy { get; set; }
        public Guid? PostedBy { get; set; }
        public DateTime? PostedAt { get; set; }
        public Guid? JournalEntryId { get; set; }
    }

    public class ManufacturingVariance : TenantEntity
    {
        public Guid WorkOrderId { get; set; }
        public decimal StandardMaterialCost { get; set; }
        public decimal ActualMaterialCost { get; set; }
        public decimal StandardLabourCost { get; set; }
        public decimal ActualLabourCost { get; set; }
        public decimal StandardOverheadCost { get; set; }
        public decimal ActualOverheadCost { get; set; }
        public decimal ScrapCost { get; set; }
        public decimal ReworkCost { get; set; }
        public decimal TotalVariance { get; set; }
        public Guid? JournalEntryId { get; set; }
        public Guid? PostedBy { get; set; }
        public string Status { get; set; } = "Posted";
        public DateTime PostedAt { get; set; }
    }

    // ---------- Project Management ----------

    public class Project : TenantEntity
    {
        public string ProjectNo { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public Guid? ClientId { get; set; } // FK to Customer, nullable
        public Guid ManagerId { get; set; } // FK to User
        public DateTime StartDate { get; set; }
        public DateTime? EndDate { get; set; }
        public decimal Budget { get; set; }
        public ProjectStatus Status { get; set; } = ProjectStatus.Planning;
        public Guid? CostCentreId { get; set; }
        /// <summary>Grants & NGO (Module 15): if set, this project's timesheet/expense costs
        /// auto-allocate to the linked grant.</summary>
        public Guid? GrantId { get; set; }

        public ICollection<ProjectTask> Tasks { get; set; } = new List<ProjectTask>();
    }

    public class ProjectTask : TenantEntity
    {
        public Guid ProjectId { get; set; }
        public string Name { get; set; } = string.Empty;
        public Guid? AssignedTo { get; set; }
        public DateTime? DueDate { get; set; }
        public bool IsComplete { get; set; }
        public decimal BudgetedHours { get; set; }
        public Guid? PredecessorTaskId { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public ProjectTask? PredecessorTask { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public ICollection<ProjectTask> DependentTasks { get; set; } = new List<ProjectTask>();
    }

    public class ProjectResourcePlan : TenantEntity
    {
        public Guid ProjectId { get; set; }
        public string ResourceType { get; set; } = string.Empty;
        public string ResourceName { get; set; } = string.Empty;
        public Guid? EmployeeId { get; set; }
        public Guid? InventoryItemId { get; set; }
        public Guid? VendorId { get; set; }
        public Guid? WarehouseId { get; set; }
        public string UnitOfMeasure { get; set; } = string.Empty;
        public decimal PlannedQuantity { get; set; }
        public decimal PlannedUnitCost { get; set; }
        public decimal ActualQuantity { get; set; }
        public decimal ActualCost { get; set; }
        public DateTime StartDate { get; set; }
        public DateTime? EndDate { get; set; }
        public string Status { get; set; } = "Draft";
        public Guid PreparedBy { get; set; }
        public Guid? ApprovedBy { get; set; }
        public DateTime? ApprovedAt { get; set; }
        public Guid? CompletedBy { get; set; }
        public DateTime? CompletedAt { get; set; }
        public string? Notes { get; set; }
    }

    public class ProjectMilestone : TenantEntity
    {
        public Guid ProjectId { get; set; }
        public string MilestoneNumber { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string? Description { get; set; }
        public DateTime DueDate { get; set; }
        public decimal Amount { get; set; }
        public decimal BilledAmount { get; set; }
        public decimal CreditedAmount { get; set; }
        public string Currency { get; set; } = "USD";
        public decimal ExchangeRate { get; set; } = 1m;
        public Guid RevenueAccountId { get; set; }
        public Guid ArControlAccountId { get; set; }
        public Guid VatControlAccountId { get; set; }
        public Guid VatOutputAccountId { get; set; }
        public Guid? TaxCodeId { get; set; }
        public string Status { get; set; } = "Draft";
        public Guid PreparedBy { get; set; }
        public Guid? ApprovedBy { get; set; }
        public DateTime? ApprovedAt { get; set; }
        public Guid? InvoiceId { get; set; }
        public Guid? BilledBy { get; set; }
        public DateTime? BilledAt { get; set; }
    }

    public class ProjectMilestoneBilling : TenantEntity
    {
        public Guid ProjectMilestoneId { get; set; }
        public Guid InvoiceId { get; set; }
        public decimal Amount { get; set; }
        public Guid BilledBy { get; set; }
        public DateTime BilledAt { get; set; }
    }

    public class ProjectMilestoneCredit : TenantEntity
    {
        public Guid ProjectMilestoneId { get; set; }
        public Guid ProjectMilestoneBillingId { get; set; }
        public Guid CreditNoteId { get; set; }
        public Guid InvoiceId { get; set; }
        public decimal Amount { get; set; }
        public Guid LinkedBy { get; set; }
        public DateTime LinkedAt { get; set; }
    }

    public class ProjectCostJournal : TenantEntity
    {
        public Guid ProjectId { get; set; }
        public Guid? JournalEntryId { get; set; }
        public Guid? ReversalJournalEntryId { get; set; }
        public Guid DebitAccountId { get; set; }
        public Guid CreditAccountId { get; set; }
        public string SourceType { get; set; } = string.Empty;
        public Guid SourceId { get; set; }
        public DateTime CostDate { get; set; }
        public decimal Amount { get; set; }
        public string Status { get; set; } = "Posted";
        public Guid PreparedBy { get; set; }
        public Guid? PostedBy { get; set; }
        public DateTime? PostedAt { get; set; }
    }

    public class ProjectCloseout : TenantEntity
    {
        public Guid ProjectId { get; set; }
        public string Status { get; set; } = "Draft";
        public Guid PreparedBy { get; set; }
        public DateTime PreparedAt { get; set; }
        public Guid? ApprovedBy { get; set; }
        public DateTime? ApprovedAt { get; set; }
        public DateTime? ClosedAt { get; set; }
        public int OpenTaskCount { get; set; }
        public int UnapprovedTimesheetCount { get; set; }
        public int OpenResourcePlanCount { get; set; }
        public int UnbilledMilestoneCount { get; set; }
        public int UnreconciledCostCount { get; set; }
        public decimal TotalActualCost { get; set; }
        public decimal TotalBilled { get; set; }
        public string EvidenceJson { get; set; } = "{}";
        public string? Notes { get; set; }
    }

    public class Timesheet : TenantEntity
    {
        public Guid EmployeeId { get; set; }
        public Guid ProjectId { get; set; }
        public Guid? TaskId { get; set; }
        public DateTime Date { get; set; }
        public decimal Hours { get; set; }
        public string? Description { get; set; }
        public bool IsApproved { get; set; }
        public Guid? ApprovedBy { get; set; }
        public decimal? BillRate { get; set; }
    }
}
