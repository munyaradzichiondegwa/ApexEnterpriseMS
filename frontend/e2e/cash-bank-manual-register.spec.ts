import { expect, test } from "@playwright/test";

const companyId = "a2b3c4d5-1111-4222-8333-444455556666";
const bankAccountId = "b2c3d4e5-2222-4333-8444-555566667777";
const journalId = "c3d4e5f6-3333-4444-8555-666677778888";

test("Cash & Bank registers an already-posted manual journal once without posting a second GL journal", async ({ page }) => {
  await page.addInitScript(({ companyId }) => {
    localStorage.setItem("apexerp_user", JSON.stringify({
      userId: "d4e5f6a7-4444-4555-8666-777788889999",
      companyId,
      email: "cashbank-e2e@example.test",
      role: "CashManager",
      permissions: ["cashbank.read", "cashbank.write"],
      expiresAt: "2027-12-31T23:59:59Z",
    }));
  }, { companyId });

  const transactions: any[] = [];
  const eligibleJournals: any[] = [{
    journalEntryId: journalId, entryNo: "TAX-MANUAL-001",
    reference: "PAYROLL-STATUTORY:1234567890ABCDEF1234567890ABCDEF:ZIMRA",
    description: "ZIMRA statutory payment", entryDate: "2026-12-10T00:00:00Z",
    currency: "USD", bankDebit: 25, bankCredit: 0,
  }];
  let registeredBody: any = null;

  await page.route("**/backend/api/v1/**", async (route) => {
    const request = route.request();
    const url = new URL(request.url());
    const path = url.pathname.replace("/backend/api/v1", "");

    if (path === "/auth/refresh" && request.method() === "POST") {
      return route.fulfill({ json: {
        accessToken: "cashbank-e2e-token", userId: "d4e5f6a7-4444-4555-8666-777788889999",
        companyId, role: "CashManager",
        permissions: ["cashbank.read", "cashbank.write"],
        expiresAt: "2027-12-31T23:59:59Z",
      }});
    }
    if (path === "/auth/companies") {
      return route.fulfill({ json: [{ id: companyId, name: "Cashbank test company", isActive: true }] });
    }
    if (path === "/cashbank/accounts" && request.method() === "GET") {
      return route.fulfill({ json: [{
        id: bankAccountId, name: "Main USD Bank", bankName: "Test Bank",
        accountNo: "TEST-001", currency: "USD", currentBalance: 1000,
      }] });
    }
    if (path === "/cashbank/eligible-gl-accounts" && request.method() === "GET") {
      return route.fulfill({ json: [] });
    }
    if (path === `/cashbank/accounts/${bankAccountId}/transactions` && request.method() === "GET") {
      return route.fulfill({ json: transactions });
    }
    if (path === `/cashbank/accounts/${bankAccountId}/eligible-journals` && request.method() === "GET") {
      return route.fulfill({ json: eligibleJournals });
    }
    if (path === `/cashbank/accounts/${bankAccountId}/transactions` && request.method() === "POST") {
      registeredBody = request.postDataJSON();
      const transaction = {
        id: "banktx-registered-001", companyId, bankAccountId,
        transactionDate: "2026-12-10T00:00:00Z", description: "ZIMRA statutory payment",
        debit: 25, credit: 0, reference: registeredBody.bankReference,
        isReconciled: false, journalEntryId: registeredBody.journalEntryId,
      };
      transactions.push(transaction);
      eligibleJournals.splice(0, 1);
      return route.fulfill({ json: transaction });
    }
    return route.continue();
  });

  await page.goto("/cash-bank");
  await expect(page.getByRole("heading", { name: "Cash & Bank" })).toBeVisible();
  await page.getByRole("row").filter({ hasText: "Main USD Bank" }).click();
  await expect(page.getByRole("heading", { name: "Transactions" })).toBeVisible();

  await page.getByLabel("Posted journal").selectOption(journalId);
  await page.getByPlaceholder("Reference shown on the bank statement").fill("ZIMRA-BANK-REF-001");
  await page.getByRole("button", { name: "Register cashbook movement" }).click();

  await expect(page.getByText("ZIMRA-BANK-REF-001")).toBeVisible();
  await expect(page.getByText("25.00")).toBeVisible();
  await expect(page.getByText("Register posted manual bank journal")).toBeVisible();
  expect(registeredBody).toEqual({
    journalEntryId: journalId,
    bankReference: "ZIMRA-BANK-REF-001",
  });
  expect(transactions).toHaveLength(1);
  expect(transactions[0].debit).toBe(25);
  expect(transactions[0].credit).toBe(0);
  expect(transactions[0].isReconciled).toBe(false);
});
