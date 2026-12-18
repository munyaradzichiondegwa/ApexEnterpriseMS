import { expect, test, type Page } from "@playwright/test";

const companyId = "b0f3a7aa-4a1c-4c4d-9d4f-4d8e9f3f0001";
const reconciliation = {
  isReconciled: false,
  checks: [
    { code: "TB-001", description: "Trial balance debits equal credits", difference: 0, passed: true, evidence: "Posted and reversed journal-line balances at the reporting date." },
    { code: "BS-004", description: "Accounting equation", difference: 125.5, passed: false, evidence: "Assets equal liabilities plus equity." },
    { code: "CF-006", description: "Cash-flow classification exceptions", difference: 1, passed: false, evidence: "Journal J-1 has no cash-flow category." },
  ],
};

async function prepareReportingUser(page: Page) {
  await page.addInitScript(({ companyId }) => {
    localStorage.setItem("apexerp_user", JSON.stringify({
      userId: "e9fcaef2-6c4c-4d80-8c84-4dfbc49b0001",
      companyId,
      email: "reporting-reviewer@example.test",
      role: "ReportingReviewer",
      permissions: ["reports.financial.read"],
      expiresAt: "2027-12-31T23:59:59Z",
    }));
  }, { companyId });

  await page.route("**/backend/api/v1/**", async (route) => {
    const request = route.request();
    const url = new URL(request.url());
    const path = url.pathname.replace("/backend/api/v1", "");

    if (path === "/auth/refresh" && request.method() === "POST") {
      return route.fulfill({ json: {
        accessToken: "reporting-e2e-access-token",
        userId: "e9fcaef2-6c4c-4d80-8c84-4dfbc49b0001",
        companyId,
        role: "ReportingReviewer",
        permissions: ["reports.financial.read"],
        expiresAt: "2027-12-31T23:59:59Z",
      }});
    }
    if (path === "/auth/companies") return route.fulfill({ json: [{ id: companyId, name: "Reporting Test Company", isActive: true }] });
    if (path === "/reports/context") return route.fulfill({ json: {
      companyId,
      companyName: "Reporting Test Company",
      jurisdictionCode: "ZW",
      reportingFramework: "IFRS",
      frameworkConfigurationStatus: "Configured",
      standardSetEdition: "2026 issued standards",
      frameworkCoverageStatus: "partial",
      frameworkComplianceStatus: "Not certified",
      accountingBasis: "Accrual",
      functionalCurrency: "USD",
      fiscalYearStartMonth: 1,
    }});
    if (path === "/reports/balance-sheet") return route.fulfill({ json: {
      assets: [], liabilities: [], equity: [], totalAssets: 100, totalLiabilities: 30, totalEquity: 70,
    }});
    if (path === "/reports/full-statement-pack") return route.fulfill({ json: {
      periodStart: "2026-01-01T00:00:00",
      periodEnd: "2026-12-31T00:00:00",
      reconciliation,
    }});
    return route.fulfill({ json: [] });
  });
}

test("authenticated reporting user can inspect GL reconciliation exceptions", async ({ page }) => {
  await prepareReportingUser(page);
  await page.goto("/reports");

  await page.getByRole("button", { name: "Statement Reconciliation", exact: true }).click();

  await expect(page.getByRole("heading", { name: "Financial statement reconciliation" })).toBeVisible();
  await expect(page.getByRole("status")).toContainText("Reconciliation exceptions detected");
  await expect(page.getByRole("cell", { name: "TB-001" })).toBeVisible();
  await expect(page.getByRole("cell", { name: "BS-004" })).toBeVisible();
  await expect(page.getByText("Journal J-1 has no cash-flow category.")).toBeVisible();

  await expect(page.getByRole("button", { name: "Export CSV" })).toHaveCount(0);
  await expect(page.getByRole("button", { name: "Full Pack PDF" })).toHaveCount(0);
  await expect(page.getByRole("button", { name: "Full Pack Excel" })).toHaveCount(0);
});

test("reporting date filters reject a reversed period before refresh", async ({ page }) => {
  await prepareReportingUser(page);
  await page.goto("/reports");

  const dates = page.locator('input[type="date"]');
  await dates.nth(0).fill("2026-12-31");
  await dates.nth(1).fill("2026-01-01");

  await expect(page.getByRole("button", { name: "Refresh" })).toBeDisabled();
});
