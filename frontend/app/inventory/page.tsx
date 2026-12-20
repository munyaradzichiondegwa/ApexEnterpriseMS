"use client";

import { useEffect, useState } from "react";
import AppShell from "@/components/AppShell";
import RelatedWorkflowLink from "@/components/RelatedWorkflowLink";
import { api, extractErrorMessage } from "@/lib/api";

type Item = { id: string; sku: string; name: string; unitOfMeasure: string; quantityOnHand: number; averageCost: number; valuationMethod: string; reorderLevel: number; reorderQuantity: number; isActive: boolean; isManufactured: boolean };
type Warehouse = { id: string; code: string; name: string; location?: string | null; isActive: boolean };
type Account = { id: string; code: string; name: string; type: string; isActive: boolean };
type Movement = { id: string; movementDate: string; movementType: string; quantity: number; unitCost: number; reference?: string | null; journalEntryId?: string | null };
type AccountingSettings = { grniAccountId: string; wipAccountId: string; adjustmentGainAccountId: string; adjustmentLossAccountId: string; purchasePriceVarianceAccountId: string };
type WarehouseBalance = { id: string; sku: string; name: string; unitOfMeasure: string; valuationMethod: string; quantityOnHand: number; inventoryValue: number; averageUnitCost: number; hasNegativeBalance: boolean };
const today = () => new Date().toISOString().slice(0, 10);
const fmt = (n: number) => Number(n ?? 0).toLocaleString(undefined, { maximumFractionDigits: 3 });

export default function InventoryPage() {
  const [items, setItems] = useState<Item[]>([]);
  const [warehouses, setWarehouses] = useState<Warehouse[]>([]);
  const [accounts, setAccounts] = useState<Account[]>([]);
  const [accounting, setAccounting] = useState<AccountingSettings>({grniAccountId:"",wipAccountId:"",adjustmentGainAccountId:"",adjustmentLossAccountId:"",purchasePriceVarianceAccountId:""});
  const [lowStock, setLowStock] = useState<Item[]>([]);
  const [selected, setSelected] = useState("");
  const [movements, setMovements] = useState<Movement[]>([]);
  const [selectedWarehouseId, setSelectedWarehouseId] = useState("");
  const [warehouseBalances, setWarehouseBalances] = useState<WarehouseBalance[]>([]);
  const [tab, setTab] = useState<"items" | "movements" | "warehouses" | "warehouse-balances" | "reorder" | "accounting">("items");
  const [error, setError] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const [itemForm, setItemForm] = useState({ sku: "", name: "", description: "", unitOfMeasure: "EA", reorderLevel: 0, reorderQuantity: 0, valuationMethod: "AVCO", assetAccountId: "", cogsAccountId: "", isManufactured: false });
  const [warehouseForm, setWarehouseForm] = useState({ code: "", name: "", location: "" });
  const [moveForm, setMoveForm] = useState({ itemId: "", warehouseId: "", quantity: 1, unitCost: 0, date: today(), reference: "" });
  const [transferForm, setTransferForm] = useState({ itemId: "", sourceWarehouseId: "", destinationWarehouseId: "", quantity: 1, date: today(), reference: "" });

  async function load() {
    setError(null);
    try {
      const [i, w, l] = await Promise.all([api.get("/inventory/items"), api.get("/inventory/warehouses"), api.get("/inventory/items/low-stock")]);
      setItems(i.data); setWarehouses(w.data); setLowStock(l.data);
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
      setSelectedWarehouseId(v => v || w.data.find((x: Warehouse) => x.isActive)?.id || "");
      setMoveForm(v => ({ ...v, itemId: v.itemId || i.data[0]?.id || "" }));
      setTransferForm(v => {
        const active = (w.data as Warehouse[]).filter(x => x.isActive);
        const source = active.some(x => x.id === v.sourceWarehouseId) ? v.sourceWarehouseId : active[0]?.id || "";
        const destination = active.some(x => x.id === v.destinationWarehouseId && x.id !== source)
          ? v.destinationWarehouseId : active.find(x => x.id !== source)?.id || "";
        return { ...v, itemId: v.itemId || i.data[0]?.id || "", sourceWarehouseId: source, destinationWarehouseId: destination };
      });
    } catch (e) { setError(extractErrorMessage(e)); }
  }
  async function loadMovements(id: string) {
    if (!id) { setMovements([]); return; }
    try { setMovements((await api.get("/inventory/items/" + id + "/movements")).data); }
    catch (e) { setError(extractErrorMessage(e)); }
  }
  async function loadWarehouseBalances(id: string) {
    if (!id) { setWarehouseBalances([]); return; }
    try { setWarehouseBalances((await api.get("/inventory/warehouses/" + id + "/balances")).data); }
    catch (e) { setError(extractErrorMessage(e)); }
  }
  async function transferStock(e: React.FormEvent) {
    e.preventDefault();
    if (!transferForm.sourceWarehouseId || !transferForm.destinationWarehouseId ||
        transferForm.sourceWarehouseId === transferForm.destinationWarehouseId) {
      setError("Select two different active warehouses for the transfer."); return;
    }
    await submit(async () => {
      await api.post("/inventory/movements/transfer", {
        itemId: transferForm.itemId, sourceWarehouseId: transferForm.sourceWarehouseId,
        destinationWarehouseId: transferForm.destinationWarehouseId, quantity: Number(transferForm.quantity),
        date: transferForm.date, reference: transferForm.reference || null
      });
      setSelectedWarehouseId(transferForm.sourceWarehouseId);
      await loadWarehouseBalances(transferForm.sourceWarehouseId);
      setTransferForm(v => ({ ...v, quantity: 1, reference: "" }));
    }, "Warehouse transfer posted. Source and destination stock layers were moved without changing company-wide quantity or value.");
  }
  useEffect(() => { void load(); }, []);
  useEffect(() => { void loadMovements(selected); }, [selected]);
  useEffect(() => { void loadWarehouseBalances(selectedWarehouseId); }, [selectedWarehouseId]);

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
      setItemForm({ sku: "", name: "", description: "", unitOfMeasure: "EA", reorderLevel: 0, reorderQuantity: 0, valuationMethod: "AVCO", assetAccountId: "", cogsAccountId: "", isManufactured: false });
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
    <div className="flex flex-wrap gap-2 mb-5">{([["items","Items & balances"],["movements","Stock movements"],["warehouses","Warehouses"],["warehouse-balances","Warehouse balances & transfers"],["reorder","Reorder alerts"],["accounting","Accounting setup"]] as const).map(([k,l]) => <button key={k} className={tab === k ? "btn-primary" : "btn-secondary"} onClick={() => setTab(k)}>{l}</button>)}</div>

    {tab === "items" && <div className="grid grid-cols-1 xl:grid-cols-3 gap-5">
      <section className="xl:col-span-2 card overflow-x-auto"><h2 className="font-semibold mb-3">Item register and stock position</h2><table className="table-base"><thead><tr><th>SKU / Item</th><th>On hand</th><th>Average cost</th><th>Method</th><th>Reorder at</th><th>Class</th></tr></thead><tbody>
        {items.map(i => <tr key={i.id} className={i.quantityOnHand <= i.reorderLevel ? "bg-amber-50" : ""}><td><div className="font-mono text-xs">{i.sku}</div><div className="font-medium">{i.name}</div><div className="text-xs text-slate-500">{i.unitOfMeasure}</div></td><td className="text-right">{fmt(i.quantityOnHand)}</td><td className="text-right">{fmt(i.averageCost)}</td><td>{i.valuationMethod}</td><td className="text-right">{fmt(i.reorderLevel)}</td><td>{i.isManufactured ? "Manufactured" : "Purchased"}</td></tr>)}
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

    {tab === "warehouse-balances" && <div className="grid grid-cols-1 xl:grid-cols-3 gap-5">
      <section className="xl:col-span-2 card overflow-x-auto"><div className="flex flex-wrap justify-between items-center gap-3 mb-3"><h2 className="font-semibold">Warehouse stock balances</h2><select className="input max-w-sm" value={selectedWarehouseId} onChange={e=>setSelectedWarehouseId(e.target.value)}><option value="">Select warehouse</option>{warehouses.filter(w=>w.isActive).map(w=><option key={w.id} value={w.id}>{w.code} — {w.name}</option>)}</select></div><table className="table-base"><thead><tr><th>SKU / Item</th><th>Valuation</th><th>Quantity</th><th>Average cost</th><th>Inventory value</th><th>Control</th></tr></thead><tbody>{warehouseBalances.map(x=><tr key={x.id}><td><div className="font-mono text-xs">{x.sku}</div><div>{x.name}</div></td><td>{x.valuationMethod}</td><td className="text-right">{fmt(x.quantityOnHand)} {x.unitOfMeasure}</td><td className="text-right">{fmt(x.averageUnitCost)}</td><td className="text-right">{fmt(x.inventoryValue)}</td><td>{x.hasNegativeBalance?<span className="text-red-700">Negative balance</span>:"OK"}</td></tr>)}</tbody></table>{!warehouseBalances.length&&<p className="text-sm text-slate-500 py-4">No warehouse-attributed stock movements are recorded for this warehouse.</p>}</section>
      <form onSubmit={transferStock} className="card space-y-3 h-fit"><h2 className="font-semibold">Transfer stock</h2><div><label className="label">Inventory item</label><select className="input" required value={transferForm.itemId} onChange={e=>setTransferForm({...transferForm,itemId:e.target.value})}><option value="">Select item</option>{items.filter(i=>i.isActive).map(i=><option key={i.id} value={i.id}>{i.sku} — {i.name}</option>)}</select></div><div><label className="label">From warehouse</label><select className="input" required value={transferForm.sourceWarehouseId} onChange={e=>setTransferForm({...transferForm,sourceWarehouseId:e.target.value,destinationWarehouseId:e.target.value===transferForm.destinationWarehouseId?"":transferForm.destinationWarehouseId})}><option value="">Select source</option>{warehouses.filter(w=>w.isActive).map(w=><option key={w.id} value={w.id}>{w.code} — {w.name}</option>)}</select></div><div><label className="label">To warehouse</label><select className="input" required value={transferForm.destinationWarehouseId} onChange={e=>setTransferForm({...transferForm,destinationWarehouseId:e.target.value})}><option value="">Select destination</option>{warehouses.filter(w=>w.isActive&&w.id!==transferForm.sourceWarehouseId).map(w=><option key={w.id} value={w.id}>{w.code} — {w.name}</option>)}</select></div><div><label className="label">Quantity</label><input className="input" type="number" min="0.000001" step="0.000001" required value={transferForm.quantity} onChange={e=>setTransferForm({...transferForm,quantity:Number(e.target.value)})}/></div><div><label className="label">Transfer date</label><input className="input" type="date" required value={transferForm.date} onChange={e=>setTransferForm({...transferForm,date:e.target.value})}/></div><div><label className="label">Reference</label><input className="input" value={transferForm.reference} onChange={e=>setTransferForm({...transferForm,reference:e.target.value})}/></div><button className="btn-primary w-full" disabled={busy||!items.length||warehouses.filter(w=>w.isActive).length<2}>Post warehouse transfer</button><p className="text-xs text-slate-500">Transfers preserve total company stock and valuation. FIFO cost layers retain their original costs.</p></form>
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