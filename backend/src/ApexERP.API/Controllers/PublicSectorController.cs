using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ApexERP.Application.Security;
using ApexERP.API.Authorization;
using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.API.Controllers
{
    public record CreateFundCentreRequest(string Code, string Name, FundCentreLevel Level, Guid? ParentId, int FinancialYear, decimal AppropriationAmount, decimal CarriedForward);
    public record CreateBudgetAllocationRequest(Guid FundCentreId, Guid GlAccountId, Guid? CostCentreId, int FinancialYear, decimal Amount);

    public record CreateBudgetVersionLineRequest(Guid FundCentreId, Guid GlAccountId, Guid? CostCentreId,
        string Description, string ClassificationCode, decimal Amount, string? NoteReference = null,
        string? TreasuryClassificationCode = null);
    public record CreateBudgetVersionRequest(int FinancialYear, PublicSectorBudgetVersionKind Kind, string Currency,
        AccountingBasis AccountingBasis, string ClassificationBasis, string EntityScope, DateTime PeriodStart,
        DateTime PeriodEnd, string AuthorityReference, string? AmendmentReason,
        IReadOnlyCollection<CreateBudgetVersionLineRequest> Lines,
        PublicSectorBudgetAmendmentNature? AmendmentNature = null);
    public record CreateBudgetVarianceExplanationRequest(Guid BudgetVersionId, Guid BudgetVersionLineId,
        string Explanation, string EvidenceReference, string? CommentReference = null);
    public record ReviewBudgetVarianceExplanationRequest(bool Accepted, string? ReviewNote);
    public record CreateBudgetReconciliationRequest(int FinancialYear, PublicSectorBudgetReconciliationType Type,
        string Description, string StatementSection, decimal OperatingAmount, decimal InvestingAmount,
        decimal FinancingAmount, string SupportingReference, decimal RevenueAmount = 0m, decimal ExpenseAmount = 0m,
        bool IsNoDifferenceAttestation = false, Guid? BudgetVersionId = null,
        DateTime? StatementPeriodStart = null, DateTime? StatementPeriodEnd = null, string? StatementEntityScope = null);
    public record CreateAutomaticBudgetReconciliationRequest(int FinancialYear, Guid BudgetVersionId,
        PublicSectorBudgetReconciliationType Type, string StatementSection, string Description,
        string SupportingReference, DateTime StatementPeriodStart, DateTime StatementPeriodEnd,
        string StatementEntityScope);
    public record CreateBudgetStatementIssueRequest(int FinancialYear, DateTime? StatementPeriodStart,
        DateTime? StatementPeriodEnd, string? StatementEntityScope, string TemplateAuthorityReference,
        string TemplateVersion, string? IssueReference = null);
    public record ReviewBudgetStatementIssueRequest(string TemplateVerificationReference, string ReviewNote);
    public record ApproveBudgetStatementIssueRequest(string ApprovalReference, string ApprovalNote);
    public record PublishBudgetStatementIssueRequest(string PublicationReference, string PublisherNote);
    public sealed record BudgetStatementIssueDocument(Guid Id, int FinancialYear, Guid BudgetVersionId,
        DateTime StatementPeriodStart, DateTime StatementPeriodEnd, string StatementEntityScope,
        string Currency, string AccountingBasis, string TemplateAuthorityReference, string TemplateVersion,
        string TemplateReferenceStatus, string IssueReference, string SnapshotJson, string SnapshotSha256,
        string Status, Guid PreparedBy, DateTime PreparedAt, Guid? ReviewedBy, DateTime? ReviewedAt,
        Guid? ApprovedBy, DateTime? ApprovedAt, Guid? IssuedBy, DateTime? IssuedAt,
        string? TemplateVerificationReference = null, string? ReviewerNote = null,
        string? ApprovalReference = null, string? ApproverNote = null,
        string? PublicationReference = null, string? PublisherNote = null);
    public record CreateAutomaticCashFlowBudgetReconciliationRequest(int FinancialYear, Guid BudgetVersionId,
        string StatementSection, string SupportingReference);
    public record CreateBudgetExecutionActualReversalRequest(string Reason, Guid? ExternalCashbookReversalTransactionId = null);
    public record CreateBudgetExecutionActualRequest(Guid BudgetVersionId, Guid BudgetVersionLineId,
        PublicSectorBudgetActualEventKind EventKind, PublicSectorBudgetActualSourceKind SourceKind,
        Guid SourceRecordId, DateTime EffectiveDate, CashFlowCategory CashFlowSection);
    public record CreateCashPeriodAttestationRequest(Guid BudgetVersionId, string EvidenceReference);
    public record CreateTaxAccountMappingRequest(TaxType TaxType, string Purpose, Guid? TaxCodeId, Guid GlAccountId, DateTime EffectiveFrom, DateTime? EffectiveTo);
    public record CreateTaxBudgetPolicyRequest(TaxType TaxType, Guid? TaxCodeId, TaxBudgetTreatment Treatment,
        Guid? BudgetGlAccountId, Guid? FundCentreId, Guid? CostCentreId, DateTime EffectiveFrom, DateTime? EffectiveTo);
    public record TaxRemittanceComponentRequest(Guid InvoiceId, Guid TaxComponentId, decimal AmountApplied);

    public record CreateExpectedCashSourceRequest(Guid BudgetVersionId, string SourceKind, string SourceCode, string SourceName, string? SourceIdentifier, bool IsRequired, DateTime EffectiveFrom, DateTime EffectiveTo,
        string? ExternalSourceSystemCode = null, string? ExternalLedgerIdentifier = null, string? ExternalAccountCode = null,
        string? ExternalCurrency = null, bool? ExternalCreditsIncreaseBalance = null, string? SourceOwnerName = null,
        string? SourceOwnerRole = null, string? SourceOwnerWorkContact = null,
        string? SourceOwnerAuthorityEvidenceReference = null);
    public record CreateCashSourceSubmissionRequest(Guid ExpectedCashSourceId, int RecordCount,
        decimal ControlTotal, decimal OpeningBalance, decimal ClosingBalance, string Currency,
        string EvidenceReference, string? RevisionReason);
    public record ReviewCashSourceSubmissionRequest(bool Accepted, string? ReviewNote);
    public record CreateCashSourceReconciliationLineRequest(Guid SourceRecordId, string SourceReference,
        Guid? BudgetExecutionActualId, bool IsExcluded, string? ExclusionReason);
    public record ReviewCashSourceRecordReconciliationRequest(bool Accepted, string? ReviewNote);
    public record CreateExpectedCashSourceRegisterAttestationRequest(Guid BudgetVersionId, int ExpectedSourceCount,
        string EntityScope, string EvidenceReference);
    public record ReviewExpectedCashSourceRegisterAttestationRequest(bool Accepted, string? ReviewNote);

    public record CommitRequest(Guid FundCentreId, Guid PurchaseOrderId, decimal Amount, bool AllowOverride, string? OverrideReason = null);
    public record AdjustCommitmentRequest(Guid CommitmentId, decimal AmountDelta, string Reason, string AuthorityEvidenceReference, string IdempotencyKey);
    public record SubmitBudgetOverrideApprovalRequest(Guid FundCentreId, Guid PurchaseOrderId, decimal Amount, string Reason);
    public record CreateTenderRequest(string Title, string? Specifications, DateTime SubmissionDeadline,
        DateOnly GazettePublicationDate, string ProcurementScope, DateTime OpeningDateTime,
        string OpeningLocation, string BiddingDocumentsOpeningClauseReference,
        string ProcurementCategory, decimal EstimatedPrice, string EstimateCurrency,
        decimal EstimateToUsdRate, bool EstimateNetOfTaxesAndDuties,
        bool EstimateIncludesOptionsAndRenewals, bool EstimateIncludesAllLots,
        bool EstimateNoThresholdAvoidanceAttested, string EstimateBasisEvidenceReference,
        string? FxRateSourceReference, DateOnly? FxRateEffectiveDate);
    public record CreateProcurementMethodDocumentDraftRequest(string MethodCode, string MethodName,
        string ProcurementCategory, string ProcurementScope, int MinimumWorkingDays,
        string StandardDocumentReference, string StandardDocumentVersion, string StandardDocumentSha256,
        string LegalAuthorityReference, string SourceEvidenceReference, DateOnly EffectiveFrom,
        DateOnly? EffectiveTo, string IdempotencyKey);
    public record ApproveProcurementMethodDocumentRequest(string ApprovalEvidenceReference);
    public record SelectProcurementMethodDocumentRequest(string MethodCode, int Version);
    public record CreateProcurementCalendarDraftRequest(int Year, int Version, string SourceReference,
        string SourceUrl, bool CompletenessAttested, IReadOnlyList<ZimbabwePublicHoliday> Holidays);
    public record CalculatePrequalificationDeadlineRequest(DateOnly GazettePublicationDate);
    public record IssuePrequalificationNoticeRequest(DateOnly GazettePublicationDate,
        string NoticeReference, string CriteriaReference, string NoticeEvidenceReference, string IdempotencyKey);
    public record SubmitPrequalificationApplicationRequest(Guid VendorId, string ApplicationReference,
        DateTime SubmittedAtUtc, string EvidenceReference, string IdempotencyKey);
    public record DeterminePrequalificationApplicationRequest(Guid ApplicationEventId, bool Accepted,
        string Reason, string AuthorityEvidenceReference, string IdempotencyKey);
    public record BackfillLegacyTenderScheduleRequest(DateOnly GazettePublicationDate, string ProcurementScope,
        DateTimeOffset ProposedClosingDateTime, DateTimeOffset ScheduledOpeningDateTime,
        string ScheduledOpeningLocation, string BiddingDocumentsOpeningClauseReference,
        string ProcurementCategory, decimal EstimatedPrice, string EstimateCurrency, decimal EstimateToUsdRate,
        bool EstimateNetOfTaxesAndDuties, bool EstimateIncludesOptionsAndRenewals,
        bool EstimateIncludesAllLots, bool EstimateNoThresholdAvoidanceAttested,
        string EstimateBasisEvidenceReference, string? FxRateSourceReference, DateOnly? FxRateEffectiveDate,
        string PublishedScheduleEvidenceReference, string IdempotencyKey);
    public record RecordEvaluationCommitteeAppointmentRequest(string AppointmentReference,
        string AppointmentDocumentSha256, DateOnly AppointmentDate,
        string AppointingOfficerAuthorityEvidenceReference,
        IReadOnlyList<ProcurementEvaluationCommitteeMember> Members, string IdempotencyKey);
    public record RecordPmuEvaluationRouteRequest(string PmuUnitReference,
        string EvaluationBasisReference, string AccountingOfficerAuthorityEvidenceReference,
        IReadOnlyList<Guid> PmuEvaluationMemberUserIds, string IdempotencyKey);
    public record AmendEvaluationCommitteeAppointmentRequest(Guid SupersedesAppointmentEventId,
        string AmendmentReason, string AppointmentReference, string AppointmentDocumentSha256,
        DateOnly AppointmentDate, string AppointingOfficerAuthorityEvidenceReference,
        IReadOnlyList<ProcurementEvaluationCommitteeMember> Members, string IdempotencyKey);
    public record RecordEvaluationCommitteeMemberRecusalRequest(Guid MemberUserId, string Reason,
        string ConflictDeclarationEvidenceReference, string RecusalEvidenceReference,
        string AccountingOfficerAuthorityEvidenceReference, string IdempotencyKey);
    public record SubmitEvaluationReportAttestationRequest(Guid FileProposalEventId, string CriteriaVersion,
        string CriteriaEvidenceReference, string ResponsivenessAssessmentEvidenceReference,
        string ArithmeticCorrectionsEvidenceReference, string CurrencyConversionEvidenceReference,
        string SignatureEvidenceReference, Guid RecommendedVendorId, string IdempotencyKey);
    public record ReviewEvaluationReportAttestationRequest(bool Accepted, string ReviewReason,
        string ReviewEvidenceReference, string IdempotencyKey);
    public record ProposeProcurementFileRequest(string DocumentType, string DocumentReference,
        string Title, int VersionNumber, string Sha256, DateOnly DocumentDate, string Confidentiality,
        string RetentionScheduleReference, string StorageEvidenceReference, string StorageProviderCode, string IdempotencyKey);
    public record RecordProcurementRetentionScheduleRequest(string ScheduleReference, string DocumentType,
        int RetentionDays, DateOnly EffectiveFrom, DateOnly? EffectiveTo,
        string LegalAuthorityReference, string AuthorityEvidenceReference, string AuthorityVerifierProviderCode, string IdempotencyKey);
    public record PlaceProcurementLegalHoldRequest(string HoldReference, string Reason,
        string AuthorityEvidenceReference, string? DocumentReference, string AuthorityVerifierProviderCode, string IdempotencyKey);
    public record ReleaseProcurementLegalHoldRequest(string ReleaseReason,
        string AuthorityEvidenceReference, string AuthorityVerifierProviderCode, string IdempotencyKey);
    public record DisposeProcurementFileRequest(string Reason, string AuthorityEvidenceReference,
        string AuthorityVerifierProviderCode, string IdempotencyKey);
    public record ReviewProcurementFileRequest(Guid ProposalEventId, bool Accepted,
        string ReviewReason, string ReviewerAuthorityEvidenceReference, string AuthorityVerifierProviderCode, string IdempotencyKey);
    public record SubmitBidRequest(Guid VendorId, decimal PriceAmount);
    public record ScoreBidRequest(decimal PriceScore, decimal TechnicalScore, decimal LocalContentScore, decimal PriceWeight, decimal TechnicalWeight, decimal LocalContentWeight);
    public record AwardTenderRequest(Guid WinningVendorId, string Justification);
    public record SubmitTenderAwardApprovalRequest(Guid WinningVendorId);
    public record ResubmitRejectedTenderAwardRequest(Guid WinningVendorId, Guid RejectedWorkflowId, string ResubmissionReason);
    public record IssueProposedAwardNoticeRequest(Guid WinningBidId, string NoticeReference,
        IReadOnlyCollection<ProposedAwardRecipient> Recipients, string IdempotencyKey);
    public record RecordOpeningMinutesRequest(Guid RequestingVendorId, string RequestReference,
        DateTime ReceivedAtUtc, string EvidenceReference, string IdempotencyKey);
    public record FulfilOpeningMinutesRequest(Guid RequestEventId, DateTime SuppliedAtUtc,
        string ResponseReference, string EvidenceReference, string IdempotencyKey);
    public record RecordStandstillInformationRequest(Guid RequestingVendorId, string RequestReference,
        DateTime ReceivedAtUtc, string EvidenceReference, string IdempotencyKey);
    public record DetermineStandstillInformationRequest(Guid RequestEventId, bool ExtendsStandstill,
        string DeterminationReason, string AuthorityEvidenceReference, string IdempotencyKey);
    public record RecordStandstillInformationResponse(Guid RequestEventId, DateTime SuppliedAtUtc,
        string ResponseReference, string EvidenceReference, string IdempotencyKey);
    public record RecordProcurementChallenge(Guid ChallengingVendorId, string ChallengeReference,
        DateTime FiledAtUtc, string Grounds, string EvidenceReference, string IdempotencyKey);
    public record DetermineProcurementChallenge(Guid ChallengeEventId, bool SuspendsExecution,
        string DeterminationReason, string AuthorityEvidenceReference, string IdempotencyKey);
    public record LiftProcurementChallengeHold(Guid ChallengeEventId, string LiftReason,
        string AuthorityEvidenceReference, string IdempotencyKey);
    public record RecordProcurementContractDraft(Guid WinningBidId, string ContractReference,
        int ContractVersion, string DocumentSha256, decimal ContractValue, string Currency,
        DateOnly ContractStartDate, DateOnly ContractEndDate, decimal RequiredSecurityAmount,
        string IdempotencyKey);
    public record VerifyProcurementPerformanceSecurity(Guid ContractDraftEventId, string InstrumentType,
        string InstrumentReference, string IssuingInstitution, decimal SecuredAmount, string Currency,
        DateOnly ExpiryDate, string EvidenceReference, string IdempotencyKey);
    public record AttestPerformanceSecurityIssuerVerification(Guid ContractDraftEventId,
        string InstrumentReference, string IssuingInstitution, string VerificationChannel,
        string IssuerContact, string ConfirmationEvidenceReference, string IdempotencyKey);
    public record ExecuteProcurementContract(Guid ContractDraftEventId, string ExecutedDocumentSha256,
        string SignedContractEvidenceReference, string SignatoryName, string SignatoryRole,
        string SignatoryAuthorityEvidenceReference, string IdempotencyKey);
    public record ProposeProcurementContractAmendment(Guid ContractExecutionEventId, string AmendmentReference,
        string Reason, string DocumentSha256, decimal RevisedContractValue, DateOnly RevisedContractEndDate,
        string ApprovalAuthorityEvidenceReference, string PerformanceSecurityRevalidationEvidenceReference,
        string IdempotencyKey);
    public record ReviewProcurementContractAmendment(Guid ProposalEventId, bool Accepted,
        string ReviewReason, string ReviewerAuthorityEvidenceReference, string IdempotencyKey);
    public record ProposeContractPurchaseOrderLink(Guid ContractExecutionEventId, Guid PurchaseOrderId,
        string ApprovalAuthorityEvidenceReference, string IdempotencyKey);
    public record ReviewContractPurchaseOrderLink(Guid ProposalEventId, bool Accepted,
        string ReviewReason, string ReviewerAuthorityEvidenceReference, string IdempotencyKey);
    public record ProposePurchaseOrderChangeOrder(Guid ContractAmendmentExecutionEventId,
        Guid AcceptedLinkProposalEventId, Guid PurchaseOrderId,
        IReadOnlyCollection<ProcurementPurchaseOrderChangeLine> Lines, string Reason,
        string DocumentSha256, string ApprovalAuthorityEvidenceReference, string IdempotencyKey);
    public record ReviewPurchaseOrderChangeOrder(Guid ProposalEventId, bool Accepted,
        string ReviewReason, string ReviewerAuthorityEvidenceReference, string IdempotencyKey);
    public record ExecutePurchaseOrderChangeOrder(Guid ProposalEventId, string ExecutedDocumentSha256,
        string SignedChangeOrderEvidenceReference, string SignatoryName, string SignatoryRole,
        string SignatoryAuthorityEvidenceReference, Guid? BudgetOverrideWorkflowId, string IdempotencyKey);

    public record ProposeProcurementPaymentMilestone(Guid ContractBasisEventId,
        Guid AcceptedLinkProposalEventId, string MilestoneReference, string Description,
        decimal Amount, string Currency, DateOnly DueDate, string IdempotencyKey);
    public record ReviewProcurementPaymentMilestone(Guid ProposalEventId, bool Accepted,
        string ReviewReason, string ReviewerAuthorityEvidenceReference, string IdempotencyKey);
    public record CertifyProcurementPaymentMilestone(Guid ProposalEventId, Guid ApInvoiceId,
        string CertificationEvidenceReference, string IdempotencyKey);
    public record ExecuteProcurementContractAmendment(Guid ProposalEventId, string ExecutedDocumentSha256,
        string SignedAmendmentEvidenceReference, string SignatoryName, string SignatoryRole,
        string SignatoryAuthorityEvidenceReference, string IdempotencyKey);
    public record RecordProcurementAwardPublication(DateTime PublishedAtUtc, string PublicationChannel,
        string PublicationReference, string PublicationEvidenceReference, string PublishedContentSha256,
        string? PublicUrl, bool SameMannerAsOriginalConfirmed, DateTime AuthorityCopySentAtUtc,
        string AuthoritySubmissionReference, string AuthoritySubmissionEvidenceReference, string IdempotencyKey);
    public record ReviewProcurementAwardPublication(Guid PublicationEventId, bool Accepted,
        string ReviewReason, string ReviewerAuthorityEvidenceReference, string IdempotencyKey);
    public record CorrectProcurementAwardPublication(Guid SupersededPublicationEventId,
        DateTime PublishedAtUtc, string PublicationChannel, string PublicationReference,
        string PublicationEvidenceReference, string PublishedContentSha256, string? PublicUrl,
        bool SameMannerAsOriginalConfirmed, DateTime AuthorityCopySentAtUtc,
        string AuthoritySubmissionReference, string AuthoritySubmissionEvidenceReference,
        string CorrectionReason, string AuthorityCorrectionEvidenceReference, string IdempotencyKey);
    public record ReviewProcurementAwardPublicationCorrection(Guid CorrectionEventId, bool Accepted,
        string ReviewReason, string ReviewerAuthorityEvidenceReference, string IdempotencyKey);
    public record RecordScanRequest(string ScannedTagValue, string? ConditionNotes);

    [Route("api/v1/public-sector")]
    public class PublicSectorController : ApiControllerBase
    {
        private readonly ApexErpDbContext _db;
        private readonly PublicSectorService _publicSector;
        private readonly TenderService _tender;
        private readonly ProcurementLifecycleService _procurementLifecycle;
        private readonly ProcurementMethodCatalogueService _procurementMethodCatalogue;
        private readonly ZimbabweProcurementCalendarService _procurementCalendar;
        private readonly AssetVerificationService _assetVerification;
        private readonly ApprovalChainService _approvalChains;
        private readonly CashFlowStatementService _cashFlow;
        private readonly Ifrs18PresentationService? _ifrs18Presentation;
        private readonly ReportingFrameworkProfileService? _frameworkProfiles;
        private readonly AuditService _audit;

        public PublicSectorController(ApexErpDbContext db, PublicSectorService publicSector, TenderService tender,
            AssetVerificationService assetVerification, ApprovalChainService approvalChains,
            ProcurementLifecycleService procurementLifecycle,
            CashFlowStatementService cashFlow, AuditService audit,
            ZimbabweProcurementCalendarService? procurementCalendar = null,
            ProcurementMethodCatalogueService? procurementMethodCatalogue = null,
            Ifrs18PresentationService? ifrs18Presentation = null,
            ReportingFrameworkProfileService? frameworkProfiles = null)
        {
            _db = db;
            _publicSector = publicSector;
            _tender = tender;
            _procurementLifecycle = procurementLifecycle;
            _procurementMethodCatalogue = procurementMethodCatalogue ?? new ProcurementMethodCatalogueService(db, audit);
            _procurementCalendar = procurementCalendar ?? new ZimbabweProcurementCalendarService(db, audit);
            _assetVerification = assetVerification;
            _approvalChains = approvalChains;
            _cashFlow = cashFlow;
            _ifrs18Presentation = ifrs18Presentation;
            _frameworkProfiles = frameworkProfiles;
            _audit = audit;
        }

        // ---- IPSAS 24 tax mapping and budget-treatment controls ----

        [HttpPost("bank-transactions/{id}/tax-remittance-allocations")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> AllocateWhtRemittance(Guid id,
            IReadOnlyCollection<TaxRemittanceComponentRequest> req, CancellationToken ct)
        {
            if (req == null || req.Count == 0 || req.Any(x => x.AmountApplied <= 0m) ||
                req.Select(x => x.TaxComponentId).Distinct().Count() != req.Count)
                return BadRequest(new { error = "Provide unique positive WHT tax-component allocations." });
            return await _db.InTransactionAsync<IActionResult>(async token =>
            {
                // The bank movement is a single-use settlement source. Lock it before the
                // component balances so concurrent requests with disjoint tax components cannot
                // allocate the same outgoing movement twice.
                await _db.AcquireTransactionLockAsync($"bank-transaction:{CompanyId:N}:{id:N}", token);
                foreach (var componentId in req.Select(x => x.TaxComponentId).OrderBy(x => x))
                    await _db.AcquireTransactionLockAsync($"wht-remittance:{CompanyId:N}:{componentId:N}", token);

                var bankTransaction = await _db.BankTransactions.FirstOrDefaultAsync(x =>
                    x.Id == id && x.CompanyId == CompanyId, token);
                if (bankTransaction == null) return NotFound(new { error = "Bank transaction not found." });
                if (!bankTransaction.IsReconciled || !bankTransaction.JournalEntryId.HasValue ||
                    bankTransaction.Debit <= 0m || bankTransaction.Credit != 0m)
                    return BadRequest(new { error = "WHT remittance allocation requires a reconciled outgoing bank transaction with a posted journal." });
                if (await _db.SettlementComponentAllocations.AnyAsync(x =>
                    x.CompanyId == CompanyId && x.SettlementKind == "TX" &&
                    x.SettlementAllocationId == bankTransaction.Id, token))
                    return Conflict(new { error = "This outgoing bank transaction has already been allocated to a WHT remittance; one bank movement cannot settle multiple remittance batches." });
                var remittanceJournal = await _db.JournalEntries.Include(x => x.Lines)
                    .FirstOrDefaultAsync(x => x.Id == bankTransaction.JournalEntryId.Value &&
                        x.CompanyId == CompanyId, token);
                if (remittanceJournal == null || remittanceJournal.Status != JournalStatus.Posted ||
                    remittanceJournal.ReversalOfId.HasValue ||
                    remittanceJournal.EntryDate.Date != bankTransaction.TransactionDate.Date)
                    return BadRequest(new { error = "The bank transaction journal must be an active posted source journal on the exact remittance date." });
                var bankAccount = await _db.BankAccounts.FirstOrDefaultAsync(x =>
                    x.Id == bankTransaction.BankAccountId && x.CompanyId == CompanyId, token);
                if (bankAccount == null)
                    return BadRequest(new { error = "The remittance bank account must belong to this company." });
                var bankLegs = remittanceJournal.Lines.Where(x =>
                    x.GlAccountId == bankAccount.GlAccountId).ToList();
                if (bankLegs.Count != 1 || bankLegs[0].Debit != 0m ||
                    bankLegs[0].Credit != bankTransaction.Debit ||
                    !string.Equals(bankLegs[0].Currency, bankAccount.Currency, StringComparison.OrdinalIgnoreCase) ||
                    bankLegs[0].ExchangeRate <= 0m ||
                    Math.Abs(bankLegs[0].BaseCredit - bankLegs[0].Credit * bankLegs[0].ExchangeRate) > 0.005m ||
                    bankLegs[0].BaseDebit != 0m)
                    return BadRequest(new { error = "The posted bank-account credit must be exactly one correctly signed journal leg in the registered bank-account currency and base amount." });

                var componentIds = req.Select(x => x.TaxComponentId).ToArray();
                var components = await _db.InvoiceTaxComponents.Where(x => x.CompanyId == CompanyId &&
                    x.InvoiceKind == "AP" && componentIds.Contains(x.Id)).ToListAsync(token);
                if (components.Count != componentIds.Length || components.Any(x => x.TaxType != TaxType.WHT || x.TaxCodeId.HasValue))
                    return BadRequest(new { error = "Only code-less AP withholding-tax components can be remitted through this endpoint." });
                var invoiceIds = req.Select(x => x.InvoiceId).Distinct().ToArray();
                var invoices = await _db.ApInvoices.Where(x => x.CompanyId == CompanyId && invoiceIds.Contains(x.Id)).ToListAsync(token);
                if (invoices.Count != invoiceIds.Length || req.Any(item =>
                    components.SingleOrDefault(x => x.Id == item.TaxComponentId)?.InvoiceId != item.InvoiceId))
                    return BadRequest(new { error = "Every WHT component must belong to its stated company AP invoice." });
                if (invoices.Any(x => !string.Equals(x.Currency, bankAccount.Currency, StringComparison.OrdinalIgnoreCase)))
                    return BadRequest(new { error = "WHT remittance and originating AP invoices must use the same currency; cross-currency tax remittance requires separately evidenced conversion." });

                foreach (var component in components)
                {
                    var mapping = await _db.TaxAccountMappings.SingleOrDefaultAsync(x =>
                        x.Id == component.TaxAccountMappingId && x.CompanyId == CompanyId &&
                        x.Purpose == "AP-WHT-PAYABLE" && x.TaxType == TaxType.WHT && !x.TaxCodeId.HasValue &&
                        x.Status == TaxConfigurationStatus.Approved && x.VersionNumber == component.MappingVersionNumber &&
                        x.GlAccountId == component.GlAccountId && x.EffectiveFrom <= invoices.Single(i => i.Id == component.InvoiceId).InvoiceDate &&
                        (!x.EffectiveTo.HasValue || x.EffectiveTo.Value > invoices.Single(i => i.Id == component.InvoiceId).InvoiceDate), token);
                    if (mapping == null)
                        return BadRequest(new { error = "A remitted WHT component lacks its exact approved AP-WHT-PAYABLE account mapping version." });
                    var policy = await _db.PublicSectorTaxBudgetPolicies.Where(x =>
                        x.CompanyId == CompanyId && x.TaxType == TaxType.WHT && !x.TaxCodeId.HasValue &&
                        x.Status == TaxConfigurationStatus.Approved && x.EffectiveFrom <= bankTransaction.TransactionDate &&
                        (!x.EffectiveTo.HasValue || x.EffectiveTo.Value > bankTransaction.TransactionDate))
                        .OrderByDescending(x => x.EffectiveFrom).ThenByDescending(x => x.VersionNumber).FirstOrDefaultAsync(token);
                    if (policy == null)
                        return BadRequest(new { error = "An approved, effective WHT budget-treatment policy is required before remittance allocation." });
                    if (policy.Treatment == TaxBudgetTreatment.IncludeInBudgetActual &&
                        await _db.ApInvoiceLines.CountAsync(x => x.ApInvoiceId == component.InvoiceId, token) != 1)
                        return BadRequest(new { error = "WHT inclusion can follow an AP expense line only for a single-line invoice. Use SeparateClassification or ExcludeFromBudgetActual for multi-line invoices." });
                    if (policy.Treatment == TaxBudgetTreatment.SeparateClassification &&
                        (!policy.BudgetGlAccountId.HasValue || !policy.FundCentreId.HasValue ||
                         !await _db.GlAccounts.AnyAsync(x => x.Id == policy.BudgetGlAccountId.Value && x.CompanyId == CompanyId && x.IsActive && x.IsPostable, token) ||
                         !await _db.FundCentres.AnyAsync(x => x.Id == policy.FundCentreId.Value && x.CompanyId == CompanyId, token) ||
                         (policy.CostCentreId.HasValue && !await _db.CostCentres.AnyAsync(x =>
                             x.Id == policy.CostCentreId.Value && x.CompanyId == CompanyId && x.IsActive, token))))
                        return BadRequest(new { error = "The approved WHT separate classification is no longer valid." });
                    var prior = await _db.SettlementComponentAllocations.Where(x => x.CompanyId == CompanyId &&
                        x.SettlementKind == "TX" && x.TaxComponentId == component.Id)
                        .SumAsync(x => (decimal?)x.AmountApplied, token) ?? 0m;
                    var requestedAmount = req.Where(x => x.TaxComponentId == component.Id).Sum(x => x.AmountApplied);
                    if (prior + requestedAmount > component.Amount)
                        return BadRequest(new { error = "The WHT remittance exceeds the unpaid tax-component balance." });
                }

                if (req.Sum(x => x.AmountApplied) != bankTransaction.Debit)
                    return BadRequest(new { error = "WHT remittance allocations must reconcile exactly to the outgoing bank transaction amount." });
                foreach (var group in components.GroupBy(x => x.GlAccountId))
                {
                    var journalLines = await _db.JournalLines.Where(x => x.JournalEntryId == bankTransaction.JournalEntryId.Value &&
                        x.GlAccountId == group.Key && x.Debit > x.Credit).ToListAsync(token);
                    var amount = req.Where(x => group.Any(c => c.Id == x.TaxComponentId)).Sum(x => x.AmountApplied);
                    if (journalLines.Count != 1 || journalLines[0].Debit - journalLines[0].Credit != amount)
                        return BadRequest(new { error = "Each WHT payable account allocation must match exactly one debit journal line in the remittance journal." });
                }

                foreach (var item in req)
                    _db.SettlementComponentAllocations.Add(new SettlementComponentAllocation
                    {
                        CompanyId = CompanyId, SettlementKind = "TX", SettlementAllocationId = bankTransaction.Id,
                        InvoiceId = item.InvoiceId, ComponentKind = SettlementComponentKind.TaxComponent,
                        TaxComponentId = item.TaxComponentId, AmountApplied = item.AmountApplied
                    });
                await _db.SaveChangesAsync(token);
                return Ok(new { bankTransactionId = id, allocatedAmount = req.Sum(x => x.AmountApplied), componentCount = req.Count });
            }, ct);
        }

        [HttpGet("tax-account-mappings")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetTaxAccountMappings(CancellationToken ct) =>
            Ok(await _db.TaxAccountMappings.Where(x => x.CompanyId == CompanyId).OrderBy(x => x.Purpose)
                .ThenByDescending(x => x.VersionNumber).ToListAsync(ct));

        [HttpPost("tax-account-mappings")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> CreateTaxAccountMapping(CreateTaxAccountMappingRequest req, CancellationToken ct)
        {
            if (req.EffectiveTo.HasValue && req.EffectiveTo.Value <= req.EffectiveFrom)
                return BadRequest(new { error = "The mapping end date must be later than its start date." });
            var expectedType = req.Purpose switch
            {
                "AR-VAT-OUTPUT" => GlAccountType.Liability,
                "AP-VAT-INPUT" => GlAccountType.Asset,
                "AP-WHT-PAYABLE" => GlAccountType.Liability,
                _ => (GlAccountType?)null
            };
            if (!expectedType.HasValue || (req.Purpose == "AP-WHT-PAYABLE" && (req.TaxType != TaxType.WHT || req.TaxCodeId.HasValue)) ||
                (req.Purpose != "AP-WHT-PAYABLE" && (req.TaxType != TaxType.VAT || !req.TaxCodeId.HasValue)))
                return BadRequest(new { error = "Use AR-VAT-OUTPUT/AP-VAT-INPUT with a VAT tax code, or AP-WHT-PAYABLE with WHT and no tax-code ID." });
            var account = await _db.GlAccounts.SingleOrDefaultAsync(x => x.Id == req.GlAccountId &&
                x.CompanyId == CompanyId && x.IsActive && x.IsPostable, ct);
            if (account == null || account.Type != expectedType.Value)
                return BadRequest(new { error = "The selected tax account must be active, postable and of the required GL type." });
            if (req.TaxCodeId.HasValue)
            {
                var taxCode = await _db.TaxCodes.FirstOrDefaultAsync(x => x.Id == req.TaxCodeId.Value &&
                    x.CompanyId == CompanyId && x.Type == req.TaxType && x.IsActive, ct);
                if (taxCode == null || req.EffectiveFrom < taxCode.EffectiveFrom ||
                    (taxCode.EffectiveTo.HasValue && (!req.EffectiveTo.HasValue || req.EffectiveTo.Value > taxCode.EffectiveTo.Value)))
                    return BadRequest(new { error = "The mapping period must fall within the active, company-owned tax code's effective period." });
            }
            var version = (await _db.TaxAccountMappings.Where(x => x.CompanyId == CompanyId &&
                x.Purpose == req.Purpose && x.TaxCodeId == req.TaxCodeId).Select(x => (int?)x.VersionNumber).MaxAsync(ct) ?? 0) + 1;
            var mapping = new TaxAccountMapping
            {
                CompanyId = CompanyId, TaxType = req.TaxType, Purpose = req.Purpose, TaxCodeId = req.TaxCodeId,
                GlAccountId = req.GlAccountId, VersionNumber = version, EffectiveFrom = req.EffectiveFrom,
                EffectiveTo = req.EffectiveTo, Status = TaxConfigurationStatus.Draft, CreatedBy = UserId
            };
            _db.TaxAccountMappings.Add(mapping);
            await _db.SaveChangesAsync(ct);
            return Ok(mapping);
        }

        [HttpPost("tax-account-mappings/{id}/submit")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> SubmitTaxAccountMapping(Guid id, CancellationToken ct)
        {
            var mapping = await _db.TaxAccountMappings.FirstOrDefaultAsync(x => x.Id == id && x.CompanyId == CompanyId, ct);
            if (mapping == null) return NotFound(new { error = "Tax account mapping not found." });
            if (mapping.Status != TaxConfigurationStatus.Draft) return BadRequest(new { error = "Only draft mappings can be submitted." });
            var workflow = await _approvalChains.SubmitForApprovalAsync(CompanyId, "Ipsas24TaxAccountMapping",
                mapping.Id, "TaxAccountMappings", UserId, 0m, null,
                $"Approve {mapping.Purpose} tax-account mapping version {mapping.VersionNumber}.", ct);
            mapping.Status = TaxConfigurationStatus.PendingApproval;
            mapping.ApprovalWorkflowId = workflow.Id;
            mapping.SubmittedBy = UserId;
            mapping.SubmittedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return Ok(mapping);
        }

        [HttpPost("tax-account-mappings/{id}/finalise-approval")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> FinaliseTaxAccountMapping(Guid id, CancellationToken ct)
        {
            var mapping = await _db.TaxAccountMappings.FirstOrDefaultAsync(x => x.Id == id && x.CompanyId == CompanyId, ct);
            if (mapping == null) return NotFound(new { error = "Tax account mapping not found." });
            if (mapping.Status != TaxConfigurationStatus.PendingApproval || !mapping.ApprovalWorkflowId.HasValue ||
                mapping.SubmittedBy == UserId)
                return BadRequest(new { error = "An independent approver must finalise a submitted mapping." });
            var workflow = await _db.WorkflowRequests.FirstOrDefaultAsync(x => x.Id == mapping.ApprovalWorkflowId &&
                x.CompanyId == CompanyId, ct);
            if (workflow?.Status != WorkflowStatus.Approved || workflow.RequestType != "Ipsas24TaxAccountMapping" ||
                workflow.ReferenceId != mapping.Id || workflow.SubmittedBy != mapping.SubmittedBy)
                return BadRequest(new { error = "The linked independent approval workflow is not approved for this mapping." });
            mapping.Status = TaxConfigurationStatus.Approved;
            mapping.ApprovedBy = UserId;
            mapping.ApprovedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return Ok(mapping);
        }

        [HttpGet("tax-budget-policies")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetTaxBudgetPolicies(CancellationToken ct) =>
            Ok(await _db.PublicSectorTaxBudgetPolicies.Where(x => x.CompanyId == CompanyId)
                .OrderBy(x => x.TaxType).ThenByDescending(x => x.VersionNumber).ToListAsync(ct));

        [HttpPost("tax-budget-policies")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> CreateTaxBudgetPolicy(CreateTaxBudgetPolicyRequest req, CancellationToken ct)
        {
            if (req.EffectiveTo.HasValue && req.EffectiveTo.Value <= req.EffectiveFrom)
                return BadRequest(new { error = "The policy end date must be later than its start date." });
            if (!Enum.IsDefined(req.TaxType) || !Enum.IsDefined(req.Treatment) ||
                req.TaxType is not (TaxType.VAT or TaxType.WHT))
                return BadRequest(new { error = "IPSAS 24 tax policy currently supports VAT and WHT only, with defined treatment values." });
            if ((req.TaxType == TaxType.VAT && !req.TaxCodeId.HasValue) ||
                (req.TaxType == TaxType.WHT && req.TaxCodeId.HasValue))
                return BadRequest(new { error = "VAT policy must identify its tax code; WHT policy must use the code-less WHT component until a supplier WHT tax-code link is implemented." });
            if (req.TaxCodeId.HasValue)
            {
                var taxCode = await _db.TaxCodes.FirstOrDefaultAsync(x => x.Id == req.TaxCodeId &&
                    x.CompanyId == CompanyId && x.Type == req.TaxType && x.IsActive, ct);
                if (taxCode == null || req.EffectiveFrom < taxCode.EffectiveFrom ||
                    (taxCode.EffectiveTo.HasValue && (!req.EffectiveTo.HasValue || req.EffectiveTo.Value > taxCode.EffectiveTo.Value)))
                    return BadRequest(new { error = "The policy effective period must fall within its active tax code's effective period." });
            }
            if (req.Treatment != TaxBudgetTreatment.SeparateClassification &&
                (req.BudgetGlAccountId.HasValue || req.FundCentreId.HasValue || req.CostCentreId.HasValue))
                return BadRequest(new { error = "Budget GL/Fund Centre/cost-centre dimensions are only permitted for SeparateClassification treatment." });
            if (req.Treatment == TaxBudgetTreatment.SeparateClassification)
            {
                if (!req.BudgetGlAccountId.HasValue || !req.FundCentreId.HasValue)
                    return BadRequest(new { error = "Separate classification requires an explicit budget GL account and Fund Centre." });
                if (!await _db.GlAccounts.AnyAsync(x => x.Id == req.BudgetGlAccountId && x.CompanyId == CompanyId &&
                    x.IsActive && x.IsPostable, ct) ||
                    !await _db.FundCentres.AnyAsync(x => x.Id == req.FundCentreId && x.CompanyId == CompanyId, ct) ||
                    (req.CostCentreId.HasValue && !await _db.CostCentres.AnyAsync(x =>
                        x.Id == req.CostCentreId.Value && x.CompanyId == CompanyId && x.IsActive, ct)))
                    return BadRequest(new { error = "The separate budget GL account, Fund Centre and optional cost centre must belong to this company and be active/valid." });
            }
            var version = (await _db.PublicSectorTaxBudgetPolicies.Where(x => x.CompanyId == CompanyId &&
                x.TaxType == req.TaxType && x.TaxCodeId == req.TaxCodeId).Select(x => (int?)x.VersionNumber).MaxAsync(ct) ?? 0) + 1;
            var policy = new PublicSectorTaxBudgetPolicy
            {
                CompanyId = CompanyId, TaxType = req.TaxType, TaxCodeId = req.TaxCodeId,
                Treatment = req.Treatment, BudgetGlAccountId = req.BudgetGlAccountId,
                FundCentreId = req.FundCentreId, CostCentreId = req.CostCentreId,
                VersionNumber = version, EffectiveFrom = req.EffectiveFrom, EffectiveTo = req.EffectiveTo,
                Status = TaxConfigurationStatus.Draft, CreatedBy = UserId
            };
            _db.PublicSectorTaxBudgetPolicies.Add(policy);
            await _db.SaveChangesAsync(ct);
            return Ok(policy);
        }

        [HttpPost("tax-budget-policies/{id}/submit")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> SubmitTaxBudgetPolicy(Guid id, CancellationToken ct)
        {
            var policy = await _db.PublicSectorTaxBudgetPolicies.FirstOrDefaultAsync(x => x.Id == id && x.CompanyId == CompanyId, ct);
            if (policy == null) return NotFound(new { error = "Tax budget policy not found." });
            if (policy.Status != TaxConfigurationStatus.Draft) return BadRequest(new { error = "Only draft policies can be submitted." });
            var workflow = await _approvalChains.SubmitForApprovalAsync(CompanyId, "Ipsas24TaxBudgetPolicy",
                policy.Id, "PublicSectorTaxBudgetPolicies", UserId, 0m, policy.FundCentreId,
                $"Approve IPSAS 24 tax budget treatment {policy.TaxType}/{policy.TaxCodeId} version {policy.VersionNumber}.", ct);
            policy.Status = TaxConfigurationStatus.PendingApproval;
            policy.ApprovalWorkflowId = workflow.Id;
            policy.SubmittedBy = UserId;
            policy.SubmittedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return Ok(policy);
        }

        [HttpPost("tax-budget-policies/{id}/finalise-approval")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> FinaliseTaxBudgetPolicy(Guid id, CancellationToken ct)
        {
            var policy = await _db.PublicSectorTaxBudgetPolicies.FirstOrDefaultAsync(x => x.Id == id && x.CompanyId == CompanyId, ct);
            if (policy == null) return NotFound(new { error = "Tax budget policy not found." });
            if (policy.Status != TaxConfigurationStatus.PendingApproval || !policy.ApprovalWorkflowId.HasValue ||
                policy.SubmittedBy == UserId)
                return BadRequest(new { error = "An independent approver must finalise a submitted policy." });
            var workflow = await _db.WorkflowRequests.FirstOrDefaultAsync(x => x.Id == policy.ApprovalWorkflowId &&
                x.CompanyId == CompanyId, ct);
            if (workflow?.Status != WorkflowStatus.Approved || workflow.RequestType != "Ipsas24TaxBudgetPolicy" ||
                workflow.ReferenceId != policy.Id || workflow.SubmittedBy != policy.SubmittedBy)
                return BadRequest(new { error = "The linked independent approval workflow is not approved for this policy." });
            policy.Status = TaxConfigurationStatus.Approved;
            policy.ApprovedBy = UserId;
            policy.ApprovedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return Ok(policy);
        }

        // ---- Fund Centres & Commitments ----

        [HttpGet("fund-centres")]
        public async Task<IActionResult> GetFundCentres([FromQuery] int? year)
        {
            var q = _db.FundCentres.Where(f => f.CompanyId == CompanyId);
            if (year.HasValue) q = q.Where(f => f.FinancialYear == year.Value);
            return Ok(await q.OrderBy(f => f.Code).ToListAsync());
        }

        [HttpPost("fund-centres")]
        public async Task<IActionResult> CreateFundCentre(CreateFundCentreRequest req)
        {
            try
            {
                var fc = await _publicSector.CreateFundCentreAsync(CompanyId, req.Code, req.Name, req.Level, req.ParentId, req.FinancialYear, req.AppropriationAmount, req.CarriedForward);
                return Ok(fc);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/evaluation-committee/amendment")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> AmendEvaluationCommitteeAppointment(Guid id,
            AmendEvaluationCommitteeAppointmentRequest req, CancellationToken ct)
        {
            try
            {
                return Ok(await _procurementLifecycle.AmendEvaluationCommitteeAppointmentAsync(CompanyId, id,
                    req.SupersedesAppointmentEventId, req.AmendmentReason, req.AppointmentReference,
                    req.AppointmentDocumentSha256, req.AppointmentDate,
                    req.AppointingOfficerAuthorityEvidenceReference, req.Members, UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/evaluation-committee/recusal")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> RecordEvaluationCommitteeMemberRecusal(Guid id,
            RecordEvaluationCommitteeMemberRecusalRequest req, CancellationToken ct)
        {
            try
            {
                return Ok(await _procurementLifecycle.RecordEvaluationCommitteeMemberRecusalAsync(CompanyId, id,
                    req.MemberUserId, req.Reason, req.ConflictDeclarationEvidenceReference,
                    req.RecusalEvidenceReference, req.AccountingOfficerAuthorityEvidenceReference,
                    UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpGet("fund-centres/{id}/utilization")]
        public async Task<IActionResult> GetUtilization(Guid id)
        {
            try { return Ok(await _publicSector.GetBudgetUtilizationAsync(CompanyId, id)); }
            catch (InvalidOperationException ex) { return NotFound(new { error = ex.Message }); }
        }

        [HttpGet("fund-centres/{id:guid}/reconciliation")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetFundCentreReconciliation(Guid id, CancellationToken ct)
        {
            try { return Ok(await _publicSector.GetFundCentreReconciliationAsync(CompanyId, id, ct)); }
            catch (InvalidOperationException ex) { return NotFound(new { error = ex.Message }); }
        }

        [HttpGet("fund-centres/utilization")]
        public async Task<IActionResult> GetAllUtilization([FromQuery] int year) => Ok(await _publicSector.GetAllBudgetUtilizationAsync(CompanyId, year));

        [HttpGet("commitments/{id:guid}/ledger")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetCommitmentLedger(Guid id, [FromQuery] int page = 1,
            [FromQuery] int pageSize = 100, CancellationToken ct = default)
        {
            try { return Ok(await _publicSector.GetCommitmentLedgerAsync(CompanyId, id, ct, page, pageSize)); }
            catch (InvalidOperationException ex) when (ex.Message.Contains("Commitment not found", StringComparison.Ordinal))
            { return NotFound(new { error = ex.Message }); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        /// <summary>Vote/program/sub-program expenditure reconciled to posted general-ledger actuals.</summary>
        [HttpGet("fund-centres/expenditure-report")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetExpenditureReport([FromQuery] int year)
        {
            try { return Ok(await _publicSector.GetExpenditureReportAsync(CompanyId, year)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpGet("budget-allocations/variance-report")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetBudgetVarianceReport([FromQuery] int year, [FromQuery] Guid? fundCentreId)
        {
            try { return Ok(await _publicSector.GetBudgetVarianceReportAsync(CompanyId, year, fundCentreId)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        /// <summary>
        /// Consolidated public-sector schedule using tenant-configured GL SubType economic
        /// classifications, Vote/Programme/Sub-Programme fund centres and cost-centre objectives.
        /// </summary>
        [HttpGet("budget-allocations/classification-schedule")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetClassificationSchedule([FromQuery] int year, [FromQuery] Guid? fundCentreId,
            CancellationToken ct)
        {
            try { return Ok(await _publicSector.GetClassificationScheduleAsync(CompanyId, year, fundCentreId, ct)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpGet("budget-reconciliations")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetBudgetReconciliations([FromQuery] int year, CancellationToken ct)
        {
            if (year < 2000 || year > 2200) return BadRequest(new { error = "A valid financial year is required." });
            return Ok(await _db.PublicSectorBudgetReconciliations.Where(x =>
                x.CompanyId == CompanyId && x.FinancialYear == year)
                .OrderByDescending(x => x.CreatedAt).ToListAsync(ct));
        }

        [HttpPost("budget-reconciliations")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> CreateBudgetReconciliation(CreateBudgetReconciliationRequest req, CancellationToken ct)
        {
            if (new[] { "Operating", "Investing", "Financing" }.Any(section =>
                string.Equals(section, req.StatementSection, StringComparison.OrdinalIgnoreCase)))
                return BadRequest(new { error = "Cash-flow bridge adjustments must be generated from the current system-calculated candidate, not entered manually." });
            try
            {
                var item = await _publicSector.CreateBudgetReconciliationAsync(CompanyId, req.FinancialYear,
                    req.Type, req.Description, req.StatementSection, req.OperatingAmount,
                    req.InvestingAmount, req.FinancingAmount, req.SupportingReference, UserId, ct,
                    req.RevenueAmount, req.ExpenseAmount, req.IsNoDifferenceAttestation,
                    req.BudgetVersionId, req.StatementPeriodStart, req.StatementPeriodEnd, req.StatementEntityScope);
                return Ok(item);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("budget-reconciliations/automatic")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> CreateAutomaticBudgetReconciliation(
            CreateAutomaticBudgetReconciliationRequest req, CancellationToken ct)
        {
            try
            {
                var item = await _publicSector.CreateAutomaticBudgetReconciliationAsync(CompanyId,
                    req.FinancialYear, req.BudgetVersionId, req.Type, req.StatementSection,
                    req.Description, req.SupportingReference, req.StatementPeriodStart,
                    req.StatementPeriodEnd, req.StatementEntityScope, UserId, ct);
                return Ok(item);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("budget-reconciliations/cash-flow/automatic")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> CreateAutomaticCashFlowBudgetReconciliation(
            CreateAutomaticCashFlowBudgetReconciliationRequest req, CancellationToken ct)
        {
            try
            {
                var item = await _publicSector.CreateAutomaticCashFlowBudgetReconciliationAsync(CompanyId,
                    req.FinancialYear, req.BudgetVersionId, req.StatementSection,
                    req.SupportingReference, UserId, ct);
                return Ok(item);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("budget-reconciliations/{id}/submit-for-approval")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> SubmitBudgetReconciliationForApproval(Guid id, CancellationToken ct)
        {
            try
            {
                var item = await _db.PublicSectorBudgetReconciliations.FirstOrDefaultAsync(x =>
                    x.Id == id && x.CompanyId == CompanyId, ct);
                if (item == null) return NotFound(new { error = "Budget reconciliation row not found." });
                if (item.Status != PublicSectorBudgetReconciliationStatus.Draft)
                    return BadRequest(new { error = "Only a draft reconciliation row can be submitted." });
                var amount = Math.Abs(item.RevenueAmount) + Math.Abs(item.ExpenseAmount) +
                    Math.Abs(item.OperatingAmount) + Math.Abs(item.InvestingAmount) + Math.Abs(item.FinancingAmount);
                var workflow = await _db.InTransactionAsync(async token =>
                {
                    var request = await _approvalChains.SubmitForApprovalAsync(CompanyId,
                        "PublicSectorBudgetReconciliation", item.Id, "PublicSectorBudgetReconciliation",
                        UserId, amount, null, $"Approve IPSAS 24 {item.Type} reconciliation: {item.Description}", token);
                    await _publicSector.MarkBudgetReconciliationPendingAsync(CompanyId, item.Id, request.Id, token);
                    return request;
                }, ct);
                return Ok(workflow);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("budget-reconciliations/{id}/finalise-approval")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> FinaliseBudgetReconciliationApproval(Guid id, CancellationToken ct)
        {
            try { return Ok(await _publicSector.FinaliseBudgetReconciliationApprovalAsync(CompanyId, id, UserId, ct)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("budget-versions")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> CreateBudgetVersion(CreateBudgetVersionRequest req, CancellationToken ct)
        {
            try
            {
                var version = await _publicSector.CreateBudgetVersionAsync(CompanyId, req.FinancialYear, req.Kind,
                    req.Currency, req.AccountingBasis, req.ClassificationBasis, req.EntityScope,
                    req.PeriodStart, req.PeriodEnd, req.AuthorityReference, req.AmendmentReason,
                    req.Lines.Select(x => new PublicSectorService.BudgetVersionLineInput(x.FundCentreId,
                        x.GlAccountId, x.CostCentreId, x.Description, x.ClassificationCode, x.Amount,
                        x.NoteReference, x.TreasuryClassificationCode)).ToArray(),
                    UserId, ct, req.AmendmentNature);
                return Ok(version);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("budget-versions/{id}/submit-for-approval")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> SubmitBudgetVersionForApproval(Guid id, CancellationToken ct)
        {
            try
            {
                var version = await _db.PublicSectorBudgetVersions.Include(x => x.Lines)
                    .FirstOrDefaultAsync(x => x.Id == id && x.CompanyId == CompanyId, ct);
                if (version == null) return NotFound(new { error = "Budget version not found." });
                if (version.Status != PublicSectorBudgetVersionStatus.Draft)
                    return BadRequest(new { error = "Only a draft budget version can be submitted." });
                var total = version.Lines.Sum(x => x.Amount);
                var workflow = await _db.InTransactionAsync(async token =>
                {
                    var request = await _approvalChains.SubmitForApprovalAsync(CompanyId,
                        "PublicSectorBudgetVersion", version.Id, "PublicSectorBudgetVersion", UserId,
                        total, null, $"Approve {version.Kind} public-sector budget version {version.VersionNumber} for FY{version.FinancialYear}.", token);
                    await _publicSector.MarkBudgetVersionPendingAsync(CompanyId, version.Id, request.Id, token);
                    return request;
                }, ct);
                return Ok(workflow);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("budget-versions/{id}/finalise-approval")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> FinaliseBudgetVersionApproval(Guid id, CancellationToken ct)
        {
            try { return Ok(await _publicSector.FinaliseBudgetVersionApprovalAsync(CompanyId, id, UserId, ct)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpGet("budget-versions/approved")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetApprovedBudgetVersions([FromQuery] int year, CancellationToken ct)
        {
            if (year < 2000 || year > 2200) return BadRequest(new { error = "A valid financial year is required." });
            var latest = await _db.PublicSectorBudgetVersions.Include(x => x.Lines)
                .Where(x => x.CompanyId == CompanyId && x.FinancialYear == year &&
                    x.Status == PublicSectorBudgetVersionStatus.Approved && x.AccountingBasis == AccountingBasis.Cash)
                .OrderByDescending(x => x.Kind).ThenByDescending(x => x.VersionNumber)
                .FirstOrDefaultAsync(ct);
            return Ok(latest == null ? Array.Empty<PublicSectorBudgetVersion>() : new[] { latest });
        }

        /// <summary>IPSAS 24 statement: approved original and final budgets, comparable actuals and variance explanations.</summary>
        [HttpGet("budget-versions/comparison")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetBudgetComparison([FromQuery] int year,
            [FromQuery] DateTime? statementPeriodStart, [FromQuery] DateTime? statementPeriodEnd,
            [FromQuery] string? statementEntityScope, CancellationToken ct)
        {
            try { return Ok(await _publicSector.GetBudgetComparisonAsync(CompanyId, year, ct,
                statementPeriodStart, statementPeriodEnd, statementEntityScope)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        private const string BudgetStatementIssueKeyPrefix = "ipsas24.statement.issue:";

        private async Task<(PublicSectorService.BudgetComparisonReport Report, string SnapshotJson, string SnapshotSha256)>
            BuildBudgetStatementIssueSnapshotAsync(Guid companyId, int financialYear,
                DateTime? statementPeriodStart, DateTime? statementPeriodEnd, string? statementEntityScope,
                string templateAuthorityReference, string templateVersion, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(templateAuthorityReference) || string.IsNullOrWhiteSpace(templateVersion))
                throw new InvalidOperationException("A source reference and version for the financial-statement presentation template are required.");
            var report = await _publicSector.GetBudgetComparisonAsync(companyId, financialYear, ct,
                statementPeriodStart, statementPeriodEnd, statementEntityScope);
            if (!report.ComparableActualsAvailable)
                throw new InvalidOperationException("The statement cannot be prepared while comparable actuals or source evidence are incomplete: " + report.ComparabilityMessage);
            if (!report.FinancialStatementReconciliation.Complete)
                throw new InvalidOperationException("The statement cannot be prepared until all calculated basis, timing, entity and presentation differences are independently approved.");
            if (!report.VarianceExplanationsComplete || !report.OriginalToFinalExplanationsComplete)
                throw new InvalidOperationException("All non-zero budget variances and original-to-final budget amendments must be explained and independently approved before statement issue.");

            object? cashFlowBridge = null;
            if (string.Equals(report.AccountingBasis, "Cash", StringComparison.OrdinalIgnoreCase))
            {
                var bridgeAction = await GetBudgetExecutionReconciliation(financialYear, ct);
                if (bridgeAction is not OkObjectResult bridgeOk || bridgeOk.Value == null)
                    throw new InvalidOperationException("The IPSAS 24 cash-flow bridge is not available for statement issue.");
                var reconciledProperty = bridgeOk.Value.GetType().GetProperty("Reconciled");
                if (reconciledProperty?.GetValue(bridgeOk.Value) is not bool reconciled || !reconciled)
                    throw new InvalidOperationException("The IPSAS 24 cash-flow bridge must be source-complete and reconciled to the Statement of Cash Flows before statement issue.");
                cashFlowBridge = bridgeOk.Value;
            }

            // Exclude volatile candidate calculation timestamps from the immutable statement
            // snapshot; candidates are workflow aids, not statement content. Sort every collection
            // whose source query does not promise ordering.
            var stableReport = report with
            {
                Lines = report.Lines.OrderBy(x => x.LineNumber).ThenBy(x => x.FundCentreCode)
                    .ThenBy(x => x.AccountCode).ToArray(),
                Reconciliations = report.Reconciliations.OrderBy(x => x.StatementSection)
                    .ThenBy(x => x.Type).ThenBy(x => x.Id).ToArray(),
                AutomaticReconciliationCandidates = Array.Empty<PublicSectorService.BudgetAutomaticReconciliationCandidate>(),
                VarianceExplanations = report.VarianceExplanations.OrderBy(x => x.BudgetVersionLineId)
                    .ThenBy(x => x.Id).ToArray()
            };
            var snapshot = new
            {
                Report = stableReport,
                CashFlowBridge = cashFlowBridge,
                TemplateAuthorityReference = templateAuthorityReference.Trim(),
                TemplateVersion = templateVersion.Trim(),
                TemplateReferenceStatus = "UserSuppliedNotIndependentlyVerified"
            };
            var snapshotJson = JsonSerializer.Serialize(snapshot);
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(snapshotJson)));
            return (stableReport, snapshotJson, hash);
        }

        [HttpPost("budget-statements/issues")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> CreateBudgetStatementIssue(CreateBudgetStatementIssueRequest req, CancellationToken ct)
        {
            try
            {
                var snapshot = await BuildBudgetStatementIssueSnapshotAsync(CompanyId, req.FinancialYear,
                    req.StatementPeriodStart, req.StatementPeriodEnd, req.StatementEntityScope,
                    req.TemplateAuthorityReference, req.TemplateVersion, ct);
                var issueId = Guid.NewGuid();
                var issueReference = string.IsNullOrWhiteSpace(req.IssueReference)
                    ? $"IPSAS24-{req.FinancialYear}-{issueId.ToString("N")[..8].ToUpperInvariant()}"
                    : req.IssueReference.Trim();
                if (issueReference.Length > 128)
                    throw new InvalidOperationException("The statement issue reference cannot exceed 128 characters.");
                var document = new BudgetStatementIssueDocument(issueId, req.FinancialYear,
                    snapshot.Report.FinalBudgetVersionId ?? snapshot.Report.OriginalBudgetVersionId,
                    snapshot.Report.StatementPeriodStart, snapshot.Report.StatementPeriodEnd,
                    snapshot.Report.FinancialStatementEntityScope, snapshot.Report.Currency,
                    snapshot.Report.AccountingBasis, req.TemplateAuthorityReference.Trim(), req.TemplateVersion.Trim(),
                    "UserSuppliedNotIndependentlyVerified", issueReference, snapshot.SnapshotJson,
                    snapshot.SnapshotSha256, "Draft", UserId, DateTime.UtcNow, null, null, null, null, null, null);
                await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireTransactionLockAsync($"ipsas24-statement-issue-reference:{CompanyId:N}:{issueReference}", token);
                    var existingIssues = await _db.CompanySettings.Where(x => x.CompanyId == CompanyId &&
                        x.Key.StartsWith(BudgetStatementIssueKeyPrefix)).Select(x => x.Value).ToListAsync(token);
                    if (existingIssues.Select(x => JsonSerializer.Deserialize<BudgetStatementIssueDocument>(x))
                        .Any(x => x != null && string.Equals(x.IssueReference, issueReference, StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidOperationException("A statement issue with this reference already exists for the company.");
                    await _db.AcquireTransactionLockAsync($"ipsas24-statement-issue:{CompanyId:N}:{issueId:N}", token);
                    _db.CompanySettings.Add(new CompanySetting
                    {
                        CompanyId = CompanyId,
                        Key = BudgetStatementIssueKeyPrefix + issueId.ToString("N"),
                        Value = JsonSerializer.Serialize(document)
                    });
                    _audit.Record(CompanyId, UserId, "PublicSectorBudgetStatementIssue.DraftCreated",
                        "PublicSector", nameof(BudgetStatementIssueDocument), issueId, null,
                        new { document.FinancialYear, document.BudgetVersionId, document.IssueReference,
                            document.SnapshotSha256, document.TemplateAuthorityReference, document.TemplateVersion });
                    await _db.SaveChangesAsync(token);
                }, ct);
                return Ok(document);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpGet("budget-statements/issues")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> ListBudgetStatementIssues(CancellationToken ct)
        {
            var settings = await _db.CompanySettings.Where(x => x.CompanyId == CompanyId &&
                x.Key.StartsWith(BudgetStatementIssueKeyPrefix)).ToListAsync(ct);
            return Ok(settings.Select(x => JsonSerializer.Deserialize<BudgetStatementIssueDocument>(x.Value))
                .Where(x => x != null).OrderByDescending(x => x!.PreparedAt));
        }

        [HttpGet("budget-statements/issues/{id:guid}")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetBudgetStatementIssue(Guid id, CancellationToken ct)
        {
            var setting = await _db.CompanySettings.FirstOrDefaultAsync(x => x.CompanyId == CompanyId &&
                x.Key == BudgetStatementIssueKeyPrefix + id.ToString("N"), ct);
            if (setting == null) return NotFound();
            return Ok(JsonSerializer.Deserialize<BudgetStatementIssueDocument>(setting.Value));
        }

        private async Task<BudgetStatementIssueDocument> TransitionBudgetStatementIssueAsync(Guid id,
            string expectedStatus, string nextStatus, Guid actorId, string evidenceReference, string note,
            CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(evidenceReference) || string.IsNullOrWhiteSpace(note))
                throw new InvalidOperationException("An evidence reference and decision note are required for every statement issue transition.");
            return await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"ipsas24-statement-issue:{CompanyId:N}:{id:N}", token);
                var setting = await _db.CompanySettings.FirstOrDefaultAsync(x => x.CompanyId == CompanyId &&
                    x.Key == BudgetStatementIssueKeyPrefix + id.ToString("N"), token)
                    ?? throw new InvalidOperationException("IPSAS 24 statement issue record not found.");
                var document = JsonSerializer.Deserialize<BudgetStatementIssueDocument>(setting.Value)
                    ?? throw new InvalidOperationException("IPSAS 24 statement issue record is corrupt.");
                if (document.Status != expectedStatus)
                    throw new InvalidOperationException($"Only a {expectedStatus} statement issue can move to {nextStatus}.");
                if (nextStatus == "Reviewed" && actorId == document.PreparedBy)
                    throw new InvalidOperationException("The statement preparer cannot review their own statement.");
                if (nextStatus == "Approved" && (actorId == document.PreparedBy || actorId == document.ReviewedBy))
                    throw new InvalidOperationException("The statement approver must be independent of both the preparer and reviewer.");
                if (nextStatus == "Issued" && (actorId == document.PreparedBy || actorId == document.ReviewedBy || actorId == document.ApprovedBy))
                    throw new InvalidOperationException("The statement publisher must be independent of the preparer, reviewer and approver.");

                var storedSnapshotHash = Convert.ToHexString(SHA256.HashData(
                    Encoding.UTF8.GetBytes(document.SnapshotJson)));
                if (!string.Equals(storedSnapshotHash, document.SnapshotSha256, StringComparison.Ordinal))
                    throw new InvalidOperationException("The stored statement snapshot has been altered; publication is blocked.");
                var snapshot = await BuildBudgetStatementIssueSnapshotAsync(CompanyId, document.FinancialYear,
                    document.StatementPeriodStart, document.StatementPeriodEnd, document.StatementEntityScope,
                    document.TemplateAuthorityReference, document.TemplateVersion, token);
                var currentBudgetVersionId = snapshot.Report.FinalBudgetVersionId ?? snapshot.Report.OriginalBudgetVersionId;
                if (currentBudgetVersionId != document.BudgetVersionId ||
                    !string.Equals(snapshot.SnapshotSha256, document.SnapshotSha256, StringComparison.Ordinal) ||
                    !string.Equals(snapshot.SnapshotJson, document.SnapshotJson, StringComparison.Ordinal))
                    throw new InvalidOperationException("The approved budget, ledger, certified cash actuals, reconciliations or template reference changed after preparation. Create a new statement issue draft.");

                var now = DateTime.UtcNow;
                var changed = nextStatus switch
                {
                    "Reviewed" => document with
                    {
                        Status = nextStatus, ReviewedBy = actorId, ReviewedAt = now,
                        TemplateReferenceStatus = "IndependentlyVerified",
                        TemplateVerificationReference = evidenceReference.Trim(), ReviewerNote = note.Trim()
                    },
                    "Approved" => document with
                    {
                        Status = nextStatus, ApprovedBy = actorId, ApprovedAt = now,
                        ApprovalReference = evidenceReference.Trim(), ApproverNote = note.Trim()
                    },
                    "Issued" => document with
                    {
                        Status = nextStatus, IssuedBy = actorId, IssuedAt = now,
                        PublicationReference = evidenceReference.Trim(), PublisherNote = note.Trim()
                    },
                    _ => throw new InvalidOperationException("Unsupported statement issue transition.")
                };
                setting.Value = JsonSerializer.Serialize(changed);
                _audit.Record(CompanyId, actorId, $"PublicSectorBudgetStatementIssue.{nextStatus}",
                    "PublicSector", nameof(BudgetStatementIssueDocument), id,
                    new { Status = document.Status, document.SnapshotSha256 },
                    new { changed.Status, changed.ReviewedBy, changed.ApprovedBy, changed.IssuedBy,
                        changed.ReviewedAt, changed.ApprovedAt, changed.IssuedAt,
                        changed.TemplateVerificationReference, changed.ReviewerNote,
                        changed.ApprovalReference, changed.ApproverNote,
                        changed.PublicationReference, changed.PublisherNote });
                await _db.SaveChangesAsync(token);
                return changed;
            }, ct);
        }

        [HttpPost("budget-statements/issues/{id:guid}/review")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> ReviewBudgetStatementIssue(Guid id,
            ReviewBudgetStatementIssueRequest req, CancellationToken ct)
        {
            try { return Ok(await TransitionBudgetStatementIssueAsync(id, "Draft", "Reviewed", UserId,
                req.TemplateVerificationReference, req.ReviewNote, ct)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("budget-statements/issues/{id:guid}/approve")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> ApproveBudgetStatementIssue(Guid id,
            ApproveBudgetStatementIssueRequest req, CancellationToken ct)
        {
            try { return Ok(await TransitionBudgetStatementIssueAsync(id, "Reviewed", "Approved", UserId,
                req.ApprovalReference, req.ApprovalNote, ct)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("budget-statements/issues/{id:guid}/publish")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> PublishBudgetStatementIssue(Guid id,
            PublishBudgetStatementIssueRequest req, CancellationToken ct)
        {
            try { return Ok(await TransitionBudgetStatementIssueAsync(id, "Approved", "Issued", UserId,
                req.PublicationReference, req.PublisherNote, ct)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        // IPSAS 24 paragraph 14: explain material differences between final budget and actual.
        // This implementation requires an explanation for every non-zero variance (stricter than
        // a configurable materiality threshold) until an approved entity materiality policy exists.
        [HttpPost("budget-variance-explanations")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> CreateBudgetVarianceExplanation(
            CreateBudgetVarianceExplanationRequest req, CancellationToken ct)
        {
            try { return Ok(await _publicSector.CreateBudgetVarianceExplanationAsync(CompanyId,
                req.BudgetVersionId, req.BudgetVersionLineId, req.Explanation,
                req.EvidenceReference, UserId, ct, req.CommentReference)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("budget-variance-explanations/{id}/submit")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> SubmitBudgetVarianceExplanation(Guid id, CancellationToken ct)
        {
            try { return Ok(await _publicSector.SubmitBudgetVarianceExplanationAsync(CompanyId, id, UserId, ct)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("budget-variance-explanations/{id}/review")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> ReviewBudgetVarianceExplanation(Guid id,
            ReviewBudgetVarianceExplanationRequest req, CancellationToken ct)
        {
            try { return Ok(await _publicSector.ReviewBudgetVarianceExplanationAsync(CompanyId, id,
                UserId, req.Accepted, req.ReviewNote, ct)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("budget-allocations")]
        public async Task<IActionResult> CreateBudgetAllocation(CreateBudgetAllocationRequest req)
        {
            try
            {
                var allocation = await _publicSector.CreateBudgetAllocationAsync(CompanyId, req.FundCentreId,
                    req.GlAccountId, req.CostCentreId, req.FinancialYear, req.Amount, UserId);
                return Ok(allocation);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("budget-allocations/{id}/submit-for-approval")]
        public async Task<IActionResult> SubmitBudgetAllocationForApproval(Guid id)
        {
            try
            {
                var allocation = await _db.PublicSectorBudgetAllocations.FirstOrDefaultAsync(x => x.Id == id && x.CompanyId == CompanyId);
                if (allocation == null) return NotFound(new { error = "Budget allocation not found." });
                if (allocation.Status != PublicSectorBudgetAllocationStatus.Draft)
                    return BadRequest(new { error = "Only a draft allocation can be submitted." });
                var workflow = await _db.InTransactionAsync(async token =>
                {
                    var request = await _approvalChains.SubmitForApprovalAsync(CompanyId, "PublicSectorBudgetAllocation",
                        allocation.Id, "PublicSectorBudgetAllocation", UserId, allocation.Amount, allocation.FundCentreId,
                        $"Approve account {allocation.GlAccountId} / cost centre {allocation.CostCentreId?.ToString() ?? "Unallocated"} budget allocation.", token);
                    await _publicSector.MarkBudgetAllocationPendingAsync(CompanyId, allocation.Id, request.Id, token);
                    return request;
                });
                return Ok(workflow);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("budget-allocations/{id}/finalise-approval")]
        public async Task<IActionResult> FinaliseBudgetAllocationApproval(Guid id)
        {
            try { return Ok(await _publicSector.FinaliseBudgetAllocationApprovalAsync(CompanyId, id, UserId)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("commitments/override/submit-for-approval")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> SubmitBudgetOverrideForApproval(SubmitBudgetOverrideApprovalRequest req)
        {
            try
            {
                if (req.Amount <= 0 || string.IsNullOrWhiteSpace(req.Reason))
                    return BadRequest(new { error = "A positive override amount and documented reason are required." });
                var fundCentre = await _db.FundCentres.FirstOrDefaultAsync(f => f.Id == req.FundCentreId && f.CompanyId == CompanyId);
                var purchaseOrder = await _db.PurchaseOrders.FirstOrDefaultAsync(p => p.Id == req.PurchaseOrderId && p.CompanyId == CompanyId);
                if (fundCentre == null || purchaseOrder == null)
                    return NotFound(new { error = "The fund centre or purchase order was not found in this company." });
                if (purchaseOrder.Status != PurchaseOrderStatus.Approved || purchaseOrder.FundCentreId != req.FundCentreId ||
                    purchaseOrder.Total != req.Amount)
                    return BadRequest(new { error = "The override request must match an approved purchase order assigned to the selected fund centre and its exact total." });
                var workflow = await _approvalChains.SubmitForApprovalAsync(CompanyId, "PublicSectorBudgetOverride",
                    purchaseOrder.Id, "PurchaseOrder", UserId, req.Amount, req.FundCentreId, req.Reason.Trim());
                return Ok(workflow);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("commitments")]
        public async Task<IActionResult> Commit(CommitRequest req)
        {
            try
            {
                if (req.AllowOverride && !HasPermission(Permissions.PublicSectorBudgetOverride))
                    return Forbid();
                if (req.AllowOverride && string.IsNullOrWhiteSpace(req.OverrideReason))
                    return BadRequest(new { error = "An override justification is required." });
                var commitment = await _publicSector.CommitAsync(CompanyId, req.FundCentreId, req.PurchaseOrderId,
                    req.Amount, req.AllowOverride, req.OverrideReason, UserId,
                    HttpContext.Connection.RemoteIpAddress?.ToString());
                return Ok(commitment);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("commitments/adjust")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> AdjustCommitment(AdjustCommitmentRequest req, CancellationToken ct)
        {
            try
            {
                var commitment = await _publicSector.AdjustCommitmentAsync(CompanyId, req.CommitmentId,
                    req.AmountDelta, req.Reason, req.AuthorityEvidenceReference, UserId,
                    req.IdempotencyKey, ct, HttpContext.Connection.RemoteIpAddress?.ToString());
                return Ok(commitment);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("fund-centres/{id}/year-end-close")]
        [HasPermission(Permissions.PublicSectorYearEndClose)]
        public async Task<IActionResult> YearEndClose(Guid id, [FromQuery] bool carryForward)
        {
            try { return Ok(await _publicSector.CloseYearEndAsync(CompanyId, id, carryForward)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        // ---- E-Tendering ----

        [HttpGet("tenders/{id:guid}/prequalification")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> GetPrequalificationRegister(Guid id, CancellationToken ct)
        {
            try { return Ok(await _procurementLifecycle.GetPrequalificationRegisterAsync(CompanyId, id, ct)); }
            catch (InvalidOperationException ex) { return NotFound(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id:guid}/prequalification/notice")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> IssuePrequalificationNotice(Guid id,
            IssuePrequalificationNoticeRequest req, CancellationToken ct)
        {
            try
            {
                return Ok(await _procurementLifecycle.IssuePrequalificationNoticeAsync(CompanyId, id,
                    req.GazettePublicationDate, req.NoticeReference, req.CriteriaReference,
                    req.NoticeEvidenceReference, UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id:guid}/prequalification/applications")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> SubmitPrequalificationApplication(Guid id,
            SubmitPrequalificationApplicationRequest req, CancellationToken ct)
        {
            try
            {
                return Ok(await _procurementLifecycle.SubmitPrequalificationApplicationAsync(CompanyId, id,
                    req.VendorId, req.ApplicationReference, req.SubmittedAtUtc,
                    req.EvidenceReference, UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id:guid}/prequalification/applications/{applicationEventId:guid}/decision")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> DeterminePrequalificationApplication(Guid id, Guid applicationEventId,
            DeterminePrequalificationApplicationRequest req, CancellationToken ct)
        {
            if (req.ApplicationEventId != applicationEventId)
                return BadRequest(new { error = "The route and application event identifiers must match." });
            try
            {
                return Ok(await _procurementLifecycle.DeterminePrequalificationApplicationAsync(CompanyId, id,
                    applicationEventId, req.Accepted, req.Reason, req.AuthorityEvidenceReference,
                    UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("procurement-calendars/prequalification-deadline")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> CalculatePrequalificationDeadline(CalculatePrequalificationDeadlineRequest req)
        {
            try { return Ok(await _procurementCalendar.CalculatePrequalificationDeadlineAsync(CompanyId, req.GazettePublicationDate)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpGet("procurement-calendars")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> GetProcurementCalendars() =>
            Ok(await _procurementCalendar.ListAsync(CompanyId));

        [HttpPost("procurement-calendars")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> CreateProcurementCalendarDraft(CreateProcurementCalendarDraftRequest req)
        {
            try
            {
                return Ok(await _procurementCalendar.CreateDraftAsync(CompanyId, req.Year, req.Version,
                    req.SourceReference, req.SourceUrl, req.CompletenessAttested, req.Holidays, UserId));
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("procurement-calendars/seed-2026")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> Seed2026ProcurementCalendar()
        {
            try { return Ok(await _procurementCalendar.Create2026DraftAsync(CompanyId, UserId)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("procurement-calendars/{year:int}/{version:int}/approve")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> ApproveProcurementCalendar(int year, int version)
        {
            try { return Ok(await _procurementCalendar.ApproveAsync(CompanyId, year, version, UserId)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpGet("tenders")]
        public async Task<IActionResult> GetTenders() => Ok(await _tender.GetTenderListAsync(CompanyId));

        [HttpGet("tenders/{id}/opening-preparation")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> GetTenderOpeningPreparation(Guid id)
        {
            try { return Ok(await _tender.GetOpeningPreparationAsync(CompanyId, id, UserId)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/opening")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> RecordTenderPublicOpening(Guid id, TenderBidOpeningRequest req)
        {
            try { return Ok(await _tender.RecordPublicBidOpeningAsync(CompanyId, id, req, UserId)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpGet("tenders/{id}/opening-record")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> GetTenderPublicOpeningRecord(Guid id)
        {
            var record = await _tender.GetPublicBidOpeningAsync(CompanyId, id);
            return record == null ? NotFound() : Ok(record);
        }

        [HttpPost("tenders/{id}/procurement-schedule/backfill")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> BackfillLegacyTenderSchedule(Guid id,
            BackfillLegacyTenderScheduleRequest req, CancellationToken ct)
        {
            try
            {
                return Ok(await _tender.BackfillLegacyTenderScheduleAsync(CompanyId, id,
                    req.GazettePublicationDate, req.ProcurementScope, req.ProposedClosingDateTime,
                    req.ScheduledOpeningDateTime, req.ScheduledOpeningLocation,
                    req.BiddingDocumentsOpeningClauseReference, req.ProcurementCategory,
                    req.EstimatedPrice, req.EstimateCurrency, req.EstimateToUsdRate,
                    req.EstimateNetOfTaxesAndDuties, req.EstimateIncludesOptionsAndRenewals,
                    req.EstimateIncludesAllLots, req.EstimateNoThresholdAvoidanceAttested,
                    req.EstimateBasisEvidenceReference, req.FxRateSourceReference, req.FxRateEffectiveDate,
                    req.PublishedScheduleEvidenceReference, UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpGet("tenders/{id}/procurement-schedule")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> GetTenderProcurementSchedule(Guid id) =>
            Ok(await _tender.GetProcurementScheduleAsync(CompanyId, id));

        [HttpGet("procurement-method-catalogue")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> GetProcurementMethodCatalogue(CancellationToken ct) =>
            Ok(await _procurementMethodCatalogue.ListAsync(CompanyId, ct));

        [HttpPost("procurement-method-catalogue/drafts")]
        [HasPermission(Permissions.PublicSectorProcurementMethodManage)]
        public async Task<IActionResult> CreateProcurementMethodDocumentDraft(
            CreateProcurementMethodDocumentDraftRequest req, CancellationToken ct)
        {
            try
            {
                return Ok(await _procurementMethodCatalogue.CreateDraftAsync(CompanyId,
                    req.MethodCode, req.MethodName, req.ProcurementCategory, req.ProcurementScope,
                    req.MinimumWorkingDays, req.StandardDocumentReference, req.StandardDocumentVersion,
                    req.StandardDocumentSha256, req.LegalAuthorityReference, req.SourceEvidenceReference,
                    req.EffectiveFrom, req.EffectiveTo, UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("procurement-method-catalogue/{methodCode}/{version:int}/approve")]
        [HasPermission(Permissions.PublicSectorProcurementMethodApprove)]
        public async Task<IActionResult> ApproveProcurementMethodDocument(string methodCode, int version,
            ApproveProcurementMethodDocumentRequest req, CancellationToken ct)
        {
            try
            {
                return Ok(await _procurementMethodCatalogue.ApproveAsync(CompanyId, methodCode,
                    version, req.ApprovalEvidenceReference, UserId, ct));
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/procurement-method")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> SelectTenderProcurementMethod(Guid id,
            SelectProcurementMethodDocumentRequest req, CancellationToken ct)
        {
            try
            {
                return await _db.InTransactionAsync<IActionResult>(async token =>
                {
                    await _db.AcquireTransactionLockAsync($"procurement-method-selection:{CompanyId:N}:{id:N}", token);
                    var tender = await _db.TenderNotices.SingleOrDefaultAsync(x =>
                        x.Id == id && x.CompanyId == CompanyId, token);
                    if (tender == null) return NotFound();
                    if (await _db.TenderBids.AnyAsync(x => x.CompanyId == CompanyId &&
                        x.TenderNoticeId == id, token) ||
                        await _db.ProcurementLifecycleEvents.AnyAsync(x => x.CompanyId == CompanyId &&
                        x.TenderNoticeId == id && x.EventType == "TenderEvaluationStarted", token))
                        return Conflict(new { error = "The procurement method and bidding-document version must be selected before bid receipt or evaluation." });
                    var schedule = await _tender.GetProcurementScheduleAsync(CompanyId, id, token);
                    if (schedule == null) return Conflict(new { error = "A source-backed statutory procurement schedule is required before selecting the procurement method." });
                    var approved = await _procurementMethodCatalogue.GetApprovedAsync(CompanyId,
                        req.MethodCode, req.Version, schedule.GazettePublicationDate, token);
                    var requiredWorkingDays = Math.Max(schedule.MinimumWorkingDays, approved.MinimumWorkingDays);
                    var methodDeadline = await _procurementCalendar.CalculateMethodSpecificDeadlineAsync(
                        CompanyId, schedule.GazettePublicationDate, requiredWorkingDays, token);
                    if (schedule.ProposedClosingDate < methodDeadline.MinimumClosingDate)
                        return Conflict(new { error = $"The tender closing date does not satisfy the selected procurement method's {requiredWorkingDays}-working-day minimum. The earliest permitted date is {methodDeadline.MinimumClosingDate:yyyy-MM-dd}." });
                    var key = $"procurement.tender.method:{id:N}";
                    var existing = await _db.CompanySettings.SingleOrDefaultAsync(x =>
                        x.CompanyId == CompanyId && x.Key == key, token);
                    if (existing != null)
                    {
                        var prior = JsonSerializer.Deserialize<ProcurementMethodDocumentVersion>(existing.Value);
                        if (prior?.MethodCode == approved.MethodCode && prior.Version == approved.Version)
                            return Ok(prior);
                        return Conflict(new { error = "A procurement method/document version is already selected. Changing it requires a separately authorised correction event." });
                    }
                    _db.CompanySettings.Add(new CompanySetting
                    {
                        CompanyId = CompanyId, Key = key,
                        Value = JsonSerializer.Serialize(approved), CreatedBy = UserId
                    });
                    _audit.Record(CompanyId, UserId, "Procurement.MethodDocumentSelected",
                        "PublicSector", nameof(TenderNotice), id, null, approved);
                    await _db.SaveChangesAsync(token);
                    return Ok(approved);
                }, ct);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("tenders")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> CreateTender(CreateTenderRequest req)
        {
            try
            {
                var localClosing = DateTime.SpecifyKind(req.SubmissionDeadline, DateTimeKind.Unspecified);
                var closingAtZimbabweTime = new DateTimeOffset(localClosing, TimeSpan.FromHours(2));
                var localOpening = DateTime.SpecifyKind(req.OpeningDateTime, DateTimeKind.Unspecified);
                var openingAtZimbabweTime = new DateTimeOffset(localOpening, TimeSpan.FromHours(2));
                return Ok(await _tender.CreateRegulatedTenderAsync(CompanyId, req.Title, req.Specifications,
                    req.GazettePublicationDate, req.ProcurementScope, closingAtZimbabweTime,
                    openingAtZimbabweTime, req.OpeningLocation, req.BiddingDocumentsOpeningClauseReference,
                    req.ProcurementCategory, req.EstimatedPrice, req.EstimateCurrency, req.EstimateToUsdRate,
                    req.EstimateNetOfTaxesAndDuties, req.EstimateIncludesOptionsAndRenewals,
                    req.EstimateIncludesAllLots, req.EstimateNoThresholdAvoidanceAttested,
                    req.EstimateBasisEvidenceReference, req.FxRateSourceReference, req.FxRateEffectiveDate, UserId));
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        // Internal staff-mediated bid capture remains available for controlled/manual submissions.
        // External suppliers use VendorPortalController, which binds access to one company,
        // vendor and tender and delegates the same eligibility/deadline checks to TenderService.
        [HttpPost("tenders/{id}/bids")]
        [HasPermission(Permissions.PublicSectorTendersBidsSubmit)]
        public async Task<IActionResult> SubmitBid(Guid id, SubmitBidRequest req)
        {
            try { return Ok(await _tender.SubmitBidAsync(CompanyId, id, req.VendorId, req.PriceAmount)); }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/evaluation")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> BeginTenderEvaluation(Guid id)
        {
            try { return Ok(await _tender.BeginEvaluationAsync(CompanyId, id)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/evaluation-committee/appointment")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> RecordEvaluationCommitteeAppointment(Guid id,
            RecordEvaluationCommitteeAppointmentRequest req, CancellationToken ct)
        {
            try
            {
                return Ok(await _procurementLifecycle.RecordEvaluationCommitteeAppointmentAsync(CompanyId, id,
                    req.AppointmentReference, req.AppointmentDocumentSha256, req.AppointmentDate,
                    req.AppointingOfficerAuthorityEvidenceReference, req.Members, UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/evaluation-report/attestation")]
        [HasPermission(Permissions.PublicSectorEvaluationReportSubmit)]
        public async Task<IActionResult> SubmitEvaluationReportAttestation(Guid id,
            SubmitEvaluationReportAttestationRequest req, CancellationToken ct)
        {
            try
            {
                return Ok(await _procurementLifecycle.SubmitEvaluationReportAttestationAsync(CompanyId, id,
                    req.FileProposalEventId, req.CriteriaVersion, req.CriteriaEvidenceReference,
                    req.ResponsivenessAssessmentEvidenceReference, req.ArithmeticCorrectionsEvidenceReference,
                    req.CurrencyConversionEvidenceReference, req.SignatureEvidenceReference,
                    req.RecommendedVendorId, UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/evaluation-report/attestation/{attestationEventId}/review")]
        [HasPermission(Permissions.PublicSectorEvaluationReportReview)]
        public async Task<IActionResult> ReviewEvaluationReportAttestation(Guid id, Guid attestationEventId,
            ReviewEvaluationReportAttestationRequest req, CancellationToken ct)
        {
            try
            {
                return Ok(await _procurementLifecycle.ReviewEvaluationReportAttestationAsync(CompanyId, id,
                    attestationEventId, req.Accepted, req.ReviewReason, req.ReviewEvidenceReference,
                    UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/evaluation-pmu-route")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> RecordPmuEvaluationRoute(Guid id,
            RecordPmuEvaluationRouteRequest req, CancellationToken ct)
        {
            try
            {
                return Ok(await _procurementLifecycle.RecordPmuEvaluationRouteAsync(CompanyId, id,
                    req.PmuUnitReference, req.EvaluationBasisReference,
                    req.AccountingOfficerAuthorityEvidenceReference, req.PmuEvaluationMemberUserIds,
                    UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/procurement-retention-schedules")]
        [HasPermission(Permissions.PublicSectorProcurementRetentionManage)]
        public async Task<IActionResult> RecordProcurementRetentionSchedule(Guid id,
            RecordProcurementRetentionScheduleRequest req, CancellationToken ct)
        {
            try
            {
                return Ok(await _procurementLifecycle.RecordProcurementRetentionScheduleAsync(CompanyId, id,
                    req.ScheduleReference, req.DocumentType, req.RetentionDays, req.EffectiveFrom, req.EffectiveTo,
                    req.LegalAuthorityReference, req.AuthorityEvidenceReference, UserId, req.IdempotencyKey, ct, req.AuthorityVerifierProviderCode));
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/procurement-legal-holds")]
        [HasPermission(Permissions.PublicSectorProcurementLegalHoldManage)]
        public async Task<IActionResult> PlaceProcurementLegalHold(Guid id,
            PlaceProcurementLegalHoldRequest req, CancellationToken ct)
        {
            try
            {
                return Ok(await _procurementLifecycle.PlaceProcurementLegalHoldAsync(CompanyId, id,
                    req.HoldReference, req.Reason, req.AuthorityEvidenceReference, req.DocumentReference,
                    UserId, req.IdempotencyKey, ct, req.AuthorityVerifierProviderCode));
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/procurement-legal-holds/{holdReference}/release")]
        [HasPermission(Permissions.PublicSectorProcurementLegalHoldManage)]
        public async Task<IActionResult> ReleaseProcurementLegalHold(Guid id, string holdReference,
            ReleaseProcurementLegalHoldRequest req, CancellationToken ct)
        {
            try
            {
                return Ok(await _procurementLifecycle.ReleaseProcurementLegalHoldAsync(CompanyId, id,
                    holdReference, req.ReleaseReason, req.AuthorityEvidenceReference, UserId,
                    req.IdempotencyKey, ct, req.AuthorityVerifierProviderCode));
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpGet("tenders/{id}/procurement-files/{proposalEventId}/disposal-eligibility")]
        [HasPermission(Permissions.PublicSectorProcurementRetentionManage)]
        public async Task<IActionResult> GetProcurementFileDisposalEligibility(Guid id, Guid proposalEventId,
            CancellationToken ct)
        {
            try
            {
                var permitted = await _procurementLifecycle.IsProcurementFileDisposalPermittedAsync(
                    CompanyId, id, proposalEventId, ct);
                return Ok(new { proposalEventId, disposalPermitted = permitted,
                    reason = permitted ? "Retention period has expired and no active legal hold applies."
                        : "Retention period has not expired or an active legal hold prevents disposal." });
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/procurement-files/{proposalEventId}/dispose")]
        [HasPermission(Permissions.PublicSectorProcurementRetentionManage)]
        public async Task<IActionResult> DisposeProcurementFile(Guid id, Guid proposalEventId,
            DisposeProcurementFileRequest req, CancellationToken ct)
        {
            try
            {
                var result = await _procurementLifecycle.DisposeProcurementFileAsync(CompanyId, id,
                    proposalEventId, req.Reason, req.AuthorityEvidenceReference, UserId,
                    req.IdempotencyKey, ct, req.AuthorityVerifierProviderCode);
                return Ok(new { proposalEventId, disposed = true, disposalEventId = result.Id,
                    eventHash = result.EventHash, result.Sequence });
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpGet("tenders/{id}/procurement-file-register")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> GetProcurementFileRegister(Guid id, CancellationToken ct)
        {
            try
            {
                var entries = await _procurementLifecycle.GetProcurementFileRegisterAsync(CompanyId, id, ct);
                // The endpoint's base award permission is not sufficient to disclose protected
                // procurement records. Classification is enforced server-side on every read.
                var visible = entries.Where(entry => entry.Confidentiality switch
                {
                    "Public" => true,
                    "CommercialInConfidence" => HasPermission(Permissions.PublicSectorProcurementFilesCommercialRead),
                    "Confidential" => HasPermission(Permissions.PublicSectorProcurementFilesConfidentialRead),
                    "HighlyConfidential" => HasPermission(Permissions.PublicSectorProcurementFilesHighlyConfidentialRead),
                    _ => false
                }).ToList();
                return Ok(visible);
            }
            catch (InvalidOperationException ex) { return NotFound(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/procurement-files")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> ProposeProcurementFile(Guid id, ProposeProcurementFileRequest req, CancellationToken ct)
        {
            try
            {
                return Ok(await _procurementLifecycle.ProposeProcurementFileAsync(CompanyId, id,
                    req.DocumentType, req.DocumentReference, req.Title, req.VersionNumber, req.Sha256,
                    req.DocumentDate, req.Confidentiality, req.RetentionScheduleReference,
                    req.StorageEvidenceReference, UserId, req.IdempotencyKey, ct, req.StorageProviderCode));
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/procurement-files/{proposalEventId}/review")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> ReviewProcurementFile(Guid id, Guid proposalEventId,
            ReviewProcurementFileRequest req, CancellationToken ct)
        {
            if (req.ProposalEventId != proposalEventId)
                return BadRequest(new { error = "The route proposal ID and request proposal ID must match." });
            try
            {
                return Ok(await _procurementLifecycle.ReviewProcurementFileAsync(CompanyId, id,
                    proposalEventId, req.Accepted, req.ReviewReason, req.ReviewerAuthorityEvidenceReference,
                    UserId, req.IdempotencyKey, ct, req.AuthorityVerifierProviderCode));
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("tenders/bids/{bidId}/score")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> ScoreBid(Guid bidId, ScoreBidRequest req)
        {
            try
            {
                var bid = await _tender.ScoreBidAsync(CompanyId, bidId, req.PriceScore, req.TechnicalScore, req.LocalContentScore,
                    req.PriceWeight, req.TechnicalWeight, req.LocalContentWeight);
                return Ok(bid);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/award/submit-for-approval")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> SubmitTenderAwardForApproval(Guid id, SubmitTenderAwardApprovalRequest req)
        {
            try { return Ok(await _tender.SubmitAwardForApprovalAsync(CompanyId, id, req.WinningVendorId, UserId)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/award/resubmit-rejected")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> ResubmitRejectedTenderAward(Guid id,
            ResubmitRejectedTenderAwardRequest req, CancellationToken ct)
        {
            try
            {
                return Ok(await _tender.ResubmitRejectedAwardForApprovalAsync(
                    CompanyId, id, req.WinningVendorId, req.RejectedWorkflowId,
                    UserId, req.ResubmissionReason, ct));
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpGet("tenders/{id}/award/approval-history")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> GetTenderAwardApprovalHistory(Guid id, CancellationToken ct)
        {
            try { return Ok(await _tender.GetAwardApprovalHistoryAsync(CompanyId, id, ct)); }
            catch (InvalidOperationException ex) { return NotFound(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/award")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> AwardTender(Guid id, AwardTenderRequest req) =>
            Ok(await _tender.AwardAsync(CompanyId, id, req.WinningVendorId, req.Justification));

        [HttpPost("tenders/{id}/proposed-award-notice")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> IssueProposedAwardNotice(Guid id,
            IssueProposedAwardNoticeRequest req, CancellationToken ct)
        {
            try
            {
                return Ok(await _procurementLifecycle.IssueProposedAwardNoticeAsync(CompanyId, id,
                    req.WinningBidId, req.NoticeReference, req.Recipients, UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/standstill-information-requests")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> RecordStandstillInformationRequest(Guid id,
            RecordStandstillInformationRequest req, CancellationToken ct)
        {
            try
            {
                return Ok(await _procurementLifecycle.RecordInformationRequestAsync(CompanyId, id,
                    req.RequestingVendorId, req.RequestReference, req.ReceivedAtUtc,
                    req.EvidenceReference, UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/standstill-information-requests/{requestEventId}/determine")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> DetermineStandstillInformationRequest(Guid id, Guid requestEventId,
            DetermineStandstillInformationRequest req, CancellationToken ct)
        {
            if (req.RequestEventId != requestEventId)
                return BadRequest(new { error = "The route and request event identifiers must match." });
            try
            {
                return Ok(await _procurementLifecycle.DetermineInformationRequestEffectAsync(CompanyId, id,
                    requestEventId, req.ExtendsStandstill, req.DeterminationReason,
                    req.AuthorityEvidenceReference, UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/standstill-information-requests/{requestEventId}/response-supplied")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> RecordStandstillInformationResponse(Guid id, Guid requestEventId,
            RecordStandstillInformationResponse req, CancellationToken ct)
        {
            if (req.RequestEventId != requestEventId)
                return BadRequest(new { error = "The route and request event identifiers must match." });
            try
            {
                return Ok(await _procurementLifecycle.RecordInformationResponseSuppliedAsync(CompanyId, id,
                    requestEventId, req.SuppliedAtUtc, req.ResponseReference, req.EvidenceReference,
                    UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/opening-minutes-requests")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> RecordOpeningMinutesRequest(Guid id,
            RecordOpeningMinutesRequest req, CancellationToken ct)
        {
            try
            {
                return Ok(await _procurementLifecycle.RecordOpeningMinutesRequestAsync(CompanyId, id,
                    req.RequestingVendorId, req.RequestReference, req.ReceivedAtUtc,
                    req.EvidenceReference, UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/opening-minutes-requests/{requestEventId}/fulfil")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> FulfilOpeningMinutesRequest(Guid id, Guid requestEventId,
            FulfilOpeningMinutesRequest req, CancellationToken ct)
        {
            if (req.RequestEventId != requestEventId)
                return BadRequest(new { error = "The route and request event identifiers must match." });
            try
            {
                return Ok(await _procurementLifecycle.FulfilOpeningMinutesRequestAsync(CompanyId, id,
                    requestEventId, req.SuppliedAtUtc, req.ResponseReference, req.EvidenceReference,
                    UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/challenges")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> RecordProcurementChallenge(Guid id,
            RecordProcurementChallenge req, CancellationToken ct)
        {
            try
            {
                return Ok(await _procurementLifecycle.RecordChallengeAsync(CompanyId, id,
                    req.ChallengingVendorId, req.ChallengeReference, req.FiledAtUtc,
                    req.Grounds, req.EvidenceReference, UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/challenges/{challengeEventId}/determine")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> DetermineProcurementChallenge(Guid id, Guid challengeEventId,
            DetermineProcurementChallenge req, CancellationToken ct)
        {
            if (req.ChallengeEventId != challengeEventId)
                return BadRequest(new { error = "The route and challenge event identifiers must match." });
            try
            {
                return Ok(await _procurementLifecycle.DetermineChallengeEffectAsync(CompanyId, id,
                    challengeEventId, req.SuspendsExecution, req.DeterminationReason,
                    req.AuthorityEvidenceReference, UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/challenges/{challengeEventId}/lift-hold")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> LiftProcurementChallengeHold(Guid id, Guid challengeEventId,
            LiftProcurementChallengeHold req, CancellationToken ct)
        {
            if (req.ChallengeEventId != challengeEventId)
                return BadRequest(new { error = "The route and challenge event identifiers must match." });
            try
            {
                return Ok(await _procurementLifecycle.LiftChallengeHoldAsync(CompanyId, id,
                    challengeEventId, req.LiftReason, req.AuthorityEvidenceReference,
                    UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/contracts/drafts")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> RecordProcurementContractDraft(Guid id,
            RecordProcurementContractDraft req, CancellationToken ct)
        {
            try
            {
                return Ok(await _procurementLifecycle.RecordContractDraftAsync(CompanyId, id,
                    req.WinningBidId, req.ContractReference, req.ContractVersion, req.DocumentSha256,
                    req.ContractValue, req.Currency, req.ContractStartDate, req.ContractEndDate,
                    req.RequiredSecurityAmount, UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/contracts/drafts/{contractDraftEventId}/performance-security/verify")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> VerifyProcurementPerformanceSecurity(Guid id,
            Guid contractDraftEventId, VerifyProcurementPerformanceSecurity req, CancellationToken ct)
        {
            if (req.ContractDraftEventId != contractDraftEventId)
                return BadRequest(new { error = "The route and contract draft event identifiers must match." });
            try
            {
                return Ok(await _procurementLifecycle.VerifyPerformanceSecurityAsync(CompanyId, id,
                    contractDraftEventId, req.InstrumentType, req.InstrumentReference,
                    req.IssuingInstitution, req.SecuredAmount, req.Currency, req.ExpiryDate,
                    req.EvidenceReference, UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/contracts/drafts/{contractDraftEventId}/performance-security/issuer-confirmation")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> AttestPerformanceSecurityIssuerConfirmation(Guid id,
            Guid contractDraftEventId, AttestPerformanceSecurityIssuerVerification req, CancellationToken ct)
        {
            if (req.ContractDraftEventId != contractDraftEventId)
                return BadRequest(new { error = "The route and contract draft event identifiers must match." });
            try
            {
                return Ok(await _procurementLifecycle.RecordPerformanceSecurityIssuerVerificationAsync(
                    CompanyId, id, contractDraftEventId, req.InstrumentReference, req.IssuingInstitution,
                    req.VerificationChannel, req.IssuerContact, req.ConfirmationEvidenceReference,
                    UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/contracts/execute")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> ExecuteProcurementContract(Guid id,
            ExecuteProcurementContract req, CancellationToken ct)
        {
            try
            {
                return Ok(await _procurementLifecycle.ExecuteContractAsync(CompanyId, id,
                    req.ContractDraftEventId, req.ExecutedDocumentSha256,
                    req.SignedContractEvidenceReference, req.SignatoryName, req.SignatoryRole,
                    req.SignatoryAuthorityEvidenceReference, UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/contracts/amendments/propose")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> ProposeProcurementContractAmendment(Guid id,
            ProposeProcurementContractAmendment req, CancellationToken ct)
        {
            try
            {
                return Ok(await _procurementLifecycle.ProposeContractAmendmentAsync(CompanyId, id,
                    req.ContractExecutionEventId, req.AmendmentReference, req.Reason, req.DocumentSha256,
                    req.RevisedContractValue, req.RevisedContractEndDate, req.ApprovalAuthorityEvidenceReference,
                    req.PerformanceSecurityRevalidationEvidenceReference, UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/contracts/amendments/review")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> ReviewProcurementContractAmendment(Guid id,
            ReviewProcurementContractAmendment req, CancellationToken ct)
        {
            try
            {
                return Ok(await _procurementLifecycle.ReviewContractAmendmentAsync(CompanyId, id,
                    req.ProposalEventId, req.Accepted, req.ReviewReason,
                    req.ReviewerAuthorityEvidenceReference, UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/contracts/amendments/execute")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> ExecuteProcurementContractAmendment(Guid id,
            ExecuteProcurementContractAmendment req, CancellationToken ct)
        {
            try
            {
                return Ok(await _procurementLifecycle.ExecuteContractAmendmentAsync(CompanyId, id,
                    req.ProposalEventId, req.ExecutedDocumentSha256, req.SignedAmendmentEvidenceReference,
                    req.SignatoryName, req.SignatoryRole, req.SignatoryAuthorityEvidenceReference,
                    UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/contracts/purchase-order-link/propose")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> ProposeContractPurchaseOrderLink(Guid id,
            ProposeContractPurchaseOrderLink req, CancellationToken ct)
        {
            try
            {
                return Ok(await _procurementLifecycle.ProposeContractPurchaseOrderLinkAsync(CompanyId, id,
                    req.ContractExecutionEventId, req.PurchaseOrderId,
                    req.ApprovalAuthorityEvidenceReference, UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/contracts/purchase-order-link/review")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> ReviewContractPurchaseOrderLink(Guid id,
            ReviewContractPurchaseOrderLink req, CancellationToken ct)
        {
            try
            {
                return Ok(await _procurementLifecycle.ReviewContractPurchaseOrderLinkAsync(CompanyId, id,
                    req.ProposalEventId, req.Accepted, req.ReviewReason,
                    req.ReviewerAuthorityEvidenceReference, UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/contracts/purchase-order-change-orders/propose")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> ProposePurchaseOrderChangeOrder(Guid id,
            ProposePurchaseOrderChangeOrder req, CancellationToken ct)
        {
            try
            {
                return Ok(await _procurementLifecycle.ProposePurchaseOrderChangeOrderAsync(CompanyId, id,
                    req.ContractAmendmentExecutionEventId, req.AcceptedLinkProposalEventId,
                    req.PurchaseOrderId, req.Lines, req.Reason, req.DocumentSha256,
                    req.ApprovalAuthorityEvidenceReference, UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/contracts/purchase-order-change-orders/review")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> ReviewPurchaseOrderChangeOrder(Guid id,
            ReviewPurchaseOrderChangeOrder req, CancellationToken ct)
        {
            try
            {
                return Ok(await _procurementLifecycle.ReviewPurchaseOrderChangeOrderAsync(CompanyId, id,
                    req.ProposalEventId, req.Accepted, req.ReviewReason,
                    req.ReviewerAuthorityEvidenceReference, UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/contracts/purchase-order-change-orders/execute")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> ExecutePurchaseOrderChangeOrder(Guid id,
            ExecutePurchaseOrderChangeOrder req, CancellationToken ct)
        {
            try
            {
                return Ok(await _procurementLifecycle.ExecutePurchaseOrderChangeOrderAsync(CompanyId, id,
                    req.ProposalEventId, req.ExecutedDocumentSha256, req.SignedChangeOrderEvidenceReference,
                    req.SignatoryName, req.SignatoryRole, req.SignatoryAuthorityEvidenceReference,
                    req.BudgetOverrideWorkflowId, UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/award-publication")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> RecordProcurementAwardPublication(Guid id,
            RecordProcurementAwardPublication req, CancellationToken ct)
        {
            try
            {
                return Ok(await _procurementLifecycle.RecordAwardPublicationAsync(CompanyId, id,
                    req.PublishedAtUtc, req.PublicationChannel, req.PublicationReference,
                    req.PublicationEvidenceReference, req.PublishedContentSha256, req.PublicUrl,
                    req.SameMannerAsOriginalConfirmed, req.AuthorityCopySentAtUtc,
                    req.AuthoritySubmissionReference, req.AuthoritySubmissionEvidenceReference,
                    UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/award-publication/review")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> ReviewProcurementAwardPublication(Guid id,
            ReviewProcurementAwardPublication req, CancellationToken ct)
        {
            try
            {
                return Ok(await _procurementLifecycle.ReviewAwardPublicationAsync(CompanyId, id,
                    req.PublicationEventId, req.Accepted, req.ReviewReason,
                    req.ReviewerAuthorityEvidenceReference, UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/award-publication/correct")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> CorrectProcurementAwardPublication(Guid id,
            CorrectProcurementAwardPublication req, CancellationToken ct)
        {
            try
            {
                return Ok(await _procurementLifecycle.SubmitAwardPublicationCorrectionAsync(CompanyId, id,
                    req.SupersededPublicationEventId, req.PublishedAtUtc, req.PublicationChannel,
                    req.PublicationReference, req.PublicationEvidenceReference, req.PublishedContentSha256,
                    req.PublicUrl, req.SameMannerAsOriginalConfirmed, req.AuthorityCopySentAtUtc,
                    req.AuthoritySubmissionReference, req.AuthoritySubmissionEvidenceReference,
                    req.CorrectionReason, req.AuthorityCorrectionEvidenceReference,
                    UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id}/award-publication/correction-review")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> ReviewProcurementAwardPublicationCorrection(Guid id,
            ReviewProcurementAwardPublicationCorrection req, CancellationToken ct)
        {
            try
            {
                return Ok(await _procurementLifecycle.ReviewAwardPublicationCorrectionAsync(CompanyId, id,
                    req.CorrectionEventId, req.Accepted, req.ReviewReason,
                    req.ReviewerAuthorityEvidenceReference, UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpGet("tenders/{id}/award-publication-status")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> GetProcurementAwardPublicationStatus(Guid id, CancellationToken ct)
        {
            try { return Ok(await _procurementLifecycle.GetAwardPublicationStatusAsync(CompanyId, id, ct)); }
            catch (InvalidOperationException ex) { return NotFound(new { error = ex.Message }); }
        }

        [HttpGet("tenders/{id}/standstill-status")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> GetTenderStandstillStatus(Guid id, CancellationToken ct)
        {
            try { return Ok(await _procurementLifecycle.GetStandstillStatusAsync(CompanyId, id, ct)); }
            catch (InvalidOperationException ex) { return NotFound(new { error = ex.Message }); }
        }

        [HttpGet("tenders/{id}/procurement-lifecycle")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> GetProcurementLifecycleEvents(Guid id, CancellationToken ct)
        {
            try { return Ok(await _procurementLifecycle.GetEventsAsync(CompanyId, id, ct)); }
            catch (InvalidOperationException ex) { return NotFound(new { error = ex.Message }); }
        }

        // ---- Asset Verification ----


        [HttpGet("tenders/{id:guid}/contracts/payment-milestones")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> GetProcurementPaymentMilestones(Guid id, CancellationToken ct)
        {
            try { return Ok(await _procurementLifecycle.GetPaymentMilestonesAsync(CompanyId, id, ct)); }
            catch (InvalidOperationException ex) { return NotFound(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id:guid}/contracts/payment-milestones/propose")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> ProposeProcurementPaymentMilestone(Guid id,
            ProposeProcurementPaymentMilestone req, CancellationToken ct)
        {
            try
            {
                return Ok(await _procurementLifecycle.ProposePaymentMilestoneAsync(CompanyId, id,
                    req.ContractBasisEventId, req.AcceptedLinkProposalEventId,
                    req.MilestoneReference, req.Description, req.Amount, req.Currency,
                    req.DueDate, UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id:guid}/contracts/payment-milestones/review")]
        [HasPermission(Permissions.PublicSectorTendersAward)]
        public async Task<IActionResult> ReviewProcurementPaymentMilestone(Guid id,
            ReviewProcurementPaymentMilestone req, CancellationToken ct)
        {
            try
            {
                return Ok(await _procurementLifecycle.ReviewPaymentMilestoneAsync(CompanyId, id,
                    req.ProposalEventId, req.Accepted, req.ReviewReason,
                    req.ReviewerAuthorityEvidenceReference, UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("tenders/{id:guid}/contracts/payment-milestones/certify")]
        [HasPermission(Permissions.ApInvoicesPost)]
        public async Task<IActionResult> CertifyProcurementPaymentMilestone(Guid id,
            CertifyProcurementPaymentMilestone req, CancellationToken ct)
        {
            try
            {
                return Ok(await _procurementLifecycle.CertifyPaymentMilestoneAsync(CompanyId, id,
                    req.ProposalEventId, req.ApInvoiceId, req.CertificationEvidenceReference,
                    UserId, req.IdempotencyKey, ct));
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("asset-verification/batches")]
        public async Task<IActionResult> StartVerificationBatch([FromQuery] string? location) =>
            Ok(await _assetVerification.StartBatchAsync(CompanyId, location, UserId));

        [HttpPost("asset-verification/batches/{id}/scan")]
        public async Task<IActionResult> RecordScan(Guid id, RecordScanRequest req) =>
            Ok(await _assetVerification.RecordScanAsync(CompanyId, id, req.ScannedTagValue, req.ConditionNotes));

        [HttpPost("asset-verification/batches/{id}/complete")]
        public async Task<IActionResult> CompleteBatch(Guid id)
        {
            try { return Ok(await _assetVerification.CompleteBatchAsync(CompanyId, id)); }
            catch (InvalidOperationException ex) { return NotFound(new { error = ex.Message }); }
        }

        [HttpGet("asset-verification/batches")]
        public async Task<IActionResult> GetBatches() =>
            Ok(await _db.AssetVerificationBatches.Include(b => b.Scans).Where(b => b.CompanyId == CompanyId).OrderByDescending(b => b.VerificationDate).ToListAsync());

        // ---- IPSAS 24: expected source population register ----

        [HttpGet("expected-cash-sources")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetExpectedCashSources([FromQuery] Guid budgetVersionId, CancellationToken ct)
        {
            if (budgetVersionId == Guid.Empty) return BadRequest(new { error = "A budget version is required." });
            return Ok(await _publicSector.GetExpectedCashSourcesAsync(CompanyId, budgetVersionId, ct));
        }

        [HttpPost("expected-cash-sources")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> CreateExpectedCashSource(CreateExpectedCashSourceRequest req, CancellationToken ct)
        {
            try
            {
                var item = await _publicSector.CreateExpectedCashSourceAsync(CompanyId, req.BudgetVersionId,
                    req.SourceKind, req.SourceCode, req.SourceName, req.SourceIdentifier, req.IsRequired,
                    req.EffectiveFrom, req.EffectiveTo, UserId, ct,
                    req.ExternalSourceSystemCode, req.ExternalLedgerIdentifier, req.ExternalAccountCode,
                    req.ExternalCurrency, req.ExternalCreditsIncreaseBalance, req.SourceOwnerName,
                    req.SourceOwnerRole, req.SourceOwnerWorkContact, req.SourceOwnerAuthorityEvidenceReference);
                return Ok(item);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("expected-cash-sources/{id}/submit")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> SubmitExpectedCashSource(Guid id, CancellationToken ct)
        {
            try { return Ok(await _publicSector.SubmitExpectedCashSourceAsync(CompanyId, id, UserId, ct)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("expected-cash-sources/{id}/approve")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> ApproveExpectedCashSource(Guid id, CancellationToken ct)
        {
            try { return Ok(await _publicSector.ApproveExpectedCashSourceAsync(CompanyId, id, UserId, ct)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        // ---- IPSAS 24: expected source period submissions ----

        [HttpGet("cash-source-submissions")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetCashSourceSubmissions([FromQuery] Guid budgetVersionId, CancellationToken ct)
        {
            if (budgetVersionId == Guid.Empty) return BadRequest(new { error = "A budget version is required." });
            return Ok(await _publicSector.GetCashSourceSubmissionsAsync(CompanyId, budgetVersionId, ct));
        }

        [HttpPost("cash-source-submissions")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> CreateCashSourceSubmission(CreateCashSourceSubmissionRequest req, CancellationToken ct)
        {
            try
            {
                var item = await _publicSector.CreateCashSourceSubmissionAsync(CompanyId, req.ExpectedCashSourceId,
                    req.RecordCount, req.ControlTotal, req.OpeningBalance, req.ClosingBalance,
                    req.Currency, req.EvidenceReference, UserId, ct, req.RevisionReason);
                return Ok(item);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("cash-source-submissions/{id}/submit")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> SubmitCashSourceSubmission(Guid id, CancellationToken ct)
        {
            try { return Ok(await _publicSector.SubmitCashSourceSubmissionAsync(CompanyId, id, UserId, ct)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("cash-source-submissions/{id}/review")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> ReviewCashSourceSubmission(Guid id, ReviewCashSourceSubmissionRequest req, CancellationToken ct)
        {
            try { return Ok(await _publicSector.ReviewCashSourceSubmissionAsync(CompanyId, id, UserId,
                req.Accepted, req.ReviewNote, ct)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }


        // Independent certification of the expected-source population itself.
        [HttpGet("expected-cash-sources/completeness-attestation")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetExpectedCashSourceRegisterAttestation([FromQuery] Guid budgetVersionId, CancellationToken ct)
        {
            if (budgetVersionId == Guid.Empty) return BadRequest(new { error = "A budget version is required." });
            return Ok(await _publicSector.GetExpectedCashSourceRegisterAttestationAsync(CompanyId, budgetVersionId, ct));
        }

        [HttpPost("expected-cash-sources/completeness-attestation")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> CreateExpectedCashSourceRegisterAttestation(
            CreateExpectedCashSourceRegisterAttestationRequest req, CancellationToken ct)
        {
            try { return Ok(await _publicSector.CreateExpectedCashSourceRegisterAttestationAsync(CompanyId,
                req.BudgetVersionId, req.ExpectedSourceCount, req.EntityScope, req.EvidenceReference, UserId, ct)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("expected-cash-sources/completeness-attestation/{id}/submit")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> SubmitExpectedCashSourceRegisterAttestation(Guid id, CancellationToken ct)
        {
            try { return Ok(await _publicSector.SubmitExpectedCashSourceRegisterAttestationAsync(CompanyId, id, UserId, ct)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("expected-cash-sources/completeness-attestation/{id}/review")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> ReviewExpectedCashSourceRegisterAttestation(Guid id,
            ReviewExpectedCashSourceRegisterAttestationRequest req, CancellationToken ct)
        {
            try { return Ok(await _publicSector.ReviewExpectedCashSourceRegisterAttestationAsync(CompanyId, id,
                UserId, req.Accepted, req.ReviewNote, ct)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        // Transaction-level source-to-actual reconciliation. Source control totals are reviewed
        // first; these rows then prove that every source record is allocated or explicitly excluded.
        [HttpGet("cash-source-submissions/{id}/reconciliation-lines")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetCashSourceReconciliationLines(Guid id, CancellationToken ct)
        {
            if (!await _db.PublicSectorCashSourceSubmissions.AnyAsync(x =>
                x.Id == id && x.CompanyId == CompanyId, ct)) return NotFound();
            return Ok(await _publicSector.GetCashSourceReconciliationLinesAsync(CompanyId, id, ct));
        }

        [HttpPost("cash-source-submissions/{id}/reconciliation-lines")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> AddCashSourceReconciliationLine(Guid id,
            CreateCashSourceReconciliationLineRequest req, CancellationToken ct)
        {
            try { return Ok(await _publicSector.AddCashSourceReconciliationLineAsync(CompanyId, id,
                req.SourceRecordId, req.SourceReference, req.BudgetExecutionActualId,
                req.IsExcluded, req.ExclusionReason, UserId, ct)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("cash-source-submissions/{id}/record-reconciliation/submit")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> SubmitCashSourceRecordReconciliation(Guid id, CancellationToken ct)
        {
            try { return Ok(await _publicSector.SubmitCashSourceRecordReconciliationAsync(CompanyId, id, UserId, ct)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("cash-source-submissions/{id}/record-reconciliation/review")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> ReviewCashSourceRecordReconciliation(Guid id,
            ReviewCashSourceRecordReconciliationRequest req, CancellationToken ct)
        {
            try { return Ok(await _publicSector.ReviewCashSourceRecordReconciliationAsync(CompanyId, id,
                UserId, req.Accepted, req.ReviewNote, ct)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }


        // ---- IPSAS 24: source-backed cash budget actuals ----

        [HttpGet("budget-execution-actuals")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetBudgetExecutionActuals([FromQuery] int year, CancellationToken ct)
        {
            if (year < 2000 || year > 2200) return BadRequest(new { error = "A valid financial year is required." });
            return Ok(await _publicSector.GetBudgetExecutionActualsAsync(CompanyId, year, ct));
        }

        [HttpGet("budget-execution-actuals/reconciliation")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetBudgetExecutionReconciliation([FromQuery] int year, CancellationToken ct)
        {
            if (year < 2000 || year > 2200) return BadRequest(new { error = "A valid financial year is required." });
            var version = await _db.PublicSectorBudgetVersions.Where(x => x.CompanyId == CompanyId &&
                    x.FinancialYear == year && x.AccountingBasis == AccountingBasis.Cash &&
                    x.Status == PublicSectorBudgetVersionStatus.Approved)
                .OrderByDescending(x => x.Kind).ThenByDescending(x => x.VersionNumber).FirstOrDefaultAsync(ct);
            if (version == null) return BadRequest(new { error = "An approved cash-basis budget version is required." });

            var actuals = await _db.PublicSectorBudgetExecutionActuals.Where(x =>
                x.CompanyId == CompanyId && x.BudgetVersionId == version.Id &&
                x.EffectiveDate >= version.PeriodStart && x.EffectiveDate < version.PeriodEnd).ToListAsync(ct);
            var capturedBankSourceIds = actuals.Where(x => x.SourceKind == PublicSectorBudgetActualSourceKind.BankTransaction)
                .Select(x => x.SourceRecordId).Distinct().ToArray();
            var arReceiptIds = actuals.Where(x => x.SourceKind == PublicSectorBudgetActualSourceKind.ArReceipt)
                .Select(x => x.SourceRecordId).Distinct().ToArray();
            var apPaymentIds = actuals.Where(x => x.SourceKind == PublicSectorBudgetActualSourceKind.ApPayment)
                .Select(x => x.SourceRecordId).Distinct().ToArray();
            var reviewedExclusions = await _publicSector.GetReviewedCashSourceExclusionsAsync(
                CompanyId, version.Id, ct);
            var excludedBankSourceIds = reviewedExclusions.Where(x => x.SourceKind == "BankAccount")
                .Select(x => x.SourceRecordId).Distinct().ToArray();
            var excludedArReceiptIds = reviewedExclusions.Where(x => x.SourceKind == "ReceivablesControl")
                .Select(x => x.SourceRecordId).Distinct().ToArray();
            var excludedApPaymentIds = reviewedExclusions.Where(x => x.SourceKind == "PayablesControl")
                .Select(x => x.SourceRecordId).Distinct().ToArray();
            var capturedSettlementJournalIds = await _db.ArReceipts
                .Where(x => x.CompanyId == CompanyId && arReceiptIds.Contains(x.Id) && x.JournalEntryId.HasValue)
                .Select(x => x.JournalEntryId!.Value)
                .Concat(_db.ApPayments.Where(x => x.CompanyId == CompanyId &&
                    apPaymentIds.Contains(x.Id) && x.JournalEntryId.HasValue)
                    .Select(x => x.JournalEntryId!.Value))
                .Distinct().ToArrayAsync(ct);

            var capturedBankJournalIds = capturedBankSourceIds.Length == 0
                ? Array.Empty<Guid>()
                : await _db.BankTransactions.Where(x => x.CompanyId == CompanyId &&
                        capturedBankSourceIds.Contains(x.Id) && x.JournalEntryId.HasValue)
                    .Select(x => x.JournalEntryId!.Value).Distinct().ToArrayAsync(ct);
            var postedArReceipts = await _db.ArReceipts.Where(x =>
                    x.CompanyId == CompanyId && x.ReceiptDate >= version.PeriodStart &&
                    x.ReceiptDate < version.PeriodEnd && x.JournalEntryId.HasValue &&
                    _db.JournalEntries.Any(j => j.Id == x.JournalEntryId.Value &&
                        j.CompanyId == CompanyId && j.Status == JournalStatus.Posted))
                .Select(x => new { x.Id, JournalEntryId = x.JournalEntryId!.Value }).ToListAsync(ct);
            var postedApPayments = await _db.ApPayments.Where(x =>
                    x.CompanyId == CompanyId && x.PaymentDate >= version.PeriodStart &&
                    x.PaymentDate < version.PeriodEnd && x.JournalEntryId.HasValue &&
                    _db.JournalEntries.Any(j => j.Id == x.JournalEntryId.Value &&
                        j.CompanyId == CompanyId && j.Status == JournalStatus.Posted))
                .Select(x => new { x.Id, JournalEntryId = x.JournalEntryId!.Value }).ToListAsync(ct);
            var missingArSettlementCoverage = postedArReceipts.Count(x =>
                !arReceiptIds.Contains(x.Id) && !excludedArReceiptIds.Contains(x.Id) &&
                !capturedBankJournalIds.Contains(x.JournalEntryId));
            var missingApSettlementCoverage = postedApPayments.Count(x =>
                !apPaymentIds.Contains(x.Id) && !excludedApPaymentIds.Contains(x.Id) &&
                !capturedBankJournalIds.Contains(x.JournalEntryId));
            // AR/AP actuals cover the same posted bank movement through their settlement journal.
            var periodBankMovements = _db.BankTransactions.Where(x => x.CompanyId == CompanyId &&
                x.TransactionDate >= version.PeriodStart && x.TransactionDate < version.PeriodEnd);
            var uncapturedPostedMovements = await periodBankMovements.CountAsync(x =>
                !x.IsReconciled || !x.JournalEntryId.HasValue ||
                !_db.JournalEntries.Any(j => j.Id == x.JournalEntryId.Value &&
                    j.CompanyId == CompanyId && j.Status == JournalStatus.Posted) ||
                (!capturedBankSourceIds.Contains(x.Id) && !excludedBankSourceIds.Contains(x.Id) &&
                 !capturedSettlementJournalIds.Contains(x.JournalEntryId.Value)), ct);
            var pendingActuals = actuals.Count(x =>
                x.Status == PublicSectorBudgetActualStatus.Draft ||
                x.Status == PublicSectorBudgetActualStatus.PendingCertification ||
                x.Status == PublicSectorBudgetActualStatus.Rejected);
            var unclassifiedCashActuals = actuals.Count(x =>
                (x.Status == PublicSectorBudgetActualStatus.Certified ||
                 x.Status == PublicSectorBudgetActualStatus.Reversed) &&
                x.CashFlowSection is not (CashFlowCategory.Operating or CashFlowCategory.Investing or CashFlowCategory.Financing));
            var certifiedActualsForValidation = actuals.Where(x =>
                x.Status == PublicSectorBudgetActualStatus.Certified ||
                x.Status == PublicSectorBudgetActualStatus.Reversed).ToList();
            var invalidCertifiedActuals = 0;
            foreach (var actual in certifiedActualsForValidation)
            {
                if (!await _publicSector.IsCertifiedCashActualSourceValidAsync(CompanyId, actual, ct))
                    invalidCertifiedActuals++;
            }
            var certified = actuals.Where(x =>
                x.Status == PublicSectorBudgetActualStatus.Certified ||
                x.Status == PublicSectorBudgetActualStatus.Reversed).ToList();
            decimal Actual(CashFlowCategory section) => certified.Where(x => x.CashFlowSection == section)
                .Sum(x => x.EventKind == PublicSectorBudgetActualEventKind.CashReceipt ? x.Amount : -x.Amount);

            // The budget-to-cash-flow bridge must use the legal entity's selected framework;
            // never inherit the CashFlowStatementService's legacy IFRS default in a sector report.
            var selectedJurisdiction = await _db.TenantJurisdictions
                .Where(x => x.CompanyId == CompanyId)
                .OrderByDescending(x => x.IsPrimary)
                .ThenBy(x => x.CountryCode)
                .Select(x => new { x.CountryCode, x.ReportingFramework })
                .FirstOrDefaultAsync(ct);
            var reportingFrameworkCode = string.IsNullOrWhiteSpace(selectedJurisdiction?.ReportingFramework)
                ? null : selectedJurisdiction.ReportingFramework.Trim().ToUpperInvariant();
            var requiresIfrs18 = reportingFrameworkCode == "IFRS" &&
                version.PeriodStart.Date >= new DateTime(2027, 1, 1);
            if (reportingFrameworkCode == "IFRS" && !requiresIfrs18 &&
                !string.IsNullOrWhiteSpace(selectedJurisdiction?.CountryCode) && _frameworkProfiles != null)
            {
                var effectiveStandards = await _frameworkProfiles.GetEffectiveStandardsAsync(
                    CompanyId, selectedJurisdiction!.CountryCode!, "IFRS", version.PeriodStart.Date, ct);
                requiresIfrs18 = effectiveStandards.Any(x =>
                    string.Equals(x.Code.Replace(" ", string.Empty), "IFRS18", StringComparison.OrdinalIgnoreCase));
            }
            var ifrs18Presentation = requiresIfrs18 && _ifrs18Presentation != null
                ? await _ifrs18Presentation.GetPresentationAsync(
                    CompanyId, version.PeriodStart.Date, version.PeriodEnd.AddTicks(-1), ct)
                : null;
            var ias7Policies = _ifrs18Presentation != null && !requiresIfrs18 &&
                (reportingFrameworkCode is "IFRS" or "IFRS_FOR_SME" or "IPSAS_ACCRUAL")
                ? await _ifrs18Presentation.GetIas7CashFlowPoliciesAsync(CompanyId, ct)
                : Array.Empty<Ias7CashFlowPolicyRecord>();
            // CashFlowStatementService uses an inclusive period end; pass the final
            // representable instant before the budget's exclusive end to preserve the cut-off.
            var cashFlow = await _cashFlow.GetStatementAsync(CompanyId, version.PeriodStart,
                version.PeriodEnd.AddTicks(-1), ct, ifrs18Presentation, requiresIfrs18,
                ias7Policies, reportingFrameworkCode,
                requireIncomeTaxCashFlowEvidence: reportingFrameworkCode is "IFRS" or "IFRS_FOR_SME" or "US_GAAP" or "IPSAS_ACCRUAL");
            // Reconciliation rows are tied to the registered financial-statement entity,
            // not an arbitrary entity label supplied by a client.
            var statementEntityName = await _db.Companies.IgnoreQueryFilters()
                .Where(x => x.Id == CompanyId).Select(x => x.Name).SingleAsync(ct);
            // Only adjustments approved for this exact budget version, reporting period
            // and reporting entity may enter this bridge. A year-wide aggregate can otherwise
            // import approvals from another budget revision or reporting window.
            var approvedAdjustments = await _db.PublicSectorBudgetReconciliations.Where(x =>
                x.CompanyId == CompanyId && x.FinancialYear == year &&
                x.BudgetVersionId == version.Id &&
                x.StatementPeriodStart == version.PeriodStart &&
                x.StatementPeriodEnd == version.PeriodEnd &&
                x.StatementEntityScope == statementEntityName &&
                (x.StatementSection == "Operating" || x.StatementSection == "Investing" ||
                 x.StatementSection == "Financing") &&
                x.Status == PublicSectorBudgetReconciliationStatus.Approved)
                .OrderBy(x => x.StatementSection).ThenBy(x => x.Id).ToListAsync(ct);
            var adjustments = new List<PublicSectorBudgetReconciliation>();
            var invalidApprovedAdjustments = 0;
            foreach (var adjustment in approvedAdjustments)
            {
                try
                {
                    var candidate = await _publicSector.GetAutomaticCashFlowBudgetReconciliationCandidateAsync(
                        CompanyId, year, version.Id, adjustment.StatementSection, ct);
                    var amountMatches = adjustment.StatementSection switch
                    {
                        "Operating" => adjustment.OperatingAmount == candidate.ExpectedAdjustment &&
                            adjustment.InvestingAmount == 0m && adjustment.FinancingAmount == 0m,
                        "Investing" => adjustment.InvestingAmount == candidate.ExpectedAdjustment &&
                            adjustment.OperatingAmount == 0m && adjustment.FinancingAmount == 0m,
                        "Financing" => adjustment.FinancingAmount == candidate.ExpectedAdjustment &&
                            adjustment.OperatingAmount == 0m && adjustment.InvestingAmount == 0m,
                        _ => false
                    };
                    if (adjustment.Type != candidate.Type ||
                        adjustment.SourceFingerprint != candidate.SourceFingerprint ||
                        (adjustment.IsNoDifferenceAttestation
                            ? candidate.ExpectedAdjustment != 0m
                            : !amountMatches))
                    {
                        invalidApprovedAdjustments++;
                        continue;
                    }
                    adjustments.Add(adjustment);
                }
                catch (InvalidOperationException) { invalidApprovedAdjustments++; }
            }
            decimal Adjustment(string section, Func<PublicSectorBudgetReconciliation, decimal> selector) =>
                adjustments.Where(x => x.StatementSection == section).Sum(selector);
            var budgetOperating = Actual(CashFlowCategory.Operating);
            var budgetInvesting = Actual(CashFlowCategory.Investing);
            var budgetFinancing = Actual(CashFlowCategory.Financing);
            var operatingDifference = cashFlow.NetCashFromOperating - budgetOperating;
            var investingDifference = cashFlow.NetCashFromInvesting - budgetInvesting;
            var financingDifference = cashFlow.NetCashFromFinancing - budgetFinancing;
            var operatingAdjustment = Adjustment("Operating", x => x.OperatingAmount);
            var investingAdjustment = Adjustment("Investing", x => x.InvestingAmount);
            var financingAdjustment = Adjustment("Financing", x => x.FinancingAmount);
            var noSourceBackedCashActuals = actuals.Count == 0;
            // When there are no actuals, the period is acceptable only if it is genuinely nil
            // and has a current nil-return, or if every posted source record is covered by a
            // reason-coded exclusion that has passed independent record-level review.
            var certifiedZeroActivity = noSourceBackedCashActuals &&
                await _publicSector.HasValidCertifiedZeroActivityAttestationAsync(CompanyId, version.Id, ct);
            var periodBankPopulationCount = await _db.BankTransactions.CountAsync(x =>
                x.CompanyId == CompanyId && x.TransactionDate >= version.PeriodStart &&
                x.TransactionDate < version.PeriodEnd, ct);
            var sourceActivityCoveredByExclusions = noSourceBackedCashActuals &&
                reviewedExclusions.Count > 0 &&
                periodBankPopulationCount == excludedBankSourceIds.Length &&
                postedArReceipts.Count == excludedArReceiptIds.Length &&
                postedApPayments.Count == excludedApPaymentIds.Length;
            // A source-backed cash bridge also requires every required entry in the approved
            // expected-source register to have an independently reviewed period submission.
            // This checks the registered population only; it does not certify that the register
            // itself is complete. That separate control remains a release blocker.
            var expectedSources = await _db.PublicSectorExpectedCashSources.Where(x =>
                x.CompanyId == CompanyId && x.BudgetVersionId == version.Id).ToListAsync(ct);
            var sourceSubmissions = (await _db.PublicSectorCashSourceSubmissions.Where(x =>
                x.CompanyId == CompanyId && x.BudgetVersionId == version.Id).ToListAsync(ct))
                .GroupBy(x => x.ExpectedCashSourceId)
                .Select(group => group.OrderByDescending(x => x.SubmissionRevision).First()).ToList();
            var expectedSourceRegisterPresent = expectedSources.Count > 0;
            var expectedSourceRegisterApproved = expectedSourceRegisterPresent &&
                expectedSources.All(x => x.Status == "Approved");
            var requiredExpectedSources = expectedSources.Where(x => x.IsRequired).ToList();
            var requiredSourceSubmissionsReviewed = requiredExpectedSources.All(source =>
                sourceSubmissions.Any(submission => submission.ExpectedCashSourceId == source.Id &&
                    submission.Status == "Reviewed"));
            var allExpectedSourceSubmissionsReviewed = expectedSources.All(source =>
                sourceSubmissions.Any(submission => submission.ExpectedCashSourceId == source.Id &&
                    submission.Status == "Reviewed" && submission.RecordLevelStatus == "Reviewed"));
            var requiredSourceRecordReconciliationsReviewed = requiredExpectedSources.All(source =>
                sourceSubmissions.Any(submission => submission.ExpectedCashSourceId == source.Id &&
                    submission.Status == "Reviewed" && submission.RecordLevelStatus == "Reviewed"));
            var noUnreviewedSourceSubmissions = sourceSubmissions.All(x =>
                x.Status == "Reviewed" && x.RecordLevelStatus == "Reviewed");
            var registeredSourceSubmissionCoverageComplete = expectedSourceRegisterPresent &&
                expectedSourceRegisterApproved && requiredSourceSubmissionsReviewed &&
                allExpectedSourceSubmissionsReviewed && noUnreviewedSourceSubmissions;
            var registerAttestation = await _db.PublicSectorExpectedCashSourceRegisterAttestations
                .Where(x => x.CompanyId == CompanyId && x.BudgetVersionId == version.Id)
                .OrderByDescending(x => x.CreatedAt).FirstOrDefaultAsync(ct);
            var expectedSourceRegisterCompletenessCertified = registerAttestation != null &&
                registerAttestation.Status == "Certified" && registerAttestation.CertifiedBy.HasValue &&
                registerAttestation.CertifiedAt.HasValue &&
                registerAttestation.ExpectedSourceCount == expectedSources.Count &&
                registerAttestation.EntityScope == version.EntityScope &&
                expectedSourceRegisterApproved && allExpectedSourceSubmissionsReviewed;

            // A source is record-complete only after every registered population has a reviewed
            // transaction-level reconciliation, including zero-record submissions.
            var recordLevelSourceReconciliationComplete = expectedSourceRegisterPresent &&
                allExpectedSourceSubmissionsReviewed && noUnreviewedSourceSubmissions;
            var liveSourceRegisterComplete = await _publicSector.HasCompleteCashSourceRegisterAsync(
                CompanyId, version.Id, ct);
            var sourceCoverageComplete = (noSourceBackedCashActuals
                    ? certifiedZeroActivity || sourceActivityCoveredByExclusions
                    : true) &&
                uncapturedPostedMovements == 0 && missingArSettlementCoverage == 0 &&
                missingApSettlementCoverage == 0 && pendingActuals == 0 && invalidCertifiedActuals == 0 &&
                unclassifiedCashActuals == 0 && registeredSourceSubmissionCoverageComplete &&
                recordLevelSourceReconciliationComplete &&
                expectedSourceRegisterCompletenessCertified && liveSourceRegisterComplete;
            var operatingBridgeDifference = operatingDifference - operatingAdjustment;
            var investingBridgeDifference = investingDifference - investingAdjustment;
            var financingBridgeDifference = financingDifference - financingAdjustment;
            // The budget-to-cash-flow bridge is not complete if the underlying Statement of Cash
            // Flows itself fails to reconcile opening cash plus net movement to closing cash.
            // Keep this independent from the three section bridges: both controls must pass.
            var cashFlowStatementReconciled = reportingFrameworkCode != null &&
                cashFlow.ReconciliationDifference == 0m &&
                cashFlow.ClassificationExceptions.Count == 0 &&
                cashFlow.IncomeTaxCashFlowEvidenceComplete;
            var reconciled = sourceCoverageComplete && cashFlowStatementReconciled &&
                invalidApprovedAdjustments == 0 &&
                operatingBridgeDifference == 0m && investingBridgeDifference == 0m &&
                financingBridgeDifference == 0m;

            return Ok(new
            {
                version.Id, version.FinancialYear, version.Currency,
                SourceCoverageComplete = sourceCoverageComplete,
                NoSourceBackedCashActuals = noSourceBackedCashActuals,
                CertifiedZeroActivityAttestationValid = certifiedZeroActivity,
                SourceActivityCoveredByReviewedExclusions = sourceActivityCoveredByExclusions,
                ExpectedSourceRegisterPresent = expectedSourceRegisterPresent,
                ExpectedSourceRegisterApproved = expectedSourceRegisterApproved,
                RequiredExpectedSources = requiredExpectedSources.Count,
                RequiredSourceSubmissionsReviewed = requiredExpectedSources.Count(x =>
                    sourceSubmissions.Any(s => s.ExpectedCashSourceId == x.Id && s.Status == "Reviewed")),
                RequiredSourceRecordReconciliationsReviewed = requiredExpectedSources.Count(x =>
                    sourceSubmissions.Any(s => s.ExpectedCashSourceId == x.Id &&
                        s.Status == "Reviewed" && s.RecordLevelStatus == "Reviewed")),
                RegisteredSourceSubmissionCoverageComplete = registeredSourceSubmissionCoverageComplete,
                RecordLevelSourceReconciliationComplete = recordLevelSourceReconciliationComplete,
                ExpectedSourceRegisterCompletenessCertified = expectedSourceRegisterCompletenessCertified,
                LiveSourceRegisterComplete = liveSourceRegisterComplete,
                ExpectedSourceRegisterAttestationStatus = registerAttestation?.Status,
                ExpectedSourceRegisterAttestationEvidence = registerAttestation?.EvidenceReference,
                UncapturedOrUnreconciledPostedBankMovements = uncapturedPostedMovements,
                MissingPostedArSettlementCoverage = missingArSettlementCoverage,
                MissingPostedApSettlementCoverage = missingApSettlementCoverage,
                PendingOrDraftActuals = pendingActuals,
                InvalidCertifiedActuals = invalidCertifiedActuals,
                UnclassifiedCashActuals = unclassifiedCashActuals,
                CashFlowStatementReconciled = cashFlowStatementReconciled,
                CashFlowStatementReconciliationDifference = cashFlow.ReconciliationDifference,
                InvalidApprovedAdjustments = invalidApprovedAdjustments,
                Reconciled = reconciled,
                Sections = new[]
                {
                    new { Section = "Operating", BudgetBasisActual = budgetOperating,
                        StatementOfCashFlowsActual = cashFlow.NetCashFromOperating,
                        RequiredAdjustment = operatingDifference, ApprovedAdjustment = operatingAdjustment,
                        UnreconciledDifference = operatingBridgeDifference },
                    new { Section = "Investing", BudgetBasisActual = budgetInvesting,
                        StatementOfCashFlowsActual = cashFlow.NetCashFromInvesting,
                        RequiredAdjustment = investingDifference, ApprovedAdjustment = investingAdjustment,
                        UnreconciledDifference = investingBridgeDifference },
                    new { Section = "Financing", BudgetBasisActual = budgetFinancing,
                        StatementOfCashFlowsActual = cashFlow.NetCashFromFinancing,
                        RequiredAdjustment = financingDifference, ApprovedAdjustment = financingAdjustment,
                        UnreconciledDifference = financingBridgeDifference }
                },
                ApprovedAdjustments = adjustments
            });
        }

        [HttpGet("cash-period-attestations")]
        [HasPermission(Permissions.ReportsFinancialRead)]
        public async Task<IActionResult> GetCashPeriodAttestations([FromQuery] int year, CancellationToken ct)
        {
            var items = await _db.PublicSectorCashPeriodAttestations
                .Where(x => x.CompanyId == CompanyId && x.PeriodStart.Year == year)
                .OrderBy(x => x.PeriodStart).ToListAsync(ct);
            return Ok(items);
        }

        [HttpPost("cash-period-attestations")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> CreateCashPeriodAttestation(CreateCashPeriodAttestationRequest req, CancellationToken ct)
        {
            try
            {
                return Ok(await _publicSector.CreateCashPeriodAttestationAsync(CompanyId,
                    req.BudgetVersionId, req.EvidenceReference, UserId, ct));
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("cash-period-attestations/{id}/submit")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> SubmitCashPeriodAttestation(Guid id, CancellationToken ct)
        {
            try { return Ok(await _publicSector.SubmitCashPeriodAttestationAsync(CompanyId, id, UserId, ct)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("cash-period-attestations/{id}/certify")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> CertifyCashPeriodAttestation(Guid id, CancellationToken ct)
        {
            try { return Ok(await _publicSector.CertifyCashPeriodAttestationAsync(CompanyId, id, UserId, ct)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("budget-execution-actuals")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> CreateBudgetExecutionActual(CreateBudgetExecutionActualRequest req, CancellationToken ct)
        {
            try
            {
                var actual = await _publicSector.CreateBudgetExecutionActualAsync(CompanyId,
                    req.BudgetVersionId, req.BudgetVersionLineId, req.EventKind, req.SourceKind,
                    req.SourceRecordId, req.EffectiveDate, req.CashFlowSection, UserId, ct);
                return Ok(actual);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("budget-execution-actuals/{id}/reverse")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> ReverseBudgetExecutionActual(Guid id, CreateBudgetExecutionActualReversalRequest req, CancellationToken ct)
        {
            try { return Ok(await _publicSector.CreateBudgetExecutionActualReversalAsync(CompanyId, id, req.Reason, UserId, req.ExternalCashbookReversalTransactionId, ct)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("budget-execution-actuals/{id}/submit")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> SubmitBudgetExecutionActual(Guid id, CancellationToken ct)
        {
            try { return Ok(await _publicSector.SubmitBudgetExecutionActualAsync(CompanyId, id, UserId, ct)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("budget-execution-actuals/{id}/certify")]
        [HasPermission(Permissions.PublicSectorBudgetOverride)]
        public async Task<IActionResult> CertifyBudgetExecutionActual(Guid id, CancellationToken ct)
        {
            try { return Ok(await _publicSector.CertifyBudgetExecutionActualAsync(CompanyId, id, UserId, ct)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }
    }
}
