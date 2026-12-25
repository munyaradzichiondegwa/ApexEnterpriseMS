import { expect, test } from "@playwright/test";

const companyId = "bc000000-0000-4000-8000-000000000101";
const warehouseId = "bc000000-0000-4000-8000-000000000102";
const itemId = "bc000000-0000-4000-8000-000000000103";
const countId = "bc000000-0000-4000-8000-000000000104";
const lineId = "bc000000-0000-4000-8000-000000000105";
const userId = "bc000000-0000-4000-8000-000000000106";

test("inventory workspace opens, attests and posts a physical count", async ({ page }) => {
  const permissions = [
    "inventory.read",
    "inventory.counts.read",
    "inventory.counts.create",
    "inventory.counts.record",
    "inventory.counts.post",
    "reports.financial.read",
  ];
  await page.addInitScript(({ companyId, userId, permissions }) => {
    localStorage.setItem("apexerp_user", JSON.stringify({
      userId, companyId, email: "inventory-count-e2e@example.test",
      role: "InventoryController", permissions, expiresAt: "2027-12-31T23:59:59Z",
    }));
  }, { companyId, userId, permissions });

  const countDate = new Date().toISOString().slice(0, 10);
  let countStatus = "Draft";
  let counted = false;
  let countCalls = 0;
  const count = {
    id: countId, countNumber: "IC-2026-00001", warehouseId,
    countDate: countDate + "T00:00:00Z", status: countStatus,
    preparedBy: userId, postedBy: null,
  };
  const countLine = {
    id: lineId, inventoryItemId: itemId, sku: "COUNT-LOT-01",
    name: "Expiry tracked stock", inventoryLotBalanceId: null,
    expectedQuantity: 8, countedQuantity: counted ? 7 : 0,
    isCounted: counted, countedLotNumber: counted ? "LOT-A" : null, countedSerialNumber: null,
    countedExpiryDate: counted ? "2027-06-30T00:00:00Z" : null, variance: counted ? -1 : null,
  };

  await page.route("**/backend/api/v1/**", async route => {
    const request = route.request();
    const path = new URL(request.url()).pathname.replace("/backend/api/v1", "");
    if (path === "/auth/refresh" && request.method() === "POST") {
      return route.fulfill({ json: {
        accessToken: "inventory-count-e2e-token", userId, companyId,
        role: "InventoryController", permissions, expiresAt: "2027-12-31T23:59:59Z",
      }});
    }
    if (path === "/auth/companies") {
      return route.fulfill({ json: [{ id: companyId, name: "Inventory count company", isActive: true }] });
    }
    if (path === "/inventory/items") {
      return route.fulfill({ json: [{
        id: itemId, sku: "COUNT-LOT-01", name: "Expiry tracked stock",
        unitOfMeasure: "EA", quantityOnHand: 8, averageCost: 5,
        valuationMethod: "FIFO", reorderLevel: 0, reorderQuantity: 0,
        isActive: true, isManufactured: false,
        requiresLotTracking: true, requiresSerialTracking: false, requiresExpiryTracking: true,
      }] });
    }
    if (path === "/inventory/warehouses") {
      return route.fulfill({ json: [{ id: warehouseId, code: "COUNT-WH", name: "Count warehouse", isActive: true }] });
    }
    if (path === "/inventory/items/low-stock") return route.fulfill({ json: [] });
    if (path === "/inventory/items/reservations") return route.fulfill({ json: [] });
    if (path === "/inventory/items/expiry-alerts") return route.fulfill({ json: { alerts: [] } });
    if (path === "/inventory/items/quarantine") return route.fulfill({ json: [] });
    if (path === "/inventory/items/quarantine-candidates") return route.fulfill({ json: [] });
    if (path === "/inventory/reconciliation") return route.fulfill({ json: {
      asOfDate: countDate, rows: [], totalItems: 1, failedItems: 0,
      totalQuarantinedQuantity: 0, totalExpiredOrMissingExpiryQuantity: 0,
      totalAvailableToPromise: 8, integrityPassed: true,
    }});
    if (path === "/gl/accounts") return route.fulfill({ json: [] });
    if (path === "/inventory/accounting-settings") return route.fulfill({ json: {
      grniAccountId: "", wipAccountId: "", adjustmentGainAccountId: "",
      adjustmentLossAccountId: "", purchasePriceVarianceAccountId: "",
    }});
    if (path === "/inventory/items/" + itemId + "/movements") return route.fulfill({ json: [] });
    if (path === "/inventory/counts" && request.method() === "GET") {
      return route.fulfill({ json: countCalls ? [{ ...count, status: countStatus }] : [] });
    }
    if (path === "/inventory/counts" && request.method() === "POST") {
      const body = request.postDataJSON();
      expect(body.warehouseId).toBe(warehouseId);
      expect(body.countDate).toBe(countDate);
      countCalls++;
      return route.fulfill({ status: 201, json: count });
    }
    if (path === "/inventory/counts/" + countId && request.method() === "GET") {
      return route.fulfill({ json: {
        count: { ...count, status: countStatus },
        lines: [{ ...countLine, isCounted: counted, countedQuantity: counted ? 7 : 0, variance: counted ? -1 : null }],
      }});
    }
    if (path === "/inventory/counts/" + countId + "/lines/" + lineId && request.method() === "PUT") {
      const body = request.postDataJSON();
      expect(body.countedQuantity).toBe(7);
      expect(body.countedLotNumber).toBe("LOT-A");
      expect(body.countedExpiryDate).toBe("2027-06-30");
      counted = true;
      return route.fulfill({ json: { ...countLine, isCounted: true, countedQuantity: 7, variance: -1 } });
    }
    if (path === "/inventory/counts/" + countId + "/post" && request.method() === "POST") {
      expect(counted).toBeTruthy();
      countStatus = "Posted";
      return route.fulfill({ json: { ...count, status: countStatus, postedBy: userId } });
    }
    return route.fulfill({ status: 404, json: { error: "Unmocked inventory-count acceptance request: " + request.method() + " " + path } });
  });

  await page.goto("/inventory");
  await page.getByRole("button", { name: "Physical counts" }).click();
  await expect(page.getByRole("heading", { name: "Physical inventory counts" })).toBeVisible();
  const openCountForm = page.locator("form").filter({ hasText: "Open a count" });
  await openCountForm.locator("select").selectOption(warehouseId);
  await page.getByRole("button", { name: "Open physical count" }).click();
  await expect(page.getByText("IC-2026-00001", { exact: true })).toBeVisible();
  await expect(page.getByText("Awaiting independent physical count")).toBeVisible();

  const countLineCard = page.locator(".rounded.border.p-3").filter({ hasText: "Expiry tracked stock" });
  await countLineCard.locator('input[type="number"]').fill("7");
  await countLineCard.locator('input:not([type="number"]):not([type="date"])').first().fill("LOT-A");
  await countLineCard.locator('input[type="date"]').first().fill("2027-06-30");
  await page.getByRole("button", { name: "Save count line" }).click();
  await expect(page.getByText("Attested · variance -1")).toBeVisible();

  await page.getByRole("button", { name: "Post physical count" }).click();
  await expect(page.getByText("Posted", { exact: true }).last()).toBeVisible();
  await expect(page.getByRole("button", { name: "Post physical count" })).toHaveCount(0);
});
