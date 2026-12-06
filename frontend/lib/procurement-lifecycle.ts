export const procurementLifecycleActions = {
  proposedAward: { label: "Issue proposed-award notice", endpoint: "proposed-award-notice", eventIdField: null, description: "Record the notice and complete bidder-recipient delivery snapshot. Include every eligible bidder and its delivery evidence.", template: { winningBidId: "", noticeReference: "", recipients: [{ vendorId: "", deliveryAddress: "", deliveryEvidenceReference: "", deliveryStatus: "Delivered" }] } },
  evaluationCommitteeAmendment: { label: "Amend section 18 evaluation committee", endpoint: "evaluation-committee/amendment", eventIdField: null, description: "Only before evaluation begins. Supersede the latest appointment event, give the reason and submit the complete replacement roster with appointment and conflict-declaration evidence. Previously recused members cannot be reinstated.", template: { supersedesAppointmentEventId: "", amendmentReason: "", appointmentReference: "", appointmentDocumentSha256: "", appointmentDate: "", appointingOfficerAuthorityEvidenceReference: "", members: [], idempotencyKey: "" } },
  evaluationCommitteeRecusal: { label: "Record evaluation committee member recusal", endpoint: "evaluation-committee/recusal", eventIdField: null, description: "An independent accounting officer records the member, conflict declaration, reason, recusal evidence and authority evidence. A recusal immediately removes that user from scoring; if the remaining roster no longer meets section 18 composition, evaluation/scoring is blocked.", template: { memberUserId: "", reason: "", conflictDeclarationEvidenceReference: "", recusalEvidenceReference: "", accountingOfficerAuthorityEvidenceReference: "", idempotencyKey: "" } },
  evaluationReportAttestation: { label: "Attest structured evaluation report", endpoint: "evaluation-report/attestation", eventIdField: "fileProposalEventId", description: "Bind the accepted Section 69 EvaluationReport file version to the current eligible-bid score snapshot, criteria version and reconciliation evidence. The server derives bid scores and ranking.", template: { fileProposalEventId: "", criteriaVersion: "", criteriaEvidenceReference: "", responsivenessAssessmentEvidenceReference: "", arithmeticCorrectionsEvidenceReference: "", currencyConversionEvidenceReference: "", signatureEvidenceReference: "", recommendedVendorId: "", idempotencyKey: "" } },
  reviewEvaluationReportAttestation: { label: "Independently review evaluation report attestation", endpoint: "evaluation-report/attestation/{eventId}/review", eventIdField: "attestationEventId", description: "Select the EvaluationReportAttested event and independently accept or reject it with reason and review evidence. The submitter, committee and PMU evaluators cannot review.", template: { accepted: true, reviewReason: "", reviewEvidenceReference: "", idempotencyKey: "" } },
  evaluationCommitteeAppointment: { label: "Appoint section 18 evaluation committee", endpoint: "evaluation-committee/appointment", eventIdField: null, description: "For tenders above the recorded threshold. Include one non-voting PMU adviser and at least three voting members covering requirements/technical expertise, finance and additional technical/legal/financial/commercial expertise. Every member needs appointment and conflict-declaration evidence.", template: { appointmentReference: "", appointmentDocumentSha256: "", appointmentDate: "", appointingOfficerAuthorityEvidenceReference: "", members: [{ userId: "", fullName: "", role: "PMU Adviser", expertiseArea: "Procurement", isPmuAdviser: true, hasVotingRights: false, isRequirementsOrTechnicalSpecificationsExpert: false, isFinancialOfficer: false, isAdditionalExpertiseMember: false, conflictDeclared: false, conflictDeclarationEvidenceReference: "", recusalEvidenceReference: null, appointmentEvidenceReference: "" }, { userId: "", fullName: "", role: "Technical Evaluator", expertiseArea: "Technical", isPmuAdviser: false, hasVotingRights: true, isRequirementsOrTechnicalSpecificationsExpert: true, isFinancialOfficer: false, isAdditionalExpertiseMember: false, conflictDeclared: false, conflictDeclarationEvidenceReference: "", recusalEvidenceReference: null, appointmentEvidenceReference: "" }, { userId: "", fullName: "", role: "Financial Officer", expertiseArea: "Financial", isPmuAdviser: false, hasVotingRights: true, isRequirementsOrTechnicalSpecificationsExpert: false, isFinancialOfficer: true, isAdditionalExpertiseMember: false, conflictDeclared: false, conflictDeclarationEvidenceReference: "", recusalEvidenceReference: null, appointmentEvidenceReference: "" }, { userId: "", fullName: "", role: "Additional Expert", expertiseArea: "Legal", isPmuAdviser: false, hasVotingRights: true, isRequirementsOrTechnicalSpecificationsExpert: false, isFinancialOfficer: false, isAdditionalExpertiseMember: true, conflictDeclared: false, conflictDeclarationEvidenceReference: "", recusalEvidenceReference: null, appointmentEvidenceReference: "" }], idempotencyKey: "" } },
  pmuEvaluationRoute: { label: "Record below-threshold PMU evaluation route", endpoint: "evaluation-pmu-route", eventIdField: null, description: "For tenders below the committee threshold. Requires the PMU reference, evaluation-basis evidence and accounting-officer authority evidence.", template: { pmuUnitReference: "", evaluationBasisReference: "", accountingOfficerAuthorityEvidenceReference: "", pmuEvaluationMemberUserIds: [] } },
  procurementFileRegistration: { label: "Register procurement-file document", endpoint: "procurement-files", eventIdField: null, description: "Register a versioned section 69 procurement record with digest, confidentiality, retention-schedule and storage evidence. The document itself remains in the approved records repository.", template: { documentType: "BiddingDocument", documentReference: "", title: "", versionNumber: 1, sha256: "", documentDate: "", confidentiality: "CommercialInConfidence", retentionScheduleReference: "", storageEvidenceReference: "", idempotencyKey: "" } },
  reviewProcurementFile: { label: "Review procurement-file registration", endpoint: "procurement-files/{eventId}/review", eventIdField: "proposalEventId", description: "Select the ProcurementFileProposed event and independently accept or reject the record with reason and authority evidence.", template: { proposalEventId: "", accepted: true, reviewReason: "", reviewerAuthorityEvidenceReference: "", idempotencyKey: "" } },
  openingMinutesRequest: { label: "Record bidder request for public-opening minutes", endpoint: "opening-minutes-requests", eventIdField: null, description: "The requester must be a bidder named in the immutable public-opening record, and the opening record must attest that minutes are available on request.", template: { requestingVendorId: "", requestReference: "", receivedAtUtc: "", evidenceReference: "" } },
  fulfilOpeningMinutesRequest: { label: "Fulfil public-opening minutes request", endpoint: "opening-minutes-requests/{eventId}/fulfil", eventIdField: "requestEventId", description: "Select the corresponding TenderOpeningMinutesRequested event. The request recorder cannot certify their own request as fulfilled; provide response and delivery evidence.", template: { suppliedAtUtc: "", responseReference: "", evidenceReference: "" } },
  informationRequest: { label: "Record bidder information request", endpoint: "standstill-information-requests", eventIdField: null, description: "The requesting vendor must be included in the proposed-award notice recipient snapshot.", template: { requestingVendorId: "", requestReference: "", receivedAtUtc: "", evidenceReference: "" } },
  informationDetermination: { label: "Determine information-request effect", endpoint: "standstill-information-requests/{eventId}/determine", eventIdField: "requestEventId", description: "Select the corresponding StandstillInformationRequestReceived event. Maker-checker controls apply.", template: { extendsStandstill: false, determinationReason: "", authorityEvidenceReference: "" } },
  informationResponse: { label: "Record information response supplied", endpoint: "standstill-information-requests/{eventId}/response-supplied", eventIdField: "requestEventId", description: "Select the corresponding information-request event and provide response and delivery evidence references.", template: { suppliedAtUtc: "", responseReference: "", evidenceReference: "" } },
  challenge: { label: "Record procurement challenge", endpoint: "challenges", eventIdField: null, description: "Record bidder, filing timestamp, grounds and evidence. Legal standing and deadlines still require legal validation.", template: { challengingVendorId: "", challengeReference: "", filedAtUtc: "", grounds: "", evidenceReference: "" } },
  challengeDetermination: { label: "Determine challenge suspensive effect", endpoint: "challenges/{eventId}/determine", eventIdField: "challengeEventId", description: "Select the corresponding ProcurementChallengeFiled event and record the reasoned determination and authority evidence.", template: { suspendsExecution: true, determinationReason: "", authorityEvidenceReference: "" } },
  liftChallengeHold: { label: "Lift a suspensive challenge hold", endpoint: "challenges/{eventId}/lift-hold", eventIdField: "challengeEventId", description: "Select the challenge event and provide the reason and authority evidence for lifting the hold.", template: { liftReason: "", authorityEvidenceReference: "" } },
  contractDraft: { label: "Record contract draft", endpoint: "contracts/drafts", eventIdField: null, description: "Use the winning bid, exact contract version and SHA-256 document digest. Dates use ISO YYYY-MM-DD.", template: { winningBidId: "", contractReference: "", contractVersion: 1, documentSha256: "", contractValue: 0, currency: "USD", contractStartDate: "", contractEndDate: "", requiredSecurityAmount: 0 } },
  performanceSecurity: { label: "Verify performance security", endpoint: "contracts/drafts/{eventId}/performance-security/verify", eventIdField: "contractDraftEventId", description: "Select the matching ProcurementContractDraftRecorded event. This is a manual evidence attestation, not a bank/issuer callback.", template: { instrumentType: "", instrumentReference: "", issuingInstitution: "", securedAmount: 0, currency: "USD", expiryDate: "", evidenceReference: "" } },
  executeContract: { label: "Execute contract", endpoint: "contracts/execute", eventIdField: "contractDraftEventId", description: "Select the contract draft. The API checks document digest, maker-checker, standstill and challenge blockers.", template: { executedDocumentSha256: "", signedContractEvidenceReference: "", signatoryName: "", signatoryRole: "", signatoryAuthorityEvidenceReference: "" } },
  awardPublication: { label: "Record award publication and Authority copy", endpoint: "award-publication", eventIdField: null, description: "Record same-manner public publication and submission of a copy to the Authority, with separate timestamps, references and evidence. This does not publish to PRAZ/e-GP.", template: { publishedAtUtc: "", publicationChannel: "", publicationReference: "", publicationEvidenceReference: "", publishedContentSha256: "", publicUrl: null, sameMannerAsOriginalConfirmed: false, authorityCopySentAtUtc: "", authoritySubmissionReference: "", authoritySubmissionEvidenceReference: "" } },
  publicationReview: { label: "Independently review publication evidence", endpoint: "award-publication/review", eventIdField: "publicationEventId", description: "Select the ProcurementAwardPublicationRecorded event. Reviewer separation and reasoned acceptance/rejection are enforced by the API.", template: { accepted: false, reviewReason: "", reviewerAuthorityEvidenceReference: "" } },
  proposeContractAmendment: { label: "Propose contract amendment", endpoint: "contracts/amendments/propose", eventIdField: "contractExecutionEventId", description: "Select the ProcurementContractExecuted event. Record the revised terms, approval authority evidence, document digest and (where security is required) evidence that security remains adequate.", template: { amendmentReference: "", reason: "", documentSha256: "", revisedContractValue: 0, revisedContractEndDate: "", approvalAuthorityEvidenceReference: "", performanceSecurityRevalidationEvidenceReference: "" } },
  reviewContractAmendment: { label: "Independently review contract amendment", endpoint: "contracts/amendments/review", eventIdField: "proposalEventId", description: "Select the ProcurementContractAmendmentProposed event. The proposer cannot review their own amendment.", template: { accepted: false, reviewReason: "", reviewerAuthorityEvidenceReference: "" } },
  executeContractAmendment: { label: "Execute contract amendment", endpoint: "contracts/amendments/execute", eventIdField: "proposalEventId", description: "Select the reviewed amendment proposal. The signed amendment digest must match the proposal and proposer, reviewer and executor must be different actors.", template: { executedDocumentSha256: "", signedAmendmentEvidenceReference: "", signatoryName: "", signatoryRole: "", signatoryAuthorityEvidenceReference: "" } },
  proposeContractPurchaseOrderLink: { label: "Propose contract-to-PO financial linkage", endpoint: "contracts/purchase-order-link/propose", eventIdField: "contractExecutionEventId", description: "Select the original executed contract event. This controlled increment supports one approved public-sector PO whose vendor, currency, total and active commitment reconcile exactly; multi-PO allocation is not enabled.", template: { purchaseOrderId: "", approvalAuthorityEvidenceReference: "" } },
  reviewContractPurchaseOrderLink: { label: "Independently review contract-to-PO linkage", endpoint: "contracts/purchase-order-link/review", eventIdField: "proposalEventId", description: "Select the ProcurementContractPurchaseOrderLinkProposed event. The proposer cannot review their own linkage; the API revalidates the PO and commitment.", template: { accepted: false, reviewReason: "", reviewerAuthorityEvidenceReference: "" } },
  proposePurchaseOrderChangeOrder: { label: "Propose purchase-order change order", endpoint: "contracts/purchase-order-change-orders/propose", eventIdField: "contractAmendmentExecutionEventId", description: "Select the latest ProcurementContractAmendmentExecuted event. Supply the accepted contract-to-PO link event ID and the complete replacement PO line schedule; every existing line must appear exactly once. This one-contract/one-PO workflow does not create a payment schedule or GL journal.", template: { acceptedLinkProposalEventId: "", purchaseOrderId: "", lines: [{ purchaseOrderLineId: "", inventoryItemId: "", quantityOrdered: 0, unitCost: 0 }], reason: "", documentSha256: "", approvalAuthorityEvidenceReference: "" } },
  reviewPurchaseOrderChangeOrder: { label: "Independently review PO change order", endpoint: "contracts/purchase-order-change-orders/review", eventIdField: "proposalEventId", description: "Select the ProcurementPurchaseOrderChangeOrderProposed event. The API revalidates the amendment, accepted link, PO lines, vendor, fund centre, currency and commitment snapshot.", template: { accepted: false, reviewReason: "", reviewerAuthorityEvidenceReference: "" } },
  executePurchaseOrderChangeOrder: { label: "Execute PO change order", endpoint: "contracts/purchase-order-change-orders/execute", eventIdField: "proposalEventId", description: "Select the independently accepted PO change-order proposal. The signed document digest must match; the executor must be independent of all amendment/link/change-order makers and reviewers. A budget override workflow ID is required only when the increase exceeds available budget.", template: { executedDocumentSha256: "", signedChangeOrderEvidenceReference: "", signatoryName: "", signatoryRole: "", signatoryAuthorityEvidenceReference: "", budgetOverrideWorkflowId: null } },
} as const;

export type ProcurementLifecycleActionKey = keyof typeof procurementLifecycleActions;

export function getLifecycleActionSourceEventType(action: ProcurementLifecycleActionKey): string | null {
  switch (action) {
    case "evaluationReportAttestation":
      return "ProcurementFileProposed";
    case "reviewEvaluationReportAttestation":
      return "EvaluationReportAttested";
    case "reviewProcurementFile":
      return "ProcurementFileProposed";
    case "fulfilOpeningMinutesRequest":
      return "TenderOpeningMinutesRequested";
    case "informationDetermination":
    case "informationResponse":
      return "StandstillInformationRequestReceived";
    case "challengeDetermination":
    case "liftChallengeHold":
      return "ProcurementChallengeFiled";
    case "performanceSecurity":
    case "executeContract":
      return "ProcurementContractDraftRecorded";
    case "publicationReview":
      return "ProcurementAwardPublicationRecorded";
    case "proposeContractAmendment":
      return "ProcurementContractExecuted";
    case "reviewContractAmendment":
    case "executeContractAmendment":
      return "ProcurementContractAmendmentProposed";
    case "proposeContractPurchaseOrderLink":
      return "ProcurementContractExecuted";
    case "reviewContractPurchaseOrderLink":
      return "ProcurementContractPurchaseOrderLinkProposed";
    case "proposePurchaseOrderChangeOrder":
      return "ProcurementContractAmendmentExecuted";
    case "reviewPurchaseOrderChangeOrder":
    case "executePurchaseOrderChangeOrder":
      return "ProcurementPurchaseOrderChangeOrderProposed";
    default:
      return null;
  }
}

export function buildLifecycleActionRequest(
  actionKey: ProcurementLifecycleActionKey,
  json: string,
  selectedEventId: string,
  generatedIdempotencyKey: string,
): { endpoint: string; payload: Record<string, unknown> } {
  const action = procurementLifecycleActions[actionKey];
  const parsed: unknown = JSON.parse(json);
  if (!parsed || typeof parsed !== "object" || Array.isArray(parsed)) {
    throw new Error("The lifecycle request must be a JSON object.");
  }
  const payload = parsed as Record<string, unknown>;
  if (typeof payload.idempotencyKey !== "string" || !payload.idempotencyKey.trim()) {
    payload.idempotencyKey = generatedIdempotencyKey;
  }
  if (action.eventIdField) {
    if (!selectedEventId) throw new Error("Select the related lifecycle event before submitting.");
    payload[action.eventIdField] = selectedEventId;
  }
  return {
    endpoint: action.endpoint.replace("{eventId}", encodeURIComponent(selectedEventId)),
    payload,
  };
}
