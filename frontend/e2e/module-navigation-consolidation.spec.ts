import { expect, test } from "@playwright/test";

const companyId = "d1480000-0000-4000-8000-000000000001";
const userId = "d1480000-0000-4000-8000-000000000002";

test("top-level navigation presents capabilities under their owning ERP modules", async ({ page }) => {
  const permissions = ["*"];
  await page.addInitScript(({ companyId, userId, permissions }) => {
    localStorage.setItem("apexerp_user", JSON.stringify({
      userId, companyId, email: "module-owner@example.test",
      role: "ModuleOwner", permissions, expiresAt: "2027-12-31T23:59:59Z",
    }));
  }, { companyId, userId, permissions });

  await page.route("**/backend/api/v1/**", async route => {
    const path = new URL(route.request().url()).pathname.replace("/backend/api/v1", "");
    if (path === "/auth/refresh") return route.fulfill({ json: {
      accessToken: "module-owner-token", userId, companyId,
      role: "ModuleOwner", permissions, expiresAt: "2027-12-31T23:59:59Z",
    }});
    if (path === "/auth/companies") return route.fulfill({ json: [
      { id: companyId, name: "Navigation Test Company", isActive: true },
    ]});
    return route.fulfill({ json: [] });
  });

  await page.setViewportSize({ width: 1440, height: 900 });
  await page.goto("/dashboard");

  for (const name of [
    "General Ledger", "Accounts Receivable", "Accounts Payable",
    "Cash & Bank", "Inventory", "Fixed Assets", "Supply Chain",
    "CRM & Sales", "Projects", "Manufacturing",
  ]) {
    await expect(page.getByRole("link", { name, exact: true })).toBeVisible();
  }

  for (const name of [
    "Accounting Automation", "Payables Controls",
    "Receivables Controls", "Sub-ledger Reconciliation",
  ]) {
    await expect(page.getByRole("link", { name, exact: true })).toHaveCount(0);
  }
});
