"use client";

import { useEffect, useState } from "react";
import { api, extractErrorMessage } from "@/lib/api";

type Item = { id: string; sku: string; name: string };
type ReceiptLine = { id: string; inventoryItemId: string; quantityReceived: number; unitCost: number; lotNumber?: string | null; serialNumber?: string | null; expiryDate?: string | null };
type Receipt = { id: string; grnNo: string; purchaseOrderId: string; receiptDate: string; warehouseId?: string | null; lines: ReceiptLine[] };
type ReturnLine = { id: string; goodsReceiptLineId: string; inventoryItemId: string; quantity: number; unitCost: number; apInvoiceLineId?: string | null; inventoryMovementId?: string | null; journalEntryId?: string | null; priceVarianceJournalEntryId?: string | null };
type SupplierCreditNote = { id: string; creditNoteNo: string; supplierId: string; supplierReturnId: string; apInvoiceId: string; creditNoteDate: string; currency: string; subtotal: number; vatAmount: number; whtAmount: number; total: number; supplierCreditAmount: number; creditBalance: number; status: string; lines: Array<{ id: string; quantity: number; subtotal: number; vatAmount: number; whtAmount: number }> };
type ApInvoice = { id: string; invoiceNo: string; supplierId: string; currency: string; outstanding: number; status: string };
type SupplierReturn = { id: string; returnNumber: string; goodsReceiptId: string; purchaseOrderId: string; returnDate: string; reason: string; status: string; isFullGrnReversal: boolean; cancelledAt?: string | null; cancellationReason?: string | null; lines: ReturnLine[] };
const today = () => new Date().toISOString().slice(0, 10);
const fmt = (n: number) => Number(n ?? 0).toLocaleString(undefined, { maximumFractionDigits: 3 });

export default function SupplierReturnsWorkspace() {
  const [receipts, setReceipts] = useState<Receipt[]>([]);
  const [items, setItems] = useState<Item[]>([]);
  const [returns, setReturns] = useState<SupplierReturn[]>([]);
  const [creditNotes, setCreditNotes] = useState<SupplierCreditNote[]>([]);
  const [creditError, setCreditError] = useState<string | null>(null);
  const [apInvoices, setApInvoices] = useState<ApInvoice[]>([]);
  const [creditNoteDate, setCreditNoteDate] = useState(today());
  const [creditTargetInvoices, setCreditTargetInvoices] = useState<Record<string, string>>({});
  const [creditApplyAmounts, setCreditApplyAmounts] = useState<Record<string, number>>({});
  const [creditApplications, setCreditApplications] = useState<Record<string, any[]>>({});
  const [expandedCreditNote, setExpandedCreditNote] = useState<string | null>(null);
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
    const [notes, invoices] = await Promise.allSettled([
      api.get("/ap/supplier-credit-notes"),
      api.get("/ap/invoices")
    ]);
    setReceipts(r.data); setItems(i.data); setReturns(s.data);
    if (notes.status === "fulfilled") { setCreditNotes(notes.value.data); setCreditError(null); }
    else { setCreditNotes([]); setCreditError(extractErrorMessage(notes.reason)); }
    if (invoices.status === "fulfilled") setApInvoices(invoices.value.data);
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
  async function createCreditNotes(returnId: string) {
    await run(async () => { await api.post("/ap/supplier-returns/" + returnId + "/credit-notes", { creditNoteDate }); },
      "Source-linked supplier credit note draft(s) created. Review and post each note to update AP and GL.");
  }
  async function postCreditNote(id: string) {
    await run(async () => { await api.post("/ap/supplier-credit-notes/" + id + "/post", {}); },
      "Supplier credit note posted to the AP control, VAT and WHT accounts.");
  }
  async function loadCreditApplications(noteId: string) {
    try {
      const r = await api.get("/ap/supplier-credit-notes/" + noteId + "/applications");
      setCreditApplications(current => ({ ...current, [noteId]: r.data }));
      setExpandedCreditNote(noteId);
    } catch (e) { setError(extractErrorMessage(e)); }
  }
  async function applyCredit(note: SupplierCreditNote) {
    const targetInvoiceId = creditTargetInvoices[note.id];
    const amount = Number(creditApplyAmounts[note.id] || 0);
    if (!targetInvoiceId || amount <= 0) { setError("Select an eligible supplier invoice and enter a positive credit amount."); return; }
    await run(async () => {
      await api.post("/ap/supplier-credit-notes/" + note.id + "/apply", {
        targetInvoiceId, amount, applicationDate: new Date().toISOString()
      });
      const r = await api.get("/ap/supplier-credit-notes/" + note.id + "/applications");
      setCreditApplications(current => ({ ...current, [note.id]: r.data }));
    }, "Supplier credit applied to the selected invoice.");
  }
  async function reverseCreditApplication(noteId: string, applicationId: string) {
    const reason = window.prompt("Reason for reversing this supplier-credit application:");
    if (!reason?.trim()) return;
    await run(async () => {
      await api.post("/ap/supplier-credit-applications/" + applicationId + "/reverse", {
        reversalDate: new Date().toISOString(), reason: reason.trim()
      });
      const r = await api.get("/ap/supplier-credit-notes/" + noteId + "/applications");
      setCreditApplications(current => ({ ...current, [noteId]: r.data }));
    }, "Supplier-credit application reversed; invoice and credit balances restored.");
  }
  async function reverseCreditNote(id: string) {
    const reason = window.prompt("Reason for reversing this supplier credit note. All active applications must be reversed first:");
    if (!reason?.trim()) return;
    await run(async () => {
      await api.post("/ap/supplier-credit-notes/" + id + "/reverse", {
        reversalDate: new Date().toISOString(), reason: reason.trim()
      });
    }, "Supplier credit note reversed through a compensating journal.");
  }

  return <div className="space-y-4">
    {error && <div role="alert" className="rounded bg-red-50 p-3 text-sm text-red-700">{error}</div>}
    {message && <div role="status" className="rounded bg-emerald-50 p-3 text-sm text-emerald-800">{message}</div>}
    <div className="grid grid-cols-1 xl:grid-cols-3 gap-4">
      <section className="card xl:col-span-2 overflow-x-auto">
        <h2 className="font-semibold mb-3">Supplier returns and GRN reversals</h2>
        <div className="max-w-2xl mb-3"><label className="label">Independent cancellation reason (required for draft cancellation)</label><input className="input" value={cancellationReason} onChange={e=>setCancellationReason(e.target.value)} placeholder="e.g. Return inspection withdrawn; quantities to be reselected"/></div>
        <table className="table-base"><thead><tr><th>Return</th><th>Source GRN</th><th>Date</th><th>Type</th><th>Lines</th><th>AVCO PPV journals</th><th>Status</th><th>Action</th></tr></thead><tbody>
          {returns.map(x => <tr key={x.id}><td className="font-mono text-xs">{x.returnNumber}</td><td className="font-mono text-xs">{receipts.find(r=>r.id===x.goodsReceiptId)?.grnNo || x.goodsReceiptId.slice(0,8)}</td><td>{x.returnDate.slice(0,10)}</td><td>{x.isFullGrnReversal?"Full GRN reversal":"Partial return"}</td><td className="text-right">{x.lines.length}</td><td>{x.lines.filter(line=>line.priceVarianceJournalEntryId).length ? x.lines.filter(line=>line.priceVarianceJournalEntryId).length+" posted" : "—"}</td><td><div>{x.status}</div>{x.status==="Cancelled"&&<div className="text-xs text-slate-500 max-w-48">{x.cancellationReason || "No reason recorded"}</div>}</td><td><div className="flex flex-wrap gap-2">{x.status==="Draft"&&<><button className="btn-secondary text-xs" disabled={busy} onClick={()=>void postReturn(x.id)}>Post</button><button className="btn-secondary text-xs" disabled={busy || cancellationReason.trim().length<5} onClick={()=>void cancelReturn(x.id)}>Cancel draft</button></>}{x.status==="Posted"&&x.lines.some(line=>line.apInvoiceLineId)&&!creditNotes.some(note=>note.supplierReturnId===x.id&&note.status!=="Reversed")&&<button className="btn-secondary text-xs" disabled={busy} onClick={()=>void createCreditNotes(x.id)}>Create AP credit note</button>}</div></td></tr>)}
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
    <section className="card space-y-3 overflow-x-auto">
      {creditError && <p role="alert" className="text-xs text-amber-700">Supplier-credit register is unavailable with the current permissions: {creditError}</p>}
      <div className="flex flex-wrap items-end justify-between gap-3">
        <div><h2 className="font-semibold">Supplier credit notes and applications</h2><p className="text-xs text-slate-500">Credit notes retain exact supplier-return, AP invoice-line and tax-component attribution.</p></div>
        <div><label className="label">Credit-note date</label><input className="input" type="date" value={creditNoteDate} onChange={e=>setCreditNoteDate(e.target.value)}/></div>
      </div>
      <table className="table-base"><thead><tr><th>Credit note</th><th>Source return / invoice</th><th>Gross</th><th>WHT</th><th>Supplier credit</th><th>Unapplied</th><th>Status</th><th>Actions</th></tr></thead><tbody>
        {creditNotes.map(note=><tr key={note.id}>
          <td className="font-mono text-xs">{note.creditNoteNo}</td>
          <td className="text-xs">{returns.find(x=>x.id===note.supplierReturnId)?.returnNumber || note.supplierReturnId.slice(0,8)}<div className="text-slate-500">{apInvoices.find(x=>x.id===note.apInvoiceId)?.invoiceNo || note.apInvoiceId.slice(0,8)}</div></td>
          <td className="text-right">{fmt(note.total)} {note.currency}<div className="text-xs text-slate-500">VAT {fmt(note.vatAmount)}</div></td>
          <td className="text-right">{fmt(note.whtAmount)}</td>
          <td className="text-right">{fmt(note.supplierCreditAmount)}</td>
          <td className="text-right">{fmt(note.creditBalance)}</td>
          <td>{note.status}</td>
          <td><div className="flex flex-wrap gap-2">
            {note.status==="Draft"&&<button className="btn-secondary text-xs" disabled={busy} onClick={()=>void postCreditNote(note.id)}>Post</button>}
            {note.status==="Posted"&&<button className="btn-secondary text-xs" disabled={busy} onClick={()=>void loadCreditApplications(note.id)}>Applications</button>}
            {note.status==="Posted"&&note.creditBalance>0&&<div className="flex flex-wrap gap-1">
              <select className="input text-xs" aria-label="Target invoice" value={creditTargetInvoices[note.id]||""} onChange={e=>setCreditTargetInvoices(v=>({...v,[note.id]:e.target.value}))}>
                <option value="">Target invoice</option>{apInvoices.filter(i=>i.supplierId===note.supplierId&&i.currency.toUpperCase()===note.currency.toUpperCase()&&i.outstanding>0&&i.status!=="Draft"&&i.status!=="Cancelled").map(i=><option key={i.id} value={i.id}>{i.invoiceNo} · {fmt(i.outstanding)} {i.currency}</option>)}
              </select>
              <input className="input w-24 text-xs" aria-label="Credit application amount" type="number" min="0.01" max={note.creditBalance} step="0.01" value={creditApplyAmounts[note.id]??""} onChange={e=>setCreditApplyAmounts(v=>({...v,[note.id]:Number(e.target.value)}))}/>
              <button className="btn-secondary text-xs" disabled={busy} onClick={()=>void applyCredit(note)}>Apply</button>
            </div>}
            {note.status==="Posted"&&note.creditBalance===note.supplierCreditAmount&&<button className="btn-secondary text-xs" disabled={busy} onClick={()=>void reverseCreditNote(note.id)}>Reverse note</button>}
          </div></td>
        </tr>)}
      </tbody></table>
      {!creditNotes.length&&<p className="text-sm text-slate-500 py-3">No supplier credit notes recorded. Post an invoiced supplier return, then create its AP credit note.</p>}
      {expandedCreditNote&&<div className="rounded border p-3 space-y-2">
        <div className="flex justify-between"><h3 className="font-medium text-sm">Applications for {creditNotes.find(x=>x.id===expandedCreditNote)?.creditNoteNo}</h3><button className="btn-secondary text-xs" onClick={()=>setExpandedCreditNote(null)}>Close</button></div>
        {(creditApplications[expandedCreditNote]||[]).map(application=><div key={application.id} className="flex flex-wrap items-center justify-between gap-2 text-sm border-t pt-2">
          <span>{application.invoiceNo} · {fmt(application.appliedAmount)} · {String(application.applicationDate).slice(0,10)} {application.reversedAtUtc ? "· Reversed " + String(application.reversedAtUtc).slice(0,10) : ""}</span>
          {!application.reversedAtUtc&&<button className="btn-secondary text-xs" disabled={busy} onClick={()=>void reverseCreditApplication(expandedCreditNote,application.id)}>Reverse application</button>}
        </div>)}
        {!(creditApplications[expandedCreditNote]||[]).length&&<p className="text-xs text-slate-500">No applications recorded.</p>}
      </div>}
    </section>
  </div>;
}
