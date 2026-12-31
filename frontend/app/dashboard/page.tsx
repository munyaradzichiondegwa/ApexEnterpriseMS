"use client";

import { useEffect, useState } from "react";
import AppShell from "@/components/AppShell";
import Link from "next/link";
import { api } from "@/lib/api";
import { Stat, Section, DataTable, Badge } from "@/components/ui";
import { fmtMoney, fmtDate } from "@/lib/format";
import FinancialTrendPanel from "@/components/FinancialTrendPanel";
import DashboardCharts from "@/components/DashboardCharts";
import { DashboardComparison } from "@/components/DashboardComparison";
import { useAuth } from "@/lib/auth";

export default function DashboardPage() {
  return <AppShell><DashboardContent /></AppShell>;
}

function isPermissionDenied(result: PromiseSettledResult<unknown>): boolean {
  if (result.status !== "rejected") return false;
  const status = (result.reason as { response?: { status?: number } })?.response?.status;
  return status === 401 || status === 403;
}

function DashboardContent() {
  const { can, user } = useAuth();
  const canReadFinancial = can("reports.financial.read");
  const [balanceSheet, setBalanceSheet] = useState<any>(null);
  const [incomeStatement, setIncomeStatement] = useState<any>(null);
  const [lowStock, setLowStock] = useState<any[]>([]);
  const [balanceSheetAvailable, setBalanceSheetAvailable] = useState(false);
  const [incomeStatementAvailable, setIncomeStatementAvailable] = useState(false);
  const [lowStockAvailable, setLowStockAvailable] = useState(false);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [exec, setExec] = useState<any>(null);
  const [controlsExec, setControlsExec] = useState<any>(null);
  const [execError, setExecError] = useState<string | null>(null);

  useEffect(() => {
    const now = new Date();
    const from = new Date(now.getFullYear(), 0, 1).toISOString();
    const to = now.toISOString();

    let active = true;
    setLoadError(null);
    setExec(null);
    setControlsExec(null);
    setExecError(null);
    Promise.allSettled([
      canReadFinancial ? api.get("/reports/balance-sheet") : Promise.reject({ response: { status: 403 } }),
      canReadFinancial ? api.get(`/reports/income-statement?from=${from}&to=${to}`) : Promise.reject({ response: { status: 403 } }),
      api.get("/inventory/items/low-stock"),
      canReadFinancial ? api.get("/reports/dashboard") : Promise.reject({ response: { status: 403 } }),
      api.get("/controls/dashboard"),
    ]).then(([bs, is, ls, ex, controls]) => {
      if (!active) return;
      if (ex.status === "fulfilled") setExec(ex.value.data);
      else if (controls.status === "fulfilled") setControlsExec(controls.value.data);
      else {
        const reasons = [
          isPermissionDenied(ex) ? "Your role does not have reports.financial.read access." : null,
          isPermissionDenied(controls) ? "Your role does not have controls.read access." : null,
          ex.status === "rejected" && !isPermissionDenied(ex) ? "The financial dashboard endpoint failed to load." : null,
          controls.status === "rejected" && !isPermissionDenied(controls) ? "The controls dashboard endpoint failed to load." : null,
        ].filter(Boolean);
        setExecError(reasons.length ? reasons.join(" ") : "The dashboard is not available to your role or could not be loaded.");
      }
      setBalanceSheetAvailable(bs.status === "fulfilled");
      setIncomeStatementAvailable(is.status === "fulfilled");
      setLowStockAvailable(ls.status === "fulfilled");
      if (bs.status === "fulfilled") setBalanceSheet(bs.value.data);
      if (is.status === "fulfilled") setIncomeStatement(is.value.data);
      if (ls.status === "fulfilled") setLowStock(ls.value.data);

      const notices: string[] = [];
      if (isPermissionDenied(bs) || isPermissionDenied(is)) {
        notices.push("Some financial summary values are hidden because your role does not have reports.financial.read access.");
      }
      if ([bs, is].some(result => result.status === "rejected" && !isPermissionDenied(result))) {
        notices.push("One or more financial reports failed to load. Check API availability and try again.");
      }
      if (notices.length) setLoadError(notices.join(" "));
    });
    return () => { active = false; };
  }, [canReadFinancial]);

  const fmt = (n: number | undefined) => fmtMoney(n ?? 0, user?.functionalCurrency);

  return (
    <>
      <h1 className="text-2xl font-bold mb-1">Dashboard</h1>
      <p className="text-slate-500 mb-6">Real-time snapshot across all posted modules.</p>

      {loadError && <div role="status" className="card mb-6 text-amber-700 bg-amber-50 border-amber-200">{loadError}</div>}

      <div className={`grid grid-cols-1 ${canReadFinancial ? "md:grid-cols-4" : "md:grid-cols-1"} gap-4 mb-8`}>
        {canReadFinancial && <>
          <div className="card">
            <div className="text-xs uppercase text-slate-400 font-medium">Total Assets</div>
            <div className="text-2xl font-bold mt-1">{balanceSheetAvailable ? fmt(balanceSheet?.totalAssets) : "Unavailable"}</div>
          </div>
          <div className="card">
            <div className="text-xs uppercase text-slate-400 font-medium">Total Liabilities</div>
            <div className="text-2xl font-bold mt-1">{balanceSheetAvailable ? fmt(balanceSheet?.totalLiabilities) : "Unavailable"}</div>
          </div>
          <div className="card">
            <div className="text-xs uppercase text-slate-400 font-medium">YTD Net Profit</div>
            <div className="text-2xl font-bold mt-1">{incomeStatementAvailable ? fmt(incomeStatement?.netProfit) : "Unavailable"}</div>
          </div>
        </>}
        <div className="card">
          <div className="text-xs uppercase text-slate-400 font-medium">Low Stock Items</div>
          <div className="text-2xl font-bold mt-1">{lowStockAvailable ? lowStock.length : "Unavailable"}</div>
        </div>
      </div>

      {canReadFinancial && <FinancialTrendPanel from={new Date(new Date().getFullYear(), 0, 1).toISOString().slice(0, 10)} to={new Date().toISOString().slice(0, 10)} />}

      <div className="grid grid-cols-1 md:grid-cols-2 gap-6">
        {canReadFinancial && <div className="card">
          <h2 className="font-semibold mb-3">YTD Income vs Expense</h2>
          <div className="flex justify-between text-sm py-1"><span className="text-slate-500">Income</span><span className="font-medium">{incomeStatementAvailable ? fmt(incomeStatement?.totalIncome) : "Unavailable"}</span></div>
          <div className="flex justify-between text-sm py-1"><span className="text-slate-500">Expense</span><span className="font-medium">{incomeStatementAvailable ? fmt(incomeStatement?.totalExpense) : "Unavailable"}</span></div>
          <div className="flex justify-between text-sm py-1 border-t border-slate-200 mt-1 pt-2"><span className="font-semibold">Net Profit</span><span className="font-semibold">{incomeStatementAvailable ? fmt(incomeStatement?.netProfit) : "Unavailable"}</span></div>
        </div>}
        <div className="card">
          <h2 className="font-semibold mb-3">Items Below Reorder Level</h2>
          {!lowStockAvailable && <p className="text-sm text-amber-700">Stock data is unavailable to your role or could not be loaded.</p>}
          {lowStockAvailable && lowStock.length === 0 && <p className="text-sm text-slate-400">All stock levels healthy.</p>}
          <ul className="text-sm divide-y divide-slate-100">
            {lowStock.slice(0, 6).map((item) => (
              <li key={item.id} className="py-1.5 flex justify-between">
                <span>{item.name} ({item.sku})</span>
                <span className="text-red-600 font-medium">{item.quantityOnHand} / {item.reorderLevel}</span>
              </li>
            ))}
          </ul>
        </div>
      </div>

      <div className="grid grid-cols-1 xl:grid-cols-2 gap-4 mt-4 mb-8">
        {canReadFinancial && incomeStatementAvailable && <DashboardComparison title="YTD income and expenses" description="Posted income and expenses for the current year." rows={[
          { name: "Income", value: incomeStatement.totalIncome }, { name: "Expense", value: incomeStatement.totalExpense }
        ]} donut />}
        {lowStockAvailable && lowStock.length > 0 && <DashboardComparison title="Stock below reorder level" description="Quantity shortfall to reorder level for the first six items." rows={lowStock.slice(0, 6).map(item => ({
          name: item.sku || item.name, value: Math.max(0, item.reorderLevel - item.quantityOnHand)
        }))} />}
      </div>
      <ExecutiveDashboard exec={canReadFinancial ? exec : null} error={execError} controlsOnly={controlsExec} can={can} functionalCurrency={user?.functionalCurrency} />
    </>
  );
}


function ControlsOnlyDashboard({ exec, can }: { exec: any; can: (permission: string) => boolean }) {
  const c = exec.controls;
  const close = exec.periodClose;
  return (
    <div className="mt-10" aria-label="Control health dashboard">
      <h2 className="text-xl font-bold mb-1">Control health</h2>
      <p className="text-slate-500 mb-4 text-sm">Operational control indicators available under your Controls permissions. Financial balances and tax amounts remain restricted to financial-report readers.</p>
      <div className="grid grid-cols-2 md:grid-cols-4 gap-4 mb-4">
        <Stat label="Open exceptions" value={c.openExceptions} tone={c.critical ? "bad" : c.high ? "warn" : "good"} hint={`${c.critical} critical, ${c.high} high, ${c.overdue} overdue`} />
        <Stat label="Integrity tests failing" value={c.selfTestsFailing} tone={c.selfTestsFailing ? "bad" : "good"} />
        <Stat label="Sub-ledgers unreconciled" value={c.unreconciledAreas} tone={c.unreconciledAreas ? "bad" : "good"} />
        <Stat label="Approvals waiting" value={c.pendingJournalApprovals + c.paymentRunsAwaitingAuthorisation + c.supplierBankChangesPending} hint={`${c.pendingJournalApprovals} journals, ${c.paymentRunsAwaitingAuthorisation} payment runs, ${c.supplierBankChangesPending} bank changes`} />
      </div>
      <div className="grid grid-cols-1 md:grid-cols-2 gap-4 mb-4">
        <DashboardComparison title="Exception severity" description="Open control exceptions by severity and overdue count (overdue may overlap)." rows={[
          { name: "Critical", value: c.critical }, { name: "High", value: c.high }, { name: "Overdue", value: c.overdue }
        ]} />
        <DashboardComparison title="Approval queue" description="Pending approvals by workflow." rows={[
          { name: "Journals", value: c.pendingJournalApprovals }, { name: "Payment runs", value: c.paymentRunsAwaitingAuthorisation }, { name: "Bank changes", value: c.supplierBankChangesPending }
        ]} donut />
      </div>
      <div className="flex flex-wrap gap-4 text-sm mb-6">
        {can("controls.read") && <Link className="text-brand-700 underline" href="/audit">Audit workspace</Link>}
        {can("controls.read") && <Link className="text-brand-700 underline" href="/reconciliation">Sub-ledger reconciliation</Link>}
        {can("controls.read") && <Link className="text-brand-700 underline" href="/governance">Governance</Link>}
        {c.emergencyAccessUnreviewed > 0 && <span className="text-red-700 font-medium">{c.emergencyAccessUnreviewed} emergency access grant(s) not yet reviewed</span>}
      </div>
      <Section title="Period close">
        {close ? <p className="text-sm">Period {close.period} ends {fmtDate(close.endDate)}: {close.done} of {close.tasks} checklist steps done{close.blocked ? `, ${close.blocked} blocked` : ""}. {(can("controls.read") || can("gl.read")) && <Link className="text-brand-700 underline" href="/period-close">Open checklist</Link>}</p> : <p className="text-sm text-slate-500">No open period.</p>}
      </Section>
    </div>
  );
}

type Ageing = { current: number; days1to30: number; days31to60: number; days61to90: number; over90: number; total: number };

/** Financial position, control health, period close, compliance and operations (spec 14). Each tile links to the screen that fixes it. */
function ExecutiveDashboard({ exec, error, controlsOnly, can, functionalCurrency }: { exec: any; error: string | null; controlsOnly: any; can: (permission: string) => boolean; functionalCurrency?: string }) {
  if (!exec && controlsOnly) return <ControlsOnlyDashboard exec={controlsOnly} can={can} />;
  if (error) return <p className="text-sm text-slate-500 mt-8">{error}</p>;
  if (!exec) return null;
  const f = exec.financial, c = exec.controls, k = exec.compliance, o = exec.operations, close = exec.periodClose;
  const ageingRows = (label: string, a: Ageing) => [{ label, ...a }];
  return (
    <div className="mt-10" aria-label="Executive dashboard">
      <h2 className="text-xl font-bold mb-1">Cash, working capital and control health</h2>
      <p className="text-slate-500 mb-4 text-sm">As at {fmtDate(exec.asOf)}. Select a tile's link to go straight to the screen that resolves it.</p>

      <h3 className="font-semibold mb-2">Financial position</h3>
      <div className="grid grid-cols-2 md:grid-cols-5 gap-4 mb-4">
        <Stat label="Operational cash" value={fmtMoney(f.cash, functionalCurrency)} hint="Ledger-derived bank-designated and cash-equivalent accounts; IAS 7 statement eligibility is assessed separately." /><Stat label="Receivables" value={fmtMoney(f.receivables, functionalCurrency)} hint={f.daysSalesOutstanding != null ? `${f.daysSalesOutstanding} days sales outstanding` : undefined} />
        <Stat label="Payables" value={fmtMoney(f.payables, functionalCurrency)} hint={f.daysPayablesOutstanding != null ? `${f.daysPayablesOutstanding} days payables outstanding` : undefined} />
        <Stat label="Net working capital" value={fmtMoney(f.netWorkingCapital, functionalCurrency)} tone={f.netWorkingCapital < 0 ? "bad" : "good"} />
        <Stat label="VAT payable this month" value={fmtMoney(k.vatOutputThisMonth - k.vatInputThisMonth, functionalCurrency)} hint={`Withholding tax this month ${fmtMoney(k.withholdingThisMonth, functionalCurrency)}`} />
      </div>
      <DashboardCharts financial={f} />

      <div className="grid md:grid-cols-2 gap-4 mb-8">
        {([...(can("ar.read") ? [["Receivables ageing", f.receivablesAgeing, "/ar"] as const] : []), ...(can("ap.read") ? [["Payables ageing", f.payablesAgeing, "/ap"] as const] : [])]).map(([title, a, href]) => (
          <Section key={title} title={title}>
            <DataTable caption={title} rowKey={(r) => r.label} rows={ageingRows("Outstanding", a as Ageing)} columns={[
              { header: "Current", align: "right", cell: (r) => fmtMoney(r.current, functionalCurrency) }, { header: "1-30", align: "right", cell: (r) => fmtMoney(r.days1to30, functionalCurrency) }, { header: "31-60", align: "right", cell: (r) => fmtMoney(r.days31to60, functionalCurrency) },
              { header: "61-90", align: "right", cell: (r) => fmtMoney(r.days61to90, functionalCurrency) }, { header: "Over 90", align: "right", cell: (r) => fmtMoney(r.over90, functionalCurrency) }]} />
            <Link className="text-sm text-brand-700 underline" href={href}>Open controls</Link>
          </Section>))}
      </div>

      <h3 className="font-semibold mb-2">Controls</h3>
      <div className="grid grid-cols-2 md:grid-cols-4 gap-4 mb-4">
        <Stat label="Open exceptions" value={c.openExceptions} tone={c.critical ? "bad" : c.high ? "warn" : "good"} hint={`${c.critical} critical, ${c.high} high, ${c.overdue} overdue`} />
        <Stat label="Integrity tests failing" value={c.selfTestsFailing} tone={c.selfTestsFailing ? "bad" : "good"} />
        <Stat label="Sub-ledgers unreconciled" value={c.unreconciledAreas} tone={c.unreconciledAreas ? "bad" : "good"} />
        <Stat label="Approvals waiting" value={c.pendingJournalApprovals + c.paymentRunsAwaitingAuthorisation + c.supplierBankChangesPending} hint={`${c.pendingJournalApprovals} journals, ${c.paymentRunsAwaitingAuthorisation} payment runs, ${c.supplierBankChangesPending} bank changes`} />
      </div>
      <div className="grid grid-cols-1 md:grid-cols-2 gap-4 mb-4">
        <DashboardComparison title="Exception indicators" description="Critical, high and overdue counts; overdue may overlap severity." rows={[
          { name: "Critical", value: c.critical }, { name: "High", value: c.high }, { name: "Overdue", value: c.overdue }
        ]} />
        <DashboardComparison title="Approval queue" description="Pending approvals by workflow." rows={[
          { name: "Journals", value: c.pendingJournalApprovals }, { name: "Payment runs", value: c.paymentRunsAwaitingAuthorisation }, { name: "Bank changes", value: c.supplierBankChangesPending }
        ]} donut />
      </div>
      <div className="flex flex-wrap gap-4 text-sm mb-8">
        {can("controls.read") && <Link className="text-brand-700 underline" href="/audit">Audit workspace</Link>}
        {can("cashbank.read") && <Link className="text-brand-700 underline" href="/cash-bank">Cash &amp; Bank</Link>}
        {can("gl.read") && <Link className="text-brand-700 underline" href="/gl">General Ledger</Link>}
        {can("controls.read") && <Link className="text-brand-700 underline" href="/governance">Governance</Link>}
        {c.emergencyAccessUnreviewed > 0 && <span className="text-red-700 font-medium">{c.emergencyAccessUnreviewed} emergency access grant(s) not yet reviewed</span>}
      </div>

      <div className="grid grid-cols-1 md:grid-cols-2 gap-4 mb-4">
        <DashboardComparison title="Integration and job queue" description="Current integration message states and background job failures over the last seven days." rows={[
          { name: "Pending", value: o.integrationPending }, { name: "Processing", value: o.integrationProcessing ?? 0 },
          { name: "Dead-letter", value: o.integrationDeadLetter }, { name: "Job failures (7d)", value: o.backgroundJobFailures7d }
        ]} />
        <DashboardComparison title="Monthly tax indicators" description="Posted invoice-derived tax amounts for the current calendar month, in functional currency." rows={[
          { name: "VAT output", value: k.vatOutputThisMonth }, { name: "VAT input", value: k.vatInputThisMonth },
          { name: "Withholding", value: k.withholdingThisMonth }
        ]} />
      </div>
      <div className="grid md:grid-cols-2 gap-4">
        <Section title="Period close">
          {close ? <p className="text-sm">Period {close.period} ends {fmtDate(close.endDate)}: {close.done} of {close.tasks} checklist steps done{close.blocked ? `, ${close.blocked} blocked` : ""}. {(can("controls.read") || can("gl.read")) && <Link className="text-brand-700 underline" href="/period-close">Open checklist</Link>}</p> : <p className="text-sm text-slate-500">No open period.</p>}
        </Section>
        <Section title="Integrations and jobs">
          <p className="text-sm">{o.integrationPending} message(s) pending, {o.integrationProcessing ?? 0} processing, <span className={o.integrationDeadLetter ? "text-red-700 font-medium" : ""}>{o.integrationDeadLetter} dead-lettered</span>, {o.backgroundJobFailures7d} job failure(s) in 7 days. {can("integrations.read") && <Link className="text-brand-700 underline" href="/integrations">Open</Link>}</p>
        </Section>
      </div>
    </div>
  );
}
