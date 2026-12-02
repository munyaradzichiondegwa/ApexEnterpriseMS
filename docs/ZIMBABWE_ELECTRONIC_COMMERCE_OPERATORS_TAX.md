# Zimbabwe Electronic Commerce Operators' Tax (ECOT) — ApexERP

**Mainline status (2 December 2026):** The company-scoped operator register, revenue ledger, representative appointment/notification evidence and manual quarterly filing/payment workflow are implemented on `main`. The migration and PostgreSQL integration tests are included in mainline CI [#46879204036](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/46879204036), which passed all three jobs and 454 backend tests. This verifies the application workflow, not ZIMRA acceptance or production deployment.

## 1. Tax identity and legal incidence

This module implements the separate 5% Electronic Commerce Operators' Tax (ECOT) under Income Tax Act [Chapter 23:06], section 12A and the applicable charging provisions.

The **foreign electronic-commerce operator or satellite-broadcasting service provider is the person whose qualifying Zimbabwe-source revenue is taxed under section 12A**. From 1 January 2026, Finance Act No. 7 of 2025 removes the former US$500,000 threshold in section 12A(2). A non-resident operator must appoint a Zimbabwe-domiciled representative taxpayer within 30 days and notify ZIMRA in writing.

The **foreign operator is the statutory taxpayer** under section 12A(2), on its qualifying Zimbabwe-source revenues. Section 12A(5) requires the non-resident operator to appoint a Zimbabwe-domiciled representative taxpayer within 30 days of becoming liable and notify ZIMRA in writing. The link to the general representative-taxpayer rules is explicit: section 12A(1) applies to income deemed under section 12(6) and (7), and section 53(g) defines the representative for that same income as the person appointed under section 12A(5). Accordingly, sections 54–56 apply to the ECOT representative. The representative may be assessed in their own name in representative capacity; tax is recoverable from the operator's assets in the representative's possession or control; the representative has a statutory indemnity right against the operator; and conditional personal liability arises if, while tax remains unpaid, the representative disposes of the chargeable income or funds from which the tax could lawfully have been paid. The customer is not the statutory taxpayer; any customer price pass-through is a separate contractual/pricing decision.

Legal references: [Income Tax Act, Chapter 23:06 (ZIMRA consolidated text, 1 December 2024), sections 12A and 53–56](https://www.zimra.co.zw/legislation/17-acts?download=4233:income-tax-act-updated-to-1st-dec-2024); [Finance Act No. 7 of 2025, section 14](https://zimlii.org/akn/zw/act/2025/7/eng%402025-12-29/source.pdf#page=12). Obtain ZIMRA/tax-counsel confirmation of any subsequent amendments before production activation.

The 5% ECOT must not be confused with Digital Services Withholding Tax (DSWT):

| Tax | Rate | Taxpayer / collection responsibility |
|---|---:|---|
| ECOT, Income Tax Act s12A | 5% | Foreign electronic-commerce or satellite operator on qualifying Zimbabwe-source gross revenue |
| DSWT, VAT Act s13A | 15.5% or 3/23 | Withheld by the Zimbabwean financial intermediary on qualifying foreign digital-service payments |

ApexERP does not add ECOT as a customer surcharge and does not deduct the 5% from every outward remittance. The ECOT register calculates the operator's own liability. The DSWT module remains separate.

## 2. Effective date and threshold

The pre-2026 ECOT regime included a US$500,000 annual revenue threshold. Finance Act No. 7 of 2025 removed that qualifying threshold with effect from 1 January 2026. For qualifying revenue from 1 January 2026, the 5% rate is applied without that annual threshold.

Revenue dated before 1 January 2026 is not silently included in the 2026 no-threshold calculation. In particular, December 2025 revenue falls within the first quarterly reporting window of 2026 but remains subject to a separate 2025 threshold assessment. ApexERP retains it as a legacy-review item and blocks preparation of the Q1 2026 return until the assessment is separately resolved. The system does not invent the prior-year threshold result.

## 3. Quarterly statutory calendar

The statutory revenue windows and payment dates are modelled separately from return due dates.

| Quarter | Revenue window | Payment due | Return due |
|---|---|---|---|
| Q1 | 1 December–28/29 February | 25 March | 5 April |
| Q2 | 1 March–31 May | 25 June | 5 July |
| Q3 | 1 June–31 August | 25 September | 5 October |
| Q4 | 1 September–30 November | 20 December | 5 January (following year) |

Payment can fall before the later return-submission deadline. ApexERP therefore records payment confirmation as an independent event; payment does not force a return into Submitted or Acknowledged status.

## 4. Operator and representative register

A company-scoped operator profile captures:

- Foreign operator legal name, domicile country, operator TIN, service category and documentary identity/domicile evidence.
- Whether the operator is an electronic-commerce operator or satellite-broadcasting service provider.
- Zimbabwe-resident representative name, TIN and country of domicile.
- Appointment date, appointment reference and appointment evidence.
- Written ZIMRA notification date, reference and evidence.
- First qualifying revenue date, used to check the 30-day appointment requirement.

A profile remains Draft until the resident representative appointment and written ZIMRA notification evidence are recorded. The service rejects an appointment more than 30 days after the first qualifying revenue date; late appointments require a separately reviewed tax-compliance exception and are not automatically treated as compliant.

## 5. Transaction-level revenue register

Each revenue record captures source reference, revenue date, customer name and country, USD gross revenue, section 12 exclusion basis, evidence reference and the computed tax treatment.

- Zimbabwe customer residency is derived from the two-letter customer country code; it is not accepted as an unchecked caller-supplied boolean.
- A section 12 exclusion requires a legal reference.
- ECOT revenue is accepted in USD only until an approved conversion policy is implemented.
- The evaluator applies the 5% rate to qualifying revenue from 1 January 2026.
- Pre-2026 qualifying revenue is retained with a legacy-threshold-review flag and zero automatically assessed tax.
- Source references are unique within the operator register.
- Revenue rows are append-only. A correction must not silently overwrite source evidence.

## 6. Quarterly return and payment workflow

The workflow provides:

1. Quarterly revenue summary and CSV export.
2. Preparation of an immutable return snapshot with a SHA-256 hash and idempotency key.
3. Manual TaRMS submission reference and evidence capture.
4. TaRMS acknowledgement or rejection reference and evidence capture.
5. Independent payment reference, amount, currency and proof capture.

The payment amount must exactly match the prepared ECOT liability. Payment can be recorded before the return is submitted or acknowledged, because the statutory payment date precedes the return due date in each quarter. The system does not claim to submit returns directly to TaRMS.

## 7. ApexERP implementation boundary

Implemented on mainline:

- Operator profile and resident-representative evidence register.
- Revenue capture and use of the existing statutory 5% ECOT evaluator.
- Quarterly summary and CSV export.
- Legacy 2025 threshold-review blocker.
- Immutable quarterly filing snapshot, hash and idempotency control.
- Manual submission, acknowledgement/rejection and independent payment evidence workflow.
- API endpoints under the Tax controller.

Not represented as completed:

- Direct TaRMS integration or automated ZIMRA acknowledgements.
- Independent approval of each operator profile or transaction-level revenue record.
- Production UAT evidence that the appointed representative has accepted the appointment, can access the operator's relevant records/funds and understands the representative-capacity duties under sections 53–56; any additional contractual indemnity document must be legally reviewed rather than assumed to be a statutory prerequisite.
- Automated 2025 threshold determination.
- Automatic GL journal posting or bank settlement; the payment confirmation is evidence capture, not bank settlement reconciliation.
- Integration as an IPSAS 24 tax actual source or approved budget-treatment mapping.
- Non-USD currency conversion.
- Late-appointment exception approval.
- Legal determination of individual section 12 exclusions beyond requiring an evidence reference.

PostgreSQL migration and integration-test verification passed in mainline CI [#46879204036](https://github.com/munyaradzichiondegwa/ApexEnterpriseMS/actions/runs/46879204036). Production activation still requires ZIMRA process confirmation, taxpayer-specific registration, tax-policy/legal sign-off and user acceptance testing.

## 8. Primary legal references

- [Income Tax Act, Chapter 23:06 (ZIMRA consolidated text to 1 December 2024)](https://www.zimra.co.zw/legislation/17-acts?download=4233:income-tax-act-updated-to-1st-dec-2024), especially sections 12A and 53–56 (operator source taxation, representative taxpayer duties, recoverability, indemnity and conditional personal liability).
- [Finance Act No. 7 of 2025, section 14](https://www.veritaszim.net/node/7806) (removal of the US$500,000 qualifying annual revenue threshold in Income Tax Act section 12A(2), effective 1 January 2026).
- [ZIMRA Public Notice 53 of 2025](https://www.zimra.co.zw/public-notices?download=4391%3Apublic-notice-53-of-due-dates-for-submission-of-returns) implementing SI 81 of 2025 (separate ECOT return due dates: 5 April, 5 July, 5 October and 5 January; tax payment dates remain separately prescribed).
- VAT Act [Chapter 23:12], section 13A and ZIMRA's January 2026 DSWT public notice (separate withholding tax treatment).
