"use client";

import { useEffect, useState } from "react";
import { api, extractErrorMessage } from "@/lib/api";

type Asset = { id: string; assetNo: string; name: string; parentAssetId?: string | null; acquisitionCost: number; accumulatedDepreciation: number; currentNbv: number; status: string };
type Allocation = { id: string; batchId: string; parentAssetId: string; componentAssetId: string; allocatedCost: number; allocatedAccumulatedDepreciation: number; allocatedRevaluationSurplus: number; status: string; journalEntryId?: string | null };
type DraftLine = { componentAssetId: string; allocatedCost: number };
const today = () => new Date().toISOString().slice(0, 10);
const fmt = (n: number) => Number(n ?? 0).toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 });

export default function ComponentAllocationWorkspace({ onPosted }: { onPosted: () => void }) {
  const [assets, setAssets] = useState<Asset[]>([]);
  const [parentId, setParentId] = useState("");
  const [allocationDate, setAllocationDate] = useState(today());
  const [reason, setReason] = useState("");
  const [lines, setLines] = useState<DraftLine[]>([{ componentAssetId: "", allocatedCost: 0 }]);
  const [batchId, setBatchId] = useState("");
  const [allocations, setAllocations] = useState<Allocation[]>([]);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  async function load() {
    const response = await api.get("/fixed-assets/assets");
    setAssets(response.data);
    setParentId(v => v || response.data.find((x: Asset) => !x.parentAssetId && x.status === "Active")?.id || "");
  }
  useEffect(() => { void load().catch(e => setError(extractErrorMessage(e))); }, []);
  const parent = assets.find(x => x.id === parentId);
  const children = assets.filter(x => x.parentAssetId === parentId && x.status === "Active");
  async function run(action: () => Promise<void>, success: string) {
    setBusy(true); setError(null); setMessage(null);
    try { await action(); setMessage(success); }
    catch (e) { setError(extractErrorMessage(e)); }
    finally { setBusy(false); }
  }
  async function prepare(e: React.FormEvent) {
    e.preventDefault();
    const allocationsToPost = lines.filter(x => x.componentAssetId && x.allocatedCost > 0);
    if (!allocationsToPost.length) { setError("Select at least one component and enter a positive cost allocation."); return; }
    await run(async () => {
      const response = await api.post("/fixed-assets/component-allocations", {
        parentAssetId: parentId, allocationDate, reason,
        allocations: allocationsToPost.map(x => ({ componentAssetId: x.componentAssetId, allocatedCost: Number(x.allocatedCost) }))
      });
      const id = response.data.batchId;
      setBatchId(id);
      setAllocations((await api.get("/fixed-assets/component-allocations/" + id)).data);
    }, "Component allocation prepared. A different authorised user must post the balanced transfer journal.");
  }
  async function post() {
    if (!batchId) return;
    await run(async () => {
      const response = await api.post("/fixed-assets/component-allocations/" + batchId + "/post", {});
      setAllocations(response.data);
      await load();
      onPosted();
    }, "Component cost allocation posted with acquisition cost, depreciation and revaluation surplus transferred.");
  }
  return <div className="space-y-4">
    {error && <div role="alert" className="rounded bg-red-50 p-3 text-sm text-red-700">{error}</div>}
    {message && <div role="status" className="rounded bg-emerald-50 p-3 text-sm text-emerald-800">{message}</div>}
    <div className="grid grid-cols-1 xl:grid-cols-3 gap-4">
      <section className="card xl:col-span-2 overflow-x-auto">
        <h2 className="font-semibold mb-3">Component allocation batch</h2>
        {parent && <div className="grid grid-cols-2 md:grid-cols-4 gap-2 mb-4 text-sm">
          <div><div className="text-xs text-slate-500">Parent asset</div><strong>{parent.assetNo}</strong></div>
          <div><div className="text-xs text-slate-500">Gross cost</div><strong>{fmt(parent.acquisitionCost)}</strong></div>
          <div><div className="text-xs text-slate-500">Accumulated depreciation</div><strong>{fmt(parent.accumulatedDepreciation)}</strong></div>
          <div><div className="text-xs text-slate-500">Current NBV</div><strong>{fmt(parent.currentNbv)}</strong></div>
        </div>}
        <table className="table-base"><thead><tr><th>Component</th><th>Allocated cost</th><th>Accumulated depreciation</th><th>Revaluation surplus</th><th>Status</th></tr></thead><tbody>
          {allocations.map(x=><tr key={x.id}><td>{assets.find(a=>a.id===x.componentAssetId)?.assetNo || x.componentAssetId.slice(0,8)}</td><td className="text-right">{fmt(x.allocatedCost)}</td><td className="text-right">{fmt(x.allocatedAccumulatedDepreciation)}</td><td className="text-right">{fmt(x.allocatedRevaluationSurplus)}</td><td>{x.status}</td></tr>)}
        </tbody></table>
        {!allocations.length && <p className="text-sm text-slate-500 py-4">Prepare a parent-to-component allocation to review its calculated depreciation and revaluation-surplus transfers.</p>}
        {allocations.length>0 && allocations.every(x=>x.status==="Draft") && <div className="flex justify-end mt-3"><button className="btn-primary" disabled={busy} onClick={()=>void post()}>Post allocation batch</button></div>}
      </section>
      <form onSubmit={prepare} className="card space-y-3 h-fit">
        <h2 className="font-semibold">Prepare component allocation</h2>
        <div><label className="label">Parent asset</label><select className="input" required value={parentId} onChange={e=>{setParentId(e.target.value);setLines([{componentAssetId:"",allocatedCost:0}]);setAllocations([]);setBatchId("");}}><option value="">Select parent</option>{assets.filter(x=>!x.parentAssetId&&x.status==="Active").map(x=><option key={x.id} value={x.id}>{x.assetNo} — {x.name}</option>)}</select></div>
        <div><label className="label">Allocation date</label><input className="input" type="date" required value={allocationDate} onChange={e=>setAllocationDate(e.target.value)}/></div>
        <div><label className="label">Reason</label><textarea className="input" required rows={2} value={reason} onChange={e=>setReason(e.target.value)}/></div>
        {lines.map((line,index)=><div key={index} className="rounded border p-2 space-y-2">
          <div><label className="label">Component asset</label><select className="input" required value={line.componentAssetId} onChange={e=>setLines(v=>v.map((x,i)=>i===index?{...x,componentAssetId:e.target.value}:x))}><option value="">Select existing child component</option>{children.map(x=><option key={x.id} value={x.id}>{x.assetNo} — {x.name}</option>)}</select></div>
          <div><label className="label">Gross cost to allocate</label><input className="input" type="number" min="0.01" step="0.01" required value={line.allocatedCost} onChange={e=>setLines(v=>v.map((x,i)=>i===index?{...x,allocatedCost:Number(e.target.value)}:x))}/></div>
          {lines.length>1 && <button type="button" className="text-xs text-red-700" onClick={()=>setLines(v=>v.filter((_,i)=>i!==index))}>Remove line</button>}
        </div>)}
        <button type="button" className="btn-secondary w-full" disabled={!children.length} onClick={()=>setLines(v=>[...v,{componentAssetId:"",allocatedCost:0}])}>Add component line</button>
        <button className="btn-primary w-full" disabled={busy || !parentId || !children.length}>Prepare allocation batch</button>
        {!children.length && <p className="text-xs text-amber-700">This parent has no active component assets registered.</p>}
      </form>
    </div>
  </div>;
}
