using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services;

public sealed record ReportIssuanceEvent(
    Guid EventId, Guid CompanyId, string PackKind, string SnapshotHash, int Sequence,
    string Status, Guid ActorId, DateTime OccurredAtUtc, string? Note,
    string? PreviousEventHash, string EventHash);

public sealed record ReportIssuanceTimeline(
    Guid CompanyId, string PackKind, string SnapshotHash, string Status,
    Guid PreparedBy, Guid? ReviewedBy, Guid? ApprovedBy, Guid? PublishedBy,
    IReadOnlyList<ReportIssuanceEvent> Events);

/// <summary>
/// Append-only, hash-chained report issuance evidence. CompanySettings is reused as the
/// tenant-scoped persistence surface; database triggers protect every event row from mutation.
/// A pack cannot be approved or published while its accounting reconciliation is incomplete.
/// </summary>
public sealed class ReportIssuanceService
{
    private const string EventPrefix = "reporting.statement-pack-issuance-event.v1.";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly ApexErpDbContext _db;
    private readonly AuditService _audit;
    private readonly FinancialStatementSnapshotService _companySnapshots;
    private readonly GroupFinancialStatementSnapshotService _groupSnapshots;

    public ReportIssuanceService(
        ApexErpDbContext db, AuditService audit,
        FinancialStatementSnapshotService companySnapshots,
        GroupFinancialStatementSnapshotService groupSnapshots)
    {
        _db = db;
        _audit = audit;
        _companySnapshots = companySnapshots;
        _groupSnapshots = groupSnapshots;
    }

    public async Task<ReportIssuanceTimeline> PrepareAsync(
        Guid companyId, string packKind, string snapshotHash, Guid actorId, CancellationToken ct = default)
    {
        var snapshot = await VerifySnapshotAsync(companyId, packKind, snapshotHash, ct);
        return await _db.InTransactionAsync(async token =>
        {
            await LockAsync(companyId, packKind, snapshotHash, token);
            var events = await LoadEventsAsync(companyId, packKind, snapshotHash, token);
            if (events.Count > 0)
            {
                if (events[0].Status != "Prepared" || events[0].ActorId != snapshot.CreatedBy)
                    throw new InvalidOperationException("The stored issuance history does not match the immutable snapshot preparer.");
                return ToTimeline(companyId, packKind, snapshotHash, events);
            }
            if (actorId != snapshot.CreatedBy)
                throw new InvalidOperationException("The immutable snapshot preparer must originate its Prepared issuance event.");
            var prepared = NewEvent(companyId, packKind, snapshotHash, 1, "Prepared",
                actorId, "Immutable report snapshot sealed.", null);
            await AppendAsync(prepared, token);
            return ToTimeline(companyId, packKind, snapshotHash, [prepared]);
        }, ct);
    }

    public Task<ReportIssuanceTimeline> GetAsync(
        Guid companyId, string packKind, string snapshotHash, CancellationToken ct = default) =>
        LoadTimelineAsync(companyId, packKind, snapshotHash, ct);

    public Task<ReportIssuanceTimeline> ReviewAsync(
        Guid companyId, string packKind, string snapshotHash, Guid actorId, string note, CancellationToken ct = default) =>
        TransitionAsync(companyId, packKind, snapshotHash, actorId, note, "Prepared", "Reviewed", ct);

    public Task<ReportIssuanceTimeline> ApproveAsync(
        Guid companyId, string packKind, string snapshotHash, Guid actorId, string note, CancellationToken ct = default) =>
        TransitionAsync(companyId, packKind, snapshotHash, actorId, note, "Reviewed", "Approved", ct);

    public Task<ReportIssuanceTimeline> PublishAsync(
        Guid companyId, string packKind, string snapshotHash, Guid actorId, string authorityReference, CancellationToken ct = default) =>
        TransitionAsync(companyId, packKind, snapshotHash, actorId, authorityReference, "Approved", "Published", ct);

    private async Task<ReportIssuanceTimeline> TransitionAsync(
        Guid companyId, string packKind, string snapshotHash, Guid actorId, string note,
        string expectedStatus, string nextStatus, CancellationToken ct)
    {
        if (actorId == Guid.Empty) throw new InvalidOperationException("An authenticated actor is required.");
        if (string.IsNullOrWhiteSpace(note) || note.Trim().Length < 5)
            throw new InvalidOperationException("A reason or approval/publication reference of at least five characters is required.");
        var snapshot = await VerifySnapshotAsync(companyId, packKind, snapshotHash, ct);
        return await _db.InTransactionAsync(async token =>
        {
            await LockAsync(companyId, packKind, snapshotHash, token);
            var events = await LoadEventsAsync(companyId, packKind, snapshotHash, token);
            if (events.Count == 0)
                throw new InvalidOperationException("The report must be sealed and its Prepared event recorded before review.");
            var current = events[^1];
            if (current.Status == nextStatus && current.ActorId == actorId && current.Note == note.Trim())
                return ToTimeline(companyId, packKind, snapshotHash, events);
            if (current.Status != expectedStatus)
                throw new InvalidOperationException($"Only a {expectedStatus} report can move to {nextStatus}.");

            var preparer = events[0].ActorId;
            var reviewer = events.FirstOrDefault(x => x.Status == "Reviewed")?.ActorId;
            var approver = events.FirstOrDefault(x => x.Status == "Approved")?.ActorId;
            if (nextStatus == "Reviewed" && actorId == preparer)
                throw new InvalidOperationException("The report preparer cannot review their own report.");
            if (nextStatus == "Approved" && (actorId == preparer || actorId == reviewer))
                throw new InvalidOperationException("The preparer and reviewer cannot approve the report.");
            if (nextStatus == "Published" && (actorId == preparer || actorId == reviewer || actorId == approver))
                throw new InvalidOperationException("The preparer, reviewer and approver cannot publish the report.");
            if (nextStatus is "Approved" or "Published")
                EnsureAccountingPackIsApprovable(snapshot.ReportJson, packKind);

            var next = NewEvent(companyId, packKind, snapshotHash, events.Count + 1,
                nextStatus, actorId, note.Trim(), current.EventHash);
            await AppendAsync(next, token);
            return ToTimeline(companyId, packKind, snapshotHash, [.. events, next]);
        }, ct);
    }

    private async Task<ReportIssuanceTimeline> LoadTimelineAsync(
        Guid companyId, string packKind, string snapshotHash, CancellationToken ct)
    {
        await VerifySnapshotAsync(companyId, packKind, snapshotHash, ct);
        var events = await LoadEventsAsync(companyId, packKind, snapshotHash, ct);
        if (events.Count == 0)
            throw new InvalidOperationException("The report snapshot has no recorded issuance lifecycle. Reseal it to initialise the Prepared event.");
        return ToTimeline(companyId, packKind, snapshotHash, events);
    }

    private async Task<(Guid CreatedBy, string ReportJson)> VerifySnapshotAsync(
        Guid companyId, string packKind, string snapshotHash, CancellationToken ct)
    {
        if (companyId == Guid.Empty || string.IsNullOrWhiteSpace(snapshotHash) ||
            snapshotHash.Length != 64 || snapshotHash.Any(x => !Uri.IsHexDigit(x)))
            throw new InvalidOperationException("A valid company and SHA-256 report snapshot hash are required.");
        var normalized = snapshotHash.ToLowerInvariant();
        return packKind switch
        {
            "company" => await CompanySnapshotAsync(companyId, normalized, ct),
            "group" => await GroupSnapshotAsync(companyId, normalized, ct),
            _ => throw new InvalidOperationException("Pack kind must be company or group.")
        };
    }

    private async Task<(Guid CreatedBy, string ReportJson)> CompanySnapshotAsync(
        Guid companyId, string hash, CancellationToken ct)
    {
        var snapshot = await _companySnapshots.GetAsync(companyId, hash, ct)
            ?? throw new InvalidOperationException("The company statement snapshot was not found.");
        return (snapshot.CreatedBy, snapshot.ReportJson);
    }

    private async Task<(Guid CreatedBy, string ReportJson)> GroupSnapshotAsync(
        Guid companyId, string hash, CancellationToken ct)
    {
        var snapshot = await _groupSnapshots.GetAsync(companyId, hash, ct)
            ?? throw new InvalidOperationException("The group statement snapshot was not found.");
        return (snapshot.CreatedBy, snapshot.ReportJson);
    }

    private async Task LockAsync(Guid companyId, string packKind, string hash, CancellationToken ct) =>
        await _db.AcquireTransactionLockAsync($"report-issuance:{companyId:N}:{packKind}:{hash}", ct);

    private async Task<List<ReportIssuanceEvent>> LoadEventsAsync(
        Guid companyId, string packKind, string hash, CancellationToken ct)
    {
        var prefix = KeyPrefix(packKind, hash);
        var rows = await _db.CompanySettings.AsNoTracking()
            .Where(x => x.CompanyId == companyId && x.Key.StartsWith(prefix))
            .OrderBy(x => x.Key).ToListAsync(ct);
        var events = rows.Select(x => Deserialize(x.Value)).OrderBy(x => x.Sequence).ToList();
        string? previous = null;
        for (var index = 0; index < events.Count; index++)
        {
            var item = events[index];
            if (item.CompanyId != companyId || item.PackKind != packKind ||
                item.SnapshotHash != hash || item.Sequence != index + 1 ||
                item.PreviousEventHash != previous ||
                !string.Equals(item.EventHash, Hash(item), StringComparison.Ordinal) ||
                rows.All(row => row.Key != EventKey(item)))
                throw new InvalidOperationException("The report issuance event chain failed its scope, sequence or hash-integrity check.");
            previous = item.EventHash;
        }
        if (events.Count > 0 && (events[0].Status != "Prepared" ||
            events.Skip(1).Select(x => x.Status).Where((status, index) =>
                status != (index == 0 ? "Reviewed" : index == 1 ? "Approved" : "Published")).Any()))
            throw new InvalidOperationException("The report issuance event chain contains an invalid state transition.");
        return events;
    }

    private async Task AppendAsync(ReportIssuanceEvent item, CancellationToken ct)
    {
        _db.CompanySettings.Add(new CompanySetting
        {
            CompanyId = item.CompanyId,
            Key = EventKey(item),
            Value = JsonSerializer.Serialize(item, JsonOptions)
        });
        _audit.Record(item.CompanyId, item.ActorId, $"ReportIssuance.{item.Status}",
            item.PackKind == "group" ? "Group" : "Reporting",
            nameof(ReportIssuanceEvent), item.EventId, null,
            new { item.SnapshotHash, item.Sequence, item.Status, item.Note, item.PreviousEventHash, item.EventHash });
        await _db.SaveChangesAsync(ct);
    }

    private static ReportIssuanceEvent NewEvent(
        Guid companyId, string kind, string hash, int sequence, string status,
        Guid actorId, string? note, string? previousHash)
    {
        var item = new ReportIssuanceEvent(Guid.NewGuid(), companyId, kind, hash, sequence,
            status, actorId, DateTime.UtcNow, note, previousHash, string.Empty);
        return item with { EventHash = Hash(item) };
    }

    private static string Hash(ReportIssuanceEvent item)
    {
        var payload = JsonSerializer.Serialize(new
        {
            item.EventId, item.CompanyId, item.PackKind, item.SnapshotHash, item.Sequence,
            item.Status, item.ActorId, item.OccurredAtUtc, item.Note, item.PreviousEventHash
        }, JsonOptions);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
    }

    private static string KeyPrefix(string kind, string hash) => $"{EventPrefix}{kind}.{hash}.";
    private static string EventKey(ReportIssuanceEvent item) => KeyPrefix(item.PackKind, item.SnapshotHash) + item.Sequence.ToString("D4") + "." + item.EventHash;

    private static ReportIssuanceEvent Deserialize(string json) =>
        JsonSerializer.Deserialize<ReportIssuanceEvent>(json, JsonOptions)
        ?? throw new InvalidOperationException("A report issuance event is empty or invalid.");

    private static ReportIssuanceTimeline ToTimeline(
        Guid companyId, string kind, string hash, IReadOnlyList<ReportIssuanceEvent> events)
    {
        var prepared = events.First(x => x.Status == "Prepared");
        return new ReportIssuanceTimeline(companyId, kind, hash, events[^1].Status,
            prepared.ActorId,
            events.FirstOrDefault(x => x.Status == "Reviewed")?.ActorId,
            events.FirstOrDefault(x => x.Status == "Approved")?.ActorId,
            events.FirstOrDefault(x => x.Status == "Published")?.ActorId, events);
    }

    private static void EnsureAccountingPackIsApprovable(string reportJson, string kind)
    {
        using var document = JsonDocument.Parse(reportJson);
        var root = document.RootElement;
        var reconciliationComplete = kind == "group"
            ? root.TryGetProperty("reconciliation", out var groupReconciliation) &&
              groupReconciliation.TryGetProperty("isComplete", out var groupComplete) && groupComplete.GetBoolean() &&
              groupReconciliation.TryGetProperty("isNumericallyReconciled", out var groupNumerical) && groupNumerical.GetBoolean()
            : root.TryGetProperty("reconciliation", out var companyReconciliation) &&
              companyReconciliation.TryGetProperty("isReconciled", out var companyReconciled) && companyReconciled.GetBoolean();
        var reportingContext = root.TryGetProperty("reportingContext", out var context) ? context : default;
        var policyCoverageComplete = kind == "group"
            ? root.TryGetProperty("accountingPolicyConsistency", out var groupPolicy) &&
              groupPolicy.ValueKind == JsonValueKind.Object &&
              groupPolicy.TryGetProperty("policyConfigurationComplete", out var groupPolicyComplete) &&
              groupPolicyComplete.GetBoolean() &&
              ((groupPolicy.TryGetProperty("policiesConsistent", out var groupPoliciesConsistent) &&
                groupPoliciesConsistent.GetBoolean()) ||
               (groupPolicy.TryGetProperty("ungovernedDifferenceTopics", out var ungovernedDifferences) &&
                ungovernedDifferences.ValueKind == JsonValueKind.Array &&
                ungovernedDifferences.GetArrayLength() == 0))
            : reportingContext.ValueKind == JsonValueKind.Object &&
              reportingContext.TryGetProperty("accountingPolicyCoverage", out var coverage) &&
              coverage.ValueKind == JsonValueKind.Object &&
              coverage.TryGetProperty("coverageComplete", out var coverageComplete) && coverageComplete.GetBoolean();
        // Group snapshots carry an explicit pack-level disclosure/translation exception
        // register. Do not trust the numerical-completion flag alone: a caller could seal a
        // payload whose reconciliation booleans are true while statutory note limitations
        // remain unresolved. Require the immutable snapshot to record an empty limitation list.
        var groupLimitationsClear = true;
        if (kind == "group")
            groupLimitationsClear = root.TryGetProperty("completionLimitations", out var limitations) &&
                limitations.ValueKind == JsonValueKind.Array && limitations.GetArrayLength() == 0;
        var companyDisclosureLimitations = kind == "company"
            ? GetCompanyDisclosureLimitations(root)
            : Array.Empty<string>();
        var complete = reconciliationComplete && policyCoverageComplete && groupLimitationsClear &&
            companyDisclosureLimitations.Count == 0;
        if (!complete)
        {
            var disclosureDetail = companyDisclosureLimitations.Count == 0
                ? string.Empty
                : " Disclosure schedules: " + string.Join(" ", companyDisclosureLimitations);
            throw new InvalidOperationException("Approval and publication are blocked until all statement reconciliations, source exceptions, required disclosure limitations and effective-dated framework accounting policies are resolved for the reporting jurisdiction." + disclosureDetail);
        }
    }

    internal static IReadOnlyList<string> GetCompanyDisclosureLimitations(JsonElement root)
    {
        var limitations = new List<string>();
        if (!root.TryGetProperty("statementPack", out var statementPack) ||
            statementPack.ValueKind != JsonValueKind.Object ||
            !statementPack.TryGetProperty("notes", out var notes) ||
            notes.ValueKind != JsonValueKind.Object)
            return new[] { "The sealed company statement pack is missing its notes-to-financial-statements schedules." };

        if (!notes.TryGetProperty("financingLiabilityMovements", out var financingMovements) ||
            financingMovements.ValueKind != JsonValueKind.Array)
            limitations.Add("The IAS 7.44A–44E financing-liability movement schedule is missing.");
        else
        {
            foreach (var movement in financingMovements.EnumerateArray())
            {
                var reconciled = movement.TryGetProperty("isReconciled", out var isReconciled) &&
                    isReconciled.ValueKind == JsonValueKind.True;
                var requiresExplanation = movement.TryGetProperty("requiresOtherChangeExplanation", out var requiresOther) &&
                    requiresOther.ValueKind == JsonValueKind.True;
                if (!reconciled)
                    limitations.Add("A financing-liability movement does not reconcile to its posted ledger evidence.");
                if (requiresExplanation)
                    limitations.Add("A financing-liability non-cash movement still requires preparer explanation and independent review.");
            }
        }

        if (!notes.TryGetProperty("propertyPlantEquipment", out var ppeMovements) ||
            ppeMovements.ValueKind != JsonValueKind.Array)
            limitations.Add("The property, plant and equipment movement schedule is missing.");
        else if (ppeMovements.EnumerateArray().Any(x =>
            !x.TryGetProperty("isReconciled", out var isReconciled) ||
            isReconciled.ValueKind != JsonValueKind.True))
            limitations.Add("One or more PPE cost, depreciation or component-transfer movements do not reconcile.");

        if (!notes.TryGetProperty("supplierFinanceArrangements", out var supplierFinance) ||
            supplierFinance.ValueKind != JsonValueKind.Array)
            limitations.Add("The IAS 7.44F–44H supplier-finance disclosure schedule is missing.");
        else if (supplierFinance.EnumerateArray().Any(x =>
            !x.TryGetProperty("isComplete", out var isComplete) ||
            isComplete.ValueKind != JsonValueKind.True))
            limitations.Add("One or more registered supplier-finance arrangements have incomplete IAS 7.44H evidence.");

        return limitations.Distinct(StringComparer.Ordinal).ToArray();
    }
}
