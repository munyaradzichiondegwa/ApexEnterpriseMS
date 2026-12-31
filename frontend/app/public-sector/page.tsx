"use client";

import { useEffect, useState } from "react";
import AppShell from "@/components/AppShell";
import { api, extractErrorMessage } from "@/lib/api";
import { useAuth } from "@/lib/auth";

import { downloadCsv } from "@/lib/exports";
import { buildLifecycleActionRequest, getLifecycleActionSourceEventType, procurementLifecycleActions, type ProcurementLifecycleActionKey } from "@/lib/procurement-lifecycle";




export default function PublicSectorPage() {
  const { user } = useAuth();
  const [tab, setTab] = useState<"funds" | "tenders" | "assets" | "ipsas24">("funds");
  const [year] = useState(new Date().getFullYear());
  const [fundCentres, setFundCentres] = useState<any[]>([]);
  const [budgetAccounts, setBudgetAccounts] = useState<any[]>([]);
  const [utilization, setUtilization] = useState<any[]>([]);
  const [tenders, setTenders] = useState<any[]>([]);
  const [batches, setBatches] = useState<any[]>([]);
  const [budgetComparison, setBudgetComparison] = useState<any | null>(null);
  const [budgetComparisonLoading, setBudgetComparisonLoading] = useState(false);
  const [statementPeriodStart, setStatementPeriodStart] = useState("");
  const [statementPeriodEnd, setStatementPeriodEnd] = useState("");
  const [approvedBudgetVersions, setApprovedBudgetVersions] = useState<any[]>([]);
  const [budgetExecutionActuals, setBudgetExecutionActuals] = useState<any[]>([]);
  const [cashPeriodAttestations, setCashPeriodAttestations] = useState<any[]>([]);
  const [expectedCashSources, setExpectedCashSources] = useState<any[]>([]);
  const [cashSourceSubmissions, setCashSourceSubmissions] = useState<any[]>([]);
  const [registerAttestation, setRegisterAttestation] = useState<any | null>(null);
  const [registerAttestationEvidence, setRegisterAttestationEvidence] = useState("");
  const [expectedSourceDraft, setExpectedSourceDraft] = useState({ sourceKind: "BankAccount", sourceCode: "", sourceName: "", sourceIdentifier: "", isRequired: true });
  const [sourceSubmissionDraft, setSourceSubmissionDraft] = useState({ expectedCashSourceId: "", recordCount: 0, controlTotal: 0, openingBalance: 0, closingBalance: 0, currency: user?.functionalCurrency ?? "", evidenceReference: "", revisionReason: "" });
  const [recordLineDraft, setRecordLineDraft] = useState({ submissionId: "", sourceRecordId: "", sourceReference: "", budgetExecutionActualId: "", isExcluded: false, exclusionReason: "" });
  const [reconciliationLines, setReconciliationLines] = useState<any[]>([]);
  const [zeroActivityEvidence, setZeroActivityEvidence] = useState("");
  const [cashActualReconciliation, setCashActualReconciliation] = useState<any | null>(null);
  const [cashBankTransactions, setCashBankTransactions] = useState<any[]>([]);
  const [cashArReceipts, setCashArReceipts] = useState<any[]>([]);
  const [cashApPayments, setCashApPayments] = useState<any[]>([]);
  const [cashActualDraft, setCashActualDraft] = useState({ budgetVersionId: "", budgetVersionLineId: "", sourceKind: "BankTransaction", sourceRecordId: "", eventKind: "CashPayment", effectiveDate: new Date().toISOString().slice(0, 10), cashFlowSection: "Operating" });
  const [budgetDraftId, setBudgetDraftId] = useState<string | null>(null);
  const [budgetDraft, setBudgetDraft] = useState({ kind: "Original", currency: user?.functionalCurrency ?? "", accountingBasis: "Accrual", classificationBasis: "", entityScope: "", periodStart: `${year}-01-01T00:00:00.000Z`, periodEnd: `${year + 1}-01-01T00:00:00.000Z`, authorityReference: "", amendmentReason: "", amendmentNature: "" });
  const [budgetLines, setBudgetLines] = useState([{ fundCentreId: "", glAccountId: "", costCentreId: null as string | null, description: "", classificationCode: "", treasuryClassificationCode: "", noteReference: "", amount: 0 }]);
  const [varianceDraft, setVarianceDraft] = useState({ budgetVersionLineId: "", explanation: "", evidenceReference: "", commentReference: "" });
  const [budgetReconciliations, setBudgetReconciliations] = useState<any[]>([]);
  const [budgetStatementIssues, setBudgetStatementIssues] = useState<any[]>([]);
  const [statementIssueDraft, setStatementIssueDraft] = useState({ templateAuthorityReference: "", templateVersion: "", issueReference: "" });
  const [statementIssueDecisionDraft, setStatementIssueDecisionDraft] = useState({ evidenceReference: "", note: "" });
  const [budgetReconciliationDraft, setBudgetReconciliationDraft] = useState({
    type: "Basis", description: "", statementSection: "Operating",
    revenueAmount: 0, expenseAmount: 0, operatingAmount: 0,
    investingAmount: 0, financingAmount: 0, supportingReference: "",
    isNoDifferenceAttestation: false,
  });
  const [error, setError] = useState<string | null>(null);
  const [msg, setMsg] = useState<string | null>(null);
  const [newFund, setNewFund] = useState({ code: "", name: "", level: "Vote", financialYear: year, appropriationAmount: 0, carriedForward: 0 });
  const [newTender, setNewTender] = useState({ title: "", specifications: "", submissionDeadline: "", gazettePublicationDate: "", procurementScope: "NationalOnly", openingDateTime: "", openingLocation: "", biddingDocumentsOpeningClauseReference: "", procurementCategory: "Goods", estimatedPrice: "0", estimateCurrency: "USD", estimateToUsdRate: "1", estimateNetOfTaxesAndDuties: true, estimateIncludesOptionsAndRenewals: true, estimateIncludesAllLots: true, estimateNoThresholdAvoidanceAttested: false, estimateBasisEvidenceReference: "", fxRateSourceReference: "", fxRateEffectiveDate: "" });
  const [openingTender, setOpeningTender] = useState<any | null>(null);
  const [openingPreparation, setOpeningPreparation] = useState<any | null>(null);
  const [openingForm, setOpeningForm] = useState({
    openedAt: "", openingLocation: "", biddingDocumentsOpeningClauseReference: "",
    openingMethod: "Physical", authorityProcedureReference: "", openingOfficerName: "",
    witnessesJson: "[]", attendeesJson: "[]", bidEntriesJson: "[]", minutes: "",
    minutesEvidenceReference: "", publicOpeningConfirmed: false,
    noDisqualificationDecisionMade: false, minutesAvailableOnRequest: false,
  });
  const [procurementCalendars, setProcurementCalendars] = useState<any[]>([]);
  const [calendarDraft, setCalendarDraft] = useState({ year: year + 1, version: 1, sourceReference: "", sourceUrl: "", holidaysJson: "[]", completenessAttested: false });
  const [selectedLifecycleTenderId, setSelectedLifecycleTenderId] = useState("");
  const [lifecycleEvents, setLifecycleEvents] = useState<any[]>([]);
  const [standstillStatus, setStandstillStatus] = useState<any | null>(null);
  const [publicationStatus, setPublicationStatus] = useState<any | null>(null);
  const [paymentMilestones, setPaymentMilestones] = useState<any[]>([]);
  const [milestoneAction, setMilestoneAction] = useState<"propose" | "review" | "certify">("propose");
  const [milestoneRequestJson, setMilestoneRequestJson] = useState(JSON.stringify({
    contractBasisEventId: "",
    acceptedLinkProposalEventId: "",
    milestoneReference: "",
    description: "",
    amount: 0,
    currency: user?.functionalCurrency ?? "",
    dueDate: "",
    idempotencyKey: "",
  }, null, 2));
  const [milestoneSubmitting, setMilestoneSubmitting] = useState(false);
  const [lifecycleLoading, setLifecycleLoading] = useState(false);
  const [selectedLifecycleEventId, setSelectedLifecycleEventId] = useState("");
  const [lifecycleAction, setLifecycleAction] = useState<ProcurementLifecycleActionKey>("proposedAward");
  const [lifecycleActionJson, setLifecycleActionJson] = useState(JSON.stringify(procurementLifecycleActions.proposedAward.template, null, 2));
  const [lifecycleSubmitting, setLifecycleSubmitting] = useState(false);

  function load() {
    api.get(`/public-sector/fund-centres?year=${year}`).then((r) => setFundCentres(r.data)).catch((e) => setError(extractErrorMessage(e)));
    api.get("/gl/accounts").then((r) => setBudgetAccounts(r.data.filter((a: any) => a.isActive))).catch(() => {});
    api.get(`/public-sector/fund-centres/utilization?year=${year}`).then((r) => setUtilization(r.data)).catch(() => {});
    api.get("/public-sector/tenders").then((r) => setTenders(r.data)).catch(() => {});
    api.get("/public-sector/procurement-calendars").then((r) => setProcurementCalendars(r.data)).catch(() => {});
    api.get("/public-sector/asset-verification/batches").then((r) => setBatches(r.data)).catch(() => {});
  }
  useEffect(load, []);
  useEffect(() => {
    if (!user?.functionalCurrency) return;
    setBudgetDraft(current => current.currency ? current : { ...current, currency: user.functionalCurrency! });
    setSourceSubmissionDraft(current => current.currency ? current : { ...current, currency: user.functionalCurrency! });
  }, [user?.functionalCurrency]);

  async function loadProcurementLifecycle(tenderId: string) {
    if (!tenderId) return;
    setLifecycleLoading(true);
    setError(null);
    try {
      const [eventsResult, standstillResult, publicationResult, milestonesResult] = await Promise.allSettled([
        api.get(`/public-sector/tenders/${tenderId}/procurement-lifecycle`),
        api.get(`/public-sector/tenders/${tenderId}/standstill-status`),
        api.get(`/public-sector/tenders/${tenderId}/award-publication-status`),
        api.get(`/public-sector/tenders/${tenderId}/contracts/payment-milestones`),
      ]);
      setLifecycleEvents(eventsResult.status === "fulfilled" ? eventsResult.value.data : []);
      setStandstillStatus(standstillResult.status === "fulfilled" ? standstillResult.value.data : null);
      setPublicationStatus(publicationResult.status === "fulfilled" ? publicationResult.value.data : null);
      setPaymentMilestones(milestonesResult.status === "fulfilled" ? milestonesResult.value.data : []);
      const failures = [eventsResult, standstillResult, publicationResult, milestonesResult]
        .filter((result) => result.status === "rejected") as PromiseRejectedResult[];
      if (failures.length === 3) {
        setError("The lifecycle register could not be loaded. Confirm that the tender is awarded and that you have procurement-award access.");
      }
    } finally {
      setLifecycleLoading(false);
    }
  }

  async function submitProcurementLifecycleAction(e: React.FormEvent) {
    e.preventDefault();
    if (!selectedLifecycleTenderId) return;
    setError(null);
    setMsg(null);
    setLifecycleSubmitting(true);
    try {
      const action = procurementLifecycleActions[lifecycleAction];
      const request = buildLifecycleActionRequest(lifecycleAction, lifecycleActionJson, selectedLifecycleEventId, crypto.randomUUID());
      // Persist the generated key in the editor before sending, so a timeout/network failure can be retried safely.
      setLifecycleActionJson(JSON.stringify(request.payload, null, 2));
      await api.post(`/public-sector/tenders/${selectedLifecycleTenderId}/${request.endpoint}`, request.payload);
      setMsg(`${action.label} recorded. The idempotency key has been retained for a safe retry.`);
      await loadProcurementLifecycle(selectedLifecycleTenderId);
    } catch (err) {
      setError(err instanceof SyntaxError ? "The lifecycle request is not valid JSON. Correct it and try again." : extractErrorMessage(err));
    } finally {
      setLifecycleSubmitting(false);
    }
  }

  async function submitPaymentMilestone(e: React.FormEvent) {
    e.preventDefault();
    if (!selectedLifecycleTenderId) return;
    setError(null);
    setMsg(null);
    setMilestoneSubmitting(true);
    try {
      const payload = JSON.parse(milestoneRequestJson);
      if (!payload.idempotencyKey) payload.idempotencyKey = crypto.randomUUID();
      setMilestoneRequestJson(JSON.stringify(payload, null, 2));
      const endpoint = milestoneAction === "propose" ? "propose" : milestoneAction;
      await api.post(`/public-sector/tenders/${selectedLifecycleTenderId}/contracts/payment-milestones/${endpoint}`, payload);
      setMsg(`Payment milestone ${milestoneAction === "propose" ? "proposed" : milestoneAction === "review" ? "reviewed" : "certified"}. The idempotency key has been retained.`);
      await loadProcurementLifecycle(selectedLifecycleTenderId);
    } catch (err) {
      setError(err instanceof SyntaxError ? "The payment milestone request is not valid JSON." : extractErrorMessage(err));
    } finally {
      setMilestoneSubmitting(false);
    }
  }

  async function createFund(e: React.FormEvent) {
    e.preventDefault();
    try {
      await api.post("/public-sector/fund-centres", newFund);
      setMsg("Fund centre created.");
      load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function createBudgetVersion(e: React.FormEvent) {
    e.preventDefault();
    setError(null);
    try {
      const response = await api.post("/public-sector/budget-versions", {
        financialYear: year,
        ...budgetDraft,
        amendmentNature: budgetDraft.kind === "Revised" ? budgetDraft.amendmentNature : null,
        lines: budgetLines.map((line) => ({ ...line, amount: Number(line.amount) })),
      });
      setBudgetDraftId(response.data.id);
      setMsg(`${budgetDraft.kind} budget draft created. Submit it for independent approval before it appears in the statement.`);
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  function exportBudgetComparison() {
    if (!budgetComparison) return;
    const lines = budgetComparison.lines ?? [];
    const incomeLines = lines.filter((line: any) => line.accountType === "Income");
    const expenseLines = lines.filter((line: any) => line.accountType === "Expense");
    const sum = (items: any[], field: string) => items.reduce((total, line) => total + Number(line[field] ?? 0), 0);
    const canCalculateSurplusDeficit = lines.length > 0 && incomeLines.length + expenseLines.length === lines.length;
    const actualsComplete = lines.every((line: any) => line.actualOnComparableBasis != null);
    const originalSurplusDeficit = canCalculateSurplusDeficit
      ? sum(incomeLines, "originalBudget") - sum(expenseLines, "originalBudget") : null;
    const finalSurplusDeficit = canCalculateSurplusDeficit
      ? sum(incomeLines, "finalBudget") - sum(expenseLines, "finalBudget") : null;
    const actualSurplusDeficit = canCalculateSurplusDeficit && actualsComplete
      ? sum(incomeLines, "actualOnComparableBasis") - sum(expenseLines, "actualOnComparableBasis") : null;
    const summaryRow = {
      description: "TOTAL SURPLUS / (DEFICIT) FOR THE YEAR",
      treasuryClassificationCode: "", classificationCode: "", noteReference: "",
      accountType: "Summary", fundCentreCode: "", fundCentreName: "", fundCentreLevel: "",
      costCentreCode: "", costCentreName: "", accountCode: "", accountName: "",
      originalBudget: originalSurplusDeficit, finalBudget: finalSurplusDeficit,
      actualOnComparableBasis: actualSurplusDeficit,
      variance: actualSurplusDeficit == null || finalSurplusDeficit == null
        ? null : finalSurplusDeficit - actualSurplusDeficit,
      variancePercent: null, originalToFinalExplanation: "", budgetVersionLineId: null,
    };
    const financialStatementReconciliation = budgetComparison.financialStatementReconciliation;
    const reconciliationRows = financialStatementReconciliation?.required ? [
      {
        description: "RECONCILIATION TO FINANCIAL STATEMENT ACTUALS — REVENUE",
        noteReference: "", treasuryClassificationCode: "", classificationCode: "", accountType: "Reconciliation",
        originalBudget: null, finalBudget: null,
        actualOnComparableBasis: financialStatementReconciliation.comparableRevenueActual,
        reconciliationAdjustment: financialStatementReconciliation.revenueAdjustment,
        financialStatementActual: financialStatementReconciliation.financialStatementRevenueActual,
        variance: null, variancePercent: null, originalToFinalExplanation: "", budgetVersionLineId: null,
        commentReference: budgetComparison.reconciliations?.filter((x: any) => x.statementSection === "Revenue")
          .map((x: any) => x.supportingReference).join("; ") ?? "",
      },
      {
        description: "RECONCILIATION TO FINANCIAL STATEMENT ACTUALS — EXPENSE",
        noteReference: "", treasuryClassificationCode: "", classificationCode: "", accountType: "Reconciliation",
        originalBudget: null, finalBudget: null,
        actualOnComparableBasis: financialStatementReconciliation.comparableExpenseActual,
        reconciliationAdjustment: financialStatementReconciliation.expenseAdjustment,
        financialStatementActual: financialStatementReconciliation.financialStatementExpenseActual,
        variance: null, variancePercent: null, originalToFinalExplanation: "", budgetVersionLineId: null,
        commentReference: budgetComparison.reconciliations?.filter((x: any) => x.statementSection === "Expense")
          .map((x: any) => x.supportingReference).join("; ") ?? "",
      },
    ] : [];
    const automaticReconciliationRows = (budgetComparison.automaticReconciliationCandidates ?? []).map((candidate: any) => {
      const approved = budgetComparison.reconciliations?.find((item: any) =>
        item.type === candidate.type && item.statementSection === candidate.statementSection &&
        item.sourceFingerprint === candidate.sourceFingerprint);
      return {
        description: `AUTOMATIC ${candidate.type.toUpperCase()} RECONCILIATION — ${candidate.statementSection.toUpperCase()}`,
        accountType: "Reconciliation",
        statementSection: candidate.statementSection,
        reconciliationType: candidate.type,
        originalBudget: null, finalBudget: null, actualOnComparableBasis: null,
        reconciliationAdjustment: candidate.expectedAdjustment,
        financialStatementActual: null, variance: null, variancePercent: null,
        commentReference: approved?.supportingReference ?? "",
        sourceFingerprint: candidate.sourceFingerprint,
        calculatedAt: candidate.calculatedAt,
        calculationExplanation: candidate.explanation,
      };
    });
    const exportRows = [
      ...lines,
      ...(canCalculateSurplusDeficit ? [summaryRow] : []),
      ...reconciliationRows,
      ...automaticReconciliationRows,
    ];
    downloadCsv(`apexerp-ipsas24-budget-comparison-${year}`, exportRows, [
      // Reporting metadata required to interpret the separate statement.
      { header: "Financial Year", value: () => budgetComparison.financialYear },
      { header: "Reporting Period Start", value: () => new Date(budgetComparison.periodStart).toISOString().slice(0, 10) },
      { header: "Reporting Period End", value: () => new Date(new Date(budgetComparison.periodEnd).getTime() - 86400000).toISOString().slice(0, 10) },
      { header: "Financial Statement Period Start", value: () => new Date(budgetComparison.statementPeriodStart).toISOString().slice(0, 10) },
      { header: "Financial Statement Period End", value: () => new Date(new Date(budgetComparison.statementPeriodEnd).getTime() - 86400000).toISOString().slice(0, 10) },
      { header: "Financial Statement Entity Scope", value: () => budgetComparison.financialStatementEntityScope },
      { header: "Currency", value: () => budgetComparison.currency },
      { header: "Budget Basis", value: () => budgetComparison.accountingBasis },
      { header: "Classification Basis", value: () => budgetComparison.classificationBasis },
      { header: "Entity Scope", value: () => budgetComparison.entityScope },
      // Core Appendix 5 statement columns, in the prescribed order.
      { header: "Budget Line", value: (row: any) => row.description },
      { header: "Notes", value: (row: any) => row.noteReference ?? "" },
      { header: "Original", value: (row: any) => row.originalBudget },
      { header: "Final", value: (row: any) => row.finalBudget },
      { header: "Actual Amounts on Comparable Basis", value: (row: any) => row.actualOnComparableBasis },
      { header: "Difference between final budget and actual", value: (row: any) => row.variance },
      { header: "Reconciliation Adjustment", value: (row: any) => row.reconciliationAdjustment ?? "" },
      { header: "Reconciliation Type", value: (row: any) => row.reconciliationType ?? "" },
      { header: "Statement Section", value: (row: any) => row.statementSection ?? "" },
      { header: "Calculation Explanation", value: (row: any) => row.calculationExplanation ?? "" },
      { header: "Source Fingerprint", value: (row: any) => row.sourceFingerprint ?? "" },
      { header: "Calculated At", value: (row: any) => row.calculatedAt ?? "" },
      { header: "Actual Amount in Financial Statements", value: (row: any) => row.financialStatementActual ?? "" },
      { header: "Comment Ref", value: (row: any) => row.commentReference ?? budgetComparison.varianceExplanations?.find((x: any) => x.budgetVersionLineId === row.budgetVersionLineId && x.varianceAmount === row.variance && x.status === "Approved")?.commentReference ?? budgetComparison.varianceExplanations?.find((x: any) => x.budgetVersionLineId === row.budgetVersionLineId && x.varianceAmount === row.variance && x.status === "Approved")?.evidenceReference ?? "" },
      // Supporting dimensions and audit references.
      { header: "Treasury Classification", value: (row: any) => row.treasuryClassificationCode ?? "" },
      { header: "GL SubType", value: (row: any) => row.classificationCode },
      { header: "Fund Centre Code", value: (row: any) => row.fundCentreCode },
      { header: "Fund Centre", value: (row: any) => row.fundCentreName },
      { header: "Fund Centre Level", value: (row: any) => row.fundCentreLevel },
      { header: "Cost Centre Code", value: (row: any) => row.costCentreCode },
      { header: "Cost Centre", value: (row: any) => row.costCentreName },
      { header: "GL Account Code", value: (row: any) => row.accountCode },
      { header: "GL Account", value: (row: any) => row.accountName },
      { header: "Variance Percent", value: (row: any) => row.variancePercent },
      { header: "Original-to-Final Explanation", value: (row: any) => row.originalToFinalExplanation },
      { header: "Variance Explanation", value: (row: any) => row.explanation ?? budgetComparison.varianceExplanations?.find((x: any) => x.budgetVersionLineId === row.budgetVersionLineId)?.explanation ?? "" },
      { header: "Evidence Reference", value: (row: any) => row.evidenceReference ?? budgetComparison.varianceExplanations?.find((x: any) => x.budgetVersionLineId === row.budgetVersionLineId)?.evidenceReference ?? "" },
    ]);
  }

  async function submitBudgetVersion() {
    if (!budgetDraftId) return;
    setError(null);
    try {
      await api.post(`/public-sector/budget-versions/${budgetDraftId}/submit-for-approval`);
      setMsg("Budget version submitted for independent approval.");
      setBudgetDraftId(null);
      loadBudgetComparison();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  function updateBudgetLine(index: number, field: string, value: string | number) {
    setBudgetLines((current) => current.map((line, i) => i === index ? { ...line, [field]: value } : line));
  }

  async function loadBudgetComparison() {
    setBudgetComparisonLoading(true);
    setError(null);
    try {
      const comparisonParams = new URLSearchParams({ year: String(year) });
      if (statementPeriodStart) comparisonParams.set("statementPeriodStart", `${statementPeriodStart}T00:00:00.000Z`);
      if (statementPeriodEnd) comparisonParams.set("statementPeriodEnd", `${statementPeriodEnd}T00:00:00.000Z`);
      const [response, reconciliations, issues] = await Promise.all([
        api.get(`/public-sector/budget-versions/comparison?${comparisonParams.toString()}`),
        api.get(`/public-sector/budget-reconciliations?year=${year}`),
        api.get("/public-sector/budget-statements/issues"),
      ]);
      setBudgetComparison(response.data);
      setStatementPeriodStart(String(response.data.statementPeriodStart ?? "").slice(0, 10));
      setStatementPeriodEnd(String(response.data.statementPeriodEnd ?? "").slice(0, 10));
      setBudgetReconciliations(reconciliations.data);
      setBudgetStatementIssues(issues.data);
    } catch (err) {
      setBudgetComparison(null);
      setError(extractErrorMessage(err));
      try {
        const reconciliations = await api.get(`/public-sector/budget-reconciliations?year=${year}`);
        setBudgetReconciliations(reconciliations.data);
      } catch { setBudgetReconciliations([]); }
    } finally {
      setBudgetComparisonLoading(false);
    }
  }

  async function createAutomaticCashFlowBudgetReconciliation(section: string) {
    const budgetVersionId = approvedBudgetVersions[0]?.id;
    const supportingReference = budgetReconciliationDraft.supportingReference.trim();
    if (!budgetVersionId || !supportingReference) {
      setError("Select an approved cash budget and provide the supporting workpaper reference.");
      return;
    }
    setError(null);
    try {
      await api.post("/public-sector/budget-reconciliations/cash-flow/automatic", {
        financialYear: year,
        budgetVersionId,
        statementSection: section,
        supportingReference,
      });
      setBudgetReconciliationDraft((current) => ({ ...current, supportingReference: "" }));
      setMsg(`System-calculated ${section.toLowerCase()} cash-flow reconciliation created. Submit it for independent approval.`);
      await Promise.all([loadBudgetComparison(), loadCashActuals()]);
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function createBudgetStatementIssue(e: React.FormEvent) {
    e.preventDefault();
    if (!budgetComparison) return;
    setError(null);
    try {
      await api.post("/public-sector/budget-statements/issues", {
        financialYear: year,
        statementPeriodStart: budgetComparison.statementPeriodStart,
        statementPeriodEnd: budgetComparison.statementPeriodEnd,
        statementEntityScope: budgetComparison.financialStatementEntityScope,
        templateAuthorityReference: statementIssueDraft.templateAuthorityReference,
        templateVersion: statementIssueDraft.templateVersion,
        issueReference: statementIssueDraft.issueReference || null,
      });
      setStatementIssueDraft({ templateAuthorityReference: "", templateVersion: "", issueReference: "" });
      setMsg("Statement issue draft created with a source-fingerprinted snapshot. Independent review, approval and publication are still required.");
      await loadBudgetComparison();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function budgetStatementIssueAction(id: string, action: "review" | "approve" | "publish") {
    const evidenceReference = statementIssueDecisionDraft.evidenceReference.trim();
    const note = statementIssueDecisionDraft.note.trim();
    if (!evidenceReference || !note) {
      setError("Provide the stage evidence reference and decision note before continuing.");
      return;
    }
    const body = action === "review"
      ? { templateVerificationReference: evidenceReference, reviewNote: note }
      : action === "approve"
        ? { approvalReference: evidenceReference, approvalNote: note }
        : { publicationReference: evidenceReference, publisherNote: note };
    setError(null);
    try {
      await api.post(`/public-sector/budget-statements/issues/${id}/${action}`, body);
      setStatementIssueDecisionDraft({ evidenceReference: "", note: "" });
      setMsg(action === "publish"
        ? "IPSAS 24 statement issued. The source snapshot was revalidated at publication."
        : `IPSAS 24 statement ${action} recorded. The next independent role must complete its stage.`);
      await loadBudgetComparison();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function createAutomaticBudgetReconciliation(candidate: any) {
    if (!budgetComparison?.finalBudgetVersionId) return;
    setError(null);
    try {
      await api.post("/public-sector/budget-reconciliations/automatic", {
        financialYear: year,
        budgetVersionId: budgetComparison.finalBudgetVersionId,
        type: candidate.type,
        statementSection: candidate.statementSection,
        description: candidate.explanation,
        supportingReference: `AUTO-IPSAS24-${candidate.type}-${candidate.statementSection}-${String(candidate.sourceFingerprint).slice(0, 16)}`,
        statementPeriodStart: budgetComparison.statementPeriodStart,
        statementPeriodEnd: budgetComparison.statementPeriodEnd,
        statementEntityScope: budgetComparison.financialStatementEntityScope,
      });
      setMsg(`System-calculated ${candidate.type.toLowerCase()} reconciliation created for ${candidate.statementSection.toLowerCase()}.`);
      await loadBudgetComparison();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function budgetReconciliationAction(id: string, action: "submit" | "finalise") {
    setError(null);
    try {
      if (action === "submit")
        await api.post(`/public-sector/budget-reconciliations/${id}/submit-for-approval`);
      else
        await api.post(`/public-sector/budget-reconciliations/${id}/finalise-approval`);
      setMsg(action === "submit"
        ? "Reconciliation submitted to the approval workflow. An independent approver must approve it before finalisation."
        : "Approved reconciliation finalised.");
      await loadBudgetComparison();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function loadCashActuals() {
    try {
      const [versions, actuals, accounts, receipts, payments, attestations] = await Promise.all([
        api.get(`/public-sector/budget-versions/approved?year=${year}`),
        api.get(`/public-sector/budget-execution-actuals?year=${year}`),
        api.get("/cashbank/accounts"),
        api.get(`/ar/receipts?year=${year}`),
        api.get(`/ap/payments?year=${year}`),
        api.get(`/public-sector/cash-period-attestations?year=${year}`),
      ]);
      const cashVersions = versions.data.filter((v: any) => v.accountingBasis === "Cash");
      setApprovedBudgetVersions(cashVersions);
      setBudgetExecutionActuals(actuals.data);
      setCashPeriodAttestations(attestations.data);
      if (cashVersions.length) {
        const budgetVersionId = cashVersions[0].id;
        const [sources, submissions, register] = await Promise.all([
          api.get(`/public-sector/expected-cash-sources?budgetVersionId=${budgetVersionId}`),
          api.get(`/public-sector/cash-source-submissions?budgetVersionId=${budgetVersionId}`),
          api.get(`/public-sector/expected-cash-sources/completeness-attestation?budgetVersionId=${budgetVersionId}`),
        ]);
        setExpectedCashSources(sources.data);
        setCashSourceSubmissions(submissions.data);
        setRegisterAttestation(register.data);
      } else {
        setExpectedCashSources([]);
        setCashSourceSubmissions([]);
        setRegisterAttestation(null);
      }
      const reconciliation = await api.get(`/public-sector/budget-execution-actuals/reconciliation?year=${year}`);
      setCashActualReconciliation(reconciliation.data);
      const accountTransactions = await Promise.all(accounts.data.map((account: any) =>
        api.get(`/cashbank/accounts/${account.id}/transactions`).then((r) => r.data)
      ));
      setCashBankTransactions(accountTransactions.flat().filter((t: any) =>
        t.isReconciled && t.journalEntryId && (Number(t.debit) > 0 || Number(t.credit) > 0)
      ));
      setCashArReceipts(receipts.data.filter((r: any) => r.journalEntryId && Number(r.amount) > 0));
      setCashApPayments(payments.data.filter((p: any) =>
        p.journalEntryId && p.preparedBy && p.authorisedBy && p.preparedBy !== p.authorisedBy && p.authorisedAt && Number(p.amount) > 0
      ));
    } catch (err) {
      setError(extractErrorMessage(err));
    }
  }

  async function createZeroActivityAttestation() {
    const budgetVersionId = approvedBudgetVersions[0]?.id;
    if (!budgetVersionId || !zeroActivityEvidence.trim()) {
      setError("Select an approved cash budget and enter the nil-return evidence reference.");
      return;
    }
    setError(null);
    try {
      await api.post("/public-sector/cash-period-attestations", { budgetVersionId, evidenceReference: zeroActivityEvidence.trim() });
      setZeroActivityEvidence("");
      setMsg("Zero-activity declaration created as a draft. Submit it for independent certification.");
      await loadCashActuals();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function submitZeroActivityAttestation(id: string) {
    try {
      await api.post(`/public-sector/cash-period-attestations/${id}/submit`);
      setMsg("Zero-activity declaration submitted for independent certification.");
      await loadCashActuals();
      await loadBudgetComparison();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function certifyZeroActivityAttestation(id: string) {
    try {
      await api.post(`/public-sector/cash-period-attestations/${id}/certify`);
      setMsg("Zero-activity declaration independently certified.");
      await loadCashActuals();
      await loadBudgetComparison();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function createCashActual(e: React.FormEvent) {
    e.preventDefault();
    setError(null);
    try {
      await api.post("/public-sector/budget-execution-actuals", {
        ...cashActualDraft,
        sourceKind: cashActualDraft.sourceKind,
        effectiveDate: `${cashActualDraft.effectiveDate}T00:00:00.000Z`,
      });
      setMsg("Cash allocation captured as a draft. For split AR/AP sources, capture every matching budget-line allocation so the total equals the source amount before submitting allocations for independent certification.");
      await loadCashActuals();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function submitCashActual(id: string) {
    try {
      await api.post(`/public-sector/budget-execution-actuals/${id}/submit`);
      setMsg("Cash actual submitted for independent certification.");
      await loadCashActuals();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function certifyCashActual(id: string) {
    try {
      await api.post(`/public-sector/budget-execution-actuals/${id}/certify`);
      setMsg("Cash actual certified.");
      await loadCashActuals();
    } catch (err) { setError(extractErrorMessage(err)); }
  }



  async function createVarianceExplanation(e: React.FormEvent) {
    e.preventDefault();
    if (!budgetComparison?.finalBudgetVersionId || !varianceDraft.budgetVersionLineId) return;
    try {
      await api.post("/public-sector/budget-variance-explanations", {
        budgetVersionId: budgetComparison.finalBudgetVersionId,
        budgetVersionLineId: varianceDraft.budgetVersionLineId,
        explanation: varianceDraft.explanation,
        evidenceReference: varianceDraft.evidenceReference,
        commentReference: varianceDraft.commentReference,
      });
      setVarianceDraft({ budgetVersionLineId: "", explanation: "", evidenceReference: "", commentReference: "" });
      setMsg("Variance explanation created. Submit it for independent review.");
      await loadBudgetComparison();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function varianceExplanationAction(id: string, action: "submit" | "review" | "reject") {
    try {
      if (action === "submit") await api.post(`/public-sector/budget-variance-explanations/${id}/submit`);
      else await api.post(`/public-sector/budget-variance-explanations/${id}/review`, {
        accepted: action === "review",
        reviewNote: action === "review"
          ? "Variance explanation and supporting evidence independently reviewed."
          : "Rejected: explanation or supporting evidence requires correction before acceptance.",
      });
      setMsg(action === "submit" ? "Variance explanation submitted for review."
        : action === "review" ? "Variance explanation approved."
        : "Variance explanation rejected; the preparer may submit a corrected explanation.");
      await loadBudgetComparison();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function createExpectedCashSource(e: React.FormEvent) {
    e.preventDefault();
    const version = approvedBudgetVersions[0];
    if (!version) return setError("An approved cash-basis budget is required.");
    try {
      await api.post("/public-sector/expected-cash-sources", {
        budgetVersionId: version.id, ...expectedSourceDraft,
        effectiveFrom: version.periodStart, effectiveTo: version.periodEnd,
      });
      setExpectedSourceDraft({ ...expectedSourceDraft, sourceCode: "", sourceName: "", sourceIdentifier: "" });
      setMsg("Expected source created. Submit it for independent approval.");
      await loadCashActuals();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function expectedSourceAction(id: string, action: "submit" | "approve") {
    try {
      await api.post(`/public-sector/expected-cash-sources/${id}/${action}`);
      setMsg(action === "submit" ? "Expected source submitted for independent approval." : "Expected source approved.");
      await loadCashActuals();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function createSourceSubmission(e: React.FormEvent) {
    e.preventDefault();
    try {
      const priorSubmission = cashSourceSubmissions
        .filter((item: any) => item.expectedCashSourceId === sourceSubmissionDraft.expectedCashSourceId)
        .sort((a: any, b: any) => (b.submissionRevision ?? 1) - (a.submissionRevision ?? 1))[0];
      await api.post("/public-sector/cash-source-submissions", {
        ...sourceSubmissionDraft,
        recordCount: Number(sourceSubmissionDraft.recordCount),
        controlTotal: Number(sourceSubmissionDraft.controlTotal),
        openingBalance: Number(sourceSubmissionDraft.openingBalance),
        closingBalance: Number(sourceSubmissionDraft.closingBalance),
        revisionReason: priorSubmission ? sourceSubmissionDraft.revisionReason : null,
      });
      setMsg(priorSubmission
        ? "Replacement source submission created as a new revision. The previous reviewed record remains immutable; submit the new revision for independent review."
        : "Source control submission created. Submit it for independent review.");
      setSourceSubmissionDraft({ ...sourceSubmissionDraft, expectedCashSourceId: "", recordCount: 0, controlTotal: 0, evidenceReference: "", revisionReason: "" });
      await loadCashActuals();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function sourceSubmissionAction(id: string, action: "submit" | "review") {
    try {
      if (action === "submit") await api.post(`/public-sector/cash-source-submissions/${id}/submit`);
      else await api.post(`/public-sector/cash-source-submissions/${id}/review`, { accepted: true, reviewNote: "Source control totals and evidence reviewed." });
      setMsg(action === "submit" ? "Source control submission sent for review." : "Source control submission reviewed.");
      await loadCashActuals();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  const selectedSourceKind = expectedCashSources.find((x: any) =>
    x.id === cashSourceSubmissions.find((s: any) => s.id === recordLineDraft.submissionId)?.expectedCashSourceId
  )?.sourceKind;
  const sourceRecordsForReconciliation = selectedSourceKind === "BankAccount" ? cashBankTransactions
    : selectedSourceKind === "ReceivablesControl" ? cashArReceipts
    : selectedSourceKind === "PayablesControl" ? cashApPayments : [];

  async function loadReconciliationLines(submissionId: string) {
    if (!submissionId) { setReconciliationLines([]); return; }
    try {
      const response = await api.get(`/public-sector/cash-source-submissions/${submissionId}/reconciliation-lines`);
      setReconciliationLines(response.data);
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function addSourceReconciliationLine(e: React.FormEvent) {
    e.preventDefault();
    if (!recordLineDraft.submissionId) return setError("Select a reviewed source submission.");
    try {
      await api.post(`/public-sector/cash-source-submissions/${recordLineDraft.submissionId}/reconciliation-lines`, {
        sourceRecordId: recordLineDraft.sourceRecordId,
        sourceReference: recordLineDraft.sourceReference,
        budgetExecutionActualId: recordLineDraft.isExcluded ? null : recordLineDraft.budgetExecutionActualId,
        isExcluded: recordLineDraft.isExcluded,
        exclusionReason: recordLineDraft.isExcluded ? recordLineDraft.exclusionReason : null,
      });
      setMsg("Source transaction mapping recorded.");
      setRecordLineDraft({ ...recordLineDraft, sourceRecordId: "", sourceReference: "", budgetExecutionActualId: "", exclusionReason: "" });
      await loadReconciliationLines(recordLineDraft.submissionId);
      await loadCashActuals();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function sourceRecordReconciliationAction(id: string, action: "submit" | "review") {
    try {
      if (action === "submit") await api.post(`/public-sector/cash-source-submissions/${id}/record-reconciliation/submit`);
      else await api.post(`/public-sector/cash-source-submissions/${id}/record-reconciliation/review`, {
        accepted: true, reviewNote: "Transaction-level population reconciled to source evidence and certified actual allocations.",
      });
      setMsg(action === "submit" ? "Transaction-level reconciliation submitted for independent review." : "Transaction-level reconciliation independently reviewed.");
      await loadCashActuals();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function registerAttestationAction(action: "create" | "submit" | "review") {
    const version = approvedBudgetVersions[0];
    if (!version) return setError("An approved cash budget is required.");
    try {
      if (action === "create") {
        await api.post("/public-sector/expected-cash-sources/completeness-attestation", {
          budgetVersionId: version.id, expectedSourceCount: expectedCashSources.length,
          entityScope: version.entityScope, evidenceReference: registerAttestationEvidence.trim(),
        });
        setRegisterAttestationEvidence("");
      } else if (action === "submit") {
        await api.post(`/public-sector/expected-cash-sources/completeness-attestation/${registerAttestation.id}/submit`);
      } else {
        await api.post(`/public-sector/expected-cash-sources/completeness-attestation/${registerAttestation.id}/review`, {
          accepted: true, reviewNote: "Expected-source population completeness independently verified against the supporting inventory.",
        });
      }
      setMsg(action === "create" ? "Source-register completeness attestation created." : action === "submit" ? "Source-register completeness submitted for certification." : "Source-register completeness independently certified.");
      await loadCashActuals();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function createTender(e: React.FormEvent) {
    e.preventDefault();
    try {
      await api.post("/public-sector/tenders", {
        ...newTender,
        submissionDeadline: newTender.submissionDeadline,
        estimatedPrice: Number(newTender.estimatedPrice),
        estimateToUsdRate: Number(newTender.estimateToUsdRate),
        fxRateSourceReference: newTender.estimateCurrency.toUpperCase() === "USD" ? null : newTender.fxRateSourceReference,
        fxRateEffectiveDate: newTender.estimateCurrency.toUpperCase() === "USD" ? null : newTender.fxRateEffectiveDate || null,
      });
      setMsg("Tender notice created.");
      load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function createProcurementCalendarDraft(e: React.FormEvent) {
    e.preventDefault();
    setError(null);
    try {
      const holidays = JSON.parse(calendarDraft.holidaysJson);
      if (!Array.isArray(holidays)) throw new Error("Holiday dates must be a JSON array.");
      await api.post("/public-sector/procurement-calendars", {
        year: Number(calendarDraft.year), version: Number(calendarDraft.version),
        sourceReference: calendarDraft.sourceReference, sourceUrl: calendarDraft.sourceUrl,
        completenessAttested: calendarDraft.completenessAttested, holidays,
      });
      setMsg("Calendar draft created. A different authorised user must approve it.");
      load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function prepareTenderOpening(tender: any) {
    setError(null);
    try {
      const response = await api.get(`/public-sector/tenders/${tender.id}/opening-preparation`);
      const preparation = response.data;
      setOpeningTender(tender);
      setOpeningPreparation(preparation);
      setOpeningForm({
        openedAt: new Date(Date.now() + 2 * 60 * 60 * 1000).toISOString().slice(0, 16),
        openingLocation: preparation.openingLocation,
        biddingDocumentsOpeningClauseReference: preparation.biddingDocumentsOpeningClauseReference,
        openingMethod: "Physical", authorityProcedureReference: "", openingOfficerName: "",
        witnessesJson: "[]", attendeesJson: "[]",
        bidEntriesJson: JSON.stringify(preparation.bids.map((bid: any) => ({
          bidId: bid.bidId, readOutAmount: bid.priceAmount, currency: "",
          discountsOrAlternatives: null, bidSecurityProvided: false, bidSecurityForm: null,
          bidSecurityCurrency: null, bidSecurityAmount: null, copiesSubmitted: 0,
          essentialSupportingDocuments: [], otherParticulars: null, integrityEvidenceReference: null,
          bidderNameAndPriceReadAloud: false, sealedAndIntactConfirmed: false,
        })), null, 2),
        minutes: "", minutesEvidenceReference: "", publicOpeningConfirmed: false,
        noDisqualificationDecisionMade: false, minutesAvailableOnRequest: false,
      });
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function recordTenderOpening(e: React.FormEvent) {
    e.preventDefault();
    if (!openingTender) return;
    setError(null);
    try {
      const request = {
        openedAt: `${openingForm.openedAt}:00+02:00`,
        openingLocation: openingForm.openingLocation,
        biddingDocumentsOpeningClauseReference: openingForm.biddingDocumentsOpeningClauseReference,
        openingMethod: openingForm.openingMethod,
        authorityProcedureReference: openingForm.authorityProcedureReference || null,
        openingOfficerName: openingForm.openingOfficerName,
        witnesses: JSON.parse(openingForm.witnessesJson),
        attendees: JSON.parse(openingForm.attendeesJson),
        bidEntries: JSON.parse(openingForm.bidEntriesJson),
        minutes: openingForm.minutes,
        minutesEvidenceReference: openingForm.minutesEvidenceReference,
        publicOpeningConfirmed: openingForm.publicOpeningConfirmed,
        noDisqualificationDecisionMade: openingForm.noDisqualificationDecisionMade,
        minutesAvailableOnRequest: openingForm.minutesAvailableOnRequest,
      };
      await api.post(`/public-sector/tenders/${openingTender.id}/opening`, request);
      setMsg("Public bid-opening record saved. Starting evaluation.");
      try {
        await api.post(`/public-sector/tenders/${openingTender.id}/evaluation`);
        setMsg("Public opening recorded and tender moved to evaluation.");
      } catch (evaluationError) {
        setError("Opening record was saved, but evaluation did not start: " + extractErrorMessage(evaluationError));
      }
      setOpeningTender(null);
      setOpeningPreparation(null);
      load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function beginTenderEvaluation(tenderId: string) {
    setError(null);
    try {
      await api.post(`/public-sector/tenders/${tenderId}/evaluation`);
      setMsg("Tender moved to evaluation.");
      load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }



  const requiresZfrmClassification = budgetDraft.classificationBasis.toLowerCase().includes("zfrm") ||
    budgetDraft.classificationBasis.toLowerCase().includes("zimbabwe financial reporting manual");
  const selectableBudgetAccounts = budgetAccounts.filter((a: any) =>
    (a.type === "Income" || a.type === "Expense" ||
      (budgetDraft.accountingBasis === "Cash" &&
        ["Operating", "Investing", "Financing"].includes(a.cashFlowCategory))) &&
    (!requiresZfrmClassification || a.type === "Income" || a.type === "Expense")
  );
  const fmt = (n: number) => (n ?? 0).toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 });

  return (
    <AppShell>
      <h1 className="text-2xl font-bold mb-1">Public Sector & Government</h1>
      <p className="text-slate-500 mb-6">Vote/Program/Sub-Program fund hierarchy, commitment accounting, e-tendering, and asset verification.</p>
      {error && <div className="text-sm text-red-600 mb-4">{error}</div>}
      {msg && <div className="text-sm text-brand-700 bg-brand-50 border border-brand-200 rounded-lg px-3 py-2 mb-4">{msg}</div>}

      <div className="flex gap-2 mb-6">
        <button className={tab === "funds" ? "btn-primary" : "btn-secondary"} onClick={() => setTab("funds")}>Fund Centres & Budget</button>
        <button className={tab === "tenders" ? "btn-primary" : "btn-secondary"} onClick={() => setTab("tenders")}>E-Tendering</button>
        <button className={tab === "assets" ? "btn-primary" : "btn-secondary"} onClick={() => setTab("assets")}>Asset Verification</button>
        <button className={tab === "ipsas24" ? "btn-primary" : "btn-secondary"} onClick={() => { setTab("ipsas24"); loadBudgetComparison(); loadCashActuals(); }}>IPSAS 24 Budget Statement</button>
      </div>

      {tab === "funds" && (
        <div className="grid grid-cols-1 lg:grid-cols-3 gap-6">
          <div className="lg:col-span-2 card overflow-x-auto">
            <h2 className="font-semibold mb-3">Budget Utilization ({year})</h2>
            <table className="table-base">
              <thead><tr><th>Code</th><th>Name</th><th>Appropriation</th><th>Commitments</th><th>Actuals</th><th>Available</th><th>% Used</th></tr></thead>
              <tbody>
                {utilization.map((u: any) => (
                  <tr key={u.fundCentreId} className={u.overNinetyPercent ? "bg-red-50" : ""}>
                    <td className="font-mono">{u.code}</td><td>{u.name}</td>
                    <td className="text-right">{fmt(u.appropriation)}</td><td className="text-right">{fmt(u.commitments)}</td>
                    <td className="text-right">{fmt(u.actuals)}</td><td className="text-right">{fmt(u.available)}</td>
                    <td className={`text-right font-medium ${u.overNinetyPercent ? "text-red-600" : ""}`}>{u.percentUtilised}%</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          <form onSubmit={createFund} className="card space-y-3 h-fit">
            <h2 className="font-semibold">New Fund Centre</h2>
            <div><label className="label">Code</label><input className="input" required value={newFund.code} onChange={(e) => setNewFund({ ...newFund, code: e.target.value })} /></div>
            <div><label className="label">Name</label><input className="input" required value={newFund.name} onChange={(e) => setNewFund({ ...newFund, name: e.target.value })} /></div>
            <div>
              <label className="label">Level</label>
              <select className="input" value={newFund.level} onChange={(e) => setNewFund({ ...newFund, level: e.target.value })}>
                <option value="Vote">Vote</option><option value="Program">Program</option><option value="SubProgram">Sub-Program</option>
              </select>
            </div>
            <div><label className="label">Appropriation Amount</label><input className="input" type="number" value={newFund.appropriationAmount} onChange={(e) => setNewFund({ ...newFund, appropriationAmount: Number(e.target.value) })} /></div>
            <button className="btn-primary w-full">Create Fund Centre</button>
          </form>
        </div>
      )}

      {tab === "tenders" && (
        <div className="space-y-5">
          <section className="card space-y-3">
            <div className="flex items-center justify-between gap-3 flex-wrap">
              <div>
                <h2 className="font-semibold">Zimbabwe statutory holiday calendars</h2>
                <p className="text-xs text-slate-500">Calendars are versioned. One user creates a draft; a different authorised user must approve it before deadline calculations can use it.</p>
              </div>
              <button type="button" className="btn-secondary" onClick={async () => {
                setError(null);
                try {
                  await api.post("/public-sector/procurement-calendars/seed-2026");
                  setMsg("2026 calendar draft created. A different authorised user must approve it.");
                  load();
                } catch (err) { setError(extractErrorMessage(err)); }
              }}>Create 2026 calendar draft</button>
            </div>
            <div className="grid grid-cols-1 xl:grid-cols-2 gap-5">
              <div className="overflow-x-auto">
                <table className="table-base">
                  <thead><tr><th>Year</th><th>Version</th><th>Holidays</th><th>Source</th><th>Status</th><th></th></tr></thead>
                  <tbody>{procurementCalendars.map((calendar: any) => (
                    <tr key={`${calendar.year}-${calendar.version}`}>
                      <td>{calendar.year}</td><td>{calendar.version}</td><td>{calendar.holidays?.length ?? 0}</td>
                      <td>{calendar.sourceReference}</td><td>{calendar.status}</td>
                      <td>{calendar.status === "Draft" && <button type="button" className="btn-secondary" onClick={async () => {
                        setError(null);
                        try {
                          await api.post(`/public-sector/procurement-calendars/${calendar.year}/${calendar.version}/approve`);
                          setMsg("Calendar approved. Approval requires a different user from the creator.");
                          load();
                        } catch (err) { setError(extractErrorMessage(err)); }
                      }}>Approve</button>}</td>
                    </tr>
                  ))}</tbody>
                </table>
              </div>
              <form onSubmit={createProcurementCalendarDraft} className="space-y-2 border rounded-lg p-3">
                <h3 className="font-medium">Add a calendar year / version</h3>
                <div className="grid grid-cols-2 gap-2">
                  <div><label className="label">Year</label><input className="input" type="number" min="2020" max="2100" required value={calendarDraft.year} onChange={(e) => setCalendarDraft({ ...calendarDraft, year: Number(e.target.value) })} /></div>
                  <div><label className="label">Version</label><input className="input" type="number" min="1" required value={calendarDraft.version} onChange={(e) => setCalendarDraft({ ...calendarDraft, version: Number(e.target.value) })} /></div>
                </div>
                <div><label className="label">Gazette / statutory source reference</label><input className="input" required value={calendarDraft.sourceReference} onChange={(e) => setCalendarDraft({ ...calendarDraft, sourceReference: e.target.value })} /></div>
                <div><label className="label">Source URL (HTTPS)</label><input className="input" type="url" required value={calendarDraft.sourceUrl} onChange={(e) => setCalendarDraft({ ...calendarDraft, sourceUrl: e.target.value })} /></div>
                <div><label className="label">Holiday dates (JSON array)</label><textarea className="input min-h-28 font-mono text-xs" required value={calendarDraft.holidaysJson} onChange={(e) => setCalendarDraft({ ...calendarDraft, holidaysJson: e.target.value })} /></div>
                <label className="flex items-start gap-2 text-xs"><input type="checkbox" checked={calendarDraft.completenessAttested} onChange={(e) => setCalendarDraft({ ...calendarDraft, completenessAttested: e.target.checked })} required /> I attest that this contains the complete applicable national public-holiday list for this year.</label>
                <button className="btn-secondary w-full">Create calendar draft</button>
                <p className="text-xs text-slate-500">Each holiday JSON object must contain an ISO date, holiday name and sourceReference. Do not enter projected dates before they are officially declared.</p>
              </form>
            </div>
            <p className="text-xs text-slate-500">No calendar is automatically assumed for 2027 or later. Add the complete dates from the relevant Government Gazette and statutory instruments, with their source references, then obtain independent approval. If a deadline crosses into a year without an approved calendar, creation is blocked.</p>
          </section>
          <section className="card space-y-4">
            <div className="flex items-start justify-between gap-3 flex-wrap">
              <div>
                <h2 className="font-semibold">Procurement lifecycle register</h2>
                <p className="text-xs text-slate-500">Review immutable award, standstill, contract and publication events for an awarded tender. This panel reads the evidence register; it does not certify statutory compliance.</p>
              </div>
              <div className="flex items-center gap-2">
                <select
                  className="input min-w-64"
                  aria-label="Select awarded tender for lifecycle review"
                  value={selectedLifecycleTenderId}
                  onChange={(e) => {
                    const tenderId = e.target.value;
                    setSelectedLifecycleTenderId(tenderId);
                    setLifecycleEvents([]);
                    setStandstillStatus(null);
                    setPublicationStatus(null);
                    if (tenderId) void loadProcurementLifecycle(tenderId);
                  }}
                >
                  <option value="">Select an awarded tender</option>
                  {tenders.filter((t: any) => t.status === "Awarded").map((t: any) => (
                    <option key={t.id} value={t.id}>{t.tenderNo} — {t.title}</option>
                  ))}
                </select>
                <button type="button" className="btn-secondary" disabled={!selectedLifecycleTenderId || lifecycleLoading}
                  onClick={() => void loadProcurementLifecycle(selectedLifecycleTenderId)}>
                  {lifecycleLoading ? "Refreshing…" : "Refresh"}
                </button>
              </div>
            </div>
            {selectedLifecycleTenderId && (
              <>
                <div className="grid grid-cols-1 md:grid-cols-2 gap-3">
                  <div className="rounded-lg border p-3 space-y-1">
                    <h3 className="text-sm font-medium">Standstill assessment</h3>
                    {standstillStatus ? (
                      <>
                        <p className="text-sm">Minimum expiry: <strong>{standstillStatus.minimumExpiryDate ?? "—"}</strong></p>
                        <p className="text-sm">Effective expiry: <strong>{standstillStatus.effectiveExpiryDate ?? "—"}</strong></p>
                        <p className="text-sm">Status: <strong>{standstillStatus.isExpired ? "Expired" : "Active / unresolved"}</strong></p>
                        {(standstillStatus.blockers ?? []).length > 0 && <ul className="list-disc pl-5 text-xs text-amber-700">{standstillStatus.blockers.map((item: string, index: number) => <li key={index}>{item}</li>)}</ul>}
                      </>
                    ) : <p className="text-xs text-slate-500">No standstill assessment is available. The proposed-award notice may not yet have been recorded.</p>}
                  </div>
                  <div className="rounded-lg border p-3 space-y-1">
                    <h3 className="text-sm font-medium">Section 68 award publication</h3>
                    {publicationStatus ? (
                      <>
                        <p className="text-sm">Award date: <strong>{publicationStatus.awardDateZimbabwe ?? "—"}</strong></p>
                        <p className="text-sm">Publication due: <strong>{publicationStatus.publicationDueDate ?? "—"}</strong></p>
                        <p className="text-sm">Evidence: <strong>{publicationStatus.isComplete ? "Independently accepted" : publicationStatus.isLate ? "Recorded late" : publicationStatus.isOverdue ? "Overdue" : "Incomplete / awaiting review"}</strong></p>
                        {(publicationStatus.blockers ?? []).length > 0 && <ul className="list-disc pl-5 text-xs text-amber-700">{publicationStatus.blockers.map((item: string, index: number) => <li key={index}>{item}</li>)}</ul>}
                      </>
                    ) : <p className="text-xs text-slate-500">No award-publication assessment is available for this tender.</p>}
                  </div>
                </div>
                       <section className="rounded-lg border p-4 space-y-3">
                  <div>
                    <h3 className="font-semibold">Contract payment milestones</h3>
                    <p className="text-xs text-slate-500">Milestones are capped by the executed contract and linked approved PO. Review and AP certification are separate controlled actions. Certification does not release payment.</p>
                  </div>
                  <div className="overflow-x-auto">
                    <table className="table-base">
                      <thead><tr><th>Milestone</th><th>Due</th><th>Amount</th><th>Status</th><th>AP invoice</th></tr></thead>
                      <tbody>
                        {paymentMilestones.map((milestone: any) => (
                          <tr key={milestone.proposalEventId}>
                            <td><strong>{milestone.milestoneReference}</strong><div className="text-xs text-slate-500">{milestone.description}</div></td>
                            <td>{milestone.dueDate}</td>
                            <td>{milestone.amount?.toLocaleString?.() ?? milestone.amount} {milestone.currency}</td>
                            <td>{milestone.status}</td>
                            <td className="font-mono text-xs">{milestone.apInvoiceIds?.length ? milestone.apInvoiceIds.join(", ") : "—"}</td>
                          </tr>
                        ))}
                        {paymentMilestones.length === 0 && <tr><td colSpan={5} className="text-sm text-slate-500">No payment milestones recorded for this tender.</td></tr>}
                      </tbody>
                    </table>
                  </div>
                  <form onSubmit={submitPaymentMilestone} className="space-y-3 border-t pt-3">
                    <div className="grid grid-cols-1 md:grid-cols-2 gap-3">
                      <div>
                        <label className="label" htmlFor="payment-milestone-action">Milestone action</label>
                        <select id="payment-milestone-action" className="input" value={milestoneAction}
                          onChange={(e) => {
                            const next = e.target.value as "propose" | "review" | "certify";
                            setMilestoneAction(next);
                            setMilestoneRequestJson(JSON.stringify(next === "propose" ? {
                              contractBasisEventId: "",
                              acceptedLinkProposalEventId: "",
                              milestoneReference: "",
                              description: "",
                              amount: 0,
                              currency: user?.functionalCurrency ?? "",
                              dueDate: "",
                              idempotencyKey: "",
                            } : next === "review" ? {
                              proposalEventId: "",
                              accepted: true,
                              reviewReason: "",
                              reviewerAuthorityEvidenceReference: "",
                              idempotencyKey: "",
                            } : {
                              proposalEventId: "",
                              apInvoiceId: "",
                              certificationEvidenceReference: "",
                              idempotencyKey: "",
                            }, null, 2));
                          }}>
                          <option value="propose">Propose milestone</option>
                          <option value="review">Review milestone</option>
                          <option value="certify">Certify AP invoice</option>
                        </select>
                      </div>
                    </div>
                    <div>
                      <label className="label" htmlFor="payment-milestone-json">Milestone request fields (JSON)</label>
                      <textarea id="payment-milestone-json" className="input min-h-40 font-mono text-xs" rows={8}
                        spellCheck={false} value={milestoneRequestJson}
                        onChange={(e) => setMilestoneRequestJson(e.target.value)} />
                      <p className="text-xs text-slate-500">Use event IDs from the immutable history. The authenticated user is recorded as the actor; do not reuse a preparer as reviewer or certifier.</p>
                    </div>
                    <button type="submit" className="btn-primary" disabled={milestoneSubmitting || lifecycleLoading || !selectedLifecycleTenderId}>
                      {milestoneSubmitting ? "Submitting…" : "Submit milestone action"}
                    </button>
                  </form>
                </section>
                <form onSubmit={submitProcurementLifecycleAction} className="rounded-lg border p-4 space-y-3">
                  <div>
                    <h3 className="font-semibold">Record a procurement lifecycle action</h3>
                    <p className="text-xs text-slate-500">Uses the existing permission-protected API. The acting user comes from the authenticated session; it cannot be entered here. Maker-checker, sequence, standstill and challenge controls remain enforced server-side.</p>
                  </div>
                  <div className="grid grid-cols-1 md:grid-cols-2 gap-3">
                    <div>
                      <label className="label" htmlFor="procurement-lifecycle-action">Lifecycle action</label>
                      <select id="procurement-lifecycle-action" className="input" value={lifecycleAction}
                        onChange={(e) => {
                          const next = e.target.value as keyof typeof procurementLifecycleActions;
                          setLifecycleAction(next);
                          setLifecycleActionJson(JSON.stringify(procurementLifecycleActions[next].template, null, 2));
                          setSelectedLifecycleEventId("");
                        }}>
                        {Object.entries(procurementLifecycleActions).map(([key, action]) => <option key={key} value={key}>{action.label}</option>)}
                      </select>
                    </div>
                    {procurementLifecycleActions[lifecycleAction].eventIdField && (
                      <div>
                        <label className="label" htmlFor="procurement-lifecycle-event">Related lifecycle event</label>
                        <select id="procurement-lifecycle-event" className="input" required value={selectedLifecycleEventId} onChange={(e) => setSelectedLifecycleEventId(e.target.value)}>
                          <option value="">Select the source event</option>
                          {lifecycleEvents.filter((event: any) => event.eventType === getLifecycleActionSourceEventType(lifecycleAction))
                            .map((event: any) => <option key={event.id} value={event.id}>#{event.sequence} — {event.eventType} — {event.id}</option>)}
                        </select>
                      </div>
                    )}
                  </div>
                  <p className="text-xs text-slate-500">{procurementLifecycleActions[lifecycleAction].description}</p>
                  <div>
                    <label className="label" htmlFor="procurement-lifecycle-json">Request fields (JSON)</label>
                    <textarea id="procurement-lifecycle-json" className="input min-h-52 font-mono text-xs" rows={10} spellCheck={false}
                      value={lifecycleActionJson} onChange={(e) => setLifecycleActionJson(e.target.value)} />
                    <p className="text-xs text-slate-500">An idempotencyKey is generated automatically and retained in the request after submission. UUIDs must be valid; timestamps must be ISO-8601 UTC; document digests must be SHA-256. Check all values before submitting.</p>
                  </div>
                  <div className="flex flex-wrap gap-2">
                    <button type="submit" className="btn-primary" disabled={lifecycleSubmitting || lifecycleLoading || !selectedLifecycleTenderId}>
                      {lifecycleSubmitting ? "Submitting…" : "Submit lifecycle action"}
                    </button>
                    <button type="button" className="btn-secondary" disabled={lifecycleSubmitting}
                      onClick={() => setLifecycleActionJson(JSON.stringify(procurementLifecycleActions[lifecycleAction].template, null, 2))}>Reset example</button>
                  </div>
                </form>
                <div className="overflow-x-auto">
                  <h3 className="font-medium text-sm mb-2">Immutable event history ({lifecycleEvents.length})</h3>
                  <table className="table-base">
                    <thead><tr><th>Sequence</th><th>Event</th><th>Recorded (UTC)</th><th>Actor</th><th>Hash</th></tr></thead>
                    <tbody>
                      {lifecycleEvents.map((event: any) => (
                        <tr key={event.id}>
                          <td className="font-mono">{event.sequence}</td>
                          <td>{event.eventType}</td>
                          <td className="whitespace-nowrap">{event.eventAtUtc ? new Date(event.eventAtUtc).toLocaleString() : "—"}</td>
                          <td className="font-mono text-xs">{event.actorId}</td>
                          <td className="font-mono text-xs" title={event.eventHash}>{event.eventHash ? `${event.eventHash.slice(0, 12)}…` : "—"}</td>
                        </tr>
                      ))}
                      {lifecycleEvents.length === 0 && <tr><td colSpan={5} className="text-sm text-slate-500">No lifecycle events were returned.</td></tr>}
                    </tbody>
                  </table>
                </div>
                <p className="text-xs text-slate-500">Evidence references are recorded as submitted by authorised users. Manual references are not independent confirmation from PRAZ/e-GP, banks, notification providers or electronic-signature services. Statutory interpretation remains subject to written legal/PRAZ validation.</p>
              </>
            )}
          </section>
          <div className="grid grid-cols-1 lg:grid-cols-3 gap-6">
            <div className="lg:col-span-2 card overflow-x-auto">
              <table className="table-base">
                <thead><tr><th>Tender #</th><th>Title</th><th>Deadline</th><th>Status</th><th>Bids</th><th>Action</th></tr></thead>
                <tbody>{tenders.map((t: any) => (<tr key={t.id}><td className="font-mono">{t.tenderNo}</td><td>{t.title}</td><td>{new Date(t.submissionDeadline).toLocaleString()}</td><td>{t.status}</td><td>{t.bidCount ?? "Sealed"}</td><td className="space-x-2">
                  {t.status === "Open" && !t.openingRecorded && t.scheduledOpeningDateTime && new Date(t.scheduledOpeningDateTime) <= new Date() && <button type="button" className="btn-secondary" onClick={() => prepareTenderOpening(t)}>Record public opening</button>}
                  {t.status === "Open" && t.openingRecorded && <button type="button" className="btn-secondary" onClick={() => beginTenderEvaluation(t.id)}>Begin evaluation</button>}
                </td></tr>))}</tbody>
              </table>
            </div>
            <form onSubmit={createTender} className="card space-y-3 h-fit">
              <h2 className="font-semibold">New Competitive Tender Notice</h2>
              <div><label className="label">Title</label><input className="input" required value={newTender.title} onChange={(e) => setNewTender({ ...newTender, title: e.target.value })} /></div>
              <div><label className="label">Specifications</label><textarea className="input" value={newTender.specifications} onChange={(e) => setNewTender({ ...newTender, specifications: e.target.value })} /></div>
              <div><label className="label">Procurement scope</label><select className="input" value={newTender.procurementScope} onChange={(e) => setNewTender({ ...newTender, procurementScope: e.target.value })}><option value="NationalOnly">National bidders (20 working days)</option><option value="NationalAndInternational">National and international bidders (40 working days)</option></select></div>
              <div><label className="label">Gazette publication date</label><input className="input" type="date" required value={newTender.gazettePublicationDate} onChange={(e) => setNewTender({ ...newTender, gazettePublicationDate: e.target.value })} /></div>
              <div><label className="label">Proposed closing date and time (Zimbabwe time, UTC+02:00)</label><input className="input" type="datetime-local" required value={newTender.submissionDeadline} onChange={(e) => setNewTender({ ...newTender, submissionDeadline: e.target.value })} /></div>
              <div><label className="label">Public opening date and time (Zimbabwe time, UTC+02:00)</label><input className="input" type="datetime-local" required value={newTender.openingDateTime} onChange={(e) => setNewTender({ ...newTender, openingDateTime: e.target.value })} /></div>
              <div><label className="label">Public opening venue</label><input className="input" required value={newTender.openingLocation} onChange={(e) => setNewTender({ ...newTender, openingLocation: e.target.value })} /></div>
              <div><label className="label">Bidding-document opening clause reference</label><input className="input" required value={newTender.biddingDocumentsOpeningClauseReference} onChange={(e) => setNewTender({ ...newTender, biddingDocumentsOpeningClauseReference: e.target.value })} /></div>
              <div><label className="label">Procurement category</label><select className="input" required value={newTender.procurementCategory} onChange={(e) => setNewTender({ ...newTender, procurementCategory: e.target.value })}><option value="Goods">Goods</option><option value="ConstructionWorks">Construction works</option><option value="ConsultancyServices">Consultancy services</option><option value="NonConsultancyServices">Non-consultancy services</option></select></div>
              <div className="grid grid-cols-2 gap-2">
                <div><label className="label">Estimated total (net of taxes/duties)</label><input className="input" type="number" min="0.01" step="0.01" required value={newTender.estimatedPrice} onChange={(e) => setNewTender({ ...newTender, estimatedPrice: e.target.value })} /></div>
                <div><label className="label">Estimate currency</label><input className="input" maxLength={3} required value={newTender.estimateCurrency} onChange={(e) => setNewTender({ ...newTender, estimateCurrency: e.target.value.toUpperCase() })} /></div>
              </div>
              <div><label className="label">USD per one estimate-currency unit</label><input className="input" type="number" min="0.00000001" step="0.00000001" required value={newTender.estimateToUsdRate} onChange={(e) => setNewTender({ ...newTender, estimateToUsdRate: e.target.value })} /></div>
              {newTender.estimateCurrency.toUpperCase() !== "USD" && <div className="grid grid-cols-2 gap-2">
                <div><label className="label">FX source evidence reference</label><input className="input" required value={newTender.fxRateSourceReference} onChange={(e) => setNewTender({ ...newTender, fxRateSourceReference: e.target.value })} /></div>
                <div><label className="label">FX rate effective date</label><input className="input" type="date" required value={newTender.fxRateEffectiveDate} onChange={(e) => setNewTender({ ...newTender, fxRateEffectiveDate: e.target.value })} /></div>
              </div>}
              <div><label className="label">Estimate basis evidence reference</label><input className="input" required value={newTender.estimateBasisEvidenceReference} onChange={(e) => setNewTender({ ...newTender, estimateBasisEvidenceReference: e.target.value })} /></div>
              <label className="flex items-center gap-2 text-sm"><input type="checkbox" checked={newTender.estimateNetOfTaxesAndDuties} onChange={(e) => setNewTender({ ...newTender, estimateNetOfTaxesAndDuties: e.target.checked })} /> Estimate excludes taxes and duties</label>
              <label className="flex items-center gap-2 text-sm"><input type="checkbox" checked={newTender.estimateIncludesOptionsAndRenewals} onChange={(e) => setNewTender({ ...newTender, estimateIncludesOptionsAndRenewals: e.target.checked })} /> Estimate includes all options and renewals</label>
              <label className="flex items-center gap-2 text-sm"><input type="checkbox" checked={newTender.estimateIncludesAllLots} onChange={(e) => setNewTender({ ...newTender, estimateIncludesAllLots: e.target.checked })} /> Estimate includes all lots in this procurement</label>
              <label className="flex items-center gap-2 text-sm"><input type="checkbox" checked={newTender.estimateNoThresholdAvoidanceAttested} onChange={(e) => setNewTender({ ...newTender, estimateNoThresholdAvoidanceAttested: e.target.checked })} /> I attest that the estimate is not divided or understated to avoid a statutory threshold</label>
              <button className="btn-primary w-full">Publish Tender</button>
              <p className="text-xs text-slate-500">The server calculates the minimum closing date from the Gazette publication date and approved calendar versions. Weekends and gazetted public holidays are excluded; a missing future-year calendar blocks creation.</p>
            </form>
          </div>
                    {openingTender && openingPreparation && (
            <form onSubmit={recordTenderOpening} className="card space-y-3">
              <div className="flex items-center justify-between gap-3">
                <h2 className="font-semibold">Public bid opening — {openingTender.tenderNo}</h2>
                <button type="button" className="btn-secondary" onClick={() => { setOpeningTender(null); setOpeningPreparation(null); }}>Close</button>
              </div>
              <p className="text-xs text-slate-500">Bid contents are disclosed here only after the deadline and the scheduled public-opening time. Reconcile every timely bid. Late bids are excluded. Do not make rejection or disqualification decisions at the opening.</p>
              <div className="rounded-lg border p-3 text-sm space-y-1">
                <p><strong>Scheduled opening:</strong> {new Date(openingPreparation.scheduledOpeningDateTime).toLocaleString()}</p>
                <p><strong>Venue:</strong> {openingPreparation.openingLocation}</p>
                <p><strong>Bidding-document clause:</strong> {openingPreparation.biddingDocumentsOpeningClauseReference}</p>
                <p><strong>Timely bids to reconcile:</strong> {openingPreparation.bids.length}</p>
                <ul className="list-disc pl-5">{openingPreparation.bids.map((bid: any) => <li key={bid.bidId}>{bid.vendorName} — {bid.priceAmount}</li>)}</ul>
              </div>
              <div className="grid grid-cols-1 md:grid-cols-3 gap-3">
                <div><label className="label">Actual opening time (Zimbabwe time)</label><input className="input" type="datetime-local" required value={openingForm.openedAt} onChange={(e) => setOpeningForm({ ...openingForm, openedAt: e.target.value })} /></div>
                <div><label className="label">Opening method</label><select className="input" value={openingForm.openingMethod} onChange={(e) => setOpeningForm({ ...openingForm, openingMethod: e.target.value })}><option value="Physical">Physical public opening</option><option value="Electronic">Electronic opening (Authority procedure required)</option></select></div>
                <div><label className="label">Opening officer</label><input className="input" required value={openingForm.openingOfficerName} onChange={(e) => setOpeningForm({ ...openingForm, openingOfficerName: e.target.value })} /></div>
              </div>
              <div><label className="label">Authority procedure reference (required for electronic opening)</label><input className="input" required={openingForm.openingMethod === "Electronic"} value={openingForm.authorityProcedureReference} onChange={(e) => setOpeningForm({ ...openingForm, authorityProcedureReference: e.target.value })} /></div>
              <div className="grid grid-cols-1 md:grid-cols-2 gap-3">
                <div><label className="label">Witnesses (JSON array: fullName, appointmentEvidenceReference)</label><textarea className="input min-h-20 font-mono text-xs" required value={openingForm.witnessesJson} onChange={(e) => setOpeningForm({ ...openingForm, witnessesJson: e.target.value })} /></div>
                <div><label className="label">Bidder representatives present (JSON array: bidderName, representativeName, identityParticulars, attendanceRegisterSigned, signatureEvidenceReference)</label><textarea className="input min-h-20 font-mono text-xs" required value={openingForm.attendeesJson} onChange={(e) => setOpeningForm({ ...openingForm, attendeesJson: e.target.value })} /></div>
              </div>
              <div><label className="label">Bid opening register (JSON array — one entry per timely bid; set bidderNameAndPriceReadAloud; for Physical, confirm sealed/intact; for Electronic, provide integrityEvidenceReference)</label><textarea className="input min-h-56 font-mono text-xs" required value={openingForm.bidEntriesJson} onChange={(e) => setOpeningForm({ ...openingForm, bidEntriesJson: e.target.value })} /></div>
              <div><label className="label">Opening minutes</label><textarea className="input min-h-24" required value={openingForm.minutes} onChange={(e) => setOpeningForm({ ...openingForm, minutes: e.target.value })} /></div>
              <div><label className="label">Minutes evidence / retained record reference</label><input className="input" required value={openingForm.minutesEvidenceReference} onChange={(e) => setOpeningForm({ ...openingForm, minutesEvidenceReference: e.target.value })} /></div>
              <div className="grid grid-cols-1 md:grid-cols-3 gap-2 text-xs">
                <label className="flex items-start gap-2"><input type="checkbox" required checked={openingForm.publicOpeningConfirmed} onChange={(e) => setOpeningForm({ ...openingForm, publicOpeningConfirmed: e.target.checked })} /> Opening was conducted in public and bidders were invited.</label>
                <label className="flex items-start gap-2"><input type="checkbox" required checked={openingForm.noDisqualificationDecisionMade} onChange={(e) => setOpeningForm({ ...openingForm, noDisqualificationDecisionMade: e.target.checked })} /> No disqualification/rejection decision was made at opening.</label>
                <label className="flex items-start gap-2"><input type="checkbox" required checked={openingForm.minutesAvailableOnRequest} onChange={(e) => setOpeningForm({ ...openingForm, minutesAvailableOnRequest: e.target.checked })} /> Minutes will be made available to any bidder requesting them.</label>
              </div>
              <button className="btn-primary">Record opening and begin evaluation</button>
            </form>
          )}
        </div>
      )}

      {tab === "ipsas24" && (
        <section className="card space-y-4">
          <div className="flex items-center justify-between gap-3 flex-wrap">
            <div>
              <h2 className="font-semibold text-lg">Statement of Comparison of Budget and Actual Amounts</h2>
              <p className="text-xs text-slate-500">IPSAS 24 · {budgetComparison ? `Period ${new Date(budgetComparison.periodStart).toLocaleDateString()} to ${new Date(new Date(budgetComparison.periodEnd).getTime() - 86400000).toLocaleDateString()} · ${budgetComparison.currency}` : `Financial year ${year}`}</p>
            </div>
            <button className="btn-secondary" onClick={loadBudgetComparison} disabled={budgetComparisonLoading}>
              {budgetComparisonLoading ? "Loading…" : "Refresh statement"}
            </button>
            {budgetComparison && <button className="btn-secondary" onClick={exportBudgetComparison}
              disabled={!budgetComparison.comparableActualsAvailable || !budgetComparison.financialStatementReconciliation?.complete || !budgetComparison.varianceExplanationsComplete || !budgetComparison.originalToFinalExplanationsComplete || (budgetComparison.accountingBasis === "Cash" && !cashActualReconciliation?.reconciled)}
              title={!budgetComparison.comparableActualsAvailable ? "Comparable actuals are not available." : !budgetComparison.financialStatementReconciliation?.complete ? budgetComparison.financialStatementReconciliation?.message ?? "Complete the reconciliation to financial-statement actuals." : !budgetComparison.originalToFinalExplanationsComplete ? "Classify and explain changes from the original to final budget before export." : !budgetComparison.varianceExplanationsComplete ? "Approve all non-zero variance explanations before export." : budgetComparison.accountingBasis === "Cash" && !cashActualReconciliation?.reconciled ? "Complete the independently reviewed Statement of Cash Flows bridge before export." : "Export the reconciled IPSAS 24 comparison."}>Export CSV</button>}
          </div>
          {budgetComparisonLoading && <p className="text-sm text-slate-500">Loading approved budget versions and ledger actuals…</p>}
          <div className="rounded-lg border p-3 grid grid-cols-1 md:grid-cols-3 gap-3">
            <div><label className="label">Financial-statement period start</label><input className="input" type="date" value={statementPeriodStart} onChange={(e) => setStatementPeriodStart(e.target.value)} /></div>
            <div><label className="label">Financial-statement period end (exclusive)</label><input className="input" type="date" value={statementPeriodEnd} onChange={(e) => setStatementPeriodEnd(e.target.value)} /></div>
            <div className="flex items-end"><button type="button" className="btn-secondary w-full" onClick={loadBudgetComparison} disabled={budgetComparisonLoading}>Recalculate comparable subset</button></div>
            <p className="md:col-span-3 text-xs text-slate-500">The approved budget period is compared with this financial-statement period. The system calculates basis, timing, entity-scope and presentation differences from posted ledger and certified cash-actual evidence. The financial-statement entity remains the registered company; budget subsets are defined by approved Fund Centre and Cost Centre dimensions.</p>
          </div>
          <form onSubmit={createBudgetVersion} className="rounded-lg border p-4 space-y-3">
            <h3 className="font-semibold">Create an original or revised budget version</h3>
            <p className="text-xs text-slate-500">The draft is not included in the financial statement until an independent approver finalises its approval workflow.</p>
            <div className="grid grid-cols-1 md:grid-cols-3 gap-3">
              <div><label className="label">Version type</label><select className="input" value={budgetDraft.kind} onChange={(e) => setBudgetDraft({ ...budgetDraft, kind: e.target.value, amendmentNature: "" })}><option value="Original">Original</option><option value="Revised">Revised</option></select></div>
              <div><label className="label">Currency</label><input className="input" maxLength={3} required value={budgetDraft.currency} onChange={(e) => setBudgetDraft({ ...budgetDraft, currency: e.target.value.toUpperCase() })} /></div>
              <div><label className="label">Budget accounting basis</label><select className="input" value={budgetDraft.accountingBasis} onChange={(e) => setBudgetDraft({ ...budgetDraft, accountingBasis: e.target.value })}><option value="Accrual">Accrual</option><option value="Cash">Cash</option></select></div>
              <div><label className="label">Classification basis</label><input className="input" required value={budgetDraft.classificationBasis} onChange={(e) => setBudgetDraft({ ...budgetDraft, classificationBasis: e.target.value })} placeholder="ZFRM Appendix 5 / approved jurisdictional classification" /><p className="text-xs text-slate-500">When the basis contains “ZFRM”, each line must also carry a Treasury Appendix 5 category. The GL SubType remains separately validated against the account.</p></div>
              <div><label className="label">Entity scope</label><input className="input" required value={budgetDraft.entityScope} onChange={(e) => setBudgetDraft({ ...budgetDraft, entityScope: e.target.value })} placeholder="Reporting entity / MDA" /></div>
              <p className="md:col-span-3 text-xs text-slate-500">For automatic accrual-basis actuals, entity scope must match the registered company name and currency must match its functional currency. Otherwise actuals are withheld pending reconciliation.</p>
              <div><label className="label">Authority reference</label><input className="input" required value={budgetDraft.authorityReference} onChange={(e) => setBudgetDraft({ ...budgetDraft, authorityReference: e.target.value })} placeholder="Appropriation Act / authority" /></div>
              <div><label className="label">Period start</label><input className="input" type="date" required value={budgetDraft.periodStart.slice(0, 10)} onChange={(e) => setBudgetDraft({ ...budgetDraft, periodStart: `${e.target.value}T00:00:00.000Z` })} /></div>
              <div><label className="label">Period end (exclusive)</label><input className="input" type="date" required value={budgetDraft.periodEnd.slice(0, 10)} onChange={(e) => setBudgetDraft({ ...budgetDraft, periodEnd: `${e.target.value}T00:00:00.000Z` })} /></div>
              {budgetDraft.kind === "Revised" && <>
                <div><label className="label">Nature of authorised change</label><select className="input" required value={budgetDraft.amendmentNature} onChange={(e) => setBudgetDraft({ ...budgetDraft, amendmentNature: e.target.value })}><option value="">Select amendment nature</option><option value="ReallocationWithinBudget">Reallocation within the approved budget</option><option value="OtherAuthorisedFactors">Other authorised factors</option><option value="Mixed">Both reallocations and other authorised factors</option></select></div>
                <div className="md:col-span-3"><label className="label">Reason for revision</label><textarea className="input" required value={budgetDraft.amendmentReason} onChange={(e) => setBudgetDraft({ ...budgetDraft, amendmentReason: e.target.value })} /></div>
              </>}
            </div>
            <div className="space-y-2">
              <div className="flex items-center justify-between"><h4 className="font-medium text-sm">Budget lines</h4><button type="button" className="btn-secondary" onClick={() => setBudgetLines((current) => [...current, { fundCentreId: "", glAccountId: "", costCentreId: null, description: "", classificationCode: "", treasuryClassificationCode: "", noteReference: "", amount: 0 }])}>Add line</button></div>
              {budgetLines.map((line, index) => (
                <div key={index} className="grid grid-cols-1 md:grid-cols-9 gap-2 border-t pt-2">
                  <select className="input" required value={line.fundCentreId} onChange={(e) => updateBudgetLine(index, "fundCentreId", e.target.value)}><option value="">Fund centre</option>{fundCentres.map((f: any) => <option key={f.id} value={f.id}>{f.code} — {f.name}</option>)}</select>
                  <select className="input" required value={line.glAccountId} onChange={(e) => {
                    const account = selectableBudgetAccounts.find((a: any) => a.id === e.target.value);
                    updateBudgetLine(index, "glAccountId", e.target.value);
                    updateBudgetLine(index, "classificationCode", account?.subType ?? "");
                  }}><option value="">Select GL account</option>{selectableBudgetAccounts.map((a: any) => <option key={a.id} value={a.id}>{a.code} — {a.name} ({a.type})</option>)}</select>
                  <input className="input" required placeholder="Description" value={line.description} onChange={(e) => updateBudgetLine(index, "description", e.target.value)} />
                  <input className="input" readOnly placeholder="GL SubType (from account)" value={line.classificationCode} />
                  <input className="input" placeholder="ZFRM Appendix 5 category / Treasury code" required={requiresZfrmClassification} value={line.treasuryClassificationCode} onChange={(e) => updateBudgetLine(index, "treasuryClassificationCode", e.target.value)} />
                  <input className="input" placeholder="Notes reference (Appendix 5)" value={line.noteReference} onChange={(e) => updateBudgetLine(index, "noteReference", e.target.value)} />
                  <input className="input" type="number" min="0" step="0.01" required placeholder="Amount" value={line.amount} onChange={(e) => updateBudgetLine(index, "amount", Number(e.target.value))} />
                  <button type="button" className="btn-secondary" disabled={budgetLines.length === 1} onClick={() => setBudgetLines((current) => current.filter((_, i) => i !== index))}>Remove</button>
                </div>
              ))}
            </div>
            <div className="flex gap-2 flex-wrap">
              <button className="btn-primary" disabled={selectableBudgetAccounts.length === 0 || fundCentres.length === 0}>Save budget draft</button>
              {budgetDraftId && <button type="button" className="btn-secondary" onClick={submitBudgetVersion}>Submit draft for approval</button>}
            </div>
            {selectableBudgetAccounts.length === 0 && <p className="text-xs text-amber-700">Configure active income/expense accounts, or for cash budgets balance-sheet accounts classified to operating, investing or financing cash flows.</p>}
          </form>
          <div className="border rounded-lg p-4 space-y-3">
            <div>
              <h3 className="font-semibold">Cash-basis budget execution actuals</h3>
              <p className="text-xs text-slate-500">Supported sources: reconciled bank movements, AR receipts and independently authorised AP payments. AR/AP sources can be allocated across multiple tax-free invoices and invoice GL lines by selecting the same source against each matching budget line. Partial invoice settlements are supported when all invoice lines share one GL classification; partial settlement across multiple GL classifications, VAT, withholding-tax and cost-centre allocations remain blocked pending explicit line-level mapping. Capture every allocation so the amounts reconcile exactly to the receipt/payment before submitting any allocation for independent certification. Modified-cash commitments are not enabled.</p>
            </div>
            <form onSubmit={createCashActual} className="grid grid-cols-1 md:grid-cols-3 gap-3">
              <div>
                <label className="label">Approved cash budget</label>
                <select className="input" required value={cashActualDraft.budgetVersionId} onChange={(e) => {
                  const selected = approvedBudgetVersions.find((v: any) => v.id === e.target.value);
                  setCashActualDraft({ ...cashActualDraft, budgetVersionId: e.target.value, budgetVersionLineId: selected?.lines?.[0]?.id ?? "" });
                }}>
                  <option value="">Select approved cash budget</option>
                  {approvedBudgetVersions.map((v: any) => <option key={v.id} value={v.id}>{v.kind} v{v.versionNumber} · {v.currency} · {v.authorityReference}</option>)}
                </select>
              </div>
              <div>
                <label className="label">Budget line</label>
                <select className="input" required value={cashActualDraft.budgetVersionLineId} onChange={(e) => setCashActualDraft({ ...cashActualDraft, budgetVersionLineId: e.target.value })}>
                  <option value="">Select budget line</option>
                  {(approvedBudgetVersions.find((v: any) => v.id === cashActualDraft.budgetVersionId)?.lines ?? []).map((line: any) => <option key={line.id} value={line.id}>{line.description} · {line.classificationCode}</option>)}
                </select>
              </div>
              <div>
                <label className="label">Source record type</label>
                <select className="input" value={cashActualDraft.sourceKind} onChange={(e) => setCashActualDraft({
                  ...cashActualDraft, sourceKind: e.target.value, sourceRecordId: "",
                  eventKind: e.target.value === "ArReceipt" ? "CashReceipt" : "CashPayment",
                })}>
                  <option value="BankTransaction">Reconciled bank movement</option>
                  <option value="ArReceipt">AR receipt</option>
                  <option value="ApPayment">Authorised AP payment</option>
                </select>
              </div>
              <div>
                <label className="label">{cashActualDraft.sourceKind === "BankTransaction" ? "Reconciled bank transaction" : cashActualDraft.sourceKind === "ArReceipt" ? "Posted AR receipt" : "Independently authorised AP payment"}</label>
                <select className="input" required value={cashActualDraft.sourceRecordId} onChange={(e) => setCashActualDraft({ ...cashActualDraft, sourceRecordId: e.target.value })}>
                  <option value="">Select source record</option>
                  {cashActualDraft.sourceKind === "BankTransaction" && cashBankTransactions.map((t: any) => <option key={t.id} value={t.id}>{t.reference || t.id} · {new Date(t.transactionDate).toLocaleDateString()} · debit {fmt(t.debit)} / credit {fmt(t.credit)}</option>)}
                  {cashActualDraft.sourceKind === "ArReceipt" && cashArReceipts.map((r: any) => <option key={r.id} value={r.id}>{r.receiptNo} · {new Date(r.receiptDate).toLocaleDateString()} · {fmt(r.amount)} {r.currency}</option>)}
                  {cashActualDraft.sourceKind === "ApPayment" && cashApPayments.map((p: any) => <option key={p.id} value={p.id}>{p.paymentNo} · {new Date(p.paymentDate).toLocaleDateString()} · {fmt(p.amount)} {p.currency}</option>)}
                </select>
              </div>
              <div>
                <label className="label">Cash event</label>
                <select className="input" value={cashActualDraft.eventKind} onChange={(e) => setCashActualDraft({ ...cashActualDraft, eventKind: e.target.value })}>
                  <option value="CashPayment">Cash payment</option><option value="CashReceipt">Cash receipt</option>
                </select>
              </div>
              <div>
                <label className="label">Statement of Cash Flows section</label>
                <select className="input" value={cashActualDraft.cashFlowSection} onChange={(e) => setCashActualDraft({ ...cashActualDraft, cashFlowSection: e.target.value })}>
                  <option value="Operating">Operating</option><option value="Investing">Investing</option><option value="Financing">Financing</option>
                </select>
              </div>
              <div>
                <label className="label">Budget effective date</label>
                <input className="input" type="date" required value={cashActualDraft.effectiveDate} onChange={(e) => setCashActualDraft({ ...cashActualDraft, effectiveDate: e.target.value })} />
              </div>
              <div className="md:col-span-3"><button className="btn-primary" disabled={!approvedBudgetVersions.length || !(cashActualDraft.sourceKind === "BankTransaction" ? cashBankTransactions.length : cashActualDraft.sourceKind === "ArReceipt" ? cashArReceipts.length : cashApPayments.length)}>Capture cash actual</button></div>
            </form>

            <div className="border rounded-lg p-4 space-y-4">
              <div>
                <h4 className="font-semibold">Expected source register and transaction reconciliation</h4>
                <p className="text-xs text-slate-500">Register every bank account, receivables-control and payables-control population for this budget period. Each source must have reviewed period controls, record-by-record allocation or a reasoned exclusion, and independent register-completeness certification. Cashbook imports require a separate adapter and are not enabled here.</p>
              </div>
              <form onSubmit={createExpectedCashSource} className="grid grid-cols-1 md:grid-cols-4 gap-2">
                <select className="input" value={expectedSourceDraft.sourceKind} onChange={(e) => setExpectedSourceDraft({ ...expectedSourceDraft, sourceKind: e.target.value })}>
                  <option value="BankAccount">Bank account</option><option value="ReceivablesControl">Receivables control</option><option value="PayablesControl">Payables control</option>
                </select>
                <input className="input" required placeholder="Source code" value={expectedSourceDraft.sourceCode} onChange={(e) => setExpectedSourceDraft({ ...expectedSourceDraft, sourceCode: e.target.value })} />
                <input className="input" required placeholder="Source name" value={expectedSourceDraft.sourceName} onChange={(e) => setExpectedSourceDraft({ ...expectedSourceDraft, sourceName: e.target.value })} />
                <input className="input" required placeholder={expectedSourceDraft.sourceKind === "BankAccount" ? "Bank account ID" : "AR/AP control GL account ID"} value={expectedSourceDraft.sourceIdentifier} onChange={(e) => setExpectedSourceDraft({ ...expectedSourceDraft, sourceIdentifier: e.target.value })} />
                <button className="btn-secondary md:col-span-4" disabled={!approvedBudgetVersions.length}>Add expected source</button>
              </form>
              <div className="overflow-x-auto">
                <table className="table-base">
                  <thead><tr><th>Source</th><th>Type</th><th>Required</th><th>Status</th><th>Action</th></tr></thead>
                  <tbody>{expectedCashSources.map((source: any) => (
                    <tr key={source.id}>
                      <td>{source.sourceCode} — {source.sourceName}</td><td>{source.sourceKind}</td><td>{source.isRequired ? "Yes" : "No"}</td><td>{source.status}</td>
                      <td>{source.status === "Draft" ? <button type="button" className="btn-secondary" onClick={() => expectedSourceAction(source.id, "submit")}>Submit</button> : source.status === "PendingApproval" ? <button type="button" className="btn-secondary" onClick={() => expectedSourceAction(source.id, "approve")}>Approve</button> : "—"}</td>
                    </tr>
                  ))}</tbody>
                </table>
              </div>
              <form onSubmit={createSourceSubmission} className="grid grid-cols-1 md:grid-cols-4 gap-2 border-t pt-3">
                <select className="input md:col-span-2" required value={sourceSubmissionDraft.expectedCashSourceId} onChange={(e) => {
                  const version = approvedBudgetVersions[0];
                  setSourceSubmissionDraft({ ...sourceSubmissionDraft, expectedCashSourceId: e.target.value, currency: version?.currency ?? user?.functionalCurrency ?? "", revisionReason: "" });
                }}>
                  <option value="">Select approved expected source</option>
                  {expectedCashSources.filter((x: any) => x.status === "Approved").map((source: any) => <option key={source.id} value={source.id}>{source.sourceCode} — {source.sourceName}</option>)}
                </select>
                <input className="input" type="number" min="0" step="1" required placeholder="Record count" value={sourceSubmissionDraft.recordCount} onChange={(e) => setSourceSubmissionDraft({ ...sourceSubmissionDraft, recordCount: Number(e.target.value) })} />
                <input className="input" type="number" min="0" step="0.01" required placeholder="Control total" value={sourceSubmissionDraft.controlTotal} onChange={(e) => setSourceSubmissionDraft({ ...sourceSubmissionDraft, controlTotal: Number(e.target.value) })} />
                <input className="input" type="number" step="0.01" required placeholder="Opening balance" value={sourceSubmissionDraft.openingBalance} onChange={(e) => setSourceSubmissionDraft({ ...sourceSubmissionDraft, openingBalance: Number(e.target.value) })} />
                <input className="input" type="number" step="0.01" required placeholder="Closing balance" value={sourceSubmissionDraft.closingBalance} onChange={(e) => setSourceSubmissionDraft({ ...sourceSubmissionDraft, closingBalance: Number(e.target.value) })} />
                <input className="input" required maxLength={3} placeholder="Currency" value={sourceSubmissionDraft.currency} onChange={(e) => setSourceSubmissionDraft({ ...sourceSubmissionDraft, currency: e.target.value.toUpperCase() })} />
                <input className="input" required placeholder="Evidence reference" value={sourceSubmissionDraft.evidenceReference} onChange={(e) => setSourceSubmissionDraft({ ...sourceSubmissionDraft, evidenceReference: e.target.value })} />
                {(() => {
                  const prior = cashSourceSubmissions
                    .filter((item: any) => item.expectedCashSourceId === sourceSubmissionDraft.expectedCashSourceId)
                    .sort((a: any, b: any) => (b.submissionRevision ?? 1) - (a.submissionRevision ?? 1))[0];
                  const canRevise = !prior || prior.status === "Rejected" || prior.recordLevelStatus === "Rejected" ||
                    (prior.status === "Reviewed" && prior.recordLevelStatus !== "PendingReview");
                  return prior ? <>
                    <input className="input md:col-span-3" required placeholder="Reason for replacing the prior source submission"
                      value={sourceSubmissionDraft.revisionReason}
                      onChange={(e) => setSourceSubmissionDraft({ ...sourceSubmissionDraft, revisionReason: e.target.value })} />
                    <p className="md:col-span-4 text-xs text-slate-500">Latest submission: revision {prior.submissionRevision ?? 1} ({prior.status} / {prior.recordLevelStatus}). A replacement revision preserves the prior record and requires a reason plus new independent control and record-level review.</p>
                    <button className="btn-secondary md:col-span-4" disabled={!canRevise || !sourceSubmissionDraft.revisionReason.trim()}>Create replacement source revision</button>
                  </> : <button className="btn-secondary md:col-span-4" disabled={!sourceSubmissionDraft.expectedCashSourceId}>Create source control submission</button>;
                })()}
              </form>
              <div className="overflow-x-auto">
                <table className="table-base">
                  <thead><tr><th>Source</th><th>Records / total</th><th>Control review</th><th>Record reconciliation</th><th>Action</th></tr></thead>
                  <tbody>{cashSourceSubmissions.map((submission: any) => {
                    const source = expectedCashSources.find((x: any) => x.id === submission.expectedCashSourceId);
                    return <tr key={submission.id}>
                      <td>{source?.sourceCode ?? submission.expectedCashSourceId} · Rev {submission.submissionRevision ?? 1}</td>
                      <td>{submission.recordCount} / {submission.currency} {fmt(submission.controlTotal)}</td>
                      <td>{submission.status}</td><td>{submission.recordLevelStatus}</td>
                      <td className="flex gap-1 flex-wrap">
                        {submission.status === "Draft" && <button type="button" className="btn-secondary" onClick={() => sourceSubmissionAction(submission.id, "submit")}>Submit</button>}
                        {submission.status === "PendingReview" && <button type="button" className="btn-secondary" onClick={() => sourceSubmissionAction(submission.id, "review")}>Review</button>}
                        {submission.status === "Reviewed" && submission.recordLevelStatus === "NotStarted" && <button type="button" className="btn-secondary" onClick={() => { setRecordLineDraft({ ...recordLineDraft, submissionId: submission.id, sourceRecordId: "", sourceReference: "" }); loadReconciliationLines(submission.id); }}>Reconcile records</button>}
                        {submission.recordLevelStatus === "PendingReview" && <button type="button" className="btn-secondary" onClick={() => sourceRecordReconciliationAction(submission.id, "review")}>Review records</button>}
                        {submission.status === "Reviewed" && submission.recordLevelStatus === "NotStarted" && <button type="button" className="btn-secondary" onClick={() => sourceRecordReconciliationAction(submission.id, "submit")}>Submit records</button>}
                      </td>
                    </tr>;
                  })}</tbody>
                </table>
              </div>
              {recordLineDraft.submissionId && (
                <div className="border-t pt-3 space-y-3">
                  <h5 className="font-medium">Transaction mapping — {cashSourceSubmissions.find((x: any) => x.id === recordLineDraft.submissionId)?.status}</h5>
                  <form onSubmit={addSourceReconciliationLine} className="grid grid-cols-1 md:grid-cols-4 gap-2">
                    <select className="input md:col-span-2" required value={recordLineDraft.sourceRecordId} onChange={(e) => {
                      const source = sourceRecordsForReconciliation.find((x: any) => x.id === e.target.value);
                      const fallbackReference = source?.id ? String(source.id).replace(/-/g, "") : "";
                      const reference = source?.reference || source?.receiptNo || source?.paymentNo || fallbackReference;
                      setRecordLineDraft({ ...recordLineDraft, sourceRecordId: e.target.value, sourceReference: reference });
                    }}>
                      <option value="">Select source transaction</option>
                      {sourceRecordsForReconciliation.map((source: any) => <option key={source.id} value={source.id}>{source.reference || source.receiptNo || source.paymentNo || source.id} · {fmt(source.amount ?? source.debit ?? source.credit ?? 0)}</option>)}
                    </select>
                    <input className="input" required placeholder="Source reference" value={recordLineDraft.sourceReference} onChange={(e) => setRecordLineDraft({ ...recordLineDraft, sourceReference: e.target.value })} />
                    <label className="flex items-center gap-2 text-sm"><input type="checkbox" checked={recordLineDraft.isExcluded} onChange={(e) => setRecordLineDraft({ ...recordLineDraft, isExcluded: e.target.checked })} /> Exclude with reason</label>
                    {!recordLineDraft.isExcluded && <select className="input md:col-span-2" required value={recordLineDraft.budgetExecutionActualId} onChange={(e) => setRecordLineDraft({ ...recordLineDraft, budgetExecutionActualId: e.target.value })}>
                      <option value="">Select certified actual allocation</option>
                      {budgetExecutionActuals.filter((x: any) => x.status === "Certified" && x.sourceRecordId === recordLineDraft.sourceRecordId).map((actual: any) => <option key={actual.id} value={actual.id}>{actual.sourceReference} · {actual.currency} {fmt(actual.amount)} · {actual.cashFlowSection}</option>)}
                    </select>}
                    {recordLineDraft.isExcluded && <input className="input md:col-span-2" required placeholder="Reason for exclusion" value={recordLineDraft.exclusionReason} onChange={(e) => setRecordLineDraft({ ...recordLineDraft, exclusionReason: e.target.value })} />}
                    <button className="btn-secondary md:col-span-4" disabled={!recordLineDraft.sourceRecordId}>Add allocation / exclusion</button>
                  </form>
                  <div className="overflow-x-auto">
                    <table className="table-base"><thead><tr><th>Source record</th><th>Source amount</th><th>Actual allocation</th><th>Exclusion</th></tr></thead>
                      <tbody>{reconciliationLines.map((line: any) => <tr key={line.id}><td>{line.sourceReference}</td><td>{fmt(line.sourceAmount)}</td><td>{line.allocatedAmount ? fmt(line.allocatedAmount) : "—"}</td><td>{line.isExcluded ? line.exclusionReason : "—"}</td></tr>)}
                        {reconciliationLines.length === 0 && <tr><td colSpan={4} className="text-slate-500 text-center">No transaction mappings entered yet.</td></tr>}</tbody>
                    </table>
                  </div>
                </div>
              )}
              <div className="border-t pt-3 space-y-2">
                <h5 className="font-medium">Independent expected-source register completeness certification</h5>
                <p className="text-xs text-slate-500">The evidence reference must identify the signed management inventory or other authoritative population evidence used to establish that no bank account, receivables/payables control population or reporting source has been omitted.</p>
                {(!registerAttestation || registerAttestation.status === "Rejected") && <div className="flex gap-2 flex-wrap">
                  <input className="input flex-1" required placeholder="Signed source inventory evidence reference" value={registerAttestationEvidence} onChange={(e) => setRegisterAttestationEvidence(e.target.value)} />
                  <button type="button" className="btn-secondary" disabled={!expectedCashSources.length || !registerAttestationEvidence.trim()} onClick={() => registerAttestationAction("create")}>Create attestation</button>
                </div>}
                {registerAttestation && <div className="flex items-center gap-2 flex-wrap text-sm">
                  <span>Status: <strong>{registerAttestation.status}</strong></span>
                  <span>Sources declared: {registerAttestation.expectedSourceCount}</span>
                  <span>Evidence: {registerAttestation.evidenceReference}</span>
                  {registerAttestation.status === "Draft" && <button type="button" className="btn-secondary" onClick={() => registerAttestationAction("submit")}>Submit</button>}
                  {registerAttestation.status === "PendingCertification" && <button type="button" className="btn-secondary" onClick={() => registerAttestationAction("review")}>Certify</button>}
                </div>}
              </div>
            </div>
            <div className="border rounded-lg p-4 space-y-3 mb-4">
              <div>
                <h4 className="font-semibold">Period completeness — nil activity declaration</h4>
                <p className="text-xs text-slate-500">Use only when there were no bank transactions, AR receipts or AP payments in the approved budget period. ApexERP recounts all three source populations at creation, submission and certification. Any source activity blocks a nil return.</p>
              </div>
              <div className="grid grid-cols-1 md:grid-cols-3 gap-2">
                <div className="md:col-span-2">
                  <label className="label">Supporting nil-return evidence reference</label>
                  <input className="input" value={zeroActivityEvidence} onChange={(e) => setZeroActivityEvidence(e.target.value)} placeholder="Cashbook/bank confirmation reference" />
                </div>
                <div className="flex items-end">
                  <button className="btn-secondary w-full" type="button" disabled={!approvedBudgetVersions.length || !zeroActivityEvidence.trim()} onClick={createZeroActivityAttestation}>Create nil declaration</button>
                </div>
              </div>
              <div className="overflow-x-auto">
                <table className="table-base">
                  <thead><tr><th>Period</th><th>Observed bank / AR / AP</th><th>Evidence</th><th>Status</th><th>Action</th></tr></thead>
                  <tbody>
                    {cashPeriodAttestations.map((item: any) => (
                      <tr key={item.id}>
                        <td>{new Date(item.periodStart).toLocaleDateString()} – {new Date(item.periodEnd).toLocaleDateString()}</td>
                        <td>{item.observedBankTransactionCount} / {item.observedArReceiptCount} / {item.observedApPaymentCount}</td>
                        <td>{item.evidenceReference}</td>
                        <td>{item.status}</td>
                        <td>{item.status === "Draft"
                          ? <button className="btn-secondary" onClick={() => submitZeroActivityAttestation(item.id)}>Submit</button>
                          : item.status === "PendingCertification"
                            ? <button className="btn-secondary" onClick={() => certifyZeroActivityAttestation(item.id)}>Certify</button>
                            : "—"}</td>
                      </tr>
                    ))}
                    {cashPeriodAttestations.length === 0 && <tr><td colSpan={5} className="text-center text-slate-500">No period nil declarations recorded.</td></tr>}
                  </tbody>
                </table>
              </div>
            </div>
            <div className="overflow-x-auto">
              <table className="table-base">
                <thead><tr><th>Source reference</th><th>Event</th><th>Effective date</th><th>Cash-flow section</th><th className="text-right">Amount</th><th>Status</th><th>Action</th></tr></thead>
                <tbody>
                  {budgetExecutionActuals.map((actual: any) => (
                    <tr key={actual.id}>
                      <td className="font-mono">{actual.sourceReference}</td><td>{actual.eventKind}</td>
                      <td>{new Date(actual.effectiveDate).toLocaleDateString()}</td><td>{actual.cashFlowSection}</td>
                      <td className="text-right">{actual.currency} {fmt(actual.amount)}</td><td>{actual.status}</td>
                      <td>{actual.status === "Draft" ? <button className="btn-secondary" onClick={() => submitCashActual(actual.id)}>Submit</button> : actual.status === "PendingCertification" ? <button className="btn-secondary" onClick={() => certifyCashActual(actual.id)}>Certify</button> : "—"}</td>
                    </tr>
                  ))}
                  {budgetExecutionActuals.length === 0 && <tr><td colSpan={7} className="text-center text-slate-500">No cash actuals captured for this financial year.</td></tr>}
                </tbody>
              </table>
            </div>
            {cashActualReconciliation && (
              <div className="border-t pt-3 space-y-2">
                <div className="flex items-center justify-between gap-2 flex-wrap">
                  <h4 className="font-semibold">IPSAS 24 reconciliation to Statement of Cash Flows</h4>
                  <span className={cashActualReconciliation.reconciled ? "text-sm font-medium text-green-700" : "text-sm font-medium text-amber-700"}>
                    {cashActualReconciliation.reconciled ? "Reconciled" : "Not ready for issue"}
                  </span>
                </div>
                <p className="text-xs text-slate-500">
                  Source coverage: {cashActualReconciliation.sourceCoverageComplete ? "complete" : "incomplete"} ·
                  Expected-source register: {cashActualReconciliation.expectedSourceRegisterPresent ? (cashActualReconciliation.expectedSourceRegisterApproved ? "approved" : "not approved") : "missing"} ·
                  Record-level reconciliations reviewed: {cashActualReconciliation.requiredSourceRecordReconciliationsReviewed} / {cashActualReconciliation.requiredExpectedSources} required sources ·
                  Register completeness certification: {cashActualReconciliation.expectedSourceRegisterCompletenessCertified ? "certified" : "not certified"} ·
                  {cashActualReconciliation.noSourceBackedCashActuals ? "No source-backed cash actuals or zero-activity certification captured · " : ""}
                  Uncaptured/unreconciled bank movements: {cashActualReconciliation.uncapturedOrUnreconciledPostedBankMovements} ·
                  Draft/pending actuals: {cashActualReconciliation.pendingOrDraftActuals} ·
                  Invalidated source/journal links: {cashActualReconciliation.invalidCertifiedActuals}
                </p>
                <div className="overflow-x-auto">
                  <table className="table-base">
                    <thead><tr><th>Cash-flow section</th><th className="text-right">Budget-basis actual</th><th className="text-right">Statement of Cash Flows</th><th className="text-right">Required adjustment</th><th className="text-right">Approved adjustment</th><th className="text-right">Unreconciled</th></tr></thead>
                    <tbody>{cashActualReconciliation.sections.map((section: any) => (
                      <tr key={section.section}>
                        <td>{section.section}</td><td className="text-right">{fmt(section.budgetBasisActual)}</td>
                        <td className="text-right">{fmt(section.statementOfCashFlowsActual)}</td>
                        <td className="text-right">{fmt(section.requiredAdjustment)}</td>
                        <td className="text-right">{fmt(section.approvedAdjustment)}</td>
                        <td className="text-right">{fmt(section.unreconciledDifference)}</td>
                      </tr>
                    ))}</tbody>
                  </table>
                </div>
              </div>
            )}
          </div>
          {!budgetComparisonLoading && !budgetComparison && (
            <p className="text-sm text-slate-500">No comparison is available. An approved original budget version is required before the statement can be generated.</p>
          )}
          {budgetComparison && (
            <>
              <div className="grid grid-cols-1 md:grid-cols-3 gap-3 text-sm">
                <div><span className="text-slate-500">Currency</span><p className="font-medium">{budgetComparison.currency}</p></div>
                <div><span className="text-slate-500">Budget basis</span><p className="font-medium">{budgetComparison.accountingBasis}</p></div>
                <div><span className="text-slate-500">Classification basis</span><p className="font-medium">{budgetComparison.classificationBasis}</p></div>
                <div><span className="text-slate-500">Entity scope</span><p className="font-medium">{budgetComparison.entityScope}</p></div>
                <div><span className="text-slate-500">Original budget</span><p className="font-medium">{budgetComparison.originalBudgetVersionId}</p></div>
                <div><span className="text-slate-500">Final budget</span><p className="font-medium">{budgetComparison.finalBudgetAvailable ? budgetComparison.finalBudgetVersionId : "Not approved"}</p></div>
              </div>
              {!budgetComparison.comparableActualsAvailable && (
                <div className="rounded-lg border border-amber-300 bg-amber-50 p-3 text-sm text-amber-900">
                  {budgetComparison.comparabilityMessage}
                </div>
              )}
              <div className="overflow-x-auto">
                <table className="table-base min-w-[1100px]">
                  <thead><tr><th>Treasury classification</th><th>GL SubType</th><th>Notes</th><th>Fund centre / level</th><th>Cost centre</th><th>Account</th><th className="text-right">Original</th><th className="text-right">Final</th><th className="text-right">Actual (comparable)</th><th className="text-right">Variance</th><th>Comment Ref</th><th>Original-to-final explanation</th><th>Final-to-actual explanation</th></tr></thead>
                  <tbody>
                    {budgetComparison.lines.map((line: any, index: number) => (
                      <tr key={`${line.accountCode}-${line.fundCentreCode}-${line.costCentreCode}-${index}`}>
                        <td>{line.treasuryClassificationCode ?? "—"}</td><td>{line.classificationCode}</td><td>{line.noteReference ?? "—"}</td>
                        <td><span className="font-mono">{line.fundCentreCode}</span><br />{line.fundCentreName}<div className="text-xs text-slate-500">{line.fundCentreLevel}</div></td>
                        <td>{line.costCentreCode ? <><span className="font-mono">{line.costCentreCode}</span><br />{line.costCentreName}</> : "—"}</td>
                        <td><span className="font-mono">{line.accountCode}</span><br />{line.accountName}</td>
                        <td className="text-right">{fmt(line.originalBudget)}</td>
                        <td className="text-right">{line.finalBudget == null ? "—" : fmt(line.finalBudget)}</td>
                        <td className="text-right">{line.actualOnComparableBasis == null ? "—" : fmt(line.actualOnComparableBasis)}</td>
                        <td className="text-right">{line.variance == null ? "—" : fmt(line.variance)}</td>
                        <td>{budgetComparison.varianceExplanations?.find((x: any) => x.budgetVersionLineId === line.budgetVersionLineId && x.varianceAmount === line.variance && x.status === "Approved")?.commentReference ?? budgetComparison.varianceExplanations?.find((x: any) => x.budgetVersionLineId === line.budgetVersionLineId && x.varianceAmount === line.variance && x.status === "Approved")?.evidenceReference ?? "—"}</td>
                        <td>{line.originalToFinalExplanation ?? "—"}</td>
                        <td>{budgetComparison.varianceExplanations?.find((x: any) => x.budgetVersionLineId === line.budgetVersionLineId && x.varianceAmount === line.variance && x.status === "Approved")?.explanation ?? (line.variance ? "Explanation required" : "—")}</td>
                      </tr>
                    ))}
                    {(() => {
                      const lines = budgetComparison.lines;
                      const income = lines.filter((line: any) => line.accountType === "Income");
                      const expense = lines.filter((line: any) => line.accountType === "Expense");
                      if (!lines.length || income.length + expense.length !== lines.length) return null;
                      const sum = (items: any[], field: string) => items.reduce((total, line) => total + Number(line[field] ?? 0), 0);
                      const original = sum(income, "originalBudget") - sum(expense, "originalBudget");
                      const finalAvailable = budgetComparison.finalBudgetAvailable && lines.every((line: any) => line.finalBudget != null);
                      const finalAmount = finalAvailable ? sum(income, "finalBudget") - sum(expense, "finalBudget") : null;
                      const actualAvailable = budgetComparison.comparableActualsAvailable && lines.every((line: any) => line.actualOnComparableBasis != null);
                      const actual = actualAvailable ? sum(income, "actualOnComparableBasis") - sum(expense, "actualOnComparableBasis") : null;
                      const difference = finalAmount == null || actual == null ? null : finalAmount - actual;
                      return <tr className="font-semibold border-t-2">
                        <td colSpan={6}>TOTAL SURPLUS / (DEFICIT) FOR THE YEAR</td>
                        <td className="text-right">{fmt(original)}</td>
                        <td className="text-right">{finalAmount == null ? "—" : fmt(finalAmount)}</td>
                        <td className="text-right">{actual == null ? "—" : fmt(actual)}</td>
                        <td className="text-right">{difference == null ? "—" : fmt(difference)}</td>
                        <td colSpan={3}>—</td>
                      </tr>;
                    })()}
                    {budgetComparison.lines.length === 0 && <tr><td colSpan={13} className="text-center text-slate-500">No budget lines are available.</td></tr>}
                  </tbody>
                </table>
              </div>

              {budgetComparison.financialStatementReconciliation?.required && (
                <div className="border rounded-lg p-4 space-y-3">
                  <div className="flex items-center justify-between gap-2 flex-wrap">
                    <h3 className="font-semibold">Reconciliation to financial-statement actuals</h3>
                    <span className={budgetComparison.financialStatementReconciliation.complete ? "text-sm text-green-700" : "text-sm text-amber-700"}>
                      {budgetComparison.financialStatementReconciliation.complete ? "Independently approved reconciliation complete" : "Financial-statement reconciliation outstanding"}
                    </span>
                  </div>
                  <p className="text-sm text-slate-600">{budgetComparison.financialStatementReconciliation.message}</p>
                  <div className="overflow-x-auto">
                    <table className="table-base">
                      <thead><tr><th>Section</th><th className="text-right">Actual on comparable basis</th><th className="text-right">Approved reconciliation adjustment</th><th className="text-right">Actual in financial statements</th><th>Coverage</th></tr></thead>
                      <tbody>
                        <tr><td>Revenue</td>
                          <td className="text-right">{budgetComparison.financialStatementReconciliation.comparableRevenueActual == null ? "—" : fmt(budgetComparison.financialStatementReconciliation.comparableRevenueActual)}</td>
                          <td className="text-right">{fmt(budgetComparison.financialStatementReconciliation.revenueAdjustment)}</td>
                          <td className="text-right">{budgetComparison.financialStatementReconciliation.financialStatementRevenueActual == null ? "—" : fmt(budgetComparison.financialStatementReconciliation.financialStatementRevenueActual)}</td>
                          <td>{budgetComparison.financialStatementReconciliation.revenueCovered ? "Approved adjustment / nil-difference attestation" : "Missing"}</td>
                        </tr>
                        <tr><td>Expense</td>
                          <td className="text-right">{budgetComparison.financialStatementReconciliation.comparableExpenseActual == null ? "—" : fmt(budgetComparison.financialStatementReconciliation.comparableExpenseActual)}</td>
                          <td className="text-right">{fmt(budgetComparison.financialStatementReconciliation.expenseAdjustment)}</td>
                          <td className="text-right">{budgetComparison.financialStatementReconciliation.financialStatementExpenseActual == null ? "—" : fmt(budgetComparison.financialStatementReconciliation.financialStatementExpenseActual)}</td>
                          <td>{budgetComparison.financialStatementReconciliation.expenseCovered ? "Approved adjustment / nil-difference attestation" : "Missing"}</td>
                        </tr>
                      </tbody>
                    </table>
                  </div>
                </div>
              )}
              <div className="border rounded-lg p-4 space-y-3">
                <div className="flex items-center justify-between gap-2 flex-wrap">
                  <h3 className="font-semibold">System-calculated reconciliation candidates</h3>
                  <span className="text-xs text-slate-500">{budgetComparison.automaticReconciliationCandidates?.length ?? 0} candidates · period {new Date(budgetComparison.statementPeriodStart).toLocaleDateString()} to {new Date(new Date(budgetComparison.statementPeriodEnd).getTime() - 86400000).toLocaleDateString()}</span>
                </div>
                <p className="text-xs text-slate-500">Create each calculated adjustment or explicit nil-difference attestation, then submit it for independent approval. The source fingerprint is revalidated when the approver finalises it.</p>
                <div className="overflow-x-auto">
                  <table className="table-base">
                    <thead><tr><th>Difference type</th><th>Section</th><th className="text-right">Calculated adjustment</th><th>Calculation basis</th><th>Status / action</th></tr></thead>
                    <tbody>{budgetComparison.automaticReconciliationCandidates?.map((candidate: any) => {
                      const existing = budgetReconciliations.find((item: any) =>
                        item.budgetVersionId === budgetComparison.finalBudgetVersionId &&
                        item.type === candidate.type && item.statementSection === candidate.statementSection &&
                        item.sourceFingerprint === candidate.sourceFingerprint && item.status !== "Rejected");
                      return <tr key={`${candidate.type}-${candidate.statementSection}`}>
                        <td>{candidate.type}</td><td>{candidate.statementSection}</td>
                        <td className="text-right">{fmt(candidate.expectedAdjustment)}</td><td>{candidate.explanation}</td>
                        <td>{!existing
                          ? <button type="button" className="btn-secondary" disabled={!budgetComparison.comparableActualsAvailable}
                              onClick={() => createAutomaticBudgetReconciliation(candidate)}>Create calculated row</button>
                          : existing.status === "Draft"
                            ? <button type="button" className="btn-secondary" onClick={() => budgetReconciliationAction(existing.id, "submit")}>Submit</button>
                            : existing.status === "PendingApproval"
                              ? <button type="button" className="btn-secondary" onClick={() => budgetReconciliationAction(existing.id, "finalise")}>Finalise approved workflow</button>
                              : existing.status}</td>
                      </tr>;
                    })}
                    {!budgetComparison.automaticReconciliationCandidates?.length && <tr><td colSpan={5} className="text-center text-slate-500">No automatic reconciliation candidates are available until comparable source actuals are complete.</td></tr>}</tbody>
                  </table>
                </div>
              </div>
              <div className="border rounded-lg p-4 space-y-3">
                <div className="flex items-center justify-between gap-2 flex-wrap">
                  <h3 className="font-semibold">Final budget-to-actual variance explanations</h3>
                  <span className={budgetComparison.originalToFinalExplanationsComplete ? "text-sm text-green-700" : "text-sm text-amber-700"}>
                    {budgetComparison.originalToFinalExplanationsComplete ? "Original-to-final budget changes classified and explained" : "Original-to-final amendment classification outstanding"}
                  </span>
                  <span className={budgetComparison.varianceExplanationsComplete ? "text-sm text-green-700" : "text-sm text-amber-700"}>
                    {budgetComparison.varianceExplanationsComplete ? "All non-zero variances explained and approved" : "Independent explanations outstanding"}
                  </span>
                </div>
                <p className="text-xs text-slate-500">Until an approved entity-specific materiality threshold is configured, ApexERP applies a conservative rule: every non-zero comparable final-budget-to-actual variance requires an evidence-backed explanation and independent approval.</p>
                <form onSubmit={createVarianceExplanation} className="grid grid-cols-1 md:grid-cols-3 gap-2">
                  <select className="input" required value={varianceDraft.budgetVersionLineId} onChange={(e) => setVarianceDraft({ ...varianceDraft, budgetVersionLineId: e.target.value })}>
                    <option value="">Select unexplained variance</option>
                    {budgetComparison.lines.filter((line: any) => line.variance != null && Number(line.variance) !== 0 &&
                      !budgetComparison.varianceExplanations?.some((x: any) => x.budgetVersionLineId === line.budgetVersionLineId && x.varianceAmount === line.variance && x.status !== "Rejected")).map((line: any) => (
                      <option key={line.budgetVersionLineId} value={line.budgetVersionLineId}>{line.accountCode} · {line.fundCentreCode} · {fmt(line.variance)}</option>
                    ))}
                  </select>
                  <input className="input" required placeholder="Explanation of variance" value={varianceDraft.explanation} onChange={(e) => setVarianceDraft({ ...varianceDraft, explanation: e.target.value })} />
                  <input className="input" required placeholder="Supporting evidence reference" value={varianceDraft.evidenceReference} onChange={(e) => setVarianceDraft({ ...varianceDraft, evidenceReference: e.target.value })} />
                  <input className="input" required placeholder="Comment Ref (Appendix 5)" value={varianceDraft.commentReference} onChange={(e) => setVarianceDraft({ ...varianceDraft, commentReference: e.target.value })} />
                  <button className="btn-secondary md:col-span-3" disabled={!budgetComparison.comparableActualsAvailable || !varianceDraft.budgetVersionLineId}>Create variance explanation</button>
                </form>
                <div className="overflow-x-auto">
                  <table className="table-base"><thead><tr><th>Variance</th><th>Explanation</th><th>Comment Ref</th><th>Evidence</th><th>Status</th><th>Action</th></tr></thead>
                    <tbody>{budgetComparison.varianceExplanations?.map((item: any) => (
                      <tr key={item.id}>
                        <td>{fmt(item.varianceAmount)}</td><td>{item.explanation}</td><td>{item.commentReference || item.evidenceReference}</td><td>{item.evidenceReference}</td><td>{item.status}</td>
                        <td>{item.status === "Draft" ? <button type="button" className="btn-secondary" onClick={() => varianceExplanationAction(item.id, "submit")}>Submit</button> : item.status === "PendingReview" ? <div className="flex gap-1"><button type="button" className="btn-secondary" onClick={() => varianceExplanationAction(item.id, "review")}>Approve</button><button type="button" className="btn-secondary" onClick={() => varianceExplanationAction(item.id, "reject")}>Reject</button></div> : "—"}</td>
                      </tr>
                    ))}
                    {!budgetComparison.varianceExplanations?.length && <tr><td colSpan={6} className="text-center text-slate-500">No variance explanations recorded.</td></tr>}</tbody>
                  </table>
                </div>
              </div>
              <div className="border rounded-lg p-4 space-y-3">
                <h3 className="font-semibold">Reconciliation of budget and financial-statement actuals</h3>
                <p className="text-xs text-slate-500">Revenue and expense adjustments reconcile comparable budget actuals to accrual financial-statement actuals. Operating, investing and financing adjustments separately reconcile the Statement of Cash Flows. Every adjustment or no-difference attestation requires independent workflow approval.</p>
                <div className="space-y-3">
                  <p className="text-xs text-slate-500">Cash-flow bridge adjustments are calculated from certified cash-budget actuals and the Statement of Cash Flows. Amounts cannot be entered or altered manually. Each generated candidate stores a source fingerprint and must pass independent approval; approval is rejected if source data changes.</p>
                  <input className="input w-full" required placeholder="Supporting cash-flow workpaper / evidence reference"
                    value={budgetReconciliationDraft.supportingReference}
                    onChange={(e) => setBudgetReconciliationDraft({ ...budgetReconciliationDraft, supportingReference: e.target.value })} />
                  {!approvedBudgetVersions.length
                    ? <p className="text-sm text-amber-700">An approved cash-basis budget is required to generate the cash-flow bridge.</p>
                    : <div className="grid grid-cols-1 lg:grid-cols-3 gap-3">
                      {(cashActualReconciliation?.sections ?? []).map((section: any) => {
                        const hasActive = budgetReconciliations.some((item: any) =>
                          item.budgetVersionId === approvedBudgetVersions[0]?.id &&
                          item.statementSection === section.section && item.status !== "Rejected");
                        return <div key={section.section} className="border rounded-lg p-3 space-y-2">
                          <h4 className="font-semibold">{section.section} activities</h4>
                          <div className="text-xs space-y-1">
                            <div className="flex justify-between"><span>Budget-basis actual</span><strong>{fmt(section.budgetBasisActual)}</strong></div>
                            <div className="flex justify-between"><span>Statement of Cash Flows</span><strong>{fmt(section.statementOfCashFlowsActual)}</strong></div>
                            <div className="flex justify-between"><span>Calculated adjustment</span><strong>{fmt(section.requiredAdjustment)}</strong></div>
                            <div className="flex justify-between"><span>Approved adjustment</span><strong>{fmt(section.approvedAdjustment)}</strong></div>
                            <div className="flex justify-between"><span>Unreconciled</span><strong>{fmt(section.unreconciledDifference)}</strong></div>
                          </div>
                          <button type="button" className="btn-secondary w-full"
                            disabled={!cashActualReconciliation?.sourceCoverageComplete ||
                              !cashActualReconciliation?.cashFlowStatementReconciled ||
                              !budgetReconciliationDraft.supportingReference.trim() || hasActive}
                            onClick={() => createAutomaticCashFlowBudgetReconciliation(section.section)}>
                            {hasActive ? "Reconciliation already recorded" : "Generate calculated adjustment"}
                          </button>
                        </div>;
                      })}
                    </div>}
                </div>
                <div className="overflow-x-auto">
                  <table className="table-base">
                    <thead><tr><th>Type</th><th>Description</th><th>Section</th><th>No difference</th><th>Revenue</th><th>Expense</th><th>Operating</th><th>Investing</th><th>Financing</th><th>Status</th><th>Action</th></tr></thead>
                    <tbody>{budgetReconciliations.map((item: any) => (
                      <tr key={item.id}>
                        <td>{item.type}</td><td>{item.description}</td><td>{item.statementSection}</td>
                        <td>{item.isNoDifferenceAttestation ? "Yes" : "—"}</td>
                        <td>{fmt(item.revenueAmount)}</td><td>{fmt(item.expenseAmount)}</td>
                        <td>{fmt(item.operatingAmount)}</td><td>{fmt(item.investingAmount)}</td>
                        <td>{fmt(item.financingAmount)}</td><td>{item.status}</td>
                        <td>{item.status === "Draft"
                          ? <button type="button" className="btn-secondary" onClick={() => budgetReconciliationAction(item.id, "submit")}>Submit</button>
                          : item.status === "PendingApproval"
                            ? <button type="button" className="btn-secondary" onClick={() => budgetReconciliationAction(item.id, "finalise")}>Finalise approved workflow</button>
                            : "—"}</td>
                      </tr>
                    ))}
                    {!budgetReconciliations.length && <tr><td colSpan={11} className="text-center text-slate-500">No reconciliation adjustments recorded.</td></tr>}</tbody>
                  </table>
                </div>
                <p className="text-xs text-slate-500">For pending rows, complete the independent approval in the Approvals workspace first, then finalise it here. Draft and pending rows are not included in the published comparison.</p>
              </div>
              <div className="border rounded-lg p-4 space-y-3">
                <div className="flex items-center justify-between gap-2 flex-wrap">
                  <h3 className="font-semibold">Controlled statement issue</h3>
                  <span className="text-xs text-slate-500">Draft → independent review → independent approval → issue</span>
                </div>
                <p className="text-xs text-slate-500">The issue snapshot is re-calculated and hash-checked at review, approval and publication. The template reference is recorded as user-supplied and is not independently verified as an official Treasury form by ApexERP.</p>
                <form onSubmit={createBudgetStatementIssue} className="grid grid-cols-1 md:grid-cols-3 gap-2">
                  <input className="input" required placeholder="Template authority / source reference"
                    value={statementIssueDraft.templateAuthorityReference}
                    onChange={(e) => setStatementIssueDraft({ ...statementIssueDraft, templateAuthorityReference: e.target.value })} />
                  <input className="input" required placeholder="Template version / effective year"
                    value={statementIssueDraft.templateVersion}
                    onChange={(e) => setStatementIssueDraft({ ...statementIssueDraft, templateVersion: e.target.value })} />
                  <input className="input" placeholder="Issue reference (optional)"
                    value={statementIssueDraft.issueReference}
                    onChange={(e) => setStatementIssueDraft({ ...statementIssueDraft, issueReference: e.target.value })} />
                  <button className="btn-secondary md:col-span-3"
                    disabled={!budgetComparison.comparableActualsAvailable ||
                      !budgetComparison.financialStatementReconciliation?.complete ||
                      !budgetComparison.varianceExplanationsComplete ||
                      !budgetComparison.originalToFinalExplanationsComplete ||
                      (budgetComparison.accountingBasis === "Cash" && !cashActualReconciliation?.reconciled) ||
                      !statementIssueDraft.templateAuthorityReference.trim() || !statementIssueDraft.templateVersion.trim()}
                    title={!budgetComparison.comparableActualsAvailable ? "Comparable actuals are incomplete." :
                      !budgetComparison.financialStatementReconciliation?.complete ? "Approve every calculated reconciliation candidate." :
                      !budgetComparison.varianceExplanationsComplete ? "Approve all material variance explanations." :
                      !budgetComparison.originalToFinalExplanationsComplete ? "Explain original-to-final budget amendments." :
                      budgetComparison.accountingBasis === "Cash" && !cashActualReconciliation?.reconciled ? "Complete the cash-flow bridge." :
                      "Prepare an immutable, source-fingerprinted issue snapshot."}>Prepare statement issue</button>
                </form>
                <div className="grid grid-cols-1 md:grid-cols-2 gap-2">
                  <input className="input" placeholder="Stage evidence reference (template verification / approval / publication)"
                    value={statementIssueDecisionDraft.evidenceReference}
                    onChange={(e) => setStatementIssueDecisionDraft({ ...statementIssueDecisionDraft, evidenceReference: e.target.value })} />
                  <input className="input" placeholder="Independent decision note"
                    value={statementIssueDecisionDraft.note}
                    onChange={(e) => setStatementIssueDecisionDraft({ ...statementIssueDecisionDraft, note: e.target.value })} />
                </div>
                <div className="overflow-x-auto">
                  <table className="table-base">
                    <thead><tr><th>Issue reference</th><th>Financial year</th><th>Template reference</th><th>Prepared</th><th>Status</th><th>Decision evidence</th><th>Action</th></tr></thead>
                    <tbody>{budgetStatementIssues.filter((item: any) => item.financialYear === year).map((item: any) => (
                      <tr key={item.id}>
                        <td>{item.issueReference}</td><td>{item.financialYear}</td>
                        <td>{item.templateAuthorityReference} · {item.templateVersion}<div className="text-xs text-amber-700">{item.templateReferenceStatus}</div></td>
                        <td>{new Date(item.preparedAt).toLocaleString()}</td><td>{item.status}</td>
                        <td className="text-xs">
                          {item.templateVerificationReference && <div>Template: {item.templateVerificationReference}</div>}
                          {item.approvalReference && <div>Approval: {item.approvalReference}</div>}
                          {item.publicationReference && <div>Publication: {item.publicationReference}</div>}
                        </td>
                        <td>{item.status === "Draft"
                          ? <button type="button" className="btn-secondary" disabled={!statementIssueDecisionDraft.evidenceReference.trim() || !statementIssueDecisionDraft.note.trim()} onClick={() => budgetStatementIssueAction(item.id, "review")}>Review</button>
                          : item.status === "Reviewed"
                            ? <button type="button" className="btn-secondary" disabled={!statementIssueDecisionDraft.evidenceReference.trim() || !statementIssueDecisionDraft.note.trim()} onClick={() => budgetStatementIssueAction(item.id, "approve")}>Approve</button>
                            : item.status === "Approved"
                              ? <button type="button" className="btn-secondary" disabled={!statementIssueDecisionDraft.evidenceReference.trim() || !statementIssueDecisionDraft.note.trim()} onClick={() => budgetStatementIssueAction(item.id, "publish")}>Issue</button>
                              : item.status}</td>
                      </tr>
                    ))}
                    {!budgetStatementIssues.some((item: any) => item.financialYear === year) && <tr><td colSpan={7} className="text-center text-slate-500">No statement issue records for this financial year.</td></tr>}</tbody>
                  </table>
                </div>
              </div>
              {budgetComparison.reconciliations?.length > 0 && (
                <div>
                  <h3 className="font-semibold mb-2">Approved reconciliation adjustments included in comparison</h3>
                  <table className="table-base">
                    <thead><tr><th>Difference type</th><th>Description</th><th>Statement section</th><th className="text-right">Revenue</th><th className="text-right">Expense</th><th className="text-right">Operating</th><th className="text-right">Investing</th><th className="text-right">Financing</th></tr></thead>
                    <tbody>{budgetComparison.reconciliations.map((item: any) => (
                      <tr key={item.id}><td>{item.type}</td><td>{item.description}</td><td>{item.statementSection}</td><td className="text-right">{fmt(item.revenueAmount)}</td><td className="text-right">{fmt(item.expenseAmount)}</td><td className="text-right">{fmt(item.operatingAmount)}</td><td className="text-right">{fmt(item.investingAmount)}</td><td className="text-right">{fmt(item.financingAmount)}</td></tr>
                    ))}</tbody>
                  </table>
                </div>
              )}
            </>
          )}
        </section>
      )}

      {tab === "assets" && (
        <div className="card overflow-x-auto">
          <h2 className="font-semibold mb-3">Verification Batches</h2>
          <table className="table-base">
            <thead><tr><th>Batch #</th><th>Date</th><th>Location</th><th>Complete</th><th>Scans</th></tr></thead>
            <tbody>{batches.map((b: any) => (<tr key={b.id}><td className="font-mono">{b.batchNo}</td><td>{new Date(b.verificationDate).toLocaleDateString()}</td><td>{b.location}</td><td>{b.isComplete ? "Yes" : "No"}</td><td>{b.scans?.length ?? 0}</td></tr>))}</tbody>
          </table>
          <p className="text-xs text-slate-400 mt-3">Barcode/RFID hardware scanning itself isn't integrated in this build — start a batch and submit each scanned tag value via the API to record Found/Missing/Condition-Changed results.</p>
        </div>
      )}
    </AppShell>
  );
}
