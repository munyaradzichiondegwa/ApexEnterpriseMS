# Legacy procurement schedule backfill

Legacy tenders created before regulated procurement scheduling was enforced do not receive inferred dates, estimates, or committee routes. The evaluation gate remains closed until an authorised procurement officer records a source-backed backfill.

## Endpoint

`POST /api/v1/public-sector/tenders/{tenderId}/procurement-schedule/backfill`

Requires `PublicSectorTendersAward`. Supply the original Gazette publication date and procurement scope, the closing and scheduled opening instants exactly as published, the opening venue and bidding-document clause, the procurement category and complete estimate basis, contemporaneous FX evidence where the estimate is not in USD, the original published bidding-document evidence reference, and an idempotency key.

Both timestamps must include Zimbabwe Standard Time (UTC+02:00). The closing instant must exactly match the tender's stored submission deadline. The service recalculates the 20/40-working-day minimum against approved, versioned Zimbabwe holiday calendars, validates that the actual closing date is a working day, and recalculates the statutory evaluation-committee threshold from the sourced estimate.

## Safeguards

- The backfill is available only while the tender remains in the open state.
- It requires an active user in the same company.
- It does not invent or alter the historical Gazette date, closing date, opening date, venue, clause, estimate, or FX rate.
- A non-USD estimate requires its FX source and an effective date no later than the tender closing date.
- Existing schedules cannot be overwritten. An exact retry with the same actor, idempotency key, and complete source payload returns the original schedule; a changed payload is rejected.
- The original bidding-document reference is retained on the schedule and an audit event records the backfill.
- Missing historical approved calendar years or a closing date shorter than the statutory minimum block the backfill. They require legal/records review and must not be bypassed by manually entering a lower working-day count.

This operation records historical evidence; it does not certify that the original procurement complied with the law. Legal/PRAZ review and validation of the supplied source documents remain necessary.
