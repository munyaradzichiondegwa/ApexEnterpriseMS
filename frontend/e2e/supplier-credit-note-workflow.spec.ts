import { expect, test } from "@playwright/test";

const companyId = "bc000000-0000-4000-8000-000000000001";
const supplierId = "bc000000-0000-4000-8000-000000000002";
const returnId = "bc000000-0000-4000-8000-000000000003";
const returnLineId = "bc000000-0000-4000-8000-000000000004";
const invoiceId = "bc000000-0000-4000-8000-000000000005";
const invoiceLineId = "bc000000-0000-4000-8000-000000000006";
const creditNoteId = "bc000000-0000-4000-8000-000000000007";
const applicationId = "bc000000-0000-4000-8000-000000000008";

test("supplier return workspace creates, posts, applies and reverses AP supplier credit", async ({ page }) => {
  const permissions = ["supply-chain.read", "ap.invoices.post", "ap.payments.create", "reports.financial.read"];
  await page.addInitScript(({ companyId, permissions }) => {
    localStorage.setItem("apexerp_user", JSON.stringify({
      userId: "bc000000-0000-4000-8000-000000000009",
      companyId, email: "supplier-credit-e2e@example.test", role: "FinanceReviewer",
      permissions, expiresAt: "2027-12-31T23:59:59Z",
    }));
  }, { companyId, permissions });

  let notes: any[] = [];
  let applications: any[] = [];
  let invoiceOutstanding = 25;
  const returnNumber = "SR-2026-00001";
  const supplierReturn = {
    id: returnId, returnNumber, goodsReceiptId: "bc000000-0000-4000-8000-000000000010",
    purchaseOrderId: "bc000000-0000-4000-8000-000000000011",
    returnDate: "2026-12-10T00:00:00Z", reason: "Damaged invoiced goods",
    status: "Posted", isFullGrnReversal: false,
    lines: [{ id: returnLineId, goodsReceiptLineId: "bc000000-0000-4000-8000-000000000012",
      inventoryItemId: "bc000000-0000-4000-8000-000000000013", quantity: 2, unitCost: 5,
      apInvoiceLineId: invoiceLineId }],
  };
  const invoice = {
    id: invoiceId, invoiceNo: "AP-CREDIT-TARGET-001", supplierId,
    supplier: { id: supplierId, name: "Test Supplier" }, invoiceDate: "2026-12-01T00:00:00Z",
    dueDate: "2026-12-31T00:00:00Z", currency: "USD", total: 25, outstanding: invoiceOutstanding,
    vatAmount: 0, whtAmount: 0, status: "Posted", lines: [],
  };

  await page.route("**/backend/api/v1/**", async route => {
    const request = route.request();
    const path = new URL(request.url()).pathname.replace("/backend/api/v1", "");
    if (path === "/auth/refresh" && request.method() === "POST") {
      return route.fulfill({ json: {
        accessToken: "supplier-credit-e2e-token", userId: "bc000000-0000-4000-8000-000000000009",
        companyId, role: "FinanceReviewer", permissions, expiresAt: "2027-12-31T23:59:59Z",
      }});
    }
    if (path === "/auth/companies") return route.fulfill({ json: [{ id: companyId, name: "Supplier credit test company", isActive: true }] });
    if (path === "/supply-chain/vendors") return route.fulfill({ json: [] });
    if (path === "/supply-chain/purchase-orders") return route.fulfill({ json: [] });
    if (path === "/supply-chain/vendors/performance") return route.fulfill({ json: { suppliers: [] } });
    if (path === "/inventory/warehouses") return route.fulfill({ json: [] });
    if (path === "/inventory/items") return route.fulfill({ json: [{ id: "bc000000-0000-4000-8000-000000000013", sku: "ITEM-1", name: "Returned item", isActive: true }] });
    if (path === "/supply-chain/goods-receipts") return route.fulfill({ json: [{
      id: supplierReturn.goodsReceiptId, grnNo: "GRN-001", purchaseOrderId: supplierReturn.purchaseOrderId,
      receiptDate: "2026-12-08T00:00:00Z", lines: [],
    }] });
    if (path === "/supply-chain/supplier-returns") return route.fulfill({ json: [supplierReturn] });
    if (path === "/ap/invoices") {
      return route.fulfill({ json: [{ ...invoice, outstanding: invoiceOutstanding,
        status: invoiceOutstanding === 0 ? "Paid" : invoiceOutstanding < 25 ? "Partial" : "Posted" }] });
    }
    if (path === "/ap/supplier-credit-notes" && request.method() === "GET") return route.fulfill({ json: notes });
    if (path === "/ap/supplier-returns/" + returnId + "/credit-notes" && request.method() === "POST") {
      const body = request.postDataJSON();
      notes = [{
        id: creditNoteId, creditNoteNo: "SCN-2026-00001", supplierId, supplierReturnId: returnId,
        apInvoiceId: invoiceId, creditNoteDate: body.creditNoteDate, currency: "USD",
        subtotal: 10, vatAmount: 1, whtAmount: 1, total: 11, supplierCreditAmount: 10,
        creditBalance: 10, status: "Draft",
        lines: [{ id: "bc000000-0000-4000-8000-000000000014", quantity: 2, subtotal: 10, vatAmount: 1, whtAmount: 1 }],
      }];
      return route.fulfill({ json: notes });
    }
    if (path === "/ap/supplier-credit-notes/" + creditNoteId + "/post" && request.method() === "POST") {
      notes = notes.map(note => ({ ...note, status: "Posted" }));
      return route.fulfill({ json: notes[0] });
    }
    if (path === "/ap/supplier-credit-notes/" + creditNoteId + "/applications" && request.method() === "GET") {
      return route.fulfill({ json: applications });
    }
    if (path === "/ap/supplier-credit-notes/" + creditNoteId + "/apply" && request.method() === "POST") {
      const body = request.postDataJSON();
      expect(body.targetInvoiceId).toBe(invoiceId);
      expect(body.amount).toBe(10);
      invoiceOutstanding -= body.amount;
      notes = notes.map(note => ({ ...note, creditBalance: note.creditBalance - body.amount }));
      applications = [{ id: applicationId, invoiceNo: invoice.invoiceNo, appliedAmount: body.amount,
        applicationDate: body.applicationDate, reversedAtUtc: null }];
      return route.fulfill({ json: applications[0] });
    }
    if (path === "/ap/supplier-credit-applications/" + applicationId + "/reverse" && request.method() === "POST") {
      invoiceOutstanding += 10;
      notes = notes.map(note => ({ ...note, creditBalance: note.creditBalance + 10 }));
      applications = applications.map(application => ({ ...application, reversedAtUtc: "2026-12-24T00:00:00Z" }));
      return route.fulfill({ json: applications[0] });
    }
    if (path === "/ap/supplier-credit-notes/" + creditNoteId + "/reverse" && request.method() === "POST") {
      notes = notes.map(note => ({ ...note, status: "Reversed", creditBalance: 0 }));
      return route.fulfill({ json: notes[0] });
    }
    return route.fulfill({ status: 404, json: { error: "Not found in supplier credit acceptance fixture: " + path } });
  });

  page.on("dialog", dialog => dialog.accept("Correct supplier credit evidence"));

  await page.goto("/supply-chain");
  await page.getByRole("button", { name: "Supplier returns / GRN reversals" }).click();
  await expect(page.getByRole("heading", { name: "Supplier returns and GRN reversals" })).toBeVisible();
  await page.getByRole("button", { name: "Create AP credit note" }).click();
  await expect(page.getByText("SCN-2026-00001")).toBeVisible();
  await page.getByRole("button", { name: "Post", exact: true }).click();
  await expect(page.locator("tr").filter({ hasText: "SCN-2026-00001" }).getByText("Posted", { exact: true })).toBeVisible();

  await page.getByRole("button", { name: "Applications" }).click();
  await page.getByLabel("Target invoice").selectOption(invoiceId);
  await page.getByLabel("Credit application amount").fill("10");
  await page.getByRole("button", { name: "Apply", exact: true }).click();
  await expect(page.getByText(/AP-CREDIT-TARGET-001 · 10/)).toBeVisible();
  await expect(page.getByText(/Unapplied/i)).toBeVisible();

  await page.getByRole("button", { name: "Reverse application" }).click();
  await expect(page.getByRole("button", { name: "Reverse note" })).toBeVisible();
  await page.getByRole("button", { name: "Reverse note" }).click();
  await expect(page.getByText("Reversed", { exact: true })).toBeVisible();
});
