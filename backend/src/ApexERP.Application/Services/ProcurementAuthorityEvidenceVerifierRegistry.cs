namespace ApexERP.Application.Services;

public sealed record ProcurementAuthorityEvidenceVerificationRequest(
    Guid CompanyId, Guid TenderNoticeId, Guid ActorId, string ActionCode, string EvidenceReference);

public sealed record ProcurementAuthorityEvidenceVerificationResult(
    bool IsVerified, string ProviderCode, Guid VerifiedActorId,
    string VerifiedEvidenceReference, string Reason);

/// <summary>
/// Adapter contract for independently validating a signatory/delegation or legal-authority
/// record against the organisation's authoritative identity, delegation or records system.
/// </summary>
public interface IProcurementAuthorityEvidenceVerifier
{
    string ProviderCode { get; }
    Task<ProcurementAuthorityEvidenceVerificationResult> VerifyAsync(
        ProcurementAuthorityEvidenceVerificationRequest request, CancellationToken ct);
}

/// <summary>Fails closed if no authoritative delegation/evidence verifier is configured.</summary>
public sealed class ProcurementAuthorityEvidenceVerifierRegistry
{
    private readonly IReadOnlyDictionary<string, IProcurementAuthorityEvidenceVerifier> _providers;

    public ProcurementAuthorityEvidenceVerifierRegistry(IEnumerable<IProcurementAuthorityEvidenceVerifier>? providers = null)
    {
        var items = (providers ?? Array.Empty<IProcurementAuthorityEvidenceVerifier>()).ToList();
        if (items.Any(x => string.IsNullOrWhiteSpace(x.ProviderCode) || x.ProviderCode.Trim().Length > 80) ||
            items.GroupBy(x => x.ProviderCode.Trim(), StringComparer.OrdinalIgnoreCase).Any(x => x.Count() > 1))
            throw new InvalidOperationException("Procurement authority verifier provider codes must be valid and unique.");
        _providers = items.ToDictionary(x => x.ProviderCode.Trim(), StringComparer.OrdinalIgnoreCase);
    }

    public async Task VerifyAsync(string providerCode, ProcurementAuthorityEvidenceVerificationRequest request,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(providerCode) || !_providers.TryGetValue(providerCode.Trim(), out var provider))
            throw new InvalidOperationException("No independent procurement authority-evidence verifier is configured. Authority-sensitive decisions remain disabled until an identity/delegation adapter is connected.");
        if (request.CompanyId == Guid.Empty || request.TenderNoticeId == Guid.Empty ||
            request.ActorId == Guid.Empty || string.IsNullOrWhiteSpace(request.ActionCode) ||
            string.IsNullOrWhiteSpace(request.EvidenceReference))
            throw new InvalidOperationException("The authority-evidence verification request is incomplete.");
        var result = await provider.VerifyAsync(request, ct);
        if (!result.IsVerified ||
            !string.Equals(result.ProviderCode?.Trim(), provider.ProviderCode.Trim(), StringComparison.OrdinalIgnoreCase) ||
            result.VerifiedActorId != request.ActorId ||
            !string.Equals(result.VerifiedEvidenceReference, request.EvidenceReference, StringComparison.Ordinal))
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(result.Reason)
                ? "The authority evidence does not independently authenticate the acting officer and exact evidence reference."
                : result.Reason);
    }
}
