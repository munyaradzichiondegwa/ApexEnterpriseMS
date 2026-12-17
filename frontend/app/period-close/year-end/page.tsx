"use client";

import { useEffect, useMemo, useState } from "react";
import Link from "next/link";
import AppShell from "@/components/AppShell";
import { Badge, DataTable, Notice, PageHeader, Section } from "@/components/ui";
import { api, extractErrorMessage } from "@/lib/api";
import { useAuth } from "@/lib/auth";

type Account = { id: string; code: string; name: string; type: string; isActive: boolean; isPostable: boolean };
type Period = { id: string; year: number; periodNo: number; startDate: string; endDate: string; status: string };
type OpeningResult = { fiscalYearStart: string; openingBalanceAsOf: string; accounts: Array<{ accountId: string; code: string; name: string; type: string; debit: number; credit: number; netDebitBalance: number }>; netDebitDifference: number; isBalanced: boolean };

const dateOnly = (value: string) => value.slice(0, 10);
const nextDay = (value: string) => {
  const date = new Date(value);
  date.setUTCDate(date.getUTCDate() + 1);
  return date.toISOString().slice(0, 10);
};

export default function FiscalYearClosePage() {
  const { can } = useAuth();
  const [accounts, setAccounts] = useState<Account[]>([]);
  const [retainedId, setRetainedId] = useState("");
  const [configuredId, setConfiguredId] = useState("");
  const [fiscalYearEnd, setFiscalYearEnd] = useState("");
  const [periods, setPeriods] = useState<Period[]>([]);
  const [openingDate, setOpeningDate] = useState("");
  const [opening, setOpening] = useState<OpeningResult | null>(null);
  const [closeResult, setCloseResult] = useState<any>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);

  const eligibleAccounts = useMemo(() => accounts.filter(a => a.type === "Equity" && a.isActive && a.isPostable), [accounts]);

  useEffect(() => {
    Promise.all([
      api.get("/gl/accounts"),
      api.get("/gl/fiscal-year/retained-earnings-account"),
    ]).then(([accountResponse, retainedResponse]) => {
      setAccounts(accountResponse.data);
      const configured = retainedResponse.data;
      if (configured?.id) {
        setConfiguredId(configured.id);
        setRetainedId(configured.id);
      }
    }).catch(e => setError(extractErrorMessage(e)));
  }, []);

  async function configureRetainedEarnings(e: React.FormEvent) {
    e.preventDefault();
    setBusy(true); setError(null); setNotice(null);
    try {
      const response = await api.put("/gl/fiscal-year/retained-earnings-account", { accountId: retainedId });
      setConfiguredId(response.data.id);
      setNotice(`Retained earnings configured: ${response.data.code} — ${response.data.name}.`);
    } catch (e) { setError(extractErrorMessage(e)); }
    finally { setBusy(false); }
  }

  async function preparePeriods() {
    if (!fiscalYearEnd) return;
    setBusy(true); setError(null); setNotice(null); setOpening(null); setCloseResult(null);
    try {
      const response = await api.post("/gl/fiscal-year/periods/ensure", { asOfDate: fiscalYearEnd });
      setPeriods(response.data.periods ?? []);
      setOpeningDate(nextDay(response.data.fiscalYearEnd));
      setNotice(`Fiscal-year periods prepared: ${dateOnly(response.data.fiscalYearStart)} to ${dateOnly(response.data.fiscalYearEnd)}. Existing period statuses were preserved.`);
    } catch (e) { setError(extractErrorMessage(e)); }
    finally { setBusy(false); }
  }

  async function postYearEndClose() {
    if (!fiscalYearEnd) return;
    setBusy(true); setError(null); setNotice(null); setOpening(null);
    try {
      const response = await api.post("/gl/fiscal-year/close", { fiscalYearEnd });
      setCloseResult(response.data);
      setNotice(response.data.closingJournal
        ? `Year-end closing journal ${response.data.closingJournal.entryNo} posted.`
        : "No income or expense activity existed; the zero-activity year-end close was recorded in the audit trail.");
    } catch (e) { setError(extractErrorMessage(e)); }
    finally { setBusy(false); }
  }

  async function verifyOpeningBalances() {
    if (!openingDate) return;
    setBusy(true); setError(null); setNotice(null);
    try {
      const response = await api.get(`/gl/fiscal-year/opening-balances?asOfDate=${encodeURIComponent(openingDate)}`);
      setOpening(response.data);
      setNotice(response.data.isBalanced
        ? "Opening balance-sheet accounts reconcile to zero net debit difference."
        : `Opening balance difference: ${Number(response.data.netDebitDifference).toFixed(2)}.`);
    } catch (e) { setError(extractErrorMessage(e)); }
    finally { setBusy(false); }
  }

  return (
    <AppShell>
      <PageHeader title="Fiscal-year close" subtitle="Prepare the company's 12 monthly periods, configure the retained-earnings destination, post the year-end profit/loss transfer and verify opening balance continuity." />
      <div className="mb-5"><Link href="/period-close" className="text-sm underline">Back to period close checklist</Link></div>
      <Notice error={error} notice={notice} />

      <Section title="1. Retained-earnings configuration">
        <p className="text-sm text-slate-600 mb-3">Select an existing active, postable Equity account. ApexERP does not infer the destination from an account code or name.</p>
        {can("gl.accounts.manage") ? (
          <form onSubmit={configureRetainedEarnings} className="flex flex-wrap gap-3 items-end">
            <div className="min-w-64 flex-1">
              <label className="label" htmlFor="retained-earnings-account">Retained-earnings account</label>
              <select id="retained-earnings-account" className="input" required value={retainedId} onChange={e => setRetainedId(e.target.value)}>
                <option value="">Select an Equity account</option>
                {eligibleAccounts.map(a => <option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}
              </select>
              {configuredId && <p className="text-xs text-slate-500 mt-1">A retained-earnings account is already configured.</p>}
            </div>
            <button className="btn-primary" disabled={busy || !retainedId}>Save configuration</button>
          </form>
        ) : <p className="text-sm text-slate-600">You need GL account-management permission to configure the retained-earnings destination.</p>}
      </Section>

      <Section title="2. Prepare the fiscal-year periods">
        <p className="text-sm text-slate-600 mb-3">Enter a date within the fiscal year. Missing calendar-month periods are created as Open; existing period dates and statuses are not changed.</p>
        <div className="flex flex-wrap items-end gap-3">
          <div><label className="label" htmlFor="fiscal-year-end">Fiscal-year end date</label><input id="fiscal-year-end" className="input" type="date" value={fiscalYearEnd} onChange={e => setFiscalYearEnd(e.target.value)} /></div>
          <button className="btn-secondary" disabled={busy || !fiscalYearEnd || !can("accounting.period.close")} onClick={preparePeriods}>Prepare 12 periods</button>
        </div>
        {periods.length > 0 && <div className="mt-4"><DataTable caption="Fiscal-year monthly periods" exportName="fiscal-year-periods" rowKey={p => p.id} rows={periods} columns={[
          { header: "Period", cell: p => `${p.year}-${String(p.periodNo).padStart(2, "0")}` },
          { header: "Start", cell: p => dateOnly(p.startDate) },
          { header: "End", cell: p => dateOnly(p.endDate) },
          { header: "Status", cell: p => <Badge text={p.status} /> },
        ]} /></div>}
      </Section>

      <Section title="3. Post the year-end closing journal">
        <p className="text-sm text-slate-600 mb-3">The prior 11 months must be Closed or Locked and the final month must remain Open. Unposted journals must be resolved. The journal clears the fiscal-year Income and Expense activity and transfers the net result to the configured Equity account.</p>
        <button className="btn-primary" disabled={busy || !fiscalYearEnd || !can("accounting.period.close") || !configuredId} onClick={postYearEndClose}>Post fiscal-year closing journal</button>
        {closeResult && <p className="text-sm mt-3">Fiscal year: {dateOnly(closeResult.fiscalYearStart)} to {dateOnly(closeResult.fiscalYearEnd)} · {closeResult.alreadyClosed ? "Existing closing journal returned (idempotent retry)." : "Close operation recorded."}</p>}
      </Section>

      <Section title="4. Verify opening balance continuity">
        <p className="text-sm text-slate-600 mb-3">Verify the balance-sheet opening balances at the first day after the fiscal year end. Values are reconstructed from posted and reversed ledger history up to the preceding day.</p>
        <div className="flex flex-wrap items-end gap-3">
          <div><label className="label" htmlFor="opening-date">Next fiscal-year start date</label><input id="opening-date" className="input" type="date" value={openingDate} onChange={e => setOpeningDate(e.target.value)} /></div>
          <button className="btn-secondary" disabled={busy || !openingDate} onClick={verifyOpeningBalances}>Verify opening balances</button>
        </div>
        {opening && <div className="mt-4">
          <p className="text-sm mb-2">Opening balances as at {dateOnly(opening.openingBalanceAsOf)} · net debit difference {Number(opening.netDebitDifference).toFixed(2)} · {opening.isBalanced ? "Balanced" : "Out of balance"}</p>
          <DataTable caption="Opening balance-sheet balances" exportName="opening-balances" rowKey={a => a.accountId} rows={opening.accounts} columns={[
            { header: "Code", cell: a => a.code },
            { header: "Account", cell: a => a.name },
            { header: "Type", cell: a => a.type },
            { header: "Debit", cell: a => Number(a.debit).toFixed(2) },
            { header: "Credit", cell: a => Number(a.credit).toFixed(2) },
            { header: "Net debit", cell: a => Number(a.netDebitBalance).toFixed(2) },
          ]} />
        </div>}
      </Section>
    </AppShell>
  );
}
