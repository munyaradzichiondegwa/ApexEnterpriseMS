# Procurement prequalification workflow

The current internal workflow records prequalification against a tender as hash-chained procurement lifecycle events. It is an internal evidence-capture workflow; it is not a public vendor self-service portal and it does not replace the procuring entity's approved criteria or PRAZ/legal review.

## Endpoints

- `POST /api/v1/public-sector/tenders/{tenderId}/prequalification/notice` — record the Gazette publication date, notice reference, published criteria reference, notice evidence and idempotency key. The server calculates the 15-working-day application deadline using approved, versioned Zimbabwe holiday calendars.
- `POST /api/v1/public-sector/tenders/{tenderId}/prequalification/applications` — record a company-registered vendor's application reference, submission timestamp and evidence reference. Late, pre-notice, duplicate-vendor and post-evaluation submissions are rejected.
- `POST /api/v1/public-sector/tenders/{tenderId}/prequalification/applications/{applicationEventId}/decision` — record an independent, reasoned acceptance or rejection with authority evidence. A decision cannot be finalised before the application period closes, and the application recorder cannot decide their own application.
- `GET /api/v1/public-sector/tenders/{tenderId}/prequalification` — retrieve the notice, statutory deadline, calendar versions and tender-specific application register.

All endpoints require `PublicSectorTendersAward`. The authenticated actor is server-derived; do not send an actor ID in the request.

## Enforcement and audit

- Once a prequalification notice exists, the bid-submission service requires the vendor to have an accepted application in that tender's register.
- A prequalification decision is tender-specific. It does not grant or revoke the vendor's global `IsApproved` status.
- Notice, application and decision events are appended to the tender's hash-chained lifecycle history. Exact idempotent retries return the original event; conflicting payloads are rejected.
- The statutory deadline is 15 working days from the Gazette publication date, excluding weekends and dates in the approved calendar versions. If a required calendar year is unavailable or unapproved, calculation fails closed.
- Evidence references are recorded for the notice, application and decision. The internal workflow does not independently authenticate a Gazette copy, cryptographically validate physical signatures, deliver notices to bidders, or certify an external prequalification portal.
- A formal correction to an already recorded notice is not an overwrite; it requires a separately approved correction process. Existing events remain immutable.

The system records the supplied legal and evidential basis. Legal/PRAZ confirmation of the criteria, method, application rules and any sector-specific requirements remains a production acceptance prerequisite.


## Bid submission boundary

The current `POST /api/v1/public-sector/tenders/{tenderId}/bids` endpoint is an internal, staff-mediated submission route. It requires the dedicated `public-sector.tenders.bids.submit` permission; the authenticated staff actor is audited and cannot submit anonymously. The service validates that the vendor belongs to the procuring company, is approved and not blacklisted, holds current registration and tax-clearance evidence, satisfies any tender-specific prequalification decision, and has not already bid. The server supplies the submission timestamp and records late bids as rejected.

This is deliberately not represented as a public bidder portal. A production vendor portal must authenticate a vendor organisation and its authorised representatives independently of staff accounts, enforce vendor-to-company/representative scope, support secure document upload and receipt acknowledgements, and prevent the caller from choosing another vendor's identity. Do not expose the internal endpoint anonymously or remove its permission requirement as a workaround.


## Bid evaluation access control

- Bid capture uses the dedicated `public-sector.tenders.bids.submit` permission.
- Bid scoring requires `public-sector.tenders.award` at the API boundary and is separately constrained in the service to a current, non-conflicted voting evaluation-committee member or the recorded PMU evaluation officer, according to the tender's statutory threshold route.
- Evaluation scores remain subject to the tender-locked weighting matrix; a caller cannot change weights after the first scored bid. The award path requires every eligible bid to be scored and selects only the highest-scoring eligible bid.
