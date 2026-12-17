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

## Acceptance evidence — passed on the exact PR head

**Commit:** `22d849951027545ec0a625254df2a08c94d3b065`  
**GitHub Actions:** [run #50147698907](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50147698907) — all three jobs succeeded.

1. **Backend and PostgreSQL:** build succeeded; **697 passed, 0 failed, 0 skipped**. The run executed the non-January fiscal-year close, prior-year P&L blocking, configured retained-earnings transfer, YearEnd posting-source restrictions, idempotent retry, posting/reversal protection, opening-balance continuity, exact-date six-subledger sign-off, mandatory checklist, final-month close and permanent lock tests.
2. **Frontend and browser:** typecheck, production build and dependency audits succeeded; **65 unit tests passed across 6 files**; **10 Playwright browser tests passed**, including the period-close and fiscal-year-close workspaces.
3. **Migrations and runtime hardening:** no model/migration drift; clean migration install, rollback/reapply, hardening idempotency, RLS prerequisite guards, non-owner API boot and recovery fixtures all passed. No schema migration was introduced.
4. **GL chart and journal lifecycle:** account hierarchy, company scope, postability and posting-source rules were reviewed against the existing journal lifecycle. Existing PostgreSQL coverage for Draft → Submitted → Approved → Posted, maker-checker approval, one-time reversal, immutable history and account/company isolation passed in the same backend test run.
5. **Fiscal-year continuity and final lock:** tests verify the final month remains Open for the transfer, the final close checklist requires all mandatory evidence, the final period is closed then permanently locked, and a locked/completed year cannot be reopened or receive ordinary postings/reversals.
6. **Documentation:** this acceptance record and `docs/READINESS_TRACKER.md` record implementation commit `22d849951027545ec0a625254df2a08c94d3b065`, final documentation-inclusive PR head `baa31434b3f08d9eb85b594911636a66eec54f33`, and passing exact-head CI run [#50149039663](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50149039663).

## Remaining release steps

- Review and merge PR #130 after the documentation follow-up commit's exact-head CI passes, then verify the post-merge mainline run.
- Production fiscal-year close, period certification/lock and deployment are separate controlled operations and have **not** been performed by this engineering cycle. No production account mapping or accounting policy has been inferred.

## Release boundary

No production schema/data/RLS mutation, production fiscal-year close, production period lock, hosting-plan change or deployment is part of this engineering work. No production account mapping or accounting policy is inferred. Production execution remains a separately controlled release activity.
