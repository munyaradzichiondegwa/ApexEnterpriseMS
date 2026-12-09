# Neon and Render production readiness audit — 9 December 2026

**Environment:** ApexERP Neon production branch `production`, database `neondb`; Render workspace `My Workspace`, service `ApexEnterpriseMS`.
**Method:** read-only Neon catalog/aggregate/migration queries; manual pre-change snapshot; read-only Render service, deployment, environment-variable-name, event and application-log inspection.
**Decision:** **NO-GO — do not apply migrations, enable RLS, merge PR #58 for release, or deploy tenant changes yet.**

## Neon evidence

- PostgreSQL 18.7.
- EF migration history contains 4 records; latest `20261124084104_ControlsAndAutomation`.
- Current repository branch contains more than 50 migration files beyond that recorded history. The live schema already contains many module tables, so treat this as schema/history drift, not a clean database awaiting a migration replay.
- `Companies` contains 4 active rows; `TenantId` is absent.
- `CustomerOrganisations` does not exist.
- `PayrollRuns` contains 0 rows and has no `Currency` column.
- `JournalEntries` and `JournalLines` each contain 0 rows.
- RLS is disabled on `Companies`, `Employees`, `JournalEntries`, `JournalLines`, and `PayrollRuns`; no public-schema RLS policies returned.
- Existing journal guard triggers/functions are present.
- Manual pre-change snapshot created: `ApexERP pre-release audit checkpoint 2026-12-09`.
- Neon rejected protected-branch configuration and automatic snapshot scheduling on the current plan. The manual snapshot is not proof of a restore, WAL/PITR, or measured RPO/RTO.

## Existing company and login inventory

The four active company records each have one active Administrator user. Company names and identifiers are retained in the owner's operational view and intentionally omitted from this public repository document. One company has a self-referencing `ParentCompanyId`; the other three have no recorded parent. That metadata does not prove whether the four companies are four separate customers or legal entities within one customer organisation.

The login code in `AuthService.LoginAsync` looks up the existing user by normalized email and verifies the stored password hash. Token issuance then requires the user's company to resolve to an active `CustomerOrganisations` record through `Companies.TenantId`. Thus existing email/password credentials can be retained; the missing prerequisite is the company-to-tenant relationship and tenant record. Preserve existing user IDs, emails, password hashes, CompanyId, RoleId, MFA settings, lockout state and refresh-token history. Do not recreate users or reset credentials.

## Render evidence

- Service `ApexEnterpriseMS` is a Docker web service from `munyaradzichiondegwa/ApexEnterpriseMS`, root `backend`, branch `main`, auto-deploy on commit, Oregon region, Free plan, one instance.
- Render service URL: `https://apexenterprisems.onrender.com`; no custom health-check path configured.
- Latest deploy is live on commit `c3b0eba9b71c6be257edc3cc1504bc62c213ef02` (merged PR #53); build/deploy event succeeded 8 December 2026.
- Application logs repeatedly show PostgreSQL SQLSTATE `42P01`, relation `CustomerOrganisations` does not exist, from `ApexERP.API.Jobs.ScheduledJobRunner` line 35. The scheduled-job tick fails repeatedly even though Render reports the service as live.
- Environment-variable names were inspected only; values and secrets were not read or changed.
- No Render configuration, environment variables, credentials, deployment, or service state was changed.

## Vercel connector status

Vercel plugin discovery reports the connector available but not installed/connected in this session. No Vercel deployment inspection or change was performed.

## CI evidence

GitHub Actions [#48279808154](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48279808154) passed all three jobs on commit `c420d0ed993c7c63abc718792a520934eb684023`; backend/PostgreSQL tests: 535 passed, 0 failed, 0 skipped. Frontend checks/build and migration clean-install/hardening checks passed. These are disposable CI results, not proof of production migration, RLS or recovery state.

## Closure sequence

1. Confirm the authoritative relationship of each legacy company to its customer organisation. If each is an independent customer, create one tenant per company; if several companies belong to one customer organisation, assign them the same tenant. Do not infer this from names or parent IDs alone.
2. Reconcile the production migration history and existing schema against the exact production baseline; rehearse a reviewed, idempotent repair on an isolated clone.
3. Create approved customer-organisation records and backfill `Companies.TenantId` while preserving every existing user credential and identity field. Validate active tenant records and company mappings before enforcing non-null constraints.
4. Enable RLS only after backfill and verify with the least-privilege runtime role and positive/negative cross-tenant tests.
5. Configure supported backup/WAL/PITR capability and complete an isolated restore drill with measured RPO/RTO and independent witness.
6. Resolve the Render scheduled-job schema error and verify application health. Inspect Vercel after the connector is installed.
7. Keep PR #58 draft and production release NO-GO until the target evidence and independent approvals are complete.

## Change control

No production schema, business data, user credential, secret, Render configuration or deployment state was changed during this audit. The manual snapshot was created before proposed schema work.


## Render health-check approval and post-deploy verification — 9 December 2026

The Render Blueprint sync was approved and applied to the existing `ApexEnterpriseMS` service. The health-check path is now `/health/ready`; the service remains on the existing `main` deployment branch and existing environment configuration. Render deployment `dep-dcck7qtbedkc73egqc20` completed with status `live` at 12:05:34Z on 9 December 2026. Startup logs show the API started successfully. Readiness initially returned transient 503 responses while database readiness was being established, then returned repeated 200 responses. The service's post-deploy log query showed no subsequent `CustomerOrganisations` missing-relation errors, no `ScheduledJobRunner` errors, and no application error-level events in the inspected window. This is runtime health evidence, not a completed authenticated end-user login test.

Two non-blocking runtime warnings were observed: The default ASP.NET Core Data Protection key ring is ephemeral on Render Free; however, the PR #58 source audit found no active application consumer requiring durable Data Protection keys; and the deployed `main` commit emits EF Core's required-navigation/global-filter warning for `JournalEntry` / `JournalLine`. The current PR branch already contains the matching fail-closed `JournalLine` query filter to address that EF warning, but it is not yet deployed because Render remains on `main`. Durable Data Protection key-ring storage remains a separate hardening item; do not disable data protection or persist keys unencrypted. No secrets or environment-variable values were read or changed.


## Production invoice-schema compatibility repair

Post-deploy Render log inspection exposed a second schema mismatch: the deployed application queried `ApInvoices.VatInputAccountId` and `WhtPayableAccountId`, and `ArInvoices.VatOutputAccountId`, which were absent from the production schema. The corresponding additive migration is `20261128120000_PersistArApTaxPostingAccounts`; it adds these three nullable UUID columns and does not backfill or rewrite invoice data. The exact three-column change was rehearsed on a temporary Neon branch created from production, verified there, then applied to the production branch. Postflight confirms all three columns exist and remain nullable. This was deliberately applied as an additive compatibility hotfix without inserting an out-of-order EF migration-history row: the production EF history still requires reconciliation before the later migration backlog can be applied in sequence.

The preflight rehearsal confirmed `ApInvoices` and `ArInvoices` exist and both currently contain zero rows. The hotfix did not change invoice rows. Render logs show the last observed `VatInputAccountId` missing-column exception at 12:07:02Z, before the patch; later readiness probes continued returning HTTP 200. No later matching missing-column event was returned by the post-patch log query. Earlier application errors in that window were attributable to this missing-column exception. Do not interpret the readiness endpoint alone as proof of every business workflow or authenticated user login.

### Remaining runtime hardening

- **Data Protection (Free-tier audit, 9 December 2026):** PR #58 source audit found no application registrations or references for `IDataProtector`, `IDataProtectionProvider`, `AddDataProtection`, cookie-authentication middleware, session, antiforgery, or TempData. `AuthController` manages the refresh-token cookie directly (HttpOnly, Secure outside Development, SameSite Strict by default) and requires `X-Requested-With: apexerp` for refresh/logout; this does not use ASP.NET Core Data Protection. MFA seed protection uses the separate AES-256-GCM `SecretProtector`. The default framework key ring remains ephemeral on Render Free, but no active application consumer requiring durable keys was identified. Re-audit before introducing any Data Protection consumer. Do not add paid infrastructure, persist unencrypted keys, reuse the JWT signing secret as a Data Protection key, or disable security protections.
- The deployed `main` build still logs EF Core's required-navigation/global-filter warning for `JournalEntry` and `JournalLine`. PR #58 contains the matching fail-closed `JournalLine` filter; it has not reached the deployed service because the PR is still draft and Render remains on `main`.
- Superseded by CI run [#48301342960](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/48301342960), which passed all three jobs on the current PR head.

## Render Free-tier Data Protection strategy

ApexERP remains on the existing Render Free web-service plan. The Render Blueprint explicitly retains `plan: free` and does not declare a persistent disk. No billing profile, paid compute plan, disk, or service secret is required or changed by this decision.

Render Free instances have ephemeral filesystems. Accordingly, the application must not configure a local filesystem key-ring path that assumes durability across instance replacement. The temporary paid-disk implementation has been removed from `Program.cs` and `render.yaml`. The API currently authenticates requests with bearer JWTs; before release, verify that no enabled feature depends on durable ASP.NET Core Data Protection state (for example, authentication cookies, antiforgery tokens, or protected persistent payloads). If such a consumer is introduced, select a free-compatible external key store and document its encryption, access control, backup and recovery properties before enabling it. Do not persist unencrypted key material in PostgreSQL, reuse the JWT signing secret, or disable security protections merely to suppress the ephemeral-key warning.

The Render service remains on Free. Data Protection key-ring durability is not claimed. This is acceptable only while the API remains stateless with respect to Data Protection; the code and feature audit must verify that condition and CI must pass before release.


## Production migration-history and RLS recheck — 9 December 2026

A new read-only catalog query was run against the Neon production branch after the tenant provisioning and invoice-schema compatibility changes. It made no schema or data changes.

| Check | Observed result |
|---|---:|
| Public-schema base tables | 131 |
| EF Core migration-history records | 7 |
| EF migration source files in PR #58 | 59 |
| Source migrations absent from production history | 52 |
| Applied history IDs absent from source | 0 |
| Public tables with RLS enabled | 0 |
| Public tables with FORCE ROW LEVEL SECURITY | 0 |
| Critical tables present (Companies, CustomerOrganisations, Employees, JournalEntries, JournalLines, PayrollRuns) | 6 of 6 |

The seven recorded migrations are 20260709065443_InitialCreate, 20261024120000_AuditHardeningPhase1And2, 20261105120000_AppendOnlyDatabaseGuards, 20261124084104_ControlsAndAutomation, 20261126165020_AddCustomerOrganisationTenantFoundation, 20261127120000_AddEnterprisePlatformFoundation, and 20261127130000_BackfillApprovedLegacyTenantProvisioning. The 52 unrecorded source migrations are **not** asserted to be wholly unapplied at the schema-object level: production already contains 131 public tables and the additive AP/AR tax-column repair was intentionally not given an out-of-order EF history entry. This is precisely why the history cannot be repaired by blindly inserting migration IDs or replaying all pending migrations.

**Release consequence:** migration-history/schema reconciliation remains a hard blocker. The next safe step is a reviewed, read-only comparison of each migration's expected operations against the live catalog, followed by a rehearsed, idempotent reconciliation plan on an isolated production clone. Only operations proven absent and safe may be proposed for application; no history rows may be synthesized merely to make EF report a clean state. RLS remains disabled on all 131 public tables; do not enable it until tenant backfill, policy coverage, non-owner runtime-role behavior, and positive/negative cross-tenant tests are proven on the target. This recheck did not alter production.
