import { expect, test, type Page } from "@playwright/test";

const companyId = "b0f3a7aa-4a1c-4c4d-9d4f-4d8e9f3f0001";
const snapshotHash = "c".repeat(64);

const bridge = {
  companyId,
  comparativePeriodStart: "2025-01-01T00:00:00",
  comparativePeriodEnd: "2025-12-31T00:00:00",
  currentPeriodStart: "2026-01-01T00:00:00",
  currentPeriodEnd: "2026-12-31T00:00:00",
  originallyReported: { basis: "Function", presentationLines: [{ line: "Administrative expenses", amount: 20 }] },
  restatedUnderCurrentPolicy: { basis: "Nature", presentationLines: [{ line: "Employee benefits", amount: 20 }] },
  lineAdjustments: [{ line: "Administrative expenses", originallyReported: 20, restated: 0, movement: -20 }],
  sourceFingerprint: "a".repeat(64),
  generatedAtUtc: "2026-12-10T10:00:00Z",
  complete: true,
  status: "Comparative presentation is complete and reconciled.",
};

const statementPack = {
  currentPeriod: { from: "2026-01-01T00:00:00", to: "2026-12-31T00:00:00" },
  comparativePeriod: { from: "2025-01-01T00:00:00", to: "2025-12-31T00:00:00" },
  current: {
    incomeStatement: { totalIncome: 100, totalExpense: 50, netProfit: 50, totalOci: 0, totalComprehensiveIncome: 50 },
    balanceSheet: { totalAssets: 100, totalLiabilities: 30, totalEquity: 70 },
    statementOfChangesInEquity: { totalClosing: 70 },
    cashFlowStatement: { netCashFromOperating: 10, netCashFromInvesting: -2, netCashFromFinancing: 0, cashAtEnd: 20 },
  },
  comparative: {
    incomeStatement: { totalIncome: 90, totalExpense: 45, netProfit: 45, totalOci: 0, totalComprehensiveIncome: 45 },
    balanceSheet: { totalAssets: 90, totalLiabilities: 25, totalEquity: 65 },
    statementOfChangesInEquity: { totalClosing: 65 },
    cashFlowStatement: { netCashFromOperating: 8, netCashFromInvesting: -1, netCashFromFinancing: 0, cashAtEnd: 18 },
  },
  ifrs18OperatingExpenseComparativeBridge: bridge,
  ifrs18ProfitOrLossComparativeBridge: {
    companyId,
    comparativePeriodStart: "2025-01-01T00:00:00",
    comparativePeriodEnd: "2025-12-31T00:00:00",
    currentPeriodStart: "2026-01-01T00:00:00",
    currentPeriodEnd: "2026-12-31T00:00:00",
    originallyReported: {
      operatingProfitOrLoss: -30,
      categories: [{ category: "Investing", amount: 100 }, { category: "Operating", amount: -30 }],
    },
    restatedUnderCurrentPolicy: {
      operatingProfitOrLoss: 70,
      categories: [{ category: "Operating", amount: 70 }, { category: "Investing", amount: 0 }],
    },
    categoryAdjustments: [
      { category: "Operating", originallyReported: -30, restated: 70, movement: 100 },
      { category: "Investing", originallyReported: 100, restated: 0, movement: -100 },
    ],
    accountLineAdjustments: [{
      accountId: "41000000-0000-4000-8000-000000000001",
      accountCode: "4100",
      accountName: "Investment income",
      originallyReportedCategory: "Investing",
      restatedCategory: "Operating",
      originallyReported: 100,
      restated: 100,
      movement: 0,
    }],
    sourceFingerprint: "b".repeat(64),
    generatedAtUtc: "2026-12-10T10:00:00Z",
    complete: true,
    status: "Comparative profit-or-loss category reclassification is complete and reconciled.",
  },
};

async function prepareAuthenticatedBrowser(page: Page, permissions: string[]) {
  await page.addInitScript(({ companyId, permissions }) => {
    localStorage.setItem("apexerp_user", JSON.stringify({
      userId: "e9fcaef2-6c4c-4d80-8c84-4dfbc49b0001",
      companyId,
      email: "ifrs18-e2e@example.test",
      role: "ReportingReviewer",
      permissions,
      expiresAt: "2027-12-31T23:59:59Z",
    }));
  }, { companyId, permissions });

  let sealed: any = null;
  let comparativeExportUrl = "";
  let activityProfiles: any[] = [];
  let primaryRows: any[] = [
    { accountId: "41000000-0000-4000-8000-000000000001", accountCode: "4100", accountName: "Investment income", accountType: "Income", mappingId: null, category: null, mappingStatus: null, businessActivityProfileId: null, rationale: null, effectiveFrom: null, effectiveTo: null, approvedBy: null },
    { accountId: "51000000-0000-4000-8000-000000000001", accountCode: "5100", accountName: "Operating expenses", accountType: "Expense", mappingId: null, category: null, mappingStatus: null, businessActivityProfileId: null, rationale: null, effectiveFrom: null, effectiveTo: null, approvedBy: null },
  ];
  let savedPrimaryMapping: any = null;
  await page.route("**/backend/api/v1/**", async (route) => {
    const request = route.request();
    const url = new URL(request.url());
    const path = url.pathname.replace("/backend/api/v1", "");

    if (path === "/auth/refresh" && request.method() === "POST") {
      return route.fulfill({ json: {
        accessToken: "ifrs18-e2e-access-token",
        userId: "e9fcaef2-6c4c-4d80-8c84-4dfbc49b0001",
        companyId,
        role: "ReportingReviewer",
        permissions,
        expiresAt: "2027-12-31T23:59:59Z",
      }});
    }
    if (path === "/auth/companies") return route.fulfill({ json: [{ id: companyId, name: "IFRS 18 Test Company", isActive: true }] });
    if (path === "/reports/context") return route.fulfill({ json: {
      companyName: "IFRS 18 Test Company", reportingFramework: "IFRS", jurisdictionCode: "ZW",
      accountingBasis: "Accrual", functionalCurrency: "USD",
    }});
    if (path === "/reports/balance-sheet") return route.fulfill({ json: {
      assets: [], liabilities: [], equity: [], totalAssets: 100, totalLiabilities: 30, totalEquity: 70,
    }});
    if (path === "/reports/comparative-statement-pack" && request.method() === "GET") {
      return route.fulfill({ json: statementPack });
    }
    if (path === "/reports/ifrs18/presentation-mappings" && request.method() === "GET") {
      return route.fulfill({ json: primaryRows });
    }
    if (path === "/reports/ifrs18/presentation-mappings" && request.method() === "PUT") {
      savedPrimaryMapping = request.postDataJSON();
      primaryRows = primaryRows.map(account => savedPrimaryMapping.mappings[account.accountId] ? {
        ...account, mappingId: "a2222222-2222-4222-8222-222222222222",
        category: savedPrimaryMapping.mappings[account.accountId],
        mappingStatus: "Draft", businessActivityProfileId: savedPrimaryMapping.businessActivityProfileId,
        rationale: savedPrimaryMapping.rationale, effectiveFrom: savedPrimaryMapping.effectiveFrom,
        effectiveTo: savedPrimaryMapping.effectiveTo
      } : account);
      return route.fulfill({ json: primaryRows });
    }
    if (path === "/reports/ifrs18/presentation-mappings/approve" && request.method() === "POST") {
      primaryRows = primaryRows.map(account => account.mappingId === request.postDataJSON().mappingId
        ? { ...account, mappingStatus: "Approved", approvedBy: "independent-approver" } : account);
      return route.fulfill({ json: primaryRows.find(x => x.mappingId === request.postDataJSON().mappingId) });
    }
    if (path === "/reports/ifrs18/business-activities" && request.method() === "GET") {
      return route.fulfill({ json: activityProfiles });
    }
    if (path === "/reports/ifrs18/business-activities" && request.method() === "PUT") {
      activityProfiles = [{
        id: "a1111111-1111-4111-8111-111111111111", ...request.postDataJSON(),
        status: "Draft", preparedBy: "preparer", approvedBy: null, approvedAt: null
      }];
      return route.fulfill({ json: activityProfiles[0] });
    }
    if (path === "/reports/ifrs18/business-activities/approve" && request.method() === "POST") {
      activityProfiles = activityProfiles.map(profile => profile.id === request.postDataJSON().profileId
        ? { ...profile, status: "Approved", approvedBy: "independent-approver", approvedAt: "2026-12-14T12:00:00Z" } : profile);
      return route.fulfill({ json: activityProfiles[0] });
    }
    if (path === "/reports/ifrs18/operating-expense-mappings" && request.method() === "GET") {
      return route.fulfill({ json: [] });
    }
    if (path === "/reports/ifrs18/operating-expense-policies" && request.method() === "GET") {
      return route.fulfill({ json: [] });
    }
    if (path === "/reports/ifrs18/operating-expense-disclosure-snapshots" && request.method() === "GET") {
      return route.fulfill({ json: sealed ? [sealed] : [] });
    }
    if (path === "/reports/ifrs18/operating-expense-disclosure-snapshots" && request.method() === "POST") {
      sealed = {
        snapshotId: "9c1a3a6b-2e3a-4e54-9e5f-0a6d2e6b0001",
        companyId,
        createdBy: "e9fcaef2-6c4c-4d80-8c84-4dfbc49b0001",
        createdAtUtc: "2026-12-10T10:15:00Z",
        comparativeBridge: bridge,
        profitOrLossComparativeBridge: statementPack.ifrs18ProfitOrLossComparativeBridge,
        snapshotHash,
      };
      return route.fulfill({ json: sealed });
    }
    if (path === "/reports/comparative-statement-pack.pdf" || path === "/reports/comparative-statement-pack.xlsx") {
      comparativeExportUrl = request.url();
      return route.fulfill({
        status: 200,
        headers: { "content-type": path.endsWith(".pdf") ? "application/pdf" : "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" },
        body: "ApexERP comparative report test fixture",
      });
    }
    return route.fulfill({ json: [] });
  });
  return {
    getExportUrl: () => comparativeExportUrl,
    getSavedPrimaryMapping: () => savedPrimaryMapping,
  };
}

test("seals, lists, reopens and exports the same IFRS 18 comparative snapshot", async ({ page }) => {
  const api = await prepareAuthenticatedBrowser(page, [
    "reports.financial.read", "reports.disclosures.manage", "reports.export",
  ]);
  await page.goto("/reports");
  await page.getByRole("button", { name: "Comparative Pack", exact: true }).click();

  await expect(page.getByRole("heading", { name: "Comparative financial statement summary" })).toBeVisible();
  await expect(page.getByRole("heading", { name: "IFRS 18 operating-expense comparative presentation" })).toBeVisible();
  await expect(page.getByRole("heading", { name: "IFRS 18 profit-or-loss comparative presentation" })).toBeVisible();
  await expect(page.getByText("Source fingerprint: " + bridge.sourceFingerprint)).toBeVisible();
  await expect(page.getByText("Source fingerprint: " + statementPack.ifrs18ProfitOrLossComparativeBridge.sourceFingerprint)).toBeVisible();

  await page.getByRole("button", { name: "Seal immutable disclosure snapshot" }).click();
  await expect(page.getByRole("button", { name: "Disclosure snapshot sealed" })).toBeVisible();
  await expect(page.getByText("Snapshot hash: " + snapshotHash)).toBeVisible();
  await expect(page.getByText("Source fingerprint: " + statementPack.ifrs18ProfitOrLossComparativeBridge.sourceFingerprint)).toBeVisible();
  await expect(page.getByRole("heading", { name: "Saved IFRS 18 disclosure snapshots" })).toBeVisible();

  await page.getByRole("button", { name: "Comparative Pack PDF" }).click();
  await expect.poll(api.getExportUrl).toContain(".pdf?");
  await expect.poll(api.getExportUrl).toContain("snapshotHash=" + snapshotHash);

  await page.getByRole("button", { name: "Comparative Pack Excel" }).click();
  await expect.poll(api.getExportUrl).toContain(".xlsx?");
  await expect.poll(api.getExportUrl).toContain("snapshotHash=" + snapshotHash);

  await page.getByRole("button", { name: "Open snapshot" }).click();
  await expect(page.getByText("Snapshot hash: " + snapshotHash)).toBeVisible();
  await expect(page.getByRole("heading", { name: "IFRS 18 operating-expense comparative presentation" })).toBeVisible();
});

test("read-only reporting users cannot seal snapshots or access export controls", async ({ page }) => {
  await prepareAuthenticatedBrowser(page, ["reports.financial.read"]);
  await page.goto("/reports");
  await page.getByRole("button", { name: "Comparative Pack", exact: true }).click();

  await expect(page.getByRole("heading", { name: "IFRS 18 operating-expense comparative presentation" })).toBeVisible();
  await expect(page.getByRole("heading", { name: "IFRS 18 profit-or-loss comparative presentation" })).toBeVisible();
  await expect(page.getByRole("button", { name: "Seal immutable disclosure snapshot" })).toHaveCount(0);
  await expect(page.getByRole("button", { name: "Export CSV" })).toHaveCount(0);
  await expect(page.getByRole("button", { name: "Comparative Pack PDF" })).toHaveCount(0);
  await expect(page.getByRole("button", { name: "Comparative Pack Excel" })).toHaveCount(0);
});


test("prepares and approves IFRS 18 activity assessments and profile-linked P&L mappings", async ({ page }) => {
  const api = await prepareAuthenticatedBrowser(page, [
    "reports.financial.read", "reports.disclosures.manage",
  ]);
  await page.goto("/reports/ifrs18-expenses");

  await expect(page.getByRole("heading", { name: "IFRS 18 Reporting Configuration" })).toBeVisible();
  await page.getByLabel("Does the entity invest in assets as a main business activity?").selectOption("yes");
  await page.getByLabel("Does the entity provide financing to customers as a main business activity?").selectOption("no");
  await page.getByLabel("Investment activity rationale").fill("The entity's approved strategy is to invest in income-generating assets.");
  await page.getByLabel("Investment activity evidence references").fill("Board strategy minute 2027-01");
  await page.getByLabel("Financing activity rationale").fill("The entity does not provide financing to customers as a main business activity.");
  await page.getByRole("button", { name: "Save assessment draft" }).click();
  await expect(page.getByText("Draft", { exact: true })).toBeVisible();

  await page.getByRole("button", { name: "Approve", exact: true }).click();
  const profileId = "a1111111-1111-4111-8111-111111111111";
  await page.getByLabel("Link these mappings to an approved main-business-activity assessment").selectOption(profileId);
  await page.getByRole("row").filter({ hasText: "4100" }).getByRole("combobox").selectOption("Investing");
  await page.getByLabel("Classification rationale").fill("Investment income is classified as investing under the approved entity assessment.");
  await page.getByRole("button", { name: "Save primary classification drafts" }).click();

  await expect.poll(api.getSavedPrimaryMapping).toMatchObject({
    businessActivityProfileId: profileId,
    mappings: { "41000000-0000-4000-8000-000000000001": "Investing" },
  });
  await page.getByRole("button", { name: "Approve", exact: true }).click();
  await expect(page.getByRole("row").filter({ hasText: "4100" }).getByText("Approved")).toBeVisible();
});
