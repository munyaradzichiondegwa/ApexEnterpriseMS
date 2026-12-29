"use client";

import { useEffect, useState } from "react";
import AppShell from "@/components/AppShell";
import { CashBankReconciliationWorkspace } from "@/components/CashBankReconciliationWorkspace";
import { BankStatementImportWorkspace } from "@/components/BankStatementImportWorkspace";
import { api, extractErrorMessage } from "@/lib/api";
import { useAuth } from "@/lib/auth";

export default function CashBankPage() {
  const { can } = useAuth();
  const [tab, setTab] = useState<"accounts" | "reconciliation" | "statements">("accounts");
  const [accounts, setAccounts] = useState<any[]>([]);
  const [glAccounts, setGlAccounts] = useState<any[]>([]);
  const [selected, setSelected] = useState<string | null>(null);
  const [transactions, setTransactions] = useState<any[]>([]);
  const [eligibleJournals, setEligibleJournals] = useState<any[]>([]);
  const [registerForm, setRegisterForm] = useState({ journalEntryId: "", bankReference: "" });
  const [error, setError] = useState<string | null>(null);
  const [newAccount, setNewAccount] = useState({ name: "", accountNo: "", bankName: "", currency: "USD", glAccountId: "" });

  function load() {
    api.get("/cashbank/accounts").then((r) => setAccounts(r.data)).catch((e) => setError(extractErrorMessage(e)));
    if (can("cashbank.write")) {
      api.get("/cashbank/eligible-gl-accounts").then((r) => setGlAccounts(r.data || [])).catch((e) => setError(extractErrorMessage(e)));
    }
  }
  useEffect(() => { load(); }, [can]);

  useEffect(() => {
    if (!selected) {
      setTransactions([]);
      setEligibleJournals([]);
      return;
    }
    setTransactions([]);
    setEligibleJournals([]);
    setRegisterForm({ journalEntryId: "", bankReference: "" });
    api.get(`/cashbank/accounts/${selected}/transactions`).then((r) => setTransactions(r.data)).catch(() => {});
    if (can("cashbank.write")) {
      api.get(`/cashbank/accounts/${selected}/eligible-journals`)
        .then((r) => setEligibleJournals(r.data || []))
        .catch((e) => setError(extractErrorMessage(e)));
    } else setEligibleJournals([]);
  }, [selected, can]);

  async function createAccount(e: React.FormEvent) {
    e.preventDefault();
    try {
      await api.post("/cashbank/accounts", newAccount);
      setNewAccount({ name: "", accountNo: "", bankName: "", currency: "USD", glAccountId: "" });
      load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function registerManualBankMovement(e: React.FormEvent) {
    e.preventDefault();
    if (!selected) return;
    try {
      await api.post(`/cashbank/accounts/${selected}/transactions`, registerForm);
      setRegisterForm({ journalEntryId: "", bankReference: "" });
      const [transactionResult, journalResult] = await Promise.all([
        api.get(`/cashbank/accounts/${selected}/transactions`),
        api.get(`/cashbank/accounts/${selected}/eligible-journals`),
      ]);
      setTransactions(transactionResult.data);
      setEligibleJournals(journalResult.data || []);
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  return (
    <AppShell>
      <h1 className="text-2xl font-bold mb-1">Cash & Bank</h1>
      <p className="text-slate-500 mb-6">Bank accounts, statement import, and reconciliation matching.</p>
      <div className="flex flex-wrap gap-2 mb-6">
        <button className={tab === "accounts" ? "btn-primary" : "btn-secondary"} onClick={() => setTab("accounts")}>Bank Accounts &amp; Transactions</button>
        <button className={tab === "reconciliation" ? "btn-primary" : "btn-secondary"} onClick={() => setTab("reconciliation")}>Reconciliation &amp; Cash Controls</button>
        <button className={tab === "statements" ? "btn-primary" : "btn-secondary"} onClick={() => setTab("statements")}>Bank Statement Evidence</button>
      </div>
      {tab === "reconciliation" && <CashBankReconciliationWorkspace />}
      {tab === "statements" && <BankStatementImportWorkspace />}
      {tab === "accounts" && (
      <>
      {error && <div className="text-sm text-red-600 mb-4">{error}</div>}

      <div className="grid grid-cols-1 lg:grid-cols-3 gap-6">
        <div className="lg:col-span-2 space-y-6">
          <div className="card overflow-x-auto">
            <table className="table-base">
              <thead><tr><th>Name</th><th>Bank</th><th>Account No</th><th>Currency</th><th>Balance</th></tr></thead>
              <tbody>
                {accounts.map((a) => (
                  <tr key={a.id} className="cursor-pointer hover:bg-slate-50" onClick={() => setSelected(a.id)}>
                    <td>{a.name}</td><td>{a.bankName}</td><td>{a.accountNo}</td><td>{a.currency}</td>
                    <td className="text-right">{Number(a.currentBalance).toFixed(2)}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          {selected && (
            <div className="card overflow-x-auto">
              <h2 className="font-semibold mb-3">Transactions</h2>
              <table className="table-base">
                <thead><tr><th>Date</th><th>Description</th><th>Reference</th><th>Debit</th><th>Credit</th><th>Reconciled</th></tr></thead>
                <tbody>
                  {transactions.map((t) => (
                    <tr key={t.id}>
                      <td>{new Date(t.transactionDate).toLocaleDateString()}</td><td>{t.description}</td><td>{t.reference || "—"}</td>
                      <td className="text-right">{Number(t.debit).toFixed(2)}</td><td className="text-right">{Number(t.credit).toFixed(2)}</td>
                      <td>{t.isReconciled ? "✓" : "—"}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
          {selected && can("cashbank.write") && (
            <form onSubmit={registerManualBankMovement} className="card space-y-3">
              <h2 className="font-semibold">Register posted manual bank journal</h2>
              <p className="text-xs text-slate-500">Creates an unreconciled cashbook movement from an existing posted GL journal. It does not post another journal or bypass bank-statement authentication.</p>
              <div>
                <label className="label">Posted journal</label>
                <select className="input" aria-label="Posted journal" required value={registerForm.journalEntryId}
                  onChange={(e) => setRegisterForm({ ...registerForm, journalEntryId: e.target.value })}>
                  <option value="">Select a posted bank journal</option>
                  {eligibleJournals.map((j:any) => <option key={j.journalEntryId} value={j.journalEntryId}>
                    {new Date(j.entryDate).toLocaleDateString()} · {j.reference || j.entryNo} · Outflow {Number(j.bankDebit).toFixed(2)} / Inflow {Number(j.bankCredit).toFixed(2)} {j.currency}
                  </option>)}
                </select>
                {eligibleJournals.length===0 && <p className="text-xs text-slate-500 mt-1">No unregistered posted manual bank journals are available for this account.</p>}
              </div>
              <div>
                <label className="label">Exact bank-statement reference</label>
                <input className="input" required maxLength={200} value={registerForm.bankReference}
                  onChange={(e) => setRegisterForm({ ...registerForm, bankReference: e.target.value })}
                  placeholder="Reference shown on the bank statement" />
              </div>
              <button className="btn-secondary w-full" disabled={!registerForm.journalEntryId || !registerForm.bankReference.trim()}>
                Register cashbook movement
              </button>
            </form>
          )}
        </div>
        {can("cashbank.write") && <form onSubmit={createAccount} className="card space-y-3 h-fit">
          <h2 className="font-semibold">New Bank Account</h2>
          <div><label className="label">Name</label><input className="input" required value={newAccount.name} onChange={(e) => setNewAccount({ ...newAccount, name: e.target.value })} /></div>
          <div><label className="label">Bank Name</label><input className="input" required value={newAccount.bankName} onChange={(e) => setNewAccount({ ...newAccount, bankName: e.target.value })} /></div>
          <div><label className="label">Account No</label><input className="input" required value={newAccount.accountNo} onChange={(e) => setNewAccount({ ...newAccount, accountNo: e.target.value })} /></div>
          <div><label className="label">Linked bank GL account</label><select className="input" required value={newAccount.glAccountId} onChange={(e) => { const account = glAccounts.find((a) => a.id === e.target.value); setNewAccount({ ...newAccount, glAccountId: e.target.value, currency: account?.currency || "USD" }); }}><option value="">Select bank-designated asset account</option>{glAccounts.map((a) => <option key={a.id} value={a.id}>{a.code} — {a.name} ({a.currency})</option>)}</select><p className="text-xs text-slate-500 mt-1">The linked GL account must be an active Asset marked as a bank account. Currency is inherited from that account.</p></div>
          <button className="btn-primary w-full">Add Bank Account</button>
        </form>}
      </div>
      </>
      )}
    </AppShell>
  );
}
