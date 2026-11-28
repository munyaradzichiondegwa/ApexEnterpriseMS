using ApexERP.Domain.Entities;

namespace ApexERP.Application.Services;

public sealed record BankStatementOriginVerificationRequest(
    Guid CompanyId,
    Guid BankAccountId,
    string SourceInstitution,
    string BankAccountReference,
    string StatementReference,
    DateTime PeriodStart,
    DateTime PeriodEnd,
    string Sha256,
    long ByteLength,
    ReadOnlyMemory<byte> OriginalBytes,
    string ProviderEvidenceReference);

public sealed record BankStatementOriginVerificationResult(
    bool IsVerified,
    string ProviderCode,
    string VerifiedSha256,
    string EvidenceReference,
    string Reason);

/// <summary>
/// Provider-specific adapters must authenticate to the bank or validate its signed response
/// server-side. They must attest to the exact statement SHA-256, account and statement identity.
/// </summary>
public interface IBankStatementOriginVerifier
{
    string ProviderCode { get; }
    BankStatementOriginAuthenticationMethod AuthenticationMethod { get; }
    Task<BankStatementOriginVerificationResult> VerifyAsync(
        BankStatementOriginVerificationRequest request, CancellationToken ct);
}

/// <summary>
/// Resolves explicitly registered provider adapters and fails closed when no adapter is
/// configured. No caller-supplied "verified" flag is accepted by this registry.
/// </summary>
public sealed class BankStatementOriginVerifierRegistry
{
    private readonly IReadOnlyDictionary<(string ProviderCode, BankStatementOriginAuthenticationMethod Method),
        IBankStatementOriginVerifier> _verifiers;

    public BankStatementOriginVerifierRegistry(IEnumerable<IBankStatementOriginVerifier> verifiers)
    {
        var items = verifiers.ToList();
        var duplicates = items.GroupBy(x => (x.ProviderCode.Trim().ToUpperInvariant(), x.AuthenticationMethod))
            .Where(x => x.Count() > 1).ToList();
        if (duplicates.Count > 0)
            throw new InvalidOperationException("Bank statement origin verifier provider codes and authentication methods must be unique.");
        _verifiers = items.ToDictionary(
            x => (x.ProviderCode.Trim().ToUpperInvariant(), x.AuthenticationMethod), x => x);
    }

    public IReadOnlyList<(string ProviderCode, BankStatementOriginAuthenticationMethod Method)> GetConfiguredProviders() =>
        _verifiers.Keys.Select(x => (x.ProviderCode, x.Method)).OrderBy(x => x.ProviderCode).ToList();

    public async Task<BankStatementOriginVerificationResult> VerifyAsync(
        string providerCode, BankStatementOriginAuthenticationMethod method,
        BankStatementOriginVerificationRequest request, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(providerCode) || providerCode.Trim().Length > 80)
            throw new ArgumentException("A configured bank provider code is required.", nameof(providerCode));
        if (method is not BankStatementOriginAuthenticationMethod.TrustedBankApi and
            not BankStatementOriginAuthenticationMethod.VerifiedDigitalSignature)
            throw new InvalidOperationException("Provider verification supports only trusted bank API or verified digital-signature methods.");
        if (string.IsNullOrWhiteSpace(request.ProviderEvidenceReference))
            throw new ArgumentException("A provider-side statement or verification reference is required.", nameof(request));
        var key = (providerCode.Trim().ToUpperInvariant(), method);
        if (!_verifiers.TryGetValue(key, out var verifier))
            throw new InvalidOperationException($"No server-side verifier is configured for bank provider '{providerCode}' and method '{method}'. Authentication remains disabled.");

        var result = await verifier.VerifyAsync(request, ct);
        if (!result.IsVerified)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(result.Reason)
                ? "The bank provider did not verify the statement origin." : result.Reason);
        if (!string.Equals(result.ProviderCode?.Trim(), verifier.ProviderCode.Trim(), StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(result.VerifiedSha256, request.Sha256, StringComparison.OrdinalIgnoreCase) ||
            string.IsNullOrWhiteSpace(result.EvidenceReference))
            throw new InvalidOperationException("The provider verification result does not attest to the exact imported statement digest and evidence reference.");
        return result with
        {
            ProviderCode = verifier.ProviderCode.Trim(),
            VerifiedSha256 = result.VerifiedSha256.ToLowerInvariant(),
            EvidenceReference = result.EvidenceReference.Trim()
        };
    }
}
