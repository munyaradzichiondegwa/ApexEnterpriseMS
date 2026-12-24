import { expect, test } from "@playwright/test";

const companyId = "c1470000-0000-4000-8000-000000000001";
const userId = "c1470000-0000-4000-8000-000000000002";
const quoteId = "c1470000-0000-4000-8000-000000000003";
const customerId = "c1470000-0000-4000-8000-000000000004";
const itemId = "c1470000-0000-4000-8000-000000000005";

test("CRM quotation draft, independent approval and conversion are available in the browser", async ({ page }) => {
  const permissions = ["crm.read", "crm.write", "crm.sales-quotes.approve", "ar.read", "inventory.read", "gl.read"];
  await page.addInitScript(({ companyId, userId, permissions }) => {
    localStorage.setItem("apexerp_user", JSON.stringify({
      userId, companyId, email: "crm-quote-e2e@example.test",
      role: "FinanceReviewer", permissions, expiresAt: "2027-12-31T23:59:59Z",
    }));
  }, { companyId, userId, permissions });

  const quotes: any[] = [];
  let createdPayload: any = null;
  let conversionCount = 0;

  await page.route("**/backend/api/v1/**", async route => {
    const request = route.request();
    const path = new URL(request.url()).pathname.replace("/backend/api/v1", "");
    if (path === "/auth/refresh" && request.method() === "POST") {
      return route.fulfill({ json: {
        accessToken: "crm-quote-e2e-token", userId, companyId,
        role: "FinanceReviewer", permissions, expiresAt: "2027-12-31T23:59:59Z",
      }});
    }
    if (path === "/auth/companies") return route.fulfill({ json: [{ id: companyId, name: "CRM Quote Company", isActive: true }] });
    if (path === "/crm/leads") return route.fulfill({ json: [] });
    if (path === "/crm/sales-orders") return route.fulfill({ json: [] });
    if (path === "/crm/sales-quotes" && request.method() === "GET") return route.fulfill({ json: quotes });
    if (path === "/crm/sales-quotes" && request.method() === "POST") {
      createdPayload = request.postDataJSON();
      const quote = {
        id: quoteId, quoteNo: "QT-2026-00001", customerId, quoteDate: createdPayload.quoteDate,
        validUntil: createdPayload.validUntil, currentVersion: 1, status: "Draft",
        convertedSalesOrderId: null,
      };
      quotes.push(quote);
      return route.fulfill({ json: quote });
    }
    if (path === `/crm/sales-quotes/${quoteId}/submit`) {
      quotes[0].status = "PendingApproval";
      return route.fulfill({ json: quotes[0] });
    }
    if (path === `/crm/sales-quotes/${quoteId}/approve`) {
      quotes[0].status = "Approved";
      return route.fulfill({ json: quotes[0] });
    }
    if (path === `/crm/sales-quotes/${quoteId}/convert`) {
      conversionCount++;
      quotes[0].status = "Converted";
      quotes[0].convertedSalesOrderId = "c1470000-0000-4000-8000-000000000006";
      return route.fulfill({ json: { id: "c1470000-0000-4000-8000-000000000006", orderNo: "SO-2026-00001" } });
    }
    if (path === "/ar/customers") return route.fulfill({ json: [{ id: customerId, code: "C-001", name: "Test Customer", isActive: true }] });
    if (path === "/inventory/items") return route.fulfill({ json: [{ id: itemId, sku: "ITEM-001", name: "Test Item", standardSalesPrice: 12, isActive: true }] });
    if (path === "/gl/accounts") return route.fulfill({ json: [] });
    if (path === "/inventory/warehouses") return route.fulfill({ json: [] });
    return route.fulfill({ json: [] });
  });

  await page.goto("/crm");
  await page.getByRole("button", { name: "Quotations" }).click();
  const form = page.locator("form").filter({ has: page.getByRole("heading", { name: "Create quotation" }) });
  await form.locator("select").nth(0).selectOption(customerId);
  await form.locator("select").nth(1).selectOption(itemId);
  await form.getByRole("button", { name: "Save draft quotation" }).click();

  await expect.poll(() => createdPayload?.lines?.[0]?.inventoryItemId).toBe(itemId);
  const row = page.locator("tbody tr").filter({ hasText: "QT-2026-00001" });
  await expect(row).toContainText("Draft");
  await row.getByRole("button", { name: "Submit" }).click();
  await expect(row).toContainText("PendingApproval");
  await row.getByRole("button", { name: "Approve" }).click();
  await expect(row).toContainText("Approved");
  await row.getByRole("button", { name: "Convert to order" }).click();
  await expect(row).toContainText("Converted");
  await expect(row).toContainText("Order linked");
  expect(conversionCount).toBe(1);
});
