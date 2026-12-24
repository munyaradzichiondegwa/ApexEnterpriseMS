import { expect, test } from "@playwright/test";

const companyId = "c1460000-0000-4000-8000-000000000001";
const userId = "c1460000-0000-4000-8000-000000000002";
const leadId = "c1460000-0000-4000-8000-000000000003";
const orderId = "c1460000-0000-4000-8000-000000000004";
const fulfilOrderId = "c1460000-0000-4000-8000-000000000005";
const orderLineId = "c1460000-0000-4000-8000-000000000006";
const itemId = "c1460000-0000-4000-8000-000000000007";
const deliveryNoteId = "c1460000-0000-4000-8000-000000000008";

test("CRM lead progression and reason-coded sales-order cancellation are exposed safely in the browser", async ({ page }) => {
  const permissions = ["crm.read", "crm.write", "ar.read", "inventory.read", "gl.read"];
  await page.addInitScript(({ companyId, userId, permissions }) => {
    localStorage.setItem("apexerp_user", JSON.stringify({
      userId, companyId, email: "crm-lifecycle-e2e@example.test",
      role: "FinanceReviewer", permissions, expiresAt: "2027-12-31T23:59:59Z",
    }));
  }, { companyId, userId, permissions });

  const leads: any[] = [{ id: leadId, name: "Prospect One", companyName: "Prospect Ltd", valueEstimate: 250, status: "New" }];
  const orders: any[] = [
    { id: orderId, orderNo: "SO-2026-00001", orderDate: "2026-12-24T00:00:00Z",
      status: "Confirmed", total: 125, arInvoiceId: null, lines: [] },
    { id: fulfilOrderId, orderNo: "SO-2026-00002", orderDate: "2026-12-24T00:00:00Z",
      status: "Confirmed", total: 250, arInvoiceId: null,
      lines: [{ id: orderLineId, inventoryItemId: itemId, quantity: 3, unitPrice: 50 }] },
  ];
  let leadStatusRequest: string | null = null;
  let cancellationRequest: any = null;
  let fulfilmentRequest: any = null;
  let deliveryNoteRequest: any = null;
  const deliveryNotes: any[] = [];

  await page.route("**/backend/api/v1/**", async route => {
    const request = route.request();
    const path = new URL(request.url()).pathname.replace("/backend/api/v1", "");

    if (path === "/auth/refresh" && request.method() === "POST") {
      return route.fulfill({ json: {
        accessToken: "crm-lifecycle-e2e-token", userId, companyId,
        role: "FinanceReviewer", permissions, expiresAt: "2027-12-31T23:59:59Z",
      }});
    }
    if (path === "/auth/companies") return route.fulfill({ json: [{ id: companyId, name: "CRM Test Company", isActive: true }] });
    if (path === "/crm/leads" && request.method() === "GET") return route.fulfill({ json: leads });
    if (path === `/crm/leads/${leadId}/status` && request.method() === "POST") {
      leadStatusRequest = request.postData();
      leads[0].status = JSON.parse(leadStatusRequest ?? '""');
      return route.fulfill({ json: leads[0] });
    }
    if (path === "/crm/sales-orders" && request.method() === "GET") return route.fulfill({ json: orders });
    if (path === `/crm/sales-orders/${orderId}/cancel` && request.method() === "POST") {
      cancellationRequest = request.postDataJSON();
      orders[0].status = "Cancelled";
      return route.fulfill({ json: orders[0] });
    }
    if (path === `/crm/sales-orders/${fulfilOrderId}/fulfill` && request.method() === "POST") {
      fulfilmentRequest = request.postDataJSON();
      orders[1].status = "Fulfilled";
      return route.fulfill({ json: orders[1] });
    }
    if (path === `/crm/sales-orders/${fulfilOrderId}/delivery-notes` && request.method() === "GET") {
      return route.fulfill({ json: deliveryNotes });
    }
    if (path === `/crm/sales-orders/${fulfilOrderId}/delivery-notes` && request.method() === "POST") {
      deliveryNoteRequest = request.postDataJSON();
      deliveryNotes.push({ id: deliveryNoteId, noteNumber: "DN-TEST-0001", status: "Draft",
        dispatchDate: deliveryNoteRequest.dispatchDate, lines: deliveryNoteRequest.lines });
      return route.fulfill({ json: deliveryNotes[0] });
    }
    if (path === `/crm/delivery-notes/${deliveryNoteId}/post` && request.method() === "POST") {
      deliveryNotes[0].status = "Posted";
      return route.fulfill({ json: deliveryNotes[0] });
    }
    if (path === "/ar/customers") return route.fulfill({ json: [] });
    if (path === "/inventory/items") return route.fulfill({ json: [{ id: itemId, sku: "SKU-001", name: "Test item", isActive: true }] });
    if (path === "/gl/accounts") return route.fulfill({ json: [] });
    if (path === "/inventory/warehouses") return route.fulfill({ json: [] });
    return route.fulfill({ json: [] });
  });

  await page.goto("/crm");
  await expect(page.getByRole("heading", { name: "CRM & Sales" })).toBeVisible();

  const leadStage = page.locator("tbody tr").first().locator("select");
  await expect(leadStage.locator("option")).toHaveText(["New", "Contacted", "Lost"]);
  await leadStage.selectOption("Contacted");
  await expect.poll(() => leadStatusRequest).toBe('"Contacted"');
  await expect(leadStage).toHaveValue("Contacted");
  await expect(leadStage.locator("option")).toHaveText(["Contacted", "Qualified", "Lost"]);

  await page.getByRole("button", { name: "Sales Orders" }).click();
  const orderRow = page.locator("tbody tr").filter({ hasText: "SO-2026-00001" });
  await expect(orderRow).toBeVisible();
  await orderRow.getByRole("button", { name: "Cancel order" }).click();
  await expect(page.getByText("Enter a reason before cancelling a sales order.")).toBeVisible();
  await page.getByPlaceholder("Record why the customer order is being cancelled").fill("Customer withdrew the confirmed order");
  await orderRow.getByRole("button", { name: "Cancel order" }).click();
  await expect.poll(() => cancellationRequest?.reason).toBe("Customer withdrew the confirmed order");
  await expect(orderRow).toContainText("Cancelled");
  await expect(orderRow.getByRole("button", { name: "Cancel order" })).toHaveCount(0);

  const fulfilRow = page.locator("tbody tr").filter({ hasText: "SO-2026-00002" });
  await expect(fulfilRow).toBeVisible();
  await fulfilRow.getByRole("button", { name: "Delivery notes" }).click();
  await page.getByLabel("Dispatch quantity for line " + orderLineId).fill("1");
  await page.getByLabel("Delivery recipient").fill("Receiving officer");
  await page.getByLabel("Delivery signatory").fill("Warehouse supervisor");
  await page.getByLabel("Delivery signed at").fill("2026-12-24T09:00");
  await page.getByLabel("Signed delivery evidence reference").fill("records://delivery/receipt-002");
  await page.getByRole("button", { name: "Create partial delivery note" }).click();
  await expect.poll(() => deliveryNoteRequest?.lines?.[0]?.quantity).toBe(1);
  expect(deliveryNoteRequest?.lines?.[0]?.salesOrderLineId).toBe(orderLineId);
  await page.getByRole("button", { name: "Allocate & post" }).click();
  await page.getByRole("button", { name: "Confirm and post dispatch" }).click();
  await expect(page.getByText(/DN-TEST-0001 · Posted/)).toBeVisible();

  await fulfilRow.getByRole("button", { name: "Dispatch all remaining" }).click();
  await expect.poll(() => fulfilmentRequest?.recipientName).toBe("Receiving officer");
  expect(fulfilmentRequest?.signedBy).toBe("Warehouse supervisor");
  expect(fulfilmentRequest?.evidenceReference).toBe("records://delivery/receipt-002");
  expect(fulfilmentRequest?.signedAt).toMatch(/^2026-12-24T\d{2}:00:00\.000Z$/);
  await expect(fulfilRow).toContainText("Fulfilled");
});
