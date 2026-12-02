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
