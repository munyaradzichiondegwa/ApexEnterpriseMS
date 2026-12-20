# Reporting source registers — release gates

## Implemented on PR 141
- Company-scoped source register persistence and API for leases, income tax, employee benefits and fair value.
- Draft, review, approval and publication require distinct actors; published periods cannot overlap for the same policy and kind.
- Published policy, period, source and ledger references are checked at execution. Group access uses the existing descendant and tenant boundary checks.
- Group notes retain source schedules and translate closing balances at evidenced closing rates before eliminations. Movement translation and consolidation adjustments are not represented as complete.
- Unit tests cover schedule execution and mismatched company, policy, period and status.

## Required before release
- Run exact-head backend, PostgreSQL, frontend and browser suites; fix failures and rerun.
- Add authenticated positive and negative API acceptance for register lifecycle, actor separation, tenant isolation, overlapping periods and group note FX.
- Validate source-to-ledger reconciliation against actual ledger balances and source documents; references alone are not proof of reconciliation.
- Complete framework-specific treatment and disclosure mapping, non-IFRS credit-loss source integration, movement translation and eliminations.
- Complete independent qualified accounting review and record sign-off; automated tests are not accounting certification.
- Verify production Neon runtime role/RLS, backup and recovery, deployment approvals and release rollback before deployment.

No production deployment or independent accounting sign-off is asserted by this document.
