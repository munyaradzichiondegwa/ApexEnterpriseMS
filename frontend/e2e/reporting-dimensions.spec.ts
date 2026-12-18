import { expect, test, type Page } from "@playwright/test";

const companyId = "b0f3a7aa-4a1c-4c4d-9d4f-4d8e9f3f0001";
const branchId = "b1f3a7aa-4a1c-4c4d-9d4f-4d8e9f3f0002";

async function prepareReportingDimensionBrowser(page: Page, permissions: string[]) {
  await page.addInitScript(({ companyId, permissions }) => {
    localStorage.setItem("apexerp_user", JSON.stringify({
      userId: "e9fcaef2-6c4c-4d80-8c84-4dfbc49b0001",
      companyId,
      email: "reporting-dimensions@example.test",
      role: "ReportingReviewer",
      permissions,
      expiresAt: "2027-12-31T23:59:59Z",
    }));
  }, { companyId, permissions });

  let drilldownRequests = 0;
  await page.route("**/backend/api/v1/**", async (route) => {
    const request = route.request();
    const url = new URL(request.url());
    const path = url.pathname.replace("/backend/api/v1", "");

    if (path === "/auth/refresh" && request.method() === "POST") {
      return route.fulfill({ json: {
        accessToken: "reporting-dimensions-e2e-token",
        userId: "e9fcaef2-6c4c-4d80-8c84-4dfbc49b0001",
        companyId,
        role: "ReportingReviewer",
        permissions,
        expiresAt: "2027-12-31T23:59:59Z",
      }});
    }
    if (path === "/auth/companies") {
      return route.fulfill({ json: [{ id: companyId, name: "Reporting Dimension Test Company", isActive: true }] });
    }
    if (path === "/reports/context") {
      return route.fulfill({ json: {
        companyName: "Reporting Dimension Test Company",
        reportingFramework: "IFRS",
        jurisdictionCode: "ZW",
        accountingBasis: "Accrual",
        functionalCurrency: "USD",
      }});
    }
    if (path === "/reports/balance-sheet") {
      return route.fulfill({ json: {
        assets: [], liabilities: [], equity: [],
        totalAssets: 0, totalLiabilities: 0, totalEquity: 0,
      }});
    }
    if (path === `/organisation/companies/${companyId}/branches`) {
      return route.fulfill({ json: [{ id: branchId, code: "HAR", name: "Harare Branch", isActive: true }] });
    }
    if (path === `/organisation/companies/${companyId}/cost-centres`) {
      return route.fulfill({ json: [{ id: "c1f3a7aa-4a1c-4c4d-9d4f-4d8e9f3f0003", code: "CC-HAR", name: "Harare Operations", branchId, isActive: true }] });
    }
    if (path === `/organisation/companies/${companyId}/segments`) {
      return route.fulfill({ json: [] });
    }
    if (path === "/public-sector/fund-centres") {
      return route.fulfill({ json: [] });
    }
    if (path === "/grants") {
      return route.fulfill({ json: [] });
    }
    if (path.startsWith(`/reports/dimensions/branch/${branchId}`) && request.method() === "GET") {
      drilldownRequests += 1;
      return route.fulfill({ json: {
        dimensionType: "branch",
        dimensionId: branchId,
        periodStart: "2026-01-01T00:00:00",
        periodEnd: "2026-12-31T00:00:00",
        functionalCurrency: "USD",
        totalDebit: 100,
        totalCredit: 100,
        totalNet: 0,
        rows: [{
          month: "2026-01-01T00:00:00",
          accountId: "50000000-0000-4000-8000-000000000001",
          accountCode: "5000",
          accountName: "Operating expenses",
          journalSource: "Manual",
          currency: "USD",
          debit: 100,
          credit: 100,
          net: 0,
          journalCount: 1,
          lineCount: 2,
        }],
      }});
    }
    return route.fulfill({ json: [] });
  });
  return { getDrilldownRequests: () => drilldownRequests };
}

test("authenticated reporting users can drill into posted GL by company branch and export the result", async ({ page }) => {
  const api = await prepareReportingDimensionBrowser(page, [
    "reports.financial.read", "reports.export",
  ]);
  await page.goto("/reports");
  await page.getByRole("button", { name: "Dimension Drill-down", exact: true }).click();

  await expect(page.getByLabel("Reporting dimension")).toBeVisible();
  await page.getByLabel("Dimension", { exact: true }).selectOption("branch");
  await page.getByLabel("Reporting dimension").selectOption(branchId);
  await page.getByRole("button", { name: "Run ledger drill-down" }).click();

  await expect(page.getByRole("heading", { name: "Monthly posted-ledger detail" })).toBeVisible();
  await expect(page.getByText("5000", { exact: true })).toBeVisible();
  await expect(page.getByText("Operating expenses", { exact: true })).toBeVisible();
  await expect(page.getByLabel("Reporting dimension")).toHaveValue(branchId);
  await expect.poll(api.getDrilldownRequests).toBe(1);

  const download = page.waitForEvent("download");
  await page.getByRole("button", { name: "Export CSV" }).click();
  await expect(download).resolves.toBeTruthy();
});

test("reporting users without financial-read permission cannot run dimension drill-down", async ({ page }) => {
  await prepareReportingDimensionBrowser(page, ["reports.export"]);
  await page.goto("/reports");
  await page.getByRole("button", { name: "Dimension Drill-down", exact: true }).click();
  await expect(page.getByRole("button", { name: "Run ledger drill-down" })).toBeDisabled();
});
