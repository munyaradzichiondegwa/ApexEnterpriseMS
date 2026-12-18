import { expect, test } from "@playwright/test";

const platformToken = "platform-issued-e2e-token";
const planId = "b1000000-0000-4000-8000-000000000001";
const tenantId = "b2000000-0000-4000-8000-000000000001";

test("platform control plane requires its dedicated token and provisions plans and tenants", async ({ page }) => {
  const plans: any[] = [{
    id: planId, code: "TEST-STARTER", name: "Test Starter", maxSeats: 10, maxCompanies: 1,
    moduleCodesJson: "[\"*\"]", monthlyPrice: 0, currency: "USD", isActive: true,
  }];
  const tenants: any[] = [];
  const authorisedRequests: string[] = [];

  await page.route("**/api/platform/**", async (route) => {
    const request = route.request();
    const path = new URL(request.url()).pathname;
    const token = request.headers().authorization;
    if (token !== `Bearer ${platformToken}`) {
      return route.fulfill({ status: 403, json: { error: "A dedicated platform administrator identity is required." } });
    }
    authorisedRequests.push(`${request.method()} ${path}`);

    if (path.endsWith("/overview") && request.method() === "GET") {
      return route.fulfill({ json: { tenants: tenants.length, activeTenants: tenants.length, failedLifecycleJobs: 0, pendingSupportApprovals: 0 } });
    }
    if (path.endsWith("/tenants") && request.method() === "GET") {
      return route.fulfill({ json: { items: tenants } });
    }
    if (path.endsWith("/plans") && request.method() === "GET") {
      return route.fulfill({ json: plans });
    }
    if (path.endsWith("/plans") && request.method() === "POST") {
      const body = request.postDataJSON();
      const created = { ...body, id: "b3000000-0000-4000-8000-000000000001", isActive: true, moduleCodesJson: JSON.stringify(body.moduleCodes) };
      plans.push(created);
      return route.fulfill({ status: 201, json: { id: created.id, code: created.code } });
    }
    if (path.endsWith("/tenants") && request.method() === "POST") {
      const body = request.postDataJSON();
      tenants.push({ id: tenantId, name: body.organisationName, legalName: null, isActive: true, companyCount: 1 });
      return route.fulfill({ status: 201, json: {
        tenantId, companyId: "b4000000-0000-4000-8000-000000000001",
        invitationToken: null, invitationEmailSent: true,
        invitationExpiresAt: "2027-01-01T00:00:00Z", onboardingStatus: "Provisioned",
      } });
    }
    return route.fulfill({ status: 404, json: { error: "Unexpected platform API request." } });
  });

  await page.goto("/platform/admin");
  await page.getByLabel("Platform access token").fill(platformToken);
  await page.getByRole("button", { name: "Open control plane" }).click();
  await expect(page.getByRole("heading", { name: "Platform control plane" })).toBeVisible();

  await page.getByLabel("Plan code").fill("E2E-STARTER");
  await page.getByLabel("Plan name").fill("E2E Starter Plan");
  await page.getByRole("button", { name: "Create plan" }).click();
  await expect(page.getByRole("status")).toContainText("Subscription plan created.");

  await page.getByLabel("Organisation name").fill("E2E Customer Organisation");
  await page.getByLabel("Initial legal company").fill("E2E Legal Company");
  await page.getByLabel("Initial administrator email").fill("admin@example.test");
  await page.getByRole("button", { name: "Provision tenant" }).click();
  await expect(page.getByRole("status")).toContainText(tenantId);
  await expect(page.getByRole("cell", { name: "E2E Customer Organisation" })).toBeVisible();

  expect(authorisedRequests).toContain("POST /backend/api/platform/plans");
  expect(authorisedRequests).toContain("POST /backend/api/platform/tenants");
});

test("tenant administrator credentials are rejected by the platform token gate", async ({ page }) => {
  await page.route("**/api/platform/**", route =>
    route.fulfill({ status: 403, json: { error: "A dedicated platform administrator identity is required." } }));

  await page.goto("/platform/admin");
  await page.getByLabel("Platform access token").fill("tenant-super-admin-token");
  await page.getByRole("button", { name: "Open control plane" }).click();
  await expect(page.locator('p[role="alert"]')).toContainText(
    "Platform token rejected. It must be issued by the configured platform identity issuer with platform_admin=true.",
  );
  await expect(page.getByRole("heading", { name: "Platform control plane" })).toHaveCount(0);
});
