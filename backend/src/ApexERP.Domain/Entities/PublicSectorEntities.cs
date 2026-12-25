using System;
using System.Collections.Generic;
using ApexERP.Domain.Common;

namespace ApexERP.Domain.Entities
{
    /// <summary>Vote &gt; Program &gt; Sub-Program fund hierarchy. Every government expenditure
    /// transaction (PO, AP invoice, payroll) is tagged against a FundCentre, and total expenditure
    /// cannot exceed AppropriationAmount without an approved override (PRD Module 16).</summary>
    public class FundCentre : TenantEntity
    {
        public string Code { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public FundCentreLevel Level { get; set; }
        public Guid? ParentId { get; set; }
        public int FinancialYear { get; set; }
        public decimal AppropriationAmount { get; set; }
        /// <summary>Balance carried forward from the prior financial year's closing (year-end workflow).</summary>
        public decimal CarriedForwardAmount { get; set; }
        public decimal LapsedAmount { get; set; }
        public bool IsClosed { get; set; }
    }

    /// <summary>
    /// Versioned, authority-approved budget used for IPSAS 24 original/final comparison.
    /// Original and revised budgets are separate immutable approval snapshots.
    /// </summary>
    public class PublicSectorBudgetVersion : TenantEntity
    {
        public int FinancialYear { get; set; }
        public int VersionNumber { get; set; }
        public PublicSectorBudgetVersionKind Kind { get; set; }
        public PublicSectorBudgetVersionStatus Status { get; set; } = PublicSectorBudgetVersionStatus.Draft;
        public string Currency { get; set; } = "USD";
        public AccountingBasis AccountingBasis { get; set; }
        public string ClassificationBasis { get; set; } = string.Empty;
        public string EntityScope { get; set; } = string.Empty;
        public DateTime PeriodStart { get; set; }
        public DateTime PeriodEnd { get; set; }
        public string AuthorityReference { get; set; } = string.Empty;
        public string? AmendmentReason { get; set; }
        public PublicSectorBudgetAmendmentNature? AmendmentNature { get; set; }
        public Guid? ApprovalWorkflowId { get; set; }
        public Guid? ApprovedBy { get; set; }
        public DateTime? ApprovedAt { get; set; }
        public ICollection<PublicSectorBudgetVersionLine> Lines { get; set; } = new List<PublicSectorBudgetVersionLine>();
    }

    /// <summary>One approved budget line, mapped to the chart of accounts and government vote.</summary>
    public class PublicSectorBudgetVersionLine : TenantEntity
    {
        public Guid BudgetVersionId { get; set; }
        public Guid FundCentreId { get; set; }
        public Guid GlAccountId { get; set; }
        public Guid? CostCentreId { get; set; }
        public int LineNumber { get; set; }
        public string Description { get; set; } = string.Empty;
        public string ClassificationCode { get; set; } = string.Empty;
        public string? TreasuryClassificationCode { get; set; }
        public string? NoteReference { get; set; }
        public decimal Amount { get; set; }
    }

    /// <summary>
    /// Reconciliation adjustment between comparable budget actuals and the amounts in the
    /// accrual-basis financial statements. Categories follow IPSAS 24 paragraph 47.
    /// </summary>
    public class PublicSectorBudgetReconciliation : TenantEntity
    {
        public int FinancialYear { get; set; }
        // Null only for legacy rows created before reconciliations were tied to a specific approved budget.
        public Guid? BudgetVersionId { get; set; }
        public DateTime? StatementPeriodStart { get; set; }
        public DateTime? StatementPeriodEnd { get; set; }
        public string? StatementEntityScope { get; set; }
        public string? SourceFingerprint { get; set; }
        public DateTime? CalculatedAt { get; set; }
        public PublicSectorBudgetReconciliationType Type { get; set; }
        public string Description { get; set; } = string.Empty;
        public string StatementSection { get; set; } = string.Empty;
        public decimal RevenueAmount { get; set; }
        public decimal ExpenseAmount { get; set; }
        public decimal OperatingAmount { get; set; }
        public decimal InvestingAmount { get; set; }
        public decimal FinancingAmount { get; set; }
        public string SupportingReference { get; set; } = string.Empty;
        public bool IsNoDifferenceAttestation { get; set; }
        public PublicSectorBudgetReconciliationStatus Status { get; set; } = PublicSectorBudgetReconciliationStatus.Draft;
        public Guid? ApprovalWorkflowId { get; set; }
        public Guid? ApprovedBy { get; set; }
        public DateTime? ApprovedAt { get; set; }
    }

    /// <summary>
    /// An expected bank, receivables-control or payables-control source for one approved IPSAS 24
    /// cash-budget reporting period. Cashbook is not accepted until a dedicated adapter exists.
    /// Approved entries are immutable; changes require a new
    /// controlled register entry rather than editing the approved source population.
    /// </summary>
    public class PublicSectorExpectedCashSource : TenantEntity
    {
        public Guid BudgetVersionId { get; set; }
        public string SourceKind { get; set; } = string.Empty;
        public string SourceCode { get; set; } = string.Empty;
        public string SourceName { get; set; } = string.Empty;
        public string? SourceIdentifier { get; set; }
        // External cashbook identity is retained in this same governed register entry.
        // Documentary review is not represented as cryptographic or government-ID verification.
        public string? ExternalSourceSystemCode { get; set; }
        public string? ExternalLedgerIdentifier { get; set; }
        public string? ExternalAccountCode { get; set; }
        public string? ExternalCurrency { get; set; }
        public bool? ExternalCreditsIncreaseBalance { get; set; }
        public string? SourceOwnerName { get; set; }
        public string? SourceOwnerRole { get; set; }
        public string? SourceOwnerWorkContact { get; set; }
        public string? SourceOwnerAuthorityEvidenceReference { get; set; }
        public string SourceOwnerAuthorityReviewStatus { get; set; } = "NotRequired";
        public Guid? SourceOwnerAuthorityReviewedBy { get; set; }
        public DateTime? SourceOwnerAuthorityReviewedAt { get; set; }
        public bool IsRequired { get; set; } = true;
        public DateTime EffectiveFrom { get; set; }
        public DateTime EffectiveTo { get; set; }
        public string Status { get; set; } = "Draft";
        public Guid? SubmittedBy { get; set; }
        public DateTime? SubmittedAt { get; set; }
        public Guid? ApprovedBy { get; set; }
        public DateTime? ApprovedAt { get; set; }
    }

    /// <summary>
    /// Period submission for one approved expected cash source. It captures source control
    /// totals and evidence; it does not itself assert that individual source records have been
    /// mapped to budget actuals.
    /// </summary>
    public class PublicSectorCashSourceSubmission : TenantEntity
    {
        public Guid ExpectedCashSourceId { get; set; }
        public Guid BudgetVersionId { get; set; }
        public int SubmissionRevision { get; set; } = 1;
        public DateTime PeriodStart { get; set; }
        public DateTime PeriodEnd { get; set; }
        public int RecordCount { get; set; }
        public decimal ControlTotal { get; set; }
        public decimal OpeningBalance { get; set; }
        public decimal ClosingBalance { get; set; }
        public string Currency { get; set; } = "USD";
        public string EvidenceReference { get; set; } = string.Empty;
        public string Status { get; set; } = "Draft";
        public Guid? SubmittedBy { get; set; }
        public DateTime? SubmittedAt { get; set; }
        public Guid? ReviewedBy { get; set; }
        public DateTime? ReviewedAt { get; set; }
        public string? ReviewNote { get; set; }
        // Separate transaction-level reconciliation lifecycle; source control totals above remain immutable.
        public string RecordLevelStatus { get; set; } = "NotStarted";
        public Guid? RecordLevelSubmittedBy { get; set; }
        public DateTime? RecordLevelSubmittedAt { get; set; }
        public Guid? RecordLevelReviewedBy { get; set; }
        public DateTime? RecordLevelReviewedAt { get; set; }
        public string? RecordLevelReviewNote { get; set; }
    }

    /// <summary>One source transaction-to-budget-actual allocation, or a single reason-coded exclusion.
    /// Multiple rows may share a source record key when one receipt/payment is split across budget lines.</summary>
    public class PublicSectorCashSourceReconciliationLine : TenantEntity
    {
        public Guid CashSourceSubmissionId { get; set; }
        public Guid SourceRecordId { get; set; }
        public string SourceReference { get; set; } = string.Empty;
        public decimal SourceAmount { get; set; }
        public Guid? BudgetExecutionActualId { get; set; }
        public decimal AllocatedAmount { get; set; }
        public bool IsExcluded { get; set; }
        public string? ExclusionReason { get; set; }
    }
    
    /// <summary>Independent attestation that the expected cash-source register is complete for
    /// the approved budget reporting entity and period. Certification freezes additions to the register.</summary>
    public class PublicSectorExpectedCashSourceRegisterAttestation : TenantEntity
    {
        public Guid BudgetVersionId { get; set; }
        public int ExpectedSourceCount { get; set; }
        public string EntityScope { get; set; } = string.Empty;
        public string EvidenceReference { get; set; } = string.Empty;
        public string Status { get; set; } = "Draft";
        public Guid? SubmittedBy { get; set; }
        public DateTime? SubmittedAt { get; set; }
        public Guid? CertifiedBy { get; set; }
        public DateTime? CertifiedAt { get; set; }
        public string? ReviewNote { get; set; }
    }

    /// <summary>Evidence-backed explanation of a final-budget-to-actual variance. The variance
    /// amount is revalidated against the current approved comparison at submission and approval.</summary>
    public class PublicSectorBudgetVarianceExplanation : TenantEntity
    {
        public Guid BudgetVersionId { get; set; }
        public Guid BudgetVersionLineId { get; set; }
        public decimal VarianceAmount { get; set; }
        public string Explanation { get; set; } = string.Empty;
        public string EvidenceReference { get; set; } = string.Empty;
        public string? CommentReference { get; set; }
        public string Status { get; set; } = "Draft";
        public Guid? SubmittedBy { get; set; }
        public DateTime? SubmittedAt { get; set; }
        public Guid? ReviewedBy { get; set; }
        public DateTime? ReviewedAt { get; set; }
        public string? ReviewNote { get; set; }
    }

    /// <summary>
    /// Independent period-level declaration that no cash source activity occurred.
    /// This is evidence of completeness, not a mechanism for assuming missing records are zero.
    /// Certification is permitted only after re-counting all supported source populations.
    /// </summary>
    public class PublicSectorCashPeriodAttestation : TenantEntity
    {
        public Guid BudgetVersionId { get; set; }
        public DateTime PeriodStart { get; set; }
        public DateTime PeriodEnd { get; set; }
        public int ObservedBankTransactionCount { get; set; }
        public int ObservedArReceiptCount { get; set; }
        public int ObservedApPaymentCount { get; set; }
        public string EvidenceReference { get; set; } = string.Empty;
        public string Status { get; set; } = "Draft";
        public Guid? SubmittedBy { get; set; }
        public DateTime? SubmittedAt { get; set; }
        public Guid? CertifiedBy { get; set; }
        public DateTime? CertifiedAt { get; set; }
        public string? RejectionReason { get; set; }
    }

    /// <summary>
    /// Approved appropriation distribution to an expense GL account and optional cost centre.
    /// Draft and pending allocations are excluded from budget-versus-actual reporting.
    /// </summary>
    public class PublicSectorBudgetAllocation : TenantEntity
    {
        public Guid FundCentreId { get; set; }
        public Guid GlAccountId { get; set; }
        public Guid? CostCentreId { get; set; }
        public int FinancialYear { get; set; }
        public decimal Amount { get; set; }
        public PublicSectorBudgetAllocationStatus Status { get; set; } = PublicSectorBudgetAllocationStatus.Draft;
        public Guid? ApprovalWorkflowId { get; set; }
        public Guid? ApprovedBy { get; set; }
        public DateTime? ApprovedAt { get; set; }
    }

    /// <summary>Encumbrance created when a PO is approved against a FundCentre: reduces the
    /// available budget immediately (Appropriation - Commitments - Actuals), released/replaced by
    /// the actual expenditure on GRN/invoice, or fully reversed on PO cancellation.</summary>
    public class Commitment : TenantEntity
    {
        public Guid FundCentreId { get; set; }
        public Guid PurchaseOrderId { get; set; }
        public decimal Amount { get; set; }
        /// <summary>Base-currency actual expenditure already posted against this commitment.</summary>
        public decimal RealisedAmount { get; set; }
        public CommitmentStatus Status { get; set; } = CommitmentStatus.Active;
        public DateTime CommittedDate { get; set; }
        public DateTime? ReleasedDate { get; set; }
    }



    /// <summary>Append-only history of public-sector commitment creation, realisation, release and cancellation.
    /// This register preserves each encumbrance movement without rewriting the original commitment amount.</summary>
    public class CommitmentLedgerEntry : TenantEntity
    {
        public Guid CommitmentId { get; set; }
        public long Sequence { get; set; }
        public string EventType { get; set; } = string.Empty;
        public decimal AmountDelta { get; set; }
        public decimal RealisedAmountDelta { get; set; }
        public decimal OutstandingAmount { get; set; }
        public string Reason { get; set; } = string.Empty;
        public string SourceReference { get; set; } = string.Empty;
        public Guid ActorId { get; set; }
        public DateTime OccurredAtUtc { get; set; }
    }

    /// <summary>PPDPA-compliant e-tendering: tender notice with specs and a hard submission deadline.
    /// Bid timestamping and late-rejection are real, server-side logic (no external portal needed
    /// for that mechanic to be genuine) -- what remains a placeholder is a polished public vendor
    /// self-registration website; this ships the data model, API, and a functional bid-submission
    /// screen rather than a full public-facing portal experience.</summary>
    public class TenderNotice : TenantEntity
    {
        public string TenderNo { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string? Specifications { get; set; }
        public DateTime SubmissionDeadline { get; set; }
        public TenderStatus Status { get; set; } = TenderStatus.Open;
        public Guid? AwardedVendorId { get; set; }
        public string? AwardJustification { get; set; }

        public ICollection<TenderBid> Bids { get; set; } = new List<TenderBid>();
    }

    /// <summary>
    /// Append-only, hash-chained record of a statutory procurement lifecycle event.
    /// PayloadJson contains a versioned event contract; legal state is derived from this log,
    /// never from mutable tender status or client-supplied dates.
    /// </summary>
    public class ProcurementLifecycleEvent : TenantEntity
    {
        public Guid TenderNoticeId { get; set; }
        public long Sequence { get; set; }
        public string EventType { get; set; } = string.Empty;
        public DateTime EventAtUtc { get; set; }
        public Guid ActorId { get; set; }
        public string IdempotencyKey { get; set; } = string.Empty;
        public string PayloadJson { get; set; } = string.Empty;
        public string PreviousEventHash { get; set; } = string.Empty;
        public string EventHash { get; set; } = string.Empty;
    }

    public class TenderBid : TenantEntity
    {
        public Guid TenderNoticeId { get; set; }
        public Guid VendorId { get; set; }
        public decimal PriceAmount { get; set; }
        public decimal TechnicalScore { get; set; }
        public decimal LocalContentScore { get; set; }
        public decimal PriceScore { get; set; }
        public decimal TotalScore { get; set; }
        public DateTime SubmittedAt { get; set; } = DateTime.UtcNow;
        /// <summary>Set true automatically if SubmittedAt is after the tender's SubmissionDeadline --
        /// late bids are rejected by the server, not by manual review.</summary>
        public bool IsLateRejected { get; set; }
        public string? Notes { get; set; }
    }

    /// <summary>A physical asset-verification exercise (audit). Barcode/RFID hardware scanning
    /// itself is outside what this environment can integrate; the verification workflow, matching
    /// logic (found/missing/unregistered/condition-changed), and audit trail are real and fully wired -- the
    /// "scan" input here is the tag value the operator's scanner or phone would produce.</summary>
    public class AssetVerificationBatch : TenantEntity
    {
        public string BatchNo { get; set; } = string.Empty;
        public DateTime VerificationDate { get; set; }
        public string? Location { get; set; }
        public Guid PerformedBy { get; set; }
        public bool IsComplete { get; set; }

        public ICollection<AssetVerificationScan> Scans { get; set; } = new List<AssetVerificationScan>();
    }

    // Persisted enum values are integers; preserve Found=0, Missing=1, ConditionChanged=2.
    public enum AssetVerificationResult { Found, Missing, ConditionChanged, Unregistered }

    public class AssetVerificationScan : BaseEntity
    {
        public Guid AssetVerificationBatchId { get; set; }
        public Guid? FixedAssetId { get; set; } // null if the scanned tag doesn't match any registered asset
        public string ScannedTagValue { get; set; } = string.Empty;
        public AssetVerificationResult Result { get; set; }
        public string? ConditionNotes { get; set; }
        public DateTime ScannedAt { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// Immutable source-linked actual captured on the approved budget basis for IPSAS 24.
    /// Only reconciled bank movements and posted, authorised AR/AP cash transactions qualify.
    /// </summary>
    public class PublicSectorBudgetExecutionActual : TenantEntity
    {
        public int FinancialYear { get; set; }
        public Guid BudgetVersionId { get; set; }
        public Guid BudgetVersionLineId { get; set; }
        public Guid FundCentreId { get; set; }
        public Guid GlAccountId { get; set; }
        public Guid? CostCentreId { get; set; }
        public PublicSectorBudgetActualEventKind EventKind { get; set; }
        public PublicSectorBudgetActualSourceKind SourceKind { get; set; }
        public Guid SourceRecordId { get; set; }
        public string SourceReference { get; set; } = string.Empty;
        public DateTime SourceDate { get; set; }
        public DateTime EffectiveDate { get; set; }
        /// <summary>Original source-currency amount; Amount is the translated budget-currency amount.</summary>
        public string Currency { get; set; } = "USD";
        public decimal SourceAmount { get; set; }
        public decimal Amount { get; set; }
        public decimal ExchangeRateToBudgetCurrency { get; set; } = 1m;
        public DateTime? ExchangeRateDate { get; set; }
        public string? ExchangeRateSource { get; set; }
        public string? ExchangeRateSourceReference { get; set; }
        public bool ExchangeRateIsInverse { get; set; }
        public Guid? ExchangeRateApprovedBy { get; set; }
        public DateTime? ExchangeRateApprovedAt { get; set; }
        public CashFlowCategory CashFlowSection { get; set; }
        public PublicSectorBudgetActualStatus Status { get; set; } = PublicSectorBudgetActualStatus.Draft;
        public Guid? ReversalOfId { get; set; }
        public Guid? ReversalSourceRecordId { get; set; }
        public string? ReversalReason { get; set; }
        public Guid? CertifiedBy { get; set; }
        public DateTime? CertifiedAt { get; set; }
    }
}
