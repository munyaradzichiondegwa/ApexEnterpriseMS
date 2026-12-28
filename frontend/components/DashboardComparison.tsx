"use client";

import { Bar, BarChart, CartesianGrid, Cell, Pie, PieChart, ResponsiveContainer, Tooltip, XAxis, YAxis } from "recharts";

const colors = ["#1597d4", "#f28b28", "#20b6a5", "#d94b55", "#8b5cf6"];
type Datum = { name: string; value: number };
const compact = (n: number) => new Intl.NumberFormat(undefined, { notation: "compact", maximumFractionDigits: 1 }).format(n);

/** Visual summaries supplement, rather than replace, the underlying dashboard figures. */
export function DashboardComparison({ title, description, rows, donut = false }: {
  title: string; description: string; rows: Datum[]; donut?: boolean;
}) {
  const valid = rows.every(r => Number.isFinite(r.value));
  const canDonut = donut && rows.every(r => r.value >= 0) && rows.some(r => r.value > 0);
  return <section className="card" aria-label={title}>
    <h3 className="font-semibold">{title}</h3>
    <p className="text-xs text-slate-500 mb-2">{description}</p>
    {!valid ? <p className="text-sm text-slate-500">Data unavailable.</p> :
      <div className="h-56 w-full" role="img" aria-label={title + ": " + rows.map(r => r.name + " " + r.value).join(", ")}>
        <ResponsiveContainer width="100%" height="100%">
          {canDonut ? <PieChart><Pie data={rows} dataKey="value" nameKey="name" innerRadius={48} outerRadius={76} paddingAngle={2}>
            {rows.map((r,i) => <Cell key={r.name} fill={colors[i % colors.length]} />)}
          </Pie><Tooltip /></PieChart> :
          <BarChart data={rows} margin={{ top: 8, right: 12, left: 0, bottom: 4 }}>
            <CartesianGrid strokeDasharray="3 3" /><XAxis dataKey="name" tick={{fontSize: 11}} />
            <YAxis tickFormatter={compact} width={52} /><Tooltip />
            <Bar dataKey="value" name="Value" radius={[4,4,0,0]}>{rows.map((r,i) => <Cell key={r.name} fill={colors[i % colors.length]} />)}</Bar>
          </BarChart>}
        </ResponsiveContainer>
      </div>}
    {valid && <div className="flex flex-wrap gap-3 text-xs text-slate-600">{rows.map((r,i) => <span key={r.name} className="inline-flex items-center gap-1"><span className="inline-block h-2 w-2 rounded-full" style={{backgroundColor: colors[i % colors.length]}} />{r.name}: {r.value.toLocaleString()}</span>)}</div>}
  </section>;
}
