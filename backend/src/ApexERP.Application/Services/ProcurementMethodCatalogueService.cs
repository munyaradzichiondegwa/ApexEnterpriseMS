using System.Security.Cryptography;
using System.Text.Json;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services;

public sealed record ProcurementMethodDocumentVersion(
    string MethodCode, string MethodName, string ProcurementCategory, string ProcurementScope,
    int Version, int MinimumWorkingDays, string StandardDocumentReference,
    string StandardDocumentVersion, string StandardDocumentSha256,
    string LegalAuthorityReference, string SourceEvidenceReference,
    DateOnly EffectiveFrom, DateOnly? EffectiveTo, string Status,
    Guid CreatedBy, DateTime CreatedAtUtc, Guid? ApprovedBy, DateTime? ApprovedAtUtc,
    string IdempotencyKey, string? ApprovalEvidenceReference = null);

public sealed class ProcurementMethodCatalogueService
{
    private const string KeyPrefix = "procurement.method.catalogue:";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly ApexErpDbContext _db;
    private readonly AuditService _audit;
    private readonly Func<DateTime> _utcNow;

    public ProcurementMethodCatalogueService(ApexErpDbContext db, AuditService? audit = null,
        Func<DateTime>? utcNow = null)
    {
        _db = db;
        _audit = audit ?? new AuditService(db);
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    public async Task<IReadOnlyList<ProcurementMethodDocumentVersion>> ListAsync(
        Guid companyId, CancellationToken ct = default)
    {
        var rows = await _db.CompanySettings.AsNoTracking()
            .Where(x => x.CompanyId == companyId && x.Key.StartsWith(KeyPrefix))
            .OrderBy(x => x.Key).ToListAsync(ct);
        return rows.Select(Deserialize).OrderBy(x => x.MethodCode, StringComparer.Ordinal)
            .ThenByDescending(x => x.Version).ToArray();
    }

    public Task<ProcurementMethodDocumentVersion> CreateDraftAsync(
        Guid companyId, string methodCode, string methodName, string procurementCategory,
        string procurementScope, int minimumWorkingDays, string standardDocumentReference,
        string standardDocumentVersion, string standardDocumentSha256,
        string legalAuthorityReference, string sourceEvidenceReference,
        DateOnly effectiveFrom, DateOnly? effectiveTo, Guid actorId,
        string idempotencyKey, CancellationToken ct = default)
    {
        ValidateDraft(companyId, methodCode, methodName, procurementCategory, procurementScope,
            minimumWorkingDays, standardDocumentReference, standardDocumentVersion,
            standardDocumentSha256, legalAuthorityReference, sourceEvidenceReference,
            effectiveFrom, effectiveTo, actorId, idempotencyKey);

        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-method-catalogue:{companyId:N}", token);
            var existing = await _db.CompanySettings.Where(x => x.CompanyId == companyId &&
                x.Key.StartsWith(KeyPrefix)).ToListAsync(token);
            var replay = existing.Select(Deserialize).FirstOrDefault(x =>
                string.Equals(x.IdempotencyKey, idempotencyKey.Trim(), StringComparison.Ordinal));
            if (replay != null)
            {
                var matches = replay.CreatedBy == actorId &&
                    replay.MethodCode == methodCode.Trim().ToUpperInvariant() &&
                    replay.MethodName == methodName.Trim() &&
                    replay.ProcurementCategory == procurementCategory.Trim() &&
                    replay.ProcurementScope == procurementScope.Trim() &&
                    replay.MinimumWorkingDays == minimumWorkingDays &&
                    replay.StandardDocumentReference == standardDocumentReference.Trim() &&
                    replay.StandardDocumentVersion == standardDocumentVersion.Trim() &&
                    replay.StandardDocumentSha256 == standardDocumentSha256.Trim().ToLowerInvariant() &&
                    replay.LegalAuthorityReference == legalAuthorityReference.Trim() &&
                    replay.SourceEvidenceReference == sourceEvidenceReference.Trim() &&
                    replay.EffectiveFrom == effectiveFrom && replay.EffectiveTo == effectiveTo;
                if (!matches)
                    throw new InvalidOperationException("The idempotency key was already used with a different procurement-method document payload.");
                return replay;
            }

            var code = methodCode.Trim().ToUpperInvariant();
            var versions = existing.Select(Deserialize).Where(x => x.MethodCode == code).ToList();
            var version = versions.Count == 0 ? 1 : checked(versions.Max(x => x.Version) + 1);
            var document = new ProcurementMethodDocumentVersion(code, methodName.Trim(),
                procurementCategory.Trim(), procurementScope.Trim(), version, minimumWorkingDays,
                standardDocumentReference.Trim(), standardDocumentVersion.Trim(),
                standardDocumentSha256.Trim().ToLowerInvariant(), legalAuthorityReference.Trim(),
                sourceEvidenceReference.Trim(), effectiveFrom, effectiveTo, "Draft", actorId,
                _utcNow().ToUniversalTime(), null, null, idempotencyKey.Trim());
            var setting = new CompanySetting
            {
                CompanyId = companyId, Key = SettingKey(code, version),
                Value = JsonSerializer.Serialize(document, JsonOptions), CreatedBy = actorId
            };
            _db.CompanySettings.Add(setting);
            _audit.Record(companyId, actorId, "Procurement.MethodDocumentDraftCreated",
                "PublicSector", nameof(CompanySetting), setting.Id, null, document);
            await _db.SaveChangesAsync(token);
            return document;
        }, ct);
    }

    public Task<ProcurementMethodDocumentVersion> ApproveAsync(
        Guid companyId, string methodCode, int version, string approvalEvidenceReference,
        Guid actorId, CancellationToken ct = default)
    {
        if (companyId == Guid.Empty || actorId == Guid.Empty || version < 1 ||
            string.IsNullOrWhiteSpace(methodCode) || string.IsNullOrWhiteSpace(approvalEvidenceReference))
            throw new InvalidOperationException("A company, method code, positive version, independent approver and approval evidence are required.");

        return _db.InTransactionAsync(async token =>
        {
            await _db.AcquireTransactionLockAsync($"procurement-method-catalogue:{companyId:N}", token);
            var row = await _db.CompanySettings.SingleOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Key == SettingKey(methodCode.Trim().ToUpperInvariant(), version), token)
                ?? throw new InvalidOperationException("The procurement method/document version was not found in this company.");
            var current = Deserialize(row);
            if (current.Status != "Draft")
            {
                if (current.Status == "Approved" && current.ApprovedBy == actorId &&
                    string.Equals(current.ApprovalEvidenceReference, approvalEvidenceReference.Trim(), StringComparison.Ordinal))
                    return current;
                throw new InvalidOperationException("The procurement method/document version is already decided; a replay must use the same approver and exact approval evidence.");
            }
            if (current.CreatedBy == actorId)
                throw new InvalidOperationException("The drafter cannot approve their own procurement method or standard bidding document.");
            var today = DateOnly.FromDateTime(_utcNow().AddHours(2));
            if (current.EffectiveTo.HasValue && current.EffectiveTo.Value < current.EffectiveFrom)
                throw new InvalidOperationException("The approved document effective period is invalid.");
            if (current.EffectiveTo.HasValue && current.EffectiveTo.Value < today)
                throw new InvalidOperationException("An expired standard bidding document cannot be approved for current use.");

            var approved = current with { Status = "Approved", ApprovedBy = actorId, ApprovedAtUtc = _utcNow().ToUniversalTime(), ApprovalEvidenceReference = approvalEvidenceReference.Trim() };
            row.Value = JsonSerializer.Serialize(approved, JsonOptions);
            _audit.Record(companyId, actorId, "Procurement.MethodDocumentApproved",
                "PublicSector", nameof(CompanySetting), row.Id, current,
                new { Document = approved, ApprovalEvidenceReference = approvalEvidenceReference.Trim() });
            await _db.SaveChangesAsync(token);
            return approved;
        }, ct);
    }

    public async Task<ProcurementMethodDocumentVersion> GetApprovedAsync(
        Guid companyId, string methodCode, int version, DateOnly procurementDate,
        CancellationToken ct = default)
    {
        var row = await _db.CompanySettings.AsNoTracking().SingleOrDefaultAsync(x =>
            x.CompanyId == companyId && x.Key == SettingKey(methodCode.Trim().ToUpperInvariant(), version), ct)
            ?? throw new InvalidOperationException("The selected procurement method and standard-document version are not registered for this company.");
        var document = Deserialize(row);
        if (document.Status != "Approved" || document.EffectiveFrom > procurementDate ||
            (document.EffectiveTo.HasValue && document.EffectiveTo.Value < procurementDate))
            throw new InvalidOperationException("The selected procurement method/document version is not approved and effective on the procurement date.");
        return document;
    }

    private static void ValidateDraft(Guid companyId, string methodCode, string methodName,
        string procurementCategory, string procurementScope, int minimumWorkingDays,
        string standardDocumentReference, string standardDocumentVersion, string standardDocumentSha256,
        string legalAuthorityReference, string sourceEvidenceReference, DateOnly effectiveFrom,
        DateOnly? effectiveTo, Guid actorId, string idempotencyKey)
    {
        if (companyId == Guid.Empty || actorId == Guid.Empty ||
            string.IsNullOrWhiteSpace(methodCode) || methodCode.Trim().Length > 60 ||
            methodCode.Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_')) ||
            string.IsNullOrWhiteSpace(methodName) || methodName.Trim().Length > 160 ||
            string.IsNullOrWhiteSpace(procurementCategory) || string.IsNullOrWhiteSpace(procurementScope) ||
            minimumWorkingDays is < 1 or > 365 ||
            string.IsNullOrWhiteSpace(standardDocumentReference) || string.IsNullOrWhiteSpace(standardDocumentVersion) ||
            string.IsNullOrWhiteSpace(standardDocumentSha256) || standardDocumentSha256.Length != 64 || !standardDocumentSha256.All(Uri.IsHexDigit) ||
            string.IsNullOrWhiteSpace(legalAuthorityReference) || string.IsNullOrWhiteSpace(sourceEvidenceReference) ||
            effectiveFrom == default || (effectiveTo.HasValue && effectiveTo.Value < effectiveFrom) ||
            string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Trim().Length > 160)
            throw new InvalidOperationException("A complete method-specific working-day rule, versioned standard document, SHA-256 digest, legal source, evidence reference, effective period and idempotency key are required.");
    }

    private static string SettingKey(string code, int version) => $"{KeyPrefix}{code}:{version:D6}";
    private static ProcurementMethodDocumentVersion Deserialize(CompanySetting row) =>
        JsonSerializer.Deserialize<ProcurementMethodDocumentVersion>(row.Value, JsonOptions)
        ?? throw new InvalidOperationException("A stored procurement method/document catalogue record is invalid.");
}
