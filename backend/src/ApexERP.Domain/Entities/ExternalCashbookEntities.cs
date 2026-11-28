using ApexERP.Domain.Common;

namespace ApexERP.Domain.Entities;

public enum ExternalCashbookImportStatus { PendingIndependentReview, Authenticated, Rejected }
public enum ExternalCashbookTransactionStatus { Imported, MatchedToBank, Excluded, MatchedToArReceipt, MatchedToApPayment }

/// <summary>
/// Immutable import envelope for a separately maintained cashbook/subledger. A successful CSV
/// parse proves internal file consistency only. Independent source-owner evidence is required
/// before the batch is authenticated; this table is never itself an IPSAS 24 actual.
/// </summary>
public sealed class ExternalCashbookImportBatch : TenantEntity
{
    public Guid? ExpectedCashSourceId { get; set; }
    public string SourceLedgerIdentifier { get; set; } = string.Empty;
    public string SourceSystemCode { get; set; } = string.Empty;
    public string SourceSystemName { get; set; } = string.Empty;
    public string SourceAccountCode { get; set; } = string.Empty;
    public string StatementReference { get; set; } = string.Empty;
    public string Currency { get; set; } = string.Empty;
    public bool CreditsIncreaseBalance { get; set; }
    public DateTime PeriodStart { get; set; }
    public DateTime PeriodEnd { get; set; }
    public decimal OpeningBalance { get; set; }
    public decimal ClosingBalance { get; set; }
    public decimal TotalDebits { get; set; }
    public decimal TotalCredits { get; set; }
    public int TransactionCount { get; set; }
    public string OriginalFileName { get; set; } = string.Empty;
    public string MediaType { get; set; } = string.Empty;
    public string ParserVersion { get; set; } = string.Empty;
    public string Sha256 { get; set; } = string.Empty;
    public long ByteLength { get; set; }
    public byte[] OriginalBytes { get; set; } = Array.Empty<byte>();
    public Guid UploadedBy { get; set; }
    public DateTime UploadedAt { get; set; }
    public Guid? ReviewWorkflowId { get; set; }
    public string? IndependentEvidenceReference { get; set; }
    public Guid? IndependentlyReviewedBy { get; set; }
    public DateTime? IndependentlyReviewedAt { get; set; }
    public ExternalCashbookImportStatus Status { get; set; } = ExternalCashbookImportStatus.PendingIndependentReview;
}

/// <summary>Immutable source row. Matching/exclusion are separate, auditable workflow fields.</summary>
public sealed class ExternalCashbookImportedTransaction : TenantEntity
{
    public Guid ImportBatchId { get; set; }
    public string ExternalTransactionId { get; set; } = string.Empty;
    public DateTime TransactionDate { get; set; }
    public DateTime? PostingDate { get; set; }
    public string SourceDocumentReference { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public decimal Debit { get; set; }
    public decimal Credit { get; set; }
    public string Currency { get; set; } = string.Empty;
    public string ExternalAccountCode { get; set; } = string.Empty;
    public bool IsReversal { get; set; }
    public string? OriginalTransactionId { get; set; }
    public int SourceLineNumber { get; set; }
    public string TransactionFingerprint { get; set; } = string.Empty;
    public ExternalCashbookTransactionStatus Status { get; set; } = ExternalCashbookTransactionStatus.Imported;
    public Guid? MatchedBankTransactionId { get; set; }
    public Guid? MatchedArReceiptId { get; set; }
    public Guid? MatchedApPaymentId { get; set; }
    public Guid? MatchedBy { get; set; }
    public DateTime? MatchedAt { get; set; }
    public string? ExclusionReason { get; set; }
    public Guid? ExcludedBy { get; set; }
    public DateTime? ExcludedAt { get; set; }
}

public enum ExternalCashbookTransferPairStatus { PendingApproval, Approved, Rejected }

/// <summary>
/// Links two independently authenticated cashbook rows representing opposite legs of one
/// inter-account transfer. The two cash movements remain in their source populations; an
/// approved pair is excluded only from IPSAS 24 budget revenue/expense actuals.
/// </summary>
public sealed class ExternalCashbookTransferPair : TenantEntity
{
    public Guid FromTransactionId { get; set; }
    public Guid ToTransactionId { get; set; }
    public string TransferReference { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string Currency { get; set; } = string.Empty;
    public string EvidenceReference { get; set; } = string.Empty;
    public Guid ProposedBy { get; set; }
    public DateTime ProposedAt { get; set; }
    public Guid WorkflowRequestId { get; set; }
    public ExternalCashbookTransferPairStatus Status { get; set; } = ExternalCashbookTransferPairStatus.PendingApproval;
    public Guid? ApprovedBy { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public Guid? RejectedBy { get; set; }
    public DateTime? RejectedAt { get; set; }
}
