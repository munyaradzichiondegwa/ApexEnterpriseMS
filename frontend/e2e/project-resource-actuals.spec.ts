import { expect, test } from "@playwright/test";

test("project resource completion submits measured actuals, not planned values", async ({ page }) => {
  const companyId = "bc000000-0000-4000-8000-000000000001";
  const projectId = "bc000000-0000-4000-8000-000000000002";
  const planId = "bc000000-0000-4000-8000-000000000003";
  const permissions = ["projects.read", "projects.write", "reports.financial.read"];
  await page.addInitScript(({ companyId, permissions }) => {
    localStorage.setItem("apexerp_user", JSON.stringify({
      userId: "bc000000-0000-4000-8000-000000000009", companyId,
      email: "project-e2e@example.test", role: "Admin", permissions, expiresAt: "2027-12-31T23:59:59Z"
    }));
  }, { companyId, permissions });
  let completed = false;
  let submitted: unknown;
  await page.route("**/backend/api/v1/**", async route => {
    const req = route.request();
    const path = new URL(req.url()).pathname.replace("/backend/api/v1", "");
    if (path === "/auth/refresh") return route.fulfill({ json: { accessToken: "project-token", companyId, permissions, role: "Admin", expiresAt: "2027-12-31T23:59:59Z" } });
    if (path === "/auth/companies") return route.fulfill({ json: [{ id: companyId, name: "Project company", isActive: true }] });
    if (path === "/projects") return route.fulfill({ json: [{ id: projectId, projectNo: "PRJ-1", name: "Delivery", status: "Active", startDate: "2026-12-01", budget: 1000 }] });
    if (path === "/projects/resource-plans/" + planId + "/complete" && req.method() === "POST") {
      submitted = req.postDataJSON(); completed = true;
      return route.fulfill({ json: {} });
    }
    if (path === "/projects/" + projectId + "/resource-plans") return route.fulfill({ json: [{
      id: planId, resourceType: "Employee", resourceName: "Engineer hours",
      plannedQuantity: 10, plannedUnitCost: 20, actualQuantity: completed ? 8 : 0,
      actualCost: completed ? 160 : 0, status: completed ? "Completed" : "Approved"
    }] });
    if (path.endsWith("/budget-vs-actual")) return route.fulfill({ json: { budget: 1000, actual: 0, variancePct: 0 } });
    return route.fulfill({ json: [] });
  });
  await page.goto("/projects");
  await page.getByRole("button", { name: "Delivery", exact: true }).click();
  await page.getByRole("button", { name: /delivery/i }).filter({ hasText: /delivery/i }).last().click();
  await expect(page.getByText("Engineer hours")).toBeVisible();
  const card = page.locator(".rounded.border.p-2").filter({ hasText: "Engineer hours" });
  await card.locator('input[type="number"]').nth(0).fill("8");
  await card.locator('input[type="number"]').nth(1).fill("160");
  await card.getByRole("button", { name: "Reconcile and complete" }).click();
  await expect.poll(() => submitted).toEqual({ actualQuantity: 8, actualCost: 160 });
  await expect(card.getByText(/Completed/)).toBeVisible();
});
