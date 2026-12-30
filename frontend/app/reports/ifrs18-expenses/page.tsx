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
  approvedBy: string | null;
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
  interestPaidCashFlowCategory?: string | null;
  interestReceivedCashFlowCategory?: string | null;
  dividendsReceivedCashFlowCategory?: string | null;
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
type Ias7CashFlowPolicy = {
  id: string; interestPaidCategory: string; interestReceivedCategory: string;
  dividendsReceivedCategory: string; dividendsPaidCategory: string;
  effectiveFrom: string; effectiveTo: string | null; rationale: string;
  evidenceReferences: string[]; status: string; preparedBy: string;
  approvedBy: string | null; approvedAt: string | null;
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
  const [interestPaidCashFlowCategory, setInterestPaidCashFlowCategory] = useState("");
  const [interestReceivedCashFlowCategory, setInterestReceivedCashFlowCategory] = useState("");
  const [dividendsReceivedCashFlowCategory, setDividendsReceivedCashFlowCategory] = useState("");
  const [mappings, setMappings] = useState<ExpenseMapping[]>([]);
  const [policies, setPolicies] = useState<ExpensePolicy[]>([]);
  const [ias7Policies, setIas7Policies] = useState<Ias7CashFlowPolicy[]>([]);
  const [ias7InterestPaid, setIas7InterestPaid] = useState("Financing");
  const [ias7InterestReceived, setIas7InterestReceived] = useState("Investing");
  const [ias7DividendsReceived, setIas7DividendsReceived] = useState("Investing");
  const [ias7DividendsPaid, setIas7DividendsPaid] = useState("Financing");
  const [ias7EffectiveFrom, setIas7EffectiveFrom] = useState("2026-01-01");
  const [ias7EffectiveTo, setIas7EffectiveTo] = useState("");
  const [ias7Rationale, setIas7Rationale] = useState("");
  const [ias7Evidence, setIas7Evidence] = useState("");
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
      const [primaryResult, mappingsResult, policiesResult, profilesResult, ias7PoliciesResult] = await Promise.all([
        api.get(`/reports/ifrs18/presentation-mappings?asOf=${effectiveFrom}`),
        api.get("/reports/ifrs18/operating-expense-mappings"),
        api.get("/reports/ifrs18/operating-expense-policies"),
        api.get("/reports/ifrs18/business-activities"),
        api.get("/reports/ias7/cash-flow-policies")
      ]);
      const primaryRows = primaryResult.data as PrimaryMapping[];
      const expenseRows = mappingsResult.data as ExpenseMapping[];
      const policyRows = policiesResult.data as ExpensePolicy[];
      const profileRows = profilesResult.data as BusinessActivityProfile[];
      setIas7Policies(ias7PoliciesResult.data as Ias7CashFlowPolicy[]);
      setPrimary(primaryRows);
      setPrimaryCategories(Object.fromEntries(primaryRows.map(x => [x.accountId, x.category ?? ""])));
      setActivityProfiles(profileRows);
      setPrimaryProfileId(current => profileRows.some(x =>
        x.id === current && x.status === "Approved" &&
        x.effectiveFrom.slice(0, 10) <= effectiveFrom &&
        (!x.effectiveTo || (effectiveTo !== "" && x.effectiveTo.slice(0, 10) >= effectiveTo))
      ) ? current : "");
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
      const investmentEvidenceReferences = investmentActivityEvidence.split(/[\n,;]/).map(x => x.trim()).filter(Boolean);
      const financingActivityEvidenceReferences = financingActivityEvidence.split(/[\n,;]/).map(x => x.trim()).filter(Boolean);
      if (investsInAssets === "yes" && investmentEvidenceReferences.length === 0)
        throw new Error("Provide board, strategy or other evidence references for the investment activity assessment.");
      if (providesFinancing === "yes" && financingActivityEvidenceReferences.length === 0)
        throw new Error("Provide evidence references for the financing-to-customers assessment.");
      await api.put("/reports/ifrs18/business-activities", {
        investsInAssetsAsMainBusinessActivity: investsInAssets === "yes",
        providesFinancingToCustomersAsMainBusinessActivity: providesFinancing === "yes",
        investmentActivityRationale, investmentActivityEvidenceReferences: investmentEvidenceReferences,
        financingActivityRationale, financingActivityEvidenceReferences,
        effectiveFrom, effectiveTo: effectiveTo || null,
        interestPaidCashFlowCategory: interestPaidCashFlowCategory || null,
        interestReceivedCashFlowCategory: interestReceivedCashFlowCategory || null,
        dividendsReceivedCashFlowCategory: dividendsReceivedCashFlowCategory || null
      });
      setNotice("Main-business-activity assessment draft saved. It is not effective until independently approved.");
      setInvestsInAssets(""); setProvidesFinancing("");
      setInvestmentActivityRationale(""); setInvestmentActivityEvidence("");
      setFinancingActivityRationale(""); setFinancingActivityEvidence("");
      setInterestPaidCashFlowCategory(""); setInterestReceivedCashFlowCategory(""); setDividendsReceivedCashFlowCategory("");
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

  async function saveIas7Policy(event: FormEvent) {
    event.preventDefault(); setSaving(true); setError(null); setNotice(null);
    try {
      const evidenceReferences = ias7Evidence.split(/[\n,;]/).map(x => x.trim()).filter(Boolean);
      if (evidenceReferences.length === 0) throw new Error("Provide at least one accounting-policy evidence reference.");
      await api.post("/reports/ias7/cash-flow-policies", {
        interestPaidCategory: ias7InterestPaid, interestReceivedCategory: ias7InterestReceived,
        dividendsReceivedCategory: ias7DividendsReceived, dividendsPaidCategory: ias7DividendsPaid,
        effectiveFrom: ias7EffectiveFrom, effectiveTo: ias7EffectiveTo || null,
        rationale: ias7Rationale, evidenceReferences
      });
      setNotice("IAS 7 cash-flow policy draft saved. It will not affect statements until independently approved.");
      setIas7Rationale(""); setIas7Evidence(""); await loadAll();
    } catch (e) { setError(extractErrorMessage(e)); }
    finally { setSaving(false); }
  }

  async function approveIas7Policy(policyId: string) {
    setSaving(true); setError(null); setNotice(null);
    try {
      await api.post("/reports/ias7/cash-flow-policies/approve", { policyId });
      setNotice("IAS 7 cash-flow policy independently approved."); await loadAll();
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
          <h1 className="text-2xl font-bold mb-1">IFRS 18 Reporting Configuration</h1>
          <p className="text-slate-500">Govern business-activity assessments, primary profit-or-loss classifications, and operating-expense disclosures.</p>
        </div>
        <Link href="/reports" className="btn-secondary">Back to Reporting & BI</Link>
      </div>

      {error && <div className="rounded border border-red-300 bg-red-50 text-red-800 p-3 mb-4">{error}</div>}
      {notice && <div className="rounded border border-emerald-300 bg-emerald-50 text-emerald-800 p-3 mb-4">{notice}</div>}

      <form className="card mb-5" onSubmit={saveIas7Policy}>
        <h2 className="font-semibold mb-1">IAS 7 interest and dividend cash-flow policy</h2>
        <p className="text-sm text-slate-600 mb-3">For reporting periods before IFRS 18 applies, record the entity's consistent IAS 7 classification choices. A prepared policy is not used until approved by a different user.</p>
        <div className="grid grid-cols-1 md:grid-cols-4 gap-3">
          <label className="text-sm">Interest paid<select className="input w-full mt-1" value={ias7InterestPaid} onChange={e => setIas7InterestPaid(e.target.value)}><option value="Operating">Operating</option><option value="Financing">Financing</option></select></label>
          <label className="text-sm">Interest received<select className="input w-full mt-1" value={ias7InterestReceived} onChange={e => setIas7InterestReceived(e.target.value)}><option value="Operating">Operating</option><option value="Investing">Investing</option></select></label>
          <label className="text-sm">Dividends received<select className="input w-full mt-1" value={ias7DividendsReceived} onChange={e => setIas7DividendsReceived(e.target.value)}><option value="Operating">Operating</option><option value="Investing">Investing</option></select></label>
          <label className="text-sm">Dividends paid<select className="input w-full mt-1" value={ias7DividendsPaid} onChange={e => setIas7DividendsPaid(e.target.value)}><option value="Operating">Operating</option><option value="Financing">Financing</option></select></label>
          <label className="text-sm">Effective from<input className="input w-full mt-1" type="date" value={ias7EffectiveFrom} onChange={e => setIas7EffectiveFrom(e.target.value)} required /></label>
          <label className="text-sm">Effective to (optional)<input className="input w-full mt-1" type="date" value={ias7EffectiveTo} onChange={e => setIas7EffectiveTo(e.target.value)} /></label>
          <label className="text-sm md:col-span-2">Policy rationale<textarea className="input w-full mt-1 min-h-20" value={ias7Rationale} onChange={e => setIas7Rationale(e.target.value)} minLength={10} maxLength={2000} required /></label>
          <label className="text-sm md:col-span-4">Evidence references<textarea className="input w-full mt-1 min-h-16" value={ias7Evidence} onChange={e => setIas7Evidence(e.target.value)} placeholder="Board-approved policy, accounting memo or approval reference; separate entries with commas or new lines." required /></label>
        </div>
        <div className="mt-3 flex justify-end"><button className="btn-primary" type="submit" disabled={saving || !ias7EffectiveFrom || (ias7EffectiveTo !== "" && ias7EffectiveTo < ias7EffectiveFrom)}>{saving ? "Saving…" : "Prepare IAS 7 policy"}</button></div>
      </form>

      <div className="card mb-5">
        <h2 className="font-semibold mb-3">IAS 7 policy approval register</h2>
        <div className="overflow-x-auto"><table className="table-base">
          <thead><tr><th>Effective period</th><th>Interest paid</th><th>Interest received</th><th>Dividends received</th><th>Dividends paid</th><th>Status</th><th>Action</th></tr></thead>
          <tbody>
            {ias7Policies.map(policy => <tr key={policy.id}>
              <td>{policy.effectiveFrom.slice(0, 10)} to {policy.effectiveTo?.slice(0, 10) ?? "open"}</td>
              <td>{policy.interestPaidCategory}</td><td>{policy.interestReceivedCategory}</td><td>{policy.dividendsReceivedCategory}</td><td>{policy.dividendsPaidCategory}</td>
              <td>{policy.status}</td><td>{policy.status === "Draft" ? <button className="btn-secondary" type="button" onClick={() => void approveIas7Policy(policy.id)} disabled={saving}>Approve</button> : policy.approvedBy ? "Approved" : "—"}</td>
            </tr>)}
            {ias7Policies.length === 0 && <tr><td colSpan={7} className="text-slate-500">No IAS 7 cash-flow policies have been prepared.</td></tr>}
          </tbody>
        </table></div>
        <p className="text-xs text-slate-500 mt-3">The API enforces permitted categories, effective-period overlap rules, company scope, evidence references and preparer/approver separation. Reports fail closed when a pre-IFRS 18 period has no effective approved policy.</p>
      </div>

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

      <form className="card mb-5" onSubmit={saveActivityProfile}>
        <h2 className="font-semibold mb-1">Main-business-activity assessment</h2>
        <p className="text-sm text-slate-600 mb-3">Record the entity's explicit IFRS 18 assessment of whether investing in assets or providing financing to customers is a main business activity. Affirmative assessments require evidence references. Drafts require independent approval.</p>
        <div className="grid grid-cols-1 md:grid-cols-2 gap-3">
          <label className="text-sm">Does the entity invest in assets as a main business activity?
            <select className="input w-full mt-1" value={investsInAssets} onChange={e => setInvestsInAssets(e.target.value as "yes" | "no" | "")} required>
              <option value="">Select yes or no…</option><option value="yes">Yes</option><option value="no">No</option>
            </select>
          </label>
          <label className="text-sm">Does the entity provide financing to customers as a main business activity?
            <select className="input w-full mt-1" value={providesFinancing} onChange={e => setProvidesFinancing(e.target.value as "yes" | "no" | "")} required>
              <option value="">Select yes or no…</option><option value="yes">Yes</option><option value="no">No</option>
            </select>
          </label>
          <label className="text-sm">Investment activity rationale
            <textarea className="input w-full mt-1 min-h-20" value={investmentActivityRationale} onChange={e => setInvestmentActivityRationale(e.target.value)} minLength={10} maxLength={2000} required />
          </label>
          <label className="text-sm">Investment activity evidence references
            <textarea className="input w-full mt-1 min-h-20" value={investmentActivityEvidence} onChange={e => setInvestmentActivityEvidence(e.target.value)} placeholder="Separate references with commas or new lines." />
          </label>
          <label className="text-sm">Financing activity rationale
            <textarea className="input w-full mt-1 min-h-20" value={financingActivityRationale} onChange={e => setFinancingActivityRationale(e.target.value)} minLength={10} maxLength={2000} required />
          </label>
          <label className="text-sm">Financing activity evidence references
            <textarea className="input w-full mt-1 min-h-20" value={financingActivityEvidence} onChange={e => setFinancingActivityEvidence(e.target.value)} placeholder="Separate references with commas or new lines." />
          </label>
        </div>
        {(investsInAssets === "yes" || providesFinancing === "yes") && (
          <div className="mt-4 rounded-lg border border-slate-200 p-3 space-y-3">
            <div>
              <h3 className="font-medium text-sm">IAS 7 interest and dividend cash-flow policy choices</h3>
              <p className="text-xs text-slate-500">When the related IFRS 18 profit-or-loss items are split across categories, select one category for all related cash flows. Leave blank to derive the category where the related items have one consistent presentation category. Dividends paid remain financing.</p>
            </div>
            <div className="grid grid-cols-1 md:grid-cols-3 gap-3">
              <label className="text-sm">Interest paid
                <select className="input w-full mt-1" value={interestPaidCashFlowCategory} onChange={e => setInterestPaidCashFlowCategory(e.target.value)}>
                  <option value="">Derive from related P&L</option><option value="Operating">Operating</option><option value="Investing">Investing</option><option value="Financing">Financing</option>
                </select>
              </label>
              <label className="text-sm">Interest received
                <select className="input w-full mt-1" value={interestReceivedCashFlowCategory} onChange={e => setInterestReceivedCashFlowCategory(e.target.value)}>
                  <option value="">Derive from related P&L</option><option value="Operating">Operating</option><option value="Investing">Investing</option><option value="Financing">Financing</option>
                </select>
              </label>
              <label className="text-sm">Dividends received
                <select className="input w-full mt-1" value={dividendsReceivedCashFlowCategory} onChange={e => setDividendsReceivedCashFlowCategory(e.target.value)}>
                  <option value="">Derive from related P&L</option><option value="Operating">Operating</option><option value="Investing">Investing</option><option value="Financing">Financing</option>
                </select>
              </label>
            </div>
          </div>
        )}
        <div className="flex justify-end mt-3">
          <button className="btn-primary" type="submit" disabled={saving || !investsInAssets || !providesFinancing || investmentActivityRationale.trim().length < 10 || financingActivityRationale.trim().length < 10}>
            Save assessment draft
          </button>
        </div>
      </form>

      <div className="card mb-5">
        <h2 className="font-semibold mb-2">Main-business-activity approval register</h2>
        <div className="overflow-x-auto">
          <table className="table-base">
            <thead><tr><th>Effective period</th><th>Invests in assets</th><th>Provides financing</th><th>Rationale and evidence</th><th>Status</th><th>Action</th></tr></thead>
            <tbody>{activityProfiles.map(profile => (
              <tr key={profile.id}>
                <td>{profile.effectiveFrom.slice(0, 10)} to {profile.effectiveTo?.slice(0, 10) ?? "open"}</td>
                <td>{profile.investsInAssetsAsMainBusinessActivity ? "Yes" : "No"}</td>
                <td>{profile.providesFinancingToCustomersAsMainBusinessActivity ? "Yes" : "No"}</td>
                <td>
                  <details>
                    <summary className="cursor-pointer text-blue-700">Review assessment basis</summary>
                    <div className="mt-2 space-y-2 text-xs whitespace-normal min-w-64">
                      <div><strong>Investment rationale:</strong> {profile.investmentActivityRationale}</div>
                      <div><strong>Investment evidence:</strong> {profile.investmentActivityEvidenceReferences.join("; ") || "None supplied"}</div>
                      <div><strong>Financing rationale:</strong> {profile.financingActivityRationale}</div>
                      <div><strong>Financing evidence:</strong> {profile.financingActivityEvidenceReferences.join("; ") || "None supplied"}</div>
                      <div><strong>Interest paid cash-flow policy:</strong> {profile.interestPaidCashFlowCategory || "Derive from related P&L category"}</div>
                      <div><strong>Interest received cash-flow policy:</strong> {profile.interestReceivedCashFlowCategory || "Derive from related P&L category"}</div>
                      <div><strong>Dividends received cash-flow policy:</strong> {profile.dividendsReceivedCashFlowCategory || "Derive from related P&L category"}</div>
                    </div>
                  </details>
                </td>
                <td>{profile.status}</td>
                <td>{profile.status === "Draft" ? <button className="btn-secondary" type="button" onClick={() => void approveActivityProfile(profile.id)} disabled={saving}>Approve</button> : profile.approvedBy ? "Approved" : "—"}</td>
              </tr>
            ))}
            {activityProfiles.length === 0 && <tr><td colSpan={6} className="text-slate-500">No main-business-activity assessment has been prepared for this company.</td></tr>}</tbody>
          </table>
        </div>
        <p className="text-xs text-slate-500 mt-3">The assessment is contextual evidence. It does not automatically classify income or expense accounts.</p>
      </div>

      <form className="card mb-5" onSubmit={savePrimaryDrafts}>
        <h2 className="font-semibold mb-1">Primary IFRS 18 profit-or-loss classifications</h2>
        <p className="text-sm text-slate-600 mb-3">{primaryEligible.length} income or expense account(s) have no active mapping for the selected effective date. Map each account explicitly; drafts are not used in reports until independently approved.</p>
        <label className="block text-sm mb-3">Link these mappings to an approved main-business-activity assessment
          <select className="input w-full mt-1" value={primaryProfileId} onChange={e => setPrimaryProfileId(e.target.value)}>
            <option value="">No profile link — B41 affected-item attribution may remain incomplete</option>
            {eligibleActivityProfiles.map(profile => (
              <option key={profile.id} value={profile.id}>
                {profile.effectiveFrom.slice(0, 10)} to {profile.effectiveTo?.slice(0, 10) ?? "open"} ·
                {profile.investsInAssetsAsMainBusinessActivity ? " invests in assets" : " does not invest in assets"} ·
                {profile.providesFinancingToCustomersAsMainBusinessActivity ? " provides financing" : " does not provide financing"}
              </option>
            ))}
          </select>
        </label>
        <div className="overflow-x-auto">
          <table className="table-base">
            <thead><tr><th>Account</th><th>IFRS 18 category</th></tr></thead>
            <tbody>
              {primaryEligible.map(account => (
                <tr key={account.accountId}>
                  <td>{account.accountCode} — {account.accountName}</td>
                  <td>
                    <select className="input min-w-56" value={primaryCategories[account.accountId] ?? ""}
                      onChange={e => updatePrimaryCategory(account.accountId, e.target.value)}>
                      <option value="">Select category…</option>
                      {PRIMARY_CATEGORIES.map(category => <option key={category.value} value={category.value}>{category.label}</option>)}
                    </select>
                  </td>
                </tr>
              ))}
              {primaryEligible.length === 0 && <tr><td colSpan={2} className="text-slate-500">No unmapped income or expense accounts for this effective date. Review the approval register below.</td></tr>}
            </tbody>
          </table>
        </div>
        <label className="block text-sm mt-4">Classification rationale
          <textarea className="input w-full mt-1 min-h-20" value={primaryMappingRationale} onChange={e => setPrimaryMappingRationale(e.target.value)} minLength={10} maxLength={2000} required
            placeholder="Explain the entity-specific accounting judgement supporting the selected IFRS 18 categories." />
        </label>
        <div className="flex justify-end mt-3">
          <button className="btn-primary" type="submit" disabled={saving || loading || primaryEligible.length === 0 ||
            !primaryEligible.some(x => !!primaryCategories[x.accountId]) || primaryMappingRationale.trim().length < 10}>
            Save primary classification drafts
          </button>
        </div>
      </form>

      <div className="card mb-5">
        <h2 className="font-semibold mb-2">Primary classification approval register</h2>
        <div className="overflow-x-auto">
          <table className="table-base">
            <thead><tr><th>Account</th><th>Category</th><th>Business-activity profile</th><th>Rationale</th><th>Effective period</th><th>Status</th><th>Action</th></tr></thead>
            <tbody>{primary.filter(x => !!x.mappingStatus).map(mapping => (
              <tr key={mapping.mappingId ?? mapping.accountId}>
                <td>{mapping.accountCode} — {mapping.accountName}</td>
                <td>{PRIMARY_CATEGORIES.find(x => x.value === mapping.category)?.label ?? mapping.category}</td>
                <td>{mapping.businessActivityProfileId ? activityProfiles.find(x => x.id === mapping.businessActivityProfileId)?.effectiveFrom.slice(0, 10) ?? mapping.businessActivityProfileId : "Not linked"}</td>
                <td className="max-w-sm whitespace-normal">{mapping.rationale ?? "—"}</td>
                <td>{mapping.effectiveFrom?.slice(0, 10) ?? "—"} to {mapping.effectiveTo?.slice(0, 10) ?? "open"}</td>
                <td>{mapping.mappingStatus}</td>
                <td>{mapping.mappingStatus === "Draft" && mapping.mappingId
                  ? <button className="btn-secondary" type="button" onClick={() => void approvePrimaryMapping(mapping.mappingId!)} disabled={saving}>Approve</button>
                  : mapping.approvedBy ? "Approved" : "—"}</td>
              </tr>
            ))}
            {!primary.some(x => !!x.mappingStatus) && <tr><td colSpan={7} className="text-slate-500">No primary account classifications have been prepared for this effective date.</td></tr>}</tbody>
          </table>
        </div>
        <p className="text-xs text-slate-500 mt-3">For IFRS 18 B41 disclosure, changed account mappings must reference the previous and current approved activity-profile IDs. Unlinked category changes are not attributed automatically.</p>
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
