# Reporting source registers — release gates

## Implemented on PR 141
- Company-scoped source register persistence and API for leases, income tax, employee benefits and fair value.
- Draft, review, approval and publication require distinct actors; published periods cannot overlap for the same policy and kind.
- Published policy, period, source and ledger references are checked at execution. Group access uses the existing descendant and tenant boundary checks.
- Group notes retain source schedules and reconcile closing balances to explicitly mapped company GL accounts. Closing stocks use evidenced closing rates; every non-zero opening balance and period movement now requires amount-matched source evidence and a dated opening/transaction FX rate before translation. Movement translation is executable only where the register supplies complete dated evidence; consolidation adjustment/elimination of schedule movements remains a separate group-accountant acceptance gate.
- Unit tests cover schedule execution and mismatched company, policy, period and status.

## Required before release
- Run exact-head backend, PostgreSQL, frontend and browser suites; fix failures and rerun.
- Add authenticated positive and negative API acceptance for register lifecycle, actor separation, tenant isolation, overlapping periods and group note FX.
- Validate source-to-ledger reconciliation against actual ledger balances and source documents, including every non-zero schedule opening balance and movement; references alone are not proof of reconciliation. Group-note execution now enforces one-to-one movement GL mappings with exact posted journal-line IDs, amount-matched dated FX evidence and company ownership before translation.
- Complete framework-specific treatment and disclosure mapping, non-IFRS credit-loss source integration, movement translation and eliminations.
- Complete independent qualified accounting review and record sign-off; automated tests are not accounting certification.
- Verify production Neon runtime role/RLS, backup and recovery, deployment approvals and release rollback before deployment.

No production deployment or independent accounting sign-off is asserted by this document.
## Additional source schedule controls
- Lease ROU foreign-exchange movement is a distinct source movement with its own transaction-date FX evidence and exact posted GL journal-line mapping; lease liability FX does not substitute for ROU asset FX.
- Fair-value Level 3 asset and liability populations require separate roll-forwards and separate movement evidence whenever both classes are present. Missing liability movement evidence blocks schedule completeness and reconciliation.
- Actuarial sensitivity assumptions must be unique within the valuation schedule; duplicate assumption labels are rejected.
- Group IAS 7 intercompany cash eliminations require source/mirror journals to belong to the transaction's declared from/to companies as well as offset in group presentation currency.
- Framework credit-loss schedule discovery now delegates to the framework-specific method catalogue: IFRS 9 general and simplified, US GAAP CECL lifetime, IFRS for SMEs objective-evidence/incurred-loss, and IPSAS accrual IPSAS 41 treatments are exposed; unsupported framework/topic combinations remain rejected.
- Deferred-tax completeness requires each temporary-difference row to carry a reference from the controlled source-evidence set and a matching jurisdiction/tax-authority/currency roll-forward. Deferred tax assets and liabilities have separate opening, origination, reversal, FX and closing amounts; every non-zero movement is separately dated and GL-mapped before group translation.
- Null schedule sections must fail closed with controlled validation errors. The supported IFRS ECL provision-matrix policy code remains backward-compatible alongside the expanded framework-specific treatment catalogue.
- Matched netting-batch cash journals must belong to the declared payer and payee companies; same-company pairs are not valid intercompany eliminations.

## ECL treatment separation — 20 December 2026
- IFRS 9 provision-matrix execution is selected only by the explicit `ifrs.financial-instruments.ifrs9-ecl-provision-matrix` policy code. Group note assembly no longer routes general IFRS 9, CECL, IFRS for SMEs or IPSAS credit-loss policies through the receivables ageing matrix.
- Scenario-matrix JSON validation is likewise limited to the provision-matrix treatment. Other framework credit-loss policies retain their own method parameter validation.
- The generic controlled credit-loss source-register lifecycle rejects the provision-matrix policy code; that path accepts only the matching framework-specific credit-loss model method. This prevents a published provision-matrix policy from being silently executed as a generic lifetime-loss register.
- Focused tests cover the separation and policy/method mismatch. These changes require a fresh exact-head backend/PostgreSQL and migration workflow before they can be marked verified.

### Controlled source-evidence linkage hardening — 20 December 2026
- Controlled credit-loss register exposures now require each measurement-evidence reference to resolve to the register's declared source-evidence set; non-empty but unlinked assessment labels are rejected.
- Actuarial valuation and each assumption-sensitivity reference must resolve to the same controlled evidence set.
- Fair-value instrument measurements now count as hierarchy evidence only when each valuation-source reference resolves to the controlled register evidence set.
- Focused negative tests cover unlinked ECL assessment evidence, actuarial valuation/sensitivity references and fair-value valuation sources. Exact-head CI and PostgreSQL acceptance remain pending; no completion or accounting-validation claim is made.
