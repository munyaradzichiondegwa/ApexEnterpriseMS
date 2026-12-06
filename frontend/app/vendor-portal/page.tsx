"use client";

import { FormEvent, useState } from "react";
import { extractErrorMessage, vendorPortalApi } from "@/lib/api";

type TenderAccess = {
  tenderId: string;
  tenderNo: string;
  title: string;
  specifications?: string | null;
  submissionDeadlineUtc: string;
  status: string;
  vendorId: string;
  vendorName: string;
  bidAlreadySubmitted: boolean;
  submittedAtUtc?: string | null;
  lateRejected: boolean;
};

export default function VendorPortalPage() {
  const [token, setToken] = useState("");
  const [tender, setTender] = useState<TenderAccess | null>(null);
  const [price, setPrice] = useState("");
  const [evidenceReference, setEvidenceReference] = useState("");
  const [documentSha256, setDocumentSha256] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [message, setMessage] = useState("");

  const headers = () => ({ "X-Vendor-Portal-Token": token.trim() });

  async function openPortal(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setBusy(true);
    setError("");
    setMessage("");
    setTender(null);
    try {
      const response = await vendorPortalApi.get<TenderAccess>("/vendor-portal/tender", { headers: headers() });
      setTender(response.data);
      if (response.data.bidAlreadySubmitted) {
        setMessage("A bid has already been recorded for this vendor and tender. The original submission cannot be replaced.");
      }
    } catch (err) {
      setError(extractErrorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  async function submitBid(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!tender) return;
    setBusy(true);
    setError("");
    setMessage("");
    try {
      const response = await vendorPortalApi.post("/vendor-portal/bids", {
        priceAmount: Number(price),
        submissionEvidenceReference: evidenceReference.trim(),
        submissionDocumentSha256: documentSha256.trim(),
      }, { headers: headers() });
      setTender({ ...tender, bidAlreadySubmitted: true, submittedAtUtc: response.data.submittedAtUtc, lateRejected: response.data.lateRejected });
      setMessage(response.data.replayed
        ? "The original bid submission was confirmed. No duplicate bid was created."
        : "Your bid has been recorded. Retain the submission reference for your records.");
    } catch (err) {
      setError(extractErrorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  return (
    <main className="min-h-screen bg-slate-50 px-4 py-10 text-slate-900">
      <div className="mx-auto max-w-3xl space-y-6">
        <header className="rounded-2xl bg-[#19385d] p-6 text-white shadow-sm">
          <p className="text-sm font-semibold uppercase tracking-widest text-blue-100">ApexERP · Supplier access</p>
          <h1 className="mt-2 text-2xl font-bold">Tender submission portal</h1>
          <p className="mt-2 max-w-2xl text-sm text-blue-100">
            Access is restricted to the specific supplier and tender named in your invitation.
            Your invitation token is a secret: do not forward it or include it in correspondence.
          </p>
        </header>

        <section className="rounded-2xl border border-slate-200 bg-white p-6 shadow-sm">
          <h2 className="text-lg font-semibold">Open your invitation</h2>
          <form onSubmit={openPortal} className="mt-4 space-y-3">
            <label htmlFor="vendor-token" className="block text-sm font-medium">Vendor portal access token</label>
            <input
              id="vendor-token"
              type="password"
              autoComplete="off"
              required
              value={token}
              onChange={(event) => setToken(event.target.value)}
              className="w-full rounded-lg border border-slate-300 px-3 py-3 font-mono text-sm"
              placeholder="Paste the access token supplied by the procuring entity"
            />
            <button disabled={busy} className="rounded-lg bg-[#19385d] px-5 py-3 text-sm font-semibold text-white disabled:opacity-50">
              {busy ? "Checking invitation…" : "Open tender"}
            </button>
          </form>
        </section>

        {error && <div role="alert" className="rounded-lg border border-red-200 bg-red-50 p-4 text-sm text-red-800">{error}</div>}
        {message && <div role="status" className="rounded-lg border border-blue-200 bg-blue-50 p-4 text-sm text-blue-900">{message}</div>}

        {tender && (
          <>
            <section className="rounded-2xl border border-slate-200 bg-white p-6 shadow-sm">
              <div className="flex flex-wrap items-start justify-between gap-3">
                <div>
                  <p className="text-xs font-semibold uppercase tracking-wider text-slate-500">{tender.tenderNo}</p>
                  <h2 className="mt-1 text-xl font-bold">{tender.title}</h2>
                  <p className="mt-2 text-sm text-slate-600">Invited supplier: <strong>{tender.vendorName}</strong></p>
                </div>
                <span className="rounded-full bg-slate-100 px-3 py-1 text-xs font-semibold">{tender.status}</span>
              </div>
              <div className="mt-5 rounded-lg bg-slate-50 p-4">
                <p className="text-xs font-semibold uppercase text-slate-500">Submission deadline</p>
                <p className="mt-1 font-semibold">{new Date(tender.submissionDeadlineUtc).toLocaleString()}</p>
              </div>
              {tender.specifications && (
                <div className="mt-5">
                  <h3 className="font-semibold">Published specifications</h3>
                  <p className="mt-2 whitespace-pre-wrap text-sm leading-6 text-slate-700">{tender.specifications}</p>
                </div>
              )}
            </section>

            <section className="rounded-2xl border border-slate-200 bg-white p-6 shadow-sm">
              <h2 className="text-lg font-semibold">Submit bid</h2>
              {tender.bidAlreadySubmitted ? (
                <p className="mt-3 text-sm text-slate-600">
                  Bid recorded{tender.submittedAtUtc ? ` on ${new Date(tender.submittedAtUtc).toLocaleString()}` : ""}.
                  {tender.lateRejected ? " The server marked the submission late; contact the procuring entity through the published official channel." : ""}
                </p>
              ) : (
                <form onSubmit={submitBid} className="mt-4 space-y-4">
                  <div>
                    <label htmlFor="bid-price" className="block text-sm font-medium">Total bid price</label>
                    <input id="bid-price" type="number" min="0.01" step="0.01" required value={price}
                      onChange={(event) => setPrice(event.target.value)}
                      className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-3" />
                    <p className="mt-1 text-xs text-slate-500">Enter the total in the currency specified in the published bidding documents.</p>
                  </div>
                  <div>
                    <label htmlFor="bid-evidence" className="block text-sm font-medium">Bid document storage/evidence reference</label>
                    <input id="bid-evidence" required value={evidenceReference}
                      onChange={(event) => setEvidenceReference(event.target.value)}
                      className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-3"
                      placeholder="Reference issued by the approved document repository" />
                  </div>
                  <div>
                    <label htmlFor="bid-digest" className="block text-sm font-medium">Bid document SHA-256 digest</label>
                    <input id="bid-digest" required pattern="[A-Fa-f0-9]{64}" minLength={64} maxLength={64}
                      value={documentSha256} onChange={(event) => setDocumentSha256(event.target.value)}
                      className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-3 font-mono text-sm"
                      placeholder="64 hexadecimal characters" />
                    <p className="mt-1 text-xs text-slate-500">
                      This records the supplied digest and repository reference. The current portal does not upload or independently hash file bytes.
                    </p>
                  </div>
                  <button disabled={busy} className="rounded-lg bg-[#19385d] px-5 py-3 text-sm font-semibold text-white disabled:opacity-50">
                    {busy ? "Submitting…" : "Submit bid"}
                  </button>
                </form>
              )}
            </section>
          </>
        )}

        <footer className="text-xs leading-5 text-slate-500">
          This portal does not accept amendments after submission. It does not replace official clarifications,
          statutory notices or the formal document-submission channels stated in the bidding documents.
          If your invitation has expired or is invalid, contact the procuring entity using its published contact details.
        </footer>
      </div>
    </main>
  );
}
