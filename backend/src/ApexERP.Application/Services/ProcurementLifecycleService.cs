using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services;

public sealed record ProposedAwardRecipient(
    Guid VendorId,
    string DeliveryAddress,
    string DeliveryEvidenceReference,
    string DeliveryStatus);

public sealed record ProposedAwardNoticeResult(
    Guid NoticeEventId,
    Guid StandstillEventId,
    Guid TenderNoticeId,
    Guid WinningBidId,
    DateTime IssuedAtUtc,
    DateOnly MinimumStandstillExpiryDate,
    int MinimumWorkingDays,
    IReadOnlyList<ZimbabweProcurementCalendarVersion> CalendarVersions,
    int RecipientCount);
public sealed record ProcurementAwardPublicationMonitoringResult(
    int Raised, int AlreadyTracked, int Overdue, int Late);

public sealed record ProcurementFileRegisterResult(Guid ProposalEventId, string DocumentType,
    string DocumentReference, string Title, int VersionNumber, string Sha256, string Confidentiality,
    string Status, Guid SubmittedBy, Guid? ReviewedBy,
    string? RetentionScheduleReference = null, DateOnly? RetentionExpiresOn = null,
    bool UnderLegalHold = false, bool Disposed = false);

public sealed record ProcurementEvaluationCommitteeMember(
    Guid UserId, string FullName, string Role, string ExpertiseArea,
    bool IsPmuAdviser, bool HasVotingRights, bool IsRequirementsOrTechnicalSpecificationsExpert,
    bool IsFinancialOfficer, bool IsAdditionalExpertiseMember, bool ConflictDeclared,
    string ConflictDeclarationEvidenceReference, string? RecusalEvidenceReference,
    string AppointmentEvidenceReference);

public sealed record ProcurementPaymentMilestone(
    Guid ProposalEventId, Guid TenderNoticeId, string MilestoneReference, string Description,
    decimal Amount, string Currency, DateOnly DueDate, string Status,
    IReadOnlyList<Guid> ApInvoiceIds, decimal? CertifiedAmount, Guid PreparedBy, Guid? ReviewedBy,
    Guid? CertifiedBy);

/// <summary>Requested line schedule for a controlled public-sector PO change order.
/// A null PurchaseOrderLineId denotes a new line; existing lines must all be represented.</summary>
public sealed record ProcurementPurchaseOrderChangeLine(
    Guid? PurchaseOrderLineId, Guid InventoryItemId, decimal QuantityOrdered, decimal UnitCost);

public sealed record ProcurementPrequalificationApplication(
    Guid ApplicationEventId, Guid VendorId, string VendorName, string ApplicationReference,
    DateTime SubmittedAtUtc, string EvidenceReference, string Status, Guid SubmittedBy,
    Guid? ReviewedBy, string? DecisionReason);
public sealed record EvaluationReportBidSnapshot(
    Guid BidId, Guid VendorId, decimal PriceAmount, string Currency, DateTime SubmittedAtUtc,
    decimal PriceScore, decimal TechnicalScore, decimal LocalContentScore, decimal TotalScore,
    decimal PriceWeight, decimal TechnicalWeight, decimal LocalContentWeight);

public sealed record ProcurementEvaluationReportAttestationResult(
    Guid AttestationEventId, Guid FileProposalEventId, string ReportSha256,
    string CriteriaVersion, Guid RecommendedVendorId, int EligibleBidCount,
    Guid SubmittedBy, Guid? ReviewedBy, bool Accepted, bool SnapshotCurrent,
    string? FailureReason = null);

public sealed record ProcurementPrequalificationRegister(
    Guid NoticeEventId, string NoticeReference, DateOnly GazettePublicationDate,
    DateOnly ApplicationDeadline, int MinimumWorkingDays,
    IReadOnlyList<ZimbabweProcurementCalendarVersion> CalendarVersions,
    IReadOnlyList<ProcurementPrequalificationApplication> Applications);

public sealed record ProcurementAwardPublicationStatus(
    Guid TenderNoticeId, DateOnly AwardDateZimbabwe, DateOnly PublicationDueDate,
    bool PublicationRecorded, bool AuthorityCopySubmitted, bool IndependentlyReviewed,
    bool ReviewAccepted, bool IsOverdue, bool IsComplete, bool IsLate,
    IReadOnlyList<string> Blockers);

public sealed record ProcurementStandstillStatus(
    Guid TenderNoticeId,
    DateOnly NoticeIssuedDateZimbabwe,
    DateOnly MinimumExpiryDate,
    DateOnly EffectiveExpiryDate,
    int MinimumWorkingDays,
    int InformationRequestCount,
    int UnresolvedDeterminationCount,
    int UnansweredExtendingRequestCount,
    int ChallengeCount,
    int UnresolvedChallengeDeterminationCount,
    int ActiveChallengeHoldCount,
    bool StandstillPeriodExpired,
    IReadOnlyList<string> Blockers,
    IReadOnlyList<ZimbabweProcurementCalendarVersion> CalendarVersions);

public sealed class ProcurementLifecycleService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly ApexErpDbContext _db;
    private readonly ZimbabweProcurementCalendarService _calendar;
    private readonly AuditService _audit;
    private readonly Func<DateTime> _utcNow;
    private readonly PublicSectorService? _publicSector;
    private readonly ProcurementDocumentStorageVerifierRegistry _procurementStorageVerifiers;
    private readonly ProcurementAuthorityEvidenceVerifierRegistry _procurementAuthorityVerifiers;

    public ProcurementLifecycleService(ApexErpDbContext db,
        ZimbabweProcurementCalendarService calendar, AuditService? audit = null,
        Func<DateTime>? utcNow = null, PublicSectorService? publicSector = null,
        IEnumerable<IProcurementDocumentStorageVerifier>? procurementStorageVerifiers = null,
        IEnumerable<IProcurementAuthorityEvidenceVerifier>? procurementAuthorityVerifiers = null)
    {
        _db = db;
        _calendar = calendar;
        _audit = audit ?? new AuditService(db);
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
        _publicSector = publicSector;
        _procurementStorageVerifiers = new ProcurementDocumentStorageVerifierRegistry(procurementStorageVerifiers);
        _procurementAuthorityVerifiers = new ProcurementAuthorityEvidenceVerifierRegistry(procurementAuthorityVerifiers);
    }

    /// <summary>
    /// Records the legally effective proposed-award notice only after dispatch/delivery evidence
    /// exists for every eligible bidder. The 14-working-day clock is calculated from the notice
    /// issue date using approved calendar versions and is recorded as a separate event.
    /// </summary>
    public Task<ProposedAwardNoticeResult> IssueProposedAwardNoticeAsync(
        Guid companyId, Guid tenderNoticeId, Guid winningBidId, string noticeReference,
        IReadOnlyCollection<ProposedAwardRecipient> recipients, Guid actorId,
        string idempotencyKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(noticeReference))
            throw new InvalidOperationException("A proposed-award notice reference is required.");
        if (string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("An idempotency key is required.");
        if (recipients == null || recipients.Count == 0)
            throw new InvalidOperationException("Every eligible bidder must receive the proposed-award notice.");
        if (recipients.Any(x => x.VendorId == Guid.Empty ||
            string.IsNullOrWhiteSpace(x.DeliveryAddress) ||
            string.IsNullOrWhiteSpace(x.DeliveryEvidenceReference) ||
            !string.Equals(x.DeliveryStatus, "Delivered", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Every bidder notification must have a recipient, successful delivery status and delivery evidence.");

        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);

            var prior = await _db.ProcurementLifecycleEvents.FirstOrDefaultAsync(x =>
                x.CompanyId == companyId && x.TenderNoticeId == tenderNoticeId &&
                x.IdempotencyKey == idempotencyKey, token);
            if (prior != null)
            {
                if (prior.EventType != "ProposedAwardNoticeIssued")
                    throw new InvalidOperationException("The idempotency key has already been used for a different procurement event.");
                var priorPayload = JsonSerializer.Deserialize<NoticePayload>(prior.PayloadJson, JsonOptions)
                    ?? throw new InvalidOperationException("The stored proposed-award notice event is invalid.");
                var requestedRecipients = recipients.OrderBy(x => x.VendorId).ToList();
                if (priorPayload.WinningBidId != winningBidId ||
                    !string.Equals(priorPayload.NoticeReference, noticeReference.Trim(), StringComparison.Ordinal) ||
                    !RecipientsMatch(priorPayload.Recipients, requestedRecipients))
                    throw new InvalidOperationException("The idempotency key was already used with a different proposed-award notice payload.");
                var standstill = await _db.ProcurementLifecycleEvents.FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.TenderNoticeId == tenderNoticeId &&
                    x.EventType == "StandstillStarted" &&
                    x.PayloadJson.Contains(prior.Id.ToString()), token)
                    ?? throw new InvalidOperationException("The proposed-award notice exists without its standstill event.");
                var replayedStandstillPayload = JsonSerializer.Deserialize<StandstillPayload>(standstill.PayloadJson, JsonOptions)!;
                return new ProposedAwardNoticeResult(prior.Id, standstill.Id, tenderNoticeId,
                    priorPayload.WinningBidId, prior.EventAtUtc, replayedStandstillPayload.MinimumExpiryDate,
                    replayedStandstillPayload.MinimumWorkingDays, replayedStandstillPayload.CalendarVersions,
                    priorPayload.Recipients.Count);
            }

            if (await _db.ProcurementLifecycleEvents.AnyAsync(x =>
                x.CompanyId == companyId && x.TenderNoticeId == tenderNoticeId &&
                x.EventType == "ProposedAwardNoticeIssued", token))
                throw new InvalidOperationException("A proposed-award notice has already been issued for this tender; a replacement requires a separately authorised correction or cancellation event.");

            if (await _db.ProcurementLifecycleEvents.AnyAsync(x =>
                x.CompanyId == companyId && x.TenderNoticeId == tenderNoticeId &&
                x.EventType == "TenderAwardCancelled", token))
                throw new InvalidOperationException("The tender award has been cancelled; proposed-award notification is prohibited.");

            var tender = await _db.TenderNotices.FirstOrDefaultAsync(x =>
                x.Id == tenderNoticeId && x.CompanyId == companyId, token)
                ?? throw new InvalidOperationException("Tender notice not found.");
            if (tender.Status != ApexERP.Domain.Common.TenderStatus.Awarded || !tender.AwardedVendorId.HasValue)
                throw new InvalidOperationException("The tender must have an approved and finalised award before proposed-award notification.");
            var winningBid = await _db.TenderBids.FirstOrDefaultAsync(x =>
                x.Id == winningBidId && x.CompanyId == companyId &&
                x.TenderNoticeId == tenderNoticeId && x.VendorId == tender.AwardedVendorId &&
                !x.IsLateRejected, token)
                ?? throw new InvalidOperationException("The winning bid does not match the awarded vendor and tender.");

            var eligibleVendorIds = await _db.TenderBids.Where(x =>
                x.CompanyId == companyId && x.TenderNoticeId == tenderNoticeId && !x.IsLateRejected)
                .Select(x => x.VendorId).Distinct().ToListAsync(token);
            var recipientVendorIds = recipients.Select(x => x.VendorId).ToArray();
            if (recipientVendorIds.Distinct().Count() != recipientVendorIds.Length ||
                !eligibleVendorIds.OrderBy(x => x).SequenceEqual(recipientVendorIds.OrderBy(x => x)))
                throw new InvalidOperationException("The notification recipient snapshot must contain every eligible bidder exactly once.");

            var issuedAt = NormaliseUtc(_utcNow());
            var zimbabweDate = DateOnly.FromDateTime(issuedAt.AddHours(2));
            var deadline = await _calendar.CalculateWorkingDayDeadlineAsync(companyId, zimbabweDate, 14, token);
            var recipientSnapshot = recipients.OrderBy(x => x.VendorId).ToList();
            var noticePayload = new NoticePayload(1, winningBid.Id, winningBid.VendorId,
                noticeReference.Trim(), zimbabweDate, deadline.MinimumClosingDate,
                deadline.CalendarVersions, recipientSnapshot);
            var noticeEvent = await AppendEventAsync(companyId, tenderNoticeId,
                "ProposedAwardNoticeIssued", noticePayload, actorId, idempotencyKey, token, issuedAt);

            var standstillPayload = new StandstillPayload(1, noticeEvent.Id,
                deadline.MinimumClosingDate, 14, deadline.CalendarVersions);
            var standstillEvent = await AppendEventAsync(companyId, tenderNoticeId,
                "StandstillStarted", standstillPayload, actorId, idempotencyKey + ":standstill", token, issuedAt);

            _audit.Record(companyId, actorId, "Procurement.ProposedAwardNoticeIssued", "PublicSector",
                nameof(TenderNotice), tenderNoticeId, null,
                new { NoticeEventId = noticeEvent.Id, StandstillEventId = standstillEvent.Id,
                    winningBid.Id, deadline.MinimumClosingDate, RecipientCount = recipientSnapshot.Count,
                    CalendarVersions = deadline.CalendarVersions });
            await _db.SaveChangesAsync(token);
            return new ProposedAwardNoticeResult(noticeEvent.Id, standstillEvent.Id, tenderNoticeId,
                winningBid.Id, issuedAt, deadline.MinimumClosingDate, 14,
                deadline.CalendarVersions, recipientSnapshot.Count);
        }, ct);
    }

    /// <summary>Records receipt of a bidder's section 67(2) information request.
    /// The request itself does not automatically extend the standstill; an authorised,
    /// independent determination is required.</summary>
    public Task<ProcurementLifecycleEvent> RecordInformationRequestAsync(
        Guid companyId, Guid tenderNoticeId, Guid requestingVendorId, string requestReference,
        DateTime receivedAtUtc, string evidenceReference, Guid actorId, string idempotencyKey,
        CancellationToken ct = default)
    {
        if (requestingVendorId == Guid.Empty || string.IsNullOrWhiteSpace(requestReference) ||
            string.IsNullOrWhiteSpace(evidenceReference) || string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("A bidder, request reference, receipt evidence and idempotency key are required.");
        var receivedAt = NormaliseUtc(receivedAtUtc);
        if (receivedAt > DateTime.UtcNow.AddMinutes(5))
            throw new InvalidOperationException("The recorded request receipt time cannot be in the future.");

        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            if (events.Any(x => x.EventType == "TenderAwardCancelled"))
                throw new InvalidOperationException("The tender award has been cancelled; contract drafting is prohibited.");
            var noticeEvent = events.LastOrDefault(x => x.EventType == "ProposedAwardNoticeIssued")
                ?? throw new InvalidOperationException("A proposed-award notice must exist before an information request can be recorded.");
            var notice = JsonSerializer.Deserialize<NoticePayload>(noticeEvent.PayloadJson, JsonOptions)
                ?? throw new InvalidOperationException("The proposed-award notice event is invalid.");
            if (!notice.Recipients.Any(x => x.VendorId == requestingVendorId))
                throw new InvalidOperationException("The information request must come from a bidder included in the issued notice recipient snapshot.");
            if (receivedAt < noticeEvent.EventAtUtc)
                throw new InvalidOperationException("The information request receipt time cannot precede the proposed-award notice.");
            var payload = new InformationRequestPayload(1, requestingVendorId, requestReference.Trim(),
                receivedAt, evidenceReference.Trim());
            if (events.Any(x => x.IdempotencyKey == idempotencyKey))
                return await AppendEventAsync(companyId, tenderNoticeId, "StandstillInformationRequestReceived",
                    payload, actorId, idempotencyKey, token);
            var duplicateReference = events.Where(x => x.EventType == "StandstillInformationRequestReceived")
                .Select(x => JsonSerializer.Deserialize<InformationRequestPayload>(x.PayloadJson, JsonOptions))
                .Any(x => x?.RequestReference == payload.RequestReference);
            if (duplicateReference)
                throw new InvalidOperationException("An information request with this reference has already been recorded for the tender.");
            return await AppendEventAsync(companyId, tenderNoticeId, "StandstillInformationRequestReceived",
                payload, actorId, idempotencyKey, token);
        }, ct);
    }

    /// <summary>Stores an authorised determination of whether an information request legally
    /// extends the standstill. The decision-maker must be independent of the request recorder.</summary>
    public Task<ProcurementLifecycleEvent> DetermineInformationRequestEffectAsync(
        Guid companyId, Guid tenderNoticeId, Guid requestEventId, bool extendsStandstill,
        string determinationReason, string authorityEvidenceReference, Guid actorId,
        string idempotencyKey, CancellationToken ct = default)
    {
        if (requestEventId == Guid.Empty || string.IsNullOrWhiteSpace(determinationReason) ||
            string.IsNullOrWhiteSpace(authorityEvidenceReference) || string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("The request, reasoned determination, authority evidence and idempotency key are required.");

        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            var requestEvent = events.SingleOrDefault(x =>
                x.Id == requestEventId && x.EventType == "StandstillInformationRequestReceived")
                ?? throw new InvalidOperationException("The information request event was not found for this tender.");
            if (requestEvent.ActorId == actorId)
                throw new InvalidOperationException("The request recorder cannot determine the legal effect of their own request record.");
            var payload = new InformationRequestDeterminationPayload(1, requestEventId, extendsStandstill,
                determinationReason.Trim(), authorityEvidenceReference.Trim());
            if (events.Any(x => x.IdempotencyKey == idempotencyKey))
                return await AppendEventAsync(companyId, tenderNoticeId, "StandstillInformationRequestDetermined",
                    payload, actorId, idempotencyKey, token);
            var alreadyDetermined = events.Where(x => x.EventType == "StandstillInformationRequestDetermined")
                .Select(x => JsonSerializer.Deserialize<InformationRequestDeterminationPayload>(x.PayloadJson, JsonOptions))
                .Any(x => x?.RequestEventId == requestEventId);
            if (alreadyDetermined)
                throw new InvalidOperationException("This information request already has a determination; corrections must be recorded as a separately authorised review event.");
            return await AppendEventAsync(companyId, tenderNoticeId, "StandstillInformationRequestDetermined",
                payload, actorId, idempotencyKey, token);
        }, ct);
    }

    /// <summary>Records the evidenced supply of information in response to a bidder request.</summary>
    public Task<ProcurementLifecycleEvent> RecordInformationResponseSuppliedAsync(
        Guid companyId, Guid tenderNoticeId, Guid requestEventId, DateTime suppliedAtUtc,
        string responseReference, string evidenceReference, Guid actorId, string idempotencyKey,
        CancellationToken ct = default)
    {
        if (requestEventId == Guid.Empty || string.IsNullOrWhiteSpace(responseReference) ||
            string.IsNullOrWhiteSpace(evidenceReference) || string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("The request, response reference, supply evidence and idempotency key are required.");
        var suppliedAt = NormaliseUtc(suppliedAtUtc);
        if (suppliedAt > DateTime.UtcNow.AddMinutes(5))
            throw new InvalidOperationException("The recorded response supply time cannot be in the future.");

        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            var requestEvent = events.SingleOrDefault(x =>
                x.Id == requestEventId && x.EventType == "StandstillInformationRequestReceived")
                ?? throw new InvalidOperationException("The information request event was not found for this tender.");
            var request = JsonSerializer.Deserialize<InformationRequestPayload>(requestEvent.PayloadJson, JsonOptions)
                ?? throw new InvalidOperationException("The information request event payload is invalid.");
            var determinationEvent = events.Where(x => x.EventType == "StandstillInformationRequestDetermined")
                .Select(x => (Event: x, Payload: JsonSerializer.Deserialize<InformationRequestDeterminationPayload>(x.PayloadJson, JsonOptions)))
                .FirstOrDefault(x => x.Payload?.RequestEventId == requestEventId);
            if (determinationEvent.Event == null)
                throw new InvalidOperationException("The legal effect of the information request must be determined before recording the response.");
            if (determinationEvent.Event.ActorId == actorId)
                throw new InvalidOperationException("The legal decision-maker cannot be the sole actor recording supply of the response.");
            if (suppliedAt < request.ReceivedAtUtc)
                throw new InvalidOperationException("The response supply time cannot precede receipt of the information request.");
            var payload = new InformationResponsePayload(1, requestEventId, suppliedAt,
                responseReference.Trim(), evidenceReference.Trim());
            if (events.Any(x => x.IdempotencyKey == idempotencyKey))
                return await AppendEventAsync(companyId, tenderNoticeId, "StandstillInformationResponseSupplied",
                    payload, actorId, idempotencyKey, token);
            var alreadySupplied = events.Where(x => x.EventType == "StandstillInformationResponseSupplied")
                .Select(x => JsonSerializer.Deserialize<InformationResponsePayload>(x.PayloadJson, JsonOptions))
                .Any(x => x?.RequestEventId == requestEventId);
            if (alreadySupplied)
                throw new InvalidOperationException("A response-supplied event already exists for this request; corrections require a separately evidenced event.");
            return await AppendEventAsync(companyId, tenderNoticeId, "StandstillInformationResponseSupplied",
                payload, actorId, idempotencyKey, token);
        }, ct);
    }

    /// <summary>Records a bidder's request for the retained public-opening minutes.
    /// The request is available only where the immutable opening record confirms that minutes
    /// are available on request. The request and fulfilment are separately hash-chained events.</summary>
    public Task<ProcurementLifecycleEvent> RecordOpeningMinutesRequestAsync(
        Guid companyId, Guid tenderNoticeId, Guid requestingVendorId, string requestReference,
        DateTime receivedAtUtc, string evidenceReference, Guid actorId, string idempotencyKey,
        CancellationToken ct = default)
    {
        if (requestingVendorId == Guid.Empty || string.IsNullOrWhiteSpace(requestReference) ||
            string.IsNullOrWhiteSpace(evidenceReference) || string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("A bidder, request reference, receipt evidence and idempotency key are required.");
        var receivedAt = NormaliseUtc(receivedAtUtc);
        if (receivedAt > NormaliseUtc(_utcNow()).AddMinutes(5))
            throw new InvalidOperationException("The recorded minutes-request receipt time cannot be in the future.");

        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var tender = await _db.TenderNotices.SingleOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Id == tenderNoticeId, token)
                ?? throw new InvalidOperationException("Tender notice not found.");
            var openingSetting = await _db.CompanySettings.SingleOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Key == $"procurement.tender.opening:{tenderNoticeId:N}", token)
                ?? throw new InvalidOperationException("The tender has no retained public-opening minutes.");
            var opening = JsonSerializer.Deserialize<TenderBidOpeningDocument>(openingSetting.Value, JsonOptions)
                ?? throw new InvalidOperationException("The retained public-opening record is invalid.");
            if (!opening.MinutesAvailableOnRequest)
                throw new InvalidOperationException("The opening record does not attest that minutes are available to bidders on request.");
            if (!opening.BidEntries.Any(x => x.VendorId == requestingVendorId))
                throw new InvalidOperationException("Only a bidder recorded in the public-opening minutes may request those minutes.");
            if (receivedAt < opening.OpenedAt.UtcDateTime)
                throw new InvalidOperationException("A request for opening minutes cannot predate the public opening.");

            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            var payload = new OpeningMinutesRequestPayload(1, requestingVendorId,
                requestReference.Trim(), receivedAt, evidenceReference.Trim(), opening.MinutesEvidenceReference);
            if (events.Any(x => x.IdempotencyKey == idempotencyKey))
                return await AppendEventAsync(companyId, tenderNoticeId, "TenderOpeningMinutesRequested",
                    payload, actorId, idempotencyKey, token);
            var duplicate = events.Where(x => x.EventType == "TenderOpeningMinutesRequested")
                .Select(x => JsonSerializer.Deserialize<OpeningMinutesRequestPayload>(x.PayloadJson, JsonOptions))
                .Any(x => string.Equals(x?.RequestReference, payload.RequestReference, StringComparison.Ordinal));
            if (duplicate)
                throw new InvalidOperationException("An opening-minutes request with this reference already exists for the tender.");

            _audit.Record(companyId, actorId, "Procurement.OpeningMinutesRequested", "PublicSector",
                nameof(TenderNotice), tender.Id, null,
                new { requestingVendorId, RequestReference = payload.RequestReference, payload.ReceivedAtUtc });
            return await AppendEventAsync(companyId, tenderNoticeId, "TenderOpeningMinutesRequested",
                payload, actorId, idempotencyKey, token);
        }, ct);
    }

    /// <summary>Records evidenced fulfilment of a bidder's opening-minutes request.
    /// The requester cannot certify their own request as fulfilled.</summary>
    public Task<ProcurementLifecycleEvent> FulfilOpeningMinutesRequestAsync(
        Guid companyId, Guid tenderNoticeId, Guid requestEventId, DateTime suppliedAtUtc,
        string responseReference, string evidenceReference, Guid actorId, string idempotencyKey,
        CancellationToken ct = default)
    {
        if (requestEventId == Guid.Empty || string.IsNullOrWhiteSpace(responseReference) ||
            string.IsNullOrWhiteSpace(evidenceReference) || string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("The minutes request, response reference, fulfilment evidence and idempotency key are required.");
        var suppliedAt = NormaliseUtc(suppliedAtUtc);
        if (suppliedAt > NormaliseUtc(_utcNow()).AddMinutes(5))
            throw new InvalidOperationException("The recorded minutes-fulfilment time cannot be in the future.");

        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            var requestEvent = events.SingleOrDefault(x =>
                x.Id == requestEventId && x.EventType == "TenderOpeningMinutesRequested")
                ?? throw new InvalidOperationException("The opening-minutes request was not found for this tender.");
            var request = JsonSerializer.Deserialize<OpeningMinutesRequestPayload>(requestEvent.PayloadJson, JsonOptions)
                ?? throw new InvalidOperationException("The opening-minutes request payload is invalid.");
            if (requestEvent.ActorId == actorId)
                throw new InvalidOperationException("The request recorder cannot certify fulfilment of their own minutes request.");
            if (suppliedAt < request.ReceivedAtUtc)
                throw new InvalidOperationException("The minutes-fulfilment time cannot precede receipt of the request.");

            var payload = new OpeningMinutesFulfilmentPayload(1, requestEventId, suppliedAt,
                responseReference.Trim(), evidenceReference.Trim());
            if (events.Any(x => x.IdempotencyKey == idempotencyKey))
                return await AppendEventAsync(companyId, tenderNoticeId, "TenderOpeningMinutesFulfilled",
                    payload, actorId, idempotencyKey, token);
            var alreadyFulfilled = events.Where(x => x.EventType == "TenderOpeningMinutesFulfilled")
                .Select(x => JsonSerializer.Deserialize<OpeningMinutesFulfilmentPayload>(x.PayloadJson, JsonOptions))
                .Any(x => x?.RequestEventId == requestEventId);
            if (alreadyFulfilled)
                throw new InvalidOperationException("This opening-minutes request has already been fulfilled.");

            _audit.Record(companyId, actorId, "Procurement.OpeningMinutesFulfilled", "PublicSector",
                nameof(TenderNotice), tenderNoticeId, null,
                new { requestEventId, suppliedAt, ResponseReference = payload.ResponseReference });
            return await AppendEventAsync(companyId, tenderNoticeId, "TenderOpeningMinutesFulfilled",
                payload, actorId, idempotencyKey, token);
        }, ct);
    }

    /// <summary>Records the accounting-officer appointment and legally required composition
    /// of an evaluation committee for a procurement above the prescribed RFQ threshold.</summary>
    public Task<ProcurementLifecycleEvent> RecordEvaluationCommitteeAppointmentAsync(
        Guid companyId, Guid tenderNoticeId, string appointmentReference, string appointmentDocumentSha256,
        DateOnly appointmentDate, string appointingOfficerAuthorityEvidenceReference,
        IReadOnlyList<ProcurementEvaluationCommitteeMember> members, Guid actorId,
        string idempotencyKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(appointmentReference) || !IsSha256(appointmentDocumentSha256) ||
            appointmentDate == default || string.IsNullOrWhiteSpace(appointingOfficerAuthorityEvidenceReference) ||
            actorId == Guid.Empty || string.IsNullOrWhiteSpace(idempotencyKey) || members == null)
            throw new InvalidOperationException("The appointment reference, appointment-document SHA-256 digest, date, appointing-officer authority evidence, member roster and idempotency key are required.");

        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var tender = await _db.TenderNotices.SingleOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Id == tenderNoticeId, token)
                ?? throw new InvalidOperationException("Tender notice not found.");
            var scheduleSetting = await _db.CompanySettings.SingleOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Key == $"procurement.tender.schedule:{tenderNoticeId:N}", token)
                ?? throw new InvalidOperationException("The tender has no procurement estimate and threshold assessment.");
            var schedule = JsonSerializer.Deserialize<TenderProcurementScheduleDocument>(scheduleSetting.Value, JsonOptions)
                ?? throw new InvalidOperationException("The tender procurement schedule is invalid.");
            if (schedule.RequiresEvaluationCommittee != true ||
                !schedule.EvaluationCommitteeThresholdUsd.HasValue || !schedule.EstimatedPriceUsd.HasValue)
                throw new InvalidOperationException("This procurement is not classified as requiring an evaluation committee under the recorded statutory threshold assessment.");
            var existingEvents = await GetEventsAsync(companyId, tenderNoticeId, token);
            var isIdempotentRetry = existingEvents.Any(x => x.IdempotencyKey == idempotencyKey);
            if (tender.Status != TenderStatus.Open && !isIdempotentRetry)
                throw new InvalidOperationException("An evaluation committee must be appointed before evaluation begins.");
            if (appointmentDate > DateOnly.FromDateTime(NormaliseUtc(_utcNow()).AddHours(2)))
                throw new InvalidOperationException("The committee appointment date cannot be in the future.");
            if (members.Count < 4 || members.Any(x => x.UserId == Guid.Empty ||
                string.IsNullOrWhiteSpace(x.FullName) || string.IsNullOrWhiteSpace(x.Role) ||
                string.IsNullOrWhiteSpace(x.ExpertiseArea) ||
                string.IsNullOrWhiteSpace(x.ConflictDeclarationEvidenceReference) ||
                string.IsNullOrWhiteSpace(x.AppointmentEvidenceReference)) ||
                members.Select(x => x.UserId).Distinct().Count() != members.Count)
                throw new InvalidOperationException("The roster must contain at least four distinct, identified members with appointment and conflict-declaration evidence.");

            var pmuAdvisers = members.Where(x => x.IsPmuAdviser).ToList();
            var votingMembers = members.Where(x => x.HasVotingRights && !x.IsPmuAdviser && !x.ConflictDeclared).ToList();
            if (pmuAdvisers.Count != 1 || pmuAdvisers[0].HasVotingRights || pmuAdvisers[0].ConflictDeclared ||
                members.Any(x => x.IsPmuAdviser && x.HasVotingRights))
                throw new InvalidOperationException("Section 18 requires one non-conflicted procurement-management-unit member to attend as a non-voting adviser.");
            var technicalMember = votingMembers.FirstOrDefault(x => x.IsRequirementsOrTechnicalSpecificationsExpert);
            var financialMember = votingMembers.FirstOrDefault(x => x.IsFinancialOfficer &&
                (technicalMember == null || x.UserId != technicalMember.UserId));
            var additionalExpert = votingMembers.FirstOrDefault(x => x.IsAdditionalExpertiseMember &&
                (technicalMember == null || x.UserId != technicalMember.UserId) &&
                (financialMember == null || x.UserId != financialMember.UserId) &&
                new[] { "technical", "legal", "financial", "commercial" }.Contains(x.ExpertiseArea.Trim(), StringComparer.OrdinalIgnoreCase));
            if (votingMembers.Count < 3 || technicalMember == null || financialMember == null || additionalExpert == null)
                throw new InvalidOperationException("Section 18 requires at least three distinct voting members: a requirements/technical-specifications expert, a financial officer and a further member with technical, legal, financial or commercial expertise.");
            if (members.Any(x => x.ConflictDeclared &&
                (x.HasVotingRights || string.IsNullOrWhiteSpace(x.RecusalEvidenceReference))))
                throw new InvalidOperationException("A member who declares a conflict must be recused from voting and must have recusal evidence recorded.");

            var memberIds = members.Select(x => x.UserId).ToArray();
            var activeMembers = await _db.Users.Where(x => x.CompanyId == companyId &&
                memberIds.Contains(x.Id) && x.IsActive).Select(x => x.Id).ToListAsync(token);
            if (activeMembers.Count != memberIds.Length)
                throw new InvalidOperationException("Every committee member must be an active user of the procuring company.");
            if (memberIds.Contains(actorId))
                throw new InvalidOperationException("The appointing accounting officer must be independent of the appointed committee roster.");
            if (!await _db.Users.AnyAsync(x => x.CompanyId == companyId && x.Id == actorId && x.IsActive, token))
                throw new InvalidOperationException("The appointing accounting officer must be an active user of the procuring company.");

            var payload = new EvaluationCommitteeAppointmentPayload(1, appointmentReference.Trim(),
                appointmentDocumentSha256.ToLowerInvariant(), appointmentDate,
                appointingOfficerAuthorityEvidenceReference.Trim(), schedule.EstimatedPriceUsd.Value,
                schedule.EvaluationCommitteeThresholdUsd.Value, members);
            if (isIdempotentRetry)
                return await AppendEventAsync(companyId, tenderNoticeId, "ProcurementEvaluationCommitteeAppointed",
                    payload, actorId, idempotencyKey, token);
            if (existingEvents.Any(x => x.EventType == "ProcurementEvaluationCommitteeAppointed"))
                throw new InvalidOperationException("An evaluation committee appointment already exists and cannot be silently replaced; record a separately authorised appointment amendment.");

            _audit.Record(companyId, actorId, "Procurement.EvaluationCommitteeAppointed", "PublicSector",
                nameof(TenderNotice), tenderNoticeId, null,
                new { payload.AppointmentReference, payload.AppointmentDate, MemberCount = members.Count,
                    VotingMemberCount = votingMembers.Count, PmuAdviserCount = pmuAdvisers.Count });
            return await AppendEventAsync(companyId, tenderNoticeId, "ProcurementEvaluationCommitteeAppointed",
                payload, actorId, idempotencyKey, token);
        }, ct);
    }

    public Task<ProcurementLifecycleEvent> AmendEvaluationCommitteeAppointmentAsync(
        Guid companyId, Guid tenderNoticeId, Guid supersedesAppointmentEventId, string amendmentReason,
        string appointmentReference, string appointmentDocumentSha256, DateOnly appointmentDate,
        string appointingOfficerAuthorityEvidenceReference,
        IReadOnlyList<ProcurementEvaluationCommitteeMember> members, Guid actorId,
        string idempotencyKey, CancellationToken ct = default)
    {
        if (supersedesAppointmentEventId == Guid.Empty || string.IsNullOrWhiteSpace(amendmentReason) ||
            string.IsNullOrWhiteSpace(appointmentReference) || !IsSha256(appointmentDocumentSha256) ||
            appointmentDate == default || string.IsNullOrWhiteSpace(appointingOfficerAuthorityEvidenceReference) ||
            members == null || actorId == Guid.Empty || string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("The superseded appointment, amendment reason, new appointment document/digest, date, authority evidence, full roster and idempotency key are required.");

        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var tender = await _db.TenderNotices.SingleOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Id == tenderNoticeId, token)
                ?? throw new InvalidOperationException("Tender notice not found.");
            var scheduleSetting = await _db.CompanySettings.SingleOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Key == $"procurement.tender.schedule:{tenderNoticeId:N}", token)
                ?? throw new InvalidOperationException("The tender has no procurement estimate and threshold assessment.");
            var schedule = JsonSerializer.Deserialize<TenderProcurementScheduleDocument>(scheduleSetting.Value, JsonOptions)
                ?? throw new InvalidOperationException("The tender procurement schedule is invalid.");
            if (schedule.RequiresEvaluationCommittee != true ||
                !schedule.EvaluationCommitteeThresholdUsd.HasValue || !schedule.EstimatedPriceUsd.HasValue)
                throw new InvalidOperationException("Only a tender classified as requiring an evaluation committee can amend its committee appointment.");

            var payload = new EvaluationCommitteeAppointmentPayload(1, appointmentReference.Trim(),
                appointmentDocumentSha256.ToLowerInvariant(), appointmentDate,
                appointingOfficerAuthorityEvidenceReference.Trim(), schedule.EstimatedPriceUsd.Value,
                schedule.EvaluationCommitteeThresholdUsd.Value, members,
                supersedesAppointmentEventId, amendmentReason.Trim());
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            var retryEvent = events.FirstOrDefault(x => x.IdempotencyKey == idempotencyKey);
            if (retryEvent != null)
            {
                if (retryEvent.EventType != "ProcurementEvaluationCommitteeAppointmentAmended")
                    throw new InvalidOperationException("The idempotency key was already used for a different procurement event.");
                return await AppendEventAsync(companyId, tenderNoticeId, "ProcurementEvaluationCommitteeAppointmentAmended",
                    payload, actorId, idempotencyKey, token);
            }
            if (tender.Status != TenderStatus.Open)
                throw new InvalidOperationException("Committee appointments may be amended only before evaluation begins.");
            var latestAppointment = events.LastOrDefault(x =>
                x.EventType is "ProcurementEvaluationCommitteeAppointed" or "ProcurementEvaluationCommitteeAppointmentAmended")
                ?? throw new InvalidOperationException("No evaluation committee appointment exists to amend.");
            if (latestAppointment.Id != supersedesAppointmentEventId)
                throw new InvalidOperationException("The committee appointment changed; refresh the lifecycle register and supersede the latest appointment event.");

            var recusedIds = events.Where(x => x.EventType == "ProcurementEvaluationCommitteeMemberRecused")
                .Select(x => JsonSerializer.Deserialize<CommitteeMemberRecusalPayload>(x.PayloadJson, JsonOptions)?.MemberUserId)
                .Where(x => x.HasValue).Select(x => x!.Value).ToHashSet();
            var previouslyConflictedIds = events
                .Where(x => x.EventType is "ProcurementEvaluationCommitteeAppointed" or "ProcurementEvaluationCommitteeAppointmentAmended")
                .Select(x => JsonSerializer.Deserialize<EvaluationCommitteeAppointmentPayload>(x.PayloadJson, JsonOptions)?.Members)
                .Where(x => x != null)
                .SelectMany(x => x!.Where(member => member.ConflictDeclared).Select(member => member.UserId));
            recusedIds.UnionWith(previouslyConflictedIds);
            await ValidateEvaluationCommitteeRosterAsync(companyId, members, actorId, recusedIds, token);
            if (appointmentDate > DateOnly.FromDateTime(NormaliseUtc(_utcNow()).AddHours(2)))
                throw new InvalidOperationException("The amended committee appointment date cannot be in the future.");

            _audit.Record(companyId, actorId, "Procurement.EvaluationCommitteeAppointmentAmended", "PublicSector",
                nameof(TenderNotice), tenderNoticeId, null,
                new { SupersedesAppointmentEventId = latestAppointment.Id, payload.AppointmentReference,
                    payload.AmendmentReason, MemberCount = members.Count });
            return await AppendEventAsync(companyId, tenderNoticeId, "ProcurementEvaluationCommitteeAppointmentAmended",
                payload, actorId, idempotencyKey, token);
        }, ct);
    }

    public Task<ProcurementLifecycleEvent> RecordEvaluationCommitteeMemberRecusalAsync(
        Guid companyId, Guid tenderNoticeId, Guid memberUserId, string reason,
        string conflictDeclarationEvidenceReference, string recusalEvidenceReference,
        string accountingOfficerAuthorityEvidenceReference, Guid actorId, string idempotencyKey,
        CancellationToken ct = default)
    {
        if (memberUserId == Guid.Empty || actorId == Guid.Empty || memberUserId == actorId ||
            string.IsNullOrWhiteSpace(reason) || string.IsNullOrWhiteSpace(conflictDeclarationEvidenceReference) ||
            string.IsNullOrWhiteSpace(recusalEvidenceReference) ||
            string.IsNullOrWhiteSpace(accountingOfficerAuthorityEvidenceReference) ||
            string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("The member, independent accounting-officer actor, reason, conflict declaration, recusal evidence, authority evidence and idempotency key are required.");

        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var tender = await _db.TenderNotices.SingleOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Id == tenderNoticeId, token)
                ?? throw new InvalidOperationException("Tender notice not found.");
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            var payload = new CommitteeMemberRecusalPayload(1, memberUserId, reason.Trim(),
                conflictDeclarationEvidenceReference.Trim(), recusalEvidenceReference.Trim(),
                accountingOfficerAuthorityEvidenceReference.Trim());
            var retryEvent = events.FirstOrDefault(x => x.IdempotencyKey == idempotencyKey);
            if (retryEvent != null)
            {
                if (retryEvent.EventType != "ProcurementEvaluationCommitteeMemberRecused")
                    throw new InvalidOperationException("The idempotency key was already used for a different procurement event.");
                return await AppendEventAsync(companyId, tenderNoticeId, "ProcurementEvaluationCommitteeMemberRecused",
                    payload, actorId, idempotencyKey, token);
            }
            var appointment = events.LastOrDefault(x =>
                x.EventType is "ProcurementEvaluationCommitteeAppointed" or "ProcurementEvaluationCommitteeAppointmentAmended")
                ?? throw new InvalidOperationException("No evaluation committee appointment exists for this tender.");
            var appointmentPayload = JsonSerializer.Deserialize<EvaluationCommitteeAppointmentPayload>(appointment.PayloadJson, JsonOptions)
                ?? throw new InvalidOperationException("The current committee appointment payload is invalid.");
            if (!appointmentPayload.Members.Any(x => x.UserId == memberUserId))
                throw new InvalidOperationException("The named user is not a member of the current evaluation committee.");
            if (tender.Status is TenderStatus.Awarded or TenderStatus.Cancelled)
                throw new InvalidOperationException("A committee recusal cannot be recorded after the procurement has been finalised or cancelled.");
            if (events.Any(x => x.EventType == "ProcurementEvaluationCommitteeMemberRecused" &&
                JsonSerializer.Deserialize<CommitteeMemberRecusalPayload>(x.PayloadJson, JsonOptions)?.MemberUserId == memberUserId))
                throw new InvalidOperationException("This committee member has already been recused; do not silently reinstate or recuse them twice.");
            if (appointmentPayload.Members.Any(x => x.UserId == actorId))
                throw new InvalidOperationException("A committee member cannot independently record another member's accounting-officer recusal decision.");
            if (!await _db.Users.AnyAsync(x => x.CompanyId == companyId && x.Id == actorId && x.IsActive, token))
                throw new InvalidOperationException("The recusal decision must be recorded by an active procuring-company officer.");

            _audit.Record(companyId, actorId, "Procurement.EvaluationCommitteeMemberRecused", "PublicSector",
                nameof(TenderNotice), tenderNoticeId, null,
                new { payload.MemberUserId, payload.Reason, payload.RecusalEvidenceReference });
            return await AppendEventAsync(companyId, tenderNoticeId, "ProcurementEvaluationCommitteeMemberRecused",
                payload, actorId, idempotencyKey, token);
        }, ct);
    }

    public async Task<bool> IsEvaluationCommitteeValidAsync(
        Guid companyId, Guid tenderNoticeId, CancellationToken ct = default)
    {
        var events = await GetEventsAsync(companyId, tenderNoticeId, ct);
        var appointment = events.LastOrDefault(x =>
            x.EventType is "ProcurementEvaluationCommitteeAppointed" or "ProcurementEvaluationCommitteeAppointmentAmended");
        if (appointment == null) return false;
        var payload = JsonSerializer.Deserialize<EvaluationCommitteeAppointmentPayload>(appointment.PayloadJson, JsonOptions);
        if (payload == null) return false;
        var recusedIds = events.Where(x => x.EventType == "ProcurementEvaluationCommitteeMemberRecused")
            .Select(x => JsonSerializer.Deserialize<CommitteeMemberRecusalPayload>(x.PayloadJson, JsonOptions)?.MemberUserId)
            .Where(x => x.HasValue).Select(x => x!.Value).ToHashSet();
        var effectiveMembers = payload.Members.Where(x => !recusedIds.Contains(x.UserId) && !x.ConflictDeclared).ToList();
        if (!HasValidCommitteeComposition(effectiveMembers)) return false;
        var memberIds = effectiveMembers.Select(x => x.UserId).ToArray();
        var activeMembers = await _db.Users.Where(x => x.CompanyId == companyId &&
            memberIds.Contains(x.Id) && x.IsActive).Select(x => x.Id).ToListAsync(ct);
        return activeMembers.Count == memberIds.Length;
    }

    /// <summary>Records the authorised PMU evaluation route for a procurement below the
    /// statutory committee threshold. The decision and evidence remain in the lifecycle register.</summary>
    public Task<ProcurementLifecycleEvent> RecordPmuEvaluationRouteAsync(
        Guid companyId, Guid tenderNoticeId, string pmuUnitReference, string evaluationBasisReference,
        string accountingOfficerAuthorityEvidenceReference, IReadOnlyList<Guid> pmuEvaluationMemberUserIds,
        Guid actorId, string idempotencyKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(pmuUnitReference) || string.IsNullOrWhiteSpace(evaluationBasisReference) ||
            string.IsNullOrWhiteSpace(accountingOfficerAuthorityEvidenceReference) ||
            pmuEvaluationMemberUserIds == null || pmuEvaluationMemberUserIds.Count == 0 ||
            pmuEvaluationMemberUserIds.Contains(Guid.Empty) ||
            pmuEvaluationMemberUserIds.Distinct().Count() != pmuEvaluationMemberUserIds.Count ||
            !pmuEvaluationMemberUserIds.Contains(actorId) ||
            actorId == Guid.Empty || string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("The PMU reference, evaluation-basis evidence, accounting-officer authority evidence and a unique active PMU member roster containing the authenticated lead are required.");

        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var tender = await _db.TenderNotices.SingleOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Id == tenderNoticeId, token)
                ?? throw new InvalidOperationException("Tender notice not found.");
            var scheduleSetting = await _db.CompanySettings.SingleOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Key == $"procurement.tender.schedule:{tenderNoticeId:N}", token)
                ?? throw new InvalidOperationException("The tender has no procurement estimate and threshold assessment.");
            var schedule = JsonSerializer.Deserialize<TenderProcurementScheduleDocument>(scheduleSetting.Value, JsonOptions)
                ?? throw new InvalidOperationException("The tender procurement schedule is invalid.");
            if (schedule.RequiresEvaluationCommittee != false ||
                !schedule.EvaluationCommitteeThresholdUsd.HasValue || !schedule.EstimatedPriceUsd.HasValue)
                throw new InvalidOperationException("The PMU-only evaluation route is available only below the recorded evaluation-committee threshold.");
            var existingEvents = await GetEventsAsync(companyId, tenderNoticeId, token);
            var isIdempotentRetry = existingEvents.Any(x => x.IdempotencyKey == idempotencyKey);
            if (tender.Status != TenderStatus.Open && !isIdempotentRetry)
                throw new InvalidOperationException("The PMU evaluation route must be recorded before evaluation begins.");
            if (tender.CreatedBy == actorId)
                throw new InvalidOperationException("The tender creator cannot independently authorise the PMU evaluation route.");
            var activePmuMembers = await _db.Users.Where(x => x.CompanyId == companyId &&
                pmuEvaluationMemberUserIds.Contains(x.Id) && x.IsActive).Select(x => x.Id).ToListAsync(token);
            if (activePmuMembers.Count != pmuEvaluationMemberUserIds.Count)
                throw new InvalidOperationException("Every PMU evaluation participant must be an active user of the procuring company.");
            var payload = new PmuEvaluationRoutePayload(1, pmuUnitReference.Trim(),
                evaluationBasisReference.Trim(), accountingOfficerAuthorityEvidenceReference.Trim(),
                schedule.EstimatedPriceUsd.Value, schedule.EvaluationCommitteeThresholdUsd.Value,
                pmuEvaluationMemberUserIds);
            if (isIdempotentRetry)
                return await AppendEventAsync(companyId, tenderNoticeId, "ProcurementPmuEvaluationRouteRecorded",
                    payload, actorId, idempotencyKey, token);
            if (existingEvents.Any(x => x.EventType == "ProcurementPmuEvaluationRouteRecorded" ||
                x.EventType == "ProcurementEvaluationCommitteeAppointed"))
                throw new InvalidOperationException("An evaluation route has already been recorded for this tender.");
            _audit.Record(companyId, actorId, "Procurement.PmuEvaluationRouteRecorded", "PublicSector",
                nameof(TenderNotice), tenderNoticeId, null,
                new { payload.PmuUnitReference, payload.EstimatedPriceUsd, payload.CommitteeThresholdUsd });
            return await AppendEventAsync(companyId, tenderNoticeId, "ProcurementPmuEvaluationRouteRecorded",
                payload, actorId, idempotencyKey, token);
        }, ct);
    }

    public async Task<bool> IsEvaluationCommitteeVotingMemberAsync(
        Guid companyId, Guid tenderNoticeId, Guid userId, CancellationToken ct = default)
    {
        if (!await IsEvaluationCommitteeValidAsync(companyId, tenderNoticeId, ct)) return false;
        var events = await GetEventsAsync(companyId, tenderNoticeId, ct);
        var appointment = events.LastOrDefault(x =>
            x.EventType is "ProcurementEvaluationCommitteeAppointed" or "ProcurementEvaluationCommitteeAppointmentAmended");
        if (appointment == null) return false;
        var payload = JsonSerializer.Deserialize<EvaluationCommitteeAppointmentPayload>(appointment.PayloadJson, JsonOptions);
        var hasBeenRecused = events.Any(x => x.EventType == "ProcurementEvaluationCommitteeMemberRecused" &&
            JsonSerializer.Deserialize<CommitteeMemberRecusalPayload>(x.PayloadJson, JsonOptions)?.MemberUserId == userId);
        if (hasBeenRecused || payload?.Members.Any(x => x.UserId == userId && x.HasVotingRights &&
            !x.IsPmuAdviser && !x.ConflictDeclared) != true) return false;
        return await _db.Users.AnyAsync(x => x.CompanyId == companyId &&
            x.Id == userId && x.IsActive, ct);
    }

    public async Task<bool> IsPmuEvaluationOfficerAsync(
        Guid companyId, Guid tenderNoticeId, Guid userId, CancellationToken ct = default)
    {
        var events = await GetEventsAsync(companyId, tenderNoticeId, ct);
        var route = events.LastOrDefault(x => x.EventType == "ProcurementPmuEvaluationRouteRecorded");
        var payload = route == null ? null :
            JsonSerializer.Deserialize<PmuEvaluationRoutePayload>(route.PayloadJson, JsonOptions);
        if (payload?.PmuEvaluationMemberUserIds.Contains(userId) != true) return false;
        return await _db.Users.AnyAsync(x => x.CompanyId == companyId &&
            x.Id == userId && x.IsActive, ct);
    }

    /// <summary>Records a bidder challenge. The filing alone does not automatically
    /// suspend procurement; its legal effect must be separately determined.</summary>
    public Task<ProcurementLifecycleEvent> RecordChallengeAsync(
        Guid companyId, Guid tenderNoticeId, Guid challengingVendorId, string challengeReference,
        DateTime filedAtUtc, string grounds, string evidenceReference, Guid actorId,
        string idempotencyKey, CancellationToken ct = default)
    {
        if (challengingVendorId == Guid.Empty || string.IsNullOrWhiteSpace(challengeReference) ||
            string.IsNullOrWhiteSpace(grounds) || string.IsNullOrWhiteSpace(evidenceReference) ||
            string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("A bidder, challenge reference, grounds, filing evidence and idempotency key are required.");
        var filedAt = NormaliseUtc(filedAtUtc);
        if (filedAt > NormaliseUtc(_utcNow()).AddMinutes(5))
            throw new InvalidOperationException("The recorded challenge filing time cannot be in the future.");

        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            var noticeEvent = events.LastOrDefault(x => x.EventType == "ProposedAwardNoticeIssued")
                ?? throw new InvalidOperationException("A proposed-award notice must exist before a post-award challenge can be recorded.");
            var notice = JsonSerializer.Deserialize<NoticePayload>(noticeEvent.PayloadJson, JsonOptions)
                ?? throw new InvalidOperationException("The proposed-award notice event is invalid.");
            if (!notice.Recipients.Any(x => x.VendorId == challengingVendorId))
                throw new InvalidOperationException("The challenging bidder must be included in the proposed-award notice recipient snapshot.");
            var payload = new ProcurementChallengePayload(1, challengingVendorId,
                challengeReference.Trim(), filedAt, grounds.Trim(), evidenceReference.Trim());
            if (events.Any(x => x.IdempotencyKey == idempotencyKey))
                return await AppendEventAsync(companyId, tenderNoticeId, "ProcurementChallengeFiled",
                    payload, actorId, idempotencyKey, token);
            var duplicate = events.Where(x => x.EventType == "ProcurementChallengeFiled")
                .Select(x => JsonSerializer.Deserialize<ProcurementChallengePayload>(x.PayloadJson, JsonOptions))
                .Any(x => x?.ChallengeReference == payload.ChallengeReference);
            if (duplicate)
                throw new InvalidOperationException("A challenge with this reference has already been recorded for the tender.");
            return await AppendEventAsync(companyId, tenderNoticeId, "ProcurementChallengeFiled",
                payload, actorId, idempotencyKey, token);
        }, ct);
    }

    /// <summary>Records an authorised decision on whether a challenge suspends further
    /// procurement action. Filing a challenge does not itself create an automatic stay.</summary>
    public Task<ProcurementLifecycleEvent> DetermineChallengeEffectAsync(
        Guid companyId, Guid tenderNoticeId, Guid challengeEventId, bool suspendsExecution,
        string determinationReason, string authorityEvidenceReference, Guid actorId,
        string idempotencyKey, CancellationToken ct = default)
    {
        if (challengeEventId == Guid.Empty || string.IsNullOrWhiteSpace(determinationReason) ||
            string.IsNullOrWhiteSpace(authorityEvidenceReference) || string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("The challenge, reasoned determination, authority evidence and idempotency key are required.");
        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            var challenge = events.SingleOrDefault(x =>
                x.Id == challengeEventId && x.EventType == "ProcurementChallengeFiled")
                ?? throw new InvalidOperationException("The challenge event was not found for this tender.");
            if (challenge.ActorId == actorId)
                throw new InvalidOperationException("The challenge recorder cannot determine the legal effect of their own challenge record.");
            var payload = new ChallengeDeterminationPayload(1, challengeEventId, suspendsExecution,
                determinationReason.Trim(), authorityEvidenceReference.Trim());
            if (events.Any(x => x.IdempotencyKey == idempotencyKey))
                return await AppendEventAsync(companyId, tenderNoticeId, "ProcurementChallengeDetermined",
                    payload, actorId, idempotencyKey, token);
            var alreadyDetermined = events.Where(x => x.EventType == "ProcurementChallengeDetermined")
                .Select(x => JsonSerializer.Deserialize<ChallengeDeterminationPayload>(x.PayloadJson, JsonOptions))
                .Any(x => x?.ChallengeEventId == challengeEventId);
            if (alreadyDetermined)
                throw new InvalidOperationException("This challenge already has a legal-effect determination.");
            return await AppendEventAsync(companyId, tenderNoticeId, "ProcurementChallengeDetermined",
                payload, actorId, idempotencyKey, token);
        }, ct);
    }

    /// <summary>Records an authorised lifting of a previously determined procurement hold.</summary>
    public Task<ProcurementLifecycleEvent> LiftChallengeHoldAsync(
        Guid companyId, Guid tenderNoticeId, Guid challengeEventId, string liftReason,
        string authorityEvidenceReference, Guid actorId, string idempotencyKey,
        CancellationToken ct = default)
    {
        if (challengeEventId == Guid.Empty || string.IsNullOrWhiteSpace(liftReason) ||
            string.IsNullOrWhiteSpace(authorityEvidenceReference) || string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("The challenge, lift reason, authority evidence and idempotency key are required.");
        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            var determinationEvent = events.Where(x => x.EventType == "ProcurementChallengeDetermined")
                .Select(x => (Event: x, Payload: JsonSerializer.Deserialize<ChallengeDeterminationPayload>(x.PayloadJson, JsonOptions)))
                .FirstOrDefault(x => x.Payload?.ChallengeEventId == challengeEventId);
            if (determinationEvent.Event == null || determinationEvent.Payload?.SuspendsExecution != true)
                throw new InvalidOperationException("Only a challenge with an active, suspending determination can have its hold lifted.");
            if (determinationEvent.Event.ActorId == actorId)
                throw new InvalidOperationException("The challenge decision-maker cannot be the sole actor lifting their own hold.");
            var payload = new ChallengeHoldLiftedPayload(1, challengeEventId,
                liftReason.Trim(), authorityEvidenceReference.Trim());
            if (events.Any(x => x.IdempotencyKey == idempotencyKey))
                return await AppendEventAsync(companyId, tenderNoticeId, "ProcurementChallengeHoldLifted",
                    payload, actorId, idempotencyKey, token);
            var alreadyLifted = events.Where(x => x.EventType == "ProcurementChallengeHoldLifted")
                .Select(x => JsonSerializer.Deserialize<ChallengeHoldLiftedPayload>(x.PayloadJson, JsonOptions))
                .Any(x => x?.ChallengeEventId == challengeEventId);
            if (alreadyLifted)
                throw new InvalidOperationException("This challenge hold has already been lifted.");
            return await AppendEventAsync(companyId, tenderNoticeId, "ProcurementChallengeHoldLifted",
                payload, actorId, idempotencyKey, token);
        }, ct);
    }

    /// <summary>Records the approved contract draft as an immutable event snapshot.
    /// The required performance-security amount must come from the approved tender conditions.</summary>
    public Task<ProcurementLifecycleEvent> RecordContractDraftAsync(
        Guid companyId, Guid tenderNoticeId, Guid winningBidId, string contractReference,
        int contractVersion, string documentSha256, decimal contractValue, string currency,
        DateOnly contractStartDate, DateOnly contractEndDate, decimal requiredSecurityAmount,
        Guid actorId, string idempotencyKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(contractReference) || contractVersion < 1 ||
            !IsSha256(documentSha256) || contractValue <= 0 || string.IsNullOrWhiteSpace(currency) ||
            contractStartDate == default || contractEndDate < contractStartDate ||
            requiredSecurityAmount < 0 || requiredSecurityAmount > contractValue ||
            string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("A valid contract reference/version, SHA-256 document digest, positive value, currency, contract dates and non-negative security requirement are required.");

        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            var noticeEvent = events.LastOrDefault(x => x.EventType == "ProposedAwardNoticeIssued")
                ?? throw new InvalidOperationException("A proposed-award notice must exist before a contract draft can be registered.");
            var notice = JsonSerializer.Deserialize<NoticePayload>(noticeEvent.PayloadJson, JsonOptions)
                ?? throw new InvalidOperationException("The proposed-award notice event is invalid.");
            var tender = await _db.TenderNotices.SingleOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Id == tenderNoticeId, token)
                ?? throw new InvalidOperationException("Tender notice not found.");
            if (tender.Status != ApexERP.Domain.Common.TenderStatus.Awarded ||
                tender.AwardedVendorId != notice.WinningVendorId)
                throw new InvalidOperationException("The approved tender award no longer matches the proposed-award notice.");
            if (!await _db.TenderBids.AnyAsync(x => x.CompanyId == companyId &&
                x.TenderNoticeId == tenderNoticeId && x.Id == winningBidId &&
                x.VendorId == notice.WinningVendorId && !x.IsLateRejected, token) ||
                winningBidId != notice.WinningBidId)
                throw new InvalidOperationException("The contract draft must identify the exact winning bid in the proposed-award notice.");
            var payload = new ContractDraftPayload(1, winningBidId, notice.WinningVendorId,
                contractReference.Trim(), contractVersion, documentSha256.Trim().ToLowerInvariant(),
                contractValue, currency.Trim().ToUpperInvariant(), contractStartDate, contractEndDate,
                requiredSecurityAmount);
            var existing = events.FirstOrDefault(x => x.EventType == "ProcurementContractDraftRecorded" &&
                JsonSerializer.Deserialize<ContractDraftPayload>(x.PayloadJson, JsonOptions) is { } stored &&
                stored.ContractReference == payload.ContractReference && stored.ContractVersion == payload.ContractVersion);
            if (existing != null && existing.IdempotencyKey != idempotencyKey)
                throw new InvalidOperationException("This contract reference/version is already registered; corrections require a new version and a separately evidenced event.");
            return await AppendEventAsync(companyId, tenderNoticeId, "ProcurementContractDraftRecorded",
                payload, actorId, idempotencyKey, token);
        }, ct);
    }

    /// <summary>Records independent verification of performance security against the
    /// approved contract draft. It is a manual evidence attestation until issuer verification is integrated.</summary>
    public Task<ProcurementLifecycleEvent> VerifyPerformanceSecurityAsync(
        Guid companyId, Guid tenderNoticeId, Guid contractDraftEventId, string instrumentType,
        string instrumentReference, string issuingInstitution, decimal securedAmount, string currency,
        DateOnly expiryDate, string evidenceReference, Guid verifierId, string idempotencyKey,
        CancellationToken ct = default)
    {
        if (contractDraftEventId == Guid.Empty || string.IsNullOrWhiteSpace(instrumentType) ||
            string.IsNullOrWhiteSpace(instrumentReference) || string.IsNullOrWhiteSpace(issuingInstitution) ||
            securedAmount <= 0 || string.IsNullOrWhiteSpace(currency) || expiryDate == default ||
            string.IsNullOrWhiteSpace(evidenceReference) || string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("Complete performance-security instrument, issuer, amount, currency, expiry and verification evidence are required.");

        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            if (events.Any(x => x.EventType == "TenderAwardCancelled"))
                throw new InvalidOperationException("The tender award has been cancelled; contract execution is prohibited.");
            var draftEvent = events.SingleOrDefault(x =>
                x.Id == contractDraftEventId && x.EventType == "ProcurementContractDraftRecorded")
                ?? throw new InvalidOperationException("The contract draft event was not found.");
            if (draftEvent.ActorId == verifierId)
                throw new InvalidOperationException("The contract preparer cannot independently verify its performance security.");
            var draft = JsonSerializer.Deserialize<ContractDraftPayload>(draftEvent.PayloadJson, JsonOptions)
                ?? throw new InvalidOperationException("The contract draft event is invalid.");
            if (securedAmount < draft.RequiredSecurityAmount ||
                !string.Equals(currency.Trim(), draft.Currency, StringComparison.OrdinalIgnoreCase) ||
                expiryDate < draft.ContractEndDate)
                throw new InvalidOperationException("Performance security must meet the approved minimum amount and currency and remain valid through the contract end date.");
            var existingSecurity = events.FirstOrDefault(x => x.EventType == "PerformanceSecurityVerified" &&
                JsonSerializer.Deserialize<PerformanceSecurityPayload>(x.PayloadJson, JsonOptions)?.ContractDraftEventId == contractDraftEventId);
            if (existingSecurity != null && existingSecurity.IdempotencyKey != idempotencyKey)
                throw new InvalidOperationException("Performance security has already been verified for this contract version; replacement requires a separately reviewed replacement event.");
            var payload = new PerformanceSecurityPayload(1, contractDraftEventId,
                instrumentType.Trim(), instrumentReference.Trim(), issuingInstitution.Trim(),
                securedAmount, currency.Trim().ToUpperInvariant(), expiryDate, evidenceReference.Trim(),
                "ManualEvidenceAttestation", "NotIndependentlyConfirmed");
            return await AppendEventAsync(companyId, tenderNoticeId, "PerformanceSecurityVerified",
                payload, verifierId, idempotencyKey, token);
        }, ct);
    }

    /// <summary>Records a separately evidenced manual issuer-contact attestation. This is not an API/PKI integration.</summary>
    public Task<ProcurementLifecycleEvent> RecordPerformanceSecurityIssuerVerificationAsync(
        Guid companyId, Guid tenderNoticeId, Guid contractDraftEventId,
        string instrumentReference, string issuingInstitution, string verificationChannel,
        string issuerContact, string confirmationEvidenceReference, Guid verifierId,
        string idempotencyKey, CancellationToken ct = default)
    {
        if (contractDraftEventId == Guid.Empty || string.IsNullOrWhiteSpace(instrumentReference) ||
            string.IsNullOrWhiteSpace(issuingInstitution) || string.IsNullOrWhiteSpace(verificationChannel) ||
            string.IsNullOrWhiteSpace(issuerContact) || string.IsNullOrWhiteSpace(confirmationEvidenceReference) ||
            string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("Issuer, instrument, verification channel, issuer contact, confirmation evidence and idempotency key are required.");

        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            var draftEvent = events.SingleOrDefault(x =>
                x.Id == contractDraftEventId && x.EventType == "ProcurementContractDraftRecorded")
                ?? throw new InvalidOperationException("The contract draft event was not found.");
            var securityEvent = events.FirstOrDefault(x => x.EventType == "PerformanceSecurityVerified" &&
                JsonSerializer.Deserialize<PerformanceSecurityPayload>(x.PayloadJson, JsonOptions)?.ContractDraftEventId == contractDraftEventId)
                ?? throw new InvalidOperationException("Performance security evidence must be recorded before issuer confirmation.");
            var security = JsonSerializer.Deserialize<PerformanceSecurityPayload>(securityEvent.PayloadJson, JsonOptions)
                ?? throw new InvalidOperationException("The performance security evidence is invalid.");
            if (securityEvent.ActorId == verifierId || draftEvent.ActorId == verifierId)
                throw new InvalidOperationException("The contract preparer and performance-security evidence reviewer cannot attest issuer confirmation.");
            if (!string.Equals(security.InstrumentReference, instrumentReference.Trim(), StringComparison.Ordinal) ||
                !string.Equals(security.IssuingInstitution, issuingInstitution.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Issuer confirmation must match the recorded instrument and issuing institution.");
            if (security.ExpiryDate < DateOnly.FromDateTime(_utcNow().Date))
                throw new InvalidOperationException("Expired performance security cannot receive issuer confirmation.");
            var prior = events.FirstOrDefault(x => x.EventType == "PerformanceSecurityIssuerVerificationAttested" &&
                JsonSerializer.Deserialize<PerformanceSecurityIssuerVerificationPayload>(x.PayloadJson, JsonOptions)?.ContractDraftEventId == contractDraftEventId);
            var payload = new PerformanceSecurityIssuerVerificationPayload(1, contractDraftEventId,
                securityEvent.Id, instrumentReference.Trim(), issuingInstitution.Trim(),
                verificationChannel.Trim(), issuerContact.Trim(), confirmationEvidenceReference.Trim(),
                "ManualIssuerContactAttestation", "ManuallyConfirmedByAuthorisedOfficer");
            if (prior != null && prior.IdempotencyKey != idempotencyKey)
                throw new InvalidOperationException("Issuer confirmation is already recorded for this contract version.");
            return await AppendEventAsync(companyId, tenderNoticeId,
                "PerformanceSecurityIssuerVerificationAttested", payload, verifierId, idempotencyKey, token);
        }, ct);
    }

    /// <summary>Executes a contract only after every lifecycle gate has been re-read in the
    /// same transaction. Signatory and provider evidence are recorded attestations, not a
    /// claim that a legally binding electronic-signature integration exists.</summary>
    public Task<ProcurementLifecycleEvent> ExecuteContractAsync(
        Guid companyId, Guid tenderNoticeId, Guid contractDraftEventId,
        string executedDocumentSha256, string signedContractEvidenceReference,
        string signatoryName, string signatoryRole, string signatoryAuthorityEvidenceReference,
        Guid actorId, string idempotencyKey, CancellationToken ct = default)
    {
        if (contractDraftEventId == Guid.Empty || !IsSha256(executedDocumentSha256) ||
            string.IsNullOrWhiteSpace(signedContractEvidenceReference) ||
            string.IsNullOrWhiteSpace(signatoryName) || string.IsNullOrWhiteSpace(signatoryRole) ||
            string.IsNullOrWhiteSpace(signatoryAuthorityEvidenceReference) ||
            string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("The executed contract digest, signed-document evidence, signatory identity, role, authority evidence and idempotency key are required.");

        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            var draftEvent = events.SingleOrDefault(x =>
                x.Id == contractDraftEventId && x.EventType == "ProcurementContractDraftRecorded")
                ?? throw new InvalidOperationException("The contract draft event was not found.");
            var draft = JsonSerializer.Deserialize<ContractDraftPayload>(draftEvent.PayloadJson, JsonOptions)
                ?? throw new InvalidOperationException("The contract draft event is invalid.");
            var replayingExecution = events.Any(x => x.EventType == "ProcurementContractExecuted" &&
                x.IdempotencyKey == idempotencyKey && x.ActorId == actorId);
            if (draftEvent.ActorId == actorId && !replayingExecution)
                throw new InvalidOperationException("The contract preparer cannot execute the contract.");
            if (!string.Equals(draft.DocumentSha256, executedDocumentSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The executed contract document digest does not match the approved contract draft.");
            var tender = await _db.TenderNotices.SingleOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Id == tenderNoticeId, token)
                ?? throw new InvalidOperationException("Tender notice not found.");
            if (tender.Status != ApexERP.Domain.Common.TenderStatus.Awarded ||
                tender.AwardedVendorId != draft.WinningVendorId ||
                !await _db.TenderBids.AnyAsync(x => x.CompanyId == companyId &&
                    x.TenderNoticeId == tenderNoticeId && x.Id == draft.WinningBidId &&
                    x.VendorId == draft.WinningVendorId && !x.IsLateRejected, token))
                throw new InvalidOperationException("The tender award or winning bid no longer matches the contract draft.");

            // Revalidate the supplier at the point the contract becomes legally executable.
            // Bid-stage eligibility is not a permanent guarantee: approval can be revoked,
            // a blacklist can be imposed, or statutory certificates can expire during standstill.
            // A retry of an already-recorded command remains a replay, not a new execution.
            if (!replayingExecution)
            {
                var contractVendor = await _db.Vendors.FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Id == draft.WinningVendorId, token)
                    ?? throw new InvalidOperationException("The awarded vendor is no longer registered in this company.");
                if (!contractVendor.IsApproved)
                    throw new InvalidOperationException("The awarded vendor's approval is no longer valid; contract execution is blocked.");
                if (contractVendor.IsBlacklisted)
                    throw new InvalidOperationException("The awarded vendor is blacklisted; contract execution is blocked.");
                var eligibilityDate = _utcNow().Date;
                if (!contractVendor.TaxClearanceValidTo.HasValue ||
                    contractVendor.TaxClearanceValidTo.Value.Date < eligibilityDate)
                    throw new InvalidOperationException("The awarded vendor's tax-clearance certificate has expired; contract execution is blocked.");
                if (!contractVendor.RegistrationValidTo.HasValue ||
                    contractVendor.RegistrationValidTo.Value.Date < eligibilityDate)
                    throw new InvalidOperationException("The awarded vendor's company registration has expired; contract execution is blocked.");
            }

            var standstill = await GetStandstillStatusAsync(companyId, tenderNoticeId, token);
            if (!standstill.StandstillPeriodExpired || standstill.UnresolvedDeterminationCount > 0 ||
                standstill.UnansweredExtendingRequestCount > 0 ||
                standstill.UnresolvedChallengeDeterminationCount > 0 ||
                standstill.ActiveChallengeHoldCount > 0)
                throw new InvalidOperationException("Contract execution is blocked: the standstill has not expired or an information-request/challenge/legal-hold blocker remains.");

            var security = events.Where(x => x.EventType == "PerformanceSecurityVerified")
                .Select(x => (Event: x, Payload: JsonSerializer.Deserialize<PerformanceSecurityPayload>(x.PayloadJson, JsonOptions)))
                .FirstOrDefault(x => x.Payload?.ContractDraftEventId == contractDraftEventId);
            var issuerConfirmation = events.Where(x => x.EventType == "PerformanceSecurityIssuerVerificationAttested")
                .Select(x => (Event: x, Payload: JsonSerializer.Deserialize<PerformanceSecurityIssuerVerificationPayload>(x.PayloadJson, JsonOptions)))
                .FirstOrDefault(x => x.Payload is { } payload &&
                    payload.ContractDraftEventId == contractDraftEventId &&
                    payload.SecurityEvidenceEventId == security.Event?.Id);
            if (security.Payload == null || issuerConfirmation.Payload == null ||
                !string.Equals(security.Payload.VerificationMode, "ManualEvidenceAttestation", StringComparison.Ordinal) ||
                !string.Equals(security.Payload.IssuerVerificationStatus, "NotIndependentlyConfirmed", StringComparison.Ordinal) ||
                !string.Equals(issuerConfirmation.Payload.VerificationMode, "ManualIssuerContactAttestation", StringComparison.Ordinal) ||
                !string.Equals(issuerConfirmation.Payload.IssuerVerificationStatus, "ManuallyConfirmedByAuthorisedOfficer", StringComparison.Ordinal) ||
                security.Payload.ExpiryDate < DateOnly.FromDateTime(_utcNow().Date) ||
                (security.Event.ActorId == actorId && !replayingExecution) ||
                security.Event.ActorId == draftEvent.ActorId ||
                issuerConfirmation.Event.ActorId == draftEvent.ActorId ||
                issuerConfirmation.Event.ActorId == security.Event.ActorId ||
                (issuerConfirmation.Event.ActorId == actorId && !replayingExecution))
                throw new InvalidOperationException("A separate, evidenced issuer-contact confirmation is required; the preparer, evidence reviewer, issuer verifier and executing officer must be separate actors.");
            var payload = new ContractExecutedPayload(1, contractDraftEventId,
                draft.ContractReference, draft.ContractVersion, draft.WinningBidId, draft.WinningVendorId,
                executedDocumentSha256.Trim().ToLowerInvariant(), signedContractEvidenceReference.Trim(),
                signatoryName.Trim(), signatoryRole.Trim(), signatoryAuthorityEvidenceReference.Trim(),
                security.Event.Id, draft.ContractValue, draft.Currency, draft.ContractStartDate, draft.ContractEndDate);
            var existingExecution = events.FirstOrDefault(x => x.EventType == "ProcurementContractExecuted" &&
                JsonSerializer.Deserialize<ContractExecutedPayload>(x.PayloadJson, JsonOptions)?.ContractDraftEventId == contractDraftEventId);
            if (existingExecution != null)
            {
                if (existingExecution.IdempotencyKey == idempotencyKey)
                    return await AppendEventAsync(companyId, tenderNoticeId, "ProcurementContractExecuted",
                        payload, actorId, idempotencyKey, token);
                throw new InvalidOperationException("This contract version has already been executed.");
            }
            var executed = await AppendEventAsync(companyId, tenderNoticeId, "ProcurementContractExecuted",
                payload, actorId, idempotencyKey, token);
            _audit.Record(companyId, actorId, "Procurement.ContractExecuted", "PublicSector",
                nameof(TenderNotice), tenderNoticeId, null,
                new { executed.Id, draft.ContractReference, draft.ContractVersion, draft.WinningVendorId,
                    draft.ContractValue, draft.Currency, PerformanceSecurityEventId = security.Event.Id });
            await _db.SaveChangesAsync(token);
            return executed;
        }, ct);
    }

    /// <summary>Proposes a separately versioned amendment to an executed contract. This records evidence and proposed terms; it does not change the executed instrument.</summary>
    public Task<ProcurementLifecycleEvent> ProposeContractAmendmentAsync(
        Guid companyId, Guid tenderNoticeId, Guid contractExecutionEventId, string amendmentReference,
        string reason, string documentSha256, decimal revisedContractValue, DateOnly revisedContractEndDate,
        string approvalAuthorityEvidenceReference, string performanceSecurityRevalidationEvidenceReference,
        Guid proposerId, string idempotencyKey, CancellationToken ct = default)
    {
        if (contractExecutionEventId == Guid.Empty || string.IsNullOrWhiteSpace(amendmentReference) ||
            string.IsNullOrWhiteSpace(reason) || !IsSha256(documentSha256) || revisedContractValue <= 0 ||
            revisedContractEndDate == default || string.IsNullOrWhiteSpace(approvalAuthorityEvidenceReference) ||
            string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("The executed contract, amendment reference, reason, document digest, revised value/term, approval authority evidence and idempotency key are required.");

        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            var priorCommand = events.FirstOrDefault(x => x.IdempotencyKey == idempotencyKey);
            if (priorCommand != null)
            {
                if (priorCommand.EventType != "ProcurementContractAmendmentProposed" || priorCommand.ActorId != proposerId)
                    throw new InvalidOperationException("The idempotency key has already been used by another actor or procurement event.");
                var priorPayload = JsonSerializer.Deserialize<ContractAmendmentProposalPayload>(priorCommand.PayloadJson, JsonOptions)
                    ?? throw new InvalidOperationException("The stored amendment proposal is invalid.");
                if (priorPayload.OriginalContractExecutionEventId != contractExecutionEventId ||
                    priorPayload.AmendmentReference != amendmentReference.Trim() ||
                    priorPayload.Reason != reason.Trim() ||
                    priorPayload.DocumentSha256 != documentSha256.Trim().ToLowerInvariant() ||
                    priorPayload.RevisedContractValue != revisedContractValue ||
                    priorPayload.RevisedContractEndDate != revisedContractEndDate ||
                    priorPayload.ApprovalAuthorityEvidenceReference != approvalAuthorityEvidenceReference.Trim() ||
                    priorPayload.PerformanceSecurityRevalidationEvidenceReference != performanceSecurityRevalidationEvidenceReference?.Trim())
                    throw new InvalidOperationException("The idempotency key was already used with a different amendment proposal payload.");
                return priorCommand;
            }
            var originalExecution = events.SingleOrDefault(x =>
                x.Id == contractExecutionEventId && x.EventType == "ProcurementContractExecuted")
                ?? throw new InvalidOperationException("The executed contract event was not found for this tender.");
            var original = JsonSerializer.Deserialize<ContractExecutedPayload>(originalExecution.PayloadJson, JsonOptions)
                ?? throw new InvalidOperationException("The executed contract snapshot is invalid.");
            var draftEvent = events.SingleOrDefault(x =>
                x.Id == original.ContractDraftEventId && x.EventType == "ProcurementContractDraftRecorded")
                ?? throw new InvalidOperationException("The original contract draft event is missing.");
            var draft = JsonSerializer.Deserialize<ContractDraftPayload>(draftEvent.PayloadJson, JsonOptions)
                ?? throw new InvalidOperationException("The original contract draft snapshot is invalid.");

            var priorAmendments = events.Where(x => x.EventType == "ProcurementContractAmendmentProposed")
                .Select(x => (Event: x, Payload: JsonSerializer.Deserialize<ContractAmendmentProposalPayload>(x.PayloadJson, JsonOptions)))
                .Where(x => x.Payload?.OriginalContractExecutionEventId == contractExecutionEventId)
                .OrderBy(x => x.Payload!.AmendmentNumber).ToList();
            var latestProposal = priorAmendments.LastOrDefault();
            if (latestProposal.Event != null && latestProposal.Event.IdempotencyKey != idempotencyKey &&
                !events.Any(x => x.EventType == "ProcurementContractAmendmentExecuted" &&
                    JsonSerializer.Deserialize<ContractAmendmentExecutedPayload>(x.PayloadJson, JsonOptions)?.ProposalEventId == latestProposal.Event.Id))
                throw new InvalidOperationException("The previous amendment must be independently approved and executed before another amendment is proposed.");

            var latestExecuted = events.Where(x => x.EventType == "ProcurementContractAmendmentExecuted")
                .Select(x => (Event: x, Payload: JsonSerializer.Deserialize<ContractAmendmentExecutedPayload>(x.PayloadJson, JsonOptions)))
                .Where(x => x.Payload?.OriginalContractExecutionEventId == contractExecutionEventId)
                .OrderBy(x => x.Payload!.AmendmentNumber).LastOrDefault();
            // Once a contract is linked to a public-sector PO, every executed amendment
            // must be reflected by an independently reviewed and executed PO change order
            // before another amendment can be proposed. Otherwise the legal contract value
            // and the encumbered PO/commitment can silently diverge across amendment versions.
            if (latestExecuted.Event != null)
            {
                var acceptedLinks = events
                    .Where(x => x.EventType == "ProcurementContractPurchaseOrderLinkProposed")
                    .Select(x => (Event: x, Payload: JsonSerializer.Deserialize<ContractPurchaseOrderLinkProposalPayload>(x.PayloadJson, JsonOptions)))
                    .Where(x => x.Payload?.ContractExecutionEventId == contractExecutionEventId)
                    .Select(x => (x.Event, x.Payload, Review: events.FirstOrDefault(r =>
                        r.EventType == "ProcurementContractPurchaseOrderLinkReviewed" &&
                        JsonSerializer.Deserialize<ContractPurchaseOrderLinkReviewPayload>(r.PayloadJson, JsonOptions)?.ProposalEventId == x.Event.Id)))
                    .Where(x => x.Review != null &&
                        JsonSerializer.Deserialize<ContractPurchaseOrderLinkReviewPayload>(x.Review.PayloadJson, JsonOptions)?.Accepted == true)
                    .GroupBy(x => x.Payload!.PurchaseOrderId)
                    .Select(group => group.OrderBy(x => x.Event.Sequence).Last())
                    .ToList();

                foreach (var acceptedLink in acceptedLinks)
                {
                    var latestChangeOrderExecuted = events
                        .Where(x => x.EventType == "ProcurementPurchaseOrderChangeOrderExecuted")
                        .Select(x => (Event: x, Payload: JsonSerializer.Deserialize<PurchaseOrderChangeOrderExecutedPayload>(x.PayloadJson, JsonOptions)))
                        .Where(x => x.Payload != null)
                        .Select(x => (x.Event, x.Payload, Proposal: events.SingleOrDefault(p =>
                            p.Id == x.Payload!.ProposalEventId && p.EventType == "ProcurementPurchaseOrderChangeOrderProposed")))
                        .Where(x => x.Proposal != null)
                        .Select(x => (x.Event, x.Payload, Proposal: JsonSerializer.Deserialize<PurchaseOrderChangeOrderProposalPayload>(x.Proposal!.PayloadJson, JsonOptions)))
                        .Where(x => x.Proposal?.ContractAmendmentExecutionEventId == latestExecuted.Event.Id &&
                            x.Proposal.AcceptedLinkProposalEventId == acceptedLink.Event.Id)
                        .OrderBy(x => x.Event.Sequence)
                        .LastOrDefault();

                    if (latestChangeOrderExecuted.Event == null)
                        throw new InvalidOperationException("Every accepted PO allocation for the latest contract amendment must be reconciled through its own independently reviewed and executed PO change order before another contract amendment can be proposed.");
                }
            }

            var currentValue = latestExecuted.Payload?.RevisedContractValue ?? original.ContractValue;
            var currentEndDate = latestExecuted.Payload?.RevisedContractEndDate ?? original.ContractEndDate;
            if (revisedContractEndDate < draft.ContractStartDate)
                throw new InvalidOperationException("The amended contract end date cannot precede the original contract start date.");
            if (revisedContractValue == currentValue && revisedContractEndDate == currentEndDate)
                throw new InvalidOperationException("An amendment must change at least the contract value or contract term.");
            if (draft.RequiredSecurityAmount > 0 && string.IsNullOrWhiteSpace(performanceSecurityRevalidationEvidenceReference))
                throw new InvalidOperationException("A contract with required performance security needs separate evidence that security remains adequate for the amended value and term.");

            var amendmentNumber = (latestExecuted.Payload?.AmendmentNumber ?? 0) + 1;
            var payload = new ContractAmendmentProposalPayload(1, contractExecutionEventId,
                latestExecuted.Event?.Id, amendmentNumber, amendmentReference.Trim(), reason.Trim(),
                documentSha256.Trim().ToLowerInvariant(), revisedContractValue, original.Currency,
                revisedContractEndDate, approvalAuthorityEvidenceReference.Trim(),
                performanceSecurityRevalidationEvidenceReference?.Trim());
            if (priorAmendments.Any(x => x.Payload?.AmendmentReference == payload.AmendmentReference &&
                x.Event.IdempotencyKey != idempotencyKey))
                throw new InvalidOperationException("This amendment reference has already been used for the executed contract.");
            return await AppendEventAsync(companyId, tenderNoticeId,
                "ProcurementContractAmendmentProposed", payload, proposerId, idempotencyKey, token);
        }, ct);
    }

    /// <summary>Records independent acceptance or rejection of an amendment proposal.</summary>
    public Task<ProcurementLifecycleEvent> ReviewContractAmendmentAsync(
        Guid companyId, Guid tenderNoticeId, Guid proposalEventId, bool accepted,
        string reviewReason, string reviewerAuthorityEvidenceReference, Guid reviewerId,
        string idempotencyKey, CancellationToken ct = default,
        string? authorityVerifierProviderCode = null)
    {
        if (proposalEventId == Guid.Empty || string.IsNullOrWhiteSpace(reviewReason) ||
            string.IsNullOrWhiteSpace(reviewerAuthorityEvidenceReference) || string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("The amendment proposal, reasoned review, reviewer authority evidence and idempotency key are required.");
        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            var proposal = events.SingleOrDefault(x =>
                x.Id == proposalEventId && x.EventType == "ProcurementContractAmendmentProposed")
                ?? throw new InvalidOperationException("The amendment proposal was not found.");
            if (proposal.ActorId == reviewerId)
                throw new InvalidOperationException("The amendment proposer cannot review their own proposal.");
            var priorReview = events.FirstOrDefault(x => x.EventType == "ProcurementContractAmendmentReviewed" &&
                JsonSerializer.Deserialize<ContractAmendmentReviewPayload>(x.PayloadJson, JsonOptions)?.ProposalEventId == proposalEventId);
            var payload = new ContractAmendmentReviewPayload(1, proposalEventId, accepted,
                reviewReason.Trim(), reviewerAuthorityEvidenceReference.Trim());
            if (priorReview != null)
            {
                var priorPayload = JsonSerializer.Deserialize<ContractAmendmentReviewPayload>(priorReview.PayloadJson, JsonOptions)
                    ?? throw new InvalidOperationException("The stored amendment review is invalid.");
                if (priorReview.IdempotencyKey != idempotencyKey || priorReview.ActorId != reviewerId ||
                    priorPayload != payload)
                    throw new InvalidOperationException("This amendment already has an independent review; retries must exactly match the original reviewer and decision.");
                return priorReview;
            }
            return await AppendEventAsync(companyId, tenderNoticeId,
                "ProcurementContractAmendmentReviewed", payload, reviewerId, idempotencyKey, token);
        }, ct);
    }

    /// <summary>Executes an accepted amendment as a new signed instrument; the original executed contract event remains unchanged.</summary>
    public Task<ProcurementLifecycleEvent> ExecuteContractAmendmentAsync(
        Guid companyId, Guid tenderNoticeId, Guid proposalEventId, string executedDocumentSha256,
        string signedAmendmentEvidenceReference, string signatoryName, string signatoryRole,
        string signatoryAuthorityEvidenceReference, Guid executorId, string idempotencyKey,
        CancellationToken ct = default)
    {
        if (proposalEventId == Guid.Empty || !IsSha256(executedDocumentSha256) ||
            string.IsNullOrWhiteSpace(signedAmendmentEvidenceReference) || string.IsNullOrWhiteSpace(signatoryName) ||
            string.IsNullOrWhiteSpace(signatoryRole) || string.IsNullOrWhiteSpace(signatoryAuthorityEvidenceReference) ||
            string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("The amendment, matching signed-document digest, signed evidence, signatory identity/role, authority evidence and idempotency key are required.");
        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            var proposalEvent = events.SingleOrDefault(x =>
                x.Id == proposalEventId && x.EventType == "ProcurementContractAmendmentProposed")
                ?? throw new InvalidOperationException("The amendment proposal was not found.");
            var proposal = JsonSerializer.Deserialize<ContractAmendmentProposalPayload>(proposalEvent.PayloadJson, JsonOptions)
                ?? throw new InvalidOperationException("The amendment proposal snapshot is invalid.");
            var reviewEvent = events.SingleOrDefault(x =>
                x.EventType == "ProcurementContractAmendmentReviewed" &&
                JsonSerializer.Deserialize<ContractAmendmentReviewPayload>(x.PayloadJson, JsonOptions)?.ProposalEventId == proposalEventId)
                ?? throw new InvalidOperationException("Independent amendment review is required before execution.");
            var review = JsonSerializer.Deserialize<ContractAmendmentReviewPayload>(reviewEvent.PayloadJson, JsonOptions)!;
            if (!review.Accepted)
                throw new InvalidOperationException("A rejected contract amendment cannot be executed.");
            if (executorId == proposalEvent.ActorId || executorId == reviewEvent.ActorId)
                throw new InvalidOperationException("The amendment proposer, independent reviewer and executing officer must be separate actors.");
            if (!string.Equals(proposal.DocumentSha256, executedDocumentSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The signed amendment digest does not match the reviewed proposal.");
            var priorExecution = events.FirstOrDefault(x => x.EventType == "ProcurementContractAmendmentExecuted" &&
                JsonSerializer.Deserialize<ContractAmendmentExecutedPayload>(x.PayloadJson, JsonOptions)?.ProposalEventId == proposalEventId);
            var payload = new ContractAmendmentExecutedPayload(1, proposal.OriginalContractExecutionEventId,
                proposalEventId, proposal.AmendmentNumber, proposal.AmendmentReference,
                proposal.DocumentSha256, signedAmendmentEvidenceReference.Trim(), signatoryName.Trim(),
                signatoryRole.Trim(), signatoryAuthorityEvidenceReference.Trim(), proposal.RevisedContractValue,
                proposal.Currency, proposal.RevisedContractEndDate, proposal.PerformanceSecurityRevalidationEvidenceReference);
            if (priorExecution != null)
            {
                var priorPayload = JsonSerializer.Deserialize<ContractAmendmentExecutedPayload>(priorExecution.PayloadJson, JsonOptions)
                    ?? throw new InvalidOperationException("The stored executed amendment is invalid.");
                if (priorExecution.IdempotencyKey != idempotencyKey || priorExecution.ActorId != executorId ||
                    priorPayload != payload)
                    throw new InvalidOperationException("This amendment has already been executed; retries must exactly match the original executor and signed instrument.");
                return priorExecution;
            }
            var executed = await AppendEventAsync(companyId, tenderNoticeId,
                "ProcurementContractAmendmentExecuted", payload, executorId, idempotencyKey, token);
            _audit.Record(companyId, executorId, "Procurement.ContractAmendmentExecuted", "PublicSector",
                nameof(TenderNotice), tenderNoticeId, null,
                new { executed.Id, proposal.AmendmentReference, proposal.AmendmentNumber,
                    proposal.RevisedContractValue, proposal.RevisedContractEndDate });
            await _db.SaveChangesAsync(token);
            return executed;
        }, ct);
    }

    /// <summary>
    /// Proposes an explicit one-contract/one-public-sector-PO financial linkage. Multi-PO
    /// allocations are deliberately rejected until an independently approved allocation schedule exists.
    /// </summary>
    public Task<ProcurementLifecycleEvent> ProposeContractPurchaseOrderLinkAsync(
        Guid companyId, Guid tenderNoticeId, Guid contractExecutionEventId, Guid purchaseOrderId,
        string approvalAuthorityEvidenceReference, Guid proposerId, string idempotencyKey,
        CancellationToken ct = default)
    {
        if (contractExecutionEventId == Guid.Empty || purchaseOrderId == Guid.Empty ||
            string.IsNullOrWhiteSpace(approvalAuthorityEvidenceReference) ||
            string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("The executed contract, purchase order, approval-authority evidence and idempotency key are required.");

        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            var priorCommand = events.FirstOrDefault(x => x.IdempotencyKey == idempotencyKey);
            if (priorCommand != null)
            {
                if (priorCommand.EventType != "ProcurementContractPurchaseOrderLinkProposed" ||
                    priorCommand.ActorId != proposerId)
                    throw new InvalidOperationException("The idempotency key has already been used by another actor or procurement event.");
                var prior = JsonSerializer.Deserialize<ContractPurchaseOrderLinkProposalPayload>(priorCommand.PayloadJson, JsonOptions)
                    ?? throw new InvalidOperationException("The stored contract-to-PO link proposal is invalid.");
                if (prior.ContractExecutionEventId != contractExecutionEventId ||
                    prior.PurchaseOrderId != purchaseOrderId ||
                    prior.ApprovalAuthorityEvidenceReference != approvalAuthorityEvidenceReference.Trim())
                    throw new InvalidOperationException("The idempotency key was already used with a different contract-to-PO link payload.");
                return priorCommand;
            }

            var execution = events.SingleOrDefault(x =>
                x.Id == contractExecutionEventId && x.EventType == "ProcurementContractExecuted")
                ?? throw new InvalidOperationException("The executed contract event was not found for this tender.");
            var executed = JsonSerializer.Deserialize<ContractExecutedPayload>(execution.PayloadJson, JsonOptions)
                ?? throw new InvalidOperationException("The executed contract snapshot is invalid.");
            var draftEvent = events.SingleOrDefault(x =>
                x.Id == executed.ContractDraftEventId && x.EventType == "ProcurementContractDraftRecorded")
                ?? throw new InvalidOperationException("The original contract draft event is missing.");
            var draft = JsonSerializer.Deserialize<ContractDraftPayload>(draftEvent.PayloadJson, JsonOptions)
                ?? throw new InvalidOperationException("The original contract draft snapshot is invalid.");
            var latestAmendment = events.Where(x => x.EventType == "ProcurementContractAmendmentExecuted")
                .Select(x => (Event: x, Payload: JsonSerializer.Deserialize<ContractAmendmentExecutedPayload>(x.PayloadJson, JsonOptions)))
                .Where(x => x.Payload?.OriginalContractExecutionEventId == contractExecutionEventId)
                .OrderBy(x => x.Payload!.AmendmentNumber).LastOrDefault();
            var currentContractValue = latestAmendment.Payload?.RevisedContractValue ?? executed.ContractValue;
            var currentContractCurrency = latestAmendment.Payload?.Currency ?? executed.Currency;

            var po = await _db.PurchaseOrders.FirstOrDefaultAsync(x =>
                x.Id == purchaseOrderId && x.CompanyId == companyId, token)
                ?? throw new InvalidOperationException("The purchase order was not found in this company.");
            // Coordinate the approved-status snapshot with goods receipt and PO change-order mutations.
            await _db.AcquireTransactionLockAsync($"purchase-order:{companyId:N}:{po.Id:N}", token);
            await _db.AcquireTransactionLockAsync($"public-sector-po-commitment:{companyId:N}:{po.Id:N}", token);
            po = await _db.PurchaseOrders.FirstOrDefaultAsync(x =>
                x.Id == purchaseOrderId && x.CompanyId == companyId, token)
                ?? throw new InvalidOperationException("The purchase order was not found in this company.");
            if (po.Status != PurchaseOrderStatus.Approved || !po.FundCentreId.HasValue)
                throw new InvalidOperationException("Financial linkage requires an approved public-sector purchase order assigned to a fund centre.");
            var company = await _db.Companies.FirstOrDefaultAsync(x => x.Id == companyId, token)
                ?? throw new InvalidOperationException("Company not found.");
            if (!string.Equals(po.Currency, company.FunctionalCurrency, StringComparison.OrdinalIgnoreCase) ||
                !await _db.FundCentres.AnyAsync(x => x.Id == po.FundCentreId.Value && x.CompanyId == companyId, token))
                throw new InvalidOperationException("The PO currency must equal company functional currency and its fund centre must belong to this company.");
            if (po.VendorId != draft.WinningVendorId)
                throw new InvalidOperationException("The purchase-order vendor does not match the executed contract's awarded vendor.");
            if (string.IsNullOrWhiteSpace(po.Currency) ||
                !string.Equals(po.Currency, currentContractCurrency, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The purchase-order currency does not match the executed contract currency.");
            if (po.Total <= 0m || po.Total > currentContractValue)
                throw new InvalidOperationException("Each allocated purchase order must have a positive approved total no greater than the latest executed contract value.");
            if (!await _db.Vendors.AnyAsync(x => x.Id == po.VendorId && x.CompanyId == companyId, token))
                throw new InvalidOperationException("The purchase-order vendor is not registered to this company.");
            var commitment = await _db.Commitments.FirstOrDefaultAsync(x =>
                x.CompanyId == companyId && x.PurchaseOrderId == po.Id, token)
                ?? throw new InvalidOperationException("The approved purchase order has no company-scoped budget commitment.");
            await _db.AcquireTransactionLockAsync($"public-sector-commitment:{companyId:N}:{commitment.Id:N}", token);
            commitment = await _db.Commitments.FirstOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Id == commitment.Id, token)
                ?? throw new InvalidOperationException("The budget commitment no longer exists.");
            if (commitment.PurchaseOrderId != po.Id ||
                commitment.FundCentreId != po.FundCentreId.Value ||
                commitment.Amount != po.Total ||
                commitment.Status != CommitmentStatus.Active ||
                commitment.RealisedAmount < 0m || commitment.RealisedAmount > commitment.Amount)
                throw new InvalidOperationException("The purchase order's active commitment does not reconcile to its approved fund-centre allocation and PO total.");
            if (draft.WinningVendorId != executed.WinningVendorId)
                throw new InvalidOperationException("The executed contract vendor does not match its source contract draft.");
            var contractLinkProposals = events.Where(x => x.EventType == "ProcurementContractPurchaseOrderLinkProposed")
                .Select(x => (Event: x, Payload: JsonSerializer.Deserialize<ContractPurchaseOrderLinkProposalPayload>(x.PayloadJson, JsonOptions)))
                .Where(x => x.Payload?.ContractExecutionEventId == contractExecutionEventId &&
                    x.Payload.LatestAmendmentExecutionEventId == latestAmendment.Event?.Id).ToList();
            var activeAllocations = contractLinkProposals.Select(x =>
            {
                var decision = events.FirstOrDefault(y => y.EventType == "ProcurementContractPurchaseOrderLinkReviewed" &&
                    JsonSerializer.Deserialize<ContractPurchaseOrderLinkReviewPayload>(y.PayloadJson, JsonOptions)?.ProposalEventId == x.Event.Id);
                var review = decision == null ? null :
                    JsonSerializer.Deserialize<ContractPurchaseOrderLinkReviewPayload>(decision.PayloadJson, JsonOptions);
                return new { x.Event, x.Payload, Review = review };
            }).Where(x => x.Review?.Accepted != false).ToList();
            if (activeAllocations.Any(x => x.Payload!.PurchaseOrderId == purchaseOrderId))
                throw new InvalidOperationException("This purchase order already has a pending or accepted allocation to the executed contract.");
            var allocatedAmount = activeAllocations.Sum(x => x.Payload!.PurchaseOrderTotal);
            if (allocatedAmount + po.Total > currentContractValue)
                throw new InvalidOperationException("The proposed purchase-order allocation would exceed the latest executed contract value.");
            var otherTenderLinkEvents = await _db.ProcurementLifecycleEvents.Where(x =>
                    x.CompanyId == companyId &&
                    (x.EventType == "ProcurementContractPurchaseOrderLinkProposed" ||
                     x.EventType == "ProcurementContractPurchaseOrderLinkReviewed"))
                .ToListAsync(token);
            var reservedByOtherContract = otherTenderLinkEvents
                .Where(x => x.EventType == "ProcurementContractPurchaseOrderLinkProposed")
                .Select(x => (Event: x, Payload: JsonSerializer.Deserialize<ContractPurchaseOrderLinkProposalPayload>(x.PayloadJson, JsonOptions)))
                .Where(x => x.Payload?.PurchaseOrderId == purchaseOrderId &&
                    (x.Event.TenderNoticeId != tenderNoticeId ||
                     x.Payload.ContractExecutionEventId != contractExecutionEventId))
                .Any(x =>
                {
                    var decision = otherTenderLinkEvents.FirstOrDefault(y =>
                        y.TenderNoticeId == x.Event.TenderNoticeId &&
                        y.EventType == "ProcurementContractPurchaseOrderLinkReviewed" &&
                        JsonSerializer.Deserialize<ContractPurchaseOrderLinkReviewPayload>(y.PayloadJson, JsonOptions)?.ProposalEventId == x.Event.Id);
                    var review = decision == null ? null :
                        JsonSerializer.Deserialize<ContractPurchaseOrderLinkReviewPayload>(decision.PayloadJson, JsonOptions);
                    return review?.Accepted != false;
                });
            if (reservedByOtherContract)
                throw new InvalidOperationException("This purchase order is already reserved by another pending or accepted contract-link proposal.");

            var payload = new ContractPurchaseOrderLinkProposalPayload(1, contractExecutionEventId,
                latestAmendment.Event?.Id, purchaseOrderId, commitment.Id, draft.WinningVendorId, commitment.FundCentreId,
                currentContractValue, currentContractCurrency, po.Total, po.Currency,
                approvalAuthorityEvidenceReference.Trim());
            var row = await AppendEventAsync(companyId, tenderNoticeId,
                "ProcurementContractPurchaseOrderLinkProposed", payload, proposerId, idempotencyKey, token);
            _audit.Record(companyId, proposerId, "Procurement.ContractPurchaseOrderLinkProposed",
                "PublicSector", nameof(TenderNotice), tenderNoticeId, null,
                new { eventId = row.Id, contractExecutionEventId, purchaseOrderId, commitmentId = commitment.Id, fundCentreId = commitment.FundCentreId });
            await _db.SaveChangesAsync(token);
            return row;
        }, ct);
    }

    /// <summary>Independently accepts or rejects a proposed contract-to-PO financial linkage.</summary>
    public Task<ProcurementLifecycleEvent> ReviewContractPurchaseOrderLinkAsync(
        Guid companyId, Guid tenderNoticeId, Guid proposalEventId, bool accepted,
        string reviewReason, string reviewerAuthorityEvidenceReference, Guid reviewerId,
        string idempotencyKey, CancellationToken ct = default,
        string? authorityVerifierProviderCode = null)
    {
        if (proposalEventId == Guid.Empty || string.IsNullOrWhiteSpace(reviewReason) ||
            string.IsNullOrWhiteSpace(reviewerAuthorityEvidenceReference) ||
            string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("The link proposal, reasoned decision, reviewer authority evidence and idempotency key are required.");

        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            var proposalEvent = events.SingleOrDefault(x =>
                x.Id == proposalEventId && x.EventType == "ProcurementContractPurchaseOrderLinkProposed")
                ?? throw new InvalidOperationException("The contract-to-PO link proposal was not found.");
            if (proposalEvent.ActorId == reviewerId)
                throw new InvalidOperationException("The link proposer cannot independently review the financial linkage.");
            var proposal = JsonSerializer.Deserialize<ContractPurchaseOrderLinkProposalPayload>(proposalEvent.PayloadJson, JsonOptions)
                ?? throw new InvalidOperationException("The contract-to-PO link proposal is invalid.");
            var priorReview = events.FirstOrDefault(x =>
                x.EventType == "ProcurementContractPurchaseOrderLinkReviewed" &&
                JsonSerializer.Deserialize<ContractPurchaseOrderLinkReviewPayload>(x.PayloadJson, JsonOptions)?.ProposalEventId == proposalEventId);
            if (priorReview != null)
            {
                var priorPayload = JsonSerializer.Deserialize<ContractPurchaseOrderLinkReviewPayload>(priorReview.PayloadJson, JsonOptions)
                    ?? throw new InvalidOperationException("The stored financial-link review is invalid.");
                var requestedPayload = new ContractPurchaseOrderLinkReviewPayload(1, proposalEventId, accepted,
                    reviewReason.Trim(), reviewerAuthorityEvidenceReference.Trim());
                if (priorReview.IdempotencyKey != idempotencyKey || priorReview.ActorId != reviewerId ||
                    priorPayload != requestedPayload)
                    throw new InvalidOperationException("This financial linkage already has an independent decision; retries must exactly match the original reviewer and decision.");
                return priorReview;
            }

            var contractExecution = events.SingleOrDefault(x =>
                x.Id == proposal.ContractExecutionEventId && x.EventType == "ProcurementContractExecuted")
                ?? throw new InvalidOperationException("The original executed contract event is missing.");
            var executedContract = JsonSerializer.Deserialize<ContractExecutedPayload>(contractExecution.PayloadJson, JsonOptions)
                ?? throw new InvalidOperationException("The original executed contract snapshot is invalid.");
            var contractDraftEvent = events.SingleOrDefault(x =>
                x.Id == executedContract.ContractDraftEventId && x.EventType == "ProcurementContractDraftRecorded")
                ?? throw new InvalidOperationException("The original contract draft event is missing.");
            if (reviewerId == contractExecution.ActorId || reviewerId == contractDraftEvent.ActorId)
                throw new InvalidOperationException("The contract-to-PO financial-link reviewer must be independent of the original contract preparer and executor.");
            var latestAmendment = events.Where(x => x.EventType == "ProcurementContractAmendmentExecuted")
                .Select(x => (Event: x, Payload: JsonSerializer.Deserialize<ContractAmendmentExecutedPayload>(x.PayloadJson, JsonOptions)))
                .Where(x => x.Payload?.OriginalContractExecutionEventId == proposal.ContractExecutionEventId)
                .OrderBy(x => x.Payload!.AmendmentNumber).LastOrDefault();
            if (latestAmendment.Event != null && latestAmendment.Payload != null)
            {
                var amendmentProposalEvent = events.SingleOrDefault(x =>
                    x.Id == latestAmendment.Payload.ProposalEventId &&
                    x.EventType == "ProcurementContractAmendmentProposed");
                var amendmentReviewEvent = events.SingleOrDefault(x =>
                    x.EventType == "ProcurementContractAmendmentReviewed" &&
                    JsonSerializer.Deserialize<ContractAmendmentReviewPayload>(x.PayloadJson, JsonOptions)?.ProposalEventId ==
                    latestAmendment.Payload.ProposalEventId);
                if (reviewerId == latestAmendment.Event.ActorId ||
                    reviewerId == amendmentProposalEvent?.ActorId ||
                    reviewerId == amendmentReviewEvent?.ActorId)
                    throw new InvalidOperationException("The contract-to-PO financial-link reviewer must be independent of the latest contract-amendment preparer, reviewer and executor.");
            }
            var currentValue = latestAmendment.Payload?.RevisedContractValue;
            var currentCurrency = latestAmendment.Payload?.Currency;
            if (contractExecution == null ||
                (latestAmendment.Event?.Id ?? (Guid?)null) != proposal.LatestAmendmentExecutionEventId ||
                (currentValue ?? JsonSerializer.Deserialize<ContractExecutedPayload>(contractExecution.PayloadJson, JsonOptions)!.ContractValue) != proposal.ContractValue ||
                !string.Equals(currentCurrency ?? JsonSerializer.Deserialize<ContractExecutedPayload>(contractExecution.PayloadJson, JsonOptions)!.Currency,
                    proposal.ContractCurrency, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The executed contract changed after linkage proposal; re-propose against the latest executed amendment.");

            var po = await _db.PurchaseOrders.FirstOrDefaultAsync(x =>
                x.Id == proposal.PurchaseOrderId && x.CompanyId == companyId, token);
            if (po == null)
                throw new InvalidOperationException("The purchase order no longer exists in this company.");
            // A goods receipt must not change PO status while the financial linkage is being reviewed.
            await _db.AcquireTransactionLockAsync($"purchase-order:{companyId:N}:{po.Id:N}", token);
            await _db.AcquireTransactionLockAsync($"public-sector-po-commitment:{companyId:N}:{po.Id:N}", token);
            po = await _db.PurchaseOrders.FirstOrDefaultAsync(x =>
                x.Id == proposal.PurchaseOrderId && x.CompanyId == companyId, token);
            var commitment = await _db.Commitments.FirstOrDefaultAsync(x =>
                x.Id == proposal.CommitmentId && x.CompanyId == companyId, token);
            if (commitment == null)
                throw new InvalidOperationException("The budget commitment no longer exists in this company.");
            await _db.AcquireTransactionLockAsync($"public-sector-commitment:{companyId:N}:{commitment.Id:N}", token);
            commitment = await _db.Commitments.FirstOrDefaultAsync(x =>
                x.Id == proposal.CommitmentId && x.CompanyId == companyId, token);
            if (po == null || commitment == null ||
                po.Status != PurchaseOrderStatus.Approved ||
                po.VendorId != proposal.WinningVendorId ||
                !await _db.FundCentres.AnyAsync(x => x.Id == proposal.FundCentreId && x.CompanyId == companyId, token) ||
                !string.Equals(po.Currency, (await _db.Companies.Where(x => x.Id == companyId)
                    .Select(x => x.FunctionalCurrency).SingleOrDefaultAsync(token)), StringComparison.OrdinalIgnoreCase) ||
                po.FundCentreId != proposal.FundCentreId ||
                po.Total != proposal.PurchaseOrderTotal ||
                !string.Equals(po.Currency, proposal.PurchaseOrderCurrency, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(proposal.ContractCurrency, proposal.PurchaseOrderCurrency, StringComparison.OrdinalIgnoreCase) ||
                commitment.PurchaseOrderId != po.Id || commitment.FundCentreId != proposal.FundCentreId ||
                commitment.Amount != proposal.PurchaseOrderTotal ||
                commitment.Status != CommitmentStatus.Active ||
                commitment.RealisedAmount > commitment.Amount ||
                !await _db.Vendors.AnyAsync(x => x.Id == proposal.WinningVendorId && x.CompanyId == companyId, token))
                throw new InvalidOperationException("The purchase order or commitment changed after proposal; the financial linkage must be re-proposed against current approved records.");

            var payload = new ContractPurchaseOrderLinkReviewPayload(1, proposalEventId, accepted,
                reviewReason.Trim(), reviewerAuthorityEvidenceReference.Trim());
            var row = await AppendEventAsync(companyId, tenderNoticeId,
                "ProcurementContractPurchaseOrderLinkReviewed", payload, reviewerId, idempotencyKey, token);
            _audit.Record(companyId, reviewerId, "Procurement.ContractPurchaseOrderLinkReviewed",
                "PublicSector", nameof(TenderNotice), tenderNoticeId, null,
                new { row.Id, proposalEventId, accepted, proposal.PurchaseOrderId, proposal.CommitmentId });
            await _db.SaveChangesAsync(token);
            return row;
        }, ct);
    }

    /// <summary>Proposes a line-level PO change order against the latest executed contract amendment and an accepted contract-to-PO link.</summary>
    public Task<ProcurementLifecycleEvent> ProposePurchaseOrderChangeOrderAsync(
        Guid companyId, Guid tenderNoticeId, Guid contractAmendmentExecutionEventId,
        Guid acceptedLinkProposalEventId, Guid purchaseOrderId,
        IReadOnlyCollection<ProcurementPurchaseOrderChangeLine> proposedLines,
        string reason, string documentSha256, string approvalAuthorityEvidenceReference,
        Guid proposerId, string idempotencyKey, CancellationToken ct = default)
    {
        if (contractAmendmentExecutionEventId == Guid.Empty || acceptedLinkProposalEventId == Guid.Empty ||
            purchaseOrderId == Guid.Empty || proposedLines == null || proposedLines.Count == 0 ||
            string.IsNullOrWhiteSpace(reason) || !IsSha256(documentSha256) ||
            string.IsNullOrWhiteSpace(approvalAuthorityEvidenceReference) || string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("The executed amendment, accepted contract link, PO, complete line schedule, reason, document digest, authority evidence and idempotency key are required.");

        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            var priorCommand = events.FirstOrDefault(x => x.IdempotencyKey == idempotencyKey);
            if (priorCommand != null)
            {
                if (priorCommand.EventType != "ProcurementPurchaseOrderChangeOrderProposed" || priorCommand.ActorId != proposerId)
                    throw new InvalidOperationException("The idempotency key has already been used by another actor or procurement event.");
                var prior = JsonSerializer.Deserialize<PurchaseOrderChangeOrderProposalPayload>(priorCommand.PayloadJson, JsonOptions)
                    ?? throw new InvalidOperationException("The stored PO change-order proposal is invalid.");
                var requested = proposedLines.OrderBy(x => x.PurchaseOrderLineId).ThenBy(x => x.InventoryItemId).ToArray();
                var stored = prior.Lines.OrderBy(x => x.PurchaseOrderLineId).ThenBy(x => x.InventoryItemId).ToArray();
                if (prior.ContractAmendmentExecutionEventId != contractAmendmentExecutionEventId ||
                    prior.AcceptedLinkProposalEventId != acceptedLinkProposalEventId ||
                    prior.PurchaseOrderId != purchaseOrderId ||
                    prior.Reason != reason.Trim() ||
                    prior.DocumentSha256 != documentSha256.Trim().ToLowerInvariant() ||
                    prior.ApprovalAuthorityEvidenceReference != approvalAuthorityEvidenceReference.Trim() ||
                    requested.Length != stored.Length ||
                    requested.Where((line, i) => line.PurchaseOrderLineId != stored[i].PurchaseOrderLineId ||
                        line.InventoryItemId != stored[i].InventoryItemId ||
                        line.QuantityOrdered != stored[i].NewQuantityOrdered ||
                        line.UnitCost != stored[i].NewUnitCost).Any())
                    throw new InvalidOperationException("The idempotency key was already used with a different PO change-order payload.");
                return priorCommand;
            }

            var amendmentEvent = events.SingleOrDefault(x =>
                x.Id == contractAmendmentExecutionEventId && x.EventType == "ProcurementContractAmendmentExecuted")
                ?? throw new InvalidOperationException("The executed contract amendment was not found for this tender.");
            var amendment = JsonSerializer.Deserialize<ContractAmendmentExecutedPayload>(amendmentEvent.PayloadJson, JsonOptions)
                ?? throw new InvalidOperationException("The executed amendment snapshot is invalid.");
            var amendmentReview = events.SingleOrDefault(x =>
                x.EventType == "ProcurementContractAmendmentReviewed" &&
                JsonSerializer.Deserialize<ContractAmendmentReviewPayload>(x.PayloadJson, JsonOptions)?.ProposalEventId == amendment.ProposalEventId);
            var amendmentReviewPayload = amendmentReview == null ? null :
                JsonSerializer.Deserialize<ContractAmendmentReviewPayload>(amendmentReview.PayloadJson, JsonOptions);
            if (amendmentReviewPayload?.Accepted != true || amendmentReview == null)
                throw new InvalidOperationException("The contract amendment must have an accepted independent review before a PO change order can be proposed.");
            var amendmentProposalEvent = events.SingleOrDefault(x =>
                x.Id == amendment.ProposalEventId && x.EventType == "ProcurementContractAmendmentProposed")
                ?? throw new InvalidOperationException("The reviewed amendment proposal event is missing.");
            if (proposerId == amendmentEvent.ActorId || proposerId == amendmentProposalEvent.ActorId ||
                proposerId == amendmentReview.ActorId)
                throw new InvalidOperationException("The PO change-order proposer must be independent of the amendment proposer, reviewer and executor.");

            var originalExecution = events.SingleOrDefault(x =>
                x.Id == amendment.OriginalContractExecutionEventId && x.EventType == "ProcurementContractExecuted")
                ?? throw new InvalidOperationException("The original executed contract event is missing.");
            var originalContract = JsonSerializer.Deserialize<ContractExecutedPayload>(originalExecution.PayloadJson, JsonOptions)
                ?? throw new InvalidOperationException("The original executed contract snapshot is invalid.");
            if (proposerId == originalExecution.ActorId)
                throw new InvalidOperationException("The original contract executor cannot propose the linked PO change order.");
            var latestAmendment = events.Where(x => x.EventType == "ProcurementContractAmendmentExecuted")
                .Select(x => (Event: x, Payload: JsonSerializer.Deserialize<ContractAmendmentExecutedPayload>(x.PayloadJson, JsonOptions)))
                .Where(x => x.Payload?.OriginalContractExecutionEventId == amendment.OriginalContractExecutionEventId)
                .OrderBy(x => x.Payload!.AmendmentNumber).LastOrDefault();
            if (latestAmendment.Event?.Id != amendmentEvent.Id)
                throw new InvalidOperationException("A PO change order must reference the latest executed amendment, not a superseded amendment.");

            var linkEvent = events.SingleOrDefault(x =>
                x.Id == acceptedLinkProposalEventId && x.EventType == "ProcurementContractPurchaseOrderLinkProposed")
                ?? throw new InvalidOperationException("The accepted contract-to-PO link proposal was not found.");
            var link = JsonSerializer.Deserialize<ContractPurchaseOrderLinkProposalPayload>(linkEvent.PayloadJson, JsonOptions)
                ?? throw new InvalidOperationException("The contract-to-PO link snapshot is invalid.");
            var linkReviewEvent = events.SingleOrDefault(x =>
                x.EventType == "ProcurementContractPurchaseOrderLinkReviewed" &&
                JsonSerializer.Deserialize<ContractPurchaseOrderLinkReviewPayload>(x.PayloadJson, JsonOptions)?.ProposalEventId == acceptedLinkProposalEventId);
            var linkReview = linkReviewEvent == null ? null :
                JsonSerializer.Deserialize<ContractPurchaseOrderLinkReviewPayload>(linkReviewEvent.PayloadJson, JsonOptions);
            if (linkReview?.Accepted != true || linkReviewEvent == null ||
                link.ContractExecutionEventId != amendment.OriginalContractExecutionEventId ||
                link.PurchaseOrderId != purchaseOrderId || link.WinningVendorId != originalContract.WinningVendorId)
                throw new InvalidOperationException("An independently accepted contract-to-PO link for this executed contract and PO is required.");
            if (proposerId == linkEvent.ActorId || proposerId == linkReviewEvent.ActorId)
                throw new InvalidOperationException("The PO change-order proposer must be independent of the original contract-to-PO linkage proposer and reviewer.");

            var commitment = await _db.Commitments.FirstOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Id == link.CommitmentId, token)
                ?? throw new InvalidOperationException("The linked PO commitment no longer exists in this company.");
            // Share the PO mutation lock with goods receipt so the line snapshot cannot race a GRN.
            await _db.AcquireTransactionLockAsync($"purchase-order:{companyId:N}:{purchaseOrderId:N}", token);
            await _db.AcquireTransactionLockAsync($"public-sector-budget:{companyId:N}:{commitment.FundCentreId:N}", token);
            await _db.AcquireTransactionLockAsync($"public-sector-po-commitment:{companyId:N}:{purchaseOrderId:N}", token);
            await _db.AcquireTransactionLockAsync($"public-sector-commitment:{companyId:N}:{commitment.Id:N}", token);

            var po = await _db.PurchaseOrders.Include(x => x.Lines).FirstOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Id == purchaseOrderId, token)
                ?? throw new InvalidOperationException("The linked purchase order no longer exists in this company.");
            commitment = await _db.Commitments.FirstOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Id == link.CommitmentId, token)
                ?? throw new InvalidOperationException("The linked PO commitment no longer exists.");
            var company = await _db.Companies.IgnoreQueryFilters().FirstOrDefaultAsync(x =>
                x.Id == companyId && x.TenantId == _db.CurrentTenantId, token)
                ?? throw new InvalidOperationException("Company not found in the current tenant.");
            if (po.Status is not (PurchaseOrderStatus.Approved or PurchaseOrderStatus.Partial) ||
                po.VendorId != originalContract.WinningVendorId ||
                po.FundCentreId != commitment.FundCentreId || po.FundCentreId != link.FundCentreId ||
                commitment.PurchaseOrderId != po.Id || commitment.Status != CommitmentStatus.Active ||
                commitment.Amount != po.Total || commitment.RealisedAmount < 0m ||
                commitment.RealisedAmount > commitment.Amount)
                throw new InvalidOperationException("The linked PO and active commitment must still reconcile to the awarded vendor and fund centre and remain open for receipt.");
            if (string.IsNullOrWhiteSpace(po.Currency) ||
                !string.Equals(po.Currency, company.FunctionalCurrency, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(po.Currency, amendment.Currency, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The PO, executed amendment and company functional currency must match; FX-funded change orders are not supported.");
            if (po.Lines.Count == 0 || po.Total != po.Lines.Sum(x => Math.Round(x.LineTotal, 6)))
                throw new InvalidOperationException("The existing PO line schedule does not reconcile to its approved header total.");
            if (po.Status == PurchaseOrderStatus.Fulfilled ||
                po.Lines.All(x => x.QuantityReceived >= x.QuantityOrdered))
                throw new InvalidOperationException("A fully received purchase order cannot be changed through this workflow.");

            var currentLines = po.Lines.OrderBy(x => x.Id).ToList();
            var existingIds = currentLines.Select(x => x.Id).ToHashSet();
            var suppliedExistingIds = proposedLines.Where(x => x.PurchaseOrderLineId.HasValue)
                .Select(x => x.PurchaseOrderLineId!.Value).ToList();
            if (suppliedExistingIds.Count != suppliedExistingIds.Distinct().Count() ||
                !existingIds.SetEquals(suppliedExistingIds))
                throw new InvalidOperationException("The change order must contain every existing PO line exactly once; existing lines cannot be silently omitted or duplicated.");

            var linePayloads = new List<PurchaseOrderChangeOrderLinePayload>();
            foreach (var requested in proposedLines)
            {
                if (requested.InventoryItemId == Guid.Empty || requested.QuantityOrdered < 0m ||
                    requested.UnitCost < 0m || (requested.QuantityOrdered == 0m && !requested.PurchaseOrderLineId.HasValue))
                    throw new InvalidOperationException("PO change-order lines require an active inventory item, non-negative quantity and non-negative unit cost; new lines must have a positive quantity.");

                if (!await _db.InventoryItems.AnyAsync(x =>
                    x.CompanyId == companyId && x.Id == requested.InventoryItemId && x.IsActive, token))
                    throw new InvalidOperationException("Every changed or added PO line must reference an active inventory item in this company.");

                if (requested.PurchaseOrderLineId.HasValue)
                {
                    var current = currentLines.Single(x => x.Id == requested.PurchaseOrderLineId.Value);
                    if (current.InventoryItemId != requested.InventoryItemId ||
                        requested.QuantityOrdered < current.QuantityReceived ||
                        (current.QuantityReceived > 0m && requested.UnitCost != current.UnitCost))
                        throw new InvalidOperationException("An existing PO line cannot change item identity, reduce below received quantity, or change unit cost after a receipt has been recorded.");
                    linePayloads.Add(new PurchaseOrderChangeOrderLinePayload(1, current.Id,
                        current.InventoryItemId, current.QuantityOrdered, current.QuantityReceived, current.UnitCost,
                        requested.QuantityOrdered, requested.UnitCost, Math.Round(requested.QuantityOrdered * requested.UnitCost, 6)));
                }
                else
                {
                    linePayloads.Add(new PurchaseOrderChangeOrderLinePayload(1, null,
                        requested.InventoryItemId, 0m, 0m, 0m,
                        requested.QuantityOrdered, requested.UnitCost, Math.Round(requested.QuantityOrdered * requested.UnitCost, 6)));
                }
            }

            var revisedTotal = linePayloads.Sum(x => x.NewLineTotal);
            if (revisedTotal <= 0m || revisedTotal != amendment.RevisedContractValue ||
                revisedTotal < commitment.RealisedAmount)
                throw new InvalidOperationException("The proposed PO line schedule must total the latest executed amendment value and cannot fall below realised expenditure.");
            var originalLineHash = HashPurchaseOrderLines(currentLines);
            if (linePayloads.All(x => x.PurchaseOrderLineId.HasValue &&
                x.OriginalQuantityOrdered == x.NewQuantityOrdered && x.OriginalUnitCost == x.NewUnitCost) &&
                revisedTotal == po.Total)
                throw new InvalidOperationException("The proposed change order does not change the PO line schedule or total.");

            // A purchase order can have successive change orders as successive contract
            // amendments are executed. A completed change order for an earlier amendment
            // is not a permanent PO lock; only another proposal for this same amendment
            // is a duplicate.
            var priorChangeOrders = events.Where(x => x.EventType == "ProcurementPurchaseOrderChangeOrderProposed")
                .Select(x => (Event: x, Payload: JsonSerializer.Deserialize<PurchaseOrderChangeOrderProposalPayload>(x.PayloadJson, JsonOptions)))
                .Where(x => x.Payload?.ContractAmendmentExecutionEventId == contractAmendmentExecutionEventId);
            foreach (var prior in priorChangeOrders)
            {
                var reviewEvent = events.FirstOrDefault(x => x.EventType == "ProcurementPurchaseOrderChangeOrderReviewed" &&
                    JsonSerializer.Deserialize<PurchaseOrderChangeOrderReviewPayload>(x.PayloadJson, JsonOptions)?.ProposalEventId == prior.Event.Id);
                var review = reviewEvent == null ? null :
                    JsonSerializer.Deserialize<PurchaseOrderChangeOrderReviewPayload>(reviewEvent.PayloadJson, JsonOptions);
                var executed = events.Any(x => x.EventType == "ProcurementPurchaseOrderChangeOrderExecuted" &&
                    JsonSerializer.Deserialize<PurchaseOrderChangeOrderExecutedPayload>(x.PayloadJson, JsonOptions)?.ProposalEventId == prior.Event.Id);
                if (executed || review?.Accepted != false)
                    throw new InvalidOperationException("This PO or contract amendment already has a pending, accepted or executed change order. A rejected proposal may be replaced.");
            }

            var payload = new PurchaseOrderChangeOrderProposalPayload(1, amendment.OriginalContractExecutionEventId,
                contractAmendmentExecutionEventId, acceptedLinkProposalEventId, linkReviewEvent.Id,
                purchaseOrderId, commitment.Id, commitment.FundCentreId, po.VendorId, po.Currency!,
                po.Total, revisedTotal, commitment.RealisedAmount, originalLineHash, reason.Trim(),
                documentSha256.Trim().ToLowerInvariant(), approvalAuthorityEvidenceReference.Trim(),
                linePayloads.OrderBy(x => x.PurchaseOrderLineId).ThenBy(x => x.InventoryItemId).ToArray());
            var row = await AppendEventAsync(companyId, tenderNoticeId,
                "ProcurementPurchaseOrderChangeOrderProposed", payload, proposerId, idempotencyKey, token);
            _audit.Record(companyId, proposerId, "Procurement.PurchaseOrderChangeOrderProposed",
                "PublicSector", nameof(PurchaseOrder), purchaseOrderId, null,
                new { eventId = row.Id, contractAmendmentExecutionEventId, acceptedLinkProposalEventId,
                    oldTotal = po.Total, newTotal = revisedTotal, lineCount = linePayloads.Count });
            await _db.SaveChangesAsync(token);
            return row;
        }, ct);
    }

    /// <summary>Independently reviews a proposed PO change order after revalidating its amendment, link, lines and commitment.</summary>
    public Task<ProcurementLifecycleEvent> ReviewPurchaseOrderChangeOrderAsync(
        Guid companyId, Guid tenderNoticeId, Guid proposalEventId, bool accepted,
        string reviewReason, string reviewerAuthorityEvidenceReference, Guid reviewerId,
        string idempotencyKey, CancellationToken ct = default)
    {
        if (proposalEventId == Guid.Empty || string.IsNullOrWhiteSpace(reviewReason) ||
            string.IsNullOrWhiteSpace(reviewerAuthorityEvidenceReference) || string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("The change-order proposal, reasoned decision, reviewer authority evidence and idempotency key are required.");

        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            var proposalEvent = events.SingleOrDefault(x =>
                x.Id == proposalEventId && x.EventType == "ProcurementPurchaseOrderChangeOrderProposed")
                ?? throw new InvalidOperationException("The PO change-order proposal was not found.");
            if (proposalEvent.ActorId == reviewerId)
                throw new InvalidOperationException("The PO change-order proposer cannot independently review the proposal.");
            var proposal = JsonSerializer.Deserialize<PurchaseOrderChangeOrderProposalPayload>(proposalEvent.PayloadJson, JsonOptions)
                ?? throw new InvalidOperationException("The PO change-order proposal snapshot is invalid.");
            var amendmentEvent = events.SingleOrDefault(x =>
                x.Id == proposal.ContractAmendmentExecutionEventId && x.EventType == "ProcurementContractAmendmentExecuted")
                ?? throw new InvalidOperationException("The executed amendment referenced by the change order is missing.");
            var amendment = JsonSerializer.Deserialize<ContractAmendmentExecutedPayload>(amendmentEvent.PayloadJson, JsonOptions)!;
            var amendmentProposalEvent = events.SingleOrDefault(x =>
                x.Id == amendment.ProposalEventId && x.EventType == "ProcurementContractAmendmentProposed");
            var amendmentReviewEvent = events.SingleOrDefault(x => x.EventType == "ProcurementContractAmendmentReviewed" &&
                JsonSerializer.Deserialize<ContractAmendmentReviewPayload>(x.PayloadJson, JsonOptions)?.ProposalEventId == amendment.ProposalEventId);
            var linkProposalEvent = events.SingleOrDefault(x =>
                x.Id == proposal.AcceptedLinkProposalEventId && x.EventType == "ProcurementContractPurchaseOrderLinkProposed");
            var linkReviewEvent = events.SingleOrDefault(x =>
                x.Id == proposal.AcceptedLinkReviewEventId && x.EventType == "ProcurementContractPurchaseOrderLinkReviewed");
            var originalExecutionEvent = events.SingleOrDefault(x =>
                x.Id == amendment.OriginalContractExecutionEventId && x.EventType == "ProcurementContractExecuted")
                ?? throw new InvalidOperationException("The original executed contract event is missing.");
            if (reviewerId == originalExecutionEvent.ActorId || reviewerId == amendmentEvent.ActorId ||
                reviewerId == amendmentProposalEvent?.ActorId || reviewerId == amendmentReviewEvent?.ActorId ||
                reviewerId == linkProposalEvent?.ActorId || reviewerId == linkReviewEvent?.ActorId)
                throw new InvalidOperationException("The PO change-order reviewer must be independent of the original contract executor, contract link proposer/reviewer and amendment proposer/reviewer/executor.");
            var priorReview = events.FirstOrDefault(x => x.EventType == "ProcurementPurchaseOrderChangeOrderReviewed" &&
                JsonSerializer.Deserialize<PurchaseOrderChangeOrderReviewPayload>(x.PayloadJson, JsonOptions)?.ProposalEventId == proposalEventId);
            var payload = new PurchaseOrderChangeOrderReviewPayload(1, proposalEventId, accepted,
                reviewReason.Trim(), reviewerAuthorityEvidenceReference.Trim());
            if (priorReview != null)
            {
                var priorPayload = JsonSerializer.Deserialize<PurchaseOrderChangeOrderReviewPayload>(priorReview.PayloadJson, JsonOptions)
                    ?? throw new InvalidOperationException("The stored PO change-order review is invalid.");
                if (priorReview.IdempotencyKey != idempotencyKey || priorReview.ActorId != reviewerId || priorPayload != payload)
                    throw new InvalidOperationException("This PO change order already has an independent decision; retries must exactly match the original reviewer and decision.");
                return priorReview;
            }

            await ValidatePurchaseOrderChangeOrderSnapshotAsync(companyId, tenderNoticeId, proposal, token);
            var row = await AppendEventAsync(companyId, tenderNoticeId,
                "ProcurementPurchaseOrderChangeOrderReviewed", payload, reviewerId, idempotencyKey, token);
            _audit.Record(companyId, reviewerId, "Procurement.PurchaseOrderChangeOrderReviewed",
                "PublicSector", nameof(PurchaseOrder), proposal.PurchaseOrderId, null,
                new { row.Id, proposalEventId, accepted });
            await _db.SaveChangesAsync(token);
            return row;
        }, ct);
    }

    /// <summary>Executes an accepted PO change order, updating PO lines and commitment within one database transaction.</summary>
    public Task<ProcurementLifecycleEvent> ExecutePurchaseOrderChangeOrderAsync(
        Guid companyId, Guid tenderNoticeId, Guid proposalEventId, string executedDocumentSha256,
        string signedChangeOrderEvidenceReference, string signatoryName, string signatoryRole,
        string signatoryAuthorityEvidenceReference, Guid? budgetOverrideWorkflowId,
        Guid executorId, string idempotencyKey, CancellationToken ct = default)
    {
        if (proposalEventId == Guid.Empty || !IsSha256(executedDocumentSha256) ||
            string.IsNullOrWhiteSpace(signedChangeOrderEvidenceReference) ||
            string.IsNullOrWhiteSpace(signatoryName) || string.IsNullOrWhiteSpace(signatoryRole) ||
            string.IsNullOrWhiteSpace(signatoryAuthorityEvidenceReference) || string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("The proposal, matching signed change-order digest, signed evidence, signatory identity/role, authority evidence and idempotency key are required.");

        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            var priorExecution = events.FirstOrDefault(x => x.EventType == "ProcurementPurchaseOrderChangeOrderExecuted" &&
                x.IdempotencyKey == idempotencyKey);
            if (priorExecution != null)
            {
                var priorPayload = JsonSerializer.Deserialize<PurchaseOrderChangeOrderExecutedPayload>(priorExecution.PayloadJson, JsonOptions)
                    ?? throw new InvalidOperationException("The stored PO change-order execution is invalid.");
                if (priorExecution.ActorId != executorId || priorPayload.ProposalEventId != proposalEventId ||
                    priorPayload.ExecutedDocumentSha256 != executedDocumentSha256.Trim().ToLowerInvariant() ||
                    priorPayload.SignedChangeOrderEvidenceReference != signedChangeOrderEvidenceReference.Trim() ||
                    priorPayload.SignatoryName != signatoryName.Trim() || priorPayload.SignatoryRole != signatoryRole.Trim() ||
                    priorPayload.SignatoryAuthorityEvidenceReference != signatoryAuthorityEvidenceReference.Trim() ||
                    priorPayload.BudgetOverrideWorkflowId != budgetOverrideWorkflowId)
                    throw new InvalidOperationException("The PO change-order execution idempotency key conflicts with the original actor or signed instrument.");
                return priorExecution;
            }

            var proposalEvent = events.SingleOrDefault(x =>
                x.Id == proposalEventId && x.EventType == "ProcurementPurchaseOrderChangeOrderProposed")
                ?? throw new InvalidOperationException("The PO change-order proposal was not found.");
            var proposal = JsonSerializer.Deserialize<PurchaseOrderChangeOrderProposalPayload>(proposalEvent.PayloadJson, JsonOptions)
                ?? throw new InvalidOperationException("The PO change-order proposal snapshot is invalid.");
            var reviewEvent = events.SingleOrDefault(x => x.EventType == "ProcurementPurchaseOrderChangeOrderReviewed" &&
                JsonSerializer.Deserialize<PurchaseOrderChangeOrderReviewPayload>(x.PayloadJson, JsonOptions)?.ProposalEventId == proposalEventId)
                ?? throw new InvalidOperationException("Independent PO change-order review is required before execution.");
            var review = JsonSerializer.Deserialize<PurchaseOrderChangeOrderReviewPayload>(reviewEvent.PayloadJson, JsonOptions)!;
            if (!review.Accepted)
                throw new InvalidOperationException("A rejected PO change order cannot be executed.");
            var amendmentEvent = events.SingleOrDefault(x =>
                x.Id == proposal.ContractAmendmentExecutionEventId && x.EventType == "ProcurementContractAmendmentExecuted")
                ?? throw new InvalidOperationException("The executed amendment referenced by the change order is missing.");
            var amendment = JsonSerializer.Deserialize<ContractAmendmentExecutedPayload>(amendmentEvent.PayloadJson, JsonOptions)!;
            var amendmentProposalEvent = events.SingleOrDefault(x =>
                x.Id == amendment.ProposalEventId && x.EventType == "ProcurementContractAmendmentProposed");
            var amendmentReviewEvent = events.SingleOrDefault(x => x.EventType == "ProcurementContractAmendmentReviewed" &&
                JsonSerializer.Deserialize<ContractAmendmentReviewPayload>(x.PayloadJson, JsonOptions)?.ProposalEventId == amendment.ProposalEventId);
            var linkProposalEvent = events.SingleOrDefault(x =>
                x.Id == proposal.AcceptedLinkProposalEventId && x.EventType == "ProcurementContractPurchaseOrderLinkProposed");
            var linkReviewEvent = events.SingleOrDefault(x =>
                x.Id == proposal.AcceptedLinkReviewEventId && x.EventType == "ProcurementContractPurchaseOrderLinkReviewed");
            var originalExecutionEvent = events.SingleOrDefault(x =>
                x.Id == proposal.ContractExecutionEventId && x.EventType == "ProcurementContractExecuted");
            if (executorId == proposalEvent.ActorId || executorId == reviewEvent.ActorId ||
                executorId == amendmentEvent.ActorId || executorId == amendmentProposalEvent?.ActorId ||
                executorId == amendmentReviewEvent?.ActorId || executorId == linkProposalEvent?.ActorId ||
                executorId == linkReviewEvent?.ActorId || executorId == originalExecutionEvent?.ActorId)
                throw new InvalidOperationException("The PO change-order executor must be independent of the change-order proposer/reviewer, original contract executor, link proposer/reviewer and amendment proposer/reviewer/executor.");
            if (!string.Equals(proposal.DocumentSha256, executedDocumentSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The signed PO change-order digest does not match the reviewed proposal.");

            await ValidatePurchaseOrderChangeOrderSnapshotAsync(companyId, tenderNoticeId, proposal, token);
            var commitment = await _db.Commitments.FirstOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Id == proposal.CommitmentId, token)
                ?? throw new InvalidOperationException("The PO change-order commitment no longer exists.");
            // Goods receipt uses the same PO lock; serialise receipts with the change-order snapshot and mutation.
            await _db.AcquireTransactionLockAsync($"purchase-order:{companyId:N}:{proposal.PurchaseOrderId:N}", token);
            await _db.AcquireTransactionLockAsync($"public-sector-budget:{companyId:N}:{proposal.FundCentreId:N}", token);
            await _db.AcquireTransactionLockAsync($"public-sector-po-commitment:{companyId:N}:{proposal.PurchaseOrderId:N}", token);
            await _db.AcquireTransactionLockAsync($"public-sector-commitment:{companyId:N}:{proposal.CommitmentId:N}", token);

            var po = await _db.PurchaseOrders.Include(x => x.Lines).FirstOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Id == proposal.PurchaseOrderId, token)
                ?? throw new InvalidOperationException("The purchase order no longer exists in this company.");
            commitment = await _db.Commitments.FirstOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Id == proposal.CommitmentId, token)
                ?? throw new InvalidOperationException("The PO commitment no longer exists.");
            if (HashPurchaseOrderLines(po.Lines) != proposal.OriginalLineSnapshotSha256 ||
                po.Total != proposal.OriginalPurchaseOrderTotal ||
                po.VendorId != proposal.VendorId || po.FundCentreId != proposal.FundCentreId ||
                !string.Equals(po.Currency, proposal.Currency, StringComparison.OrdinalIgnoreCase) ||
                po.Total != po.Lines.Sum(x => Math.Round(x.LineTotal, 6)) ||
                commitment.PurchaseOrderId != po.Id || commitment.FundCentreId != proposal.FundCentreId ||
                commitment.Amount != proposal.OriginalPurchaseOrderTotal ||
                commitment.RealisedAmount != proposal.OriginalRealisedAmount ||
                commitment.Status != CommitmentStatus.Active ||
                po.Status is not (PurchaseOrderStatus.Approved or PurchaseOrderStatus.Partial))
                throw new InvalidOperationException("The PO lines, header or commitment changed after independent review; re-propose the change order.");

            var lineById = po.Lines.ToDictionary(x => x.Id);
            foreach (var line in proposal.Lines)
            {
                if (line.PurchaseOrderLineId.HasValue)
                {
                    var existing = lineById[line.PurchaseOrderLineId.Value];
                    if (line.NewQuantityOrdered == 0m)
                        _db.PurchaseOrderLines.Remove(existing);
                    else
                    {
                        existing.QuantityOrdered = line.NewQuantityOrdered;
                        existing.UnitCost = line.NewUnitCost;
                        existing.LineTotal = line.NewLineTotal;
                    }
                }
                else
                {
                    _db.PurchaseOrderLines.Add(new PurchaseOrderLine
                    {
                        PurchaseOrderId = po.Id, InventoryItemId = line.InventoryItemId,
                        QuantityOrdered = line.NewQuantityOrdered, QuantityReceived = 0m,
                        UnitCost = line.NewUnitCost, LineTotal = line.NewLineTotal
                    });
                }
            }
            po.Total = proposal.RevisedPurchaseOrderTotal;
            var resultingLines = proposal.Lines.Where(x => x.NewQuantityOrdered > 0m).ToList();
            if (resultingLines.Count == 0)
                throw new InvalidOperationException("A purchase order must retain at least one line after a change order.");
            po.Status = resultingLines.All(x => x.NewQuantityOrdered <= x.OriginalQuantityReceived)
                ? PurchaseOrderStatus.Fulfilled
                : resultingLines.Any(x => x.OriginalQuantityReceived > 0m)
                    ? PurchaseOrderStatus.Partial : PurchaseOrderStatus.Approved;
            await _db.SaveChangesAsync(token);

            var amountDelta = proposal.RevisedPurchaseOrderTotal - proposal.OriginalPurchaseOrderTotal;
            if (amountDelta != 0m)
            {
                if (_publicSector == null)
                    throw new InvalidOperationException("The public-sector commitment adjustment service is not available; the PO change order was not applied.");
                await _publicSector.AdjustCommitmentAsync(companyId, commitment.Id, amountDelta,
                    proposal.Reason, proposal.ApprovalAuthorityEvidenceReference, executorId,
                    $"PO-CHANGE-ORDER:{proposalEventId:N}", token,
                    requiredOverrideWorkflowId: budgetOverrideWorkflowId);
            }
            else if (budgetOverrideWorkflowId.HasValue)
            {
                throw new InvalidOperationException("A budget-override workflow cannot be attached to a zero-value commitment movement.");
            }

            var payload = new PurchaseOrderChangeOrderExecutedPayload(1, proposalEventId,
                executedDocumentSha256.Trim().ToLowerInvariant(), signedChangeOrderEvidenceReference.Trim(),
                signatoryName.Trim(), signatoryRole.Trim(), signatoryAuthorityEvidenceReference.Trim(),
                budgetOverrideWorkflowId);
            var executed = await AppendEventAsync(companyId, tenderNoticeId,
                "ProcurementPurchaseOrderChangeOrderExecuted", payload, executorId, idempotencyKey, token);
            _audit.Record(companyId, executorId, "Procurement.PurchaseOrderChangeOrderExecuted",
                "PublicSector", nameof(PurchaseOrder), po.Id, null,
                new { executed.Id, proposalEventId, oldTotal = proposal.OriginalPurchaseOrderTotal,
                    newTotal = proposal.RevisedPurchaseOrderTotal, amountDelta, commitmentId = commitment.Id });
            await _db.SaveChangesAsync(token);
            return executed;
        }, ct);
    }

    private async Task ValidatePurchaseOrderChangeOrderSnapshotAsync(
        Guid companyId, Guid tenderNoticeId, PurchaseOrderChangeOrderProposalPayload proposal,
        CancellationToken ct)
    {
        var events = await GetEventsAsync(companyId, tenderNoticeId, ct);
        var amendmentEvent = events.SingleOrDefault(x =>
            x.Id == proposal.ContractAmendmentExecutionEventId && x.EventType == "ProcurementContractAmendmentExecuted")
            ?? throw new InvalidOperationException("The executed amendment referenced by the PO change order is missing.");
        var amendment = JsonSerializer.Deserialize<ContractAmendmentExecutedPayload>(amendmentEvent.PayloadJson, JsonOptions)
            ?? throw new InvalidOperationException("The executed amendment snapshot is invalid.");
        var latestAmendment = events.Where(x => x.EventType == "ProcurementContractAmendmentExecuted")
            .Select(x => (Event: x, Payload: JsonSerializer.Deserialize<ContractAmendmentExecutedPayload>(x.PayloadJson, JsonOptions)))
            .Where(x => x.Payload?.OriginalContractExecutionEventId == proposal.ContractExecutionEventId)
            .OrderBy(x => x.Payload!.AmendmentNumber).LastOrDefault();
        if (latestAmendment.Event?.Id != amendmentEvent.Id ||
            amendment.RevisedContractValue != proposal.RevisedPurchaseOrderTotal)
            throw new InvalidOperationException("The PO change order no longer matches the latest executed contract amendment.");

        var linkEvent = events.SingleOrDefault(x =>
            x.Id == proposal.AcceptedLinkProposalEventId && x.EventType == "ProcurementContractPurchaseOrderLinkProposed")
            ?? throw new InvalidOperationException("The accepted contract-to-PO link is missing.");
        var link = JsonSerializer.Deserialize<ContractPurchaseOrderLinkProposalPayload>(linkEvent.PayloadJson, JsonOptions)
            ?? throw new InvalidOperationException("The contract-to-PO link snapshot is invalid.");
        var amendmentReviewEvent = events.SingleOrDefault(x => x.EventType == "ProcurementContractAmendmentReviewed" &&
            JsonSerializer.Deserialize<ContractAmendmentReviewPayload>(x.PayloadJson, JsonOptions)?.ProposalEventId == amendment.ProposalEventId);
        var amendmentReview = amendmentReviewEvent == null ? null :
            JsonSerializer.Deserialize<ContractAmendmentReviewPayload>(amendmentReviewEvent.PayloadJson, JsonOptions);
        if (amendmentReview?.Accepted != true)
            throw new InvalidOperationException("The referenced amendment no longer has an accepted independent review.");
        var linkReviewEvent = events.SingleOrDefault(x => x.Id == proposal.AcceptedLinkReviewEventId &&
            x.EventType == "ProcurementContractPurchaseOrderLinkReviewed");
        var linkReview = linkReviewEvent == null ? null :
            JsonSerializer.Deserialize<ContractPurchaseOrderLinkReviewPayload>(linkReviewEvent.PayloadJson, JsonOptions);
        if (linkReview?.Accepted != true || link.PurchaseOrderId != proposal.PurchaseOrderId ||
            link.CommitmentId != proposal.CommitmentId || link.ContractExecutionEventId != proposal.ContractExecutionEventId ||
            link.WinningVendorId != proposal.VendorId || link.FundCentreId != proposal.FundCentreId ||
            amendment.OriginalContractExecutionEventId != proposal.ContractExecutionEventId ||
            amendment.RevisedContractValue != proposal.RevisedPurchaseOrderTotal ||
            !string.Equals(amendment.Currency, proposal.Currency, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The accepted contract-to-PO link or latest executed amendment no longer matches the change order.");

        var po = await _db.PurchaseOrders.Include(x => x.Lines).FirstOrDefaultAsync(x =>
            x.CompanyId == companyId && x.Id == proposal.PurchaseOrderId, ct)
            ?? throw new InvalidOperationException("The purchase order no longer exists in this company.");
        var company = await _db.Companies.IgnoreQueryFilters().FirstOrDefaultAsync(x =>
            x.Id == companyId && x.TenantId == _db.CurrentTenantId, ct)
            ?? throw new InvalidOperationException("Company not found in the current tenant.");
        if (HashPurchaseOrderLines(po.Lines) != proposal.OriginalLineSnapshotSha256 ||
            po.Total != proposal.OriginalPurchaseOrderTotal ||
            po.VendorId != proposal.VendorId || po.FundCentreId != proposal.FundCentreId ||
            !string.Equals(po.Currency, proposal.Currency, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(po.Currency, company.FunctionalCurrency, StringComparison.OrdinalIgnoreCase) ||
            po.Status is not (PurchaseOrderStatus.Approved or PurchaseOrderStatus.Partial))
            throw new InvalidOperationException("The PO lines, header, vendor, fund centre or currency changed after the change-order proposal; re-propose against current approved records.");
        var commitment = await _db.Commitments.FirstOrDefaultAsync(x =>
            x.CompanyId == companyId && x.Id == proposal.CommitmentId, ct)
            ?? throw new InvalidOperationException("The linked PO commitment no longer exists.");
        if (commitment.PurchaseOrderId != po.Id || commitment.FundCentreId != proposal.FundCentreId ||
            commitment.Amount != proposal.OriginalPurchaseOrderTotal ||
            commitment.RealisedAmount != proposal.OriginalRealisedAmount ||
            commitment.Status != CommitmentStatus.Active)
            throw new InvalidOperationException("The PO commitment changed after proposal; re-propose against current approved records.");

        foreach (var newLine in proposal.Lines.Where(x => !x.PurchaseOrderLineId.HasValue))
        {
            if (!await _db.InventoryItems.AnyAsync(x =>
                x.CompanyId == companyId && x.Id == newLine.InventoryItemId && x.IsActive, ct))
                throw new InvalidOperationException("A new PO change-order line must still reference an active inventory item in this company at review and execution.");
        }
    }

    private static string HashPurchaseOrderLines(IEnumerable<PurchaseOrderLine> lines)
    {
        var canonical = string.Join("\n", lines.OrderBy(x => x.Id).Select(x => string.Join("|",
            x.Id.ToString("N"), x.InventoryItemId.ToString("N"),
            x.QuantityOrdered.ToString("G29", System.Globalization.CultureInfo.InvariantCulture),
            x.QuantityReceived.ToString("G29", System.Globalization.CultureInfo.InvariantCulture),
            x.UnitCost.ToString("G29", System.Globalization.CultureInfo.InvariantCulture),
            x.LineTotal.ToString("G29", System.Globalization.CultureInfo.InvariantCulture))));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
    }

    /// <summary>
    /// Captures the actual award decision as the first immutable lifecycle event. Called inside
    /// the tender-award transaction so the tender status and section 68 clock anchor commit atomically.
    /// </summary>
    public Task<ProcurementLifecycleEvent> RecordTenderAwardFinalisedAsync(
        Guid companyId, Guid tenderNoticeId, Guid winningBidId, Guid winningVendorId,
        Guid approvalWorkflowId, string awardJustification, Guid actorId,
        CancellationToken ct = default, DateTime? occurredAtUtc = null)
    {
        if (winningBidId == Guid.Empty || winningVendorId == Guid.Empty ||
            approvalWorkflowId == Guid.Empty || actorId == Guid.Empty ||
            string.IsNullOrWhiteSpace(awardJustification))
            throw new InvalidOperationException("Award decision, winning bid/vendor, approval workflow, justification and authenticated actor are required.");

        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var existingEvents = await GetEventsAsync(companyId, tenderNoticeId, token);
            var idempotencyKey = $"tender-award-finalised:{winningBidId:N}";
            var awardAlreadyRecorded = existingEvents.Any(x =>
                x.EventType == "TenderAwardFinalised" && x.IdempotencyKey == idempotencyKey);
            // These are the explicitly permitted pre-award evidence events. All other
            // lifecycle actions (proposed-award notice, standstill, challenges, contract,
            // performance security, publication and payment milestones) remain post-award.
            // The Section 69 file register and prequalification records must be allowed here:
            // an award cannot be finalised without its accepted evaluation report, and the
            // tender may require prequalification before bids are eligible.
            var onlyPermittedPreAwardEvents = existingEvents.All(x =>
                x.EventType is "TenderOpeningMinutesRequested" or "TenderOpeningMinutesFulfilled" or
                    "ProcurementEvaluationCommitteeAppointed" or "ProcurementEvaluationCommitteeAppointmentAmended" or
                    "ProcurementEvaluationCommitteeMemberRecused" or "ProcurementPmuEvaluationRouteRecorded" or
                    "PrequalificationNoticeIssued" or "PrequalificationApplicationSubmitted" or
                    "PrequalificationApplicationDetermined" or "ProcurementRetentionScheduleRecorded" or
                    "ProcurementFileProposed" or "ProcurementFileReviewed" or
                    "EvaluationReportAttested" or "EvaluationReportAttestationReviewed");
            if (existingEvents.Count > 0 && !awardAlreadyRecorded && !onlyPermittedPreAwardEvents)
                throw new InvalidOperationException("Tender award finalisation must follow all required pre-award evidence events; a post-award lifecycle event cannot precede award finalisation.");

            var payload = new TenderAwardFinalisedPayload(1, winningBidId, winningVendorId,
                approvalWorkflowId, awardJustification.Trim());
            var row = await AppendEventAsync(companyId, tenderNoticeId, "TenderAwardFinalised",
                payload, actorId, idempotencyKey, token,
                occurredAtUtc.HasValue ? NormaliseUtc(occurredAtUtc.Value) : NormaliseUtc(_utcNow()));
            if (existingEvents.Count == 0)
            {
                _audit.Record(companyId, actorId, "Procurement.TenderAwardFinalised", "PublicSector",
                    nameof(TenderNotice), tenderNoticeId, null,
                    new { row.Id, row.EventAtUtc, WinningBidId = winningBidId,
                        WinningVendorId = winningVendorId, ApprovalWorkflowId = approvalWorkflowId });
                await _db.SaveChangesAsync(token);
            }
            return row;
        }, ct);
    }

    /// <summary>
    /// Cancels an award decision before any proposed-award notice or contract action has begun.
    /// The cancellation is an immutable, independently authorised lifecycle event; the original
    /// decision is never edited or deleted. Once notice/standstill or contract processing starts,
    /// this early cancellation path is deliberately closed and a separately governed remedy is required.
    /// </summary>
    public Task<ProcurementLifecycleEvent> CancelTenderAwardAsync(
        Guid companyId, Guid tenderNoticeId, string cancellationReason,
        string authorityEvidenceReference, Guid authorisedReviewerId,
        string idempotencyKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(cancellationReason) ||
            string.IsNullOrWhiteSpace(authorityEvidenceReference) ||
            authorisedReviewerId == Guid.Empty || string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("A reasoned award cancellation, authority evidence, independent reviewer and idempotency key are required.");

        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            var award = events.SingleOrDefault(x => x.EventType == "TenderAwardFinalised")
                ?? throw new InvalidOperationException("An award decision must exist before it can be cancelled.");
            if (award.ActorId == authorisedReviewerId)
                throw new InvalidOperationException("The original award decision-maker cannot authorise cancellation of their own award.");
            if (events.Any(x => x.EventType is "ProposedAwardNoticeIssued" or "StandstillStarted" or
                "ProcurementContractDraftRecorded" or "ProcurementContractExecuted"))
                throw new InvalidOperationException("The award has entered notification, standstill or contract processing; use the separately governed procurement remedy rather than early award cancellation.");
            var priorCancellation = events.FirstOrDefault(x => x.EventType == "TenderAwardCancelled");
            if (priorCancellation != null && priorCancellation.IdempotencyKey != idempotencyKey)
                throw new InvalidOperationException("The award already has a cancellation decision; a second cancellation requires a formal correction process.");

            var awardDecision = JsonSerializer.Deserialize<TenderAwardFinalisedPayload>(award.PayloadJson, JsonOptions)
                ?? throw new InvalidOperationException("The immutable award decision payload is invalid.");
            var tender = await _db.TenderNotices.FirstOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Id == tenderNoticeId, token)
                ?? throw new InvalidOperationException("Tender notice not found.");
            if (priorCancellation == null &&
                (tender.Status != ApexERP.Domain.Common.TenderStatus.Awarded ||
                 tender.AwardedVendorId != awardDecision.WinningVendorId))
                throw new InvalidOperationException("The live tender award no longer matches the immutable award decision; cancellation cannot safely proceed.");

            var payload = new TenderAwardCancelledPayload(1, award.Id,
                cancellationReason.Trim(), authorityEvidenceReference.Trim());
            if (priorCancellation != null)
            {
                if (tender.Status != ApexERP.Domain.Common.TenderStatus.Cancelled)
                    throw new InvalidOperationException("The cancellation event and tender status disagree; reconcile the procurement record before retrying.");
                // Validate actor, key and payload against the immutable original command without
                // writing a duplicate audit entry for an idempotent replay.
                return await AppendEventAsync(companyId, tenderNoticeId,
                    "TenderAwardCancelled", payload, authorisedReviewerId, idempotencyKey, token);
            }

            var beforeCancellation = new { tender.Status, tender.AwardedVendorId, tender.AwardJustification };
            var cancelled = await AppendEventAsync(companyId, tenderNoticeId,
                "TenderAwardCancelled", payload, authorisedReviewerId, idempotencyKey, token);
            tender.Status = ApexERP.Domain.Common.TenderStatus.Cancelled;
            _audit.Record(companyId, authorisedReviewerId, "Procurement.TenderAwardCancelled", "PublicSector",
                nameof(TenderNotice), tenderNoticeId, beforeCancellation,
                new { tender.Status, tender.AwardedVendorId, AwardEventId = award.Id, Reason = cancellationReason.Trim() });
            await _db.SaveChangesAsync(token);
            return cancelled;
        }, ct);
    }

    /// <summary>
    /// Records both section 68 publication duties as one immutable evidence snapshot:
    /// publication in the same manner as the original procurement notice, and transmission
    /// of a copy to the Authority. The deadline is one calendar month after the recorded
    /// award decision date in Zimbabwe, not a fixed 30-day duration.
    /// </summary>
    public Task<ProcurementLifecycleEvent> RecordAwardPublicationAsync(
        Guid companyId, Guid tenderNoticeId, DateTime publishedAtUtc, string publicationChannel,
        string publicationReference, string publicationEvidenceReference, string publishedContentSha256,
        string? publicUrl, bool sameMannerAsOriginalConfirmed, DateTime authorityCopySentAtUtc,
        string authoritySubmissionReference, string authoritySubmissionEvidenceReference,
        Guid actorId, string idempotencyKey, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(publicationChannel) ||
            string.IsNullOrWhiteSpace(publicationReference) ||
            string.IsNullOrWhiteSpace(publicationEvidenceReference) ||
            !IsSha256(publishedContentSha256) ||
            !sameMannerAsOriginalConfirmed ||
            string.IsNullOrWhiteSpace(authoritySubmissionReference) ||
            string.IsNullOrWhiteSpace(authoritySubmissionEvidenceReference) ||
            string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("Publication channel, reference, evidence, SHA-256 content digest, same-manner confirmation and Authority-copy submission evidence are required.");

        var publishedAt = NormaliseUtc(publishedAtUtc);
        var authoritySentAt = NormaliseUtc(authorityCopySentAtUtc);
        var now = NormaliseUtc(_utcNow());
        if (publishedAt > now.AddMinutes(5) || authoritySentAt > now.AddMinutes(5))
            throw new InvalidOperationException("Publication and Authority-copy submission timestamps cannot be in the future.");
        if (authoritySentAt < publishedAt)
            throw new InvalidOperationException("The copy sent to the Authority cannot predate publication of the award notice.");

        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            if (events.Any(x => x.EventType == "TenderAwardCancelled"))
                throw new InvalidOperationException("The tender award has been cancelled; award publication cannot be recorded.");
            var award = events.SingleOrDefault(x => x.EventType == "TenderAwardFinalised")
                ?? throw new InvalidOperationException("The immutable tender award decision is missing; publication deadline cannot be calculated safely.");
            var awardDate = DateOnly.FromDateTime(award.EventAtUtc.AddHours(2));
            var dueDate = awardDate.AddMonths(1);
            var publishedDate = DateOnly.FromDateTime(publishedAt.AddHours(2));
            var authorityDate = DateOnly.FromDateTime(authoritySentAt.AddHours(2));
            if (publishedDate < awardDate || authorityDate < awardDate)
                throw new InvalidOperationException("Publication evidence cannot predate the recorded tender award decision.");
            var payload = new AwardPublicationPayload(1, award.Id, award.EventAtUtc,
                awardDate, dueDate, publishedAt, publicationChannel.Trim(),
                publicationReference.Trim(), publicationEvidenceReference.Trim(),
                publishedContentSha256.Trim().ToLowerInvariant(), publicUrl?.Trim(),
                sameMannerAsOriginalConfirmed, authoritySentAt,
                authoritySubmissionReference.Trim(), authoritySubmissionEvidenceReference.Trim());
            var priorPublication = events.FirstOrDefault(x => x.EventType == "ProcurementAwardPublicationRecorded");
            if (priorPublication != null && priorPublication.IdempotencyKey != idempotencyKey)
                throw new InvalidOperationException("Award publication evidence is already recorded; corrections require a separately reviewed correction event.");
            var row = await AppendEventAsync(companyId, tenderNoticeId,
                "ProcurementAwardPublicationRecorded", payload, actorId, idempotencyKey, token);
            _audit.Record(companyId, actorId, "Procurement.AwardPublicationRecorded", "PublicSector",
                nameof(TenderNotice), tenderNoticeId, null,
                new { row.Id, AwardDateZimbabwe = awardDate, PublicationDueDate = dueDate,
                    PublishedAtUtc = publishedAt, AuthorityCopySentAtUtc = authoritySentAt,
                    PublicationChannel = payload.PublicationChannel, payload.PublicationReference });
            await _db.SaveChangesAsync(token);
            return row;
        }, ct);
    }

    /// <summary>Independently reviews the immutable publication and Authority-submission evidence.</summary>
    public Task<ProcurementLifecycleEvent> ReviewAwardPublicationAsync(
        Guid companyId, Guid tenderNoticeId, Guid publicationEventId, bool accepted,
        string reviewReason, string reviewerAuthorityEvidenceReference, Guid reviewerId,
        string idempotencyKey, CancellationToken ct = default)
    {
        if (publicationEventId == Guid.Empty || string.IsNullOrWhiteSpace(reviewReason) ||
            string.IsNullOrWhiteSpace(reviewerAuthorityEvidenceReference) ||
            string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("Publication event, reasoned review, reviewer authority evidence and idempotency key are required.");

        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            if (events.Any(x => x.EventType == "TenderAwardCancelled"))
                throw new InvalidOperationException("The tender award has been cancelled; award publication review is prohibited.");
            var publication = events.SingleOrDefault(x =>
                x.Id == publicationEventId && x.EventType == "ProcurementAwardPublicationRecorded")
                ?? throw new InvalidOperationException("The award-publication evidence event was not found.");
            var award = events.SingleOrDefault(x => x.EventType == "TenderAwardFinalised")
                ?? throw new InvalidOperationException("The immutable tender award decision is missing; publication review cannot be completed safely.");
            if (publication.ActorId == reviewerId)
                throw new InvalidOperationException("The publication recorder cannot review their own publication evidence.");
            if (award.ActorId == reviewerId)
                throw new InvalidOperationException("The tender award decision-maker cannot independently review the resulting award-publication evidence.");
            var payload = new AwardPublicationReviewPayload(1, publicationEventId, accepted,
                reviewReason.Trim(), reviewerAuthorityEvidenceReference.Trim());
            var priorReview = events.FirstOrDefault(x => x.EventType == "ProcurementAwardPublicationReviewed");
            if (priorReview != null && priorReview.IdempotencyKey != idempotencyKey)
                throw new InvalidOperationException("Publication evidence already has an independent determination; a correction/review event must be separately authorised.");
            var row = await AppendEventAsync(companyId, tenderNoticeId,
                "ProcurementAwardPublicationReviewed", payload, reviewerId, idempotencyKey, token);
            _audit.Record(companyId, reviewerId, "Procurement.AwardPublicationReviewed", "PublicSector",
                nameof(TenderNotice), tenderNoticeId, null,
                new { row.Id, PublicationEventId = publicationEventId, Accepted = accepted });
            await _db.SaveChangesAsync(token);
            return row;
        }, ct);
    }

    /// <summary>
    /// Submits a proposed correction. It remains pending and does not replace effective evidence
    /// until a separately authenticated reviewer approves it.
    /// </summary>
    public Task<ProcurementLifecycleEvent> SubmitAwardPublicationCorrectionAsync(
        Guid companyId, Guid tenderNoticeId, Guid supersededPublicationEventId,
        DateTime publishedAtUtc, string publicationChannel, string publicationReference,
        string publicationEvidenceReference, string publishedContentSha256, string? publicUrl,
        bool sameMannerAsOriginalConfirmed, DateTime authorityCopySentAtUtc,
        string authoritySubmissionReference, string authoritySubmissionEvidenceReference,
        string correctionReason, string authorityCorrectionEvidenceReference,
        Guid correctingActorId, string idempotencyKey, CancellationToken ct = default)
    {
        if (supersededPublicationEventId == Guid.Empty ||
            string.IsNullOrWhiteSpace(publicationChannel) ||
            string.IsNullOrWhiteSpace(publicationReference) ||
            string.IsNullOrWhiteSpace(publicationEvidenceReference) ||
            !IsSha256(publishedContentSha256) || !sameMannerAsOriginalConfirmed ||
            string.IsNullOrWhiteSpace(authoritySubmissionReference) ||
            string.IsNullOrWhiteSpace(authoritySubmissionEvidenceReference) ||
            string.IsNullOrWhiteSpace(correctionReason) ||
            string.IsNullOrWhiteSpace(authorityCorrectionEvidenceReference) ||
            correctingActorId == Guid.Empty || string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("A correction must include the superseded record, complete replacement publication evidence, reason, documentary authority and idempotency key.");

        var publishedAt = NormaliseUtc(publishedAtUtc);
        var authoritySentAt = NormaliseUtc(authorityCopySentAtUtc);
        var now = NormaliseUtc(_utcNow());
        if (publishedAt > now.AddMinutes(5) || authoritySentAt > now.AddMinutes(5))
            throw new InvalidOperationException("Corrected publication and Authority-copy timestamps cannot be in the future.");
        if (authoritySentAt < publishedAt)
            throw new InvalidOperationException("The corrected Authority-copy submission cannot predate publication.");

        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            if (events.Any(x => x.EventType == "TenderAwardCancelled"))
                throw new InvalidOperationException("A cancelled award cannot have its publication evidence corrected.");
            var award = events.SingleOrDefault(x => x.EventType == "TenderAwardFinalised")
                ?? throw new InvalidOperationException("The immutable award decision is missing.");
            var awardDate = DateOnly.FromDateTime(award.EventAtUtc.AddHours(2));
            var dueDate = awardDate.AddMonths(1);
            var publicationDate = DateOnly.FromDateTime(publishedAt.AddHours(2));
            var authorityDate = DateOnly.FromDateTime(authoritySentAt.AddHours(2));
            if (publicationDate < awardDate || authorityDate < awardDate)
                throw new InvalidOperationException("Corrected publication evidence cannot predate the award decision.");
            var correctedPublication = new AwardPublicationPayload(1, award.Id, award.EventAtUtc,
                awardDate, dueDate, publishedAt, publicationChannel.Trim(), publicationReference.Trim(),
                publicationEvidenceReference.Trim(), publishedContentSha256.Trim().ToLowerInvariant(),
                publicUrl?.Trim(), sameMannerAsOriginalConfirmed, authoritySentAt,
                authoritySubmissionReference.Trim(), authoritySubmissionEvidenceReference.Trim());
            var payload = new AwardPublicationCorrectionPayload(1, supersededPublicationEventId,
                correctedPublication, correctionReason.Trim(), authorityCorrectionEvidenceReference.Trim());
            var priorCorrection = events.FirstOrDefault(x =>
                x.EventType == "ProcurementAwardPublicationCorrectionProposed" && x.IdempotencyKey == idempotencyKey);
            if (priorCorrection != null)
            {
                if (priorCorrection.ActorId != correctingActorId ||
                    priorCorrection.PayloadJson != JsonSerializer.Serialize(payload, JsonOptions))
                    throw new InvalidOperationException("The correction idempotency key was reused with a different actor or payload.");
                return priorCorrection;
            }

            var latestEffectivePublication = events.LastOrDefault(x =>
                x.EventType == "ProcurementAwardPublicationRecorded" ||
                (x.EventType == "ProcurementAwardPublicationCorrectionProposed" &&
                 events.Any(r => r.EventType == "ProcurementAwardPublicationCorrectionReviewed" &&
                     JsonSerializer.Deserialize<AwardPublicationCorrectionReviewPayload>(r.PayloadJson, JsonOptions)?.CorrectionEventId == x.Id &&
                     JsonSerializer.Deserialize<AwardPublicationCorrectionReviewPayload>(r.PayloadJson, JsonOptions)?.Accepted == true)))
                ?? throw new InvalidOperationException("There is no effective publication record to correct.");
            if (latestEffectivePublication.Id != supersededPublicationEventId)
                throw new InvalidOperationException("Only the latest approved effective publication record may be superseded.");
            var unresolvedCorrection = events.Any(x =>
                x.EventType == "ProcurementAwardPublicationCorrectionProposed" &&
                JsonSerializer.Deserialize<AwardPublicationCorrectionPayload>(x.PayloadJson, JsonOptions)?.SupersedesPublicationEventId == supersededPublicationEventId &&
                !events.Any(r => r.EventType == "ProcurementAwardPublicationCorrectionReviewed" &&
                    JsonSerializer.Deserialize<AwardPublicationCorrectionReviewPayload>(r.PayloadJson, JsonOptions)?.CorrectionEventId == x.Id));
            if (unresolvedCorrection)
                throw new InvalidOperationException("An independent determination is already outstanding for this publication record.");
            var priorReviewEvent = events.LastOrDefault(x =>
                x.EventType == "ProcurementAwardPublicationReviewed" &&
                JsonSerializer.Deserialize<AwardPublicationReviewPayload>(x.PayloadJson, JsonOptions)?.PublicationEventId == latestEffectivePublication.Id);
            var priorCorrectionReview = events.LastOrDefault(x =>
                x.EventType == "ProcurementAwardPublicationCorrectionReviewed" &&
                JsonSerializer.Deserialize<AwardPublicationCorrectionReviewPayload>(x.PayloadJson, JsonOptions)?.CorrectionEventId == latestEffectivePublication.Id);
            var priorAccepted = latestEffectivePublication.EventType == "ProcurementAwardPublicationRecorded"
                ? priorReviewEvent != null && JsonSerializer.Deserialize<AwardPublicationReviewPayload>(priorReviewEvent.PayloadJson, JsonOptions)?.Accepted == true
                : priorCorrectionReview != null && JsonSerializer.Deserialize<AwardPublicationCorrectionReviewPayload>(priorCorrectionReview.PayloadJson, JsonOptions)?.Accepted == true;
            if (!priorAccepted)
                throw new InvalidOperationException("The effective publication record must have an accepted independent review before it can be corrected.");
            if (correctingActorId == latestEffectivePublication.ActorId || correctingActorId == award.ActorId)
                throw new InvalidOperationException("The original publication recorder and award decision-maker cannot submit the correction.");

            var row = await AppendEventAsync(companyId, tenderNoticeId,
                "ProcurementAwardPublicationCorrectionProposed", payload, correctingActorId, idempotencyKey, token);
            _audit.Record(companyId, correctingActorId, "Procurement.AwardPublicationCorrectionProposed", "PublicSector",
                nameof(TenderNotice), tenderNoticeId, null,
                new { row.Id, SupersededPublicationEventId = latestEffectivePublication.Id,
                    CorrectionReason = correctionReason.Trim() });
            await _db.SaveChangesAsync(token);
            return row;
        }, ct);
    }

    /// <summary>Separately authenticates and records the independent determination of a proposed correction.</summary>
    public Task<ProcurementLifecycleEvent> ReviewAwardPublicationCorrectionAsync(
        Guid companyId, Guid tenderNoticeId, Guid correctionEventId, bool accepted,
        string reviewReason, string reviewerAuthorityEvidenceReference, Guid reviewerId,
        string idempotencyKey, CancellationToken ct = default)
    {
        if (correctionEventId == Guid.Empty || string.IsNullOrWhiteSpace(reviewReason) ||
            string.IsNullOrWhiteSpace(reviewerAuthorityEvidenceReference) ||
            reviewerId == Guid.Empty || string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("Correction event, reasoned determination, authenticated reviewer authority and idempotency key are required.");
        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            if (events.Any(x => x.EventType == "TenderAwardCancelled"))
                throw new InvalidOperationException("A cancelled award cannot have its publication correction reviewed.");
            var correction = events.SingleOrDefault(x =>
                x.Id == correctionEventId && x.EventType == "ProcurementAwardPublicationCorrectionProposed")
                ?? throw new InvalidOperationException("The proposed award-publication correction was not found.");
            var payload = JsonSerializer.Deserialize<AwardPublicationCorrectionPayload>(correction.PayloadJson, JsonOptions)
                ?? throw new InvalidOperationException("The correction payload is invalid.");
            var reviewPayload = new AwardPublicationCorrectionReviewPayload(1, correctionEventId,
                accepted, reviewReason.Trim(), reviewerAuthorityEvidenceReference.Trim());
            var prior = events.FirstOrDefault(x =>
                x.EventType == "ProcurementAwardPublicationCorrectionReviewed" &&
                JsonSerializer.Deserialize<AwardPublicationCorrectionReviewPayload>(x.PayloadJson, JsonOptions)?.CorrectionEventId == correctionEventId);
            if (prior != null)
            {
                if (prior.IdempotencyKey == idempotencyKey && prior.ActorId == reviewerId &&
                    prior.PayloadJson == JsonSerializer.Serialize(reviewPayload, JsonOptions))
                    return prior;
                throw new InvalidOperationException("The proposed correction already has an independent determination; submit a new authorised correction rather than overwriting the review.");
            }
            var currentlyEffectivePublication = events.LastOrDefault(x =>
                x.EventType == "ProcurementAwardPublicationRecorded" ||
                (x.EventType == "ProcurementAwardPublicationCorrectionProposed" &&
                 events.Any(r => r.EventType == "ProcurementAwardPublicationCorrectionReviewed" &&
                     JsonSerializer.Deserialize<AwardPublicationCorrectionReviewPayload>(r.PayloadJson, JsonOptions)?.CorrectionEventId == x.Id &&
                     JsonSerializer.Deserialize<AwardPublicationCorrectionReviewPayload>(r.PayloadJson, JsonOptions)?.Accepted == true)));
            if (currentlyEffectivePublication?.Id != payload.SupersedesPublicationEventId)
                throw new InvalidOperationException("This correction no longer targets the currently effective publication record.");
            var award = events.SingleOrDefault(x => x.EventType == "TenderAwardFinalised")
                ?? throw new InvalidOperationException("The immutable award decision is missing.");
            if (reviewerId == correction.ActorId || reviewerId == award.ActorId)
                throw new InvalidOperationException("The correction submitter and award decision-maker cannot review the correction.");
            var originalPublication = events.SingleOrDefault(x => x.Id == payload.SupersedesPublicationEventId)
                ?? throw new InvalidOperationException("The publication record being superseded is missing.");
            if (reviewerId == originalPublication.ActorId)
                throw new InvalidOperationException("The original publication recorder cannot review the correction.");
            var previousReview = events.LastOrDefault(x =>
                (x.EventType == "ProcurementAwardPublicationReviewed" &&
                 JsonSerializer.Deserialize<AwardPublicationReviewPayload>(x.PayloadJson, JsonOptions)?.PublicationEventId == originalPublication.Id) ||
                (x.EventType == "ProcurementAwardPublicationCorrectionReviewed" &&
                 JsonSerializer.Deserialize<AwardPublicationCorrectionReviewPayload>(x.PayloadJson, JsonOptions)?.CorrectionEventId == originalPublication.Id));
            if (previousReview != null && reviewerId == previousReview.ActorId)
                throw new InvalidOperationException("The reviewer who approved the superseded publication cannot review its correction.");
            var latestProposalForPublication = events.LastOrDefault(x =>
                x.EventType == "ProcurementAwardPublicationCorrectionProposed" &&
                JsonSerializer.Deserialize<AwardPublicationCorrectionPayload>(x.PayloadJson, JsonOptions)?.SupersedesPublicationEventId == payload.SupersedesPublicationEventId);
            if (latestProposalForPublication?.Id != correctionEventId)
                throw new InvalidOperationException("Only the latest pending correction for the effective publication record may be reviewed.");
            var row = await AppendEventAsync(companyId, tenderNoticeId,
                "ProcurementAwardPublicationCorrectionReviewed", reviewPayload, reviewerId, idempotencyKey, token);
            _audit.Record(companyId, reviewerId, "Procurement.AwardPublicationCorrectionReviewed", "PublicSector",
                nameof(TenderNotice), tenderNoticeId, null,
                new { row.Id, CorrectionEventId = correctionEventId, Accepted = accepted });
            await _db.SaveChangesAsync(token);
            return row;
        }, ct);
    }

    public async Task<ProcurementAwardPublicationStatus> GetAwardPublicationStatusAsync(
        Guid companyId, Guid tenderNoticeId, CancellationToken ct = default)
    {
        var events = await GetEventsAsync(companyId, tenderNoticeId, ct);
        var award = events.SingleOrDefault(x => x.EventType == "TenderAwardFinalised")
            ?? throw new InvalidOperationException("The immutable tender award decision is missing; publication deadline cannot be calculated safely.");
        var awardDate = DateOnly.FromDateTime(award.EventAtUtc.AddHours(2));
        var dueDate = awardDate.AddMonths(1);
        var publicationEvent = events.LastOrDefault(x =>
            x.EventType == "ProcurementAwardPublicationRecorded" ||
            (x.EventType == "ProcurementAwardPublicationCorrectionProposed" &&
             events.Any(r => r.EventType == "ProcurementAwardPublicationCorrectionReviewed" &&
                 JsonSerializer.Deserialize<AwardPublicationCorrectionReviewPayload>(r.PayloadJson, JsonOptions)?.CorrectionEventId == x.Id &&
                 JsonSerializer.Deserialize<AwardPublicationCorrectionReviewPayload>(r.PayloadJson, JsonOptions)?.Accepted == true)));
        var correction = publicationEvent?.EventType == "ProcurementAwardPublicationCorrectionProposed"
            ? JsonSerializer.Deserialize<AwardPublicationCorrectionPayload>(publicationEvent.PayloadJson, JsonOptions)
            : null;
        var publication = publicationEvent == null ? null : correction?.CorrectedPublication ??
            JsonSerializer.Deserialize<AwardPublicationPayload>(publicationEvent.PayloadJson, JsonOptions);
        var correctionReviewEvent = correction == null ? null : events.LastOrDefault(x =>
            x.EventType == "ProcurementAwardPublicationCorrectionReviewed" &&
            JsonSerializer.Deserialize<AwardPublicationCorrectionReviewPayload>(x.PayloadJson, JsonOptions)?.CorrectionEventId == publicationEvent!.Id);
        var reviewEvent = correction == null && publicationEvent != null
            ? events.LastOrDefault(x => x.EventType == "ProcurementAwardPublicationReviewed" &&
                JsonSerializer.Deserialize<AwardPublicationReviewPayload>(x.PayloadJson, JsonOptions)?.PublicationEventId == publicationEvent.Id)
            : null;
        var review = reviewEvent == null ? null :
            JsonSerializer.Deserialize<AwardPublicationReviewPayload>(reviewEvent.PayloadJson, JsonOptions);
        var correctionReview = correctionReviewEvent == null ? null :
            JsonSerializer.Deserialize<AwardPublicationCorrectionReviewPayload>(correctionReviewEvent.PayloadJson, JsonOptions);
        var independentlyReviewed = correction != null ? correctionReview != null : review != null;
        var reviewAccepted = correction != null ? correctionReview?.Accepted == true : review?.Accepted == true;
        var blockers = new List<string>();
        if (publication == null) blockers.Add("Award notice publication and Authority-copy submission have not both been evidenced.");
        if (!independentlyReviewed) blockers.Add("Independent review of publication evidence is outstanding.");
        else if (!reviewAccepted) blockers.Add("Publication evidence was not accepted by the independent reviewer.");
        var today = DateOnly.FromDateTime(NormaliseUtc(_utcNow()).AddHours(2));
        var overdue = today > dueDate && publication == null;
        var complete = publication != null && reviewAccepted;
        var late = publication != null &&
            (DateOnly.FromDateTime(publication.PublishedAtUtc.AddHours(2)) > dueDate ||
             DateOnly.FromDateTime(publication.AuthorityCopySentAtUtc.AddHours(2)) > dueDate);
        if (overdue) blockers.Add("The section 68 one-month publication deadline has passed without both obligations being completed on time.");
        if (late) blockers.Add("One or both section 68 publication obligations were completed after the recorded deadline; the late-publication exception is retained.");
        return new ProcurementAwardPublicationStatus(tenderNoticeId, awardDate, dueDate,
            publication != null, publication != null, independentlyReviewed, reviewAccepted,
            overdue, complete, late, blockers);
    }

    /// <summary>
    /// Daily scheduler detector for missed section 68 publication duties. It raises tenant-scoped
    /// control exceptions for an unrecorded publication after the deadline or for publication/
    /// Authority transmission evidenced after the deadline. It does not make a legal finding.
    /// </summary>
    public Task<ProcurementAwardPublicationMonitoringResult> MonitorAwardPublicationDeadlinesAsync(
        Guid companyId, DateTime nowUtc, CancellationToken ct = default)
    {
        var now = NormaliseUtc(nowUtc);
        var todayZimbabwe = DateOnly.FromDateTime(now.AddHours(2));
        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-publication-deadline-monitor:{companyId:N}", token);
            var events = await _db.ProcurementLifecycleEvents
                .Where(x => x.CompanyId == companyId)
                .OrderBy(x => x.TenderNoticeId).ThenBy(x => x.Sequence)
                .ToListAsync(token);
            var findings = new List<ControlException>();
            var overdue = 0;
            var late = 0;
            foreach (var group in events.GroupBy(x => x.TenderNoticeId))
            {
                var award = group.SingleOrDefault(x => x.EventType == "TenderAwardFinalised");
                if (award == null) continue;
                var awardDate = DateOnly.FromDateTime(award.EventAtUtc.AddHours(2));
                var dueDate = awardDate.AddMonths(1);
                var publicationEvent = group.LastOrDefault(x =>
                    x.EventType == "ProcurementAwardPublicationRecorded" ||
                    (x.EventType == "ProcurementAwardPublicationCorrectionProposed" &&
                     group.Any(r => r.EventType == "ProcurementAwardPublicationCorrectionReviewed" &&
                         JsonSerializer.Deserialize<AwardPublicationCorrectionReviewPayload>(r.PayloadJson, JsonOptions)?.CorrectionEventId == x.Id &&
                         JsonSerializer.Deserialize<AwardPublicationCorrectionReviewPayload>(r.PayloadJson, JsonOptions)?.Accepted == true)));
                string detector;
                int score;
                string description;
                if (publicationEvent == null)
                {
                    if (todayZimbabwe <= dueDate) continue;
                    detector = "PROCUREMENT_AWARD_PUBLICATION_OVERDUE";
                    score = 75;
                    description = $"Tender {group.Key} has no recorded evidence of section 68 award-notice publication and Authority-copy submission. Award date: {awardDate:yyyy-MM-dd}; deadline: {dueDate:yyyy-MM-dd} (Zimbabwe time).";
                    overdue++;
                }
                else
                {
                    var publication = publicationEvent.EventType == "ProcurementAwardPublicationCorrectionProposed"
                        ? JsonSerializer.Deserialize<AwardPublicationCorrectionPayload>(publicationEvent.PayloadJson, JsonOptions)?.CorrectedPublication
                        : JsonSerializer.Deserialize<AwardPublicationPayload>(publicationEvent.PayloadJson, JsonOptions);
                    if (publication == null)
                    {
                        detector = "PROCUREMENT_AWARD_PUBLICATION_EVIDENCE_INVALID";
                        score = 80;
                        description = $"Tender {group.Key} has a publication event whose evidence payload cannot be read; independent validation is required.";
                    }
                    else
                    {
                        var publicationDate = DateOnly.FromDateTime(publication.PublishedAtUtc.AddHours(2));
                        var authorityDate = DateOnly.FromDateTime(publication.AuthorityCopySentAtUtc.AddHours(2));
                        if (publicationDate <= dueDate && authorityDate <= dueDate) continue;
                        detector = "PROCUREMENT_AWARD_PUBLICATION_LATE";
                        score = 80;
                        description = $"Tender {group.Key} has late section 68 publication evidence. Deadline: {dueDate:yyyy-MM-dd}; notice published: {publicationDate:yyyy-MM-dd}; Authority copy sent: {authorityDate:yyyy-MM-dd} (Zimbabwe time).";
                        late++;
                    }
                }

                var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                    $"{detector}|{companyId:N}|{group.Key:N}|{dueDate:yyyy-MM-dd}"))).ToLowerInvariant()[..40];
                findings.Add(new ControlException
                {
                    CompanyId = companyId, DetectorCode = detector, Fingerprint = fingerprint,
                    Category = "Public procurement", Severity = "High", RiskScore = score,
                    SourceType = nameof(TenderNotice), SourceId = group.Key,
                    Description = description, Status = "CLASSIFIED", DueDate = now.AddDays(5)
                });
            }

            var fingerprints = findings.Select(x => x.Fingerprint).Distinct().ToList();
            var existing = fingerprints.Count == 0 ? new HashSet<string>() :
                (await _db.ControlExceptions.Where(x => x.CompanyId == companyId &&
                    fingerprints.Contains(x.Fingerprint)).Select(x => x.Fingerprint).ToListAsync(token)).ToHashSet();
            var newFindings = findings.Where(x => !existing.Contains(x.Fingerprint))
                .GroupBy(x => x.Fingerprint).Select(x => x.First()).ToList();
            if (newFindings.Count > 0)
            {
                _db.ControlExceptions.AddRange(newFindings);
                await _db.SaveChangesAsync(token);
            }
            return new ProcurementAwardPublicationMonitoringResult(newFindings.Count,
                existing.Count, overdue, late);
        }, ct);
    }

    private static bool IsSha256(string value) =>
        value != null && value.Length == 64 && value.All(Uri.IsHexDigit);

    private sealed record TenderAwardFinalisedPayload(int SchemaVersion, Guid WinningBidId,
        Guid WinningVendorId, Guid ApprovalWorkflowId, string AwardJustification);
    private sealed record TenderAwardCancelledPayload(int SchemaVersion, Guid AwardEventId,
        string CancellationReason, string AuthorityEvidenceReference);
    private sealed record AwardPublicationPayload(int SchemaVersion, Guid AwardEventId,
        DateTime AwardedAtUtc, DateOnly AwardDateZimbabwe, DateOnly PublicationDueDate,
        DateTime PublishedAtUtc, string PublicationChannel, string PublicationReference,
        string PublicationEvidenceReference, string PublishedContentSha256, string? PublicUrl,
        bool SameMannerAsOriginalConfirmed, DateTime AuthorityCopySentAtUtc,
        string AuthoritySubmissionReference, string AuthoritySubmissionEvidenceReference);
    private sealed record AwardPublicationReviewPayload(int SchemaVersion, Guid PublicationEventId,
        bool Accepted, string ReviewReason, string ReviewerAuthorityEvidenceReference);
    private sealed record AwardPublicationCorrectionPayload(int SchemaVersion, Guid SupersedesPublicationEventId,
        AwardPublicationPayload CorrectedPublication, string CorrectionReason, string AuthorityCorrectionEvidenceReference);
    private sealed record AwardPublicationCorrectionReviewPayload(int SchemaVersion, Guid CorrectionEventId,
        bool Accepted, string ReviewReason, string ReviewerAuthorityEvidenceReference);
    private sealed record ContractAmendmentProposalPayload(int SchemaVersion,
        Guid OriginalContractExecutionEventId, Guid? PreviousAmendmentExecutionEventId, int AmendmentNumber,
        string AmendmentReference, string Reason, string DocumentSha256, decimal RevisedContractValue,
        string Currency, DateOnly RevisedContractEndDate, string ApprovalAuthorityEvidenceReference,
        string? PerformanceSecurityRevalidationEvidenceReference);
    private sealed record ContractAmendmentReviewPayload(int SchemaVersion, Guid ProposalEventId,
        bool Accepted, string ReviewReason, string ReviewerAuthorityEvidenceReference);
    private sealed record ContractPurchaseOrderLinkProposalPayload(int SchemaVersion,
        Guid ContractExecutionEventId, Guid? LatestAmendmentExecutionEventId, Guid PurchaseOrderId, Guid CommitmentId, Guid WinningVendorId,
        Guid FundCentreId, decimal ContractValue, string ContractCurrency, decimal PurchaseOrderTotal,
        string PurchaseOrderCurrency, string ApprovalAuthorityEvidenceReference);
    private sealed record ContractPurchaseOrderLinkReviewPayload(int SchemaVersion,
        Guid ProposalEventId, bool Accepted, string ReviewReason, string ReviewerAuthorityEvidenceReference);
    private sealed record PurchaseOrderChangeOrderLinePayload(int SchemaVersion,
        Guid? PurchaseOrderLineId, Guid InventoryItemId, decimal OriginalQuantityOrdered,
        decimal OriginalQuantityReceived, decimal OriginalUnitCost, decimal NewQuantityOrdered,
        decimal NewUnitCost, decimal NewLineTotal);
    private sealed record PurchaseOrderChangeOrderProposalPayload(int SchemaVersion,
        Guid ContractExecutionEventId, Guid ContractAmendmentExecutionEventId,
        Guid AcceptedLinkProposalEventId, Guid AcceptedLinkReviewEventId,
        Guid PurchaseOrderId, Guid CommitmentId, Guid FundCentreId, Guid VendorId, string Currency,
        decimal OriginalPurchaseOrderTotal, decimal RevisedPurchaseOrderTotal,
        decimal OriginalRealisedAmount, string OriginalLineSnapshotSha256, string Reason,
        string DocumentSha256, string ApprovalAuthorityEvidenceReference,
        IReadOnlyList<PurchaseOrderChangeOrderLinePayload> Lines);
    private sealed record PurchaseOrderChangeOrderReviewPayload(int SchemaVersion,
        Guid ProposalEventId, bool Accepted, string ReviewReason, string ReviewerAuthorityEvidenceReference);
    private sealed record PurchaseOrderChangeOrderExecutedPayload(int SchemaVersion,
        Guid ProposalEventId, string ExecutedDocumentSha256, string SignedChangeOrderEvidenceReference,
        string SignatoryName, string SignatoryRole, string SignatoryAuthorityEvidenceReference,
        Guid? BudgetOverrideWorkflowId);
    private sealed record ContractAmendmentExecutedPayload(int SchemaVersion,
        Guid OriginalContractExecutionEventId, Guid ProposalEventId, int AmendmentNumber,
        string AmendmentReference, string DocumentSha256, string SignedAmendmentEvidenceReference,
        string SignatoryName, string SignatoryRole, string SignatoryAuthorityEvidenceReference,
        decimal RevisedContractValue, string Currency, DateOnly RevisedContractEndDate,
        string? PerformanceSecurityRevalidationEvidenceReference);
    private sealed record ContractDraftPayload(int SchemaVersion, Guid WinningBidId, Guid WinningVendorId,
        string ContractReference, int ContractVersion, string DocumentSha256, decimal ContractValue,
        string Currency, DateOnly ContractStartDate, DateOnly ContractEndDate, decimal RequiredSecurityAmount);
    private sealed record PerformanceSecurityPayload(int SchemaVersion, Guid ContractDraftEventId,
        string InstrumentType, string InstrumentReference, string IssuingInstitution, decimal SecuredAmount,
        string Currency, DateOnly ExpiryDate, string EvidenceReference,
        string VerificationMode, string IssuerVerificationStatus);
    private sealed record PerformanceSecurityIssuerVerificationPayload(int SchemaVersion,
        Guid ContractDraftEventId, Guid SecurityEvidenceEventId, string InstrumentReference,
        string IssuingInstitution, string VerificationChannel, string IssuerContact,
        string ConfirmationEvidenceReference, string VerificationMode, string IssuerVerificationStatus);
    private sealed record ContractExecutedPayload(int SchemaVersion, Guid ContractDraftEventId,
        string ContractReference, int ContractVersion, Guid WinningBidId, Guid WinningVendorId,
        string ExecutedDocumentSha256, string SignedContractEvidenceReference, string SignatoryName,
        string SignatoryRole, string SignatoryAuthorityEvidenceReference, Guid PerformanceSecurityEventId,
        decimal ContractValue, string Currency, DateOnly ContractStartDate, DateOnly ContractEndDate);

    private sealed record PaymentMilestoneProposalPayload(int SchemaVersion,
        Guid ContractBasisEventId, Guid AcceptedLinkProposalEventId,
        Guid PurchaseOrderId, Guid OriginalContractExecutionEventId,
        string MilestoneReference, string Description, decimal Amount, string Currency,
        DateOnly DueDate, decimal ContractValueCeiling, decimal PurchaseOrderValueCeiling);
    private sealed record PaymentMilestoneReviewPayload(int SchemaVersion, Guid ProposalEventId,
        bool Accepted, string ReviewReason, string ReviewerAuthorityEvidenceReference);
    private sealed record PaymentMilestoneCertifiedPayload(int SchemaVersion, Guid ProposalEventId,
        Guid ApInvoiceId, decimal InvoiceAmount, string CertificationEvidenceReference);


    private sealed record PrequalificationNoticePayload(int SchemaVersion, string NoticeReference,
        DateOnly GazettePublicationDate, DateOnly ApplicationDeadline, int MinimumWorkingDays,
        IReadOnlyList<ZimbabweProcurementCalendarVersion> CalendarVersions, string CriteriaReference,
        string NoticeEvidenceReference);
    private sealed record PrequalificationApplicationPayload(int SchemaVersion, Guid VendorId,
        string ApplicationReference, DateTime SubmittedAtUtc, string EvidenceReference);
    private sealed record PrequalificationDecisionPayload(int SchemaVersion, Guid ApplicationEventId,
        bool Accepted, string Reason, string AuthorityEvidenceReference);

    /// <summary>Records a source-backed prequalification notice and calculates the 15-working-day
    /// application window from the Gazette date using approved Zimbabwe holiday calendars.</summary>
    public Task<ProcurementLifecycleEvent> IssuePrequalificationNoticeAsync(
        Guid companyId, Guid tenderNoticeId, DateOnly gazettePublicationDate,
        string noticeReference, string criteriaReference, string noticeEvidenceReference,
        Guid actorId, string idempotencyKey, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty || tenderNoticeId == Guid.Empty || actorId == Guid.Empty ||
            string.IsNullOrWhiteSpace(noticeReference) || string.IsNullOrWhiteSpace(criteriaReference) ||
            string.IsNullOrWhiteSpace(noticeEvidenceReference) || string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("The tender, Gazette date, notice reference, prequalification criteria, notice evidence, actor and idempotency key are required.");

        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"tender-submission:{companyId:N}:{tenderNoticeId:N}", token);
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var tender = await _db.TenderNotices.FirstOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Id == tenderNoticeId, token)
                ?? throw new InvalidOperationException("Tender notice not found.");
            if (!await _db.Users.AnyAsync(x => x.CompanyId == companyId && x.Id == actorId && x.IsActive, token))
                throw new InvalidOperationException("The notice issuer must be an active user of the procuring company.");
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            var prior = events.FirstOrDefault(x => x.IdempotencyKey == idempotencyKey);
            if (prior != null)
            {
                var retryPayload = JsonSerializer.Deserialize<PrequalificationNoticePayload>(prior.PayloadJson, JsonOptions)
                    ?? throw new InvalidOperationException("The stored prequalification notice payload is invalid.");
                if (prior.EventType != "PrequalificationNoticeIssued" || prior.ActorId != actorId ||
                    retryPayload.NoticeReference != noticeReference.Trim() ||
                    retryPayload.GazettePublicationDate != gazettePublicationDate ||
                    retryPayload.CriteriaReference != criteriaReference.Trim() ||
                    retryPayload.NoticeEvidenceReference != noticeEvidenceReference.Trim())
                    throw new InvalidOperationException("The prequalification notice idempotency key conflicts with an existing event actor or payload.");
                return prior;
            }
            if (tender.Status != TenderStatus.Open)
                throw new InvalidOperationException("A prequalification notice can only be recorded before tender evaluation.");
            if (events.Any(x => x.EventType == "PrequalificationNoticeIssued"))
                throw new InvalidOperationException("A prequalification notice is already recorded for this tender; publish a formally corrected notice through a separately approved process.");
            if (gazettePublicationDate > DateOnly.FromDateTime(_utcNow().AddHours(2)))
                throw new InvalidOperationException("The Gazette publication date cannot be in the future.");
            var deadline = await _calendar.CalculatePrequalificationDeadlineAsync(companyId, gazettePublicationDate, token);
            var payload = new PrequalificationNoticePayload(1, noticeReference.Trim(),
                gazettePublicationDate, deadline.MinimumClosingDate, 15,
                deadline.CalendarVersions, criteriaReference.Trim(), noticeEvidenceReference.Trim());
            _audit.Record(companyId, actorId, "Procurement.PrequalificationNoticeIssued", "PublicSector",
                nameof(TenderNotice), tenderNoticeId, null, payload);
            return await AppendEventAsync(companyId, tenderNoticeId, "PrequalificationNoticeIssued",
                payload, actorId, idempotencyKey, token);
        }, ct);
    }

    /// <summary>Registers a bidder's evidenced prequalification application before the calculated
    /// 15-working-day deadline. An application is scoped to this tender and does not globally approve a vendor.</summary>
    public Task<ProcurementLifecycleEvent> SubmitPrequalificationApplicationAsync(
        Guid companyId, Guid tenderNoticeId, Guid vendorId, string applicationReference,
        DateTime submittedAtUtc, string evidenceReference, Guid actorId,
        string idempotencyKey, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty || tenderNoticeId == Guid.Empty || vendorId == Guid.Empty ||
            actorId == Guid.Empty || string.IsNullOrWhiteSpace(applicationReference) ||
            string.IsNullOrWhiteSpace(evidenceReference) || string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("The tender, vendor, application reference, submission evidence, actor and idempotency key are required.");
        var submittedAt = NormaliseUtc(submittedAtUtc);
        if (submittedAt > NormaliseUtc(_utcNow()).AddMinutes(5))
            throw new InvalidOperationException("A prequalification application cannot be recorded with a future submission time.");

        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"tender-submission:{companyId:N}:{tenderNoticeId:N}", token);
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var tender = await _db.TenderNotices.FirstOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Id == tenderNoticeId, token)
                ?? throw new InvalidOperationException("Tender notice not found.");
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            var noticeEvent = events.SingleOrDefault(x => x.EventType == "PrequalificationNoticeIssued")
                ?? throw new InvalidOperationException("A prequalification notice must be recorded before applications are accepted.");
            var notice = JsonSerializer.Deserialize<PrequalificationNoticePayload>(noticeEvent.PayloadJson, JsonOptions)
                ?? throw new InvalidOperationException("The prequalification notice event is invalid.");
            if (submittedAt < noticeEvent.EventAtUtc)
                throw new InvalidOperationException("A prequalification application cannot predate the recorded notice issue event.");
            if (DateOnly.FromDateTime(submittedAt.AddHours(2)) > notice.ApplicationDeadline)
                throw new InvalidOperationException("The prequalification application was received after the statutory 15-working-day deadline.");
            if (!await _db.Vendors.AnyAsync(x => x.CompanyId == companyId && x.Id == vendorId, token))
                throw new InvalidOperationException("The applicant vendor does not belong to the procuring company.");
            if (!await _db.Users.AnyAsync(x => x.CompanyId == companyId && x.Id == actorId && x.IsActive, token))
                throw new InvalidOperationException("The application recorder must be an active user of the procuring company.");

            var payload = new PrequalificationApplicationPayload(1, vendorId,
                applicationReference.Trim(), submittedAt, evidenceReference.Trim());
            var prior = events.FirstOrDefault(x => x.IdempotencyKey == idempotencyKey);
            if (prior != null)
            {
                if (prior.EventType != "PrequalificationApplicationSubmitted" || prior.ActorId != actorId ||
                    prior.PayloadJson != JsonSerializer.Serialize(payload, JsonOptions))
                    throw new InvalidOperationException("The application idempotency key conflicts with an existing event actor or payload.");
                return prior;
            }
            if (tender.Status != TenderStatus.Open)
                throw new InvalidOperationException("Prequalification applications are closed once tender evaluation begins.");
            if (events.Where(x => x.EventType == "PrequalificationApplicationSubmitted")
                .Select(x => JsonSerializer.Deserialize<PrequalificationApplicationPayload>(x.PayloadJson, JsonOptions))
                .Any(x => x?.VendorId == vendorId))
                throw new InvalidOperationException("This vendor has already submitted a prequalification application for the tender.");
            _audit.Record(companyId, actorId, "Procurement.PrequalificationApplicationSubmitted", "PublicSector",
                nameof(TenderNotice), tenderNoticeId, null, payload);
            return await AppendEventAsync(companyId, tenderNoticeId, "PrequalificationApplicationSubmitted",
                payload, actorId, idempotencyKey, token);
        }, ct);
    }

    /// <summary>Records an independently made, reasoned prequalification decision. The decision
    /// is tender-specific and never changes the vendor's global approval status.</summary>
    public Task<ProcurementLifecycleEvent> DeterminePrequalificationApplicationAsync(
        Guid companyId, Guid tenderNoticeId, Guid applicationEventId, bool accepted,
        string reason, string authorityEvidenceReference, Guid reviewerId,
        string idempotencyKey, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty || tenderNoticeId == Guid.Empty || applicationEventId == Guid.Empty ||
            reviewerId == Guid.Empty || string.IsNullOrWhiteSpace(reason) ||
            string.IsNullOrWhiteSpace(authorityEvidenceReference) || string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("The application, reasoned decision, authority evidence, reviewer and idempotency key are required.");

        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"tender-submission:{companyId:N}:{tenderNoticeId:N}", token);
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            var noticeEvent = events.SingleOrDefault(x => x.EventType == "PrequalificationNoticeIssued")
                ?? throw new InvalidOperationException("The prequalification notice was not found.");
            var notice = JsonSerializer.Deserialize<PrequalificationNoticePayload>(noticeEvent.PayloadJson, JsonOptions)
                ?? throw new InvalidOperationException("The prequalification notice event is invalid.");
            if (DateOnly.FromDateTime(_utcNow().AddHours(2)) <= notice.ApplicationDeadline)
                throw new InvalidOperationException("Prequalification decisions cannot be finalised before the statutory application period closes.");
            var application = events.SingleOrDefault(x =>
                x.Id == applicationEventId && x.EventType == "PrequalificationApplicationSubmitted")
                ?? throw new InvalidOperationException("The prequalification application was not found for this tender.");
            if (application.ActorId == reviewerId)
                throw new InvalidOperationException("The officer who recorded the application cannot decide its prequalification outcome.");
            if (!await _db.Users.AnyAsync(x => x.CompanyId == companyId && x.Id == reviewerId && x.IsActive, token))
                throw new InvalidOperationException("The decision-maker must be an active user of the procuring company.");

            var payload = new PrequalificationDecisionPayload(1, applicationEventId,
                accepted, reason.Trim(), authorityEvidenceReference.Trim());
            var prior = events.FirstOrDefault(x => x.IdempotencyKey == idempotencyKey);
            if (prior != null)
            {
                if (prior.EventType != "PrequalificationApplicationDetermined" || prior.ActorId != reviewerId ||
                    prior.PayloadJson != JsonSerializer.Serialize(payload, JsonOptions))
                    throw new InvalidOperationException("The prequalification decision idempotency key conflicts with an existing event actor or payload.");
                return prior;
            }
            var tender = await _db.TenderNotices.FirstOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Id == tenderNoticeId, token)
                ?? throw new InvalidOperationException("Tender notice not found.");
            if (tender.Status != TenderStatus.Open)
                throw new InvalidOperationException("Prequalification decisions are closed once tender evaluation begins.");
            if (events.Any(x => x.EventType == "PrequalificationApplicationDetermined" &&
                JsonSerializer.Deserialize<PrequalificationDecisionPayload>(x.PayloadJson, JsonOptions)?.ApplicationEventId == applicationEventId))
                throw new InvalidOperationException("A prequalification decision already exists; corrections require a separately authorised review event.");
            _audit.Record(companyId, reviewerId, "Procurement.PrequalificationApplicationDetermined", "PublicSector",
                nameof(TenderNotice), tenderNoticeId, null, payload);
            return await AppendEventAsync(companyId, tenderNoticeId, "PrequalificationApplicationDetermined",
                payload, reviewerId, idempotencyKey, token);
        }, ct);
    }

    public async Task<ProcurementPrequalificationRegister> GetPrequalificationRegisterAsync(
        Guid companyId, Guid tenderNoticeId, CancellationToken ct = default)
    {
        var events = await GetEventsAsync(companyId, tenderNoticeId, ct);
        var noticeEvent = events.SingleOrDefault(x => x.EventType == "PrequalificationNoticeIssued")
            ?? throw new InvalidOperationException("No prequalification notice has been recorded for this tender.");
        var notice = JsonSerializer.Deserialize<PrequalificationNoticePayload>(noticeEvent.PayloadJson, JsonOptions)
            ?? throw new InvalidOperationException("The prequalification notice event is invalid.");
        var applications = new List<ProcurementPrequalificationApplication>();
        foreach (var applicationEvent in events.Where(x => x.EventType == "PrequalificationApplicationSubmitted"))
        {
            var application = JsonSerializer.Deserialize<PrequalificationApplicationPayload>(applicationEvent.PayloadJson, JsonOptions)
                ?? throw new InvalidOperationException("A prequalification application event is invalid.");
            var decisionEvent = events.SingleOrDefault(x => x.EventType == "PrequalificationApplicationDetermined" &&
                JsonSerializer.Deserialize<PrequalificationDecisionPayload>(x.PayloadJson, JsonOptions)?.ApplicationEventId == applicationEvent.Id);
            var decision = decisionEvent == null ? null :
                JsonSerializer.Deserialize<PrequalificationDecisionPayload>(decisionEvent.PayloadJson, JsonOptions);
            var vendorName = await _db.Vendors.Where(x => x.CompanyId == companyId && x.Id == application.VendorId)
                .Select(x => x.Name).SingleOrDefaultAsync(ct) ?? "[vendor record unavailable]";
            applications.Add(new ProcurementPrequalificationApplication(applicationEvent.Id,
                application.VendorId, vendorName, application.ApplicationReference, application.SubmittedAtUtc,
                application.EvidenceReference, decision == null ? "PendingReview" : decision.Accepted ? "Prequalified" : "NotPrequalified",
                applicationEvent.ActorId, decisionEvent?.ActorId, decision?.Reason));
        }
        return new ProcurementPrequalificationRegister(noticeEvent.Id, notice.NoticeReference,
            notice.GazettePublicationDate, notice.ApplicationDeadline, notice.MinimumWorkingDays,
            notice.CalendarVersions, applications.OrderBy(x => x.SubmittedAtUtc).ToList());
    }

    /// <summary>
    /// Creates a contract-backed payment milestone. The total schedule is capped at the lower
    /// of the latest executed contract value and the approved linked PO value. Pending proposals
    /// reserve capacity; rejected proposals do not.
    /// </summary>
    public Task<ProcurementLifecycleEvent> ProposePaymentMilestoneAsync(
        Guid companyId, Guid tenderNoticeId, Guid contractBasisEventId,
        Guid acceptedLinkProposalEventId, string milestoneReference, string description,
        decimal amount, string currency, DateOnly dueDate, Guid actorId,
        string idempotencyKey, CancellationToken ct = default)
    {
        var normalisedCurrency = (currency ?? string.Empty).Trim().ToUpperInvariant();
        if (companyId == Guid.Empty || tenderNoticeId == Guid.Empty ||
            contractBasisEventId == Guid.Empty || acceptedLinkProposalEventId == Guid.Empty ||
            actorId == Guid.Empty || string.IsNullOrWhiteSpace(milestoneReference) ||
            string.IsNullOrWhiteSpace(description) || amount <= 0m ||
            normalisedCurrency.Length != 3 || normalisedCurrency.Any(x => x < 'A' || x > 'Z') ||
            dueDate == default || string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("A company, tender, executed contract or latest amendment, accepted PO link, milestone reference, description, positive amount, ISO currency, due date, actor and idempotency key are required.");

        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            var priorCommand = events.SingleOrDefault(x => x.IdempotencyKey == idempotencyKey);
            if (priorCommand != null)
            {
                if (priorCommand.EventType != "ProcurementPaymentMilestoneProposed" || priorCommand.ActorId != actorId)
                    throw new InvalidOperationException("The idempotency key has already been used by another actor or procurement event.");
                var prior = JsonSerializer.Deserialize<PaymentMilestoneProposalPayload>(priorCommand.PayloadJson, JsonOptions)
                    ?? throw new InvalidOperationException("The stored payment milestone proposal is invalid.");
                if (prior.ContractBasisEventId != contractBasisEventId ||
                    prior.AcceptedLinkProposalEventId != acceptedLinkProposalEventId ||
                    prior.MilestoneReference != milestoneReference.Trim() ||
                    prior.Description != description.Trim() || prior.Amount != amount ||
                    prior.Currency != normalisedCurrency || prior.DueDate != dueDate)
                    throw new InvalidOperationException("The idempotency key was already used with a different payment milestone payload.");
                return priorCommand;
            }

            var contractBasisEvent = events.SingleOrDefault(x =>
                x.Id == contractBasisEventId &&
                x.EventType is "ProcurementContractExecuted" or "ProcurementContractAmendmentExecuted")
                ?? throw new InvalidOperationException("The executed contract or latest executed amendment was not found for this tender.");

            Guid originalContractExecutionEventId;
            decimal contractValueCeiling;
            string contractCurrency;
            DateOnly contractStartDate;
            DateOnly contractEndDate;
            ContractExecutedPayload originalContract;
            var excludedActors = new HashSet<Guid>();

            if (contractBasisEvent.EventType == "ProcurementContractAmendmentExecuted")
            {
                var amendment = JsonSerializer.Deserialize<ContractAmendmentExecutedPayload>(
                    contractBasisEvent.PayloadJson, JsonOptions)
                    ?? throw new InvalidOperationException("The executed contract amendment snapshot is invalid.");
                var latestAmendment = events.Where(x => x.EventType == "ProcurementContractAmendmentExecuted")
                    .Select(x => (Event: x, Payload: JsonSerializer.Deserialize<ContractAmendmentExecutedPayload>(x.PayloadJson, JsonOptions)))
                    .Where(x => x.Payload?.OriginalContractExecutionEventId == amendment.OriginalContractExecutionEventId)
                    .OrderBy(x => x.Payload!.AmendmentNumber).LastOrDefault();
                if (latestAmendment.Event?.Id != contractBasisEvent.Id)
                    throw new InvalidOperationException("Payment milestones must reference the latest executed contract amendment.");

                var amendmentReview = events.SingleOrDefault(x =>
                    x.EventType == "ProcurementContractAmendmentReviewed" &&
                    JsonSerializer.Deserialize<ContractAmendmentReviewPayload>(x.PayloadJson, JsonOptions)?.ProposalEventId == amendment.ProposalEventId)
                    ?? throw new InvalidOperationException("The contract amendment must have an independent review.");
                if (JsonSerializer.Deserialize<ContractAmendmentReviewPayload>(amendmentReview.PayloadJson, JsonOptions)?.Accepted != true)
                    throw new InvalidOperationException("A rejected contract amendment cannot support payment milestones.");
                var amendmentProposal = events.SingleOrDefault(x =>
                    x.Id == amendment.ProposalEventId && x.EventType == "ProcurementContractAmendmentProposed")
                    ?? throw new InvalidOperationException("The contract amendment proposal event is missing.");
                var originalContractEvent = events.SingleOrDefault(x =>
                    x.Id == amendment.OriginalContractExecutionEventId && x.EventType == "ProcurementContractExecuted")
                    ?? throw new InvalidOperationException("The original executed contract event is missing.");
                originalContract = JsonSerializer.Deserialize<ContractExecutedPayload>(originalContractEvent.PayloadJson, JsonOptions)
                    ?? throw new InvalidOperationException("The original contract snapshot is invalid.");

                originalContractExecutionEventId = amendment.OriginalContractExecutionEventId;
                contractValueCeiling = amendment.RevisedContractValue;
                contractCurrency = amendment.Currency;
                contractStartDate = originalContract.ContractStartDate;
                contractEndDate = amendment.RevisedContractEndDate;
                excludedActors.Add(contractBasisEvent.ActorId);
                excludedActors.Add(amendmentReview.ActorId);
                excludedActors.Add(amendmentProposal.ActorId);
                excludedActors.Add(originalContractEvent.ActorId);
            }
            else
            {
                originalContract = JsonSerializer.Deserialize<ContractExecutedPayload>(contractBasisEvent.PayloadJson, JsonOptions)
                    ?? throw new InvalidOperationException("The executed contract snapshot is invalid.");
                originalContractExecutionEventId = contractBasisEvent.Id;
                contractValueCeiling = originalContract.ContractValue;
                contractCurrency = originalContract.Currency;
                contractStartDate = originalContract.ContractStartDate;
                contractEndDate = originalContract.ContractEndDate;
                if (events.Any(x => x.EventType == "ProcurementContractAmendmentExecuted" &&
                    JsonSerializer.Deserialize<ContractAmendmentExecutedPayload>(x.PayloadJson, JsonOptions)?.OriginalContractExecutionEventId == originalContractExecutionEventId))
                    throw new InvalidOperationException("A later executed amendment exists; use the latest contract terms for payment milestones.");
                excludedActors.Add(contractBasisEvent.ActorId);
            }

            var contractDraftEvent = events.Single(x => x.Id == originalContract.ContractDraftEventId);
            var performanceSecurityEvent = events.Single(x => x.Id == originalContract.PerformanceSecurityEventId);
            excludedActors.Add(contractDraftEvent.ActorId);
            excludedActors.Add(performanceSecurityEvent.ActorId);
            if (excludedActors.Contains(actorId))
                throw new InvalidOperationException("The milestone preparer must be independent of the contract draft, performance-security, contract execution and amendment actors.");
            if (dueDate < contractStartDate || dueDate > contractEndDate)
                throw new InvalidOperationException("The payment milestone due date must fall within the latest executed contract term.");

            var linkEvent = events.SingleOrDefault(x =>
                x.Id == acceptedLinkProposalEventId && x.EventType == "ProcurementContractPurchaseOrderLinkProposed")
                ?? throw new InvalidOperationException("The accepted contract-to-PO link was not found.");
            var link = JsonSerializer.Deserialize<ContractPurchaseOrderLinkProposalPayload>(linkEvent.PayloadJson, JsonOptions)
                ?? throw new InvalidOperationException("The contract-to-PO link snapshot is invalid.");
            var linkReview = events.SingleOrDefault(x =>
                x.EventType == "ProcurementContractPurchaseOrderLinkReviewed" &&
                JsonSerializer.Deserialize<ContractPurchaseOrderLinkReviewPayload>(x.PayloadJson, JsonOptions)?.ProposalEventId == acceptedLinkProposalEventId)
                ?? throw new InvalidOperationException("The contract-to-PO link has no independent review.");
            if (JsonSerializer.Deserialize<ContractPurchaseOrderLinkReviewPayload>(linkReview.PayloadJson, JsonOptions)?.Accepted != true ||
                link.ContractExecutionEventId != originalContractExecutionEventId ||
                link.WinningVendorId != originalContract.WinningVendorId)
                throw new InvalidOperationException("An independently accepted contract-to-PO link for this executed contract is required.");
            var acceptedAllocationCandidates = events
                .Where(x => x.EventType == "ProcurementContractPurchaseOrderLinkProposed")
                .Select(x => (Event: x, Payload: JsonSerializer.Deserialize<ContractPurchaseOrderLinkProposalPayload>(x.PayloadJson, JsonOptions)))
                .Where(x => x.Payload?.ContractExecutionEventId == originalContractExecutionEventId)
                .Select(x => (x.Event, x.Payload, Review: events.FirstOrDefault(r =>
                    r.EventType == "ProcurementContractPurchaseOrderLinkReviewed" &&
                    JsonSerializer.Deserialize<ContractPurchaseOrderLinkReviewPayload>(r.PayloadJson, JsonOptions)?.ProposalEventId == x.Event.Id)))
                .Where(x => x.Review != null &&
                    JsonSerializer.Deserialize<ContractPurchaseOrderLinkReviewPayload>(x.Review.PayloadJson, JsonOptions)?.Accepted == true)
                .GroupBy(x => x.Payload!.PurchaseOrderId)
                .Select(group => group.OrderBy(x => x.Event.Sequence).Last())
                .ToList();
            var allocationPurchaseOrderIds = acceptedAllocationCandidates
                .Select(x => x.Payload!.PurchaseOrderId).Distinct().ToArray();
            var currentAllocationTotals = await _db.PurchaseOrders.AsNoTracking()
                .Where(x => x.CompanyId == companyId && allocationPurchaseOrderIds.Contains(x.Id))
                .Select(x => new { x.Id, x.Total }).ToListAsync(token);
            if (acceptedAllocationCandidates.Count == 0 ||
                currentAllocationTotals.Count != allocationPurchaseOrderIds.Length ||
                currentAllocationTotals.Sum(x => x.Total) > contractValueCeiling)
                throw new InvalidOperationException("Payment milestones require at least one independently accepted PO allocation, and the current allocated PO totals must not exceed the latest executed contract value.");
            var currentAcceptedLink = acceptedAllocationCandidates.SingleOrDefault(x =>
                x.Payload!.PurchaseOrderId == link.PurchaseOrderId);
            if (currentAcceptedLink.Event == null || currentAcceptedLink.Event.Id != linkEvent.Id)
                throw new InvalidOperationException("The payment milestone must reference the latest accepted contract allocation for its purchase order.");
            if (actorId == linkEvent.ActorId || actorId == linkReview.ActorId)
                throw new InvalidOperationException("The milestone preparer must be independent of the contract-to-PO link preparer and reviewer.");
            excludedActors.Add(linkEvent.ActorId);
            excludedActors.Add(linkReview.ActorId);

            await _db.AcquireTransactionLockAsync($"public-sector-po-commitment:{companyId:N}:{link.PurchaseOrderId:N}", token);
            var po = await _db.PurchaseOrders.FirstOrDefaultAsync(x =>
                x.Id == link.PurchaseOrderId && x.CompanyId == companyId, token)
                ?? throw new InvalidOperationException("The linked purchase order was not found in this company.");
            await _db.AcquireTransactionLockAsync($"public-sector-commitment:{companyId:N}:{link.CommitmentId:N}", token);
            var commitment = await _db.Commitments.FirstOrDefaultAsync(x =>
                x.Id == link.CommitmentId && x.CompanyId == companyId, token)
                ?? throw new InvalidOperationException("The linked PO commitment was not found in this company.");
            var company = await _db.Companies.FirstOrDefaultAsync(x => x.Id == companyId, token)
                ?? throw new InvalidOperationException("Company not found.");
            if (po.Status is not (PurchaseOrderStatus.Approved or PurchaseOrderStatus.Partial or PurchaseOrderStatus.Fulfilled) ||
                po.VendorId != originalContract.WinningVendorId ||
                link.FundCentreId != po.FundCentreId || link.CommitmentId != commitment.Id ||
                !string.Equals(link.PurchaseOrderCurrency, po.Currency, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(link.ContractCurrency, contractCurrency, StringComparison.OrdinalIgnoreCase) ||
                commitment.PurchaseOrderId != po.Id || commitment.FundCentreId != po.FundCentreId ||
                commitment.Amount != po.Total || commitment.Status != CommitmentStatus.Active ||
                commitment.RealisedAmount < 0m || commitment.RealisedAmount >= commitment.Amount ||
                !string.Equals(po.Currency, company.FunctionalCurrency, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(po.Currency, normalisedCurrency, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(contractCurrency, normalisedCurrency, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The approved PO, vendor, currency and active budget commitment must reconcile to the executed contract before a payment milestone can be proposed.");

            var scheduleCeiling = Math.Min(contractValueCeiling, po.Total);
            var existingProposals = events.Where(x => x.EventType == "ProcurementPaymentMilestoneProposed")
                .Select(x => (Event: x, Payload: JsonSerializer.Deserialize<PaymentMilestoneProposalPayload>(x.PayloadJson, JsonOptions)))
                .Where(x => x.Payload != null).ToList();
            if (existingProposals.Any(x => string.Equals(x.Payload!.MilestoneReference, milestoneReference.Trim(), StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("A payment milestone with this reference already exists for the contract.");
            var rejectedProposalIds = events.Where(x => x.EventType == "ProcurementPaymentMilestoneReviewed")
                .Select(x => JsonSerializer.Deserialize<PaymentMilestoneReviewPayload>(x.PayloadJson, JsonOptions))
                .Where(x => x != null && !x.Accepted).Select(x => x!.ProposalEventId).ToHashSet();
            var reservedAmount = existingProposals.Where(x => !rejectedProposalIds.Contains(x.Event.Id) &&
                x.Payload!.PurchaseOrderId == po.Id)
                .Sum(x => x.Payload!.Amount);
            if (reservedAmount + amount > scheduleCeiling)
                throw new InvalidOperationException($"The proposed milestone exceeds the remaining contract/PO schedule capacity of {scheduleCeiling - reservedAmount:0.00} {normalisedCurrency}.");

            var payload = new PaymentMilestoneProposalPayload(1, contractBasisEventId,
                acceptedLinkProposalEventId, po.Id, originalContractExecutionEventId,
                milestoneReference.Trim(), description.Trim(), amount, normalisedCurrency, dueDate,
                contractValueCeiling, po.Total);
            var created = await AppendEventAsync(companyId, tenderNoticeId,
                "ProcurementPaymentMilestoneProposed", payload, actorId, idempotencyKey, token);
            _audit.Record(companyId, actorId, "Procurement.PaymentMilestoneProposed", "PublicSector",
                nameof(TenderNotice), tenderNoticeId, null,
                new { created.Id, payload.MilestoneReference, payload.Amount, payload.Currency, payload.PurchaseOrderId });
            return created;
        }, ct);
    }

    /// <summary>Independent review of a proposed contract payment milestone.</summary>
    public Task<ProcurementLifecycleEvent> ReviewPaymentMilestoneAsync(
        Guid companyId, Guid tenderNoticeId, Guid proposalEventId, bool accepted,
        string reviewReason, string reviewerAuthorityEvidenceReference, Guid reviewerId,
        string idempotencyKey, CancellationToken ct = default)
    {
        if (proposalEventId == Guid.Empty || reviewerId == Guid.Empty ||
            string.IsNullOrWhiteSpace(reviewReason) || string.IsNullOrWhiteSpace(reviewerAuthorityEvidenceReference) ||
            string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("The milestone proposal, independent reviewer, reason, authority evidence and idempotency key are required.");
        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            var proposal = events.SingleOrDefault(x => x.Id == proposalEventId &&
                x.EventType == "ProcurementPaymentMilestoneProposed")
                ?? throw new InvalidOperationException("Payment milestone proposal not found.");
            var payload = JsonSerializer.Deserialize<PaymentMilestoneProposalPayload>(proposal.PayloadJson, JsonOptions)
                ?? throw new InvalidOperationException("The payment milestone proposal is invalid.");
            var prior = events.SingleOrDefault(x => x.IdempotencyKey == idempotencyKey);
            var reviewPayload = new PaymentMilestoneReviewPayload(1, proposalEventId, accepted,
                reviewReason.Trim(), reviewerAuthorityEvidenceReference.Trim());
            if (prior != null)
            {
                if (prior.EventType != "ProcurementPaymentMilestoneReviewed" || prior.ActorId != reviewerId ||
                    prior.PayloadJson != JsonSerializer.Serialize(reviewPayload, JsonOptions))
                    throw new InvalidOperationException("The idempotency key conflicts with an existing procurement event.");
                return prior;
            }
            if (events.Any(x => x.EventType == "ProcurementPaymentMilestoneReviewed" &&
                JsonSerializer.Deserialize<PaymentMilestoneReviewPayload>(x.PayloadJson, JsonOptions)?.ProposalEventId == proposalEventId))
                throw new InvalidOperationException("This payment milestone proposal has already been reviewed.");
            if (reviewerId == proposal.ActorId)
                throw new InvalidOperationException("The milestone preparer cannot review their own payment milestone.");
            var contractBasisEvent = events.Single(x => x.Id == payload.ContractBasisEventId);
            var link = events.Single(x => x.Id == payload.AcceptedLinkProposalEventId);
            var linkReview = events.Single(x => x.EventType == "ProcurementContractPurchaseOrderLinkReviewed" &&
                JsonSerializer.Deserialize<ContractPurchaseOrderLinkReviewPayload>(x.PayloadJson, JsonOptions)?.ProposalEventId == link.Id);
            if (reviewerId == contractBasisEvent.ActorId || reviewerId == link.ActorId ||
                reviewerId == linkReview.ActorId)
                throw new InvalidOperationException("The milestone reviewer must be independent of the executed contract and contract-to-PO linkage actors.");
            if (contractBasisEvent.EventType == "ProcurementContractAmendmentExecuted")
            {
                var amendment = JsonSerializer.Deserialize<ContractAmendmentExecutedPayload>(contractBasisEvent.PayloadJson, JsonOptions)
                    ?? throw new InvalidOperationException("The executed amendment snapshot is invalid.");
                var amendmentReview = events.Single(x => x.EventType == "ProcurementContractAmendmentReviewed" &&
                    JsonSerializer.Deserialize<ContractAmendmentReviewPayload>(x.PayloadJson, JsonOptions)?.ProposalEventId == amendment.ProposalEventId);
                var amendmentProposal = events.Single(x => x.Id == amendment.ProposalEventId);
                var originalContract = events.Single(x => x.Id == amendment.OriginalContractExecutionEventId);
                if (reviewerId == amendmentReview.ActorId || reviewerId == amendmentProposal.ActorId ||
                    reviewerId == originalContract.ActorId)
                    throw new InvalidOperationException("The milestone reviewer must be independent of the original contract and amendment preparer, reviewer and executor.");
            }
            else if (events.Any(x => x.EventType == "ProcurementContractAmendmentExecuted" &&
                JsonSerializer.Deserialize<ContractAmendmentExecutedPayload>(x.PayloadJson, JsonOptions)?.OriginalContractExecutionEventId == contractBasisEvent.Id))
                throw new InvalidOperationException("A later executed amendment exists; review must use a milestone proposal based on the latest contract terms.");
            ContractExecutedPayload originalContractForReview;
            if (contractBasisEvent.EventType == "ProcurementContractAmendmentExecuted")
            {
                var amendmentForReview = JsonSerializer.Deserialize<ContractAmendmentExecutedPayload>(
                    contractBasisEvent.PayloadJson, JsonOptions)
                    ?? throw new InvalidOperationException("The executed amendment snapshot is invalid.");
                var originalExecutionForReview = events.Single(x => x.Id == amendmentForReview.OriginalContractExecutionEventId);
                originalContractForReview = JsonSerializer.Deserialize<ContractExecutedPayload>(
                    originalExecutionForReview.PayloadJson, JsonOptions)
                    ?? throw new InvalidOperationException("The original contract snapshot is invalid.");
            }
            else
            {
                originalContractForReview = JsonSerializer.Deserialize<ContractExecutedPayload>(
                    contractBasisEvent.PayloadJson, JsonOptions)
                    ?? throw new InvalidOperationException("The executed contract snapshot is invalid.");
            }
            var draftEventForReview = events.Single(x => x.Id == originalContractForReview.ContractDraftEventId);
            var securityEventForReview = events.Single(x => x.Id == originalContractForReview.PerformanceSecurityEventId);
            if (reviewerId == draftEventForReview.ActorId || reviewerId == securityEventForReview.ActorId)
                throw new InvalidOperationException("The milestone reviewer must be independent of the contract draft preparer and performance-security verifier.");

            var review = await AppendEventAsync(companyId, tenderNoticeId,
                "ProcurementPaymentMilestoneReviewed", reviewPayload, reviewerId, idempotencyKey, token);
            _audit.Record(companyId, reviewerId, "Procurement.PaymentMilestoneReviewed", "PublicSector",
                nameof(TenderNotice), tenderNoticeId, null,
                new { proposalEventId, accepted, reviewReason = reviewReason.Trim() });
            return review;
        }, ct);
    }

    /// <summary>
    /// Certifies one posted AP invoice against an accepted milestone. It requires successful
    /// AP three-way matching and independent goods-receipt acceptance for every invoiced item.
    /// Certification is evidence only; it does not release cash or create a GL posting.
    /// </summary>
    public Task<ProcurementLifecycleEvent> CertifyPaymentMilestoneAsync(
        Guid companyId, Guid tenderNoticeId, Guid proposalEventId, Guid apInvoiceId,
        string certificationEvidenceReference, Guid certifierId, string idempotencyKey,
        CancellationToken ct = default)
    {
        if (proposalEventId == Guid.Empty || apInvoiceId == Guid.Empty || certifierId == Guid.Empty ||
            string.IsNullOrWhiteSpace(certificationEvidenceReference) || string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("The milestone, posted AP invoice, independent certifier, certification evidence and idempotency key are required.");
        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            // Invoice certification is company-wide, not tender-scoped: two tenders must not
            // be able to certify the same posted AP invoice concurrently.
            await _db.AcquireTransactionLockAsync($"procurement-ap-invoice-certification:{companyId:N}:{apInvoiceId:N}", token);
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            var proposal = events.SingleOrDefault(x => x.Id == proposalEventId &&
                x.EventType == "ProcurementPaymentMilestoneProposed")
                ?? throw new InvalidOperationException("Payment milestone proposal not found.");
            var payload = JsonSerializer.Deserialize<PaymentMilestoneProposalPayload>(proposal.PayloadJson, JsonOptions)
                ?? throw new InvalidOperationException("The payment milestone proposal is invalid.");
            var reviewEvent = events.SingleOrDefault(x => x.EventType == "ProcurementPaymentMilestoneReviewed" &&
                JsonSerializer.Deserialize<PaymentMilestoneReviewPayload>(x.PayloadJson, JsonOptions)?.ProposalEventId == proposalEventId)
                ?? throw new InvalidOperationException("The payment milestone has not been independently reviewed.");
            var review = JsonSerializer.Deserialize<PaymentMilestoneReviewPayload>(reviewEvent.PayloadJson, JsonOptions)!;
            if (!review.Accepted)
                throw new InvalidOperationException("A rejected payment milestone cannot be certified.");
            if (certifierId == proposal.ActorId || certifierId == reviewEvent.ActorId)
                throw new InvalidOperationException("The milestone preparer or reviewer cannot certify its payment claim.");

            var invoice = await _db.ApInvoices.Include(x => x.Lines).FirstOrDefaultAsync(x =>
                x.Id == apInvoiceId && x.CompanyId == companyId, token)
                ?? throw new InvalidOperationException("AP invoice not found in this company.");
            if (invoice.Status != InvoiceStatus.Posted || invoice.PurchaseOrderId != payload.PurchaseOrderId ||
                !string.Equals(invoice.Currency, payload.Currency, StringComparison.OrdinalIgnoreCase) ||
                invoice.Total <= 0m || invoice.Total > payload.Amount ||
                invoice.MatchStatus is not ("Matched" or "WithinTolerance"))
                throw new InvalidOperationException("The AP invoice must be posted, matched to the milestone PO, in the contract currency, within the milestone value and have a successful three-way match.");
            if (invoice.CreatedBy == certifierId)
                throw new InvalidOperationException("The AP invoice preparer cannot certify its payment milestone claim.");

            var po = await _db.PurchaseOrders.FirstOrDefaultAsync(x =>
                x.Id == payload.PurchaseOrderId && x.CompanyId == companyId, token)
                ?? throw new InvalidOperationException("The milestone purchase order was not found in this company.");
            if (po.Status is not (PurchaseOrderStatus.Approved or PurchaseOrderStatus.Partial or PurchaseOrderStatus.Fulfilled))
                throw new InvalidOperationException("The purchase order is not in a payable fulfilment state.");
            if (invoice.Lines.Count == 0 || invoice.Lines.Any(x => !x.InventoryItemId.HasValue || x.Quantity <= 0m))
                throw new InvalidOperationException("Every milestone invoice line must identify an inventory item and a positive quantity.");

            var accepted = await (from receiptLine in _db.GoodsReceiptLines
                join receipt in _db.GoodsReceipts on receiptLine.GoodsReceiptId equals receipt.Id
                join movement in _db.InventoryMovements on receiptLine.InventoryMovementId equals (Guid?)movement.Id
                join journal in _db.JournalEntries on movement.JournalEntryId equals (Guid?)journal.Id
                join acceptance in _db.PublicSectorGoodsReceiptAcceptances on receiptLine.Id equals acceptance.GoodsReceiptLineId
                where receipt.CompanyId == companyId && receipt.PurchaseOrderId == po.Id &&
                    acceptance.CompanyId == companyId &&
                    movement.CompanyId == companyId && movement.InventoryItemId == receiptLine.InventoryItemId &&
                    movement.WarehouseId == receipt.WarehouseId && movement.MovementType == MovementType.GRN &&
                    movement.Reference == receipt.GrnNo && movement.MovementDate.Date == receipt.ReceiptDate.Date &&
                    movement.Quantity == receiptLine.QuantityReceived && movement.UnitCost == receiptLine.UnitCost &&
                    journal.CompanyId == companyId && journal.Source == JournalSource.Procurement &&
                    journal.Reference == receipt.GrnNo && journal.EntryDate.Date == receipt.ReceiptDate.Date &&
                    journal.Status == JournalStatus.Posted
                select new { receiptLine.PurchaseOrderLineId, receiptLine.InventoryItemId, acceptance.AcceptedQuantity }).ToListAsync(token);
            var acceptedByPoLine = accepted.GroupBy(x => x.PurchaseOrderLineId)
                .ToDictionary(x => x.Key, x => x.Sum(v => v.AcceptedQuantity));
            var poLines = await _db.PurchaseOrderLines.Where(x => x.PurchaseOrderId == po.Id).ToListAsync(token);
            Guid? ResolvePoLine(ApInvoiceLine line)
            {
                if (!line.InventoryItemId.HasValue) return null;
                if (line.PurchaseOrderLineId.HasValue)
                    return poLines.Any(x => x.Id == line.PurchaseOrderLineId.Value &&
                        x.InventoryItemId == line.InventoryItemId.Value)
                        ? line.PurchaseOrderLineId.Value : null;
                var candidates = poLines.Where(x => x.InventoryItemId == line.InventoryItemId.Value).ToList();
                return candidates.Count == 1 ? candidates[0].Id : null;
            }
            foreach (var line in invoice.Lines)
            {
                var poLineId = ResolvePoLine(line);
                if (!poLineId.HasValue || !acceptedByPoLine.ContainsKey(poLineId.Value))
                    throw new InvalidOperationException($"No independently accepted goods receipt exists for exact invoice PO line {line.PurchaseOrderLineId?.ToString() ?? line.InventoryItemId?.ToString() ?? "unknown"}.");
            }
            var postedInvoices = await _db.ApInvoices.Include(x => x.Lines).Where(x =>
                x.CompanyId == companyId && x.PurchaseOrderId == po.Id &&
                x.Status == InvoiceStatus.Posted).ToListAsync(token);
            var postedLineAttributions = postedInvoices.SelectMany(x => x.Lines)
                .Select(line => (Line: line, PoLineId: ResolvePoLine(line))).ToList();
            var unattributedLine = postedLineAttributions.FirstOrDefault(x => !x.PoLineId.HasValue);
            if (unattributedLine.Line != null)
                throw new InvalidOperationException($"Posted invoice line {unattributedLine.Line.Id} has no unambiguous exact purchase-order-line attribution.");
            foreach (var lineGroup in postedLineAttributions.GroupBy(x => x.PoLineId!.Value))
            {
                var invoicedQuantity = lineGroup.Sum(x => x.Line.Quantity);
                var acceptedQuantity = acceptedByPoLine.GetValueOrDefault(lineGroup.Key);
                if (invoicedQuantity > acceptedQuantity)
                    throw new InvalidOperationException($"Posted invoice quantity {invoicedQuantity:0.####} exceeds independently accepted quantity {acceptedQuantity:0.####} on PO line {lineGroup.Key}.");
            }
            if (certifierId == invoice.CreatedBy)
                throw new InvalidOperationException("The AP invoice preparer cannot certify its payment milestone claim.");

            var certPayload = new PaymentMilestoneCertifiedPayload(1, proposalEventId, apInvoiceId,
                invoice.Total, certificationEvidenceReference.Trim());
            var prior = events.SingleOrDefault(x => x.IdempotencyKey == idempotencyKey);
            if (prior != null)
            {
                if (prior.EventType != "ProcurementPaymentMilestoneCertified" || prior.ActorId != certifierId ||
                    prior.PayloadJson != JsonSerializer.Serialize(certPayload, JsonOptions))
                    throw new InvalidOperationException("The idempotency key conflicts with an existing procurement event.");
                return prior;
            }
            var certifiedAmountToDate = events.Where(x => x.EventType == "ProcurementPaymentMilestoneCertified")
                .Select(x => JsonSerializer.Deserialize<PaymentMilestoneCertifiedPayload>(x.PayloadJson, JsonOptions))
                .Where(x => x?.ProposalEventId == proposalEventId).Sum(x => x!.InvoiceAmount);
            if (certifiedAmountToDate + invoice.Total > payload.Amount)
                throw new InvalidOperationException($"The AP invoice would exceed the remaining milestone claim capacity of {payload.Amount - certifiedAmountToDate:0.00} {payload.Currency}.");
            var priorCertificationPayloads = await _db.ProcurementLifecycleEvents
                .Where(x => x.CompanyId == companyId && x.EventType == "ProcurementPaymentMilestoneCertified")
                .Select(x => x.PayloadJson).ToListAsync(token);
            if (priorCertificationPayloads.Any(json =>
                JsonSerializer.Deserialize<PaymentMilestoneCertifiedPayload>(json, JsonOptions)?.ApInvoiceId == apInvoiceId))
                throw new InvalidOperationException("This AP invoice has already been certified against a procurement payment milestone anywhere in this company.");

            var certified = await AppendEventAsync(companyId, tenderNoticeId,
                "ProcurementPaymentMilestoneCertified", certPayload, certifierId, idempotencyKey, token);
            _audit.Record(companyId, certifierId, "Procurement.PaymentMilestoneCertified", "PublicSector",
                nameof(ApInvoice), invoice.Id, null,
                new { proposalEventId, invoice.Id, invoice.Total, invoice.Currency, certificationEvidenceReference });
            return certified;
        }, ct);
    }

    public async Task<IReadOnlyList<ProcurementPaymentMilestone>> GetPaymentMilestonesAsync(
        Guid companyId, Guid tenderNoticeId, CancellationToken ct = default)
    {
        var events = await GetEventsAsync(companyId, tenderNoticeId, ct);
        var proposals = events.Where(x => x.EventType == "ProcurementPaymentMilestoneProposed").ToList();
        var result = new List<ProcurementPaymentMilestone>();
        foreach (var proposal in proposals)
        {
            var payload = JsonSerializer.Deserialize<PaymentMilestoneProposalPayload>(proposal.PayloadJson, JsonOptions)
                ?? throw new InvalidOperationException("A payment milestone proposal payload is invalid.");
            var reviewEvent = events.SingleOrDefault(x => x.EventType == "ProcurementPaymentMilestoneReviewed" &&
                JsonSerializer.Deserialize<PaymentMilestoneReviewPayload>(x.PayloadJson, JsonOptions)?.ProposalEventId == proposal.Id);
            var review = reviewEvent == null ? null :
                JsonSerializer.Deserialize<PaymentMilestoneReviewPayload>(reviewEvent.PayloadJson, JsonOptions);
            var certifications = events.Where(x => x.EventType == "ProcurementPaymentMilestoneCertified")
                .Select(x => (Event: x, Payload: JsonSerializer.Deserialize<PaymentMilestoneCertifiedPayload>(x.PayloadJson, JsonOptions)))
                .Where(x => x.Payload?.ProposalEventId == proposal.Id).ToList();
            var certifiedAmount = certifications.Sum(x => x.Payload!.InvoiceAmount);
            var status = certifiedAmount >= payload.Amount ? "Certified" : certifiedAmount > 0m ? "PartiallyCertified" :
                review == null ? "PendingReview" : review.Accepted ? "Approved" : "Rejected";
            result.Add(new ProcurementPaymentMilestone(proposal.Id, tenderNoticeId,
                payload.MilestoneReference, payload.Description, payload.Amount, payload.Currency,
                payload.DueDate, status, certifications.Select(x => x.Payload!.ApInvoiceId).ToList(),
                certifiedAmount > 0m ? certifiedAmount : null,
                proposal.ActorId, reviewEvent?.ActorId, certifications.LastOrDefault().Event?.ActorId));
        }
        return result.OrderBy(x => x.DueDate).ThenBy(x => x.MilestoneReference).ToList();
    }

    /// <summary>Calculates the current standstill state from the immutable event history.
    /// This is a standstill assessment only, not a complete contract-execution authorisation.</summary>
    public async Task<ProcurementStandstillStatus> GetStandstillStatusAsync(
        Guid companyId, Guid tenderNoticeId, CancellationToken ct = default)
    {
        var events = await GetEventsAsync(companyId, tenderNoticeId, ct);
        var noticeEvent = events.LastOrDefault(x => x.EventType == "ProposedAwardNoticeIssued")
            ?? throw new InvalidOperationException("No proposed-award notice has been issued for this tender.");
        var notice = JsonSerializer.Deserialize<NoticePayload>(noticeEvent.PayloadJson, JsonOptions)
            ?? throw new InvalidOperationException("The proposed-award notice event is invalid.");
        var standstillEvent = events.LastOrDefault(x => x.EventType == "StandstillStarted")
            ?? throw new InvalidOperationException("The standstill commencement event is missing.");
        var standstill = JsonSerializer.Deserialize<StandstillPayload>(standstillEvent.PayloadJson, JsonOptions)
            ?? throw new InvalidOperationException("The standstill commencement event is invalid.");

        var requests = events.Where(x => x.EventType == "StandstillInformationRequestReceived")
            .Select(x => (Event: x, Payload: JsonSerializer.Deserialize<InformationRequestPayload>(x.PayloadJson, JsonOptions)))
            .Where(x => x.Payload != null).ToList();
        var determinations = events.Where(x => x.EventType == "StandstillInformationRequestDetermined")
            .Select(x => JsonSerializer.Deserialize<InformationRequestDeterminationPayload>(x.PayloadJson, JsonOptions))
            .Where(x => x != null).ToList();
        var responses = events.Where(x => x.EventType == "StandstillInformationResponseSupplied")
            .Select(x => JsonSerializer.Deserialize<InformationResponsePayload>(x.PayloadJson, JsonOptions))
            .Where(x => x != null).ToList();

        var blockers = new List<string>();
        var unresolvedDeterminations = 0;
        var unansweredExtensions = 0;
        var effectiveExpiry = standstill.MinimumExpiryDate;
        foreach (var request in requests)
        {
            var determination = determinations.SingleOrDefault(x => x!.RequestEventId == request.Event.Id);
            if (determination == null)
            {
                unresolvedDeterminations++;
                blockers.Add($"Information request {request.Payload!.RequestReference} has no authorised legal-effect determination.");
                continue;
            }
            if (!determination.ExtendsStandstill) continue;
            var response = responses.SingleOrDefault(x => x!.RequestEventId == request.Event.Id);
            if (response == null)
            {
                unansweredExtensions++;
                blockers.Add($"Information request {request.Payload!.RequestReference} extends the standstill and has no recorded response-supply evidence.");
                continue;
            }
            var suppliedDateZimbabwe = DateOnly.FromDateTime(NormaliseUtc(response.SuppliedAtUtc).AddHours(2));
            if (suppliedDateZimbabwe > effectiveExpiry) effectiveExpiry = suppliedDateZimbabwe;
        }

        var challenges = events.Where(x => x.EventType == "ProcurementChallengeFiled").ToList();
        var challengeDeterminations = events.Where(x => x.EventType == "ProcurementChallengeDetermined")
            .Select(x => (Event: x, Payload: JsonSerializer.Deserialize<ChallengeDeterminationPayload>(x.PayloadJson, JsonOptions)))
            .Where(x => x.Payload != null).ToList();
        var liftedChallengeIds = events.Where(x => x.EventType == "ProcurementChallengeHoldLifted")
            .Select(x => JsonSerializer.Deserialize<ChallengeHoldLiftedPayload>(x.PayloadJson, JsonOptions)?.ChallengeEventId)
            .Where(x => x.HasValue).Select(x => x!.Value).ToHashSet();
        var unresolvedChallengeDeterminations = 0;
        var activeChallengeHolds = 0;
        foreach (var challenge in challenges)
        {
            var determination = challengeDeterminations.SingleOrDefault(x => x.Payload!.ChallengeEventId == challenge.Id);
            if (determination.Payload == null)
            {
                unresolvedChallengeDeterminations++;
                blockers.Add($"Challenge {challenge.Id} has no authorised determination of its suspensive effect.");
            }
            else if (determination.Payload!.SuspendsExecution && !liftedChallengeIds.Contains(challenge.Id))
            {
                activeChallengeHolds++;
                blockers.Add($"Challenge {challenge.Id} has an active procurement suspension/legal hold.");
            }
        }

        var todayZimbabwe = DateOnly.FromDateTime(NormaliseUtc(_utcNow()).AddHours(2));
        var expired = todayZimbabwe > effectiveExpiry && unresolvedDeterminations == 0 && unansweredExtensions == 0;
        if (!expired && unresolvedDeterminations == 0 && unansweredExtensions == 0)
            blockers.Add($"The standstill remains in force through {effectiveExpiry:yyyy-MM-dd} Zimbabwe time.");
        return new ProcurementStandstillStatus(tenderNoticeId, notice.IssuedDateZimbabwe,
            standstill.MinimumExpiryDate, effectiveExpiry, standstill.MinimumWorkingDays,
            requests.Count, unresolvedDeterminations, unansweredExtensions, challenges.Count,
            unresolvedChallengeDeterminations, activeChallengeHolds, expired,
            blockers, standstill.CalendarVersions);
    }

    private static DateTime NormaliseUtc(DateTime value) =>
        value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);

    // PostgreSQL timestamps have microsecond precision. Canonical hashes must use the exact
    // value that will be persisted and read back, otherwise a fresh-context replay can fail
    // verification when .NET supplied sub-microsecond ticks.
    private static DateTime NormaliseEventTimestamp(DateTime value)
    {
        var utc = NormaliseUtc(value);
        return new DateTime(utc.Ticks - (utc.Ticks % 10), DateTimeKind.Utc);
    }

    public async Task<ProcurementLifecycleEvent> RecordProcurementRetentionScheduleAsync(
        Guid companyId, Guid tenderNoticeId, string scheduleReference, string documentType,
        int retentionDays, DateOnly effectiveFrom, DateOnly? effectiveTo,
        string legalAuthorityReference, string authorityEvidenceReference,
        Guid actorId, string idempotencyKey, CancellationToken ct = default,
        string? authorityVerifierProviderCode = null)
    {
        if (string.IsNullOrWhiteSpace(scheduleReference) || string.IsNullOrWhiteSpace(documentType) ||
            retentionDays is < 1 or > 36500 || effectiveFrom == default ||
            (effectiveTo.HasValue && effectiveTo.Value < effectiveFrom) ||
            string.IsNullOrWhiteSpace(legalAuthorityReference) ||
            string.IsNullOrWhiteSpace(authorityEvidenceReference) || actorId == Guid.Empty ||
            string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("A valid schedule reference, document type, retention period, effective dates, legal authority, authority evidence and idempotency key are required.");
        return await _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            if (!await _db.TenderNotices.AnyAsync(x => x.CompanyId == companyId && x.Id == tenderNoticeId, token))
                throw new InvalidOperationException("Tender notice not found.");
            if (!await _db.Users.AnyAsync(x => x.CompanyId == companyId && x.Id == actorId && x.IsActive, token))
                throw new InvalidOperationException("The retention-schedule recorder must be an active user of the procuring company.");
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            var payload = new ProcurementRetentionSchedulePayload(1, scheduleReference.Trim(),
                documentType.Trim(), retentionDays, effectiveFrom, effectiveTo,
                legalAuthorityReference.Trim(), authorityEvidenceReference.Trim());
            if (events.Any(x => x.IdempotencyKey == idempotencyKey))
                return await AppendEventAsync(companyId, tenderNoticeId, "ProcurementRetentionScheduleRecorded",
                    payload, actorId, idempotencyKey, token);
            await _procurementAuthorityVerifiers.VerifyAsync(authorityVerifierProviderCode ?? string.Empty,
                new ProcurementAuthorityEvidenceVerificationRequest(companyId, tenderNoticeId, actorId,
                    "RetentionSchedule.Record", authorityEvidenceReference.Trim()), token);
            if (events.Any(x => x.EventType == "ProcurementRetentionScheduleRecorded" &&
                JsonSerializer.Deserialize<ProcurementRetentionSchedulePayload>(x.PayloadJson, JsonOptions)?.ScheduleReference == scheduleReference.Trim()))
                throw new InvalidOperationException("This retention schedule reference is already recorded for the tender; issue a new versioned reference.");
            _audit.Record(companyId, actorId, "Procurement.RetentionScheduleRecorded", "PublicSector",
                nameof(TenderNotice), tenderNoticeId, null, payload);
            return await AppendEventAsync(companyId, tenderNoticeId, "ProcurementRetentionScheduleRecorded",
                payload, actorId, idempotencyKey, token);
        }, ct);
    }

    public async Task<ProcurementLifecycleEvent> PlaceProcurementLegalHoldAsync(
        Guid companyId, Guid tenderNoticeId, string holdReference, string reason,
        string authorityEvidenceReference, string? documentReference, Guid actorId,
        string idempotencyKey, CancellationToken ct = default, string? authorityVerifierProviderCode = null)
    {
        if (string.IsNullOrWhiteSpace(holdReference) || string.IsNullOrWhiteSpace(reason) ||
            string.IsNullOrWhiteSpace(authorityEvidenceReference) || actorId == Guid.Empty ||
            string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("A hold reference, reason, authority evidence, actor and idempotency key are required.");
        return await _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            if (!await _db.TenderNotices.AnyAsync(x => x.CompanyId == companyId && x.Id == tenderNoticeId, token))
                throw new InvalidOperationException("Tender notice not found.");
            if (!await _db.Users.AnyAsync(x => x.CompanyId == companyId && x.Id == actorId && x.IsActive, token))
                throw new InvalidOperationException("The legal-hold recorder must be an active user of the procuring company.");
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            var payload = new ProcurementLegalHoldPayload(1, holdReference.Trim(), reason.Trim(),
                authorityEvidenceReference.Trim(), string.IsNullOrWhiteSpace(documentReference) ? null : documentReference.Trim());
            if (events.Any(x => x.IdempotencyKey == idempotencyKey))
                return await AppendEventAsync(companyId, tenderNoticeId, "ProcurementLegalHoldPlaced",
                    payload, actorId, idempotencyKey, token);
            await _procurementAuthorityVerifiers.VerifyAsync(authorityVerifierProviderCode ?? string.Empty,
                new ProcurementAuthorityEvidenceVerificationRequest(companyId, tenderNoticeId, actorId,
                    "LegalHold.Place", authorityEvidenceReference.Trim()), token);
            var held = events.Where(x => x.EventType == "ProcurementLegalHoldPlaced" || x.EventType == "ProcurementLegalHoldReleased")
                .Select(x => (Event: x, Payload: JsonSerializer.Deserialize<ProcurementLegalHoldPayload>(x.PayloadJson, JsonOptions)))
                .Where(x => x.Payload?.HoldReference == holdReference.Trim())
                .OrderBy(x => x.Event.Sequence).LastOrDefault();
            if (held.Event != null && held.Event.EventType == "ProcurementLegalHoldPlaced")
                throw new InvalidOperationException("This legal hold is already active.");
            _audit.Record(companyId, actorId, "Procurement.LegalHoldPlaced", "PublicSector",
                nameof(TenderNotice), tenderNoticeId, null, payload);
            return await AppendEventAsync(companyId, tenderNoticeId, "ProcurementLegalHoldPlaced",
                payload, actorId, idempotencyKey, token);
        }, ct);
    }

    public async Task<ProcurementLifecycleEvent> ReleaseProcurementLegalHoldAsync(
        Guid companyId, Guid tenderNoticeId, string holdReference, string releaseReason,
        string authorityEvidenceReference, Guid actorId, string idempotencyKey,
        CancellationToken ct = default, string? authorityVerifierProviderCode = null)
    {
        if (string.IsNullOrWhiteSpace(holdReference) || string.IsNullOrWhiteSpace(releaseReason) ||
            string.IsNullOrWhiteSpace(authorityEvidenceReference) || actorId == Guid.Empty ||
            string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("A hold reference, release reason, authority evidence, actor and idempotency key are required.");
        return await _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            var retry = events.FirstOrDefault(x => x.IdempotencyKey == idempotencyKey);
            if (retry != null)
            {
                var retryPayload = JsonSerializer.Deserialize<ProcurementLegalHoldPayload>(retry.PayloadJson, JsonOptions);
                if (retry.EventType != "ProcurementLegalHoldReleased" || retry.ActorId != actorId ||
                    retryPayload == null || retryPayload.HoldReference != holdReference.Trim() ||
                    retryPayload.Reason != releaseReason.Trim() ||
                    retryPayload.AuthorityEvidenceReference != authorityEvidenceReference.Trim())
                    throw new InvalidOperationException("The legal-hold release idempotency key conflicts with an existing event actor or payload.");
                return await AppendEventAsync(companyId, tenderNoticeId, "ProcurementLegalHoldReleased",
                    retryPayload, actorId, idempotencyKey, token);
            }
            var held = events.Where(x => x.EventType == "ProcurementLegalHoldPlaced" || x.EventType == "ProcurementLegalHoldReleased")
                .Select(x => (Event: x, Payload: JsonSerializer.Deserialize<ProcurementLegalHoldPayload>(x.PayloadJson, JsonOptions)))
                .Where(x => x.Payload?.HoldReference == holdReference.Trim())
                .OrderBy(x => x.Event.Sequence).LastOrDefault();
            if (held.Event == null || held.Event.EventType != "ProcurementLegalHoldPlaced")
                throw new InvalidOperationException("No active legal hold with this reference exists for the tender.");
            if (held.Event.ActorId == actorId)
                throw new InvalidOperationException("The officer who placed a legal hold cannot independently release it.");
            if (!await _db.Users.AnyAsync(x => x.CompanyId == companyId && x.Id == actorId && x.IsActive, token))
                throw new InvalidOperationException("The legal-hold releaser must be an active user of the procuring company.");
            await _procurementAuthorityVerifiers.VerifyAsync(authorityVerifierProviderCode ?? string.Empty,
                new ProcurementAuthorityEvidenceVerificationRequest(companyId, tenderNoticeId, actorId,
                    "LegalHold.Release", authorityEvidenceReference.Trim()), token);
            var payload = new ProcurementLegalHoldPayload(1, holdReference.Trim(), releaseReason.Trim(),
                authorityEvidenceReference.Trim(), held.Payload?.DocumentReference);
            _audit.Record(companyId, actorId, "Procurement.LegalHoldReleased", "PublicSector",
                nameof(TenderNotice), tenderNoticeId, null, payload);
            return await AppendEventAsync(companyId, tenderNoticeId, "ProcurementLegalHoldReleased",
                payload, actorId, idempotencyKey, token);
        }, ct);
    }

    public async Task<bool> IsProcurementFileDisposalPermittedAsync(
        Guid companyId, Guid tenderNoticeId, Guid proposalEventId, CancellationToken ct = default)
    {
        var events = await GetEventsAsync(companyId, tenderNoticeId, ct);
        var proposal = events.SingleOrDefault(x => x.Id == proposalEventId && x.EventType == "ProcurementFileProposed")
            ?? throw new InvalidOperationException("The procurement-file proposal was not found.");
        var file = JsonSerializer.Deserialize<ProcurementFileProposalPayload>(proposal.PayloadJson, JsonOptions)
            ?? throw new InvalidOperationException("The procurement-file proposal payload is invalid.");
        var review = events.SingleOrDefault(x => x.EventType == "ProcurementFileReviewed" &&
            JsonSerializer.Deserialize<ProcurementFileReviewPayload>(x.PayloadJson, JsonOptions)?.ProposalEventId == proposalEventId);
        var reviewPayload = review == null
            ? null
            : JsonSerializer.Deserialize<ProcurementFileReviewPayload>(review.PayloadJson, JsonOptions);
        if (reviewPayload == null || !reviewPayload.Accepted)
            throw new InvalidOperationException("Only an independently accepted procurement file can be evaluated for disposal.");
        if (events.Any(x => x.EventType == "ProcurementFileDisposed" &&
            JsonSerializer.Deserialize<ProcurementFileDisposalPayload>(x.PayloadJson, JsonOptions)?.ProposalEventId == proposalEventId))
            return false;
        var schedules = events.Where(x => x.EventType == "ProcurementRetentionScheduleRecorded")
            .Select(x => JsonSerializer.Deserialize<ProcurementRetentionSchedulePayload>(x.PayloadJson, JsonOptions))
            .Where(x => x != null && x.ScheduleReference == file.RetentionScheduleReference &&
                (x.DocumentType == "*" || x.DocumentType == file.DocumentType) &&
                x.EffectiveFrom <= file.DocumentDate && (!x.EffectiveTo.HasValue || x.EffectiveTo.Value >= file.DocumentDate))
            .ToList();
        var schedule = schedules.LastOrDefault()
            ?? throw new InvalidOperationException("The procurement file has no applicable authoritative retention schedule.");
        var expiry = file.DocumentDate.AddDays(schedule.RetentionDays);
        if (DateOnly.FromDateTime(_utcNow().AddHours(2)) < expiry) return false;
        var holds = events.Where(x => x.EventType == "ProcurementLegalHoldPlaced" || x.EventType == "ProcurementLegalHoldReleased")
            .Select(x => (Event: x, Payload: JsonSerializer.Deserialize<ProcurementLegalHoldPayload>(x.PayloadJson, JsonOptions)))
            .Where(x => x.Payload != null && (x.Payload.DocumentReference == null ||
                string.Equals(x.Payload.DocumentReference, file.DocumentReference, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(x => x.Event.Sequence).ToList();
        return !holds.GroupBy(x => x.Payload!.HoldReference)
            .Any(g => g.OrderBy(x => x.Event.Sequence).Last().Event.EventType == "ProcurementLegalHoldPlaced");
    }

    public async Task<ProcurementLifecycleEvent> DisposeProcurementFileAsync(
        Guid companyId, Guid tenderNoticeId, Guid proposalEventId, string disposalReason,
        string disposalAuthorityEvidenceReference, Guid actorId, string idempotencyKey,
        CancellationToken ct = default, string? authorityVerifierProviderCode = null)
    {
        if (proposalEventId == Guid.Empty || string.IsNullOrWhiteSpace(disposalReason) ||
            disposalReason.Trim().Length < 15 || string.IsNullOrWhiteSpace(disposalAuthorityEvidenceReference) ||
            actorId == Guid.Empty || string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("A file, documented disposal reason, authority evidence, active actor and idempotency key are required.");

        return await _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            if (!await _db.Users.AnyAsync(x => x.CompanyId == companyId && x.Id == actorId && x.IsActive, token))
                throw new InvalidOperationException("The disposal officer must be an active user of the procuring company.");

            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            var proposal = events.SingleOrDefault(x => x.Id == proposalEventId && x.EventType == "ProcurementFileProposed")
                ?? throw new InvalidOperationException("The procurement-file proposal was not found for this tender.");
            var file = JsonSerializer.Deserialize<ProcurementFileProposalPayload>(proposal.PayloadJson, JsonOptions)
                ?? throw new InvalidOperationException("The procurement-file proposal payload is invalid.");
            var prior = events.SingleOrDefault(x => x.EventType == "ProcurementFileDisposed" &&
                JsonSerializer.Deserialize<ProcurementFileDisposalPayload>(x.PayloadJson, JsonOptions)?.ProposalEventId == proposalEventId);
            if (prior != null)
            {
                var priorPayload = JsonSerializer.Deserialize<ProcurementFileDisposalPayload>(prior.PayloadJson, JsonOptions)!;
                if (prior.ActorId != actorId || prior.IdempotencyKey != idempotencyKey ||
                    priorPayload.Reason != disposalReason.Trim() ||
                    priorPayload.AuthorityEvidenceReference != disposalAuthorityEvidenceReference.Trim())
                    throw new InvalidOperationException("This procurement file has already been disposed under a different decision.");
                return prior;
            }

            var review = events.SingleOrDefault(x => x.EventType == "ProcurementFileReviewed" &&
                JsonSerializer.Deserialize<ProcurementFileReviewPayload>(x.PayloadJson, JsonOptions)?.ProposalEventId == proposalEventId);
            var reviewPayload = review == null
                ? null
                : JsonSerializer.Deserialize<ProcurementFileReviewPayload>(review.PayloadJson, JsonOptions);
            if (reviewPayload == null || !reviewPayload.Accepted)
                throw new InvalidOperationException("Only an independently accepted procurement file can be disposed.");
            if (!await IsProcurementFileDisposalPermittedAsync(companyId, tenderNoticeId, proposalEventId, token))
                throw new InvalidOperationException("The procurement file is not eligible for disposal: retention has not expired or an active legal hold applies.");

            var authorityCode = authorityVerifierProviderCode ?? string.Empty;
            await _procurementAuthorityVerifiers.VerifyAsync(authorityCode,
                new ProcurementAuthorityEvidenceVerificationRequest(companyId, tenderNoticeId, actorId,
                    "ProcurementFile.Dispose", disposalAuthorityEvidenceReference.Trim()), token);

            var storage = await _procurementStorageVerifiers.VerifyAsync(file.StorageProviderCode ?? string.Empty,
                new ProcurementDocumentStorageVerificationRequest(companyId, tenderNoticeId,
                    file.DocumentReference, file.VersionNumber, file.StorageEvidenceReference, file.Sha256), token);
            if (storage.StoredByteLength != file.StoredByteLength ||
                !string.Equals(storage.EvidenceReference, file.StorageVerificationEvidenceReference, StringComparison.Ordinal))
                throw new InvalidOperationException("The retained object changed after registration; disposal is blocked.");

            if (!Guid.TryParse(file.StorageEvidenceReference, out var evidenceId))
                throw new InvalidOperationException("The configured storage adapter does not expose a deletable first-party evidence object.");
            var evidence = await _db.AuditEvidenceReferences.SingleOrDefaultAsync(x =>
                x.Id == evidenceId && x.CompanyId == companyId && x.EntityType == nameof(TenderNotice) &&
                x.EntityId == tenderNoticeId, token)
                ?? throw new InvalidOperationException("The retained procurement object no longer exists in the records repository.");
            if (evidence.Content.Length != storage.StoredByteLength ||
                !string.Equals(Convert.ToHexString(SHA256.HashData(evidence.Content)), file.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The stored bytes changed during the disposal operation.");

            var payload = new ProcurementFileDisposalPayload(1, proposalEventId, file.DocumentReference,
                file.VersionNumber, file.Sha256, evidence.SizeBytes, evidence.Id.ToString("D"),
                disposalReason.Trim(), disposalAuthorityEvidenceReference.Trim());
            // Retain the immutable evidence metadata and digest as a tombstone; erase only the
            // content bytes after all retention, hold, authority and integrity checks pass.
            evidence.Content = Array.Empty<byte>();
            evidence.Description = $"DISPOSED:{DateTime.UtcNow:O}:{evidence.Description}";
            _audit.Record(companyId, actorId, "Procurement.FileDisposed", "PublicSector",
                nameof(TenderNotice), tenderNoticeId, null, payload);
            var disposed = await AppendEventAsync(companyId, tenderNoticeId, "ProcurementFileDisposed",
                payload, actorId, idempotencyKey, token);
            await _db.SaveChangesAsync(token);
            return disposed;
        }, ct);
    }

    public async Task<ProcurementFileRegisterResult> ProposeProcurementFileAsync(
        Guid companyId, Guid tenderNoticeId, string documentType, string documentReference,
        string title, int versionNumber, string sha256, DateOnly documentDate,
        string confidentiality, string retentionScheduleReference, string storageEvidenceReference,
        Guid actorId, string idempotencyKey, CancellationToken ct = default,
        string? storageProviderCode = null)
    {
        var allowedTypes = new[] { "ProcurementPlan", "Specifications", "BiddingDocument", "Clarification",
            "BidSubmission", "BidOpeningRecord", "EvaluationReport", "ConflictDeclaration",
            "AwardDecision", "Notice", "Contract", "ContractAmendment", "PerformanceSecurity",
            "Challenge", "Correspondence", "Other" };
        var allowedConfidentiality = new[] { "Public", "CommercialInConfidence", "Confidential", "HighlyConfidential" };
        if (string.IsNullOrWhiteSpace(documentType) || !allowedTypes.Contains(documentType.Trim(), StringComparer.Ordinal) ||
            string.IsNullOrWhiteSpace(documentReference) || string.IsNullOrWhiteSpace(title) ||
            versionNumber < 1 || !IsSha256(sha256) || documentDate == default ||
            documentDate > DateOnly.FromDateTime(_utcNow().AddHours(2)) ||
            string.IsNullOrWhiteSpace(confidentiality) || !allowedConfidentiality.Contains(confidentiality.Trim(), StringComparer.Ordinal) ||
            string.IsNullOrWhiteSpace(retentionScheduleReference) || string.IsNullOrWhiteSpace(storageEvidenceReference) ||
            actorId == Guid.Empty || string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("A supported document type, reference, title, positive version, SHA-256 digest, valid document date, confidentiality classification, retention-schedule reference, storage evidence, actor and idempotency key are required.");

        // Validate the tenant-owned tender and actor before making an external DMS request.
        if (!await _db.TenderNotices.AnyAsync(x => x.CompanyId == companyId && x.Id == tenderNoticeId, ct))
            throw new InvalidOperationException("Tender notice not found.");
        if (!await _db.Users.AnyAsync(x => x.CompanyId == companyId && x.Id == actorId && x.IsActive, ct))
            throw new InvalidOperationException("The procurement-file submitter must be an active user of the procuring company.");

        // Verify the exact bytes by asking the configured server-side DMS adapter to retrieve
        // the retained object. URI/digest metadata supplied by the client is not verification.
        var storageVerification = await _procurementStorageVerifiers.VerifyAsync(
            storageProviderCode ?? string.Empty,
            new ProcurementDocumentStorageVerificationRequest(companyId, tenderNoticeId,
                documentReference.Trim(), versionNumber, storageEvidenceReference.Trim(), sha256.ToLowerInvariant()), ct);

        return await _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            if (!await _db.TenderNotices.AnyAsync(x => x.CompanyId == companyId && x.Id == tenderNoticeId, token))
                throw new InvalidOperationException("Tender notice not found.");
            if (!await _db.Users.AnyAsync(x => x.CompanyId == companyId && x.Id == actorId && x.IsActive, token))
                throw new InvalidOperationException("The procurement-file submitter must be an active user of the procuring company.");
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            var retentionSchedule = events.Where(x => x.EventType == "ProcurementRetentionScheduleRecorded")
                .Select(x => JsonSerializer.Deserialize<ProcurementRetentionSchedulePayload>(x.PayloadJson, JsonOptions))
                .Where(x => x != null && x.ScheduleReference == retentionScheduleReference.Trim() &&
                    (x.DocumentType == "*" || x.DocumentType == documentType.Trim()) &&
                    x.EffectiveFrom <= documentDate && (!x.EffectiveTo.HasValue || x.EffectiveTo.Value >= documentDate))
                .LastOrDefault();
            if (retentionSchedule == null)
                throw new InvalidOperationException("The document date and type must be covered by a previously recorded authoritative retention schedule.");
            var payload = new ProcurementFileProposalPayload(1, documentType.Trim(), documentReference.Trim(),
                title.Trim(), versionNumber, sha256.ToLowerInvariant(), documentDate, confidentiality.Trim(),
                retentionScheduleReference.Trim(), storageEvidenceReference.Trim(), storageVerification.ProviderCode,
                storageVerification.EvidenceReference, storageVerification.StoredByteLength);
            var priorByKey = events.SingleOrDefault(x => x.IdempotencyKey == idempotencyKey);
            if (priorByKey != null)
            {
                if (priorByKey.EventType != "ProcurementFileProposed" || priorByKey.ActorId != actorId ||
                    priorByKey.PayloadJson != JsonSerializer.Serialize(payload, JsonOptions))
                    throw new InvalidOperationException("The idempotency key conflicts with an existing procurement-file registration.");
                var priorReview = events.SingleOrDefault(x => x.EventType == "ProcurementFileReviewed" &&
                    JsonSerializer.Deserialize<ProcurementFileReviewPayload>(x.PayloadJson, JsonOptions)?.ProposalEventId == priorByKey.Id);
                var priorDecision = priorReview == null ? null :
                    JsonSerializer.Deserialize<ProcurementFileReviewPayload>(priorReview.PayloadJson, JsonOptions);
                return new ProcurementFileRegisterResult(priorByKey.Id, payload.DocumentType, payload.DocumentReference,
                    payload.Title, payload.VersionNumber, payload.Sha256, payload.Confidentiality,
                    priorDecision == null ? "PendingReview" : priorDecision.Accepted ? "Accepted" : "Rejected",
                    priorByKey.ActorId, priorReview?.ActorId);
            }
            var proposals = events.Where(x => x.EventType == "ProcurementFileProposed")
                .Select(x => (Event: x, Payload: JsonSerializer.Deserialize<ProcurementFileProposalPayload>(x.PayloadJson, JsonOptions)))
                .Where(x => x.Payload != null && string.Equals(x.Payload.DocumentReference, documentReference.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToList();
            var currentVersion = proposals.Where(x => events.Any(r => r.EventType == "ProcurementFileReviewed" &&
                    JsonSerializer.Deserialize<ProcurementFileReviewPayload>(r.PayloadJson, JsonOptions)?.ProposalEventId == x.Event.Id &&
                    JsonSerializer.Deserialize<ProcurementFileReviewPayload>(r.PayloadJson, JsonOptions)?.Accepted == true))
                .Select(x => x.Payload!.VersionNumber).DefaultIfEmpty(0).Max();
            if (versionNumber != currentVersion + 1)
                throw new InvalidOperationException("A new file version must be the next sequential version after the latest independently accepted version.");
            if (proposals.Any(x => !events.Any(r => r.EventType == "ProcurementFileReviewed" &&
                    JsonSerializer.Deserialize<ProcurementFileReviewPayload>(r.PayloadJson, JsonOptions)?.ProposalEventId == x.Event.Id)))
                throw new InvalidOperationException("An earlier file registration is still awaiting independent review.");
            _audit.Record(companyId, actorId, "Procurement.FileRegistrationProposed", "PublicSector",
                nameof(TenderNotice), tenderNoticeId, null,
                new { payload.DocumentType, payload.DocumentReference, payload.VersionNumber, payload.Sha256 });
            var proposal = await AppendEventAsync(companyId, tenderNoticeId, "ProcurementFileProposed",
                payload, actorId, idempotencyKey, token);
            return new ProcurementFileRegisterResult(proposal.Id, documentType.Trim(), documentReference.Trim(),
                title.Trim(), versionNumber, sha256.ToLowerInvariant(), confidentiality.Trim(),
                "PendingReview", proposal.ActorId, null);
        }, ct);
    }

    public async Task<ProcurementFileRegisterResult> ReviewProcurementFileAsync(
        Guid companyId, Guid tenderNoticeId, Guid proposalEventId, bool accepted,
        string reviewReason, string reviewerAuthorityEvidenceReference, Guid actorId,
        string idempotencyKey, CancellationToken ct = default,
        string? authorityVerifierProviderCode = null)
    {
        if (proposalEventId == Guid.Empty || string.IsNullOrWhiteSpace(reviewReason) ||
            string.IsNullOrWhiteSpace(reviewerAuthorityEvidenceReference) || actorId == Guid.Empty ||
            string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("The file proposal, reasoned determination, reviewer authority evidence, actor and idempotency key are required.");
        return await _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            if (!await _db.Users.AnyAsync(x => x.CompanyId == companyId && x.Id == actorId && x.IsActive, token))
                throw new InvalidOperationException("The procurement-file reviewer must be an active user of the procuring company.");
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            var proposal = events.SingleOrDefault(x => x.Id == proposalEventId && x.EventType == "ProcurementFileProposed")
                ?? throw new InvalidOperationException("The procurement-file proposal was not found for this tender.");
            var payload = JsonSerializer.Deserialize<ProcurementFileProposalPayload>(proposal.PayloadJson, JsonOptions)
                ?? throw new InvalidOperationException("The procurement-file proposal payload is invalid.");
            if (proposal.ActorId == actorId)
                throw new InvalidOperationException("The file proposer cannot independently review their own registration.");
            var existingReview = events.SingleOrDefault(x => x.EventType == "ProcurementFileReviewed" &&
                JsonSerializer.Deserialize<ProcurementFileReviewPayload>(x.PayloadJson, JsonOptions)?.ProposalEventId == proposalEventId);
            var reviewPayload = new ProcurementFileReviewPayload(1, proposalEventId, accepted,
                reviewReason.Trim(), reviewerAuthorityEvidenceReference.Trim());
            if (existingReview != null)
            {
                var existing = JsonSerializer.Deserialize<ProcurementFileReviewPayload>(existingReview.PayloadJson, JsonOptions)!;
                if (existingReview.ActorId != actorId || existing.Accepted != accepted ||
                    existing.ReviewReason != reviewPayload.ReviewReason ||
                    existing.ReviewerAuthorityEvidenceReference != reviewPayload.ReviewerAuthorityEvidenceReference ||
                    existingReview.IdempotencyKey != idempotencyKey)
                    throw new InvalidOperationException("This procurement-file proposal already has a conflicting independent determination.");
                // A replay of an already committed decision returns the immutable result. It does
                // not depend on the continued availability of external DMS/authority providers.
                return new ProcurementFileRegisterResult(proposal.Id, payload.DocumentType, payload.DocumentReference,
                    payload.Title, payload.VersionNumber, payload.Sha256, payload.Confidentiality,
                    accepted ? "Accepted" : "Rejected", proposal.ActorId, existingReview.ActorId);
            }
            // New decisions must independently re-read and hash the retained object.
            var storageVerification = await _procurementStorageVerifiers.VerifyAsync(
                payload.StorageProviderCode ?? string.Empty,
                new ProcurementDocumentStorageVerificationRequest(companyId, tenderNoticeId,
                    payload.DocumentReference, payload.VersionNumber, payload.StorageEvidenceReference,
                    payload.Sha256), token);
            if (storageVerification.StoredByteLength != payload.StoredByteLength ||
                !string.Equals(storageVerification.EvidenceReference, payload.StorageVerificationEvidenceReference,
                    StringComparison.Ordinal))
                throw new InvalidOperationException("The retained document object or its verification evidence changed after registration.");
            await _procurementAuthorityVerifiers.VerifyAsync(authorityVerifierProviderCode ?? string.Empty,
                new ProcurementAuthorityEvidenceVerificationRequest(companyId, tenderNoticeId, actorId,
                    "ProcurementFile.Review", reviewerAuthorityEvidenceReference.Trim()), token);
            var competingReview = events.FirstOrDefault(x => x.IdempotencyKey == idempotencyKey);
            if (competingReview != null)
                throw new InvalidOperationException("The idempotency key is already used by another procurement lifecycle event.");
            _audit.Record(companyId, actorId, "Procurement.FileRegistrationReviewed", "PublicSector",
                nameof(TenderNotice), tenderNoticeId, null,
                new { proposalEventId, accepted, payload.DocumentReference, payload.VersionNumber });
            await AppendEventAsync(companyId, tenderNoticeId, "ProcurementFileReviewed",
                reviewPayload, actorId, idempotencyKey, token);
            return new ProcurementFileRegisterResult(proposal.Id, payload.DocumentType, payload.DocumentReference,
                payload.Title, payload.VersionNumber, payload.Sha256, payload.Confidentiality,
                accepted ? "Accepted" : "Rejected", proposal.ActorId, actorId);
        }, ct);
    }

    public async Task<IReadOnlyList<ProcurementFileRegisterResult>> GetProcurementFileRegisterAsync(
        Guid companyId, Guid tenderNoticeId, CancellationToken ct = default)
    {
        var events = await GetEventsAsync(companyId, tenderNoticeId, ct);
        var results = new List<ProcurementFileRegisterResult>();
        foreach (var proposal in events.Where(x => x.EventType == "ProcurementFileProposed"))
        {
            var payload = JsonSerializer.Deserialize<ProcurementFileProposalPayload>(proposal.PayloadJson, JsonOptions)
                ?? throw new InvalidOperationException("A procurement-file proposal payload is invalid.");
            var reviewEvent = events.SingleOrDefault(x => x.EventType == "ProcurementFileReviewed" &&
                JsonSerializer.Deserialize<ProcurementFileReviewPayload>(x.PayloadJson, JsonOptions)?.ProposalEventId == proposal.Id);
            var review = reviewEvent == null ? null :
                JsonSerializer.Deserialize<ProcurementFileReviewPayload>(reviewEvent.PayloadJson, JsonOptions);
            var schedule = events.Where(x => x.EventType == "ProcurementRetentionScheduleRecorded")
                .Select(x => JsonSerializer.Deserialize<ProcurementRetentionSchedulePayload>(x.PayloadJson, JsonOptions))
                .Where(x => x != null && x.ScheduleReference == payload.RetentionScheduleReference &&
                    (x.DocumentType == "*" || x.DocumentType == payload.DocumentType) &&
                    x.EffectiveFrom <= payload.DocumentDate && (!x.EffectiveTo.HasValue || x.EffectiveTo.Value >= payload.DocumentDate))
                .LastOrDefault();
            var disposed = events.Any(x => x.EventType == "ProcurementFileDisposed" &&
                JsonSerializer.Deserialize<ProcurementFileDisposalPayload>(x.PayloadJson, JsonOptions)?.ProposalEventId == proposal.Id);
            var activeHold = events.Where(x => x.EventType == "ProcurementLegalHoldPlaced" || x.EventType == "ProcurementLegalHoldReleased")
                .Select(x => (Event: x, Payload: JsonSerializer.Deserialize<ProcurementLegalHoldPayload>(x.PayloadJson, JsonOptions)))
                .Where(x => x.Payload != null && (x.Payload.DocumentReference == null ||
                    string.Equals(x.Payload.DocumentReference, payload.DocumentReference, StringComparison.OrdinalIgnoreCase)))
                .GroupBy(x => x.Payload!.HoldReference)
                .Any(g => g.OrderBy(x => x.Event.Sequence).Last().Event.EventType == "ProcurementLegalHoldPlaced");
            results.Add(new ProcurementFileRegisterResult(proposal.Id, payload.DocumentType,
                payload.DocumentReference, payload.Title, payload.VersionNumber, payload.Sha256,
                payload.Confidentiality, review == null ? "PendingReview" : review.Accepted ? "Accepted" : "Rejected",
                proposal.ActorId, reviewEvent?.ActorId, payload.RetentionScheduleReference,
                schedule == null ? null : payload.DocumentDate.AddDays(schedule.RetentionDays), activeHold, disposed));
        }
        return results.OrderBy(x => x.DocumentReference, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.VersionNumber).ToList();
    }

    /// <summary>
    /// Creates a server-derived evaluation snapshot bound to an accepted Section 69 report.
    /// Scores, weights, bid identities and ranking are read from the database; clients cannot
    /// submit or alter the scored population. Evidence references identify the criteria,
    /// responsiveness, arithmetic/currency reconciliation and signed report reviewed by humans.
    /// </summary>
    public Task<ProcurementLifecycleEvent> SubmitEvaluationReportAttestationAsync(
        Guid companyId, Guid tenderNoticeId, Guid fileProposalEventId, string criteriaVersion,
        string criteriaEvidenceReference, string responsivenessAssessmentEvidenceReference,
        string arithmeticCorrectionsEvidenceReference, string currencyConversionEvidenceReference,
        string signatureEvidenceReference, Guid recommendedVendorId, Guid actorId,
        string idempotencyKey, CancellationToken ct = default)
    {
        if (fileProposalEventId == Guid.Empty || string.IsNullOrWhiteSpace(criteriaVersion) ||
            string.IsNullOrWhiteSpace(criteriaEvidenceReference) ||
            string.IsNullOrWhiteSpace(responsivenessAssessmentEvidenceReference) ||
            string.IsNullOrWhiteSpace(arithmeticCorrectionsEvidenceReference) ||
            string.IsNullOrWhiteSpace(currencyConversionEvidenceReference) ||
            string.IsNullOrWhiteSpace(signatureEvidenceReference) ||
            recommendedVendorId == Guid.Empty || actorId == Guid.Empty ||
            string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("The current evaluation report, criteria version/evidence, responsiveness, arithmetic and currency reconciliation evidence, signed-report evidence, recommended vendor, actor and idempotency key are required.");

        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var tender = await _db.TenderNotices.FirstOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Id == tenderNoticeId, token)
                ?? throw new InvalidOperationException("Tender notice not found.");
            if (tender.Status != TenderStatus.Evaluation)
                throw new InvalidOperationException("An evaluation report can be attested only while the tender is under evaluation.");
            if (!await _db.Users.AnyAsync(x => x.CompanyId == companyId && x.Id == actorId && x.IsActive, token))
                throw new InvalidOperationException("The report submitter must be an active user of the procuring company.");

            var file = await GetCurrentAcceptedEvaluationReportFileAsync(
                companyId, tenderNoticeId, fileProposalEventId, token);
            var snapshots = await BuildEvaluationReportBidSnapshotAsync(companyId, tenderNoticeId, token);
            var recommended = snapshots.OrderByDescending(x => x.TotalScore)
                .ThenBy(x => x.PriceAmount).ThenBy(x => x.SubmittedAtUtc).First();
            if (recommended.VendorId != recommendedVendorId)
                throw new InvalidOperationException("The report recommendation must match the highest-ranked eligible bid using the locked score, price and submission-time tie-break rules.");

            var payload = new EvaluationReportAttestationPayload(1, fileProposalEventId,
                file.Sha256, criteriaVersion.Trim(), criteriaEvidenceReference.Trim(),
                responsivenessAssessmentEvidenceReference.Trim(), arithmeticCorrectionsEvidenceReference.Trim(),
                currencyConversionEvidenceReference.Trim(), signatureEvidenceReference.Trim(),
                recommendedVendorId, snapshots);
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            var retry = events.FirstOrDefault(x => x.IdempotencyKey == idempotencyKey);
            if (retry != null)
                return await AppendEventAsync(companyId, tenderNoticeId, "EvaluationReportAttested",
                    payload, actorId, idempotencyKey, token);
            if (events.Any(x => x.EventType == "EvaluationReportAttested" &&
                JsonSerializer.Deserialize<EvaluationReportAttestationPayload>(x.PayloadJson, JsonOptions)?.FileProposalEventId == fileProposalEventId))
                throw new InvalidOperationException("This evaluation-report file version already has a structured attestation. Submit a new Section 69 report version for any correction.");
            _audit.Record(companyId, actorId, "Procurement.EvaluationReportAttested", "PublicSector",
                nameof(TenderNotice), tenderNoticeId, null,
                new { fileProposalEventId, file.Sha256, CriteriaVersion = payload.CriteriaVersion,
                    EligibleBidCount = snapshots.Count, RecommendedVendorId = recommendedVendorId });
            return await AppendEventAsync(companyId, tenderNoticeId, "EvaluationReportAttested",
                payload, actorId, idempotencyKey, token);
        }, ct);
    }

    /// <summary>Independent maker-checker review of the structured report attestation.</summary>
    public Task<ProcurementLifecycleEvent> ReviewEvaluationReportAttestationAsync(
        Guid companyId, Guid tenderNoticeId, Guid attestationEventId, bool accepted,
        string reviewReason, string reviewEvidenceReference, Guid reviewerId,
        string idempotencyKey, CancellationToken ct = default)
    {
        if (attestationEventId == Guid.Empty || string.IsNullOrWhiteSpace(reviewReason) ||
            string.IsNullOrWhiteSpace(reviewEvidenceReference) || reviewerId == Guid.Empty ||
            string.IsNullOrWhiteSpace(idempotencyKey))
            throw new InvalidOperationException("The report attestation, reasoned review decision, review evidence, independent reviewer and idempotency key are required.");

        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-lifecycle:{companyId:N}:{tenderNoticeId:N}", token);
            var events = await GetEventsAsync(companyId, tenderNoticeId, token);
            var attestationEvent = events.SingleOrDefault(x =>
                x.Id == attestationEventId && x.EventType == "EvaluationReportAttested")
                ?? throw new InvalidOperationException("The structured evaluation-report attestation was not found.");
            var attestation = JsonSerializer.Deserialize<EvaluationReportAttestationPayload>(
                attestationEvent.PayloadJson, JsonOptions)
                ?? throw new InvalidOperationException("The evaluation-report attestation payload is invalid.");
            var file = await GetCurrentAcceptedEvaluationReportFileAsync(
                companyId, tenderNoticeId, attestation.FileProposalEventId, token);
            if (!string.Equals(file.Sha256, attestation.ReportSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The attested report digest no longer matches the accepted Section 69 file version.");
            if (!await IsEvaluationReportSnapshotCurrentAsync(companyId, tenderNoticeId, attestation, token))
                throw new InvalidOperationException("The evaluation scores, weights, eligible bid population or ranking changed after report preparation; prepare a new report version.");
            if (reviewerId == attestationEvent.ActorId)
                throw new InvalidOperationException("The evaluation-report submitter cannot review their own report.");
            if (!await _db.Users.AnyAsync(x => x.CompanyId == companyId && x.Id == reviewerId && x.IsActive, token))
                throw new InvalidOperationException("The evaluation-report reviewer must be an active user of the procuring company.");

            var tender = await _db.TenderNotices.FirstAsync(x =>
                x.CompanyId == companyId && x.Id == tenderNoticeId, token);
            var appointmentEvent = events.LastOrDefault(x =>
                x.EventType is "ProcurementEvaluationCommitteeAppointed" or "ProcurementEvaluationCommitteeAppointmentAmended");
            if (appointmentEvent != null)
            {
                var appointment = JsonSerializer.Deserialize<EvaluationCommitteeAppointmentPayload>(
                    appointmentEvent.PayloadJson, JsonOptions);
                if (appointment?.Members.Any(x => x.UserId == reviewerId) == true)
                    throw new InvalidOperationException("An evaluation committee member cannot independently review the committee's evaluation report.");
            }
            var pmuEvent = events.LastOrDefault(x => x.EventType == "ProcurementPmuEvaluationRouteRecorded");
            if (pmuEvent != null)
            {
                var pmu = JsonSerializer.Deserialize<PmuEvaluationRoutePayload>(pmuEvent.PayloadJson, JsonOptions);
                if (pmu?.PmuEvaluationMemberUserIds.Contains(reviewerId) == true)
                    throw new InvalidOperationException("A PMU evaluation participant cannot independently review the evaluation report.");
            }

            var payload = new EvaluationReportAttestationReviewPayload(1, attestationEventId,
                accepted, reviewReason.Trim(), reviewEvidenceReference.Trim());
            var retry = events.FirstOrDefault(x => x.IdempotencyKey == idempotencyKey);
            if (retry != null)
                return await AppendEventAsync(companyId, tenderNoticeId, "EvaluationReportAttestationReviewed",
                    payload, reviewerId, idempotencyKey, token);
            if (events.Any(x => x.EventType == "EvaluationReportAttestationReviewed" &&
                JsonSerializer.Deserialize<EvaluationReportAttestationReviewPayload>(x.PayloadJson, JsonOptions)?.AttestationEventId == attestationEventId))
                throw new InvalidOperationException("This evaluation-report attestation already has an immutable review decision.");
            _audit.Record(companyId, reviewerId, "Procurement.EvaluationReportAttestationReviewed", "PublicSector",
                nameof(TenderNotice), tenderNoticeId, null,
                new { AttestationEventId = attestationEventId, accepted, ReviewReason = payload.ReviewReason });
            return await AppendEventAsync(companyId, tenderNoticeId, "EvaluationReportAttestationReviewed",
                payload, reviewerId, idempotencyKey, token);
        }, ct);
    }

    /// <summary>Returns the precise award-gate status for the current report attestation.</summary>
    public async Task<ProcurementEvaluationReportAttestationResult> GetEvaluationReportAttestationStatusAsync(
        Guid companyId, Guid tenderNoticeId, Guid fileProposalEventId, string reportSha256,
        CancellationToken ct = default)
    {
        ProcurementFileRegisterResult file;
        try
        {
            file = await GetCurrentAcceptedEvaluationReportFileAsync(companyId, tenderNoticeId, fileProposalEventId, ct);
        }
        catch (InvalidOperationException ex)
        {
            return new ProcurementEvaluationReportAttestationResult(Guid.Empty, fileProposalEventId,
                reportSha256, "", Guid.Empty, 0, Guid.Empty, null, false, false, ex.Message);
        }
        if (!string.Equals(file.Sha256, reportSha256, StringComparison.OrdinalIgnoreCase))
            return new ProcurementEvaluationReportAttestationResult(Guid.Empty, fileProposalEventId,
                reportSha256, "", Guid.Empty, 0, Guid.Empty, null, false, false,
                "The accepted file digest differs from the requested report version.");

        var events = await GetEventsAsync(companyId, tenderNoticeId, ct);
        var attestationEvent = events.LastOrDefault(x => x.EventType == "EvaluationReportAttested" &&
            JsonSerializer.Deserialize<EvaluationReportAttestationPayload>(x.PayloadJson, JsonOptions)?.FileProposalEventId == fileProposalEventId);
        if (attestationEvent == null)
            return new ProcurementEvaluationReportAttestationResult(Guid.Empty, fileProposalEventId,
                reportSha256, "", Guid.Empty, 0, Guid.Empty, null, false, false,
                "No structured evaluation-report attestation exists for the current Section 69 file version.");
        var attestation = JsonSerializer.Deserialize<EvaluationReportAttestationPayload>(attestationEvent.PayloadJson, JsonOptions);
        if (attestation == null || attestation.BidSnapshots == null || !string.Equals(attestation.ReportSha256, reportSha256, StringComparison.OrdinalIgnoreCase))
            return new ProcurementEvaluationReportAttestationResult(attestationEvent.Id, fileProposalEventId,
                reportSha256, "", Guid.Empty, 0, attestationEvent.ActorId, null, false, false,
                "The report attestation payload or bound SHA-256 digest is invalid.");

        var reviewEvent = events.LastOrDefault(x => x.EventType == "EvaluationReportAttestationReviewed" &&
            JsonSerializer.Deserialize<EvaluationReportAttestationReviewPayload>(x.PayloadJson, JsonOptions)?.AttestationEventId == attestationEvent.Id);
        var review = reviewEvent == null ? null :
            JsonSerializer.Deserialize<EvaluationReportAttestationReviewPayload>(reviewEvent.PayloadJson, JsonOptions);
        if (reviewEvent == null || review == null)
            return new ProcurementEvaluationReportAttestationResult(attestationEvent.Id, fileProposalEventId,
                reportSha256, attestation.CriteriaVersion, attestation.RecommendedVendorId,
                attestation.BidSnapshots.Count, attestationEvent.ActorId, null, false, false,
                "The structured evaluation-report attestation has not received an independent review.");
        if (!review.Accepted || reviewEvent.ActorId == attestationEvent.ActorId)
            return new ProcurementEvaluationReportAttestationResult(attestationEvent.Id, fileProposalEventId,
                reportSha256, attestation.CriteriaVersion, attestation.RecommendedVendorId,
                attestation.BidSnapshots.Count, attestationEvent.ActorId, reviewEvent.ActorId, false, false,
                review.Accepted ? "The report reviewer is not independent of the submitter." : "The independent reviewer rejected the evaluation-report attestation.");

        var snapshotCurrent = await IsEvaluationReportSnapshotCurrentAsync(companyId, tenderNoticeId, attestation, ct);
        return new ProcurementEvaluationReportAttestationResult(attestationEvent.Id, fileProposalEventId,
            reportSha256, attestation.CriteriaVersion, attestation.RecommendedVendorId,
            attestation.BidSnapshots.Count, attestationEvent.ActorId, reviewEvent.ActorId,
            true, snapshotCurrent, snapshotCurrent ? null :
                "The eligible-bid population, bid price, submission time, score or locked evaluation weights changed after the report was attested.");
    }

    /// <summary>True only when the accepted report, independent review and server-side bid snapshot remain current.</summary>
    public async Task<bool> HasAcceptedCurrentEvaluationReportAttestationAsync(
        Guid companyId, Guid tenderNoticeId, Guid fileProposalEventId, string reportSha256,
        CancellationToken ct = default)
    {
        var status = await GetEvaluationReportAttestationStatusAsync(
            companyId, tenderNoticeId, fileProposalEventId, reportSha256, ct);
        return status.Accepted && status.SnapshotCurrent;
    }

    private async Task<ProcurementFileRegisterResult> GetCurrentAcceptedEvaluationReportFileAsync(
        Guid companyId, Guid tenderNoticeId, Guid fileProposalEventId, CancellationToken ct)
    {
        var files = await GetProcurementFileRegisterAsync(companyId, tenderNoticeId, ct);
        var file = files.SingleOrDefault(x => x.ProposalEventId == fileProposalEventId &&
            x.DocumentType == "EvaluationReport");
        if (file == null || file.Status != "Accepted" || file.Disposed || file.UnderLegalHold)
            throw new InvalidOperationException("The evaluation report must be the independently accepted, retained and non-held Section 69 file version.");
        var today = DateOnly.FromDateTime(_utcNow().AddHours(2)); // Zimbabwe legal-record date, aligned with disposal eligibility.
        if (!file.RetentionExpiresOn.HasValue)
            throw new InvalidOperationException("No effective retention schedule applies to this evaluation-report file version.");
        if (file.RetentionExpiresOn.Value <= today)
            throw new InvalidOperationException($"The evaluation report's retention expired on {file.RetentionExpiresOn.Value:yyyy-MM-dd}; the Zimbabwe legal-record date is {today:yyyy-MM-dd}.");
        var latest = files.Where(x => x.DocumentType == "EvaluationReport" &&
                string.Equals(x.DocumentReference, file.DocumentReference, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x => x.VersionNumber).FirstOrDefault();
        if (latest?.ProposalEventId != fileProposalEventId)
            throw new InvalidOperationException("Only the latest accepted version of an evaluation report can be attested.");

        // Re-fetch and re-hash the retained bytes at every attestation/review/status gate.
        // The digest captured at proposal time is not proof that a mutable external object
        // still contains the same report when an award decision is being made.
        var events = await GetEventsAsync(companyId, tenderNoticeId, ct);
        var proposalEvent = events.SingleOrDefault(x =>
            x.Id == fileProposalEventId && x.EventType == "ProcurementFileProposed")
            ?? throw new InvalidOperationException("The evaluation-report file proposal event is missing.");
        var proposal = JsonSerializer.Deserialize<ProcurementFileProposalPayload>(
            proposalEvent.PayloadJson, JsonOptions)
            ?? throw new InvalidOperationException("The evaluation-report file proposal payload is invalid.");
        var verification = await _procurementStorageVerifiers.VerifyAsync(
            proposal.StorageProviderCode ?? string.Empty,
            new ProcurementDocumentStorageVerificationRequest(companyId, tenderNoticeId,
                proposal.DocumentReference, proposal.VersionNumber, proposal.StorageEvidenceReference,
                proposal.Sha256), ct);
        if (verification.StoredByteLength != proposal.StoredByteLength ||
            !string.Equals(verification.EvidenceReference, proposal.StorageVerificationEvidenceReference,
                StringComparison.Ordinal))
            throw new InvalidOperationException("The retained evaluation-report bytes or storage verification evidence changed after file acceptance.");
        return file;
    }

    private async Task<IReadOnlyList<EvaluationReportBidSnapshot>> BuildEvaluationReportBidSnapshotAsync(
        Guid companyId, Guid tenderNoticeId, CancellationToken ct)
    {
        var setting = await _db.CompanySettings.FirstOrDefaultAsync(x =>
            x.CompanyId == companyId && x.Key == $"tender.evaluation.weights:{tenderNoticeId:N}", ct)
            ?? throw new InvalidOperationException("The tender has no locked evaluation criteria weights.");
        EvaluationReportWeights? weights;
        try { weights = JsonSerializer.Deserialize<EvaluationReportWeights>(setting.Value); }
        catch (JsonException) { throw new InvalidOperationException("The locked evaluation criteria weights are invalid."); }
        if (weights == null || weights.Price < 0 || weights.Technical < 0 || weights.LocalContent < 0 ||
            Math.Abs(weights.Price + weights.Technical + weights.LocalContent - 1m) > 0.0001m)
            throw new InvalidOperationException("The locked evaluation criteria weights are invalid or do not total 100%.");
        var bids = await _db.TenderBids.Where(x => x.CompanyId == companyId &&
            x.TenderNoticeId == tenderNoticeId && !x.IsLateRejected)
            .OrderBy(x => x.Id).ToListAsync(ct);
        if (bids.Count == 0 || bids.Any(x => x.TotalScore <= 0))
            throw new InvalidOperationException("Every eligible bid must have a completed evaluation score before the report can be attested.");

        var scheduleRow = await _db.CompanySettings.AsNoTracking().SingleOrDefaultAsync(x =>
            x.CompanyId == companyId && x.Key == $"procurement.tender.schedule:{tenderNoticeId:N}", ct);
        var schedule = scheduleRow == null ? null :
            JsonSerializer.Deserialize<TenderProcurementScheduleDocument>(scheduleRow.Value, JsonOptions);
        var openingRow = await _db.CompanySettings.AsNoTracking().SingleOrDefaultAsync(x =>
            x.CompanyId == companyId && x.Key == $"procurement.tender.opening:{tenderNoticeId:N}", ct);
        var opening = openingRow == null ? null :
            JsonSerializer.Deserialize<TenderBidOpeningDocument>(openingRow.Value, JsonOptions);
        if (opening is { TenderNoticeId: var openingTenderId, BidEntries: null } &&
            openingTenderId == Guid.Empty)
            opening = null; // Legacy PMU/direct-evaluation sentinel: no public opening register.
        var estimateCurrency = schedule?.EstimateCurrency?.Trim().ToUpperInvariant();
        var openingEntries = opening?.BidEntries ?? Array.Empty<TenderBidOpeningEntry>();
        var hasDuplicateOpeningBidIds = openingEntries.GroupBy(x => x.BidId).Any(x => x.Count() > 1);
        var openingByBid = hasDuplicateOpeningBidIds ? null :
            openingEntries.ToDictionary(x => x.BidId);
        if (string.IsNullOrWhiteSpace(estimateCurrency) ||
            (opening != null && (opening.TenderNoticeId != tenderNoticeId || hasDuplicateOpeningBidIds ||
                openingByBid == null || openingByBid.Count != bids.Count ||
                !openingByBid.Keys.ToHashSet().SetEquals(bids.Select(x => x.Id)) ||
                bids.Any(b => !openingByBid.TryGetValue(b.Id, out var entry) ||
                    entry.VendorId != b.VendorId || entry.ReadOutAmount != b.PriceAmount ||
                    !string.Equals(entry.Currency?.Trim(), estimateCurrency, StringComparison.OrdinalIgnoreCase)))))
            throw new InvalidOperationException("The evaluation report cannot be attested because the bid currency and opening register do not reconcile to the approved tender estimate currency.");

        var snapshots = new List<EvaluationReportBidSnapshot>();
        foreach (var bid in bids)
        {
            var calculated = (bid.PriceScore * weights.Price) +
                (bid.TechnicalScore * weights.Technical) + (bid.LocalContentScore * weights.LocalContent);
            if (bid.TotalScore != calculated)
                throw new InvalidOperationException("A stored bid total does not reconcile to the locked evaluation criteria weights.");
            var currency = openingByBid != null && openingByBid.TryGetValue(bid.Id, out var openingEntry)
                ? openingEntry.Currency.Trim().ToUpperInvariant()
                : estimateCurrency;
            snapshots.Add(new EvaluationReportBidSnapshot(bid.Id, bid.VendorId, bid.PriceAmount, currency,
                DateTime.SpecifyKind(bid.SubmittedAt, DateTimeKind.Utc), bid.PriceScore,
                bid.TechnicalScore, bid.LocalContentScore, bid.TotalScore,
                weights.Price, weights.Technical, weights.LocalContent));
        }
        return snapshots;
    }

    private async Task<bool> IsEvaluationReportSnapshotCurrentAsync(Guid companyId,
        Guid tenderNoticeId, EvaluationReportAttestationPayload attestation, CancellationToken ct)
    {
        try
        {
            var current = await BuildEvaluationReportBidSnapshotAsync(companyId, tenderNoticeId, ct);
            var stored = attestation.BidSnapshots.OrderBy(x => x.BidId).ToArray();
            return stored.SequenceEqual(current.OrderBy(x => x.BidId));
        }
        catch (InvalidOperationException) { return false; }
    }

    public async Task<IReadOnlyList<ProcurementLifecycleEvent>> GetEventsAsync(
        Guid companyId, Guid tenderNoticeId, CancellationToken ct = default)
    {
        if (!await _db.TenderNotices.AnyAsync(x => x.CompanyId == companyId && x.Id == tenderNoticeId, ct))
            throw new InvalidOperationException("Tender notice not found.");
        var events = await _db.ProcurementLifecycleEvents.Where(x =>
                x.CompanyId == companyId && x.TenderNoticeId == tenderNoticeId)
            .OrderBy(x => x.Sequence).ToListAsync(ct);
        VerifyHashChain(events);
        return events;
    }

    private async Task<ProcurementLifecycleEvent> AppendEventAsync<TPayload>(
        Guid companyId, Guid tenderNoticeId, string eventType, TPayload payload,
        Guid actorId, string idempotencyKey, CancellationToken ct, DateTime? occurredAt = null)
    {
        var payloadJson = JsonSerializer.Serialize(payload, JsonOptions);
        var existing = await _db.ProcurementLifecycleEvents.FirstOrDefaultAsync(x =>
            x.CompanyId == companyId && x.TenderNoticeId == tenderNoticeId &&
            x.IdempotencyKey == idempotencyKey, ct);
        if (existing != null)
        {
            if (existing.EventType != eventType || existing.ActorId != actorId ||
                !string.Equals(existing.PayloadJson, payloadJson, StringComparison.Ordinal))
                throw new InvalidOperationException("The idempotency key conflicts with an existing event actor or payload.");
            return existing;
        }

        var priorEvents = await _db.ProcurementLifecycleEvents.Where(x =>
                x.CompanyId == companyId && x.TenderNoticeId == tenderNoticeId)
            .OrderBy(x => x.Sequence).ToListAsync(ct);
        VerifyHashChain(priorEvents);
        var last = priorEvents.LastOrDefault();
        var sequence = (last?.Sequence ?? 0) + 1;
        var previousHash = last?.EventHash ?? string.Empty;
        var eventAt = NormaliseEventTimestamp(occurredAt ?? _utcNow());
        var eventId = Guid.NewGuid();
        var canonical = string.Join("|", companyId.ToString("N"), tenderNoticeId.ToString("N"),
            sequence.ToString(System.Globalization.CultureInfo.InvariantCulture), eventType,
            eventAt.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            actorId.ToString("N"), idempotencyKey, payloadJson, previousHash);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
        var row = new ProcurementLifecycleEvent
        {
            Id = eventId, CompanyId = companyId, TenderNoticeId = tenderNoticeId,
            Sequence = sequence, EventType = eventType, EventAtUtc = DateTime.SpecifyKind(eventAt, DateTimeKind.Utc),
            ActorId = actorId, IdempotencyKey = idempotencyKey, PayloadJson = payloadJson,
            PreviousEventHash = previousHash, EventHash = hash, CreatedBy = actorId
        };
        _db.ProcurementLifecycleEvents.Add(row);
        await _db.SaveChangesAsync(ct);
        return row;
    }

    private static bool RecipientsMatch(
        IReadOnlyList<ProposedAwardRecipient> stored,
        IReadOnlyList<ProposedAwardRecipient> requested)
    {
        if (stored.Count != requested.Count) return false;
        var left = stored.OrderBy(x => x.VendorId).ToArray();
        var right = requested.OrderBy(x => x.VendorId).ToArray();
        for (var i = 0; i < left.Length; i++)
        {
            if (left[i].VendorId != right[i].VendorId ||
                !string.Equals(left[i].DeliveryAddress?.Trim(), right[i].DeliveryAddress?.Trim(), StringComparison.Ordinal) ||
                !string.Equals(left[i].DeliveryEvidenceReference?.Trim(), right[i].DeliveryEvidenceReference?.Trim(), StringComparison.Ordinal) ||
                !string.Equals(left[i].DeliveryStatus?.Trim(), right[i].DeliveryStatus?.Trim(), StringComparison.OrdinalIgnoreCase))
                return false;
        }
        return true;
    }

    private static void VerifyHashChain(IReadOnlyList<ProcurementLifecycleEvent> events)
    {
        var previousHash = string.Empty;
        long expectedSequence = 1;
        foreach (var row in events)
        {
            if (row.Sequence != expectedSequence || row.PreviousEventHash != previousHash)
                throw new InvalidOperationException("The procurement lifecycle event sequence or hash link is invalid.");
            var canonical = string.Join("|", row.CompanyId.ToString("N"), row.TenderNoticeId.ToString("N"),
                row.Sequence.ToString(System.Globalization.CultureInfo.InvariantCulture), row.EventType,
                row.EventAtUtc.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                row.ActorId.ToString("N"), row.IdempotencyKey, row.PayloadJson, row.PreviousEventHash);
            var expectedHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
            if (!CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(expectedHash), Encoding.ASCII.GetBytes(row.EventHash)))
                throw new InvalidOperationException("The procurement lifecycle event hash is invalid.");
            previousHash = row.EventHash;
            expectedSequence++;
        }
    }

    private sealed record EvaluationReportWeights(decimal Price, decimal Technical, decimal LocalContent);
    private sealed record EvaluationReportAttestationPayload(int SchemaVersion,
        Guid FileProposalEventId, string ReportSha256, string CriteriaVersion,
        string CriteriaEvidenceReference, string ResponsivenessAssessmentEvidenceReference,
        string ArithmeticCorrectionsEvidenceReference, string CurrencyConversionEvidenceReference,
        string SignatureEvidenceReference, Guid RecommendedVendorId,
        IReadOnlyList<EvaluationReportBidSnapshot> BidSnapshots);
    private sealed record EvaluationReportAttestationReviewPayload(int SchemaVersion,
        Guid AttestationEventId, bool Accepted, string ReviewReason, string ReviewEvidenceReference);

    private sealed record ProcurementFileProposalPayload(int SchemaVersion, string DocumentType,
        string DocumentReference, string Title, int VersionNumber, string Sha256, DateOnly DocumentDate,
        string Confidentiality, string RetentionScheduleReference, string StorageEvidenceReference,
        string? StorageProviderCode = null, string? StorageVerificationEvidenceReference = null,
        long StoredByteLength = 0);
    private sealed record ProcurementRetentionSchedulePayload(int SchemaVersion, string ScheduleReference,
        string DocumentType, int RetentionDays, DateOnly EffectiveFrom, DateOnly? EffectiveTo,
        string LegalAuthorityReference, string AuthorityEvidenceReference);
    private sealed record ProcurementLegalHoldPayload(int SchemaVersion, string HoldReference,
        string Reason, string AuthorityEvidenceReference, string? DocumentReference);
    private sealed record ProcurementFileDisposalPayload(int SchemaVersion, Guid ProposalEventId,
        string DocumentReference, int VersionNumber, string Sha256, long StoredByteLength,
        string StorageEvidenceReference, string Reason, string AuthorityEvidenceReference);
    private sealed record ProcurementFileReviewPayload(int SchemaVersion, Guid ProposalEventId,
        bool Accepted, string ReviewReason, string ReviewerAuthorityEvidenceReference);

    private sealed record EvaluationCommitteeAppointmentPayload(int SchemaVersion,
        string AppointmentReference, string AppointmentDocumentSha256, DateOnly AppointmentDate,
        string AppointingOfficerAuthorityEvidenceReference, decimal EstimatedPriceUsd,
        decimal CommitteeThresholdUsd, IReadOnlyList<ProcurementEvaluationCommitteeMember> Members,
        Guid? SupersedesAppointmentEventId = null, string? AmendmentReason = null);
    private sealed record CommitteeMemberRecusalPayload(int SchemaVersion, Guid MemberUserId,
        string Reason, string ConflictDeclarationEvidenceReference, string RecusalEvidenceReference,
        string AccountingOfficerAuthorityEvidenceReference);
    private async Task ValidateEvaluationCommitteeRosterAsync(
        Guid companyId, IReadOnlyList<ProcurementEvaluationCommitteeMember> members,
        Guid actorId, IReadOnlySet<Guid> previouslyRecusedIds, CancellationToken ct)
    {
        if (members.Count < 4 || members.Any(x => x.UserId == Guid.Empty ||
            string.IsNullOrWhiteSpace(x.FullName) || string.IsNullOrWhiteSpace(x.Role) ||
            string.IsNullOrWhiteSpace(x.ExpertiseArea) ||
            string.IsNullOrWhiteSpace(x.ConflictDeclarationEvidenceReference) ||
            string.IsNullOrWhiteSpace(x.AppointmentEvidenceReference)) ||
            members.Select(x => x.UserId).Distinct().Count() != members.Count)
            throw new InvalidOperationException("The amended roster must contain at least four distinct, identified members with appointment and conflict-declaration evidence.");
        if (!HasValidCommitteeComposition(members))
            throw new InvalidOperationException("The amended roster must preserve the section 18 non-voting PMU adviser and at least three distinct voting members with the required expertise.");
        if (members.Any(x => x.ConflictDeclared &&
            (x.HasVotingRights || string.IsNullOrWhiteSpace(x.RecusalEvidenceReference))))
            throw new InvalidOperationException("A member who declares a conflict must be recused from voting and must have recusal evidence recorded.");
        if (members.Any(x => previouslyRecusedIds.Contains(x.UserId)))
            throw new InvalidOperationException("A previously recused member cannot be reinstated in a later committee appointment for this procurement.");
        var memberIds = members.Select(x => x.UserId).ToArray();
        var activeMembers = await _db.Users.Where(x => x.CompanyId == companyId &&
            memberIds.Contains(x.Id) && x.IsActive).Select(x => x.Id).ToListAsync(ct);
        if (activeMembers.Count != memberIds.Length)
            throw new InvalidOperationException("Every amended committee member must be an active user of the procuring company.");
        if (memberIds.Contains(actorId))
            throw new InvalidOperationException("The appointing accounting officer must be independent of the amended committee roster.");
        if (!await _db.Users.AnyAsync(x => x.CompanyId == companyId && x.Id == actorId && x.IsActive, ct))
            throw new InvalidOperationException("The appointing accounting officer must be an active user of the procuring company.");
    }

    private static bool HasValidCommitteeComposition(IReadOnlyList<ProcurementEvaluationCommitteeMember> members)
    {
        var pmuAdvisers = members.Where(x => x.IsPmuAdviser).ToList();
        var votingMembers = members.Where(x => x.HasVotingRights && !x.IsPmuAdviser && !x.ConflictDeclared).ToList();
        if (pmuAdvisers.Count != 1 || pmuAdvisers[0].HasVotingRights) return false;
        var technicalMember = votingMembers.FirstOrDefault(x => x.IsRequirementsOrTechnicalSpecificationsExpert);
        var financialMember = votingMembers.FirstOrDefault(x => x.IsFinancialOfficer &&
            (technicalMember == null || x.UserId != technicalMember.UserId));
        var additionalExpert = votingMembers.FirstOrDefault(x => x.IsAdditionalExpertiseMember &&
            (technicalMember == null || x.UserId != technicalMember.UserId) &&
            (financialMember == null || x.UserId != financialMember.UserId) &&
            new[] { "technical", "legal", "financial", "commercial" }.Contains(
                x.ExpertiseArea.Trim(), StringComparer.OrdinalIgnoreCase));
        return votingMembers.Count >= 3 && technicalMember != null &&
            financialMember != null && additionalExpert != null;
    }

    private sealed record PmuEvaluationRoutePayload(int SchemaVersion, string PmuUnitReference,
        string EvaluationBasisReference, string AccountingOfficerAuthorityEvidenceReference,
        decimal EstimatedPriceUsd, decimal CommitteeThresholdUsd,
        IReadOnlyList<Guid> PmuEvaluationMemberUserIds);

    private sealed record OpeningMinutesRequestPayload(int SchemaVersion, Guid RequestingVendorId,
        string RequestReference, DateTime ReceivedAtUtc, string EvidenceReference, string OriginalMinutesEvidenceReference);
    private sealed record OpeningMinutesFulfilmentPayload(int SchemaVersion, Guid RequestEventId,
        DateTime SuppliedAtUtc, string ResponseReference, string EvidenceReference);

    private sealed record ProcurementChallengePayload(int SchemaVersion, Guid ChallengingVendorId,
        string ChallengeReference, DateTime FiledAtUtc, string Grounds, string EvidenceReference);
    private sealed record ChallengeDeterminationPayload(int SchemaVersion, Guid ChallengeEventId,
        bool SuspendsExecution, string DeterminationReason, string AuthorityEvidenceReference);
    private sealed record ChallengeHoldLiftedPayload(int SchemaVersion, Guid ChallengeEventId,
        string LiftReason, string AuthorityEvidenceReference);

    private sealed record InformationRequestPayload(int SchemaVersion, Guid RequestingVendorId,
        string RequestReference, DateTime ReceivedAtUtc, string EvidenceReference);
    private sealed record InformationRequestDeterminationPayload(int SchemaVersion, Guid RequestEventId,
        bool ExtendsStandstill, string DeterminationReason, string AuthorityEvidenceReference);
    private sealed record InformationResponsePayload(int SchemaVersion, Guid RequestEventId,
        DateTime SuppliedAtUtc, string ResponseReference, string EvidenceReference);

    private sealed record NoticePayload(int SchemaVersion, Guid WinningBidId, Guid WinningVendorId,
        string NoticeReference, DateOnly IssuedDateZimbabwe, DateOnly MinimumExpiryDate,
        IReadOnlyList<ZimbabweProcurementCalendarVersion> CalendarVersions,
        IReadOnlyList<ProposedAwardRecipient> Recipients);

    private sealed record StandstillPayload(int SchemaVersion, Guid NoticeEventId,
        DateOnly MinimumExpiryDate, int MinimumWorkingDays,
        IReadOnlyList<ZimbabweProcurementCalendarVersion> CalendarVersions);
}
