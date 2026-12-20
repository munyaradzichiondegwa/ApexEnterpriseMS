"use client";

import { useEffect, useState } from "react";
import AppShell from "@/components/AppShell";
import { api, extractErrorMessage } from "@/lib/api";

type Vendor = { id: string; code: string; name: string; email?: string | null; currency: string; category?: string | null; isApproved: boolean; isBlacklisted: boolean; taxClearanceValidTo?: string | null; registrationValidTo?: string | null };
type Item = { id: string; sku: string; name: string; unitOfMeasure: string; isActive: boolean };
type Warehouse = { id: string; code: string; name: string; isActive: boolean };
type PoLine = { id: string; inventoryItemId: string; quantityOrdered: number; quantityReceived: number; unitCost: number; lineTotal: number };
type PurchaseOrder = { id: string; poNo: string; vendorId: string; issueDate: string; expectedDelivery?: string | null; status: string; currency?: string | null; total: number; lines: PoLine[] };
type GoodsReceipt = { id: string; grnNo: string; purchaseOrderId: string; receiptDate: string; warehouseId?: string | null; isReversed: boolean; lines: { id: string; purchaseOrderLineId: string; inventoryItemId: string; quantityReceived: number; unitCost: number }[] };
type LineDraft = { inventoryItemId: string; quantity: number; unitCost: number };
type VendorPerformance = { vendorId: string; vendorCode: string; vendorName: string; asOfDate: string; purchaseOrderCount: number; completedOrderCount: number; overdueOpenOrderCount: number; orderedQuantity: number; receivedQuantity: number; fulfilmentRatePct: number; onTimeCompletedOrderCount: number; onTimeEligibleOrderCount: number; onTimeDeliveryRatePct: number; goodsReceiptValue: number; orders: { purchaseOrderId: string; purchaseOrderNo: string; status: string; expectedDelivery?: string | null; lastReceiptDate?: string | null; orderedQuantity: number; receivedQuantity: number; deliveredOnTime?: boolean | null }[]; exceptions: string[] };
const today = () => new Date().toISOString().slice(0, 10);
const fmt = (n: number) => Number(n ?? 0).toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 });

export default function SupplyChainPage() {
  const [vendors, setVendors] = useState<Vendor[]>([]);
  const [items, setItems] = useState<Item[]>([]);
  const [warehouses, setWarehouses] = useState<Warehouse[]>([]);
  const [orders, setOrders] = useState<PurchaseOrder[]>([]);
  const [goodsReceipts, setGoodsReceipts] = useState<GoodsReceipt[]>([]);
  const [tab, setTab] = useState<"orders" | "vendors" | "receipts">("orders");
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [vendorForm, setVendorForm] = useState({ code: "", name: "", email: "", phone: "", currency: "USD", category: "" });
  const [eligibility, setEligibility] = useState({ vendorId: "", taxClearanceValidTo: "", registrationValidTo: "", isBlacklisted: false, blacklistedReason: "" });
  const [poForm, setPoForm] = useState({ vendorId: "", issueDate: today(), expectedDelivery: "", lines: [{ inventoryItemId: "", quantity: 1, unitCost: 0 }] as LineDraft[] });
  const [selectedPoId, setSelectedPoId] = useState("");
  const [receiptDate, setReceiptDate] = useState(today());
  const [warehouseId, setWarehouseId] = useState("");
  const [receiptQuantities, setReceiptQuantities] = useState<Record<string, number>>({});
  const [vendorPerformance, setVendorPerformance] = useState<VendorPerformance | null>(null);
  const [performanceLoading, setPerformanceLoading] = useState(false);
  const [reversalForm, setReversalForm] = useState({ receiptId: "", reversalDate: today(), reason: "" });

  async function load() {
    setError(null);
    try {
      const [v, i, p, w, g] = await Promise.all([api.get("/supply-chain/vendors"), api.get("/inventory/items"), api.get("/supply-chain/purchase-orders"), api.get("/inventory/warehouses"), api.get("/supply-chain/goods-receipts")]);
      setVendors(v.data); setItems(i.data.filter((x: Item) => x.isActive)); setOrders(p.data); setWarehouses(w.data); setGoodsReceipts(g.data);
      setPoForm(current => ({ ...current, vendorId: current.vendorId || v.data.find((x: Vendor) => x.isApproved && !x.isBlacklisted)?.id || "", lines: current.lines.map(line => ({ ...line, inventoryItemId: line.inventoryItemId || i.data[0]?.id || "" })) }));
      setSelectedPoId(current => current || (p.data as PurchaseOrder[]).find(x => x.status === "Approved" || x.status === "Partial")?.id || "");
    } catch (e) { setError(extractErrorMessage(e)); }
  }
  useEffect(() => { void load(); }, []);

  async function run(action: () => Promise<unknown>, success: string) {
    setBusy(true); setError(null); setMessage(null);
    try { await action(); await load(); setMessage(success); }
    catch (e) { setError(extractErrorMessage(e)); }
    finally { setBusy(false); }
  }
  async function createVendor(e: React.FormEvent) {
    e.preventDefault();
    await run(async () => {
      await api.post("/supply-chain/vendors", vendorForm);
      setVendorForm({ code: "", name: "", email: "", phone: "", currency: "USD", category: "" });
    }, "Vendor created as Pending. A different authorised user must verify the documents and approve eligibility.");
  }
  async function loadVendorPerformance(vendorId: string) {
    setPerformanceLoading(true); setError(null);
    try { setVendorPerformance((await api.get("/supply-chain/vendors/" + vendorId + "/performance")).data); }
    catch (e) { setError(extractErrorMessage(e)); setVendorPerformance(null); }
    finally { setPerformanceLoading(false); }
  }
  async function updateEligibility(e: React.FormEvent) {
    e.preventDefault();
    if (!eligibility.vendorId) return;
    await run(async () => {
      await api.put("/supply-chain/vendors/" + eligibility.vendorId + "/eligibility", {
        isApproved: !eligibility.isBlacklisted, isBlacklisted: eligibility.isBlacklisted,
        blacklistedReason: eligibility.isBlacklisted ? eligibility.blacklistedReason : null,
        taxClearanceValidTo: eligibility.taxClearanceValidTo || null,
        registrationValidTo: eligibility.registrationValidTo || null
      });
      setEligibility({ vendorId: "", taxClearanceValidTo: "", registrationValidTo: "", isBlacklisted: false, blacklistedReason: "" });
    }, eligibility.isBlacklisted ? "Vendor blacklisting recorded." : "Vendor eligibility decision recorded.");
  }
  function updatePoLine(index: number, patch: Partial<LineDraft>) {
    setPoForm(v => ({ ...v, lines: v.lines.map((line, i) => i === index ? { ...line, ...patch } : line) }));
  }
  async function createPo(e: React.FormEvent) {
    e.preventDefault();
    await run(async () => {
      await api.post("/supply-chain/purchase-orders", {
        vendorId: poForm.vendorId, issueDate: poForm.issueDate, expectedDelivery: poForm.expectedDelivery || null,
        fundCentreId: null, grantId: null,
        lines: poForm.lines.map(l => ({ inventoryItemId: l.inventoryItemId, quantity: Number(l.quantity), unitCost: Number(l.unitCost) }))
      });
      setPoForm(v => ({ ...v, issueDate: today(), expectedDelivery: "", lines: [{ inventoryItemId: items[0]?.id || "", quantity: 1, unitCost: 0 }] }));
    }, "Purchase order created in Draft status. It must be approved before goods can be received.");
  }
  async function approvePo(id: string) {
    await run(async () => { await api.post("/supply-chain/purchase-orders/" + id + "/approve"); }, "Purchase order approved. Any linked public-sector commitment was processed by the API.");
  }
  async function cancelPo(id: string) {
    if (!window.confirm("Cancel this purchase order? Orders with receipts or AP invoices cannot be cancelled.")) return;
    await run(async () => { await api.post("/supply-chain/purchase-orders/" + id + "/cancel"); }, "Purchase order cancelled.");
  }
  async function reverseGoodsReceipt(e: React.FormEvent) {
    e.preventDefault();
    const receipt = goodsReceipts.find(x => x.id === reversalForm.receiptId);
    if (!receipt || receipt.isReversed) return;
    await run(async () => {
      await api.post("/supply-chain/goods-receipts/" + receipt.id + "/reverse", {
        reversalDate: reversalForm.reversalDate, reason: reversalForm.reason
      });
      setReversalForm({ receiptId: "", reversalDate: today(), reason: "" });
    }, "Goods receipt reversed. Inventory, FIFO/AVCO valuation, original GRN journals and PO received quantities were restored together.");
  }
  async function receiveGoods(e: React.FormEvent) {
    e.preventDefault();
    const po = orders.find(x => x.id === selectedPoId);
    if (!po) return;
    const lines = po.lines.filter(line => Number(receiptQuantities[line.id] || 0) > 0).map(line => ({
      purchaseOrderLineId: line.id, inventoryItemId: line.inventoryItemId,
      quantityReceived: Number(receiptQuantities[line.id]), unitCost: line.unitCost
    }));
    if (!lines.length) { setError("Enter a positive receipt quantity for at least one outstanding PO line."); return; }
    await run(async () => {
      await api.post("/supply-chain/purchase-orders/" + po.id + "/receive", { receiptDate, warehouseId: warehouseId || null, lines });
      setReceiptQuantities({});
      setSelectedPoId("");
    }, "Goods receipt posted. Inventory, FIFO/AVCO valuation and the GL were updated together.");
  }

  const selectedPo = orders.find(x => x.id === selectedPoId);
  const eligibleVendors = vendors.filter(v => v.isApproved && !v.isBlacklisted && !!v.taxClearanceValidTo && !!v.registrationValidTo &&
    new Date(v.taxClearanceValidTo).getTime() >= new Date(today()).getTime() &&
    new Date(v.registrationValidTo).getTime() >= new Date(today()).getTime());
  const openOrders = orders.filter(p => ["Draft", "Submitted", "Approved", "Partial"].includes(p.status));

  return <AppShell>
    <div className="flex flex-wrap justify-between gap-3 mb-5"><div><h1 className="text-2xl font-bold mb-1">Supply Chain & Procurement</h1><p className="text-slate-500">Vendor eligibility, purchase orders, approvals, goods receipt and inventory/GL integration.</p></div><div className="text-sm text-slate-600">{vendors.length} vendors · {orders.length} purchase orders · {eligibleVendors.length} eligible vendors</div></div>
    {error && <div role="alert" className="bg-red-50 text-red-700 rounded p-3 my-4 text-sm">{error}</div>}
    {message && <div role="status" className="bg-emerald-50 text-emerald-800 rounded p-3 my-4 text-sm">{message}</div>}
    <div className="grid grid-cols-2 lg:grid-cols-4 gap-3 my-5">
      <div className="card"><div className="text-xs text-slate-500">Eligible vendors</div><div className="text-2xl font-semibold">{eligibleVendors.length}</div></div>
      <div className="card"><div className="text-xs text-slate-500">Pending vendors</div><div className="text-2xl font-semibold">{vendors.filter(v=>!v.isApproved&&!v.isBlacklisted).length}</div></div>
      <div className="card"><div className="text-xs text-slate-500">Open purchase orders</div><div className="text-2xl font-semibold">{openOrders.length}</div></div>
      <div className="card"><div className="text-xs text-slate-500">Outstanding order value</div><div className="text-2xl font-semibold">{fmt(openOrders.reduce((s,p)=>s+p.total,0))}</div></div>
    </div>
    <div className="flex gap-2 mb-5"><button className={tab==="orders"?"btn-primary":"btn-secondary"} onClick={()=>setTab("orders")}>Purchase orders & receipts</button><button className={tab==="vendors"?"btn-primary":"btn-secondary"} onClick={()=>setTab("vendors")}>Vendor register & eligibility</button><button className={tab==="receipts"?"btn-primary":"btn-secondary"} onClick={()=>setTab("receipts")}>Goods receipts</button></div>

    {tab === "vendors" && <div className="grid grid-cols-1 xl:grid-cols-3 gap-5">
      <section className="xl:col-span-2 card overflow-x-auto"><h2 className="font-semibold mb-3">Vendor register</h2><table className="table-base"><thead><tr><th>Code / Vendor</th><th>Currency</th><th>Category</th><th>Eligibility</th><th>Tax clearance</th><th>Registration</th><th>Action</th></tr></thead><tbody>
        {vendors.map(v=><tr key={v.id}><td><div className="font-mono text-xs">{v.code}</div><div className="font-medium">{v.name}</div><div className="text-xs text-slate-500">{v.email||""}</div></td><td>{v.currency}</td><td>{v.category||"—"}</td><td>{v.isBlacklisted?"Blacklisted":v.isApproved?"Approved":"Pending"}</td><td>{v.taxClearanceValidTo?new Date(v.taxClearanceValidTo).toLocaleDateString():"Not recorded"}</td><td>{v.registrationValidTo?new Date(v.registrationValidTo).toLocaleDateString():"Not recorded"}</td><td><div className="flex flex-wrap gap-1"><button className="btn-secondary text-xs" disabled={performanceLoading} onClick={()=>void loadVendorPerformance(v.id)}>Performance</button>{!v.isApproved&&!v.isBlacklisted&&<button className="btn-secondary text-xs" onClick={()=>setEligibility(x=>({...x,vendorId:v.id}))}>Review</button>}</div></td></tr>)}
      </tbody></table>
        {vendorPerformance&&<div className="border-t mt-4 pt-4">
          <h3 className="font-semibold mb-3">Delivery performance — {vendorPerformance.vendorCode} / {vendorPerformance.vendorName}</h3>
          <div className="grid grid-cols-2 lg:grid-cols-4 gap-2 mb-3">
            <div className="rounded bg-slate-50 p-3"><div className="text-xs text-slate-500">Fulfilment</div><div className="text-lg font-semibold">{fmt(vendorPerformance.fulfilmentRatePct)}%</div></div>
            <div className="rounded bg-slate-50 p-3"><div className="text-xs text-slate-500">On-time delivery</div><div className="text-lg font-semibold">{vendorPerformance.onTimeEligibleOrderCount>0?fmt(vendorPerformance.onTimeDeliveryRatePct)+"%":"N/A"}</div></div>
            <div className="rounded bg-slate-50 p-3"><div className="text-xs text-slate-500">Overdue open POs</div><div className="text-lg font-semibold">{vendorPerformance.overdueOpenOrderCount}</div></div>
            <div className="rounded bg-slate-50 p-3"><div className="text-xs text-slate-500">GRN value</div><div className="text-lg font-semibold">{fmt(vendorPerformance.goodsReceiptValue)}</div></div>
          </div>
          <p className="text-xs text-slate-500 mb-2">As of {new Date(vendorPerformance.asOfDate).toLocaleDateString()}. Delivery measures are derived from PO dates and GRN line evidence; this is not a supplier quality certification.</p>
          {vendorPerformance.exceptions.length>0&&<ul className="text-xs text-amber-700 list-disc pl-5 mb-3">{vendorPerformance.exceptions.map((x,i)=><li key={i}>{x}</li>)}</ul>}
          <table className="table-base"><thead><tr><th>Purchase order</th><th>Status</th><th>Expected</th><th>Last receipt</th><th>Received / ordered</th><th>On time</th></tr></thead><tbody>
            {vendorPerformance.orders.map(o=><tr key={o.purchaseOrderId}><td className="font-mono text-xs">{o.purchaseOrderNo}</td><td>{o.status}</td><td>{o.expectedDelivery?new Date(o.expectedDelivery).toLocaleDateString():"—"}</td><td>{o.lastReceiptDate?new Date(o.lastReceiptDate).toLocaleDateString():"—"}</td><td className="text-right">{fmt(o.receivedQuantity)} / {fmt(o.orderedQuantity)}</td><td>{o.deliveredOnTime===null?"Not measured":o.deliveredOnTime?"Yes":"No"}</td></tr>)}
          </tbody></table>
        </div>}
      </section>
      <div className="space-y-4">
        <form onSubmit={createVendor} className="card space-y-3"><h2 className="font-semibold">Register vendor</h2><div><label className="label">Vendor code</label><input className="input" required value={vendorForm.code} onChange={e=>setVendorForm({...vendorForm,code:e.target.value})}/></div><div><label className="label">Legal / trading name</label><input className="input" required value={vendorForm.name} onChange={e=>setVendorForm({...vendorForm,name:e.target.value})}/></div><div><label className="label">Email</label><input className="input" type="email" value={vendorForm.email} onChange={e=>setVendorForm({...vendorForm,email:e.target.value})}/></div><div className="grid grid-cols-2 gap-2"><div><label className="label">Currency</label><input className="input" maxLength={3} required value={vendorForm.currency} onChange={e=>setVendorForm({...vendorForm,currency:e.target.value.toUpperCase()})}/></div><div><label className="label">Category</label><input className="input" value={vendorForm.category} onChange={e=>setVendorForm({...vendorForm,category:e.target.value})}/></div></div><button className="btn-primary w-full" disabled={busy}>Create pending vendor</button></form>
        {eligibility.vendorId&&<form onSubmit={updateEligibility} className="card space-y-3"><h2 className="font-semibold">Independent eligibility review</h2><p className="text-xs text-slate-500">The vendor creator cannot approve their own record. Current tax-clearance and company-registration validity dates are mandatory for approval.</p><div><label className="label">Tax clearance valid to</label><input className="input" type="date" required={!eligibility.isBlacklisted} value={eligibility.taxClearanceValidTo} onChange={e=>setEligibility({...eligibility,taxClearanceValidTo:e.target.value})}/></div><div><label className="label">Company registration valid to</label><input className="input" type="date" required={!eligibility.isBlacklisted} value={eligibility.registrationValidTo} onChange={e=>setEligibility({...eligibility,registrationValidTo:e.target.value})}/></div><label className="flex items-center gap-2 text-sm"><input type="checkbox" checked={eligibility.isBlacklisted} onChange={e=>setEligibility({...eligibility,isBlacklisted:e.target.checked})}/> Blacklist vendor</label>{eligibility.isBlacklisted&&<div><label className="label">Blacklisting reason</label><textarea className="input" required value={eligibility.blacklistedReason} onChange={e=>setEligibility({...eligibility,blacklistedReason:e.target.value})}/></div>}<div className="flex gap-2"><button className="btn-primary flex-1" disabled={busy}>{eligibility.isBlacklisted?"Record blacklist":"Approve eligibility"}</button><button type="button" className="btn-secondary" onClick={()=>setEligibility({vendorId:"",taxClearanceValidTo:"",registrationValidTo:"",isBlacklisted:false,blacklistedReason:""})}>Close</button></div></form>}
      </div>
    </div>}

    {tab === "receipts" && <div className="grid grid-cols-1 xl:grid-cols-3 gap-5">
      <section className="xl:col-span-2 card overflow-x-auto"><h2 className="font-semibold mb-3">Goods receipt register</h2><table className="table-base"><thead><tr><th>GRN</th><th>Purchase order</th><th>Receipt date</th><th>Lines / quantity</th><th>Status</th><th>Action</th></tr></thead><tbody>
        {goodsReceipts.map(g=>{const po=orders.find(x=>x.id===g.purchaseOrderId);const qty=g.lines.reduce((s,l)=>s+l.quantityReceived,0);return <tr key={g.id}><td className="font-mono text-xs">{g.grnNo}</td><td>{po?.poNo||g.purchaseOrderId}</td><td>{new Date(g.receiptDate).toLocaleDateString()}</td><td>{g.lines.length} / {fmt(qty)}</td><td>{g.isReversed?"Reversed":"Posted"}</td><td>{!g.isReversed&&<button className="btn-secondary text-xs" onClick={()=>setReversalForm(v=>({...v,receiptId:g.id}))}>Reverse GRN</button>}</td></tr>})}
      </tbody></table>{!goodsReceipts.length&&<p className="text-sm text-slate-500 py-4">No goods receipts have been recorded.</p>}</section>
      <div className="space-y-4">
        {reversalForm.receiptId&&<form onSubmit={reverseGoodsReceipt} className="card space-y-3"><h2 className="font-semibold">Reverse goods receipt</h2><p className="text-xs text-amber-700">Reversal is blocked when a linked AP invoice exists, a FIFO receipt layer has been consumed, or subsequent AVCO movements prevent reliable reconstruction. Reverse downstream activity first.</p><div><label className="label">GRN</label><div className="input bg-slate-50">{goodsReceipts.find(g=>g.id===reversalForm.receiptId)?.grnNo}</div></div><div><label className="label">Reversal date</label><input className="input" type="date" required value={reversalForm.reversalDate} onChange={e=>setReversalForm({...reversalForm,reversalDate:e.target.value})}/></div><div><label className="label">Reason</label><textarea className="input" required maxLength={1000} value={reversalForm.reason} onChange={e=>setReversalForm({...reversalForm,reason:e.target.value})}/></div><div className="flex gap-2"><button className="btn-primary flex-1" disabled={busy}>Reverse GRN</button><button type="button" className="btn-secondary" onClick={()=>setReversalForm({receiptId:"",reversalDate:today(),reason:""})}>Cancel</button></div></form>}
      </div>
    </div>}

    {tab === "orders" && <div className="space-y-5">
      <div className="grid grid-cols-1 xl:grid-cols-3 gap-5">
        <section className="xl:col-span-2 card overflow-x-auto"><h2 className="font-semibold mb-3">Purchase-order register</h2><table className="table-base"><thead><tr><th>PO / Vendor</th><th>Issue date</th><th>Expected</th><th>Status</th><th>Received</th><th>Total</th><th>Actions</th></tr></thead><tbody>
          {orders.map(p=>{const vendor=vendors.find(v=>v.id===p.vendorId);const received=p.lines.reduce((s,l)=>s+l.quantityReceived,0);const ordered=p.lines.reduce((s,l)=>s+l.quantityOrdered,0);return <tr key={p.id}><td><div className="font-mono text-xs">{p.poNo}</div><div>{vendor?.name||p.vendorId}</div></td><td>{new Date(p.issueDate).toLocaleDateString()}</td><td>{p.expectedDelivery?new Date(p.expectedDelivery).toLocaleDateString():"—"}</td><td>{p.status}</td><td className="text-right">{fmt(received)} / {fmt(ordered)}</td><td className="text-right">{fmt(p.total)} {p.currency||""}</td><td><div className="flex flex-wrap gap-1">{["Draft","Submitted"].includes(p.status)&&<button className="btn-secondary text-xs" disabled={busy} onClick={()=>void approvePo(p.id)}>Approve</button>}{["Approved","Partial"].includes(p.status)&&<button className="btn-primary text-xs" onClick={()=>{setSelectedPoId(p.id);setReceiptQuantities({});}}>Receive</button>}{["Draft","Submitted","Approved"].includes(p.status)&&<button className="text-xs text-red-600" disabled={busy} onClick={()=>void cancelPo(p.id)}>Cancel</button>}</div></td></tr>})}
        </tbody></table>{!orders.length&&<p className="text-sm text-slate-500 py-4">No purchase orders have been created.</p>}</section>
        <form onSubmit={createPo} className="card space-y-3 h-fit"><h2 className="font-semibold">Create purchase order</h2><div><label className="label">Approved vendor</label><select className="input" required value={poForm.vendorId} onChange={e=>setPoForm({...poForm,vendorId:e.target.value})}><option value="">Select eligible vendor</option>{eligibleVendors.map(v=><option key={v.id} value={v.id}>{v.code} — {v.name} ({v.currency})</option>)}</select></div><div className="grid grid-cols-2 gap-2"><div><label className="label">Issue date</label><input className="input" type="date" required value={poForm.issueDate} onChange={e=>setPoForm({...poForm,issueDate:e.target.value})}/></div><div><label className="label">Expected delivery</label><input className="input" type="date" value={poForm.expectedDelivery} onChange={e=>setPoForm({...poForm,expectedDelivery:e.target.value})}/></div></div>
          <div className="border-t pt-3"><div className="flex justify-between items-center mb-2"><h3 className="text-sm font-semibold">Order lines</h3><button type="button" className="btn-secondary text-xs" onClick={()=>setPoForm(v=>({...v,lines:[...v.lines,{inventoryItemId:"",quantity:1,unitCost:0}]}))}>Add line</button></div>
            {poForm.lines.map((line,index)=><div key={index} className="border rounded p-3 mb-2 space-y-2"><div className="flex justify-between"><span className="text-xs font-semibold">Line {index+1}</span>{poForm.lines.length>1&&<button type="button" className="text-xs text-red-600" onClick={()=>setPoForm(v=>({...v,lines:v.lines.filter((_,i)=>i!==index)}))}>Remove</button>}</div><select className="input" required value={line.inventoryItemId} onChange={e=>updatePoLine(index,{inventoryItemId:e.target.value})}><option value="">Select stock item</option>{items.map(i=><option key={i.id} value={i.id}>{i.sku} — {i.name}</option>)}</select><div className="grid grid-cols-2 gap-2"><div><label className="label">Quantity</label><input className="input" type="number" min="0.000001" step="0.000001" required value={line.quantity} onChange={e=>updatePoLine(index,{quantity:Number(e.target.value)})}/></div><div><label className="label">Unit cost</label><input className="input" type="number" min="0" step="0.000001" required value={line.unitCost} onChange={e=>updatePoLine(index,{unitCost:Number(e.target.value)})}/></div></div></div>)}
          </div><button className="btn-primary w-full" disabled={busy||!eligibleVendors.length||!items.length}>Create draft PO</button><p className="text-xs text-slate-500">The purchase-order preparer cannot approve their own PO. Approval must be completed by another authorised user.</p>{!eligibleVendors.length&&<p className="text-xs text-amber-700">A vendor with current verified documents must be approved before purchase orders can be raised.</p>}</form>
      </div>

      {selectedPo&&<form onSubmit={receiveGoods} className="card space-y-3"><div className="flex flex-wrap justify-between gap-3"><div><h2 className="font-semibold">Goods receipt — {selectedPo.poNo}</h2><p className="text-xs text-slate-500">Only outstanding quantities can be received. Unit price must match the approved PO line. Configure the GRNI liability account in Inventory → Accounting setup before posting receipts.</p></div><button type="button" className="text-sm text-slate-500" onClick={()=>setSelectedPoId("")}>Close</button></div>
        <div className="grid grid-cols-1 md:grid-cols-3 gap-3"><div><label className="label">Receipt date</label><input className="input" type="date" required value={receiptDate} onChange={e=>setReceiptDate(e.target.value)}/></div><div><label className="label">Warehouse</label><select className="input" value={warehouseId} onChange={e=>setWarehouseId(e.target.value)}><option value="">Unassigned</option>{warehouses.filter(w=>w.isActive).map(w=><option key={w.id} value={w.id}>{w.code} — {w.name}</option>)}</select></div></div>
        <div className="overflow-x-auto"><table className="table-base"><thead><tr><th>Item</th><th>Ordered</th><th>Previously received</th><th>Outstanding</th><th>Unit cost</th><th>Receive now</th></tr></thead><tbody>{selectedPo.lines.map(line=>{const item=items.find(i=>i.id===line.inventoryItemId);const outstanding=Math.max(0,line.quantityOrdered-line.quantityReceived);return <tr key={line.id}><td>{item?.sku||line.inventoryItemId} — {item?.name||""}</td><td className="text-right">{fmt(line.quantityOrdered)}</td><td className="text-right">{fmt(line.quantityReceived)}</td><td className="text-right">{fmt(outstanding)}</td><td className="text-right">{fmt(line.unitCost)}</td><td><input className="input max-w-36" type="number" min="0" max={outstanding} step="0.000001" value={receiptQuantities[line.id]??0} onChange={e=>setReceiptQuantities(v=>({...v,[line.id]:Number(e.target.value)}))}/></td></tr>})}</tbody></table></div>
        <button className="btn-primary" disabled={busy||!selectedPo.lines.some(l=>Number(receiptQuantities[l.id]||0)>0)}>Post goods receipt</button>
      </form>}
    </div>}
  </AppShell>;
}