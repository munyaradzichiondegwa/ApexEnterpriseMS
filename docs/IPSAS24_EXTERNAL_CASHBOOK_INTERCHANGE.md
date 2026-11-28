# IPSAS 24 external cashbook interchange contract

**Status:** Persisted CSV evidence adapter and governed external-source registration/import binding implemented; independent documentary review is recorded, but automated source-owner identity verification and certified IPSAS 24 source-to-actual integration remain open.  
**Applies to:** External government cashbooks and subledgers that provide cashbook transaction populations for IPSAS 24 cash-budget actual reconciliation.

## 1. Purpose and non-goals

This contract defines the minimum evidence required before ApexERP can ingest an external cashbook as a distinct reporting source. It does not treat a bank statement as a cashbook, create accounting entries, authenticate the originating institution, determine budget classification, or replace the existing BankAccount, ReceivablesControl and PayablesControl source adapters.

A cashbook is a source ledger population. A bank statement is independent evidence of bank movements. They must remain separately identifiable and be reconciled, not added together as if they were separate cash flows.

## 2. Source identity and tenant boundary

Every registered source must be bound to:
- ApexERP tenant and company IDs (resolved from the authenticated session; never accepted from import rows);
- an approved reporting budget version and reporting-entity scope;
- a stable external system identifier, source-ledger identifier and source-account/code;
- source currency, accounting basis, timezone and effective period;
- an approved source owner and evidence contact.

The source identifier must be unique within the company and source system. A source cannot be silently reassigned to another company, budget version or reporting entity. All database reads and writes must be company-scoped and tenant-filtered.

## 3. Versioned interchange envelope

The first supported transport should be a versioned UTF-8 CSV package with an immutable original file retained alongside its SHA-256 digest. The envelope must carry:
- schema identifier and version;
- external system and ledger identifiers;
- source account/code and currency;
- reporting period start and exclusive end;
- opening and closing balances;
- debit and credit control totals;
- transaction count;
- export timestamp, exporter identity and source run/reference;
- source timezone and date convention;
- optional prior-period closing-balance reference.

A later API adapter may implement the same logical contract. The transport must not change the accounting or evidence semantics.

## 3A. Current parser implementation boundary

A strict parser implementation now exists as `ExternalCashbookCsvParser` (`apex-ipsas24-cashbook-v1`). It validates UTF-8, a fixed header, row identity, transaction/posting dates, currency consistency, debit/credit exclusivity, reversal references, duplicate IDs/fingerprints, declared row count, debit/credit totals and opening/closing balance. Its upload limit is 20 MB. The request must explicitly state whether credits increase the source balance; bank-style statements and cash-ledger accounts can use opposite debit/credit balance conventions.

A persisted import API now retains the original bytes, SHA-256 digest, parsed transaction rows and source/control-total envelope in company-scoped tables. It rejects overlapping periods, repeated statement references and repeated transaction identities within the same source account. It also enforces chronological, gap-free consecutive imports: the next period must start exactly at the prior non-rejected batch's end, its opening balance must equal the prior closing balance, and currency and debit/credit balance convention must remain unchanged. Pending batches deliberately block the next period until their review is resolved. This catches gaps between later imports; the first period's opening balance still requires independent source-owner corroboration because the adapter cannot infer the opening state before its first retained batch. The batch remains pending until a separate approval workflow and independent evidence reference are recorded. The API and EF unit of work prohibit deletion or alteration of source bytes, hashes, source identity, periods, control totals and transaction content; PostgreSQL triggers enforce the same append-only source-data boundary. Before authentication, the server recomputes the original SHA-256 and reparses the retained bytes, then compares persisted row identities/fingerprints with the reparsed population. Authenticated rows can be matched to a posted ApexERP bank transaction only on exact date, debit, credit, currency and source-document reference. An independent bank statement and the external cashbook may both reference the same posted bank transaction: they are separate corroborating evidence sources, not two budget actuals.

This is still not a fully registered external-source adapter. Source system/account registration and source-owner identity verification are not yet backed by a governed source registry; independent reviewer evidence is manually referenced. Cashbook rows can also be matched one-to-one to posted AR receipts and AP payments using amount, date, currency, direction and exact reference. Unmatched rows can now be excluded only after batch authentication, by an actor distinct from both uploader and source authenticator, with a reason and supporting evidence reference; the exclusion is terminal and auditable. This exclusion is evidence disposition, not an assertion that the row is irrelevant to budget actuals: unresolved or unsupported exclusions must still be assessed during source completeness review. The adapter does not yet perform cross-source cash-transfer elimination, map source records to approved budget actuals, certify period completeness, or issue IPSAS 24 actuals. Import and matching success do not make the records budget actuals.

## 4. Required transaction columns

Each transaction row must include:
- immutable external transaction ID, unique within source ledger and source account;
- transaction date and, where available, posting/effective date;
- source document/reference and description;
- debit and credit amounts (non-negative; exactly one side must be positive);
- currency;
- external account/code and any source dimensions supplied by the ledger;
- reversal indicator and original transaction ID for reversals. The current importer requires the original to exist in the same or a prior accepted import, permits only one full reversal per original, and rejects partial reversals; partial reversal support requires a separately approved allocation model;
- source line number.

Rows with missing identities, ambiguous signs, unsupported currencies, out-of-period dates, duplicate IDs, or inconsistent reversal references must be rejected or quarantined. No silent row dropping or inferred transaction identity is permitted.

## 5. Import lifecycle and immutable evidence

The intended lifecycle is: received → parsed/validated → pending source authentication → authenticated → reconciled → independently reviewed → certified. Rejected imports remain available as immutable evidence; corrections are new numbered import revisions linked to the rejected/superseded revision.

At receipt, retain original bytes, byte length, filename, media type, schema/parser version, digest, uploader, timestamp and parsed row fingerprints. The digest proves post-receipt integrity only. It does not prove the external system authored the file. Source-origin authentication must be a separate control (for example, independently confirmed source-owner evidence or a future verified system-to-system signature). The uploader cannot authenticate or certify their own batch.

## 6. Control-total validation

Before reconciliation, validate:
- parsed row count equals the declared transaction count;
- sum of debits and credits equals the declared totals;
- opening and closing balances reconcile using the source's explicitly declared debit/credit sign convention;
- currency is consistent across the batch;
- reporting-period coverage has no gaps or overlapping duplicate batches;
- consecutive batch closing/opening balances agree;
- duplicate file digests and duplicate external transaction IDs are detected idempotently.

Any mismatch blocks certification. Rounding tolerances, if required, must be explicit, currency-aware, approved configuration; never use an undocumented tolerance.

## 7. Reconciliation and no-double-counting rules

A cashbook transaction is not automatically a budget actual. Each source record must be:
1. mapped to one or more existing certified budget actual allocations whose amounts reconcile exactly to the source amount; or
2. assigned a reason-coded exclusion and independently reviewed.

Split allocations are permitted only when their sum equals the source transaction. One actual allocation cannot be consumed by multiple source records. Reversals must reference the original external transaction and be represented as linked compensating records; they must not overwrite original evidence.

The adapter must maintain explicit cross-source identity links. In particular:
- A cashbook line that represents a bank movement already represented by a BankAccount/BankTransaction source must be matched as the same economic movement, not counted again.
- Receipts/payments already represented by AR receipt or AP payment source records must be linked to those records and not added as a second actual.
- Transfers between registered cash/bank accounts must be paired and eliminated or classified under an approved policy; they are not revenue or expense merely because they appear in two ledgers.
- Unmatched or ambiguous duplicates block source certification and the IPSAS 24 comparable-actuals gate.

The cashbook source adapter must not create GL journals or budget actuals merely by importing a file. Existing approved accounting and source-actual workflows remain authoritative.

## 8. Mapping and classification

External account and transaction codes must map through company-scoped, effective-dated, independently approved mappings to the existing ApexERP source account, budget actual, Fund Centre, GL account and cost-centre dimensions as applicable. Unknown or expired mappings are exceptions, not candidates for automatic fuzzy mapping. Mapping changes must be versioned and must invalidate any affected source review or statement snapshot.

## 9. API and operational acceptance criteria

A production adapter is not complete until it has:
- tenant/company authorization and object-level access tests;
- immutable batch and row persistence plus schema-version migration;
- file size, row count, encoding and parser resource limits;
- idempotent duplicate handling and safe retry behaviour;
- control-total, opening/closing balance and period-continuity validation;
- record-level allocation/exclusion review and independent certification;
- bank/AR/AP cross-source duplicate and transfer detection;
- live-population revalidation at review, certification and statement generation;
- audit events for receipt, rejection, authentication, mapping, reconciliation, review and certification;
- API/UI workflows, operational error reporting and evidence export;
- PostgreSQL integration tests for valid imports, malformed rows, duplicate imports, cross-tenant access, stale mappings, duplicate economic movements, reversals, partial allocations, and changed source populations;
- a successful migration-drift and full CI run.

## 10. Required source-owner decisions before production activation

The entity/source owner must supply and approve the actual source export layout, stable transaction-ID semantics, date/time conventions, sign convention, currency precision, reversal semantics, control-total definitions, source authentication procedure, export frequency, correction policy, and authoritative source-system owner. Until those decisions and a representative redacted sample file are available, the adapter must remain disabled. A generic CSV parser without these source semantics is not an acceptable production integration.

## 10A. Governed expected-source registration and import binding — 28 November 2026

The existing `PublicSectorExpectedCashSource` register has been extended with an `ExternalCashbook` source kind; no parallel source registry was created. An external registration captures the stable source-system code, external ledger identifier, external account code, currency, debit/credit balance convention, source-owner name, role, work contact and authority-evidence reference. It remains a draft until the existing preparer submission and independent approval lifecycle is completed.

Approval records the independent approver and timestamp as a **documentary review of the supplied source-owner authority evidence**. This is not represented as cryptographic signature validation, national identity verification or live confirmation with the external institution. Approved registrations are immutable; a change requires a new effective-dated registration.

Every new cashbook upload must provide the approved expected-source registration ID and the external ledger identifier. The API checks company scope, approved status, documentary-review status, exact system/account/ledger identity, currency, balance convention and effective period. The batch stores the registration foreign key and ledger identifier. Legacy batches retain a null registration link and cannot be retroactively treated as governed registrations by inference.

The database migration adds non-null evidence constraints for external registrations, a restrictive batch-to-register foreign key and tenant/company-scoped lookup index. EF guards and a PostgreSQL trigger retain approved registrations as immutable evidence; the cashbook batch trigger also protects the new registration link and ledger identifier. The EF model snapshot is updated accordingly.

**Still deliberately blocked:** this change does not yet implement live population retrieval for `ExternalCashbook`, transaction-level source-to-budget-actual allocation, transfer elimination, source completeness certification or inclusion in comparable budget actuals. The existing cash-source population and reconciliation code does not yet recognise external cashbook transaction IDs as source records. Consequently, registration and upload binding are not sufficient to create a cash-source period submission or satisfy IPSAS 24 comparability. The next implementation step is the external cashbook population adapter and linked actual-allocation validation.

## 11. Current ApexERP boundary

ApexERP now has a persisted external cashbook CSV evidence adapter, independent batch-review workflow, retained original bytes and hashes, parser revalidation, immutable source rows, reversal controls, and one-to-one corroborating matches to posted bank transactions, AR receipts and AP payments. It is a functioning evidence-import capability, not a certified source-to-budget-actual integration.

A separate IPSAS 24 expected-cash-source register already exists. It supports company/budget-scoped source definitions, preparer submission, independent approval, period submissions, record-level reconciliation, reason-coded exclusions and completeness certification. However, its current source kinds and source identity rules describe internal bank-account and AR/AP control-account populations. It does not yet bind an external cashbook import to a governed external-system/account registration or record and verify the external source owner's identity and authority.

The next implementation must extend this existing register and its approval lifecycle rather than create a parallel registry. At minimum, the extension must bind an external system and ledger/account identity to the approved company, budget version, reporting-entity scope, currency, balance convention and effective period; retain source-owner identity/authority evidence and its verification status; prevent the uploader or preparer from approving the source; and require the approved registration when an import is uploaded. A free-text owner name or evidence reference alone is not identity verification. Until a verifiable source-owner process and source-system-specific export semantics are supplied, registration must remain pending and imports must not qualify for certified IPSAS 24 source completeness.

Do not mark external cashbook ingestion complete, include its rows as budget actuals, or allow it to satisfy source completeness solely because a file parsed, a batch was authenticated or a bank/AR/AP match was recorded.
