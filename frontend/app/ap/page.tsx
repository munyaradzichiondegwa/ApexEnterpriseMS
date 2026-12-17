"use client";

import { useEffect, useState } from "react";
import AppShell from "@/components/AppShell";
import { PayablesControlsWorkspace } from "@/components/PayablesControlsWorkspace";
import { api, extractErrorMessage } from "@/lib/api";

export default function ApPage() {
  const [suppliers, setSuppliers] = useState<any[]>([]);
  const [invoices, setInvoices] = useState<any[]>([]);
  const [payments, setPayments] = useState<any[]>([]);
  const [paymentRuns, setPaymentRuns] = useState<any[]>([]);
  const [accounts, setAccounts] = useState<any[]>([]);
  const [taxCodes, setTaxCodes] = useState<any[]>([]);
  const [tab, setTab] = useState<"invoices" | "suppliers" | "payments" | "payment-runs" | "controls">("invoices");
  const [invoiceForm,setInvoiceForm]=useState({supplierId:"",invoiceDate:new Date().toISOString().slice(0,10),currency:"USD",exchangeRate:1,supplierInvoiceNo:"",lines:[{description:"",quantity:1,unitCost:0,glAccountId:"",taxCodeId:""}]});
  const [postAccounts,setPostAccounts]=useState({apControlAccountId:"",vatInputAccountId:"",whtPayableAccountId:""});
  const [paymentForm,setPaymentForm]=useState({supplierId:"",paymentDate:new Date().toISOString().slice(0,10),currency:"USD",allocations:{} as Record<string,number>,bankGlAccountId:"",apControlAccountId:"",bankReference:""});
  const [runForm,setRunForm]=useState({paymentDate:new Date().toISOString().slice(0,10),currency:"USD",allocations:{} as Record<string,number>,bankGlAccountId:"",apControlAccountId:""});
  const [error, setError] = useState<string | null>(null);
  const [newSupplier, setNewSupplier] = useState({ code: "", name: "", email: "", currency: "USD", paymentTermsDays: 30, whtApplicable: false, whtRate: 0.10 });

  function load() {
    api.get("/ap/suppliers").then((r) => setSuppliers(r.data)).catch((e) => setError(extractErrorMessage(e)));
    api.get("/ap/invoices").then((r) => setInvoices(r.data)).catch((e) => setError(extractErrorMessage(e)));
    api.get("/ap/payments").then((r) => setPayments(r.data)).catch(() => {});
    api.get("/ap/controls/payment-runs").then((r) => setPaymentRuns(r.data)).catch((e) => setError(extractErrorMessage(e)));
    api.get("/gl/accounts").then((r) => setAccounts(r.data.filter((x:any)=>x.isActive))).catch(() => {});
    api.get("/tax/codes").then((r) => setTaxCodes(r.data.filter((x:any)=>x.isActive))).catch(() => {});
  }
  useEffect(load, []);

  async function createSupplier(e: React.FormEvent) {
    e.preventDefault();
    try {
      await api.post("/ap/suppliers", newSupplier);
      setNewSupplier({ code: "", name: "", email: "", currency: "USD", paymentTermsDays: 30, whtApplicable: false, whtRate: 0.10 });
      load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function createInvoice(e:React.FormEvent) {
    e.preventDefault();
    try {
      await api.post("/ap/invoices",{
        supplierId:invoiceForm.supplierId,invoiceDate:invoiceForm.invoiceDate,currency:invoiceForm.currency,
        exchangeRate:invoiceForm.exchangeRate,
        lines:invoiceForm.lines.map(line=>({description:line.description,quantity:line.quantity,unitCost:line.unitCost,
          taxCodeId:line.taxCodeId||null,glAccountId:line.glAccountId})),
        fundCentreId:null,grantId:null,commitmentId:null,
        supplierInvoiceNo:invoiceForm.supplierInvoiceNo||null,purchaseOrderId:null
      });
      setError(null);setInvoiceForm({...invoiceForm,supplierInvoiceNo:"",lines:[{description:"",quantity:1,unitCost:0,glAccountId:"",taxCodeId:""}]});
      load();
    } catch(err) {setError(extractErrorMessage(err));}
  }

  async function postInvoice(id:string) {
    if(Object.values(postAccounts).some(x=>!x)){setError("Select AP control, VAT input and WHT payable accounts before posting.");return;}
    try {await api.post(`/ap/invoices/${id}/post`,postAccounts);setError(null);load();}
    catch(err){setError(extractErrorMessage(err));}
  }

  async function createPayment(e:React.FormEvent) {
    e.preventDefault();
    const allocations=Object.fromEntries(Object.entries(paymentForm.allocations).filter(([,amount])=>Number(amount)>0));
    const amount=Object.values(allocations).reduce((sum,value)=>sum+Number(value),0);
    if(!paymentForm.supplierId||Object.keys(allocations).length===0||amount<=0){setError("Select at least one open invoice and enter a positive allocation.");return;}
    try {
      await api.post("/ap/payments",{
        supplierId:paymentForm.supplierId,paymentDate:paymentForm.paymentDate,currency:paymentForm.currency,
        amount,method:"BankTransfer",bankGlAccountId:paymentForm.bankGlAccountId,
        apControlAccountId:paymentForm.apControlAccountId,allocations,
        bankReference:paymentForm.bankReference||null
      });
      setError(null);setPaymentForm({...paymentForm,allocations:{},bankReference:""});load();
    } catch(err){setError(extractErrorMessage(err));}
  }

  async function createPaymentRun(e:React.FormEvent) {
    e.preventDefault();
    const items=Object.entries(runForm.allocations).filter(([,amount])=>Number(amount)>0).map(([invoiceId,amount])=>({invoiceId,amount:Number(amount)}));
    if(!items.length){setError("Select at least one payable invoice for the payment run.");return;}
    try {
      await api.post("/ap/controls/payment-runs",{paymentDate:runForm.paymentDate,currency:runForm.currency,bankGlAccountId:runForm.bankGlAccountId,apControlAccountId:runForm.apControlAccountId,items});
      setError(null);setRunForm({...runForm,allocations:{}});load();
    } catch(err){setError(extractErrorMessage(err));}
  }

  async function actOnPaymentRun(id:string,action:"authorise"|"release"|"cancel") {
    try { await api.post(`/ap/controls/payment-runs/${id}/${action}`); setError(null); load(); }
    catch(err){setError(extractErrorMessage(err));}
  }

  const paymentAllocationTotal=Object.values(paymentForm.allocations).reduce((sum,value)=>sum+Number(value||0),0);
  const runAllocationTotal=Object.values(runForm.allocations).reduce((sum,value)=>sum+Number(value||0),0);
  const openPaymentInvoices=invoices.filter(i=>i.supplierId===paymentForm.supplierId&&i.outstanding>0&&i.status!=="Draft"&&i.status!=="Cancelled"&&i.currency===paymentForm.currency);
  const openRunInvoices=invoices.filter(i=>i.outstanding>0&&i.status!=="Draft"&&i.status!=="Cancelled"&&i.currency===runForm.currency&&!paymentRuns.some(r=>["Draft","Authorised"].includes(r.status)&&(r.items||[]).some((item:any)=>item.apInvoiceId===i.id)));

  return (
    <AppShell>
      <h1 className="text-2xl font-bold mb-1">Accounts Payable</h1>
      <p className="text-slate-500 mb-6">Suppliers, purchase invoices with VAT input and WHT, and payments.</p>


      <div className="flex gap-2 mb-6">
        {(["invoices", "suppliers", "payments", "payment-runs", "controls"] as const).map((t) => (
          <button key={t} className={tab === t ? "btn-primary" : "btn-secondary"} onClick={() => setTab(t)}>{t[0].toUpperCase() + t.slice(1)}</button>
        ))}
      </div>
      {error && <div className="text-sm text-red-600 mb-4">{error}</div>}

      {tab === "invoices" && (
        <div className="space-y-5">
          <section className="card overflow-x-auto">
            <h2 className="font-semibold mb-3">Supplier invoice register</h2>
            <table className="table-base"><thead><tr><th>Invoice #</th><th>Supplier</th><th>Date</th><th>Total</th><th>WHT</th><th>Outstanding</th><th>Status</th><th>Action</th></tr></thead>
              <tbody>{invoices.map(i=><tr key={i.id}><td className="font-mono">{i.invoiceNo}</td><td>{i.supplier?.name}</td><td>{new Date(i.invoiceDate).toLocaleDateString()}</td><td className="text-right">{Number(i.total).toFixed(2)} {i.currency}</td><td className="text-right">{Number(i.whtAmount).toFixed(2)}</td><td className="text-right">{Number(i.outstanding).toFixed(2)}</td><td>{i.status}</td><td>{i.status==="Draft"&&<button className="btn-secondary text-xs" onClick={()=>postInvoice(i.id)}>Post to GL</button>}</td></tr>)}</tbody>
            </table>
            {!invoices.length&&<p className="text-sm text-slate-500 py-3">No supplier invoices recorded.</p>}
          </section>
          <div className="grid grid-cols-1 xl:grid-cols-3 gap-5">
            <form onSubmit={createInvoice} className="card space-y-3 xl:col-span-2">
              <h2 className="font-semibold">Create draft supplier invoice</h2>
              <div className="grid grid-cols-1 md:grid-cols-2 gap-3">
                <div><label className="label">Supplier</label><select className="input" required value={invoiceForm.supplierId} onChange={e=>{const s=suppliers.find(x=>x.id===e.target.value);setInvoiceForm({...invoiceForm,supplierId:e.target.value,currency:s?.currency||"USD"})}}><option value="">Select supplier</option>{suppliers.filter(s=>s.isActive).map(s=><option key={s.id} value={s.id}>{s.code} — {s.name}</option>)}</select></div>
                <div><label className="label">Supplier invoice reference</label><input className="input" value={invoiceForm.supplierInvoiceNo} onChange={e=>setInvoiceForm({...invoiceForm,supplierInvoiceNo:e.target.value})}/></div>
                <div><label className="label">Invoice date</label><input className="input" type="date" required value={invoiceForm.invoiceDate} onChange={e=>setInvoiceForm({...invoiceForm,invoiceDate:e.target.value})}/></div>
                <div><label className="label">Currency</label><input className="input" value={invoiceForm.currency} onChange={e=>setInvoiceForm({...invoiceForm,currency:e.target.value.toUpperCase()})}/></div>
                <div><label className="label">Exchange rate to functional currency</label><input className="input" type="number" min="0.0000001" step="0.0000001" value={invoiceForm.exchangeRate} onChange={e=>setInvoiceForm({...invoiceForm,exchangeRate:Number(e.target.value)})}/></div>
                <div className="md:col-span-2 space-y-3"><div className="flex items-center justify-between"><h3 className="font-medium">Invoice lines</h3><button type="button" className="btn-secondary text-xs" onClick={()=>setInvoiceForm({...invoiceForm,lines:[...invoiceForm.lines,{description:"",quantity:1,unitCost:0,glAccountId:"",taxCodeId:""}]})}>Add line</button></div>
                  {invoiceForm.lines.map((line,index)=><div key={index} className="rounded-lg border p-3 grid grid-cols-1 md:grid-cols-2 gap-2"><div className="md:col-span-2 flex items-center justify-between"><span className="text-sm font-medium">Line {index+1}</span>{invoiceForm.lines.length>1&&<button type="button" className="text-xs text-red-600" onClick={()=>setInvoiceForm({...invoiceForm,lines:invoiceForm.lines.filter((_,i)=>i!==index)})}>Remove</button>}</div>
                    <div><label className="label">Description</label><input className="input" required value={line.description} onChange={e=>setInvoiceForm({...invoiceForm,lines:invoiceForm.lines.map((x,i)=>i===index?{...x,description:e.target.value}:x)})}/></div>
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
            <table className="table-base">
              <thead><tr><th>Code</th><th>Name</th><th>Email</th><th>WHT Applicable</th><th>WHT Rate</th></tr></thead>
              <tbody>
                {suppliers.map((s) => (
                  <tr key={s.id}><td>{s.code}</td><td>{s.name}</td><td>{s.email}</td><td>{s.whtApplicable ? "Yes" : "No"}</td><td>{(s.whtRate * 100).toFixed(0)}%</td></tr>
                ))}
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
          <section className="card overflow-x-auto xl:col-span-2"><h2 className="font-semibold mb-3">Supplier payment register</h2><table className="table-base"><thead><tr><th>Date</th><th>Supplier</th><th>Reference</th><th>Amount</th><th>Currency</th></tr></thead><tbody>{payments.map(p=><tr key={p.id}><td>{new Date(p.paymentDate).toLocaleDateString()}</td><td>{suppliers.find(s=>s.id===p.supplierId)?.name||p.supplierId}</td><td>{p.bankReference||"—"}</td><td className="text-right">{Number(p.amount).toFixed(2)}</td><td>{p.currency}</td></tr>)}</tbody></table></section>
          <form onSubmit={createPayment} className="card space-y-3">
            <h2 className="font-semibold">Pay and allocate supplier invoices</h2>
            <div><label className="label">Supplier</label><select className="input" required value={paymentForm.supplierId} onChange={e=>{const s=suppliers.find(x=>x.id===e.target.value);setPaymentForm({...paymentForm,supplierId:e.target.value,currency:s?.currency||"USD",allocations:{}})}}><option value="">Select supplier</option>{suppliers.filter(s=>s.isActive).map(s=><option key={s.id} value={s.id}>{s.name}</option>)}</select></div>
            <div><label className="label">Payment date</label><input className="input" type="date" required value={paymentForm.paymentDate} onChange={e=>setPaymentForm({...paymentForm,paymentDate:e.target.value})}/></div>
            <div><label className="label">Currency</label><input className="input" maxLength={3} value={paymentForm.currency} onChange={e=>setPaymentForm({...paymentForm,currency:e.target.value.toUpperCase(),allocations:{}})}/></div>
            <div className="space-y-2"><h3 className="font-medium">Open invoices</h3>{openPaymentInvoices.length===0?<p className="text-sm text-slate-500">No payable invoices in this supplier and currency.</p>:openPaymentInvoices.map(i=><div key={i.id} className="rounded border p-2 space-y-1"><div className="flex justify-between gap-2 text-sm"><span>{i.invoiceNo} · outstanding {Number(i.outstanding).toFixed(2)} {i.currency}</span><span>{i.status}</span></div><input aria-label={`Allocation for ${i.invoiceNo}`} className="input" type="number" min="0" max={i.outstanding} step="0.01" placeholder="Amount to allocate" value={paymentForm.allocations[i.id]??""} onChange={e=>setPaymentForm({...paymentForm,allocations:{...paymentForm.allocations,[i.id]:Number(e.target.value)}})}/></div>)}</div>
            <div className="rounded bg-slate-50 p-3 text-sm"><div className="flex justify-between"><span>Allocated payment total</span><strong>{paymentAllocationTotal.toFixed(2)} {paymentForm.currency}</strong></div></div>
            <div><label className="label">Bank GL account</label><select className="input" required value={paymentForm.bankGlAccountId} onChange={e=>setPaymentForm({...paymentForm,bankGlAccountId:e.target.value})}><option value="">Select bank account GL</option>{accounts.filter(a=>a.type==="Asset").map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div>
            <div><label className="label">AP control account</label><select className="input" required value={paymentForm.apControlAccountId} onChange={e=>setPaymentForm({...paymentForm,apControlAccountId:e.target.value})}><option value="">Select AP control</option>{accounts.filter(a=>a.type==="Liability").map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div>
            <div><label className="label">Bank reference</label><input className="input" maxLength={160} value={paymentForm.bankReference} onChange={e=>setPaymentForm({...paymentForm,bankReference:e.target.value})}/></div>
            <button className="btn-primary w-full" disabled={!Object.values(paymentForm.allocations).some(v=>v>0)||!paymentForm.bankGlAccountId||!paymentForm.apControlAccountId}>Record bank transfer</button>
            <p className="text-xs text-slate-500">Select one or more invoices. The payment amount equals the sum of allocations. Supplier holds, match discrepancies, payment limits, WHT and invoice controls remain enforced by the API. VAT/WHT-bearing invoices require explicit component allocation.</p>
          </form>
        </div>
      )}
      {tab === "payment-runs" && (
        <div className="space-y-5">
          <section className="card overflow-x-auto"><h2 className="font-semibold mb-3">Payment-run register</h2><table className="table-base"><thead><tr><th>Run</th><th>Date</th><th>Currency</th><th>Invoices</th><th>Total</th><th>Status</th><th>Actions</th></tr></thead><tbody>{paymentRuns.map(r=><tr key={r.id}><td className="font-mono">{r.runNo}</td><td>{new Date(r.paymentDate).toLocaleDateString()}</td><td>{r.currency}</td><td>{(r.items||[]).length}</td><td className="text-right">{Number(r.totalAmount).toFixed(2)}</td><td>{r.status}</td><td className="space-x-1">{r.status==="Draft"&&<><button className="btn-secondary text-xs" onClick={()=>actOnPaymentRun(r.id,"authorise")}>Authorise</button><button className="btn-secondary text-xs" onClick={()=>actOnPaymentRun(r.id,"cancel")}>Cancel</button></>}{r.status==="Authorised"&&<><button className="btn-primary text-xs" onClick={()=>actOnPaymentRun(r.id,"release")}>Release</button><button className="btn-secondary text-xs" onClick={()=>actOnPaymentRun(r.id,"cancel")}>Cancel</button></>}</td></tr>)}</tbody></table>{!paymentRuns.length&&<p className="text-sm text-slate-500 py-3">No payment runs recorded.</p>}</section>
          <form onSubmit={createPaymentRun} className="card space-y-3">
            <h2 className="font-semibold">Prepare payment run</h2>
            <div className="grid grid-cols-1 md:grid-cols-2 gap-3"><div><label className="label">Payment date</label><input className="input" type="date" required value={runForm.paymentDate} onChange={e=>setRunForm({...runForm,paymentDate:e.target.value})}/></div><div><label className="label">Currency</label><input className="input" required maxLength={3} value={runForm.currency} onChange={e=>setRunForm({...runForm,currency:e.target.value.toUpperCase(),allocations:{}})}/></div></div>
            <div className="space-y-2"><h3 className="font-medium">Eligible open invoices</h3>{openRunInvoices.length===0?<p className="text-sm text-slate-500">No eligible invoices in this currency, or all are already in an open payment run.</p>:openRunInvoices.map(i=><div key={i.id} className="rounded border p-2 space-y-1"><div className="flex justify-between gap-2 text-sm"><span>{i.invoiceNo} · {suppliers.find(s=>s.id===i.supplierId)?.name||"Supplier"} · {Number(i.outstanding).toFixed(2)} {i.currency}</span><span>{i.status}</span></div><input aria-label={`Payment-run allocation for ${i.invoiceNo}`} className="input" type="number" min="0" max={i.outstanding} step="0.01" placeholder="Amount to include" value={runForm.allocations[i.id]??""} onChange={e=>setRunForm({...runForm,allocations:{...runForm.allocations,[i.id]:Number(e.target.value)}})}/></div>)}</div>
            <div className="rounded bg-slate-50 p-3 text-sm flex justify-between"><span>Payment-run total</span><strong>{runAllocationTotal.toFixed(2)} {runForm.currency}</strong></div>
            <div><label className="label">Bank GL account</label><select className="input" required value={runForm.bankGlAccountId} onChange={e=>setRunForm({...runForm,bankGlAccountId:e.target.value})}><option value="">Select bank account GL</option>{accounts.filter(a=>a.type==="Asset").map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div>
            <div><label className="label">AP control account</label><select className="input" required value={runForm.apControlAccountId} onChange={e=>setRunForm({...runForm,apControlAccountId:e.target.value})}><option value="">Select AP control</option>{accounts.filter(a=>a.type==="Liability").map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div>
            <button className="btn-primary" disabled={!Object.values(runForm.allocations).some(v=>v>0)||!runForm.bankGlAccountId||!runForm.apControlAccountId}>Save draft payment run</button>
            <p className="text-xs text-slate-500">Each supplier is validated separately. Authorisation requires the configured approval authority and a different user from the preparer. Release rechecks holds, matching, invoice balances and procurement milestones inside a transaction.</p>
          </form>
        </div>
      )}
      {tab === "controls" && <PayablesControlsWorkspace />}

    </AppShell>
  );
}
