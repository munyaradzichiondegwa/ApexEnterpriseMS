"use client";

import Link from "next/link";
import { useAuth } from "@/lib/auth";
import { canView } from "@/lib/permissions";

export default function RelatedWorkflowLink({ href, label, description }: {
  href: string;
  label: string;
  description: string;
}) {
  const { user } = useAuth();
  if (!user || !canView(href, user.permissions)) return null;
  return (
    <section className="card mb-6">
      <h2 className="font-semibold mb-1">{label}</h2>
      <p className="text-sm text-slate-600 mb-3">{description}</p>
      <Link href={href} className="btn-secondary inline-flex">Open workflow</Link>
    </section>
  );
}
