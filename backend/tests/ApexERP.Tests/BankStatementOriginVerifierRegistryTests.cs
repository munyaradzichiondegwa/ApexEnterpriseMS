using System.Security.Cryptography;
using ApexERP.Application.Services;
using ApexERP.Domain.Entities;
using Xunit;

namespace ApexERP.Tests;

public sealed class BankStatementOriginVerifierRegistryTests
{
    private static readonly byte[] StatementBytes = { 1, 2, 3 };
    private static string StatementDigest => Convert.ToHexString(SHA256.HashData(StatementBytes)).ToLowerInvariant();

    private static BankStatementOriginVerificationRequest Request(string? digest = null) =>
        new(Guid.NewGuid(), Guid.NewGuid(), "Test Bank", "ACC-001", "STMT-001",
            new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
            new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            digest ?? StatementDigest, StatementBytes.Length, StatementBytes, "provider-statement-id:STMT-001");

    [Fact]
    public async Task Registry_fails_closed_when_no_provider_adapter_is_registered()
    {
        var registry = new BankStatementOriginVerifierRegistry(Array.Empty<IBankStatementOriginVerifier>());

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            registry.VerifyAsync("TESTBANK", BankStatementOriginAuthenticationMethod.TrustedBankApi, Request()));

        Assert.Contains("No server-side verifier is configured", error.Message);
        Assert.Empty(registry.GetConfiguredProviders());
    }

    [Fact]
    public async Task Registry_accepts_only_a_provider_result_that_attests_to_the_exact_statement_digest()
    {
        var request = Request();
        var registry = new BankStatementOriginVerifierRegistry(new[]
        {
            new FakeVerifier("TESTBANK", BankStatementOriginAuthenticationMethod.TrustedBankApi, request.Sha256)
        });

        var result = await registry.VerifyAsync("testbank",
            BankStatementOriginAuthenticationMethod.TrustedBankApi, request);

        Assert.True(result.IsVerified);
        Assert.Equal("TESTBANK", result.ProviderCode);
        Assert.Equal(request.Sha256, result.VerifiedSha256);
        Assert.Equal("verified:STMT-001", result.EvidenceReference);
    }

    [Fact]
    public async Task Registry_rejects_provider_result_for_a_different_statement_digest()
    {
        var registry = new BankStatementOriginVerifierRegistry(new[]
        {
            new FakeVerifier("TESTBANK", BankStatementOriginAuthenticationMethod.TrustedBankApi, new string('b', 64))
        });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            registry.VerifyAsync("TESTBANK", BankStatementOriginAuthenticationMethod.TrustedBankApi, Request()));

        Assert.Contains("exact imported statement digest", error.Message);
    }

    [Fact]
    public void Registry_rejects_duplicate_provider_and_method_registrations()
    {
        var error = Assert.Throws<InvalidOperationException>(() =>
            new BankStatementOriginVerifierRegistry(new IBankStatementOriginVerifier[]
            {
                new FakeVerifier("TESTBANK", BankStatementOriginAuthenticationMethod.TrustedBankApi, StatementDigest),
                new FakeVerifier("testbank", BankStatementOriginAuthenticationMethod.TrustedBankApi, StatementDigest)
            }));

        Assert.Contains("must be unique", error.Message);
    }

    private sealed class FakeVerifier(
        string providerCode,
        BankStatementOriginAuthenticationMethod method,
        string digest) : IBankStatementOriginVerifier
    {
        public string ProviderCode => providerCode;
        public BankStatementOriginAuthenticationMethod AuthenticationMethod => method;

        public Task<BankStatementOriginVerificationResult> VerifyAsync(
            BankStatementOriginVerificationRequest request, CancellationToken ct) =>
            Task.FromResult(new BankStatementOriginVerificationResult(
                true, providerCode, digest, "verified:STMT-001", "Test verifier accepted the statement."));
    }
}
