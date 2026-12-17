import { expect, test, type Page } from "@playwright/test";

const companyId = "a1f3a7aa-4a1c-4c4d-9d4f-4d8e9f3f0001";
const retainedId = "b1f3a7aa-4a1c-4c4d-9d4f-4d8e9f3f0001";

async function prepare(page: Page, permissions: string[]) {
  await page.addInitScript(({ companyId, permissions }) => {
    localStorage.setItem("apexerp_user", JSON.stringify({
      userId: "c1f3a7aa-4a1c-4c4d-9d4f-4d8e9f3f0001",
      companyId,
      email: "fiscal-year-e2e@example.test",
      role: "FinanceController",
      permissions,
      expiresAt: "2027-12-31T23:59:59Z",
    }));
  }, { companyId, permissions });

  const account = { id: retainedId, code: "3000", name: "Retained Earnings", type: "Equity", isActive: true, isPostable: true };
  const periods = Array.from({ length: 12 }, (_, i) => {
    const date = new Date(Date.UTC(2026, 3 + i, 1));
    const end = new Date(Date.UTC(date.getUTCFullYear(), date.getUTCMonth() + 1, 0));
    return {
      id: `period-${i + 1}`, year: date.getUTCFullYear(), periodNo: date.getUTCMonth() + 1,
      startDate: date.toISOString(), endDate: end.toISOString(), status: i === 11 ? "Open" : "Closed",
    };
  });
  const requests: Array<{ path: string; method: string; body?: any }> = [];

  await page.route("**/backend/api/v1/**", async route => {
    const request = route.request();
    const path = new URL(request.url()).pathname.replace("/backend/api/v1", "");
    const method = request.method();
    const body = method === "POST" || method === "PUT" ? request.postDataJSON() : undefined;
    if (method === "POST" || method === "PUT") requests.push({ path, method, body });

    if (path === "/auth/refresh" && method === "POST") return route.fulfill({ json: {
      accessToken: "fiscal-year-e2e-token", userId: "c1f3a7aa-4a1c-4c4d-9d4f-4d8e9f3f0001",
      companyId, role: "FinanceController", permissions, expiresAt: "2027-12-31T23:59:59Z",
    }});
    if (path === "/auth/companies") return route.fulfill({ json: [{ id: companyId, name: "Fiscal Year Test Company", isActive: true }] });
    if (path === "/gl/accounts") return route.fulfill({ json: [account] });
    if (path === "/gl/fiscal-year/retained-earnings-account" && method === "GET") return route.fulfill({ json: null });
    if (path === "/gl/fiscal-year/retained-earnings-account" && method === "PUT") return route.fulfill({ json: account });
    if (path === "/gl/fiscal-year/periods/ensure" && method === "POST") return route.fulfill({ json: {
      fiscalYearStart: "2026-04-01T00:00:00Z", fiscalYearEnd: "2027-03-31T00:00:00Z", periods,
    }});
    if (path === "/gl/fiscal-year/close" && method === "POST") return route.fulfill({ json: {
      fiscalYearStart: "2026-04-01T00:00:00Z", fiscalYearEnd: "2027-03-31T00:00:00Z",
      retainedEarningsAccountId: retainedId, alreadyClosed: false,
      closingJournal: { id: "journal-year-end", entryNo: "JE-202703-00001" },
    }});
    if (path.startsWith("/gl/fiscal-year/opening-balances")) return route.fulfill({ json: {
      fiscalYearStart: "2027-04-01T00:00:00Z", openingBalanceAsOf: "2027-03-31T00:00:00Z",
      accounts: [{ accountId: "cash", code: "1000", name: "Cash", type: "Asset", debit: 70, credit: 0, netDebitBalance: 70 }],
      netDebitDifference: 0, isBalanced: true,
    }});
    return route.fulfill({ json: [] });
  });
  return { requests };
}

test("finance controller configures retained earnings, prepares periods, posts the close and verifies opening balances", async ({ page }) => {
  const api = await prepare(page, ["controls.read", "gl.accounts.read", "gl.accounts.manage", "accounting.period.close"]);
  await page.goto("/period-close/year-end");

  await page.getByLabel("Retained-earnings account").selectOption(retainedId);
  await page.getByRole("button", { name: "Save configuration" }).click();
  await expect(page.getByText(/Retained earnings configured/)).toBeVisible();

  await page.getByLabel("Fiscal-year end date").fill("2027-03-31");
  await page.getByRole("button", { name: "Prepare 12 periods" }).click();
  await expect(page.getByText(/Fiscal-year periods prepared/)).toBeVisible();
  await expect(page.getByText("2027-03", { exact: true })).toBeVisible();

  await page.getByRole("button", { name: "Post fiscal-year closing journal" }).click();
  await expect(page.getByText(/JE-202703-00001/)).toBeVisible();

  await page.getByLabel("Next fiscal-year start date").fill("2027-04-01");
  await page.getByRole("button", { name: "Verify opening balances" }).click();
  await expect(page.getByText(/Opening balance-sheet accounts reconcile/)).toBeVisible();

  expect(api.requests).toContainEqual({ path: "/gl/fiscal-year/retained-earnings-account", method: "PUT", body: { accountId: retainedId } });
  expect(api.requests).toContainEqual({ path: "/gl/fiscal-year/periods/ensure", method: "POST", body: { asOfDate: "2027-03-31" } });
  expect(api.requests).toContainEqual({ path: "/gl/fiscal-year/close", method: "POST", body: { fiscalYearEnd: "2027-03-31" } });
});

test("users without accounting-period-close permission cannot prepare or post a fiscal year close", async ({ page }) => {
  await prepare(page, ["controls.read", "gl.accounts.read"]);
  await page.goto("/period-close/year-end");
  await page.getByLabel("Fiscal-year end date").fill("2027-03-31");
  await expect(page.getByRole("button", { name: "Prepare 12 periods" })).toBeDisabled();
  await expect(page.getByRole("button", { name: "Post fiscal-year closing journal" })).toBeDisabled();
});
