"use client";

import { useEffect, useState } from "react";
import { api, extractErrorMessage } from "@/lib/api";

type Warehouse = { id: string; code: string; name: string; isActive: boolean };
type InventoryItem = { id: string; sku: string; name: string; requiresLotTracking: boolean; requiresSerialTracking: boolean; requiresExpiryTracking: boolean };
type Count = { id: string; countNumber: string; warehouseId: string; countDate: string; status: string; preparedBy: string; postedBy?: string | null };
type CountLine = {
  id: string; inventoryItemId: string; sku: string; name: string; inventoryLotBalanceId?: string | null;
  expectedQuantity: number; countedQuantity: number; isCounted: boolean; countedLotNumber?: string | null;
  countedSerialNumber?: string | null; countedExpiryDate?: string | null; variance?: number | null;
};
type CountDetail = { count: Count; lines: CountLine[] };
type Capture = { quantity: string; lot: string; serial: string; expiry: string };

const today = () => new Date().toISOString().slice(0, 10);
const fmt = (n: number) => Number(n ?? 0).toLocaleString(undefined, { maximumFractionDigits: 3 });

export default function InventoryCountsWorkspace({ onPosted }: { onPosted: () => void }) {
  const [warehouses, setWarehouses] = useState<Warehouse[]>([]);
  const [items, setItems] = useState<InventoryItem[]>([]);
  const [counts, setCounts] = useState<Count[]>([]);
  const [selectedId, setSelectedId] = useState("");
  const [detail, setDetail] = useState<CountDetail | null>(null);
  const [captures, setCaptures] = useState<Record<string, Capture>>({});
  const [warehouseId, setWarehouseId] = useState("");
  const [countDate, setCountDate] = useState(today());
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [newLine, setNewLine] = useState({ inventoryItemId: "", lot: "", serial: "", expiry: "" });

  async function loadCounts(preferredId?: string) {
    const [w, c, i] = await Promise.all([
      api.get("/inventory/warehouses"), api.get("/inventory/counts"), api.get("/inventory/items")
    ]);
    setWarehouses(w.data);
    setCounts(c.data);
    setItems(i.data);
    const nextId = preferredId || selectedId || c.data[0]?.id || "";
    setSelectedId(nextId);
    if (nextId) await loadCount(nextId);
    else setDetail(null);
  }
  async function loadCount(id: string) {
    const response = await api.get("/inventory/counts/" + id);
    const next = response.data as CountDetail;
    setDetail(next);
    const nextCaptures: Record<string, Capture> = {};
    for (const line of next.lines) nextCaptures[line.id] = {
      quantity: line.isCounted ? String(line.countedQuantity) : "",
      lot: line.countedLotNumber || "", serial: line.countedSerialNumber || "",
      expiry: line.countedExpiryDate ? line.countedExpiryDate.slice(0, 10) : ""
    };
    setCaptures(nextCaptures);
  }
  useEffect(() => { void loadCounts().catch(e => setError(extractErrorMessage(e))); }, []);

  async function run(action: () => Promise<void>, success: string) {
    setBusy(true); setError(null); setMessage(null);
    try { await action(); setMessage(success); }
    catch (e) { setError(extractErrorMessage(e)); }
    finally { setBusy(false); }
  }
  async function createCount(e: React.FormEvent) {
    e.preventDefault();
    await run(async () => {
      const response = await api.post("/inventory/counts", { warehouseId, countDate });
      await loadCounts(response.data.id);
    }, "Physical count opened. Record each line independently before posting.");
  }
  async function addTraceLine(e: React.FormEvent) {
    e.preventDefault();
    if (!selectedId || !newLine.inventoryItemId) return;
    await run(async () => {
      await api.post("/inventory/counts/" + selectedId + "/lines", {
        inventoryItemId: newLine.inventoryItemId,
        lotNumber: newLine.lot || null,
        serialNumber: newLine.serial || null,
        expiryDate: newLine.expiry || null
      });
      setNewLine({ inventoryItemId: "", lot: "", serial: "", expiry: "" });
      await loadCount(selectedId);
    }, "Additional lot or serial identity added to the physical count.");
  }

  async function recordLine(line: CountLine) {
    const value = captures[line.id] || { quantity: "", lot: "", serial: "", expiry: "" };
    if (value.quantity === "") { setError("Enter the physically counted quantity before saving this line."); return; }
    await run(async () => {
      await api.put("/inventory/counts/" + selectedId + "/lines/" + line.id, {
        countedQuantity: Number(value.quantity),
        countedLotNumber: value.lot || null,
        countedSerialNumber: value.serial || null,
        countedExpiryDate: value.expiry || null
      });
      await loadCount(selectedId);
    }, "Physical count line attested and saved.");
  }
  async function postCount() {
    if (!selectedId) return;
    await run(async () => {
      await api.post("/inventory/counts/" + selectedId + "/post", {});
      await loadCounts(selectedId);
      onPosted();
    }, "Physical count posted. Inventory adjustments and GL entries were committed atomically.");
  }

  const selectedNewLineItem = items.find(x => x.id === newLine.inventoryItemId);
  return <div className="space-y-4">
    {error && <div role="alert" className="rounded bg-red-50 p-3 text-sm text-red-700">{error}</div>}
    {message && <div role="status" className="rounded bg-emerald-50 p-3 text-sm text-emerald-800">{message}</div>}
    <div className="grid grid-cols-1 xl:grid-cols-3 gap-4">
      <section className="card xl:col-span-2">
        <div className="flex flex-wrap items-center justify-between gap-3 mb-3">
          <h2 className="font-semibold">Physical inventory counts</h2>
          <select className="input max-w-sm" value={selectedId} onChange={e => { setSelectedId(e.target.value); setNewLine({ inventoryItemId: "", lot: "", serial: "", expiry: "" }); void loadCount(e.target.value).catch(x => setError(extractErrorMessage(x))); }}>
            <option value="">Select count</option>
            {counts.map(x => <option key={x.id} value={x.id}>{x.countNumber} · {x.status}</option>)}
          </select>
        </div>
        {detail && <>
          <div className="grid grid-cols-2 md:grid-cols-4 gap-2 mb-4 text-sm">
            <div><div className="text-xs text-slate-500">Count number</div><strong>{detail.count.countNumber}</strong></div>
            <div><div className="text-xs text-slate-500">Count date</div><strong>{detail.count.countDate.slice(0,10)}</strong></div>
            <div><div className="text-xs text-slate-500">Status</div><strong>{detail.count.status}</strong></div>
            <div><div className="text-xs text-slate-500">Lines attested</div><strong>{detail.lines.filter(x=>x.isCounted).length} / {detail.lines.length}</strong></div>
          </div>
          <div className="space-y-3">
            {detail.lines.map(line => {
              const value = captures[line.id] || { quantity: "", lot: "", serial: "", expiry: "" };
              return <div key={line.id} className="rounded border p-3">
                <div className="flex flex-wrap justify-between gap-2 mb-2">
                  <div><div className="font-mono text-xs text-slate-500">{line.sku}</div><div className="font-medium">{line.name}</div></div>
                  <div className="text-sm text-right"><div className="text-xs text-slate-500">Expected</div><strong>{fmt(line.expectedQuantity)}</strong></div>
                </div>
                <div className="grid grid-cols-2 md:grid-cols-4 gap-2">
                  <div><label className="label">Counted quantity</label><input className="input" type="number" min="0" step="0.000001" value={value.quantity} disabled={detail.count.status!=="Draft"} onChange={e=>setCaptures(v=>({...v,[line.id]:{...value,quantity:e.target.value}}))}/></div>
                  <div><label className="label">Lot number</label><input className="input" value={value.lot} disabled={detail.count.status!=="Draft"} onChange={e=>setCaptures(v=>({...v,[line.id]:{...value,lot:e.target.value}}))}/></div>
                  <div><label className="label">Serial number</label><input className="input" value={value.serial} disabled={detail.count.status!=="Draft"} onChange={e=>setCaptures(v=>({...v,[line.id]:{...value,serial:e.target.value}}))}/></div>
                  <div><label className="label">Expiry date</label><input className="input" type="date" value={value.expiry} disabled={detail.count.status!=="Draft"} onChange={e=>setCaptures(v=>({...v,[line.id]:{...value,expiry:e.target.value}}))}/></div>
                </div>
                <div className="flex flex-wrap items-center justify-between gap-2 mt-2 text-xs text-slate-500">
                  <span>{line.isCounted ? `Attested · variance ${fmt(line.variance ?? 0)}` : "Awaiting independent physical count"}</span>
                  {detail.count.status==="Draft" && <button type="button" className="btn-secondary" disabled={busy} onClick={()=>void recordLine(line)}>Save count line</button>}
                </div>
              </div>;
            })}
          </div>
          {detail.count.status==="Draft" && <form onSubmit={addTraceLine} className="rounded border border-dashed p-3 mt-4 space-y-2">
            <h3 className="font-medium text-sm">Add a newly discovered lot or serial</h3>
            <p className="text-xs text-slate-500">Use this when the physical count finds a tracked identity that was not present in the opening ledger snapshot. Existing serials in another warehouse must be transferred, not added as new stock.</p>
            <div className="grid grid-cols-1 md:grid-cols-4 gap-2">
              <div className="md:col-span-1"><label className="label">Tracked item</label><select className="input" required value={newLine.inventoryItemId} onChange={e=>setNewLine({inventoryItemId:e.target.value,lot:"",serial:"",expiry:""})}><option value="">Select item</option>{items.filter(x=>x.requiresLotTracking||x.requiresSerialTracking||x.requiresExpiryTracking).map(x=><option key={x.id} value={x.id}>{x.sku} — {x.name}</option>)}</select></div>
              <div><label className="label">Lot number</label><input className="input" required={!!selectedNewLineItem&&(selectedNewLineItem.requiresLotTracking||selectedNewLineItem.requiresExpiryTracking)} value={newLine.lot} onChange={e=>setNewLine(v=>({...v,lot:e.target.value}))}/></div>
              <div><label className="label">Serial number</label><input className="input" required={!!selectedNewLineItem?.requiresSerialTracking} value={newLine.serial} onChange={e=>setNewLine(v=>({...v,serial:e.target.value}))}/></div>
              <div><label className="label">Expiry date</label><input className="input" type="date" required={!!selectedNewLineItem?.requiresExpiryTracking} value={newLine.expiry} onChange={e=>setNewLine(v=>({...v,expiry:e.target.value}))}/></div>
            </div>
            <button className="btn-secondary" disabled={busy||!newLine.inventoryItemId}>Add traceability line</button>
          </form>}
          {detail.count.status==="Draft" && <div className="flex justify-end mt-4"><button className="btn-primary" disabled={busy || !detail.lines.length || detail.lines.some(x=>!x.isCounted)} onClick={()=>void postCount()}>Post physical count</button></div>}
        </>}
        {!detail && <p className="text-sm text-slate-500 py-5">Select a count or open a new physical count.</p>}
      </section>
      <form onSubmit={createCount} className="card space-y-3 h-fit">
        <h2 className="font-semibold">Open a count</h2>
        <p className="text-sm text-slate-500">The system snapshots ledger quantities and traceable lots for one warehouse. The preparer cannot record or post their own count.</p>
        <div><label className="label">Warehouse</label><select className="input" required value={warehouseId} onChange={e=>setWarehouseId(e.target.value)}><option value="">Select warehouse</option>{warehouses.filter(x=>x.isActive).map(x=><option key={x.id} value={x.id}>{x.code} — {x.name}</option>)}</select></div>
        <div><label className="label">Count date</label><input className="input" type="date" required value={countDate} onChange={e=>setCountDate(e.target.value)}/></div>
        <button className="btn-primary w-full" disabled={busy || !warehouseId}>Open physical count</button>
      </form>
    </div>
  </div>;
}
