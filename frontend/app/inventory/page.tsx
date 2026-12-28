"use client";

import { useEffect, useState } from "react";
import AppShell from "@/components/AppShell";
import RelatedWorkflowLink from "@/components/RelatedWorkflowLink";
import InventoryCountsWorkspace from "./InventoryCountsWorkspace";
import { api, extractErrorMessage } from "@/lib/api";

type Item = { id: string; sku: string; name: string; unitOfMeasure: string; quantityOnHand: number; averageCost: number; valuationMethod: string; reorderLevel: number; reorderQuantity: number; isActive: boolean; isManufactured: boolean; requiresLotTracking?: boolean; requiresSerialTracking?: boolean; requiresExpiryTracking?: boolean };
type Warehouse = { id: string; code: string; name: string; location?: string | null; isActive: boolean };
type Reservation = { id: string; sku: string; name: string; unitOfMeasure: string; quantityOnHand: number; quarantinedQuantity: number; expiredOrMissingExpiryQuantity: number; reservedQuantity: number; availableQuantity: number; traceabilityReconciled: boolean };
type Account = { id: string; code: string; name: string; type: string; isActive: boolean };
type Movement = { id: string; movementDate: string; movementType: string; quantity: number; unitCost: number; reference?: string | null; journalEntryId?: string | null };
type WarehouseBalance = { id: string; code: string; name: string; quantityOnHand: number; inventoryValue: number; averageUnitCost: number };
type AccountingSettings = { grniAccountId: string; wipAccountId: string; adjustmentGainAccountId: string; adjustmentLossAccountId: string; purchasePriceVarianceAccountId: string };
type ExpiryAlert = { lotBalanceId: string; inventoryItemId: string; sku: string; itemName: string; warehouseId?: string | null; warehouseCode?: string | null; lotNumber: string; serialNumber?: string | null; expiryDate?: string | null; quantityOnHand: number; unitCost: number; daysToExpiry?: number | null; status: "Expired" | "DueSoon" | "MissingExpiry" | "Current"; isQuarantined: boolean; quarantineReason?: string | null };
type QuarantinedBalance = { id: string; sku: string; itemName: string; warehouseCode?: string | null; lotNumber: string; serialNumber?: string | null; expiryDate?: string | null; quantityOnHand: number; unitCost: number; quarantineReason: string; quarantinedAt?: string | null; quarantinedBy?: string | null };
type QuarantineCandidate = { id: string; sku: string; itemName: string; warehouseCode?: string | null; lotNumber: string; serialNumber?: string | null; expiryDate?: string | null; quantityOnHand: number; unitCost: number; isQuarantined: boolean; quarantineReason?: string | null };
type QuarantineEvent = { id: string; action: string; reason: string; notes?: string | null; actorId: string; occurredAt: string };
type InventoryReconciliation = { asOfDate: string; rows: Array<{ id: string; sku: string; name: string; quantityOnHand: number; movementLedgerQuantity: number; traceabilityQuantity: number; fifoLayerQuantity?: number | null; quarantinedQuantity: number; expiredOrMissingExpiryQuantity: number; reservedQuantity: number; availableToPromise: number; quantityReconciled: boolean; traceabilityReconciled: boolean; fifoLayersReconciled: boolean; noNegativeLocations: boolean; reservationsCovered: boolean; integrityPassed: boolean; warehouseBalances: Array<{code:string;quantity:number;quarantinedQuantity:number;eligibleQuantity:number;traceabilityReconciled:boolean;fifoLayerDifference?:number|null}> }>; totalItems: number; failedItems: number; totalQuarantinedQuantity: number; totalExpiredOrMissingExpiryQuantity: number; totalAvailableToPromise: number; integrityPassed: boolean };
const today = () => new Date().toISOString().slice(0, 10);
const fmt = (n: number) => Number(n ?? 0).toLocaleString(undefined, { maximumFractionDigits: 3 });

export default function InventoryPage() {
  const [items, setItems] = useState<Item[]>([]);
  const [warehouses, setWarehouses] = useState<Warehouse[]>([]);
  const [accounts, setAccounts] = useState<Account[]>([]);
  const [accounting, setAccounting] = useState<AccountingSettings>({grniAccountId:"",wipAccountId:"",adjustmentGainAccountId:"",adjustmentLossAccountId:"",purchasePriceVarianceAccountId:""});
  const [lowStock, setLowStock] = useState<Item[]>([]);
  const [reservations, setReservations] = useState<Reservation[]>([]);
  const [expiryAlerts, setExpiryAlerts] = useState<ExpiryAlert[]>([]);
  const [quarantinedBalances, setQuarantinedBalances] = useState<QuarantinedBalance[]>([]);
  const [quarantineCandidates, setQuarantineCandidates] = useState<QuarantineCandidate[]>([]);
  const [reconciliation, setReconciliation] = useState<InventoryReconciliation | null>(null);
  const [releaseReason, setReleaseReason] = useState("Inspection passed; stock conforms to specification.");
  const [releaseNotes, setReleaseNotes] = useState("");
  const [quarantineReason, setQuarantineReason] = useState("");
  const [quarantineHistory, setQuarantineHistory] = useState<QuarantineEvent[]>([]);
  const [historyBalanceId, setHistoryBalanceId] = useState<string | null>(null);
  const [selected, setSelected] = useState("");
  const [movements, setMovements] = useState<Movement[]>([]);
  const [warehouseBalances, setWarehouseBalances] = useState<WarehouseBalance[]>([]);
  const [transferForm, setTransferForm] = useState({ itemId: "", sourceWarehouseId: "", destinationWarehouseId: "", quantity: 1, transferDate: today() });
  const [openingForm, setOpeningForm] = useState({ itemId: "", warehouseId: "", quantity: 1, openingDate: today(), evidenceReference: "", fifoUnitCost: "" });
  const [tab, setTab] = useState<"items" | "movements" | "transfers" | "warehouses" | "reorder" | "accounting" | "counts" | "expiry" | "quarantine" | "reconciliation">("items");
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [itemForm, setItemForm] = useState({ sku: "", name: "", description: "", unitOfMeasure: "EA", reorderLevel: 0, reorderQuantity: 0, valuationMethod: "AVCO", assetAccountId: "", cogsAccountId: "", isManufactured: false, requiresLotTracking: false, requiresSerialTracking: false, requiresExpiryTracking: false });
  const [warehouseForm, setWarehouseForm] = useState({ code: "", name: "", location: "" });
  const [moveForm, setMoveForm] = useState({ itemId: "", warehouseId: "", quantity: 1, unitCost: 0, date: today(), reference: "" });

  async function load() {
    setError(null);
    try {
      const [i, w, l, r, expiry, quarantine, candidates, reconciliation] = await Promise.all([api.get("/inventory/items"), api.get("/inventory/warehouses"), api.get("/inventory/items/low-stock"), api.get("/inventory/items/reservations"), api.get("/inventory/items/expiry-alerts?daysAhead=90"), api.get("/inventory/items/quarantine"), api.get("/inventory/items/quarantine-candidates"), api.get("/inventory/reconciliation")]);
      setItems(i.data); setWarehouses(w.data); setLowStock(l.data); setReservations(r.data); setExpiryAlerts(expiry.data.alerts || []); setQuarantinedBalances(quarantine.data || []); setQuarantineCandidates(candidates.data || []); setReconciliation(reconciliation.data);
      try {
        const a = await api.get("/gl/accounts");
        setAccounts(a.data.filter((x: Account) => x.isActive));
      } catch {
        setAccounts([]);
      }
      try {
        const s = await api.get("/inventory/accounting-settings");
        setAccounting({grniAccountId:s.data.grniAccountId||"",wipAccountId:s.data.wipAccountId||"",adjustmentGainAccountId:s.data.adjustmentGainAccountId||"",adjustmentLossAccountId:s.data.adjustmentLossAccountId||"",purchasePriceVarianceAccountId:s.data.purchasePriceVarianceAccountId||""});
      } catch {
        setAccounting({grniAccountId:"",wipAccountId:"",adjustmentGainAccountId:"",adjustmentLossAccountId:"",purchasePriceVarianceAccountId:""});
      }
      setSelected(v => v || i.data[0]?.id || "");
      setMoveForm(v => ({ ...v, itemId: v.itemId || i.data[0]?.id || "" }));
      setTransferForm(v => ({ ...v, itemId: v.itemId || i.data[0]?.id || "", sourceWarehouseId: v.sourceWarehouseId || w.data[0]?.id || "", destinationWarehouseId: v.destinationWarehouseId || w.data.find((x: Warehouse) => x.id !== w.data[0]?.id)?.id || "" }));
      setOpeningForm(v => ({ ...v, itemId: v.itemId || i.data[0]?.id || "", warehouseId: v.warehouseId || w.data[0]?.id || "" }));
    } catch (e) { setError(extractErrorMessage(e)); }
  }
  async function quarantineLot(balanceId: string, reason: string) {
    if (reason.trim().length < 5) { setError("Enter a specific quarantine reason of at least five characters."); return; }
    setBusy(true); setError(null); setMessage(null);
    try {
      await api.post("/inventory/items/quarantine/" + balanceId, { reason });
      setMessage("Stock placed in quarantine. Normal issues and warehouse transfers are blocked.");
      await load();
    } catch (e) { setError(extractErrorMessage(e)); }
    finally { setBusy(false); }
  }
  async function loadQuarantineHistory(balanceId: string) {
    try {
      const response = await api.get("/inventory/items/quarantine/" + balanceId + "/history");
      setQuarantineHistory(response.data || []);
      setHistoryBalanceId(balanceId);
    } catch (e) { setError(extractErrorMessage(e)); }
  }
  async function releaseLot(balanceId: string) {
    if (!releaseNotes.trim()) { setError("Document the inspection evidence or disposition before releasing quarantined stock."); return; }
    setBusy(true); setError(null); setMessage(null);
    try {
      await api.post("/inventory/items/quarantine/" + balanceId + "/release", { reason: releaseReason, notes: releaseNotes });
      setMessage("Quarantine released by the independent reviewer.");
      setReleaseNotes("");
      await load();
    } catch (e) { setError(extractErrorMessage(e)); }
    finally { setBusy(false); }
  }
  async function loadMovements(id: string) {
    if (!id) { setMovements([]); return; }
    try { setMovements((await api.get("/inventory/items/" + id + "/movements")).data); }
    catch (e) { setError(extractErrorMessage(e)); }
  }
  useEffect(() => { void load(); }, []);
  useEffect(() => { void loadMovements(selected); }, [selected]);
  useEffect(() => {
    if (!transferForm.itemId) { setWarehouseBalances([]); return; }
    api.get("/inventory/items/" + transferForm.itemId + "/warehouse-balances")
      .then(response => setWarehouseBalances(response.data.warehouseBalances || []))
      .catch(e => setError(extractErrorMessage(e)));
  }, [transferForm.itemId, items]);

  async function submit(action: () => Promise<unknown>, success: string) {
    setBusy(true); setError(null); setMessage(null);
    try { await action(); await load(); setMessage(success); }
    catch (e) { setError(extractErrorMessage(e)); }
    finally { setBusy(false); }
  }
  async function createItem(e: React.FormEvent) {
    e.preventDefault();
    await submit(async () => {
      await api.post("/inventory/items", itemForm);
      setItemForm({ sku: "", name: "", description: "", unitOfMeasure: "EA", reorderLevel: 0, reorderQuantity: 0, valuationMethod: "AVCO", assetAccountId: "", cogsAccountId: "", isManufactured: false, requiresLotTracking: false, requiresSerialTracking: false, requiresExpiryTracking: false });
    }, "Inventory item created.");
  }
  async function createWarehouse(e: React.FormEvent) {
    e.preventDefault();
    await submit(async () => { await api.post("/inventory/warehouses", warehouseForm); setWarehouseForm({ code: "", name: "", location: "" }); }, "Warehouse created.");
  }
  async function saveAccounting(e: React.FormEvent) {
    e.preventDefault();
    await submit(async () => { await api.put("/inventory/accounting-settings", accounting); }, "Inventory accounting mappings saved.");
  }
  async function postMovement(kind: "receive" | "issue", e: React.FormEvent) {
    e.preventDefault();
    await submit(async () => {
      const body = { itemId: moveForm.itemId, warehouseId: moveForm.warehouseId || null, quantity: Number(moveForm.quantity), date: moveForm.date, reference: moveForm.reference || null, ...(kind === "receive" ? { unitCost: Number(moveForm.unitCost) } : {}) };
      await api.post("/inventory/movements/" + kind, body);
      setSelected(moveForm.itemId);
      await loadMovements(moveForm.itemId);
    }, kind === "receive" ? "Receipt posted to inventory and the general ledger." : "Issue posted using the configured valuation method.");
  }
  async function transferStock(e: React.FormEvent) {
    e.preventDefault();
    await submit(async () => {
      await api.post("/inventory/movements/transfer", {
        itemId: transferForm.itemId,
        sourceWarehouseId: transferForm.sourceWarehouseId,
        destinationWarehouseId: transferForm.destinationWarehouseId,
        quantity: Number(transferForm.quantity),
        transferDate: transferForm.transferDate
      });
      setSelected(transferForm.itemId);
      setTransferForm(v => ({ ...v, quantity: 1 }));
    }, "Warehouse transfer posted. Company-wide quantity and GL value are unchanged.");
  }

  async function allocateOpeningStock(e: React.FormEvent) {
    e.preventDefault();
    const item = items.find(x => x.id === openingForm.itemId);
    await submit(async () => {
      await api.post("/inventory/movements/allocate-opening", {
        itemId: openingForm.itemId,
        warehouseId: openingForm.warehouseId,
        quantity: Number(openingForm.quantity),
        openingDate: openingForm.openingDate,
        evidenceReference: openingForm.evidenceReference.trim(),
        fifoUnitCost: item?.valuationMethod === "FIFO" && openingForm.fifoUnitCost !== ""
          ? Number(openingForm.fifoUnitCost) : null
      });
      setSelected(openingForm.itemId);
      setOpeningForm(v => ({ ...v, quantity: 1, evidenceReference: "", fifoUnitCost: "" }));
    }, "Opening stock allocated. Company-wide quantity and GL value are unchanged.");
  }
  const selectedItem = items.find(i => i.id === selected);
  const bookValue = items.reduce((sum, i) => sum + i.quantityOnHand * i.averageCost, 0);

  return <AppShell>
    <div className="flex flex-wrap justify-between gap-3 mb-5"><div><h1 className="text-2xl font-bold mb-1">Inventory</h1><p className="text-slate-500">Stock register, warehouses, perpetual FIFO/AVCO costing and ledger-linked movements.</p></div><div className="text-sm text-slate-600">{items.length} items · {warehouses.length} warehouses · {lowStock.length} reorder alerts</div></div>
    <RelatedWorkflowLink href="/automation" label="Inventory valuation & impairment" description="IAS 2 net realisable value assessments and inventory write-down approvals belong with inventory valuation." />
    {error && <div role="alert" className="bg-red-50 text-red-700 rounded p-3 my-4 text-sm">{error}</div>}
    {message && <div role="status" className="bg-emerald-50 text-emerald-800 rounded p-3 my-4 text-sm">{message}</div>}
    <div className="grid grid-cols-2 lg:grid-cols-4 gap-3 my-5">
      <div className="card"><div className="text-xs text-slate-500">Stock items</div><div className="text-2xl font-semibold">{items.length}</div></div>
      <div className="card"><div className="text-xs text-slate-500">Active warehouses</div><div className="text-2xl font-semibold">{warehouses.filter(w => w.isActive).length}</div></div>
      <div className="card"><div className="text-xs text-slate-500">Reorder alerts</div><div className="text-2xl font-semibold">{lowStock.length}</div></div>
      <div className="card"><div className="text-xs text-slate-500">Indicative book value</div><div className="text-2xl font-semibold">{fmt(bookValue)}</div></div>
    </div>
    <div className="flex flex-wrap gap-2 mb-5">{([["items","Items & balances"],["movements","Stock movements"],["transfers","Warehouse transfers"],["counts","Physical counts"],["expiry","Expiry alerts"],["quarantine","Quarantine"],["reconciliation","Reconciliation"],["warehouses","Warehouses"],["reorder","Reorder alerts"],["accounting","Accounting setup"]] as const).map(([k,l]) => <button key={k} className={tab === k ? "btn-primary" : "btn-secondary"} onClick={() => setTab(k)}>{l}</button>)}</div>

    {tab === "counts" && <InventoryCountsWorkspace onPosted={() => { void load(); }} />}

    {tab === "reconciliation" && <section className="card overflow-x-auto space-y-3">
      <div className="flex flex-wrap justify-between gap-3"><div><h2 className="font-semibold">Company-wide inventory reconciliation</h2><p className="text-xs text-slate-500">Movement ledger, item master, traceability balances, FIFO layers, reservations, expiry and quarantine across every warehouse and unassigned stock. As at {reconciliation?.asOfDate || "—"}.</p></div>
        <div className="text-sm text-right"><div>Items {reconciliation?.totalItems ?? 0} · exceptions {reconciliation?.failedItems ?? 0}</div><div>Quarantined {fmt(reconciliation?.totalQuarantinedQuantity || 0)} · expired / unclassified {fmt(reconciliation?.totalExpiredOrMissingExpiryQuantity || 0)}</div><div>Available to promise {fmt(reconciliation?.totalAvailableToPromise || 0)}</div></div></div>
      <table className="table-base"><thead><tr><th>SKU / Item</th><th>Item master</th><th>Movement ledger</th><th>Traceability</th><th>FIFO layers</th><th>Quarantined</th><th>Expired / missing</th><th>Reserved</th><th>Available</th><th>Integrity</th></tr></thead><tbody>
        {reconciliation?.rows.map(x=><tr key={x.id}><td><div className="font-mono text-xs">{x.sku}</div><div>{x.name}</div><details className="text-xs text-slate-500"><summary>Warehouse detail</summary>{x.warehouseBalances.map(w=><div key={w.code}>{w.code}: ledger {fmt(w.quantity)}, quarantined {fmt(w.quarantinedQuantity)}, eligible {fmt(w.eligibleQuantity)}{w.traceabilityReconciled?"":" · trace mismatch"}</div>)}</details></td>
          <td className="text-right">{fmt(x.quantityOnHand)}</td><td className="text-right">{fmt(x.movementLedgerQuantity)}</td><td className="text-right">{fmt(x.traceabilityQuantity)} {x.traceabilityReconciled?"":"!"}</td><td className="text-right">{x.fifoLayerQuantity==null?"—":fmt(x.fifoLayerQuantity)} {!x.fifoLayersReconciled&&"!"}</td><td className="text-right">{fmt(x.quarantinedQuantity)}</td><td className="text-right">{fmt(x.expiredOrMissingExpiryQuantity)}</td><td className="text-right">{fmt(x.reservedQuantity)}</td><td className="text-right">{fmt(x.availableToPromise)}</td><td>{x.integrityPassed?<span className="text-emerald-700">Passed</span>:<span className="font-semibold text-red-700">Exception</span>}</td></tr>)}
      </tbody></table>
      {!reconciliation?.rows.length&&<p className="text-sm text-slate-500">No inventory items are registered in this company.</p>}
      <button className="btn-secondary text-xs" disabled={busy} onClick={()=>void load()}>Refresh reconciliation</button>
    </section>}

    {tab === "expiry" && <section className="card overflow-x-auto">
      <h2 className="font-semibold mb-2">Expiry and traceability exceptions</h2>
       <div className="max-w-2xl"><label className="label">Quarantine reason (required)</label><input className="input" value={quarantineReason} onChange={e=>setQuarantineReason(e.target.value)} placeholder="e.g. Supplier contamination alert; batch held for QA review"/></div>
      <p className="text-sm text-slate-500 mb-3">Positive balances for expiry-controlled items that are expired, missing an expiry date or due to expire within the next 90 days. Expired stock remains traceable but is blocked from normal issues.</p>
      <table className="table-base"><thead><tr><th>Status</th><th>SKU / Item</th><th>Warehouse</th><th>Lot / Serial</th><th>Expiry date</th><th>Days</th><th>Quantity</th><th>Unit cost</th><th>Control</th></tr></thead><tbody>
        {expiryAlerts.map((x, index) => <tr key={x.inventoryItemId + ":" + x.lotNumber + ":" + (x.serialNumber || "") + ":" + index}>
          <td className={x.status === "Expired" || x.status === "MissingExpiry" ? "font-semibold text-red-700" : "text-amber-700"}>{x.status === "MissingExpiry" ? "Missing expiry" : x.status === "DueSoon" ? "Due soon" : x.status}</td>
          <td><div className="font-mono text-xs">{x.sku}</div><div>{x.itemName}</div></td><td>{x.warehouseCode || "Unassigned"}</td><td>{x.lotNumber}{x.serialNumber ? " / " + x.serialNumber : ""}</td><td>{x.expiryDate ? new Date(x.expiryDate).toLocaleDateString() : "Not recorded"}</td><td className="text-right">{x.daysToExpiry ?? "—"}</td><td className="text-right">{fmt(x.quantityOnHand)}</td><td className="text-right">{fmt(x.unitCost)}</td><td>{x.isQuarantined ? <span className="text-red-700">Quarantined</span> : <button className="btn-secondary text-xs" disabled={busy} onClick={() => void quarantineLot(x.lotBalanceId, quarantineReason)}>Quarantine</button>}</td>
        </tr>)}
      </tbody></table>
      {!expiryAlerts.length && <p className="text-sm text-slate-500 py-4">No expired, missing-expiry or near-expiry balances were found for the 90-day alert horizon.</p>}
    </section>}


    {tab === "quarantine" && <section className="card overflow-x-auto space-y-3">
      <h2 className="font-semibold">Lot and serial quarantine controls</h2>
      <p className="text-sm text-slate-500">All positive lot and serial balances are listed here, including items that do not require expiry tracking. Quarantined balances cannot be issued to sales, production or general adjustments, and cannot be transferred. Supplier returns and explicit expiry write-offs remain controlled dispositions. Release requires a different user from the person who quarantined the balance and documented evidence.</p>
      <div className="max-w-2xl"><label className="label">Quarantine reason (required)</label><input className="input" value={quarantineReason} onChange={e=>setQuarantineReason(e.target.value)} placeholder="e.g. Supplier quality alert; batch held for QA review"/></div>
      <div className="overflow-x-auto"><table className="table-base"><thead><tr><th>Item</th><th>Warehouse</th><th>Lot / Serial</th><th>Expiry</th><th>Quantity</th><th>Status</th><th>Action</th></tr></thead><tbody>
        {quarantineCandidates.map(x=><tr key={x.id}><td><div className="font-mono text-xs">{x.sku}</div><div>{x.itemName}</div></td><td>{x.warehouseCode || "Unassigned"}</td><td>{x.lotNumber}{x.serialNumber ? " / " + x.serialNumber : ""}</td><td>{x.expiryDate ? new Date(x.expiryDate).toLocaleDateString() : "Not tracked"}</td><td className="text-right">{fmt(x.quantityOnHand)}</td><td>{x.isQuarantined ? <span className="text-red-700">Quarantined</span> : "Available"}</td><td>{x.isQuarantined ? "—" : <button className="btn-secondary text-xs" disabled={busy || quarantineReason.trim().length<5} onClick={()=>void quarantineLot(x.id,quarantineReason)}>Quarantine</button>}</td></tr>)}
      </tbody></table></div>
      {!quarantineCandidates.length && <p className="text-sm text-slate-500 py-3">No positive lot or serial balances are available for quarantine review.</p>}
      <div className="border-t pt-3"><h3 className="font-medium mb-2">Current quarantine holds and independent release</h3>
      {quarantinedBalances.map(x => <div key={x.id} className="border rounded p-3 grid grid-cols-1 lg:grid-cols-5 gap-3 items-end">
        <div><div className="font-mono text-xs">{x.sku}</div><div className="font-medium">{x.itemName}</div><div className="text-xs text-slate-500">{x.warehouseCode || "Unassigned"} · {x.lotNumber}{x.serialNumber ? " / " + x.serialNumber : ""}</div></div>
        <div className="text-sm"><div>Quantity: {fmt(x.quantityOnHand)}</div><div>Expiry: {x.expiryDate ? new Date(x.expiryDate).toLocaleDateString() : "Not recorded"}</div></div>
        <div className="text-sm"><div className="font-medium">Hold reason</div><div>{x.quarantineReason}</div><div className="text-xs text-slate-500">{x.quarantinedAt ? new Date(x.quarantinedAt).toLocaleString() : ""}</div></div>
        {x.quantityOnHand > 0 ? <>
          <div><label className="label">Release reason</label><input className="input" value={releaseReason} onChange={e=>setReleaseReason(e.target.value)}/><label className="label mt-2">Inspection / disposition evidence</label><input className="input" value={releaseNotes} onChange={e=>setReleaseNotes(e.target.value)} placeholder="Evidence reference and inspection outcome"/></div>
          <button className="btn-primary" disabled={busy || releaseReason.trim().length < 5 || !releaseNotes.trim()} onClick={()=>void releaseLot(x.id)}>Release (independent review)</button>
        </> : <div className="text-sm text-slate-500">No stock remains. The quarantine hold is retained for audit history; no release action is available.</div>}
         <button className="btn-secondary text-xs" disabled={busy} onClick={()=>void loadQuarantineHistory(x.id)}>View history</button>
         {historyBalanceId === x.id && <div className="lg:col-span-5 border-t pt-2"><div className="font-medium text-sm mb-1">Append-only quarantine decisions</div>{quarantineHistory.map(event=><div key={event.id} className="text-xs py-1 border-b"><span className="font-semibold">{event.action}</span> · {new Date(event.occurredAt).toLocaleString()} · {event.reason}{event.notes ? " · " + event.notes : ""} · actor {event.actorId}</div>)}</div>}
      </div>)}
      {!quarantinedBalances.length && <p className="text-sm text-slate-500 py-4">No quarantine holds or retained zero-balance records are available.</p>}
      </div>
    </section>}

    {tab === "items" && <div className="grid grid-cols-1 xl:grid-cols-3 gap-5">
      <section className="xl:col-span-2 card overflow-x-auto"><h2 className="font-semibold mb-3">Item register and available stock</h2><table className="table-base"><thead><tr><th>SKU / Item</th><th>On hand</th><th>Quarantined</th><th>Expired / missing</th><th>Reserved</th><th>Available</th><th>Average cost</th><th>Method</th><th>Reorder at</th><th>Class</th><th>Traceability</th></tr></thead><tbody>
        {items.map(i => {const reservation=reservations.find(r=>r.id===i.id);const available=reservation?.availableQuantity??i.quantityOnHand;return <tr key={i.id} className={available <= i.reorderLevel ? "bg-amber-50" : ""}><td><div className="font-mono text-xs">{i.sku}</div><div className="font-medium">{i.name}</div><div className="text-xs text-slate-500">{i.unitOfMeasure}</div></td><td className="text-right">{fmt(i.quantityOnHand)}</td><td className="text-right">{fmt(reservation?.quarantinedQuantity??0)}</td><td className="text-right">{fmt(reservation?.expiredOrMissingExpiryQuantity??0)}</td><td className="text-right">{fmt(reservation?.reservedQuantity??0)}</td><td className="text-right font-medium">{fmt(available)} {!reservation?.traceabilityReconciled&&<span className="text-red-700">!</span>}</td><td className="text-right">{fmt(i.averageCost)}</td><td>{i.valuationMethod}</td><td className="text-right">{fmt(i.reorderLevel)}</td><td>{i.isManufactured ? "Manufactured" : "Purchased"}</td><td className="text-xs">{[i.requiresLotTracking && "Lot",i.requiresSerialTracking && "Serial",i.requiresExpiryTracking && "Expiry"].filter(Boolean).join(" · ") || "Untracked"}</td></tr>})}
      </tbody></table>{!items.length && <p className="text-sm text-slate-500 py-4">No inventory items registered.</p>}</section>
      <form onSubmit={createItem} className="card space-y-3 h-fit"><h2 className="font-semibold">Register item</h2>
        <div><label className="label">SKU</label><input className="input" required value={itemForm.sku} onChange={e => setItemForm({...itemForm,sku:e.target.value})}/></div>
        <div><label className="label">Name</label><input className="input" required value={itemForm.name} onChange={e => setItemForm({...itemForm,name:e.target.value})}/></div>
        <div><label className="label">Description</label><textarea className="input" rows={2} value={itemForm.description} onChange={e => setItemForm({...itemForm,description:e.target.value})}/></div>
        <div className="grid grid-cols-2 gap-2"><div><label className="label">Unit</label><input className="input" required value={itemForm.unitOfMeasure} onChange={e => setItemForm({...itemForm,unitOfMeasure:e.target.value})}/></div><div><label className="label">Valuation</label><select className="input" value={itemForm.valuationMethod} onChange={e => setItemForm({...itemForm,valuationMethod:e.target.value})}><option value="AVCO">AVCO</option><option value="FIFO">FIFO</option></select></div></div>
        <div className="grid grid-cols-2 gap-2"><div><label className="label">Reorder level</label><input className="input" type="number" min="0" step="0.001" value={itemForm.reorderLevel} onChange={e => setItemForm({...itemForm,reorderLevel:Number(e.target.value)})}/></div><div><label className="label">Reorder quantity</label><input className="input" type="number" min="0" step="0.001" value={itemForm.reorderQuantity} onChange={e => setItemForm({...itemForm,reorderQuantity:Number(e.target.value)})}/></div></div>
        <div><label className="label">Inventory asset account</label><select className="input" required value={itemForm.assetAccountId} onChange={e => setItemForm({...itemForm,assetAccountId:e.target.value})}><option value="">Select account</option>{accounts.filter(a=>a.type==="Asset").map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div>
        <div><label className="label">COGS / offset account</label><select className="input" required value={itemForm.cogsAccountId} onChange={e => setItemForm({...itemForm,cogsAccountId:e.target.value})}><option value="">Select account</option>{accounts.filter(a=>a.type==="Expense").map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div>
        <label className="flex items-center gap-2 text-sm"><input type="checkbox" checked={itemForm.isManufactured} onChange={e=>setItemForm({...itemForm,isManufactured:e.target.checked})}/> Manufactured / BOM-controlled</label>
         <div className="border-t pt-3 space-y-2"><h3 className="text-sm font-medium">Traceability controls</h3>
           <label className="flex items-center gap-2 text-sm"><input type="checkbox" checked={itemForm.requiresLotTracking} onChange={e=>setItemForm({...itemForm,requiresLotTracking:e.target.checked})}/> Require lot / batch identity</label>
           <label className="flex items-center gap-2 text-sm"><input type="checkbox" checked={itemForm.requiresSerialTracking} onChange={e=>setItemForm({...itemForm,requiresSerialTracking:e.target.checked})}/> Require unique serial identity per unit</label>
           <label className="flex items-center gap-2 text-sm"><input type="checkbox" checked={itemForm.requiresExpiryTracking} onChange={e=>setItemForm({...itemForm,requiresExpiryTracking:e.target.checked})}/> Require expiry date on receipt, count and issue</label>
           <p className="text-xs text-slate-500">Once enabled, receiving, warehouse transfers, physical counts and stock issues enforce the selected identity requirements.</p>
         </div>
        <button className="btn-primary w-full" disabled={busy||!accounts.length}>{busy?"Saving…":"Create item"}</button>
      </form>
    </div>}

    {tab === "movements" && <div className="grid grid-cols-1 xl:grid-cols-3 gap-5">
      <section className="xl:col-span-2 card overflow-x-auto"><div className="flex flex-wrap justify-between gap-3 mb-3"><h2 className="font-semibold">Stock movement ledger</h2><select className="input max-w-sm" value={selected} onChange={e=>setSelected(e.target.value)}><option value="">Select item</option>{items.map(i=><option key={i.id} value={i.id}>{i.sku} — {i.name}</option>)}</select></div>
        {selectedItem&&<p className="text-sm text-slate-600 mb-3">{selectedItem.sku} · on hand {fmt(selectedItem.quantityOnHand)} · average cost {fmt(selectedItem.averageCost)}</p>}
        <table className="table-base"><thead><tr><th>Date</th><th>Type</th><th>Reference</th><th>Quantity</th><th>Unit cost</th><th>Journal</th></tr></thead><tbody>{movements.map(m=><tr key={m.id}><td>{new Date(m.movementDate).toLocaleDateString()}</td><td>{m.movementType}</td><td>{m.reference||"—"}</td><td className="text-right">{fmt(m.quantity)}</td><td className="text-right">{fmt(m.unitCost)}</td><td className="font-mono text-xs">{m.journalEntryId?.slice(0,8)||"—"}</td></tr>)}</tbody></table>
        {!movements.length&&<p className="text-sm text-slate-500 py-4">No movements for the selected item.</p>}
      </section>
      <div className="space-y-4">
        <form onSubmit={e=>void postMovement("receive",e)} className="card space-y-3"><h2 className="font-semibold">Receive stock</h2>
          <div><label className="label">Item</label><select className="input" required value={moveForm.itemId} onChange={e=>setMoveForm({...moveForm,itemId:e.target.value})}><option value="">Select item</option>{items.map(i=><option key={i.id} value={i.id}>{i.sku} — {i.name}</option>)}</select></div>
          <div><label className="label">Warehouse</label><select className="input" value={moveForm.warehouseId} onChange={e=>setMoveForm({...moveForm,warehouseId:e.target.value})}><option value="">Unassigned</option>{warehouses.filter(w=>w.isActive).map(w=><option key={w.id} value={w.id}>{w.code} — {w.name}</option>)}</select></div>
          <div className="grid grid-cols-2 gap-2"><div><label className="label">Quantity</label><input className="input" type="number" min="0.000001" step="0.000001" required value={moveForm.quantity} onChange={e=>setMoveForm({...moveForm,quantity:Number(e.target.value)})}/></div><div><label className="label">Unit cost</label><input className="input" type="number" min="0" step="0.000001" required value={moveForm.unitCost} onChange={e=>setMoveForm({...moveForm,unitCost:Number(e.target.value)})}/></div></div>
          <div><label className="label">Date</label><input className="input" type="date" required value={moveForm.date} onChange={e=>setMoveForm({...moveForm,date:e.target.value})}/></div>
          <div><label className="label">Reference</label><input className="input" value={moveForm.reference} onChange={e=>setMoveForm({...moveForm,reference:e.target.value})}/></div>
          <button className="btn-primary w-full" disabled={busy||!moveForm.itemId||!accounting.adjustmentGainAccountId}>Post receipt</button>{!accounting.adjustmentGainAccountId&&<p className="text-xs text-amber-700">Configure the inventory adjustment gain account in Accounting setup first.</p>}
        </form>
        <form onSubmit={e=>void postMovement("issue",e)} className="card space-y-3"><h2 className="font-semibold">Issue stock</h2><p className="text-xs text-slate-500">The system calculates FIFO/AVCO cost and posts the inventory decrease and expense to the GL.</p>
          <div><label className="label">Issue quantity</label><input className="input" type="number" min="0.000001" step="0.000001" required value={moveForm.quantity} onChange={e=>setMoveForm({...moveForm,quantity:Number(e.target.value)})}/></div>
          <button className="btn-secondary w-full" disabled={busy||!moveForm.itemId||!accounting.adjustmentLossAccountId}>Post issue</button>{!accounting.adjustmentLossAccountId&&<p className="text-xs text-amber-700">Configure the inventory adjustment loss account in Accounting setup first.</p>}
        </form>
      </div>
    </div>}

    {tab === "transfers" && <div className="grid grid-cols-1 xl:grid-cols-3 gap-5">
      <section className="xl:col-span-2 card overflow-x-auto">
        <h2 className="font-semibold mb-2">Warehouse stock position</h2>
        <div className="mb-3"><label className="label">Inventory item</label><select className="input max-w-lg" value={transferForm.itemId} onChange={e=>setTransferForm({...transferForm,itemId:e.target.value})}><option value="">Select item</option>{items.map(i=><option key={i.id} value={i.id}>{i.sku} — {i.name}</option>)}</select></div>
        <table className="table-base"><thead><tr><th>Warehouse</th><th>On hand</th><th>Unit cost</th><th>Inventory value</th></tr></thead><tbody>{warehouseBalances.map(w=><tr key={w.id}><td>{w.code} — {w.name}</td><td className="text-right">{fmt(w.quantityOnHand)}</td><td className="text-right">{fmt(w.averageUnitCost)}</td><td className="text-right">{fmt(w.inventoryValue)}</td></tr>)}</tbody></table>
        {!warehouseBalances.length&&<p className="text-sm text-slate-500 py-4">No warehouse balances are recorded for this item.</p>}
        <p className="text-xs text-slate-500 mt-3">Balances are derived from warehouse-tagged movements. Unassigned opening movements are not allocated to a warehouse. FIFO values use remaining cost layers; AVCO values use the item average cost.</p>
      </section>
      <div className="space-y-5">
        <form onSubmit={transferStock} className="card space-y-3 h-fit">
          <h2 className="font-semibold">Transfer stock</h2>
          <p className="text-sm text-slate-500">Moves stock between active warehouses without changing company-wide stock quantity or posting an artificial expense or receipt.</p>
          <div><label className="label">Item</label><select className="input" required value={transferForm.itemId} onChange={e=>setTransferForm({...transferForm,itemId:e.target.value})}><option value="">Select item</option>{items.filter(i=>i.isActive).map(i=><option key={i.id} value={i.id}>{i.sku} — {i.name}</option>)}</select></div>
          <div><label className="label">From warehouse</label><select className="input" required value={transferForm.sourceWarehouseId} onChange={e=>setTransferForm({...transferForm,sourceWarehouseId:e.target.value})}><option value="">Select source</option>{warehouses.filter(w=>w.isActive).map(w=><option key={w.id} value={w.id}>{w.code} — {w.name}</option>)}</select></div>
          <div><label className="label">To warehouse</label><select className="input" required value={transferForm.destinationWarehouseId} onChange={e=>setTransferForm({...transferForm,destinationWarehouseId:e.target.value})}><option value="">Select destination</option>{warehouses.filter(w=>w.isActive&&w.id!==transferForm.sourceWarehouseId).map(w=><option key={w.id} value={w.id}>{w.code} — {w.name}</option>)}</select></div>
          <div><label className="label">Quantity</label><input className="input" type="number" min="0.000001" step="0.000001" required value={transferForm.quantity} onChange={e=>setTransferForm({...transferForm,quantity:Number(e.target.value)})}/></div>
          <div><label className="label">Transfer date</label><input className="input" type="date" required value={transferForm.transferDate} onChange={e=>setTransferForm({...transferForm,transferDate:e.target.value})}/></div>
          <button className="btn-primary w-full" disabled={busy||!transferForm.itemId||!transferForm.sourceWarehouseId||!transferForm.destinationWarehouseId||transferForm.sourceWarehouseId===transferForm.destinationWarehouseId}>Post transfer</button>
        </form>
        <form onSubmit={allocateOpeningStock} className="card space-y-3 h-fit">
          <h2 className="font-semibold">Allocate unassigned opening stock</h2>
          <p className="text-sm text-slate-500">Assigns existing company stock to a warehouse. It does not increase company quantity or post a duplicate GL entry. Existing traceability and quarantine identities move with the stock.</p>
          <div><label className="label">Item</label><select className="input" required value={openingForm.itemId} onChange={e=>setOpeningForm({...openingForm,itemId:e.target.value})}><option value="">Select item</option>{items.filter(i=>i.isActive).map(i=><option key={i.id} value={i.id}>{i.sku} — {i.name}</option>)}</select></div>
          <div><label className="label">Warehouse</label><select className="input" required value={openingForm.warehouseId} onChange={e=>setOpeningForm({...openingForm,warehouseId:e.target.value})}><option value="">Select warehouse</option>{warehouses.filter(w=>w.isActive).map(w=><option key={w.id} value={w.id}>{w.code} — {w.name}</option>)}</select></div>
          <div><label className="label">Quantity to allocate</label><input className="input" type="number" min="0.000001" step="0.000001" required value={openingForm.quantity} onChange={e=>setOpeningForm({...openingForm,quantity:Number(e.target.value)})}/></div>
          <div><label className="label">Effective opening date</label><input className="input" type="date" required value={openingForm.openingDate} onChange={e=>setOpeningForm({...openingForm,openingDate:e.target.value})}/></div>
          <div><label className="label">Source evidence reference</label><input className="input" maxLength={100} required value={openingForm.evidenceReference} onChange={e=>setOpeningForm({...openingForm,evidenceReference:e.target.value})} placeholder="Opening count / migration reference"/></div>
          {items.find(i=>i.id===openingForm.itemId)?.valuationMethod==="FIFO"&&<div><label className="label">FIFO unit cost for unlayered quantity (optional)</label><input className="input" type="number" min="0" step="0.000001" value={openingForm.fifoUnitCost} onChange={e=>setOpeningForm({...openingForm,fifoUnitCost:e.target.value})}/><p className="text-xs text-slate-500 mt-1">Required only when the unassigned balance contains quantity without an existing FIFO cost layer.</p></div>}
          <button className="btn-primary w-full" disabled={busy||!openingForm.itemId||!openingForm.warehouseId||!openingForm.evidenceReference.trim()}>Allocate opening stock</button>
        </form>
      </div>
    </div>}

    {tab === "warehouses" && <div className="grid grid-cols-1 lg:grid-cols-3 gap-5">
      <section className="lg:col-span-2 card overflow-x-auto"><h2 className="font-semibold mb-3">Warehouse register</h2><table className="table-base"><thead><tr><th>Code</th><th>Name</th><th>Location</th><th>Status</th></tr></thead><tbody>{warehouses.map(w=><tr key={w.id}><td className="font-mono">{w.code}</td><td>{w.name}</td><td>{w.location||"—"}</td><td>{w.isActive?"Active":"Inactive"}</td></tr>)}</tbody></table></section>
      <form onSubmit={createWarehouse} className="card space-y-3 h-fit"><h2 className="font-semibold">Create warehouse</h2><div><label className="label">Code</label><input className="input" required value={warehouseForm.code} onChange={e=>setWarehouseForm({...warehouseForm,code:e.target.value})}/></div><div><label className="label">Name</label><input className="input" required value={warehouseForm.name} onChange={e=>setWarehouseForm({...warehouseForm,name:e.target.value})}/></div><div><label className="label">Location</label><input className="input" value={warehouseForm.location} onChange={e=>setWarehouseForm({...warehouseForm,location:e.target.value})}/></div><button className="btn-primary w-full" disabled={busy}>Create warehouse</button></form>
    </div>}

    {tab === "accounting" && <div className="grid grid-cols-1 xl:grid-cols-3 gap-5">
      <section className="xl:col-span-2 card"><h2 className="font-semibold mb-2">Posting policy</h2><p className="text-sm text-slate-600 mb-4">These company-level mappings prevent receipts and production movements from being posted to the wrong expense account. Five distinct active accounts of the required types are mandatory.</p>
        <div className="space-y-3 text-sm">
          <div><strong>Purchase receipt (GRN)</strong><p className="text-slate-500">Debit inventory asset; credit Goods Received Not Invoiced liability.</p></div>
          <div><strong>Production issue and receipt</strong><p className="text-slate-500">Transfer component cost to WIP, then clear WIP into finished goods.</p></div>
          <div><strong>Manual stock adjustment</strong><p className="text-slate-500">Positive adjustments credit adjustment gain; negative adjustments debit adjustment loss.</p></div>
          <div><strong>Sales issue</strong><p className="text-slate-500">Uses each item's configured COGS expense account.</p></div>
          <div><strong>Matched AP invoice</strong><p className="text-slate-500">Clears GRNI; any difference between receipt cost and invoice price posts to purchase price variance.</p></div>
        </div>
      </section>
      <form onSubmit={saveAccounting} className="card space-y-3 h-fit"><h2 className="font-semibold">Configure inventory accounts</h2>
        <div><label className="label">GRNI liability account</label><select className="input" required value={accounting.grniAccountId} onChange={e=>setAccounting({...accounting,grniAccountId:e.target.value})}><option value="">Select Liability account</option>{accounts.filter(a=>a.type==="Liability").map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div>
        <div><label className="label">Work-in-progress account</label><select className="input" required value={accounting.wipAccountId} onChange={e=>setAccounting({...accounting,wipAccountId:e.target.value})}><option value="">Select Asset account</option>{accounts.filter(a=>a.type==="Asset").map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div>
        <div><label className="label">Inventory adjustment gain</label><select className="input" required value={accounting.adjustmentGainAccountId} onChange={e=>setAccounting({...accounting,adjustmentGainAccountId:e.target.value})}><option value="">Select Income account</option>{accounts.filter(a=>a.type==="Income").map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div>
        <div><label className="label">Inventory adjustment loss</label><select className="input" required value={accounting.adjustmentLossAccountId} onChange={e=>setAccounting({...accounting,adjustmentLossAccountId:e.target.value})}><option value="">Select Expense account</option>{accounts.filter(a=>a.type==="Expense").map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div>
        <div><label className="label">Purchase price variance (Expense)</label><select className="input" required value={accounting.purchasePriceVarianceAccountId} onChange={e=>setAccounting({...accounting,purchasePriceVarianceAccountId:e.target.value})}><option value="">Select Expense account</option>{accounts.filter(a=>a.type==="Expense").map(a=><option key={a.id} value={a.id}>{a.code} — {a.name}</option>)}</select></div>
        <button className="btn-primary w-full" disabled={busy||!accounts.length}>Save accounting mappings</button>
        <p className="text-xs text-slate-500">All five mappings must be distinct and belong to this company. Configure them before posting GRNs, production, adjustments or AP invoice price variances.</p>
      </form>
    </div>}

    {tab === "reorder" && <section className="card overflow-x-auto"><h2 className="font-semibold mb-2">Reorder exceptions</h2><p className="text-sm text-slate-500 mb-3">Active items at or below their configured reorder level.</p><table className="table-base"><thead><tr><th>SKU</th><th>Item</th><th>On hand</th><th>Reorder at</th><th>Suggested quantity</th><th>Method</th></tr></thead><tbody>{lowStock.map(i=><tr key={i.id}><td className="font-mono">{i.sku}</td><td>{i.name}</td><td className="text-right">{fmt(i.quantityOnHand)}</td><td className="text-right">{fmt(i.reorderLevel)}</td><td className="text-right font-semibold">{fmt(i.reorderQuantity)}</td><td>{i.valuationMethod}</td></tr>)}</tbody></table>{!lowStock.length&&<p className="text-sm text-emerald-700 py-4">No active items are currently below their reorder threshold.</p>}</section>}
  </AppShell>;
}