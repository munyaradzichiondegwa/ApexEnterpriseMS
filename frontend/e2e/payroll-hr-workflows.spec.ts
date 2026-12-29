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
  const statutoryReturns: any[] = [];
  const statutoryEvents: any[] = [];
  const statutoryEvidence: any[] = [];
  const lifecycleEvents: any[] = [];
  const payrollRunId = "c9fcaef2-6c4c-4d80-8c84-4dfbc49b0006";
  const payrollRun: any = {
    id: payrollRunId, periodMonth: 12, periodYear: 2026, currency: "USD", status: "Draft",
    createdBy: "preparer-user",
    lines: [{ id: "line-001", employeeId, basicPay: 1000, allowances: 50, grossPay: 1050,
      paye: 100, nssaEmployee: 45, nssaEmployer: 45, aidsLevy: 3, otherDeductions: 0, netPay: 902 }],
  };
  let payrollReview: any = {
    id: payrollRunId, status: "Draft", issueCount: 1,
    issues: ["Employee EMP-001 salary changed after calculation; recalculate the draft before review."],
    fingerprint: "draft-fingerprint", canRecordExceptions: true, exceptionRecorded: false,
    canReview: false, canPost: false, reviewed: false,
  };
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
    if (path === "/payroll/runs" && request.method() === "GET") return route.fulfill({ json: [payrollRun] });
    if (path === `/payroll/runs/${payrollRunId}` && request.method() === "GET") return route.fulfill({ json: payrollRun });
    if (path === `/payroll/runs/${payrollRunId}/review` && request.method() === "GET") return route.fulfill({ json: payrollReview });
    if (path === `/payroll/runs/${payrollRunId}/review/exceptions` && request.method() === "POST") {
      payrollReview = { ...payrollReview, canRecordExceptions: false, exceptionRecorded: true,
        exceptionEvidence: { runId: payrollRunId, fingerprint: payrollReview.fingerprint, issueCount: 1,
          issues: payrollReview.issues, observedBy: "reviewer", observedAtUtc: new Date().toISOString() } };
      return route.fulfill({ json: payrollReview.exceptionEvidence });
    }
    if (path === `/payroll/runs/${payrollRunId}/recalculate` && request.method() === "POST") {
      const allowances = request.postDataJSON().allowances;
      payrollRun.lines[0].allowances = allowances[employeeId];
      payrollRun.lines[0].grossPay = payrollRun.lines[0].basicPay + payrollRun.lines[0].allowances;
      payrollRun.lines[0].netPay = payrollRun.lines[0].grossPay - payrollRun.lines[0].paye - payrollRun.lines[0].nssaEmployee - payrollRun.lines[0].aidsLevy;
      payrollReview = { id: payrollRunId, status: "Draft", issueCount: 0, issues: [], fingerprint: "recalculated-fingerprint",
        canRecordExceptions: false, exceptionRecorded: false, canReview: true, canPost: false, reviewed: false };
      return route.fulfill({ json: { run: payrollRun, lines: payrollRun.lines, fingerprint: payrollReview.fingerprint } });
    }
    if (path === `/payroll/runs/${payrollRunId}/review/confirm` && request.method() === "POST") {
      payrollReview = { ...payrollReview, canReview: false, reviewed: true, reviewerId: "reviewer" };
      return route.fulfill({ json: { runId: payrollRunId, fingerprint: payrollReview.fingerprint, issueCount: 0, reviewerId: "reviewer" } });
    }
    if (path === "/payroll/departments" && request.method() === "GET") return route.fulfill({ json: departments });
    if (path.startsWith("/payroll/departments/") && request.method() === "PUT") {
      const department = departments.find(d => path.endsWith(d.id));
      Object.assign(department, request.postDataJSON());
      return route.fulfill({ json: department });
    }
    if (path === `/payroll/employees/${employeeId}/history` && request.method() === "GET") return route.fulfill({ json: lifecycleEvents });
    if (path === `/payroll/employees/${employeeId}/lifecycle` && request.method() === "POST") {
      const body = request.postDataJSON();
      if (body.eventType === "Rehire") employees[0].isActive = true;
      lifecycleEvents.unshift({ id: "lifecycle-" + lifecycleEvents.length, userId: "reviewer", timestamp: new Date().toISOString(), action: "Payroll.EmployeeLifecycle." + body.eventType, beforeValueJson: null, afterValueJson: JSON.stringify(body) });
      return route.fulfill({ json: { id: employeeId, employeeNo: "EMP-001", isActive: employees[0].isActive } });
    }
    if (path === "/payroll/leave-requests" && request.method() === "GET") return route.fulfill({ json: leaveRequests });
    if (path === "/payroll/statutory-returns" && request.method() === "GET") return route.fulfill({ json: statutoryReturns });
    if (path === "/payroll/statutory-returns/prepare" && request.method() === "POST") {
      const filingId = "b9fcaef2-6c4c-4d80-8c84-4dfbc49b0005";
      // Match ASP.NET's camelCase JSON contract used by the real API.
      const snapshot = {
        filingId, companyId, taxpayerTin: "TIN-TEST", year: 2026, month: 12,
        currency: "USD", employeeCount: 1, grossPayroll: 1000, paye: 100, nssaEmployee: 45,
        nssaEmployer: 45, aidsLevy: 3, totalLiability: 193,
        ytdGrossPayroll: 12000, ytdPaye: 1200, ytdNssaEmployee: 540, ytdNssaEmployer: 540,
        ytdAidsLevy: 36, ytdTotalLiability: 2316, payrollRunIds: [],
        preparedAtUtc: new Date().toISOString(), snapshotHash: "a".repeat(64),
      };
      statutoryReturns.push({ filingId, preparedAt: snapshot.preparedAtUtc, snapshot: JSON.stringify(snapshot) });
      statutoryEvents.push({ id: "audit-prepare", action: "PayrollStatutoryReturn.Prepared", timestamp: snapshot.preparedAtUtc, afterValueJson: JSON.stringify(snapshot) });
      return route.fulfill({ json: snapshot });
    }
    if (/\/payroll\/statutory-returns\/[^/]+\/evidence$/.test(path) && request.method() === "GET")
      return route.fulfill({ json: statutoryEvidence });
    if (/\/payroll\/statutory-returns\/[^/]+\/evidence$/.test(path) && request.method() === "POST") {
      const item = { id: "evidence-001", fileName: "zimra-return.pdf", contentType: "application/pdf", sizeBytes: 128, sha256: "a".repeat(64), description: "Submission receipt" };
      statutoryEvidence.push(item);
      return route.fulfill({ json: item });
    }
    if (path.endsWith("/schedule/ZIMRA") && request.method() === "GET") return route.fulfill({ json: { agency: "ZIMRA", scheduleType: "Management schedule", year: 2026, month: 12, rows: [], yearToDate: { paye: 100 } } });
    if (path.endsWith("/schedule/NSSA") && request.method() === "GET") return route.fulfill({ json: { agency: "NSSA", scheduleType: "Management schedule", year: 2026, month: 12, rows: [], yearToDate: { employeeContribution: 45 } } });
    if (/\/payroll\/statutory-returns\/[^/]+\/eligible-bank-transactions$/.test(path) && request.method() === "GET") {
      const agency = url.searchParams.get("agency") || "ZIMRA";
      const accepted = statutoryEvents.some(x => {
        if (x.action !== "PayrollStatutoryReturn.Acknowledged" && x.action !== "PayrollStatutoryReturn.Rejected") return false;
        const evidence = JSON.parse(x.afterValueJson);
        return evidence.agency === agency && evidence.accepted === true;
      });
      if (!accepted) return route.fulfill({ json: [] });
      const candidates: Record<string, any[]> = {
        ZIMRA: [{ id: "banktx-zimra-001", bankAccountId: "bank-account-usd", bankAccountName: "Main USD Bank", currency: "USD", transactionDate: new Date().toISOString(), amount: 103, reference: "BANK-PAY-001" }],
        NSSA: [{ id: "banktx-nssa-001", bankAccountId: "bank-account-usd", bankAccountName: "Main USD Bank", currency: "USD", transactionDate: new Date().toISOString(), amount: 90, reference: "NSSA-PAY-001" }],
      };
      const used = new Set(statutoryEvents.filter(x => x.action === "PayrollStatutoryReturn.PaymentConfirmed")
        .map(x => JSON.parse(x.afterValueJson).bankTransactionId));
      return route.fulfill({ json: (candidates[agency] || []).filter(x => !used.has(x.id)) });
    }
    if (path === "/payroll/statutory-returns/" + statutoryReturns[0]?.filingId && request.method() === "GET") {
      return route.fulfill({ json: statutoryEvents });
    }
    if (path.endsWith("/submission") && request.method() === "POST") {
      statutoryEvents.push({ id: "audit-submit", action: "PayrollStatutoryReturn.Submitted", timestamp: new Date().toISOString(), afterValueJson: JSON.stringify(request.postDataJSON()) });
      return route.fulfill({ json: { status: "Submitted" } });
    }
    if (path.endsWith("/acknowledgement") && request.method() === "POST") {
      statutoryEvents.push({ id: "audit-ack", action: request.postDataJSON().accepted ? "PayrollStatutoryReturn.Acknowledged" : "PayrollStatutoryReturn.Rejected", timestamp: new Date().toISOString(), afterValueJson: JSON.stringify(request.postDataJSON()) });
      return route.fulfill({ json: { status: request.postDataJSON().accepted ? "Acknowledged" : "Rejected" } });
    }
    if (path.endsWith("/payment") && request.method() === "POST") {
      statutoryEvents.push({ id: "audit-payment-" + statutoryEvents.length, action: "PayrollStatutoryReturn.PaymentConfirmed", timestamp: new Date().toISOString(), afterValueJson: JSON.stringify(request.postDataJSON()) });
      return route.fulfill({ json: { bankTransactionId: request.postDataJSON().bankTransactionId, outstanding: 0 } });
    }
    if (path === "/gl/accounts") return route.fulfill({ json: [] });
    if (path === "/payroll/departments" && request.method() === "POST") {
      departments.push({ id: "d9fcaef2-6c4c-4d80-8c84-4dfbc49b0004", name: request.postDataJSON().name, isActive: true });
      return route.fulfill({ json: departments[departments.length - 1] });
    }
    if (path === `/payroll/employees/${employeeId}/status` && request.method() === "POST") {
      employees[0].isActive = request.postDataJSON().isActive;
      lifecycleEvents.unshift({ id: "status-" + lifecycleEvents.length, userId: "reviewer", timestamp: new Date().toISOString(), action: "Payroll.EmployeeLifecycle.StatusChanged", beforeValueJson: null, afterValueJson: JSON.stringify({ isActive: employees[0].isActive }) });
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
  await expect(page.getByText("Finance", { exact: true }).first()).toBeVisible();
  await page.getByRole("button", { name: "Edit", exact: true }).first().click();
  await page.getByLabel("Edit department name").fill("Finance & Administration");
  await page.getByRole("button", { name: "Save department" }).click();
  await expect(page.getByText("Finance & Administration", { exact: true }).first()).toBeVisible();

  await page.getByRole("button", { name: "Deactivate" }).click();
  await expect(page.getByText("Inactive", { exact: true })).toBeVisible();
  await page.getByRole("button", { name: "History" }).click();
  await expect(page.getByRole("heading", { name: /Employment history/ })).toBeVisible();
  await page.getByLabel("Lifecycle event").selectOption("Rehire");
  await page.getByLabel("Reason / reference").fill("Rehire after contract renewal");
  await page.getByRole("button", { name: "Record lifecycle event" }).click();
  await expect(page.getByText("Rehire", { exact: true }).first()).toBeVisible();

  await expect(page.getByText("Approved", { exact: true })).toBeVisible();
  await page.getByRole("button", { name: "Reverse approval" }).click();
  await expect(page.getByText("Cancelled", { exact: true })).toBeVisible();

  await page.getByRole("button", { name: "Open", exact: true }).click();
  await expect(page.getByText(/1 exception\(s\)/)).toBeVisible();
  await page.getByRole("button", { name: "Record payroll exceptions" }).click();
  await expect(page.getByText(/Recorded exception evidence/)).toBeVisible();
  await page.getByRole("button", { name: "Recalculate draft" }).click();
  await expect(page.getByText(/Payroll review · 0 exception\(s\)/)).toBeVisible();
  await page.getByRole("button", { name: "Confirm independent review" }).click();
  await expect(page.getByText(/Independent payroll review recorded/)).toBeVisible();

  await page.getByRole("button", { name: "Prepare return snapshot" }).click();
  await expect(page.getByRole("heading", { name: /Filing evidence/ })).toBeVisible();
  await expect(page.getByText(/No eligible payment is available/)).toBeVisible();
  await page.locator('input[type="file"]').setInputFiles({ name: "zimra-return.pdf", mimeType: "application/pdf", buffer: Buffer.from("%PDF-1.4 test filing evidence") });
  await page.getByPlaceholder("Submission receipt, acknowledgement or payment proof").fill("ZIMRA submission receipt");
  await page.getByRole("button", { name: "Upload evidence" }).click();
  await expect(page.getByText("zimra-return.pdf")).toBeVisible();
  await page.getByRole("button", { name: "ZIMRA schedule" }).click();
  await expect(page.getByText(/ZIMRA management schedule/)).toBeVisible();
  await page.getByRole("button", { name: "NSSA schedule" }).click();
  await expect(page.getByText(/NSSA management schedule/)).toBeVisible();
  await page.getByPlaceholder("Submission reference").fill("ZIMRA-SUB-001");
  await page.getByPlaceholder("Evidence reference / URI").nth(0).fill("evidence://zimra/submission/001");
  await page.getByRole("button", { name: "Record submission" }).click();
  await expect(page.getByText(/Submitted ·/)).toBeVisible();

  await page.getByPlaceholder("Acknowledgement reference").fill("ZIMRA-ACK-001");
  await page.getByPlaceholder("Evidence reference / URI").nth(1).fill("evidence://zimra/ack/001");
  await page.getByRole("button", { name: "Record acknowledgement" }).click();
  await expect(page.getByText(/Acknowledged ·/)).toBeVisible();

  await page.getByLabel("Certified bank payment transaction").selectOption("banktx-zimra-001");
  await page.getByPlaceholder("Payment filing evidence reference / URI").fill("evidence://bank/payment/001");
  await page.getByRole("button", { name: "Record linked payment" }).click();
  await expect(page.getByText(/PaymentConfirmed ·/)).toBeVisible();

  await page.getByLabel("Submission agency").selectOption("NSSA");
  await page.getByPlaceholder("Submission reference").fill("NSSA-SUB-001");
  await page.getByPlaceholder("Evidence reference / URI").nth(0).fill("evidence://nssa/submission/001");
  await page.getByRole("button", { name: "Record submission" }).click();

  await page.getByLabel("Acknowledgement agency").selectOption("NSSA");
  await page.getByPlaceholder("Acknowledgement reference").fill("NSSA-ACK-001");
  await page.getByPlaceholder("Evidence reference / URI").nth(1).fill("evidence://nssa/ack/001");
  await page.getByRole("button", { name: "Record acknowledgement" }).click();

  await page.getByLabel("Payment agency").selectOption("NSSA");
  await page.getByLabel("Certified bank payment transaction").selectOption("banktx-nssa-001");
  await page.getByPlaceholder("Payment filing evidence reference / URI").fill("evidence://nssa/payment/001");
  await page.getByRole("button", { name: "Record linked payment" }).click();
  await expect(page.getByText(/PaymentConfirmed ·/).last()).toBeVisible();
});
