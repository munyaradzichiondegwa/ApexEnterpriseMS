"use client";

import { useEffect, useState } from "react";
import { api, extractErrorMessage } from "@/lib/api";

type Item = { id: string; sku: string; name: string };
type ReceiptLine = { id: string; inventoryItemId: string; quantityReceived: number; unitCost: number; lotNumber?: string | null; serialNumber?: string | null; expiryDate?: string | null };
type Receipt = { id: string; grnNo: string; purchaseOrderId: string; receiptDate: string; warehouseId?: string | null; lines: ReceiptLine[] };
type ReturnLine = { id: string; goodsReceiptLineId: string; inventoryItemId: string; quantity: number; unitCost: number; inventoryMovementId?: string | null; journalEntryId?: string | null; priceVarianceJournalEntryId?: string | null };
type SupplierReturn = { id: string; returnNumber: string; goodsReceiptId: string; purchaseOrderId: string; returnDate: string; reason: string; status: string; isFullGrnReversal: boolean; cancelledAt?: string | null; cancellationReason?: string | null; lines: ReturnLine[] };
const today = () => new Date().toISOString().slice(0, 10);
const fmt = (n: number) => Number(n ?? 0).toLocaleString(undefined, { maximumFractionDigits: 3 });

export default function SupplierReturnsWorkspace() {
  const [receipts, setReceipts] = useState<Receipt[]>([]);
  const [items, setItems] = useState<Item[]>([]);
  const [returns, setReturns] = useState<SupplierReturn[]>([]);
  const [receiptId, setReceiptId] = useState("");
  const [returnDate, setReturnDate] = useState(today());
  const [reason, setReason] = useState("");
  const [fullReversal, setFullReversal] = useState(false);
  const [cancellationReason, setCancellationReason] = useState("");
  const [quantities, setQuantities] = useState<Record<string, number>>({});
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);

  async function load() {
    const [r, i, s] = await Promise.all([
      api.get("/supply-chain/goods-receipts"),
      api.get("/inventory/items"),
      api.get("/supply-chain/supplier-returns")
    ]);
    setReceipts(r.data); setItems(i.data); setReturns(s.data);
    setReceiptId(v => v || r.data[0]?.id || "");
  }
  useEffect(() => { void load().catch(e => setError(extractErrorMessage(e))); }, []);
  const selectedReceipt = receipts.find(x => x.id === receiptId);
  async function run(action: () => Promise<void>, success: string) {
    setBusy(true); setError(null); setMessage(null);
    try { await action(); await load(); setMessage(success); }
    catch (e) { setError(extractErrorMessage(e)); }
    finally { setBusy(false); }
  }
  async function createReturn(e: React.FormEvent) {
    e.preventDefault();
    if (!selectedReceipt) return;
    const lines = selectedReceipt.lines.map(line => ({
      goodsReceiptLineId: line.id, quantity: Number(quantities[line.id] || 0)
    })).filter(x => x.quantity > 0);
    if (!fullReversal && lines.length === 0) { setError("Enter a positive return quantity for at least one receipt line."); return; }
    await run(async () => {
      await api.post("/supply-chain/goods-receipts/" + receiptId + "/returns", {
        returnDate, reason, lines: fullReversal ? [] : lines, isFullGrnReversal: fullReversal
      });
      setReason(""); setFullReversal(false); setQuantities({});
    }, "Supplier return prepared. A different authorised user must post it.");
  }
  async function postReturn(id: string) {
    await run(async () => { await api.post("/supply-chain/supplier-returns/" + id + "/post", {}); },
      "Supplier return posted. Inventory, FIFO/AVCO valuation, GRNI, any AVCO price variance and PO receipt quantities were updated atomically.");
  }
  async function cancelReturn(id: string) {
    if (cancellationReason.trim().length < 5) { setError("Enter a documented reason of at least five characters to release the draft return reservation."); return; }
    await run(async () => { await api.post("/supply-chain/supplier-returns/" + id + "/cancel", { reason: cancellationReason }); setCancellationReason(""); },
      "Draft supplier return cancelled by an independent user. Its quantities are released for a new return.");
  }

  return <div className="space-y-4">
    {error && <div role="alert" className="rounded bg-red-50 p-3 text-sm text-red-700">{error}</div>}
    {message && <div role="status" className="rounded bg-emerald-50 p-3 text-sm text-emerald-800">{message}</div>}
    <div className="grid grid-cols-1 xl:grid-cols-3 gap-4">
      <section className="card xl:col-span-2 overflow-x-auto">
        <h2 className="font-semibold mb-3">Supplier returns and GRN reversals</h2>
        <div className="max-w-2xl mb-3"><label className="label">Independent cancellation reason (required for draft cancellation)</label><input className="input" value={cancellationReason} onChange={e=>setCancellationReason(e.target.value)} placeholder="e.g. Return inspection withdrawn; quantities to be reselected"/></div>
        <table className="table-base"><thead><tr><th>Return</th><th>Source GRN</th><th>Date</th><th>Type</th><th>Lines</th><th>AVCO PPV journals</th><th>Status</th><th>Action</th></tr></thead><tbody>
          {returns.map(x => <tr key={x.id}><td className="font-mono text-xs">{x.returnNumber}</td><td className="font-mono text-xs">{receipts.find(r=>r.id===x.goodsReceiptId)?.grnNo || x.goodsReceiptId.slice(0,8)}</td><td>{x.returnDate.slice(0,10)}</td><td>{x.isFullGrnReversal?"Full GRN reversal":"Partial return"}</td><td className="text-right">{x.lines.length}</td><td>{x.lines.filter(line=>line.priceVarianceJournalEntryId).length ? x.lines.filter(line=>line.priceVarianceJournalEntryId).length+" posted" : "—"}</td><td><div>{x.status}</div>{x.status==="Cancelled"&&<div className="text-xs text-slate-500 max-w-48">{x.cancellationReason || "No reason recorded"}</div>}</td><td>{x.status==="Draft"&&<div className="flex gap-2"><button className="btn-secondary text-xs" disabled={busy} onClick={()=>void postReturn(x.id)}>Post</button><button className="btn-secondary text-xs" disabled={busy || cancellationReason.trim().length<5} onClick={()=>void cancelReturn(x.id)}>Cancel draft</button></div>}</td></tr>)}
        </tbody></table>
        {!returns.length && <p className="text-sm text-slate-500 py-4">No supplier returns have been prepared.</p>}
      </section>
      <form onSubmit={createReturn} className="card space-y-3 h-fit">
        <h2 className="font-semibold">Prepare return / reverse GRN</h2>
        <div><label className="label">Goods receipt</label><select className="input" required value={receiptId} onChange={e=>{setReceiptId(e.target.value);setQuantities({});}}><option value="">Select GRN</option>{receipts.map(x=><option key={x.id} value={x.id}>{x.grnNo + " · " + x.receiptDate.slice(0,10)}</option>)}</select></div>
        <div><label className="label">Return date</label><input className="input" type="date" required value={returnDate} onChange={e=>setReturnDate(e.target.value)}/></div>
        <div><label className="label">Reason</label><textarea className="input" required rows={2} value={reason} onChange={e=>setReason(e.target.value)}/></div>
        <label className="flex items-center gap-2 text-sm"><input type="checkbox" checked={fullReversal} onChange={e=>setFullReversal(e.target.checked)}/> Reverse all unreturned, uninvoiced quantities on this GRN</label>
        {selectedReceipt && !fullReversal && <div className="space-y-2 max-h-72 overflow-y-auto">
          {selectedReceipt.lines.map(line => <div key={line.id} className="rounded border p-2">
            <div className="text-sm font-medium">{items.find(i=>i.id===line.inventoryItemId)?.sku || line.inventoryItemId.slice(0,8)} · {items.find(i=>i.id===line.inventoryItemId)?.name || "Inventory item"}</div>
            <div className="text-xs text-slate-500">Received {fmt(line.quantityReceived)} · unit cost {fmt(line.unitCost)}{line.lotNumber ? " · lot " + line.lotNumber : ""}{line.serialNumber ? " · serial " + line.serialNumber : ""}</div>
            <div className="mt-2"><label className="label">Return quantity</label><input className="input" type="number" min="0" max={line.quantityReceived} step="0.000001" value={quantities[line.id] ?? 0} onChange={e=>setQuantities(v=>({...v,[line.id]:Number(e.target.value)}))}/></div>
          </div>)}
        </div>}
        {fullReversal && <p className="text-xs text-amber-700">Posting is blocked if any quantity on the purchase order has already been invoiced. Reverse the AP invoice through its controlled workflow first.</p>}
        <button className="btn-primary w-full" disabled={busy || !receiptId || !reason.trim()}>Prepare supplier return</button>
      </form>
    </div>
  </div>;
}
