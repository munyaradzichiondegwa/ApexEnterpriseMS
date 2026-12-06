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
  const [bidFile, setBidFile] = useState<File | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");
  const [message, setMessage] = useState("");
  const [verificationToken, setVerificationToken] = useState("");
  const [resendRegistrationId, setResendRegistrationId] = useState("");
  const [resendEmail, setResendEmail] = useState("");
  const [registration, setRegistration] = useState({
    companyId: "", name: "", email: "", contact: "", phone: "", address: "", category: "",
  });

  const headers = () => ({ "X-Vendor-Portal-Token": token.trim() });

  async function registerSupplier(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setBusy(true);
    setError("");
    setMessage("");
    try {
      const response = await vendorPortalApi.post("/vendor-portal/registrations", {
        companyId: registration.companyId.trim(),
        name: registration.name.trim(),
        email: registration.email.trim(),
        contact: registration.contact.trim() || null,
        phone: registration.phone.trim() || null,
        address: registration.address.trim() || null,
        category: registration.category.trim() || null,
      });
      setMessage(response.data.message || "Registration received. Verify your email before requesting supplier approval.");
      setResendRegistrationId(response.data.registrationId || "");
      setResendEmail(registration.email.trim());
      setRegistration({ companyId: "", name: "", email: "", contact: "", phone: "", address: "", category: "" });
    } catch (err) {
      setError(extractErrorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  async function verifyRegistrationEmail(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setBusy(true);
    setError("");
    setMessage("");
    try {
      const response = await vendorPortalApi.post("/vendor-portal/registrations/verify-email", {
        token: verificationToken.trim(),
      });
      setMessage(response.data.message || "Supplier email verified. Eligibility approval is still required.");
      setVerificationToken("");
    } catch (err) {
      setError(extractErrorMessage(err));
    } finally {
      setBusy(false);
    }
  }

  async function resendVerificationEmail(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    setBusy(true);
    setError("");
    setMessage("");
    try {
      const response = await vendorPortalApi.post("/vendor-portal/registrations/resend-verification", {
        registrationId: resendRegistrationId.trim(),
        email: resendEmail.trim(),
      });
      setMessage(response.data.message || "If eligible, a new verification email will be sent.");
    } catch (err) {
      setError(extractErrorMessage(err));
    } finally {
      setBusy(false);
    }
  }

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
      if (!bidFile) throw new Error("Select the signed bid document before submitting.");
      const upload = new FormData();
      upload.append("file", bidFile);
      const uploaded = await vendorPortalApi.post("/vendor-portal/documents", upload, {
        headers: headers(),
      });
      const response = await vendorPortalApi.post("/vendor-portal/bids", {
        priceAmount: Number(price),
        submissionEvidenceReference: uploaded.data.evidenceReference,
        submissionDocumentSha256: uploaded.data.sha256,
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
          <h2 className="text-lg font-semibold">Register as a supplier</h2>
          <p className="mt-2 text-sm text-slate-600">
            Suppliers may register interest with a procuring organisation. Registration does not grant tender access or procurement eligibility.
            An authorised officer must independently verify statutory documents before approval.
          </p>
          <form onSubmit={registerSupplier} className="mt-4 grid gap-3 sm:grid-cols-2">
            <div className="sm:col-span-2">
              <label htmlFor="registration-company" className="block text-sm font-medium">Procuring organisation ID</label>
              <input id="registration-company" required value={registration.companyId}
                onChange={(event) => setRegistration({ ...registration, companyId: event.target.value })}
                className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-3 font-mono text-sm"
                placeholder="Organisation ID supplied in the procurement notice" />
            </div>
            <div>
              <label htmlFor="registration-name" className="block text-sm font-medium">Registered supplier name</label>
              <input id="registration-name" required maxLength={200} value={registration.name}
                onChange={(event) => setRegistration({ ...registration, name: event.target.value })}
                className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-3" />
            </div>
            <div>
              <label htmlFor="registration-email" className="block text-sm font-medium">Contact email</label>
              <input id="registration-email" type="email" required maxLength={254} value={registration.email}
                onChange={(event) => setRegistration({ ...registration, email: event.target.value })}
                className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-3" />
            </div>
            <div>
              <label htmlFor="registration-contact" className="block text-sm font-medium">Contact person</label>
              <input id="registration-contact" maxLength={160} value={registration.contact}
                onChange={(event) => setRegistration({ ...registration, contact: event.target.value })}
                className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-3" />
            </div>
            <div>
              <label htmlFor="registration-phone" className="block text-sm font-medium">Telephone</label>
              <input id="registration-phone" maxLength={40} value={registration.phone}
                onChange={(event) => setRegistration({ ...registration, phone: event.target.value })}
                className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-3" />
            </div>
            <div>
              <label htmlFor="registration-address" className="block text-sm font-medium">Business address</label>
              <input id="registration-address" maxLength={500} value={registration.address}
                onChange={(event) => setRegistration({ ...registration, address: event.target.value })}
                className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-3" />
            </div>
            <div>
              <label htmlFor="registration-category" className="block text-sm font-medium">Goods / services category</label>
              <input id="registration-category" maxLength={100} value={registration.category}
                onChange={(event) => setRegistration({ ...registration, category: event.target.value })}
                className="mt-1 w-full rounded-lg border border-slate-300 px-3 py-3" />
            </div>
            <div className="sm:col-span-2">
              <button disabled={busy} className="rounded-lg bg-[#19385d] px-5 py-3 text-sm font-semibold text-white disabled:opacity-50">
                {busy ? "Submitting registration…" : "Submit supplier registration"}
              </button>
            </div>
          </form>
        </section>

        <section className="rounded-2xl border border-slate-200 bg-white p-6 shadow-sm">
          <h2 className="text-lg font-semibold">Verify supplier email</h2>
          <p className="mt-2 text-sm text-slate-600">Enter the one-time token sent to the registered email address. Verification confirms email ownership only; supplier eligibility still requires independent approval.</p>
          <form onSubmit={verifyRegistrationEmail} className="mt-4 flex flex-col gap-3 sm:flex-row">
            <input aria-label="Email verification token" required autoComplete="one-time-code"
              value={verificationToken} onChange={(event) => setVerificationToken(event.target.value)}
              className="min-w-0 flex-1 rounded-lg border border-slate-300 px-3 py-3 font-mono text-sm"
              placeholder="Paste email verification token" />
            <button disabled={busy} className="rounded-lg bg-[#19385d] px-5 py-3 text-sm font-semibold text-white disabled:opacity-50">
              {busy ? "Verifying…" : "Verify email"}
            </button>
          </form>
          {resendRegistrationId && (
            <form onSubmit={resendVerificationEmail} className="mt-4 space-y-2 border-t border-slate-200 pt-4">
              <p className="text-sm font-medium">Did not receive the verification email?</p>
              <input aria-label="Registration email" type="email" required value={resendEmail}
                onChange={(event) => setResendEmail(event.target.value)}
                className="w-full rounded-lg border border-slate-300 px-3 py-3" />
              <button disabled={busy} className="rounded-lg border border-slate-300 px-4 py-2 text-sm font-semibold disabled:opacity-50">
                Resend verification email
              </button>
            </form>
          )}
        </section>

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
                    <label htmlFor="bid-document" className="block text-sm font-medium">Signed bid document</label>
                    <input id="bid-document" type="file" required
                      accept=".pdf,.png,.jpg,.jpeg,.csv,.txt,.xlsx,.docx"
                      onChange={(event) => setBidFile(event.target.files?.[0] ?? null)}
                      className="mt-1 block w-full rounded-lg border border-slate-300 px-3 py-3 text-sm" />
                    <p className="mt-1 text-xs text-slate-500">
                      Maximum 5 MB. Accepted formats: PDF, PNG, JPEG, CSV, text, XLSX and DOCX. ApexERP stores the uploaded bytes and calculates SHA-256 on the server; you do not need to supply a digest or external storage reference.
                    </p>
                    {bidFile && <p className="mt-1 text-xs text-slate-600">Selected: {bidFile.name} ({Math.ceil(bidFile.size / 1024)} KB)</p>}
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
