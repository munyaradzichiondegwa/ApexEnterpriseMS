import { expect, test } from "@playwright/test";

const companyId = "b0f3a7aa-4a1c-4c4d-9d4f-4d8e9f3f0001";

test("reconciliation workspace exposes payroll statutory and invoice tax bridges", async ({ page }) => {
  const permissions = ["controls.read", "controls.reconciliation.read", "controls.reconciliation.run"];
  await page.addInitScript(({ companyId, permissions }) => {
    localStorage.setItem("apexerp_user", JSON.stringify({
      userId: "e9fcaef2-6c4c-4d80-8c84-4dfbc49b0001",
      companyId,
      email: "controls-reviewer@example.test",
      role: "ControlsReviewer",
      permissions,
      expiresAt: "2027-12-31T23:59:59Z",
    }));
  }, { companyId, permissions });

  await page.route("**/backend/api/v1/**", async (route) => {
    const request = route.request();
    const path = new URL(request.url()).pathname.replace("/backend/api/v1", "");
    if (path === "/auth/refresh" && request.method() === "POST") {
      return route.fulfill({ json: {
        accessToken: "controls-e2e-access-token",
        userId: "e9fcaef2-6c4c-4d80-8c84-4dfbc49b0001",
        companyId,
        role: "ControlsReviewer",
        permissions,
        expiresAt: "2027-12-31T23:59:59Z",
      }});
    }
    if (path === "/auth/companies") {
      return route.fulfill({ json: [{ id: companyId, name: "Controls Test Company", isActive: true }] });
    }
    if (path === "/controls/ops/reconciliations") {
      return route.fulfill({ json: [] });
    }
    return route.fulfill({ status: 404, json: { error: "Not found in reconciliation E2E fixture." } });
  });

  await page.goto("/reconciliation");
  await expect(page.getByRole("heading", { name: "Sub-ledger to General Ledger reconciliation" })).toBeVisible();
  await expect(page.getByText("PayrollStatutory", { exact: true })).toBeVisible();
  await expect(page.getByText("Tax", { exact: true })).toBeVisible();
  await expect(page.getByText("Inventory", { exact: true })).toBeVisible();
  await expect(page.getByText("Project", { exact: true })).toBeVisible();
  await expect(page.getByText("Grant", { exact: true })).toBeVisible();
  await expect(page.getByText("PublicSector", { exact: true })).toBeVisible();
});
