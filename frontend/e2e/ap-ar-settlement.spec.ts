import { expect, test } from "@playwright/test";

const companyId = "b0f3a7aa-4a1c-4c4d-9d4f-4d8e9f3f0001";
const supplierId = "a1000000-0000-4000-8000-000000000001";
const customerId = "a2000000-0000-4000-8000-000000000001";
const apOne = "a3000000-0000-4000-8000-000000000001";
const apTwo = "a3000000-0000-4000-8000-000000000002";
const apTax = "a3000000-0000-4000-8000-000000000003";
const arOne = "a4000000-0000-4000-8000-000000000001";
const arTwo = "a4000000-0000-4000-8000-000000000002";
const arTax = "a4000000-0000-4000-8000-000000000003";

const accounts = [
  { id: "a5000000-0000-4000-8000-000000000001", code: "1000", name: "Bank", type: "Asset", isActive: true },
  { id: "a5000000-0000-4000-8000-000000000002", code: "1100", name: "AR Control", type: "Asset", isActive: true },
  { id: "a5000000-0000-4000-8000-000000000003", code: "2000", name: "AP Control", type: "Liability", isActive: true },
  { id: "a5000000-0000-4000-8000-000000000004", code: "2100", name: "VAT Input", type: "Asset", isActive: true },
  { id: "a5000000-0000-4000-8000-000000000005", code: "2200", name: "WHT Payable", type: "Liability", isActive: true },
];

const suppliers = [{ id: supplierId, code: "SUP-01", name: "Test Supplier", currency: "USD", isActive: true, whtApplicable: false, whtRate: 0 }];
const customers = [{ id: customerId, code: "CUS-01", name: "Test Customer", currency: "USD", isActive: true, creditLimit: 10000 }];
const apInvoices = [
  { id: apOne, invoiceNo: "AP-001", supplierId, supplier: suppliers[0], invoiceDate: "2026-12-01", currency: "USD", total: 100, outstanding: 100, vatAmount: 0, whtAmount: 0, status: "Posted", lines: [{ id: "a6000000-0000-4000-8000-000000000001", description: "Materials", lineSubtotal: 100 }] },
  { id: apTwo, invoiceNo: "AP-002", supplierId, supplier: suppliers[0], invoiceDate: "2026-12-02", currency: "USD", total: 50, outstanding: 50, vatAmount: 0, whtAmount: 0, status: "Posted", lines: [{ id: "a6000000-0000-4000-8000-000000000002", description: "Transport", lineSubtotal: 50 }] },
  { id: apTax, invoiceNo: "AP-TAX-003", supplierId, supplier: suppliers[0], invoiceDate: "2026-12-03", currency: "USD", total: 115, outstanding: 115, vatAmount: 15, whtAmount: 0, status: "Posted", lines: [{ id: "a6000000-0000-4000-8000-000000000003", description: "Equipment", lineSubtotal: 100 }] },
];
const arInvoices = [
  { id: arOne, invoiceNo: "AR-001", customerId, customer: customers[0], invoiceDate: "2026-12-01", dueDate: "2026-12-31", currency: "USD", total: 100, outstanding: 100, vatAmount: 0, status: "Posted", lines: [{ id: "a7000000-0000-4000-8000-000000000001", description: "Consulting", lineSubtotal: 100 }] },
  { id: arTwo, invoiceNo: "AR-002", customerId, customer: customers[0], invoiceDate: "2026-12-02", dueDate: "2026-12-31", currency: "USD", total: 50, outstanding: 50, vatAmount: 0, status: "Posted", lines: [{ id: "a7000000-0000-4000-8000-000000000002", description: "Support", lineSubtotal: 50 }] },
  { id: arTax, invoiceNo: "AR-TAX-003", customerId, customer: customers[0], invoiceDate: "2026-12-03", dueDate: "2026-12-31", currency: "USD", total: 115, outstanding: 115, vatAmount: 15, status: "Posted", lines: [{ id: "a7000000-0000-4000-8000-000000000003", description: "Software", lineSubtotal: 100 }] },
];

test("AP and AR settle multiple invoices and require explicit tax-component evidence", async ({ page }) => {
  await page.addInitScript(({ companyId }) => {
    localStorage.setItem("apexerp_user", JSON.stringify({
      userId: "a8000000-0000-4000-8000-000000000001",
      companyId,
      email: "ap-ar-e2e@example.test",
      role: "FinanceReviewer",
      permissions: ["ap.read", "ap.write", "ap.payments.create", "ar.read", "ar.write"],
      expiresAt: "2027-12-31T23:59:59Z",
    }));
  }, { companyId });

  let apPayment: any = null;
  let arReceipt: any = null;
  const apComponents = {
    invoiceId: apTax, vatAmount: 15, whtAmount: 0,
    lines: [{ id: apInvoices[2].lines[0].id, description: "Equipment", amount: 100, allocated: 0, remaining: 100 }],
    taxComponents: [{ id: "a9000000-0000-4000-8000-000000000001", taxType: "VAT", amount: 15, allocated: 0, remaining: 15 }],
  };
  const arComponents = {
    invoiceId: arTax, vatAmount: 15,
    lines: [{ id: arInvoices[2].lines[0].id, description: "Software", amount: 100, allocated: 0, remaining: 100 }],
    taxComponents: [{ id: "aa000000-0000-4000-8000-000000000001", taxType: "VAT", amount: 15, allocated: 0, remaining: 15 }],
  };

  await page.route("**/backend/api/v1/**", async (route) => {
    const request = route.request();
    const url = new URL(request.url());
    const path = url.pathname.replace("/backend/api/v1", "");
    if (path === "/auth/refresh" && request.method() === "POST") {
      return route.fulfill({ json: {
        accessToken: "ap-ar-e2e-token", userId: "a8000000-0000-4000-8000-000000000001",
        companyId, role: "FinanceReviewer",
        permissions: ["ap.read", "ap.write", "ap.payments.create", "ar.read", "ar.write"],
        expiresAt: "2027-12-31T23:59:59Z",
      }});
    }
    if (path === "/auth/companies") return route.fulfill({ json: [{ id: companyId, name: "AP/AR Test Company", isActive: true }] });
    if (path === "/gl/accounts") return route.fulfill({ json: accounts });
    if (path === "/tax/codes") return route.fulfill({ json: [] });

    if (path === "/ap/suppliers") return route.fulfill({ json: suppliers });
    if (path === "/ap/invoices") return route.fulfill({ json: apInvoices });
    if (path === "/ap/payments" && request.method() === "GET") return route.fulfill({ json: [] });
    if (path === `/ap/invoices/${apTax}/settlement-components`) return route.fulfill({ json: apComponents });
    if (path === "/ap/payments" && request.method() === "POST") {
      apPayment = request.postDataJSON();
      return route.fulfill({ json: { id: "ap-payment-001", ...apPayment } });
    }

    if (path === "/ar/customers") return route.fulfill({ json: customers });
    if (path === "/ar/invoices") return route.fulfill({ json: arInvoices });
    if (path === "/ar/ageing") return route.fulfill({ json: [] });
    if (path === "/ar/receipts" && request.method() === "GET") return route.fulfill({ json: [] });
    if (path === `/ar/invoices/${arTax}/settlement-components`) return route.fulfill({ json: arComponents });
    if (path === "/ar/receipts" && request.method() === "POST") {
      arReceipt = request.postDataJSON();
      return route.fulfill({ json: { id: "ar-receipt-001", ...arReceipt } });
    }
    return route.fulfill({ json: [] });
  });

  await page.goto("/ap");
  await expect(page.getByRole("heading", { name: "Accounts Payable" })).toBeVisible();
  await page.getByRole("button", { name: "Payments" }).click();
  await page.locator("select").nth(0).selectOption(supplierId);
  await page.getByLabel("Allocation for AP-001").fill("100");
  await page.getByLabel("Allocation for AP-002").fill("50");
  await page.locator("select").nth(1).selectOption(accounts[0].id);
  await page.locator("select").nth(2).selectOption(accounts[2].id);
  await page.getByRole("button", { name: "Record bank transfer" }).click();
  await expect.poll(() => apPayment?.amount).toBe(150);
  expect(apPayment.allocations).toEqual({ [apOne]: 100, [apTwo]: 50 });

  await page.getByLabel("Allocation for AP-TAX-003").fill("115");
  await expect(page.getByRole("heading", { name: "Settlement components · AP-TAX-003" })).toBeVisible();
  await page.getByLabel("Supplier cash allocation for AP-TAX-003 line Equipment").fill("100");
  await page.getByLabel("VAT allocation for AP-TAX-003").fill("15");
  await page.getByRole("button", { name: "Record bank transfer" }).click();
  await expect.poll(() => apPayment?.componentAllocations?.length).toBe(2);
  expect(apPayment.componentAllocations.reduce((sum: number, item: any) => sum + item.amountApplied, 0)).toBe(115);

  await page.goto("/ar");
  await expect(page.getByRole("heading", { name: "Accounts Receivable" })).toBeVisible();
  await page.getByRole("button", { name: "Receipts" }).click();
  await page.locator("select").nth(0).selectOption(customerId);
  await page.getByLabel("Receipt allocation for AR-001").fill("100");
  await page.getByLabel("Receipt allocation for AR-002").fill("50");
  await page.locator("select").nth(1).selectOption(accounts[0].id);
  await page.locator("select").nth(2).selectOption(accounts[1].id);
  await page.getByRole("button", { name: "Record bank receipt" }).click();
  await expect.poll(() => arReceipt?.amount).toBe(150);
  expect(arReceipt.allocations).toEqual({ [arOne]: 100, [arTwo]: 50 });

  await page.getByLabel("Receipt allocation for AR-TAX-003").fill("115");
  await expect(page.getByRole("heading", { name: "Settlement components · AR-TAX-003" })).toBeVisible();
  await page.getByLabel("Receipt allocation for AR-TAX-003 line Software").fill("100");
  await page.getByLabel("VAT allocation for AR-TAX-003").fill("15");
  await page.getByRole("button", { name: "Record bank receipt" }).click();
  await expect.poll(() => arReceipt?.componentAllocations?.length).toBe(2);
  expect(arReceipt.componentAllocations.reduce((sum: number, item: any) => sum + item.amountApplied, 0)).toBe(115);
});


test("AP payment reversal requires the GL reversal permission and refreshes the payment register", async ({ page }) => {
  const paymentId = "ab000000-0000-4000-8000-000000000001";
  let reversed = false;
  let reversalRequest: any = null;
  const permissions = ["ap.read", "ap.write", "ap.payments.create", "reports.financial.read", "gl.journals.reverse"];

  await page.addInitScript(({ companyId, permissions }) => {
    localStorage.setItem("apexerp_user", JSON.stringify({
      userId: "a8000000-0000-4000-8000-000000000001",
      companyId,
      email: "ap-reversal-e2e@example.test",
      role: "FinanceReviewer",
      permissions,
      expiresAt: "2027-12-31T23:59:59Z",
    }));
  }, { companyId, permissions });

  page.on("dialog", async dialog => {
    await dialog.accept(dialog.message().startsWith("Reason")
      ? "Duplicate supplier payment"
      : "BANK-REV-001");
  });

  await page.route("**/backend/api/v1/**", async route => {
    const request = route.request();
    const url = new URL(request.url());
    const path = url.pathname.replace("/backend/api/v1", "");
    if (path === "/auth/refresh" && request.method() === "POST") {
      return route.fulfill({ json: {
        accessToken: "ap-reversal-e2e-token",
        userId: "a8000000-0000-4000-8000-000000000001",
        companyId,
        role: "FinanceReviewer",
        permissions,
        expiresAt: "2027-12-31T23:59:59Z",
      }});
    }
    if (path === "/auth/companies") return route.fulfill({ json: [{ id: companyId, name: "AP Reversal Test Company", isActive: true }] });
    if (path === "/ap/payments" && request.method() === "GET") return route.fulfill({ json: [{
      id: paymentId, paymentNo: "PAY-REV-001", supplierId,
      paymentDate: "2026-12-29", currency: "USD", amount: 250,
      bankReference: "BANK-001", canReverse: !reversed
    }] });
    if (path === `/ap/payments/${paymentId}/reverse` && request.method() === "POST") {
      reversalRequest = request.postDataJSON();
      reversed = true;
      return route.fulfill({ json: { id: paymentId, reversalStatus: "Posted" } });
    }
    return route.fulfill({ json: [] });
  });

  await page.goto("/ap");
  await expect(page.getByRole("heading", { name: "Accounts Payable" })).toBeVisible();
  await page.getByRole("button", { name: "Payments" }).click();
  await expect(page.getByRole("button", { name: "Reverse payment" })).toBeVisible();
  await page.getByRole("button", { name: "Reverse payment" }).click();

  await expect.poll(() => reversalRequest?.reason).toBe("Duplicate supplier payment");
  expect(reversalRequest.reversalDate).toBeTruthy();
  expect(reversalRequest.bankReference).toBe("BANK-REV-001");
  await expect(page.getByText("Not reversible")).toBeVisible();
  await expect(page.getByRole("button", { name: "Reverse payment" })).toHaveCount(0);
});
