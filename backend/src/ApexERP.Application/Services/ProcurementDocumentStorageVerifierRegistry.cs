using System.Security.Cryptography;

namespace ApexERP.Application.Services;

public sealed record ProcurementDocumentStorageVerificationRequest(
    Guid CompanyId, Guid TenderNoticeId, string DocumentReference, int VersionNumber,
    string StorageEvidenceReference, string ExpectedSha256);

public sealed record ProcurementDocumentStorageVerificationResult(
    bool IsVerified, string ProviderCode, string VerifiedSha256,
    long StoredByteLength, string EvidenceReference, string Reason);

/// <summary>
/// A storage adapter must retrieve the exact retained object from the configured DMS/object
/// store and calculate SHA-256 over the bytes returned by that store. A caller-supplied digest
/// or storage URI is never accepted as proof of stored-byte integrity.
/// </summary>
public interface IProcurementDocumentStorageVerifier
{
    string ProviderCode { get; }
    Task<ProcurementDocumentStorageVerificationResult> VerifyAsync(
        ProcurementDocumentStorageVerificationRequest request, CancellationToken ct);
}

/// <summary>Fail-closed registry for independently configured DMS/object-store adapters.</summary>
public sealed class ProcurementDocumentStorageVerifierRegistry
{
    private readonly IReadOnlyDictionary<string, IProcurementDocumentStorageVerifier> _providers;

    public ProcurementDocumentStorageVerifierRegistry(IEnumerable<IProcurementDocumentStorageVerifier>? providers = null)
    {
        var items = (providers ?? Array.Empty<IProcurementDocumentStorageVerifier>()).ToList();
        if (items.Any(x => string.IsNullOrWhiteSpace(x.ProviderCode) || x.ProviderCode.Trim().Length > 80))
            throw new InvalidOperationException("Every procurement storage verifier requires a valid provider code.");
        if (items.GroupBy(x => x.ProviderCode.Trim(), StringComparer.OrdinalIgnoreCase).Any(x => x.Count() > 1))
            throw new InvalidOperationException("Procurement storage verifier provider codes must be unique.");
        _providers = items.ToDictionary(x => x.ProviderCode.Trim(), StringComparer.OrdinalIgnoreCase);
    }

    public async Task<ProcurementDocumentStorageVerificationResult> VerifyAsync(
        string providerCode, ProcurementDocumentStorageVerificationRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(providerCode) ||
            !_providers.TryGetValue(providerCode.Trim(), out var provider))
            throw new InvalidOperationException("No server-side procurement document storage verifier is configured. Registration and acceptance are disabled until a DMS/object-store adapter is connected.");
        if (request.CompanyId == Guid.Empty || request.TenderNoticeId == Guid.Empty ||
            string.IsNullOrWhiteSpace(request.DocumentReference) || request.VersionNumber < 1 ||
            string.IsNullOrWhiteSpace(request.StorageEvidenceReference) || !IsSha256(request.ExpectedSha256))
            throw new InvalidOperationException("The storage verification request is incomplete or has an invalid digest.");

        var result = await provider.VerifyAsync(request, ct);
        if (!result.IsVerified || result.StoredByteLength <= 0 ||
            !string.Equals(result.ProviderCode?.Trim(), provider.ProviderCode.Trim(), StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(result.VerifiedSha256, request.ExpectedSha256, StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(result.EvidenceReference))
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(result.Reason)
                ? "The storage provider did not verify the exact retained document bytes." : result.Reason);
        return result with
        {
            ProviderCode = provider.ProviderCode.Trim(),
            VerifiedSha256 = result.VerifiedSha256.ToLowerInvariant(),
            EvidenceReference = result.EvidenceReference.Trim()
        };
    }

    private static bool IsSha256(string value) =>
        value.Length == 64 && value.All(Uri.IsHexDigit);
}
