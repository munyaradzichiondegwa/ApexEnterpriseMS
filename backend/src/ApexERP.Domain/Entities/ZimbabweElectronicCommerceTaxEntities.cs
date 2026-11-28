using ApexERP.Domain.Common;

namespace ApexERP.Domain.Entities;

public enum ZimbabweDigitalOperatorKind
{
    ElectronicCommerceOperator,
    SatelliteBroadcastingService,
    Other
}

public enum ZimbabweEcotOperatorStatus
{
    Draft,
    Active,
    Suspended,
    Closed
}

public enum ZimbabweEcotRevenueStatus
{
    Recorded,
    Reversed
}

public enum ZimbabweEcotFilingStatus
{
    Prepared,
    Submitted,
    Acknowledged,
    Rejected
}

/// <summary>
/// Company-scoped profile for a foreign electronic-commerce or satellite operator.
/// The operator is the section 12A taxpayer; the Zimbabwe-resident representative is
/// recorded for statutory administration and is not substituted as the economic taxpayer.
/// </summary>
public sealed class ZimbabweElectronicCommerceOperator : TenantEntity
{
    public string OperatorLegalName { get; set; } = string.Empty;
    public string DomicileCountryCode { get; set; } = string.Empty;
    public string? OperatorTin { get; set; }
    public string OperatorIdentityEvidenceReference { get; set; } = string.Empty;
    public ZimbabweDigitalOperatorKind OperatorKind { get; set; }
    public string? ResidentRepresentativeName { get; set; }
    public string? ResidentRepresentativeTin { get; set; }
    public string? RepresentativeCountryCode { get; set; }
    public DateTime? RepresentativeAppointedAt { get; set; }
    public string? AppointmentReference { get; set; }
    public string? AppointmentEvidenceReference { get; set; }
    public DateTime? ZimraNotifiedAt { get; set; }
    public string? ZimraNotificationReference { get; set; }
    public string? ZimraNotificationEvidenceReference { get; set; }
    public DateTime? FirstQualifyingRevenueDate { get; set; }
    public ZimbabweEcotOperatorStatus Status { get; set; } = ZimbabweEcotOperatorStatus.Draft;
}

/// <summary>
/// Append-only transaction-level evidence for the 5% operator-level Electronic Commerce
/// Operators' Tax. Pre-2026 revenue is retained but flagged for a separate legacy threshold
/// assessment; it is never silently included in the 2026 no-threshold calculation.
/// </summary>
public sealed class ZimbabweElectronicCommerceRevenueRecord : TenantEntity
{
    public Guid OperatorId { get; set; }
    public string SourceReference { get; set; } = string.Empty;
    public DateTime RevenueDate { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public string CustomerCountryCode { get; set; } = string.Empty;
    public string Currency { get; set; } = "USD";
    public decimal GrossRevenue { get; set; }
    public decimal TaxableGrossRevenue { get; set; }
    public decimal TaxRate { get; set; }
    public decimal TaxLiability { get; set; }
    public bool CustomerResidentInZimbabwe { get; set; }
    public bool ExcludedByIncomeTaxActSection12 { get; set; }
    public string? ExclusionLegalReference { get; set; }
    public bool RequiresLegacyThresholdReview { get; set; }
    public string TaxTreatmentReason { get; set; } = string.Empty;
    public string EvidenceReference { get; set; } = string.Empty;
    public int TaxYear { get; set; }
    public int TaxQuarter { get; set; }
    public ZimbabweEcotRevenueStatus Status { get; set; } = ZimbabweEcotRevenueStatus.Recorded;
    public Guid? ReversalOfId { get; set; }
    public string? ReversalReason { get; set; }
}

/// <summary>
/// Immutable quarterly operator-level ECOT return snapshot. Filing and payment evidence
/// are recorded separately; no direct TaRMS submission is claimed.
/// </summary>
public sealed class ZimbabweElectronicCommerceFiling : TenantEntity
{
    public Guid OperatorId { get; set; }
    public int TaxYear { get; set; }
    public int TaxQuarter { get; set; }
    public int ReturnVersion { get; set; }
    public string OperatorLegalName { get; set; } = string.Empty;
    public string OperatorTin { get; set; } = string.Empty;
    public string RepresentativeName { get; set; } = string.Empty;
    public string RepresentativeTin { get; set; } = string.Empty;
    public string Currency { get; set; } = "USD";
    public DateTime PeriodStartInclusive { get; set; }
    public DateTime PeriodEndExclusive { get; set; }
    public DateTime ReturnDueDate { get; set; }
    public DateTime PaymentDueDate { get; set; }
    public decimal GrossRevenue { get; set; }
    public decimal TaxableGrossRevenue { get; set; }
    public decimal ExcludedRevenue { get; set; }
    public decimal LegacyRevenuePendingReview { get; set; }
    public decimal TaxAmount { get; set; }
    public int RevenueCount { get; set; }
    public int TaxableRecordCount { get; set; }
    public int ExcludedRecordCount { get; set; }
    public int LegacyReviewCount { get; set; }
    public string PayloadJson { get; set; } = string.Empty;
    public string PayloadSha256 { get; set; } = string.Empty;
    public string IdempotencyKey { get; set; } = string.Empty;
    public ZimbabweEcotFilingStatus Status { get; set; } = ZimbabweEcotFilingStatus.Prepared;
    public string SubmissionChannel { get; set; } = "ManualTaRMS";
    public DateTime? SubmittedAt { get; set; }
    public Guid? SubmittedBy { get; set; }
    public string? SubmissionReference { get; set; }
    public string? SubmissionEvidenceReference { get; set; }
    public DateTime? AcknowledgedAt { get; set; }
    public string? AcknowledgementReference { get; set; }
    public string? AcknowledgementEvidenceReference { get; set; }
    public DateTime? PaymentConfirmedAt { get; set; }
    public string? PaymentReference { get; set; }
    public decimal? PaymentAmount { get; set; }
    public string? PaymentCurrency { get; set; }
    public string? PaymentEvidenceReference { get; set; }
}
