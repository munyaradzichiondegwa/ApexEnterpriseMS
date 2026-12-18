import { expect, test, type Page } from "@playwright/test";

const companyId = "b0f3a7aa-4a1c-4c4d-9d4f-4d8e9f3f0001";

async function prepareGroupReviewer(page: Page) {
  await page.addInitScript(({ companyId }) => {
    localStorage.setItem("apexerp_user", JSON.stringify({
      userId: "e9fcaef2-6c4c-4d80-8c84-4dfbc49b0001",
      companyId,
      email: "group-reviewer@example.test",
      role: "GroupReviewer",
      permissions: ["group.consolidation.read"],
      expiresAt: "2027-12-31T23:59:59Z",
    }));
  }, { companyId });

  let comparativeUrl = "";
  let comparativeIncomeUrl = "";
  let cashFlowUrl = "";
  await page.route("**/backend/api/v1/**", async route => {
    const request = route.request();
    const url = new URL(request.url());
    const path = url.pathname.replace("/backend/api/v1", "");
    if (path === "/auth/refresh" && request.method() === "POST") {
      return route.fulfill({ json: {
        accessToken: "group-e2e-access-token", userId: "e9fcaef2-6c4c-4d80-8c84-4dfbc49b0001",
        companyId, role: "GroupReviewer", permissions: ["group.consolidation.read"],
        expiresAt: "2027-12-31T23:59:59Z"
      }});
    }
    if (path === "/auth/companies") return route.fulfill({ json: [{ id: companyId, name: "Group Parent", isActive: true }] });
    if (path === "/group/companies") return route.fulfill({ json: [
      { id: companyId, name: "Group Parent", parentCompanyId: null, ownershipPercentage: null }
    ]});
    if (path === "/group/consolidated-statements/comparative") {
      comparativeUrl = request.url();
      return route.fulfill({ json: {
        currentBalanced: true, comparativeBalanced: true,
        current: { groupPresentationCurrency: "USD" },
        comparative: { groupPresentationCurrency: "USD" },
        accountMovements: [
          { code: "1000", name: "Cash", current: 150, comparative: 100, movement: 50 },
          { code: "3000", name: "Retained earnings", current: -150, comparative: -100, movement: -50 }
        ]
      }});
    }
    if (path === "/group/consolidated-cash-flow-statement") {
      cashFlowUrl = request.url();
      return route.fulfill({ json: {
        periodStart: "2026-01-01", periodEnd: "2026-01-31", presentationCurrency: "USD",
        operatingActivities: [{ description: "CASH-001", amount: 95, companyId }],
        netCashFromOperating: 95, investingActivities: [], netCashFromInvesting: 0,
        financingActivities: [], netCashFromFinancing: 0, unclassifiedCashMovement: 0,
        netIncreaseInCash: 95, cashAtStart: 40, cashAtEnd: 142.5, fxEffectOnCash: 7.5,
        reconciliationDifference: 0, nonCashInvestingAndFinancing: [],
        classificationExceptions: [], intercompanyCashEliminations: [],
        rateEvidence: [{ companyId, companyName: "EUR Subsidiary", fromCurrency: "EUR", toCurrency: "USD",
          effectiveDate: "2026-01-15", rateDate: "2026-01-15", appliedRate: 1.5, sourceReference: "FX-CASH-0115" }]
      }});
    }
    if (path === "/group/consolidated-income-statement/comparative") {
      comparativeIncomeUrl = request.url();
      return route.fulfill({ json: {
        presentationCurrency: "USD",
        current: { periodStart: "2026-12-01", periodEnd: "2026-12-31" },
        comparative: { periodStart: "2025-12-01", periodEnd: "2025-12-31" },
        accountMovements: [{ code: "4000", name: "Sales", type: 1, current: 120, comparative: 100, movement: 20 }],
        revenueMovement: 20, expenseMovement: 5, netProfitMovement: 15
      }});
    }
    if (path === "/group/consolidated-income-statement") return route.fulfill({ json: {
      periodStart: "2026-01-01", periodEnd: "2026-12-18", presentationCurrency: "USD",
      totalRevenue: 0, totalExpenses: 0, netProfit: 0, nonControllingInterestShare: 0,
      profitAttributableToOwners: 0, exceptions: [], rateEvidence: [{
        companyId: "b0f3a7aa-4a1c-4c4d-9d4f-4d8e9f3f0002", companyName: "EUR Subsidiary",
        fromCurrency: "EUR", toCurrency: "USD", effectiveDate: "2026-01-15",
        rateDate: "2026-01-15", quotedRate: 1.08, appliedRate: 1.08,
        isInverse: false, isManualOverride: false, rateSource: "Approved treasury feed",
        sourceReference: "FX-2026-0115"
      }],
      revenueLines: [{ code: "4000", name: "Intercompany revenue", type: 1, groupAmount: 100, eliminatedAmount: 100, consolidatedAmount: 0 }],
      expenseLines: [{ code: "5000", name: "Intercompany expense", type: 2, groupAmount: 100, eliminatedAmount: 100, consolidatedAmount: 0 }]
    }});
    return route.fulfill({ json: [] });
  });
  return {
    getComparativeUrl: () => comparativeUrl,
    getComparativeIncomeUrl: () => comparativeIncomeUrl,
    getCashFlowUrl: () => cashFlowUrl
  };
}

test("authenticated group reviewer can run a comparative consolidated position report", async ({ page }) => {
  const api = await prepareGroupReviewer(page);
  await page.goto("/group");
  await page.getByRole("button", { name: "Consolidated Statements", exact: true }).click();

  const dates = page.locator('input[type="date"]');
  await dates.nth(0).fill("2026-12-31");
  await dates.nth(1).fill("2025-12-31");
  await page.getByRole("button", { name: "Run comparative consolidation" }).click();

  await expect(page.getByRole("heading", { name: "Comparative consolidated statement of financial position" })).toBeVisible();
  await expect(page.getByText("Both periods reconciled")).toBeVisible();
  await expect(page.getByText("1000 — Cash")).toBeVisible();
  await expect(page.getByText("50.00", { exact: true })).toBeVisible();
  await expect.poll(api.getComparativeUrl).toContain("currentAsOf=2026-12-31");
  await expect.poll(api.getComparativeUrl).toContain("comparativeAsOf=2025-12-31");
});

test("authenticated group reviewer can review translated consolidated profit or loss", async ({ page }) => {
  await prepareGroupReviewer(page);
  await page.goto("/group");
  await page.getByRole("button", { name: "Consolidated Statements", exact: true }).click();
  await page.getByRole("button", { name: "Run consolidated profit or loss" }).click();

  await expect(page.getByRole("heading", { name: "Consolidated statement of profit or loss" })).toBeVisible();
  await expect(page.getByText("Intercompany revenue")).toBeVisible();
  await expect(page.getByText("Intercompany expense")).toBeVisible();
  await expect(page.getByText(/2026-01-01 to 2026-12-18.*USD/)).toBeVisible();
  await expect(page.getByText("Foreign-exchange translation evidence (1)")).toBeVisible();
  await page.getByText("Foreign-exchange translation evidence (1)").click();
  await expect(page.getByText("Approved treasury feed")).toBeVisible();
  await expect(page.getByText("FX-2026-0115")).toBeVisible();
});


test("authenticated group reviewer can run comparative consolidated profit or loss", async ({ page }) => {
  const api = await prepareGroupReviewer(page);
  await page.goto("/group");
  await page.getByRole("button", { name: "Consolidated Statements", exact: true }).click();

  const dates = page.locator('input[type="date"]');
  await dates.nth(2).fill("2026-01-01");
  await dates.nth(3).fill("2026-01-31");
  await dates.nth(4).fill("2025-01-01");
  await dates.nth(5).fill("2025-01-31");
  await page.getByRole("button", { name: "Run comparative profit-or-loss bridge" }).click();

  await expect(page.getByRole("heading", { name: "Comparative consolidated profit or loss" })).toBeVisible();
  await expect(page.getByText("4000 — Sales")).toBeVisible();
  const salesMovementRow = page.getByRole("row").filter({ hasText: "4000 — Sales" });
  await expect(salesMovementRow.getByText("20.00", { exact: true })).toBeVisible();
  await expect.poll(api.getComparativeIncomeUrl).toContain("currentFrom=2026-01-01");
  await expect.poll(api.getComparativeIncomeUrl).toContain("comparativeTo=2025-01-31");
});


test("authenticated group reviewer can inspect transaction-date translated consolidated cash flows", async ({ page }) => {
  const api = await prepareGroupReviewer(page);
  await page.goto("/group");
  await page.getByRole("button", { name: "Consolidated Statements", exact: true }).click();
  await page.locator('input[type="date"]').nth(2).fill("2026-01-01");
  await page.locator('input[type="date"]').nth(3).fill("2026-01-31");
  await page.getByRole("button", { name: "Run consolidated cash flow" }).click();

  await expect(page.getByRole("heading", { name: "Consolidated statement of cash flows" })).toBeVisible();
  await expect(page.getByText("CASH-001")).toBeVisible();
  await expect(page.getByText("Effect of exchange-rate changes on cash")).toBeVisible();
  await expect(page.getByText("7.50", { exact: true })).toBeVisible();
  await expect.poll(api.getCashFlowUrl).toContain("from=2026-01-01");
  await expect.poll(api.getCashFlowUrl).toContain("to=2026-01-31");
});
