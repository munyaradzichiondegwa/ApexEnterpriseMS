using System.Security.Cryptography;
using ApexERP.Application.Security;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services;

/// <summary>
/// First-party DMS adapter backed by the tenant-scoped, content-addressed evidence repository.
/// The evidence row is re-read for every verification; client hashes and URLs are never trusted.
/// </summary>
public sealed class ApexEvidenceProcurementDocumentStorageVerifier : IProcurementDocumentStorageVerifier
{
    private readonly ApexErpDbContext _db;
    public const string Code = "APEX-EVIDENCE";
    public string ProviderCode => Code;

    public ApexEvidenceProcurementDocumentStorageVerifier(ApexErpDbContext db) => _db = db;

    public async Task<ProcurementDocumentStorageVerificationResult> VerifyAsync(
        ProcurementDocumentStorageVerificationRequest request, CancellationToken ct)
    {
        if (request.CompanyId == Guid.Empty || request.TenderNoticeId == Guid.Empty ||
            !Guid.TryParse(request.StorageEvidenceReference, out var evidenceId))
            return new(false, Code, string.Empty, 0, string.Empty, "The DMS evidence reference must identify a stored evidence object.");

        var evidence = await _db.AuditEvidenceReferences.AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == evidenceId && x.CompanyId == request.CompanyId &&
            x.EntityType == nameof(TenderNotice) && x.EntityId == request.TenderNoticeId, ct);
        if (evidence == null || evidence.Content.Length == 0)
            return new(false, Code, string.Empty, 0, string.Empty, "The retained document object was not found in this company's tender evidence repository.");

        var digest = Convert.ToHexString(SHA256.HashData(evidence.Content)).ToLowerInvariant();
        if (evidence.SizeBytes != evidence.Content.LongLength ||
            !string.Equals(evidence.Sha256, digest, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(digest, request.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
            return new(false, Code, digest, evidence.Content.LongLength, evidence.Id.ToString("D"),
                "The stored procurement document failed its size or SHA-256 integrity check.");

        var expectedDescription = $"procurement-document:{request.DocumentReference}:{request.VersionNumber}";
        if (!string.Equals(evidence.Description, expectedDescription, StringComparison.Ordinal))
            return new(false, Code, digest, evidence.Content.LongLength, evidence.Id.ToString("D"),
                "The stored object is not bound to the requested procurement document reference and version.");

        return new(true, Code, digest, evidence.Content.LongLength, evidence.Id.ToString("D"),
            "Stored tender evidence was re-read and its SHA-256 and byte length were verified.");
    }
}

/// <summary>
/// First-party authority adapter: verifies a tender-scoped evidence object and the actor's
/// active procurement-evidence permission or a current, unrevoked delegation from a holder.
/// This verifies ApexERP's internal delegated authority, not an external statutory registry.
/// </summary>
public sealed class ApexEvidenceProcurementAuthorityVerifier : IProcurementAuthorityEvidenceVerifier
{
    private readonly ApexErpDbContext _db;
    private readonly Func<DateTime> _utcNow;
    public const string Code = "APEX-EVIDENCE-AUTHORITY";
    public string ProviderCode => Code;

    public ApexEvidenceProcurementAuthorityVerifier(ApexErpDbContext db, Func<DateTime>? utcNow = null)
    {
        _db = db;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    public async Task<ProcurementAuthorityEvidenceVerificationResult> VerifyAsync(
        ProcurementAuthorityEvidenceVerificationRequest request, CancellationToken ct)
    {
        if (!Guid.TryParse(request.EvidenceReference, out var evidenceId))
            return new(false, Code, Guid.Empty, request.EvidenceReference, "Authority evidence must be a stored tender evidence identifier.");

        var evidence = await _db.AuditEvidenceReferences.AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == evidenceId && x.CompanyId == request.CompanyId &&
            x.EntityType == nameof(TenderNotice) && x.EntityId == request.TenderNoticeId &&
            x.Content.Length > 0, ct);
        if (evidence == null)
            return new(false, Code, Guid.Empty, request.EvidenceReference, "The authority evidence does not exist in this tender's evidence repository.");

        var digest = Convert.ToHexString(SHA256.HashData(evidence.Content));
        if (evidence.SizeBytes != evidence.Content.LongLength ||
            !string.Equals(digest, evidence.Sha256, StringComparison.OrdinalIgnoreCase))
            return new(false, Code, Guid.Empty, request.EvidenceReference, "The authority evidence failed its stored-content integrity check.");

        if (!string.Equals(evidence.Description, $"procurement-authority:{request.ActionCode}", StringComparison.Ordinal))
            return new(false, Code, Guid.Empty, request.EvidenceReference, "The evidence object is not designated for this exact procurement authority action.");

        var actor = await _db.Users.Include(x => x.Role).SingleOrDefaultAsync(x =>
            x.Id == request.ActorId && x.CompanyId == request.CompanyId && x.IsActive, ct);
        if (actor?.Role == null)
            return new(false, Code, Guid.Empty, request.EvidenceReference, "The acting officer is not an active member of this procuring company.");

        var required = Permissions.PublicSectorProcurementEvidenceVerify;
        var authorised = PermissionEvaluator.Has(actor.Role.PermissionsJson, required);
        if (!authorised)
        {
            var now = _utcNow();
            var delegations = await _db.ApprovalDelegations.Where(d =>
                d.CompanyId == request.CompanyId && d.DelegateUserId == request.ActorId &&
                d.RevokedAt == null && d.ValidFrom <= now && d.ValidTo >= now &&
                (d.EntityType == null || d.EntityType == request.ActionCode) &&
                // Emergency access is provisional until an independent post-use review is recorded.
                (!d.IsEmergency || (d.ReviewedBy.HasValue && d.ReviewedAt.HasValue &&
                    d.ReviewedBy.Value != request.ActorId))).ToListAsync(ct);
            foreach (var delegation in delegations)
            {
                if (delegation.IsEmergency)
                {
                    var emergencyReviewer = delegation.ReviewedBy.HasValue
                        ? await _db.Users.Include(x => x.Role).SingleOrDefaultAsync(x =>
                            x.Id == delegation.ReviewedBy.Value && x.CompanyId == request.CompanyId && x.IsActive, ct)
                        : null;
                    if (emergencyReviewer?.Role == null ||
                        !PermissionEvaluator.Has(emergencyReviewer.Role.PermissionsJson, Permissions.ControlsGovernanceApprove))
                        continue;
                }

                var delegator = await _db.Users.Include(x => x.Role).SingleOrDefaultAsync(x =>
                    x.Id == delegation.DelegatorUserId && x.CompanyId == request.CompanyId && x.IsActive, ct);
                if (delegator?.Role != null && PermissionEvaluator.Has(delegator.Role.PermissionsJson, required))
                {
                    authorised = true;
                    break;
                }
            }
        }

        return authorised
            ? new(true, Code, request.ActorId, request.EvidenceReference, "Tender evidence integrity and current internal procurement authority were verified.")
            : new(false, Code, Guid.Empty, request.EvidenceReference, "The acting officer has neither the required procurement-evidence permission nor a valid delegation from a permission holder.");
    }
}
