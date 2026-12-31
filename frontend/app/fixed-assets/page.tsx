"use client";

import { useEffect, useState } from "react";
import AppShell from "@/components/AppShell";
import RelatedWorkflowLink from "@/components/RelatedWorkflowLink";
import { api, extractErrorMessage } from "@/lib/api";

type Category = { id: string; name: string; defaultMethod: string; defaultUsefulLifeMonths: number; assetAccountId: string; depreciationExpenseAccountId: string; accumulatedDepreciationAccountId: string; revaluationSurplusEquityAccountId?: string | null };
type Asset = { id: string; assetNo: string; name: string; categoryId: string; acquisitionDate: string; availableForUseDate?: string | null; acquisitionCost: number; depreciationMethod: string; usefulLifeMonths: number; residualValue: number; accumulatedDepreciation: number; currentNbv: number; status: string; disposalDate?: string | null; costCentreId?: string | null; parentAssetId?: string | null; assetTagValue?: string | null };
type Account = { id: string; code: string; name: string; type: string; isActive: boolean };
type CostCentre = { id: string; code: string; name: string };
type Depreciation = { id: string; periodDate: string; amount: number; nbvAfter: number; journalEntryId?: string | null };
type ComponentAllocation = { id: string; batchId: string; parentAssetId: string; componentAssetId: string; allocatedCost: number; allocatedAccumulatedDepreciation: number; allocatedRevaluationSurplus: number; allocationDate: string; status: string; journalEntryId?: string | null };
type AssetLifecycleControlAccount = { accountId: string; accountCode: string; accountName: string; accountRole: string; subledgerBalance: number; ledgerBalance: number; difference: number; reconciled: boolean; exception?: string | null };
type AssetLifecycleReconciliation = { assetCount: number; exceptionCount: number; reconciled: boolean; rows: Array<{assetId:string;assetNo:string;status:string;acquisitionCost:number;accumulatedDepreciation:number;currentNbv:number;depreciationCount:number;revaluationCount:number;impairmentCount:number;componentAllocationCount:number;journalEvidenceComplete:boolean;disposalEvidenceComplete:boolean;chronologyValid:boolean;exceptions:string[]}>; controlAccounts: AssetLifecycleControlAccount[] };
type AssetVerificationScan = { id: string; fixedAssetId?: string | null; scannedTagValue: string; result: "Found" | "Missing" | "ConditionChanged" | "Unregistered"; conditionNotes?: string | null; scannedAt: string };
type AssetVerificationBatch = { id: string; batchNo: string; verificationDate: string; location?: string | null; performedBy: string; isComplete: boolean; scanCount?: number; scans?: AssetVerificationScan[] };
const today = () => new Date().toISOString().slice(0, 10);
const fmt = (n: number) => Number(n ?? 0).toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 });

export default function FixedAssetsPage() {
  const [assets,setAssets]=useState<Asset[]>([]);
  const [categories,setCategories]=useState<Category[]>([]);
  const [accounts,setAccounts]=useState<Account[]>([]);
  const [costCentres,setCostCentres]=useState<CostCentre[]>([]);
  const [selectedAssetId,setSelectedAssetId]=useState("");
  const [schedule,setSchedule]=useState<Depreciation[]>([]);
  const [tab,setTab]=useState<"assets"|"categories"|"depreciation"|"disposal"|"revaluation"|"component-allocation"|"reconciliation"|"verification">("assets");
  const [error,setError]=useState<string|null>(null);
  const [message,setMessage]=useState<string|null>(null);
  const [busy,setBusy]=useState(false);
  const [assetForm,setAssetForm]=useState({assetNo:"",name:"",categoryId:"",acquisitionDate:today(),availableForUseDate:"",acquisitionCost:0,method:"StraightLine",usefulLifeMonths:60,residualValue:0,costCentreId:"",parentAssetId:"",acquisitionJournalLineId:"",assetTagValue:""});
  const [categoryForm,setCategoryForm]=useState({name:"",defaultMethod:"StraightLine",defaultUsefulLifeMonths:60,assetAccountId:"",depreciationExpenseAccountId:"",accumulatedDepreciationAccountId:"",revaluationSurplusEquityAccountId:""});
  const [depreciationMonth,setDepreciationMonth]=useState(today().slice(0,7));
  const [disposal,setDisposal]=useState({assetId:"",date:today(),proceeds:0,bankAccountId:"",gainLossAccountId:""});
  const [revaluation,setRevaluation]=useState({assetId:"",date:today(),fairValue:0,valuerName:""});
  const [revaluationLossAccountId,setRevaluationLossAccountId]=useState("");
  const [allocationParentId,setAllocationParentId]=useState("");
  const [allocationDate,setAllocationDate]=useState(today());
  const [allocationReason,setAllocationReason]=useState("");
  const [allocationAmounts,setAllocationAmounts]=useState<Record<string,number>>({});
  const [allocationBatchId,setAllocationBatchId]=useState("");
  const [allocationRecords,setAllocationRecords]=useState<ComponentAllocation[]>([]);
  const [lifecycleReconciliation,setLifecycleReconciliation]=useState<AssetLifecycleReconciliation|null>(null);
  const [verificationBatches,setVerificationBatches]=useState<AssetVerificationBatch[]>([]);
  const [verificationBatch,setVerificationBatch]=useState<AssetVerificationBatch|null>(null);
  const [verificationLocation,setVerificationLocation]=useState("");
  const [verificationTag,setVerificationTag]=useState("");
  const [verificationCondition,setVerificationCondition]=useState("");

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
    try{const response=await api.get("/fixed-assets/accounting-settings/revaluation-loss");setRevaluationLossAccountId(response.data.accountId||"");}catch{setRevaluationLossAccountId("");}
    try{const response=await api.get("/gl/cost-centres");setCostCentres(response.data);}catch{setCostCentres([]);}
    try{setLifecycleReconciliation((await api.get("/fixed-assets/reconciliation/lifecycle")).data);}
    catch{setLifecycleReconciliation(null);}
    try{setVerificationBatches((await api.get("/fixed-assets/asset-verification/batches")).data);}
    catch{setVerificationBatches([]);}
  }
  async function loadVerificationBatch(batchId:string){
    if(!batchId){setVerificationBatch(null);return;}
    try{setVerificationBatch((await api.get("/fixed-assets/asset-verification/batches/"+batchId)).data);}
    catch(e){setError(extractErrorMessage(e));}
  }
  async function startVerificationBatch(e:React.FormEvent){
    e.preventDefault();
    setBusy(true);setError(null);setMessage(null);
    try{
      const response=await api.post("/fixed-assets/asset-verification/batches",{location:verificationLocation||null});
      await load();
      await loadVerificationBatch(response.data.id);
      setVerificationLocation("");
      setMessage("Physical asset verification batch started.");
    }catch(error){setError(extractErrorMessage(error));}
    finally{setBusy(false);}
  }
  async function recordVerificationScan(e:React.FormEvent){
    e.preventDefault();
    if(!verificationBatch||verificationBatch.isComplete)return;
    setBusy(true);setError(null);setMessage(null);
    try{
      await api.post("/fixed-assets/asset-verification/batches/"+verificationBatch.id+"/scans",{
        scannedTagValue:verificationTag,observedConditionNotes:verificationCondition||null
      });
      setVerificationTag("");setVerificationCondition("");
      await loadVerificationBatch(verificationBatch.id);await load();
      setMessage("Asset tag recorded and matched against the company register.");
    }catch(error){setError(extractErrorMessage(error));}
    finally{setBusy(false);}
  }
  async function completeVerificationBatch(){
    if(!verificationBatch||verificationBatch.isComplete)return;
    await run(async()=>{
      const response=await api.post("/fixed-assets/asset-verification/batches/"+verificationBatch.id+"/complete");
      setVerificationBatch(response.data);
      await loadVerificationBatch(verificationBatch.id);
    },"Verification batch completed. Unscanned active tagged assets were recorded as missing.");
  }
  async function loadAllocation(batchId:string){
    if(!batchId){setAllocationRecords([]);return;}
    try{setAllocationRecords((await api.get("/fixed-assets/component-allocations/"+batchId)).data);}
    catch(e){setError(extractErrorMessage(e));}
  }
  async function prepareComponentAllocation(e:React.FormEvent){
    e.preventDefault();
    const components=assets.filter(a=>a.parentAssetId===allocationParentId&&a.status==="Active");
    const allocations=components.map(a=>({componentAssetId:a.id,allocatedCost:Number(allocationAmounts[a.id]||0)}))
      .filter(x=>x.allocatedCost>0);
    if(!allocations.length){setError("Enter a positive cost allocation for at least one active component.");return;}
    await run(async()=>{
      const response=await api.post("/fixed-assets/component-allocations",{
        parentAssetId:allocationParentId,allocationDate,reason:allocationReason,allocations
      });
      setAllocationBatchId(response.data.batchId);
      await loadAllocation(response.data.batchId);
    },"Component allocation batch prepared. Independent posting approval is required.");
  }
  async function postComponentAllocation(){
    if(!allocationBatchId)return;
    await run(async()=>{
      await api.post("/fixed-assets/component-allocations/"+allocationBatchId+"/post");
      await loadAllocation(allocationBatchId);
    },"Component acquisition cost, accumulated depreciation and revaluation surplus allocated and posted.");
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
    await run(async()=>{await api.post("/fixed-assets/assets",{...assetForm,costCentreId:assetForm.costCentreId||null,parentAssetId:assetForm.parentAssetId||null,acquisitionJournalLineId:assetForm.acquisitionJournalLineId.trim()||null,assetTagValue:assetForm.assetTagValue.trim()||null,availableForUseDate:assetForm.availableForUseDate||null,acquisitionCost:Number(assetForm.acquisitionCost),usefulLifeMonths:Number(assetForm.usefulLifeMonths),residualValue:Number(assetForm.residualValue)});setAssetForm(v=>({...v,assetNo:"",name:"",assetTagValue:"",acquisitionDate:today(),availableForUseDate:"",acquisitionCost:0,residualValue:0}));},"Asset registered.");
  }
  async function runDepreciation(e:React.FormEvent){
    e.preventDefault();
    await run(async()=>{const periodDate=new Date(depreciationMonth+"-01T00:00:00.000Z").toISOString();const response=await api.post("/fixed-assets/run-depreciation",{periodDate});setMessage("Depreciation posted for "+response.data.count+" assets; total charge "+fmt(response.data.totalAmount)+".");},"Monthly depreciation run completed.");
  }
  async function disposeAsset(e:React.FormEvent){
    e.preventDefault();
    await run(async()=>{await api.post("/fixed-assets/assets/"+disposal.assetId+"/dispose",{disposalDate:disposal.date,proceeds:Number(disposal.proceeds),bankOrReceivableAccountId:disposal.bankAccountId,gainLossAccountId:disposal.gainLossAccountId});setDisposal(v=>({...v,proceeds:0}));},"Asset disposal and gain/loss journal posted.");
  }
  async function saveRevaluationLossAccount(e:React.FormEvent){
    e.preventDefault();
    await run(async()=>{await api.put("/fixed-assets/accounting-settings/revaluation-loss",{accountId:revaluationLossAccountId});},"Revaluation loss account mapping saved.");
  }
  async function revalueAsset(e:React.FormEvent){
    e.preventDefault();
    await run(async()=>{await api.post("/equity/assets/"+revaluation.assetId+"/revalue",{revaluationDate:revaluation.date,fairValue:Number(revaluation.fairValue),valuerName:revaluation.valuerName||null});},"Asset revaluation and OCI journal posted.");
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
    <div className="flex flex-wrap gap-2 mb-5">{([["assets","Asset register"],["categories","Categories & accounts"],["depreciation","Depreciation"],["component-allocation","Component allocation"],["disposal","Disposals"],["revaluation","Revaluation"],["reconciliation","Lifecycle reconciliation"],["verification","Physical verification"]] as const).map(([k,l])=><button key={k} className={tab===k?"btn-primary":"btn-secondary"} onClick={()=>setTab(k)}>{l}</button>)}</div>

    {tab==="reconciliation"&&<section className="card overflow-x-auto space-y-3">
      <div className="flex flex-wrap justify-between gap-3"><div><h2 className="font-semibold">Fixed-asset lifecycle evidence reconciliation</h2><p className="text-xs text-slate-500">Checks posted journals, component transfers, event chronology, carrying values and disposal evidence for every asset in this company.</p></div>
        <div className="text-sm">Assets {lifecycleReconciliation?.assetCount??0} · exceptions {lifecycleReconciliation?.exceptionCount??0} · {lifecycleReconciliation?.reconciled?"Reconciled":"Exceptions"}</div></div>
      <table className="table-base"><thead><tr><th>Asset</th><th>Status</th><th>Cost</th><th>Accumulated</th><th>NBV</th><th>Depreciation</th><th>Revaluations</th><th>Impairments</th><th>Component transfers</th><th>Evidence</th></tr></thead><tbody>
        {lifecycleReconciliation?.rows.map(x=><tr key={x.assetId}><td className="font-mono text-xs">{x.assetNo}</td><td>{x.status}</td><td className="text-right">{fmt(x.acquisitionCost)}</td><td className="text-right">{fmt(x.accumulatedDepreciation)}</td><td className="text-right">{fmt(x.currentNbv)}</td><td className="text-right">{x.depreciationCount}</td><td className="text-right">{x.revaluationCount}</td><td className="text-right">{x.impairmentCount}</td><td className="text-right">{x.componentAllocationCount}</td><td>{x.journalEvidenceComplete&&x.disposalEvidenceComplete&&x.chronologyValid?<span className="text-emerald-700">Passed</span>:<span className="text-red-700">Exception</span>}{x.exceptions.length>0&&<details className="text-xs text-red-700"><summary>Details ({x.exceptions.length})</summary>{x.exceptions.map((e,i)=><div key={i}>{e}</div>)}</details>}</td></tr>)}
      </tbody></table>
      <h3 className="font-medium mt-4 mb-2">Control-account reconciliation</h3>
      <div className="overflow-x-auto"><table className="table-base"><thead><tr><th>Account</th><th>Role</th><th>Subledger</th><th>General ledger</th><th>Difference</th><th>Status</th></tr></thead><tbody>
        {(lifecycleReconciliation?.controlAccounts || []).map((x) => <tr key={x.accountId + x.accountRole}>
          <td><div className="font-mono text-xs">{x.accountCode}</div><div>{x.accountName}</div></td><td>{x.accountRole}</td>
          <td className="text-right">{fmt(x.subledgerBalance)}</td><td className="text-right">{fmt(x.ledgerBalance)}</td>
          <td className="text-right">{fmt(x.difference)}</td><td>{x.reconciled ? "Reconciled" : x.exception || "Exception"}</td>
        </tr>)}
      </tbody></table></div>
      <button className="btn-secondary text-xs" disabled={busy} onClick={()=>void load()}>Refresh lifecycle reconciliation</button>
    </section>}

    {tab==="verification"&&<div className="grid grid-cols-1 xl:grid-cols-3 gap-5">
      <section className="card space-y-3">
        <h2 className="font-semibold">Start a physical verification</h2>
        <form onSubmit={startVerificationBatch} className="space-y-3">
          <div><label className="label">Site / location (optional)</label><input className="input" maxLength={200} value={verificationLocation} onChange={e=>setVerificationLocation(e.target.value)} placeholder="e.g. Head office, warehouse A"/></div>
          <button className="btn-primary w-full" disabled={busy}>Start verification batch</button>
        </form>
        <div className="border-t pt-3">
          <h3 className="font-medium mb-2">Recent verification batches</h3>
          <div className="space-y-2">{verificationBatches.map(batch=><button key={batch.id} className={"w-full text-left rounded border p-3 "+(verificationBatch?.id===batch.id?"border-brand-500 bg-brand-50":"")} onClick={()=>void loadVerificationBatch(batch.id)}>
            <div className="font-medium">{batch.batchNo}</div><div className="text-xs text-slate-500">{batch.location||"No location"} · {new Date(batch.verificationDate).toLocaleDateString()}</div>
            <div className="text-xs mt-1">{batch.isComplete?"Completed":"Open"} · {batch.scanCount??0} scans</div>
          </button>)}</div>
          {!verificationBatches.length&&<p className="text-sm text-slate-500">No physical verification batches have been recorded.</p>}
        </div>
      </section>
      <section className="xl:col-span-2 card space-y-3">
        <div className="flex flex-wrap justify-between gap-3"><div><h2 className="font-semibold">Scan and reconcile asset tags</h2><p className="text-xs text-slate-500">Enter a tag manually or use a barcode/RFID reader that types into the focused field.</p></div>
          {verificationBatch&&<div className="text-sm"><span className="font-medium">{verificationBatch.batchNo}</span> · {verificationBatch.isComplete?"Completed":"Open"}</div>}</div>
        {!verificationBatch&&<p className="text-sm text-slate-500 py-8 text-center">Start a batch or select an existing batch to view its scans.</p>}
        {verificationBatch&&<>
          <div className="grid grid-cols-1 md:grid-cols-2 gap-3 text-sm"><div><span className="text-slate-500">Location</span><div>{verificationBatch.location||"Not specified"}</div></div><div><span className="text-slate-500">Verification date</span><div>{new Date(verificationBatch.verificationDate).toLocaleString()}</div></div></div>
          {!verificationBatch.isComplete&&<form onSubmit={recordVerificationScan} className="grid grid-cols-1 md:grid-cols-2 gap-3 border-y py-3">
            <div><label className="label">Scanned asset tag</label><input className="input" required maxLength={256} autoFocus value={verificationTag} onChange={e=>setVerificationTag(e.target.value)} placeholder="Scan or enter tag"/></div>
            <div><label className="label">Observed condition (optional)</label><input className="input" maxLength={1000} value={verificationCondition} onChange={e=>setVerificationCondition(e.target.value)} placeholder="e.g. casing damaged"/></div>
            <div className="md:col-span-2 flex gap-2"><button className="btn-primary" disabled={busy||!verificationTag.trim()}>Record scan</button><button type="button" className="btn-secondary" disabled={busy} onClick={()=>void completeVerificationBatch()}>Complete batch</button></div>
          </form>}
          <div className="overflow-x-auto"><table className="table-base"><thead><tr><th>Scanned tag</th><th>Register match</th><th>Result</th><th>Condition notes</th><th>Scanned at</th></tr></thead><tbody>
            {(verificationBatch.scans||[]).map(scan=><tr key={scan.id}><td className="font-mono text-xs">{scan.scannedTagValue}</td><td>{scan.fixedAssetId?assets.find(a=>a.id===scan.fixedAssetId)?.assetNo||scan.fixedAssetId.slice(0,8):"No registered asset"}</td><td>{scan.result}</td><td>{scan.conditionNotes||"—"}</td><td>{new Date(scan.scannedAt).toLocaleString()}</td></tr>)}
          </tbody></table></div>
          {verificationBatch.isComplete&&<p className="text-sm text-emerald-700">Batch is immutable. Missing tagged assets and unregistered scans remain in the audit record.</p>}
        </>}
      </section>
    </div>}

    {tab==="assets"&&<div className="grid grid-cols-1 xl:grid-cols-3 gap-5">
      <section className="xl:col-span-2 card overflow-x-auto"><h2 className="font-semibold mb-3">Asset register</h2><table className="table-base"><thead><tr><th>Asset</th><th>Category</th><th>Acquired</th><th>Available for use</th><th>Acquisition cost</th><th>Accumulated depreciation</th><th>NBV</th><th>Status</th><th>Schedule</th></tr></thead><tbody>
        {assets.map(a=><tr key={a.id}><td><div className="font-mono text-xs">{a.assetNo}</div><div className="font-medium">{a.name}</div>{a.parentAssetId&&<div className="text-xs text-slate-500">Component of {assets.find(parent=>parent.id===a.parentAssetId)?.assetNo||a.parentAssetId.slice(0,8)}</div>}{a.assetTagValue&&<div className="text-xs text-slate-500">Tag: {a.assetTagValue}</div>}</td><td>{categories.find(c=>c.id===a.categoryId)?.name||"—"}</td><td>{new Date(a.acquisitionDate).toLocaleDateString()}</td><td>{a.availableForUseDate?new Date(a.availableForUseDate).toLocaleDateString():"Same as acquisition"}</td><td className="text-right">{fmt(a.acquisitionCost)}</td><td className="text-right">{fmt(a.accumulatedDepreciation)}</td><td className="text-right">{fmt(a.currentNbv)}</td><td>{a.status}</td><td><button className="btn-secondary text-xs" onClick={()=>{setSelectedAssetId(a.id);setTab("depreciation");}}>View</button></td></tr>)}
      </tbody></table></section>
      <form onSubmit={createAsset} className="card space-y-3 h-fit"><h2 className="font-semibold">Register asset</h2>
        <div><label className="label">Asset number</label><input className="input" required value={assetForm.assetNo} onChange={e=>setAssetForm({...assetForm,assetNo:e.target.value})}/></div>
        <div><label className="label">Asset name</label><input className="input" required value={assetForm.name} onChange={e=>setAssetForm({...assetForm,name:e.target.value})}/></div>
        <div><label className="label">Asset tag / barcode / RFID (optional)</label><input className="input" maxLength={200} value={assetForm.assetTagValue} onChange={e=>setAssetForm({...assetForm,assetTagValue:e.target.value})} placeholder="Unique physical identification value"/></div>
        <div><label className="label">Category</label><select className="input" required value={assetForm.categoryId} onChange={e=>setAssetForm({...assetForm,categoryId:e.target.value})}><option value="">Select category</option>{categories.map(c=><option key={c.id} value={c.id}>{c.name}</option>)}</select></div>
        <div><label className="label">Posted acquisition journal line ID</label><input className="input" value={assetForm.acquisitionJournalLineId} onChange={e=>setAssetForm({...assetForm,acquisitionJournalLineId:e.target.value})} placeholder="Journal line UUID"/><p className="text-xs text-slate-500 mt-1">Link the posted asset-cost debit in functional currency. Leave blank only for legacy or separately controlled component registration.</p></div>
        <div><label className="label">Acquisition date</label><input className="input" type="date" required value={assetForm.acquisitionDate} onChange={e=>setAssetForm({...assetForm,acquisitionDate:e.target.value})}/></div>
        <div><label className="label">Available for use date</label><input className="input" type="date" min={assetForm.acquisitionDate} value={assetForm.availableForUseDate} onChange={e=>setAssetForm({...assetForm,availableForUseDate:e.target.value})}/><p className="text-xs text-slate-500 mt-1">Depreciation starts when the asset is in the location and condition necessary for intended operation. Leave blank only when this is the acquisition date.</p></div>
        <div className="grid grid-cols-2 gap-2"><div><label className="label">Acquisition cost</label><input className="input" type="number" min="0.01" step="0.01" required value={assetForm.acquisitionCost} onChange={e=>setAssetForm({...assetForm,acquisitionCost:Number(e.target.value)})}/></div><div><label className="label">Residual value</label><input className="input" type="number" min="0" step="0.01" value={assetForm.residualValue} onChange={e=>setAssetForm({...assetForm,residualValue:Number(e.target.value)})}/></div></div>
        <div className="grid grid-cols-2 gap-2"><div><label className="label">Depreciation method</label><select className="input" value={assetForm.method} onChange={e=>setAssetForm({...assetForm,method:e.target.value})}><option value="StraightLine">Straight line</option><option value="ReducingBalance">Reducing balance</option></select></div><div><label className="label">Useful life (months)</label><input className="input" type="number" min="1" required value={assetForm.usefulLifeMonths} onChange={e=>setAssetForm({...assetForm,usefulLifeMonths:Number(e.target.value)})}/></div></div>
        <div><label className="label">Cost centre</label><select className="input" value={assetForm.costCentreId} onChange={e=>setAssetForm({...assetForm,costCentreId:e.target.value})}><option value="">None</option>{costCentres.map(c=><option key={c.id} value={c.id}>{c.code} — {c.name}</option>)}</select></div>
        <div><label className="label">Parent asset (optional component)</label><select className="input" value={assetForm.parentAssetId} onChange={e=>setAssetForm({...assetForm,parentAssetId:e.target.value})}><option value="">Standalone asset</option>{activeAssets.map(a=><option key={a.id} value={a.id}>{a.assetNo} — {a.name}</option>)}</select><p className="text-xs text-slate-500 mt-1">Register a separately depreciated component under an active parent asset.</p></div>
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


    {tab==="component-allocation"&&<div className="grid grid-cols-1 xl:grid-cols-3 gap-5">
      <form onSubmit={prepareComponentAllocation} className="card space-y-3 h-fit">
        <h2 className="font-semibold">Prepare component cost allocation</h2>
        <p className="text-sm text-slate-500">Allocate parent asset cost to separately depreciated child components. Accumulated depreciation and cumulative revaluation surplus are transferred proportionally by the accounting service.</p>
        <div><label className="label">Parent asset</label><select className="input" required disabled={!!allocationBatchId} value={allocationParentId} onChange={e=>{setAllocationParentId(e.target.value);setAllocationAmounts({});setAllocationBatchId("");setAllocationRecords([]);}}><option value="">Select parent asset</option>{activeAssets.filter(a=>!a.parentAssetId).map(a=><option key={a.id} value={a.id}>{a.assetNo} — {a.name}</option>)}</select></div>
        <div><label className="label">Allocation date</label><input className="input" type="date" required disabled={!!allocationBatchId} value={allocationDate} onChange={e=>setAllocationDate(e.target.value)}/></div>
        <div><label className="label">Reason / supporting reference</label><input className="input" required disabled={!!allocationBatchId} value={allocationReason} onChange={e=>setAllocationReason(e.target.value)}/></div>
        <div className="border-t pt-3 space-y-3">
          {assets.filter(a=>a.parentAssetId===allocationParentId&&a.status==="Active").map(a=><div key={a.id} className="space-y-1"><div className="text-sm font-medium">{a.assetNo} — {a.name}</div><div className="text-xs text-slate-500">Existing cost {fmt(a.acquisitionCost)} · accumulated {fmt(a.accumulatedDepreciation)} · NBV {fmt(a.currentNbv)}</div><input className="input" type="number" min="0" step="0.01" placeholder="Cost allocated to this component" disabled={!!allocationBatchId} value={allocationAmounts[a.id]??0} onChange={e=>setAllocationAmounts(v=>({...v,[a.id]:Number(e.target.value)}))}/></div>)}
          {!assets.some(a=>a.parentAssetId===allocationParentId&&a.status==="Active")&&<p className="text-sm text-amber-700">No active child components are registered under this parent asset.</p>}
        </div>
        <div className="text-sm flex justify-between border-t pt-3"><span>Total allocated gross cost</span><strong>{fmt(assets.filter(a=>a.parentAssetId===allocationParentId&&a.status==="Active").reduce((sum,a)=>sum+(allocationAmounts[a.id]||0),0))}</strong></div>
        <button className="btn-primary w-full" disabled={busy||!!allocationBatchId||!allocationParentId||!assets.some(a=>a.parentAssetId===allocationParentId&&a.status==="Active")}>Prepare allocation batch</button>
        {allocationBatchId&&<p className="text-xs text-slate-500">Batch {allocationBatchId.slice(0,8)} is prepared. Posting requires a different user.</p>}
      </form>
      <section className="xl:col-span-2 card overflow-x-auto">
        <div className="flex flex-wrap items-center justify-between gap-3 mb-3"><h2 className="font-semibold">Prepared component allocation</h2><div className="flex gap-2">{allocationRecords.some(x=>x.status==="Draft")&&<button className="btn-primary" disabled={busy} onClick={()=>void postComponentAllocation()}>Post allocation batch</button>}{allocationBatchId&&<button className="btn-secondary" disabled={busy} onClick={()=>{setAllocationBatchId("");setAllocationRecords([]);setAllocationAmounts({});setAllocationReason("");}}>New batch</button>}</div></div>
        <table className="table-base"><thead><tr><th>Component</th><th>Gross cost</th><th>Accumulated depreciation</th><th>Revaluation surplus</th><th>Status</th><th>Journal</th></tr></thead><tbody>
          {allocationRecords.map(x=><tr key={x.id}><td>{assets.find(a=>a.id===x.componentAssetId)?.assetNo||x.componentAssetId.slice(0,8)}</td><td className="text-right">{fmt(x.allocatedCost)}</td><td className="text-right">{fmt(x.allocatedAccumulatedDepreciation)}</td><td className="text-right">{fmt(x.allocatedRevaluationSurplus)}</td><td>{x.status}</td><td className="font-mono text-xs">{x.journalEntryId?.slice(0,8)||"—"}</td></tr>)}
        </tbody></table>
        {!allocationRecords.length&&<p className="text-sm text-slate-500 py-4">Prepare a batch to review its gross cost, depreciation and revaluation-surplus allocation before posting.</p>}
        <p className="text-xs text-slate-500 mt-3">Posting revalidates asset lifecycle dates and requires configured, active Equity accounts when revaluation surplus is transferred. Do not backdate before depreciation, revaluation or impairment.</p>
      </section>
    </div>}

    {tab==="revaluation"&&<div className="grid grid-cols-1 xl:grid-cols-3 gap-5">
      <section className="card overflow-x-auto"><h2 className="font-semibold mb-3">Assets eligible for revaluation</h2><table className="table-base"><thead><tr><th>Asset</th><th>Category</th><th>Current NBV</th><th>Revaluation reserve</th></tr></thead><tbody>{revaluableAssets.map(a=>{const category=categories.find(c=>c.id===a.categoryId);return <tr key={a.id} className={revaluation.assetId===a.id?"bg-brand-50":""}><td><button className="text-left" onClick={()=>setRevaluation(v=>({...v,assetId:a.id}))}><div className="font-mono text-xs">{a.assetNo}</div><div>{a.name}</div></button></td><td>{category?.name||"—"}</td><td className="text-right">{fmt(a.currentNbv)}</td><td>{category?.revaluationSurplusEquityAccountId?"Configured":"Not configured"}</td></tr>})}</tbody></table></section>
      <form onSubmit={revalueAsset} className="card space-y-3 h-fit"><h2 className="font-semibold">Record IAS 16 revaluation</h2><div><label className="label">Asset</label><select className="input" required value={revaluation.assetId} onChange={e=>setRevaluation({...revaluation,assetId:e.target.value})}><option value="">Select active asset</option>{revaluableAssets.map(a=><option key={a.id} value={a.id}>{a.assetNo} — {a.name} (NBV {fmt(a.currentNbv)})</option>)}</select></div><div><label className="label">Revaluation date</label><input className="input" type="date" required value={revaluation.date} onChange={e=>setRevaluation({...revaluation,date:e.target.value})}/></div><div><label className="label">Fair value</label><input className="input" type="number" min="0" step="0.01" required value={revaluation.fairValue} onChange={e=>setRevaluation({...revaluation,fairValue:Number(e.target.value)})}/></div><div><label className="label">Independent valuer / evidence reference</label><input className="input" value={revaluation.valuerName} onChange={e=>setRevaluation({...revaluation,valuerName:e.target.value})}/></div><button className="btn-primary w-full" disabled={busy||!revaluation.assetId||!revaluableAssets.some(a=>a.id===revaluation.assetId)}>Post revaluation</button>{!revaluableAssets.length&&<p className="text-xs text-amber-700">No active assets have a category with a configured revaluation-surplus equity account.</p>}<p className="text-xs text-slate-500">A decrease reverses the asset's remaining revaluation reserve through OCI first. Any excess is recognised in profit or loss using the configured Expense account.</p></form>
      <form onSubmit={saveRevaluationLossAccount} className="card space-y-3 h-fit"><h2 className="font-semibold">Revaluation loss account</h2><p className="text-sm text-slate-500">Required only when a downward revaluation exceeds the asset's remaining cumulative revaluation surplus.</p><div><label className="label">Profit or loss account (Expense)</label><select className="input" required value={revaluationLossAccountId} onChange={e=>setRevaluationLossAccountId(e.target.value)}><option value="">Select Expense account</option>{activeAccounts.filter(a=>a.type==="Expense").map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div><button className="btn-primary w-full" disabled={busy||!revaluationLossAccountId}>Save revaluation loss mapping</button></form>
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