"use client";

import { useEffect, useState } from "react";
import AppShell from "@/components/AppShell";
import { PayablesControlsWorkspace } from "@/components/PayablesControlsWorkspace";
import { api, extractErrorMessage } from "@/lib/api";
import { useAuth } from "@/lib/auth";

export default function ApPage() {
  const { can, user } = useAuth();
  const [suppliers, setSuppliers] = useState<any[]>([]);
  const [vendorCandidates, setVendorCandidates] = useState<any[]>([]);
  const [vendorLinkDrafts, setVendorLinkDrafts] = useState<Record<string, { vendorId: string; reason: string; evidenceReference: string }>>({});
  const [invoices, setInvoices] = useState<any[]>([]);
  const [payments, setPayments] = useState<any[]>([]);
  const [accounts, setAccounts] = useState<any[]>([]);
  const [taxCodes, setTaxCodes] = useState<any[]>([]);
  const [purchaseOrders, setPurchaseOrders] = useState<any[]>([]);
  const [inventoryItems, setInventoryItems] = useState<any[]>([]);
  const [tab, setTab] = useState<"invoices" | "suppliers" | "payments" | "controls">("invoices");
  const [invoiceForm,setInvoiceForm]=useState({supplierId:"",purchaseOrderId:"",invoiceDate:new Date().toISOString().slice(0,10),currency:"",exchangeRate:1,supplierInvoiceNo:"",lines:[{description:"",quantity:1,unitCost:0,glAccountId:"",taxCodeId:"",inventoryItemId:"",purchaseOrderLineId:""}]});
  const [postAccounts,setPostAccounts]=useState({apControlAccountId:"",vatInputAccountId:"",whtPayableAccountId:""});
  const [paymentForm,setPaymentForm]=useState({supplierId:"",paymentDate:new Date().toISOString().slice(0,10),currency:"",allocations:{} as Record<string,number>,bankGlAccountId:"",apControlAccountId:"",bankReference:""});
  const [paymentComponents,setPaymentComponents]=useState<Record<string,any>>({});
  const [paymentComponentAmounts,setPaymentComponentAmounts]=useState<Record<string,Record<string,number>>>({});
  const [error, setError] = useState<string | null>(null);
  const [newSupplier, setNewSupplier] = useState({ code: "", name: "", email: "", currency: user?.functionalCurrency ?? "", paymentTermsDays: 30, whtApplicable: false, whtRate: 0.10 });

  function load() {
    api.get("/ap/suppliers").then((r) => setSuppliers(r.data)).catch((e) => setError(extractErrorMessage(e)));
    api.get("/ap/suppliers/procurement-vendor-candidates").then((r) => setVendorCandidates(r.data || [])).catch(() => setVendorCandidates([]));
    api.get("/ap/invoices").then((r) => setInvoices(r.data)).catch((e) => setError(extractErrorMessage(e)));
    api.get("/ap/payments").then((r) => setPayments(r.data)).catch(() => {});
    api.get("/gl/accounts").then((r) => setAccounts(r.data.filter((x:any)=>x.isActive))).catch(() => {});
    api.get("/tax/codes").then((r) => setTaxCodes(r.data.filter((x:any)=>x.isActive))).catch(() => {});
    api.get("/supply-chain/purchase-orders").then((r) => setPurchaseOrders(r.data || [])).catch(() => {});
    api.get("/inventory/items").then((r) => setInventoryItems(r.data || [])).catch(() => {});
  }
  useEffect(load, []);
  useEffect(() => {
    if (!newSupplier.currency && user?.functionalCurrency)
      setNewSupplier(current => ({ ...current, currency: user.functionalCurrency! }));
  }, [newSupplier.currency, user?.functionalCurrency]);

  async function createSupplier(e: React.FormEvent) {
    e.preventDefault();
    try {
      await api.post("/ap/suppliers", newSupplier);
      setNewSupplier({ code: "", name: "", email: "", currency: user?.functionalCurrency ?? "", paymentTermsDays: 30, whtApplicable: false, whtRate: 0.10 });
      load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function linkSupplierVendor(supplierId: string) {
    const draft = vendorLinkDrafts[supplierId];
    if (!draft?.vendorId || draft.reason.trim().length < 20 || draft.evidenceReference.trim().length < 3) {
      setError("Select a procurement vendor and provide a reason of at least 20 characters plus an evidence reference.");
      return;
    }
    try {
      await api.post(`/ap/suppliers/${supplierId}/procurement-vendor-link`, {
        vendorId: draft.vendorId, reason: draft.reason.trim(), evidenceReference: draft.evidenceReference.trim(),
      });
      setError(null);
      load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function createInvoice(e:React.FormEvent) {
    e.preventDefault();
    try {
      if(invoiceForm.purchaseOrderId && invoiceForm.lines.some(line=>!line.purchaseOrderLineId)){
        setError("Attribute every purchase-order invoice line to its exact PO line before saving.");return;
      }
      if (invoiceForm.purchaseOrderId) {
        const selectedSupplier = suppliers.find(s => s.id === invoiceForm.supplierId);
        const selectedPo = purchaseOrders.find(po => po.id === invoiceForm.purchaseOrderId);
        if (!selectedSupplier?.procurementVendorId || selectedSupplier.procurementVendorId !== selectedPo?.vendorId) {
          setError("This AP supplier is not explicitly linked to the selected purchase-order vendor. Record the verified crosswalk in the Suppliers tab before capturing the PO invoice.");
          return;
        }
      }
      await api.post("/ap/invoices",{
        supplierId:invoiceForm.supplierId,invoiceDate:invoiceForm.invoiceDate,currency:invoiceForm.currency,
        exchangeRate:invoiceForm.exchangeRate,
        lines:invoiceForm.lines.map(line=>({description:line.description,quantity:line.quantity,unitCost:line.unitCost,
          taxCodeId:line.taxCodeId||null,glAccountId:line.glAccountId,inventoryItemId:line.inventoryItemId||null,
          purchaseOrderLineId:line.purchaseOrderLineId||null})),
        fundCentreId:null,grantId:null,commitmentId:null,
        supplierInvoiceNo:invoiceForm.supplierInvoiceNo||null,purchaseOrderId:invoiceForm.purchaseOrderId||null
      });
      setError(null);setInvoiceForm({...invoiceForm,supplierInvoiceNo:"",purchaseOrderId:"",lines:[{description:"",quantity:1,unitCost:0,glAccountId:"",taxCodeId:"",inventoryItemId:"",purchaseOrderLineId:""}]});
      load();
    } catch(err) {setError(extractErrorMessage(err));}
  }

  async function postInvoice(id:string) {
    if(Object.values(postAccounts).some(x=>!x)){setError("Select AP control, VAT input and WHT payable accounts before posting.");return;}
    try {await api.post(`/ap/invoices/${id}/post`,postAccounts);setError(null);load();}
    catch(err){setError(extractErrorMessage(err));}
  }

  async function reverseInvoice(id:string) {
    const reason = window.prompt("Reason for reversing this unpaid supplier invoice:");
    if (!reason?.trim()) return;
    try {
      await api.post(`/ap/invoices/${id}/reverse`, { reversalDate: new Date().toISOString(), reason: reason.trim() });
      setError(null); load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function reversePayment(id:string) {
    const reason = window.prompt("Reason for reversing this supplier payment:");
    if (!reason?.trim()) return;
    const bankReference = window.prompt("Bank statement reversal reference (optional):")?.trim() || null;
    try {
      await api.post(`/ap/payments/${id}/reverse`, {
        reversalDate: new Date().toISOString(), reason: reason.trim(), bankReference
      });
      setError(null);
      load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function loadPaymentComponents(invoiceId:string) {
    if(paymentComponents[invoiceId]) return;
    try { const r=await api.get(`/ap/invoices/${invoiceId}/settlement-components`); setPaymentComponents(current=>({...current,[invoiceId]:r.data})); }
    catch(err){setError(extractErrorMessage(err));}
  }

  async function createPayment(e:React.FormEvent) {
    e.preventDefault();
    const allocations=Object.fromEntries(Object.entries(paymentForm.allocations).filter(([,amount])=>Number(amount)>0));
    const amount=Object.values(allocations).reduce((sum,value)=>sum+Number(value),0);
    if(!paymentForm.supplierId||Object.keys(allocations).length===0||amount<=0){setError("Select at least one open invoice and enter a positive allocation.");return;}
    const componentAllocations=Object.entries(paymentComponentAmounts).flatMap(([invoiceId,parts])=>Object.entries(parts).filter(([,value])=>Number(value)>0).map(([key,value])=>({invoiceId,invoiceLineId:key.startsWith("line:")?key.slice(5):null,taxComponentId:key.startsWith("tax:")?key.slice(4):null,amountApplied:Number(value)})));
    const requiresComponents=openPaymentInvoices.filter(i=>Number(allocations[i.id]||0)>0&&(Number(i.vatAmount||0)>0||Number(i.whtAmount||0)>0||(Number(allocations[i.id])<Number(i.outstanding)&&(i.lines||[]).length>1)));
    for(const invoice of requiresComponents){
      const parts=componentAllocations.filter(x=>x.invoiceId===invoice.id);
      if(!paymentComponents[invoice.id]||parts.reduce((sum,x)=>sum+x.amountApplied,0)!==Number(allocations[invoice.id])){
        setError(`Allocate the full ${Number(allocations[invoice.id]).toFixed(2)} supplier-cash amount across invoice lines and VAT components for ${invoice.invoiceNo}. WHT is excluded from supplier cash.`);return;
      }
    }
    try {
      await api.post("/ap/payments",{
        supplierId:paymentForm.supplierId,paymentDate:paymentForm.paymentDate,currency:paymentForm.currency,
        amount,method:"BankTransfer",bankGlAccountId:paymentForm.bankGlAccountId,
        apControlAccountId:paymentForm.apControlAccountId,allocations,
        componentAllocations:componentAllocations.length?componentAllocations:null,
        bankReference:paymentForm.bankReference||null
      });
      setError(null);setPaymentForm({...paymentForm,allocations:{},bankReference:""});setPaymentComponentAmounts({});load();
    } catch(err){setError(extractErrorMessage(err));}
  }

  const paymentAllocationTotal=Object.values(paymentForm.allocations).reduce((sum,value)=>sum+Number(value||0),0);
  const openPaymentInvoices=invoices.filter(i=>i.supplierId===paymentForm.supplierId&&i.outstanding>0&&i.status!=="Draft"&&i.status!=="Cancelled"&&i.currency===paymentForm.currency);
  const selectedPurchaseOrder = purchaseOrders.find(x=>x.id===invoiceForm.purchaseOrderId);

  return (
    <AppShell>
      <h1 className="text-2xl font-bold mb-1">Accounts Payable</h1>
      <p className="text-slate-500 mb-6">Suppliers, purchase invoices with VAT input and WHT, and payments.</p>


      <div className="flex gap-2 mb-6">
        {(["invoices", "suppliers", "payments", "controls"] as const).map((t) => (
          <button key={t} className={tab === t ? "btn-primary" : "btn-secondary"} onClick={() => setTab(t)}>{t[0].toUpperCase() + t.slice(1)}</button>
        ))}
      </div>
      {error && <div className="text-sm text-red-600 mb-4">{error}</div>}

      {tab === "invoices" && (
        <div className="space-y-5">
          <section className="card overflow-x-auto">
            <h2 className="font-semibold mb-3">Supplier invoice register</h2>
            <table className="table-base"><thead><tr><th>Invoice #</th><th>Supplier</th><th>Date</th><th>Total</th><th>WHT</th><th>Outstanding</th><th>Status</th><th>Action</th></tr></thead>
              <tbody>{invoices.map(i=><tr key={i.id}><td className="font-mono">{i.invoiceNo}</td><td>{i.supplier?.name}</td><td>{new Date(i.invoiceDate).toLocaleDateString()}</td><td className="text-right">{Number(i.total).toFixed(2)} {i.currency}</td><td className="text-right">{Number(i.whtAmount).toFixed(2)}</td><td className="text-right">{Number(i.outstanding).toFixed(2)}</td><td>{i.status}</td><td className="flex gap-2">{i.status==="Draft"&&<button className="btn-secondary text-xs" onClick={()=>postInvoice(i.id)}>Post to GL</button>}{i.status==="Posted"&&<button className="btn-secondary text-xs" onClick={()=>reverseInvoice(i.id)}>Reverse unpaid invoice</button>}</td></tr>)}</tbody>
            </table>
            {!invoices.length&&<p className="text-sm text-slate-500 py-3">No supplier invoices recorded.</p>}
          </section>
          <div className="grid grid-cols-1 xl:grid-cols-3 gap-5">
            <form onSubmit={createInvoice} className="card space-y-3 xl:col-span-2">
              <h2 className="font-semibold">Create draft supplier invoice</h2>
              <div className="grid grid-cols-1 md:grid-cols-2 gap-3">
                <div><label className="label">Supplier</label><select className="input" required value={invoiceForm.supplierId} onChange={e=>{const s=suppliers.find(x=>x.id===e.target.value);setInvoiceForm({...invoiceForm,supplierId:e.target.value,currency:s?.currency||""})}}><option value="">Select supplier</option>{suppliers.filter(s=>s.isActive).map(s=><option key={s.id} value={s.id}>{s.code} — {s.name}</option>)}</select></div>
                <div><label className="label">Supplier invoice reference</label><input className="input" value={invoiceForm.supplierInvoiceNo} onChange={e=>setInvoiceForm({...invoiceForm,supplierInvoiceNo:e.target.value})}/></div>
                <div><label className="label">Purchase order (optional)</label><select className="input" value={invoiceForm.purchaseOrderId} onChange={e=>{const po=purchaseOrders.find(x=>x.id===e.target.value);setInvoiceForm({...invoiceForm,purchaseOrderId:e.target.value,currency:po?.currency||invoiceForm.currency,lines:invoiceForm.lines.map(line=>({...line,inventoryItemId:"",purchaseOrderLineId:""}))})}}><option value="">Direct / non-PO invoice</option>{purchaseOrders.filter(po=>po.status!=="Draft"&&po.status!=="Cancelled").map(po=><option key={po.id} value={po.id}>{po.poNo} — {po.currency} — {po.status}</option>)}</select></div>
                <div><label className="label">Invoice date</label><input className="input" type="date" required value={invoiceForm.invoiceDate} onChange={e=>setInvoiceForm({...invoiceForm,invoiceDate:e.target.value})}/></div>
                <div><label className="label">Currency</label><input className="input" value={invoiceForm.currency} onChange={e=>setInvoiceForm({...invoiceForm,currency:e.target.value.toUpperCase()})}/></div>
                <div><label className="label">Exchange rate to functional currency</label><input className="input" type="number" min="0.0000001" step="0.0000001" value={invoiceForm.exchangeRate} onChange={e=>setInvoiceForm({...invoiceForm,exchangeRate:Number(e.target.value)})}/></div>
                <div className="md:col-span-2 space-y-3"><div className="flex items-center justify-between"><h3 className="font-medium">Invoice lines</h3><button type="button" className="btn-secondary text-xs" onClick={()=>setInvoiceForm({...invoiceForm,lines:[...invoiceForm.lines,{description:"",quantity:1,unitCost:0,glAccountId:"",taxCodeId:"",inventoryItemId:"",purchaseOrderLineId:""}]})}>Add line</button></div>
                  {invoiceForm.lines.map((line,index)=><div key={index} className="rounded-lg border p-3 grid grid-cols-1 md:grid-cols-2 gap-2"><div className="md:col-span-2 flex items-center justify-between"><span className="text-sm font-medium">Line {index+1}</span>{invoiceForm.lines.length>1&&<button type="button" className="text-xs text-red-600" onClick={()=>setInvoiceForm({...invoiceForm,lines:invoiceForm.lines.filter((_,i)=>i!==index)})}>Remove</button>}</div>
                    <div><label className="label">Description</label><input className="input" required value={line.description} onChange={e=>setInvoiceForm({...invoiceForm,lines:invoiceForm.lines.map((x,i)=>i===index?{...x,description:e.target.value}:x)})}/></div>
                    {selectedPurchaseOrder&&<div className="md:col-span-2"><label className="label">Exact purchase-order line</label><select className="input" required value={line.purchaseOrderLineId} onChange={e=>{const poLine=(selectedPurchaseOrder.lines||[]).find((x:any)=>x.id===e.target.value);const item=inventoryItems.find((x:any)=>x.id===poLine?.inventoryItemId);setInvoiceForm({...invoiceForm,lines:invoiceForm.lines.map((x,i)=>i===index?{...x,purchaseOrderLineId:e.target.value,inventoryItemId:poLine?.inventoryItemId||"",description:x.description||(item?.sku||"Item")+" — "+(item?.name||"PO line"),quantity:Number(poLine?.quantityReceived||0),unitCost:Number(poLine?.unitCost||0)}:x)})}}><option value="">Select exact PO line</option>{(selectedPurchaseOrder.lines||[]).map((poLine:any)=><option key={poLine.id} value={poLine.id}>{inventoryItems.find((x:any)=>x.id===poLine.inventoryItemId)?.sku||poLine.inventoryItemId} · received {poLine.quantityReceived} · unit cost {poLine.unitCost}</option>)}</select></div>}
                    <div><label className="label">Expense GL account</label><select className="input" required value={line.glAccountId} onChange={e=>setInvoiceForm({...invoiceForm,lines:invoiceForm.lines.map((x,i)=>i===index?{...x,glAccountId:e.target.value}:x)})}><option value="">Select expense account</option>{accounts.filter(a=>a.type==="Expense").map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div>
                    <div><label className="label">Quantity</label><input className="input" type="number" min="0.000001" step="0.000001" value={line.quantity} onChange={e=>setInvoiceForm({...invoiceForm,lines:invoiceForm.lines.map((x,i)=>i===index?{...x,quantity:Number(e.target.value)}:x)})}/></div>
                    <div><label className="label">Unit cost</label><input className="input" type="number" min="0" step="0.01" value={line.unitCost} onChange={e=>setInvoiceForm({...invoiceForm,lines:invoiceForm.lines.map((x,i)=>i===index?{...x,unitCost:Number(e.target.value)}:x)})}/></div>
                    <div><label className="label">VAT input tax code (optional)</label><select className="input" value={line.taxCodeId} onChange={e=>setInvoiceForm({...invoiceForm,lines:invoiceForm.lines.map((x,i)=>i===index?{...x,taxCodeId:e.target.value}:x)})}><option value="">No tax code</option>{taxCodes.map(t=><option key={t.id} value={t.id}>{t.code} — {t.name}</option>)}</select></div>
                  </div>)}
                </div>
              </div>
              <button className="btn-primary" disabled={!suppliers.length||!accounts.length}>Save draft invoice</button>
            </form>
            <section className="card space-y-3">
              <h2 className="font-semibold">GL posting mappings</h2>
              {([["apControlAccountId","Accounts payable control","Liability"],["vatInputAccountId","VAT input control","Asset"],["whtPayableAccountId","WHT payable control","Liability"]] as const).map(([key,label,type])=><div key={key}><label className="label">{label}</label><select className="input" value={postAccounts[key]} onChange={e=>setPostAccounts({...postAccounts,[key]:e.target.value})}><option value="">Select account</option>{accounts.filter(a=>a.type===type).map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div>)}
              <p className="text-xs text-slate-500">Select valid company GL mappings before posting a draft invoice. WHT remains governed by supplier configuration and approved tax rules.</p>
            </section>
          </div>
        </div>
      )}

      {tab === "suppliers" && (
        <div className="grid grid-cols-1 lg:grid-cols-3 gap-6">
          <div className="lg:col-span-2 card overflow-x-auto">
            <h2 className="font-semibold mb-2">Supplier register and procurement identity</h2>
            <p className="text-xs text-slate-500 mb-3">AP Suppliers and procurement Vendors are separate legal-counterparty records. Link them only after checking the legal identity evidence. Links are company-scoped, one-to-one and immutable once recorded; names and codes are never auto-matched.</p>
            <table className="table-base">
              <thead><tr><th>Code</th><th>Name</th><th>Email</th><th>WHT Applicable</th><th>WHT Rate</th><th>Procurement vendor crosswalk</th></tr></thead>
              <tbody>
                {suppliers.map((s) => {
                  const draft = vendorLinkDrafts[s.id] || { vendorId: "", reason: "", evidenceReference: "" };
                  return <tr key={s.id}>
                    <td>{s.code}</td><td>{s.name}</td><td>{s.email}</td><td>{s.whtApplicable ? "Yes" : "No"}</td><td>{(s.whtRate * 100).toFixed(0)}%</td>
                    <td className="min-w-[360px]">
                      {s.procurementVendorId ? <div className="space-y-1 text-sm">
                        <div className="font-medium">{s.procurementVendor?.code || "Vendor"} — {s.procurementVendor?.name || s.procurementVendorId}</div>
                        <div className="text-xs text-slate-500">Linked {s.procurementVendorLinkedAtUtc ? new Date(s.procurementVendorLinkedAtUtc).toLocaleString() : "with legacy evidence"} · {s.procurementVendorLinkEvidenceReference || "Evidence reference unavailable"}</div>
                      </div> : <div className="space-y-2">
                        <select className="input" aria-label={`Procurement vendor for ${s.code}`} value={draft.vendorId} onChange={e=>setVendorLinkDrafts(current=>({...current,[s.id]:{...draft,vendorId:e.target.value}}))}>
                          <option value="">Select verified procurement vendor</option>
                          {vendorCandidates.map(v=><option key={v.id} value={v.id}>{v.code} — {v.name}{v.isBlacklisted ? " (blacklisted)" : v.isApproved ? " (approved)" : " (not approved)"}</option>)}
                        </select>
                        <input className="input" aria-label={`Crosswalk reason for ${s.code}`} placeholder="Reason (minimum 20 characters)" value={draft.reason} onChange={e=>setVendorLinkDrafts(current=>({...current,[s.id]:{...draft,reason:e.target.value}}))}/>
                        <input className="input" aria-label={`Crosswalk evidence reference for ${s.code}`} placeholder="Legal identity evidence reference" value={draft.evidenceReference} onChange={e=>setVendorLinkDrafts(current=>({...current,[s.id]:{...draft,evidenceReference:e.target.value}}))}/>
                        <button type="button" className="btn-secondary text-xs" disabled={!draft.vendorId || draft.reason.trim().length < 20 || draft.evidenceReference.trim().length < 3} onClick={()=>linkSupplierVendor(s.id)}>Record immutable crosswalk</button>
                      </div>}
                    </td>
                  </tr>;
                })}
              </tbody>
            </table>
          </div>
          <form onSubmit={createSupplier} className="card space-y-3 h-fit">
            <h2 className="font-semibold">New Supplier</h2>
            <div><label className="label">Code</label><input className="input" required value={newSupplier.code} onChange={(e) => setNewSupplier({ ...newSupplier, code: e.target.value })} /></div>
            <div><label className="label">Name</label><input className="input" required value={newSupplier.name} onChange={(e) => setNewSupplier({ ...newSupplier, name: e.target.value })} /></div>
            <div><label className="label">Email</label><input className="input" type="email" value={newSupplier.email} onChange={(e) => setNewSupplier({ ...newSupplier, email: e.target.value })} /></div>
            <div><label className="label">Supplier currency (ISO code)</label><input className="input" required maxLength={3} value={newSupplier.currency} onChange={e=>setNewSupplier({...newSupplier,currency:e.target.value.toUpperCase()})}/></div>
            <div><label className="label">Payment terms (days)</label><input className="input" type="number" min="0" value={newSupplier.paymentTermsDays} onChange={e=>setNewSupplier({...newSupplier,paymentTermsDays:Number(e.target.value)})}/></div>
            <div><label className="label">WHT rate (decimal, e.g. 0.10)</label><input className="input" type="number" min="0" max="1" step="0.001" value={newSupplier.whtRate} onChange={e=>setNewSupplier({...newSupplier,whtRate:Number(e.target.value)})}/></div>

            <div className="flex items-center gap-2">
              <input type="checkbox" checked={newSupplier.whtApplicable} onChange={(e) => setNewSupplier({ ...newSupplier, whtApplicable: e.target.checked })} />
              <label className="text-sm">WHT applicable (non-compliant supplier)</label>
            </div>
            <button className="btn-primary w-full">Add Supplier</button>
          </form>
        </div>
      )}
      {tab === "payments" && (
        <div className="grid grid-cols-1 xl:grid-cols-3 gap-5">
          <section className="card overflow-x-auto xl:col-span-2"><h2 className="font-semibold mb-3">Supplier payment register</h2><table className="table-base"><thead><tr><th>Date</th><th>Supplier</th><th>Payment</th><th>Reference</th><th className="text-right">Amount</th><th>Currency</th><th>Reversal</th></tr></thead><tbody>{payments.map(p=><tr key={p.id}><td>{new Date(p.paymentDate).toLocaleDateString()}</td><td>{suppliers.find(s=>s.id===p.supplierId)?.name||p.supplierId}</td><td>{p.paymentNo||p.id}</td><td>{p.bankReference||"—"}</td><td className="text-right">{Number(p.amount).toFixed(2)}</td><td>{p.currency}</td><td>{p.canReverse && can("gl.journals.reverse") ? <button type="button" className="btn-secondary text-xs" onClick={()=>void reversePayment(p.id)}>Reverse payment</button> : <span className="text-xs text-slate-500">{p.canReverse ? "Reversal permission required" : "Not reversible"}</span>}</td></tr>)}</tbody></table></section>
          <form onSubmit={createPayment} className="card space-y-3">
            <h2 className="font-semibold">Pay and allocate supplier invoices</h2>
            <div><label className="label">Supplier</label><select className="input" required value={paymentForm.supplierId} onChange={e=>{const s=suppliers.find(x=>x.id===e.target.value);setPaymentForm({...paymentForm,supplierId:e.target.value,currency:s?.currency||"",allocations:{}})}}><option value="">Select supplier</option>{suppliers.filter(s=>s.isActive).map(s=><option key={s.id} value={s.id}>{s.name}</option>)}</select></div>
            <div><label className="label">Payment date</label><input className="input" type="date" required value={paymentForm.paymentDate} onChange={e=>setPaymentForm({...paymentForm,paymentDate:e.target.value})}/></div>
            <div><label className="label">Currency</label><input className="input" maxLength={3} value={paymentForm.currency} onChange={e=>setPaymentForm({...paymentForm,currency:e.target.value.toUpperCase(),allocations:{}})}/></div>
            <div className="space-y-2"><h3 className="font-medium">Open invoices</h3>{openPaymentInvoices.length===0?<p className="text-sm text-slate-500">No payable invoices in this supplier and currency.</p>:openPaymentInvoices.map(i=><div key={i.id} className="rounded border p-2 space-y-1"><div className="flex justify-between gap-2 text-sm"><span>{i.invoiceNo} · outstanding {Number(i.outstanding).toFixed(2)} {i.currency}</span><span>{i.status}</span></div><input aria-label={`Allocation for ${i.invoiceNo}`} className="input" type="number" min="0" max={i.outstanding} step="0.01" placeholder="Amount to allocate" value={paymentForm.allocations[i.id]??""} onChange={e=>{setPaymentForm({...paymentForm,allocations:{...paymentForm.allocations,[i.id]:Number(e.target.value)}});if(Number(e.target.value)>0&&(Number(i.vatAmount||0)>0||Number(i.whtAmount||0)>0||(Number(e.target.value)<Number(i.outstanding)&&(i.lines||[]).length>1)))loadPaymentComponents(i.id)}}/></div>)}</div>
            {openPaymentInvoices.filter(i=>Number(paymentForm.allocations[i.id]||0)>0&&(Number(i.vatAmount||0)>0||Number(i.whtAmount||0)>0||(Number(paymentForm.allocations[i.id])<Number(i.outstanding)&&(i.lines||[]).length>1))).map(i=>{const detail=paymentComponents[i.id];return <div key={i.id} className="rounded-lg border p-3 space-y-2"><h3 className="font-medium">Settlement components · {i.invoiceNo}</h3><p className="text-xs text-slate-500">Invoice VAT {Number(i.vatAmount||0).toFixed(2)} · WHT withheld {Number(i.whtAmount||0).toFixed(2)}. WHT is not supplier cash and must be remitted separately.</p>{!detail?<button type="button" className="btn-secondary text-xs" onClick={()=>loadPaymentComponents(i.id)}>Load invoice components</button>:<>{detail.lines.map((line:any)=><div key={line.id} className="grid grid-cols-2 gap-2 items-center"><label className="text-sm">{line.description} · remaining {Number(line.remaining).toFixed(2)}</label><input className="input" type="number" min="0" max={line.remaining} step="0.01" aria-label={`Supplier cash allocation for ${i.invoiceNo} line ${line.description}`} value={paymentComponentAmounts[i.id]?.[`line:${line.id}`]??""} onChange={e=>setPaymentComponentAmounts({...paymentComponentAmounts,[i.id]:{...(paymentComponentAmounts[i.id]||{}),[`line:${line.id}`]:Number(e.target.value)}})}/></div>)}{detail.taxComponents.map((tax:any)=><div key={tax.id} className="grid grid-cols-2 gap-2 items-center"><label className="text-sm">VAT component · remaining {Number(tax.remaining).toFixed(2)}</label><input className="input" type="number" min="0" max={tax.remaining} step="0.01" aria-label={`VAT allocation for ${i.invoiceNo}`} value={paymentComponentAmounts[i.id]?.[`tax:${tax.id}`]??""} onChange={e=>setPaymentComponentAmounts({...paymentComponentAmounts,[i.id]:{...(paymentComponentAmounts[i.id]||{}),[`tax:${tax.id}`]:Number(e.target.value)}})}/></div>)}<p className="text-xs text-slate-600">Components allocated: {Object.values(paymentComponentAmounts[i.id]||{}).reduce((sum,v)=>sum+Number(v||0),0).toFixed(2)} / {Number(paymentForm.allocations[i.id]).toFixed(2)}</p></>}</div>})}
            <div className="rounded bg-slate-50 p-3 text-sm"><div className="flex justify-between"><span>Allocated payment total</span><strong>{paymentAllocationTotal.toFixed(2)} {paymentForm.currency}</strong></div></div>
            <div><label className="label">Bank GL account</label><select className="input" required value={paymentForm.bankGlAccountId} onChange={e=>setPaymentForm({...paymentForm,bankGlAccountId:e.target.value})}><option value="">Select bank account GL</option>{accounts.filter(a=>a.type==="Asset").map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div>
            <div><label className="label">AP control account</label><select className="input" required value={paymentForm.apControlAccountId} onChange={e=>setPaymentForm({...paymentForm,apControlAccountId:e.target.value})}><option value="">Select AP control</option>{accounts.filter(a=>a.type==="Liability").map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div>
            <div><label className="label">Bank reference</label><input className="input" maxLength={160} value={paymentForm.bankReference} onChange={e=>setPaymentForm({...paymentForm,bankReference:e.target.value})}/></div>
            <button className="btn-primary w-full" disabled={!Object.values(paymentForm.allocations).some(v=>v>0)||!paymentForm.bankGlAccountId||!paymentForm.apControlAccountId}>Record bank transfer</button>
            <p className="text-xs text-slate-500">Select one or more invoices. The payment amount equals the sum of allocations. Supplier holds, match discrepancies, payment limits, WHT and invoice controls remain enforced by the API. VAT/WHT-bearing invoices require explicit component allocation.</p>
          </form>
        </div>
      )}
      {tab === "controls" && <PayablesControlsWorkspace />}

    </AppShell>
  );
}
