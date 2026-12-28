import { expect, test, type Page } from "@playwright/test";

const companyId = "d1480000-0000-4000-8000-000000000001";
const userId = "d1480000-0000-4000-8000-000000000002";

async function installNavigationSession(page: Page, moduleCodes: string[], activeSector = "PUBLIC_SECTOR") {
  const profileId = "d1480000-0000-4000-8000-000000000003";
  const permissions = ["*"];
  await page.addInitScript(({ companyId, userId, permissions }) => {
    localStorage.setItem("apexerp_user", JSON.stringify({
      userId, companyId, email: "module-owner@example.test",
      role: "ModuleOwner", permissions, expiresAt: "2027-12-31T23:59:59Z",
    }));
  }, { companyId, userId, permissions });

  const dashboard = {
    asOf: "2026-12-24T00:00:00Z",
    financial: {
      cash: 250, receivables: 100, daysSalesOutstanding: 30,
      payables: 80, daysPayablesOutstanding: 25, netWorkingCapital: 270,
      receivablesAgeing: { current: 100, days1to30: 0, days31to60: 0, days61to90: 0, over90: 0, total: 100 },
      payablesAgeing: { current: 80, days1to30: 0, days31to60: 0, days61to90: 0, over90: 0, total: 80 },
    },
    controls: {
      openExceptions: 0, critical: 0, high: 0, overdue: 0, selfTestsFailing: 0,
      unreconciledAreas: 0, pendingJournalApprovals: 0,
      paymentRunsAwaitingAuthorisation: 0, supplierBankChangesPending: 0, emergencyAccessUnreviewed: 0,
    },
    compliance: { vatOutputThisMonth: 0, vatInputThisMonth: 0, withholdingThisMonth: 0 },
    operations: { integrationPending: 0, integrationProcessing: 0, integrationDeadLetter: 0, backgroundJobFailures7d: 0 },
    periodClose: null,
  };

  await page.route("**/backend/api/v1/**", async (route) => {
    const path = new URL(route.request().url()).pathname.replace("/backend/api/v1", "");
    if (path === "/auth/refresh") return route.fulfill({ json: {
      accessToken: "module-owner-token", userId, companyId,
      role: "ModuleOwner", permissions, expiresAt: "2027-12-31T23:59:59Z",
    }});
    if (path === "/auth/companies") return route.fulfill({ json: [
      { id: companyId, name: "Navigation Test Company", isActive: true },
    ]});
    if (path === "/organisation/subscription") return route.fulfill({ json: {
      status: "Active",
      plan: { code: "NAV-TEST", name: "Navigation Test", moduleCodesJson: JSON.stringify(moduleCodes) },
    }});
    if (path === "/organisation/onboarding") return route.fulfill({ json: {
      status: "Complete", deploymentProfileId: profileId,
    }});
    if (path === "/organisation/deployment-profiles") return route.fulfill({ json: [
      { id: profileId, code: "NAV-TEST-PROFILE", name: "Navigation Test Profile", sector: activeSector },
    ]});
    if (path === "/reports/dashboard") return route.fulfill({ json: dashboard });
    if (path === "/reports/balance-sheet") return route.fulfill({ json: { totalAssets: 500, totalLiabilities: 200 } });
    if (path === "/reports/income-statement") return route.fulfill({ json: { totalIncome: 150, totalExpense: 90, netProfit: 60 } });
    if (path === "/reports/financial-trend") return route.fulfill({ json: [] });
    if (path === "/controls/dashboard") return route.fulfill({ json: {} });
    return route.fulfill({ json: [] });
  });
}

test("sidebar groups modules, pins Dashboard, and supports Ctrl+K quick-jump", async ({ page }) => {
  await installNavigationSession(page, ["*"]);
  await page.setViewportSize({ width: 1440, height: 900 });
  const subscriptionLoaded = page.waitForResponse((response) => response.url().includes("/organisation/subscription"));
  const onboardingLoaded = page.waitForResponse((response) => response.url().includes("/organisation/onboarding"));
  const profileLoaded = page.waitForResponse((response) => response.url().includes("/organisation/deployment-profiles"));
  await page.goto("/dashboard");
  await Promise.all([subscriptionLoaded, onboardingLoaded, profileLoaded]);

  const nav = page.getByRole("navigation", { name: "Primary navigation" });
  await expect(nav.getByRole("link", { name: "Dashboard", exact: true })).toBeVisible();
  await expect(nav.getByRole("link").first()).toHaveAttribute("href", "/dashboard");
  await expect(nav.locator("section > button")).toHaveText([
    "Overview", "Finance & Accounting", "Operations & Commercial", "People",
    "Specialized / Sector", "Governance & Audit", "System & Admin",
  ]);
  await expect(nav.getByRole("link", { name: "Reporting & BI", exact: true })).toBeVisible();

  for (const name of [
    "General Ledger", "Accounts Receivable", "Accounts Payable", "Cash & Bank",
    "Fixed Assets", "Period Close", "Group & Consolidation", "ZW Tax Compliance",
    "CRM & Sales", "Supply Chain", "Inventory", "Manufacturing", "Projects", "Payroll & HR",
  ]) {
    await expect(nav.getByRole("link", { name, exact: true })).toBeVisible();
  }

  await expect(nav.getByRole("link", { name: "Public Sector", exact: true })).toHaveCount(0);
  await expect(nav.getByRole("link", { name: "Grants & NGO", exact: true })).toHaveCount(0);
  await nav.getByRole("button", { name: "Specialized / Sector" }).click();
  await expect(nav.getByRole("link", { name: "Public Sector", exact: true })).toBeVisible();
  await expect(nav.getByText("Grants & NGO (Locked)")).toBeVisible();

  await expect(nav.getByRole("link", { name: "Exceptions", exact: true })).toHaveCount(0);
  await nav.getByRole("button", { name: "Governance & Audit" }).click();
  await expect(nav.getByRole("link", { name: "Exceptions", exact: true })).toBeVisible();
  await expect(nav.getByRole("link", { name: "Governance & Approvals", exact: true })).toBeVisible();
  await expect(nav.getByRole("link", { name: "Audit Workspace", exact: true })).toBeVisible();

  await expect(nav.getByRole("link", { name: "Integrations & Jobs", exact: true })).toHaveCount(0);
  await nav.getByRole("button", { name: "System & Admin" }).click();
  await expect(nav.getByRole("link", { name: "Integrations & Jobs", exact: true })).toBeVisible();
  await expect(nav.getByRole("link", { name: "Organisation & Licensing", exact: true })).toBeVisible();

  await page.keyboard.press("Control+k");
  const quickJump = page.getByRole("searchbox", { name: "Find a module" });
  await expect(quickJump).toBeFocused();
  await quickJump.fill("audit");
  await expect(nav.getByRole("link", { name: "Audit Workspace", exact: true })).toBeVisible();
  await expect(nav.getByRole("link", { name: "General Ledger", exact: true })).toHaveCount(0);
  await quickJump.press("Escape");
  await expect(quickJump).toHaveValue("");
});

test("sector navigation remains visible but locked when the tenant plan does not license those modules", async ({ page }) => {
  await installNavigationSession(page, ["gl", "reports"], "NON_PROFIT");
  await page.setViewportSize({ width: 1440, height: 900 });
  const subscriptionLoaded = page.waitForResponse((response) => response.url().includes("/organisation/subscription"));
  const profileLoaded = page.waitForResponse((response) => response.url().includes("/organisation/deployment-profiles"));
  await page.goto("/dashboard");
  await Promise.all([subscriptionLoaded, profileLoaded]);

  const nav = page.getByRole("navigation", { name: "Primary navigation" });
  await expect(nav.getByRole("button", { name: "Specialized / Sector" })).toBeVisible();
  await expect(nav.getByRole("link", { name: "Public Sector", exact: true })).toHaveCount(0);
  await expect(nav.getByRole("link", { name: "Grants & NGO", exact: true })).toHaveCount(0);

  await nav.getByRole("button", { name: "Specialized / Sector" }).click();
  await expect(nav.getByText("Public Sector (Locked)")).toBeVisible();
  await expect(nav.getByText("Grants & NGO (Locked)")).toBeVisible();

  await page.setViewportSize({ width: 390, height: 844 });
  await page.getByRole("button", { name: "Open navigation menu" }).click();
  const mobileNav = page.locator("aside").getByRole("navigation", { name: "Primary navigation" });
  await expect(mobileNav.getByRole("link", { name: "Dashboard", exact: true })).toBeVisible();
  await expect(mobileNav.getByRole("link", { name: "General Ledger", exact: true })).toBeVisible();
  await expect(mobileNav.getByRole("button", { name: "Specialized / Sector" })).toBeVisible();
  await expect(page.locator("aside").getByRole("searchbox", { name: "Find a module" })).toBeVisible();
});

test("NGO deployment profile exposes Grants & NGO only when its tenant plan licenses it", async ({ page }) => {
  await installNavigationSession(page, ["grants"], "NON_PROFIT");
  await page.setViewportSize({ width: 1440, height: 900 });
  await page.goto("/dashboard");

  const nav = page.getByRole("navigation", { name: "Primary navigation" });
  await nav.getByRole("button", { name: "Specialized / Sector" }).click();
  await expect(nav.getByRole("link", { name: "Grants & NGO", exact: true })).toBeVisible();
  await expect(nav.getByText("Public Sector (Locked)")).toBeVisible();
});
