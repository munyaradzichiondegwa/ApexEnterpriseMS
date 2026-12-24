import { expect, test } from "@playwright/test";

const companyId = "c1460000-0000-4000-8000-000000000001";
const userId = "c1460000-0000-4000-8000-000000000002";
const leadId = "c1460000-0000-4000-8000-000000000003";
const orderId = "c1460000-0000-4000-8000-000000000004";

test("CRM lead progression and reason-coded sales-order cancellation are exposed safely in the browser", async ({ page }) => {
  const permissions = ["crm.read", "crm.write", "ar.read", "inventory.read", "gl.read"];
  await page.addInitScript(({ companyId, userId, permissions }) => {
    localStorage.setItem("apexerp_user", JSON.stringify({
      userId, companyId, email: "crm-lifecycle-e2e@example.test",
      role: "FinanceReviewer", permissions, expiresAt: "2027-12-31T23:59:59Z",
    }));
  }, { companyId, userId, permissions });

  const leads: any[] = [{ id: leadId, name: "Prospect One", companyName: "Prospect Ltd", valueEstimate: 250, status: "New" }];
  const orders: any[] = [{
    id: orderId, orderNo: "SO-2026-00001", orderDate: "2026-12-24T00:00:00Z",
    status: "Confirmed", total: 125, arInvoiceId: null, lines: [],
  }];
  let leadStatusRequest: string | null = null;
  let cancellationRequest: any = null;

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
    if (path === "/ar/customers") return route.fulfill({ json: [] });
    if (path === "/inventory/items") return route.fulfill({ json: [] });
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
  await page.getByLabel("Cancellation reason (required for Draft / Confirmed orders)").fill("Customer withdrew the confirmed order");
  await orderRow.getByRole("button", { name: "Cancel order" }).click();
  await expect.poll(() => cancellationRequest?.reason).toBe("Customer withdrew the confirmed order");
  await expect(orderRow).toContainText("Cancelled");
  await expect(orderRow.getByRole("button", { name: "Cancel order" })).toHaveCount(0);
});
