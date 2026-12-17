import { expect, test } from "@playwright/test";

const companyId = "b0f3a7aa-4a1c-4c4d-9d4f-4d8e9f3f0001";
const employeeId = "e9fcaef2-6c4c-4d80-8c84-4dfbc49b0001";

test("Payroll & HR manages departments, employee status and leave reversal", async ({ page }) => {
  await page.addInitScript(({ companyId }) => {
    localStorage.setItem("apexerp_user", JSON.stringify({
      userId: "f9fcaef2-6c4c-4d80-8c84-4dfbc49b0002",
      companyId,
      email: "payroll-e2e@example.test",
      role: "PayrollReviewer",
      permissions: ["payroll.read", "payroll.write", "payroll.runs.post"],
      expiresAt: "2027-12-31T23:59:59Z",
    }));
  }, { companyId });

  const employees: any[] = [{
    id: employeeId, employeeNo: "EMP-001", firstName: "Test", lastName: "Employee",
    position: "Analyst", departmentId: null, basicSalary: 1000, currency: "USD", isActive: true,
  }];
  const departments: any[] = [];
  const leaveRequests: any[] = [{
    id: "a9fcaef2-6c4c-4d80-8c84-4dfbc49b0003",
    employeeId, startDate: "2026-12-21T00:00:00", endDate: "2026-12-23T00:00:00",
    days: 3, leaveType: "Annual", status: 1, reason: "Family event",
  }];

  await page.route("**/backend/api/v1/**", async (route) => {
    const request = route.request();
    const url = new URL(request.url());
    const path = url.pathname.replace("/backend/api/v1", "");
    if (path === "/auth/refresh" && request.method() === "POST") {
      return route.fulfill({ json: {
        accessToken: "payroll-e2e-token", userId: "f9fcaef2-6c4c-4d80-8c84-4dfbc49b0002",
        companyId, role: "PayrollReviewer",
        permissions: ["payroll.read", "payroll.write", "payroll.runs.post"],
        expiresAt: "2027-12-31T23:59:59Z",
      }});
    }
    if (path === "/auth/companies") return route.fulfill({ json: [{ id: companyId, name: "Payroll test company", isActive: true }] });
    if (path === "/payroll/employees" && request.method() === "GET") return route.fulfill({ json: employees });
    if (path === "/payroll/runs" && request.method() === "GET") return route.fulfill({ json: [] });
    if (path === "/payroll/departments" && request.method() === "GET") return route.fulfill({ json: departments });
    if (path === "/payroll/leave-requests" && request.method() === "GET") return route.fulfill({ json: leaveRequests });
    if (path === "/gl/accounts") return route.fulfill({ json: [] });
    if (path === "/payroll/departments" && request.method() === "POST") {
      departments.push({ id: "d9fcaef2-6c4c-4d80-8c84-4dfbc49b0004", name: request.postDataJSON().name, isActive: true });
      return route.fulfill({ json: departments[departments.length - 1] });
    }
    if (path === `/payroll/employees/${employeeId}/status` && request.method() === "POST") {
      employees[0].isActive = request.postDataJSON().isActive;
      return route.fulfill({ json: employees[0] });
    }
    if (path.endsWith("/cancel") && request.method() === "POST") {
      leaveRequests[0].status = 3;
      leaveRequests[0].reason += "\\nCancelled: " + request.postDataJSON().reason;
      return route.fulfill({ json: { leave: leaveRequests[0], leaveDaysBalance: 22 } });
    }
    return route.fulfill({ json: [] });
  });

  page.on("dialog", async (dialog) => dialog.accept("Leave plans changed"));
  await page.goto("/payroll");

  await expect(page.getByRole("heading", { name: "Payroll & HR" })).toBeVisible();
  await page.getByRole("textbox", { name: "Department name" }).fill("Finance");
  await page.getByRole("button", { name: "Add department" }).click();
  await expect(page.getByText("Finance · Active")).toBeVisible();

  await page.getByRole("button", { name: "Deactivate" }).click();
  await expect(page.getByText("Inactive", { exact: true })).toBeVisible();

  await expect(page.getByText("Approved", { exact: true })).toBeVisible();
  await page.getByRole("button", { name: "Reverse approval" }).click();
  await expect(page.getByText("Cancelled", { exact: true })).toBeVisible();
});
