# General Ledger and Financial Period Close — engineering acceptance record

**Workstream:** GL and Financial Period Close  
**Branch:** `feature/gl-period-close-acceptance-20261217`  
**Status:** Engineering in progress; acceptance remains pending exact-head CI, PostgreSQL integration execution, browser acceptance and review.

## Existing foundation retained

The workstream extends the existing ledger rather than introducing a parallel accounting engine. The current implementation already provides:

- Chart of accounts and account posting rules.
- Centralised balanced journal posting, transaction-scoped period/number locks and atomic account-balance updates.
- Manual journal Draft → Submitted → Approved → Posted workflow with segregation of duties.
- Reversal controls, immutable audit events and period open/close/reopen operations.
- Trial balance, financial statements, sub-ledger reconciliation and a period-close checklist.

## Engineering changes in this increment

1. **Period-end reconciliation evidence is now exact-date and independently signed off.** A reconciliation run for a later date no longer satisfies the close checklist for an earlier period.
2. Each required area (AP, AR, Inventory, Fixed Assets, Payroll and Bank) must have a run dated exactly on the accounting period end.
3. Each run must be in `SignedOff` state with a reviewer, timestamp and reviewer distinct from the run preparer. An unexplained or merely explained run is not treated as independently accepted until signed off.
4. The period-close workspace now lists Open, Closed and Locked periods. Closed periods expose the existing reason-required, permission-controlled, audited reopen action; Locked periods remain non-reopenable through this workflow.
5. PostgreSQL integration regressions cover later-date evidence rejection, unsigned period-end evidence rejection, successful independent sign-off acceptance, reason-required permanent locking, audit history and rejection of reopening a locked period.

## Acceptance gates still to complete

- Run the new regressions and the full backend/PostgreSQL suite against the workflow's real PostgreSQL test database.
- Run frontend typecheck, unit tests, production build and browser acceptance for the period-close workspace and closed-period reopen flow.
- Audit the full GL lifecycle and all posting sources against the existing chart of accounts, permissions, tenant/company boundaries and journal audit history.
- Verify monthly period creation, close/reopen/lock semantics, year-end retained-earnings transfer and opening-balance carry-forward. Do not invent a retained-earnings account or accounting policy; use approved company configuration and fail closed when absent.
- Verify close checklist source completeness and independent evidence for depreciation, schedules, bank reconciliation and all sub-ledger control accounts.
- Update the release/readiness record with exact commit and test-run evidence after CI completes.

## Release boundary

No production database migration, production data mutation, production RLS change, hosting-plan change or deployment is part of this increment. A passing engineering workflow will not by itself authorise production close actions or a production deployment.
