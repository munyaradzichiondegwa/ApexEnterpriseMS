"use client";

import { useEffect, useState } from "react";
import AppShell from "@/components/AppShell";
import { api, extractErrorMessage } from "@/lib/api";
import { useAuth } from "@/lib/auth";

export default function GrantsPage() {
  const { user } = useAuth();
  const [tab, setTab] = useState<"grants" | "beneficiaries" | "oversight">("grants");
  const [grants, setGrants] = useState<any[]>([]);
  const [beneficiaries, setBeneficiaries] = useState<any[]>([]);
  const [selectedGrant, setSelectedGrant] = useState<any>(null);
  const [budgetVsActual, setBudgetVsActual] = useState<any[]>([]);
  const [budgetPeriodBasis, setBudgetPeriodBasis] = useState<string>("");
  const [budgetPeriodComparable, setBudgetPeriodComparable] = useState<boolean>(false);
  const [accounts, setAccounts] = useState<any[]>([]);
  const [costCentres, setCostCentres] = useState<any[]>([]);
  const [subAwards, setSubAwards] = useState<any[]>([]);
  const [selectedSubAwardId, setSelectedSubAwardId] = useState("");
  const [closeout, setCloseout] = useState<any>(null);
  const [donorReport, setDonorReport] = useState<any>(null);
  const [budgetForm, setBudgetForm] = useState({ glAccountId: "", costCentreId: "", year: new Date().getFullYear(), month: "", amount: 0 });
  const [subAwardForm, setSubAwardForm] = useState({ subAwardeeName: "", vendorId: "", amount: 0, currency: "", startDate: "", endDate: "", reportingRequirements: "" });
  const [disbursementAmount, setDisbursementAmount] = useState(0);
  const [disbursementDate, setDisbursementDate] = useState(new Date().toISOString().slice(0,10));
  const [distributionForm, setDistributionForm] = useState({ beneficiaryId: "", distributionDate: new Date().toISOString().slice(0,10), itemsOrServices: "", quantity: 1 });
  const [reportPeriod, setReportPeriod] = useState({ from: new Date(new Date().getFullYear(),0,1).toISOString().slice(0,10), to: new Date().toISOString().slice(0,10) });
  const [closeoutForm, setCloseoutForm] = useState({ allExpendituresPosted: false, subAwardsClosed: false, indirectCostCalculated: false, finalReportGenerated: false, surplusAmount: "", surplusDisposition: "" });
  const [error, setError] = useState<string | null>(null);
  const [msg, setMsg] = useState<string | null>(null);
  const [newGrant, setNewGrant] = useState({
    grantNo: "", title: "", donorCustomerId: "", awardAmount: 0, currency: user?.functionalCurrency ?? "",
    startDate: "", endDate: "", indirectCostRatePct: 10, restrictionsJson: "{}", enforceRestriction: true,
  });
  const [newBeneficiary, setNewBeneficiary] = useState({ name: "", idNo: "", location: "", gender: "", vulnerabilityCategory: "" });

  function load() {
    api.get("/grants").then((r) => setGrants(r.data)).catch((e) => setError(extractErrorMessage(e)));
    api.get("/grants/beneficiaries").then((r) => setBeneficiaries(r.data)).catch(() => {});
    api.get("/gl/accounts").then((r) => setAccounts(r.data.filter((x:any)=>x.isActive))).catch(() => {});
    api.get("/gl/cost-centres").then((r) => setCostCentres(r.data.filter((x:any)=>x.isActive))).catch(() => setCostCentres([]));
  }
  useEffect(load, []);
  useEffect(() => {
    if (!newGrant.currency && user?.functionalCurrency)
      setNewGrant(current => ({ ...current, currency: user.functionalCurrency! }));
  }, [newGrant.currency, user?.functionalCurrency]);

  async function createGrant(e: React.FormEvent) {
    e.preventDefault();
    try {
      await api.post("/grants", newGrant);
      setMsg("Grant created.");
      load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function createBeneficiary(e: React.FormEvent) {
    e.preventDefault();
    try {
      await api.post("/grants/beneficiaries", newBeneficiary);
      setMsg("Beneficiary registered.");
      load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function loadGrantBudgetPeriod(grant: any) {
    const response = await api.get(`/reports/budget-performance/grants/${grant.id}/period`, {
      params: { from: reportPeriod.from, to: reportPeriod.to }
    });
    setBudgetVsActual((response.data.lines || []).map((line: any) => ({
      ...line,
      percentConsumed: line.budget === 0 ? 0 : Number(((line.actual / line.budget) * 100).toFixed(2))
    })));
    setBudgetPeriodBasis(response.data.basisNote || "");
    setBudgetPeriodComparable(Boolean(response.data.comparable));
  }

  async function viewGrant(grant: any) {
    setSelectedGrant(grant);
    try {
      const [_, awards] = await Promise.all([
        loadGrantBudgetPeriod(grant),
        api.get(`/grants/${grant.id}/sub-awards`)
      ]);
      setSubAwards(awards.data);
      setSelectedSubAwardId(awards.data[0]?.id || "");
      setCloseout(null); setDonorReport(null);
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function saveBudgetLine(e: React.FormEvent) {
    e.preventDefault(); if (!selectedGrant) return;
    try {
      await api.post(`/grants/${selectedGrant.id}/budget-lines`, { glAccountId: budgetForm.glAccountId, year: budgetForm.year, month: budgetForm.month ? Number(budgetForm.month) : null, amount: budgetForm.amount, costCentreId: budgetForm.costCentreId || null });
      setBudgetForm({...budgetForm,glAccountId:"",costCentreId:"",amount:0});
      await viewGrant(selectedGrant); setMsg("Grant budget line saved.");
    } catch(err) { setError(extractErrorMessage(err)); }
  }

  async function createSubAward(e: React.FormEvent) {
    e.preventDefault(); if(!selectedGrant) return;
    try {
      await api.post(`/grants/${selectedGrant.id}/sub-awards`, {...subAwardForm,vendorId:subAwardForm.vendorId||null});
      setSubAwardForm({subAwardeeName:"",vendorId:"",amount:0,currency:"",startDate:"",endDate:"",reportingRequirements:""});
      await viewGrant(selectedGrant); setMsg("Sub-award created.");
    } catch(err) { setError(extractErrorMessage(err)); }
  }

  async function recordDisbursement(e: React.FormEvent) {
    e.preventDefault(); if(!selectedSubAwardId) return;
    try {
      await api.post(`/grants/sub-awards/${selectedSubAwardId}/disbursements`,{amount:disbursementAmount,date:disbursementDate,apPaymentId:null});
      setDisbursementAmount(0); await viewGrant(selectedGrant); setMsg("Sub-award disbursement recorded.");
    } catch(err) { setError(extractErrorMessage(err)); }
  }

  async function createDistribution(e: React.FormEvent) {
    e.preventDefault(); if(!selectedGrant) return;
    try {
      await api.post(`/grants/${selectedGrant.id}/distributions`,distributionForm);
      setDistributionForm({...distributionForm,itemsOrServices:"",quantity:1}); setMsg("Beneficiary distribution recorded.");
    } catch(err) { setError(extractErrorMessage(err)); }
  }

  async function startCloseout() {
    if(!selectedGrant) return;
    try {
      const checklist=(await api.post(`/grants/${selectedGrant.id}/closeout/initiate`)).data;
      setCloseout(checklist);
      setCloseoutForm({
        allExpendituresPosted:checklist.allExpendituresPosted,
        subAwardsClosed:checklist.subAwardsClosed,
        indirectCostCalculated:checklist.indirectCostCalculated,
        finalReportGenerated:checklist.finalDonorReportGenerated,
        surplusAmount:checklist.surplusAmount==null?"":String(checklist.surplusAmount),
        surplusDisposition:checklist.surplusDisposition||""
      });
    }
    catch(err) { setError(extractErrorMessage(err)); }
  }

  async function saveCloseout() {
    if(!closeout) return;
    try {
      const result=await api.put(`/grants/closeout/${closeout.id}`,{...closeoutForm,surplusAmount:closeoutForm.surplusAmount===""?null:Number(closeoutForm.surplusAmount)});
      setCloseout(result.data); setCloseoutForm({...closeoutForm,surplusAmount:result.data.surplusAmount==null?"":String(result.data.surplusAmount),surplusDisposition:result.data.surplusDisposition||""}); setMsg(result.data.acknowledgedAt?"Grant closeout independently acknowledged and grant closed.":"Grant closeout checklist updated. A different user must complete the final acknowledgement.");
    } catch(err) { setError(extractErrorMessage(err)); }
  }

  async function generateDonorReport() {
    if(!selectedGrant) return;
    try { setDonorReport((await api.get(`/grants/${selectedGrant.id}/donor-report?from=${encodeURIComponent(reportPeriod.from)}&to=${encodeURIComponent(reportPeriod.to)}`)).data); }
    catch(err) { setError(extractErrorMessage(err)); }
  }

  const fmt = (n: number) => (n ?? 0).toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 });

  return (
    <AppShell>
      <h1 className="text-2xl font-bold mb-1">Grants, Donors & NGO Management</h1>
      <p className="text-slate-500 mb-6">Grant budgets with restriction enforcement, indirect cost recovery, sub-awards, and beneficiary tracking.</p>
      {error && <div className="text-sm text-red-600 mb-4">{error}</div>}
      {msg && <div className="text-sm text-brand-700 bg-brand-50 border border-brand-200 rounded-lg px-3 py-2 mb-4">{msg}</div>}

      <div className="flex gap-2 mb-6">
        <button className={tab === "grants" ? "btn-primary" : "btn-secondary"} onClick={() => setTab("grants")}>Grants</button>
        <button className={tab === "beneficiaries" ? "btn-primary" : "btn-secondary"} onClick={() => setTab("beneficiaries")}>Beneficiaries</button>
        <button className={tab === "oversight" ? "btn-primary" : "btn-secondary"} onClick={() => setTab("oversight")}>Sub-awards &amp; Closeout</button>
      </div>

      {tab === "grants" && (
        <div className="grid grid-cols-1 lg:grid-cols-3 gap-6">
          <div className="lg:col-span-2 space-y-6">
            <div className="card overflow-x-auto">
              <table className="table-base">
                <thead><tr><th>Grant #</th><th>Title</th><th>Award Amount</th><th>Status</th><th></th></tr></thead>
                <tbody>
                  {grants.map((g) => (
                    <tr key={g.id} className="cursor-pointer hover:bg-slate-50">
                      <td className="font-mono">{g.grantNo}</td><td>{g.title}</td><td className="text-right">{fmt(g.awardAmount)} {g.currency}</td><td>{g.status}</td>
                      <td><button className="btn-secondary text-xs" onClick={() => viewGrant(g)}>Budget vs Actual</button></td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            {selectedGrant && (
              <div className="card overflow-x-auto space-y-4">
                <h2 className="font-semibold mb-3">Period Budget vs Actual — {selectedGrant.title}</h2>
                <div className="grid grid-cols-1 md:grid-cols-3 gap-2 items-end border-b pb-3">
                  <div><label className="label">Period from</label><input className="input" type="date" value={reportPeriod.from} onChange={e=>setReportPeriod({...reportPeriod,from:e.target.value})}/></div>
                  <div><label className="label">Period to</label><input className="input" type="date" value={reportPeriod.to} onChange={e=>setReportPeriod({...reportPeriod,to:e.target.value})}/></div>
                  <button type="button" className="btn-secondary" onClick={()=>loadGrantBudgetPeriod(selectedGrant).catch(e=>setError(extractErrorMessage(e)))}>Refresh period report</button>
                </div>
                <p className={budgetPeriodComparable ? "text-sm text-emerald-700" : "text-sm text-amber-700"}>{budgetPeriodComparable ? "Comparable period budget and actuals." : "Comparison limitations: "}{budgetPeriodBasis}</p>
                <form onSubmit={saveBudgetLine} className="grid grid-cols-1 md:grid-cols-4 gap-2 border-b pb-4">
                  <div><label className="label">GL account</label><select className="input" required value={budgetForm.glAccountId} onChange={e=>setBudgetForm({...budgetForm,glAccountId:e.target.value})}><option value="">Select account</option>{accounts.map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div>
                  <div><label className="label">Cost centre (optional)</label><select className="input" value={budgetForm.costCentreId} onChange={e=>setBudgetForm({...budgetForm,costCentreId:e.target.value})}><option value="">Unallocated</option>{costCentres.map(c=><option key={c.id} value={c.id}>{c.code} — {c.name}</option>)}</select></div>
                  <div><label className="label">Year</label><input className="input" type="number" value={budgetForm.year} onChange={e=>setBudgetForm({...budgetForm,year:Number(e.target.value)})}/></div>
                  <div><label className="label">Month (optional)</label><input className="input" type="number" min="1" max="12" value={budgetForm.month} onChange={e=>setBudgetForm({...budgetForm,month:e.target.value})}/></div>
                  <div><label className="label">Budget amount</label><input className="input" type="number" min="0" step="0.01" value={budgetForm.amount} onChange={e=>setBudgetForm({...budgetForm,amount:Number(e.target.value)})}/></div>
                  <button className="btn-primary md:col-span-4">Add budget line</button>
                </form>
                <table className="table-base">
                  <thead><tr><th>Cost centre</th><th>Account</th><th>Budget</th><th>Actual</th><th>Variance</th><th>% Used</th></tr></thead>
                  <tbody>
                    {budgetVsActual.map((l: any, i: number) => (
                      <tr key={i} className={l.overBudget ? "bg-red-50" : ""}>
                        <td>{l.dimensionName || "Unallocated"}</td><td>{l.accountName}</td><td className="text-right">{fmt(l.budget)}</td><td className="text-right">{fmt(l.actual)}</td>
                        <td className="text-right">{fmt(l.variance)}</td><td className={`text-right ${l.overBudget ? "text-red-600 font-medium" : ""}`}>{l.percentConsumed}%</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </div>
          <form onSubmit={createGrant} className="card space-y-3 h-fit">
            <h2 className="font-semibold">New Grant</h2>
            <div><label className="label">Grant No</label><input className="input" required value={newGrant.grantNo} onChange={(e) => setNewGrant({ ...newGrant, grantNo: e.target.value })} /></div>
            <div><label className="label">Title</label><input className="input" required value={newGrant.title} onChange={(e) => setNewGrant({ ...newGrant, title: e.target.value })} /></div>
            <div><label className="label">Donor (Customer ID)</label><input className="input" required value={newGrant.donorCustomerId} onChange={(e) => setNewGrant({ ...newGrant, donorCustomerId: e.target.value })} /></div>
            <div><label className="label">Award Amount</label><input className="input" type="number" required value={newGrant.awardAmount} onChange={(e) => setNewGrant({ ...newGrant, awardAmount: Number(e.target.value) })} /></div>
            <div className="grid grid-cols-2 gap-2">
              <div><label className="label">Start Date</label><input className="input" type="date" required value={newGrant.startDate} onChange={(e) => setNewGrant({ ...newGrant, startDate: e.target.value })} /></div>
              <div><label className="label">End Date</label><input className="input" type="date" required value={newGrant.endDate} onChange={(e) => setNewGrant({ ...newGrant, endDate: e.target.value })} /></div>
            </div>
            <div><label className="label">Indirect Cost Rate %</label><input className="input" type="number" value={newGrant.indirectCostRatePct} onChange={(e) => setNewGrant({ ...newGrant, indirectCostRatePct: Number(e.target.value) })} /></div>
            <div className="flex items-center gap-2">
              <input type="checkbox" checked={newGrant.enforceRestriction} onChange={(e) => setNewGrant({ ...newGrant, enforceRestriction: e.target.checked })} />
              <label className="text-sm">Block postings that exceed budget</label>
            </div>
            <button className="btn-primary w-full">Create Grant</button>
          </form>
        </div>
      )}

      {tab === "oversight" && (
        <div className="space-y-6">
          <section className="card space-y-3">
            <div><label className="label">Select grant</label><select className="input max-w-xl" value={selectedGrant?.id||""} onChange={e=>{const g=grants.find(x=>x.id===e.target.value);if(g)void viewGrant(g);}}><option value="">Select a grant to manage</option>{grants.map(g=><option key={g.id} value={g.id}>{g.grantNo} — {g.title}</option>)}</select></div>
            {!selectedGrant&&<p className="text-sm text-slate-500">Select a grant to manage sub-awards, disbursements, beneficiary distributions and closeout.</p>}
          </section>
          {selectedGrant&&<>
            <div className="grid grid-cols-1 xl:grid-cols-2 gap-6">
              <form onSubmit={createSubAward} className="card space-y-3">
                <h2 className="font-semibold">Create sub-award — {selectedGrant.grantNo}</h2>
                <div><label className="label">Sub-awardee</label><input className="input" required value={subAwardForm.subAwardeeName} onChange={e=>setSubAwardForm({...subAwardForm,subAwardeeName:e.target.value})}/></div>
                <div><label className="label">Vendor ID (optional)</label><input className="input" value={subAwardForm.vendorId} onChange={e=>setSubAwardForm({...subAwardForm,vendorId:e.target.value})}/></div>
                <div className="grid grid-cols-2 gap-2"><div><label className="label">Amount</label><input className="input" type="number" min="0.01" step="0.01" required value={subAwardForm.amount} onChange={e=>setSubAwardForm({...subAwardForm,amount:Number(e.target.value)})}/></div><div><label className="label">Currency</label><select className="input" value={subAwardForm.currency} onChange={e=>setSubAwardForm({...subAwardForm,currency:e.target.value})}><option value="">Use grant currency</option><option>USD</option><option>ZWG</option><option>ZWL</option></select></div></div>
                <div className="grid grid-cols-2 gap-2"><div><label className="label">Start</label><input className="input" type="date" required value={subAwardForm.startDate} onChange={e=>setSubAwardForm({...subAwardForm,startDate:e.target.value})}/></div><div><label className="label">End</label><input className="input" type="date" required value={subAwardForm.endDate} onChange={e=>setSubAwardForm({...subAwardForm,endDate:e.target.value})}/></div></div>
                <div><label className="label">Reporting requirements</label><textarea className="input" rows={2} value={subAwardForm.reportingRequirements} onChange={e=>setSubAwardForm({...subAwardForm,reportingRequirements:e.target.value})}/></div>
                <button className="btn-primary w-full">Create sub-award</button>
              </form>
              <section className="card space-y-3">
                <h2 className="font-semibold">Sub-award register</h2>
                <div className="overflow-x-auto"><table className="table-base"><thead><tr><th>Sub-awardee</th><th>Amount</th><th>Disbursed</th><th>Status</th></tr></thead><tbody>{subAwards.map(s=><tr key={s.id}><td>{s.subAwardeeName}</td><td>{Number(s.amount).toFixed(2)} {s.currency}</td><td>{Number(s.totalDisbursed).toFixed(2)}</td><td>{s.status}</td></tr>)}</tbody></table></div>
                <form onSubmit={recordDisbursement} className="border-t pt-3 space-y-2"><label className="label">Record disbursement against sub-award</label><select className="input" required value={selectedSubAwardId} onChange={e=>setSelectedSubAwardId(e.target.value)}><option value="">Select sub-award</option>{subAwards.filter(s=>s.status==="Active"&&s.totalDisbursed<s.amount).map(s=><option key={s.id} value={s.id}>{s.subAwardeeName} — remaining {(s.amount-s.totalDisbursed).toFixed(2)} {s.currency}</option>)}</select><div><label className="label">Disbursement date</label><input className="input" type="date" required value={disbursementDate} onChange={e=>setDisbursementDate(e.target.value)}/></div><input className="input" type="number" min="0.01" step="0.01" required value={disbursementAmount} onChange={e=>setDisbursementAmount(Number(e.target.value))}/><button className="btn-primary w-full" disabled={!selectedSubAwardId}>Record disbursement</button><p className="text-xs text-slate-500">This records sub-award disbursement evidence; it does not itself initiate an AP payment.</p></form>
              </section>
            </div>
            <div className="grid grid-cols-1 xl:grid-cols-2 gap-6">
              <form onSubmit={createDistribution} className="card space-y-3"><h2 className="font-semibold">Beneficiary distribution</h2><div><label className="label">Beneficiary</label><select className="input" required value={distributionForm.beneficiaryId} onChange={e=>setDistributionForm({...distributionForm,beneficiaryId:e.target.value})}><option value="">Select beneficiary</option>{beneficiaries.map(b=><option key={b.id} value={b.id}>{b.name}</option>)}</select></div><div><label className="label">Date</label><input className="input" type="date" required value={distributionForm.distributionDate} onChange={e=>setDistributionForm({...distributionForm,distributionDate:e.target.value})}/></div><div><label className="label">Items or services</label><input className="input" required value={distributionForm.itemsOrServices} onChange={e=>setDistributionForm({...distributionForm,itemsOrServices:e.target.value})}/></div><div><label className="label">Quantity</label><input className="input" type="number" min="0.0001" step="0.0001" required value={distributionForm.quantity} onChange={e=>setDistributionForm({...distributionForm,quantity:Number(e.target.value)})}/></div><button className="btn-primary w-full" disabled={!beneficiaries.length}>Record distribution</button></form>
              <section className="card space-y-3"><h2 className="font-semibold">Grant closeout</h2>{!closeout?<button className="btn-secondary" onClick={startCloseout}>Initiate closeout checklist</button>:<><p className="text-sm">Checklist status: {closeout.acknowledgedAt?"Acknowledged":"In progress"}</p>{([["allExpendituresPosted","All expenditures posted"],["subAwardsClosed","Sub-awards closed"],["indirectCostCalculated","Indirect cost calculated"],["finalReportGenerated","Final donor report generated"]] as const).map(([key,label])=><label key={key} className="flex items-center gap-2 text-sm"><input type="checkbox" checked={closeoutForm[key]} onChange={e=>setCloseoutForm({...closeoutForm,[key]:e.target.checked})}/>{label}</label>)}<div><label className="label">Surplus amount (optional)</label><input className="input" type="number" min="0" step="0.01" value={closeoutForm.surplusAmount} onChange={e=>setCloseoutForm({...closeoutForm,surplusAmount:e.target.value})}/></div><div><label className="label">Surplus disposition</label><input className="input" value={closeoutForm.surplusDisposition} onChange={e=>setCloseoutForm({...closeoutForm,surplusDisposition:e.target.value})}/></div><button className="btn-primary" onClick={saveCloseout}>Save closeout evidence</button></>}</section>
            </div>
            <section className="card space-y-3"><h2 className="font-semibold">Donor financial report</h2><div className="grid grid-cols-1 md:grid-cols-3 gap-3"><div><label className="label">From</label><input className="input" type="date" value={reportPeriod.from} onChange={e=>setReportPeriod({...reportPeriod,from:e.target.value})}/></div><div><label className="label">To</label><input className="input" type="date" value={reportPeriod.to} onChange={e=>setReportPeriod({...reportPeriod,to:e.target.value})}/></div><div className="flex items-end"><button className="btn-primary w-full" onClick={generateDonorReport}>Generate donor report</button></div></div>{donorReport&&<><div className="grid grid-cols-2 md:grid-cols-4 gap-3 text-sm"><div><p className="text-slate-500">Budget</p><p className="font-semibold">{fmt(donorReport.totalBudget)}</p></div><div><p className="text-slate-500">Actual</p><p className="font-semibold">{fmt(donorReport.totalActual)}</p></div><div><p className="text-slate-500">Beneficiaries</p><p className="font-semibold">{donorReport.beneficiaryCount}</p></div><div><p className="text-slate-500">Distributed</p><p className="font-semibold">{fmt(donorReport.totalDistributed)}</p></div></div><div className="border-t pt-3 text-sm"><p className="font-medium">Foreign-exchange variance</p><p className={donorReport.fxVariance == null ? "text-amber-700" : "text-slate-700"}>{donorReport.fxVariance == null ? "Not calculated" : fmt(donorReport.fxVariance)}</p><p className="text-xs text-slate-500">{donorReport.fxVarianceStatus}</p></div></>}</section>
          </>}
        </div>
      )}
      {tab === "beneficiaries" && (
        <div className="grid grid-cols-1 lg:grid-cols-3 gap-6">
          <div className="lg:col-span-2 card overflow-x-auto">
            <table className="table-base">
              <thead><tr><th>Name</th><th>Location</th><th>Gender</th><th>Category</th></tr></thead>
              <tbody>{beneficiaries.map((b) => (<tr key={b.id}><td>{b.name}</td><td>{b.location}</td><td>{b.gender}</td><td>{b.vulnerabilityCategory}</td></tr>))}</tbody>
            </table>
          </div>
          <form onSubmit={createBeneficiary} className="card space-y-3 h-fit">
            <h2 className="font-semibold">Register Beneficiary</h2>
            <div><label className="label">Name</label><input className="input" required value={newBeneficiary.name} onChange={(e) => setNewBeneficiary({ ...newBeneficiary, name: e.target.value })} /></div>
            <div><label className="label">Location</label><input className="input" value={newBeneficiary.location} onChange={(e) => setNewBeneficiary({ ...newBeneficiary, location: e.target.value })} /></div>
            <div><label className="label">Gender</label><input className="input" value={newBeneficiary.gender} onChange={(e) => setNewBeneficiary({ ...newBeneficiary, gender: e.target.value })} /></div>
            <div><label className="label">Vulnerability Category</label><input className="input" value={newBeneficiary.vulnerabilityCategory} onChange={(e) => setNewBeneficiary({ ...newBeneficiary, vulnerabilityCategory: e.target.value })} /></div>
            <button className="btn-primary w-full">Register</button>
          </form>
        </div>
      )}
    </AppShell>
  );
}
