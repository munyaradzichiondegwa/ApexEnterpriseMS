import { expect, test } from "@playwright/test";

const companyId = "fa000000-0000-4000-8000-000000000101";
const userId = "fa000000-0000-4000-8000-000000000102";
const assetId = "fa000000-0000-4000-8000-000000000103";
const batchId = "fa000000-0000-4000-8000-000000000104";

test("fixed-asset physical verification records found and unregistered tags and closes with missing assets", async ({ page }) => {
  const permissions = ["fixed-assets.read", "fixed-assets.write"];
  await page.addInitScript(({ companyId, userId, permissions }) => {
    localStorage.setItem("apexerp_user", JSON.stringify({
      userId, companyId, email: "asset-verification-e2e@example.test",
      role: "FixedAssetController", permissions, expiresAt: "2027-12-31T23:59:59Z",
    }));
  }, { companyId, userId, permissions });

  const batch = {
    id: batchId, batchNo: "AVB-2026-00001",
    verificationDate: "2026-12-25T10:00:00Z", location: "Plant A",
    performedBy: userId, isComplete: false,
  };
  const asset = {
    id: assetId, assetNo: "FA-001", name: "Plant equipment", categoryId: "fa000000-0000-4000-8000-000000000105",
    acquisitionDate: "2025-01-01", acquisitionCost: 1000, depreciationMethod: "StraightLine",
    usefulLifeMonths: 60, residualValue: 0, accumulatedDepreciation: 0, currentNbv: 1000,
    status: "Active", assetTagValue: "TAG-001",
  };
  let activeBatch: typeof batch | null = null;
  let scans: Array<Record<string, unknown>> = [];

  await page.route("**/backend/api/v1/**", async route => {
    const request = route.request();
    const path = new URL(request.url()).pathname.replace("/backend/api/v1", "");
    if (path === "/auth/refresh" && request.method() === "POST") {
      return route.fulfill({ json: {
        accessToken: "asset-verification-e2e-token", userId, companyId,
        role: "FixedAssetController", permissions, expiresAt: "2027-12-31T23:59:59Z",
      }});
    }
    if (path === "/auth/companies") return route.fulfill({ json: [{ id: companyId, name: "Asset verification company", isActive: true }] });
    if (path === "/fixed-assets/assets") return route.fulfill({ json: [asset] });
    if (path === "/fixed-assets/categories") return route.fulfill({ json: [] });
    if (path === "/fixed-assets/assets/" + assetId + "/depreciation-schedule") return route.fulfill({ json: [] });
    if (path === "/gl/accounts") return route.fulfill({ json: [] });
    if (path === "/fixed-assets/accounting-settings/revaluation-loss") return route.fulfill({ json: { accountId: null } });
    if (path === "/gl/cost-centres") return route.fulfill({ json: [] });
    if (path === "/fixed-assets/reconciliation/lifecycle") return route.fulfill({ json: {
      assetCount: 1, exceptionCount: 0, reconciled: true, rows: [], controlAccounts: [],
    }});
    if (path === "/fixed-assets/asset-verification/batches" && request.method() === "GET") {
      return route.fulfill({ json: activeBatch ? [{ ...activeBatch, scanCount: scans.length }] : [] });
    }
    if (path === "/fixed-assets/asset-verification/batches" && request.method() === "POST") {
      expect(request.postDataJSON()).toEqual({ location: "Plant A" });
      activeBatch = { ...batch };
      return route.fulfill({ status: 201, json: activeBatch });
    }
    if (path === "/fixed-assets/asset-verification/batches/" + batchId && request.method() === "GET") {
      if (!activeBatch) return route.fulfill({ status: 404, json: { error: "Not found" } });
      return route.fulfill({ json: { ...activeBatch, scans } });
    }
    if (path === "/fixed-assets/asset-verification/batches/" + batchId + "/scans" && request.method() === "POST") {
      const body = request.postDataJSON();
      const isRegistered = body.scannedTagValue === "TAG-001";
      scans = [...scans, {
        id: "fa000000-0000-4000-8000-000000000106",
        fixedAssetId: isRegistered ? assetId : null,
        scannedTagValue: body.scannedTagValue,
        result: isRegistered ? (body.observedConditionNotes ? "ConditionChanged" : "Found") : "Unregistered",
        conditionNotes: body.observedConditionNotes,
        scannedAt: "2026-12-25T10:01:00Z",
      }];
      return route.fulfill({ json: scans[scans.length - 1] });
    }
    if (path === "/fixed-assets/asset-verification/batches/" + batchId + "/complete" && request.method() === "POST") {
      activeBatch = { ...batch, isComplete: true };
      scans = [...scans, {
        id: "fa000000-0000-4000-8000-000000000107",
        fixedAssetId: "fa000000-0000-4000-8000-000000000108",
        scannedTagValue: "TAG-MISSING", result: "Missing",
        conditionNotes: null, scannedAt: "2026-12-25T10:02:00Z",
      }];
      return route.fulfill({ json: { ...activeBatch, scans } });
    }
    return route.fulfill({ status: 404, json: { error: "Unmocked fixed-asset verification request: " + request.method() + " " + path } });
  });

  await page.goto("/fixed-assets");
  await page.getByRole("button", { name: "Physical verification" }).click();
  await expect(page.getByRole("heading", { name: "Start a physical verification" })).toBeVisible();
  await page.locator('input[maxlength="200"]:visible').fill("Plant A");
  await page.getByRole("button", { name: "Start verification batch" }).click();
  await expect(page.getByText("AVB-2026-00001", { exact: true }).first()).toBeVisible();

  await page.locator('input[maxlength="256"]:visible').fill("TAG-001");
  await page.locator('input[maxlength="1000"]:visible').fill("Casing damaged");
  await page.getByRole("button", { name: "Record scan" }).click();
  await expect(page.getByText("ConditionChanged", { exact: true })).toBeVisible();

  await page.locator('input[maxlength="256"]:visible').fill("TAG-UNKNOWN");
  await page.getByRole("button", { name: "Record scan" }).click();
  await expect(page.getByText("Unregistered", { exact: true })).toBeVisible();

  await page.getByRole("button", { name: "Complete batch" }).click();
  await expect(page.getByText("Missing", { exact: true })).toBeVisible();
  await expect(page.getByText("Batch is immutable.", { exact: false })).toBeVisible();
  await expect(page.getByRole("button", { name: "Record scan" })).toHaveCount(0);
});
