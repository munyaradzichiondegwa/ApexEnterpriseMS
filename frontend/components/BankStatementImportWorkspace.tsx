"use client";

import { useEffect, useState } from "react";
import { api, extractErrorMessage } from "@/lib/api";

export function BankStatementImportWorkspace() {
  const [accounts,setAccounts]=useState<any[]>([]);
  const [batches,setBatches]=useState<any[]>([]);
  const [selectedId,setSelectedId]=useState("");
  const [detail,setDetail]=useState<any>(null);
  const [ledgerRows,setLedgerRows]=useState<any[]>([]);
  const [file,setFile]=useState<File|null>(null);
  const [error,setError]=useState<string|null>(null);
  const [notice,setNotice]=useState<string|null>(null);
  const [busy,setBusy]=useState(false);
  const [authReference,setAuthReference]=useState("");
  const [matchIds,setMatchIds]=useState<Record<string,string>>({});
  const [excludeReasons,setExcludeReasons]=useState<Record<string,string>>({});
  const [form,setForm]=useState({bankAccountId:"",sourceInstitution:"",sourceAccountReference:"",statementReference:"",periodStart:"",periodEnd:"",openingBalance:0,closingBalance:0,totalDebits:0,totalCredits:0,transactionCount:0});

  async function refresh() {
    try {
      const [a,b]=await Promise.all([api.get("/cashbank/accounts"),api.get("/bank-statements/imports")]);
      setAccounts(a.data); setBatches(b.data);
      if(selectedId) await loadBatch(selectedId);
    } catch(e) { setError(extractErrorMessage(e)); }
  }
  async function loadBatch(id:string) {
    try {
      const d=(await api.get(`/bank-statements/imports/${id}`)).data;
      setDetail(d);
      const account=(await api.get(`/cashbank/accounts/${d.batch.bankAccountId}/transactions`)).data;
      setLedgerRows(account);
    } catch(e) { setError(extractErrorMessage(e)); }
  }
  useEffect(()=>{ void refresh(); },[]);
  useEffect(()=>{
    const a=accounts.find(x=>x.id===form.bankAccountId);
    if(a) setForm(f=>({...f,sourceInstitution:a.bankName,sourceAccountReference:a.accountNo}));
  },[form.bankAccountId,accounts]);

  async function upload(e:React.FormEvent) {
    e.preventDefault(); if(!file) {setError("Select the original bank statement CSV.");return;}
    setBusy(true);setError(null);setNotice(null);
    try {
      const data=new FormData();
      data.append("BankAccountId",form.bankAccountId);
      data.append("SourceInstitution",form.sourceInstitution);
      data.append("SourceAccountReference",form.sourceAccountReference);
      data.append("StatementReference",form.statementReference);
      data.append("PeriodStart",new Date(form.periodStart+"T00:00:00Z").toISOString());
      const exclusiveEnd=new Date(form.periodEnd+"T00:00:00Z"); exclusiveEnd.setUTCDate(exclusiveEnd.getUTCDate()+1);
      data.append("PeriodEnd",exclusiveEnd.toISOString());
      data.append("OpeningBalance",String(form.openingBalance));
      data.append("ClosingBalance",String(form.closingBalance));
      data.append("TotalDebits",String(form.totalDebits));
      data.append("TotalCredits",String(form.totalCredits));
      data.append("TransactionCount",String(form.transactionCount));
      data.append("File",file);
      const result=(await api.post("/bank-statements/imports",data)).data;
      setSelectedId(result.id);setNotice("Statement uploaded and retained. It is not authenticated or reconciled yet.");
      setFile(null);await refresh();await loadBatch(result.id);
    } catch(e) {setError(extractErrorMessage(e));}
    finally {setBusy(false);}
  }
  async function action(url:string,body?:any,message?:string) {
    setBusy(true);setError(null);setNotice(null);
    try {await api.post(url,body);if(message)setNotice(message);await refresh();if(selectedId)await loadBatch(selectedId);}
    catch(e){setError(extractErrorMessage(e));}
    finally{setBusy(false);}
  }
  const batch=detail?.batch;
  const rows=detail?.transactions||[];
  const selectedAccount=accounts.find(x=>x.id===batch?.bankAccountId);
  const availableLedger=ledgerRows.filter(x=>x.journalEntryId&&!x.isReconciled&&!x.matchedStatementLineHash);
  return <section className="space-y-5">
    {error&&<div className="rounded-lg border border-red-200 bg-red-50 p-3 text-sm text-red-700">{error}</div>}
    {notice&&<div className="rounded-lg border border-green-200 bg-green-50 p-3 text-sm text-green-800">{notice}</div>}
    <div className="grid grid-cols-1 xl:grid-cols-3 gap-5">
      <form onSubmit={upload} className="card space-y-3 xl:col-span-1">
        <h2 className="font-semibold">Import original bank statement</h2>
        <p className="text-xs text-slate-500">CSV only, maximum 10 MB. Original bytes and SHA-256 are retained. Upload alone does not prove bank origin.</p>
        <div><label className="label">Registered bank account</label><select className="input" required value={form.bankAccountId} onChange={e=>setForm({...form,bankAccountId:e.target.value})}><option value="">Select account</option>{accounts.map(a=><option key={a.id} value={a.id}>{a.bankName} · {a.accountNo} · {a.currency}</option>)}</select></div>
        <div><label className="label">Statement reference</label><input className="input" required value={form.statementReference} onChange={e=>setForm({...form,statementReference:e.target.value})}/></div>
        <div className="grid grid-cols-2 gap-2"><div><label className="label">Period start (UTC)</label><input className="input" type="date" required value={form.periodStart} onChange={e=>setForm({...form,periodStart:e.target.value})}/></div><div><label className="label">Statement end date (inclusive)</label><input className="input" type="date" required value={form.periodEnd} onChange={e=>setForm({...form,periodEnd:e.target.value})}/></div></div>
        <div className="grid grid-cols-2 gap-2"><div><label className="label">Opening balance</label><input className="input" type="number" step="0.01" value={form.openingBalance} onChange={e=>setForm({...form,openingBalance:Number(e.target.value)})}/></div><div><label className="label">Closing balance</label><input className="input" type="number" step="0.01" value={form.closingBalance} onChange={e=>setForm({...form,closingBalance:Number(e.target.value)})}/></div></div>
        <div className="grid grid-cols-3 gap-2"><div><label className="label">Debits</label><input className="input" type="number" min="0" step="0.01" value={form.totalDebits} onChange={e=>setForm({...form,totalDebits:Number(e.target.value)})}/></div><div><label className="label">Credits</label><input className="input" type="number" min="0" step="0.01" value={form.totalCredits} onChange={e=>setForm({...form,totalCredits:Number(e.target.value)})}/></div><div><label className="label">Rows</label><input className="input" type="number" min="0" step="1" value={form.transactionCount} onChange={e=>setForm({...form,transactionCount:Number(e.target.value)})}/></div></div>
        <div><label className="label">Original CSV file</label><input className="input" type="file" accept=".csv,text/csv" required onChange={e=>setFile(e.target.files?.[0]||null)}/></div>
        <button className="btn-primary w-full" disabled={busy||!accounts.length||!form.bankAccountId||!file}>Upload and validate statement</button>
      </form>
      <section className="card space-y-3 xl:col-span-2">
        <h2 className="font-semibold">Statement import register</h2>
        <div className="overflow-x-auto"><table className="table-base"><thead><tr><th>Statement</th><th>Period</th><th>Rows</th><th>Status</th><th></th></tr></thead><tbody>{batches.map(b=><tr key={b.id}><td>{b.statementReference}<div className="text-xs text-slate-500">{b.sourceInstitution} · {b.sourceAccountReference}</div></td><td>{new Date(b.periodStart).toLocaleDateString()} – {new Date(b.periodEnd).toLocaleDateString()}</td><td>{b.transactionCount}</td><td>{b.status}</td><td><button className="btn-secondary text-xs" onClick={()=>{setSelectedId(b.id);void loadBatch(b.id)}}>Open</button></td></tr>)}</tbody></table></div>
        {!batches.length&&<p className="text-sm text-slate-500">No statement imports have been recorded.</p>}
      </section>
    </div>
    {batch&&<section className="card space-y-4">
      <div className="flex flex-wrap items-start justify-between gap-3"><div><h2 className="font-semibold">{batch.statementReference} — {batch.status}</h2><p className="text-xs text-slate-500">{selectedAccount?.name||selectedAccount?.bankName} · {batch.transactionCount} rows · SHA-256 {batch.sha256}</p><p className="text-xs text-slate-500">Opening {Number(batch.openingBalance).toFixed(2)} · Debits {Number(batch.totalDebits).toFixed(2)} · Credits {Number(batch.totalCredits).toFixed(2)} · Closing {Number(batch.closingBalance).toFixed(2)}</p></div>
        <div className="flex flex-wrap gap-2">
          {batch.status==="PendingAuthentication"&&!batch.authenticationWorkflowId&&<button className="btn-secondary" disabled={busy} onClick={()=>action(`/bank-statements/imports/${batch.id}/submit-authentication`,undefined,"Submitted for independent bank confirmation. An independent approver must approve the workflow.")}>Submit for independent confirmation</button>}
          {batch.status==="PendingAuthentication"&&batch.authenticationWorkflowId&&<div className="flex gap-2"><input className="input min-w-48" placeholder="Bank confirmation reference" value={authReference} onChange={e=>setAuthReference(e.target.value)}/><button className="btn-secondary" disabled={busy||!authReference.trim()} onClick={()=>action(`/bank-statements/imports/${batch.id}/authenticate`,{confirmationReference:authReference},"Bank confirmation recorded.")}>Authenticate</button></div>}
          {batch.status==="Authenticated"&&<button className="btn-primary" disabled={busy||rows.some((x:any)=>x.status!=="Matched")} onClick={()=>action(`/bank-statements/imports/${batch.id}/certify-completeness`,undefined,"Statement completeness certified.")}>Certify complete statement</button>}
        </div>
      </div>
      {batch.status==="PendingAuthentication"&&<p className="text-sm text-amber-700">This batch must be submitted for approval and authenticated by a different user. The uploader cannot authenticate it.</p>}
      <div className="overflow-x-auto"><table className="table-base"><thead><tr><th>Line</th><th>Date</th><th>Description / reference</th><th>Debit</th><th>Credit</th><th>Status</th><th>Match / exclusion</th></tr></thead><tbody>{rows.map((line:any)=><tr key={line.id}><td>{line.sourceLineNumber}</td><td>{new Date(line.transactionDate).toLocaleDateString()}</td><td>{line.description}<div className="text-xs text-slate-500">{line.reference||line.externalTransactionId}</div></td><td className="text-right">{Number(line.debit).toFixed(2)}</td><td className="text-right">{Number(line.credit).toFixed(2)}</td><td>{line.status}{line.exclusionReason&&<div className="text-xs text-amber-700">{line.exclusionReason}</div>}</td><td>{batch.status==="Authenticated"&&line.status!=="Matched"?<div className="min-w-64 space-y-2"><select className="input" value={matchIds[line.id]||""} onChange={e=>setMatchIds({...matchIds,[line.id]:e.target.value})}><option value="">Select posted ledger transaction</option>{availableLedger.filter(x=>String(x.transactionDate).slice(0,10)===String(line.transactionDate).slice(0,10)&&Number(x.debit)===Number(line.debit)&&Number(x.credit)===Number(line.credit)&&String(x.reference||"").trim()===String(line.reference||"").trim()).map(x=><option key={x.id} value={x.id}>{new Date(x.transactionDate).toLocaleDateString()} · {x.description} · {Number(x.debit||x.credit).toFixed(2)}</option>)}</select><button className="btn-secondary text-xs" disabled={busy||!matchIds[line.id]} onClick={()=>action(`/bank-statements/imports/${batch.id}/transactions/${line.id}/match`,{bankTransactionId:matchIds[line.id]},"Statement row matched to posted bank ledger transaction.")}>Match</button><input className="input" placeholder="Reason for exclusion" value={excludeReasons[line.id]||""} onChange={e=>setExcludeReasons({...excludeReasons,[line.id]:e.target.value})}/>{line.status==="Imported"&&<button className="btn-secondary text-xs" disabled={busy||!excludeReasons[line.id]?.trim()} onClick={()=>action(`/bank-statements/imports/${batch.id}/transactions/${line.id}/exclude`,{reason:excludeReasons[line.id]},"Row quarantined with independent exclusion evidence.")}>Quarantine row</button>}</div>:line.status==="Matched"?"Matched":line.status==="Excluded"?"Quarantined":"—"}</td></tr>)}</tbody></table></div>
      <p className="text-xs text-slate-500">Completeness certification requires every imported row to be matched one-to-one to a posted bank-ledger transaction, with period totals and live ledger population reconciled. Excluded rows remain quarantined and cannot be certified.</p>
    </section>}
  </section>;
}
