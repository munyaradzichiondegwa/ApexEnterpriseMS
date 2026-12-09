# Legacy customer-organisation tenant assignment — 9 December 2026

## Authoritative mapping

On 9 December 2026, the platform owner explicitly confirmed that each of the four existing companies is a separate customer organisation. The approved mapping is therefore one company to one tenant:

| Existing company | Customer organisation / tenant | Assignment |
|---|---|---|
| NevTech Technology | NevTech Technology | Separate active tenant |
| RMZ | RMZ | Separate active tenant |
| Smith Holdings | Smith Holdings | Separate active tenant |
| Starnet | Starnet | Separate active tenant |

The immutable production company UUIDs and tenant UUIDs are embedded in the reviewed tenant-foundation migration. This evidence note intentionally avoids reproducing production identifiers.

**Approval reference:** explicit platform-owner confirmation in the 9 December 2026 project conversation.  
**Scope:** the four existing companies only.  
**Rule:** no inference from company names, email domains, or `ParentCompanyId`. The existing self-referencing NevTech parent link is not a tenant-sharing instruction.

## Data-preservation requirements

The migration changes only the tenant metadata required for login and tenant isolation:

- Adds nullable `Companies.TenantId`.
- Creates `CustomerOrganisations` and its foreign-key/indexes.
- Creates four active customer organisations and assigns each confirmed company to its own tenant.
- Does not update `Companies.Name`, `ParentCompanyId`, legal or accounting attributes.
- Does not update or recreate `Users`, `Roles`, password hashes, MFA secrets/enabled state, lockout counters, password-change timestamps, or refresh-token records.
- Does not alter journal entries, payroll, invoices, balances, or other accounting history.

The migration fails closed if only a subset of the four known company IDs is present or if any of those companies already has a tenant assignment. A fresh database with none of the four legacy IDs is unaffected.

## Rehearsal evidence

An isolated Neon branch was created from the production branch and the tenant foundation DDL plus approved four-company mapping were applied in one transaction. Assertions verified:

- Four companies assigned.
- Four distinct active customer organisations.
- Every company-to-tenant foreign key resolves.
- The self-referencing NevTech parent-company value remains unchanged.
- Smith Holdings' existing company name, including its stored trailing whitespace, remains unchanged.
- EF migration history advances only through the tenant-foundation migration on the rehearsal branch.
- A before/after aggregate account-state fingerprint matched exactly across the production source and rehearsal branch. The fingerprint covers user IDs, email/login IDs, company IDs, role IDs, password-hash fingerprints, active state, MFA enabled state, failed-login counters, lockout timestamps, and password-change timestamps. No credential values were exposed in the evidence.

The rehearsal branch is isolated and is not production. It does not prove successful authentication with each user's actual password, nor does it constitute production deployment acceptance.

## Production and release status

No production schema or data mutation was made as part of this rehearsal. The manual pre-change Neon snapshot exists but has not been restored; WAL/PITR continuity and measured production RPO/RTO remain unproven. The migration must pass the repository's PostgreSQL integration workflow before the controlled production application step.

After migration, verify each existing administrator can sign in using their existing login details, and verify the issued JWT contains that company's tenant ID and company ID. Do not request, disclose, reset, or replace user passwords to perform this check. Verify the scheduled-job runner discovers only companies belonging to active tenants and that Render logs no longer contain SQLSTATE 42P01 for `CustomerOrganisations`.

Do not enable PostgreSQL RLS or make `Companies.TenantId` non-nullable as part of this assignment step. Those changes require separate full-schema drift review, runtime-role validation, and release approval.
