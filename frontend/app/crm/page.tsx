"use client";

import { useEffect, useState } from "react";
import AppShell from "@/components/AppShell";
import { api, extractErrorMessage } from "@/lib/api";

const NEXT_STAGES: Record<string, string[]> = {
  New: ["New", "Contacted", "Lost"],
  Contacted: ["Contacted", "Qualified", "Lost"],
  Qualified: ["Qualified", "Won", "Lost"],
  Lost: ["Lost", "Contacted"],
  Won: ["Won"],
};

export default function CrmPage() {
  const [leads, setLeads] = useState<any[]>([]);
  const [orders, setOrders] = useState<any[]>([]);
  const [quotes, setQuotes] = useState<any[]>([]);
  const [customers, setCustomers] = useState<any[]>([]);
  const [invoices, setInvoices] = useState<any[]>([]);
  const [items, setItems] = useState<any[]>([]);
  const [accounts, setAccounts] = useState<any[]>([]);
  const [warehouses, setWarehouses] = useState<any[]>([]);
  const [fulfillmentWarehouseId, setFulfillmentWarehouseId] = useState("");
  const [selectedDispatchOrderId, setSelectedDispatchOrderId] = useState("");
  const [deliveryNotes, setDeliveryNotes] = useState<any[]>([]);
  const [returns, setReturns] = useState<any[]>([]);
  const [returnDeliveryNotes, setReturnDeliveryNotes] = useState<any[]>([]);
  const [selectedReturnOrderId, setSelectedReturnOrderId] = useState("");
  const [returnCandidates, setReturnCandidates] = useState<any | null>(null);
  const [returnQuantities, setReturnQuantities] = useState<Record<string, number>>({});
  const [returnReason, setReturnReason] = useState("");
  const [returnCancelReason, setReturnCancelReason] = useState("");
  const [inspectionReturnId, setInspectionReturnId] = useState("");
  const [inspectionDrafts, setInspectionDrafts] = useState<Record<string, { quantityAccepted: number; quantityRejected: number; disposition: string; notes: string }>>({});
  const [creditReturnId, setCreditReturnId] = useState("");
  const [creditArControlAccountId, setCreditArControlAccountId] = useState("");
  const [creditVatOutputAccountId, setCreditVatOutputAccountId] = useState("");
  const [creditReason, setCreditReason] = useState("");
  const [creditQuantities, setCreditQuantities] = useState<Record<string, number>>({});
  const [successMessage, setSuccessMessage] = useState<string | null>(null);
  const [traceDispatch, setTraceDispatch] = useState<{ noteId: string; lines: any[] } | null>(null);
  const [traceSelections, setTraceSelections] = useState<Record<string, Array<{ traceBalanceId: string; quantity: number }>>>({});
  const [deliveryQuantities, setDeliveryQuantities] = useState<Record<string, number>>({});
  const [deliveryCancelReason, setDeliveryCancelReason] = useState("");
  const [deliveryEvidence, setDeliveryEvidence] = useState({
    recipientName: "", signedBy: "", signedAt: new Date().toISOString().slice(0, 16), evidenceReference: ""
  });
  const [cancellationReason, setCancellationReason] = useState("");
  const [orderForm, setOrderForm] = useState({ customerId: "", orderDate: new Date().toISOString().slice(0, 10), inventoryItemId: "", quantity: 1, unitPrice: 0 });
  const [invoiceAccounts, setInvoiceAccounts] = useState({ incomeAccountId: "", vatControlAccountId: "" });
  const [tab, setTab] = useState<"leads" | "quotes" | "orders" | "returns">("leads");
  const [quoteDecisionReason, setQuoteDecisionReason] = useState("");
  const [quoteForm, setQuoteForm] = useState({ customerId: "", quoteDate: new Date().toISOString().slice(0, 10), validUntil: new Date(Date.now() + 30 * 86400000).toISOString().slice(0, 10), inventoryItemId: "", quantity: 1, unitPrice: 0, notes: "" });
  const [error, setError] = useState<string | null>(null);
  const [newLead, setNewLead] = useState({ name: "", email: "", phone: "", companyName: "", source: "", valueEstimate: 0 });

  function load() {
    api.get("/crm/leads").then((r) => setLeads(r.data)).catch((e) => setError(extractErrorMessage(e)));
    api.get("/crm/sales-orders").then((r) => setOrders(r.data)).catch((e) => setError(extractErrorMessage(e)));
    api.get("/crm/sales-quotes").then((r) => setQuotes(r.data)).catch((e) => setError(extractErrorMessage(e)));
    api.get("/crm/customer-returns").then((r) => setReturns(r.data)).catch((e) => setError(extractErrorMessage(e)));
    api.get("/ar/customers").then((r) => setCustomers(r.data)).catch(() => {});
    api.get("/ar/invoices").then((r) => setInvoices(r.data)).catch(() => {});
    api.get("/inventory/items").then((r) => setItems(r.data.filter((x: any) => x.isActive))).catch(() => {});
    api.get("/gl/accounts").then((r) => setAccounts(r.data.filter((x: any) => x.isActive))).catch(() => {});
    api.get("/inventory/warehouses").then((r) => setWarehouses(r.data.filter((x: any) => x.isActive))).catch(() => {});
  }
  useEffect(load, []);

  async function createLead(e: React.FormEvent) {
    e.preventDefault();
    try { await api.post("/crm/leads", newLead); load(); } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function updateStatus(id: string, status: string) {
    try { await api.post(`/crm/leads/${id}/status`, JSON.stringify(status), { headers: { "Content-Type": "application/json" } }); load(); }
    catch (err) { setError(extractErrorMessage(err)); }
  }

  async function createSalesOrder(e: React.FormEvent) {
    e.preventDefault();
    try {
      await api.post("/crm/sales-orders", {
        customerId: orderForm.customerId, orderDate: orderForm.orderDate,
        lines: [{ inventoryItemId: orderForm.inventoryItemId, quantity: orderForm.quantity, unitPrice: orderForm.unitPrice }]
      });
      setOrderForm({ ...orderForm, inventoryItemId: "", quantity: 1, unitPrice: 0 });
      load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function saveQuote(e: React.FormEvent) {
    e.preventDefault();
    try {
      await api.post("/crm/sales-quotes", {
        customerId: quoteForm.customerId, quoteDate: quoteForm.quoteDate,
        validUntil: quoteForm.validUntil, notes: quoteForm.notes,
        lines: [{ inventoryItemId: quoteForm.inventoryItemId, quantity: quoteForm.quantity, unitPrice: quoteForm.unitPrice }]
      });
      setQuoteForm({ ...quoteForm, inventoryItemId: "", quantity: 1, unitPrice: 0, notes: "" });
      setError(null); load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function quoteAction(id: string, action: "submit" | "approve" | "reject" | "convert" | "revise") {
    try {
      if (action === "revise") {
        await api.post(`/crm/sales-quotes/${id}/revise`, {
          validUntil: quoteForm.validUntil,
          notes: quoteForm.notes,
          lines: [{ inventoryItemId: quoteForm.inventoryItemId, quantity: quoteForm.quantity, unitPrice: quoteForm.unitPrice }]
        });
      } else if (action === "reject") {
        if (!quoteDecisionReason.trim()) { setError("Enter a rejection reason."); return; }
        await api.post(`/crm/sales-quotes/${id}/reject`, { reason: quoteDecisionReason.trim() });
        setQuoteDecisionReason("");
      } else {
        await api.post(`/crm/sales-quotes/${id}/${action}`);
      }
      setError(null); load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function confirmOrder(id: string) {
    try { await api.post(`/crm/sales-orders/${id}/confirm`); load(); }
    catch (err) { setError(extractErrorMessage(err)); }
  }

  async function fulfillOrder(id: string) {
    if (!deliveryEvidence.recipientName.trim() || !deliveryEvidence.signedBy.trim() ||
        !deliveryEvidence.signedAt || !deliveryEvidence.evidenceReference.trim()) {
      setError("Record the receiving person, signatory, sign-off time and durable signed-delivery evidence reference before fulfilment.");
      return;
    }
    try {
      await api.post(`/crm/sales-orders/${id}/fulfill`, {
        warehouseId: fulfillmentWarehouseId || null,
        fulfillmentDate: new Date().toISOString().slice(0, 10),
        recipientName: deliveryEvidence.recipientName.trim(),
        signedBy: deliveryEvidence.signedBy.trim(),
        signedAt: new Date(deliveryEvidence.signedAt).toISOString(),
        evidenceReference: deliveryEvidence.evidenceReference.trim()
      });
      setError(null); load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function invoiceOrder(id: string) {
    if (!invoiceAccounts.incomeAccountId || !invoiceAccounts.vatControlAccountId) {
      setError("Select an Income account and VAT control account before invoicing."); return;
    }
    try {
      await api.post(`/crm/sales-orders/${id}/invoice`, invoiceAccounts);
      setError(null); load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function cancelOrder(id: string) {
    if (!cancellationReason.trim()) {
      setError("Enter a reason before cancelling a sales order."); return;
    }
    try {
      await api.post(`/crm/sales-orders/${id}/cancel`, { reason: cancellationReason.trim() });
      setError(null); setCancellationReason(""); load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function openDeliveryNotes(orderId: string) {
    setSelectedDispatchOrderId(orderId);
    setDeliveryQuantities({});
    try {
      const response = await api.get(`/crm/sales-orders/${orderId}/delivery-notes`);
      setDeliveryNotes(response.data);
      setError(null);
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function refreshDeliveryNotes() {
    if (!selectedDispatchOrderId) return;
    try {
      const response = await api.get(`/crm/sales-orders/${selectedDispatchOrderId}/delivery-notes`);
      setDeliveryNotes(response.data);
      load();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function createPartialDeliveryNote() {
    const order = orders.find(x => x.id === selectedDispatchOrderId);
    const lines = (order?.lines ?? []).filter((line: any) => Number(deliveryQuantities[line.id] ?? 0) > 0)
      .map((line: any) => ({ salesOrderLineId: line.id, quantity: Number(deliveryQuantities[line.id]) }));
    if (!lines.length) { setError("Enter a positive dispatch quantity for at least one sales-order line."); return; }
    if (!deliveryEvidence.recipientName.trim() || !deliveryEvidence.signedBy.trim() ||
        !deliveryEvidence.signedAt || !deliveryEvidence.evidenceReference.trim()) {
      setError("Record the receiving person, signatory, sign-off time and durable signed-delivery evidence reference.");
      return;
    }
    try {
      await api.post(`/crm/sales-orders/${selectedDispatchOrderId}/delivery-notes`, {
        dispatchDate: new Date().toISOString().slice(0, 10),
        warehouseId: fulfillmentWarehouseId || null,
        carrier: null, vehicleReference: null,
        recipientName: deliveryEvidence.recipientName.trim(),
        signedBy: deliveryEvidence.signedBy.trim(),
        signedAt: new Date(deliveryEvidence.signedAt).toISOString(),
        evidenceReference: deliveryEvidence.evidenceReference.trim(),
        lines
      });
      setDeliveryQuantities({});
      setError(null);
      await refreshDeliveryNotes();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function openTraceDispatch(noteId: string) {
    try {
      const response = await api.get(`/crm/delivery-notes/${noteId}/trace-balances`);
      setTraceDispatch({ noteId, lines: response.data });
      setTraceSelections(Object.fromEntries(response.data
        .filter((line: any) => line.required && line.balances.length === 1 &&
          Number(line.balances[0].quantityOnHand) >= Number(line.quantity))
        .map((line: any) => [line.deliveryNoteLineId, [{
          traceBalanceId: line.balances[0].id, quantity: Number(line.quantity)
        }]])));
      setError(null);
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function postDeliveryNote(noteId: string) {
    const allocationLines = traceDispatch?.noteId === noteId ? traceDispatch.lines : [];
    const invalid = allocationLines.filter((line: any) => line.required &&
      (!traceSelections[line.deliveryNoteLineId]?.length ||
       Math.abs(traceSelections[line.deliveryNoteLineId].reduce((sum, allocation) => sum + Number(allocation.quantity), 0) - Number(line.quantity)) > 0.000001));
    if (invalid.length) {
      setError(`Allocate the full dispatch quantity across eligible lots or serials for: ${invalid.map((x: any) => x.sku).join(", ")}.`);
      return;
    }
    try {
      await api.post(`/crm/delivery-notes/${noteId}/post`, {
        traceSelections: allocationLines.filter((line: any) => line.required)
          .flatMap((line: any) => (traceSelections[line.deliveryNoteLineId] ?? []).map(allocation => ({
            deliveryNoteLineId: line.deliveryNoteLineId,
            traceBalanceId: allocation.traceBalanceId,
            quantity: Number(allocation.quantity)
          })))
      });
      setTraceDispatch(null);
      setTraceSelections({});
      setError(null);
      await refreshDeliveryNotes();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function cancelDeliveryNote(noteId: string) {
    if (!deliveryCancelReason.trim()) { setError("Enter a reason before cancelling a draft delivery note."); return; }
    try {
      await api.post(`/crm/delivery-notes/${noteId}/cancel`, { reason: deliveryCancelReason.trim() });
      setDeliveryCancelReason("");
      setError(null);
      await refreshDeliveryNotes();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function openReturnDeliveryNotes(orderId: string) {
    setSelectedReturnOrderId(orderId);
    setReturnDeliveryNotes([]);
    setReturnCandidates(null);
    if (!orderId) return;
    try {
      const response = await api.get(`/crm/sales-orders/${orderId}/delivery-notes`);
      setReturnDeliveryNotes(response.data.filter((note: any) => note.status === "Posted"));
      setError(null);
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function openReturnCandidates(noteId: string) {
    setReturnCandidates(null);
    setReturnQuantities({});
    if (!noteId) return;
    try {
      const response = await api.get(`/crm/customer-returns/delivery-notes/${noteId}/candidates`);
      setReturnCandidates(response.data);
      setError(null);
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function refreshReturns() {
    try {
      const response = await api.get("/crm/customer-returns");
      setReturns(response.data);
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function createCustomerReturn() {
    if (!returnCandidates || !returnReason.trim()) {
      setError("Select a posted delivery note and enter a return reason.");
      return;
    }
    if (returnCandidates.lines.some((line: any) => line.invoiceExists && !line.invoiceLineSourceAvailable)) {
      setError("The original invoice is missing an exact sales-order line link. Reconcile the invoice source before recording this return.");
      return;
    }
    const lines = returnCandidates.lines.flatMap((line: any) => line.sourceMovements.map((movement: any) => {
      const quantityReturned = Number(returnQuantities[movement.id] ?? 0);
      return quantityReturned > 0 ? {
        deliveryNoteLineId: line.deliveryNoteLineId,
        quantityReturned,
        sourceInventoryMovementId: movement.id,
        inventoryLotBalanceId: movement.inventoryLotBalanceId
      } : null;
    }).filter(Boolean));
    if (!lines.length) { setError("Enter a positive quantity against at least one original issue movement."); return; }
    for (const line of returnCandidates.lines) {
      for (const movement of line.sourceMovements) {
        const quantity = Number(returnQuantities[movement.id] ?? 0);
        if (quantity > Number(movement.quantityRemaining) + 0.000001) {
          setError(`Return quantity exceeds the remaining source issue quantity for ${line.sku}.`);
          return;
        }
        if (quantity > 0 && movement.traceabilityEvidenceMissing) {
          setError(`The original lot or serial evidence is missing for ${line.sku}; reconcile it before intake.`);
          return;
        }
      }
    }
    try {
      await api.post("/crm/customer-returns", {
        deliveryNoteId: returnCandidates.deliveryNoteId,
        returnDate: new Date().toISOString().slice(0, 10),
        reason: returnReason.trim(),
        lines
      });
      setReturnReason("");
      setReturnCandidates(null);
      setReturnQuantities({});
      setError(null);
      await refreshReturns();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function receiveCustomerReturn(id: string) {
    try { await api.post(`/crm/customer-returns/${id}/receive`); setError(null); await refreshReturns(); }
    catch (err) { setError(extractErrorMessage(err)); }
  }

  async function cancelCustomerReturn(id: string) {
    if (!returnCancelReason.trim()) { setError("Enter a reason before cancelling a draft customer return."); return; }
    try {
      await api.post(`/crm/customer-returns/${id}/cancel`, { reason: returnCancelReason.trim() });
      setReturnCancelReason("");
      setError(null);
      await refreshReturns();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  async function postCustomerReturnInventory(id: string) {
    try { await api.post(`/crm/customer-returns/${id}/post-inventory`); setError(null); await refreshReturns(); }
    catch (err) { setError(extractErrorMessage(err)); }
  }

  function openReturnCreditNote(returnRecord: any) {
    const customer = customers.find(x => x.id === returnRecord.customerId);
    const order = orders.find(x => x.id === returnRecord.salesOrderId);
    const invoice = invoices.find(x => x.id === order?.arInvoiceId);
    if (!invoice || !["Posted", "Partial"].includes(invoice.status) || Number(invoice.outstanding) <= 0) {
      setError("This return has no open posted receivable balance for a credit note. Process any customer refund or credit-balance settlement separately.");
      return;
    }
    setCreditReturnId(returnRecord.id);
    setCreditArControlAccountId(customer?.arAccountId ?? "");
    setCreditVatOutputAccountId(invoice?.vatOutputAccountId ?? "");
    setCreditReason(`Credit for customer return ${returnRecord.returnNumber}`);
    setCreditQuantities(Object.fromEntries((returnRecord.lines ?? [])
      .filter((line: any) => line.arInvoiceLineId && Number(line.quantityAccepted) > 0)
      .map((line: any) => [line.id, Number(line.quantityAccepted)])));
  }

  async function createReturnCreditNote(returnRecord: any) {
    const lines = (returnRecord.lines ?? []).map((line: any) => ({
      customerReturnLineId: line.id,
      quantity: Number(creditQuantities[line.id] ?? 0)
    })).filter((line: any) => line.quantity > 0);
    if (!creditArControlAccountId || !creditReason.trim() || !lines.length) {
      setError("Select an AR control account, enter a reason and specify at least one accepted return quantity to credit.");
      return;
    }
    if (lines.some((line: any) => {
      const source = returnRecord.lines.find((x: any) => x.id === line.customerReturnLineId);
      return !source?.arInvoiceLineId || line.quantity > Number(source.quantityAccepted);
    })) {
      setError("Credit quantities must be linked to the original invoice line and cannot exceed inspected accepted quantities.");
      return;
    }
    try {
      const response = await api.post("/ar/credit-notes/from-customer-return", {
        customerReturnId: returnRecord.id,
        lines,
        arControlAccountId: creditArControlAccountId,
        vatOutputAccountId: creditVatOutputAccountId || null,
        reason: creditReason.trim()
      });
      setSuccessMessage(`Draft credit note ${response.data.creditNote.creditNoteNo} created with ${response.data.lines.length} source-linked lines. Approval and posting remain in Accounts Receivable.`);
      setCreditReturnId("");
      setError(null);
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  function openReturnInspection(returnRecord: any) {
    setInspectionReturnId(returnRecord.id);
    setInspectionDrafts(Object.fromEntries((returnRecord.lines ?? []).map((line: any) => {
      const item = items.find(x => x.id === line.inventoryItemId);
      const traceable = item?.requiresLotTracking || item?.requiresSerialTracking || item?.requiresExpiryTracking;
      return [line.id, { quantityAccepted: 0, quantityRejected: 0, disposition: traceable ? "Quarantine" : "Restock", notes: "" }];
    })));
  }

  async function inspectCustomerReturn(returnRecord: any) {
    const lines = (returnRecord.lines ?? []).map((line: any) => {
      const decision = inspectionDrafts[line.id] ?? { quantityAccepted: 0, quantityRejected: 0, disposition: "Restock", notes: "" };
      return { lineId: line.id, ...decision };
    });
    if (lines.some((line: any, index: number) =>
      Number(line.quantityAccepted) < 0 || Number(line.quantityRejected) < 0 ||
      Math.abs(Number(line.quantityAccepted) + Number(line.quantityRejected) - Number(returnRecord.lines[index].quantityReturned)) > 0.000001)) {
      setError("For every line, accepted plus rejected quantity must equal the quantity physically returned.");
      return;
    }
    try {
      await api.post(`/crm/customer-returns/${returnRecord.id}/inspect`, { lines });
      setInspectionReturnId("");
      setError(null);
      await refreshReturns();
    } catch (err) { setError(extractErrorMessage(err)); }
  }

  return (
    <AppShell>
      <h1 className="text-2xl font-bold mb-1">CRM & Sales</h1>
      <p className="text-slate-500 mb-6">Lead pipeline, quotation approval, stock-reserved sales orders, fulfilment and AR invoicing.</p>
      <div className="flex gap-2 mb-6">
        {(["leads", "quotes", "orders", "returns"] as const).map((t) => (<button key={t} className={tab === t ? "btn-primary" : "btn-secondary"} onClick={() => setTab(t)}>{t === "leads" ? "Leads" : t === "quotes" ? "Quotations" : t === "orders" ? "Sales Orders" : "Customer Returns"}</button>))}
      </div>
      {error && <div className="text-sm text-red-600 mb-4">{error}</div>}
      {successMessage && <div className="text-sm text-green-700 mb-4">{successMessage}</div>}

      {tab === "leads" && (
        <div className="grid grid-cols-1 lg:grid-cols-3 gap-6">
          <div className="lg:col-span-2 card overflow-x-auto">
            <table className="table-base">
              <thead><tr><th>Name</th><th>Company</th><th>Value Est.</th><th>Status</th></tr></thead>
              <tbody>
                {leads.map((l) => (
                  <tr key={l.id}>
                    <td>{l.name}</td><td>{l.companyName}</td><td className="text-right">{Number(l.valueEstimate).toFixed(2)}</td>
                    <td>
                      <select className="input py-1" value={l.status} onChange={(e) => updateStatus(l.id, e.target.value)}>
                        {(NEXT_STAGES[l.status] ?? [l.status]).map((s) => <option key={s}>{s}</option>)}
                      </select>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          <form onSubmit={createLead} className="card space-y-3 h-fit">
            <h2 className="font-semibold">New Lead</h2>
            <div><label className="label">Name</label><input className="input" required value={newLead.name} onChange={(e) => setNewLead({ ...newLead, name: e.target.value })} /></div>
            <div><label className="label">Company</label><input className="input" value={newLead.companyName} onChange={(e) => setNewLead({ ...newLead, companyName: e.target.value })} /></div>
            <div><label className="label">Value Estimate</label><input className="input" type="number" value={newLead.valueEstimate} onChange={(e) => setNewLead({ ...newLead, valueEstimate: Number(e.target.value) })} /></div>
            <button className="btn-primary w-full">Add Lead</button>
          </form>
        </div>
      )}

      {tab === "quotes" && (
        <div className="grid grid-cols-1 xl:grid-cols-3 gap-6">
          <div className="xl:col-span-2 card overflow-x-auto">
            <table className="table-base">
              <thead><tr><th>Quote #</th><th>Date / expiry</th><th>Version</th><th>Status</th><th>Workflow</th></tr></thead>
              <tbody>{quotes.map((q) => (
                <tr key={q.id}>
                  <td className="font-mono">{q.quoteNo}</td>
                  <td>{new Date(q.quoteDate).toLocaleDateString()} / {new Date(q.validUntil).toLocaleDateString()}</td>
                  <td>{q.currentVersion}</td><td>{q.status}</td>
                  <td className="space-x-2">
                    {q.status === "Draft" && <button className="btn-secondary text-xs" onClick={() => quoteAction(q.id, "submit")}>Submit</button>}
                    {q.status === "Rejected" && <button className="btn-secondary text-xs" onClick={() => quoteAction(q.id, "revise")}>Revise using form</button>}
                    {q.status === "PendingApproval" && <><button className="btn-secondary text-xs" onClick={() => quoteAction(q.id, "approve")}>Approve</button><button className="btn-secondary text-xs" onClick={() => quoteAction(q.id, "reject")}>Reject</button></>}
                    {q.status === "Approved" && <button className="btn-primary text-xs" onClick={() => quoteAction(q.id, "convert")}>Convert to order</button>}
                    {q.convertedSalesOrderId && <span className="text-xs text-green-700">Order linked</span>}
                  </td>
                </tr>
              ))}</tbody>
            </table>
            {!quotes.length && <p className="text-sm text-slate-500 py-4">No quotations have been created.</p>}
            <div className="mt-4 max-w-md"><label className="label">Rejection reason (required)</label><input className="input" value={quoteDecisionReason} onChange={e=>setQuoteDecisionReason(e.target.value)} placeholder="Explain why the quotation is rejected"/></div>
            <p className="text-xs text-slate-500 mt-3">Approval is separate from quote creation. The creator cannot approve or reject their own quote. Approved quotes convert to draft sales orders; stock is reserved only when the order is confirmed.</p>
          </div>
          <form onSubmit={saveQuote} className="card space-y-3 h-fit">
            <h2 className="font-semibold">Create quotation</h2>
            <div><label className="label">Customer</label><select className="input" required value={quoteForm.customerId} onChange={e=>setQuoteForm({...quoteForm,customerId:e.target.value})}><option value="">Select customer</option>{customers.filter(x=>x.isActive).map(x=><option key={x.id} value={x.id}>{x.code} — {x.name}</option>)}</select></div>
            <div className="grid grid-cols-2 gap-2"><div><label className="label">Quote date</label><input className="input" type="date" required value={quoteForm.quoteDate} onChange={e=>setQuoteForm({...quoteForm,quoteDate:e.target.value})}/></div><div><label className="label">Valid until</label><input className="input" type="date" required value={quoteForm.validUntil} onChange={e=>setQuoteForm({...quoteForm,validUntil:e.target.value})}/></div></div>
            <div><label className="label">Inventory item</label><select className="input" required value={quoteForm.inventoryItemId} onChange={e=>{const item=items.find(x=>x.id===e.target.value);setQuoteForm({...quoteForm,inventoryItemId:e.target.value,unitPrice:Number(item?.standardSalesPrice||0)})}}><option value="">Select item</option>{items.map(x=><option key={x.id} value={x.id}>{x.sku} — {x.name}</option>)}</select></div>
            <div className="grid grid-cols-2 gap-2"><div><label className="label">Quantity</label><input className="input" type="number" min="0.000001" step="0.000001" required value={quoteForm.quantity} onChange={e=>setQuoteForm({...quoteForm,quantity:Number(e.target.value)})}/></div><div><label className="label">Unit price</label><input className="input" type="number" min="0" step="0.01" required value={quoteForm.unitPrice} onChange={e=>setQuoteForm({...quoteForm,unitPrice:Number(e.target.value)})}/></div></div>
            <div><label className="label">Terms / notes</label><textarea className="input" rows={2} value={quoteForm.notes} onChange={e=>setQuoteForm({...quoteForm,notes:e.target.value})}/></div>
            <button className="btn-primary w-full" disabled={!customers.length||!items.length}>Save draft quotation</button>
          </form>
        </div>
      )}

      {tab === "orders" && (
        <div className="grid grid-cols-1 xl:grid-cols-3 gap-6">
          <div className="xl:col-span-2 card overflow-x-auto">
            <table className="table-base">
              <thead><tr><th>Order #</th><th>Date</th><th>Status</th><th>Total</th><th>Workflow</th></tr></thead>
              <tbody>{orders.map((o) => (
                <tr key={o.id}>
                  <td className="font-mono">{o.orderNo}</td><td>{new Date(o.orderDate).toLocaleDateString()}</td>
                  <td>{o.status}</td><td className="text-right">{Number(o.total).toFixed(2)}</td>
                  <td className="space-x-2">
                    {o.status === "Draft" && <button className="btn-secondary text-xs" onClick={() => confirmOrder(o.id)}>Confirm</button>}
                    {(o.status === "Confirmed" || o.status === "Invoiced") && <>
                      <button className="btn-secondary text-xs" onClick={() => openDeliveryNotes(o.id)}>Delivery notes</button>
                      {!((o.lines ?? []).some((line: any) => { const item = items.find(x => x.id === line.inventoryItemId); return item?.requiresLotTracking || item?.requiresSerialTracking || item?.requiresExpiryTracking; })) && <button className="btn-secondary text-xs" onClick={() => fulfillOrder(o.id)}>Dispatch all remaining</button>}
                      {(o.lines ?? []).some((line: any) => { const item = items.find(x => x.id === line.inventoryItemId); return item?.requiresLotTracking || item?.requiresSerialTracking || item?.requiresExpiryTracking; }) && <span className="text-xs text-amber-700">Use delivery notes to allocate exact lots / serials.</span>}
                    </>}
                    {(o.status === "Draft" || o.status === "Confirmed") && <button className="btn-secondary text-xs" onClick={() => cancelOrder(o.id)}>Cancel order</button>}
                    {(o.status === "Confirmed" || o.status === "Fulfilled") && !o.arInvoiceId && <button className="btn-primary text-xs" onClick={() => invoiceOrder(o.id)}>Create AR invoice</button>}
                    {o.arInvoiceId && <span className="text-xs text-green-700">Invoice linked</span>}
                    {o.status === "Fulfilled" && !o.arInvoiceId && <span className="text-xs text-slate-500">Stock fulfilled</span>}
                  </td>
                </tr>
              ))}</tbody>
            </table>
            {!orders.length && <p className="text-sm text-slate-500 py-4">No sales orders have been created.</p>}
            {selectedDispatchOrderId && (() => {
              const selectedOrder = orders.find(x => x.id === selectedDispatchOrderId);
              if (!selectedOrder) return null;
              return <section className="mt-6 border rounded-lg p-4 space-y-4">
                <div className="flex items-center justify-between gap-3">
                  <h3 className="font-semibold">Delivery notes — {selectedOrder.orderNo}</h3>
                  <button type="button" className="btn-secondary text-xs" onClick={() => setSelectedDispatchOrderId("")}>Close</button>
                </div>
                <div className="space-y-2">
                  <p className="text-sm font-medium">Dispatch quantities by sales-order line</p>
                  {(selectedOrder.lines ?? []).map((line: any) => (
                    <div key={line.id} className="grid grid-cols-1 sm:grid-cols-3 gap-2 items-center">
                      <span className="text-sm">{items.find(x => x.id === line.inventoryItemId)?.sku ?? line.inventoryItemId} · ordered {Number(line.quantity).toFixed(3)}</span>
                      <span className="text-xs text-slate-500">Line {line.id.slice(0, 8)}</span>
                      <input className="input" type="number" min="0" max={line.quantity} step="0.000001"
                        aria-label={"Dispatch quantity for line " + line.id}
                        value={deliveryQuantities[line.id] ?? 0}
                        onChange={e => setDeliveryQuantities({ ...deliveryQuantities, [line.id]: Number(e.target.value) })} />
                    </div>
                  ))}
                </div>
                <p className="text-xs text-slate-500">Use the signed-delivery evidence fields below the orders table for this dispatch. The same evidence is used by the all-remaining fulfilment action.</p>
                <button type="button" className="btn-primary" onClick={createPartialDeliveryNote}>Create partial delivery note</button>
                <div className="border-t pt-3 space-y-2">
                  <p className="text-sm font-medium">Existing delivery notes</p>
                  {deliveryNotes.map((note: any) => <div key={note.id} className="flex flex-wrap items-center justify-between gap-2 border rounded p-2">
                    <div className="text-sm"><span className="font-mono">{note.noteNumber}</span> · {note.status} · {new Date(note.dispatchDate).toLocaleDateString()} · {note.lines?.length ?? 0} lines</div>
                    <div className="flex gap-2">
                      {note.status === "Draft" && <button type="button" className="btn-primary text-xs" onClick={() => openTraceDispatch(note.id)}>Allocate & post</button>}
                      {note.status === "Draft" && <button type="button" className="btn-secondary text-xs" onClick={() => cancelDeliveryNote(note.id)}>Cancel draft</button>}
                    </div>
                    {traceDispatch?.noteId === note.id && <div className="basis-full mt-2 border-t pt-3 space-y-3">
                      <p className="text-xs text-slate-600">Select the exact stock lot or serial being dispatched. Quarantined and expired balances are excluded; the selection is revalidated during posting.</p>
                      {traceDispatch?.lines.filter((line: any) => line.required).map((line: any) => {
                        const allocations = traceSelections[line.deliveryNoteLineId] ?? [];
                        const allocated = allocations.reduce((sum, allocation) => sum + Number(allocation.quantity), 0);
                        return <div key={line.deliveryNoteLineId} className="border rounded p-2 space-y-2">
                          <div className="text-xs"><strong>{line.sku}</strong> — {line.itemName}; dispatch {Number(line.quantity).toFixed(6)} · allocated {allocated.toFixed(6)}</div>
                          {allocations.map((allocation, index) => <div key={`${line.deliveryNoteLineId}-${index}`} className="grid grid-cols-1 md:grid-cols-[1fr_120px_auto] gap-2 items-center">
                            <select className="input text-xs" value={allocation.traceBalanceId} onChange={e => setTraceSelections(current => ({
                              ...current, [line.deliveryNoteLineId]: (current[line.deliveryNoteLineId] ?? []).map((entry, i) => i === index ? { ...entry, traceBalanceId: e.target.value } : entry)
                            }))}>
                              <option value="">Select lot / serial</option>
                              {line.balances.filter((balance: any) => Number(balance.quantityOnHand) >= Number(allocation.quantity) || balance.id === allocation.traceBalanceId)
                                .map((balance: any) => <option key={balance.id} value={balance.id}>
                                  {balance.lotNumber || "No lot"}{balance.serialNumber ? ` · ${balance.serialNumber}` : ""}{balance.expiryDate ? ` · expires ${new Date(balance.expiryDate).toLocaleDateString()}` : ""} · available {Number(balance.quantityOnHand).toFixed(6)}
                                </option>)}
                            </select>
                            <input className="input text-xs" type="number" min="0.000001" step="0.000001" value={allocation.quantity}
                              onChange={e => setTraceSelections(current => ({
                                ...current, [line.deliveryNoteLineId]: (current[line.deliveryNoteLineId] ?? []).map((entry, i) => i === index ? { ...entry, quantity: Number(e.target.value) } : entry)
                              }))} />
                            <button type="button" className="btn-secondary text-xs" onClick={() => setTraceSelections(current => ({
                              ...current, [line.deliveryNoteLineId]: (current[line.deliveryNoteLineId] ?? []).filter((_, i) => i !== index)
                            }))}>Remove</button>
                          </div>)}
                          <button type="button" className="btn-secondary text-xs" onClick={() => setTraceSelections(current => ({
                            ...current, [line.deliveryNoteLineId]: [...(current[line.deliveryNoteLineId] ?? []), { traceBalanceId: "", quantity: 0 }]
                          }))}>Add lot / serial allocation</button>
                          {Math.abs(allocated - Number(line.quantity)) > 0.000001 && <p className="text-xs text-amber-700">Allocate exactly {Number(line.quantity).toFixed(6)} across the selected balances.</p>}
                          {line.balances.length === 0 && <p className="text-xs text-red-600">No eligible trace balances are available for this line.</p>}
                        </div>;
                      })}
                      <div className="flex gap-2">
                        <button type="button" className="btn-primary text-xs" onClick={() => postDeliveryNote(note.id)}>Confirm and post dispatch</button>
                        <button type="button" className="btn-secondary text-xs" onClick={() => setTraceDispatch(null)}>Close</button>
                      </div>
                    </div>}
                  </div>)}
                  {!deliveryNotes.length && <p className="text-xs text-slate-500">No delivery notes have been created for this order.</p>}
                  {deliveryNotes.some((note: any) => note.status === "Draft") && <input className="input max-w-md" value={deliveryCancelReason} onChange={e=>setDeliveryCancelReason(e.target.value)} placeholder="Reason for cancelling a draft delivery note" aria-label="Delivery note cancellation reason" />}
                </div>
              </section>;
            })()}
            <div className="mt-5 border-t pt-4 max-w-md">
              <label className="label">Cancellation reason (required for Draft / Confirmed orders)</label>
              <input className="input" value={cancellationReason} onChange={e => setCancellationReason(e.target.value)} placeholder="Record why the customer order is being cancelled" />
            </div>
            <div className="mt-5 border-t pt-4 max-w-md space-y-3">
              <label className="label">Fulfilment warehouse</label>
              <select className="input" value={fulfillmentWarehouseId} onChange={e=>setFulfillmentWarehouseId(e.target.value)}>
                <option value="">Unassigned / general stock</option>{warehouses.map(w=><option key={w.id} value={w.id}>{w.code} — {w.name}</option>)}
              </select>
              <p className="text-xs text-slate-500">The selected warehouse is used for sales issues; unassigned stock is used when no warehouse is selected.</p>
              <p className="text-sm font-medium">Signed delivery evidence (required)</p>
              <input className="input" value={deliveryEvidence.recipientName} onChange={e=>setDeliveryEvidence({...deliveryEvidence,recipientName:e.target.value})} placeholder="Receiving person" aria-label="Delivery recipient" />
              <input className="input" value={deliveryEvidence.signedBy} onChange={e=>setDeliveryEvidence({...deliveryEvidence,signedBy:e.target.value})} placeholder="Person who signed" aria-label="Delivery signatory" />
              <input className="input" type="datetime-local" value={deliveryEvidence.signedAt} onChange={e=>setDeliveryEvidence({...deliveryEvidence,signedAt:e.target.value})} aria-label="Delivery signed at" />
              <input className="input" value={deliveryEvidence.evidenceReference} onChange={e=>setDeliveryEvidence({...deliveryEvidence,evidenceReference:e.target.value})} placeholder="Evidence record URI / reference" aria-label="Signed delivery evidence reference" />
              <p className="text-xs text-slate-500">The reference must identify durable proof stored in your approved records system. Do not enter a fabricated reference.</p>
            </div>
            <div className="grid grid-cols-1 md:grid-cols-2 gap-3 mt-5 border-t pt-4">
              <div><label className="label">Sales income account</label><select className="input" value={invoiceAccounts.incomeAccountId} onChange={e => setInvoiceAccounts({...invoiceAccounts,incomeAccountId:e.target.value})}><option value="">Select Income account</option>{accounts.filter(a=>a.type==="Income").map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div>
              <div><label className="label">VAT output control account</label><select className="input" value={invoiceAccounts.vatControlAccountId} onChange={e => setInvoiceAccounts({...invoiceAccounts,vatControlAccountId:e.target.value})}><option value="">Select Liability account</option>{accounts.filter(a=>a.type==="Liability").map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div>
            </div>
            <p className="text-xs text-slate-500 mt-2">Confirm a draft order before converting it to an AR invoice. Account mappings are selected at invoicing.</p>
          </div>
          <form onSubmit={createSalesOrder} className="card space-y-3 h-fit">
            <h2 className="font-semibold">Create sales order</h2>
            <div><label className="label">Customer</label><select className="input" required value={orderForm.customerId} onChange={e=>setOrderForm({...orderForm,customerId:e.target.value})}><option value="">Select customer</option>{customers.filter(x=>x.isActive).map(x=><option key={x.id} value={x.id}>{x.code} — {x.name}</option>)}</select></div>
            <div><label className="label">Order date</label><input className="input" type="date" required value={orderForm.orderDate} onChange={e=>setOrderForm({...orderForm,orderDate:e.target.value})}/></div>
            <div><label className="label">Inventory item</label><select className="input" required value={orderForm.inventoryItemId} onChange={e=>{const item=items.find(x=>x.id===e.target.value);setOrderForm({...orderForm,inventoryItemId:e.target.value,unitPrice:Number(item?.standardSalesPrice||0)})}}><option value="">Select item</option>{items.map(x=><option key={x.id} value={x.id}>{x.sku} — {x.name}</option>)}</select></div>
            <div className="grid grid-cols-2 gap-2"><div><label className="label">Quantity</label><input className="input" type="number" min="0.000001" step="0.000001" required value={orderForm.quantity} onChange={e=>setOrderForm({...orderForm,quantity:Number(e.target.value)})}/></div><div><label className="label">Unit price</label><input className="input" type="number" min="0" step="0.01" required value={orderForm.unitPrice} onChange={e=>setOrderForm({...orderForm,unitPrice:Number(e.target.value)})}/></div></div>
            <p className="text-sm text-slate-600">Line total: {(orderForm.quantity*orderForm.unitPrice).toFixed(2)}</p>
            <button className="btn-primary w-full" disabled={!customers.length||!items.length}>Create draft order</button>
            {!customers.length&&<p className="text-xs text-amber-700">Create an active customer before raising a sales order.</p>}
            {!items.length&&<p className="text-xs text-amber-700">Create an active inventory item before raising a sales order.</p>}
          </form>
        </div>
      )}

      {tab === "returns" && (
        <div className="grid grid-cols-1 xl:grid-cols-2 gap-6">
          <section className="card space-y-4">
            <h2 className="font-semibold">Customer return intake</h2>
            <p className="text-xs text-slate-500">Returns are created only from posted delivery notes. Each quantity is tied to the exact original inventory issue and traceability balance.</p>
            <div>
              <label className="label">Sales order</label>
              <select className="input" value={selectedReturnOrderId} onChange={e => openReturnDeliveryNotes(e.target.value)}>
                <option value="">Select a sales order</option>
                {orders.filter((order: any) => order.status !== "Cancelled").map((order: any) =>
                  <option key={order.id} value={order.id}>{order.orderNo} — {customers.find(x => x.id === order.customerId)?.name ?? order.customerId}</option>)}
              </select>
            </div>
            <div>
              <label className="label">Posted delivery note</label>
              <select className="input" value={returnCandidates?.deliveryNoteId ?? ""} onChange={e => openReturnCandidates(e.target.value)}>
                <option value="">Select a posted delivery note</option>
                {returnDeliveryNotes.map((note: any) =>
                  <option key={note.id} value={note.id}>{note.noteNumber} — {new Date(note.dispatchDate).toLocaleDateString()}</option>)}
              </select>
            </div>
            {returnCandidates && (
              <div className="space-y-3">
                {returnCandidates.lines.map((line: any) => (
                  <div key={line.deliveryNoteLineId} className="border rounded-lg p-3 space-y-2">
                    <div className="flex flex-wrap justify-between gap-2">
                      <div className="font-medium">{line.sku} — {line.itemName}</div>
                      <div className="text-xs text-slate-500">Dispatched {Number(line.quantityDispatched).toFixed(3)} · returned {Number(line.quantityPreviouslyReturned).toFixed(3)} · remaining {Number(line.quantityRemaining).toFixed(3)}</div>
                    </div>
                    {line.invoiceExists && !line.invoiceLineSourceAvailable && <p className="text-xs text-red-600">Original invoice line source is missing; reconcile before recording this return.</p>}
                    {line.invoiceLineSourceAvailable && !line.financialCreditAvailable && <p className="text-xs text-amber-700">The invoice line is linked, but the invoice has no open receivable balance. Physical return can proceed; a customer refund / credit-balance workflow is not yet supported here.</p>}
                    {!line.invoiceExists && <p className="text-xs text-amber-700">This order is not invoiced. Physical return intake is available; AR credit requires an invoice.</p>}
                    {line.sourceMovements.map((movement: any) => (
                      <div key={movement.id} className="grid grid-cols-1 md:grid-cols-[1fr_130px] gap-2 items-center border-t pt-2">
                        <div className="text-xs text-slate-600">
                          <div>Issue {movement.id.slice(0, 8)} · issued {Number(movement.quantityIssued).toFixed(3)} · previously returned {Number(movement.quantityPreviouslyReturned).toFixed(3)} · remaining {Number(movement.quantityRemaining).toFixed(3)} · unit cost {Number(movement.unitCost).toFixed(6)}</div>
                          <div>{movement.lotNumber ? `Lot ${movement.lotNumber}` : ""}{movement.serialNumber ? ` · Serial ${movement.serialNumber}` : ""}{movement.expiryDate ? ` · Expiry ${new Date(movement.expiryDate).toLocaleDateString()}` : ""}{movement.isQuarantined ? " · quarantined" : ""}</div>
                          {movement.traceabilityEvidenceMissing && <span className="text-red-600">Original traceability evidence is missing.</span>}
                          {!movement.ledgerEvidenceAvailable && <span className="text-amber-700">Original issue journal evidence is missing; inventory posting will remain blocked until reconciled.</span>}
                        </div>
                        <input className="input" type="number" min="0" max={movement.quantityRemaining} step="0.000001"
                          aria-label={`Return quantity for source movement ${movement.id}`}
                          value={returnQuantities[movement.id] ?? 0}
                          onChange={e => setReturnQuantities(current => ({ ...current, [movement.id]: Number(e.target.value) }))} />
                      </div>
                    ))}
                    {!line.sourceMovements.length && <p className="text-xs text-red-600">No original sale issue movement is linked to this delivery line.</p>}
                  </div>
                ))}
                <div>
                  <label className="label">Return reason</label>
                  <textarea className="input" rows={2} maxLength={1000} value={returnReason} onChange={e => setReturnReason(e.target.value)} placeholder="Describe why the customer returned these goods." />
                </div>
                <button type="button" className="btn-primary w-full" onClick={createCustomerReturn}
                  disabled={!returnReason.trim() || !returnCandidates.lines.some((line: any) => line.sourceMovements.some((movement: any) => Number(returnQuantities[movement.id] ?? 0) > 0))}>
                  Create draft customer return
                </button>
              </div>
            )}
          </section>

          <section className="card space-y-4">
            <h2 className="font-semibold">Return workflow</h2>
            {!returns.length && <p className="text-sm text-slate-500">No customer returns have been recorded.</p>}
            {returns.map((record: any) => (
              <div key={record.id} className="border rounded-lg p-3 space-y-3">
                <div className="flex flex-wrap items-start justify-between gap-2">
                  <div>
                    <div className="font-medium">{record.returnNumber}</div>
                    <div className="text-xs text-slate-500">{new Date(record.returnDate).toLocaleDateString()} · {record.status} · {record.lines?.length ?? 0} lines</div>
                    <div className="text-xs text-slate-600">{record.reason}</div>
                  </div>
                  <div className="flex flex-wrap gap-2">
                    {record.status === "Draft" && <button type="button" className="btn-secondary text-xs" onClick={() => receiveCustomerReturn(record.id)}>Receive goods</button>}
                    {record.status === "Draft" && <button type="button" className="btn-secondary text-xs" disabled={!returnCancelReason.trim()} onClick={() => cancelCustomerReturn(record.id)}>Cancel draft</button>}
                    {record.status === "Received" && <button type="button" className="btn-primary text-xs" onClick={() => openReturnInspection(record)}>Inspect</button>}
                    {(record.status === "Inspected" || record.status === "Posted") &&
                      record.lines?.some((line: any) => line.arInvoiceLineId && Number(line.quantityAccepted) > 0) &&
                      (() => {
                        const recordOrder = orders.find((order: any) => order.id === record.salesOrderId);
                        const recordInvoice = invoices.find((invoice: any) => invoice.id === recordOrder?.arInvoiceId);
                        return recordInvoice && ["Posted", "Partial"].includes(recordInvoice.status) && Number(recordInvoice.outstanding) > 0;
                      })() &&
                      <button type="button" className="btn-secondary text-xs" onClick={() => openReturnCreditNote(record)}>Prepare AR credit</button>}
                    {record.status === "Inspected" && <button type="button" className="btn-primary text-xs" onClick={() => postCustomerReturnInventory(record.id)}>Post accepted stock</button>}
                  </div>
                </div>
                {record.status === "Draft" && <input className="input text-xs" maxLength={1000} value={returnCancelReason} onChange={e => setReturnCancelReason(e.target.value)} placeholder="Reason for cancelling a draft return" aria-label="Customer return cancellation reason" />}
                <div className="text-xs text-slate-600">
                  {(record.lines ?? []).map((line: any) => (
                    <div key={line.id} className="flex flex-wrap justify-between gap-2 border-t py-1">
                      <span>Returned {Number(line.quantityReturned).toFixed(3)} · accepted {Number(line.quantityAccepted).toFixed(3)} · rejected {Number(line.quantityRejected).toFixed(3)}</span>
                      <span>{line.inspectionStatus} · {line.disposition}</span>
                    </div>
                  ))}
                </div>
                {creditReturnId === record.id && (record.status === "Inspected" || record.status === "Posted") && (
                  <div className="border-t pt-3 space-y-3">
                    <h3 className="text-sm font-semibold">Source-linked AR credit note</h3>
                    <div className="grid grid-cols-1 md:grid-cols-2 gap-2">
                      <div><label className="label">AR control account</label><select className="input" value={creditArControlAccountId} onChange={e => setCreditArControlAccountId(e.target.value)}>
                        <option value="">Select AR control account</option>{accounts.filter((a: any) => a.type === "Asset").map((a: any) => <option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}
                      </select></div>
                      <div><label className="label">VAT output account</label><select className="input" value={creditVatOutputAccountId} onChange={e => setCreditVatOutputAccountId(e.target.value)}>
                        <option value="">Use no VAT account / invoice mapping</option>{accounts.filter((a: any) => a.type === "Liability").map((a: any) => <option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}
                      </select></div>
                    </div>
                    <div><label className="label">Credit note reason</label><input className="input" maxLength={1000} value={creditReason} onChange={e => setCreditReason(e.target.value)} /></div>
                    {(record.lines ?? []).filter((line: any) => line.arInvoiceLineId && Number(line.quantityAccepted) > 0).map((line: any) => (
                      <div key={line.id} className="grid grid-cols-1 md:grid-cols-[1fr_140px] gap-2 items-center">
                        <span className="text-xs">Accepted {Number(line.quantityAccepted).toFixed(3)} · invoice line {line.arInvoiceLineId.slice(0, 8)}</span>
                        <input className="input" type="number" min="0" max={line.quantityAccepted} step="0.000001"
                          aria-label={`Credit quantity for return line ${line.id}`}
                          value={creditQuantities[line.id] ?? 0}
                          onChange={e => setCreditQuantities(current => ({ ...current, [line.id]: Number(e.target.value) }))} />
                      </div>
                    ))}
                    {record.lines?.some((line: any) => Number(line.quantityAccepted) > 0 && !line.arInvoiceLineId) &&
                      <p className="text-xs text-amber-700">Some accepted quantities have no original invoice-line link and cannot be credited until reconciled.</p>}
                    <div className="flex gap-2">
                      <button type="button" className="btn-primary text-xs" onClick={() => createReturnCreditNote(record)}>Create draft credit note</button>
                      <button type="button" className="btn-secondary text-xs" onClick={() => setCreditReturnId("")}>Close</button>
                    </div>
                  </div>
                )}
                {inspectionReturnId === record.id && record.status === "Received" && (
                  <div className="border-t pt-3 space-y-3">
                    <h3 className="text-sm font-semibold">Inspection decisions</h3>
                    {(record.lines ?? []).map((line: any) => {
                      const item = items.find(x => x.id === line.inventoryItemId);
                      const traceable = item?.requiresLotTracking || item?.requiresSerialTracking || item?.requiresExpiryTracking;
                      const decision = inspectionDrafts[line.id] ?? { quantityAccepted: 0, quantityRejected: 0, disposition: traceable ? "Quarantine" : "Restock", notes: "" };
                      return <div key={line.id} className="border rounded p-2 space-y-2">
                        <div className="text-xs font-medium">Returned {Number(line.quantityReturned).toFixed(3)} · unit cost {Number(line.unitCost).toFixed(6)}</div>
                        <div className="grid grid-cols-2 gap-2">
                          <div><label className="label">Accepted</label><input className="input" type="number" min="0" max={line.quantityReturned} step="0.000001" value={decision.quantityAccepted} onChange={e => setInspectionDrafts(current => ({ ...current, [line.id]: { ...decision, quantityAccepted: Number(e.target.value) } }))} /></div>
                          <div><label className="label">Rejected</label><input className="input" type="number" min="0" max={line.quantityReturned} step="0.000001" value={decision.quantityRejected} onChange={e => setInspectionDrafts(current => ({ ...current, [line.id]: { ...decision, quantityRejected: Number(e.target.value) } }))} /></div>
                        </div>
                        <div><label className="label">Disposition</label><select className="input" value={decision.disposition} onChange={e => setInspectionDrafts(current => ({ ...current, [line.id]: { ...decision, disposition: e.target.value } }))}>
                          <option value="Restock">Restock</option>
                          <option value="Quarantine" disabled={!traceable}>Quarantine</option>
                          <option value="Rework" disabled={!traceable}>Rework</option>
                          <option value="Scrap">Scrap</option>
                          <option value="ReturnToCustomer">Return to customer</option>
                        </select></div>
                        <input className="input" maxLength={1000} value={decision.notes} onChange={e => setInspectionDrafts(current => ({ ...current, [line.id]: { ...decision, notes: e.target.value } }))} placeholder="Inspection notes / defect evidence" />
                        <p className="text-xs text-slate-500">Accepted plus rejected must equal the returned quantity. Quarantine and rework require lot / serial traceability.</p>
                      </div>;
                    })}
                    <div className="flex gap-2">
                      <button type="button" className="btn-primary" onClick={() => inspectCustomerReturn(record)}>Save inspection</button>
                      <button type="button" className="btn-secondary" onClick={() => setInspectionReturnId("")}>Close</button>
                    </div>
                  </div>
                )}
                {record.status === "Posted" && <p className="text-xs text-slate-500">Physical stock disposition is posted. Create the source-linked AR credit note in Accounts Receivable after confirming the accepted quantities.</p>}
              </div>
            ))}
          </section>
        </div>
      )}
    </AppShell>
  );
}
