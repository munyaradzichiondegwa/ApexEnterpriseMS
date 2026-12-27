"use client";

import { useCallback, useEffect, useState } from "react";
import { api, extractErrorMessage } from "@/lib/api";

type WorkOrder = { id: string; woNo: string; status: string; qtyToProduce: number; qtyProduced: number };
type WorkCentre = { id: string; code: string; name: string; capacityHoursPerDay: number; labourRatePerHour: number; overheadRatePerHour: number; isActive: boolean };
type Operation = { id: string; sequence: number; workCentreId: string; operationName: string; plannedSetupHours: number; plannedRunHours: number; actualHours: number; actualOutputQuantity: number; scheduledStart: string; scheduledEnd: string; actualStart?: string | null; actualEnd?: string | null; status: string; labourCost: number; overheadCost: number };
type Inspection = { id: string; inspectionType: string; inspectedQuantity: number; acceptedQuantity: number; rejectedQuantity: number; reworkQuantity: number; inspectionDate: string; result: string; evidenceReference?: string | null };
type Scrap = { id: string; quantity: number; scrapCost: number; reasonCode: string; status: string };
type Rework = { id: string; operationId: string; quantity: number; reworkCost: number; reason: string; status: string };
type Variance = { standardMaterialCost: number; actualMaterialCost: number; standardLabourCost: number; actualLabourCost: number; standardOverheadCost: number; actualOverheadCost: number; scrapCost: number; reworkCost: number; totalVariance: number; status: string; journalEntryId?: string | null };
type Reconciliation = { functionalCurrency: string; materialIssues: number; labourAbsorbed: number; overheadAbsorbed: number; finishedGoodsReceived: number; expectedWip: number; ledgerWip: number; variance: number; reconciled: boolean; exceptions: string[] };
const today = () => new Date().toISOString().slice(0, 10);
const fmt = (value: number) => Number(value ?? 0).toLocaleString(undefined, { minimumFractionDigits: 2, maximumFractionDigits: 2 });

export default function ManufacturingExecutionWorkspace({ orders, onChanged }: {
  orders: WorkOrder[];
  onChanged: () => Promise<void>;
}) {
  const [selectedOrderId, setSelectedOrderId] = useState("");
  const [workCentres, setWorkCentres] = useState<WorkCentre[]>([]);
  const [operations, setOperations] = useState<Operation[]>([]);
  const [actualHoursByOperation, setActualHoursByOperation] = useState<Record<string, number>>({});
  const [actualOutputByOperation, setActualOutputByOperation] = useState<Record<string, number>>({});
  const [rescheduleDates, setRescheduleDates] = useState<Record<string, { start: string; end: string; plannedSetupHours: number; plannedRunHours: number }>>({});
  const [inspections, setInspections] = useState<Inspection[]>([]);
  const [scrapRecords, setScrapRecords] = useState<Scrap[]>([]);
  const [reworkRecords, setReworkRecords] = useState<Rework[]>([]);
  const [variance, setVariance] = useState<Variance | null>(null);
  const [reconciliation, setReconciliation] = useState<Reconciliation | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [centreForm, setCentreForm] = useState({ code: "", name: "", capacityHoursPerDay: 8, labourRatePerHour: 0, overheadRatePerHour: 0 });
  const [operationForm, setOperationForm] = useState({ sequence: 1, workCentreId: "", operationName: "", plannedSetupHours: 0, plannedRunHours: 1, scheduledStart: today(), scheduledEnd: today() });
  const [inspectionForm, setInspectionForm] = useState({ operationId: "", inspectionType: "InProcess", inspectedQuantity: 1, acceptedQuantity: 0, rejectedQuantity: 0, reworkQuantity: 0, inspectionDate: today(), evidenceReference: "" });
  const [scrapForm, setScrapForm] = useState({ quantity: 0, reasonCode: "" });
  const [reworkForm, setReworkForm] = useState({ operationId: "", quantity: 0, reworkCost: 0, reason: "" });

  const load = useCallback(async (orderId: string) => {
    setError(null);
    try {
      const centreResponse = await api.get("/manufacturing/work-centres");
      setWorkCentres(centreResponse.data as WorkCentre[]);
      if (!orderId) {
        setOperations([]); setInspections([]); setScrapRecords([]); setReworkRecords([]); setVariance(null); setReconciliation(null);
        return;
      }
      const [routeResponse, inspectionResponse, scrapResponse, reworkResponse, reconciliationResponse] = await Promise.all([
        api.get("/manufacturing/work-orders/" + orderId + "/routing"),
        api.get("/manufacturing/work-orders/" + orderId + "/inspections"),
        api.get("/manufacturing/work-orders/" + orderId + "/scrap"),
        api.get("/manufacturing/work-orders/" + orderId + "/rework"),
        api.get("/manufacturing/work-orders/" + orderId + "/wip-reconciliation")
      ]);
      const routeOperations = routeResponse.data as Operation[];
      setOperations(routeOperations);
      setRescheduleDates(Object.fromEntries(routeOperations.map(x => [x.id, {
        start: x.scheduledStart.slice(0, 10), end: x.scheduledEnd.slice(0, 10),
        plannedSetupHours: Number(x.plannedSetupHours || 0), plannedRunHours: Number(x.plannedRunHours || 0)
      }])));
      setActualHoursByOperation(Object.fromEntries((routeResponse.data as Operation[]).map(x =>
        [x.id, x.actualHours > 0 ? x.actualHours : x.plannedSetupHours + x.plannedRunHours])));
      const releasedQuantity = orders.find(x => x.id === orderId)?.qtyToProduce ?? 0;
      setActualOutputByOperation(Object.fromEntries((routeResponse.data as Operation[]).map(x =>
        [x.id, x.actualOutputQuantity > 0 ? x.actualOutputQuantity : releasedQuantity])));
      setInspections(inspectionResponse.data as Inspection[]);
      setScrapRecords(scrapResponse.data as Scrap[]);
      setReworkRecords(reworkResponse.data as Rework[]);
      setReconciliation(reconciliationResponse.data as Reconciliation);
      try {
        const varianceResponse = await api.get("/manufacturing/work-orders/" + orderId + "/variance");
        setVariance(varianceResponse.data as Variance);
      } catch { setVariance(null); }
      setOperationForm(v => ({ ...v, sequence: (routeResponse.data as Operation[]).length + 1,
        workCentreId: v.workCentreId || (centreResponse.data as WorkCentre[])[0]?.id || "" }));
      setReworkForm(v => ({ ...v, operationId: v.operationId || (routeResponse.data as Operation[]).find((x: Operation) => x.status === "Completed")?.id || "" }));
    } catch (e) { setError(extractErrorMessage(e)); }
  }, [orders]);

  useEffect(() => {
    if (!selectedOrderId && orders.length) setSelectedOrderId(orders.find(x => x.status === "InProgress")?.id || orders[0].id);
  }, [orders, selectedOrderId]);

  useEffect(() => { void load(selectedOrderId); }, [load, selectedOrderId]);

  async function run(action: () => Promise<unknown>, success: string) {
    setBusy(true); setError(null); setMessage(null);
    try {
      await action();
      await load(selectedOrderId);
      await onChanged();
      setMessage(success);
    } catch (e) { setError(extractErrorMessage(e)); }
    finally { setBusy(false); }
  }

  async function createWorkCentre(e: React.FormEvent) {
    e.preventDefault();
    await run(async () => {
      await api.post("/manufacturing/work-centres", { ...centreForm,
        capacityHoursPerDay: Number(centreForm.capacityHoursPerDay),
        labourRatePerHour: Number(centreForm.labourRatePerHour),
        overheadRatePerHour: Number(centreForm.overheadRatePerHour), costCentreId: null });
      setCentreForm({ code: "", name: "", capacityHoursPerDay: 8, labourRatePerHour: 0, overheadRatePerHour: 0 });
    }, "Work centre created.");
  }

  async function scheduleOperation(e: React.FormEvent) {
    e.preventDefault();
    if (!selectedOrderId) return;
    await run(async () => {
      await api.post("/manufacturing/work-orders/" + selectedOrderId + "/routing", {
        ...operationForm, sequence: Number(operationForm.sequence),
        plannedSetupHours: Number(operationForm.plannedSetupHours),
        plannedRunHours: Number(operationForm.plannedRunHours)
      });
      setOperationForm(v => ({ ...v, sequence: v.sequence + 1, operationName: "", plannedSetupHours: 0, plannedRunHours: 1 }));
    }, "Routing operation scheduled and capacity reserved.");
  }

  async function rescheduleOperation(operationId: string) {
    const dates = rescheduleDates[operationId];
    if (!dates?.start || !dates?.end) return;
    await run(() => api.put("/manufacturing/routing-operations/" + operationId + "/schedule", {
      scheduledStart: dates.start, scheduledEnd: dates.end,
      plannedSetupHours: dates.plannedSetupHours, plannedRunHours: dates.plannedRunHours
    }), "Operation rescheduled and finite capacity revalidated.");
  }

  async function recordInspection(e: React.FormEvent) {
    e.preventDefault();
    if (!selectedOrderId) return;
    await run(async () => {
      await api.post("/manufacturing/work-orders/" + selectedOrderId + "/inspections", {
        ...inspectionForm, operationId: inspectionForm.inspectionType !== "Final" ? inspectionForm.operationId || null : null,
        inspectedQuantity: Number(inspectionForm.inspectedQuantity),
        acceptedQuantity: Number(inspectionForm.acceptedQuantity),
        rejectedQuantity: Number(inspectionForm.rejectedQuantity),
        reworkQuantity: Number(inspectionForm.reworkQuantity),
        evidenceReference: inspectionForm.evidenceReference.trim()
      });
    }, "Inspection evidence recorded.");
  }

  async function prepareScrap(e: React.FormEvent) {
    e.preventDefault();
    if (!selectedOrderId) return;
    await run(async () => {
      await api.post("/manufacturing/work-orders/" + selectedOrderId + "/scrap", {
        quantity: Number(scrapForm.quantity), reasonCode: scrapForm.reasonCode
      });
      setScrapForm({ quantity: 0, reasonCode: "" });
    }, "Scrap record prepared for independent approval.");
  }

  async function prepareRework(e: React.FormEvent) {
    e.preventDefault();
    if (!selectedOrderId) return;
    await run(async () => {
      await api.post("/manufacturing/work-orders/" + selectedOrderId + "/rework", {
        ...reworkForm, quantity: Number(reworkForm.quantity), reworkCost: Number(reworkForm.reworkCost)
      });
      setReworkForm(v => ({ ...v, quantity: 0, reworkCost: 0, reason: "" }));
    }, "Rework record prepared for independent approval.");
  }

  const selectedOrder = orders.find(x => x.id === selectedOrderId);
  return <section className="space-y-5">
    <div className="card flex flex-wrap items-end gap-3">
      <div className="min-w-[260px] flex-1"><label className="label">Work order execution</label>
        <select className="input" value={selectedOrderId} onChange={e => setSelectedOrderId(e.target.value)}>
          <option value="">Select work order</option>
          {orders.map(x => <option key={x.id} value={x.id}>{x.woNo} · {x.status} · {fmt(x.qtyToProduce)} planned</option>)}
        </select>
      </div>
      {selectedOrder && <div className="text-sm text-slate-600 pb-2">Produced {fmt(selectedOrder.qtyProduced)} / {fmt(selectedOrder.qtyToProduce)}</div>}
    </div>
    {error && <div role="alert" className="rounded bg-red-50 text-red-700 p-3 text-sm">{error}</div>}
    {message && <div role="status" className="rounded bg-emerald-50 text-emerald-800 p-3 text-sm">{message}</div>}
    <div className="grid grid-cols-1 xl:grid-cols-3 gap-5">
      <form onSubmit={createWorkCentre} className="card space-y-3 h-fit">
        <h3 className="font-semibold">Work centres and capacity</h3>
        <div><label className="label">Code</label><input className="input" required value={centreForm.code} onChange={e => setCentreForm(v => ({ ...v, code: e.target.value }))} /></div>
        <div><label className="label">Name</label><input className="input" required value={centreForm.name} onChange={e => setCentreForm(v => ({ ...v, name: e.target.value }))} /></div>
        <div className="grid grid-cols-3 gap-2">
          <div><label className="label">Hours/day</label><input className="input" type="number" min="0.01" step="0.01" required value={centreForm.capacityHoursPerDay} onChange={e => setCentreForm(v => ({ ...v, capacityHoursPerDay: Number(e.target.value) }))} /></div>
          <div><label className="label">Labour rate</label><input className="input" type="number" min="0" step="0.01" value={centreForm.labourRatePerHour} onChange={e => setCentreForm(v => ({ ...v, labourRatePerHour: Number(e.target.value) }))} /></div>
          <div><label className="label">Overhead rate</label><input className="input" type="number" min="0" step="0.01" value={centreForm.overheadRatePerHour} onChange={e => setCentreForm(v => ({ ...v, overheadRatePerHour: Number(e.target.value) }))} /></div>
        </div>
        <button className="btn-primary w-full" disabled={busy}>Create work centre</button>
        <div className="border-t pt-3 space-y-2">
          {workCentres.map(x => <div key={x.id} className="rounded border p-2 text-sm"><div className="font-medium">{x.code} — {x.name}</div><div className="text-xs text-slate-500">{fmt(x.capacityHoursPerDay)} h/day · labour {fmt(x.labourRatePerHour)} · overhead {fmt(x.overheadRatePerHour)}</div></div>)}
          {!workCentres.length && <p className="text-xs text-slate-500">No work centres configured.</p>}
        </div>
      </form>

      <form onSubmit={scheduleOperation} className="card space-y-3 h-fit">
        <h3 className="font-semibold">Routing and finite capacity</h3>
        <p className="text-xs text-slate-500">Starting and completing an operation, and final inspection, are separated by user identity for independent control. Planned hours are spread evenly across the selected calendar days (weekends included) when checking daily work-centre capacity.</p>
        <div className="grid grid-cols-2 gap-2">
          <div><label className="label">Sequence</label><input className="input" type="number" min="1" step="1" required value={operationForm.sequence} onChange={e => setOperationForm(v => ({ ...v, sequence: Number(e.target.value) }))} /></div>
          <div><label className="label">Work centre</label><select className="input" required value={operationForm.workCentreId} onChange={e => setOperationForm(v => ({ ...v, workCentreId: e.target.value }))}><option value="">Select centre</option>{workCentres.map(x => <option key={x.id} value={x.id}>{x.code}</option>)}</select></div>
        </div>
        <div><label className="label">Operation</label><input className="input" required value={operationForm.operationName} onChange={e => setOperationForm(v => ({ ...v, operationName: e.target.value }))} /></div>
        <div className="grid grid-cols-2 gap-2">
          <div><label className="label">Setup hours</label><input className="input" type="number" min="0" step="0.01" value={operationForm.plannedSetupHours} onChange={e => setOperationForm(v => ({ ...v, plannedSetupHours: Number(e.target.value) }))} /></div>
          <div><label className="label">Run hours</label><input className="input" type="number" min="0.01" step="0.01" value={operationForm.plannedRunHours} onChange={e => setOperationForm(v => ({ ...v, plannedRunHours: Number(e.target.value) }))} /></div>
        </div>
        <div className="grid grid-cols-2 gap-2">
          <div><label className="label">Scheduled start</label><input className="input" type="date" required value={operationForm.scheduledStart} onChange={e => setOperationForm(v => ({ ...v, scheduledStart: e.target.value }))} /></div>
          <div><label className="label">Scheduled end</label><input className="input" type="date" required value={operationForm.scheduledEnd} onChange={e => setOperationForm(v => ({ ...v, scheduledEnd: e.target.value }))} /></div>
        </div>
        <button className="btn-primary w-full" disabled={busy || !selectedOrderId || selectedOrder?.status !== "Draft"}>Reserve capacity and schedule</button>
        <div className="border-t pt-3 space-y-2">
          {operations.map(x => <div key={x.id} className="rounded border p-2 text-sm">
            <div className="font-medium">{x.sequence}. {x.operationName} · {x.status}</div>
            <div className="text-xs text-slate-500">{workCentres.find(w => w.id === x.workCentreId)?.code || "Work centre"} · {fmt(x.plannedSetupHours + x.plannedRunHours)} planned hours · {new Date(x.scheduledStart).toLocaleDateString()} – {new Date(x.scheduledEnd).toLocaleDateString()}</div>
            {(x.status === "Planned" || x.status === "InProgress") && <div className="grid grid-cols-2 gap-2 mt-2">
              <div><label className="label">Revised start</label><input className="input text-xs" type="date" value={rescheduleDates[x.id]?.start || x.scheduledStart.slice(0, 10)} onChange={e => setRescheduleDates(v => ({ ...v, [x.id]: { start: e.target.value, end: v[x.id]?.end || x.scheduledEnd.slice(0, 10), plannedSetupHours: v[x.id]?.plannedSetupHours ?? x.plannedSetupHours, plannedRunHours: v[x.id]?.plannedRunHours ?? x.plannedRunHours } }))} /></div>
              <div><label className="label">Revised end</label><input className="input text-xs" type="date" value={rescheduleDates[x.id]?.end || x.scheduledEnd.slice(0, 10)} onChange={e => setRescheduleDates(v => ({ ...v, [x.id]: { start: v[x.id]?.start || x.scheduledStart.slice(0, 10), end: e.target.value, plannedSetupHours: v[x.id]?.plannedSetupHours ?? x.plannedSetupHours, plannedRunHours: v[x.id]?.plannedRunHours ?? x.plannedRunHours } }))} /></div>
              <div><label className="label">Planned setup hours</label><input className="input text-xs" type="number" min="0" step="0.25" value={rescheduleDates[x.id]?.plannedSetupHours ?? x.plannedSetupHours} onChange={e => setRescheduleDates(v => ({ ...v, [x.id]: { start: v[x.id]?.start || x.scheduledStart.slice(0, 10), end: v[x.id]?.end || x.scheduledEnd.slice(0, 10), plannedSetupHours: Number(e.target.value), plannedRunHours: v[x.id]?.plannedRunHours ?? x.plannedRunHours } }))} /></div>
              <div><label className="label">Planned run hours</label><input className="input text-xs" type="number" min="0" step="0.25" value={rescheduleDates[x.id]?.plannedRunHours ?? x.plannedRunHours} onChange={e => setRescheduleDates(v => ({ ...v, [x.id]: { start: v[x.id]?.start || x.scheduledStart.slice(0, 10), end: v[x.id]?.end || x.scheduledEnd.slice(0, 10), plannedSetupHours: v[x.id]?.plannedSetupHours ?? x.plannedSetupHours, plannedRunHours: Number(e.target.value) } }))} /></div>
              <button type="button" className="btn-secondary text-xs col-span-2" disabled={busy} onClick={() => void rescheduleOperation(x.id)}>Recheck capacity and reschedule</button>
            </div>}
            {x.status === "Planned" && <button type="button" className="btn-secondary text-xs mt-2" disabled={busy} onClick={() => void run(() => api.post("/manufacturing/routing-operations/" + x.id + "/start", { actualStart: today() }), "Operation started.")}>Start operation</button>}
            {x.status === "InProgress" && <div className="flex flex-wrap items-end gap-2 mt-2"><div className="w-28"><label className="label">Actual hours</label><input className="input text-xs" type="number" min="0.01" step="0.01" value={actualHoursByOperation[x.id] ?? x.plannedSetupHours + x.plannedRunHours} onChange={e => setActualHoursByOperation(v => ({ ...v, [x.id]: Number(e.target.value) }))} /></div><div className="w-32"><label className="label">Output quantity</label><input className="input text-xs" type="number" min="0.000001" step="0.000001" value={actualOutputByOperation[x.id] ?? orders.find(o=>o.id===selectedOrderId)?.qtyToProduce ?? 0} onChange={e => setActualOutputByOperation(v => ({ ...v, [x.id]: Number(e.target.value) }))} /></div><button type="button" className="btn-secondary text-xs" disabled={busy} onClick={() => void run(() => api.post("/manufacturing/routing-operations/" + x.id + "/complete", { actualHours: actualHoursByOperation[x.id] ?? x.plannedSetupHours + x.plannedRunHours, actualOutputQuantity: actualOutputByOperation[x.id] ?? orders.find(o=>o.id===selectedOrderId)?.qtyToProduce ?? 0, actualEnd: today() }), "Operation completed with measured physical output and conversion costs.")}>Complete operation</button></div>}
          </div>)}
          {!operations.length && <p className="text-xs text-slate-500">No routing operations scheduled for this work order.</p>}
        </div>
      </form>

      <form onSubmit={recordInspection} className="card space-y-3 h-fit">
        <h3 className="font-semibold">Quality inspection</h3>
        <p className="text-xs text-slate-500">Accepted, rejected and rework quantities must add up to the inspected quantity. Final inspection reconciles the full released quantity before completion.</p>
        <div><label className="label">Inspection stage</label><select className="input" value={inspectionForm.inspectionType} onChange={e => setInspectionForm(v => ({ ...v, inspectionType: e.target.value, operationId: "" }))}><option value="InProcess">In-process</option><option value="Reinspection">Reinspection of posted rework</option><option value="Final">Final</option></select></div>
        {inspectionForm.inspectionType !== "Final" && <div><label className="label">Completed operation</label><select className="input" required value={inspectionForm.operationId} onChange={e => setInspectionForm(v => ({ ...v, operationId: e.target.value }))}><option value="">Select operation</option>{operations.filter(x => x.status === "Completed").map(x => <option key={x.id} value={x.id}>{x.sequence}. {x.operationName}</option>)}</select></div>}
        <div className="grid grid-cols-2 gap-2">
          <div><label className="label">Inspected qty</label><input className="input" type="number" min="0.000001" step="0.000001" required value={inspectionForm.inspectedQuantity} onChange={e => setInspectionForm(v => ({ ...v, inspectedQuantity: Number(e.target.value) }))} /></div>
          <div><label className="label">Accepted qty</label><input className="input" type="number" min="0" step="0.000001" value={inspectionForm.acceptedQuantity} onChange={e => setInspectionForm(v => ({ ...v, acceptedQuantity: Number(e.target.value) }))} /></div>
          <div><label className="label">Rejected qty</label><input className="input" type="number" min="0" step="0.000001" value={inspectionForm.rejectedQuantity} onChange={e => setInspectionForm(v => ({ ...v, rejectedQuantity: Number(e.target.value) }))} /></div>
          <div><label className="label">Rework qty</label><input className="input" type="number" min="0" step="0.000001" value={inspectionForm.reworkQuantity} onChange={e => setInspectionForm(v => ({ ...v, reworkQuantity: Number(e.target.value) }))} /></div>
        </div>
        <div><label className="label">Evidence reference (required)</label><input className="input" required minLength={3} value={inspectionForm.evidenceReference} onChange={e => setInspectionForm(v => ({ ...v, evidenceReference: e.target.value }))} placeholder="Inspection certificate, test report or QA record ID" /></div>
        <button className="btn-primary w-full" disabled={busy || !selectedOrderId || selectedOrder?.status !== "InProgress"}>Record inspection</button>
        <div className="border-t pt-3 space-y-2">
          {inspections.map(x => <div key={x.id} className="rounded border p-2 text-sm"><div className="font-medium">{x.inspectionType} · {x.result}</div><div className="text-xs text-slate-500">Inspected {fmt(x.inspectedQuantity)} · accepted {fmt(x.acceptedQuantity)} · rejected {fmt(x.rejectedQuantity)} · rework {fmt(x.reworkQuantity)}</div></div>)}
          {!inspections.length && <p className="text-xs text-slate-500">No inspection evidence recorded.</p>}
        </div>
      </form>
    </div>

    <div className="grid grid-cols-1 xl:grid-cols-3 gap-5">
      <form onSubmit={prepareRework} className="card space-y-3 h-fit">
        <h3 className="font-semibold">Rework control</h3>
        <div><label className="label">Completed operation</label><select className="input" required value={reworkForm.operationId} onChange={e => setReworkForm(v => ({ ...v, operationId: e.target.value }))}><option value="">Select operation</option>{operations.filter(x => x.status === "Completed").map(x => <option key={x.id} value={x.id}>{x.sequence}. {x.operationName}</option>)}</select></div>
        <div className="grid grid-cols-2 gap-2">
          <div><label className="label">Quantity</label><input className="input" type="number" min="0.000001" step="0.000001" required value={reworkForm.quantity} onChange={e => setReworkForm(v => ({ ...v, quantity: Number(e.target.value) }))} /></div>
          <div><label className="label">Rework cost</label><input className="input" type="number" min="0.01" step="0.01" required value={reworkForm.reworkCost} onChange={e => setReworkForm(v => ({ ...v, reworkCost: Number(e.target.value) }))} /></div>
        </div>
        <div><label className="label">Reason</label><input className="input" required value={reworkForm.reason} onChange={e => setReworkForm(v => ({ ...v, reason: e.target.value }))} /></div>
        <button className="btn-primary w-full" disabled={busy || !selectedOrderId || selectedOrder?.status !== "InProgress"}>Prepare rework</button>
        <div className="border-t pt-3 space-y-2">
          {reworkRecords.map(x => <div key={x.id} className="rounded border p-2 text-sm"><div className="font-medium">{fmt(x.quantity)} units · {fmt(x.reworkCost)} · {x.status}</div><div className="flex gap-2 mt-2">{x.status === "Draft" && <button type="button" className="btn-secondary text-xs" disabled={busy} onClick={() => void run(() => api.post("/manufacturing/rework/" + x.id + "/approve"), "Rework approved.")}>Approve</button>}{x.status === "Approved" && <button type="button" className="btn-secondary text-xs" disabled={busy} onClick={() => void run(() => api.post("/manufacturing/rework/" + x.id + "/post", { postingDate: today() }), "Rework posted to WIP.")}>Post to WIP</button>}</div></div>)}
          {!reworkRecords.length && <p className="text-xs text-slate-500">No rework records.</p>}
        </div>
      </form>

      <form onSubmit={prepareScrap} className="card space-y-3 h-fit">
        <h3 className="font-semibold">Scrap disposition</h3>
        <div><label className="label">Scrap quantity</label><input className="input" type="number" min="0.000001" step="0.000001" required value={scrapForm.quantity} onChange={e => setScrapForm(v => ({ ...v, quantity: Number(e.target.value) }))} /></div>
        <div><label className="label">Reason code</label><input className="input" required value={scrapForm.reasonCode} onChange={e => setScrapForm(v => ({ ...v, reasonCode: e.target.value }))} /></div>
        <button className="btn-primary w-full" disabled={busy || !selectedOrderId || selectedOrder?.status !== "InProgress"}>Prepare scrap</button>
        <div className="border-t pt-3 space-y-2">
          {scrapRecords.map(x => <div key={x.id} className="rounded border p-2 text-sm"><div className="font-medium">{fmt(x.quantity)} units · {fmt(x.scrapCost)} · {x.status}</div><div className="text-xs text-slate-500">{x.reasonCode}</div><div className="flex gap-2 mt-2">{x.status === "Draft" && <button type="button" className="btn-secondary text-xs" disabled={busy} onClick={() => void run(() => api.post("/manufacturing/scrap/" + x.id + "/approve"), "Scrap approved.")}>Approve</button>}{x.status === "Approved" && <button type="button" className="btn-secondary text-xs" disabled={busy} onClick={() => void run(() => api.post("/manufacturing/scrap/" + x.id + "/post", { postingDate: today() }), "Scrap written off from WIP.")}>Post write-off</button>}</div></div>)}
          {!scrapRecords.length && <p className="text-xs text-slate-500">No scrap records.</p>}
        </div>
      </form>

      <section className="card space-y-3">
        <h3 className="font-semibold">WIP reconciliation</h3>
        {reconciliation ? <>
          <div className="grid grid-cols-2 gap-3 text-sm">
            <div><div className="text-xs text-slate-500">Material issues</div><div className="font-medium">{fmt(reconciliation.materialIssues)} {reconciliation.functionalCurrency}</div></div>
            <div><div className="text-xs text-slate-500">Labour absorbed</div><div className="font-medium">{fmt(reconciliation.labourAbsorbed)}</div></div>
            <div><div className="text-xs text-slate-500">Overhead absorbed</div><div className="font-medium">{fmt(reconciliation.overheadAbsorbed)}</div></div>
            <div><div className="text-xs text-slate-500">Finished goods received</div><div className="font-medium">{fmt(reconciliation.finishedGoodsReceived)}</div></div>
            <div><div className="text-xs text-slate-500">Expected WIP</div><div className="font-medium">{fmt(reconciliation.expectedWip)}</div></div>
            <div><div className="text-xs text-slate-500">Ledger WIP</div><div className="font-medium">{fmt(reconciliation.ledgerWip)}</div></div>
          </div>
          <div className="text-sm font-medium">{reconciliation.reconciled ? "Source and GL WIP reconcile" : "WIP reconciliation exceptions"}</div>
          {reconciliation.exceptions.map((x, i) => <p key={i} className="text-xs text-red-700">{x}</p>)}
        </> : <p className="text-sm text-slate-500">WIP reconciliation is unavailable.</p>}
      </section>

      <section className="card space-y-3">
        <h3 className="font-semibold">Production cost variance</h3>
        {variance ? <>
          <div className="grid grid-cols-2 gap-3 text-sm">
            <div><div className="text-xs text-slate-500">Standard material</div><div className="font-medium">{fmt(variance.standardMaterialCost)}</div></div>
            <div><div className="text-xs text-slate-500">Actual material</div><div className="font-medium">{fmt(variance.actualMaterialCost)}</div></div>
            <div><div className="text-xs text-slate-500">Standard labour</div><div className="font-medium">{fmt(variance.standardLabourCost)}</div></div>
            <div><div className="text-xs text-slate-500">Actual labour</div><div className="font-medium">{fmt(variance.actualLabourCost)}</div></div>
            <div><div className="text-xs text-slate-500">Standard overhead</div><div className="font-medium">{fmt(variance.standardOverheadCost)}</div></div>
            <div><div className="text-xs text-slate-500">Actual overhead</div><div className="font-medium">{fmt(variance.actualOverheadCost)}</div></div>
            <div><div className="text-xs text-slate-500">Scrap allocation · included in actual cost</div><div className="font-medium">{fmt(variance.scrapCost)}</div></div>
            <div><div className="text-xs text-slate-500">Rework cost</div><div className="font-medium">{fmt(variance.reworkCost)}</div></div>
          </div>
          <p className="text-xs text-slate-500">Scrap cost is a disposition of the actual material and conversion costs shown above, not an additional cost pool. Rework cost is incremental WIP expenditure.</p>
          <div className="border-t pt-3"><div className="text-xs text-slate-500">Net production variance · {variance.status}</div><div className="text-xl font-semibold">{fmt(variance.totalVariance)}</div><div className="text-xs text-slate-500">{variance.journalEntryId ? "Posted to the general ledger" : "No variance journal required"}</div></div>
        </> : <p className="text-sm text-slate-500">Variance analysis becomes available after routed production is completed.</p>}
      </section>
    </div>
  </section>;
}
