import { expect, test } from "@playwright/test";

const companyId = "bc000000-0000-4000-8000-000000000201";
const workOrderId = "bc000000-0000-4000-8000-000000000202";
const workCentreId = "bc000000-0000-4000-8000-000000000203";
const operationId = "bc000000-0000-4000-8000-000000000204";
const itemId = "bc000000-0000-4000-8000-000000000205";
const userId = "bc000000-0000-4000-8000-000000000206";

test("manufacturing workspace creates a work centre and reserves routing capacity", async ({ page }) => {
  const permissions = [
    "manufacturing.read",
    "manufacturing.work-centres.create",
    "manufacturing.work-orders.update",
    "reports.financial.read",
  ];
  await page.addInitScript(({ companyId, userId, permissions }) => {
    localStorage.setItem("apexerp_user", JSON.stringify({
      userId, companyId, email: "manufacturing-routing-e2e@example.test",
      role: "ProductionController", permissions, expiresAt: "2027-12-31T23:59:59Z",
    }));
  }, { companyId, userId, permissions });

  const today = new Date().toISOString().slice(0, 10);
  const order = {
    id: workOrderId, woNo: "WO-ROUTE-001", bomHeaderId: "bc000000-0000-4000-8000-000000000207",
    warehouseId: null, qtyToProduce: 10, qtyProduced: 0, status: "Draft",
    totalMaterialCost: 0, totalLabourCost: 0, totalOverheadCost: 0,
    scheduledStart: today, scheduledEnd: today, requiresRouting: true,
  };
  const centre = {
    id: workCentreId, code: "WC-FIN-01", name: "Finite capacity centre",
    capacityHoursPerDay: 8, labourRatePerHour: 20, overheadRatePerHour: 5, isActive: true,
  };
  const operation = {
    id: operationId, sequence: 1, workCentreId, operationName: "Precision assembly",
    plannedSetupHours: 1, plannedRunHours: 3, actualHours: 0, actualOutputQuantity: 0,
    scheduledStart: today + "T00:00:00Z", scheduledEnd: today + "T00:00:00Z",
    status: "Planned", labourCost: 0, overheadCost: 0,
  };
  let centres: typeof centre[] = [];
  let operations: typeof operation[] = [];

  await page.route("**/backend/api/v1/**", async route => {
    const request = route.request();
    const path = new URL(request.url()).pathname.replace("/backend/api/v1", "");
    if (path === "/auth/refresh" && request.method() === "POST") {
      return route.fulfill({ json: {
        accessToken: "manufacturing-routing-e2e-token", userId, companyId,
        role: "ProductionController", permissions, expiresAt: "2027-12-31T23:59:59Z",
      }});
    }
    if (path === "/auth/companies") return route.fulfill({ json: [{ id: companyId, name: "Manufacturing routing company", isActive: true }] });
    if (path === "/inventory/items") return route.fulfill({ json: [{
      id: itemId, sku: "FG-ROUTE-01", name: "Routed finished good", unitOfMeasure: "EA",
      quantityOnHand: 0, averageCost: 0, isActive: true, isManufactured: true,
    }]});
    if (path === "/inventory/warehouses") return route.fulfill({ json: [] });
    if (path === "/manufacturing/boms") return route.fulfill({ json: [{
      id: order.bomHeaderId, finishedItemId: itemId, effectiveDate: today,
      standardBatchQty: 10, status: "Active", version: 1, lines: [],
    }]});
    if (path === "/manufacturing/work-orders") return route.fulfill({ json: [order] });
    if (path === "/manufacturing/work-centres" && request.method() === "GET") return route.fulfill({ json: centres });
    if (path === "/manufacturing/work-centres" && request.method() === "POST") {
      const body = request.postDataJSON();
      expect(body.code).toBe("WC-FIN-01");
      expect(body.capacityHoursPerDay).toBe(8);
      centres = [centre];
      return route.fulfill({ status: 201, json: centre });
    }
    if (path === "/manufacturing/work-orders/" + workOrderId + "/routing" && request.method() === "GET") {
      return route.fulfill({ json: operations });
    }
    if (path === "/manufacturing/work-orders/" + workOrderId + "/routing" && request.method() === "POST") {
      const body = request.postDataJSON();
      expect(body.workCentreId).toBe(workCentreId);
      expect(body.sequence).toBe(1);
      expect(body.plannedSetupHours + body.plannedRunHours).toBe(4);
      operations = [operation];
      return route.fulfill({ status: 201, json: operation });
    }
    if (path === "/manufacturing/work-orders/" + workOrderId + "/inspections") return route.fulfill({ json: [] });
    if (path === "/manufacturing/work-orders/" + workOrderId + "/scrap") return route.fulfill({ json: [] });
    if (path === "/manufacturing/work-orders/" + workOrderId + "/rework") return route.fulfill({ json: [] });
    if (path === "/manufacturing/work-orders/" + workOrderId + "/wip-reconciliation") return route.fulfill({ json: {
      functionalCurrency: "USD", materialIssues: 0, labourAbsorbed: 0, overheadAbsorbed: 0,
      finishedGoodsReceived: 0, expectedWip: 0, ledgerWip: 0, variance: 0,
      reconciled: true, exceptions: [],
    }});
    if (path === "/manufacturing/work-orders/" + workOrderId + "/variance") return route.fulfill({ json: {
      standardMaterialCost: 0, actualMaterialCost: 0, standardLabourCost: 0, actualLabourCost: 0,
      standardOverheadCost: 0, actualOverheadCost: 0, scrapCost: 0, reworkCost: 0,
      totalVariance: 0, status: "NotRequired",
    }});
    return route.fulfill({ status: 404, json: { error: "Unmocked manufacturing routing request: " + request.method() + " " + path } });
  });

  await page.goto("/manufacturing");
  await page.getByRole("button", { name: "Routing & quality execution" }).click();
  await expect(page.getByRole("heading", { name: "Work centres and capacity" })).toBeVisible();
  const centreForm = page.locator("form").filter({ hasText: "Work centres and capacity" });
  await centreForm.locator("input").nth(0).fill("WC-FIN-01");
  await centreForm.locator("input").nth(1).fill("Finite capacity centre");
  await centreForm.locator("input").nth(2).fill("8");
  await centreForm.locator("input").nth(3).fill("20");
  await centreForm.locator("input").nth(4).fill("5");
  await page.getByRole("button", { name: "Create work centre" }).click();
  await expect(page.getByText("WC-FIN-01 — Finite capacity centre")).toBeVisible();

  const routingForm = page.locator("form").filter({ hasText: "Routing and finite capacity" });
  await routingForm.locator("input").nth(2).fill("Precision assembly");
  await routingForm.locator("input").nth(3).fill("1");
  await routingForm.locator("input").nth(4).fill("3");
  await page.getByRole("button", { name: "Reserve capacity and schedule" }).click();
  await expect(page.getByText("1. Precision assembly · Planned")).toBeVisible();
  await expect(page.getByText("Routing operation scheduled and capacity reserved.")).toBeVisible();
});
