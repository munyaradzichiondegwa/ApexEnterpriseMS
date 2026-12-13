"use client";

import { FormEvent, useEffect, useState } from "react";
import Link from "next/link";
import { useAuth } from "@/lib/auth";

export default function AcceptTenantAdministratorInvitationPage() {
  const { acceptTenantAdministratorInvitation } = useAuth();
  const [token, setToken] = useState("");
  const [email, setEmail] = useState("");
  const [firstName, setFirstName] = useState("");
  const [lastName, setLastName] = useState("");
  const [password, setPassword] = useState("");
  const [confirmPassword, setConfirmPassword] = useState("");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    const fragment = new URLSearchParams(window.location.hash.replace(/^#/, ""));
    setToken(fragment.get("token") ?? "");
    setEmail(fragment.get("email") ?? "");
  }, []);

  async function submit(event: FormEvent) {
    event.preventDefault();
    setError(null);
    if (password !== confirmPassword) {
      setError("The passwords do not match.");
      return;
    }
    setBusy(true);
    try {
      await acceptTenantAdministratorInvitation(token.trim(), email.trim(), password, firstName.trim(), lastName.trim());
    } catch (cause: any) {
      setError(cause?.message || "Unable to accept this invitation.");
    } finally {
      setBusy(false);
    }
  }

  return (
    <main className="min-h-screen flex items-center justify-center bg-brand-900 px-4 py-10">
      <section className="w-full max-w-lg card">
        <h1 className="text-2xl font-bold">Activate your ApexERP administrator account</h1>
        <p className="text-sm text-slate-600 mt-2">
          Complete the details below to accept your organisation administrator invitation.
          The invitation is single-use and expires after 48 hours.
        </p>
        <form onSubmit={submit} className="mt-6 space-y-4">
          <div>
            <label className="label" htmlFor="invitation-token">Invitation token</label>
            <input id="invitation-token" className="input font-mono text-xs" required value={token}
              onChange={(event) => setToken(event.target.value)} autoComplete="off" />
          </div>
          <div>
            <label className="label" htmlFor="administrator-email">Invited email</label>
            <input id="administrator-email" className="input" type="email" required value={email}
              onChange={(event) => setEmail(event.target.value)} autoComplete="email" />
          </div>
          <div className="grid grid-cols-2 gap-3">
            <div>
              <label className="label" htmlFor="first-name">First name</label>
              <input id="first-name" className="input" required maxLength={100} value={firstName}
                onChange={(event) => setFirstName(event.target.value)} autoComplete="given-name" />
            </div>
            <div>
              <label className="label" htmlFor="last-name">Last name</label>
              <input id="last-name" className="input" required maxLength={100} value={lastName}
                onChange={(event) => setLastName(event.target.value)} autoComplete="family-name" />
            </div>
          </div>
          <div>
            <label className="label" htmlFor="new-password">Create password</label>
            <input id="new-password" className="input" type="password" required minLength={10}
              value={password} onChange={(event) => setPassword(event.target.value)} autoComplete="new-password" />
          </div>
          <div>
            <label className="label" htmlFor="confirm-password">Confirm password</label>
            <input id="confirm-password" className="input" type="password" required minLength={10}
              value={confirmPassword} onChange={(event) => setConfirmPassword(event.target.value)} autoComplete="new-password" />
          </div>
          {error && <p className="text-sm text-red-600" role="alert">{error}</p>}
          <button className="btn-primary w-full" disabled={busy || !token.trim()}>
            {busy ? "Activating account…" : "Accept invitation and open ApexERP"}
          </button>
        </form>
        <p className="text-sm text-center text-slate-500 mt-5">
          Already activated? <Link href="/login" className="text-brand-600 font-medium">Sign in</Link>
        </p>
      </section>
    </main>
  );
}
