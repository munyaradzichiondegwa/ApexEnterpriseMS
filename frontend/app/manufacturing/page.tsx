"use client";

import { useEffect, useState } from "react";
import AppShell from "@/components/AppShell";
import { api, extractErrorMessage } from "@/lib/api";
import ManufacturingExecutionWorkspace from "./ManufacturingExecutionWorkspace";

type Item = { id: string; sku: string; name: string; unitOfMeasure: string; quantityOnHand: number; averageCost: number; isActive: boolean; isManufactured?: boolean };
type BomLine = { id?: string; componentItemId: string; qtyPerUnit: number; unitOfMeasure: string; scrapFactor: number; standardUnitCost?: number | null };
type Bom = { id: string; finishedItemId: string; effectiveDate: string; standardBatchQty: number; status: string; version: number; lines: BomLine[] };
type WorkOrder = { id: string; woNo: string; bomHeaderId: string; warehouseId?: string | null; qtyToProduce: number; qtyProduced: number; status: string; totalMaterialCost: number; totalLabourCost: number; totalOverheadCost: number; scheduledStart?: string | null; scheduledEnd?: string | null; actualStart?: string | null; actualEnd?: string | null; requiresRouting?: boolean };
type Warehouse = { id: string; code: string; name: string; isActive: boolean };
const today = () => new Date().toISOString().slice(0, 10);
const fmt = (n: number) => Number(n ?? 0).toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 });

export default function ManufacturingPage() {
  const [items, setItems] = useState<Item[]>([]);
  const [boms, setBoms] = useState<Bom[]>([]);
  const [orders, setOrders] = useState<WorkOrder[]>([]);
  const [warehouses, setWarehouses] = useState<Warehouse[]>([]);
  const [tab, setTab] = useState<"orders" | "boms" | "execution">("orders");
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [standardCosts, setStandardCosts] = useState<Record<string, number>>({});
  const [bomForm, setBomForm] = useState({ finishedItemId: "", effectiveDate: today(), standardBatchQty: 1, lines: [{ componentItemId: "", qtyPerUnit: 1, unitOfMeasure: "EA", scrapFactor: 0, standardUnitCost: null }] as BomLine[] });
  const [orderForm, setOrderForm] = useState({ bomHeaderId: "", warehouseId: "", qtyToProduce: 1, scheduledStart: today(), scheduledEnd: "", requiresRouting: true });
  const [completion, setCompletion] = useState({ orderId: "", qtyProduced: 1, labourCost: 0, overheadCost: 0, date: today() });

  async function load() {
    setError(null);
    try {
      const [itemResponse, bomResponse, orderResponse, warehouseResponse] = await Promise.all([api.get("/inventory/items"), api.get("/manufacturing/boms"), api.get("/manufacturing/work-orders"), api.get("/inventory/warehouses")]);
      const activeItems = (itemResponse.data as Item[]).filter(i => i.isActive);
      setItems(activeItems); setBoms(bomResponse.data); setOrders(orderResponse.data); setWarehouses(warehouseResponse.data.filter((w: Warehouse) => w.isActive));
      setBomForm(v => {
        const finishedId = v.finishedItemId || activeItems.find(i => i.isManufactured)?.id || activeItems[0]?.id || "";
        return { ...v, finishedItemId: finishedId, lines: v.lines.map(l => ({ ...l, componentItemId: l.componentItemId || activeItems.find(i => i.id !== finishedId)?.id || "" })) };
      });
      setOrderForm(v => ({ ...v, bomHeaderId: v.bomHeaderId || (bomResponse.data as Bom[]).find(b => b.status === "Active")?.id || "" }));
    } catch (e) { setError(extractErrorMessage(e)); }
  }
  useEffect(() => { void load(); }, []);

  async function run(action: () => Promise<unknown>, success: string) {
    setBusy(true); setError(null); setMessage(null);
    try { await action(); await load(); setMessage(success); }
    catch (e) { setError(extractErrorMessage(e)); }
    finally { setBusy(false); }
  }
  function updateLine(index: number, patch: Partial<BomLine>) {
    setBomForm(v => ({ ...v, lines: v.lines.map((line, i) => i === index ? { ...line, ...patch } : line) }));
  }
  async function createBom(e: React.FormEvent) {
    e.preventDefault();
    await run(async () => {
      await api.post("/manufacturing/boms", { ...bomForm, standardBatchQty: Number(bomForm.standardBatchQty), lines: bomForm.lines.map(l => ({ ...l, qtyPerUnit: Number(l.qtyPerUnit), scrapFactor: Number(l.scrapFactor), standardUnitCost: l.standardUnitCost && l.standardUnitCost > 0 ? Number(l.standardUnitCost) : null })) });
      setBomForm(v => ({ ...v, effectiveDate: today(), standardBatchQty: 1, lines: [{ componentItemId: "", qtyPerUnit: 1, unitOfMeasure: "EA", scrapFactor: 0, standardUnitCost: null }] }));
    }, "Draft bill of materials created. Review and activate it before creating work orders.");
  }
  async function createOrder(e: React.FormEvent) {
    e.preventDefault();
    await run(async () => { await api.post("/manufacturing/work-orders", { ...orderForm, warehouseId: orderForm.warehouseId || null, qtyToProduce: Number(orderForm.qtyToProduce), scheduledStart: orderForm.scheduledStart || null, scheduledEnd: orderForm.scheduledEnd || null }); }, "Work order created in Draft status.");
  }
  async function activateBom(id: string) {
    await run(async () => { await api.post("/manufacturing/boms/" + id + "/activate"); }, "BOM activated for production.");
  }
  async function costBom(id: string) {
    setError(null);
    try {
      const response = await api.get("/manufacturing/boms/" + id + "/standard-cost");
      setStandardCosts(v => ({ ...v, [id]: Number(response.data.unitCost) }));
    } catch (e) { setError(extractErrorMessage(e)); }
  }
  async function releaseOrder(id: string) {
    await run(async () => { await api.post("/manufacturing/work-orders/" + id + "/release"); }, "Work order released. Component issues and GL postings have been recorded.");
  }
  async function beginCompletion(order: WorkOrder) {
    setError(null);
    setMessage(null);
    try {
      let labourCost = 0;
      let overheadCost = 0;
      if (order.requiresRouting) {
        const response = await api.get("/manufacturing/work-orders/" + order.id + "/routing");
        const operations = response.data as Array<{ status: string; labourCost: number; overheadCost: number }>;
        labourCost = operations.reduce((sum, operation) => sum + Number(operation.labourCost || 0), 0);
        overheadCost = operations.reduce((sum, operation) => sum + Number(operation.overheadCost || 0), 0);
      }
      setCompletion({ orderId: order.id, qtyProduced: order.qtyToProduce, labourCost, overheadCost, date: today() });
    } catch (e) { setError(extractErrorMessage(e)); }
  }

  async function completeOrder(e: React.FormEvent) {
    e.preventDefault();
    if (!completion.orderId) return;
    await run(async () => {
      await api.post("/manufacturing/work-orders/" + completion.orderId + "/complete", {
        qtyProduced: Number(completion.qtyProduced), labourCost: Number(completion.labourCost), overheadCost: Number(completion.overheadCost), date: completion.date
      });
      setCompletion(v => ({ ...v, orderId: "", qtyProduced: 1, labourCost: 0, overheadCost: 0, date: today() }));
    }, "Production completed. Finished goods were received and WIP, scrap, rework and production variance were posted and reconciled.");
  }
  const inProgress = orders.filter(o => o.status === "InProgress");
  const activeBoms = boms.filter(b => b.status === "Active");

  return <AppShell>
    <div className="flex flex-wrap justify-between gap-3 mb-5"><div><h1 className="text-2xl font-bold mb-1">Manufacturing & Production</h1><p className="text-slate-500">BOM engineering, standard costing, work-order release, material consumption and finished-goods receipt.</p></div><div className="text-sm text-slate-600">{boms.length} BOMs · {orders.length} work orders · {inProgress.length} in production</div></div>
    {error && <div role="alert" className="bg-red-50 text-red-700 rounded p-3 my-4 text-sm">{error}</div>}
    {message && <div role="status" className="bg-emerald-50 text-emerald-800 rounded p-3 my-4 text-sm">{message}</div>}
    <div className="grid grid-cols-2 lg:grid-cols-4 gap-3 my-5">
      <div className="card"><div className="text-xs text-slate-500">Active BOMs</div><div className="text-2xl font-semibold">{activeBoms.length}</div></div>
      <div className="card"><div className="text-xs text-slate-500">Draft work orders</div><div className="text-2xl font-semibold">{orders.filter(o=>o.status==="Draft").length}</div></div>
      <div className="card"><div className="text-xs text-slate-500">In production</div><div className="text-2xl font-semibold">{inProgress.length}</div></div>
      <div className="card"><div className="text-xs text-slate-500">Completed orders</div><div className="text-2xl font-semibold">{orders.filter(o=>o.status==="Completed").length}</div></div>
    </div>
    <div className="flex flex-wrap gap-2 mb-5"><button className={tab==="orders"?"btn-primary":"btn-secondary"} onClick={()=>setTab("orders")}>Work orders</button><button className={tab==="boms"?"btn-primary":"btn-secondary"} onClick={()=>setTab("boms")}>Bills of material</button><button className={tab==="execution"?"btn-primary":"btn-secondary"} onClick={()=>setTab("execution")}>Routing & quality execution</button></div>

    {tab === "boms" && <div className="grid grid-cols-1 xl:grid-cols-3 gap-5">
      <section className="xl:col-span-2 card overflow-x-auto"><h2 className="font-semibold mb-3">BOM register</h2><table className="table-base"><thead><tr><th>Finished item</th><th>Version</th><th>Batch qty</th><th>Effective</th><th>Status</th><th>Components</th><th>Standard unit cost</th><th>Action</th></tr></thead><tbody>
        {boms.map(b=>{const finished=items.find(i=>i.id===b.finishedItemId);return <tr key={b.id}><td><div className="font-medium">{finished?.name||"Unknown item"}</div><div className="font-mono text-xs">{finished?.sku||b.finishedItemId}</div></td><td>{b.version}</td><td className="text-right">{fmt(b.standardBatchQty)}</td><td>{new Date(b.effectiveDate).toLocaleDateString()}</td><td>{b.status}</td><td>{b.lines?.length||0}</td><td className="text-right">{standardCosts[b.id]===undefined?"—":fmt(standardCosts[b.id])}</td><td><div className="flex gap-1"><button className="btn-secondary text-xs" onClick={()=>void costBom(b.id)}>Cost</button>{b.status==="Draft"&&<button className="btn-primary text-xs" disabled={busy} onClick={()=>void activateBom(b.id)}>Activate</button>}</div></td></tr>})}
      </tbody></table>{!boms.length&&<p className="text-sm text-slate-500 py-4">No bills of material have been created.</p>}</section>
      <form onSubmit={createBom} className="card space-y-3 h-fit"><h2 className="font-semibold">Create bill of materials</h2>
        <div><label className="label">Finished good</label><select className="input" required value={bomForm.finishedItemId} onChange={e=>setBomForm({...bomForm,finishedItemId:e.target.value})}><option value="">Select finished item</option>{items.map(i=><option key={i.id} value={i.id}>{i.sku} — {i.name}</option>)}</select></div>
        <div className="grid grid-cols-2 gap-2"><div><label className="label">Effective date</label><input className="input" type="date" required value={bomForm.effectiveDate} onChange={e=>setBomForm({...bomForm,effectiveDate:e.target.value})}/></div><div><label className="label">Batch output qty</label><input className="input" type="number" min="0.000001" step="0.000001" required value={bomForm.standardBatchQty} onChange={e=>setBomForm({...bomForm,standardBatchQty:Number(e.target.value)})}/></div></div>
        <div className="border-t pt-3"><div className="flex justify-between items-center mb-2"><h3 className="font-medium text-sm">Component lines</h3><button type="button" className="btn-secondary text-xs" onClick={()=>setBomForm(v=>({...v,lines:[...v.lines,{componentItemId:"",qtyPerUnit:1,unitOfMeasure:"EA",scrapFactor:0,standardUnitCost:null}]}))}>Add line</button></div>
          {bomForm.lines.map((line,index)=><div key={index} className="border rounded p-3 mb-2 space-y-2"><div className="flex justify-between"><span className="text-xs font-semibold">Component {index+1}</span>{bomForm.lines.length>1&&<button type="button" className="text-xs text-red-600" onClick={()=>setBomForm(v=>({...v,lines:v.lines.filter((_,i)=>i!==index)}))}>Remove</button>}</div>
            <select className="input" required value={line.componentItemId} onChange={e=>updateLine(index,{componentItemId:e.target.value})}><option value="">Select component</option>{items.filter(i=>i.id!==bomForm.finishedItemId).map(i=><option key={i.id} value={i.id}>{i.sku} — {i.name} (on hand {fmt(i.quantityOnHand)})</option>)}</select>
            <div className="grid grid-cols-3 gap-2"><div><label className="label">Qty / batch</label><input className="input" type="number" min="0.000001" step="0.000001" required value={line.qtyPerUnit} onChange={e=>updateLine(index,{qtyPerUnit:Number(e.target.value)})}/></div><div><label className="label">Unit</label><input className="input" required value={line.unitOfMeasure} onChange={e=>updateLine(index,{unitOfMeasure:e.target.value})}/></div><div><label className="label">Scrap %</label><input className="input" type="number" min="0" step="0.01" required value={line.scrapFactor*100} onChange={e=>updateLine(index,{scrapFactor:Number(e.target.value)/100})}/></div></div>
            <div><label className="label">Standard unit cost (optional)</label><input className="input" type="number" min="0.000001" step="0.000001" value={line.standardUnitCost ?? ""} onChange={e=>updateLine(index,{standardUnitCost:e.target.value === "" ? null : Number(e.target.value)})}/><p className="text-xs text-slate-500 mt-1">If blank, the current inventory average cost is captured when this BOM is activated. The standard then remains fixed for this BOM version.</p></div>
          </div>)}
        </div>
        <button className="btn-primary w-full" disabled={busy||!items.length}>Save draft BOM</button>
      </form>
    </div>}

    {tab === "execution" && <ManufacturingExecutionWorkspace orders={orders} onChanged={load} />}

    {tab === "orders" && <div className="space-y-5">
      <div className="grid grid-cols-1 xl:grid-cols-3 gap-5">
        <section className="xl:col-span-2 card overflow-x-auto"><h2 className="font-semibold mb-3">Work-order register</h2><table className="table-base"><thead><tr><th>Work order</th><th>Warehouse</th><th>Planned</th><th>Produced</th><th>Status</th><th>Material cost</th><th>Actual total</th><th>Action</th></tr></thead><tbody>
          {orders.map(w=><tr key={w.id}><td className="font-mono">{w.woNo}</td><td>{warehouses.find(x=>x.id===w.warehouseId)?.code||"Unassigned"}</td><td className="text-right">{fmt(w.qtyToProduce)}</td><td className="text-right">{fmt(w.qtyProduced)}</td><td>{w.status}</td><td className="text-right">{fmt(w.totalMaterialCost)}</td><td className="text-right">{fmt(w.totalMaterialCost+w.totalLabourCost+w.totalOverheadCost)}</td><td>{w.status==="Draft"&&<button className="btn-secondary text-xs" disabled={busy} onClick={()=>void releaseOrder(w.id)}>Release</button>}{w.status==="InProgress"&&<button className="btn-primary text-xs" disabled={busy} onClick={()=>void beginCompletion(w)}>Complete</button>}</td></tr>)}
        </tbody></table>{!orders.length&&<p className="text-sm text-slate-500 py-4">No work orders have been created.</p>}</section>
        <form onSubmit={createOrder} className="card space-y-3 h-fit"><h2 className="font-semibold">Plan work order</h2><p className="text-xs text-slate-500">Configure the Work-in-Progress asset account in Inventory → Accounting setup before releasing production.</p><div><label className="label">Active BOM</label><select className="input" required value={orderForm.bomHeaderId} onChange={e=>setOrderForm({...orderForm,bomHeaderId:e.target.value})}><option value="">Select active BOM</option>{activeBoms.map(b=><option key={b.id} value={b.id}>{items.find(i=>i.id===b.finishedItemId)?.name||b.finishedItemId} · v{b.version}</option>)}</select></div>
          <div><label className="label">Quantity to produce</label><input className="input" type="number" min="0.000001" step="0.000001" required value={orderForm.qtyToProduce} onChange={e=>setOrderForm({...orderForm,qtyToProduce:Number(e.target.value)})}/></div>
          <label className="flex items-center gap-2 text-sm"><input type="checkbox" checked={orderForm.requiresRouting} onChange={e=>setOrderForm({...orderForm,requiresRouting:e.target.checked})}/> Require routed execution, work-centre capacity and quality controls</label>\n          <div><label className="label">Production / finished-goods warehouse</label><select className="input" value={orderForm.warehouseId} onChange={e=>setOrderForm({...orderForm,warehouseId:e.target.value})}><option value="">Unassigned legacy stock location</option>{warehouses.map(w=><option key={w.id} value={w.id}>{w.code} — {w.name}</option>)}</select><p className="text-xs text-slate-500 mt-1">Material issues and finished-goods receipts use this same warehouse. Leave unassigned only for legacy unallocated stock.</p></div>
          <div className="grid grid-cols-2 gap-2"><div><label className="label">Scheduled start</label><input className="input" type="date" value={orderForm.scheduledStart} onChange={e=>setOrderForm({...orderForm,scheduledStart:e.target.value})}/></div><div><label className="label">Scheduled end</label><input className="input" type="date" value={orderForm.scheduledEnd} onChange={e=>setOrderForm({...orderForm,scheduledEnd:e.target.value})}/></div></div>
          <button className="btn-primary w-full" disabled={busy||!activeBoms.length}>Create work order</button>
          {!activeBoms.length&&<p className="text-xs text-amber-700">Activate a valid BOM before planning production.</p>}
        </form>
      </div>
      {completion.orderId&&<form onSubmit={completeOrder} className="card max-w-3xl space-y-3"><div className="flex justify-between"><h2 className="font-semibold">Complete work order {orders.find(o=>o.id===completion.orderId)?.woNo}</h2><button type="button" className="text-sm text-slate-500" onClick={()=>setCompletion(v=>({...v,orderId:""}))}>Cancel</button></div>
        <div className="grid grid-cols-2 lg:grid-cols-4 gap-3"><div><label className="label">Quantity produced</label><input className="input" type="number" min="0.000001" step="0.000001" required value={completion.qtyProduced} onChange={e=>setCompletion({...completion,qtyProduced:Number(e.target.value)})}/></div><div><label className="label">Labour cost</label><input className="input" type="number" min="0" step="0.01" required readOnly={!!orders.find(o=>o.id===completion.orderId)?.requiresRouting} value={completion.labourCost} onChange={e=>setCompletion({...completion,labourCost:Number(e.target.value)})}/></div><div><label className="label">Overhead cost</label><input className="input" type="number" min="0" step="0.01" required readOnly={!!orders.find(o=>o.id===completion.orderId)?.requiresRouting} value={completion.overheadCost} onChange={e=>setCompletion({...completion,overheadCost:Number(e.target.value)})}/></div><div><label className="label">Completion date</label><input className="input" type="date" required value={completion.date} onChange={e=>setCompletion({...completion,date:e.target.value})}/></div></div>
        {orders.find(o=>o.id===completion.orderId)?.requiresRouting&&<p className="text-xs text-slate-500">Labour and overhead are derived from the completed routing operations. Complete every required operation before posting production.</p>}
        <button className="btn-primary" disabled={busy}>Post production completion</button>
      </form>}
    </div>}
  </AppShell>;
}