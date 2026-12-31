"use client";

import { useEffect, useState } from "react";
import { api, extractErrorMessage } from "@/lib/api";

type Account = { id: string; code: string; name: string; type: string; isActive: boolean };
type ResourcePlan = { id: string; resourceType: string; resourceName: string; plannedQuantity: number; plannedUnitCost: number; actualQuantity: number; actualCost: number; status: string };
type Milestone = { id: string; milestoneNumber: string; name: string; dueDate: string; amount: number; billedAmount: number; creditedAmount: number; currency: string; status: string; invoiceId?: string | null };
type MilestoneBilling = { id: string; projectMilestoneId: string; invoiceId: string; amount: number; billedBy: string; billedAt: string };
type MilestoneCredit = { id: string; projectMilestoneId: string; creditNoteId: string; invoiceId: string; amount: number; linkedAt: string };
type CostJournal = { id: string; sourceType: string; sourceId: string; costDate: string; amount: number; status: string; journalEntryId?: string | null; reversalJournalEntryId?: string | null };
type Closeout = { id: string; status: string; openTaskCount: number; unapprovedTimesheetCount: number; openResourcePlanCount: number; unbilledMilestoneCount: number; unreconciledCostCount: number; totalActualCost: number; totalBilled: number };
const fmt = (value:number) => Number(value || 0).toLocaleString(undefined,{minimumFractionDigits:2,maximumFractionDigits:2});
const today = () => { const d = new Date(); const local = new Date(d.getTime() - d.getTimezoneOffset() * 60000); return local.toISOString().slice(0,10); };

export default function ProjectDeliveryWorkspace({ projectId }: { projectId: string }) {
  const [accounts, setAccounts] = useState<Account[]>([]);
  const [plans, setPlans] = useState<ResourcePlan[]>([]);
  const [milestones, setMilestones] = useState<Milestone[]>([]);
  const [milestoneBillings, setMilestoneBillings] = useState<MilestoneBilling[]>([]);
  const [milestoneCredits, setMilestoneCredits] = useState<MilestoneCredit[]>([]);
  const [creditNoteIds, setCreditNoteIds] = useState<Record<string,string>>({});
  const [billingAmounts, setBillingAmounts] = useState<Record<string,string>>({});
  const [journals, setJournals] = useState<CostJournal[]>([]);
  const [reversalDates, setReversalDates] = useState<Record<string,string>>({});
  const [reversalReasons, setReversalReasons] = useState<Record<string,string>>({});
  const [resourceActuals, setResourceActuals] = useState<Record<string,{quantity:string;cost:string}>>({});
  const [closeouts, setCloseouts] = useState<Closeout[]>([]);
  const [resource, setResource] = useState({ type: "Employee", name: "", sourceId: "", warehouseId: "", unit: "Hours", quantity: 1, unitCost: 0, startDate: new Date().toISOString().slice(0,10), endDate: "", notes: "" });
  const [milestone, setMilestone] = useState({ name: "", dueDate: new Date().toISOString().slice(0,10), amount: 0, currency: "", exchangeRate: 1, revenue: "", ar: "", vatControl: "", vatOutput: "" });
  const [cost, setCost] = useState({ sourceType: "Timesheet", sourceId: "", date: new Date().toISOString().slice(0,10), amount: 0, debit: "", credit: "" });
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  async function load() {
    const [a,p,m,mb,mc,j,c] = await Promise.all([
      api.get("/gl/accounts"), api.get("/projects/"+projectId+"/resource-plans"),
      api.get("/projects/"+projectId+"/milestones"), api.get("/projects/"+projectId+"/milestone-billings"),
      api.get("/projects/"+projectId+"/milestone-credits"), api.get("/projects/"+projectId+"/cost-journals"),
      api.get("/projects/"+projectId+"/closeouts")
    ]);
    setAccounts(a.data.filter((x:Account)=>x.isActive)); setPlans(p.data); setMilestones(m.data); setMilestoneBillings(mb.data); setMilestoneCredits(mc.data); setJournals(j.data); setCloseouts(c.data);
  }
  useEffect(()=>{void load().catch(e=>setError(extractErrorMessage(e)));},[projectId]);
  async function run(action:()=>Promise<void>,success:string){
    setBusy(true);setError(null);setMessage(null);
    try{await action();await load();setMessage(success);}
    catch(e){setError(extractErrorMessage(e));}
    finally{setBusy(false);}
  }
  async function createResource(e:React.FormEvent){
    e.preventDefault();
    await run(async()=>{
      await api.post("/projects/"+projectId+"/resource-plans",{
        resourceType:resource.type,resourceName:resource.name,
        employeeId:resource.type==="Employee"?resource.sourceId:null,
        inventoryItemId:resource.type==="InventoryItem"?resource.sourceId:null,
        vendorId:resource.type==="Vendor"?resource.sourceId:null,
        warehouseId:resource.warehouseId||null,unitOfMeasure:resource.unit,
        plannedQuantity:Number(resource.quantity),plannedUnitCost:Number(resource.unitCost),
        startDate:resource.startDate,endDate:resource.endDate||null,notes:resource.notes||null
      });
      setResource(v=>({...v,name:"",sourceId:"",quantity:1,unitCost:0,notes:""}));
    },"Project resource plan prepared for approval.");
  }
  async function approvePlan(id:string){await run(async()=>{await api.post("/projects/resource-plans/"+id+"/approve",{});},"Resource plan approved.");}
  async function completePlan(p:ResourcePlan){
    const actual = resourceActuals[p.id];
    if (!actual?.quantity?.trim() || !actual?.cost?.trim()) {
      setError("Enter the measured actual quantity and source-reconciled actual cost.");
      return;
    }
    const quantity = Number(actual.quantity), cost = Number(actual.cost);
    if (!Number.isFinite(quantity) || !Number.isFinite(cost) || quantity < 0 || cost < 0) {
      setError("Actual quantity and cost must be valid non-negative numbers.");
      return;
    }
    await run(async()=>{
      await api.post("/projects/resource-plans/"+p.id+"/complete",{actualQuantity:quantity,actualCost:cost});
      setResourceActuals(v=>{const next={...v};delete next[p.id];return next;});
    },"Resource plan completed. Post the corresponding source cost journal before project closeout.");
  }
  async function createMilestone(e:React.FormEvent){
    e.preventDefault();
    await run(async()=>{
      await api.post("/projects/"+projectId+"/milestones",{
        name:milestone.name,description:null,dueDate:milestone.dueDate,amount:Number(milestone.amount),
        currency:milestone.currency,exchangeRate:Number(milestone.exchangeRate),
        revenueAccountId:milestone.revenue,arControlAccountId:milestone.ar,
        vatControlAccountId:milestone.vatControl,vatOutputAccountId:milestone.vatOutput,taxCodeId:null
      });
      setMilestone(v=>({...v,name:"",amount:0}));
    },"Project milestone prepared for independent approval.");
  }
  async function milestoneAction(id:string,action:"approve"|"bill"){
    await run(async()=>{await api.post("/projects/milestones/"+id+"/"+action,{});},action==="approve"?"Milestone approved.":"Milestone invoiced through accounts receivable.");
  }
  async function billMilestone(id:string){
    const amount = Number(billingAmounts[id] || 0);
    const query = amount > 0 ? "?amount=" + encodeURIComponent(String(amount)) : "";
    await run(async()=>{
      await api.post("/projects/milestones/"+id+"/bill"+query,{});
      setBillingAmounts(v=>({...v,[id]:""}));
    },"Milestone billing posted to accounts receivable; remaining value and invoice history refreshed.");
  }
  async function linkMilestoneCredit(id:string){
    const creditNoteId=(creditNoteIds[id]||"").trim();
    if(!creditNoteId){setError("Enter the posted AR credit note ID to link.");return;}
    await run(async()=>{
      await api.post("/projects/milestones/"+id+"/credit-notes",{creditNoteId});
      setCreditNoteIds(v=>({...v,[id]:""}));
    },"Posted AR credit note linked to the milestone; net billed value and remaining balance recalculated.");
  }
  async function createCost(e:React.FormEvent){
    e.preventDefault();
    await run(async()=>{
      await api.post("/projects/"+projectId+"/cost-journals",{
        sourceType:cost.sourceType,sourceId:cost.sourceId,costDate:cost.date,amount:Number(cost.amount),
        debitAccountId:cost.debit,creditAccountId:cost.credit
      });
      setCost(v=>({...v,sourceId:"",amount:0}));
    },"Project cost journal prepared for independent posting.");
  }
  async function postCost(id:string){await run(async()=>{await api.post("/projects/cost-journals/"+id+"/post",{});},"Project cost journal posted to the general ledger.");}
  async function reverseCost(id:string){
    const reversalDate=reversalDates[id]||today();
    const reason=(reversalReasons[id]||"").trim();
    if(!reason){setError("A documented reason is required to reverse a project cost journal.");return;}
    await run(async()=>{await api.post("/projects/cost-journals/"+id+"/reverse",{reversalDate,reason});},"Project cost journal reversed with linked general-ledger evidence.");
    setReversalReasons(v=>({...v,[id]:""}));
  }
  async function prepareCloseout(){await run(async()=>{await api.post("/projects/"+projectId+"/closeouts",{notes:null});},"Project closeout evidence refreshed.");}
  async function closeoutAction(id:string,action:"approve"|"close"){
    await run(async()=>{
      const result=(await api.post("/projects/closeouts/"+id+"/"+action,{})).data;
      if(action==="close" && result.status!=="Closed"){
        await load();
        throw new Error("Closeout evidence changed. Review the refreshed evidence and obtain a new independent approval.");
      }
      if(action==="approve" && result.status!=="Approved"){
        await load();
        throw new Error("Closeout remains blocked. Resolve the outstanding evidence before approval.");
      }
    },action==="approve"?"Closeout evidence revalidated for approval.":"Project closed after independent approval and final reconciliation.");
  }
  const byType=(type:string)=>accounts.filter(x=>x.type===type);
  return <div className="space-y-4">
    {error&&<div role="alert" className="rounded bg-red-50 p-3 text-sm text-red-700">{error}</div>}
    {message&&<div role="status" className="rounded bg-emerald-50 p-3 text-sm text-emerald-800">{message}</div>}
    <div className="grid grid-cols-1 xl:grid-cols-2 gap-4">
      <section className="card space-y-3">
        <h3 className="font-semibold">Resource plans</h3>
        <form onSubmit={createResource} className="grid grid-cols-2 gap-2">
          <div><label className="label">Resource type</label><select className="input" value={resource.type} onChange={e=>setResource(v=>({...v,type:e.target.value,sourceId:""}))}><option>Employee</option><option>InventoryItem</option><option>Vendor</option></select></div>
          <div><label className="label">Resource name</label><input className="input" required value={resource.name} onChange={e=>setResource(v=>({...v,name:e.target.value}))}/></div>
          <div className="col-span-2"><label className="label">{resource.type} ID</label><input className="input" required value={resource.sourceId} onChange={e=>setResource(v=>({...v,sourceId:e.target.value}))}/></div>
          <div><label className="label">Unit</label><input className="input" required value={resource.unit} onChange={e=>setResource(v=>({...v,unit:e.target.value}))}/></div>
          <div><label className="label">Warehouse ID (optional)</label><input className="input" value={resource.warehouseId} onChange={e=>setResource(v=>({...v,warehouseId:e.target.value}))}/></div>
          <div><label className="label">Planned quantity</label><input className="input" type="number" min="0.000001" step="0.001" value={resource.quantity} onChange={e=>setResource(v=>({...v,quantity:Number(e.target.value)}))}/></div>
          <div><label className="label">Planned unit cost</label><input className="input" type="number" min="0" step="0.01" value={resource.unitCost} onChange={e=>setResource(v=>({...v,unitCost:Number(e.target.value)}))}/></div>
          <div><label className="label">Start</label><input className="input" type="date" value={resource.startDate} onChange={e=>setResource(v=>({...v,startDate:e.target.value}))}/></div>
          <div><label className="label">End</label><input className="input" type="date" value={resource.endDate} onChange={e=>setResource(v=>({...v,endDate:e.target.value}))}/></div>
          <button className="btn-primary col-span-2" disabled={busy}>Prepare resource plan</button>
        </form>
        <div className="space-y-2">{plans.map(p=><div key={p.id} className="rounded border p-2 text-sm space-y-2"><div className="flex flex-wrap justify-between gap-2"><span><strong>{p.resourceName}</strong> · {p.status} · planned {p.plannedQuantity} × {p.plannedUnitCost} · actual {p.actualQuantity} / {fmt(p.actualCost)}</span><span className="flex gap-2">{p.status==="Draft"&&<button className="btn-secondary text-xs" disabled={busy} onClick={()=>void approvePlan(p.id)}>Approve</button>}</span></div>{p.status==="Approved"&&<div className="grid grid-cols-1 sm:grid-cols-3 gap-2"><div><label className="label">Measured actual quantity</label><input className="input" type="number" min="0" step="0.001" value={resourceActuals[p.id]?.quantity ?? ""} onChange={e=>setResourceActuals(v=>({...v,[p.id]:{quantity:e.target.value,cost:v[p.id]?.cost ?? ""}}))}/></div><div><label className="label">Source-reconciled actual cost</label><input className="input" type="number" min="0" step="0.01" value={resourceActuals[p.id]?.cost ?? ""} onChange={e=>setResourceActuals(v=>({...v,[p.id]:{quantity:v[p.id]?.quantity ?? "",cost:e.target.value}}))}/></div><div className="flex items-end"><button className="btn-secondary text-xs" disabled={busy} onClick={()=>void completePlan(p)}>Reconcile and complete</button></div><p className="sm:col-span-3 text-xs text-slate-500">The server independently verifies employee hours against approved timesheets, inventory against project-tagged issues, and vendor actuals against receipts net of returns. Entering planned values will not bypass those checks.</p></div>}</div>)}</div>
      </section>
      <section className="card space-y-3">
        <h3 className="font-semibold">Milestone billing</h3>
        <form onSubmit={createMilestone} className="grid grid-cols-2 gap-2">
          <div className="col-span-2"><label className="label">Milestone name</label><input className="input" required value={milestone.name} onChange={e=>setMilestone(v=>({...v,name:e.target.value}))}/></div>
          <div><label className="label">Due date</label><input className="input" type="date" required value={milestone.dueDate} onChange={e=>setMilestone(v=>({...v,dueDate:e.target.value}))}/></div>
          <div><label className="label">Amount</label><input className="input" type="number" min="0.01" step="0.01" required value={milestone.amount} onChange={e=>setMilestone(v=>({...v,amount:Number(e.target.value)}))}/></div>
          <div><label className="label">Currency</label><input className="input" value={milestone.currency} onChange={e=>setMilestone(v=>({...v,currency:e.target.value.toUpperCase()}))}/><p className="text-xs text-slate-500 mt-1">Leave blank to use the company functional currency.</p></div>
          <div><label className="label">Exchange rate</label><input className="input" type="number" min="0.000001" step="0.000001" value={milestone.exchangeRate} onChange={e=>setMilestone(v=>({...v,exchangeRate:Number(e.target.value)}))}/></div>
          <div><label className="label">Revenue account</label><select className="input" required value={milestone.revenue} onChange={e=>setMilestone(v=>({...v,revenue:e.target.value}))}><option value="">Select</option>{byType("Income").map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div>
          <div><label className="label">AR control</label><select className="input" required value={milestone.ar} onChange={e=>setMilestone(v=>({...v,ar:e.target.value}))}><option value="">Select</option>{byType("Asset").map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div>
          <div><label className="label">VAT control</label><select className="input" required value={milestone.vatControl} onChange={e=>setMilestone(v=>({...v,vatControl:e.target.value}))}><option value="">Select</option>{byType("Liability").map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div>
          <div><label className="label">VAT output</label><select className="input" required value={milestone.vatOutput} onChange={e=>setMilestone(v=>({...v,vatOutput:e.target.value}))}><option value="">Select</option>{byType("Liability").map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div>
          <button className="btn-primary col-span-2" disabled={busy}>Prepare milestone</button>
        </form>
        <div className="space-y-2">{milestones.map(m=>{
           const remaining=Math.max(0,Number(m.amount)-(Number(m.billedAmount||0)-Number(m.creditedAmount||0)));
           const billings=milestoneBillings.filter(x=>x.projectMilestoneId===m.id);
           const requested=Number(billingAmounts[m.id]||0);
           return <div key={m.id} className="rounded border p-3 text-sm space-y-2">
             <div className="flex flex-wrap justify-between gap-2"><span><strong>{m.milestoneNumber}</strong> · {m.name} · {m.currency} {fmt(m.amount)} · {m.status}</span>
               <span className="text-xs text-slate-500">Gross billed {fmt(m.billedAmount||0)} · credited {fmt(m.creditedAmount||0)} · net billed {fmt((m.billedAmount||0)-(m.creditedAmount||0))} · remaining {fmt(remaining)}</span></div>
             <div className="flex flex-wrap items-end gap-2">{m.status==="Draft"&&<button className="btn-secondary text-xs" disabled={busy} onClick={()=>void milestoneAction(m.id,"approve")}>Approve</button>}
               {(m.status==="Approved"||m.status==="PartiallyBilled")&&remaining>0&&<>
                 <div><label className="label">Invoice amount (blank = remaining)</label><input className="input w-40" type="number" min="0.01" max={remaining} step="0.01" value={billingAmounts[m.id]||""} onChange={e=>setBillingAmounts(v=>({...v,[m.id]:e.target.value}))}/></div>
                 <button className="btn-secondary text-xs" disabled={busy || (requested>0&&requested>remaining)} onClick={()=>void billMilestone(m.id)}>Bill amount</button>
               </>}
             </div>
             {(m.status==="Billed"||m.status==="PartiallyBilled")&&<div className="border-t pt-2 flex flex-wrap items-end gap-2"><div><label className="label">Posted AR credit note ID</label><input className="input w-80" value={creditNoteIds[m.id]||""} onChange={e=>setCreditNoteIds(v=>({...v,[m.id]:e.target.value}))} placeholder="Credit note record ID"/></div><button className="btn-secondary text-xs" disabled={busy || !(creditNoteIds[m.id]||"").trim()} onClick={()=>void linkMilestoneCredit(m.id)}>Link posted credit note</button></div>}
             {billings.length>0&&<div className="border-t pt-2 space-y-1"><div className="text-xs font-medium">Invoice history</div>{billings.map(x=><div key={x.id} className="text-xs text-slate-500 flex flex-wrap justify-between"><span>{new Date(x.billedAt).toLocaleDateString()} · Invoice {x.invoiceId}</span><span>{m.currency} {fmt(x.amount)}</span></div>)}</div>}
             {milestoneCredits.filter(x=>x.projectMilestoneId===m.id).length>0&&<div className="border-t pt-2 space-y-1"><div className="text-xs font-medium">Credit-note history</div>{milestoneCredits.filter(x=>x.projectMilestoneId===m.id).map(x=><div key={x.id} className="text-xs text-slate-500 flex flex-wrap justify-between"><span>{new Date(x.linkedAt).toLocaleDateString()} · Credit note {x.creditNoteId}</span><span>{m.currency} {fmt(x.amount)}</span></div>)}</div>}
           </div>;
         })}</div>
      </section>
      <section className="card space-y-3">
        <h3 className="font-semibold">Project cost journals</h3>
        <form onSubmit={createCost} className="grid grid-cols-2 gap-2">
          <div><label className="label">Source type</label><select className="input" value={cost.sourceType} onChange={e=>setCost(v=>({...v,sourceType:e.target.value}))}><option>Timesheet</option><option>InventoryMovement</option><option>ApInvoice</option><option>ResourcePlan</option></select></div>
          <div><label className="label">Source record ID</label><input className="input" required value={cost.sourceId} onChange={e=>setCost(v=>({...v,sourceId:e.target.value}))}/></div>
          <div><label className="label">Cost date</label><input className="input" type="date" value={cost.date} onChange={e=>setCost(v=>({...v,date:e.target.value}))}/></div>
          <div><label className="label">Amount</label><input className="input" type="number" min="0.01" step="0.01" value={cost.amount} onChange={e=>setCost(v=>({...v,amount:Number(e.target.value)}))}/></div>
          <div><label className="label">Debit account</label><select className="input" required value={cost.debit} onChange={e=>setCost(v=>({...v,debit:e.target.value}))}><option value="">Select</option>{accounts.map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div>
          <div><label className="label">Credit account</label><select className="input" required value={cost.credit} onChange={e=>setCost(v=>({...v,credit:e.target.value}))}><option value="">Select</option>{accounts.map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div>
          <button className="btn-primary col-span-2" disabled={busy}>Prepare cost journal</button>
        </form>
        <div className="space-y-2">{journals.map(j=><div key={j.id} className="rounded border p-3 text-sm space-y-2">
    <div className="flex flex-wrap justify-between gap-2"><span>{j.sourceType} · {fmt(j.amount)} · {j.status}</span><span className="text-xs text-slate-500">Journal {j.journalEntryId||"—"}{j.reversalJournalEntryId?" · Reversal "+j.reversalJournalEntryId:""}</span></div>
    {j.status==="Draft"&&<button className="btn-secondary text-xs" disabled={busy} onClick={()=>void postCost(j.id)}>Post</button>}
    {j.status==="Posted"&&<div className="flex flex-wrap items-end gap-2"><div><label className="label">Reversal date</label><input className="input" type="date" value={reversalDates[j.id]||today()} onChange={e=>setReversalDates(v=>({...v,[j.id]:e.target.value}))}/></div><div className="min-w-64 flex-1"><label className="label">Reversal reason</label><input className="input" value={reversalReasons[j.id]||""} onChange={e=>setReversalReasons(v=>({...v,[j.id]:e.target.value}))} placeholder="Explain the correction"/></div><button className="btn-secondary text-xs" disabled={busy || !(reversalReasons[j.id]||"").trim()} onClick={()=>void reverseCost(j.id)}>Reverse (independent approval)</button></div>}
  </div>)}</div>
      </section>
      <section className="card space-y-3">
        <h3 className="font-semibold">Project closeout</h3>
        <button className="btn-primary" disabled={busy} onClick={()=>void prepareCloseout()}>Prepare / refresh closeout evidence</button>
        <div className="space-y-2">{closeouts.map(c=><div key={c.id} className="rounded border p-3 text-sm space-y-2"><div className="flex justify-between"><strong>{c.status}</strong><span>Actual cost {c.totalActualCost} · billed {c.totalBilled}</span></div><div className="text-xs text-slate-500">Open tasks {c.openTaskCount} · unapproved timesheets {c.unapprovedTimesheetCount} · open resource plans {c.openResourcePlanCount} · unbilled milestones {c.unbilledMilestoneCount} · unreconciled costs {c.unreconciledCostCount}</div><div className="flex gap-2">{(c.status==="Draft"||c.status==="Blocked")&&<button className="btn-secondary text-xs" disabled={busy} onClick={()=>void closeoutAction(c.id,"approve")}>Approve</button>}{c.status==="Approved"&&<button className="btn-primary text-xs" disabled={busy} onClick={()=>void closeoutAction(c.id,"close")}>Close project</button>}</div></div>)}</div>
      </section>
    </div>
  </div>;
}
