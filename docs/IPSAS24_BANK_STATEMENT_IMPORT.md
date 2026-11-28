# IPSAS 24 — Bank statement import and origin authentication

## Current ingestion controls

- Strict UTF-8 CSV parsing, bounded upload size, retained original bytes and SHA-256.
- Bank account, institution, statement identity and reporting-period validation.
- No overlapping statement periods or duplicate statement references.
- Independent workflow approval before source-origin authentication.
- Uploader and independent authenticator must be different users.
- Transaction-level matching and independently evidenced exclusions.
- Original file bytes, digest and parsed transaction provenance are immutable.
- Statement completeness certification remains separate from origin authentication.

A SHA-256 digest proves that retained bytes have not changed after receipt. It does not, by itself, prove that a bank created or issued the statement.

## Provider adapter contract

A provider-neutral `IBankStatementOriginVerifier` contract is now available for:

- `TrustedBankApi`: a provider adapter authenticates to the bank's API and verifies the bank account, statement reference, period and exact statement digest.
- `VerifiedDigitalSignature`: a provider adapter validates the bank's signature and trust chain over the statement payload.

The registry:

1. Selects an explicitly registered adapter by provider code and authentication method.
2. Rejects missing or duplicate provider registrations.
3. Calls the adapter server-side; it does not accept a caller-supplied `verified=true` flag.
4. Requires the provider result to attest to the exact imported SHA-256 digest and return an evidence reference.
5. Stores the provider code, verified digest, evidence reference and independent approver.

The provider-authentication endpoint still requires the existing independent workflow approval. A provider response does not bypass segregation of duties.

## Current activation status

No bank-specific verifier is registered by default. The provider list therefore returns empty, and provider authentication fails closed until a bank adapter is configured and tested.

Not yet implemented:

- Bank-specific OAuth2/OIDC authorization-code or client-credentials flows.
- Provider-specific API clients, endpoint contracts and callback validation.
- External secret-vault integration and durable token lifecycle management.
- Bank certificate trust-store management and revocation checking.
- Live bank sandbox and production certification.

Provider adapters must retrieve credentials from an approved external secret vault; they must not store client secrets or refresh tokens in the bank statement batch. A bank-specific integration must prove token rotation, certificate lifecycle, account ownership, statement identity, exact digest verification, replay resistance, outage handling and auditability before it is enabled.

## Authentication paths

| Path | Status |
|---|---|
| Independent human bank confirmation with approved workflow | Enabled |
| Trusted bank API through a registered server-side verifier | Adapter contract implemented; no provider enabled |
| Verified bank digital signature through a registered verifier | Adapter contract implemented; no trust-store/provider enabled |
| Upload hash alone | Never treated as bank-origin authentication |

Production release requires at least one bank-specific verifier, independent security review, provider sandbox testing and end-to-end PostgreSQL integration tests.
