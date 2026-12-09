"use client";

import { useCallback, useEffect, useState, type FormEvent } from "react";
import AppShell from "@/components/AppShell";
import { api, extractErrorMessage } from "@/lib/api";

type FrameworkProfile = {
  frameworkCode: string;
  frameworkName: string;
  jurisdictionCode: string;
  version: number;
  standardSetEdition: string;
  effectiveFrom: string;
  effectiveTo?: string | null;
  accountingBasis: string;
  coverageStatus: string;
  licensingStatus: string;
  standards: Array<{ code: string; title: string }>;
  sources: Array<{ authority: string; title: string; url: string }>;
  status: string;
};

const initialStandards = [
  {
    code: "IAS 1",
    title: "Presentation of Financial Statements",
    issuedOn: null,
    effectiveFrom: "2026-01-01",
    effectiveTo: "2026-12-31",
    sourceUrl: "https://www.ifrs.org/issued-standards/list-of-standards/ias-1-presentation-of-financial-statements/"
  },
  {
    code: "IFRS 18",
    title: "Presentation and Disclosure in Financial Statements",
    issuedOn: "2024-04-09",
    effectiveFrom: "2027-01-01",
    effectiveTo: null,
    sourceUrl: "https://www.ifrs.org/issued-standards/list-of-standards/ifrs-18-presentation-and-disclosure-in-financial-statements/"
  }
];

const initialSources = [
  {
    authority: "IFRS Foundation",
    title: "Issued IFRS Accounting Standards",
    url: "https://www.ifrs.org/issued-standards/",
    publishedOn: null,
    effectiveFrom: "2026-01-01"
  }
];

export default function ReportingFrameworksPage() {
  const [profiles, setProfiles] = useState<FrameworkProfile[]>([]);
  const [draft, setDraft] = useState({
    frameworkCode: "IFRS",
    frameworkName: "IFRS Accounting Standards",
    jurisdictionCode: "ZW",
    version: "1",
    standardSetEdition: "Issued as at 2026-12-09",
    effectiveFrom: "2026-01-01",
    effectiveTo: "",
    accountingBasis: "Accrual",
    coverageStatus: "baseline-only",
    licensingStatus: "pending"
  });
  const [standardsJson, setStandardsJson] = useState(JSON.stringify(initialStandards, null, 2));
  const [sourcesJson, setSourcesJson] = useState(JSON.stringify(initialSources, null, 2));
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);

  const loadProfiles = useCallback(async () => {
    const response = await api.get("/reports/framework-profiles");
    setProfiles(response.data ?? []);
  }, []);

  useEffect(() => {
    let active = true;
    api.get("/reports/framework-profiles")
      .then(response => { if (active) setProfiles(response.data ?? []); })
      .catch(e => { if (active) setError(extractErrorMessage(e)); });
    return () => { active = false; };
  }, []);

  function updateDraft<K extends keyof typeof draft>(key: K, value: (typeof draft)[K]) {
    setDraft(current => ({ ...current, [key]: value }));
  }

  async function createDraft(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setLoading(true);
    setError(null);
    setMessage(null);
    try {
      const standards = JSON.parse(standardsJson);
      const sources = JSON.parse(sourcesJson);
      if (!Array.isArray(standards) || !Array.isArray(sources)) {
        throw new Error("Standards and sources must each be JSON arrays.");
      }
      await api.post("/reports/framework-profiles", {
        ...draft,
        version: Number(draft.version),
        effectiveTo: draft.effectiveTo || null,
        standards,
        sources
      });
      setMessage("Framework profile draft created. It must be reviewed, approved and published by separate authorised users.");
      await loadProfiles();
    } catch (e: any) {
      setError(e instanceof SyntaxError ? "Standards or sources JSON is invalid." : extractErrorMessage(e));
    } finally {
      setLoading(false);
    }
  }

  async function performAction(profile: FrameworkProfile, action: "review" | "approve" | "publish") {
    setLoading(true);
    setError(null);
    setMessage(null);
    try {
      const url = `/reports/framework-profiles/${encodeURIComponent(profile.jurisdictionCode)}/${encodeURIComponent(profile.frameworkCode)}/${profile.version}/${action}`;
      await api.post(url);
      setMessage(`Framework profile ${action} action completed.`);
      await loadProfiles();
    } catch (e) {
      setError(extractErrorMessage(e));
    } finally {
      setLoading(false);
    }
  }

  return (
    <AppShell>
      <div className="flex flex-wrap items-center justify-between gap-3 mb-5">
        <div>
          <h1 className="text-2xl font-bold">Accounting Framework Profiles</h1>
          <p className="text-sm text-slate-500 mt-1">Effective-dated framework selection, standards references and controlled publication.</p>
        </div>
        <a href="/reports" className="btn-secondary">Back to Reporting &amp; BI</a>
      </div>

      <div className="rounded border border-amber-300 bg-amber-50 text-amber-900 p-4 text-sm mb-6">
        <strong>Compliance boundary:</strong> publishing a profile selects its framework and accounting basis for the company. It does not certify IFRS, US GAAP, IPSAS or local statutory compliance. Coverage, licensing, local adoption and independent accounting review must be completed separately. Do not embed licensed standards text or taxonomies without the appropriate rights.
      </div>

      {error && <div role="alert" className="rounded border border-red-300 bg-red-50 text-red-800 p-3 mb-4 text-sm">{error}</div>}
      {message && <div role="status" className="rounded border border-emerald-300 bg-emerald-50 text-emerald-800 p-3 mb-4 text-sm">{message}</div>}

      <div className="grid grid-cols-1 xl:grid-cols-2 gap-6">
        <form onSubmit={createDraft} className="card space-y-3">
          <h2 className="font-semibold">Create a framework profile draft</h2>
          <div className="grid grid-cols-1 sm:grid-cols-2 gap-3">
            <div><label className="label">Framework code</label><input className="input" value={draft.frameworkCode} onChange={e => updateDraft("frameworkCode", e.target.value)} required placeholder="IFRS / US_GAAP / IPSAS_ACCRUAL" /></div>
            <div><label className="label">Framework name</label><input className="input" value={draft.frameworkName} onChange={e => updateDraft("frameworkName", e.target.value)} required /></div>
            <div><label className="label">Jurisdiction code</label><input className="input" value={draft.jurisdictionCode} onChange={e => updateDraft("jurisdictionCode", e.target.value.toUpperCase())} required maxLength={3} /></div>
            <div><label className="label">Profile version</label><input className="input" type="number" min="1" value={draft.version} onChange={e => updateDraft("version", e.target.value)} required /></div>
            <div className="sm:col-span-2"><label className="label">Standard-set edition / cut-off</label><input className="input" value={draft.standardSetEdition} onChange={e => updateDraft("standardSetEdition", e.target.value)} required /></div>
            <div><label className="label">Effective from</label><input className="input" type="date" value={draft.effectiveFrom} onChange={e => updateDraft("effectiveFrom", e.target.value)} required /></div>
            <div><label className="label">Effective to (optional)</label><input className="input" type="date" value={draft.effectiveTo} onChange={e => updateDraft("effectiveTo", e.target.value)} /></div>
            <div><label className="label">Accounting basis</label><select className="input" value={draft.accountingBasis} onChange={e => updateDraft("accountingBasis", e.target.value)}><option value="Accrual">Accrual</option><option value="Cash">Cash</option></select></div>
            <div><label className="label">Coverage status</label><select className="input" value={draft.coverageStatus} onChange={e => updateDraft("coverageStatus", e.target.value)}><option value="baseline-only">Baseline only</option><option value="partial">Partial</option><option value="complete">Complete (requires independent validation)</option></select></div>
            <div className="sm:col-span-2"><label className="label">Licensing status</label><select className="input" value={draft.licensingStatus} onChange={e => updateDraft("licensingStatus", e.target.value)}><option value="not-assessed">Not assessed</option><option value="pending">Pending</option><option value="licensed">Licensed</option><option value="not-required">Not required (document basis)</option></select></div>
          </div>
          <div><label className="label">Standards references (JSON array)</label><textarea className="input font-mono text-xs min-h-40" rows={8} value={standardsJson} onChange={e => setStandardsJson(e.target.value)} required /></div>
          <div><label className="label">Authoritative sources (JSON array)</label><textarea className="input font-mono text-xs min-h-32" rows={6} value={sourcesJson} onChange={e => setSourcesJson(e.target.value)} required /></div>
          <button className="btn-primary" type="submit" disabled={loading}>{loading ? "Processing…" : "Create draft profile"}</button>
        </form>

        <div className="card">
          <h2 className="font-semibold mb-3">Registered framework profiles</h2>
          {profiles.length === 0 ? <p className="text-sm text-slate-500">No framework profiles have been registered for this company.</p> : (
            <div className="space-y-3">
              {profiles.map(profile => (
                <div key={`${profile.jurisdictionCode}:${profile.frameworkCode}:${profile.version}`} className="border rounded p-3 space-y-2">
                  <div className="flex flex-wrap justify-between gap-2">
                    <div><div className="font-semibold">{profile.frameworkName} · {profile.frameworkCode}</div><div className="text-xs text-slate-500">{profile.jurisdictionCode} · Version {profile.version} · {profile.standardSetEdition}</div></div>
                    <span className="text-xs rounded bg-slate-100 px-2 py-1">{profile.status}</span>
                  </div>
                  <div className="text-xs text-slate-600">Effective {String(profile.effectiveFrom).slice(0, 10)}{profile.effectiveTo ? ` to ${String(profile.effectiveTo).slice(0, 10)}` : " onward"} · {profile.accountingBasis} · Coverage: {profile.coverageStatus} · Licensing: {profile.licensingStatus}</div>
                  <div className="text-xs text-slate-500">{profile.standards?.length ?? 0} standard references · {profile.sources?.length ?? 0} authoritative sources · Compliance: Not certified</div>
                  <div className="flex flex-wrap gap-2">
                    {profile.status === "Draft" && <button type="button" className="btn-secondary" disabled={loading} onClick={() => performAction(profile, "review")}>Submit for review</button>}
                    {profile.status === "Reviewed" && <button type="button" className="btn-secondary" disabled={loading} onClick={() => performAction(profile, "approve")}>Approve</button>}
                    {profile.status === "Approved" && <button type="button" className="btn-primary" disabled={loading} onClick={() => performAction(profile, "publish")}>Publish / select framework</button>}
                  </div>
                </div>
              ))}
            </div>
          )}
        </div>
      </div>
    </AppShell>
  );
}
