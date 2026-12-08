# Procurement external-integration readiness and placement blueprint

**Purpose:** keep procurement usable and testable while external approvals, provider specifications and credentials are unavailable—without pretending an external service has accepted, published, signed, paid, verified or erased anything.

This is an implementation blueprint for PR #53. It does not authorise production deployment or replace legal/PRAZ acceptance.

## 1. Integration rule

External systems must be connected through application-layer ports and provider-specific infrastructure adapters. Controllers, domain entities and procurement lifecycle rules must not call vendor SDKs or provider URLs directly.

Every connector follows this progression:

1. **Disabled** — no provider configuration; dependent action is unavailable or remains pending.
2. **Configured** — endpoint, credentials, trust roots, callback secrets and tenant/company mapping validated without making a business transaction.
3. **Contract-tested** — provider request/response schemas, signature rules, error mapping, idempotency and callback handling pass deterministic tests.
4. **Sandbox-verified** — the real provider sandbox passes the agreed test pack; request IDs and provider evidence are retained.
5. **Acceptance-approved** — an authorised independent approver signs the versioned acceptance evidence for the exact provider, environment and adapter build.
6. **Enabled** — the production feature flag is enabled for an explicit company/tenant and capability.

No step may be inferred from the previous one. A CI fake, mock server, successful health check or signed fixture is not sandbox acceptance. The existing signed deployment manifest remains the final production gate.

## 2. Safe workarounds while external acceptance is pending

| External dependency | Safe interim operation | What must remain blocked / unclaimed |
|---|---|---|
| PRAZ / e-GP | Prepare a complete exportable procurement packet; retain the submitted payload, operator, timestamp and manually captured portal reference as *operator evidence*. Allow draft/review locally. | Do not mark a notice published, a bid transmitted, an award notified or an Authority receipt received without independently verifiable provider evidence. |
| Statutory identity and signatory/delegation registry | Continue internal company membership, role, permission and time-bound delegation checks. Capture source-document references and require independent review. | Do not label identity, statutory appointment or external delegation as verified. Authority-sensitive finalisation stays disabled where external verification is mandatory. |
| Qualified electronic signatures | Preserve the original signed bytes, SHA-256, signer claim, signing time and supplied certificate chain. Mark as `SignatureEvidencePendingExternalValidation`. | Do not treat a PDF image, typed name, uploaded certificate or successful hash check as a qualified signature. |
| Performance-security issuer | Record instrument metadata, issuer, amount, currency, beneficiary, expiry, instrument digest and an independently logged issuer-contact attempt. | Required-security contract execution remains blocked until issuer authenticity, validity, amount and expiry are independently confirmed. |
| Third-party DMS / object store | Continue using the first-party tenant-scoped evidence repository; re-read stored bytes and verify size and SHA-256. Export a manifest for later migration. | Do not claim external immutability, retention-lock enforcement, third-party custody or provider deletion receipts. |
| Notifications | Queue an immutable notification intent in the outbox; allow controlled manual dispatch and capture recipient acknowledgement as a distinct evidence type. | Do not mark delivery successful from queue acceptance, SMTP/API submission or a manually entered dispatch timestamp alone. |
| Payment disbursement | Generate an approved payment instruction/export and keep it in an authorised release queue. Reconcile any separately executed bank payment using independently sourced bank evidence. | Do not mark an invoice or milestone paid merely because an instruction was generated or sent. |
| Authoritative FX source | Permit a controlled manual rate only with source reference, currency pair, rate type, effective timestamp, maker and independent approver. Snapshot it onto the transaction. | No silent vendor-master inference, stale-rate use, auto-revaluation or cross-currency commitment without an approved rate and provenance. |
| Object retention / immutable copies | Keep the first-party evidence object and its digest; record the required retention/hold policy and block disposal while acceptance is pending. | Do not claim WORM/object-lock compliance or version-expiry execution until tested against the actual provider. |
| WAL / PITR | Keep WAL archiving mandatory in production configuration; test archive continuity and restore to an isolated database using deployment evidence. | A configured archive command is not proof of recoverable PITR. No production release until a real target-environment recovery drill passes. |
| Secure erasure | Use logical disposal/tombstones, deny ordinary downloads, preserve audit evidence and place a deletion-verification task in a controlled queue. | Do not claim physical erasure from replicas, snapshots, WAL or backups without independent storage-provider verification and a retention-expiry test. |

Manual workarounds are controlled interim workflows, not substitutes for mandatory statutory or provider acceptance. Where the law or contract requires an external check, the business action remains blocked.

## 3. Exact code placement and extension points

### Existing ports to reuse

| Capability | Existing application contract / implementation | Provider adapter placement |
|---|---|---|
| Authority evidence / identity and delegation | `backend/src/ApexERP.Application/Services/ProcurementAuthorityEvidenceVerifierRegistry.cs` — `IProcurementAuthorityEvidenceVerifier` and fail-closed registry. `ApexEvidenceProcurementVerifiers.cs` is internal-only verification. | Add provider implementations under `backend/src/ApexERP.Infrastructure/Integrations/Procurement/Authority/`; register them in API dependency injection. Do not replace the first-party implementation or mislabel it as a statutory registry. |
| DMS document-byte integrity | `backend/src/ApexERP.Application/Services/ProcurementDocumentStorageVerifierRegistry.cs` — `IProcurementDocumentStorageVerifier`. `ApexEvidenceProcurementVerifiers.cs` provides the first-party repository adapter. | Add a provider adapter under `backend/src/ApexERP.Infrastructure/Integrations/Procurement/Documents/`; retain server-side re-read, tenant/tender scope, version binding, byte-length and digest checks. |
| ZIMRA fiscalisation | Existing `IFdmsGateway` extension point documented in `docs/OPERATIONS.md`. | Implement a ZIMRA-specific gateway in Infrastructure; keep fiscalisation status honest when the registered device, key and ZIMRA specification are absent. |
| Payments | Existing provider-neutral payment pipeline and `IPaymentProviderAdapter` extension point documented in `docs/OPERATIONS.md`. | Add provider-specific adapters to the shared payment integration area. Procurement milestone disbursement must call the existing approved payment-run pipeline; never create a parallel payment ledger or bypass AP/GL/reconciliation. |

### New ports to add only when a real provider contract is available

| Capability | Proposed application port | Infrastructure placement / orchestration point |
|---|---|---|
| PRAZ / e-GP | `IPrazEgpGateway` | `Infrastructure/Integrations/Procurement/Praz/`; invoked by a procurement integration application service, not directly by `PublicSectorController`. Map provider acknowledgements to immutable procurement events. |
| Qualified signature and revocation | `IQualifiedSignatureVerifier` | `Infrastructure/Integrations/Procurement/Signatures/`; invoked before contract/amendment execution and other signature-dependent transitions. Preserve original bytes and trust/revocation evidence. |
| Performance security | `IPerformanceSecurityVerifier` | `Infrastructure/Integrations/Procurement/Securities/`; called by the existing security-verification lifecycle transition before contract execution. |
| Notification delivery | `IProcurementNotificationGateway` | `Infrastructure/Integrations/Procurement/Notifications/`; called by an outbox dispatcher. Delivery receipts return through an authenticated callback/inbox and are reconciled to the exact notification event. |
| FX source | Reuse the shared FX provider if it already meets provenance requirements; otherwise define `IProcurementFxRateProvider`. | `Infrastructure/Integrations/Finance/Fx/`; rate approval/snapshot belongs in the existing FX service and GL provenance model, not in procurement controllers. |
| Object-lock / retention | `IObjectRetentionVerifier` | `Infrastructure/Integrations/Storage/Retention/`; verify object version, legal hold, retention mode, retain-until date and provider policy evidence. |
| Secure erasure | `ISecureErasureVerifier` | `Infrastructure/Integrations/Storage/Erasure/`; invoked only after legal hold, retention and backup/WAL expiry checks. Return an independently verifiable deletion receipt. |
| WAL / point-in-time recovery | No procurement-domain port. | Deployment/operations layer: `scripts/`, production Compose, backup/restore runbooks and environment-specific recovery drills. Keep database recovery outside procurement business logic. |

Application ports should use provider-neutral request/result records, cancellation tokens, explicit provider codes and typed failure categories. Provider SDK models must not leak into Application or Domain. If repository structure differs from the proposed new folders, place adapters beside the existing Infrastructure integration adapters; preserve the layer boundary rather than creating duplicate service abstractions.

## 4. Pre-integration test harness — required before any provider is enabled

Build the following test layers for every connector:

1. **Pure unit tests:** mapping, canonicalisation, validation, state transitions, digest/signature handling and error classification. No network.
2. **Consumer contract tests:** assert exact HTTP method/path, headers, canonical body, currency/date/decimal formats, signature input, correlation ID and idempotency key using a deterministic fake `HttpMessageHandler` or local mock server.
3. **Provider fixture tests:** replay provider-supplied success, rejection, timeout, malformed response, duplicate callback, out-of-order callback and certificate-expiry fixtures. Fixtures must be versioned and traceable to provider documentation.
4. **PostgreSQL integration tests:** verify transaction atomicity, immutable events, tenant/company isolation, RLS, maker-checker, stale-state rejection, idempotent replay and no duplicate posting.
5. **Failure-injection tests:** DNS/TLS failure, connection reset, timeout, 429, 5xx, invalid signature, expired credentials, clock skew, partial response, retry exhaustion and circuit-breaker recovery.
6. **Sandbox acceptance tests:** execute only against the provider's official sandbox using scoped credentials; retain provider transaction IDs and evidence. Run destructive or money-moving cases only with explicit sandbox fixtures and limits.
7. **Staging shadow/canary:** begin read-only or non-posting; compare provider responses with internal calculations. Then enable a single test company and one capability at a time. Keep a kill switch and rollback path.
8. **Production smoke test:** non-destructive health/authentication check first; one explicitly authorised low-value or test transaction only where the provider supports it; reconcile the provider response to the internal event and ledger before widening access.

### Cross-connector invariants

Every adapter test suite must prove:

- No cross-tenant or cross-company object, credential, callback or evidence access.
- Server-generated idempotency keys are stable across retries; conflicting reuse is rejected.
- Callback signatures, timestamp windows, nonce/replay protection and provider identity are validated before processing.
- A duplicate callback cannot create a second event, receipt, payment or GL posting.
- Provider timeouts never cause an assumed success; uncertain outcomes enter reconciliation, not blind retry.
- Retry policy distinguishes transient from permanent errors and uses bounded exponential backoff with jitter.
- Secrets never appear in logs, exception text, audit payloads or test artefacts.
- Amounts use decimal arithmetic and explicit ISO currency; no binary floating-point monetary calculations.
- All requests and responses carry correlation IDs; raw sensitive payloads are redacted or encrypted with retention controls.
- A provider outage leaves the core procurement workflow in a visible pending/blocked state and does not corrupt local records.
- Feature flags are tenant/company scoped, default off and audited.
- Provider configuration changes invalidate prior acceptance evidence unless the accepted provider, endpoint, trust roots, scopes and adapter version still match.

## 5. Integration-specific acceptance packs

| Adapter | Minimum deterministic and sandbox scenarios |
|---|---|
| PRAZ / e-GP | Notice creation/amendment, tender publication receipt, bid upload receipt, closing timestamp, award notice, Authority publication copy, duplicate submission, rejected schema, provider outage and reconciliation of provider IDs to immutable tender events. |
| Identity / delegation | Active/inactive person, mismatched company, expired/revoked appointment, action not covered by delegation, delegation amount/scope limit, altered evidence, duplicate identity and unavailable registry. |
| Qualified signature | Valid chain, untrusted root, expired certificate, revoked certificate, invalid signature bytes, signer/subject mismatch, wrong document digest, timestamp validation and unsupported signature profile. |
| Performance security | Authentic instrument, issuer mismatch, wrong beneficiary, insufficient amount, wrong currency, expired/near-expiry instrument, amended/cancelled instrument and issuer unavailable. |
| DMS / object store | Upload/read-back, version pinning, digest mismatch, cross-tenant object ID, legal hold, retention lock, version expiry, deletion receipt, provider outage and recovery of a retained version. |
| Notifications | Accepted, delivered, bounced, rejected, delayed, duplicate and forged callbacks; recipient mismatch; provider message ID reconciliation; retry and dead-letter handling. |
| Payments | Valid instruction, bank/account mismatch, duplicate idempotency key, insufficient funds/rejection, pending/unknown settlement, partial settlement, reversal/refund, duplicate callback and bank-statement reconciliation. |
| FX | Approved source, wrong currency pair, stale/future rate, rate revision, outlier tolerance, missing source reference, maker=approver, rate withdrawal and realised FX variance. |
| Retention / erasure / WAL | Hold blocks deletion; expiry boundary; object version retention; backup/WAL retention; isolated PITR restore; failed erasure receipt; retry; and independent proof that all configured copies have expired or been erased. |

## 6. Dependency security remediation plan

The current frontend lockfile contains concrete vulnerable transitive versions; this is not merely a generic audit warning:

- `next/node_modules/postcss` is locked at **8.4.31**. The root PostCSS entry is 8.5.32, but it does not repair the nested Next.js copy. The safe target is **8.5.23 or later** (the later incomplete-fix advisory is patched at 8.5.23). Use a narrowly scoped npm override only after confirming the Next.js build and Tailwind/PostCSS pipeline remain compatible; regenerate the lockfile with npm, do not hand-edit it.
- `cross-spawn` is locked at **7.0.6** through the ESLint toolchain. December 2026 Windows command/argument-injection advisories affect this release. Target **7.1.1 or later in the 7.x line** using a scoped override or an upstream dependency update; add Windows argument-escaping regression tests for batch-file invocation. Do not jump to 8.x without compatibility review.
- `tinypool` is locked at **1.1.1** through Vitest 2.1.9. The current critical advisories are fixed in **2.1.2**. Because this is a major-version boundary from the existing Vitest 2 dependency range, do not force the override blindly. Upgrade Vitest/Vite within a compatible supported set that consumes patched Tinypool, then validate all existing tests and CI Node versions. If no compatible supported set exists, isolate the test runner from secrets and production credentials until the toolchain is upgraded; this is containment, not remediation.
- Change the audit workflow from report-only for high/critical findings to a blocking gate after the lockfile is clean. Retain a time-bounded, reviewed exception mechanism only for demonstrably unreachable findings, with owner, expiry and compensating controls.

Remediation acceptance: `npm ci`; inspect `npm ls postcss cross-spawn tinypool`; `npm audit --omit=dev`; full `npm audit`; frontend typecheck, Vitest, production build; then the complete backend/PostgreSQL, migration/RLS, backup/restore and deployment-gate suite. Attach the lockfile diff and audit JSON to the PR. Do not mark a finding fixed until the installed tree and CI prove it.

## 7. Release evidence required per provider

Store a versioned acceptance record containing: provider/legal entity; environment; API/specification version and date; adapter commit; test-pack version and results; certificate/trust-bundle fingerprints; credential scope identifiers (never secret values); callback configuration; provider sandbox transaction IDs; known limitations; data-protection/retention terms; independent approver; acceptance timestamp; and expiry/revalidation date.

The signed deployment manifest must reference this evidence by immutable identifier and digest. Any provider contract, endpoint, trust root, credential scope, adapter version or retention policy change returns that integration to **Configured** until re-tested and re-approved.

## 8. Core ERP release and deferred integrations

The core ERP may be deployed and used without the optional third-party connectors listed in section 2, provided the core production security, backup, WAL/PITR, monitoring and operational acceptance requirements are met. A connector being present in the architecture or acceptance manifest does not make it a universal release prerequisite.

Each optional connector is default-off and independently enabled by a deployment switch. When disabled, its manifest status must be `deferred` or `disabled`; the ERP uses the documented first-party/manual interim workflow and does not claim an external event occurred. When enabled, provider credentials, trust material and current signed acceptance evidence are mandatory. A provider outage or missing credential must block only the dependent capability or business transition, not unrelated ERP modules.

The deployment gate keeps WAL retention and signed production evidence mandatory. A production PITR drill with measured RPO/RTO remains an operational release requirement. Object-store immutability and independent secure-erasure verification are optional capabilities until configured; while deferred, ApexERP must not claim WORM retention or physical erasure from backups/WAL/replicas. Statutory or contractual requirements still override these defaults for the specific transaction: if a tender, signature, security instrument or payment requires external verification, that action remains blocked until accepted.

### Signed evidence bundle enforcement

The schema-v2 manifest remains bound to `PRODUCTION_ENVIRONMENT_ID`. WAL evidence is always required. For every enabled integration, the manifest must point to a relative evidence file under `PROCUREMENT_ACCEPTANCE_EVIDENCE_DIR`, include its SHA-256, verification method, test-run reference, verification timestamp and expiry. Disabled capabilities must be explicitly marked `deferred` or `disabled` and do not require provider evidence. The gate rejects path traversal/symlink escape, modified evidence, expired approvals and evidence intended for another production environment.

A digest proves that reviewed bytes have not changed; it does not prove the underlying claim is true. Independent review must validate provider-originated transaction IDs, trust-chain results and target-environment evidence. CI fixtures test conditional gate behaviour only and must never be copied into a production acceptance directory.


### Acceptance switches are not adapter activation

The `*_ACCEPTANCE_REQUIRED` environment variables are release-gate controls only. They decide whether the signed production manifest must contain accepted provider evidence; they do not enable or implement a provider adapter. Provider adapters remain deferred until the actual provider specification, credentials and application-layer implementation are available. This separation allows the core ERP to operate without third-party connectors while preserving a fail-closed boundary on every transaction that legally or contractually requires external verification.
