import { expect, test } from "@playwright/test";

const companyId = "c1000000-0000-4000-8000-000000000001";
const otherCompanyId = "c2000000-0000-4000-8000-000000000001";
const branchId = "c3000000-0000-4000-8000-000000000001";

test("organisation administrator creates a branch only within the selected legal company", async ({ page }) => {
  await page.addInitScript(({ companyId }) => {
    localStorage.setItem("apexerp_user", JSON.stringify({
      userId: "c4000000-0000-4000-8000-000000000001",
      companyId,
      email: "organisation-e2e@example.test",
      role: "Administrator",
      permissions: ["organisation.read", "organisation.manage", "organisation.branches.manage"],
      expiresAt: "2027-12-31T23:59:59Z",
    }));
  }, { companyId });

  const branches: any[] = [];
  const writes: Array<{ path: string; body: any }> = [];
  await page.route("**/backend/api/v1/**", async (route) => {
    const request = route.request();
    const path = new URL(request.url()).pathname.replace("/backend/api/v1", "");
    if (path === "/auth/refresh" && request.method() === "POST") {
      return route.fulfill({ json: {
        accessToken: "organisation-e2e-token",
        userId: "c4000000-0000-4000-8000-000000000001",
        companyId, role: "Administrator",
        permissions: ["organisation.read", "organisation.manage", "organisation.branches.manage"],
        expiresAt: "2027-12-31T23:59:59Z",
      } });
    }
    if (path === "/auth/companies" && request.method() === "GET") {
      return route.fulfill({ json: [{ id: companyId, name: "Tenant A Legal Company", isActive: true }] });
    }
    if (path === "/organisation/companies" && request.method() === "GET") {
      return route.fulfill({ json: [{
        id: companyId, name: "Tenant A Legal Company", functionalCurrency: "ZWG",
        baseCurrency: "ZWG", fiscalYearStartMonth: 1, timezone: "Africa/Harare",
        sector: "Commercial", isActive: true,
      }] });
    }
    if (path === "/organisation/subscription") return route.fulfill({ json: {
      status: "Active", plan: { name: "Test Plan", code: "TEST", maxSeats: 10, maxCompanies: 2, moduleCodesJson: "[\"*\"]", currency: "ZWG" },
      usage: { seats: 1, companyCount: 1 }, limits: { seats: 10, companies: 2 },
    } });
    if (path === "/organisation/deployment-profiles") return route.fulfill({ json: [] });
    if (path === "/organisation/jurisdiction-catalogue") return route.fulfill({ json: [] });
    if (path === "/organisation/jurisdictions") return route.fulfill({ json: [] });
    if (path === "/organisation/onboarding") return route.fulfill({ json: { status: "Provisioned", completedStepsJson: "[]" } });
    if (path === `/organisation/companies/${companyId}/branches` && request.method() === "GET") {
      return route.fulfill({ json: branches });
    }
    if (path === `/organisation/companies/${companyId}/members`) return route.fulfill({ json: [] });
    if (path === `/organisation/companies/${companyId}/roles`) return route.fulfill({ json: [] });
    if (path === `/organisation/companies/${companyId}/departments`) return route.fulfill({ json: [] });
    if (path === `/organisation/companies/${companyId}/cost-centres`) return route.fulfill({ json: [] });
    if (path === `/organisation/companies/${companyId}/segments`) return route.fulfill({ json: [] });
    if (path === `/organisation/companies/${companyId}/employees`) return route.fulfill({ json: [] });
    if (path === `/organisation/companies/${companyId}/branches` && request.method() === "POST") {
      const body = request.postDataJSON();
      writes.push({ path, body });
      const created = { id: branchId, ...body, isActive: true };
      branches.push(created);
      return route.fulfill({ status: 201, json: created });
    }
    if (path.includes(otherCompanyId)) {
      return route.fulfill({ status: 404, json: { error: "Company not found in this tenant." } });
    }
    return route.fulfill({ status: 404, json: { error: "Unexpected organisation API request." } });
  });

  await page.goto("/organisation");
  await expect(page.getByRole("heading", { name: "Organisation & Licensing" })).toBeVisible();
  await expect(page.getByLabel("Company being managed")).toHaveValue(companyId);
  await page.getByRole("button", { name: "Branches", exact: true }).click();
  await page.getByLabel("Branch code").fill("HQ");
  await page.getByLabel("Branch name").fill("Head Office");
  await page.getByRole("button", { name: "Add branch" }).click();

  await expect(page.getByRole("status")).toContainText("Branch created.");
  await expect(page.getByRole("cell", { name: "Head Office" })).toBeVisible();
  expect(writes).toEqual([{
    path: `/organisation/companies/${companyId}/branches`,
    body: { code: "HQ", name: "Head Office", parentBranchId: null },
  }]);
  await expect(page.getByLabel("Company being managed")).toHaveValue(companyId);
  expect(otherCompanyId).not.toBe(companyId);
});
