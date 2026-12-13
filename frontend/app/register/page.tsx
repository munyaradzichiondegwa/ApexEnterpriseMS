"use client";

import { useState } from "react";
import Link from "next/link";
import { useAuth } from "@/lib/auth";

export default function RegisterPage() {
  const { register } = useAuth();
  const [form, setForm] = useState({ companyName: "", legalName: "", registrationNumber: "", countryCode: "", functionalCurrency: "", reportingFramework: "", fiscalYearStartMonth: "1", timeZone: "", firstName: "", lastName: "", email: "", password: "" });
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  async function onSubmit(e: React.FormEvent) {
    e.preventDefault();
    setError(null);
    setBusy(true);
    try {
      await register({ ...form, fiscalYearStartMonth: Number(form.fiscalYearStartMonth) });
    } catch (err: any) {
      setError(err.message);
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="min-h-screen flex items-center justify-center bg-brand-900 px-4 py-10">
      <div className="w-full max-w-md">
        <div className="text-center mb-8">
          <div className="text-3xl font-bold text-white">ApexERP</div>
          <div className="text-brand-300 text-sm mt-1">Register your organisation and legal entity</div>
        </div>
        <form onSubmit={onSubmit} className="card space-y-4">
          <div>
            <label className="label">Company name</label>
            <input className="input" required value={form.companyName} onChange={(e) => setForm({ ...form, companyName: e.target.value })} />
          </div>
          <div>
            <label className="label">Legal entity name</label>
            <input className="input" required maxLength={250} value={form.legalName} onChange={(e) => setForm({ ...form, legalName: e.target.value })} />
          </div>
          <div>
            <label className="label">Registration number (if applicable)</label>
            <input className="input" value={form.registrationNumber} onChange={(e) => setForm({ ...form, registrationNumber: e.target.value })} />
          </div>
          <div className="grid grid-cols-2 gap-3">
            <div>
              <label className="label">Country code (ISO 3166-1 alpha-2)</label>
              <input className="input" required minLength={2} maxLength={2} placeholder="e.g. ZW" value={form.countryCode} onChange={(e) => setForm({ ...form, countryCode: e.target.value.toUpperCase() })} />
            </div>
            <div>
              <label className="label">Functional currency (ISO 4217)</label>
              <input className="input" required minLength={3} maxLength={3} placeholder="e.g. ZWG" value={form.functionalCurrency} onChange={(e) => setForm({ ...form, functionalCurrency: e.target.value.toUpperCase() })} />
            </div>
          </div>
          <div>
            <label className="label">Reporting framework</label>
            <select className="input" required value={form.reportingFramework} onChange={(e) => setForm({ ...form, reportingFramework: e.target.value })}>
              <option value="">Select framework</option>
              <option value="IFRS">IFRS</option>
              <option value="IFRS for SMEs">IFRS for SMEs</option>
              <option value="US GAAP">US GAAP</option>
              <option value="IPSAS Accrual">IPSAS Accrual</option>
              <option value="IPSAS Cash">IPSAS Cash</option>
            </select>
          </div>
          <div className="grid grid-cols-2 gap-3">
            <div>
              <label className="label">Fiscal year start month</label>
              <select className="input" required value={form.fiscalYearStartMonth} onChange={(e) => setForm({ ...form, fiscalYearStartMonth: e.target.value })}>
                {Array.from({ length: 12 }, (_, i) => <option key={i + 1} value={String(i + 1)}>{new Date(2000, i, 1).toLocaleString("en", { month: "long" })}</option>)}
              </select>
            </div>
            <div>
              <label className="label">IANA time zone</label>
              <input className="input" required placeholder="e.g. Africa/Harare" value={form.timeZone} onChange={(e) => setForm({ ...form, timeZone: e.target.value })} />
            </div>
          </div>
          <div className="grid grid-cols-2 gap-3">
            <div>
              <label className="label">First name</label>
              <input className="input" required value={form.firstName} onChange={(e) => setForm({ ...form, firstName: e.target.value })} />
            </div>
            <div>
              <label className="label">Last name</label>
              <input className="input" required value={form.lastName} onChange={(e) => setForm({ ...form, lastName: e.target.value })} />
            </div>
          </div>
          <div>
            <label className="label">Work email</label>
            <input className="input" type="email" required value={form.email} onChange={(e) => setForm({ ...form, email: e.target.value })} />
          </div>
          <div>
            <label className="label">Password</label>
            <input className="input" type="password" required minLength={10} value={form.password} onChange={(e) => setForm({ ...form, password: e.target.value })} />
          </div>
          <p className="text-xs text-slate-500 -mt-2">At least 10 characters.</p>
          {error && <p className="text-sm text-red-600" role="alert">{error}</p>}
          <button className="btn-primary w-full" disabled={busy}>{busy ? "Creating your workspace…" : "Create organisation"}</button>
          <p className="text-sm text-center text-slate-500">
            Already have an account? <Link href="/login" className="text-brand-600 font-medium">Sign in</Link>
          </p>
        </form>
      </div>
    </div>
  );
}
