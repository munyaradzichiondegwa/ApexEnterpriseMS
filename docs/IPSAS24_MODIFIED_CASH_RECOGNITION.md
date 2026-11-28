# IPSAS 24 — Modified-cash recognition

## Implemented controls

- Approved, versioned policy by budget version, effective dates and reporting period.
- Explicit source-event class and approved mapping to a budget-version line.
- Recognition, liquidation and reversal events with separate draft, pending-certification, certified and rejected states.
- Commitment ceiling validation and prevention of duplicate source-event recognition.
- Independent certification and audit evidence.
- AP settlement evidence validation before liquidation.
- Revalidation of certified ledger events when producing the IPSAS 24 budget comparison.

## Separate disclosure treatment

The IPSAS 24 budget comparison returns a `ModifiedCashDisclosures` collection for certified events governed by policies marked `DiscloseSeparately`. These events are validated against the same approved policy, commitment, goods-receipt, reporting-period, mapping and certification controls as included events, but they are not added to comparable budget actuals.

The disclosure lines carry the policy reference, event type, event date, signed amount, approved budget currency, budget-line reference/description and evidence reference. Recognition is positive; a certified reversal or liquidation is negative. This produces the period-end net outstanding amount without treating separately disclosed events as budget actuals.

Policies marked `IncludeInBudgetActual` continue to feed comparable budget actuals, with recognition positive and reversals/liquidations negative. The two treatments are mutually exclusive at policy level and must not be double-counted.

## Current source-event boundary

The live source adapter currently supports goods-receipt events, AP settlement liquidation and certified reversal. Service-acceptance, construction-milestone and other commitment event classes remain unsupported until their source systems provide equivalent independently evidenced acceptance events.

The generic goods receipt currently records quantity received, not a complete quality-acceptance workflow. The existing modified-cash recognition path must not be treated as production-ready for goods that have not been independently accepted. A separate goods-acceptance control is still required before the recognition policy can be activated for operational use.

## Release gates

- Add independent accepted/rejected quantity and acceptance evidence to goods-receipt lines.
- Revalidate accepted quantity and acceptance actor at certification and report generation.
- Add source adapters for services and construction milestones only when the underlying modules can provide equivalent evidence.
- Complete PostgreSQL integration tests for both `IncludeInBudgetActual` and `DiscloseSeparately` policies.
- Obtain IPSAS 24 and public-sector accounting policy sign-off.
