"use client";

import { useEffect, useState } from "react";
import AppShell from "@/components/AppShell";
import { api, extractErrorMessage } from "@/lib/api";

export default function PayrollPage() {
  const [employees, setEmployees] = useState<any[]>([]);
  const [runs, setRuns] = useState<any[]>([]);
  const [leaveRequests, setLeaveRequests] = useState<any[]>([]);
  const [statutoryReturns, setStatutoryReturns] = useState<any[]>([]);
  const [selectedFilingId, setSelectedFilingId] = useState("");
  const [filingEvents, setFilingEvents] = useState<any[]>([]);
  const [statutorySchedule, setStatutorySchedule] = useState<any>(null);
  const [statutoryEvidence, setStatutoryEvidence] = useState<any[]>([]);
  const [selectedEvidenceFile, setSelectedEvidenceFile] = useState<File | null>(null);
  const [evidenceDescription, setEvidenceDescription] = useState("");
  const [statutoryForm, setStatutoryForm] = useState({ year: new Date().getFullYear(), month: new Date().getMonth() + 1, currency: "" });
  const [submissionForm, setSubmissionForm] = useState({ agency: "ZIMRA", submissionReference: "", evidenceReference: "" });
  const [ackForm, setAckForm] = useState({ agency: "ZIMRA", accepted: true, acknowledgementReference: "", evidenceReference: "" });
  const [paymentForm, setPaymentForm] = useState({ agency: "ZIMRA", bankTransactionId: "", paidAt: "", amount: 0, paymentReference: "", evidenceReference: "" });
  const [eligibleStatutoryPayments, setEligibleStatutoryPayments] = useState<any[]>([]);
  const [leaveForm, setLeaveForm] = useState({ employeeId: "", startDate: "", endDate: "", leaveType: "Annual", reason: "" });
  const [departments, setDepartments] = useState<any[]>([]);
  const [departmentName, setDepartmentName] = useState("");
  const [editingDepartment, setEditingDepartment] = useState<any>(null);
  const [editingEmployee, setEditingEmployee] = useState<any>(null);
  const [employeeHistory, setEmployeeHistory] = useState<any[]>([]);
  const [historyEmployee, setHistoryEmployee] = useState<any>(null);
  const [employeeEditForm, setEmployeeEditForm] = useState<any>({});
  const [lifecycleForm, setLifecycleForm] = useState({ eventType: "Transfer", effectiveDate: new Date().toISOString().slice(0, 10), reason: "", departmentId: "", position: "", basicSalary: "", currency: "" });
  const [accounts, setAccounts] = useState<any[]>([]);
  const [selectedRun, setSelectedRun] = useState<any>(null);
  const [payslip, setPayslip] = useState<any>(null);
  const [runReview, setRunReview] = useState<any>(null);
  const [postingAccounts, setPostingAccounts] = useState({ salariesExpenseAccountId: "", nssaEmployerExpenseAccountId: "", payeControlAccountId: "", nssaControlAccountId: "", aidsLevyControlAccountId: "", netPayControlAccountId: "" });
  const [error, setError] = useState<string | null>(null);
  const [msg, setMsg] = useState<string | null>(null);
  const [newEmployee, setNewEmployee] = useState({ employeeNo: "", firstName: "", lastName: "", position: "", startDate: "", basicSalary: 0, currency: "", departmentId: "" });
  const [runForm, setRunForm] = useState({ month: new Date().getMonth() + 1, year: new Date().getFullYear(), currency: "" });

  function load() {
    api.get("/payroll/employees").then((r) => setEmployees(r.data)).catch((e) => setError(extractErrorMessage(e)));
    api.get("/payroll/runs").then((r) => setRuns(r.data)).catch((e) => setError(extractErrorMessage(e)));
    api.get("/payroll/departments").then((r) => setDepartments(r.data)).catch((e) => setError(extractErrorMessage(e)));
    api.get("/payroll/leave-requests").then((r) => setLeaveRequests(r.data)).catch((e) => setError(extractErrorMessage(e)));
    api.get("/payroll/statutory-returns").then((r) => setStatutoryReturns(r.data)).catch((e) => setError(extractErrorMessage(e)));
    api.get("/gl/accounts").then((r) => setAccounts(r.data.filter((x: any) => x.isActive))).catch(() => {});
  }
  useEffect(load, []);

  useEffect(() => {
    if (!selectedFilingId) {
      setEligibleStatutoryPayments([]);
      return;
    }
    let active = true;
    api.get(`/payroll/statutory-returns/${selectedFilingId}/eligible-bank-transactions?agency=${paymentForm.agency}`)
      .then((r) => { if (active) setEligibleStatutoryPayments(r.data); })
      .catch((e) => { if (active) { setEligibleStatutoryPayments([]); setError(extractErrorMessage(e)); } });
    return () => { active = false; };
  }, [selectedFilingId, paymentForm.agency, filingEvents]);

  async function createDepartment(e: React.FormEvent) {
    e.preventDefault();
    try {
      await api.post("/payroll/departments", { name: departmentName.trim() });
      setDepartmentName("");
      setMsg("Department created.");
      load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function updateDepartment(e: React.FormEvent) {
    e.preventDefault();
    if (!editingDepartment) return;
    try {
      await api.put(`/payroll/departments/${editingDepartment.id}`, {
        name: editingDepartment.name, managerId: editingDepartment.managerId || null,
        costCentreId: editingDepartment.costCentreId || null, branchId: editingDepartment.branchId || null,
        fundCentreId: editingDepartment.fundCentreId || null, grantId: editingDepartment.grantId || null,
        isActive: editingDepartment.isActive,
      });
      setEditingDepartment(null); setMsg("Department updated."); load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function updateEmployee(e: React.FormEvent) {
    e.preventDefault();
    if (!editingEmployee) return;
    try {
      await api.put(`/payroll/employees/${editingEmployee.id}`, {
        ...employeeEditForm, departmentId: employeeEditForm.departmentId || null,
        basicSalary: Number(employeeEditForm.basicSalary), leaveDaysBalance: Number(employeeEditForm.leaveDaysBalance),
      });
      setEditingEmployee(null); setMsg("Employee profile updated and recorded in the audit history."); load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function startEmployeeRehire(employee: any) {
    setLifecycleForm({ eventType: "Rehire", effectiveDate: new Date().toISOString().slice(0, 10), reason: "", departmentId: "", position: "", basicSalary: "", currency: employee.currency || "" });
    await openEmployeeHistory(employee);
  }

  async function openEmployeeHistory(employee: any) {
    try {
      const { data } = await api.get(`/payroll/employees/${employee.id}/history`);
      setHistoryEmployee(employee); setEmployeeHistory(data);
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function recordEmployeeLifecycle(e: React.FormEvent) {
    e.preventDefault();
    if (!historyEmployee) return;
    try {
      await api.post(`/payroll/employees/${historyEmployee.id}/lifecycle`, {
        ...lifecycleForm,
        departmentId: lifecycleForm.departmentId || null,
        basicSalary: lifecycleForm.basicSalary === "" ? null : Number(lifecycleForm.basicSalary),
        currency: lifecycleForm.currency || null,
      });
      setMsg(`Employee ${lifecycleForm.eventType.toLowerCase()} event recorded with effective date and audit history.`);
      setLifecycleForm({ ...lifecycleForm, reason: "", position: "", basicSalary: "" });
      await openEmployeeHistory(historyEmployee); load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function setEmployeeActive(employee: any) {
    if (!employee.isActive) {
      setLifecycleForm({ eventType: "Rehire", effectiveDate: new Date().toISOString().slice(0, 10), reason: "", departmentId: employee.departmentId || "", position: "", basicSalary: "", currency: employee.currency || "" });
      await openEmployeeHistory(employee);
      setMsg("Record a dated rehire event with its reason before restoring this employee to active status.");
      return;
    }
    try {
      await api.post(`/payroll/employees/${employee.id}/status`, { isActive: false });
      setMsg("Employee deactivated.");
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
      setNewEmployee({ employeeNo: "", firstName: "", lastName: "", position: "", startDate: "", basicSalary: 0, currency: "", departmentId: "" });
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

  async function prepareStatutoryReturn(e: React.FormEvent) {
    e.preventDefault();
    try {
      const { data } = await api.post("/payroll/statutory-returns/prepare", statutoryForm);
      setSelectedFilingId(data.filingId);
      setMsg(`Statutory return snapshot prepared. SHA-256: ${data.snapshotHash}`);
      await openStatutoryFiling(data.filingId);
      load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function openStatutoryFiling(id: string) {
    try {
      const [events, evidence] = await Promise.all([
        api.get(`/payroll/statutory-returns/${id}`),
        api.get(`/payroll/statutory-returns/${id}/evidence`),
      ]);
      setSelectedFilingId(id);
      setFilingEvents(events.data);
      setStatutoryEvidence(evidence.data);
      setStatutorySchedule(null);
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function uploadStatutoryEvidence(e: React.FormEvent) {
    e.preventDefault();
    if (!selectedFilingId || !selectedEvidenceFile) return;
    try {
      const form = new FormData();
      form.append("file", selectedEvidenceFile);
      form.append("description", evidenceDescription);
      const { data } = await api.post(`/payroll/statutory-returns/${selectedFilingId}/evidence`, form, {
        headers: { "Content-Type": "multipart/form-data" },
      });
      setMsg(`Evidence uploaded and SHA-256 recorded: ${data.sha256}`);
      setSelectedEvidenceFile(null); setEvidenceDescription("");
      await openStatutoryFiling(selectedFilingId);
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function downloadStatutoryEvidence(item: any) {
    try {
      const response = await api.get(`/payroll/statutory-returns/evidence/${item.id}`, { responseType: "blob" });
      if (response.headers["x-content-integrity"] !== "verified")
        throw new Error("The stored evidence failed its SHA-256 integrity check. The file was not downloaded.");
      const url = URL.createObjectURL(response.data);
      const anchor = document.createElement("a");
      anchor.href = url; anchor.download = item.fileName; document.body.appendChild(anchor); anchor.click(); anchor.remove();
      URL.revokeObjectURL(url);
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function viewStatutorySchedule(agency: "ZIMRA" | "NSSA") {
    if (!selectedFilingId) return;
    try {
      const { data } = await api.get(`/payroll/statutory-returns/${selectedFilingId}/schedule/${agency}`);
      setStatutorySchedule(data);
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function recordStatutorySubmission(e: React.FormEvent) {
    e.preventDefault();
    if (!selectedFilingId) return;
    try {
      await api.post(`/payroll/statutory-returns/${selectedFilingId}/submission`, {
        submittedAt: new Date().toISOString(), ...submissionForm,
      });
      setSubmissionForm({ agency: "ZIMRA", submissionReference: "", evidenceReference: "" });
      setMsg("Manual statutory submission evidence recorded.");
      await openStatutoryFiling(selectedFilingId);
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function recordStatutoryAcknowledgement(e: React.FormEvent) {
    e.preventDefault();
    if (!selectedFilingId) return;
    try {
      await api.post(`/payroll/statutory-returns/${selectedFilingId}/acknowledgement`, {
        acknowledgedAt: new Date().toISOString(), ...ackForm,
      });
      setMsg(ackForm.accepted ? "Statutory acknowledgement recorded." : "Statutory rejection recorded.");
      await openStatutoryFiling(selectedFilingId);
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function recordStatutoryPayment(e: React.FormEvent) {
    e.preventDefault();
    if (!selectedFilingId) return;
    try {
      if (!paymentForm.bankTransactionId || paymentForm.amount <= 0 || !paymentForm.paymentReference.trim()) {
        throw new Error("Select an eligible reconciled bank transaction before recording payment evidence.");
      }
      const { data } = await api.post(`/payroll/statutory-returns/${selectedFilingId}/payment`, {
        ...paymentForm,
      });
      setMsg(`Payment evidence recorded against bank transaction ${data.bankTransactionId}. Outstanding liability: ${Number(data.outstanding).toFixed(2)}`);
      setPaymentForm({ ...paymentForm, bankTransactionId: "", paidAt: "", amount: 0, paymentReference: "" });
      await openStatutoryFiling(selectedFilingId);
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function runPayroll(e: React.FormEvent) {
    e.preventDefault();
    try {
      const { data } = await api.post("/payroll/run", { month: runForm.month, year: runForm.year, allowances: {}, currency: runForm.currency });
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

  async function recalculatePayrollRun() {
    if (!selectedRun) return;
    try {
      const allowances = Object.fromEntries((selectedRun.lines || []).map((line: any) =>
        [line.employeeId, Number(line.allowances || 0)]
      ));
      const { data } = await api.post(`/payroll/runs/${selectedRun.id}/recalculate`, { allowances });
      setMsg(`Draft payroll recalculated for ${data.lines.length} employees. Any previous review is invalidated; request a fresh independent review.`);
      await viewRun(selectedRun.id);
      load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function recordPayrollExceptions() {
    if (!selectedRun) return;
    try {
      const { data } = await api.post(`/payroll/runs/${selectedRun.id}/review/exceptions`, {});
      setMsg(`Recorded ${data.issueCount} payroll review exception(s). Correct the source data and recalculate before requesting independent review.`);
      await viewRun(selectedRun.id);
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function confirmPayrollReview() {
    if (!selectedRun) return;
    try {
      await api.post(`/payroll/runs/${selectedRun.id}/review/confirm`, { comment: "Independent payroll review confirmed in Payroll & HR." });
      setMsg("Independent payroll review recorded. A different authorised user must post the run.");
      await viewRun(selectedRun.id);
    } catch (err) { setError(extractErrorMessage(err)); }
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
        <div className="grid grid-cols-1 md:grid-cols-2 xl:grid-cols-3 gap-2">
          {departments.map((d) => <div key={d.id} className="rounded border p-3 text-sm flex items-center justify-between gap-2">
            <div><p className="font-medium">{d.name}</p><p className="text-xs text-slate-500">{d.isActive ? "Active" : "Inactive"} · {employees.find(e => e.id === d.managerId)?.firstName || "No manager"}</p></div>
            <button type="button" className="btn-secondary text-xs" onClick={() => setEditingDepartment({ ...d })}>Edit</button>
          </div>)}
          {departments.length === 0 && <p className="text-sm text-slate-500">No departments configured.</p>}
        </div>
        {editingDepartment && <form onSubmit={updateDepartment} className="mt-4 border-t pt-4 grid grid-cols-1 md:grid-cols-3 gap-3">
          <div><label className="label">Department name</label><input className="input" required maxLength={120} aria-label="Edit department name" value={editingDepartment.name} onChange={e => setEditingDepartment({ ...editingDepartment, name: e.target.value })} /></div>
          <div><label className="label">Manager</label><select className="input" value={editingDepartment.managerId || ""} onChange={e => setEditingDepartment({ ...editingDepartment, managerId: e.target.value || null })}><option value="">No manager</option>{employees.filter(e => e.isActive).map(e => <option key={e.id} value={e.id}>{e.firstName} {e.lastName}</option>)}</select></div>
          <div><label className="label">Status</label><select className="input" value={editingDepartment.isActive ? "true" : "false"} onChange={e => setEditingDepartment({ ...editingDepartment, isActive: e.target.value === "true" })}><option value="true">Active</option><option value="false">Inactive</option></select></div>
          <div className="md:col-span-3 flex gap-2"><button className="btn-primary">Save department</button><button type="button" className="btn-secondary" onClick={() => setEditingDepartment(null)}>Cancel</button></div>
        </form>}
      </section>

      <div className="grid grid-cols-1 lg:grid-cols-3 gap-6 mb-6">
        <div className="lg:col-span-2 card overflow-x-auto">
          <table className="table-base">
            <thead><tr><th>Employee No</th><th>Name</th><th>Position</th><th>Department</th><th>Basic Salary</th><th>Status</th><th>Lifecycle</th></tr></thead>
            <tbody>
              {employees.map((e) => (
                <tr key={e.id}><td className="font-mono">{e.employeeNo}</td><td>{e.firstName} {e.lastName}</td><td>{e.position || "—"}</td><td>{departments.find(d=>d.id===e.departmentId)?.name || "—"}</td><td className="text-right">{Number(e.basicSalary).toFixed(2)} {e.currency}</td><td>{e.isActive ? "Active" : "Inactive"}</td><td className="space-x-1 whitespace-nowrap"><button type="button" className="btn-secondary text-xs" onClick={() => { setEditingEmployee(e); setEmployeeEditForm({ employeeNo:e.employeeNo, firstName:e.firstName, lastName:e.lastName, idNo:e.idNo||"", nssaNo:e.nssaNo||"", tin:e.tin||"", departmentId:e.departmentId||"", position:e.position||"", startDate:String(e.startDate).slice(0,10), basicSalary:e.basicSalary, currency:e.currency, bankAccountNo:e.bankAccountNo||"", leaveDaysBalance:e.leaveDaysBalance ?? 22 }); }}>Edit</button><button type="button" className="btn-secondary text-xs" onClick={() => openEmployeeHistory(e)}>History</button>{e.isActive ? <button type="button" className="btn-secondary text-xs" onClick={() => setEmployeeActive(e)}>Deactivate</button> : <button type="button" className="btn-secondary text-xs" onClick={() => startEmployeeRehire(e)}>Rehire</button>}</td></tr>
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
          <div><label className="label">Payroll currency</label><select className="input" value={newEmployee.currency} onChange={e=>setNewEmployee({...newEmployee,currency:e.target.value})}><option value="">Company functional currency (default)</option><option>USD</option><option>ZWL</option><option>ZWG</option></select></div>
          <div><label className="label">Start Date</label><input className="input" type="date" required value={newEmployee.startDate} onChange={(e) => setNewEmployee({ ...newEmployee, startDate: e.target.value })} /></div>
          <div><label className="label">Basic Salary</label><input className="input" type="number" required value={newEmployee.basicSalary} onChange={(e) => setNewEmployee({ ...newEmployee, basicSalary: Number(e.target.value) })} /></div>
          <button className="btn-primary w-full">Add Employee</button>
        </form>
      </div>

      {editingEmployee && <section className="card mb-6 space-y-3">
        <div className="flex items-center justify-between"><h2 className="font-semibold">Edit employee · {editingEmployee.employeeNo}</h2><button type="button" className="btn-secondary text-xs" onClick={() => setEditingEmployee(null)}>Close</button></div>
        <form onSubmit={updateEmployee} className="grid grid-cols-1 md:grid-cols-3 gap-3">
          {([["employeeNo","Employee number"],["firstName","First name"],["lastName","Last name"],["idNo","National ID"],["nssaNo","NSSA number"],["tin","Taxpayer number"],["position","Position"],["bankAccountNo","Bank account"],["startDate","Employment start date"],["basicSalary","Basic salary"],["leaveDaysBalance","Annual leave balance"]] as const).map(([key,label]) => <div key={key}><label className="label">{label}</label><input className="input" required={["employeeNo","firstName","lastName","startDate","basicSalary","leaveDaysBalance"].includes(key)} type={key==="startDate"?"date":key==="basicSalary"||key==="leaveDaysBalance"?"number":"text"} min={key==="basicSalary"||key==="leaveDaysBalance"?0:undefined} value={employeeEditForm[key] ?? ""} onChange={e=>setEmployeeEditForm({...employeeEditForm,[key]:e.target.value})}/></div>)}
          <div><label className="label">Department</label><select className="input" value={employeeEditForm.departmentId} onChange={e=>setEmployeeEditForm({...employeeEditForm,departmentId:e.target.value})}><option value="">No department</option>{departments.filter(d=>d.isActive).map(d=><option key={d.id} value={d.id}>{d.name}</option>)}</select></div>
          <div><label className="label">Currency</label><select className="input" value={employeeEditForm.currency} onChange={e=>setEmployeeEditForm({...employeeEditForm,currency:e.target.value})}><option>USD</option><option>ZWL</option><option>ZWG</option></select></div>
          <div className="md:col-span-3"><button className="btn-primary">Save employee profile</button></div>
        </form>
      </section>}

      {historyEmployee && <section className="card mb-6 space-y-4">
        <div className="flex items-center justify-between"><div><h2 className="font-semibold">Employment history · {historyEmployee.firstName} {historyEmployee.lastName}</h2><p className="text-xs text-slate-500">Effective-dated changes are retained as immutable audit events.</p></div><button type="button" className="btn-secondary text-xs" onClick={() => { setHistoryEmployee(null); setEmployeeHistory([]); }}>Close</button></div>
        <form onSubmit={recordEmployeeLifecycle} className="grid grid-cols-1 md:grid-cols-3 gap-3">
          <div><label className="label">Lifecycle event</label><select className="input" aria-label="Lifecycle event" value={lifecycleForm.eventType} onChange={e=>setLifecycleForm({...lifecycleForm,eventType:e.target.value})}><option>Transfer</option><option>Promotion</option><option>SalaryChange</option><option>Suspension</option><option>Termination</option><option>Rehire</option></select></div>
          <div><label className="label">Effective date</label><input className="input" type="date" required value={lifecycleForm.effectiveDate} onChange={e=>setLifecycleForm({...lifecycleForm,effectiveDate:e.target.value})}/></div>
          <div><label className="label">Reason / reference</label><input className="input" aria-label="Reason / reference" required maxLength={1000} value={lifecycleForm.reason} onChange={e=>setLifecycleForm({...lifecycleForm,reason:e.target.value})}/></div>
          {["Transfer","Promotion","Rehire"].includes(lifecycleForm.eventType) && <div><label className="label">Department</label><select className="input" value={lifecycleForm.departmentId} onChange={e=>setLifecycleForm({...lifecycleForm,departmentId:e.target.value})}><option value="">Keep current department</option>{departments.filter(d=>d.isActive).map(d=><option key={d.id} value={d.id}>{d.name}</option>)}</select></div>}
          {["Promotion"].includes(lifecycleForm.eventType) && <div><label className="label">New position</label><input className="input" value={lifecycleForm.position} onChange={e=>setLifecycleForm({...lifecycleForm,position:e.target.value})}/></div>}
          {["Promotion","SalaryChange"].includes(lifecycleForm.eventType) && <><div><label className="label">New basic salary</label><input className="input" type="number" min={0} step="0.01" value={lifecycleForm.basicSalary} onChange={e=>setLifecycleForm({...lifecycleForm,basicSalary:e.target.value})}/></div><div><label className="label">Currency</label><select className="input" value={lifecycleForm.currency} onChange={e=>setLifecycleForm({...lifecycleForm,currency:e.target.value})}><option value="">Keep current employee currency</option><option>USD</option><option>ZWL</option><option>ZWG</option></select></div></>}
          <div className="md:col-span-3"><button className="btn-primary">Record lifecycle event</button></div>
        </form>
        <div className="space-y-2">{employeeHistory.map(event=><div key={event.id} className="rounded border p-3 text-sm"><div className="flex flex-wrap justify-between gap-2"><strong>{event.action.replace("Payroll.EmployeeLifecycle.","").replace("Payroll.EmployeeProfile.","")}</strong><span className="text-xs text-slate-500">{new Date(event.timestamp).toLocaleString()} · {event.userId || "System"}</span></div><details className="mt-2"><summary className="cursor-pointer text-xs">Before / after details</summary><pre className="mt-2 whitespace-pre-wrap overflow-x-auto text-xs">{JSON.stringify({before:event.beforeValueJson?JSON.parse(event.beforeValueJson):null,after:event.afterValueJson?JSON.parse(event.afterValueJson):null},null,2)}</pre></details></div>)}{employeeHistory.length===0&&<p className="text-sm text-slate-500">No lifecycle events recorded yet.</p>}</div>
      </section>}

      {selectedRun && (
        <section className="card mt-6 space-y-4">
          <div className="flex items-center justify-between"><h2 className="font-semibold">Payroll run {selectedRun.periodMonth}/{selectedRun.periodYear} — {selectedRun.status}</h2><button className="btn-secondary text-xs" onClick={()=>{setSelectedRun(null);setRunReview(null);setPayslip(null)}}>Close</button></div>
          {runReview && <div className={runReview.canPost ? "rounded border p-3 text-sm" : "rounded border border-red-300 bg-red-50 p-3 text-sm"}>
            <h3 className="font-semibold">Payroll review · {runReview.issueCount} exception(s)</h3>
            {runReview.issues?.length ? <ul className="list-disc pl-5 mt-2">{runReview.issues.map((issue: string, index: number) => <li key={index}>{issue}</li>)}</ul> : <p className="mt-1">Arithmetic, employee references and posting prerequisites passed the current review checks.</p>}
          </div>}
          <div className="overflow-x-auto"><table className="table-base"><thead><tr><th>Employee</th><th>Basic</th><th>Allowance correction</th><th>Gross</th><th>PAYE</th><th>NSSA (employee)</th><th>NSSA (employer)</th><th>AIDS Levy</th><th>Net</th><th></th></tr></thead><tbody>{(selectedRun.lines||[]).map((line:any)=><tr key={line.id}><td>{employees.find(e=>e.id===line.employeeId)?.firstName} {employees.find(e=>e.id===line.employeeId)?.lastName}</td><td>{Number(line.basicPay).toFixed(2)}</td><td>{selectedRun.status === "Draft" ? <input aria-label={`Allowance correction for ${line.employeeId}`} className="input w-28" type="number" min="0" step="0.01" value={Number(line.allowances || 0)} onChange={e => setSelectedRun({ ...selectedRun, lines: selectedRun.lines.map((item: any) => item.id === line.id ? { ...item, allowances: Number(e.target.value) } : item) })} /> : Number(line.allowances).toFixed(2)}</td><td>{Number(line.grossPay).toFixed(2)}</td><td>{Number(line.paye).toFixed(2)}</td><td>{Number(line.nssaEmployee).toFixed(2)}</td><td>{Number(line.nssaEmployer).toFixed(2)}</td><td>{Number(line.aidsLevy).toFixed(2)}</td><td>{Number(line.netPay).toFixed(2)}</td><td><button className="btn-secondary text-xs" onClick={()=>viewPayslip(line.employeeId)}>Payslip</button></td></tr>)}</tbody></table></div>
          {payslip && <div className="rounded-lg border p-3 text-sm"><h3 className="font-semibold mb-2">Payslip — {payslip.employee?.firstName} {payslip.employee?.lastName}</h3><p>Period: {payslip.run?.periodMonth}/{payslip.run?.periodYear} · Currency: {payslip.run?.currency}</p><p>Gross: {Number(payslip.payslip?.grossPay).toFixed(2)} · PAYE: {Number(payslip.payslip?.paye).toFixed(2)} · NSSA: {Number(payslip.payslip?.nssaEmployee).toFixed(2)} · AIDS Levy: {Number(payslip.payslip?.aidsLevy).toFixed(2)} · Net: {Number(payslip.payslip?.netPay).toFixed(2)}</p></div>}
          {selectedRun.status === "Draft" && <div className="border-t pt-4 space-y-3">
            <div className="rounded border p-3 flex flex-wrap items-center justify-between gap-3"><div><p className="text-sm font-medium">Draft correction</p><p className="text-xs text-slate-500">Recalculate after correcting employee master data or approved statutory configuration. This invalidates prior review evidence.</p></div><button type="button" className="btn-secondary" onClick={recalculatePayrollRun}>Recalculate draft</button></div>
            {runReview?.canRecordExceptions && <div className="rounded border border-amber-300 p-3"><p className="text-sm mb-2">Persist the current validation findings to the audit trail before correction.</p><button type="button" className="btn-secondary" onClick={recordPayrollExceptions}>Record payroll exceptions</button></div>}
            {runReview?.exceptionRecorded && <details className="rounded border p-3 text-xs"><summary className="cursor-pointer font-semibold">Recorded exception evidence · {runReview.exceptionEvidence.issueCount} finding(s)</summary><pre className="mt-2 whitespace-pre-wrap">{JSON.stringify(runReview.exceptionEvidence.issues,null,2)}</pre></details>}
            {runReview?.canReview && <div className="rounded border p-3"><p className="text-sm mb-2">All current validation checks passed. Record an independent review before a separate user posts this payroll run.</p><button type="button" className="btn-secondary" onClick={confirmPayrollReview}>Confirm independent review</button></div>}
            {runReview?.reviewed && <p className="text-sm text-green-700">Independent review recorded. Posting is available to a different authorised user.</p>}
            {!runReview?.reviewed && !runReview?.canReview && runReview?.issueCount === 0 && <p className="text-xs text-amber-700">Awaiting an independent reviewer, or sign in as a user other than the preparer/reviewer to continue.</p>}
            <h3 className="font-semibold mb-3">Approve and post — General Ledger mappings</h3><div className="grid grid-cols-1 md:grid-cols-2 xl:grid-cols-3 gap-3">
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
          <div><label className="label">Year</label><input className="input" type="number" min="2000" max="2200" value={runForm.year} onChange={(e) => setRunForm({ ...runForm, year: Number(e.target.value) })} /></div>
          <div><label className="label">Currency</label><select className="input" value={runForm.currency} onChange={e=>setRunForm({...runForm,currency:e.target.value})}><option value="">Company functional currency (default)</option><option>USD</option><option>ZWG</option><option>ZWL</option></select></div>
          <button className="btn-primary w-full">Run Payroll</button>
          <p className="text-xs text-slate-400">Configure PAYE bands under ZW Tax Compliance before your first run.</p>
        </form>
      </div>

      <section className="card mt-6 space-y-4">
        <div className="flex flex-wrap items-center justify-between gap-3">
          <h2 className="font-semibold">Payroll Statutory Returns & Filing Evidence</h2>
          <form onSubmit={prepareStatutoryReturn} className="flex flex-wrap gap-2 items-end">
            <div><label className="label">Year</label><input className="input w-24" type="number" min={2000} max={2200} value={statutoryForm.year} onChange={(e) => setStatutoryForm({ ...statutoryForm, year: Number(e.target.value) })} /></div>
            <div><label className="label">Month</label><input className="input w-20" type="number" min={1} max={12} value={statutoryForm.month} onChange={(e) => setStatutoryForm({ ...statutoryForm, month: Number(e.target.value) })} /></div>
            <div><label className="label">Currency</label><select className="input" value={statutoryForm.currency} onChange={(e) => setStatutoryForm({ ...statutoryForm, currency: e.target.value })}><option value="">Company functional currency (default)</option><option>USD</option><option>ZWL</option><option>ZWG</option></select></div>
            <button className="btn-primary">Prepare return snapshot</button>
          </form>
        </div>
        <p className="text-xs text-slate-500">Prepared from posted payroll runs only. Submission, acknowledgement and payment evidence are recorded manually; ApexERP does not transmit these returns to ZIMRA or NSSA.</p>
        <div className="overflow-x-auto"><table className="table-base">
          <thead><tr><th>Filing ID</th><th>Prepared</th><th>Snapshot</th><th>Action</th></tr></thead>
          <tbody>{statutoryReturns.map((r) => <tr key={r.filingId}>
            <td className="font-mono text-xs">{r.filingId}</td><td>{new Date(r.preparedAt).toLocaleString()}</td>
            <td className="text-xs">Immutable snapshot recorded</td>
            <td><button type="button" className="btn-secondary text-xs" onClick={() => openStatutoryFiling(r.filingId)}>Open filing</button></td>
          </tr>)}{statutoryReturns.length === 0 && <tr><td colSpan={4} className="text-slate-500">No statutory return snapshots prepared.</td></tr>}</tbody>
        </table></div>
        {selectedFilingId && <div className="border-t pt-4 space-y-4">
          <div className="flex flex-wrap items-center justify-between gap-2"><h3 className="font-semibold">Filing evidence · {selectedFilingId}</h3><div className="flex gap-2"><button type="button" className="btn-secondary text-xs" onClick={() => viewStatutorySchedule("ZIMRA")}>ZIMRA schedule</button><button type="button" className="btn-secondary text-xs" onClick={() => viewStatutorySchedule("NSSA")}>NSSA schedule</button></div></div>
          <div className="flex flex-wrap gap-2 text-xs">{filingEvents.map((event) => <span key={event.id} className="rounded border px-2 py-1">{event.action.replace("PayrollStatutoryReturn.", "")} · {new Date(event.timestamp).toLocaleString()}</span>)}</div>
          <form onSubmit={uploadStatutoryEvidence} className="rounded border p-3 grid grid-cols-1 md:grid-cols-3 gap-2 items-end">
            <div><label className="label">Upload filing evidence (PDF, image, CSV, TXT, XLSX or DOCX; max 5 MB)</label><input className="input" type="file" accept=".pdf,.png,.jpg,.jpeg,.csv,.txt,.xlsx,.docx" required onChange={e=>setSelectedEvidenceFile(e.target.files?.[0] || null)}/></div>
            <div><label className="label">Description</label><input className="input" value={evidenceDescription} maxLength={500} onChange={e=>setEvidenceDescription(e.target.value)} placeholder="Submission receipt, acknowledgement or payment proof"/></div>
            <button className="btn-secondary" disabled={!selectedEvidenceFile}>Upload evidence</button>
          </form>
          <div className="space-y-2">{statutoryEvidence.map(item=><div key={item.id} className="rounded border p-3 text-xs flex flex-wrap items-center justify-between gap-2"><div><strong>{item.fileName}</strong><p className="text-slate-500">{item.contentType} · {item.sizeBytes} bytes · SHA-256 {item.sha256}</p><p>{item.description}</p></div><button type="button" className="btn-secondary text-xs" onClick={()=>downloadStatutoryEvidence(item)}>Download and verify</button></div>)}{statutoryEvidence.length===0&&<p className="text-xs text-slate-500">No evidence files uploaded for this filing snapshot.</p>}</div>
          {statutorySchedule && <details open className="rounded border p-3 text-xs"><summary className="cursor-pointer font-semibold">{statutorySchedule.agency} management schedule · {statutorySchedule.year}/{statutorySchedule.month}</summary><p className="mt-2 text-slate-500">{statutorySchedule.scheduleType}</p><pre className="mt-2 overflow-x-auto whitespace-pre-wrap">{JSON.stringify(statutorySchedule, null, 2)}</pre></details>}
          {filingEvents[0]?.afterValueJson && <details className="rounded border p-3 text-xs"><summary className="cursor-pointer font-semibold">View immutable return snapshot and totals</summary><pre className="mt-2 overflow-x-auto whitespace-pre-wrap">{JSON.stringify(JSON.parse(filingEvents[0].afterValueJson), null, 2)}</pre></details>}
          <div className="grid grid-cols-1 md:grid-cols-3 gap-4">
            <form onSubmit={recordStatutorySubmission} className="space-y-2">
              <h4 className="text-sm font-semibold">Manual submission</h4>
              <select className="input" aria-label="Submission agency" value={submissionForm.agency} onChange={e=>setSubmissionForm({...submissionForm,agency:e.target.value})}><option value="ZIMRA">ZIMRA</option><option value="NSSA">NSSA</option></select>
              <input className="input" required placeholder="Submission reference" value={submissionForm.submissionReference} onChange={(e) => setSubmissionForm({ ...submissionForm, submissionReference: e.target.value })} />
              <input className="input" required placeholder="Evidence reference / URI" value={submissionForm.evidenceReference} onChange={(e) => setSubmissionForm({ ...submissionForm, evidenceReference: e.target.value })} />
              <button className="btn-secondary w-full">Record submission</button>
            </form>
            <form onSubmit={recordStatutoryAcknowledgement} className="space-y-2">
              <h4 className="text-sm font-semibold">Acknowledgement / rejection</h4>
              <select className="input" aria-label="Acknowledgement agency" value={ackForm.agency} onChange={e=>setAckForm({...ackForm,agency:e.target.value})}><option value="ZIMRA">ZIMRA</option><option value="NSSA">NSSA</option></select>
              <select className="input" value={ackForm.accepted ? "true" : "false"} onChange={(e) => setAckForm({ ...ackForm, accepted: e.target.value === "true" })}><option value="true">Accepted</option><option value="false">Rejected</option></select>
              <input className="input" required placeholder="Acknowledgement reference" value={ackForm.acknowledgementReference} onChange={(e) => setAckForm({ ...ackForm, acknowledgementReference: e.target.value })} />
              <input className="input" required placeholder="Evidence reference / URI" value={ackForm.evidenceReference} onChange={(e) => setAckForm({ ...ackForm, evidenceReference: e.target.value })} />
              <button className="btn-secondary w-full">Record acknowledgement</button>
            </form>
            <form onSubmit={recordStatutoryPayment} className="space-y-2">
              <h4 className="text-sm font-semibold">Payment evidence</h4>
              <select className="input" aria-label="Payment agency" value={paymentForm.agency} onChange={e=>setPaymentForm({...paymentForm,agency:e.target.value,bankTransactionId:"",paidAt:"",amount:0,paymentReference:""})}><option value="ZIMRA">ZIMRA</option><option value="NSSA">NSSA</option></select>
              <label className="label">Certified bank payment transaction</label>
              <select className="input" aria-label="Certified bank payment transaction" required value={paymentForm.bankTransactionId} onChange={e=>{
                const selected=eligibleStatutoryPayments.find((x:any)=>x.id===e.target.value);
                setPaymentForm({...paymentForm,bankTransactionId:e.target.value,paidAt:selected?.transactionDate ?? "",amount:selected?.amount ?? 0,paymentReference:selected?.reference ?? ""});
              }}>
                <option value="">Select a reconciled payment</option>
                {eligibleStatutoryPayments.map((x:any)=><option key={x.id} value={x.id}>{new Date(x.transactionDate).toLocaleDateString()} · {x.bankAccountName} · {Number(x.amount).toFixed(2)} {x.currency} · {x.reference}</option>)}
              </select>
              {eligibleStatutoryPayments.length===0&&<p className="text-xs text-slate-500">No eligible payment is available. Post the balanced bank/manual journal with reference PAYROLL-STATUTORY:{selectedFilingId.replaceAll("-","")}:{paymentForm.agency}, then independently authenticate, match and certify the bank statement.</p>}
              <input className="input" readOnly value={paymentForm.paidAt ? new Date(paymentForm.paidAt).toLocaleDateString() : ""} placeholder="Payment date from bank statement" aria-label="Payment date from bank statement" />
              <input className="input" type="number" readOnly value={paymentForm.amount || ""} placeholder="Amount from selected bank transaction" />
              <input className="input" readOnly value={paymentForm.paymentReference} placeholder="Bank payment reference" />
              <input className="input" required placeholder="Payment filing evidence reference / URI" value={paymentForm.evidenceReference} onChange={(e) => setPaymentForm({ ...paymentForm, evidenceReference: e.target.value })} />
              <button className="btn-secondary w-full" disabled={!paymentForm.bankTransactionId}>Record linked payment</button>
            </form>
          </div>
        </div>}
      </section>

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
