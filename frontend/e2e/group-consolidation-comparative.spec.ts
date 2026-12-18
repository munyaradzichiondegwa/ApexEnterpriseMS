import { expect, test, type Page } from "@playwright/test";

const companyId = "b0f3a7aa-4a1c-4c4d-9d4f-4d8e9f3f0001";

async function prepareGroupReviewer(page: Page, permissions = ["group.consolidation.read"]) {
  await page.addInitScript(({ companyId }) => {
    localStorage.setItem("apexerp_user", JSON.stringify({
      userId: "e9fcaef2-6c4c-4d80-8c84-4dfbc49b0001",
      companyId,
      email: "group-reviewer@example.test",
      role: "GroupReviewer",
      permissions,
      expiresAt: "2027-12-31T23:59:59Z",
    }));
  }, { companyId });

  let comparativeUrl = "";
  let comparativeIncomeUrl = "";
  let cashFlowUrl = "";
  let groupPackUrl = "";
  await page.route("**/backend/api/v1/**", async route => {
    const request = route.request();
    const url = new URL(request.url());
    const path = url.pathname.replace("/backend/api/v1", "");
    if (path === "/auth/refresh" && request.method() === "POST") {
      return route.fulfill({ json: {
        accessToken: "group-e2e-access-token", userId: "e9fcaef2-6c4c-4d80-8c84-4dfbc49b0001",
        companyId, role: "GroupReviewer", permissions,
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
    if (path === "/group/financial-statement-pack") {
      groupPackUrl = request.url();
      return route.fulfill({ json: { reportHash: "group-pack-sha256-e2e", report: {
        parentCompanyId: companyId, periodStart: "2026-01-01", periodEnd: "2026-01-31",
        presentationCurrency: "USD",
        statementOfFinancialPosition: {},
        incomeStatement: {},
        cashFlowStatement: {},
        changesInEquity: {
          isReconciled: true, reconciliationDifference: 0,
          movements: [
            { description: "Opening total group equity including NCI", amount: 100 },
            { description: "Group profit for the period", amount: 95 },
            { description: "CTA attributable to parent owners", amount: 30 },
            { description: "CTA attributable to non-controlling interests", amount: 7.5 },
            { description: "Closing total group equity including NCI", amount: 232.5 }
          ],
          ownershipAttribution: {
            openingOwnersEquity: 80, profitAttributableToOwners: 80, closingOwnersEquity: 190,
            openingNonControllingInterest: 20, profitAttributableToNonControllingInterests: 15,
            closingNonControllingInterest: 42.5, foreignCurrencyTranslationReserveAttributableToOwners: 30,
            foreignCurrencyTranslationReserveAttributableToNci: 7.5,
            otherOwnersMovement: 0, otherNciMovement: 0
          },
          reviewExceptions: []
        },
        notes: {
          amountsTranslatedToPresentationCurrency: false,
          entitySchedules: [
            { companyId, companyName: "Group Parent", functionalCurrency: "USD",
              notes: { propertyPlantEquipment: [], inventory: [], relatedPartyTransactions: [] } },
            { companyId: "b0f3a7aa-4a1c-4c4d-9d4f-4d8e9f3f0002", companyName: "EUR Subsidiary", functionalCurrency: "EUR",
              notes: { propertyPlantEquipment: [], inventory: [], relatedPartyTransactions: [] } }
          ],
          intraGroupTransactions: [{ transactionId: "transaction-1" }]
        },
        reconciliation: {
          isComplete: false, statementOfFinancialPositionBalanced: true,
          cashFlowReconciled: true, cashFlowTiesToPosition: true,
          changesInEquityReconciled: true, equityTiesToPosition: true,
          profitAttributionReconciled: true, cashFlowDifference: 0, cashToPositionDifference: 0,
          equityDifference: 0, equityToPositionDifference: 0, profitAttributionDifference: 0,
          isNumericallyReconciled: true
        },
        completionLimitations: ["Group notes remain in each entity's functional currency."]
      } }});
    }
    if (path === "/group/financial-statement-pack.pdf") {
      return route.fulfill({ status: 200, contentType: "application/pdf", body: "%PDF-1.4 e2e group pack" });
    }
    if (path === "/group/financial-statement-pack.xlsx") {
      return route.fulfill({ status: 200,
        contentType: "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", body: "e2e-group-xlsx" });
    }
    if (path === "/group/financial-statement-pack") {
      groupPackUrl = request.url();
      return route.fulfill({ json: {
        report: {
          periodStart: "2026-01-01", periodEnd: "2026-01-31", presentationCurrency: "USD",
          reconciliation: {
            statementOfFinancialPositionBalanced: true, cashFlowReconciled: true,
            cashFlowTiesToPosition: true, changesInEquityReconciled: true,
            equityTiesToPosition: true, profitAttributionReconciled: true,
            cashFlowDifference: 0, cashToPositionDifference: 0, equityDifference: 0,
            equityToPositionDifference: 0, profitAttributionDifference: 0, isNumericallyReconciled: true,
            isComplete: false
          },
          changesInEquity: {
            movements: [{ description: "CTA attributable to parent owners", amount: 8 }],
            ownershipAttribution: {
              openingOwnersEquity: 100, openingNonControllingInterest: 20,
              profitAttributableToOwners: 80, profitAttributableToNonControllingInterests: 15,
              foreignCurrencyTranslationReserveAttributableToOwners: 8,
              foreignCurrencyTranslationReserveAttributableToNci: 2,
              otherOwnersMovement: 0, otherNciMovement: 0,
              closingOwnersEquity: 188, closingNonControllingInterest: 37
            },
            reviewExceptions: []
          },
          notes: {
            entitySchedules: [{
              companyId, companyName: "EUR Subsidiary", functionalCurrency: "EUR",
              notes: { propertyPlantEquipment: [], inventory: [], relatedPartyTransactions: [] }
            }],
            intraGroupTransactions: [{ transactionId: "ic-1" }],
            amountsTranslatedToPresentationCurrency: false
          },
          completionLimitations: ["Supporting schedules remain in functional currencies."]
        },
        reportHash: "group-pack-sha256-test"
      }});
    }
    if (path === "/group/financial-statement-pack.pdf" || path === "/group/financial-statement-pack.xlsx") {
      groupPackExportUrls.push(request.url());
      return route.fulfill({ status: 200,
        contentType: path.endsWith(".pdf") ? "application/pdf" :
          "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        body: path.endsWith(".pdf") ? "%PDF-1.4 group pack" : "PK\\u0003\\u0004group pack" });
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
    getCashFlowUrl: () => cashFlowUrl,
    getGroupPackUrl: () => groupPackUrl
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


test("authenticated group reviewer can inspect the five-statement pack and download PDF/XLSX", async ({ page }) => {
  const api = await prepareGroupReviewer(page);
  await page.goto("/group");
  await page.getByRole("button", { name: "Consolidated Statements", exact: true }).click();
  await page.locator('input[type="date"]').nth(2).fill("2026-01-01");
  await page.locator('input[type="date"]').nth(3).fill("2026-01-31");
  await page.getByRole("button", { name: "Run full group statement pack" }).click();

  await expect(page.getByRole("heading", { name: "Full consolidated group financial statement pack" })).toBeVisible();
  await expect(page.getByText("DRAFT — outstanding issues")).toBeVisible();
  await expect(page.getByText("CTA attributable to non-controlling interests")).toBeVisible();
  await expect(page.getByText("EUR Subsidiary")).toBeVisible();
  await expect(page.getByText("Notes translated to presentation currency: No.")).toBeVisible();
  await expect(page.getByText("group-pack-sha256-e2e")).toBeVisible();
  await expect.poll(api.getGroupPackUrl).toContain("from=2026-01-01");
  await expect.poll(api.getGroupPackUrl).toContain("to=2026-01-31");

  const pdfDownload = page.waitForEvent("download");
  await page.getByRole("button", { name: "Export group PDF" }).click();
  expect((await pdfDownload).suggestedFilename()).toContain(".pdf");

  const xlsxDownload = page.waitForEvent("download");
  await page.getByRole("button", { name: "Export group Excel" }).click();
  expect((await xlsxDownload).suggestedFilename()).toContain(".xlsx");
});


test("group reviewer can inspect the five-statement pack and export PDF/XLSX", async ({ page }) => {
  const api = await prepareGroupReviewer(page, ["group.consolidation.read", "reports.export"]);
  await page.goto("/group");
  await page.getByRole("button", { name: "Consolidated Statements", exact: true }).click();
  await page.locator('input[type="date"]').nth(2).fill("2026-01-01");
  await page.locator('input[type="date"]').nth(3).fill("2026-01-31");
  await page.getByRole("button", { name: "Run full group statement pack" }).click();

  await expect(page.getByRole("heading", { name: "Full consolidated group financial statement pack" })).toBeVisible();
  await expect(page.getByText("DRAFT — outstanding issues")).toBeVisible();
  await expect(page.getByText("CTA attributable to parent owners")).toBeVisible();
  await expect(page.getByText("EUR Subsidiary")).toBeVisible();
  await expect(page.getByText("Notes translated to presentation currency: No.")).toBeVisible();
  await expect(page.getByText("Supporting schedules remain in functional currencies.")).toBeVisible();
  await expect.poll(api.getGroupPackUrl).toContain("from=2026-01-01");
  await expect.poll(api.getGroupPackUrl).toContain("to=2026-01-31");

  await page.getByRole("button", { name: "Export group PDF" }).click();
  await expect.poll(api.getGroupPackExportUrls).toHaveLength(1);
  await expect.poll(api.getGroupPackExportUrls).toContain(expect.stringContaining(".pdf"));
  await page.getByRole("button", { name: "Export group Excel" }).click();
  await expect.poll(api.getGroupPackExportUrls).toHaveLength(2);
  await expect.poll(api.getGroupPackExportUrls).toContain(expect.stringContaining(".xlsx"));
});
