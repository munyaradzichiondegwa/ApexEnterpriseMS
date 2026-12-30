import { expect, test } from "@playwright/test";

const companyId = "d1460000-0000-4000-8000-000000000001";
const userId = "d1460000-0000-4000-8000-000000000002";

test("financial-report readers see the executive dashboard while inaccessible inventory data is marked unavailable", async ({ page }) => {
  const permissions = ["reports.financial.read"];
  await page.addInitScript(({ companyId, userId, permissions }) => {
    localStorage.setItem("apexerp_user", JSON.stringify({
      userId, companyId, email: "dashboard-reader@example.test",
      role: "ReportingReader", functionalCurrency: "USD", permissions, expiresAt: "2027-12-31T23:59:59Z",
    }));
  }, { companyId, userId, permissions });

  const executiveDashboard = {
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

  let financialTrendRequests = 0;
  await page.route("**/backend/api/v1/**", async route => {
    const request = route.request();
    const path = new URL(request.url()).pathname.replace("/backend/api/v1", "");
    if (path === "/reports/financial-trend") financialTrendRequests++;
    if (path === "/auth/refresh") return route.fulfill({ json: {
      accessToken: "dashboard-reader-token", userId, companyId,
      role: "ReportingReader", functionalCurrency: "USD", permissions, expiresAt: "2027-12-31T23:59:59Z",
    }});
    if (path === "/auth/companies") return route.fulfill({ json: [{ id: companyId, name: "Dashboard Test Company", isActive: true }] });
    if (path === "/reports/balance-sheet") return route.fulfill({ json: { totalAssets: 500, totalLiabilities: 200, totalEquity: 300 } });
    if (path === "/reports/income-statement") return route.fulfill({ json: { totalIncome: 150, totalExpense: 90, netProfit: 60 } });
    if (path === "/reports/financial-trend") return route.fulfill({ json: [] });
    if (path === "/reports/dashboard") return route.fulfill({ json: executiveDashboard });
    if (path === "/inventory/items/low-stock") return route.fulfill({ status: 403, json: { error: "Forbidden" } });
    return route.fulfill({ json: [] });
  });

  await page.goto("/dashboard");
  await expect(page.getByRole("heading", { name: "Dashboard" })).toBeVisible();
  await expect(page.getByText("$500.00")).toBeVisible();
  await expect(page.getByRole("heading", { name: "Cash, working capital and control health" })).toBeVisible();
  await expect(page.getByText("Operational cash", { exact: true })).toBeVisible();
  await expect(page.getByText("IAS 7 statement eligibility is assessed separately.", { exact: false })).toBeVisible();
  await expect(page.getByText("Stock data is unavailable to your role or could not be loaded.")).toBeVisible();
  await expect(page.getByText("All stock levels healthy.")).toHaveCount(0);
  await expect(page.getByText("Unavailable", { exact: true })).toHaveCount(1); // Only the unrelated low-stock summary is unavailable.
  await expect(page.getByText("Total Assets")).toBeVisible();
  await expect(page.getByText("$500.00")).toBeVisible();
  await expect(page.getByRole("heading", { name: "Financial performance trend" })).toBeVisible();
  await expect(page.getByRole("heading", { name: "Exception indicators" })).toBeVisible();
  await expect(page.getByRole("heading", { name: "Approval queue" })).toBeVisible();
  await expect(page.getByRole("heading", { name: "Integration and job queue" })).toBeVisible();
  await expect(page.getByRole("heading", { name: "Monthly tax indicators" })).toBeVisible();
  await expect(page.getByRole("link", { name: "Open controls" })).toHaveCount(0);
  await expect(page.getByRole("link", { name: "Cash & Bank" })).toHaveCount(0);
  await expect(page.getByRole("link", { name: "General Ledger" })).toHaveCount(0);
  await expect(page.getByRole("link", { name: "Audit workspace" })).toHaveCount(0);
  await expect(page.getByRole("link", { name: "Open checklist" })).toHaveCount(0);
  await expect(page.locator('a[href="/integrations"]')).toHaveCount(0);
  expect(financialTrendRequests).toBeGreaterThan(0);
});

test("users without financial-report access receive an explicit permission explanation and controls-only dashboard", async ({ page }) => {
  const permissions = ["controls.read"];
  await page.addInitScript(({ companyId, userId, permissions }) => {
    localStorage.setItem("apexerp_user", JSON.stringify({
      userId, companyId, email: "controls-reader@example.test",
      role: "ControlsReader", permissions, expiresAt: "2027-12-31T23:59:59Z",
    }));
  }, { companyId, userId, permissions });

  const controlsDashboard = {
    controls: {
      openExceptions: 2, critical: 1, high: 1, overdue: 0, selfTestsFailing: 0,
      unreconciledAreas: 0, pendingJournalApprovals: 0,
      paymentRunsAwaitingAuthorisation: 0, supplierBankChangesPending: 0,
      emergencyAccessUnreviewed: 0,
    },
    periodClose: { period: "2026-12", endDate: "2026-12-31", tasks: 8, done: 5, blocked: 1 },
  };

  let financialTrendRequests = 0;
  await page.route("**/backend/api/v1/**", async route => {
    const request = route.request();
    const path = new URL(request.url()).pathname.replace("/backend/api/v1", "");
    if (path === "/reports/financial-trend") financialTrendRequests++;
    if (path === "/auth/refresh") return route.fulfill({ json: {
      accessToken: "controls-reader-token", userId, companyId,
      role: "ControlsReader", permissions, expiresAt: "2027-12-31T23:59:59Z",
    }});
    if (path === "/auth/companies") return route.fulfill({ json: [{ id: companyId, name: "Dashboard Test Company", isActive: true }] });
    if (path === "/controls/dashboard") return route.fulfill({ json: controlsDashboard });
    if (path === "/reports/balance-sheet" || path === "/reports/income-statement" ||
        path === "/reports/financial-trend" || path === "/reports/dashboard" ||
        path === "/inventory/items/low-stock") {
      return route.fulfill({ status: 403, json: { error: "Forbidden" } });
    }
    return route.fulfill({ json: [] });
  });

  await page.goto("/dashboard");
  await expect(page.getByRole("heading", { name: "Dashboard" })).toBeVisible();
  await expect(page.getByText("Some financial summary values are hidden because your role does not have reports.financial.read access.")).toBeVisible();
  await expect(page.getByRole("heading", { name: "Control health" })).toBeVisible();
  await expect(page.getByRole("heading", { name: "Exception severity" })).toBeVisible();
  await expect(page.getByRole("heading", { name: "Approval queue" })).toBeVisible();
  await expect(page.getByText("2", { exact: true }).first()).toBeVisible();
  await expect(page.getByRole("heading", { name: "Cash, working capital and control health" })).toHaveCount(0);
  await expect(page.getByText("Could not reach the ApexERP API. Make sure the backend is running.")).toHaveCount(0);
  await expect(page.getByRole("link", { name: "Cash & Bank" })).toHaveCount(0);
  await expect(page.getByRole("link", { name: "General Ledger" })).toHaveCount(0);
  await expect(page.getByRole("link", { name: "Audit workspace", exact: true })).toBeVisible();
  await expect(page.getByRole("link", { name: "Open checklist" })).toBeVisible();
});
