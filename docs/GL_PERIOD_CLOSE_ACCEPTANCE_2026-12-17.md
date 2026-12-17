# General Ledger and Financial Period Close — engineering acceptance record

**Workstream:** GL and Financial Period Close  
**Branch:** `feature/gl-period-close-acceptance-20261217`  
**Status:** Engineering and controlled acceptance passed on exact PR head `22d849951027545ec0a625254df2a08c94d3b065`. PR #130 is ready for review/merge; post-merge mainline verification remains required. No production close, lock, schema/data mutation or deployment was performed.

## Existing foundation retained

This work extends the existing accounting engine. It does not introduce a parallel ledger:

- Company-scoped chart of accounts with unique account codes, account hierarchy, posting controls and account types.
- One central balanced journal writer used by manual and sub-ledger posting sources.
- Manual journal lifecycle: Draft → Submitted → Approved → Posted, segregation of duties, immutable audit history and reason-required reversal.
- Transaction-scoped period and journal-number locks, atomic account-balance updates and one-time reversal constraints.
- Monthly accounting periods, period close/reopen/lock, trial balance, financial statements and the existing close checklist.

## Implemented engineering changes

### 1. Chart of accounts and journal lifecycle controls

- Account creation validates account type and a normalised three-letter currency.
- A child account's parent must exist in the same company, be active and non-postable, and use the same account type. A parent with active children cannot be deactivated, and a header with children cannot be made postable.
- Company-scoped unique account-code index remains the database backstop.
- A configured retained-earnings account cannot be deactivated or made non-postable until the mapping is changed.
- Existing journal workflow and posting rules are retained. The new `YearEnd` source is appended to the enum; existing persisted source values are not renumbered.

### 2. Monthly periods and close evidence

- The close checklist requires exact period-end reconciliation evidence for AP, AR, Inventory, Fixed Assets, Payroll and Bank, independently signed off by someone other than the preparer.
- Bank reconciliation certification must be dated exactly on the period end.
- Trial-balance integrity now includes the full period-end day, not only entries at midnight.
- Trial-balance, outstanding-journal, sub-ledger reconciliation, bank certification, critical-exception and year-end journal gates cannot be waived. The complete close checklist is now mandatory for every monthly period even when the legacy `period.close.requireChecklist` setting is unset or false; direct API close calls cannot bypass evidence creation or evaluation. Existing partial checklists are backfilled with every missing standard task without overwriting existing completion evidence.
- Fiscal-year-end periods automatically receive a non-waivable `YEAR_END_CLOSE_JOURNAL` checklist task. Closing a fiscal-year-end period requires either a posted year-end journal or an audited no-P&amp;L-activity close record.

### 3. Configured fiscal-year close

- Company fiscal-year start month drives the 12-month calendar. The service prepares missing monthly period rows without changing existing period dates or statuses.
- Retained earnings is an explicit company setting, selected from an existing active, postable Equity account. The system does not infer an account from its code or name.
- Year-end processing requires all 12 months to exist, exact calendar-month dates, the first 11 months Closed or Locked, the final month Open, and no unposted journals in the fiscal year.
- The close journal is built from posted/reversed Income and Expense ledger activity for the fiscal year, clears those account balances and transfers the net profit or loss to the configured retained-earnings account. Closing is blocked if any earlier fiscal-year Income/Expense balance remains uncleared or if an active account's posting-source policy does not permit `YearEnd`.
- The journal is posted through the existing `GlPostingService`, with the idempotent reference `FY-CLOSE:{start}:{end}`. Repeated requests return the existing posted journal; a reversed or otherwise non-posted close journal fails closed.
- The year-end journal is posted before the final monthly close. Once posted (or an audited no-P&L-activity close is recorded), all further postings, standard reversals and monthly reopen actions in that fiscal year are blocked; a controlled fiscal-year reopening workflow is required for corrections. The final month still requires its normal checklist, close and separate reason-required permanent lock.

### 4. Opening-balance continuity

- The opening-balance endpoint reconstructs Asset, Liability and Equity balances from posted/reversed journal history up to the day before the configured fiscal-year start. Year-end transfer journals remain in the trial balance and balance sheet, but are excluded from income statement, financial trend, IFRS 18 profit-or-loss, segment and cash-flow operating activity so the closed year's results remain visible.
- It reports account-level debit/credit/net-debit balances and the aggregate net-debit difference. It does not manufacture a second opening journal or overwrite account balances; it verifies continuity from the existing ledger.
- PostgreSQL regression coverage exercises a non-January fiscal year, profit transfer, idempotent retry and next-year opening balance-sheet continuity.

### 5. User interface

The Period Close workspace links to the Fiscal-year close workspace. The new workspace supports:
- Explicit retained-earnings account configuration.
- Preparation and display of the 12 fiscal-year monthly periods.
- Posting the year-end closing journal.
- Reconstructing and displaying next-year opening balances.

## API surface added

- `GET /api/v1/gl/fiscal-year/retained-earnings-account`
- `PUT /api/v1/gl/fiscal-year/retained-earnings-account`
- `POST /api/v1/gl/fiscal-year/periods/ensure`
- `POST /api/v1/gl/fiscal-year/close`
- `GET /api/v1/gl/fiscal-year/opening-balances?asOfDate=YYYY-MM-DD`

Configuration requires `gl.accounts.manage`; fiscal-year preparation and close require `accounting.period.close`; opening-balance reads require `gl.accounts.read`. All operations enforce the authenticated company context and company-scoped records.

## Acceptance gates still required

1. Run the exact latest PR-head backend build, unit tests and real PostgreSQL integration tests; confirm the fiscal-year close, prior-year P&L, posting-source, empty/partial mandatory checklist, opening continuity and final-lock tests execute rather than skip.
2. Run frontend typecheck, unit tests, production build and Playwright tests, including both period-close and fiscal-year-close browser specs.
3. Run migration drift, clean migration install, hardening and API boot checks. The current change is intended to require no database migration; CI must confirm no model drift.
4. Review the full GL account hierarchy/posting-source controls against the existing journal lifecycle and company filters. Existing PostgreSQL coverage exercises manual Draft → Submitted → Approved → Posted, separation of duties, one-time reversal, account/company isolation and immutable posted history; the new year-end test additionally exercises prior-year P&L blocking and posting-source restriction. Exact-head CI must execute these tests.
5. Verify the final year-end month remains Open after the transfer, then complete its close checklist, close it and permanently lock it. Verify no posting is accepted after the year-end transfer or final lock, and standard monthly reopening/reversal cannot undo a completed fiscal-year close.
6. Update this record and the readiness tracker with the exact commit SHA and completed CI run IDs before merging.

## Release boundary

No production schema/data/RLS mutation, production fiscal-year close, production period lock, hosting-plan change or deployment is part of this engineering work. No production account mapping or accounting policy is inferred. Production execution remains a separately controlled release activity.
