"use client";

import { FormEvent, useEffect, useMemo, useState } from "react";
import Link from "next/link";
import AppShell from "@/components/AppShell";
import { api, extractErrorMessage } from "@/lib/api";

type Basis = "Nature" | "Function" | "Mixed";
type Nature = "EmployeeBenefits" | "DepreciationAmortisation" | "Impairment" | "InventoryWriteDown" | "Other";
type PrimaryMapping = {
  accountId: string;
  accountCode: string;
  accountName: string;
  accountType: string;
  mappingId: string | null;
  category: string | null;
  mappingStatus: string | null;
  businessActivityProfileId: string | null;
  rationale: string | null;
  effectiveFrom: string | null;
  effectiveTo: string | null;
};
type BusinessActivityProfile = {
  id: string;
  investsInAssetsAsMainBusinessActivity: boolean;
  providesFinancingToCustomersAsMainBusinessActivity: boolean;
  investmentActivityRationale: string;
  investmentActivityEvidenceReferences: string[];
  financingActivityRationale: string;
  financingActivityEvidenceReferences: string[];
  effectiveFrom: string;
  effectiveTo: string | null;
  status: string;
  preparedBy: string;
  approvedBy: string | null;
  approvedAt: string | null;
};
type Allocation = { natureCategory: Nature | ""; functionLine: string };
type ExpensePolicy = { id: string; basis: Basis; effectiveFrom: string; effectiveTo: string | null; rationale: string; status: string; preparedBy: string; approvedBy: string | null; approvedAt: string | null };
type ExpenseMapping = {
  id: string;
  accountId: string;
  basis: Basis;
  natureCategory: Nature;
  functionLine: string | null;
  effectiveFrom: string;
  effectiveTo: string | null;
  rationale: string;
  status: string;
  preparedBy: string;
  approvedBy: string | null;
  approvedAt: string | null;
};

const PRIMARY_CATEGORIES = [
  { value: "Operating", label: "Operating" },
  { value: "Investing", label: "Investing" },
  { value: "Financing", label: "Financing" },
  { value: "IncomeTax", label: "Income tax" },
  { value: "DiscontinuedOperations", label: "Discontinued operations" }
];

const NATURES: { value: Nature; label: string }[] = [
  { value: "EmployeeBenefits", label: "Employee benefits" },
  { value: "DepreciationAmortisation", label: "Depreciation and amortisation" },
  { value: "Impairment", label: "Impairment losses / reversals" },
  { value: "InventoryWriteDown", label: "Inventory write-downs / reversals" },
  { value: "Other", label: "Other operating expenses" }
];

export default function Ifrs18OperatingExpensesPage() {
  const [primary, setPrimary] = useState<PrimaryMapping[]>([]);
  const [activityProfiles, setActivityProfiles] = useState<BusinessActivityProfile[]>([]);
  const [primaryCategories, setPrimaryCategories] = useState<Record<string, string>>({});
  const [primaryProfileId, setPrimaryProfileId] = useState("");
  const [primaryMappingRationale, setPrimaryMappingRationale] = useState("");
  const [investsInAssets, setInvestsInAssets] = useState<"yes" | "no" | "">("");
  const [providesFinancing, setProvidesFinancing] = useState<"yes" | "no" | "">("");
  const [investmentActivityRationale, setInvestmentActivityRationale] = useState("");
  const [investmentActivityEvidence, setInvestmentActivityEvidence] = useState("");
  const [financingActivityRationale, setFinancingActivityRationale] = useState("");
  const [financingActivityEvidence, setFinancingActivityEvidence] = useState("");
  const [mappings, setMappings] = useState<ExpenseMapping[]>([]);
  const [policies, setPolicies] = useState<ExpensePolicy[]>([]);
  const [policyRationale, setPolicyRationale] = useState("");
  const [allocations, setAllocations] = useState<Record<string, Allocation>>({});
  const [basis, setBasis] = useState<Basis>("Function");
  const [effectiveFrom, setEffectiveFrom] = useState("2027-01-01");
  const [effectiveTo, setEffectiveTo] = useState("");
  const [rationale, setRationale] = useState("");
  const [report, setReport] = useState<any>(null);
  const [loading, setLoading] = useState(false);
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  const primaryEligible = useMemo(() => primary.filter(x =>
    x.accountType === "Income" || x.accountType === "Revenue" || x.accountType === "Expense"
  ).filter(x => !x.mappingStatus || x.mappingStatus === "Rejected"), [primary]);
  const eligibleActivityProfiles = useMemo(() => activityProfiles.filter(profile =>
    profile.status === "Approved" &&
    profile.effectiveFrom.slice(0, 10) <= effectiveFrom &&
    (!profile.effectiveTo || (effectiveTo !== "" && profile.effectiveTo.slice(0, 10) >= effectiveTo))
  ), [activityProfiles, effectiveFrom, effectiveTo]);

  const eligible = useMemo(() => primary.filter(x =>
    x.accountType === "Expense" && x.category === "Operating" && x.mappingStatus === "Approved" &&
    x.effectiveFrom && new Date(x.effectiveFrom).toISOString().slice(0, 10) <= effectiveFrom &&
    (!x.effectiveTo || new Date(x.effectiveTo).toISOString().slice(0, 10) >= (effectiveTo || effectiveFrom)) &&
    !mappings.some(existing => existing.accountId === x.accountId &&
      (existing.status === "Draft" || existing.status === "Approved") &&
      existing.effectiveFrom.slice(0, 10) <= (effectiveTo || "9999-12-31") &&
      (!existing.effectiveTo || existing.effectiveTo.slice(0, 10) >= effectiveFrom))
  ), [primary, mappings, effectiveFrom, effectiveTo]);

  async function loadAll() {
    setLoading(true);
    setError(null);
    try {
      const [primaryResult, mappingsResult, policiesResult, profilesResult] = await Promise.all([
        api.get(`/reports/ifrs18/presentation-mappings?asOf=${effectiveFrom}`),
        api.get("/reports/ifrs18/operating-expense-mappings"),
        api.get("/reports/ifrs18/operating-expense-policies"),
        api.get("/reports/ifrs18/business-activities")
      ]);
      const primaryRows = primaryResult.data as PrimaryMapping[];
      const expenseRows = mappingsResult.data as ExpenseMapping[];
      const policyRows = policiesResult.data as ExpensePolicy[];
      const profileRows = profilesResult.data as BusinessActivityProfile[];
      setPrimary(primaryRows);
      setPrimaryCategories(Object.fromEntries(primaryRows.map(x => [x.accountId, x.category ?? ""])));
      setActivityProfiles(profileRows);
      setPrimaryProfileId(current => profileRows.some(x => x.id === current) ? current : "");
      setMappings(expenseRows);
      setPolicies(policyRows);
      const activePolicy = policyRows.find(x => x.status === "Approved" && x.effectiveFrom.slice(0, 10) <= effectiveFrom && (!x.effectiveTo || x.effectiveTo.slice(0, 10) >= (effectiveTo || effectiveFrom)));
      if (activePolicy) setBasis(activePolicy.basis);
      const activeAllocations = expenseRows.filter(x =>
        (x.status === "Draft" || x.status === "Approved") &&
        x.effectiveFrom.slice(0, 10) <= (effectiveTo || "9999-12-31") &&
        (!x.effectiveTo || x.effectiveTo.slice(0, 10) >= effectiveFrom));
      if (!activePolicy && activeAllocations.length > 0) setBasis(activeAllocations[0].basis);
      setAllocations(current => {
        const next = { ...current };
        for (const account of primaryRows.filter(x => x.accountType === "Expense" && x.category === "Operating" && x.mappingStatus === "Approved")) {
          const existing = expenseRows.find(x => x.accountId === account.accountId &&
            x.effectiveFrom.slice(0, 10) <= effectiveFrom &&
            (!x.effectiveTo || x.effectiveTo.slice(0, 10) >= (effectiveTo || effectiveFrom)));
          if (!next[account.accountId]) next[account.accountId] = {
            natureCategory: existing?.natureCategory ?? "",
            functionLine: existing?.functionLine ?? ""
          };
        }
        return next;
      });
    } catch (e) {
      setError(extractErrorMessage(e));
    } finally {
      setLoading(false);
    }
  }

  async function saveActivityProfile(event: FormEvent) {
    event.preventDefault();
    setSaving(true); setError(null); setNotice(null);
    try {
      if (!investsInAssets || !providesFinancing)
        throw new Error("Make an explicit yes/no assessment for both main-business-activity questions.");
      const investmentEvidenceReferences = investmentActivityEvidence.split(/[\\n,;]/).map(x => x.trim()).filter(Boolean);
      const financingActivityEvidenceReferences = financingActivityEvidence.split(/[\\n,;]/).map(x => x.trim()).filter(Boolean);
      if (investsInAssets === "yes" && investmentEvidenceReferences.length === 0)
        throw new Error("Provide board, strategy or other evidence references for the investment activity assessment.");
      if (providesFinancing === "yes" && financingActivityEvidenceReferences.length === 0)
        throw new Error("Provide evidence references for the financing-to-customers assessment.");
      await api.put("/reports/ifrs18/business-activities", {
        investsInAssetsAsMainBusinessActivity: investsInAssets === "yes",
        providesFinancingToCustomersAsMainBusinessActivity: providesFinancing === "yes",
        investmentActivityRationale, investmentActivityEvidenceReferences,
        financingActivityRationale, financingActivityEvidenceReferences,
        effectiveFrom, effectiveTo: effectiveTo || null
      });
      setNotice("Main-business-activity assessment draft saved. It is not effective until independently approved.");
      setInvestsInAssets(""); setProvidesFinancing("");
      setInvestmentActivityRationale(""); setInvestmentActivityEvidence("");
      setFinancingActivityRationale(""); setFinancingActivityEvidence("");
      await loadAll();
    } catch (e) { setError(extractErrorMessage(e)); }
    finally { setSaving(false); }
  }

  async function approveActivityProfile(profileId: string) {
    setSaving(true); setError(null); setNotice(null);
    try {
      await api.post("/reports/ifrs18/business-activities/approve", { profileId });
      setNotice("Main-business-activity assessment independently approved.");
      await loadAll();
    } catch (e) { setError(extractErrorMessage(e)); }
    finally { setSaving(false); }
  }

  async function savePrimaryDrafts(event: FormEvent) {
    event.preventDefault();
    setSaving(true); setError(null); setNotice(null);
    try {
      const mappings = Object.fromEntries(primaryEligible
        .filter(account => !!primaryCategories[account.accountId])
        .map(account => [account.accountId, primaryCategories[account.accountId]]));
      if (Object.keys(mappings).length === 0)
        throw new Error("Assign at least one IFRS 18 category to an unmapped income or expense account.");
      await api.put("/reports/ifrs18/presentation-mappings", {
        mappings, effectiveFrom, effectiveTo: effectiveTo || null,
        rationale: primaryMappingRationale, businessActivityProfileId: primaryProfileId || null
      });
      setNotice("Primary IFRS 18 category drafts saved. They are not applied until independently approved.");
      setPrimaryMappingRationale("");
      await loadAll();
    } catch (e) { setError(extractErrorMessage(e)); }
    finally { setSaving(false); }
  }

  async function approvePrimaryMapping(mappingId: string) {
    setSaving(true); setError(null); setNotice(null);
    try {
      await api.post("/reports/ifrs18/presentation-mappings/approve", { mappingId });
      setNotice("Primary IFRS 18 account classification approved.");
      await loadAll();
    } catch (e) { setError(extractErrorMessage(e)); }
    finally { setSaving(false); }
  }

  function updatePrimaryCategory(accountId: string, category: string) {
    setPrimaryCategories(current => ({ ...current, [accountId]: category }));
  }

  async function loadReport() {
    setLoading(true);
    setError(null);
    try {
      const response = await api.get(`/reports/ifrs18/operating-expense-presentation?from=${effectiveFrom}&to=${effectiveTo || effectiveFrom}`);
      setReport(response.data);
    } catch (e) {
      setError(extractErrorMessage(e));
    } finally {
      setLoading(false);
    }
  }

  useEffect(() => { void loadAll(); }, []);

  function updateAllocation(accountId: string, patch: Partial<Allocation>) {
    setAllocations(current => {
      const existing = current[accountId] ?? { natureCategory: "" as const, functionLine: "" };
      return { ...current, [accountId]: { ...existing, ...patch } };
    });
  }

  async function saveDrafts(event: FormEvent) {
    event.preventDefault();
    setSaving(true);
    setError(null);
    setNotice(null);
    try {
      const allocationPayload: Record<string, { natureCategory: Nature; functionLine: string | null }> = {};
      for (const account of eligible) {
        const value = allocations[account.accountId] ?? { natureCategory: "" as const, functionLine: "" };
        if (!value.natureCategory) throw new Error(`Select an expense nature for ${account.accountCode} — ${account.accountName}.`);
        allocationPayload[account.accountId] = {
          natureCategory: value.natureCategory as Nature,
          functionLine: value.functionLine.trim() || null
        };
      }
      await api.put("/reports/ifrs18/operating-expense-mappings", {
        basis, allocations: allocationPayload, effectiveFrom,
        effectiveTo: effectiveTo || null, rationale
      });
      setNotice("Draft allocations saved. They are not applied to reports until independently approved.");
      setRationale("");
      await loadAll();
    } catch (e) {
      setError(extractErrorMessage(e));
    } finally {
      setSaving(false);
    }
  }

  async function savePolicy(event: FormEvent) {
    event.preventDefault();
    setSaving(true); setError(null); setNotice(null);
    try {
      await api.put("/reports/ifrs18/operating-expense-policies", {
        basis, effectiveFrom, effectiveTo: effectiveTo || null, rationale: policyRationale
      });
      setNotice("Company presentation policy draft saved. It is not effective until independently approved.");
      setPolicyRationale("");
      await loadAll();
    } catch (e) { setError(extractErrorMessage(e)); }
    finally { setSaving(false); }
  }

  async function approvePolicy(policyId: string) {
    setSaving(true); setError(null); setNotice(null);
    try {
      await api.post("/reports/ifrs18/operating-expense-policies/approve", { policyId });
      setNotice("Company operating-expense presentation policy approved.");
      await loadAll();
    } catch (e) { setError(extractErrorMessage(e)); }
    finally { setSaving(false); }
  }

  async function approve(mappingId: string) {
    setSaving(true);
    setError(null);
    setNotice(null);
    try {
      await api.post("/reports/ifrs18/operating-expense-mappings/approve", { mappingId });
      setNotice("Allocation approved.");
      await loadAll();
    } catch (e) {
      setError(extractErrorMessage(e));
    } finally {
      setSaving(false);
    }
  }

  const accountName = (accountId: string) =>
    primary.find(x => x.accountId === accountId)?.accountName ?? accountId;
  const accountCode = (accountId: string) =>
    primary.find(x => x.accountId === accountId)?.accountCode ?? "";

  return (
    <AppShell>
      <div className="flex flex-wrap items-center justify-between gap-3 mb-5">
        <div>
          <h1 className="text-2xl font-bold mb-1">IFRS 18 Operating Expenses</h1>
          <p className="text-slate-500">Govern expense-by-nature/function allocations and inspect ledger reconciliation.</p>
        </div>
        <Link href="/reports" className="btn-secondary">Back to Reporting & BI</Link>
      </div>

      {error && <div className="rounded border border-red-300 bg-red-50 text-red-800 p-3 mb-4">{error}</div>}
      {notice && <div className="rounded border border-emerald-300 bg-emerald-50 text-emerald-800 p-3 mb-4">{notice}</div>}

      <div className="card mb-5">
        <div className="flex flex-wrap items-center justify-between gap-3 mb-3">
          <div>
            <h2 className="font-semibold">Presentation policy and effective period</h2>
            <p className="text-xs text-slate-500 mt-1">Only expense accounts with an independently approved primary Operating classification are eligible.</p>
          </div>
          <button className="btn-secondary" onClick={() => void loadAll()} disabled={loading}>{loading ? "Loading…" : "Reload mappings"}</button>
        </div>
        <div className="grid grid-cols-1 md:grid-cols-4 gap-3">
          <label className="text-sm">Presentation basis
            <select className="input w-full mt-1" value={basis} onChange={e => setBasis(e.target.value as Basis)}>
              <option value="Nature">By nature</option>
              <option value="Function">By function</option>
              <option value="Mixed">Mixed</option>
            </select>
          </label>
          <label className="text-sm">Effective from
            <input className="input w-full mt-1" type="date" value={effectiveFrom} onChange={e => setEffectiveFrom(e.target.value)} />
          </label>
          <label className="text-sm">Effective to (optional)
            <input className="input w-full mt-1" type="date" value={effectiveTo} onChange={e => setEffectiveTo(e.target.value)} />
          </label>
          <div className="flex items-end">
            <button className="btn-secondary w-full" onClick={() => void loadReport()} disabled={loading || !effectiveFrom || (effectiveTo !== "" && effectiveTo < effectiveFrom)}>
              Preview period
            </button>
          </div>
        </div>
      </div>

      <form className="card mb-5" onSubmit={savePolicy}>
        <h2 className="font-semibold mb-2">Company-level presentation policy</h2>
        <p className="text-sm text-slate-600 mb-3">The method is a separately governed, effective-dated company policy. Account allocations cannot be prepared or reported as complete until an independently approved policy covers the reporting period.</p>
        <label className="block text-sm">Policy rationale
          <textarea className="input w-full mt-1 min-h-20" value={policyRationale} onChange={e => setPolicyRationale(e.target.value)}
            placeholder="Document why this presentation method provides the most useful structured summary for this entity." minLength={20} maxLength={2000} required />
        </label>
        <div className="flex justify-end mt-3">
          <button className="btn-primary" type="submit" disabled={saving || policyRationale.trim().length < 20 || !effectiveFrom || (effectiveTo !== "" && effectiveTo < effectiveFrom)}>Save policy draft</button>
        </div>
        <div className="overflow-x-auto mt-4"><table className="table-base">
          <thead><tr><th>Basis</th><th>Effective period</th><th>Rationale</th><th>Status</th><th>Action</th></tr></thead>
          <tbody>{policies.map(policy => <tr key={policy.id}>
            <td>{policy.basis}</td><td>{policy.effectiveFrom.slice(0, 10)} to {policy.effectiveTo?.slice(0, 10) ?? "open"}</td>
            <td className="max-w-md">{policy.rationale}</td><td>{policy.status}</td>
            <td>{policy.status === "Draft" ? <button type="button" className="btn-secondary" onClick={() => void approvePolicy(policy.id)} disabled={saving}>Approve</button> : policy.approvedBy ? "Approved" : "—"}</td>
          </tr>)}
          {policies.length === 0 && <tr><td colSpan={5} className="text-slate-500">No company-level operating-expense policy has been prepared.</td></tr>}</tbody>
        </table></div>
      </form>

      <form className="card mb-5" onSubmit={saveDrafts}>
        <div className="flex flex-wrap justify-between gap-3 mb-3">
          <div>
            <h2 className="font-semibold">Account allocation register</h2>
            <p className="text-xs text-slate-500 mt-1">{eligible.length} approved Operating expense account(s) remain unmapped for this effective period. Existing overlapping drafts and approvals are excluded from resubmission.</p>
          </div>
          <span className="text-xs text-slate-500">Drafts require independent approval</span>
        </div>
        <div className="overflow-x-auto">
          <table className="table-base">
            <thead><tr><th>Account</th><th>Nature category</th><th>Function line</th></tr></thead>
            <tbody>
              {eligible.map(account => (
                <tr key={account.accountId}>
                  <td><div className="font-medium">{account.accountCode} — {account.accountName}</div><div className="text-xs text-slate-500">Primary category: Operating · Approved</div></td>
                  <td>
                    <select className="input min-w-56" value={allocations[account.accountId]?.natureCategory ?? ""}
                      onChange={e => updateAllocation(account.accountId, { natureCategory: e.target.value as Nature })}>
                      <option value="">Select an expense nature…</option>
                      {NATURES.map(n => <option key={n.value} value={n.value}>{n.label}</option>)}
                    </select>
                  </td>
                  <td>
                    <input className="input min-w-56" value={allocations[account.accountId]?.functionLine ?? ""}
                      placeholder={basis === "Function" ? "Required, e.g. Cost of sales" : "Optional"}
                      onChange={e => updateAllocation(account.accountId, { functionLine: e.target.value })} />
                  </td>
                </tr>
              ))}
              {eligible.length === 0 && <tr><td colSpan={3} className="text-slate-500">No unmapped eligible expense accounts. Complete and independently approve the primary IFRS 18 Operating category mappings, or review the existing allocation register below.</td></tr>}
            </tbody>
          </table>
        </div>
        <label className="block text-sm mt-4">Accounting-policy rationale
          <textarea className="input w-full mt-1 min-h-24" value={rationale} onChange={e => setRationale(e.target.value)}
            placeholder="Explain why this method provides the most useful structured summary for the entity." required minLength={10} maxLength={2000} />
        </label>
        <div className="flex justify-end mt-3">
          <button className="btn-primary" type="submit" disabled={saving || loading || !policies.some(p => p.status === "Approved" && p.basis === basis && p.effectiveFrom.slice(0, 10) <= effectiveFrom && (!p.effectiveTo || p.effectiveTo.slice(0, 10) >= (effectiveTo || effectiveFrom))) || eligible.length === 0 ||
            eligible.some(x => !allocations[x.accountId]?.natureCategory) ||
            (basis === "Function" && eligible.some(x => !allocations[x.accountId]?.functionLine?.trim())) ||
            rationale.trim().length < 10 || (effectiveTo !== "" && effectiveTo < effectiveFrom)}>
            {saving ? "Saving…" : "Save allocation drafts"}
          </button>
        </div>
      </form>

      <div className="card mb-5">
        <h2 className="font-semibold mb-3">Approval register</h2>
        <div className="overflow-x-auto">
          <table className="table-base">
            <thead><tr><th>Account</th><th>Basis</th><th>Nature</th><th>Function line</th><th>Effective period</th><th>Status</th><th>Action</th></tr></thead>
            <tbody>
              {mappings.map(mapping => (
                <tr key={mapping.id}>
                  <td>{accountCode(mapping.accountId)} — {accountName(mapping.accountId)}</td>
                  <td>{mapping.basis}</td><td>{mapping.natureCategory}</td><td>{mapping.functionLine ?? "—"}</td>
                  <td>{mapping.effectiveFrom.slice(0, 10)} to {mapping.effectiveTo?.slice(0, 10) ?? "open"}</td>
                  <td>{mapping.status}</td>
                  <td>{mapping.status === "Draft" ? <button className="btn-secondary" type="button" onClick={() => void approve(mapping.id)} disabled={saving}>Approve</button> : mapping.approvedBy ? "Approved" : "—"}</td>
                </tr>
              ))}
              {mappings.length === 0 && <tr><td colSpan={7} className="text-slate-500">No expense presentation allocations have been prepared.</td></tr>}
            </tbody>
          </table>
        </div>
        <p className="text-xs text-slate-500 mt-3">The API enforces preparer/approver separation, effective-period overlap rules and company scope. A preparer cannot approve their own draft.</p>
      </div>

      {report && (
        <div className="card">
          <div className="flex flex-wrap items-start justify-between gap-3 mb-3">
            <div><h2 className="font-semibold">Operating-expense presentation preview</h2><p className="text-xs text-slate-500">{report.periodStart.slice(0, 10)} to {report.periodEnd.slice(0, 10)} · {report.currency} · {report.basis}</p></div>
            <span className={report.reconciled ? "text-sm font-semibold text-emerald-700" : "text-sm font-semibold text-amber-700"}>{report.reconciled ? "Reconciled" : "Incomplete / investigate"}</span>
          </div>
          <p className="text-sm mb-3">{report.status}</p>
          <div className="grid grid-cols-1 md:grid-cols-3 gap-3 mb-4">
            <div className="rounded bg-slate-50 p-3"><div className="text-xs text-slate-500">Operating expenses</div><div className="text-xl font-semibold">{Number(report.operatingExpenseTotal).toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 })}</div></div>
            <div className="rounded bg-slate-50 p-3"><div className="text-xs text-slate-500">Presentation difference</div><div className="text-xl font-semibold">{report.presentationDifference}</div></div>
            <div className="rounded bg-slate-50 p-3"><div className="text-xs text-slate-500">Nature disclosure difference</div><div className="text-xl font-semibold">{report.natureDisclosureDifference}</div></div>
          </div>
          <div className="grid grid-cols-1 lg:grid-cols-2 gap-4">
            <div><h3 className="font-semibold mb-2">Presentation lines</h3><table className="table-base"><thead><tr><th>Line</th><th className="text-right">Amount</th></tr></thead><tbody>
              {report.presentationLines.map((line: any) => <tr key={line.line}><td>{line.line}</td><td className="text-right">{Number(line.amount).toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 })}</td></tr>)}
            </tbody></table></div>
            <div><h3 className="font-semibold mb-2">Expense-by-nature disclosures</h3><table className="table-base"><thead><tr><th>Nature</th><th className="text-right">Amount</th></tr></thead><tbody>
              {report.natureDisclosures.map((line: any) => <tr key={line.nature}><td>{line.nature}</td><td className="text-right">{Number(line.amount).toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 })}</td></tr>)}
            </tbody></table></div>
          </div>
          <div className="mt-4"><h3 className="font-semibold mb-2">Nature-to-presentation-line reconciliation</h3><table className="table-base"><thead><tr><th>Nature</th><th>Presentation line</th><th className="text-right">Amount</th></tr></thead><tbody>
            {report.natureFunctionReconciliation.map((line: any, i: number) => <tr key={i}><td>{line.nature}</td><td>{line.presentationLine}</td><td className="text-right">{Number(line.amount).toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 })}</td></tr>)}
          </tbody></table></div>
          {report.unmappedAccounts.length > 0 && <div className="mt-4 rounded border border-amber-300 bg-amber-50 p-3"><h3 className="font-semibold mb-2">Unmapped / incomplete accounts</h3><ul className="list-disc pl-5 text-sm">{report.unmappedAccounts.map((x: string) => <li key={x}>{x}</li>)}</ul></div>}
          <p className="text-xs text-slate-500 mt-3">This operational preview is not a certified IFRS 18 financial statement or disclosure. Capitalised expenditure must be excluded from the expense population through the entity's approved ledger treatment and independently reviewed.</p>
        </div>
      )}
    </AppShell>
  );
}
