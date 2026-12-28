"use client";

import Link from "next/link";
import { usePathname, useRouter } from "next/navigation";
import { useEffect, useState } from "react";
import { useAuth } from "@/lib/auth";
import { canView } from "@/lib/permissions";
import { api, extractErrorMessage } from "@/lib/api";
import ConfigError from "@/components/ConfigError";
import LoadingState from "@/components/LoadingState";
import clsx from "clsx";
import BrandMark from "@/components/BrandMark";

type NavItem = { href: string; label: string; entitlement?: string; locked?: boolean };
type NavGroup = { id: string; label: string; items: NavItem[]; bottom?: boolean };

const DASHBOARD: NavItem = { href: "/dashboard", label: "Dashboard" };

const NAV_GROUPS: NavGroup[] = [
  { id: "overview", label: "Overview", items: [
    { href: "/reports", label: "Reporting & BI" },
  ]},
  { id: "finance", label: "Finance & Accounting", items: [
    { href: "/gl", label: "General Ledger" },
    { href: "/ar", label: "Accounts Receivable" },
    { href: "/ap", label: "Accounts Payable" },
    { href: "/cash-bank", label: "Cash & Bank" },
    { href: "/fixed-assets", label: "Fixed Assets" },
    { href: "/period-close", label: "Period Close" },
    { href: "/group", label: "Group & Consolidation" },
    { href: "/tax", label: "ZW Tax Compliance" },
  ]},
  { id: "operations", label: "Operations & Commercial", items: [
    { href: "/crm", label: "CRM & Sales" },
    { href: "/supply-chain", label: "Supply Chain" },
    { href: "/inventory", label: "Inventory" },
    { href: "/manufacturing", label: "Manufacturing" },
    { href: "/projects", label: "Projects" },
  ]},
  { id: "people", label: "People", items: [
    { href: "/payroll", label: "Payroll & HR" },
  ]},
  { id: "sector", label: "Specialized / Sector", items: [
    { href: "/public-sector", label: "Public Sector", entitlement: "public-sector" },
    { href: "/grants", label: "Grants & NGO", entitlement: "grants" },
  ]},
  { id: "governance", label: "Governance & Audit", items: [
    { href: "/exceptions", label: "Exceptions" },
    { href: "/governance", label: "Governance & Approvals" },
    { href: "/audit", label: "Audit Workspace" },
  ]},
  { id: "system", label: "System & Admin", bottom: true, items: [
    { href: "/integrations", label: "Integrations & Jobs" },
    { href: "/security", label: "Account Security" },
    { href: "/admin", label: "Admin & Settings" },
    { href: "/organisation", label: "Organisation & Licensing" },
  ]},
];

function SidebarNavigation({
  pathname, items, query, onNavigate,
}: {
  pathname: string;
  items: NavItem[];
  query: string;
  onNavigate?: () => void;
}) {
  const [expanded, setExpanded] = useState<Set<string>>(
    () => new Set(["overview", "finance", "operations", "people"])
  );
  const allowed = new Map(items.map((item) => [item.href, item]));
  const normalizedQuery = query.trim().toLowerCase();
  const dashboardMatches = DASHBOARD.label.toLowerCase().includes(normalizedQuery);
  const groups = NAV_GROUPS.map((group) => ({
    ...group,
    items: group.items.flatMap((item) => {
      const visibleItem = allowed.get(item.href);
      return visibleItem && (!normalizedQuery || item.label.toLowerCase().includes(normalizedQuery))
        ? [visibleItem] : [];
    }),
  })).filter((group) => group.items.length > 0);

  useEffect(() => {
    const activeGroup = NAV_GROUPS.find((group) => group.items.some((item) => item.href === pathname));
    if (activeGroup) setExpanded((current) => new Set(current).add(activeGroup.id));
  }, [pathname]);

  function toggleGroup(id: string) {
    setExpanded((current) => {
      const next = new Set(current);
      if (next.has(id)) next.delete(id);
      else next.add(id);
      return next;
    });
  }

  return (
    <nav aria-label="Primary navigation" className="flex min-h-full flex-col gap-1 py-3">
      {allowed.has(DASHBOARD.href) && (!normalizedQuery || dashboardMatches) && (
        <div className="px-2 pb-2">
          <Link
            href={DASHBOARD.href}
            onClick={onNavigate}
            aria-current={pathname === DASHBOARD.href ? "page" : undefined}
            className={clsx(
              "block rounded-md px-3 py-2.5 text-sm transition-colors",
              pathname === DASHBOARD.href ? "bg-brand-700 text-white font-semibold" : "text-brand-100 hover:bg-brand-800"
            )}
          >
            {DASHBOARD.label}
          </Link>
        </div>
      )}

      {groups.map((group) => {
        const isExpanded = normalizedQuery.length > 0 || expanded.has(group.id);
        return (
          <section key={group.id} className={clsx(group.bottom && "mt-auto pt-2")}>
            <button
              type="button"
              aria-expanded={isExpanded}
              onClick={() => toggleGroup(group.id)}
              className="flex w-full items-center justify-between px-4 py-2 text-left text-[10px] font-semibold uppercase tracking-[0.12em] text-brand-300 hover:text-white"
            >
              <span>{group.label}</span>
              <svg aria-hidden="true" width="13" height="13" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" className={clsx("transition-transform", isExpanded ? "rotate-180" : "")}>
                <path d="m6 9 6 6 6-6" />
              </svg>
            </button>
            {isExpanded && (
              <div className="space-y-0.5 px-2 pb-2">
                {group.items.map((item) => item.locked ? (
                  <span key={item.href} aria-disabled="true" className="block rounded-md px-3 py-2 text-sm text-brand-300">
                    {item.label} <span className="text-xs">(Locked)</span>
                  </span>
                ) : (
                  <Link
                    key={item.href}
                    href={item.href}
                    onClick={onNavigate}
                    aria-current={pathname === item.href ? "page" : undefined}
                    className={clsx(
                      "block rounded-md px-3 py-2 text-sm transition-colors",
                      pathname === item.href ? "bg-brand-700 text-white font-medium" : "text-brand-200 hover:bg-brand-800"
                    )}
                  >
                    {item.label}
                  </Link>
                ))}
              </div>
            )}
          </section>
        );
      })}
      {groups.length === 0 && !dashboardMatches && (
        <p className="px-5 py-4 text-xs text-brand-300">No matching modules.</p>
      )}
    </nav>
  );
}

export default function AppShell({ children }: { children: React.ReactNode }) {
  const pathname = usePathname();
  const { user, loading, logout, configError, refreshProfile } = useAuth();
  const [companies, setCompanies] = useState<Array<{ id: string; name: string; isActive: boolean }>>([]);
  const [switchingCompany, setSwitchingCompany] = useState(false);
  const [companyError, setCompanyError] = useState<string | null>(null);
  const [licensedModules, setLicensedModules] = useState<string[] | null>(null);
  const [activeSector, setActiveSector] = useState<string | null>(null);
  const [navQuery, setNavQuery] = useState("");
  const router = useRouter();
  const [drawerOpen, setDrawerOpen] = useState(false);

  useEffect(() => {
    if (!loading && !user && !configError) router.replace("/login");
  }, [loading, user, configError, router]);

  useEffect(() => {
    if (!user) return;
    let active = true;
    api.get("/auth/companies")
      .then((response) => { if (active) setCompanies(response.data); })
      .catch(() => { if (active) setCompanyError("Company list is currently unavailable."); });
    Promise.allSettled([
      api.get("/organisation/subscription"),
      api.get("/organisation/onboarding"),
      api.get("/organisation/deployment-profiles"),
    ]).then(([subscriptionResult, onboardingResult, profilesResult]) => {
      if (!active) return;
      if (subscriptionResult.status === "fulfilled") {
        try {
          const codes = JSON.parse(subscriptionResult.value.data?.plan?.moduleCodesJson ?? "[]");
          setLicensedModules(Array.isArray(codes) ? codes.map((code: unknown) => String(code).toLowerCase()) : []);
        } catch {
          setLicensedModules([]);
        }
      } else {
        setLicensedModules([]);
      }
      if (onboardingResult.status === "fulfilled" && profilesResult.status === "fulfilled") {
        const profileId = onboardingResult.value.data?.deploymentProfileId;
        const profile = profilesResult.value.data?.find((item: { id: string; sector?: string }) => item.id === profileId);
        setActiveSector(profile?.sector ? String(profile.sector).toUpperCase() : null);
      } else {
        setActiveSector(null);
      }
    });
    return () => { active = false; };
  }, [user?.userId]);

  useEffect(() => {
    function focusQuickJump(event: KeyboardEvent) {
      if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === "k") {
        event.preventDefault();
        document.querySelector<HTMLInputElement>("[data-apex-module-search]")?.focus();
      }
    }
    window.addEventListener("keydown", focusQuickJump);
    return () => window.removeEventListener("keydown", focusQuickJump);
  }, []);

  async function changeCompany(companyId: string) {
    if (!companyId || companyId === user?.companyId || switchingCompany) return;
    setSwitchingCompany(true);
    setCompanyError(null);
    try {
      await api.post("/auth/switch-company", { companyId });
      await refreshProfile();
      router.refresh();
    } catch (error) {
      setCompanyError(extractErrorMessage(error));
    } finally {
      setSwitchingCompany(false);
    }
  }

  const companySelector = companies.length > 1 ? (
    <div className="mt-3">
      <label className="block text-xs text-brand-300 mb-1" htmlFor="active-company">Active legal entity</label>
      <select id="active-company" value={user?.companyId ?? ""} disabled={switchingCompany}
        onChange={(event) => void changeCompany(event.target.value)}
        className="w-full rounded-md border border-brand-700 bg-brand-800 text-white text-xs px-2 py-2 disabled:opacity-60">
        {companies.filter((company) => company.isActive).map((company) =>
          <option key={company.id} value={company.id}>{company.name}</option>)}
      </select>
      {switchingCompany && <p className="text-xs text-brand-300 mt-1">Switching company…</p>}
      {companyError && <p role="alert" className="text-xs text-amber-300 mt-1">{companyError}</p>}
    </div>
  ) : null;

  useEffect(() => {
    setDrawerOpen(false);
  }, [pathname]);

  if (configError) return <ConfigError message={configError} />;
  if (loading) return <LoadingState />;
  if (!user) return <LoadingState message="Redirecting to sign in…" />;

  const licensed = licensedModules ?? [];
  const hasAllModules = licensed.includes("*");
  const publicSectorProfile = activeSector === "PUBLIC_SECTOR" || activeSector === "STATE_OWNED";
  const nonProfitProfile = activeSector === "NON_PROFIT";
  const visibleNav = [
    DASHBOARD,
    ...NAV_GROUPS.flatMap((group) => group.items),
  ].flatMap((item): NavItem[] => {
    const permitted = canView(item.href, user.permissions);
    if (!item.entitlement) return permitted ? [item] : [];
    const licensedForModule = hasAllModules || licensed.includes(item.entitlement);
    const activeForProfile = item.entitlement === "public-sector" ? publicSectorProfile : nonProfitProfile;
    return [{ ...item, locked: !(permitted && licensedForModule && activeForProfile) }];
  });

  const allowed = canView(pathname, user.permissions);

  const sidebarHeader = (
    <div className="px-4 py-5 border-b border-brand-800">
      <BrandMark />
      <div className="mt-3">
        <input
          aria-label="Find a module"
          data-apex-module-search
          type="search"
          value={navQuery}
          onChange={(event) => setNavQuery(event.target.value)}
          onKeyDown={(event) => { if (event.key === "Escape") setNavQuery(""); }}
          placeholder="Jump to a module…  Ctrl+K"
          className="w-full rounded-md border border-brand-700 bg-brand-800 px-3 py-2 text-xs text-white placeholder:text-brand-300 outline-none focus:border-brand-400 focus:ring-1 focus:ring-brand-400"
        />
      </div>
      <div className="text-xs text-brand-300 truncate mt-2">{user.email}</div>
      {companySelector}
    </div>
  );

  const sidebarNavigation = (onNavigate?: () => void) => (
    <SidebarNavigation
      pathname={pathname}
      items={visibleNav}
      query={navQuery}
      onNavigate={onNavigate}
    />
  );

  return (
    <div className="min-h-screen flex flex-col md:flex-row">
      <header className="md:hidden flex items-center justify-between bg-brand-900 text-white px-4 py-3 sticky top-0 z-30">
        <button onClick={() => setDrawerOpen(true)} aria-label="Open navigation menu" className="p-2 -ml-2 rounded-lg hover:bg-brand-800">
          <svg width="22" height="22" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round">
            <line x1="3" y1="6" x2="21" y2="6" /><line x1="3" y1="12" x2="21" y2="12" /><line x1="3" y1="18" x2="21" y2="18" />
          </svg>
        </button>
        <BrandMark compact />
        <div className="w-9" />
      </header>

      {drawerOpen && (
        <div className="md:hidden fixed inset-0 z-40 flex">
          <div className="absolute inset-0 bg-black/50" onClick={() => setDrawerOpen(false)} />
          <aside className="relative w-72 max-w-[80vw] bg-brand-900 text-brand-50 flex flex-col h-full overflow-y-auto">
            {sidebarHeader}
            <div className="flex-1 overflow-y-auto">{sidebarNavigation(() => setDrawerOpen(false))}</div>
            <div className="p-4 border-t border-brand-800">
              <button onClick={logout} className="text-sm text-brand-200 hover:text-white">Sign out</button>
            </div>
          </aside>
        </div>
      )}

      <aside className="hidden md:flex w-64 bg-brand-900 text-brand-50 flex-col shrink-0 h-screen sticky top-0">
        {sidebarHeader}
        <div className="flex-1 min-h-0 overflow-y-auto">{sidebarNavigation()}</div>
        <div className="p-4 border-t border-brand-800">
          <button onClick={logout} className="text-sm text-brand-200 hover:text-white">Sign out</button>
        </div>
      </aside>

      <main className="flex-1 min-w-0 bg-slate-50">
        <div className="max-w-6xl mx-auto p-4 sm:p-6 md:p-8">
          {allowed ? (
            <div>{children}</div>
          ) : (
            <div className="card max-w-lg" role="alert">
              <h1 className="text-lg font-bold mb-1">You don&apos;t have access to this area</h1>
              <p className="text-sm text-slate-600">
                Your role ({user.role}) does not include permission to use this module. Ask an administrator if you need it.
              </p>
            </div>
          )}
        </div>
      </main>
    </div>
  );
}
