import { expect, test } from "@playwright/test";

test("dashboard reloads all panels after switching legal entity", async ({ page }) => {
  const first = "d1460000-0000-4000-8000-000000000001";
  const second = "d1460000-0000-4000-8000-000000000003";
  const userId = "d1460000-0000-4000-8000-000000000002";
  const permissions = ["reports.financial.read", "inventory.read"];
  let company = first;
  await page.addInitScript(({ first, userId, permissions }) => {
    localStorage.setItem("apexerp_user", JSON.stringify({
      userId, companyId: first, email: "reader@example.test", role: "Reader",
      permissions, expiresAt: "2027-12-31T23:59:59Z",
    }));
  }, { first, userId, permissions });
  await page.route("**/backend/api/v1/**", async route => {
    const path = new URL(route.request().url()).pathname.replace("/backend/api/v1", "");
    if (path === "/auth/switch-company") {
      company = second;
      return route.fulfill({ json: {} });
    }
    if (path === "/auth/refresh") return route.fulfill({ json: {
      accessToken: "test-token", userId, companyId: company, role: "Reader", permissions,
      expiresAt: "2027-12-31T23:59:59Z",
    }});
    if (path === "/auth/companies") return route.fulfill({ json: [
      { id: first, name: "First", isActive: true }, { id: second, name: "Second", isActive: true },
    ]});
    const amount = company === first ? 500 : 900;
    if (path === "/reports/balance-sheet") return route.fulfill({ json: { totalAssets: amount, totalLiabilities: 200 } });
    if (path === "/reports/income-statement") return route.fulfill({ json: { totalIncome: amount, totalExpense: 90, netProfit: amount - 90 } });
    if (path === "/inventory/items/low-stock") return route.fulfill({ json: [{ id: company, name: company === first ? "First stock" : "Second stock", sku: "SKU", quantityOnHand: 1, reorderLevel: 2 }] });
    if (path === "/reports/dashboard") return route.fulfill({ status: 403, json: {} });
    return route.fulfill({ json: [] });
  });
  await page.goto("/dashboard");
  await expect(page.getByText("$500.00")).toBeVisible();
  await expect(page.getByText("First stock", { exact: false })).toBeVisible();
  await page.getByLabel("Active legal entity").selectOption(second);
  await expect(page.getByText("$900.00")).toBeVisible();
  await expect(page.getByText("Second stock", { exact: false })).toBeVisible();
  await expect(page.getByText("First stock", { exact: false })).toHaveCount(0);
  await expect(page.getByText("$500.00")).toHaveCount(0);
});


test("mounted inventory workspace reloads when the active legal entity changes", async ({ page }) => {
  const first = "d1460000-0000-4000-8000-000000000001";
  const second = "d1460000-0000-4000-8000-000000000003";
  const userId = "d1460000-0000-4000-8000-000000000002";
  const permissions = ["inventory.read"];
  let company = first;
  await page.addInitScript(({ first, userId, permissions }) => {
    localStorage.setItem("apexerp_user", JSON.stringify({
      userId, companyId: first, email: "inventory-reader@example.test",
      role: "InventoryReader", permissions, expiresAt: "2027-12-31T23:59:59Z",
    }));
  }, { first, userId, permissions });
  await page.route("**/backend/api/v1/**", async route => {
    const path = new URL(route.request().url()).pathname.replace("/backend/api/v1", "");
    if (path === "/auth/switch-company") {
      company = second;
      return route.fulfill({ json: {} });
    }
    if (path === "/auth/refresh") return route.fulfill({ json: {
      accessToken: "inventory-test-token", userId, companyId: company,
      role: "InventoryReader", permissions, expiresAt: "2027-12-31T23:59:59Z",
    }});
    if (path === "/auth/companies") return route.fulfill({ json: [
      { id: first, name: "First", isActive: true }, { id: second, name: "Second", isActive: true },
    ]});
    if (path === "/inventory/items") return route.fulfill({ json: [{
      id: company, sku: company === first ? "FIRST-SKU" : "SECOND-SKU",
      name: company === first ? "First company stock" : "Second company stock",
      unitOfMeasure: "EA", quantityOnHand: company === first ? 5 : 9,
      averageCost: 10, valuationMethod: "AVCO", reorderLevel: 1,
      reorderQuantity: 2, isActive: true, isManufactured: false,
    }]});
    if (path === "/inventory/items/expiry-alerts?daysAhead=90") return route.fulfill({ json: { alerts: [] }});
    if (path === "/inventory/reconciliation") return route.fulfill({ json: {
      asOfDate: "2026-12-25", rows: [], totalItems: 0, failedItems: 0,
      totalQuarantinedQuantity: 0, totalExpiredOrMissingExpiryQuantity: 0,
      totalAvailableToPromise: 0, integrityPassed: true,
    }});
    if (path === "/inventory/accounting-settings") return route.fulfill({ json: {} });
    if (path === "/inventory/warehouses" || path === "/inventory/items/low-stock" ||
        path === "/inventory/items/reservations" || path === "/inventory/items/quarantine" ||
        path === "/inventory/items/quarantine-candidates" || path === "/gl/accounts" ||
        path.endsWith("/movements")) return route.fulfill({ json: [] });
    if (path.endsWith("/warehouse-balances")) return route.fulfill({ json: { warehouseBalances: [] } });
    return route.fulfill({ json: [] });
  });

  await page.goto("/inventory");
  await expect(page.getByText("First company stock")).toBeVisible();
  await page.getByLabel("Active legal entity").selectOption(second);
  await expect(page.getByText("Second company stock")).toBeVisible();
  await expect(page.getByText("First company stock")).toHaveCount(0);
});
