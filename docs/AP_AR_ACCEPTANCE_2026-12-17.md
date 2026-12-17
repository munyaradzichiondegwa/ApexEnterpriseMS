# AP/AR settlement acceptance record — 17 December 2026

## Verification baseline

- Pull request: [#129 — Complete AP/AR multi-invoice settlement acceptance](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/pull/129)
- Verified source commit: `bea1f9a22fcfecd4e9a093e86abab0c832d886aa`
- GitHub Actions: [run #50132666569](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50132666569)
- Result: all three jobs passed on the same commit.

| Verification area | Result |
|---|---|
| Backend build | Passed |
| Backend unit and PostgreSQL integration tests | 691 passed, 0 failed, 0 skipped |
| Frontend clean install / lockfile integrity | Passed |
| Frontend typecheck and unit tests | Passed |
| Frontend production build | Passed |
| Playwright browser acceptance | Passed, including the new AP/AR settlement workflow |
| EF model/migration drift | No drift |
| Clean database migration install | Passed |
| Migration rollback and full reapply | Passed |
| Least-privilege runtime role, signed RLS context and API boot | Passed |
| PostgreSQL backup/PITR and release hardening checks | Passed |

## Delivered AP workflow

- A direct supplier payment can allocate one bank transaction across multiple posted/partially paid invoices for the same supplier and currency.
- The bank payment amount must equal the sum of invoice allocations. Unapplied supplier cash is rejected rather than silently posting a subledger/GL mismatch.
- VAT-bearing, WHT-bearing and partial multi-line settlements expose company-scoped invoice-line/VAT component balances and require explicit component allocation.
- WHT is excluded from supplier cash allocations and remains a separate remittance obligation.
- The existing Payables Controls workspace supports payment-run currency selection and partial invoice amounts, excludes invoices already held in an open run, and preserves independent authorisation and release revalidation.
- Payment-run preparation rejects tax-bearing invoices and partial multi-line allocations because the existing run-item schema does not persist component-allocation evidence. Those settlements must use direct payment with explicit component evidence. This boundary is enforced by the service as well as the UI; no unreleasable run is accepted.

## Delivered AR workflow

- A customer receipt can allocate one bank transaction across multiple posted/partially paid invoices for the same customer and currency.
- The receipt amount must equal the total invoice allocations; unapplied customer cash is rejected.
- VAT-bearing and partial multi-line settlements expose company-scoped invoice-line/VAT component balances and require explicit component allocation.
- The service verifies the customer exists and is active, each invoice belongs to that customer, each invoice is in a posted/partial state, the invoice currency matches the receipt currency, and each allocation is positive and within the outstanding balance.

## Accounting and control boundaries retained

- Existing AP/AR posting and GL journal services are reused.
- Existing supplier holds, three-way match, procurement payment milestones, payment-run maker-checker, customer credit limits, credit notes, ECL and supplier/customer statement reconciliation workspaces remain in place.
- New settlement-component read endpoints filter by the authenticated company and invoice identity.
- No database migration was generated for this cycle; the existing settlement-component ledger is reused.
- No production data, production schema, hosting plan or external integration was changed by this branch.

## Browser and PostgreSQL acceptance

The Playwright test exercises multi-invoice AP payment, explicit AP VAT/line allocation, multi-invoice AR receipt and explicit AR VAT/line allocation through the existing screens.

PostgreSQL integration tests exercise two-invoice AP and AR tax-bearing settlements, component totals, wrong-customer AR settlement rejection, non-positive/unapplied cash rejection, exact AP cash allocation, and rejection of payment-run preparation for invoices that require component evidence. A separate PostgreSQL control test exercises payment-run draft preparation, self-authorisation denial, independent authorisation, duplicate open-run prevention, release, posting and cancellation denial after release.

## Release status

This record documents verified branch acceptance only. It does not claim that PR #129 has been merged or that this AP/AR increment has been deployed. Production release follows the merge and the resulting mainline verification.


## Post-merge AP/AR closure and mainline verification — 17 December 2026

**Supersedes the earlier branch-only release-status statements above.** PR #129 was merged to `main` at 2026-12-17 19:11:17 UTC. Merge commit: `4c2734fe8a93d86de7f8a61be286e4bb2973fc02`.

- Exact PR-head workflow [#50133959216](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50133959216): all three jobs passed. Backend/PostgreSQL, migration/hardening and frontend/browser acceptance all succeeded.
- The frontend Playwright log explicitly records the AP/AR test `e2e/ap-ar-settlement.spec.ts` passing: multi-invoice AP and AR settlement with explicit tax-component evidence. The same browser run reports 5/5 tests passed.
- Post-merge mainline workflow [#50135036779](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50135036779): backend, frontend and migration jobs all passed. The mainline browser suite again reports the AP/AR settlement test passing and 5/5 tests overall.
- Managed Neon guarded release workflow [#50135036681](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/50135036681): encrypted preflight logical backup and integrity sidecars were created and uploaded (artifact ID `17153369111`). The guarded migration check confirmed all 66 existing migrations are present, PostGIS is installed and the four authoritative tenant assignments remain intact. No new EF migration was applied; `APPLY_RLS=false` and RLS activation remained separate. The workflow's production readiness endpoint check passed.
- Vercel commit status for the merge commit is still failed due to the Free-plan deployment rate limit (retry in 24 hours). This is a hosting deployment gate, not an AP/AR application test failure. No paid plan was selected.

**AP/AR acceptance decision:** implementation, exact-head CI, AP/AR browser acceptance, PostgreSQL integration acceptance, migration checks and post-merge mainline verification are complete. PR #129 is merged. AP/AR is closed for this settlement scope. The Vercel deployment quota remains a separate release/deployment blocker and must not be described as an AP/AR engineering defect or as a completed frontend deployment.

No AP/AR-specific production data or schema mutation was performed by PR #129. The managed Neon workflow above performed its documented backup and guarded migration inventory/reconciliation checks; it found no pending migration to apply.
