using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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

public sealed class ProcurementLifecycleService
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly ApexErpDbContext _db;
    private readonly ZimbabweProcurementCalendarService _calendar;
    private readonly AuditService _audit;

    public ProcurementLifecycleService(ApexErpDbContext db,
        ZimbabweProcurementCalendarService calendar, AuditService? audit = null)
    {
        _db = db;
        _calendar = calendar;
        _audit = audit ?? new AuditService(db);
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

            var issuedAt = DateTime.UtcNow;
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
        var existing = await _db.ProcurementLifecycleEvents.FirstOrDefaultAsync(x =>
            x.CompanyId == companyId && x.TenderNoticeId == tenderNoticeId &&
            x.IdempotencyKey == idempotencyKey, ct);
        if (existing != null)
        {
            if (existing.EventType != eventType)
                throw new InvalidOperationException("The idempotency key conflicts with an existing event.");
            return existing;
        }

        var priorEvents = await _db.ProcurementLifecycleEvents.Where(x =>
                x.CompanyId == companyId && x.TenderNoticeId == tenderNoticeId)
            .OrderBy(x => x.Sequence).ToListAsync(ct);
        VerifyHashChain(priorEvents);
        var last = priorEvents.LastOrDefault();
        var sequence = (last?.Sequence ?? 0) + 1;
        var previousHash = last?.EventHash ?? string.Empty;
        var payloadJson = JsonSerializer.Serialize(payload, JsonOptions);
        var eventAt = occurredAt ?? DateTime.UtcNow;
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

    private sealed record NoticePayload(int SchemaVersion, Guid WinningBidId, Guid WinningVendorId,
        string NoticeReference, DateOnly IssuedDateZimbabwe, DateOnly MinimumExpiryDate,
        IReadOnlyList<ZimbabweProcurementCalendarVersion> CalendarVersions,
        IReadOnlyList<ProposedAwardRecipient> Recipients);

    private sealed record StandstillPayload(int SchemaVersion, Guid NoticeEventId,
        DateOnly MinimumExpiryDate, int MinimumWorkingDays,
        IReadOnlyList<ZimbabweProcurementCalendarVersion> CalendarVersions);
}
