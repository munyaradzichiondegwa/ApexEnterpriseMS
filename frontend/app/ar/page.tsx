"use client";

import { useEffect, useState } from "react";
import AppShell from "@/components/AppShell";
import RelatedWorkflowLink from "@/components/RelatedWorkflowLink";
import { ReceivablesControlsWorkspace } from "@/components/ReceivablesControlsWorkspace";
import { api, extractErrorMessage } from "@/lib/api";
import { useAuth } from "@/lib/auth";

export default function ArPage() {
  const { user } = useAuth();
  const [customers, setCustomers] = useState<any[]>([]);
  const [invoices, setInvoices] = useState<any[]>([]);
  const [ageing, setAgeing] = useState<any[]>([]);
  const [receipts, setReceipts] = useState<any[]>([]);
  const [creditNotes, setCreditNotes] = useState<any[]>([]);
  const [selectedCreditNoteId, setSelectedCreditNoteId] = useState("");
  const [creditNoteLines, setCreditNoteLines] = useState<any[]>([]);
  const [accounts, setAccounts] = useState<any[]>([]);
  const [taxCodes, setTaxCodes] = useState<any[]>([]);
  const [tab, setTab] = useState<"customers" | "invoices" | "receipts" | "credit-notes" | "ageing" | "controls">("invoices");
  const [invoiceForm,setInvoiceForm]=useState({customerId:"",invoiceDate:new Date().toISOString().slice(0,10),currency:"",exchangeRate:1,vatControlAccountId:"",lines:[{description:"",quantity:1,unitPrice:0,glAccountId:"",taxCodeId:""}]});
  const [postAccounts,setPostAccounts]=useState({arControlAccountId:"",vatOutputAccountId:"",fiscaliseWithFdms:false});
  const [receiptForm,setReceiptForm]=useState({customerId:"",receiptDate:new Date().toISOString().slice(0,10),currency:"",allocations:{} as Record<string,number>,bankGlAccountId:"",arControlAccountId:"",reference:""});
  const [receiptComponents,setReceiptComponents]=useState<Record<string,any>>({});
  const [receiptComponentAmounts,setReceiptComponentAmounts]=useState<Record<string,Record<string,number>>>({});
  const [error, setError] = useState<string | null>(null);
  const [newCustomer, setNewCustomer] = useState({ code: "", name: "", email: "", currency: user?.functionalCurrency ?? "", creditLimit: 0, paymentTermsDays: 30 });

  function load() {
    api.get("/ar/customers").then((r) => setCustomers(r.data)).catch((e) => setError(extractErrorMessage(e)));
    api.get("/ar/invoices").then((r) => setInvoices(r.data)).catch(() => {});
    api.get("/ar/ageing").then((r) => setAgeing(r.data)).catch(() => {});
    api.get("/ar/receipts").then((r) => setReceipts(r.data)).catch(() => {});
    api.get("/ar/credit-notes").then((r) => setCreditNotes(r.data)).catch(() => {});
    api.get("/gl/accounts").then((r) => setAccounts(r.data.filter((x:any)=>x.isActive))).catch(() => {});
    api.get("/tax/codes").then((r) => setTaxCodes(r.data.filter((x:any)=>x.isActive))).catch(() => {});
  }
  useEffect(load, []);
  useEffect(() => {
    if (!newCustomer.currency && user?.functionalCurrency)
      setNewCustomer(current => ({ ...current, currency: user.functionalCurrency! }));
  }, [newCustomer.currency, user?.functionalCurrency]);

  async function createCustomer(e: React.FormEvent) {
    e.preventDefault();
    try {
      await api.post("/ar/customers", newCustomer);
      setNewCustomer({ code: "", name: "", email: "", currency: user?.functionalCurrency ?? "", creditLimit: 0, paymentTermsDays: 30 });
      load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function createInvoice(e:React.FormEvent) {
    e.preventDefault();
    try {
      await api.post("/ar/invoices",{
        customerId:invoiceForm.customerId,invoiceDate:invoiceForm.invoiceDate,currency:invoiceForm.currency,
        exchangeRate:invoiceForm.exchangeRate,vatControlAccountId:invoiceForm.vatControlAccountId,
        grantId:null,fundCentreId:null,
        lines:invoiceForm.lines.map(line=>({description:line.description,quantity:line.quantity,unitPrice:line.unitPrice,
          taxCodeId:line.taxCodeId||null,glAccountId:line.glAccountId}))
      });
      setError(null);setInvoiceForm({...invoiceForm,lines:[{description:"",quantity:1,unitPrice:0,glAccountId:"",taxCodeId:""}]});load();
    } catch(err){setError(extractErrorMessage(err));}
  }

  async function postInvoice(id:string) {
    if(!postAccounts.arControlAccountId||!postAccounts.vatOutputAccountId){setError("Select AR control and VAT output accounts before posting.");return;}
    try {
      const result=await api.post(`/ar/invoices/${id}/post`,postAccounts);
      if(result.data?.interCompany?.status==="Failed")setError("Invoice posted locally, but the inter-company mirror failed and was queued for exception follow-up.");
      else setError(null);
      load();
    } catch(err){setError(extractErrorMessage(err));}
  }

  async function reverseInvoice(invoice:any) {
    if (Number(invoice.outstanding) !== Number(invoice.total)) {
      setError("Only an unpaid AR invoice can be reversed. Resolve or unwind receipts first.");
      return;
    }
    const reason = window.prompt("Reason for reversing this unpaid customer invoice:");
    if (!reason?.trim()) return;
    try {
      await api.post(`/ar/invoices/${invoice.id}/reverse`, {
        reversalDate: new Date().toISOString(), reason: reason.trim()
      });
      setError(null);
      load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function approveCreditNote(id: string) {
    try {
      await api.post(`/ar/credit-notes/${id}/approve`);
      setError(null);
      load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function postCreditNote(id: string) {
    try {
      await api.post(`/ar/credit-notes/${id}/post`);
      setError(null);
      load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function viewCreditNoteLines(id: string) {
    if (selectedCreditNoteId === id) {
      setSelectedCreditNoteId("");
      setCreditNoteLines([]);
      return;
    }
    try {
      const response = await api.get(`/ar/credit-notes/${id}/lines`);
      setSelectedCreditNoteId(id);
      setCreditNoteLines(response.data);
      setError(null);
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function loadReceiptComponents(invoiceId:string) {
    if(receiptComponents[invoiceId]) return;
    try { const r=await api.get(`/ar/invoices/${invoiceId}/settlement-components`); setReceiptComponents(current=>({...current,[invoiceId]:r.data})); }
    catch(err){setError(extractErrorMessage(err));}
  }

  async function createReceipt(e:React.FormEvent) {
    e.preventDefault();
    const allocations=Object.fromEntries(Object.entries(receiptForm.allocations).filter(([,amount])=>Number(amount)>0));
    const amount=Object.values(allocations).reduce((sum,value)=>sum+Number(value),0);
    if(!receiptForm.customerId||Object.keys(allocations).length===0||amount<=0){setError("Select at least one open invoice and enter a positive allocation.");return;}
    const componentAllocations=Object.entries(receiptComponentAmounts).flatMap(([invoiceId,parts])=>Object.entries(parts).filter(([,value])=>Number(value)>0).map(([key,value])=>({invoiceId,invoiceLineId:key.startsWith("line:")?key.slice(5):null,taxComponentId:key.startsWith("tax:")?key.slice(4):null,amountApplied:Number(value)})));
    const requiresComponents=openReceiptInvoices.filter(i=>Number(allocations[i.id]||0)>0&&(Number(i.vatAmount||0)>0||(Number(allocations[i.id])<Number(i.outstanding)&&(i.lines||[]).length>1)));
    for(const invoice of requiresComponents){
      const parts=componentAllocations.filter(x=>x.invoiceId===invoice.id);
      if(!receiptComponents[invoice.id]||parts.reduce((sum,x)=>sum+x.amountApplied,0)!==Number(allocations[invoice.id])){
        setError(`Allocate the full ${Number(allocations[invoice.id]).toFixed(2)} receipt amount across invoice lines and VAT components for ${invoice.invoiceNo}.`);return;
      }
    }
    try {
      await api.post("/ar/receipts",{
        customerId:receiptForm.customerId,receiptDate:receiptForm.receiptDate,currency:receiptForm.currency,
        amount,method:"BankTransfer",reference:receiptForm.reference||null,
        bankGlAccountId:receiptForm.bankGlAccountId,arControlAccountId:receiptForm.arControlAccountId,
        allocations,componentAllocations:componentAllocations.length?componentAllocations:null
      });
      setError(null);setReceiptForm({...receiptForm,allocations:{},reference:""});setReceiptComponentAmounts({});load();
    } catch(err){setError(extractErrorMessage(err));}
  }

  const receiptAllocationTotal=Object.values(receiptForm.allocations).reduce((sum,value)=>sum+Number(value||0),0);
  const openReceiptInvoices=invoices.filter(i=>i.customerId===receiptForm.customerId&&i.outstanding>0&&i.status!=="Draft"&&i.status!=="Cancelled"&&i.currency===receiptForm.currency);

  return (
    <AppShell>
      <h1 className="text-2xl font-bold mb-1">Accounts Receivable</h1>
      <p className="text-slate-500 mb-6">Customers, sales invoices with VAT, receipts, and ageing analysis.</p>
      <RelatedWorkflowLink href="/automation" label="Revenue contract accounting" description="IFRS 15 contract setup, performance obligations, billing and revenue recognition support the Accounts Receivable lifecycle." />


      <div className="flex gap-2 mb-6">
        {(["invoices", "customers", "receipts", "credit-notes", "ageing", "controls"] as const).map((t) => (
          <button key={t} className={tab === t ? "btn-primary" : "btn-secondary"} onClick={() => setTab(t)}>{t[0].toUpperCase() + t.slice(1)}</button>
        ))}
      </div>
      {error && <div className="text-sm text-red-600 mb-4">{error}</div>}

      {tab === "invoices" && (
        <div className="space-y-5">
          <section className="card overflow-x-auto"><h2 className="font-semibold mb-3">Customer invoice register</h2><table className="table-base"><thead><tr><th>Invoice #</th><th>Customer</th><th>Date</th><th>Due</th><th>Total</th><th>Outstanding</th><th>Status</th><th>Action</th></tr></thead><tbody>{invoices.map(i=><tr key={i.id}><td className="font-mono">{i.invoiceNo}</td><td>{i.customer?.name}</td><td>{new Date(i.invoiceDate).toLocaleDateString()}</td><td>{new Date(i.dueDate).toLocaleDateString()}</td><td className="text-right">{Number(i.total).toFixed(2)} {i.currency}</td><td className="text-right">{Number(i.outstanding).toFixed(2)}</td><td>{i.status}</td><td className="space-x-1">{i.status==="Draft"&&<button className="btn-secondary text-xs" onClick={()=>postInvoice(i.id)}>Post to GL</button>}{i.status==="Posted"&&Number(i.outstanding)===Number(i.total)&&<button className="btn-secondary text-xs" onClick={()=>reverseInvoice(i)}>Reverse unpaid</button>}</td></tr>)}</tbody></table>{!invoices.length&&<p className="text-sm text-slate-500 py-3">No customer invoices recorded.</p>}</section>
          <div className="grid grid-cols-1 xl:grid-cols-3 gap-5">
            <form onSubmit={createInvoice} className="card space-y-3 xl:col-span-2">
              <h2 className="font-semibold">Create draft customer invoice</h2>
              <div className="grid grid-cols-1 md:grid-cols-2 gap-3">
                <div><label className="label">Customer</label><select className="input" required value={invoiceForm.customerId} onChange={e=>{const customer=customers.find(x=>x.id===e.target.value);setInvoiceForm({...invoiceForm,customerId:e.target.value,currency:customer?.currency||""})}}><option value="">Select customer</option>{customers.filter(x=>x.isActive).map(x=><option key={x.id} value={x.id}>{x.code} — {x.name}</option>)}</select></div>
                <div><label className="label">Invoice date</label><input className="input" type="date" required value={invoiceForm.invoiceDate} onChange={e=>setInvoiceForm({...invoiceForm,invoiceDate:e.target.value})}/></div>
                <div><label className="label">Currency</label><input className="input" value={invoiceForm.currency} onChange={e=>setInvoiceForm({...invoiceForm,currency:e.target.value.toUpperCase()})}/></div>
                <div><label className="label">Exchange rate to functional currency</label><input className="input" type="number" min="0.0000001" step="0.0000001" value={invoiceForm.exchangeRate} onChange={e=>setInvoiceForm({...invoiceForm,exchangeRate:Number(e.target.value)})}/></div>
                <div><label className="label">VAT output control account</label><select className="input" required value={invoiceForm.vatControlAccountId} onChange={e=>setInvoiceForm({...invoiceForm,vatControlAccountId:e.target.value})}><option value="">Select liability account</option>{accounts.filter(a=>a.type==="Liability").map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div>
                <div className="md:col-span-2 space-y-3"><div className="flex items-center justify-between"><h3 className="font-medium">Invoice lines</h3><button type="button" className="btn-secondary text-xs" onClick={()=>setInvoiceForm({...invoiceForm,lines:[...invoiceForm.lines,{description:"",quantity:1,unitPrice:0,glAccountId:"",taxCodeId:""}]})}>Add line</button></div>
                  {invoiceForm.lines.map((line,index)=><div key={index} className="rounded-lg border p-3 grid grid-cols-1 md:grid-cols-2 gap-2"><div className="md:col-span-2 flex items-center justify-between"><span className="text-sm font-medium">Line {index+1}</span>{invoiceForm.lines.length>1&&<button type="button" className="text-xs text-red-600" onClick={()=>setInvoiceForm({...invoiceForm,lines:invoiceForm.lines.filter((_,i)=>i!==index)})}>Remove</button>}</div>
                    <div><label className="label">Description</label><input className="input" required value={line.description} onChange={e=>setInvoiceForm({...invoiceForm,lines:invoiceForm.lines.map((x,i)=>i===index?{...x,description:e.target.value}:x)})}/></div>
                    <div><label className="label">Income GL account</label><select className="input" required value={line.glAccountId} onChange={e=>setInvoiceForm({...invoiceForm,lines:invoiceForm.lines.map((x,i)=>i===index?{...x,glAccountId:e.target.value}:x)})}><option value="">Select income account</option>{accounts.filter(a=>a.type==="Income").map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div>
                    <div><label className="label">Quantity</label><input className="input" type="number" min="0.000001" step="0.000001" value={line.quantity} onChange={e=>setInvoiceForm({...invoiceForm,lines:invoiceForm.lines.map((x,i)=>i===index?{...x,quantity:Number(e.target.value)}:x)})}/></div>
                    <div><label className="label">Unit price</label><input className="input" type="number" min="0" step="0.01" value={line.unitPrice} onChange={e=>setInvoiceForm({...invoiceForm,lines:invoiceForm.lines.map((x,i)=>i===index?{...x,unitPrice:Number(e.target.value)}:x)})}/></div>
                    <div><label className="label">VAT tax code (optional)</label><select className="input" value={line.taxCodeId} onChange={e=>setInvoiceForm({...invoiceForm,lines:invoiceForm.lines.map((x,i)=>i===index?{...x,taxCodeId:e.target.value}:x)})}><option value="">No tax code</option>{taxCodes.map(t=><option key={t.id} value={t.id}>{t.code} — {t.name}</option>)}</select></div>
                  </div>)}
                </div>
              </div>
              <button className="btn-primary" disabled={!customers.length||!accounts.length}>Save draft invoice</button>
            </form>
            <section className="card space-y-3"><h2 className="font-semibold">GL posting mappings</h2>
              {([["arControlAccountId","Accounts receivable control"],["vatOutputAccountId","VAT output control"]] as const).map(([key,label])=><div key={key}><label className="label">{label}</label><select className="input" value={postAccounts[key]} onChange={e=>setPostAccounts({...postAccounts,[key]:e.target.value})}><option value="">Select liability account</option>{accounts.filter(a=>a.type==="Liability").map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div>)}
              <label className="flex items-center gap-2 text-sm"><input type="checkbox" checked={postAccounts.fiscaliseWithFdms} onChange={e=>setPostAccounts({...postAccounts,fiscaliseWithFdms:e.target.checked})}/> Fiscalise with ZIMRA FDMS after posting</label>
              <p className="text-xs text-slate-500">Posting is permission-controlled. FDMS fiscalisation is optional and remains subject to configured ZIMRA credentials.</p>
            </section>
          </div>
        </div>
      )}

      {tab === "customers" && (
        <div className="grid grid-cols-1 lg:grid-cols-3 gap-6">
          <div className="lg:col-span-2 card overflow-x-auto">
            <table className="table-base">
              <thead><tr><th>Code</th><th>Name</th><th>Email</th><th>Credit Limit</th><th>Terms (days)</th></tr></thead>
              <tbody>
                {customers.map((c) => (
                  <tr key={c.id}><td>{c.code}</td><td>{c.name}</td><td>{c.email}</td><td className="text-right">{c.creditLimit}</td><td>{c.paymentTermsDays}</td></tr>
                ))}
              </tbody>
            </table>
          </div>
          <form onSubmit={createCustomer} className="card space-y-3 h-fit">
            <h2 className="font-semibold">New Customer</h2>
            <div><label className="label">Code</label><input className="input" required value={newCustomer.code} onChange={(e) => setNewCustomer({ ...newCustomer, code: e.target.value })} /></div>
            <div><label className="label">Name</label><input className="input" required value={newCustomer.name} onChange={(e) => setNewCustomer({ ...newCustomer, name: e.target.value })} /></div>
            <div><label className="label">Email</label><input className="input" type="email" value={newCustomer.email} onChange={(e) => setNewCustomer({ ...newCustomer, email: e.target.value })} /></div>
            <div><label className="label">Customer currency (ISO code)</label><input className="input" required maxLength={3} value={newCustomer.currency} onChange={e=>setNewCustomer({...newCustomer,currency:e.target.value.toUpperCase()})}/></div>
            <div><label className="label">Payment terms (days)</label><input className="input" type="number" min="0" value={newCustomer.paymentTermsDays} onChange={e=>setNewCustomer({...newCustomer,paymentTermsDays:Number(e.target.value)})}/></div>

            <div><label className="label">Credit Limit</label><input className="input" type="number" value={newCustomer.creditLimit} onChange={(e) => setNewCustomer({ ...newCustomer, creditLimit: Number(e.target.value) })} /></div>
            <button className="btn-primary w-full">Add Customer</button>
          </form>
        </div>
      )}

      {tab === "receipts" && (
        <div className="grid grid-cols-1 xl:grid-cols-3 gap-5">
          <section className="card overflow-x-auto xl:col-span-2"><h2 className="font-semibold mb-3">Customer receipt register</h2><table className="table-base"><thead><tr><th>Date</th><th>Customer</th><th>Reference</th><th>Amount</th><th>Currency</th></tr></thead><tbody>{receipts.map(r=><tr key={r.id}><td>{new Date(r.receiptDate).toLocaleDateString()}</td><td>{customers.find(c=>c.id===r.customerId)?.name||r.customerId}</td><td>{r.reference||"—"}</td><td className="text-right">{Number(r.amount).toFixed(2)}</td><td>{r.currency}</td></tr>)}</tbody></table></section>
          <form onSubmit={createReceipt} className="card space-y-3"><h2 className="font-semibold">Receive and allocate customer receipts</h2>
            <div><label className="label">Customer</label><select className="input" required value={receiptForm.customerId} onChange={e=>{const x=customers.find(c=>c.id===e.target.value);setReceiptForm({...receiptForm,customerId:e.target.value,currency:x?.currency||"",allocations:{}})}}><option value="">Select customer</option>{customers.filter(c=>c.isActive).map(c=><option key={c.id} value={c.id}>{c.name}</option>)}</select></div>
            <div><label className="label">Receipt date</label><input className="input" type="date" required value={receiptForm.receiptDate} onChange={e=>setReceiptForm({...receiptForm,receiptDate:e.target.value})}/></div>
            <div><label className="label">Currency</label><input className="input" maxLength={3} value={receiptForm.currency} onChange={e=>setReceiptForm({...receiptForm,currency:e.target.value.toUpperCase(),allocations:{}})}/></div>
            <div className="space-y-2"><h3 className="font-medium">Open invoices</h3>{openReceiptInvoices.length===0?<p className="text-sm text-slate-500">No receivable invoices in this customer and currency.</p>:openReceiptInvoices.map(i=><div key={i.id} className="rounded border p-2 space-y-1"><div className="flex justify-between gap-2 text-sm"><span>{i.invoiceNo} · outstanding {Number(i.outstanding).toFixed(2)} {i.currency}</span><span>{i.status}</span></div><input aria-label={`Receipt allocation for ${i.invoiceNo}`} className="input" type="number" min="0" max={i.outstanding} step="0.01" placeholder="Amount to allocate" value={receiptForm.allocations[i.id]??""} onChange={e=>{setReceiptForm({...receiptForm,allocations:{...receiptForm.allocations,[i.id]:Number(e.target.value)}});if(Number(e.target.value)>0&&(Number(i.vatAmount||0)>0||(Number(e.target.value)<Number(i.outstanding)&&(i.lines||[]).length>1)))loadReceiptComponents(i.id)}}/></div>)}</div>
            {openReceiptInvoices.filter(i=>Number(receiptForm.allocations[i.id]||0)>0&&(Number(i.vatAmount||0)>0||(Number(receiptForm.allocations[i.id])<Number(i.outstanding)&&(i.lines||[]).length>1))).map(i=>{const detail=receiptComponents[i.id];return <div key={i.id} className="rounded-lg border p-3 space-y-2"><h3 className="font-medium">Settlement components · {i.invoiceNo}</h3>{!detail?<button type="button" className="btn-secondary text-xs" onClick={()=>loadReceiptComponents(i.id)}>Load invoice components</button>:<>{detail.lines.map((line:any)=><div key={line.id} className="grid grid-cols-2 gap-2 items-center"><label className="text-sm">{line.description} · remaining {Number(line.remaining).toFixed(2)}</label><input className="input" type="number" min="0" max={line.remaining} step="0.01" aria-label={`Receipt allocation for ${i.invoiceNo} line ${line.description}`} value={receiptComponentAmounts[i.id]?.[`line:${line.id}`]??""} onChange={e=>setReceiptComponentAmounts({...receiptComponentAmounts,[i.id]:{...(receiptComponentAmounts[i.id]||{}),[`line:${line.id}`]:Number(e.target.value)}})}/></div>)}{detail.taxComponents.map((tax:any)=><div key={tax.id} className="grid grid-cols-2 gap-2 items-center"><label className="text-sm">VAT component · remaining {Number(tax.remaining).toFixed(2)}</label><input className="input" type="number" min="0" max={tax.remaining} step="0.01" aria-label={`VAT allocation for ${i.invoiceNo}`} value={receiptComponentAmounts[i.id]?.[`tax:${tax.id}`]??""} onChange={e=>setReceiptComponentAmounts({...receiptComponentAmounts,[i.id]:{...(receiptComponentAmounts[i.id]||{}),[`tax:${tax.id}`]:Number(e.target.value)}})}/></div>)}<p className="text-xs text-slate-600">Components allocated: {Object.values(receiptComponentAmounts[i.id]||{}).reduce((sum,v)=>sum+Number(v||0),0).toFixed(2)} / {Number(receiptForm.allocations[i.id]).toFixed(2)}</p></>}</div>})}
            <div className="rounded bg-slate-50 p-3 text-sm flex justify-between"><span>Receipt total</span><strong>{receiptAllocationTotal.toFixed(2)} {receiptForm.currency}</strong></div>
            <div><label className="label">Bank GL account</label><select className="input" required value={receiptForm.bankGlAccountId} onChange={e=>setReceiptForm({...receiptForm,bankGlAccountId:e.target.value})}><option value="">Select bank GL account</option>{accounts.filter(a=>a.type==="Asset").map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div>
            <div><label className="label">AR control account</label><select className="input" required value={receiptForm.arControlAccountId} onChange={e=>setReceiptForm({...receiptForm,arControlAccountId:e.target.value})}><option value="">Select AR control</option>{accounts.filter(a=>a.type==="Asset").map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div>
            <div><label className="label">Bank reference</label><input className="input" maxLength={160} value={receiptForm.reference} onChange={e=>setReceiptForm({...receiptForm,reference:e.target.value})}/></div>
            <button className="btn-primary w-full" disabled={!Object.values(receiptForm.allocations).some(v=>v>0)||!receiptForm.bankGlAccountId||!receiptForm.arControlAccountId}>Record bank receipt</button>
            <p className="text-xs text-slate-500">Select one or more invoices. The receipt amount equals the sum of allocations. The API enforces customer ownership, invoice status, outstanding balances and explicit VAT component allocation.</p>
          </form>
        </div>
      )}
      {tab === "credit-notes" && (
        <section className="card overflow-x-auto space-y-3">
          <h2 className="font-semibold">AR credit note register</h2>
          <p className="text-xs text-slate-500">Return-linked credit notes preserve the original invoice line, accepted return quantity, revenue account and VAT amount. Draft notes require independent approval before posting.</p>
          <table className="table-base">
            <thead><tr><th>Credit note</th><th>Customer</th><th>Invoice</th><th>Amount</th><th>Status</th><th>Workflow</th></tr></thead>
            <tbody>{creditNotes.map((note: any) => (
              <tr key={note.id}>
                <td className="font-mono">{note.creditNoteNo}</td>
                <td>{customers.find(x => x.id === note.customerId)?.name ?? note.customerId}</td>
                <td>{invoices.find(x => x.id === note.arInvoiceId)?.invoiceNo ?? note.arInvoiceId}</td>
                <td className="text-right">{Number(note.amount).toFixed(2)}</td>
                <td>{note.status}</td>
                <td className="space-x-2">
                  <button type="button" className="btn-secondary text-xs" onClick={() => viewCreditNoteLines(note.id)}>
                    {selectedCreditNoteId === note.id ? "Hide lines" : "View source lines"}
                  </button>
                  {note.status === "Draft" && <button type="button" className="btn-secondary text-xs" onClick={() => approveCreditNote(note.id)}>Approve</button>}
                  {note.status === "Approved" && <button type="button" className="btn-primary text-xs" onClick={() => postCreditNote(note.id)}>Post to GL</button>}
                </td>
              </tr>
            ))}</tbody>
          </table>
          {!creditNotes.length && <p className="text-sm text-slate-500 py-3">No AR credit notes have been created.</p>}
          {selectedCreditNoteId && (
            <div className="border rounded-lg p-3 space-y-2">
              <h3 className="font-medium text-sm">Credit note source and tax breakdown</h3>
              <table className="table-base">
                <thead><tr><th>Invoice line</th><th>Return line</th><th>Qty</th><th>Net</th><th>VAT</th><th>Total</th></tr></thead>
                <tbody>{creditNoteLines.map((line: any) => (
                  <tr key={line.id}>
                    <td className="font-mono">{line.arInvoiceLineId?.slice(0, 8)}</td>
                    <td className="font-mono">{line.customerReturnLineId?.slice(0, 8)}</td>
                    <td className="text-right">{Number(line.quantity).toFixed(6)}</td>
                    <td className="text-right">{Number(line.netAmount).toFixed(2)}</td>
                    <td className="text-right">{Number(line.vatAmount).toFixed(2)}</td>
                    <td className="text-right">{Number(line.totalAmount).toFixed(2)}</td>
                  </tr>
                ))}</tbody>
              </table>
            </div>
          )}
        </section>
      )}
      {tab === "ageing" && (
        <div className="card overflow-x-auto">
          <table className="table-base">
            <thead><tr><th>Customer</th><th>Current</th><th>30 Days</th><th>60 Days</th><th>90+ Days</th><th>Total</th></tr></thead>
            <tbody>
              {ageing.map((a) => (
                <tr key={a.customerId}>
                  <td>{a.customerName}</td>
                  <td className="text-right">{a.current.toFixed(2)}</td>
                  <td className="text-right">{a.days30.toFixed(2)}</td>
                  <td className="text-right">{a.days60.toFixed(2)}</td>
                  <td className="text-right text-red-600">{a.days90Plus.toFixed(2)}</td>
                  <td className="text-right font-semibold">{a.total.toFixed(2)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {tab === "controls" && <ReceivablesControlsWorkspace />}

    </AppShell>
  );
}
