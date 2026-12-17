"use client";

import { useEffect, useState } from "react";
import AppShell from "@/components/AppShell";
import { api, extractErrorMessage } from "@/lib/api";

export default function PayrollPage() {
  const [employees, setEmployees] = useState<any[]>([]);
  const [runs, setRuns] = useState<any[]>([]);
  const [leaveRequests, setLeaveRequests] = useState<any[]>([]);
  const [leaveForm, setLeaveForm] = useState({ employeeId: "", startDate: "", endDate: "", leaveType: "Annual", reason: "" });
  const [departments, setDepartments] = useState<any[]>([]);
  const [departmentName, setDepartmentName] = useState("");
  const [accounts, setAccounts] = useState<any[]>([]);
  const [selectedRun, setSelectedRun] = useState<any>(null);
  const [payslip, setPayslip] = useState<any>(null);
  const [runReview, setRunReview] = useState<any>(null);
  const [postingAccounts, setPostingAccounts] = useState({ salariesExpenseAccountId: "", nssaEmployerExpenseAccountId: "", payeControlAccountId: "", nssaControlAccountId: "", aidsLevyControlAccountId: "", netPayControlAccountId: "" });
  const [error, setError] = useState<string | null>(null);
  const [msg, setMsg] = useState<string | null>(null);
  const [newEmployee, setNewEmployee] = useState({ employeeNo: "", firstName: "", lastName: "", position: "", startDate: "", basicSalary: 0, currency: "USD", departmentId: "" });
  const [runForm, setRunForm] = useState({ month: new Date().getMonth() + 1, year: new Date().getFullYear() });

  function load() {
    api.get("/payroll/employees").then((r) => setEmployees(r.data)).catch((e) => setError(extractErrorMessage(e)));
    api.get("/payroll/runs").then((r) => setRuns(r.data)).catch((e) => setError(extractErrorMessage(e)));
    api.get("/payroll/departments").then((r) => setDepartments(r.data)).catch((e) => setError(extractErrorMessage(e)));
    api.get("/payroll/leave-requests").then((r) => setLeaveRequests(r.data)).catch((e) => setError(extractErrorMessage(e)));
    api.get("/gl/accounts").then((r) => setAccounts(r.data.filter((x: any) => x.isActive))).catch(() => {});
  }
  useEffect(load, []);

  async function createDepartment(e: React.FormEvent) {
    e.preventDefault();
    try {
      await api.post("/payroll/departments", { name: departmentName.trim() });
      setDepartmentName("");
      setMsg("Department created.");
      load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function setEmployeeActive(employee: any) {
    try {
      await api.post(`/payroll/employees/${employee.id}/status`, { isActive: !employee.isActive });
      setMsg(employee.isActive ? "Employee deactivated." : "Employee reactivated.");
      load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function cancelLeave(id: string) {
    const reason = window.prompt("Reason for cancelling this leave request:");
    if (!reason?.trim()) return;
    try {
      await api.post(`/payroll/leave-requests/${id}/cancel`, { reason });
      setMsg("Leave request cancelled; approved annual leave balance was restored where applicable.");
      load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function createEmployee(e: React.FormEvent) {
    e.preventDefault();
    try {
      await api.post("/payroll/employees", { ...newEmployee, departmentId: newEmployee.departmentId || null });
      setNewEmployee({ employeeNo: "", firstName: "", lastName: "", position: "", startDate: "", basicSalary: 0, currency: "USD", departmentId: "" });
      setMsg("Employee created.");
      load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function createLeaveRequest(e: React.FormEvent) {
    e.preventDefault();
    setError(null); setMsg(null);
    try {
      await api.post("/payroll/leave-requests", leaveForm);
      setLeaveForm({ employeeId: "", startDate: "", endDate: "", leaveType: "Annual", reason: "" });
      setMsg("Leave request submitted for approval.");
      load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function decideLeave(id: string, approve: boolean) {
    setError(null);
    try {
      await api.post(`/payroll/leave-requests/${id}/decision`, { approve });
      setMsg(approve ? "Leave request approved." : "Leave request rejected.");
      load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function runPayroll(e: React.FormEvent) {
    e.preventDefault();
    try {
      const { data } = await api.post("/payroll/run", { month: runForm.month, year: runForm.year, allowances: {}, currency: "USD" });
      setMsg(`Draft payroll run created with ${data.lines.length} employee lines. Total net pay: ${data.lines.reduce((s: number, l: any) => s + l.netPay, 0).toFixed(2)}`);
      load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function viewRun(id: string) {
    try {
      const [run, review] = await Promise.all([api.get(`/payroll/runs/${id}`), api.get(`/payroll/runs/${id}/review`)]);
      setSelectedRun(run.data); setRunReview(review.data); setPayslip(null);
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function viewPayslip(employeeId: string) {
    if (!selectedRun) return;
    try { setPayslip((await api.get(`/payroll/runs/${selectedRun.id}/payslip/${employeeId}`)).data); }
    catch (err) { setError(extractErrorMessage(err)); }
  }

  async function approveAndPost() {
    if (!selectedRun) return;
    if (Object.values(postingAccounts).some(x => !x)) { setError("Select all six payroll posting accounts before approval."); return; }
    try {
      await api.post(`/payroll/runs/${selectedRun.id}/approve-and-post`, postingAccounts);
      setMsg("Payroll approved and posted to the General Ledger.");
      setSelectedRun(null); setRunReview(null); load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  return (
    <AppShell>
      <h1 className="text-2xl font-bold mb-1">Payroll & HR</h1>
      <p className="text-slate-500 mb-6">PAYE and statutory deductions use approved, effective-dated company and currency configurations.</p>
      {error && <div className="text-sm text-red-600 mb-4">{error}</div>}
      {msg && <div className="text-sm text-brand-700 bg-brand-50 border border-brand-200 rounded-lg px-3 py-2 mb-4">{msg}</div>}

      <section className="card mb-6">
        <div className="flex flex-wrap items-center justify-between gap-3 mb-3">
          <h2 className="font-semibold">Departments</h2>
          <form onSubmit={createDepartment} className="flex gap-2">
            <input className="input" aria-label="Department name" placeholder="New department name" required maxLength={120} value={departmentName} onChange={(e) => setDepartmentName(e.target.value)} />
            <button className="btn-primary">Add department</button>
          </form>
        </div>
        <div className="flex flex-wrap gap-2">
          {departments.map((d) => <span key={d.id} className="rounded border px-3 py-1 text-sm">{d.name} · {d.isActive ? "Active" : "Inactive"}</span>)}
          {departments.length === 0 && <p className="text-sm text-slate-500">No departments configured.</p>}
        </div>
      </section>

      <div className="grid grid-cols-1 lg:grid-cols-3 gap-6 mb-6">
        <div className="lg:col-span-2 card overflow-x-auto">
          <table className="table-base">
            <thead><tr><th>Employee No</th><th>Name</th><th>Position</th><th>Department</th><th>Basic Salary</th><th>Status</th><th>Lifecycle</th></tr></thead>
            <tbody>
              {employees.map((e) => (
                <tr key={e.id}><td className="font-mono">{e.employeeNo}</td><td>{e.firstName} {e.lastName}</td><td>{e.position || "—"}</td><td>{departments.find(d=>d.id===e.departmentId)?.name || "—"}</td><td className="text-right">{Number(e.basicSalary).toFixed(2)} {e.currency}</td><td>{e.isActive ? "Active" : "Inactive"}</td><td><button type="button" className="btn-secondary text-xs" onClick={() => setEmployeeActive(e)}>{e.isActive ? "Deactivate" : "Reactivate"}</button></td></tr>
              ))}
            </tbody>
          </table>
        </div>
        <form onSubmit={createEmployee} className="card space-y-3 h-fit">
          <h2 className="font-semibold">New Employee</h2>
          <div><label className="label">Employee No</label><input className="input" required value={newEmployee.employeeNo} onChange={(e) => setNewEmployee({ ...newEmployee, employeeNo: e.target.value })} /></div>
          <div className="grid grid-cols-2 gap-2">
            <div><label className="label">First Name</label><input className="input" required value={newEmployee.firstName} onChange={(e) => setNewEmployee({ ...newEmployee, firstName: e.target.value })} /></div>
            <div><label className="label">Last Name</label><input className="input" required value={newEmployee.lastName} onChange={(e) => setNewEmployee({ ...newEmployee, lastName: e.target.value })} /></div>
          </div>
          <div><label className="label">Position</label><input className="input" value={newEmployee.position} onChange={(e) => setNewEmployee({ ...newEmployee, position: e.target.value })} /></div>
          <div><label className="label">Department</label><select className="input" value={newEmployee.departmentId} onChange={e=>setNewEmployee({...newEmployee,departmentId:e.target.value})}><option value="">No department</option>{departments.filter(d=>d.isActive).map(d=><option key={d.id} value={d.id}>{d.name}</option>)}</select></div>
          <div><label className="label">Payroll currency</label><select className="input" value={newEmployee.currency} onChange={e=>setNewEmployee({...newEmployee,currency:e.target.value})}><option>USD</option><option>ZWL</option><option>ZWG</option></select></div>
          <div><label className="label">Start Date</label><input className="input" type="date" required value={newEmployee.startDate} onChange={(e) => setNewEmployee({ ...newEmployee, startDate: e.target.value })} /></div>
          <div><label className="label">Basic Salary</label><input className="input" type="number" required value={newEmployee.basicSalary} onChange={(e) => setNewEmployee({ ...newEmployee, basicSalary: Number(e.target.value) })} /></div>
          <button className="btn-primary w-full">Add Employee</button>
        </form>
      </div>

      {selectedRun && (
        <section className="card mt-6 space-y-4">
          <div className="flex items-center justify-between"><h2 className="font-semibold">Payroll run {selectedRun.periodMonth}/{selectedRun.periodYear} — {selectedRun.status}</h2><button className="btn-secondary text-xs" onClick={()=>{setSelectedRun(null);setRunReview(null);setPayslip(null)}}>Close</button></div>
          {runReview && <div className={runReview.canPost ? "rounded border p-3 text-sm" : "rounded border border-red-300 bg-red-50 p-3 text-sm"}>
            <h3 className="font-semibold">Payroll review · {runReview.issueCount} exception(s)</h3>
            {runReview.issues?.length ? <ul className="list-disc pl-5 mt-2">{runReview.issues.map((issue: string, index: number) => <li key={index}>{issue}</li>)}</ul> : <p className="mt-1">Arithmetic, employee references and posting prerequisites passed the current review checks.</p>}
          </div>}
          <div className="overflow-x-auto"><table className="table-base"><thead><tr><th>Employee</th><th>Gross</th><th>PAYE</th><th>NSSA (employee)</th><th>NSSA (employer)</th><th>AIDS Levy</th><th>Net</th><th></th></tr></thead><tbody>{(selectedRun.lines||[]).map((line:any)=><tr key={line.id}><td>{employees.find(e=>e.id===line.employeeId)?.firstName} {employees.find(e=>e.id===line.employeeId)?.lastName}</td><td>{Number(line.grossPay).toFixed(2)}</td><td>{Number(line.paye).toFixed(2)}</td><td>{Number(line.nssaEmployee).toFixed(2)}</td><td>{Number(line.nssaEmployer).toFixed(2)}</td><td>{Number(line.aidsLevy).toFixed(2)}</td><td>{Number(line.netPay).toFixed(2)}</td><td><button className="btn-secondary text-xs" onClick={()=>viewPayslip(line.employeeId)}>Payslip</button></td></tr>)}</tbody></table></div>
          {payslip && <div className="rounded-lg border p-3 text-sm"><h3 className="font-semibold mb-2">Payslip — {payslip.employee?.firstName} {payslip.employee?.lastName}</h3><p>Period: {payslip.run?.periodMonth}/{payslip.run?.periodYear} · Currency: {payslip.run?.currency}</p><p>Gross: {Number(payslip.payslip?.grossPay).toFixed(2)} · PAYE: {Number(payslip.payslip?.paye).toFixed(2)} · NSSA: {Number(payslip.payslip?.nssaEmployee).toFixed(2)} · AIDS Levy: {Number(payslip.payslip?.aidsLevy).toFixed(2)} · Net: {Number(payslip.payslip?.netPay).toFixed(2)}</p></div>}
          {selectedRun.status === "Draft" && <div className="border-t pt-4"><h3 className="font-semibold mb-3">Approve and post — General Ledger mappings</h3><div className="grid grid-cols-1 md:grid-cols-2 xl:grid-cols-3 gap-3">
            {([
              ["salariesExpenseAccountId","Salaries expense","Expense"],
              ["nssaEmployerExpenseAccountId","NSSA employer expense","Expense"],
              ["payeControlAccountId","PAYE payable","Liability"],
              ["nssaControlAccountId","NSSA payable","Liability"],
              ["aidsLevyControlAccountId","AIDS Levy payable","Liability"],
              ["netPayControlAccountId","Net salaries payable","Liability"]
            ] as const).map(([key,label,type])=><div key={key}><label className="label">{label}</label><select className="input" value={postingAccounts[key]} onChange={e=>setPostingAccounts({...postingAccounts,[key]:e.target.value})}><option value="">Select {type} account</option>{accounts.filter(a=>a.type===type).map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div>)}
          </div><button className="btn-primary mt-4" disabled={!runReview?.canPost} onClick={approveAndPost}>Approve and post payroll</button><p className="text-xs text-slate-500 mt-2">Posting requires the PayrollRunsPost permission. Draft calculations do not affect the ledger.</p></div>}
        </section>
      )}
      <div className="grid grid-cols-1 lg:grid-cols-3 gap-6">
        <div className="lg:col-span-2 card overflow-x-auto">
          <h2 className="font-semibold mb-3">Payroll Runs</h2>
          <table className="table-base">
            <thead><tr><th>Period</th><th>Currency</th><th>Status</th><th>Action</th></tr></thead>
            <tbody>
              {runs.map((r) => (<tr key={r.id}><td>{r.periodMonth}/{r.periodYear}</td><td>{r.currency}</td><td>{r.status}</td><td><button className="btn-secondary text-xs" onClick={()=>viewRun(r.id)}>Open</button></td></tr>))}
            </tbody>
          </table>
        </div>
        <form onSubmit={runPayroll} className="card space-y-3 h-fit">
          <h2 className="font-semibold">Run Payroll</h2>
          <div><label className="label">Month</label><input className="input" type="number" min={1} max={12} value={runForm.month} onChange={(e) => setRunForm({ ...runForm, month: Number(e.target.value) })} /></div>
          <div><label className="label">Year</label><input className="input" type="number" value={runForm.year} onChange={(e) => setRunForm({ ...runForm, year: Number(e.target.value) })} /></div>
          <button className="btn-primary w-full">Run Payroll</button>
          <p className="text-xs text-slate-400">Configure PAYE bands under ZW Tax Compliance before your first run.</p>
        </form>
      </div>

      <div className="grid grid-cols-1 lg:grid-cols-3 gap-6 mt-6">
        <div className="lg:col-span-2 card overflow-x-auto">
          <h2 className="font-semibold mb-3">Leave Requests</h2>
          <table className="table-base">
            <thead><tr><th>Employee</th><th>Type</th><th>Dates</th><th>Days</th><th>Status</th><th>Decision / Reversal</th></tr></thead>
            <tbody>
              {leaveRequests.map((r) => {
                const employee = employees.find((e) => e.id === r.employeeId);
                return <tr key={r.id}>
                  <td>{employee ? `${employee.firstName} ${employee.lastName}` : r.employeeId}</td>
                  <td>{r.leaveType}</td>
                  <td>{String(r.startDate).slice(0, 10)} – {String(r.endDate).slice(0, 10)}</td>
                  <td>{r.days}</td><td>{(["Pending", "Approved", "Rejected", "Cancelled"][Number(r.status)] ?? String(r.status))}</td>
                  <td>{(r.status === 0 || String(r.status).toLowerCase() === "pending") ? <div className="flex gap-2"><button type="button" className="btn-primary" onClick={() => decideLeave(r.id, true)}>Approve</button><button type="button" className="btn-secondary" onClick={() => decideLeave(r.id, false)}>Reject</button><button type="button" className="btn-secondary" onClick={() => cancelLeave(r.id)}>Cancel</button></div> : (r.status === 1 || String(r.status).toLowerCase() === "approved") ? <button type="button" className="btn-secondary" onClick={() => cancelLeave(r.id)}>Reverse approval</button> : "—"}</td>
                </tr>;
              })}
              {leaveRequests.length === 0 && <tr><td colSpan={7} className="text-slate-500">No leave requests recorded.</td></tr>}
            </tbody>
          </table>
        </div>
        <form onSubmit={createLeaveRequest} className="card space-y-3 h-fit">
          <h2 className="font-semibold">Submit Leave Request</h2>
          <div><label className="label">Employee</label><select className="input" required value={leaveForm.employeeId} onChange={(e) => setLeaveForm({ ...leaveForm, employeeId: e.target.value })}><option value="">Select employee</option>{employees.map((e) => <option key={e.id} value={e.id}>{e.employeeNo} — {e.firstName} {e.lastName}</option>)}</select></div>
          <div><label className="label">Leave Type</label><select className="input" value={leaveForm.leaveType} onChange={(e) => setLeaveForm({ ...leaveForm, leaveType: e.target.value })}><option>Annual</option><option>Sick</option><option>Study</option><option>Maternity</option><option>Other</option></select></div>
          <div><label className="label">Start Date</label><input className="input" type="date" required value={leaveForm.startDate} onChange={(e) => setLeaveForm({ ...leaveForm, startDate: e.target.value })} /></div>
          <div><label className="label">End Date</label><input className="input" type="date" min={leaveForm.startDate || undefined} required value={leaveForm.endDate} onChange={(e) => setLeaveForm({ ...leaveForm, endDate: e.target.value })} /></div>
          <div><label className="label">Reason</label><textarea className="input" rows={2} value={leaveForm.reason} onChange={(e) => setLeaveForm({ ...leaveForm, reason: e.target.value })} /></div>
          <button className="btn-primary w-full">Submit Request</button>
          <p className="text-xs text-slate-500">Duration is calculated in calendar days. Annual leave is checked against the employee balance; only a separate reviewer can decide a request.</p>
        </form>
      </div>
    </AppShell>
  );
}
