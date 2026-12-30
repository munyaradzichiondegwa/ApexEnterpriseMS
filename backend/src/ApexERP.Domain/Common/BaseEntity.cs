using System;

namespace ApexERP.Domain.Common
{
    /// <summary>
    /// Base class for every entity in the system. Provides the audit trail columns
    /// (created/updated by + timestamp) mandated by PRD Section 5 "Core Database Schema".
    /// </summary>
    public abstract class BaseEntity
    {
        public Guid Id { get; set; } = Guid.NewGuid();
        public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
        public DateTime? UpdatedAt { get; set; }
        public Guid? CreatedBy { get; set; }
        public Guid? UpdatedBy { get; set; }
    }

    /// <summary>
    /// Marker interface for every table that must be isolated per-tenant (company).
    /// EF Core global query filters in ApexErpDbContext use CompanyId to enforce
    /// row-level isolation equivalent to PostgreSQL RLS described in the PRD.
    /// </summary>
    public interface ITenantEntity
    {
        Guid CompanyId { get; set; }
    }

    public abstract class TenantEntity : BaseEntity, ITenantEntity
    {
        public Guid CompanyId { get; set; }
    }

    public enum GlAccountType
    {
        Asset,
        Liability,
        Equity,
        Income,
        Expense
    }

    public enum PeriodStatus
    {
        Open,
        Closed,
        Locked
    }

    public enum JournalSource
    {
        Manual,
        AR,
        AP,
        Payroll,
        Inventory,
        Assets,
        Bank,
        Procurement,
        Manufacturing,
        Accrual,
        Prepayment,
        Revenue,
        Impairment,
        Provision,
        FxRevaluation,
        YearEnd
    }

    /// <summary>
    /// Journal lifecycle: Draft -> Submitted -> Approved -> Posted -> Reversed, with Rejected and
    /// Cancelled as side exits. IMPORTANT: values are persisted as integers, so the original three
    /// members keep their numbers (Draft=0, Posted=1, Reversed=2) and new states are only ever
    /// appended. System-generated postings (AR, AP, payroll...) are created directly as Posted.
    /// </summary>
    public enum JournalStatus
    {
        Draft,
        Posted,
        Reversed,
        Submitted,
        Approved,
        Rejected,
        Cancelled
    }

    public enum InvoiceStatus
    {
        Draft,
        Posted,
        Paid,
        Partial,
        Cancelled
    }

    public enum PaymentMethod
    {
        Cash,
        BankTransfer,
        EcoCash,
        OneMoney,
        Cheque,
        Card,
        Other
    }

    public enum ValuationMethod
    {
        FIFO,
        AVCO
    }

    public enum MovementType
    {
        GRN,
        Sale,
        Adjustment,
        Transfer,
        ProductionIssue,
        ProductionReceipt,
        SupplierReturn,
        CustomerReturn,
        OpeningBalance
    }

    public enum DepreciationMethod
    {
        StraightLine,
        ReducingBalance
    }

    public enum AssetStatus
    {
        Active,
        Disposed
    }

    public enum TaxType
    {
        VAT,
        WHT,
        DST
    }

    public enum PayrollRunStatus
    {
        Draft,
        Approved,
        Posted
    }

    public enum BomStatus
    {
        Draft,
        Active,
        Obsolete
    }

    public enum WorkOrderStatus
    {
        Draft,
        Released,
        InProgress,
        Completed,
        Cancelled
    }

    public enum PurchaseOrderStatus
    {
        Draft,
        Submitted,
        Approved,
        Partial,
        Fulfilled,
        Cancelled
    }

    public enum LeadStatus
    {
        New,
        Contacted,
        Qualified,
        Won,
        Lost
    }

    public enum SalesOrderStatus
    {
        Draft,
        Confirmed,
        Fulfilled,
        Invoiced,
        Cancelled
    }

    public enum ProjectStatus
    {
        Planning,
        Active,
        OnHold,
        Completed
    }

    public enum WorkflowStatus
    {
        Pending,
        Approved,
        Rejected,
        Cancelled
    }

    // ---------- Added for full IFRS statement suite / Group / Public Sector / Grants ----------

    /// <summary>Classifies a GL account for the indirect-method Statement of Cash Flows.</summary>
    public enum CashFlowCategory
    {
        NotApplicable,
        Operating,
        Investing,
        Financing,
        CashAndCashEquivalents,
        // IAS 7 / IPSAS 2 / IFRS 18 / ASC 230 special cash-flow natures.
        // Resolution is framework-specific and may require an approved policy or profile.
        InterestPaid,
        InterestReceived,
        DividendsPaid,
        DividendsReceived,
        // Dedicated liability account for cash interest capitalised into qualifying assets.
        CapitalisedInterestPaid
    }

    /// <summary>Marks whether a GL account's movements are Other Comprehensive Income (IAS 1) rather
    /// than profit or loss -- e.g. revaluation surplus, foreign operation translation reserve.</summary>
    public enum OciCategory
    {
        NotApplicable,
        AssetRevaluationSurplus,
        ForeignOperationTranslationReserve
    }

    public enum IntercompanyStatus
    {
        Matched,
        Unmatched,
        NettingPending,
        Settled
    }

    public enum FundCentreLevel
    {
        Vote,
        Program,
        SubProgram
    }

    public enum CommitmentStatus
    {
        Active,
        Released,
        Cancelled
    }

    public enum PublicSectorBudgetAllocationStatus
    {
        Draft,
        PendingApproval,
        Approved,
        Rejected
    }

    public enum PublicSectorBudgetVersionKind
    {
        Original,
        Revised
    }

    /// <summary>Explains the nature of an authorised change from the original to final budget.</summary>
    public enum PublicSectorBudgetAmendmentNature
    {
        ReallocationWithinBudget,
        OtherAuthorisedFactors,
        Mixed
    }

    public enum PublicSectorBudgetVersionStatus
    {
        Draft,
        PendingApproval,
        Approved,
        Rejected,
        Superseded
    }

    public enum PublicSectorBudgetReconciliationType
    {
        Basis,
        Timing,
        Entity,
        Presentation
    }

    public enum PublicSectorBudgetReconciliationStatus
    {
        Draft,
        PendingApproval,
        Approved,
        Rejected
    }

    public enum GrantStatus
    {
        Active,
        Suspended,
        Closed
    }

    public enum SubAwardStatus
    {
        Active,
        Closed
    }

    public enum TenderStatus
    {
        Open,
        Evaluation,
        Awarded,
        Cancelled
    }

    public enum AccountingBasis
    {
        Accrual,
        Cash
    }

    public enum PublicSectorBudgetActualEventKind { CashReceipt, CashPayment }
    public enum PublicSectorBudgetActualSourceKind { BankTransaction, ArReceipt, ApPayment, ExternalCashbookTransaction }
    public enum PublicSectorBudgetActualStatus { Draft, PendingCertification, Certified, Rejected, Reversed }

    /// <summary>Which business process raised an <c>ExceptionItem</c>.</summary>
    public enum ExceptionCategory
    {
        InterCompanyMirror,
        Fiscalisation,
        Posting,
        Reconciliation,
        ScheduledJob,
        Other
    }

    public enum ExceptionStatus
    {
        Open,
        Resolved,
        Dismissed
    }
}
