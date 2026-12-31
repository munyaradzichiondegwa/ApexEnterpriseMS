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

async function prepareReportingUser(page: Page, permissions = ["reports.financial.read"]) {
  await page.addInitScript(({ companyId, permissions }) => {
    localStorage.setItem("apexerp_user", JSON.stringify({
      userId: "e9fcaef2-6c4c-4d80-8c84-4dfbc49b0001",
      companyId,
      email: "reporting-reviewer@example.test",
      role: "ReportingReviewer",
      permissions,
      expiresAt: "2027-12-31T23:59:59Z",
    }));
  }, { companyId, permissions });

  let sealedSnapshot: any = null;
  let fullExportUrl = "";
  let scenarioRequest: any = null;
  let scenarioEndpoint = "";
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
        permissions,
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
    if (path === "/reports/cash-flow-statement") return route.fulfill({ json: {
      periodStart: "2027-01-01T00:00:00", periodEnd: "2027-12-31T00:00:00",
      netProfit: 90, operatingProfitStartingPoint: 50,
      operatingProfitStartingPointLabel: "Operating profit or loss (IFRS 18 / IAS 7)",
      operatingAdjustments: [], netCashFromOperating: 50,
      investingActivities: [], netCashFromInvesting: 0,
      financingActivities: [], netCashFromFinancing: 0,
      netIncreaseInCash: 50, cashAtStart: 100, cashAtEnd: 150,
      reconciliationDifference: 0, fxEffectOnCash: 0,
      nonCashInvestingAndFinancing: [], classificationExceptions: []
    }});
    if (path === "/reports/notes") return route.fulfill({ json: {
      accountingPoliciesNote: "Accrual basis; framework policy evidence remains subject to review.",
      propertyPlantEquipment: [], inventory: [], tradeReceivablesAgeing: [], tradePayablesAgeing: [],
      shareCapital: [], relatedPartyTransactions: [], segmentReporting: [], otherDisclosures: [],
      financingLiabilityMovementStatus: "Opening and closing balances reconcile to the general ledger. Other movements require preparer explanation.",
      financingLiabilityMovements: [{
        accountCode: "2500-LOAN", accountName: "Term loan",
        openingBalance: 0, financingCashFlows: 100, foreignExchangeChanges: 10,
        otherChanges: 5, closingBalance: 115, reconciliationDifference: 0,
        requiresOtherChangeExplanation: true,
        otherChangeSourceReferences: ["IAS7-NONCASH-001 | 2026-09-30 | Assets | LOAN-CAPITALISATION"]
      }]
    }});
    if (path === "/reports/operational-summary") return route.fulfill({ json: {
      asOfDate: "2026-12-18", generatedAtUtc: "2026-12-18T10:00:00Z", functionalCurrency: "USD",
      activeInventoryItems: 0, belowReorderItems: 0, outOfStockItems: 0, inventoryValuationExceptions: 0,
      inventoryValue: 0, fifoInventoryValue: 0, avcoInventoryValue: 0, activeFixedAssets: 0,
      disposedFixedAssets: 0, fixedAssetNetBookValue: 0, pendingPurchaseOrderApprovals: 0,
      approvedProcurementCommitments: [], postedPayroll: [], activeGrants: 0,
      grantAwardsByCurrency: [], grantBudgetsByCurrency: [], grantExpenseInFunctionalCurrency: 0,
      activeProjects: 0, activeProjectBudgets: 0, openWorkOrders: 0, openWorkOrderCost: 0,
      openFundCentres: 0, openAppropriations: 0, bankAccountsAwaitingCertification: 0,
      latestBankReconciliationDifferencesByCurrency: []
    }});
    if (path === "/reports/management-performance") return route.fulfill({ json: {
      current: { from: "2026-01-01", to: "2026-03-31", functionalCurrency: "USD",
        revenue: 100, expenses: 40, netResult: 60, postedJournalCount: 1,
        monthlyTrend: [{ year: 2026, month: 1, revenue: 100, expenses: 40, netResult: 60 }],
        accountBreakdown: [{ accountCode: "4000", accountName: "Revenue", accountType: "Income", amount: 100 },
          { accountCode: "5000", accountName: "Operating expense", accountType: "Expense", amount: 40 }] },
      comparative: { from: "2025-01-01", to: "2025-03-31", functionalCurrency: "USD",
        revenue: 80, expenses: 30, netResult: 50, postedJournalCount: 1,
        monthlyTrend: [], accountBreakdown: [] },
      revenueMovement: 20, expenseMovement: 10, netResultMovement: 10
    }});
    if (path === "/reports/full-statement-pack") return route.fulfill({ json: {
      periodStart: "2026-01-01T00:00:00",
      periodEnd: "2026-12-31T00:00:00",
      reconciliation,
    }});
    if (path === "/reports/full-statement-snapshots" && request.method() === "GET") {
      return route.fulfill({ json: sealedSnapshot ? [{
        snapshotId: sealedSnapshot.snapshotId, companyId, createdBy: "reporting-preparer",
        createdAtUtc: sealedSnapshot.createdAtUtc, periodStart: sealedSnapshot.periodStart,
        periodEnd: sealedSnapshot.periodEnd, snapshotHash: sealedSnapshot.snapshotHash
      }] : [] });
    }
    if (path === "/reports/full-statement-snapshots" && request.method() === "POST") {
      const body = request.postDataJSON();
      sealedSnapshot = {
        snapshotId: "9c1a3a6b-2e3a-4e54-9e5f-0a6d2e6b0002",
        companyId, createdBy: "reporting-preparer",
        createdAtUtc: "2026-12-18T10:15:00Z",
        periodStart: body.from + "T00:00:00",
        periodEnd: body.to + "T00:00:00",
        snapshotHash: "d".repeat(64),
        report: { periodStart: body.from + "T00:00:00", periodEnd: body.to + "T00:00:00",
          reportingContext: {}, statementPack: {}, reconciliation }
      };
      return route.fulfill({ json: sealedSnapshot });
    }
    if (path.startsWith("/reports/full-statement-snapshots/") && path.endsWith("/issuance") && request.method() === "GET") {
      return route.fulfill({ json: {
        snapshotHash: "d".repeat(64), status: "Prepared",
        preparedBy: "reporting-preparer", reviewedBy: null, approvedBy: null, publishedBy: null,
        events: [{
          eventHash: "full-statement-prepared-event-e2e", status: "Prepared",
          occurredAtUtc: "2026-12-18T10:15:00Z", actorId: "reporting-preparer",
          note: "Snapshot prepared for the reporting acceptance test."
        }]
      }});
    }
    if (path.startsWith("/reports/full-statement-snapshots/") && request.method() === "GET") {
      return route.fulfill({ json: sealedSnapshot });
    }
    if (path === "/reports/management-dashboard" && request.method() === "POST") {
      scenarioEndpoint = path;
      scenarioRequest = request.postDataJSON();
      return route.fulfill({ json: {
        companyId,
        performance: {},
        operationalKpis: {},
        dataCoverage: [],
        scenarioAnalysis: {
          companyId, functionalCurrency: "USD",
          actualsPeriodStart: "2026-09-01", actualsPeriodEnd: "2026-11-30",
          actualsMonths: 3, actualRevenue: 300, actualOperatingExpense: 150,
          averageMonthlyRevenue: 100, averageMonthlyOperatingExpense: 50,
          forecastStart: "2026-12-01", horizonMonths: 2,
          basisAndLimitations: "Trailing three-month posted GL baseline; not an approved budget, statistical forecast or complete cash forecast.",
          scenarios: [
            { name: "Baseline", monthlyRevenueGrowthPercent: 0, monthlyExpenseGrowthPercent: 0,
              months: [
                { monthNumber: 1, periodStart: "2026-12-01", projectedRevenue: 100, projectedOperatingExpense: 50, projectedOperatingResult: 50 },
                { monthNumber: 2, periodStart: "2027-01-01", projectedRevenue: 100, projectedOperatingExpense: 50, projectedOperatingResult: 50 }
              ],
              totalProjectedRevenue: 200, totalProjectedOperatingExpense: 100, totalProjectedOperatingResult: 100 },
            { name: "User scenario", monthlyRevenueGrowthPercent: 2, monthlyExpenseGrowthPercent: 1,
              months: [
                { monthNumber: 1, periodStart: "2026-12-01", projectedRevenue: 102, projectedOperatingExpense: 50.5, projectedOperatingResult: 51.5 },
                { monthNumber: 2, periodStart: "2027-01-01", projectedRevenue: 104.04, projectedOperatingExpense: 51.005, projectedOperatingResult: 53.035 }
              ],
              totalProjectedRevenue: 206.04, totalProjectedOperatingExpense: 101.505, totalProjectedOperatingResult: 104.535 }
          ]
        },
        approvedPublicSectorBudget: null,
        approvedGrantBudget: null,
        approvedGrantForecastBudget: null,
        scenarioGrantBudgetComparison: null,
        scenarioPublicSectorBudgetAlignment: null,
        projectGlBridge: null,
        budgetBases: [],
        budgetBasis: "No approved budget scope was requested; no budget is inferred."
      }});
    }
    if (path === "/reports/full-statement-pack.pdf" || path === "/reports/full-statement-pack.xlsx") {
      fullExportUrl = request.url();
      return route.fulfill({ status: 200,
        headers: { "content-type": path.endsWith(".pdf") ? "application/pdf" : "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet" },
        body: "ApexERP sealed statement report fixture" });
    }
    return route.fulfill({ json: [] });
  });
  return {
    getFullExportUrl: () => fullExportUrl,
    getScenarioRequest: () => scenarioRequest,
    getScenarioEndpoint: () => scenarioEndpoint
  };
}

test("authenticated reporting user can inspect GL reconciliation exceptions", async ({ page }) => {
  await prepareReportingUser(page);
  await page.goto("/reports");

  await page.getByRole("button", { name: "Statement Reconciliation", exact: true }).click();

  await expect(page.getByRole("heading", { name: "Financial statement reconciliation" })).toBeVisible();
  await expect(page.getByText("Reconciliation exceptions detected", { exact: false })).toBeVisible();
  await expect(page.getByRole("cell", { name: "TB-001" })).toBeVisible();
  await expect(page.getByRole("cell", { name: "BS-004" })).toBeVisible();
  await expect(page.getByText("Journal J-1 has no cash-flow category.")).toBeVisible();

  await expect(page.getByRole("button", { name: "Export CSV" })).toHaveCount(0);
  await expect(page.getByRole("button", { name: "Full Pack PDF" })).toHaveCount(0);
  await expect(page.getByRole("button", { name: "Full Pack Excel" })).toHaveCount(0);
  await expect(page.getByRole("button", { name: "Seal immutable full statement snapshot" })).toHaveCount(0);
});

test("reporting date filters reject a reversed period before refresh", async ({ page }) => {
  await prepareReportingUser(page);
  await page.goto("/reports");

  const dates = page.locator('input[type="date"]');
  await dates.nth(0).fill("2026-12-31");
  await dates.nth(1).fill("2026-01-01");

  await expect(page.getByRole("button", { name: "Refresh" })).toBeDisabled();
});

test("export-enabled reporting user seals, reopens and exports the same full statement snapshot", async ({ page }) => {
  const api = await prepareReportingUser(page, ["reports.financial.read", "reports.export"]);
  await page.goto("/reports");
  await page.getByRole("button", { name: "Statement Reconciliation", exact: true }).click();

  await expect(page.getByRole("heading", { name: "Financial statement reconciliation" })).toBeVisible();
  await page.getByRole("button", { name: "Seal immutable full statement snapshot" }).click();
  await expect(page.getByRole("button", { name: "Report snapshot sealed" })).toBeVisible();
  await expect(page.getByText("SHA-256: " + "d".repeat(64))).toBeVisible();
  await expect(page.getByRole("heading", { name: "Saved financial statement snapshots" })).toBeVisible();

  await page.getByRole("button", { name: "Full Pack PDF" }).click();
  await expect.poll(api.getFullExportUrl).toContain(".pdf?");
  await expect.poll(api.getFullExportUrl).toContain("snapshotHash=" + "d".repeat(64));

  await page.getByRole("button", { name: "Full Pack Excel" }).click();
  await expect.poll(api.getFullExportUrl).toContain(".xlsx?");
  await expect.poll(api.getFullExportUrl).toContain("snapshotHash=" + "d".repeat(64));

  await page.getByRole("button", { name: "Open snapshot" }).click();
  await expect(page.getByText("SHA-256: " + "d".repeat(64))).toBeVisible();
  await expect(page.getByText("Reconciliation exceptions detected", { exact: false })).toBeVisible();
});

test("authenticated reporting user can review comparative management performance from the GL", async ({ page }) => {
  await prepareReportingUser(page);
  await page.goto("/reports");
  await page.getByRole("button", { name: "Operational Analytics", exact: true }).click();

  await expect(page.getByRole("heading", { name: "Management financial performance" })).toBeVisible();
  await expect(page.getByText("Net result", { exact: true })).toBeVisible();
  await expect(page.getByText("60.00", { exact: true }).first()).toBeVisible();
  await expect(page.getByText("50.00", { exact: true })).toBeVisible();
  await expect(page.getByText("4000 — Revenue")).toBeVisible();
  await expect(page.getByText("5000 — Operating expense")).toBeVisible();
});


test("authenticated reporting user can run transparent management scenarios from posted GL actuals", async ({ page }) => {
  const api = await prepareReportingUser(page);
  await page.goto("/reports");
  await page.getByRole("button", { name: "Management Scenarios", exact: true }).click();
  await page.getByRole("button", { name: "Run scenario analysis", exact: true }).click();

  await expect(page.getByText("Baseline", { exact: true }).first()).toBeVisible();
  await expect(page.getByText("User scenario", { exact: true }).first()).toBeVisible();
  await expect(page.getByRole("heading", { name: "Monthly scenario comparison (USD)" })).toBeVisible();
  await expect(page.getByText("not an approved budget", { exact: false }).first()).toBeVisible();
  await expect.poll(api.getScenarioEndpoint).toBe("/reports/management-dashboard");
  await expect.poll(api.getScenarioRequest).toMatchObject({
    horizonMonths: 12,
    scenarios: [
      { name: "Baseline", monthlyRevenueGrowthPercent: 0, monthlyExpenseGrowthPercent: 0 },
      { name: "User scenario", monthlyRevenueGrowthPercent: 2, monthlyExpenseGrowthPercent: 1 }
    ]
  });
});


test("IFRS 18 cash-flow view uses operating profit or loss as the indirect-method starting point", async ({ page }) => {
  await prepareReportingUser(page);
  await page.goto("/reports");

  const dates = page.locator('input[type="date"]');
  await dates.nth(0).fill("2027-01-01");
  await dates.nth(1).fill("2027-12-31");
  await page.getByRole("button", { name: "4. Cash Flows", exact: true }).click();

  await expect(page.getByText("Operating profit or loss (IFRS 18 / IAS 7)", { exact: true })).toBeVisible();
  await expect(page.getByText("50.00", { exact: true }).first()).toBeVisible();
  await expect(page.getByText("Net Profit", { exact: true })).toHaveCount(0);
});


test("financial statement notes expose the IAS 7 financing-liability rollforward and unresolved other-change evidence", async ({ page }) => {
  await prepareReportingUser(page);
  await page.goto("/reports");
  await page.getByRole("button", { name: "5. Notes", exact: true }).click();

  await expect(page.getByRole("heading", { name: "2b. Financing Liabilities — IAS 7.44A–44E" })).toBeVisible();
  await expect(page.getByText("2500-LOAN — Term loan", { exact: true })).toBeVisible();
  await expect(page.getByText("IAS7-NONCASH-001", { exact: false })).toBeVisible();
  await expect(page.getByText("Other movements require preparer explanation.", { exact: false })).toBeVisible();
});
