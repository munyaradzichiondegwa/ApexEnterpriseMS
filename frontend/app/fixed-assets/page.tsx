"use client";

import { useEffect, useState } from "react";
import AppShell from "@/components/AppShell";
import RelatedWorkflowLink from "@/components/RelatedWorkflowLink";
import { api, extractErrorMessage } from "@/lib/api";

type Category = { id: string; name: string; defaultMethod: string; defaultUsefulLifeMonths: number; assetAccountId: string; depreciationExpenseAccountId: string; accumulatedDepreciationAccountId: string; revaluationSurplusEquityAccountId?: string | null };
type Asset = { id: string; assetNo: string; name: string; categoryId: string; acquisitionDate: string; acquisitionCost: number; depreciationMethod: string; usefulLifeMonths: number; residualValue: number; accumulatedDepreciation: number; currentNbv: number; status: string; disposalDate?: string | null; costCentreId?: string | null; parentAssetId?: string | null; assetTagValue?: string | null };
type Account = { id: string; code: string; name: string; type: string; isActive: boolean };
type CostCentre = { id: string; code: string; name: string };
type Depreciation = { id: string; periodDate: string; amount: number; nbvAfter: number; journalEntryId?: string | null };
const today = () => new Date().toISOString().slice(0, 10);
const fmt = (n: number) => Number(n ?? 0).toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 });

export default function FixedAssetsPage() {
  const [assets,setAssets]=useState<Asset[]>([]);
  const [categories,setCategories]=useState<Category[]>([]);
  const [accounts,setAccounts]=useState<Account[]>([]);
  const [costCentres,setCostCentres]=useState<CostCentre[]>([]);
  const [selectedAssetId,setSelectedAssetId]=useState("");
  const [schedule,setSchedule]=useState<Depreciation[]>([]);
  const [tab,setTab]=useState<"assets"|"categories"|"depreciation"|"disposal"|"revaluation"|"reconciliation">("assets");
  const [reconciliation,setReconciliation]=useState<any>(null);
  const [reconciliationLoading,setReconciliationLoading]=useState(false);
  const [error,setError]=useState<string|null>(null);
  const [message,setMessage]=useState<string|null>(null);
  const [busy,setBusy]=useState(false);
  const [assetForm,setAssetForm]=useState({assetNo:"",name:"",categoryId:"",acquisitionDate:today(),acquisitionCost:0,method:"StraightLine",usefulLifeMonths:60,residualValue:0,costCentreId:"",parentAssetId:"",assetTagValue:""});
  const [categoryForm,setCategoryForm]=useState({name:"",defaultMethod:"StraightLine",defaultUsefulLifeMonths:60,assetAccountId:"",depreciationExpenseAccountId:"",accumulatedDepreciationAccountId:"",revaluationSurplusEquityAccountId:""});
  const [depreciationMonth,setDepreciationMonth]=useState(today().slice(0,7));
  const [disposal,setDisposal]=useState({assetId:"",date:today(),proceeds:0,bankAccountId:"",gainLossAccountId:""});
  const [revaluation,setRevaluation]=useState({assetId:"",date:today(),fairValue:0,valuerName:""});
  const [revaluationLossExpenseAccountId,setRevaluationLossExpenseAccountId]=useState("");

  async function load(){
    setError(null);
    try{
      const [a,c]=await Promise.all([api.get("/fixed-assets/assets"),api.get("/fixed-assets/categories")]);
      setAssets(a.data);setCategories(c.data);
      setSelectedAssetId(v=>v||a.data[0]?.id||"");
      setAssetForm(v=>({...v,categoryId:v.categoryId||c.data[0]?.id||""}));
      setDisposal(v=>({...v,assetId:v.assetId||a.data.find((x:Asset)=>x.status==="Active")?.id||""}));
      setRevaluation(v=>({...v,assetId:v.assetId||a.data.find((x:Asset)=>x.status==="Active")?.id||""}));
    }catch(e){setError(extractErrorMessage(e));}
    try{const response=await api.get("/gl/accounts");setAccounts(response.data.filter((x:Account)=>x.isActive));}catch{setAccounts([]);}
    try{const response=await api.get("/fixed-assets/accounting-settings");setRevaluationLossExpenseAccountId(response.data.revaluationLossExpenseAccountId||"");}catch{setRevaluationLossExpenseAccountId("");}
    try{const response=await api.get("/gl/cost-centres");setCostCentres(response.data);}catch{setCostCentres([]);}
  }
  async function loadSchedule(id:string){
    if(!id){setSchedule([]);return;}
    try{setSchedule((await api.get("/fixed-assets/assets/"+id+"/depreciation-schedule")).data);}catch(e){setError(extractErrorMessage(e));}
  }
  useEffect(()=>{void load();},[]);
  useEffect(()=>{void loadSchedule(selectedAssetId);},[selectedAssetId]);

  async function run(action:()=>Promise<unknown>,success:string){
    setBusy(true);setError(null);setMessage(null);
    try{await action();await load();if(selectedAssetId)await loadSchedule(selectedAssetId);setMessage(success);}
    catch(e){setError(extractErrorMessage(e));}
    finally{setBusy(false);}
  }
  async function createCategory(e:React.FormEvent){
    e.preventDefault();
    await run(async()=>{await api.post("/fixed-assets/categories",{...categoryForm,defaultUsefulLifeMonths:Number(categoryForm.defaultUsefulLifeMonths),revaluationSurplusEquityAccountId:categoryForm.revaluationSurplusEquityAccountId||null});setCategoryForm({name:"",defaultMethod:"StraightLine",defaultUsefulLifeMonths:60,assetAccountId:"",depreciationExpenseAccountId:"",accumulatedDepreciationAccountId:"",revaluationSurplusEquityAccountId:""});},"Asset category created.");
  }
  async function createAsset(e:React.FormEvent){
    e.preventDefault();
    await run(async()=>{await api.post("/fixed-assets/assets",{...assetForm,costCentreId:assetForm.costCentreId||null,parentAssetId:assetForm.parentAssetId||null,assetTagValue:assetForm.assetTagValue||null,acquisitionCost:Number(assetForm.acquisitionCost),usefulLifeMonths:Number(assetForm.usefulLifeMonths),residualValue:Number(assetForm.residualValue)});setAssetForm(v=>({...v,assetNo:"",name:"",acquisitionDate:today(),acquisitionCost:0,residualValue:0,parentAssetId:"",assetTagValue:""}));},"Asset registered.");
  }
  async function runDepreciation(e:React.FormEvent){
    e.preventDefault();
    await run(async()=>{const periodDate=new Date(depreciationMonth+"-01T00:00:00.000Z").toISOString();const response=await api.post("/fixed-assets/run-depreciation",{periodDate});setMessage("Depreciation posted for "+response.data.count+" assets; total charge "+fmt(response.data.totalAmount)+".");},"Monthly depreciation run completed.");
  }
  async function disposeAsset(e:React.FormEvent){
    e.preventDefault();
    await run(async()=>{await api.post("/fixed-assets/assets/"+disposal.assetId+"/dispose",{disposalDate:disposal.date,proceeds:Number(disposal.proceeds),bankOrReceivableAccountId:disposal.bankAccountId,gainLossAccountId:disposal.gainLossAccountId});setDisposal(v=>({...v,proceeds:0}));},"Asset disposal and gain/loss journal posted.");
  }
  async function loadReconciliation(){
    setReconciliationLoading(true);setError(null);
    try{setReconciliation((await api.get("/fixed-assets/reconciliation")).data);}
    catch(e){setError(extractErrorMessage(e));setReconciliation(null);}
    finally{setReconciliationLoading(false);}
  }
  async function saveRevaluationSettings(e:React.FormEvent){
    e.preventDefault();
    await run(async()=>{await api.put("/fixed-assets/accounting-settings",{revaluationLossExpenseAccountId});},"Revaluation loss account mapping saved.");
  }
  async function revalueAsset(e:React.FormEvent){
    e.preventDefault();
    await run(async()=>{await api.post("/equity/assets/"+revaluation.assetId+"/revalue",{revaluationDate:revaluation.date,fairValue:Number(revaluation.fairValue),valuerName:revaluation.valuerName||null});},"Asset revaluation posted with the required OCI reversal and/or profit-or-loss treatment.");
  }
  const activeAssets=assets.filter(a=>a.status==="Active");
  const revaluableAssets=activeAssets.filter(a=>categories.find(category=>category.id===a.categoryId)?.revaluationSurplusEquityAccountId);
  const selectedAsset=assets.find(a=>a.id===selectedAssetId);
  const activeAccounts=accounts.filter(a=>a.isActive);

  return <AppShell>
    <div className="flex flex-wrap justify-between gap-3 mb-5"><div><h1 className="text-2xl font-bold mb-1">Fixed Assets</h1><p className="text-slate-500">Asset register, category accounting, monthly depreciation, schedules and disposal accounting.</p></div><div className="text-sm text-slate-600">{assets.length} assets · {categories.length} categories · {activeAssets.length} active</div></div>
    <RelatedWorkflowLink href="/automation" label="Asset impairment" description="IAS 36 impairment assessments and approvals are part of fixed-asset accounting."/>
    {error&&<div role="alert" className="bg-red-50 text-red-700 rounded p-3 my-4 text-sm">{error}</div>}
    {message&&<div role="status" className="bg-emerald-50 text-emerald-800 rounded p-3 my-4 text-sm">{message}</div>}
    <div className="grid grid-cols-2 lg:grid-cols-4 gap-3 my-5">
      <div className="card"><div className="text-xs text-slate-500">Registered assets</div><div className="text-2xl font-semibold">{assets.length}</div></div>
      <div className="card"><div className="text-xs text-slate-500">Active assets</div><div className="text-2xl font-semibold">{activeAssets.length}</div></div>
      <div className="card"><div className="text-xs text-slate-500">Gross acquisition cost</div><div className="text-2xl font-semibold">{fmt(assets.reduce((s,a)=>s+a.acquisitionCost,0))}</div></div>
      <div className="card"><div className="text-xs text-slate-500">Net book value</div><div className="text-2xl font-semibold">{fmt(activeAssets.reduce((s,a)=>s+a.currentNbv,0))}</div></div>
    </div>
    <div className="flex flex-wrap gap-2 mb-5">{([["assets","Asset register"],["categories","Categories & accounts"],["depreciation","Depreciation"],["disposal","Disposals"],["revaluation","Revaluation"],["reconciliation","GL reconciliation"]] as const).map(([k,l])=><button key={k} className={tab===k?"btn-primary":"btn-secondary"} onClick={()=>{setTab(k);if(k==="reconciliation")void loadReconciliation();}}>{l}</button>)}</div>

    {tab==="reconciliation"&&<section className="card space-y-4">
      <div className="flex flex-wrap items-center justify-between gap-3"><div><h2 className="font-semibold">Fixed-asset subledger to GL reconciliation</h2><p className="text-xs text-slate-500">Active assets only; compares acquisition cost and posted revaluations, accumulated depreciation and impairment, and current NBV against posted functional-currency GL balances.</p></div><button className="btn-secondary" onClick={()=>void loadReconciliation()} disabled={reconciliationLoading}>{reconciliationLoading?"Refreshing…":"Refresh reconciliation"}</button></div>
      {reconciliation&&<>
        <div className="grid grid-cols-2 lg:grid-cols-4 gap-3">
          <div><div className="text-xs text-slate-500">Active assets</div><div className="text-xl font-semibold">{reconciliation.activeAssetCount}</div></div>
          <div><div className="text-xs text-slate-500">Acquisition cost</div><div className="text-xl font-semibold">{fmt(reconciliation.acquisitionCost)}</div></div>
          <div><div className="text-xs text-slate-500">Net book value</div><div className="text-xl font-semibold">{fmt(reconciliation.netBookValue)}</div></div>
          <div><div className="text-xs text-slate-500">GL net balance</div><div className="text-xl font-semibold">{fmt(reconciliation.glNetBookValue)}</div></div>
        </div>
        <p className="text-sm">As of {new Date(reconciliation.asOfDate).toLocaleDateString()} · Net book value variance: <strong>{fmt(reconciliation.netBookValueVariance)}</strong> · {reconciliation.reconciled?<span className="text-emerald-700">Reconciled</span>:<span className="text-amber-700">Exceptions require resolution</span>}</p>
        {reconciliation.exceptions.length>0&&<ul className="list-disc pl-5 text-sm text-amber-700 space-y-1">{reconciliation.exceptions.map((x:string,i:number)=><li key={i}>{x}</li>)}</ul>}
        <div className="overflow-x-auto"><table className="table-base"><thead><tr><th>GL account</th><th>Role</th><th>Categories</th><th>Expected</th><th>Actual posted GL</th><th>Variance</th></tr></thead><tbody>
          {reconciliation.accounts.map((a:any)=><tr key={a.glAccountId}><td><span className="font-mono text-xs">{a.accountCode}</span><div>{a.accountName}</div></td><td>{a.accountRoles}</td><td>{a.categories}</td><td className="text-right">{fmt(a.expectedBalance)}</td><td className="text-right">{fmt(a.actualBalance)}</td><td className="text-right">{fmt(a.variance)}</td></tr>)}
        </tbody></table></div>
      </>}
      {!reconciliation&&!reconciliationLoading&&<p className="text-sm text-slate-500">Run the reconciliation to compare the active fixed-asset register with posted GL balances.</p>}
    </section>}

    {tab==="assets"&&<div className="grid grid-cols-1 xl:grid-cols-3 gap-5">
      <section className="xl:col-span-2 card overflow-x-auto"><h2 className="font-semibold mb-3">Asset register</h2><table className="table-base"><thead><tr><th>Asset</th><th>Component / tag</th><th>Category</th><th>Acquisition cost</th><th>Accumulated depreciation</th><th>NBV</th><th>Status</th><th>Schedule</th></tr></thead><tbody>
        {assets.map(a=><tr key={a.id}><td><div className="font-mono text-xs">{a.assetNo}</div><div className="font-medium">{a.name}</div></td><td>{a.parentAssetId?assets.find(x=>x.id===a.parentAssetId)?.assetNo||"Parent asset": "Main asset"}<div className="text-xs text-slate-500">{a.assetTagValue||"No tag"}</div></td><td>{categories.find(c=>c.id===a.categoryId)?.name||"—"}</td><td className="text-right">{fmt(a.acquisitionCost)}</td><td className="text-right">{fmt(a.accumulatedDepreciation)}</td><td className="text-right">{fmt(a.currentNbv)}</td><td>{a.status}</td><td><button className="btn-secondary text-xs" onClick={()=>{setSelectedAssetId(a.id);setTab("depreciation");}}>View</button></td></tr>)}
      </tbody></table></section>
      <form onSubmit={createAsset} className="card space-y-3 h-fit"><h2 className="font-semibold">Register asset</h2>
        <div><label className="label">Asset number</label><input className="input" required value={assetForm.assetNo} onChange={e=>setAssetForm({...assetForm,assetNo:e.target.value})}/></div>
        <div><label className="label">Asset name</label><input className="input" required value={assetForm.name} onChange={e=>setAssetForm({...assetForm,name:e.target.value})}/></div>
        <div><label className="label">Category</label><select className="input" required value={assetForm.categoryId} onChange={e=>setAssetForm({...assetForm,categoryId:e.target.value})}><option value="">Select category</option>{categories.map(c=><option key={c.id} value={c.id}>{c.name}</option>)}</select></div>
        <div><label className="label">Acquisition date</label><input className="input" type="date" required value={assetForm.acquisitionDate} onChange={e=>setAssetForm({...assetForm,acquisitionDate:e.target.value})}/></div>
        <div className="grid grid-cols-2 gap-2"><div><label className="label">Acquisition cost</label><input className="input" type="number" min="0.01" step="0.01" required value={assetForm.acquisitionCost} onChange={e=>setAssetForm({...assetForm,acquisitionCost:Number(e.target.value)})}/></div><div><label className="label">Residual value</label><input className="input" type="number" min="0" step="0.01" value={assetForm.residualValue} onChange={e=>setAssetForm({...assetForm,residualValue:Number(e.target.value)})}/></div></div>
        <div className="grid grid-cols-2 gap-2"><div><label className="label">Depreciation method</label><select className="input" value={assetForm.method} onChange={e=>setAssetForm({...assetForm,method:e.target.value})}><option value="StraightLine">Straight line</option><option value="ReducingBalance">Reducing balance</option></select></div><div><label className="label">Useful life (months)</label><input className="input" type="number" min="1" required value={assetForm.usefulLifeMonths} onChange={e=>setAssetForm({...assetForm,usefulLifeMonths:Number(e.target.value)})}/></div></div>
        <div><label className="label">Cost centre</label><select className="input" value={assetForm.costCentreId} onChange={e=>setAssetForm({...assetForm,costCentreId:e.target.value})}><option value="">None</option>{costCentres.map(c=><option key={c.id} value={c.id}>{c.code} — {c.name}</option>)}</select></div>
        <div><label className="label">Component of asset (optional)</label><select className="input" value={assetForm.parentAssetId||""} onChange={e=>setAssetForm({...assetForm,parentAssetId:e.target.value})}><option value="">Main / standalone asset</option>{activeAssets.map(a=><option key={a.id} value={a.id}>{a.assetNo} — {a.name}</option>)}</select></div>
        <div><label className="label">Physical asset tag (optional)</label><input className="input" value={assetForm.assetTagValue||""} onChange={e=>setAssetForm({...assetForm,assetTagValue:e.target.value})}/></div>
        <button className="btn-primary w-full" disabled={busy||!categories.length}>Register asset</button>
        {!categories.length&&<p className="text-xs text-amber-700">Create an asset category and configure its GL accounts first.</p>}
      </form>
    </div>}

    {tab==="categories"&&<div className="grid grid-cols-1 xl:grid-cols-3 gap-5">
      <section className="xl:col-span-2 card overflow-x-auto"><h2 className="font-semibold mb-3">Asset categories and accounting</h2><table className="table-base"><thead><tr><th>Category</th><th>Method</th><th>Useful life</th><th>Asset account</th><th>Depreciation expense</th><th>Accumulated depreciation</th></tr></thead><tbody>{categories.map(c=><tr key={c.id}><td>{c.name}</td><td>{c.defaultMethod}</td><td>{c.defaultUsefulLifeMonths} months</td><td>{accounts.find(a=>a.id===c.assetAccountId)?.code||c.assetAccountId.slice(0,8)}</td><td>{accounts.find(a=>a.id===c.depreciationExpenseAccountId)?.code||c.depreciationExpenseAccountId.slice(0,8)}</td><td>{accounts.find(a=>a.id===c.accumulatedDepreciationAccountId)?.code||c.accumulatedDepreciationAccountId.slice(0,8)}</td></tr>)}</tbody></table></section>
      <form onSubmit={createCategory} className="card space-y-3 h-fit"><h2 className="font-semibold">Create category</h2><div><label className="label">Category name</label><input className="input" required value={categoryForm.name} onChange={e=>setCategoryForm({...categoryForm,name:e.target.value})}/></div><div className="grid grid-cols-2 gap-2"><div><label className="label">Default method</label><select className="input" value={categoryForm.defaultMethod} onChange={e=>setCategoryForm({...categoryForm,defaultMethod:e.target.value})}><option value="StraightLine">Straight line</option><option value="ReducingBalance">Reducing balance</option></select></div><div><label className="label">Useful life (months)</label><input className="input" type="number" min="1" required value={categoryForm.defaultUsefulLifeMonths} onChange={e=>setCategoryForm({...categoryForm,defaultUsefulLifeMonths:Number(e.target.value)})}/></div></div>
        <div><label className="label">Asset account (Asset)</label><select className="input" required value={categoryForm.assetAccountId} onChange={e=>setCategoryForm({...categoryForm,assetAccountId:e.target.value})}><option value="">Select account</option>{activeAccounts.filter(a=>a.type==="Asset").map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div>
        <div><label className="label">Depreciation expense (Expense)</label><select className="input" required value={categoryForm.depreciationExpenseAccountId} onChange={e=>setCategoryForm({...categoryForm,depreciationExpenseAccountId:e.target.value})}><option value="">Select account</option>{activeAccounts.filter(a=>a.type==="Expense").map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div>
        <div><label className="label">Accumulated depreciation (Asset)</label><select className="input" required value={categoryForm.accumulatedDepreciationAccountId} onChange={e=>setCategoryForm({...categoryForm,accumulatedDepreciationAccountId:e.target.value})}><option value="">Select account</option>{activeAccounts.filter(a=>a.type==="Asset").map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div>
        <div><label className="label">Revaluation surplus (optional Equity)</label><select className="input" value={categoryForm.revaluationSurplusEquityAccountId} onChange={e=>setCategoryForm({...categoryForm,revaluationSurplusEquityAccountId:e.target.value})}><option value="">Not configured</option>{activeAccounts.filter(a=>a.type==="Equity").map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div>
        <button className="btn-primary w-full" disabled={busy||!activeAccounts.length}>Save category</button>
      </form>
    </div>}

    {tab==="depreciation"&&<div className="space-y-5">
      <form onSubmit={runDepreciation} className="card flex flex-wrap items-end gap-3"><div><label className="label">Depreciation period</label><input className="input" type="month" required value={depreciationMonth} onChange={e=>setDepreciationMonth(e.target.value)}/></div><button className="btn-primary" disabled={busy||!activeAssets.length}>Run monthly depreciation</button><p className="text-xs text-slate-500 max-w-xl">One category-level journal is posted for the selected month. Duplicate runs for a company/month are rejected; corrections require a controlled reversal.</p></form>
      <section className="card overflow-x-auto"><div className="flex flex-wrap justify-between gap-3 mb-3"><h2 className="font-semibold">Asset depreciation schedule</h2><select className="input max-w-md" value={selectedAssetId} onChange={e=>setSelectedAssetId(e.target.value)}><option value="">Select asset</option>{assets.map(a=><option key={a.id} value={a.id}>{a.assetNo} — {a.name}</option>)}</select></div>
        {selectedAsset&&<p className="text-sm text-slate-600 mb-3">{selectedAsset.assetNo} · cost {fmt(selectedAsset.acquisitionCost)} · accumulated {fmt(selectedAsset.accumulatedDepreciation)} · NBV {fmt(selectedAsset.currentNbv)}</p>}
        <table className="table-base"><thead><tr><th>Period</th><th>Charge</th><th>NBV after</th><th>Journal</th></tr></thead><tbody>{schedule.map(s=><tr key={s.id}><td>{new Date(s.periodDate).toLocaleDateString()}</td><td className="text-right">{fmt(s.amount)}</td><td className="text-right">{fmt(s.nbvAfter)}</td><td className="font-mono text-xs">{s.journalEntryId?.slice(0,8)||"—"}</td></tr>)}</tbody></table>{!schedule.length&&<p className="text-sm text-slate-500 py-4">No depreciation entries recorded for this asset.</p>}
      </section>
    </div>}


    {tab==="revaluation"&&<div className="grid grid-cols-1 lg:grid-cols-2 gap-5">
      <section className="card overflow-x-auto"><h2 className="font-semibold mb-3">Assets eligible for revaluation</h2><table className="table-base"><thead><tr><th>Asset</th><th>Category</th><th>Current NBV</th><th>Revaluation reserve</th></tr></thead><tbody>{revaluableAssets.map(a=>{const category=categories.find(c=>c.id===a.categoryId);return <tr key={a.id} className={revaluation.assetId===a.id?"bg-brand-50":""}><td><button className="text-left" onClick={()=>setRevaluation(v=>({...v,assetId:a.id}))}><div className="font-mono text-xs">{a.assetNo}</div><div>{a.name}</div></button></td><td>{category?.name||"—"}</td><td className="text-right">{fmt(a.currentNbv)}</td><td>{category?.revaluationSurplusEquityAccountId?"Configured":"Not configured"}</td></tr>})}</tbody></table></section>
      <div className="space-y-4">
      <form onSubmit={saveRevaluationSettings} className="card space-y-3"><h2 className="font-semibold">Revaluation loss mapping</h2><p className="text-xs text-slate-500">Required when a downward revaluation exceeds the asset's remaining prior revaluation surplus. The excess is recognised in profit or loss.</p><select className="input" required value={revaluationLossExpenseAccountId} onChange={e=>setRevaluationLossExpenseAccountId(e.target.value)}><option value="">Select Expense account</option>{activeAccounts.filter(a=>a.type==="Expense").map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select><button className="btn-secondary w-full" disabled={busy||!revaluationLossExpenseAccountId}>Save loss mapping</button></form>
      <form onSubmit={revalueAsset} className="card space-y-3 h-fit"><h2 className="font-semibold">Record IAS 16 revaluation</h2><div><label className="label">Asset</label><select className="input" required value={revaluation.assetId} onChange={e=>setRevaluation({...revaluation,assetId:e.target.value})}><option value="">Select active asset</option>{revaluableAssets.map(a=><option key={a.id} value={a.id}>{a.assetNo} — {a.name} (NBV {fmt(a.currentNbv)})</option>)}</select></div><div><label className="label">Revaluation date</label><input className="input" type="date" required value={revaluation.date} onChange={e=>setRevaluation({...revaluation,date:e.target.value})}/></div><div><label className="label">Fair value</label><input className="input" type="number" min="0" step="0.01" required value={revaluation.fairValue} onChange={e=>setRevaluation({...revaluation,fairValue:Number(e.target.value)})}/></div><div><label className="label">Independent valuer / evidence reference</label><input className="input" value={revaluation.valuerName} onChange={e=>setRevaluation({...revaluation,valuerName:e.target.value})}/></div><button className="btn-primary w-full" disabled={busy||!revaluation.assetId||!revaluableAssets.some(a=>a.id===revaluation.assetId)}>Post revaluation</button>{!revaluableAssets.length&&<p className="text-xs text-amber-700">No active assets have a category with a configured revaluation-surplus equity account.</p>}<p className="text-xs text-slate-500">An increase is recognised in OCI. A decrease reverses the remaining asset-specific OCI surplus first; any excess is charged to the configured Expense account.</p></form>
      </div>
    </div>}

    {tab==="disposal"&&<div className="grid grid-cols-1 lg:grid-cols-2 gap-5">
      <section className="card overflow-x-auto"><h2 className="font-semibold mb-3">Active assets available for disposal</h2><table className="table-base"><thead><tr><th>Asset</th><th>NBV</th><th>Status</th></tr></thead><tbody>{activeAssets.map(a=><tr key={a.id} className={disposal.assetId===a.id?"bg-brand-50":""}><td><button className="text-left" onClick={()=>setDisposal(v=>({...v,assetId:a.id}))}><div className="font-mono text-xs">{a.assetNo}</div><div>{a.name}</div></button></td><td className="text-right">{fmt(a.currentNbv)}</td><td>{a.status}</td></tr>)}</tbody></table></section>
      <form onSubmit={disposeAsset} className="card space-y-3 h-fit"><h2 className="font-semibold">Record asset disposal</h2><div><label className="label">Asset</label><select className="input" required value={disposal.assetId} onChange={e=>setDisposal({...disposal,assetId:e.target.value})}><option value="">Select active asset</option>{activeAssets.map(a=><option key={a.id} value={a.id}>{a.assetNo} — {a.name} (NBV {fmt(a.currentNbv)})</option>)}</select></div>
        <div><label className="label">Disposal date</label><input className="input" type="date" required value={disposal.date} onChange={e=>setDisposal({...disposal,date:e.target.value})}/></div>
        <div><label className="label">Proceeds</label><input className="input" type="number" min="0" step="0.01" required value={disposal.proceeds} onChange={e=>setDisposal({...disposal,proceeds:Number(e.target.value)})}/></div>
        <div><label className="label">Bank / receivable account</label><select className="input" required value={disposal.bankAccountId} onChange={e=>setDisposal({...disposal,bankAccountId:e.target.value})}><option value="">Select asset account</option>{activeAccounts.filter(a=>a.type==="Asset").map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div>
        <div><label className="label">Gain / loss on disposal account</label><select className="input" required value={disposal.gainLossAccountId} onChange={e=>setDisposal({...disposal,gainLossAccountId:e.target.value})}><option value="">Select income / expense account</option>{activeAccounts.filter(a=>a.type==="Income"||a.type==="Expense").map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div>
        <button className="btn-primary w-full" disabled={busy||!disposal.assetId}>Post disposal</button><p className="text-xs text-slate-500">The system removes asset cost and accumulated depreciation, records proceeds and posts the calculated gain or loss.</p>
      </form>
    </div>}
  </AppShell>;
}