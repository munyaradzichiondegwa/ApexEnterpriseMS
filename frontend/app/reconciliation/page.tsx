"use client";

import { useState } from "react";
import AppShell from "@/components/AppShell";
import { Badge, DataTable, Loading, Notice, PageHeader, Section, Stat, TextField } from "@/components/ui";
import { api } from "@/lib/api";
import { useAuth } from "@/lib/auth";
import { fmtDate, fmtMoney, today } from "@/lib/format";
import { useAction, useLoad } from "@/lib/hooks";

type Row = Record<string, any>;
const AREAS = ["AP", "AR", "Inventory", "FixedAssets", "Payroll", "PayrollStatutory", "Project", "Grant", "PublicSector", "Procurement", "Manufacturing", "Bank", "Tax"];

export default function ReconciliationPage() {
  return (
    <AppShell>
      <PageHeader title="Sub-ledger to General Ledger reconciliation" subtitle="Cross-module control for AP, AR, inventory, fixed assets, payroll and PAYE/NSSA; project costs and WIP; grant receipts and expenditure; public-sector fund-centre actuals and commitments; bank and VAT/WHT balances against the General Ledger. Differences must be explained and independently signed off." />
      <SubLedgers />
    </AppShell>
  );
}

function SubLedgers() {
  const { user } = useAuth();
  const { data, loading, reload } = useLoad<Row[]>("/controls/ops/reconciliations", []);
  const act = useAction();
  const [asOf, setAsOf] = useState(today());
  // The most recent run per area is the current position.
  const latest = AREAS.map((a) => data.find((r) => r.area === a));
  return (
    <>
      <Notice error={act.error} notice={act.notice} />
      <Section title="Run reconciliations" description="Compares each sub-ledger with its control accounts in the general ledger as at the chosen date.">
        <div className="flex flex-wrap items-end gap-3">
          <TextField label="As at" type="date" value={asOf} onChange={(e) => setAsOf(e.target.value)} />
          <button className="btn-primary" disabled={act.busy} onClick={() => act.run(async () => { await api.post("/controls/ops/reconciliations/run", { asOf }); await reload(); }, "Reconciliation runs completed. Review any differences and blocking exceptions.")}>Run all areas</button>
        </div>
      </Section>
      <div className="grid sm:grid-cols-2 lg:grid-cols-3 gap-4 mb-6">
        {AREAS.map((a, i) => { const r = latest[i]; return (
          <Stat key={a} label={a} value={r ? <Badge text={r.status} /> : "Not run"} tone={r?.status === "Unreconciled" ? "bad" : r ? "good" : "neutral"}
            hint={r ? `Difference ${fmtMoney(r.difference, user?.functionalCurrency)} as at ${fmtDate(r.asOfDate)}` : "Run the reconciliation to see the position."} />); })}
      </div>
      <Section title="History">
        {loading ? <Loading what="reconciliations" /> : <DataTable caption="Reconciliation runs" exportName="reconciliations" rowKey={(r) => r.id} rows={data} columns={[
          { header: "Area", cell: (r) => r.area }, { header: "As at", cell: (r) => fmtDate(r.asOfDate), csv: (r) => fmtDate(r.asOfDate) },
          { header: "Sub-ledger", align: "right", cell: (r) => fmtMoney(r.subledgerTotal, user?.functionalCurrency), csv: (r) => r.subledgerTotal }, { header: "General ledger", align: "right", cell: (r) => fmtMoney(r.glTotal, user?.functionalCurrency), csv: (r) => r.glTotal },
          { header: "Difference", align: "right", cell: (r) => fmtMoney(r.difference, user?.functionalCurrency), csv: (r) => r.difference }, { header: "Status", cell: (r) => <Badge text={r.status} />, csv: (r) => r.status },
          { header: "Action", cell: (r) => (
            <div className="flex gap-2">
              {r.status === "Unreconciled" && <button className="btn-secondary text-xs" onClick={() => { const t = window.prompt("Explain the difference (at least 15 characters):"); if (t) act.run(async () => { await api.post(`/controls/ops/reconciliations/${r.id}/explain`, { explanation: t }); await reload(); }, "Explanation recorded."); }}>Explain</button>}
              {(r.status === "Reconciled" || r.status === "Explained") && <button className="btn-primary text-xs" onClick={() => act.run(async () => { await api.post(`/controls/ops/reconciliations/${r.id}/sign-off`); await reload(); }, "Signed off.")}>Sign off</button>}
            </div>) }]} />}
      </Section>
    </>
  );
}

