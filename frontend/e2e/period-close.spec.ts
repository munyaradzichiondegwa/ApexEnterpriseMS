import { expect, test, type Page } from "@playwright/test";

const companyId = "b0f3a7aa-4a1c-4c4d-9d4f-4d8e9f3f0001";
const closedPeriodId = "c0f3a7aa-4a1c-4c4d-9d4f-4d8e9f3f0001";
const lockedPeriodId = "d0f3a7aa-4a1c-4c4d-9d4f-4d8e9f3f0001";

async function preparePeriodClose(page: Page, permissions: string[]) {
  await page.addInitScript(({ companyId, permissions }) => {
    localStorage.setItem("apexerp_user", JSON.stringify({
      userId: "e9fcaef2-6c4c-4d80-8c84-4dfbc49b0001",
      companyId,
      email: "period-close-e2e@example.test",
      role: "FinanceController",
      permissions,
      expiresAt: "2027-12-31T23:59:59Z",
    }));
  }, { companyId, permissions });

  const periods = [
    { id: closedPeriodId, year: 2026, periodNo: 10, startDate: "2026-10-01T00:00:00Z", endDate: "2026-10-31T00:00:00Z", status: "Closed" },
    { id: lockedPeriodId, year: 2026, periodNo: 9, startDate: "2026-09-01T00:00:00Z", endDate: "2026-09-30T00:00:00Z", status: "Locked" },
  ];
  const reopenRequests: any[] = [];
  const lockRequests: any[] = [];

  await page.route("**/backend/api/v1/**", async (route) => {
    const request = route.request();
    const url = new URL(request.url());
    const path = url.pathname.replace("/backend/api/v1", "");

    if (path === "/auth/refresh" && request.method() === "POST") {
      return route.fulfill({ json: {
        accessToken: "period-close-e2e-token",
        userId: "e9fcaef2-6c4c-4d80-8c84-4dfbc49b0001",
        companyId,
        role: "FinanceController",
        permissions,
        expiresAt: "2027-12-31T23:59:59Z",
      }});
    }
    if (path === "/auth/companies") return route.fulfill({ json: [{ id: companyId, name: "Period Close Test Company", isActive: true }] });
    if (path === "/gl/periods" && request.method() === "GET") return route.fulfill({ json: periods });
    if (path === `/gl/periods/${closedPeriodId}/reopen` && request.method() === "POST") {
      const body = request.postDataJSON();
      reopenRequests.push(body);
      periods[0].status = "Open";
      return route.fulfill({ json: periods[0] });
    }
    if (path === `/gl/periods/${closedPeriodId}/lock` && request.method() === "POST") {
      const body = request.postDataJSON();
      lockRequests.push(body);
      periods[0].status = "Locked";
      return route.fulfill({ json: periods[0] });
    }
    if (path.startsWith("/controls/ops/period-close/")) return route.fulfill({ json: [] });
    return route.fulfill({ json: [] });
  });

  return { periods, reopenRequests, lockRequests };
}

test("authorised finance user can reopen a closed period with a recorded reason but cannot reopen a locked period", async ({ page }) => {
  const api = await preparePeriodClose(page, ["controls.read", "accounting.period.reopen"]);
  page.on("dialog", async (dialog) => {
    expect(dialog.type()).toBe("prompt");
    await dialog.accept("Approved correction after independent review.");
  });

  await page.goto("/period-close");
  await page.getByLabel("Accounting period").selectOption(closedPeriodId);
  await expect(page.getByRole("heading", { name: "Closed period" })).toBeVisible();
  await page.getByRole("button", { name: "Reopen period" }).click();

  await expect.poll(() => api.reopenRequests.length).toBe(1);
  expect(api.reopenRequests[0]).toEqual({ reason: "Approved correction after independent review." });
  await expect(page.getByRole("option", { name: /2026-10 · Open/ })).toHaveCount(1);

  await page.getByLabel("Accounting period").selectOption(lockedPeriodId);
  await expect(page.getByRole("heading", { name: "Locked period" })).toBeVisible();
  await expect(page.getByRole("button", { name: "Reopen period" })).toHaveCount(0);
});

test("authorised finance user can permanently lock a closed period with a recorded reason", async ({ page }) => {
  const api = await preparePeriodClose(page, ["controls.read", "accounting.period.close"]);
  page.on("dialog", async (dialog) => {
    expect(dialog.type()).toBe("prompt");
    await dialog.accept("Year-end review completed; no further adjustments are authorised.");
  });

  await page.goto("/period-close");
  await page.getByLabel("Accounting period").selectOption(closedPeriodId);
  await expect(page.getByRole("heading", { name: "Closed period" })).toBeVisible();
  await page.getByRole("button", { name: "Permanently lock period" }).click();

  await expect.poll(() => api.lockRequests.length).toBe(1);
  expect(api.lockRequests[0]).toEqual({ reason: "Year-end review completed; no further adjustments are authorised." });
  await expect(page.getByRole("option", { name: /2026-10 · Locked/ })).toHaveCount(1);
});

test("users without period-reopen permission cannot reopen a closed period", async ({ page }) => {
  await preparePeriodClose(page, ["controls.read"]);
  await page.goto("/period-close");
  await page.getByLabel("Accounting period").selectOption(closedPeriodId);
  await expect(page.getByRole("heading", { name: "Closed period" })).toBeVisible();
  await expect(page.getByText("You do not have permission to reopen or permanently lock accounting periods.")).toBeVisible();
  await expect(page.getByRole("button", { name: "Reopen period" })).toHaveCount(0);
});
