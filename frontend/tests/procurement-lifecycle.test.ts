import { describe, expect, it } from "vitest";
import {
  buildLifecycleActionRequest,
  getLifecycleActionSourceEventType,
  procurementLifecycleActions,
} from "../lib/procurement-lifecycle";

describe("procurement lifecycle action definitions", () => {
  it("exposes every implemented lifecycle command", () => {
    expect(Object.keys(procurementLifecycleActions).sort()).toEqual([
      "awardPublication",
      "challenge",
      "challengeDetermination",
      "contractDraft",
      "evaluationCommitteeAmendment",
      "evaluationCommitteeAppointment",
      "evaluationCommitteeRecusal",
      "evaluationReportAttestation",
      "executeContract",
      "executeContractAmendment",
      "executePurchaseOrderChangeOrder",
      "fulfilOpeningMinutesRequest",
      "informationDetermination",
      "informationRequest",
      "informationResponse",
      "liftChallengeHold",
      "openingMinutesRequest",
      "performanceSecurity",
      "pmuEvaluationRoute",
      "procurementFileRegistration",
      "proposeContractAmendment",
      "proposeContractPurchaseOrderLink",
      "proposePurchaseOrderChangeOrder",
      "proposedAward",
      "publicationReview",
      "reviewContractAmendment",
      "reviewContractPurchaseOrderLink",
      "reviewEvaluationReportAttestation",
      "reviewProcurementFile",
      "reviewPurchaseOrderChangeOrder",
    ]);
  });

  it("binds event-dependent commands to the correct immutable event type", () => {
    expect(getLifecycleActionSourceEventType("fulfilOpeningMinutesRequest")).toBe("TenderOpeningMinutesRequested");
    expect(getLifecycleActionSourceEventType("informationDetermination")).toBe("StandstillInformationRequestReceived");
    expect(getLifecycleActionSourceEventType("informationResponse")).toBe("StandstillInformationRequestReceived");
    expect(getLifecycleActionSourceEventType("challengeDetermination")).toBe("ProcurementChallengeFiled");
    expect(getLifecycleActionSourceEventType("liftChallengeHold")).toBe("ProcurementChallengeFiled");
    expect(getLifecycleActionSourceEventType("performanceSecurity")).toBe("ProcurementContractDraftRecorded");
    expect(getLifecycleActionSourceEventType("executeContract")).toBe("ProcurementContractDraftRecorded");
    expect(getLifecycleActionSourceEventType("publicationReview")).toBe("ProcurementAwardPublicationRecorded");
    expect(getLifecycleActionSourceEventType("proposeContractAmendment")).toBe("ProcurementContractExecuted");
    expect(getLifecycleActionSourceEventType("reviewContractAmendment")).toBe("ProcurementContractAmendmentProposed");
    expect(getLifecycleActionSourceEventType("executeContractAmendment")).toBe("ProcurementContractAmendmentProposed");
    expect(getLifecycleActionSourceEventType("proposeContractPurchaseOrderLink")).toBe("ProcurementContractExecuted");
    expect(getLifecycleActionSourceEventType("reviewContractPurchaseOrderLink")).toBe("ProcurementContractPurchaseOrderLinkProposed");
    expect(getLifecycleActionSourceEventType("proposePurchaseOrderChangeOrder")).toBe("ProcurementContractAmendmentExecuted");
    expect(getLifecycleActionSourceEventType("reviewPurchaseOrderChangeOrder")).toBe("ProcurementPurchaseOrderChangeOrderProposed");
    expect(getLifecycleActionSourceEventType("executePurchaseOrderChangeOrder")).toBe("ProcurementPurchaseOrderChangeOrderProposed");
  });

  it("does not require a related event for initial lifecycle commands", () => {
    expect(getLifecycleActionSourceEventType("proposedAward")).toBeNull();
    expect(getLifecycleActionSourceEventType("evaluationCommitteeAppointment")).toBeNull();
    expect(getLifecycleActionSourceEventType("pmuEvaluationRoute")).toBeNull();
    expect(getLifecycleActionSourceEventType("procurementFileRegistration")).toBeNull();
    expect(getLifecycleActionSourceEventType("reviewProcurementFile")).toBe("ProcurementFileProposed");
    expect(getLifecycleActionSourceEventType("evaluationReportAttestation")).toBe("ProcurementFileProposed");
    expect(getLifecycleActionSourceEventType("reviewEvaluationReportAttestation")).toBe("EvaluationReportAttested");
    expect(getLifecycleActionSourceEventType("openingMinutesRequest")).toBeNull();
    expect(getLifecycleActionSourceEventType("informationRequest")).toBeNull();
    expect(getLifecycleActionSourceEventType("challenge")).toBeNull();
    expect(getLifecycleActionSourceEventType("contractDraft")).toBeNull();
    expect(getLifecycleActionSourceEventType("awardPublication")).toBeNull();
  });
});

describe("buildLifecycleActionRequest", () => {
  it("generates and returns an idempotency key with the request", () => {
    const result = buildLifecycleActionRequest("proposedAward", '{"noticeReference":"N-1"}', "", "retry-key");
    expect(result.endpoint).toBe("proposed-award-notice");
    expect(result.payload).toMatchObject({ noticeReference: "N-1", idempotencyKey: "retry-key" });
  });

  it("binds evaluation-report attestation to the selected Section 69 file version", () => {
    const result = buildLifecycleActionRequest(
      "evaluationReportAttestation",
      '{"criteriaVersion":"CRITERIA-V1","recommendedVendorId":"vendor-1"}',
      "file-proposal/123",
      "attestation-key",
    );
    expect(result.endpoint).toBe("evaluation-report/attestation");
    expect(result.payload.fileProposalEventId).toBe("file-proposal/123");
  });

  it("binds evaluation-report review to the attestation event", () => {
    const result = buildLifecycleActionRequest(
      "reviewEvaluationReportAttestation",
      '{"accepted":true,"reviewReason":"Verified","reviewEvidenceReference":"AUTH/REPORT/1"}',
      "attestation/123",
      "review-key",
    );
    expect(result.endpoint).toBe("evaluation-report/attestation/attestation%2F123/review");
    expect(result.payload.attestationEventId).toBe("attestation/123");
  });

  it("preserves a caller-supplied idempotency key", () => {
    const result = buildLifecycleActionRequest("challenge", '{"idempotencyKey":"existing-key"}', "", "new-key");
    expect(result.payload.idempotencyKey).toBe("existing-key");
  });

  it("binds selected source event identifiers to both route and body", () => {
    const result = buildLifecycleActionRequest("informationDetermination", '{"extendsStandstill":true}', "event/123", "key");
    expect(result.endpoint).toBe("standstill-information-requests/event%2F123/determine");
    expect(result.payload.requestEventId).toBe("event/123");
  });

  it("requires a source event for dependent commands", () => {
    expect(() => buildLifecycleActionRequest("publicationReview", '{"accepted":true}', "", "key"))
      .toThrow("Select the related lifecycle event");
  });

  it("rejects non-object JSON bodies", () => {
    expect(() => buildLifecycleActionRequest("challenge", "[]", "", "key"))
      .toThrow("must be a JSON object");
  });
});
