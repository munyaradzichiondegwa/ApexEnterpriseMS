"use client";

import { useEffect, useState } from "react";
import AppShell from "@/components/AppShell";
import { api, extractErrorMessage } from "@/lib/api";

type Project = { id:string; projectNo:string; name:string; managerId:string; startDate:string; endDate?:string|null; budget:number; status:string };
type Task = { id:string; projectId:string; name:string; assignedTo?:string|null; dueDate?:string|null; isComplete:boolean; budgetedHours:number };
type Timesheet = { id:string; employeeId:string; projectId:string; taskId?:string|null; date:string; hours:number; billRate?:number|null; description?:string|null; isApproved:boolean; approvedBy?:string|null };
type Budget = { budget:number; actual:number; variancePct:number };
type Closeout = { projectId:string; proposedCloseoutDate:string; readyToClose:boolean; openTaskCount:number; unapprovedTimesheetCount:number; unallocatedApprovedTimesheetCount:number; openWorkOrderCount:number; openPurchaseOrderCount:number; outstandingApInvoiceCount:number; outstandingApAmount:number; outstandingCommitmentAmount:number; projectWipBalance:number; exceptions:string[] };
const today=()=>new Date().toISOString().slice(0,10);
const fmt=(n:number)=>Number(n??0).toLocaleString(undefined,{minimumFractionDigits:2,maximumFractionDigits:2});

export default function ProjectsPage(){
  const [projects,setProjects]=useState<Project[]>([]);
  const [selectedId,setSelectedId]=useState("");
  const [tasks,setTasks]=useState<Task[]>([]);
  const [timesheets,setTimesheets]=useState<Timesheet[]>([]);
  const [budget,setBudget]=useState<Budget|null>(null);
  const [tab,setTab]=useState<"overview"|"tasks"|"timesheets"|"closeout">("overview");
  const [closeoutDate,setCloseoutDate]=useState(today());
  const [closeoutReason,setCloseoutReason]=useState("");
  const [closeout,setCloseout]=useState<Closeout|null>(null);
  const [closeoutLoading,setCloseoutLoading]=useState(false);
  const [error,setError]=useState<string|null>(null);
  const [message,setMessage]=useState<string|null>(null);
  const [busy,setBusy]=useState(false);
  const [projectForm,setProjectForm]=useState({projectNo:"",name:"",managerId:"",startDate:today(),endDate:"",budget:0});
  const [taskForm,setTaskForm]=useState({name:"",assignedTo:"",dueDate:"",budgetedHours:0});
  const [sheetForm,setSheetForm]=useState({employeeId:"",taskId:"",date:today(),hours:1,billRate:0,description:""});

  async function loadProjects(){
    try{
      const response=await api.get("/projects");
      setProjects(response.data);
      setSelectedId(v=>v||response.data[0]?.id||"");
    }catch(e){setError(extractErrorMessage(e));}
  }
  async function loadDetail(id:string){
    if(!id){setTasks([]);setTimesheets([]);setBudget(null);return;}
    try{
      const [t,s,b]=await Promise.all([api.get("/projects/"+id+"/tasks"),api.get("/projects/timesheets",{params:{projectId:id}}),api.get("/projects/"+id+"/budget-vs-actual")]);
      setTasks(t.data);setTimesheets(s.data);setBudget(b.data);
    }catch(e){setError(extractErrorMessage(e));}
  }
  useEffect(()=>{void loadProjects();},[]);
  useEffect(()=>{void loadDetail(selectedId);},[selectedId]);

  async function loadCloseout(id=selectedId){
    if(!id)return;
    setCloseoutLoading(true);setError(null);
    try{const response=await api.get("/projects/"+id+"/closeout-readiness",{params:{closeoutDate}});setCloseout(response.data);}
    catch(e){setCloseout(null);setError(extractErrorMessage(e));}
    finally{setCloseoutLoading(false);}
  }
  async function closeSelectedProject(){
    if(!selectedId)return;
    await run(async()=>{await api.post("/projects/"+selectedId+"/closeout",{closeoutDate,reason:closeoutReason});setCloseoutReason("");setCloseout(null);}, "Project closed after passing closeout checks.");
  }
  async function run(action:()=>Promise<unknown>,success:string){
    setBusy(true);setError(null);setMessage(null);
    try{await action();await loadProjects();if(selectedId)await loadDetail(selectedId);setMessage(success);}
    catch(e){setError(extractErrorMessage(e));}
    finally{setBusy(false);}
  }
  async function createProject(e:React.FormEvent){
    e.preventDefault();
    await run(async()=>{await api.post("/projects",{...projectForm,budget:Number(projectForm.budget),endDate:projectForm.endDate||null});setProjectForm({projectNo:"",name:"",managerId:"",startDate:today(),endDate:"",budget:0});},"Project created.");
  }
  async function createTask(e:React.FormEvent){
    e.preventDefault();
    await run(async()=>{await api.post("/projects/"+selectedId+"/tasks",{...taskForm,assignedTo:taskForm.assignedTo||null,dueDate:taskForm.dueDate||null,budgetedHours:Number(taskForm.budgetedHours)});setTaskForm({name:"",assignedTo:"",dueDate:"",budgetedHours:0});},"Project task created.");
  }
  async function submitTimesheet(e:React.FormEvent){
    e.preventDefault();
    await run(async()=>{await api.post("/projects/timesheets",{employeeId:sheetForm.employeeId,projectId:selectedId,taskId:sheetForm.taskId||null,date:sheetForm.date,hours:Number(sheetForm.hours),billRate:Number(sheetForm.billRate),description:sheetForm.description||null});setSheetForm(v=>({...v,taskId:"",hours:1,billRate:0,description:""}));},"Timesheet submitted for independent approval.");
  }
  async function approveTimesheet(id:string){
    await run(async()=>{await api.post("/projects/timesheets/"+id+"/approve");},"Timesheet approved. Approved hours now feed project budget-to-actual reporting.");
  }
  async function setTaskComplete(task:Task,isComplete:boolean){
    await run(async()=>{await api.put("/projects/"+selectedId+"/tasks/"+task.id+"/completion",isComplete);},isComplete?"Task marked complete.":"Task reopened.");
  }

  const selected=projects.find(p=>p.id===selectedId);
  const pending=timesheets.filter(t=>!t.isApproved);
  const approvedHours=timesheets.filter(t=>t.isApproved).reduce((s,t)=>s+t.hours,0);

  return <AppShell>
    <div className="flex flex-wrap justify-between gap-3 mb-5"><div><h1 className="text-2xl font-bold mb-1">Project Management</h1><p className="text-slate-500">Project setup, task delivery, costed timesheets, independent approvals and budget-to-actual control.</p></div><div className="text-sm text-slate-600">{projects.length} projects · {pending.length} timesheets awaiting approval</div></div>
    {error&&<div role="alert" className="bg-red-50 text-red-700 rounded p-3 my-4 text-sm">{error}</div>}
    {message&&<div role="status" className="bg-emerald-50 text-emerald-800 rounded p-3 my-4 text-sm">{message}</div>}
    <div className="grid grid-cols-1 xl:grid-cols-3 gap-5">
      <section className="xl:col-span-2 card overflow-x-auto"><div className="flex flex-wrap justify-between gap-3 mb-3"><h2 className="font-semibold">Project portfolio</h2><select className="input max-w-md" value={selectedId} onChange={e=>setSelectedId(e.target.value)}><option value="">Select project</option>{projects.map(p=><option key={p.id} value={p.id}>{p.projectNo} — {p.name}</option>)}</select></div>
        <table className="table-base"><thead><tr><th>Project #</th><th>Name</th><th>Start</th><th>Status</th><th>Budget</th></tr></thead><tbody>{projects.map(p=><tr key={p.id} className={selectedId===p.id?"bg-brand-50":""}><td className="font-mono">{p.projectNo}</td><td><button className="text-left font-medium" onClick={()=>setSelectedId(p.id)}>{p.name}</button></td><td>{new Date(p.startDate).toLocaleDateString()}</td><td>{p.status}</td><td className="text-right">{fmt(p.budget)}</td></tr>)}</tbody></table>
        {!projects.length&&<p className="text-sm text-slate-500 py-4">No projects have been registered.</p>}
      </section>
      <form onSubmit={createProject} className="card space-y-3 h-fit"><h2 className="font-semibold">Create project</h2><div><label className="label">Project number</label><input className="input" required value={projectForm.projectNo} onChange={e=>setProjectForm({...projectForm,projectNo:e.target.value})}/></div><div><label className="label">Project name</label><input className="input" required value={projectForm.name} onChange={e=>setProjectForm({...projectForm,name:e.target.value})}/></div><div><label className="label">Manager user ID</label><input className="input" required value={projectForm.managerId} onChange={e=>setProjectForm({...projectForm,managerId:e.target.value})}/></div><div className="grid grid-cols-2 gap-2"><div><label className="label">Start date</label><input className="input" type="date" required value={projectForm.startDate} onChange={e=>setProjectForm({...projectForm,startDate:e.target.value})}/></div><div><label className="label">End date</label><input className="input" type="date" value={projectForm.endDate} onChange={e=>setProjectForm({...projectForm,endDate:e.target.value})}/></div></div><div><label className="label">Approved budget</label><input className="input" type="number" min="0" step="0.01" required value={projectForm.budget} onChange={e=>setProjectForm({...projectForm,budget:Number(e.target.value)})}/></div><button className="btn-primary w-full" disabled={busy}>Create project</button></form>
    </div>

    {selected&&<section className="mt-5 space-y-4">
      <div className="flex flex-wrap justify-between gap-3 items-center"><div><h2 className="text-lg font-semibold">{selected.projectNo} · {selected.name}</h2><p className="text-xs text-slate-500">Manager {selected.managerId}</p></div><div className="flex gap-2">{([["overview","Overview"],["tasks","Tasks"],["timesheets","Timesheets & costs"],["closeout","Closeout"]] as const).map(([k,l])=><button key={k} className={tab===k?"btn-primary":"btn-secondary"} onClick={()=>{setTab(k);if(k==="closeout")void loadCloseout();}}>{l}</button>)}</div></div>
      {tab==="overview"&&<div className="grid grid-cols-2 lg:grid-cols-4 gap-3">
        <div className="card"><div className="text-xs text-slate-500">Approved budget</div><div className="text-2xl font-semibold">{fmt(budget?.budget||selected.budget)}</div></div>
        <div className="card"><div className="text-xs text-slate-500">Approved billable value</div><div className="text-2xl font-semibold">{fmt(budget?.actual||0)}</div></div>
        <div className="card"><div className="text-xs text-slate-500">Budget variance</div><div className="text-2xl font-semibold">{fmt((budget?.budget||selected.budget)-(budget?.actual||0))}</div></div>
        <div className="card"><div className="text-xs text-slate-500">Variance %</div><div className="text-2xl font-semibold">{fmt(budget?.variancePct||0)}%</div></div>
        <div className="card col-span-2 lg:col-span-4"><div className="flex justify-between text-sm mb-2"><span>Approved timesheet hours</span><strong>{fmt(approvedHours)} hours</strong></div><div className="h-2 rounded bg-slate-100 overflow-hidden"><div className="h-full bg-brand-500" style={{width:Math.min(100,budget&&budget.budget>0?budget.actual/budget.budget*100:0)+"%"}}/></div><p className="text-xs text-slate-500 mt-2">Billable value is calculated from approved hours multiplied by the submitted billable hourly rate. Payroll/resource cost actuals are not yet posted.</p></div>
      </div>}
      {tab==="closeout"&&<section className="card space-y-4">
        <div className="flex flex-wrap items-end justify-between gap-3"><div><h3 className="font-semibold">Project closeout readiness</h3><p className="text-xs text-slate-500">Checks open tasks, timesheets, work orders, purchase orders, AP balances, commitments and posted project WIP. This is an operational control, not independent accounting certification.</p></div><button className="btn-secondary" onClick={()=>void loadCloseout()} disabled={closeoutLoading}>{closeoutLoading?"Checking…":"Refresh checks"}</button></div>
        <div className="grid grid-cols-1 md:grid-cols-3 gap-3">
          <label className="text-sm">Proposed closeout date<input type="date" className="input mt-1" value={closeoutDate} onChange={e=>{setCloseoutDate(e.target.value);setCloseout(null);}} /></label>
          <label className="text-sm md:col-span-2">Closeout reason<input className="input mt-1" maxLength={500} value={closeoutReason} onChange={e=>setCloseoutReason(e.target.value)} placeholder="Record the reason and approval reference" /></label>
        </div>
        {closeout&&<>
          <div className="grid grid-cols-2 lg:grid-cols-4 gap-3">
            <div><div className="text-xs text-slate-500">Open tasks</div><div className="text-xl font-semibold">{closeout.openTaskCount}</div></div>
            <div><div className="text-xs text-slate-500">Unapproved timesheets</div><div className="text-xl font-semibold">{closeout.unapprovedTimesheetCount}</div></div>
            <div><div className="text-xs text-slate-500">Approved timesheets without posted cost</div><div className="text-xl font-semibold">{closeout.unallocatedApprovedTimesheetCount}</div></div>
            <div><div className="text-xs text-slate-500">Open work orders / POs</div><div className="text-xl font-semibold">{closeout.openWorkOrderCount} / {closeout.openPurchaseOrderCount}</div></div>
            <div><div className="text-xs text-slate-500">Outstanding AP</div><div className="text-xl font-semibold">{fmt(closeout.outstandingApAmount)}</div></div>
            <div><div className="text-xs text-slate-500">Outstanding commitments</div><div className="text-xl font-semibold">{fmt(closeout.outstandingCommitmentAmount)}</div></div>
            <div><div className="text-xs text-slate-500">Project WIP balance</div><div className="text-xl font-semibold">{fmt(closeout.projectWipBalance)}</div></div>
            <div><div className="text-xs text-slate-500">Outstanding AP invoices</div><div className="text-xl font-semibold">{closeout.outstandingApInvoiceCount}</div></div>
          </div>
          {closeout.exceptions.length>0?<ul className="list-disc pl-5 text-sm text-amber-700 space-y-1">{closeout.exceptions.map((x,i)=><li key={i}>{x}</li>)}</ul>:<p className="text-sm text-emerald-700">All operational closeout checks passed.</p>}
          <button className="btn-primary" disabled={busy||!closeout.readyToClose||!closeoutReason.trim()||selected.status==="Completed"} onClick={()=>void closeSelectedProject()}>Close project</button>
        </>}
        {!closeout&&!closeoutLoading&&<p className="text-sm text-slate-500">Run closeout checks before closing this project.</p>}
      </section>}
      {tab==="tasks"&&<div className="grid grid-cols-1 xl:grid-cols-3 gap-5">
        <section className="xl:col-span-2 card overflow-x-auto"><h3 className="font-semibold mb-3">Task register</h3><table className="table-base"><thead><tr><th>Task</th><th>Assigned to</th><th>Due</th><th>Budget hours</th><th>Status</th><th>Action</th></tr></thead><tbody>{tasks.map(t=><tr key={t.id}><td>{t.name}</td><td className="font-mono text-xs">{t.assignedTo||"Unassigned"}</td><td>{t.dueDate?new Date(t.dueDate).toLocaleDateString():"—"}</td><td className="text-right">{fmt(t.budgetedHours)}</td><td>{t.isComplete?"Complete":"Open"}</td><td><button className="btn-secondary text-xs" disabled={busy} onClick={()=>void setTaskComplete(t,!t.isComplete)}>{t.isComplete?"Reopen":"Complete"}</button></td></tr>)}</tbody></table>{!tasks.length&&<p className="text-sm text-slate-500 py-4">No tasks have been added.</p>}</section>
        <form onSubmit={createTask} className="card space-y-3 h-fit"><h3 className="font-semibold">Add task</h3><div><label className="label">Task name</label><input className="input" required value={taskForm.name} onChange={e=>setTaskForm({...taskForm,name:e.target.value})}/></div><div><label className="label">Assigned user ID (optional)</label><input className="input" value={taskForm.assignedTo} onChange={e=>setTaskForm({...taskForm,assignedTo:e.target.value})}/></div><div><label className="label">Due date</label><input className="input" type="date" value={taskForm.dueDate} onChange={e=>setTaskForm({...taskForm,dueDate:e.target.value})}/></div><div><label className="label">Budgeted hours</label><input className="input" type="number" min="0" step="0.25" value={taskForm.budgetedHours} onChange={e=>setTaskForm({...taskForm,budgetedHours:Number(e.target.value)})}/></div><button className="btn-primary w-full" disabled={busy}>Add task</button></form>
      </div>}
      {tab==="timesheets"&&<div className="grid grid-cols-1 xl:grid-cols-3 gap-5">
        <section className="xl:col-span-2 card overflow-x-auto"><h3 className="font-semibold mb-3">Timesheet register</h3><table className="table-base"><thead><tr><th>Date</th><th>Employee</th><th>Task</th><th>Hours</th><th>Rate</th><th>Amount</th><th>Status</th><th>Action</th></tr></thead><tbody>{timesheets.map(t=><tr key={t.id}><td>{new Date(t.date).toLocaleDateString()}</td><td className="font-mono text-xs">{t.employeeId.slice(0,8)}</td><td>{tasks.find(x=>x.id===t.taskId)?.name||"—"}</td><td className="text-right">{fmt(t.hours)}</td><td className="text-right">{fmt(t.billRate||0)}</td><td className="text-right">{fmt(t.hours*(t.billRate||0))}</td><td>{t.isApproved?"Approved":"Pending"}</td><td>{!t.isApproved&&<button className="btn-primary text-xs" disabled={busy} onClick={()=>void approveTimesheet(t.id)}>Approve</button>}</td></tr>)}</tbody></table>{!timesheets.length&&<p className="text-sm text-slate-500 py-4">No timesheets submitted for this project.</p>}</section>
        <form onSubmit={submitTimesheet} className="card space-y-3 h-fit"><h3 className="font-semibold">Submit timesheet</h3><div><label className="label">Employee ID</label><input className="input" required value={sheetForm.employeeId} onChange={e=>setSheetForm({...sheetForm,employeeId:e.target.value})}/></div><div><label className="label">Project task (optional)</label><select className="input" value={sheetForm.taskId} onChange={e=>setSheetForm({...sheetForm,taskId:e.target.value})}><option value="">No task</option>{tasks.map(t=><option key={t.id} value={t.id}>{t.name}</option>)}</select></div><div><label className="label">Work date</label><input className="input" type="date" required value={sheetForm.date} onChange={e=>setSheetForm({...sheetForm,date:e.target.value})}/></div><div className="grid grid-cols-2 gap-2"><div><label className="label">Hours</label><input className="input" type="number" min="0.01" max="24" step="0.25" required value={sheetForm.hours} onChange={e=>setSheetForm({...sheetForm,hours:Number(e.target.value)})}/></div><div><label className="label">Billable hourly rate</label><input className="input" type="number" min="0" step="0.01" required value={sheetForm.billRate} onChange={e=>setSheetForm({...sheetForm,billRate:Number(e.target.value)})}/></div></div><div><label className="label">Description</label><textarea className="input" rows={2} value={sheetForm.description} onChange={e=>setSheetForm({...sheetForm,description:e.target.value})}/></div><button className="btn-primary w-full" disabled={busy}>Submit timesheet</button><p className="text-xs text-slate-500">The submitter cannot approve their own timesheet. Only approved hours enter project billable value.</p></form>
      </div>}
    </section>}
  </AppShell>;
}