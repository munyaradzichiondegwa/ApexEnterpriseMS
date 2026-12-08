# Procurement evaluation report control

## Purpose

Award approval and final award now require a structured evaluation-report attestation in addition to an independently accepted Section 69 `EvaluationReport` file-register entry. The file register continues to verify the retained bytes, SHA-256 digest, retention schedule, confidentiality and independent document review. The attestation binds that exact file version to the live eligible-bid population and the locked score matrix.

## Workflow

1. Complete public opening, qualification/responsiveness assessment and scoring for every timely eligible bid.
2. Register the signed evaluation report as a Section 69 `EvaluationReport` document, verify its stored bytes and digest, and obtain independent file-register acceptance.
3. Submit the structured attestation through `POST /api/v1/public-sector/tenders/{id}/evaluation-report/attestation`.
4. An independent reviewer who is not the submitter, a committee member or a PMU evaluation participant records the decision through `POST /api/v1/public-sector/tenders/{id}/evaluation-report/attestation/{attestationEventId}/review`.
5. Award approval and final award recheck the latest report file version, accepted independent review, retained/non-held status and server-derived score snapshot. Any changed eligible bid, score, weighting, price, submission timestamp or ranking invalidates the attestation until a new report version is registered and attested.

## Server-side reconciliation

The server, not the client, snapshots every eligible bid and the locked evaluation weights. The snapshot contains bid/vendor IDs, bid price, submission timestamp, price/technical/local-content scores, total score and each weight. It recalculates the weighted total and rejects a mismatch. The recommended vendor must be the highest-ranked bid using the same score, price and submission-time tie-break sequence as award approval.

The attestation records:
- the exact accepted Section 69 file proposal event and SHA-256 digest;
- criteria version and criteria evidence reference;
- responsiveness/qualification assessment evidence reference;
- arithmetic-correction reconciliation evidence reference;
- currency-conversion evidence reference;
- signed-report/signature evidence reference;
- recommended vendor and complete server-derived bid snapshot.

Attestation and review events are append-only, hash-chained and idempotency-key bound. A new file version supersedes the old report for award-gating purposes; the new version requires a new attestation and review.

## Permissions

- `public-sector.evaluation-report.submit`: submit the structured attestation.
- `public-sector.evaluation-report.review`: independently review/accept or reject it.
- These permissions are distinct from `public-sector.tenders.award` and from bid-capture permission `public-sector.tenders.bids.submit`.

## Boundaries still requiring evidence/provider work

This workflow validates the internal database snapshot and binds it to the registered report digest. It does **not** parse or independently interpret the report document bytes, prove that the evidence references contain the stated calculations, or cryptographically validate a handwritten/electronic signature. The signature reference and arithmetic/currency evidence remain human-reviewed evidence references until a trusted PKI/e-signature and calculation-evidence provider is configured. The current score model remains the three locked dimensions (price, technical and local content); a PRAZ-approved configurable evaluation-criteria catalogue and versioned standard bidding-document library remain separate work.

Do not treat an accepted internal attestation as external signature verification, PRAZ approval or e-GP certification.

## Retention gate hardening — 6 December 2026

An accepted Section 69 file-register review is not, by itself, proof that the report remains within its authorised retention period. The award-gating helper now requires an applicable retention schedule and rejects a report whose calculated expiry date is earlier than the current Zimbabwe legal-record date. The date calculation uses UTC time plus the Zimbabwe UTC+2 offset, matching the file-disposal eligibility calculation; the retention window ends at the start of the expiry date, which is also when the existing disposal rule first permits disposal.

A PostgreSQL regression assertion registers and independently reviews an expired evaluation report, then verifies that the report cannot be attested or used to support award approval. The implementation is not considered verified until the current branch's backend/PostgreSQL workflow completes successfully.


## Bid currency evidence and snapshot integrity — 6 December 2026

The structured report snapshot now records the currency alongside each bid amount. For a tender with a public-opening register, the snapshot builder reconciles the opening register to the full timely bid population, vendor IDs, read-out amounts and the approved procurement estimate currency. It refuses report attestation if the opening record is missing bids, contains duplicates, is bound to another tender, or uses a different currency. The report-current check repeats this comparison; altering bid currency after independent acceptance makes the attestation stale.

The opening and evaluation workflow does not perform implicit currency conversion. Multi-currency bids require an independently approved, date-specific FX conversion source and evidence workflow before they can be evaluated. The legacy PMU direct-evaluation path with an explicit empty opening-register sentinel remains supported; its report snapshot uses the approved estimate currency.
