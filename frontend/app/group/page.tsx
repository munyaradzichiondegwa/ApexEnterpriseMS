"use client";

import { useEffect, useState } from "react";
import AppShell from "@/components/AppShell";
import { api, extractErrorMessage } from "@/lib/api";
import { useAuth } from "@/lib/auth";

const dateInput = (date: Date) => date.toISOString().slice(0, 10);
const todayUtc = new Date();
const defaultPeriodStart = dateInput(new Date(Date.UTC(todayUtc.getUTCFullYear(), todayUtc.getUTCMonth(), 1)));
const defaultPeriodEnd = dateInput(new Date(Date.UTC(todayUtc.getUTCFullYear(), todayUtc.getUTCMonth() + 1, 0)));
const defaultComparativeEnd = dateInput(new Date(Date.UTC(todayUtc.getUTCFullYear() - 1, todayUtc.getUTCMonth() + 1, 0)));

export default function GroupPage() {
  const [tab, setTab] = useState<"structure" | "intercompany" | "consolidated" | "accounting-policies">("structure");
  const { user, can } = useAuth();
  const [companies, setCompanies] = useState<any[]>([]);
  const [reconciliation, setReconciliation] = useState<any[]>([]);
  const [consolidated, setConsolidated] = useState<any>(null);
  const [comparativeConsolidated, setComparativeConsolidated] = useState<any>(null);
  const [consolidatedIncome, setConsolidatedIncome] = useState<any>(null);
  const [groupCashFlow, setGroupCashFlow] = useState<any>(null);
  const [groupStatementPack, setGroupStatementPack] = useState<any>(null);
  const [groupStatementPackHash, setGroupStatementPackHash] = useState<string | null>(null);
  const [groupSnapshots, setGroupSnapshots] = useState<any[]>([]);
  const [sealedGroupSnapshotHash, setSealedGroupSnapshotHash] = useState<string | null>(null);
  const [groupIssuance, setGroupIssuance] = useState<any>(null);
  const [groupIssuanceNote, setGroupIssuanceNote] = useState("");
  const [groupPolicyConsistency, setGroupPolicyConsistency] = useState<any>(null);
  const [policyFramework, setPolicyFramework] = useState("IFRS");
  const [policyJurisdiction, setPolicyJurisdiction] = useState("");
  const [policyAsOf, setPolicyAsOf] = useState(defaultPeriodEnd);
  const [comparativeConsolidatedIncome, setComparativeConsolidatedIncome] = useState<any>(null);
  const [incomeFrom, setIncomeFrom] = useState(defaultPeriodStart);
  const [incomeTo, setIncomeTo] = useState(defaultPeriodEnd);
  const [comparativeIncomeFrom, setComparativeIncomeFrom] = useState(dateInput(new Date(Date.UTC(todayUtc.getUTCFullYear() - 1, todayUtc.getUTCMonth(), 1))));
  const [comparativeIncomeTo, setComparativeIncomeTo] = useState(defaultComparativeEnd);
  const [currentAsOf, setCurrentAsOf] = useState(defaultPeriodEnd);
  const [comparativeAsOf, setComparativeAsOf] = useState(defaultComparativeEnd);
  const [error, setError] = useState<string | null>(null);
  const [msg, setMsg] = useState<string | null>(null);
  const [structureForm, setStructureForm] = useState({ companyId: "", parentCompanyId: "", ownershipPercentage: 100 });
  const [ruleForm, setRuleForm] = useState({ toCompanyId: "", autoMirror: true, defaultSenderArAccountId: "", defaultReceiverApAccountId: "" });

  function load() {
    api.get("/group/companies").then((r) => setCompanies(r.data)).catch((e) => setError(extractErrorMessage(e)));
  }
  useEffect(load, []);

  useEffect(() => {
    if (user && !structureForm.companyId) setStructureForm((f) => ({ ...f, companyId: user.companyId }));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [user]);

  async function updateStructure(e: React.FormEvent) {
    e.preventDefault();
    try {
      await api.put(`/group/companies/${structureForm.companyId}/structure`, {
        parentCompanyId: structureForm.parentCompanyId || null,
        ownershipPercentage: structureForm.ownershipPercentage,
      });
      setMsg("Group structure updated.");
      load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function createRule(e: React.FormEvent) {
    e.preventDefault();
    try {
      await api.post("/group/intercompany-rules", ruleForm);
      setMsg("Inter-company rule created.");
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function loadReconciliation() {
    try { setReconciliation((await api.get("/group/intercompany/reconciliation")).data); } catch (err) { setError(extractErrorMessage(err)); }
  }
  async function loadGroupPolicyConsistency() {
    try {
      setError(null);
      let jurisdiction = policyJurisdiction.trim().toUpperCase();
      let framework = policyFramework;
      if (!jurisdiction) {
        const context = await api.get("/reports/context?asOf=" + policyAsOf);
        jurisdiction = String(context.data.jurisdictionCode ?? "").toUpperCase();
        framework = String(context.data.reportingFramework ?? framework);
        if (jurisdiction) setPolicyJurisdiction(jurisdiction);
        if (framework && framework !== "Not configured") setPolicyFramework(framework);
      }
      if (!/^[A-Z]{2}$/.test(jurisdiction)) {
        setError("Configure or enter the group's two-letter jurisdiction code before comparing accounting policies.");
        return;
      }
      const query = new URLSearchParams({ jurisdictionCode: jurisdiction, frameworkCode: framework, asOfDate: policyAsOf });
      setGroupPolicyConsistency((await api.get("/reports/group/accounting-policy-consistency?" + query.toString())).data);
    } catch (err) { setError(extractErrorMessage(err)); }
  }


  async function loadConsolidated(companyId: string) {
    try {
      setComparativeConsolidated(null);
      setConsolidated((await api.get(`/group/consolidated-statements?asOf=${currentAsOf}`)).data);
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function loadComparativeConsolidated() {
    if (!currentAsOf || !comparativeAsOf || currentAsOf <= comparativeAsOf) {
      setError("Select a later current reporting date and an earlier comparative reporting date.");
      return;
    }
    try {
      setError(null);
      setComparativeConsolidated((await api.get(
        `/group/consolidated-statements/comparative?currentAsOf=${currentAsOf}&comparativeAsOf=${comparativeAsOf}`
      )).data);
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function loadConsolidatedIncome() {
    if (!incomeFrom || !incomeTo || incomeFrom > incomeTo) {
      setError("Select a valid consolidated income-statement period.");
      return;
    }
    try {
      setError(null);
      setConsolidatedIncome((await api.get(
        `/group/consolidated-income-statement?from=${incomeFrom}&to=${incomeTo}`
      )).data);
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function loadGroupCashFlow() {
    if (!incomeFrom || !incomeTo || incomeFrom > incomeTo) {
      setError("Select a valid group cash-flow period.");
      return;
    }
    try {
      setError(null);
      setGroupCashFlow((await api.get(
        `/group/consolidated-cash-flow-statement?from=${incomeFrom}&to=${incomeTo}`
      )).data);
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function resolveGroupPolicyQuery(): Promise<string> {
    let jurisdiction = policyJurisdiction.trim().toUpperCase();
    let framework = policyFramework;
    if (!jurisdiction) {
      const context = await api.get("/reports/context?asOf=" + (incomeTo || policyAsOf));
      jurisdiction = String(context.data.jurisdictionCode ?? "").toUpperCase();
      const configuredFramework = String(context.data.reportingFramework ?? "");
      if (configuredFramework && configuredFramework !== "Not configured") framework = configuredFramework;
      if (jurisdiction) setPolicyJurisdiction(jurisdiction);
      if (framework) setPolicyFramework(framework);
    }
    if (!/^[A-Z]{2}$/.test(jurisdiction) || !framework || framework === "Not configured") return "";
    const query = new URLSearchParams({ jurisdictionCode: jurisdiction, frameworkCode: framework });
    return "&" + query.toString();
  }

  async function loadGroupStatementPack() {
    if (!incomeFrom || !incomeTo || incomeFrom > incomeTo) {
      setError("Select a valid group statement-pack period.");
      return;
    }
    try {
      setError(null);
      const policyQuery = await resolveGroupPolicyQuery();
      const response = await api.get(
        `/group/financial-statement-pack?from=${incomeFrom}&to=${incomeTo}${policyQuery}`
      );
      setGroupStatementPack(response.data.report);
      setGroupStatementPackHash(response.data.reportHash);
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function loadGroupSnapshots() {
    try {
      setError(null);
      setGroupSnapshots((await api.get("/group/financial-statement-pack/snapshots")).data);
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function sealGroupStatementPack() {
    if (!incomeFrom || !incomeTo || incomeFrom > incomeTo) {
      setError("Select a valid group statement-pack period before sealing.");
      return;
    }
    try {
      setError(null);
      const policyQuery = await resolveGroupPolicyQuery();
      const response = await api.post(
        `/group/financial-statement-pack/snapshots?from=${incomeFrom}&to=${incomeTo}${policyQuery}`
      );
      setSealedGroupSnapshotHash(response.data.snapshotHash);
      setGroupIssuance(response.data.issuance);
      setGroupIssuanceNote("");
      setGroupStatementPack(response.data.report);
      setGroupStatementPackHash(response.data.snapshotHash);
      setMsg(response.data.issueStatus === "DRAFT — outstanding reconciliation or disclosure limitations"
        ? "Group snapshot sealed as DRAFT; outstanding reconciliation and disclosure issues remain."
        : "Group statement snapshot sealed. Approval is still required before issue.");
      await loadGroupSnapshots();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function openGroupSnapshot(snapshotHash: string) {
    try {
      setError(null);
      const response = await api.get(`/group/financial-statement-pack/snapshots/${snapshotHash}`);
      setGroupStatementPack(response.data.report);
      setGroupStatementPackHash(response.data.snapshotHash);
      setSealedGroupSnapshotHash(response.data.snapshotHash);
      const issuance = await api.get(`/group/financial-statement-pack/snapshots/${snapshotHash}/issuance`);
      setGroupIssuance(issuance.data);
      setGroupIssuanceNote("");
      setMsg("Opened the saved immutable group statement snapshot and its issuance trail.");
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function transitionGroupIssuance(action: "review" | "approve" | "publish") {
    if (!sealedGroupSnapshotHash) return;
    if (groupIssuanceNote.trim().length < 5) {
      setError("Enter a reason or publication authority reference of at least five characters.");
      return;
    }
    try {
      setError(null);
      const response = await api.post(
        `/group/financial-statement-pack/snapshots/${sealedGroupSnapshotHash}/issuance/${action}`,
        { note: groupIssuanceNote.trim() }
      );
      setGroupIssuance(response.data);
      setGroupIssuanceNote("");
      setMsg(`Group report issuance moved to ${response.data.status}.`);
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function downloadSealedGroupSnapshot(format: "pdf" | "xlsx", snapshotHash = sealedGroupSnapshotHash) {
    if (!snapshotHash) {
      setError("Open or seal a group snapshot before exporting its immutable copy.");
      return;
    }
    try {
      setError(null);
      const response = await api.get(
        `/group/financial-statement-pack/snapshots/${snapshotHash}.${format}`,
        { responseType: "blob" }
      );
      const url = window.URL.createObjectURL(response.data);
      const anchor = document.createElement("a");
      anchor.href = url;
      anchor.download = `ApexERP-Group-Statement-Snapshot-${snapshotHash.slice(0, 12)}.${format}`;
      document.body.appendChild(anchor);
      anchor.click();
      anchor.remove();
      window.URL.revokeObjectURL(url);
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function downloadGroupStatementPack(format: "pdf" | "xlsx") {
    if (!incomeFrom || !incomeTo || incomeFrom > incomeTo) {
      setError("Select a valid group statement-pack period.");
      return;
    }
    try {
      setError(null);
      const policyQuery = await resolveGroupPolicyQuery();
      const response = await api.get(
        `/group/financial-statement-pack.${format}?from=${incomeFrom}&to=${incomeTo}${policyQuery}`,
        { responseType: "blob" }
      );
      const url = window.URL.createObjectURL(response.data);
      const anchor = document.createElement("a");
      anchor.href = url;
      anchor.download = `ApexERP-Group-Statement-Pack-${incomeTo.replaceAll("-", "")}.${format}`;
      document.body.appendChild(anchor);
      anchor.click();
      anchor.remove();
      window.URL.revokeObjectURL(url);
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function loadComparativeConsolidatedIncome() {
    if (!incomeFrom || !incomeTo || !comparativeIncomeFrom || !comparativeIncomeTo ||
        incomeFrom > incomeTo || comparativeIncomeFrom > comparativeIncomeTo ||
        incomeTo <= comparativeIncomeTo) {
      setError("Select valid current and comparative profit-or-loss periods; the current period must end later.");
      return;
    }
    try {
      setError(null);
      setComparativeConsolidatedIncome((await api.get(
        `/group/consolidated-income-statement/comparative?currentFrom=${incomeFrom}&currentTo=${incomeTo}&comparativeFrom=${comparativeIncomeFrom}&comparativeTo=${comparativeIncomeTo}`
      )).data);
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  const fmt = (n: number) => (n ?? 0).toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 });

  return (
    <AppShell>
      <h1 className="text-2xl font-bold mb-1">Group, Inter-Company & Consolidation</h1>
      <p className="text-slate-500 mb-6">Parent/subsidiary structure, mirror posting, netting, and consolidated statements with non-controlling interest.</p>
      {error && <div className="text-sm text-red-600 mb-4">{error}</div>}
      {msg && <div className="text-sm text-brand-700 bg-brand-50 border border-brand-200 rounded-lg px-3 py-2 mb-4">{msg}</div>}

      <div className="flex gap-2 mb-6">
        <button className={tab === "structure" ? "btn-primary" : "btn-secondary"} onClick={() => setTab("structure")}>Group Structure</button>
        <button className={tab === "intercompany" ? "btn-primary" : "btn-secondary"} onClick={() => { setTab("intercompany"); loadReconciliation(); }}>Inter-Company</button>
        <button className={tab === "consolidated" ? "btn-primary" : "btn-secondary"} onClick={() => setTab("consolidated")}>Consolidated Statements</button>
        {can("group.consolidation.read") && <button className={tab === "accounting-policies" ? "btn-primary" : "btn-secondary"} onClick={() => { setTab("accounting-policies"); setGroupPolicyConsistency(null); }}>Accounting Policy Consistency</button>}
      </div>


      {tab === "accounting-policies" && can("group.consolidation.read") && (
        <div className="space-y-4">
          <div className="card">
            <h2 className="font-semibold mb-2">Group accounting-policy consistency</h2>
            <p className="text-sm text-slate-600 mb-3">Compare the root company and active subsidiaries' effective published policies. Differences remain visible; no subsidiary policy is overwritten or automatically harmonised.</p>
            <div className="grid grid-cols-1 md:grid-cols-4 gap-3 items-end">
              <label className="text-xs text-slate-600">Framework
                <select className="input-base mt-1 w-full" value={policyFramework} onChange={e => setPolicyFramework(e.target.value)}>
                  <option value="IFRS">IFRS</option><option value="IFRS_FOR_SME">IFRS for SMEs</option>
                  <option value="US_GAAP">US GAAP</option><option value="IPSAS_ACCRUAL">IPSAS (accrual)</option>
                </select>
              </label>
              <label className="text-xs text-slate-600">Jurisdiction (ISO alpha-2)
                <input className="input-base mt-1 w-full" maxLength={2} value={policyJurisdiction} onChange={e => setPolicyJurisdiction(e.target.value.toUpperCase())} placeholder="e.g. ZW" />
              </label>
              <label className="text-xs text-slate-600">Effective date
                <input className="input-base mt-1 w-full" type="date" value={policyAsOf} onChange={e => setPolicyAsOf(e.target.value)} />
              </label>
              <button className="btn-primary" onClick={() => void loadGroupPolicyConsistency()}>Compare group policies</button>
            </div>
          </div>
          {groupPolicyConsistency && (
            <div className="card overflow-x-auto">
              <div className="flex flex-wrap gap-3 items-center justify-between mb-3">
                <div>
                  <h3 className="font-semibold">Policy comparison · {groupPolicyConsistency.frameworkCode} · {groupPolicyConsistency.jurisdictionCode} · {String(groupPolicyConsistency.asOfDate).slice(0, 10)}</h3>
                  <p className="text-xs text-slate-500">{groupPolicyConsistency.companyCount} active group entities assessed</p>
                </div>
                <div className="flex gap-2 text-xs font-semibold">
                  <span className={groupPolicyConsistency.policyConfigurationComplete ? "text-emerald-700" : "text-amber-700"}>{groupPolicyConsistency.policyConfigurationComplete ? "Configuration complete" : "Missing policy configuration"}</span>
                  <span className={groupPolicyConsistency.policiesConsistent ? "text-emerald-700" : "text-amber-700"}>{groupPolicyConsistency.policiesConsistent ? "Policies aligned" : "Differences require review"}</span>
                </div>
              </div>
              <table className="table-base">
                <thead><tr><th>Policy topic</th><th>Group status</th><th>Entity-level policy decisions</th></tr></thead>
                <tbody>{groupPolicyConsistency.topics.map((topic: any) => (
                  <tr key={topic.topicCode}>
                    <td><strong>{topic.topicName}</strong><div className="text-xs text-slate-500">{topic.topicCode}</div></td>
                    <td>{topic.consistent ? "Aligned" : topic.complete ? "Policy divergence" : "Incomplete"}</td>
                    <td><div className="space-y-1">{topic.companies.map((company: any) => (
                      <div key={company.companyId} className="text-xs">
                        <strong>{companies.find((item: any) => item.id === company.companyId)?.name ?? company.companyId.slice(0, 8)}</strong>
                        {" · "}{company.status}
                        {company.standardReference ? " · " + company.standardReference + " · v" + company.version : ""}
                        {company.localPronouncementReference ? " · " + company.localPronouncementReference : ""}
                      </div>
                    ))}</div></td>
                  </tr>
                ))}</tbody>
              </table>
              <p className="text-xs text-slate-500 mt-3">{groupPolicyConsistency.complianceBoundary}</p>
            </div>
          )}
        </div>
      )}
      {tab === "structure" && (
        <div className="grid grid-cols-1 lg:grid-cols-3 gap-6">
          <div className="lg:col-span-2 card overflow-x-auto">
            <table className="table-base">
              <thead><tr><th>Company (your group)</th><th>Parent</th><th>Ownership %</th></tr></thead>
              <tbody>
                {companies.map((c) => (
                  <tr key={c.id}>
                    <td>{c.name}</td>
                    <td>{companies.find((p) => p.id === c.parentCompanyId)?.name ?? "—"}</td>
                    <td className="text-right">{c.ownershipPercentage ?? "—"}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          {can("group.structure.manage") && (
          <form onSubmit={updateStructure} className="card space-y-3 h-fit">
            <h2 className="font-semibold">Set Parent / Ownership</h2>
            <div>
              <label className="label">Company</label>
              <select className="input" required value={structureForm.companyId} onChange={(e) => setStructureForm({ ...structureForm, companyId: e.target.value })}>
                <option value="">Select…</option>
                {companies.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
              </select>
            </div>
            <div>
              <label className="label">Parent Company</label>
              <input className="input" list="group-company-options" value={structureForm.parentCompanyId}
                placeholder="Leave empty for the top of the group"
                onChange={(e) => setStructureForm({ ...structureForm, parentCompanyId: e.target.value.trim() })} />
              <datalist id="group-company-options">
                {companies.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
              </datalist>
              <p className="text-xs text-slate-500 mt-1">
                Choose a company in your group, or paste the ID of an outside parent. An outside parent must first register your
                company as a linked customer or supplier, so both sides have agreed to the link.
              </p>
            </div>
            <div><label className="label">Ownership %</label><input className="input" type="number" min={0} max={100} value={structureForm.ownershipPercentage} onChange={(e) => setStructureForm({ ...structureForm, ownershipPercentage: Number(e.target.value) })} /></div>
            <button className="btn-primary w-full">Save</button>
          </form>
          )}
        </div>
      )}

      {tab === "intercompany" && (
        <div className="grid grid-cols-1 lg:grid-cols-3 gap-6">
          <div className="lg:col-span-2 card overflow-x-auto">
            <h2 className="font-semibold mb-3">Reconciliation</h2>
            <table className="table-base">
              <thead><tr><th>Date</th><th>Description</th><th>Amount</th><th>Status</th></tr></thead>
              <tbody>{reconciliation.map((t: any) => (<tr key={t.id}><td>{new Date(t.transactionDate).toLocaleDateString()}</td><td>{t.description}</td><td className="text-right">{fmt(t.amount)}</td><td>{t.status}</td></tr>))}</tbody>
            </table>
          </div>
          <form onSubmit={createRule} className="card space-y-3 h-fit">
            <h2 className="font-semibold">New Inter-Company Rule</h2>
            <div>
              <label className="label">To Company</label>
              <select className="input" required value={ruleForm.toCompanyId} onChange={(e) => setRuleForm({ ...ruleForm, toCompanyId: e.target.value })}>
                <option value="">Select…</option>
                {companies.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
              </select>
            </div>
            <div><label className="label">Default Sender AR Account ID</label><input className="input" required value={ruleForm.defaultSenderArAccountId} onChange={(e) => setRuleForm({ ...ruleForm, defaultSenderArAccountId: e.target.value })} /></div>
            <div><label className="label">Default Receiver Expense / Clearing Account ID</label><input className="input" required value={ruleForm.defaultReceiverApAccountId} onChange={(e) => setRuleForm({ ...ruleForm, defaultReceiverApAccountId: e.target.value })} /></div>
            <button className="btn-primary w-full">Create Rule</button>
          </form>
        </div>
      )}

      {tab === "consolidated" && (
        <div>
          <div className="card mb-4 grid grid-cols-1 md:grid-cols-3 gap-3">
            <div><label className="label">Current statement date</label><input className="input" type="date" value={currentAsOf} onChange={e => setCurrentAsOf(e.target.value)} /></div>
            <div><label className="label">Comparative statement date</label><input className="input" type="date" value={comparativeAsOf} onChange={e => setComparativeAsOf(e.target.value)} /></div>
            <div className="flex items-end"><button className="btn-primary w-full" onClick={() => void loadComparativeConsolidated()} disabled={!currentAsOf || !comparativeAsOf || currentAsOf <= comparativeAsOf}>Run comparative consolidation</button></div>
          </div>
          <div className="card mb-4 grid grid-cols-1 md:grid-cols-3 gap-3">
            <div><label className="label">Profit or loss from</label><input className="input" type="date" value={incomeFrom} onChange={e => setIncomeFrom(e.target.value)} /></div>
            <div><label className="label">Profit or loss to</label><input className="input" type="date" value={incomeTo} onChange={e => setIncomeTo(e.target.value)} /></div>
            <div className="flex items-end"><button className="btn-primary w-full" onClick={() => void loadConsolidatedIncome()} disabled={!incomeFrom || !incomeTo || incomeFrom > incomeTo}>Run consolidated profit or loss</button></div>
          </div>
          <div className="card mb-4 grid grid-cols-1 md:grid-cols-5 gap-3">
            <div><label className="label">Comparative profit or loss from</label><input className="input" type="date" value={comparativeIncomeFrom} onChange={e => setComparativeIncomeFrom(e.target.value)} /></div>
            <div><label className="label">Comparative profit or loss to</label><input className="input" type="date" value={comparativeIncomeTo} onChange={e => setComparativeIncomeTo(e.target.value)} /></div>
            <div className="md:col-span-3 flex items-end"><button className="btn-secondary w-full" onClick={() => void loadComparativeConsolidatedIncome()} disabled={!incomeFrom || !incomeTo || !comparativeIncomeFrom || !comparativeIncomeTo || incomeFrom > incomeTo || comparativeIncomeFrom > comparativeIncomeTo || incomeTo <= comparativeIncomeTo}>Run comparative profit-or-loss bridge</button></div>
          </div>
          {comparativeConsolidatedIncome && (
            <div className="card overflow-x-auto mb-4">
              <h3 className="font-semibold mb-1">Comparative consolidated profit or loss</h3>
              <p className="text-xs text-slate-500 mb-3">Current {comparativeConsolidatedIncome.current.periodStart.slice(0, 10)} to {comparativeConsolidatedIncome.current.periodEnd.slice(0, 10)} · Comparative {comparativeConsolidatedIncome.comparative.periodStart.slice(0, 10)} to {comparativeConsolidatedIncome.comparative.periodEnd.slice(0, 10)} · {comparativeConsolidatedIncome.presentationCurrency}</p>
              <table className="table-base">
                <thead><tr><th>Account</th><th className="text-right">Current</th><th className="text-right">Comparative</th><th className="text-right">Movement</th></tr></thead>
                <tbody>{comparativeConsolidatedIncome.accountMovements.map((line: any) => <tr key={line.code + "-" + line.type}><td>{line.code} — {line.name}</td><td className="text-right">{fmt(line.current)}</td><td className="text-right">{fmt(line.comparative)}</td><td className="text-right">{fmt(line.movement)}</td></tr>)}</tbody>
                <tfoot>
                  <tr className="font-semibold border-t"><td>Revenue movement</td><td></td><td></td><td className="text-right">{fmt(comparativeConsolidatedIncome.revenueMovement)}</td></tr>
                  <tr><td>Expense movement</td><td></td><td></td><td className="text-right">{fmt(comparativeConsolidatedIncome.expenseMovement)}</td></tr>
                  <tr className="font-semibold"><td>Net profit movement</td><td></td><td></td><td className="text-right">{fmt(comparativeConsolidatedIncome.netProfitMovement)}</td></tr>
                </tfoot>
              </table>
              <p className="text-xs text-slate-500 mt-2">Each period is independently consolidated using its effective posting-date FX rates and linked intercompany eliminations. Review both periods' exceptions and rate evidence before reporting.</p>
            </div>
          )}
          {consolidatedIncome && (
            <div className="card overflow-x-auto mb-4">
              <h3 className="font-semibold mb-1">Consolidated statement of profit or loss</h3>
              <p className="text-xs text-slate-500 mb-3">{consolidatedIncome.periodStart.slice(0, 10)} to {consolidatedIncome.periodEnd.slice(0, 10)} · {consolidatedIncome.presentationCurrency}</p>
              <table className="table-base">
                <thead><tr><th>Line</th><th>Account</th><th className="text-right">Group amount</th><th className="text-right">Eliminated</th><th className="text-right">Consolidated</th></tr></thead>
                <tbody>
                  <tr className="font-semibold"><td>Revenue</td><td></td><td></td><td></td><td className="text-right">{fmt(consolidatedIncome.totalRevenue)}</td></tr>
                  {consolidatedIncome.revenueLines.map((line: any) => <tr key={"rev-" + line.code}><td></td><td>{line.code} — {line.name}</td><td className="text-right">{fmt(line.groupAmount)}</td><td className="text-right">{fmt(line.eliminatedAmount)}</td><td className="text-right">{fmt(line.consolidatedAmount)}</td></tr>)}
                  <tr className="font-semibold"><td>Expenses</td><td></td><td></td><td></td><td className="text-right">{fmt(consolidatedIncome.totalExpenses)}</td></tr>
                  {consolidatedIncome.expenseLines.map((line: any) => <tr key={"exp-" + line.code}><td></td><td>{line.code} — {line.name}</td><td className="text-right">{fmt(line.groupAmount)}</td><td className="text-right">{fmt(line.eliminatedAmount)}</td><td className="text-right">{fmt(line.consolidatedAmount)}</td></tr>)}
                  <tr className="font-semibold border-t"><td>Net profit/(loss)</td><td></td><td></td><td></td><td className="text-right">{fmt(consolidatedIncome.netProfit)}</td></tr>
                  <tr><td>Non-controlling interest share</td><td></td><td></td><td></td><td className="text-right">{fmt(consolidatedIncome.nonControllingInterestShare)}</td></tr>
                  <tr className="font-semibold"><td>Profit attributable to owners</td><td></td><td></td><td></td><td className="text-right">{fmt(consolidatedIncome.profitAttributableToOwners)}</td></tr>
                </tbody>
              </table>
              {consolidatedIncome.exceptions.length > 0 && <div className="mt-3 text-sm text-amber-700">Intercompany exceptions: {consolidatedIncome.exceptions.length}. These balances have not been eliminated.</div>}
              {consolidatedIncome.rateEvidence.length > 0 && (
                <details className="mt-3 border-t pt-3">
                  <summary className="cursor-pointer text-sm font-medium">Foreign-exchange translation evidence ({consolidatedIncome.rateEvidence.length})</summary>
                  <table className="table-base mt-2">
                    <thead><tr><th>Entity</th><th>Currency pair</th><th>Posting date</th><th>Rate date</th><th className="text-right">Quoted rate</th><th className="text-right">Applied rate</th><th>Source</th><th>Reference</th></tr></thead>
                    <tbody>{consolidatedIncome.rateEvidence.map((rate: any) => <tr key={rate.companyId + "-" + rate.effectiveDate}>
                      <td>{rate.companyName}</td><td>{rate.fromCurrency}/{rate.toCurrency}</td>
                      <td>{String(rate.effectiveDate).slice(0, 10)}</td><td>{String(rate.rateDate).slice(0, 10)}</td>
                      <td className="text-right">{fmt(rate.quotedRate)}</td><td className="text-right">{fmt(rate.appliedRate)}</td>
                      <td>{rate.rateSource}{rate.isManualOverride ? " · Manual override" : ""}{rate.isInverse ? " · Inverse" : ""}</td><td>{rate.sourceReference || "—"}</td>
                    </tr>)}</tbody>
                  </table>
                </details>
              )}
              <p className="text-xs text-slate-500 mt-2">Foreign-operation income and expenses are translated using effective posting-date rates. Review the rate evidence and unresolved intercompany exceptions before issuing.</p>
            </div>
          )}
          <button className="btn-secondary mb-4" onClick={() => loadConsolidated("")}>Run current Consolidation</button>
          <button className="btn-secondary mb-4 ml-2" onClick={() => void loadGroupCashFlow()} disabled={!incomeFrom || !incomeTo || incomeFrom > incomeTo}>Run consolidated cash flow</button>
          <button className="btn-secondary mb-4 ml-2" onClick={() => void loadGroupStatementPack()} disabled={!incomeFrom || !incomeTo || incomeFrom > incomeTo}>Run full group statement pack</button>
          {can("reports.export") && <button className="btn-secondary mb-4 ml-2" onClick={() => void downloadGroupStatementPack("pdf")} disabled={!incomeFrom || !incomeTo || incomeFrom > incomeTo}>Export group PDF</button>}
          {can("reports.export") && <button className="btn-secondary mb-4 ml-2" onClick={() => void downloadGroupStatementPack("xlsx")} disabled={!incomeFrom || !incomeTo || incomeFrom > incomeTo}>Export group Excel</button>}
          {can("reports.export") && <button className="btn-primary mb-4 ml-2" onClick={() => void sealGroupStatementPack()} disabled={!groupStatementPack || !can("group.consolidation.read")}>Seal immutable group snapshot</button>}
          <button className="btn-secondary mb-4 ml-2" onClick={() => void loadGroupSnapshots()}>Saved group snapshots</button>
          {groupIssuance && sealedGroupSnapshotHash && (
            <div className="card mb-4 space-y-3">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <h3 className="font-semibold">Group report issuance and approval trail</h3>
                <span className="text-sm font-semibold">{groupIssuance.status}</span>
              </div>
              <p className="text-xs text-slate-500">Prepared by {groupIssuance.preparedBy} · Reviewer {groupIssuance.reviewedBy ?? "Pending"} · Approver {groupIssuance.approvedBy ?? "Pending"} · Publisher {groupIssuance.publishedBy ?? "Pending"}</p>
              <ol className="space-y-1 text-xs">
                {groupIssuance.events.map((event: any) => (
                  <li key={event.eventHash} className="border-b border-slate-100 pb-1">
                    {event.status} · {new Date(event.occurredAtUtc).toLocaleString()} · {event.actorId} · {event.note}
                  </li>
                ))}
              </ol>
              {groupIssuance.status !== "Published" && (
                <div className="flex flex-wrap gap-2 items-end">
                  <label className="min-w-[240px] flex-1 text-xs text-slate-600">
                    Review / approval note or publication authority reference
                    <input className="input-base mt-1 w-full" value={groupIssuanceNote} onChange={e => setGroupIssuanceNote(e.target.value)} />
                  </label>
                  {groupIssuance.status === "Prepared" && can("reports.issuance.review") && <button className="btn-secondary" onClick={() => void transitionGroupIssuance("review")}>Record review</button>}
                  {groupIssuance.status === "Reviewed" && can("reports.issuance.approve") && <button className="btn-secondary" onClick={() => void transitionGroupIssuance("approve")}>Approve group report</button>}
                  {groupIssuance.status === "Approved" && can("reports.issuance.publish") && <button className="btn-primary" onClick={() => void transitionGroupIssuance("publish")}>Publish group report</button>}
                </div>
              )}
              <p className="text-xs text-slate-500">Group publication remains blocked until the pack is numerically reconciled, complete and free of required disclosure limitations. Each decision is immutable and maker-checker separated.</p>
            </div>
          )}
          {groupSnapshots.length > 0 && (
            <div className="card mb-4">
              <h3 className="font-semibold mb-2">Saved immutable group statement snapshots</h3>
              <div className="space-y-2">
                {groupSnapshots.map((snapshot: any) => (
                  <div key={snapshot.snapshotHash} className="flex flex-wrap items-center justify-between gap-2 border-b border-slate-100 pb-2">
                    <div className="min-w-0">
                      <p className="text-sm">{String(snapshot.periodStart).slice(0, 10)} to {String(snapshot.periodEnd).slice(0, 10)} · {new Date(snapshot.createdAtUtc).toLocaleString()}</p>
                      <p className="text-xs text-slate-500 break-all">SHA-256: {snapshot.snapshotHash} · {snapshot.groupCompanyIds?.length ?? 0} entities frozen</p>
                    </div>
                    <div className="flex flex-wrap gap-2">
                      <button className="btn-secondary" onClick={() => void openGroupSnapshot(snapshot.snapshotHash)}>Open snapshot</button>
                      {can("reports.export") && <button className="btn-secondary" onClick={() => void downloadSealedGroupSnapshot("pdf", snapshot.snapshotHash)}>PDF</button>}
                      {can("reports.export") && <button className="btn-secondary" onClick={() => void downloadSealedGroupSnapshot("xlsx", snapshot.snapshotHash)}>Excel</button>}
                    </div>
                  </div>
                ))}
              </div>
            </div>
          )}
          {groupCashFlow && (
            <div className="card overflow-x-auto mb-4">
              <h3 className="font-semibold mb-1">Consolidated statement of cash flows</h3>
              <p className="text-xs text-slate-500 mb-3">{groupCashFlow.periodStart.slice(0, 10)} to {groupCashFlow.periodEnd.slice(0, 10)} · {groupCashFlow.presentationCurrency} · Direct method · transaction-date FX</p>
              <table className="table-base">
                <thead><tr><th>Activity</th><th>Journal / disclosure</th><th className="text-right">Amount ({groupCashFlow.presentationCurrency})</th></tr></thead>
                <tbody>
                  <tr className="font-semibold"><td>Operating activities</td><td></td><td className="text-right">{fmt(groupCashFlow.netCashFromOperating)}</td></tr>
                  {groupCashFlow.operatingActivities.map((line: any, i: number) => <tr key={"op-" + i}><td></td><td>{line.description}</td><td className="text-right">{fmt(line.amount)}</td></tr>)}
                  <tr className="font-semibold"><td>Investing activities</td><td></td><td className="text-right">{fmt(groupCashFlow.netCashFromInvesting)}</td></tr>
                  {groupCashFlow.investingActivities.map((line: any, i: number) => <tr key={"inv-" + i}><td></td><td>{line.description}</td><td className="text-right">{fmt(line.amount)}</td></tr>)}
                  <tr className="font-semibold"><td>Financing activities</td><td></td><td className="text-right">{fmt(groupCashFlow.netCashFromFinancing)}</td></tr>
                  {groupCashFlow.financingActivities.map((line: any, i: number) => <tr key={"fin-" + i}><td></td><td>{line.description}</td><td className="text-right">{fmt(line.amount)}</td></tr>)}
                  <tr><td>Unclassified cash movements</td><td>Require GL cash-flow classification</td><td className="text-right">{fmt(groupCashFlow.unclassifiedCashMovement)}</td></tr>
                  <tr className="font-semibold border-t"><td>Net increase in cash</td><td></td><td className="text-right">{fmt(groupCashFlow.netIncreaseInCash)}</td></tr>
                  <tr><td>Cash and cash equivalents at beginning</td><td></td><td className="text-right">{fmt(groupCashFlow.cashAtStart)}</td></tr>
                  <tr><td>Effect of exchange-rate changes on cash</td><td>IAS 7 separate line</td><td className="text-right">{fmt(groupCashFlow.fxEffectOnCash)}</td></tr>
                  <tr className="font-semibold"><td>Cash and cash equivalents at end</td><td></td><td className="text-right">{fmt(groupCashFlow.cashAtEnd)}</td></tr>
                  <tr><td>Reconciliation difference</td><td></td><td className="text-right">{fmt(groupCashFlow.reconciliationDifference)}</td></tr>
                </tbody>
              </table>
              {groupCashFlow.classificationExceptions.length > 0 && (
                <div className="mt-3 rounded border border-amber-200 bg-amber-50 p-3 text-sm text-amber-800">
                  <strong>Classification exceptions ({groupCashFlow.classificationExceptions.length})</strong>
                  <ul className="list-disc pl-5 mt-1">{groupCashFlow.classificationExceptions.map((x: string, i: number) => <li key={i}>{x}</li>)}</ul>
                </div>
              )}
              {groupCashFlow.intercompanyCashEliminations.length > 0 && (
                <p className="text-xs text-slate-500 mt-2">Matched intercompany cash settlement pairs eliminated: {groupCashFlow.intercompanyCashEliminations.length}. Unmatched or non-offsetting pairs remain disclosed as exceptions.</p>
              )}
              <details className="mt-3 border-t pt-3">
                <summary className="cursor-pointer text-sm font-medium">FX rate evidence ({groupCashFlow.rateEvidence.length})</summary>
                <table className="table-base mt-2">
                  <thead><tr><th>Entity</th><th>Currency pair</th><th>Effective date</th><th>Rate date</th><th className="text-right">Applied rate</th><th>Source reference</th></tr></thead>
                  <tbody>{groupCashFlow.rateEvidence.map((rate: any, i: number) => <tr key={rate.companyId + "-" + rate.effectiveDate + "-" + i}>
                    <td>{rate.companyName}</td><td>{rate.fromCurrency}/{rate.toCurrency}</td><td>{String(rate.effectiveDate).slice(0, 10)}</td>
                    <td>{String(rate.rateDate).slice(0, 10)}</td><td className="text-right">{fmt(rate.appliedRate)}</td><td>{rate.sourceReference || "—"}</td>
                  </tr>)}</tbody>
                </table>
              </details>
            </div>
          )}
          {groupStatementPack && (
            <div className="card overflow-x-auto mb-4">
              <div className="flex flex-wrap items-start justify-between gap-2 mb-3">
                <div>
                  <h3 className="font-semibold">Full consolidated group financial statement pack</h3>
                  <p className="text-xs text-slate-500">{groupStatementPack.periodStart.slice(0, 10)} to {groupStatementPack.periodEnd.slice(0, 10)} · {groupStatementPack.presentationCurrency}</p>
                  {groupStatementPackHash && <p className="text-xs text-slate-500 break-all">Report SHA-256: {groupStatementPackHash}</p>}
                </div>
                <span className={groupStatementPack.reconciliation.isComplete ? "text-sm font-semibold text-emerald-700" : "text-sm font-semibold text-amber-700"}>
                  {groupStatementPack.reconciliation.isComplete ? "Complete — approval required" : "DRAFT — outstanding issues"}
                </span>
              </div>
              <div className="rounded border border-slate-200 p-3 mt-3">
                <h4 className="font-medium mb-1">Group accounting-policy alignment</h4>
                {groupStatementPack.accountingPolicyConsistency ? (
                  <>
                    <p className="text-xs text-slate-600">
                      {groupStatementPack.accountingPolicyConsistency.frameworkCode} · {groupStatementPack.accountingPolicyConsistency.jurisdictionCode} · as at {String(groupStatementPack.accountingPolicyConsistency.asOfDate).slice(0, 10)}
                    </p>
                    <p className={groupStatementPack.accountingPolicyConsistency.policyConfigurationComplete && groupStatementPack.accountingPolicyConsistency.policiesConsistent ? "text-sm text-emerald-700" : "text-sm text-amber-700"}>
                      {groupStatementPack.accountingPolicyConsistency.policyConfigurationComplete ? "Policy topics configured across the group" : "Policy configuration gaps remain"} · {groupStatementPack.accountingPolicyConsistency.policiesConsistent ? "Policies aligned" : "Policy differences require group-accountant assessment"}
                    </p>
                    <p className="text-xs text-slate-500">{groupStatementPack.accountingPolicyConsistency.topics.filter((topic: any) => !topic.complete || !topic.consistent).length} topics require attention.</p>
                  </>
                ) : (
                  <p className="text-sm text-amber-700">Framework and jurisdiction context was not supplied. Group policy alignment has not been assessed for this pack.</p>
                )}
              </div>
              <h4 className="font-medium mt-3 mb-2">Five-statement reconciliation</h4>
              <table className="table-base">
                <thead><tr><th>Control</th><th>Status</th><th className="text-right">Difference ({groupStatementPack.presentationCurrency})</th></tr></thead>
                <tbody>
                  <tr><td>Statement of financial position balances</td><td>{groupStatementPack.reconciliation.statementOfFinancialPositionBalanced ? "Balanced" : "Exception"}</td><td className="text-right">—</td></tr>
                  <tr><td>Cash-flow statement internal reconciliation</td><td>{groupStatementPack.reconciliation.cashFlowReconciled ? "Reconciled" : "Exception"}</td><td className="text-right">{fmt(groupStatementPack.reconciliation.cashFlowDifference)}</td></tr>
                  <tr><td>Closing cash to statement of financial position</td><td>{groupStatementPack.reconciliation.cashFlowTiesToPosition ? "Reconciled" : "Exception"}</td><td className="text-right">{fmt(groupStatementPack.reconciliation.cashToPositionDifference)}</td></tr>
                  <tr><td>Changes in equity</td><td>{groupStatementPack.reconciliation.changesInEquityReconciled ? "Reconciled" : "Exception"}</td><td className="text-right">{fmt(groupStatementPack.reconciliation.equityDifference)}</td></tr>
                  <tr><td>Closing equity to statement of financial position</td><td>{groupStatementPack.reconciliation.equityTiesToPosition ? "Reconciled" : "Exception"}</td><td className="text-right">{fmt(groupStatementPack.reconciliation.equityToPositionDifference)}</td></tr>
                  <tr><td>Profit attribution to owners and NCI</td><td>{groupStatementPack.reconciliation.profitAttributionReconciled ? "Reconciled" : "Exception"}</td><td className="text-right">{fmt(groupStatementPack.reconciliation.profitAttributionDifference)}</td></tr>
                </tbody>
              </table>

              <h4 className="font-medium mt-4 mb-2">Consolidated changes in equity</h4>
              <table className="table-base">
                <thead><tr><th>Movement</th><th className="text-right">Amount ({groupStatementPack.presentationCurrency})</th></tr></thead>
                <tbody>{groupStatementPack.changesInEquity.movements.map((line: any, i: number) =>
                  <tr key={"equity-" + i}><td>{line.description}</td><td className="text-right">{fmt(line.amount)}</td></tr>)}</tbody>
              </table>
              <div className="mt-3">
                <h5 className="font-medium mb-2">Ownership attribution and foreign-currency translation reserve</h5>
                <table className="table-base">
                  <thead><tr><th>Attribution</th><th className="text-right">Owners</th><th className="text-right">NCI</th></tr></thead>
                  <tbody>
                    <tr><td>Opening equity</td><td className="text-right">{fmt(groupStatementPack.changesInEquity.ownershipAttribution.openingOwnersEquity)}</td><td className="text-right">{fmt(groupStatementPack.changesInEquity.ownershipAttribution.openingNonControllingInterest)}</td></tr>
                    <tr><td>Profit for the period</td><td className="text-right">{fmt(groupStatementPack.changesInEquity.ownershipAttribution.profitAttributableToOwners)}</td><td className="text-right">{fmt(groupStatementPack.changesInEquity.ownershipAttribution.profitAttributableToNonControllingInterests)}</td></tr>
                    <tr><td>Foreign-currency translation reserve</td><td className="text-right">{fmt(groupStatementPack.changesInEquity.ownershipAttribution.foreignCurrencyTranslationReserveAttributableToOwners)}</td><td className="text-right">{fmt(groupStatementPack.changesInEquity.ownershipAttribution.foreignCurrencyTranslationReserveAttributableToNci)}</td></tr>
                    <tr><td>NCI-only distribution attribution transfer</td><td className="text-right">{fmt(groupStatementPack.changesInEquity.ownershipAttribution.nciDistributionAttributionAdjustment)}</td><td className="text-right">{fmt(-groupStatementPack.changesInEquity.ownershipAttribution.nciDistributionAttributionAdjustment)}</td></tr>
                    <tr><td>Other movements</td><td className="text-right">{fmt(groupStatementPack.changesInEquity.ownershipAttribution.otherOwnersMovement)}</td><td className="text-right">{fmt(groupStatementPack.changesInEquity.ownershipAttribution.otherNciMovement)}</td></tr>
                    <tr><td>Closing equity</td><td className="text-right">{fmt(groupStatementPack.changesInEquity.ownershipAttribution.closingOwnersEquity)}</td><td className="text-right">{fmt(groupStatementPack.changesInEquity.ownershipAttribution.closingNonControllingInterest)}</td></tr>
                  </tbody>
                </table>
              </div>

              <h4 className="font-medium mt-4 mb-2">Consolidated notes and entity supporting schedules</h4>
              <p className="text-sm text-slate-600 mb-2">Source schedules remain available by legal entity. Dated translated amounts and exchange-rate provenance are shown separately; schedules without sufficient measurement-date evidence remain explicit exceptions.</p>
              <table className="table-base">
                <thead><tr><th>Entity</th><th>Functional currency</th><th>Supporting note schedules</th></tr></thead>
                <tbody>{groupStatementPack.notes.entitySchedules.map((item: any) => <tr key={item.companyId}>
                  <td>{item.companyName}</td><td>{item.functionalCurrency}</td>
                  <td>{item.notes.propertyPlantEquipment.length} PPE · {item.notes.inventory.length} inventory · {item.notes.relatedPartyTransactions.length} external related-party items</td>
                </tr>)}</tbody>
              </table>
              <p className="text-xs text-slate-500 mt-2">Intra-group transactions disclosed separately: {groupStatementPack.notes.intraGroupTransactions.length}. Notes translated to presentation currency: {groupStatementPack.notes.amountsTranslatedToPresentationCurrency ? "Yes — subject to review" : "Incomplete — see translation exceptions"}.</p>
              {groupStatementPack.notes.translatedAmounts.length > 0 && (
                <div className="mt-3 overflow-x-auto">
                  <h5 className="font-medium mb-2">Translated note amounts and measurement basis ({groupStatementPack.presentationCurrency})</h5>
                  <table className="table-base">
                    <thead><tr><th>Entity</th><th>Schedule</th><th>Source</th><th>Effective date</th><th>Rate basis</th><th className="text-right">Applied rate</th><th className="text-right">Functional</th><th className="text-right">Group currency</th></tr></thead>
                    <tbody>{groupStatementPack.notes.translatedAmounts.map((line: any, i: number) => (
                      <tr key={"note-fx-" + i}><td>{line.companyName}</td><td>{line.schedule} · {line.description}</td><td>{line.sourceCurrency}</td><td>{String(line.effectiveDate).slice(0, 10)}</td><td>{line.rateBasis}</td><td className="text-right">{fmt(line.appliedRate)}</td><td className="text-right">{fmt(line.functionalAmount)}</td><td className="text-right">{fmt(line.presentationAmount)}</td></tr>
                    ))}</tbody>
                  </table>
                </div>
              )}
              {groupStatementPack.notes.rateEvidence.length > 0 && (
                <div className="mt-3 overflow-x-auto">
                  <h5 className="font-medium mb-2">Exchange-rate provenance</h5>
                  <table className="table-base">
                    <thead><tr><th>Entity</th><th>Currency pair</th><th>Effective date</th><th>Selected rate date</th><th className="text-right">Quoted rate</th><th className="text-right">Applied rate</th><th>Source / reference</th><th>Quote treatment</th></tr></thead>
                    <tbody>{groupStatementPack.notes.rateEvidence.map((rate: any, i: number) => (
                      <tr key={"note-rate-" + i}><td>{rate.companyName}</td><td>{rate.fromCurrency}/{rate.toCurrency}</td><td>{String(rate.effectiveDate).slice(0, 10)}</td><td>{String(rate.rateDate).slice(0, 10)}</td><td className="text-right">{fmt(rate.quotedRate)}</td><td className="text-right">{fmt(rate.appliedRate)}</td><td>{rate.rateSource} {rate.sourceReference || ""}</td><td>{rate.isInverse ? "Inverse quote" : "Direct quote"}{rate.isManualOverride ? " · manual override" : ""}</td></tr>
                    ))}</tbody>
                  </table>
                </div>
              )}
              {groupStatementPack.notes.translationExceptions.length > 0 && (
                <div className="mt-3 rounded border border-amber-200 bg-amber-50 p-3 text-sm text-amber-800">
                  <strong>Note translation exceptions</strong>
                  <ul className="list-disc pl-5 mt-1">{groupStatementPack.notes.translationExceptions.map((x: string, i: number) => <li key={"note-fx-ex-" + i}>{x}</li>)}</ul>
                </div>
              )}
              {groupStatementPack.changesInEquity.dividendDeclarations.length > 0 && (
                <div className="mt-3 overflow-x-auto">
                  <h5 className="font-medium mb-2">Dividend recipient classification and translation</h5>
                  <table className="table-base">
                    <thead><tr><th>Declaring entity</th><th>Declaration date</th><th>Recipient</th><th>Recipient entity</th><th className="text-right">Original</th><th className="text-right">Group currency</th><th>Journal evidence</th><th>Elimination</th></tr></thead>
                    <tbody>{groupStatementPack.changesInEquity.dividendDeclarations.map((d: any, i: number) => (
                      <tr key={"dividend-" + i}><td>{groupStatementPack.notes.entitySchedules.find((x: any) => x.companyId === d.companyId)?.companyName || d.companyId}</td><td>{String(d.declarationDate).slice(0, 10)}</td><td>{d.recipientClassification}</td><td>{d.recipientCompanyName || "—"}</td><td className="text-right">{fmt(d.amount)} {d.currency}</td><td className="text-right">{d.presentationAmount == null ? "Not translated" : fmt(d.presentationAmount)}</td><td>{d.hasPostedDeclaration ? "Posted and reconciled" : "Missing / invalid"}</td><td>{d.eliminatedInConsolidation ? "Eliminated" : "No"}</td></tr>
                    ))}</tbody>
                  </table>
                </div>
              )}

              {groupStatementPack.qualitativeDisclosureChecklist?.length > 0 && (
                <div className="card mt-4 overflow-x-auto">
                  <h4 className="font-semibold mb-2">Qualitative group and statutory disclosure templates</h4>
                  <p className="text-xs text-slate-500 mb-3">Add each disclosure through Reporting & BI → Notes. Prefix the note title with the exact code in square brackets, for example [BASIS-OF-PREPARATION]. For a conditional item that does not apply, record a reason beginning “Not applicable:”.</p>
                  <table className="table w-full text-xs">
                    <thead><tr><th>Entity</th><th>Scope</th><th>Code</th><th>Disclosure</th><th>Applicability</th><th>Status</th></tr></thead>
                    <tbody>{groupStatementPack.qualitativeDisclosureChecklist.map((item: any) => (
                      <tr key={item.companyId + ":" + item.code}>
                        <td>{item.companyName}</td><td>{item.scope}</td><td className="font-mono">{item.code}</td>
                        <td>{item.title}</td><td>{item.applicability}</td>
                        <td className={item.status === "Missing" || item.status === "Applicability review required" ? "text-amber-700" : "text-slate-600"}>{item.status}</td>
                      </tr>
                    ))}</tbody>
                  </table>
                </div>
              )}
              {(groupStatementPack.completionLimitations.length > 0 || groupStatementPack.changesInEquity.reviewExceptions.length > 0) && (
                <div className="mt-3 rounded border border-amber-200 bg-amber-50 p-3 text-sm text-amber-800">
                  <strong>Completion limitations and review exceptions</strong>
                  <ul className="list-disc pl-5 mt-1">
                    {groupStatementPack.completionLimitations.map((x: string, i: number) => <li key={"limit-" + i}>{x}</li>)}
                    {groupStatementPack.changesInEquity.reviewExceptions.map((x: string, i: number) => <li key={"equity-review-" + i}>{x}</li>)}
                  </ul>
                </div>
              )}
            </div>
          )}
          {comparativeConsolidated && (
            <div className="card overflow-x-auto mb-4">
              <div className="flex flex-wrap justify-between gap-2 mb-3">
                <h3 className="font-semibold">Comparative consolidated statement of financial position</h3>
                <span className={comparativeConsolidated.currentBalanced && comparativeConsolidated.comparativeBalanced ? "text-sm text-emerald-700 font-semibold" : "text-sm text-red-700 font-semibold"}>
                  {comparativeConsolidated.currentBalanced && comparativeConsolidated.comparativeBalanced ? "Both periods reconciled" : "One or both periods unreconciled"}
                </span>
              </div>
              <table className="table-base">
                <thead><tr><th>Account</th><th className="text-right">Current ({comparativeConsolidated.current.groupPresentationCurrency})</th><th className="text-right">Comparative ({comparativeConsolidated.comparative.groupPresentationCurrency})</th><th className="text-right">Movement</th></tr></thead>
                <tbody>{comparativeConsolidated.accountMovements.map((line: any) => <tr key={line.code}><td>{line.code} — {line.name}</td><td className="text-right">{fmt(line.current)}</td><td className="text-right">{fmt(line.comparative)}</td><td className="text-right">{fmt(line.movement)}</td></tr>)}</tbody>
              </table>
              <p className="text-xs text-slate-500 mt-2">Current date: {currentAsOf} · Comparative date: {comparativeAsOf}. This is an account-level movement bridge between two consolidated positions, not a period profit-or-loss or cash-flow statement.</p>
            </div>
          )}
          {consolidated && (
            <div className="space-y-4">
            {consolidated.statementOfFinancialPosition && (
              <div className="card overflow-x-auto">
                <div className="flex flex-wrap items-center justify-between gap-2 mb-3">
                  <div>
                    <h3 className="font-semibold">Consolidated statement of financial position</h3>
                    <p className="text-xs text-slate-500">As at {new Date(consolidated.asOfDate).toLocaleDateString()} · Presentation currency {consolidated.groupPresentationCurrency}</p>
                  </div>
                  <span className={consolidated.statementOfFinancialPosition.isBalanced ? "text-sm font-semibold text-emerald-700" : "text-sm font-semibold text-red-700"}>
                    {consolidated.statementOfFinancialPosition.isBalanced ? "Accounting equation reconciled" : "UNRECONCILED"}
                  </span>
                </div>
                <table className="table-base">
                  <thead><tr><th>Statement line</th><th>Account</th><th className="text-right">Amount ({consolidated.groupPresentationCurrency})</th></tr></thead>
                  <tbody>
                    <tr className="font-semibold"><td>Assets</td><td></td><td className="text-right">{fmt(consolidated.statementOfFinancialPosition.totalAssets)}</td></tr>
                    {consolidated.statementOfFinancialPosition.assets.map((line: any) => <tr key={"asset-" + line.code}><td></td><td>{line.code} — {line.name}</td><td className="text-right">{fmt(line.amount)}</td></tr>)}
                    <tr className="font-semibold"><td>Liabilities</td><td></td><td className="text-right">{fmt(consolidated.statementOfFinancialPosition.totalLiabilities)}</td></tr>
                    {consolidated.statementOfFinancialPosition.liabilities.map((line: any) => <tr key={"liability-" + line.code}><td></td><td>{line.code} — {line.name}</td><td className="text-right">{fmt(line.amount)}</td></tr>)}
                    <tr className="font-semibold"><td>Equity attributable to owners</td><td></td><td className="text-right">{fmt(consolidated.statementOfFinancialPosition.totalGroupEquity)}</td></tr>
                    {consolidated.statementOfFinancialPosition.equity.map((line: any) => <tr key={"equity-" + line.code}><td></td><td>{line.code} — {line.name}</td><td className="text-right">{fmt(line.amount)}</td></tr>)}
                    <tr><td>Non-controlling interests</td><td></td><td className="text-right">{fmt(consolidated.statementOfFinancialPosition.totalNonControllingInterest)}</td></tr>
                    <tr className="font-semibold border-t"><td>Total liabilities and equity including NCI</td><td></td><td className="text-right">{fmt(consolidated.statementOfFinancialPosition.totalLiabilities + consolidated.statementOfFinancialPosition.totalEquityAndNci)}</td></tr>
                    <tr className="font-semibold"><td>Reconciliation difference</td><td></td><td className="text-right">{fmt(consolidated.statementOfFinancialPosition.reconciliationDifference)}</td></tr>
                  </tbody>
                </table>
                <p className="text-xs text-slate-500 mt-2">The group result/attribution line bridges current-period results and consolidation equity adjustments. Review elimination exceptions and rate evidence before issuing this management worksheet as statutory financial statements.</p>
              </div>
            )}
            <div className="grid grid-cols-1 md:grid-cols-2 gap-4">
              <div className="card">
                <div className="flex justify-between text-sm py-1"><span className="text-slate-500">Total Assets</span><span className="font-medium">{fmt(consolidated.totalAssets)}</span></div>
                <div className="flex justify-between text-sm py-1"><span className="text-slate-500">Total Liabilities</span><span className="font-medium">{fmt(consolidated.totalLiabilities)}</span></div>
                <div className="flex justify-between text-sm py-1"><span className="text-slate-500">Group Equity</span><span className="font-medium">{fmt(consolidated.totalGroupEquity)}</span></div>
                <div className="flex justify-between text-sm py-1"><span className="text-slate-500">Non-Controlling Interest</span><span className="font-medium">{fmt(consolidated.totalNonControllingInterest)}</span></div>
                <div className="flex justify-between text-sm py-1 border-t mt-1 pt-2"><span className="text-slate-500">Total Eliminations</span><span className="font-medium">{fmt(consolidated.totalEliminations)}</span></div>
              </div>
              <div className="card overflow-x-auto max-h-96 overflow-y-auto">
                <table className="table-base">
                  <thead><tr><th>Code</th><th>Account</th><th>Group</th><th>Eliminated</th><th>Consolidated</th></tr></thead>
                  <tbody>{consolidated.lines.map((l: any, i: number) => (<tr key={i}><td>{l.code}</td><td>{l.name}</td><td className="text-right">{fmt(l.groupAmount)}</td><td className="text-right">{fmt(l.eliminatedAmount)}</td><td className="text-right font-medium">{fmt(l.consolidatedAmount)}</td></tr>))}</tbody>
                </table>
              </div>
            </div>
            <div className="card mt-4 overflow-x-auto">
              <h3 className="font-semibold mb-1">Foreign-currency translation evidence</h3>
              <p className="text-xs text-slate-500 mb-3">Effective-date selections used to translate each foreign subsidiary, including quote direction, rate source and reference.</p>
              {(!consolidated.rateEvidence || consolidated.rateEvidence.length === 0) ? (
                <p className="text-sm text-slate-500">No foreign-currency translation rates were required for this consolidation.</p>
              ) : (
                <table className="table-base">
                  <thead><tr><th>Company</th><th>Currency pair</th><th>Applied for</th><th>Rate date</th><th className="text-right">Quoted</th><th className="text-right">Applied</th><th>Source</th><th>Reference</th></tr></thead>
                  <tbody>{consolidated.rateEvidence.map((r: any, i: number) => (
                    <tr key={r.companyId + "-" + r.effectiveDate + "-" + i}>
                      <td>{r.companyName}</td><td>{r.fromCurrency}/{r.toCurrency}</td>
                      <td>{new Date(r.effectiveDate).toLocaleDateString()}</td><td>{new Date(r.rateDate).toLocaleDateString()}</td>
                      <td className="text-right tabular-nums">{Number(r.quotedRate).toLocaleString(undefined, { maximumFractionDigits: 8 })}</td>
                      <td className="text-right tabular-nums">{Number(r.appliedRate).toLocaleString(undefined, { maximumFractionDigits: 8 })}</td>
                      <td>{r.rateSource}{r.isManualOverride ? " (manual override)" : ""}{r.isInverse ? " (inverse)" : " (direct)"}</td>
                      <td className="max-w-xs truncate" title={r.sourceReference || ""}>{r.sourceReference || "—"}</td>
                    </tr>
                  ))}</tbody>
                </table>
              )}
            </div>
            <div className="card mt-4 overflow-x-auto">
              <h3 className="font-semibold mb-1">Reporting-period alignment</h3>
              <p className="text-xs text-slate-500 mb-3">Shows whether each group company has one accounting period covering the consolidation date, ends on the reporting date and matches the parent company's reporting window.</p>
              {(!consolidated.periodEvidence || consolidated.periodEvidence.length === 0) ? (
                <p className="text-sm text-slate-500">No accounting-period evidence is available.</p>
              ) : (
                <table className="table-base">
                  <thead><tr><th>Company</th><th>Financial year</th><th>Period</th><th>Period start</th><th>Period end</th><th>Period end aligned</th><th>Group window</th></tr></thead>
                  <tbody>{consolidated.periodEvidence.map((p: any) => (
                    <tr key={p.companyId}>
                      <td>{p.companyName}</td>
                      <td>{p.year ?? "—"}</td>
                      <td>{p.periodNo ?? "—"}</td>
                      <td>{p.periodStart ? new Date(p.periodStart).toLocaleDateString() : "—"}</td>
                      <td>{p.periodEnd ? new Date(p.periodEnd).toLocaleDateString() : "—"}</td>
                      <td className={p.isPeriodEndAligned ? "text-emerald-700 font-medium" : "text-amber-700 font-medium"}>{p.isPeriodEndAligned ? "Aligned" : p.status}</td>
                      <td className={p.isGroupPeriodAligned ? "text-emerald-700 font-medium" : "text-amber-700 font-medium"}>{p.isGroupPeriodAligned ? "Matches parent" : "Differs / unavailable"}</td>
                    </tr>
                  ))}</tbody>
                </table>
              )}
            </div>
            </div>
          )}
        </div>
      )}
    </AppShell>
  );
}
