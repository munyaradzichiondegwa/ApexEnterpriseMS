import { expect, test } from "@playwright/test";

const companyId = "8e6c4f2d-0d18-4f4d-8c5f-1f5c7e0a0101";
const invoiceId = "8e6c4f2d-0d18-4f4d-8c5f-1f5c7e0a0102";

test("AP register reverses an unpaid posted invoice with a reason and refreshes its status", async ({ page }) => {
  const permissions = ["ap.invoices.post", "ap.payments.create"];
  let reversed = false;
  await page.addInitScript(({ companyId, permissions }) => {
    localStorage.setItem("apexerp_user", JSON.stringify({
      userId: "8e6c4f2d-0d18-4f4d-8c5f7e0a0103",
      companyId, email: "ap-reviewer@example.test", role: "APReviewer", permissions,
      expiresAt: "2027-12-31T23:59:59Z",
    }));
  }, { companyId, permissions });

  await page.route("**/backend/api/v1/**", async route => {
    const request = route.request();
    const path = new URL(request.url()).pathname.replace("/backend/api/v1", "");
    if (path === "/auth/refresh" && request.method() === "POST") {
      return route.fulfill({ json: {
        accessToken: "ap-reversal-e2e-token", userId: "8e6c4f2d-0d18-4f4d-8c5f7e0a0103",
        companyId, role: "APReviewer", permissions, expiresAt: "2027-12-31T23:59:59Z",
      }});
    }
    if (path === "/auth/companies") return route.fulfill({ json: [{ id: companyId, name: "AP reversal test company", isActive: true }] });
    if (path === "/ap/suppliers") return route.fulfill({ json: [{ id: "supplier-1", name: "Test Supplier", code: "SUP-1", isActive: true }] });
    if (path === "/ap/invoices") return route.fulfill({ json: [{
      id: invoiceId, invoiceNo: "AP-REV-001", supplier: { name: "Test Supplier" },
      invoiceDate: "2026-12-01T00:00:00Z", total: 125, currency: "USD", whtAmount: 0,
      outstanding: reversed ? 0 : 125, status: reversed ? "Cancelled" : "Posted",
    }] });
    if (path === "/ap/payments" || path === "/gl/accounts" || path === "/tax/codes") return route.fulfill({ json: [] });
    if (path === `/ap/invoices/${invoiceId}/reverse` && request.method() === "POST") {
      const body = request.postDataJSON() as { reversalDate: string; reason: string };
      expect(body.reason).toBe("Duplicate supplier invoice");
      expect(body.reversalDate).toBeTruthy();
      reversed = true;
      return route.fulfill({ json: { id: invoiceId, status: "Cancelled", reversalJournalEntryId: "reversal-journal-1" } });
    }
    return route.fulfill({ status: 404, json: { error: "Not found in AP reversal E2E fixture." } });
  });

  page.once("dialog", dialog => dialog.accept("Duplicate supplier invoice"));
  await page.goto("/ap");
  await expect(page.getByText("AP-REV-001")).toBeVisible();
  await page.getByRole("button", { name: "Reverse unpaid invoice" }).click();
  await expect(page.getByText("Cancelled", { exact: true })).toBeVisible();
});
