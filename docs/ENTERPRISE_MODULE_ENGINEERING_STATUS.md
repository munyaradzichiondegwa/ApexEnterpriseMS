# Enterprise module engineering — active branch

**Branch:** `feature/enterprise-module-final-verified-fix-20261218`  
**Pull request:** [#139 — Enterprise module engineering final verification](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/pull/139)  
**Base:** `main` at `48a4a4c2a64b93ce9ddd9a52e2015114a2c30f46`

This branch is intentionally based on current main. It does not import the divergent Inventory/Manufacturing candidate or rewrite accepted Payroll, AP/AR, or GL work.

## Engineering implemented in this branch (latest exact-head CI pending)

### CRM & Sales
- Sales-order conversion uses the order's date as the AR invoice date.
- Historical FX selection is capped at the sales-order date; a later exchange-rate quote is not applied to an earlier-dated transaction.
- Lead creation now accepts a narrow request DTO. The API assigns company scope and initial status itself; callers cannot mass-assign the lead ID, pipeline status, or assignee.
- Added a PostgreSQL integration regression test for historical FX selection, invoice date and sales-order conversion state.
- Lead creation now validates the required name and non-negative estimate, trims optional contact data, and starts every new lead in the server-defined `New` state.

### Grants
- Indirect-cost recovery now derives direct costs from grant-tagged expense-account ledger lines. It no longer nets expense debits against the cash/payable/income counterpart lines of balanced journals.
- Recovery journals use the company's configured functional currency because the source cost calculation is based on functional-currency ledger amounts. USD is no longer hard-coded.
- Added a PostgreSQL integration regression test using a non-USD functional currency and a balanced grant cost journal.

### Group
- Group-structure updates now acquire a tenant-wide transaction advisory lock before loading and validating the hierarchy. The validation and write occur in the same transaction, preventing concurrent individually-valid moves from combining into a cycle.

### Exceptions
- Assignment and closure transitions now serialize on the exception record inside a transaction, re-read state after acquiring the lock, and reject a second transition once the item is closed.
- Raising or refreshing an exception now takes a source-scoped transaction lock before the open-item lookup, preventing concurrent failures for the same source from creating duplicate open items.

## Verification state
- Historical exact-head checkpoint [#50186151958](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50186151958) passed before the new acceptance-test additions. It is not evidence for the current branch head.
- Added `EnterpriseConcurrencyIntegrationTests.cs` with three real-PostgreSQL race tests: opposing group re-parenting, competing exception closure with a single audit event, and concurrent original-budget creation. These tests are awaiting execution on the current head.
- Added `PlatformAdministrationIntegrationTests.cs` covering platform-only bearer/policy metadata, plan validation/duplicate rejection and platform audit, tenant provisioning records and tenant-boundary isolation, and invalid-provisioning fail-closed behavior. Execution is pending.
- Added Playwright browser acceptance for the platform control plane (dedicated token gate, plan creation and tenant provisioning) and Organisation (authenticated branch creation scoped to the selected legal company). Execution is pending.
- This branch is not approved or merged. The Vercel deployment check remains blocked by the account's Free-plan build-rate limit; this is a hosting quota failure, not an application test failure. No production records or settings were changed.
- Latest exact-head CI is pending. Do not mark these acceptance additions passed until the backend PostgreSQL suite and full Playwright suite complete successfully.

### Organisation
- Legal-company creation validates and normalises company name, base/functional currency format, time-zone identifier, fiscal-year month, registration/sector lengths and ownership-parent consistency before creating the entity.
- Existing tenant/company limit checks and tenant-scoped parent validation remain in place.

### Platform Administration
- Tenant provisioning validates organisation/company name lengths, administrator email syntax, three-letter currency format, time-zone identifier and safe trial duration before creating the tenant, subscription and invitation.
- Subscription-plan create/update validates code/name lengths, positive seat/company limits, non-negative price, currency format and a bounded, non-duplicated module catalogue.

### Tax
- VAT and withholding-tax reports now treat the selected end date as a full calendar day using a half-open date range, and reject reversed reporting periods.
- WHT reports derive the effective rate from the invoice's stored withholding amount and VAT-exclusive base, rather than the supplier's current master-data rate, which may have changed since invoice capture.
- Tax-code creation uses a narrow request DTO; company scope, identity and active state are server-controlled, with code/name/rate/type/effective-date validation and duplicate-code rejection under a transaction lock.
- Invalid reporting periods are returned as client validation errors rather than unhandled server errors.
- Added a PostgreSQL regression test covering end-of-day invoices, next-day exclusion, and draft/cancelled invoice exclusion.

### Public Sector
- Original/revised budget-version creation now executes inside a database transaction and acquires a company/year/version-kind advisory lock before checking the original budget and allocating the next version number. Concurrent submissions therefore cannot pass the same existence check or allocate the same version number.

### Reporting
- Income-statement, financial-trend and statement-of-changes-in-equity services now reject missing or reversed date ranges before querying the ledger. Controller-level ten-year range checks remain in place.

### Governance
- Segregation-of-duties rules now canonicalise permission keys, require a reason, and serialise duplicate-pair checks and inserts inside a transaction. Reversed or differently cased submissions cannot create a second copy.
- Added a PostgreSQL regression test for reversed/case-variant duplicate SoD rules.


## Remaining module families

No family below is marked complete by this branch. Each needs an API/service/UI/permission/audit/tenant-scope/database/browser acceptance audit, including positive and negative cases.

| Module family | Acceptance focus |
|---|---|
| CRM & Sales | Lead ownership and lifecycle, customer/contact history, quote/order/fulfilment/invoice traceability, effective-dated pricing and FX, duplicate/concurrent conversion protection. |
| Grants | Award and donor controls, restriction enforcement, expense eligibility, budget/actual reconciliation, indirect-cost basis, sub-awards, beneficiary distributions, closeout evidence and independent approval. |
| Group | Tenant-bounded ownership graph, cycle prevention under concurrency, company-switch boundary, intercompany matching/netting, FX evidence, consolidation and NCI reconciliation. |
| Public Sector | Procurement authority, budget/commitment controls, tender/award/contract/PO/GRN lifecycle, immutable evidence, IPSAS 24 tax allocation, cash-basis controls and statutory reporting. |
| Tax | Effective-dated tax codes and mappings, AR/AP posting, DSWT/ECOT registers and returns, remittance/filing evidence, reconciliations, jurisdictional review and no fabricated statutory assumptions. |
| Reporting | Financial-statement tie-outs, framework-specific presentation, disclosures, report snapshots/hashes, exports, period/tenant filters and reproducibility. |
| Governance | SoD, delegation, approval matrix, recertification, immutable audit evidence, independent approvals and emergency-access expiry/revocation. |
| Exceptions | Correct source linkage, safe retries, idempotency, assignment, closure reason/evidence, concurrency and tenant isolation. |
| Organisation | Tenant/company boundary, membership and invitation lifecycle, capacity enforcement, company activation/deactivation, subscription and jurisdiction configuration. |
| Platform Administration | Separate control plane, platform audit, least-privilege support grants, tenant provisioning/lifecycle, plan enforcement, operational checks and safe recovery. |

## Engineering sequence
1. Complete and verify the CRM/Grants regression batch on the exact PR head.
2. Run the new PostgreSQL concurrency acceptance and extend exception raise/assignment/closure audit and tenant-isolation coverage.
3. Run authenticated API and Playwright acceptance for Organisation and Platform Administration, including platform-only identity claims and tenant-boundary denial cases.
4. Complete Tax, Reporting, Governance and Public Sector cross-module accounting/evidence acceptance.
5. Reconcile remaining module UI/API workflows and perform authenticated browser acceptance.
6. Update the main readiness tracker and README only with exact-head evidence. Keep provider-dependent integrations and live-production gates separate from application-code acceptance.

**Production rule:** Do not execute tenant-wide, financial-close, statutory-filing, payment, or irreversible production actions as part of these branch changes. Require explicit configuration and independent approval where the workflow demands it.
