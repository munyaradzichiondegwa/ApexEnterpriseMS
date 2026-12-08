# Procurement file governance – operating the first-party evidence repository

PR #53 provides a first-party procurement DMS adapter backed by the tenant-scoped `AuditEvidenceReferences` repository. It is registered by the API as `APEX-EVIDENCE`; authority checks use `APEX-EVIDENCE-AUTHORITY`. Both adapters re-read the persisted record and validate its company/tender scope and stored bytes.

## Upload and register a procurement document

1. Upload the file to the tender using the existing evidence endpoint:
   `POST /api/v1/controls/ops/evidence/TenderNotice/{tenderNoticeId}`
   Send the file as multipart form data and set the description to the exact value
   `procurement-document:{documentReference}:{versionNumber}`.
2. Retain the returned evidence record ID. Supply that ID as `StorageEvidenceReference`, set `StorageProviderCode` to `APEX-EVIDENCE`, and submit the file proposal.
3. The server retrieves the stored bytes, checks the stored byte count and recomputes SHA-256. The hash supplied in the proposal must match the actual bytes.

## Upload authority evidence

Upload each authority document to the same tender evidence endpoint. Set the description to one exact action binding:

- `procurement-authority:RetentionSchedule.Record`
- `procurement-authority:ProcurementFile.Review`
- `procurement-authority:LegalHold.Place`
- `procurement-authority:LegalHold.Release`
- `procurement-authority:ProcurementFile.Dispose`

Use the returned evidence ID as the request's authority evidence reference and set `AuthorityVerifierProviderCode` to `APEX-EVIDENCE-AUTHORITY`.

The authority adapter requires an active user in the procuring company and the `public-sector.procurement-evidence.verify` permission, either directly or through a current, unrevoked, action-scoped delegation from an active permission holder. It also checks that the referenced evidence belongs to the same company and tender, matches the exact action, and passes content-integrity checks. This establishes ApexERP's internal identity and delegation control; it does not query an external statutory or government identity registry.

## Disposal workflow

1. Confirm the register entry has an **accepted** independent review decision and an applicable approved retention schedule. Rejected registrations are not eligible for disposal; correct the record through a new, independently reviewed proposal rather than destroying the rejected evidence.
2. Check `GET /api/v1/public-sector/tenders/{tenderNoticeId}/procurement-files/{proposalEventId}/disposal-eligibility`.
3. If eligible, submit `POST /api/v1/public-sector/tenders/{tenderNoticeId}/procurement-files/{proposalEventId}/dispose` with a documented reason (at least 15 characters), action-bound disposal authority evidence, the authority provider code and an idempotency key.
4. The command locks the tender lifecycle, rechecks retention and active legal holds, verifies the stored bytes again, and erases the content bytes in the same database transaction as the immutable disposal event. Retention-schedule recording and legal-hold placement/release retries are idempotent only when the original actor and complete decision payload are reused; an altered retry is rejected. The evidence row, original SHA-256, byte count and disposal event remain as a tombstone.

Disposal is not available for pending-review records, unexpired retention, active legal holds, altered/missing objects, invalid authority or unsupported storage-provider references. Online content erasure does not itself rewrite database backups, WAL archives or external backup copies; those remain subject to the organisation's approved backup-retention and secure-erasure policy.

After a disposal decision, the general evidence download endpoint returns HTTP 410 (`EVIDENCE_DISPOSED`) for that tombstone and records a denied-download audit event. The evidence metadata remains available for audit, but its erased content cannot be retrieved through the ordinary evidence API.

## External DMS and authority systems

The first-party adapters make the internal records repository usable without a third-party vendor. An organisation with a separate DMS or authoritative external identity/delegation registry can register an implementation of `IProcurementDocumentStorageVerifier` or `IProcurementAuthorityEvidenceVerifier` and select its provider code in the API request. A custom storage provider must also implement an approved deletion lifecycle before its objects can be disposed; the first-party disposal command deliberately refuses to treat an arbitrary external URI as a deletable object.


## Evaluation report and award-approval gate

Award submission and rejected-award resubmission require at least one current `EvaluationReport` in the tender's Section 69 register. The report must be independently reviewed and accepted, and its latest registered version for each document reference must remain accepted and not disposed. Scored bids alone are not sufficient.

The registered report should be the signed, criteria-versioned evaluation record and include the approved evaluation criteria and weights, each eligible bid's criterion-level scores and supporting evidence, moderation or consensus record, treatment of non-responsive bids, conflicts/recusals, ranking and reasoned award recommendation. Store the signed report in the tender evidence repository, register its actual SHA-256 and version, then have an independent authorised reviewer accept it. A newer pending or rejected version blocks award submission until the current version is accepted.

This control verifies that the report is retained and independently accepted; it does not cryptographically validate a physical signature or independently certify the legal correctness of the criteria. Those remain legal/PRAZ acceptance and deployment trust gates.

## Supplier portal document intake and notification evidence

The supplier portal invitation endpoint is restricted to the procuring company's authorised procurement role:

- Issue an invitation with `POST /api/v1/vendor-portal/invitations`, supplying the tender ID, vendor ID and validity (1–168 hours).
- The bearer token is returned once to the authorised officer; only its SHA-256 hash is persisted. A replacement invitation revokes the previous active invitation for the same vendor and tender.
- The supplier retrieves tender particulars through `GET /api/v1/vendor-portal/tender` and uploads the bid file to `POST /api/v1/vendor-portal/documents` with the token in `X-Vendor-Portal-Token`.
- Uploads are limited to 5 MiB. The server requires matching file extensions and MIME types and checks PDF, PNG and JPEG signatures, UTF-8 text validity, and required Open XML package parts for XLSX/DOCX. It stores the actual bytes and calculates SHA-256 server-side.
- Bid submission references the server-issued evidence ID and digest. The API re-reads the stored object, verifies company, tender and invited-vendor binding, checks byte length and recomputes SHA-256 before accepting the bid. A vendor cannot replace an already submitted bid with a different payload.

Invitation email dispatch is recorded in the invitation document and the company audit log. The recorded states distinguish unconfigured delivery, failed attempts and SMTP relay acceptance. `AcceptedBySmtpRelay` means only that the configured SMTP relay accepted the message; it is **not** proof of delivery to the recipient's mailbox. The audit event explicitly records `FinalRecipientDeliveryConfirmed=false`. Final delivery receipts require a provider with a verifiable delivery-status callback and are not inferred from SMTP acceptance.
