# Procurement standstill, contract and publication control design

**Design baseline:** 2 December 2026  
**Target branch:** `feature/procurement-standstill-notice-contract-20261202`  
**Status:** This document is the engineering design baseline. The branch also contains an initial runtime increment: an append-only, hash-chained lifecycle event log, proposed-award notice endpoint and versioned-calendar standstill calculation. The runtime scope and unimplemented gates are tracked in `docs/READINESS_TRACKER.md`.

## 1. Existing state that must be preserved

The current `TenderService.AwardAsync` validates the approved award workflow and highest-ranked bid, then immediately changes `TenderNotice.Status` to `Awarded`. That status is an internal award-finalisation event. It is not evidence that bidders were notified, the section 55 standstill expired, a contract was executed, or the award was published.

Do not reinterpret or silently overload `TenderStatus.Awarded`. Add separate immutable lifecycle records and explicit progression gates.

## 2. Statutory clock

The Act's definition of “day” excludes Saturday, Sunday and public holidays. The section 55 standstill must therefore use the same approved, versioned Zimbabwe holiday-calendar mechanism as regulated tender closing dates; it must not use `DateTime.AddDays(14)`.

The clock starts only when the proposed-award notification has actually been issued to **every** bidder entitled to receive it, with evidence of delivery/dispatch and the recipient population snapshotted. The record must retain:
- tender, proposed winning bid and vendor identifiers;
- the exact successful/unsuccessful bidder recipient list;
- notification content/version and delivery evidence for each recipient;
- the issue timestamp and local Zimbabwe date;
- the holiday-calendar year/version set used to calculate the minimum standstill end;
- the calculated end instant and calculation inputs.

A partially delivered notification set must not start the standstill. Re-issuing or correcting a notice must not overwrite the original; it creates a superseding notice event and recalculates the clock from the legally effective notification event. Legal review must confirm the treatment of failed delivery and corrected notices before production activation.

## 3. Information requests and extension

Section 67(2) information requests must be recorded against the tender and linked to the requesting bidder, original request, receipt timestamp, response, response evidence and supply timestamp.

A timely request that extends the standstill must block contract execution until the requested information has actually been supplied. Multiple requests are tracked independently; the effective contract gate is the later of:
1. the statutory standstill expiry calculated from the legally effective proposed-award notice; and
2. the supply time of every information request that legally extends the standstill.

The application must not infer that a request is timely or legally extends the period solely from its existence. Capture a reasoned, authorised legal/procurement determination, its decision-maker, evidence and timestamp. Until that determination is recorded, fail closed and prevent contract execution.

**Current runtime boundary:** the branch now records request receipt, a reasoned determination, and response-supply evidence as separate hash-chained events. The request recorder cannot determine their own request; the decision-maker cannot be the sole actor recording response supply. Event retries are payload-bound and idempotent. The runtime also exposes a standstill-status query that derives the effective expiry from the original calendar-based expiry and any recorded supply dates for requests determined to extend the period. It fails closed for undetermined requests and unanswered extending requests. The runtime does not yet calculate the statutory request window, independently validate legal authority, or enforce the status through a contract-execution gate.

## 4. Contract and performance security

Contract execution is a separate state from award approval and proposed-award notification. The contract record must be immutable/versioned and include:
- approved tender and winning bid/vendor references;
- contract number, scope, currency, value and term;
- final contract document evidence reference and SHA-256 digest;
- authorised signatories and authority evidence for each party;
- each signature date/time and execution evidence;
- whether performance security is required, the legal/tender-document basis, type, amount/currency, issuer, instrument/reference, issue/expiry dates and evidence;
- independent verification status, verifier and evidence;
- any waiver/non-requirement decision with authority and reason.

The execution command must re-read and enforce, in one transaction:
- tender is awarded and proposed-award notice is complete;
- standstill has expired under the recorded approved calendar versions;
- no unresolved information request legally extends the standstill;
- no active challenge, suspension, injunction or other recorded legal hold blocks execution;
- contract parties and winning bid still match the approved award;
- required performance security is independently verified and valid;
- signatory authority evidence is present.

Do not permit generic CompanySetting CRUD to mutate these records. A signed contract is never edited in place; amendments are separate linked instruments with their own approval and signatures.

## 4.1 Contract amendments and variations

The runtime now supports an append-only amendment sequence linked to an already executed contract:
- proposal records the original executed-contract event, amendment number/reference, reason, proposed document SHA-256, revised value and end date, approval-authority evidence, and performance-security revalidation evidence where the original contract required security;
- a different actor records a reasoned accept/reject review with reviewer-authority evidence;
- execution requires an accepted review, a signed document whose digest matches the proposal, signatory identity/role and authority evidence, and a third actor distinct from proposer and reviewer;
- a later amendment cannot be proposed until the previous amendment has been independently reviewed and executed; event retries remain idempotent, including a proposal retry after execution;
- the amendment is a new signed instrument. The original contract event and prior amendment events are never modified.

The current implementation is an evidence-backed workflow, not a legal or financial posting engine. Approval authority, variation grounds, thresholds, procurement-method restrictions and security sufficiency are recorded as manual evidence references and are not resolved against a statutory rule engine, delegation register, issuing bank or provider. It does not yet adjust purchase-order commitments, budget encumbrances, payment schedules, GL balances or contract-performance measures. Those downstream accounting/procurement effects must be separately approved and reconciled before this workflow is treated as complete. Written Zimbabwe legal/PRAZ confirmation is required before production enforcement.


## 4.2 Financial integration of executed contract amendments — implementation specification (2 December 2026)

**Status: design and gap analysis only; no financial posting is implemented by the procurement amendment events.** The current amendment event records revised contract value and term, approval evidence and execution evidence. It does not identify a purchase order, commitment, budget line, payment schedule or GL journal. Do not infer those relationships from vendor, tender or amount equality.

### Existing financial control to reuse

The public-sector budget-control path already creates a `Commitment` for an approved `PurchaseOrder` through `PublicSectorService.CommitAsync`. It requires the PO to be approved, the PO and fund centre to match, the commitment amount to equal the PO total, and any budget override to have an independently approved workflow. `RealiseCommitmentAsync` reduces the outstanding encumbrance as posted AP invoices are processed and shares the posting transaction so budget commitment realisation and GL actuals do not diverge. Repository inspection confirms that `Commitment` is currently a mutable aggregate with `FundCentreId`, `PurchaseOrderId`, `Amount`, `RealisedAmount`, `Status`, `CommittedDate` and `ReleasedDate`; it is not an append-only adjustment ledger. `PurchaseOrder` currently has vendor, issue/expected-delivery dates, status, total, approver, optional fund centre/grant and lines; it does not carry a contract-lifecycle event link or an explicit currency field. Therefore a new immutable adjustment entity/ledger and an explicit, independently approved contract-to-PO linkage are required. Do not mistake the mutable `Commitment` aggregate for historical amendment evidence.

### Required explicit linkage

Before an amendment can affect financial records, require a separately authorised linkage from the immutable `ProcurementContractExecuted` event to the relevant company-owned PO and active budget commitment. Validate the tender, awarded vendor, PO vendor, contract currency, company, fund centre, source procurement reference and original approved amount. Where a contract legitimately spans multiple POs or budget lines, require an independently approved allocation schedule whose allocations sum exactly to the amendment delta. Ambiguous, missing or cross-company links must block financial application.

### Append-only adjustment ledger

Do not overwrite the original contract event, PO approval evidence or commitment history. Introduce a dedicated append-only commitment-adjustment record as a new immutable entity and persistence ledger; inspection of the current `Commitment` class found no append-only adjustment ledger with at least:

- company, tenant, PO and commitment identifiers;
- original contract-execution event, amendment-proposal event, accepted-review event and executed-amendment event IDs;
- amendment sequence/reference and unique idempotency key;
- signed delta, currency, base-currency delta and the approved FX quote/source/date where conversion is required;
- outstanding commitment before and after the adjustment, realised amount at the time, and resulting commitment status;
- budget/fund-centre allocation and any required approved budget-override workflow;
- preparer, independent approver, execution actor, effective date, reason and supporting evidence digest/reference.

The original commitment amount and every prior adjustment must remain reconstructable. Enforce unique amendment-event application and database-level immutability for accepted adjustments. A rejected, pending or merely proposed amendment must never change the commitment.

### Posting rules and safeguards

1. Apply the adjustment only after amendment acceptance and signed execution have both been verified against the hash-chained procurement events.
2. Acquire transaction locks for the contract/tender, PO and commitment in a deterministic order. Re-read all source events and balances inside the same database transaction.
3. Compute the new authorised commitment ceiling from the original PO/contract amount plus all previously applied, executed amendment deltas. Do not use the most recent UI-supplied value as the source of truth.
4. Reject a reduction that would put the commitment below amounts already realised through posted AP invoices, unless a separately designed and approved decommitment/reversal workflow proves that the underlying liability is cancelled. Never reverse posted AP/GL entries merely because a contract amendment reduces future scope.
5. For increases, re-run available-budget validation against the existing fund-centre ledger. Any override must use the existing independent `PublicSectorBudgetOverride` approval chain; an amendment's approval-authority evidence is not a substitute for budget-override approval.
6. For reductions, release only the unspent, unrealised portion. Preserve realised amounts and posted GL/AP history. Record the release as a negative commitment adjustment, not a deletion or rewrite.
7. Require currency consistency or an explicitly approved FX conversion policy with retained quote provenance. Do not silently compare contract currency to base-currency commitment values.
8. Enforce idempotency by amendment event and payload fingerprint. A retry returns the original adjustment; a changed payload or a second application fails.
9. Record a separate reconciliation exception if the PO/commitment is absent, closed, already fully realised, mismatched, or not safely adjustable. Do not mark the procurement amendment financially complete.




### 4.2.3 Explicit contract-to-purchase-order linkage — implementation update (2 December 2026)

The branch now has an evidence-backed, maker-checker linkage workflow exposed through:
- `POST api/v1/public-sector/tenders/{id}/contracts/purchase-order-link/propose`;
- `POST api/v1/public-sector/tenders/{id}/contracts/purchase-order-link/review`.

The proposal is appended to the tender's hash-chained procurement event register and records the executed contract event, PO, commitment, awarded vendor, fund centre, contract/PO values and currencies, and approval-authority evidence. A different actor must independently accept or reject it. The proposal and review both re-read the company-scoped PO and commitment, serialize against the existing PO-commitment and commitment locks used by AP/release operations, and reject stale, cross-company, vendor, fund-centre, amount, currency or status mismatches. The contract value is resolved from the latest executed amendment event, not the original draft value. Idempotency remains actor- and payload-bound. A rejected proposal can be replaced; pending or accepted links reserve the PO.

**Current boundary:** only a one-contract/one-PO linkage is accepted, and the PO change-order schedule must reconcile exactly to the latest executed amendment value and currency. Multi-PO or partial allocations remain blocked until an independently approved allocation schedule exists. A separate PO change-order proposal, independent review and signed execution workflow now applies the complete replacement line schedule and the linked commitment movement in one database transaction. It preserves received quantities and received-line pricing, rejects stale line/header/commitment snapshots, enforces the realised-AP floor, reuses the existing budget → PO → commitment locks, and requires the existing exact independent budget-override workflow when an increase exceeds available budget. It does not generate payment schedules or GL journals.

### 4.2.4 Purchase-order denomination controls — implementation update (2 December 2026)

The branch now contains a first currency-control increment, superseding the earlier finding that purchase orders had no currency field:

- `PurchaseOrder.Currency` is an immutable, nullable three-letter ISO currency snapshot. Migration `20261202190000_AddPurchaseOrderCurrency` deliberately leaves historical values null because the vendor master cannot prove the denomination of an old contract.
- `SupplyChainService.CreatePurchaseOrderAsync` copies and validates the vendor currency. For a public-sector PO linked to a fund centre, creation fails closed unless the PO currency equals the company's functional currency. This prevents a foreign-currency PO total from being treated as a base-currency encumbrance without conversion.
- `SupplyChainService.ApproveAsync` repeats the public-sector currency check at approval and rejects legacy POs with unknown currency.
- AP invoice capture requires the invoice currency to match the immutable PO currency. A linked commitment must belong to that PO and fund centre. AP posting continues to realise the commitment using the invoice's base-currency amount.
- The commitment-creation path rejects a PO whose currency does not equal the company's base currency before recording the encumbrance.

This is a conservative same-currency control, not an FX conversion workflow. No approved PO-to-base FX snapshot, rate-source provenance, rate approval, or foreign-currency public-sector commitment valuation is implemented. Commercial POs may retain a foreign currency, but must not be used to create a public-sector fund-centre commitment under the current control. Historical PO currency remains unknown until independently reconciled; do not infer it from current vendor master data.

Remaining currency work is therefore:
1. decide whether foreign-currency public-sector commitments are in scope; if yes, introduce an approved, immutable FX quote snapshot using the existing approved exchange-rate model, with source, rate date, approver and deterministic rounding;
2. reconcile legacy PO/commitment denominations from original contractual evidence and record the reviewer and evidence; never bulk-backfill from today's vendor currency;
3. ensure AP posting applies the PO's approved conversion basis (or a separately approved invoice-date variance policy) and records any FX variance independently;
4. add PostgreSQL tests for changed vendor currency after PO creation, unknown legacy currency, rate approval/provenance, cross-currency rejection, AP matching, and rollback.

Until a controlled FX policy exists, the current same-currency public-sector restriction must remain in force. Do not weaken it to permit foreign-currency commitments merely to support contract amendments.

### 4.2.2 Purchase-order approval and payment-schedule findings

- `SupplyChainController.ApprovePo` wraps PO approval and commitment creation in one transaction. It calls `SupplyChainService.ApproveAsync`, then creates the commitment for `approved.Total` when a fund centre is present. Amendment financial application must not bypass the approved PO and its existing fund-centre allocation.
- `SupplyChainController.ReceiveGoods` deliberately does not release the commitment: goods receipt is not AP liability recognition. The encumbrance remains until AP invoice posting realises the base-currency expense.
- The PO cancellation endpoint sets the PO status and calls `CancelCommitmentForPoAsync`, but the endpoint itself does not wrap those two operations in one explicit outer transaction. This existing cancellation atomicity should be reviewed separately; amendment code must not reuse this cancellation route or method to implement a partial reduction.
- Repository search found `PrepaymentSchedule` and `PrepaymentScheduleLine`, but no contract payment-milestone/payment-schedule model or amendment-aware payment-run linkage. `PrepaymentSchedule` is a prepaid-expense amortisation schedule and is not a substitute for a contract payment schedule. Therefore payment-schedule integration is currently a model gap, not a field update to an existing contract schedule.


### 4.2.1 Verified posting and release call-chain findings

Further source inspection on the PR branch confirms the following implementation details:

- `ApService.PostInvoiceAsync` (AP posting core) runs inside `_db.InTransactionAsync`. It validates the invoice's PO and commitment, performs three-way match where configured, posts the GL journal, marks the invoice Posted, saves, and then calls `PublicSectorService.RealiseCommitmentAsync` before the outer transaction completes. The realisation amount is `round(invoice.Subtotal * invoice.ExchangeRate, 2)` and is therefore a base-currency amount.
- `PublicSectorService.RealiseCommitmentAsync` acquires the advisory lock `public-sector-commitment:{companyId}:{commitmentId}`, reloads the commitment, checks Active status and remaining amount, increments `RealisedAmount`, and closes the commitment when fully realised. The adjustment operation must acquire this exact same lock before reading or changing the commitment; a different lock namespace would not serialize against AP realisation.
- PO-level release acquires `public-sector-po-commitment:{companyId}:{purchaseOrderId}` and then the commitment lock. Explicit release and cancellation also acquire the commitment lock. These existing release paths can release/cancel an active commitment even when `RealisedAmount` is non-zero. A contract amendment must not call these methods as a shortcut for a partial reduction; it must preserve realised AP amounts and calculate the remaining unspent balance itself.
- The existing database constraint `CK_Commitments_RealisedAmount` requires `0 <= RealisedAmount <= Amount`. Any reduction must maintain this invariant; a reduction below realised expenditure must fail before any write. A positive increase or safe reduction must update the aggregate and append the immutable adjustment record in the same transaction.
- `PurchaseOrder` currently has no currency or exchange-rate property. `CommitAsync` commits `PurchaseOrder.Total` directly, while AP realisation uses invoice base currency (`Subtotal * ExchangeRate`). Consequently, the implementation must not assume foreign-currency purchase orders are supported or perform an implicit FX conversion. First establish the PO amount's functional-currency contract from the PO creation/approval workflow; if it is not explicitly enforced, add a versioned currency/FX provenance model and reconcile existing data before enabling adjustments.

These findings make the shared commitment lock, transaction nesting, release/cancellation paths, realised-amount check constraint and currency basis mandatory acceptance criteria for the implementation.

### Payment schedules and GL boundary

The current procurement amendment payload does not contain payment milestones or schedule identifiers. Before changing payment schedules, identify the actual schedule entity/service and its approval, invoice-allocation and payment-run dependencies. Require a separately approved, versioned revised schedule linked to the executed amendment; preserve paid/posted amounts and prevent a schedule edit from changing an approved payment run. If no schedule exists for the linked contract, record that fact rather than inventing one.

A commitment/encumbrance adjustment is a budgetary-control movement, not by itself a GL journal. Do not post a GL entry solely for an encumbrance change. Any accounting consequence (for example, a recognised liability, provision, onerous-contract assessment, cancellation of an accrued obligation or asset/capital-project change) must follow the applicable accounting workflow, approval and source evidence independently. The procurement amendment service must not manufacture accounting entries.

### Required tests before this can be called implemented

- proposed/rejected amendments have no financial side effects;
- executed amendment applies exactly once across retries and concurrent requests;
- PO/contract/vendor/company/currency/fund-centre mismatches fail closed;
- increases revalidate budget and require the existing override workflow when needed;
- reductions cannot fall below realised AP amounts and release only unspent commitment;
- partial AP realisation remains correct after both positive and negative adjustments;
- multiple sequential amendments calculate from the complete immutable adjustment history;
- multi-PO allocations reconcile exactly and reject rounding/unallocated residuals;
- FX quote provenance and rounding are deterministic where cross-currency amendments are permitted;
- adjustment and PO/commitment state changes roll back atomically on failure;
- tenant/RLS isolation, direct-SQL immutability, duplicate event application and concurrent PO/commitment changes are tested against PostgreSQL;
- payment schedule changes preserve paid amounts, posted invoices and released payment runs;
- no GL journal is created for an encumbrance-only adjustment.

This specification is not a claim that the adjustment entity, API, migration, payment-schedule integration or tests have been implemented. The next code increment must inspect the `Commitment` database configuration/triggers and every PO/AP realisation/release call site, then add a new immutable adjustment ledger and explicit linkage without weakening the existing aggregate's budget and AP invariants.

## 5. Award publication

Record the statutory publication deadline from the immutable award-decision event using Zimbabwe-local calendar-month arithmetic (`DateOnly.AddMonths(1)`), not an assumed 30-day duration. The award event is captured in the same transaction that finalises the tender award; the proposed-award notice and later contract signature are not substituted as the section 68 clock's start. The current software calculation is a control implementation and remains subject to legal/PRAZ confirmation of the correct award-date convention and time computation.

The evidence command captures both statutory duties: (1) publication of the award notice in the same manner as the original procurement notice, including channel, publication timestamp, reference, evidence reference, optional public URL and published-content SHA-256; and (2) transmission of a copy to the Authority, including its own timestamp, submission reference and evidence reference. An independent actor must review the combined evidence snapshot with a reason and authority-evidence reference. A URL alone does not prove publication or Authority receipt. Late publication remains visible as a breach; it is never backdated or suppressed. SI 2025-77 expressly extends the section 68 publication requirement to direct procurement, restricted bidding, framework agreements and consultancy services. No PRAZ/e-GP provider or cryptographically authenticated receipt is integrated; current evidence is manually attested. A daily `procurement.award-publication.deadlines` scheduled job scans each company's immutable award/publication events and raises a tenant-scoped, fingerprinted `ControlException` for missed or late publication. The exception is visible in the existing controls register and follows its ordinary investigation/review lifecycle. The scheduler does not send bidder/Authority notifications or make a legal determination; those integrations remain external.

## 6. Challenge / review holds

A section 73 challenge record must capture claimant, standing/identity evidence, filing and receipt timestamps, challenged decision/stage, grounds, requested relief, fee/evidence references where applicable, decision-maker, statutory forum, status, determination, reasons and outcome evidence.

A challenge is not automatically a stay in every circumstance. The application must record an authorised determination of whether a statutory or competent-authority suspension/hold applies. Any active hold blocks the affected lifecycle transitions until formally lifted or determined, with the lifting authority and evidence retained.

**Current runtime boundary:** the event log records challenge filing, an independently determined suspensive/non-suspensive effect, and an independently evidenced hold-lift event. The standstill-status endpoint exposes unresolved challenge determinations and active holds. Contract draft/version snapshots, independent performance-security verification attestations and contract-execution events are now also recorded in the same immutable, tenant-scoped, hash-chained event register. The execution command re-reads the tender award, exact winning bid, standstill, information-request and challenge state, contract digest, security amount/currency/expiry, and maker-checker separation inside one transaction. It fails closed when the standstill or any recorded blocker remains active.

This remains an evidence-backed workflow, not a complete legally certified contract system: security verification and signatory authority are manual evidence attestations, not issuer/identity-provider verification; signatory authority is not yet resolved against a formal delegation-of-authority register; legal deadlines, standing, forum jurisdiction, fees, the section 67(2) extension rule and the correctness of legal determinations require written Zimbabwe legal/PRAZ confirmation. The current contract/security snapshots are immutable event payloads, not yet separate relational contract and instrument tables. The signed-document reference does not constitute a qualified electronic signature.

## 7. Persistence and security requirements

The current implementation uses typed, versioned event payloads in the tenant-scoped append-only procurement lifecycle register; contract and security payloads are immutable snapshots, not separate relational tables. A later migration may normalise contract and instrument records for operational querying, but must preserve the event log as the immutable evidence history. Do not use a single mutable JSON setting as the authoritative legal register. Enforce:
- CompanyId ownership on every relationship and lookup;
- unique tenant-scoped sequence/reference constraints;
- append-only event/evidence history;
- optimistic concurrency plus transaction-scoped tender lifecycle locks;
- preparer/reviewer separation for legal determinations, security verification and publication;
- idempotency for notification dispatch callbacks;
- no cross-company access through IDs, exports, background jobs or evidence links.

External delivery, PRAZ publication/e-GP integration and legally binding electronic signatures require separately configured providers and certification. A local evidence reference is not proof of successful external delivery or publication.

## 8. Required automated tests

1. No standstill clock when any entitled bidder notification is missing or failed.
2. Recipient population is snapshotted and cannot be silently changed.
3. Fourteen statutory working days skip weekends and approved public holidays.
4. A missing/unapproved calendar year fails closed.
5. Calendar version provenance is retained and later calendar edits do not rewrite a running clock.
6. Contract execution fails while the standstill remains active and succeeds after expiry only when the tender, bid, information-request, challenge, security and segregation-of-duties gates pass (current tests use an injected clock).
7. Each legally extending information request independently blocks execution until supply is evidenced.
8. An unresolved legal determination for an information request blocks execution.
9. An active challenge/suspension blocks the affected transition; a properly evidenced lift releases only that hold.
10. Required but absent, expired, mismatched or unverified performance security blocks execution.
11. Cross-tenant tender, bidder, evidence and contract identifiers are rejected.
12. Concurrent execution attempts cannot create duplicate contracts or bypass the standstill.
13. Section 68 deadline uses Zimbabwe-local calendar-month arithmetic from the immutable award-decision event; both publication and Authority-copy transmission require evidence and independent review; late completion remains a retained exception and is raised by the daily tenant-scoped control-exception job.
14. Contract amendments create new linked records and never mutate the executed instrument.
15. Audit events record before/after lifecycle state, actor, evidence and correlation/idempotency reference.
16. The daily section 68 monitor raises one tenant-scoped, fingerprinted control exception for each overdue or late tender and does not duplicate it on repeated scheduler runs.
17. Cross-tenant tender identifiers and publication commands are rejected; the tenant-scoped monitor cannot see or raise exceptions for another tenant's lifecycle events.
18. Two concurrent publication submissions from separate DbContexts with the same actor, payload and idempotency key produce one immutable event; a fresh-context hash-chain read verifies successfully.
19. Two concurrent contract-execution attempts with the same actor, payload and idempotency key produce one executed-contract event; standstill and maker-checker gates remain enforced.

## 9. Legal validation gate

Before enabling production enforcement, obtain written Zimbabwe legal/PRAZ confirmation of the exact section 55 notification requirements, the applicable section 67(2) request window and extension mechanics, the section 68 one-month publication calculation, section 73 challenge/standstill effects, and performance-security requirements for each procurement method/category. This design is a software control specification, not a legal opinion.


## 10. Commitment movement history foundation — 2 December 2026

PR #28 adds a separate `CommitmentLedgerEntry` table for the existing public-sector budget encumbrance lifecycle. Each commitment creation, AP realisation, explicit release and PO cancellation appends a sequenced row in the same transaction as the existing `Commitment` aggregate update. Rows retain event type, amount movement, realised movement, outstanding balance snapshot, reason, source reference, actor and UTC timestamp. A PostgreSQL trigger rejects UPDATE, DELETE and TRUNCATE operations. The register is tenant-filtered and its commitment foreign key is restrictive. Existing commitments are backfilled as `OpeningBalance` snapshots using their current amount, realised amount and outstanding balance. The migration explicitly does not claim to reconstruct movements before the ledger existed. AP posting now records the AP invoice number and invoice ID in each realisation source reference. The company-scoped history is exposed newest-first through the permission-protected endpoint with bounded pagination (maximum 500 rows per request). The company-scoped history is exposed through the permission-protected `GET api/v1/public-sector/commitments/{id}/ledger` endpoint. A database insert guard serializes writers, verifies that the entry's CompanyId matches the referenced commitment, enforces consecutive sequence numbers and permitted event transitions, and reconciles each movement to the commitment aggregate. This prevents forged cross-company rows, sequence gaps and false outstanding-balance snapshots.

This foundation preserves the movement history of existing operations but does not yet permit controlled commitment amount adjustments. In particular, procurement amendment events still lack an explicit executed-contract-to-PO/commitment relationship. Do not apply an amendment to a commitment by matching only vendor, tender, amount or currency. The next financial increment must establish that link explicitly, require independent authority approval, revalidate available budget and the realised-amount floor, use the existing commitment transaction lock, and apply the adjustment atomically with the amendment execution record. The same-currency public-sector guard is implemented; approved foreign-currency conversion and evidence-based legacy PO reconciliation remain separate prerequisites if foreign-currency commitments are later enabled.

### 4.2.5 Controlled commitment amount adjustment

An active commitment can now be adjusted through `POST api/v1/public-sector/commitments/adjust`. The operation is permission-protected and transactional; it acquires the existing budget, PO and commitment locks in the same order as commitment creation, then re-reads the records. Each adjustment appends a `CommitmentLedgerEntry` of type `Adjusted` with a signed amount delta and a unique idempotency-derived source reference. It does not rewrite prior ledger rows. A reduction is rejected if the revised commitment would be non-positive or below expenditure already realised. An increase that exceeds available budget requires an independently approved `PublicSectorBudgetOverride` workflow for the exact increase, PO, fund centre, submitting actor and reason. The evidence reference and adjustment are captured in the audit trail.

This is a controlled commitment adjustment primitive and is now orchestrated by the separately reviewed/executed PO change-order workflow. The workflow changes the approved PO line schedule/header and linked commitment in the same outer transaction, appending the signed adjustment to the immutable commitment ledger. Standalone callers must not use this primitive to alter a contract-linked commitment outside that workflow. Multi-PO allocation remains unsupported. PostgreSQL tests now cover successful execution/replay, failed budget-override rollback, received-line safeguards, stale snapshots, realised-expenditure floors and concurrent execution idempotency; full CI verification is recorded separately in the readiness tracker.

### 4.2.6 Decision replay integrity

Amendment review, amendment execution and contract-to-PO linkage review retries are now bound to the original actor and complete decision/instrument payload. A retry using the same idempotency key returns the original immutable event only when the actor and payload match exactly. Reusing the key with a different reviewer, executor, acceptance decision, reason, authority evidence, signed-document digest or signatory evidence is rejected. A second independent decision cannot overwrite the first. Regression assertions cover conflicting amendment-review and signed-amendment execution retries. These checks are complemented by the separately reviewed/executed PO change-order workflow and atomic PO/commitment orchestration described below. They do not replace statutory variation assessment, formal delegated-authority validation or legal/PRAZ approval.

### 4.2.7 Commitment adjustment ledger database enforcement

The commitment ledger's amount-delta constraint now permits signed encumbrance adjustments while keeping realised movement and outstanding balance non-negative. The PostgreSQL append-only trigger validates an Adjusted entry against the previous outstanding balance and the current active commitment aggregate. Realisation, release and cancellation retain their separate reconciliation rules. The EF model, migration and model snapshot carry the same check constraint. This is required for reductions to be recorded as negative signed movements rather than falsified positive entries.

### 4.2.8 Commitment ledger relational integrity

The ledger migration now includes the conventional `CommitmentId` foreign-key lookup index as well as the unique company/commitment/sequence index. The EF snapshot records both indexes. The PostgreSQL insert guard serializes writers per commitment, verifies company ownership, enforces first-entry opening-balance reconciliation, and validates each subsequent Adjusted, Realised, Released or Cancelled movement against the previous ledger balance and current commitment aggregate. The integration suite must pass against a clean PostgreSQL database before this control is considered verified.
### 4.2.9 Executed contract amendment to PO change-order orchestration

The workflow now completes the one-contract/one-PO financial path:

1. The contract amendment must be the latest executed amendment for the original contract and have an accepted independent review.
2. The change-order proposer must be distinct from the amendment proposer, reviewer and executor, and from the original contract-link proposer/reviewer.
3. The change-order proposal must reference the accepted contract-to-PO link, exact PO and active commitment. It captures a full replacement line schedule, old/new quantities and unit costs, received quantities, line totals, original PO total, original realised amount, original line-snapshot SHA-256, revised contract value/currency, reason, document digest and authority evidence.
4. Every existing PO line must be included exactly once. Existing item identity cannot be changed; quantities cannot be reduced below received amounts; unit cost cannot be changed after a receipt; new lines must reference active company inventory items. The replacement line total must equal the latest executed amendment value and cannot be below realised AP expenditure.
5. A different reviewer must accept or reject the proposal. Review revalidates the amendment, accepted link, PO header/lines, vendor, fund centre, currency and active commitment.
6. Execution requires an accepted review, exact reviewed document digest, signed instrument evidence, signatory identity/role/authority evidence, and a third actor independent of the change-order proposer/reviewer and all amendment/link actors.
7. Execution acquires the existing budget → PO → commitment advisory locks, re-reads the source records, and applies the replacement PO lines/header and signed commitment adjustment inside one outer database transaction. A failed budget override or stale snapshot rolls back all writes. The commitment adjustment reuses AdjustCommitmentAsync, preserving the append-only Adjusted ledger entry and exact budget-override approval check.
8. Execution is idempotent by actor and full signed-instrument payload. Concurrent retries produce one execution event and one commitment movement.

API routes:
- `POST api/v1/public-sector/tenders/{id}/contracts/purchase-order-change-orders/propose`
- `POST api/v1/public-sector/tenders/{id}/contracts/purchase-order-change-orders/review`
- `POST api/v1/public-sector/tenders/{id}/contracts/purchase-order-change-orders/execute`

The public-sector lifecycle action builder now exposes proposal, review and execution commands and binds each to the correct immutable source-event type. The workflow does not create or modify a payment schedule and does not post a GL journal merely for an encumbrance change. It currently supports one linked PO only; multi-PO allocation and any FX-funded commitment require separate approved allocation and currency/FX provenance models. Approval evidence and signatory authority are manually attested references; the system does not yet verify a delegation register, legal variation threshold/ground, issuer security or electronic signature cryptographically.

PostgreSQL integration coverage includes successful PO/commitment application and idempotent replay, budget-override failure rollback, received-line repricing/quantity protections, stale source snapshots, realised-AP floor, and concurrent execution retry. Frontend unit tests cover the three lifecycle action definitions and their source-event mappings. All controls remain subject to the full backend/PostgreSQL, frontend, migration-drift and clean-install CI run before this increment is marked verified.
