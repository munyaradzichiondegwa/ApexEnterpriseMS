import { expect, test } from "@playwright/test";

const companyId = "d1480000-0000-4000-8000-000000000001";
const userId = "d1480000-0000-4000-8000-000000000002";

test("top-level navigation presents capabilities under their owning ERP modules", async ({ page }) => {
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

  await page.route("**/backend/api/v1/**", async route => {
    const path = new URL(route.request().url()).pathname.replace("/backend/api/v1", "");
    if (path === "/auth/refresh") return route.fulfill({ json: {
      accessToken: "module-owner-token", userId, companyId,
      role: "ModuleOwner", permissions, expiresAt: "2027-12-31T23:59:59Z",
    }});
    if (path === "/auth/companies") return route.fulfill({ json: [
      { id: companyId, name: "Navigation Test Company", isActive: true },
    ]});
    if (path === "/reports/dashboard") return route.fulfill({ json: dashboard });
    if (path === "/reports/balance-sheet") return route.fulfill({ json: { totalAssets: 500, totalLiabilities: 200 } });
    if (path === "/reports/income-statement") return route.fulfill({ json: { totalIncome: 150, totalExpense: 90, netProfit: 60 } });
    if (path === "/reports/financial-trend") return route.fulfill({ json: [] });
    if (path === "/controls/dashboard") return route.fulfill({ json: {} });
    return route.fulfill({ json: [] });
  });

  await page.setViewportSize({ width: 1440, height: 900 });
  await page.goto("/dashboard");

  for (const name of [
    "General Ledger", "Accounts Receivable", "Accounts Payable",
    "Cash & Bank", "Inventory", "Fixed Assets", "Supply Chain",
    "CRM & Sales", "Projects", "Manufacturing", "Dashboard", "Payroll & HR",
    "ZW Tax Compliance", "Reporting & BI", "Group & Consolidation", "Public Sector",
    "Grants & NGO", "Exceptions", "Period Close", "Audit Workspace",
    "Governance & Approvals", "Integrations & Jobs", "Account Security",
    "Admin & Settings", "Organisation & Licensing",
  ]) {
    await expect(page.getByRole("navigation").getByRole("link", { name, exact: true })).toBeVisible();
  }

  for (const name of [
    "Accounting Automation", "Payables Controls",
    "Receivables Controls", "Sub-ledger Reconciliation",
  ]) {
    await expect(page.getByRole("navigation").getByRole("link", { name, exact: true })).toHaveCount(0);
  }
  // The mobile drawer must expose the same owning modules, not the removed duplicates.
  await page.setViewportSize({ width: 390, height: 844 });
  await page.getByRole("button", { name: "Open navigation menu" }).click();
  const drawer = page.getByRole("navigation");
  await expect(drawer.getByRole("link", { name: "Accounts Payable", exact: true })).toBeVisible();
  await expect(drawer.getByRole("link", { name: "Accounts Receivable", exact: true })).toBeVisible();
  await expect(drawer.getByRole("link", { name: "Payables Controls", exact: true })).toHaveCount(0);
  await page.getByRole("button", { name: "Close navigation menu" }).click();
  await expect(page.getByRole("navigation")).toHaveCount(0);
});
