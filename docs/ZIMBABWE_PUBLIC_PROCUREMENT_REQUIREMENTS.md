# Zimbabwe public procurement requirements

**Research baseline:** 2 December 2026  
**Scope:** Map the Public Procurement and Disposal of Public Assets Act [Chapter 22:23] and PRAZ tendering guidance to ApexERP's existing public-sector procurement module. This is a product-control mapping, not a legal opinion.

## Authoritative sources

1. [Public Procurement and Disposal of Public Assets Act [Chapter 22:23] — current ZimLII text](https://zimlii.org/akn/zw/act/2017/5/eng%402020-02-07). Relevant provisions include procurement planning and evaluation committee requirements (sections 17–20), bidding documents (section 40), bid submission and deadline handling (section 43), public bid opening and opening records (section 46), qualification/responsiveness review (section 47), evaluation criteria and currency conversion (section 50), proposed award notification and the 14-day standstill before contract signing (section 55), award publication within one month (section 68), and procurement records (section 69). The Act defines a “day” as a day other than Saturday, Sunday or a public holiday.
2. [S.I. 5 of 2018 — Public Procurement and Disposal of Public Assets (General) Regulations](https://www.zimra.co.zw/downloads/category/26-2018?download=316%3As-i-5-2018-procurement-regulations). Regulation 19(1) prescribes at least 20 days for competitive bidding from national bidders and 40 days where national and international bidders are solicited. Regulation 19(2) prescribes at least 15 days for pre-qualification applications after Gazette publication.
3. [PRAZ — Zimbabwe Procurement Manual](https://www.praz.org.zw/wp-content/uploads/2024/07/Zimbabwe_Procurement_Manual.pdf). Table 6 describes these as working days and also gives guidance for RFPs, RFQs, restricted bidding and direct procurement. It is PRAZ guidance issued in 2019, so it must be read with subsequent legislation and current Authority directions.
4. [S.I. 9 of 2026 — Public Procurement and Disposal of Public Assets (General) (Amendment) Regulations, 2026 (No. 5)](https://www.praz.org.zw/wp-content/uploads/2026/02/S.I.-9-of-2026-Public-Procurement-and-Disposal-of-Public-Assets-General-ORD.pdf). Published 12 January 2026. It repeals S.I. 49 of 2020 and S.I. 299 of 2021 and substitutes the Fifth Schedule (fees) of the principal 2018 Regulations. Its text does not amend regulation 19's bidding-period minima; it does change fee schedules, bidder registration and other fee amounts. Any fee implementation must therefore use the 2026 schedule rather than old embedded amounts.
5. [PRAZ — Tendering procedures](https://www.praz.org.zw/tendering/). PRAZ describes the sequence from accounting-officer requirement identification and budgeting through specifications, advertising, bid receipt, evaluation, award, contract signature and implementation. Its public page states 20/40-day minimum periods and refers to regulation 19(1); the more detailed Procurement Manual identifies them as working days.
6. [PRAZ — e-GP portal](https://egp.praz.org.zw/) is the relevant external platform to assess for any required electronic procurement workflow. ApexERP's internal tender workflow is not itself proof of PRAZ e-GP integration.

## Existing ApexERP controls

- Tender notices have a server-enforced submission deadline; late bids are retained as rejected and cannot be scored.
- Vendors must be approved, not blacklisted, and hold current tax-clearance and registration validity.
- Scoring uses a single locked weighting matrix across bids; all eligible bids must be scored before award approval.
- Only the highest-ranked eligible bid can be submitted for award approval; an independent workflow approval is required before award.
- Added immutable audit-log events for tender creation, bid submission (including late-rejection status), evaluation start, bid scoring (before/after scores and weights), and award (including selected bid and approval workflow reference).

## Gaps requiring further implementation

| Legal / PRAZ requirement | Current status | Required control |
|---|---|---|
| Minimum advertisement periods | Implemented on the working branch: API-created competitive tenders require the Gazette publication date and national/international scope; the server enforces 20/40 working days against independently approved, versioned holiday calendars. A 15-working-day prequalification calculator is exposed, but a complete prequalification workflow is not implemented. | Keep future-year calendars current from official instruments; test the API and obtain legal/PRAZ sign-off before production use |
| Approved procurement method and standard bidding documents | Specifications are free text; no method or versioned PRAZ standard-document register | Store method, approval, document version and evidence of the applicable PRAZ standard bidding document |
| Procurement management unit and evaluation committee | Weighted scoring exists, but no committee membership/appointment register and role-composition validation | Record appointed committee, required expertise, adviser/non-voting status, declarations and recusals |
| Public bid opening | Implemented on the working branch: scheduled time/place and bidding-document clause are captured at tender creation; bid contents are hidden from ordinary tender listings until the scheduled opening; authorised opening officers can access bids only after the deadline and scheduled time, with access audited. The immutable opening record reconciles every timely bid exactly once and records read-out amount/currency, discounts/alternatives, bid security, essential documents, copy count, witness appointment evidence, attendee identity/signature evidence, minutes and the no-disqualification-at-opening attestation. Evaluation cannot begin without the opening record. | Complete CI and legal/PRAZ review. Physical signature evidence is referenced, not cryptographically validated; electronic opening requires an Authority procedure reference and does not establish e-GP certification. Minutes are attested as available on request, but request/delivery tracking remains a follow-up |
| Evaluation report and criteria | Locked weights and scores exist | Preserve published criteria/version, responsiveness/qualification findings, arithmetic corrections, currency-conversion source/date and signed evaluation report |
| Proposed award notice and standstill | Award approval exists; no bidder notification record or standstill clock | Record proposed-award notice to successful and unsuccessful bidders; prevent contract signature until the statutory 14-day period has elapsed |
| Contract execution and performance security | Award status exists; no executed contract/signature or performance-security register | Separate proposed award, final award and signed contract; capture authorised signatory, signature date and any required performance security |
| Publication of award | No PRAZ award-publication evidence | Record publication channel, notice, date and submission to PRAZ within one month after award |
| Procurement record | Tender and bid entities plus new audit events exist; no complete procurement-file manifest | Retain every notice, bidding document, clarification, bid, opening record, evaluation, challenge, decision, award and contract under a single reference |
| Challenges / review | No section 73 challenge workflow | Record challenge, filing date, affected procurement stage, suspension/decision and outcome; block prohibited progression while a challenge is active |
| PRAZ e-GP | No live PRAZ connector or certification established | Treat credentials, interface, sandbox and certification as external deployment gates; do not claim e-GP compliance from the internal tender module |

## Implementation boundaries

- The Act's definition of “day” excludes Saturdays, Sundays and public holidays. Regulation 19 bidding periods and the section 55(2) 14-day standstill therefore use working days. A contract-signing gate must also account for a bidder's timely request for information under section 67(2), which extends the standstill until the information has been supplied.
- Section 39(1) of the Act starts the bidding period on publication of the bidding document in the Gazette. A tender's internal creation date, website posting date or data-entry date must not be substituted for the legally relevant publication date without an approved legal basis.
- Regulation 19(1) in S.I. 5 of 2018 sets the 20/40 minima for competitive bidding. PRAZ's Procurement Manual Table 6 expresses these and other method-specific periods in working days. The Manual is guidance and predates S.I. 9 of 2026; do not silently treat its entire table as the current text of a regulation.
- S.I. 9 of 2026 changes the Fifth Schedule fee regime and repeals S.I. 49 of 2020 and S.I. 299 of 2021. It does not, on its face, replace regulation 19's 20/40 competitive-bidding minima. The revised fees, registration charges and bid-security administration charges need a separately versioned fee schedule; do not hard-code old fees.
- The application now stores company-scoped, versioned calendar documents with source references, a completeness attestation, independent maker-checker approval and audit events. The 2026 draft includes General Notice 1361 of 2025 and the additional Munhumutapa Day declared by S.I. 148 of 2026. It is not pre-approved. A different authorised user must approve it. Future-year calendars must be entered from the actual Gazette and applicable statutory instruments; projected third-party calendars are not accepted as a legal source. If a required year is missing or unapproved, deadline calculation fails closed.
- The statutory calculation excludes the Gazette publication date under section 33(2) of the Interpretation Act [Chapter 1:01]. The server records the minimum closing date, selected calendar versions, scope and source provisions alongside each regulated tender. Generic company-settings APIs cannot edit these legal records.
- The opening record is an auditable human attestation with evidence references; the application does not itself verify physical signatures, witness appointments, the actual public conduct of the event, or electronic opening certification. Electronic opening requires an Authority procedure reference. Minutes availability is recorded, but a separate minutes-request and fulfilment log remains outstanding.
- The current source set is a product-control baseline, not legal advice. Obtain PRAZ/legal confirmation of any later circulars, category-specific directions, transitional rules and interpretation before enforcing statutory deadlines in production.
- Bid contents are no longer returned by the ordinary tender list. An audited opening-preparation endpoint releases timely bid particulars only after both the submission deadline and the opening time specified in the bidding documents; the opening record is immutable through generic settings APIs.
- The internal application does not replace procurement-authority approvals, required PRAZ standard documents, statutory publication or the external e-GP platform.
- No live PRAZ connection, notification delivery, legal sign-off or public portal should be marked complete until independently tested.

## Next executable work

1. Add procurement-scope and regulation-version metadata, with a versioned Zimbabwe working-day calendar.
2. Add immutable bid-opening and evaluation-report records.
3. Separate proposed-award notification, standstill expiry, contract execution and award publication.
4. Add section 73 challenge and procurement-file completeness workflows.
5. Build and certify PRAZ e-GP integration only against the Authority's approved interface and credentials.
