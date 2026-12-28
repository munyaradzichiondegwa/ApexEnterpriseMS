using ApexERP.Application.Services;
using ApexERP.API.Authorization;
using ApexERP.Application.Security;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.API.Controllers
{
    public record ReceiveStockRequest(Guid ItemId, Guid? WarehouseId, decimal Quantity, decimal UnitCost, DateTime Date, string? Reference, Guid? CostCentreId, string? LotNumber = null, string? SerialNumber = null, DateTime? ExpiryDate = null);
    public record IssueStockRequest(Guid ItemId, Guid? WarehouseId, decimal Quantity, DateTime Date, string? Reference, Guid? CostCentreId, string? LotNumber = null, string? SerialNumber = null);
    public record TransferStockRequest(Guid ItemId, Guid SourceWarehouseId, Guid DestinationWarehouseId, decimal Quantity, DateTime TransferDate);
    public record AllocateOpeningStockRequest(Guid ItemId, Guid WarehouseId, decimal Quantity,
        DateTime OpeningDate, string EvidenceReference, decimal? FifoUnitCost = null);
    public record InventoryAccountingSettingsRequest(Guid GrniAccountId, Guid WipAccountId, Guid AdjustmentGainAccountId, Guid AdjustmentLossAccountId, Guid PurchasePriceVarianceAccountId);
    public record CreateInventoryCountRequest(Guid? WarehouseId, DateTime CountDate);
    public record AddInventoryCountLineRequest(Guid InventoryItemId, string? LotNumber = null, string? SerialNumber = null, DateTime? ExpiryDate = null);
    public record RecordInventoryCountLineRequest(decimal CountedQuantity, string? CountedLotNumber = null, string? CountedSerialNumber = null, DateTime? CountedExpiryDate = null);
    public record QuarantineInventoryLotRequest(string Reason);
    public record ReleaseInventoryLotRequest(string Reason, string Notes);

    [Route("api/v1/inventory")]
    public class InventoryController : ApiControllerBase
    {
        private readonly ApexErpDbContext _db;
        private readonly InventoryService _inventory;

        public InventoryController(ApexErpDbContext db, InventoryService inventory)
        {
            _db = db;
            _inventory = inventory;
        }

        private static readonly (string Key, string Description, GlAccountType Type)[] AccountingMappings =
        {
            ("inventory.accounting.grniAccountId", "GRNI liability", GlAccountType.Liability),
            ("inventory.accounting.wipAccountId", "Work-in-progress asset", GlAccountType.Asset),
            ("inventory.accounting.adjustmentGainAccountId", "Inventory adjustment gain", GlAccountType.Income),
            ("inventory.accounting.adjustmentLossAccountId", "Inventory adjustment loss", GlAccountType.Expense),
            ("inventory.accounting.purchasePriceVarianceAccountId", "Purchase price variance", GlAccountType.Expense)
        };

        [HttpGet("accounting-settings")]
        public async Task<IActionResult> GetAccountingSettings(CancellationToken ct)
        {
            var keys = AccountingMappings.Select(m => m.Key).ToArray();
            var values = await _db.CompanySettings.Where(s => s.CompanyId == CompanyId &&
                keys.Contains(s.Key)).ToDictionaryAsync(s => s.Key, s => s.Value, ct);
            Guid? Read(string key) => values.TryGetValue(key, out var value) && Guid.TryParse(value, out var id) ? id : null;
            return Ok(new
            {
                grniAccountId = Read(AccountingMappings[0].Key),
                wipAccountId = Read(AccountingMappings[1].Key),
                adjustmentGainAccountId = Read(AccountingMappings[2].Key),
                adjustmentLossAccountId = Read(AccountingMappings[3].Key),
                purchasePriceVarianceAccountId = Read(AccountingMappings[4].Key)
            });
        }

        [HttpPut("accounting-settings")]
        public async Task<IActionResult> UpdateAccountingSettings(InventoryAccountingSettingsRequest req, CancellationToken ct)
        {
            var requested = new[]
            {
                (AccountingMappings[0].Key, req.GrniAccountId, AccountingMappings[0].Type, AccountingMappings[0].Description),
                (AccountingMappings[1].Key, req.WipAccountId, AccountingMappings[1].Type, AccountingMappings[1].Description),
                (AccountingMappings[2].Key, req.AdjustmentGainAccountId, AccountingMappings[2].Type, AccountingMappings[2].Description),
                (AccountingMappings[3].Key, req.AdjustmentLossAccountId, AccountingMappings[3].Type, AccountingMappings[3].Description),
                (AccountingMappings[4].Key, req.PurchasePriceVarianceAccountId, AccountingMappings[4].Type, AccountingMappings[4].Description)
            };
            if (requested.Any(x => x.Item2 == Guid.Empty) || requested.Select(x => x.Item2).Distinct().Count() != requested.Length)
                return BadRequest(new { error = "Configure five distinct GL accounts for GRNI, WIP, adjustment gain, adjustment loss and purchase price variance." });

            var ids = requested.Select(x => x.Item2).ToList();
            var accounts = await _db.GlAccounts.Where(a => a.CompanyId == CompanyId && a.IsActive && a.IsPostable && ids.Contains(a.Id)).ToDictionaryAsync(a => a.Id, ct);
            foreach (var mapping in requested)
            {
                if (!accounts.TryGetValue(mapping.Item2, out var account) || account.Type != mapping.Item3)
                    return BadRequest(new { error = $"The {mapping.Item4} mapping must reference an active same-company {mapping.Item3} GL account." });
            }

            await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"inventory:accounting-settings:{CompanyId:N}", token);
                foreach (var mapping in requested)
                {
                    var setting = await _db.CompanySettings.FirstOrDefaultAsync(s =>
                        s.CompanyId == CompanyId && s.Key == mapping.Item1, token);
                    if (setting == null)
                        _db.CompanySettings.Add(new CompanySetting { CompanyId = CompanyId, Key = mapping.Item1, Value = mapping.Item2.ToString() });
                    else
                        setting.Value = mapping.Item2.ToString();
                }
                await _db.SaveChangesAsync(token);
            }, ct);
            return Ok(new { message = "Inventory accounting mappings saved." });
        }

        [HttpGet("warehouses")]
        public async Task<IActionResult> GetWarehouses() => Ok(await _db.Warehouses.Where(w => w.CompanyId == CompanyId).ToListAsync());

        [HttpPost("warehouses")]
        public async Task<IActionResult> CreateWarehouse([FromBody] Warehouse w, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(w.Code) || string.IsNullOrWhiteSpace(w.Name))
                return BadRequest(new { error = "A warehouse code and name are required." });
            var code = w.Code.Trim();
            if (await _db.Warehouses.AnyAsync(x => x.CompanyId == CompanyId && x.Code == code, ct))
                return Conflict(new { error = "The warehouse code already exists in this company." });
            w.Id = Guid.NewGuid();
            w.CompanyId = CompanyId;
            w.Code = code;
            w.Name = w.Name.Trim();
            w.IsActive = true;
            _db.Warehouses.Add(w);
            await _db.SaveChangesAsync(ct);
            return Ok(w);
        }

        [HttpGet("counts")]
        public async Task<IActionResult> GetCounts(CancellationToken ct) =>
            Ok(await _db.InventoryCounts.Where(x => x.CompanyId == CompanyId)
                .OrderByDescending(x => x.CountDate).ThenByDescending(x => x.CountNumber).ToListAsync(ct));

        [HttpGet("counts/{countId}")]
        public async Task<IActionResult> GetCount(Guid countId, CancellationToken ct)
        {
            var count = await _db.InventoryCounts.FirstOrDefaultAsync(x =>
                x.Id == countId && x.CompanyId == CompanyId, ct);
            if (count == null) return NotFound(new { error = "Inventory count not found." });
            var lines = await _db.InventoryCountLines.Where(x =>
                x.InventoryCountId == countId && x.CompanyId == CompanyId)
                .Join(_db.InventoryItems, line => line.InventoryItemId, item => item.Id,
                    (line, item) => new { line.Id, line.InventoryItemId, item.Sku, item.Name,
                        line.InventoryLotBalanceId, line.ExpectedQuantity, line.CountedQuantity,
                        line.IsCounted, line.CountedBy, line.CountedAt, line.CountedLotNumber, line.CountedSerialNumber, line.CountedExpiryDate,
                        Variance = line.IsCounted ? line.CountedQuantity - line.ExpectedQuantity : (decimal?)null,
                        line.UnitCost, line.AdjustmentMovementId })
                .OrderBy(x => x.Sku).ThenBy(x => x.Id).ToListAsync(ct);
            return Ok(new { Count = count, Lines = lines });
        }

        [HttpPost("counts")]
        public async Task<IActionResult> CreateCount(CreateInventoryCountRequest req, CancellationToken ct)
        {
            try
            {
                var count = await _inventory.CreateCountAsync(CompanyId, req.WarehouseId,
                    req.CountDate, UserId, ct);
                return CreatedAtAction(nameof(GetCount), new { countId = count.Id }, count);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("counts/{countId}/lines")]
        public async Task<IActionResult> AddCountLine(Guid countId,
            AddInventoryCountLineRequest req, CancellationToken ct)
        {
            try
            {
                var line = await _inventory.AddCountLineAsync(CompanyId, countId,
                    req.InventoryItemId, UserId, req.LotNumber, req.SerialNumber, req.ExpiryDate, ct);
                return CreatedAtAction(nameof(GetCount), new { countId }, line);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPut("counts/{countId}/lines/{lineId}")]
        public async Task<IActionResult> RecordCountLine(Guid countId, Guid lineId,
            RecordInventoryCountLineRequest req, CancellationToken ct)
        {
            try
            {
                return Ok(await _inventory.RecordCountAsync(CompanyId, countId, lineId,
                    req.CountedQuantity, UserId, ct, req.CountedLotNumber, req.CountedSerialNumber, req.CountedExpiryDate));
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("counts/{countId}/post")]
        public async Task<IActionResult> PostCount(Guid countId, CancellationToken ct)
        {
            try
            {
                return Ok(await _inventory.PostCountAsync(CompanyId, countId, UserId, ct));
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpGet("items")]
        public async Task<IActionResult> GetItems() => Ok(await _db.InventoryItems.Where(i => i.CompanyId == CompanyId).ToListAsync());

        [HttpGet("items/reservations")]
        public async Task<IActionResult> GetReservations(CancellationToken ct)
        {
            // Reserve only the undispatched remainder of each active order line.
            // Draft and cancelled delivery notes do not release stock.
            var dispatched = await (from line in _db.DeliveryNoteLines
                join note in _db.DeliveryNotes on line.DeliveryNoteId equals note.Id
                where note.CompanyId == CompanyId && note.Status == "Posted"
                group line by line.SalesOrderLineId into grouped
                select new { LineId = grouped.Key, Quantity = grouped.Sum(x => x.Quantity) })
                .ToDictionaryAsync(x => x.LineId, x => x.Quantity, ct);
            var activeLines = await (from line in _db.SalesOrderLines
                join order in _db.SalesOrders on line.SalesOrderId equals order.Id
                where order.CompanyId == CompanyId &&
                    (order.Status == SalesOrderStatus.Confirmed || order.Status == SalesOrderStatus.Invoiced)
                select new { line.Id, line.InventoryItemId, line.Quantity }).ToListAsync(ct);
            var reservedByItem = activeLines.GroupBy(x => x.InventoryItemId)
                .ToDictionary(g => g.Key, g => g.Sum(x =>
                    Math.Max(0m, x.Quantity - dispatched.GetValueOrDefault(x.Id))));
            var items = await _db.InventoryItems.Where(item =>
                item.CompanyId == CompanyId && item.IsActive)
                .OrderBy(item => item.Sku)
                .Select(item => new { item.Id, item.Sku, item.Name, item.UnitOfMeasure, item.QuantityOnHand,
                    item.RequiresLotTracking, item.RequiresSerialTracking, item.RequiresExpiryTracking })
                .ToListAsync(ct);
            var itemIds = items.Select(x => x.Id).ToArray();
            var traces = await _db.InventoryLotBalances.Where(x =>
                x.CompanyId == CompanyId && itemIds.Contains(x.InventoryItemId) && x.QuantityOnHand > 0m)
                .Select(x => new { x.InventoryItemId, x.QuantityOnHand, x.IsQuarantined, x.ExpiryDate })
                .ToListAsync(ct);
            return Ok(items.Select(item =>
            {
                var reservedQuantity = reservedByItem.TryGetValue(item.Id, out var quantity) ? quantity : 0m;
                var itemTraces = traces.Where(x => x.InventoryItemId == item.Id).ToList();
                var requiresTraceability = item.RequiresLotTracking || item.RequiresSerialTracking || item.RequiresExpiryTracking;
                var traceReconciled = !requiresTraceability ||
                    Math.Abs(itemTraces.Sum(x => x.QuantityOnHand) - item.QuantityOnHand) <= 0.000001m;
                var quarantinedQuantity = itemTraces.Where(x => x.IsQuarantined).Sum(x => x.QuantityOnHand);
                var expiredOrMissingExpiryQuantity = item.RequiresExpiryTracking
                    ? itemTraces.Where(x => !x.IsQuarantined &&
                        (!x.ExpiryDate.HasValue || x.ExpiryDate.Value.Date < DateTime.UtcNow.Date))
                        .Sum(x => x.QuantityOnHand)
                    : 0m;
                var availablePhysical = !traceReconciled ? 0m :
                    item.QuantityOnHand - quarantinedQuantity - expiredOrMissingExpiryQuantity;
                return new
                {
                    item.Id, item.Sku, item.Name, item.UnitOfMeasure, item.QuantityOnHand,
                    QuarantinedQuantity = quarantinedQuantity,
                    ExpiredOrMissingExpiryQuantity = expiredOrMissingExpiryQuantity,
                    ReservedQuantity = reservedQuantity,
                    AvailableQuantity = availablePhysical - reservedQuantity,
                    TraceabilityReconciled = traceReconciled
                };
            }));
        }

        [HttpGet("items/low-stock")]
        public async Task<IActionResult> GetLowStock() =>
            Ok(await _db.InventoryItems.Where(i => i.CompanyId == CompanyId && i.IsActive && i.QuantityOnHand <= i.ReorderLevel).ToListAsync());

        [HttpPost("items")]
        public async Task<IActionResult> CreateItem([FromBody] InventoryItem item, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(item.Sku) || string.IsNullOrWhiteSpace(item.Name) ||
                string.IsNullOrWhiteSpace(item.UnitOfMeasure) || item.ReorderLevel < 0m || item.ReorderQuantity < 0m)
                return BadRequest(new { error = "SKU, item name, unit of measure and non-negative reorder settings are required." });
            if (!Enum.IsDefined(typeof(ValuationMethod), item.ValuationMethod))
                return BadRequest(new { error = "Select a supported inventory valuation method." });
            var assetAccount = await _db.GlAccounts.FirstOrDefaultAsync(
                a => a.Id == item.AssetAccountId && a.CompanyId == CompanyId && a.IsActive && a.Type == GlAccountType.Asset, ct);
            var cogsAccount = await _db.GlAccounts.FirstOrDefaultAsync(
                a => a.Id == item.CogsAccountId && a.CompanyId == CompanyId && a.IsActive && a.Type == GlAccountType.Expense, ct);
            if (assetAccount == null || cogsAccount == null)
                return BadRequest(new { error = "Select an active same-company Asset account and Expense account for inventory posting." });
            if (item.SalesAccountId.HasValue && !await _db.GlAccounts.AnyAsync(
                a => a.Id == item.SalesAccountId.Value && a.CompanyId == CompanyId && a.IsActive && a.Type == GlAccountType.Income, ct))
                return BadRequest(new { error = "The sales account must be an active Income account in this company." });
            var sku = item.Sku.Trim();
            if (await _db.InventoryItems.AnyAsync(i => i.CompanyId == CompanyId && i.Sku == sku, ct))
                return Conflict(new { error = "The inventory SKU already exists in this company." });

            item.Id = Guid.NewGuid();
            item.CompanyId = CompanyId;
            item.Sku = sku;
            item.Name = item.Name.Trim();
            item.UnitOfMeasure = item.UnitOfMeasure.Trim();
            item.QuantityOnHand = 0m;
            item.AverageCost = 0m;
            item.IsActive = true;
            _db.InventoryItems.Add(item);
            await _db.SaveChangesAsync(ct);
            return Ok(item);
        }

        [HttpGet("items/quarantine-candidates")]
        public async Task<IActionResult> GetQuarantineCandidates(CancellationToken ct)
        {
            var balances = await (
                from lot in _db.InventoryLotBalances
                join item in _db.InventoryItems on lot.InventoryItemId equals item.Id
                join warehouse in _db.Warehouses on lot.WarehouseId equals warehouse.Id into warehouseJoin
                from warehouse in warehouseJoin.DefaultIfEmpty()
                where lot.CompanyId == CompanyId && item.CompanyId == CompanyId && lot.QuantityOnHand > 0m
                orderby item.Sku, lot.LotNumber, lot.SerialNumber
                select new
                {
                    id = lot.Id, sku = item.Sku, itemName = item.Name,
                    warehouseCode = warehouse == null ? null : warehouse.Code,
                    lotNumber = lot.LotNumber, serialNumber = lot.SerialNumber,
                    expiryDate = lot.ExpiryDate, quantityOnHand = lot.QuantityOnHand,
                    unitCost = lot.UnitCost, isQuarantined = lot.IsQuarantined,
                    quarantineReason = lot.QuarantineReason, quarantinedAt = lot.QuarantinedAt
                }).ToListAsync(ct);
            return Ok(balances);
        }

        [HttpGet("items/quarantine")]
        public async Task<IActionResult> GetQuarantinedStock(CancellationToken ct)
        {
            var rows = await (from lot in _db.InventoryLotBalances
                join item in _db.InventoryItems on lot.InventoryItemId equals item.Id
                join warehouse in _db.Warehouses on lot.WarehouseId equals warehouse.Id into warehouseJoin
                from warehouse in warehouseJoin.DefaultIfEmpty()
                where lot.CompanyId == CompanyId && lot.IsQuarantined
                orderby lot.QuarantinedAt
                select new
                {
                    lot.Id, lot.InventoryItemId, item.Sku, ItemName = item.Name,
                    lot.WarehouseId, WarehouseCode = warehouse == null ? null : warehouse.Code,
                    lot.LotNumber, lot.SerialNumber, lot.ExpiryDate, lot.QuantityOnHand,
                    lot.UnitCost, lot.QuarantineReason, lot.QuarantinedAt, lot.QuarantinedBy
                }).ToListAsync(ct);
            return Ok(rows);
        }

        [HttpPost("items/quarantine/{balanceId:guid}")]
        public async Task<IActionResult> QuarantineLot(Guid balanceId,
            [FromBody] QuarantineInventoryLotRequest request, CancellationToken ct)
        {
            try
            {
                var balance = await _inventory.SetLotQuarantineAsync(
                    CompanyId, balanceId, true, request.Reason, UserId, ct: ct);
                return Ok(balance);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("items/quarantine/{balanceId:guid}/release")]
        public async Task<IActionResult> ReleaseQuarantinedLot(Guid balanceId,
            [FromBody] ReleaseInventoryLotRequest request, CancellationToken ct)
        {
            try
            {
                var balance = await _inventory.SetLotQuarantineAsync(
                    CompanyId, balanceId, false, request.Reason, UserId, request.Notes, ct);
                return Ok(balance);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpGet("items/quarantine/{balanceId:guid}/history")]
        public async Task<IActionResult> GetQuarantineHistory(Guid balanceId, CancellationToken ct)
        {
            try { return Ok(await _inventory.GetLotQuarantineHistoryAsync(CompanyId, balanceId, ct)); }
            catch (InvalidOperationException ex) { return NotFound(new { error = ex.Message }); }
        }

        [HttpGet("items/expiry-alerts")]
        public async Task<IActionResult> GetExpiryAlerts([FromQuery] int daysAhead = 90,
            CancellationToken ct = default)
        {
            if (daysAhead < 0 || daysAhead > 365)
                return BadRequest(new { error = "Expiry alert horizon must be between 0 and 365 days." });
            var asOfDate = DateTime.UtcNow.Date;
            var alerts = await _inventory.GetExpiryAlertsAsync(CompanyId, asOfDate, daysAhead, ct);
            return Ok(new { asOfDate, daysAhead, alerts });
        }

        [HttpGet("items/{itemId}/movements")]
        public async Task<IActionResult> GetMovements(Guid itemId) =>
            Ok(await _db.InventoryMovements.Where(m => m.CompanyId == CompanyId && m.InventoryItemId == itemId)
                .OrderByDescending(m => m.MovementDate).ToListAsync());

        [HttpGet("items/{itemId}/warehouse-balances")]
        public async Task<IActionResult> GetWarehouseBalances(Guid itemId, CancellationToken ct)
        {
            var item = await _db.InventoryItems.FirstOrDefaultAsync(x =>
                x.Id == itemId && x.CompanyId == CompanyId, ct);
            if (item == null) return NotFound();

            var warehouses = await _db.Warehouses.Where(x => x.CompanyId == CompanyId && x.IsActive)
                .OrderBy(x => x.Code).Select(x => new { x.Id, x.Code, x.Name }).ToListAsync(ct);
            var movementLocations = await _db.InventoryMovements.Where(x =>
                    x.CompanyId == CompanyId && x.InventoryItemId == itemId)
                .GroupBy(x => x.WarehouseId)
                .Select(g => new
                {
                    WarehouseId = g.Key,
                    Quantity = g.Sum(x => x.Quantity),
                    Value = g.Sum(x => x.Quantity * x.UnitCost)
                })
                .ToListAsync(ct);


            var layerLocations = await _db.InventoryCostLayers.Where(x =>
                    x.CompanyId == CompanyId && x.InventoryItemId == itemId)
                .GroupBy(x => x.WarehouseId)
                .Select(g => new { WarehouseId = g.Key, Quantity = g.Sum(x => x.RemainingQuantity),
                    Value = g.Sum(x => x.RemainingQuantity * x.UnitCost) })
                .ToListAsync(ct);
            var traceLocations = await _db.InventoryLotBalances.Where(x =>
                    x.CompanyId == CompanyId && x.InventoryItemId == itemId && x.QuantityOnHand > 0m)
                .GroupBy(x => x.WarehouseId)
                .Select(g => new
                {
                    WarehouseId = g.Key, Quantity = g.Sum(x => x.QuantityOnHand),
                    Quarantined = g.Where(x => x.IsQuarantined).Sum(x => x.QuantityOnHand),
                    ExpiredOrMissing = item.RequiresExpiryTracking
                        ? g.Where(x => !x.IsQuarantined &&
                            (!x.ExpiryDate.HasValue || x.ExpiryDate.Value.Date < DateTime.UtcNow.Date))
                            .Sum(x => x.QuantityOnHand)
                        : 0m
                }).ToListAsync(ct);
            static string LocationKey(Guid? warehouseId) =>
                warehouseId.HasValue ? warehouseId.Value.ToString("N") : "UNASSIGNED";
            var movementByLocation = movementLocations.ToDictionary(x => LocationKey(x.WarehouseId), x => x.Quantity);
            var movementValueByLocation = movementLocations.ToDictionary(x => LocationKey(x.WarehouseId), x => x.Value);
            var layerByLocation = layerLocations.ToDictionary(x => LocationKey(x.WarehouseId),
                x => (Quantity: (decimal)x.Quantity, Value: (decimal)x.Value));
            var traceByLocation = traceLocations.ToDictionary(x => LocationKey(x.WarehouseId),
                x => (Quantity: x.Quantity, Quarantined: x.Quarantined, ExpiredOrMissing: x.ExpiredOrMissing));
            var rows = warehouses.Select(w =>
            {
                var quantity = movementByLocation.GetValueOrDefault(LocationKey(w.Id));
                var layer = layerByLocation.GetValueOrDefault(LocationKey(w.Id));
                var trace = traceByLocation.GetValueOrDefault(LocationKey(w.Id));
                // Warehouse AVCO must use the moving-average value of that location's
                // own movement ledger; the company-wide average can hide cross-location cost drift.
                var value = item.ValuationMethod == ValuationMethod.FIFO
                    ? layer.Value
                    : movementValueByLocation.GetValueOrDefault(LocationKey(w.Id));
                return new
                {
                    w.Id, w.Code, w.Name, QuantityOnHand = quantity,
                    TraceabilityQuantity = trace.Quantity,
                    QuarantinedQuantity = trace.Quarantined,
                    ExpiredOrMissingExpiryQuantity = trace.ExpiredOrMissing,
                    EligibleQuantity = quantity - trace.Quarantined - trace.ExpiredOrMissing,
                    InventoryValue = value,
                    AverageUnitCost = quantity == 0m ? 0m : Math.Round(value / quantity, 6),
                    FifoLayerQuantity = item.ValuationMethod == ValuationMethod.FIFO ? layer.Quantity : (decimal?)null,
                    FifoLayerQuantityDifference = item.ValuationMethod == ValuationMethod.FIFO
                        ? quantity - layer.Quantity : (decimal?)null,
                    HasNegativeBalance = quantity < 0m,
                    FifoLayersReconciled = item.ValuationMethod != ValuationMethod.FIFO ||
                        Math.Abs(quantity - layer.Quantity) <= 0.000001m,
                    TraceabilityReconciled = !(item.RequiresLotTracking || item.RequiresSerialTracking ||
                        item.RequiresExpiryTracking || trace.Quantity > 0m) ||
                        Math.Abs(quantity - trace.Quantity) <= 0.000001m
                };
            }).ToList();

            var unassigned = movementByLocation.GetValueOrDefault(LocationKey(null));
            var unassignedLayer = layerByLocation.GetValueOrDefault(LocationKey(null));
            var unassignedTrace = traceByLocation.GetValueOrDefault(LocationKey(null));
            var totalMovementQuantity = movementLocations.Sum(x => x.Quantity);
            var totalLayerQuantity = layerLocations.Sum(x => (decimal)x.Quantity);
            var totalTraceQuantity = traceLocations.Sum(x => x.Quantity);
            var totalQuarantinedQuantity = traceLocations.Sum(x => x.Quarantined);
            var totalExpiredOrMissingQuantity = traceLocations.Sum(x => x.ExpiredOrMissing);
            var traceabilityReconciled = !(item.RequiresLotTracking || item.RequiresSerialTracking ||
                item.RequiresExpiryTracking || totalTraceQuantity > 0m) ||
                Math.Abs(totalMovementQuantity - totalTraceQuantity) <= 0.000001m;
            var negativeLocations = movementLocations.Where(x => x.Quantity < 0m)
                .Select(x => new { warehouseId = x.WarehouseId, quantity = x.Quantity }).ToList();
            var reservedQuantity = await (from line in _db.SalesOrderLines
                join order in _db.SalesOrders on line.SalesOrderId equals order.Id
                where order.CompanyId == CompanyId && line.InventoryItemId == itemId &&
                    (order.Status == SalesOrderStatus.Confirmed || order.Status == SalesOrderStatus.Invoiced)
                select (decimal?)line.Quantity).SumAsync(ct) ?? 0m;
            var quantityReconciled = Math.Abs(totalMovementQuantity - item.QuantityOnHand) <= 0.000001m;
            var fifoLayersReconciled = item.ValuationMethod != ValuationMethod.FIFO ||
                Math.Abs(totalLayerQuantity - totalMovementQuantity) <= 0.000001m;
            var noNegativeLocations = negativeLocations.Count == 0;
            var unassignedTraceabilityReconciled =
                !(item.RequiresLotTracking || item.RequiresSerialTracking || item.RequiresExpiryTracking ||
                  unassignedTrace.Quantity > 0m) ||
                Math.Abs(unassigned - unassignedTrace.Quantity) <= 0.000001m;
            var traceabilityLocationsReconciled = rows.All(x => x.TraceabilityReconciled) &&
                unassignedTraceabilityReconciled;
            var eligiblePhysical = !quantityReconciled || !traceabilityReconciled ||
                !traceabilityLocationsReconciled || !noNegativeLocations
                ? 0m : item.QuantityOnHand - totalQuarantinedQuantity - totalExpiredOrMissingQuantity;
            var reservationsCovered = reservedQuantity <= eligiblePhysical + 0.000001m;
            return Ok(new
            {
                itemId, item.Sku, item.ValuationMethod, item.QuantityOnHand,
                warehouseBalances = rows,
                unassignedQuantity = unassigned,
                unassignedQuarantinedQuantity = unassignedTrace.Quarantined,
                unassignedExpiredOrMissingExpiryQuantity = unassignedTrace.ExpiredOrMissing,
                unassignedFifoLayerQuantity = item.ValuationMethod == ValuationMethod.FIFO
                    ? unassignedLayer.Quantity : (decimal?)null,
                warehouseLedgerQuantity = totalMovementQuantity,
                traceabilityQuantity = totalTraceQuantity,
                quarantinedQuantity = totalQuarantinedQuantity,
                expiredOrMissingExpiryQuantity = totalExpiredOrMissingQuantity,
                fifoLayerQuantity = item.ValuationMethod == ValuationMethod.FIFO ? totalLayerQuantity : (decimal?)null,
                reservedQuantity,
                availableToPromise = eligiblePhysical - reservedQuantity,
                quantityReconciled,
                traceabilityReconciled,
                traceabilityLocationsReconciled,
                fifoLayersReconciled,
                noNegativeLocations,
                reservationsCovered,
                negativeLocations,
                integrityPassed = quantityReconciled && traceabilityReconciled && traceabilityLocationsReconciled &&
                    fifoLayersReconciled && noNegativeLocations && reservationsCovered
            });
        }

        [HttpGet("reconciliation")]
        public async Task<IActionResult> GetCompanyInventoryReconciliation(CancellationToken ct)
        {
            var asOfDate = DateTime.UtcNow.Date;
            var items = await _db.InventoryItems.Where(x => x.CompanyId == CompanyId)
                .OrderBy(x => x.Sku).ToListAsync(ct);
            var warehouses = await _db.Warehouses.Where(x => x.CompanyId == CompanyId)
                .OrderBy(x => x.Code).Select(x => new { x.Id, x.Code, x.Name }).ToListAsync(ct);
            var itemIds = items.Select(x => x.Id).ToArray();
            if (itemIds.Length == 0)
                return Ok(new { asOfDate, rows = Array.Empty<object>(), integrityPassed = true });

            var movements = await _db.InventoryMovements.Where(x =>
                x.CompanyId == CompanyId && itemIds.Contains(x.InventoryItemId))
                .GroupBy(x => new { x.InventoryItemId, x.WarehouseId })
                .Select(g => new { g.Key.InventoryItemId, g.Key.WarehouseId, Quantity = g.Sum(x => x.Quantity) })
                .ToListAsync(ct);
            var layers = await _db.InventoryCostLayers.Where(x =>
                x.CompanyId == CompanyId && itemIds.Contains(x.InventoryItemId))
                .GroupBy(x => new { x.InventoryItemId, x.WarehouseId })
                .Select(g => new { g.Key.InventoryItemId, g.Key.WarehouseId,
                    Quantity = g.Sum(x => x.RemainingQuantity),
                    Value = g.Sum(x => x.RemainingQuantity * x.UnitCost) })
                .ToListAsync(ct);
            var traces = await _db.InventoryLotBalances.Where(x =>
                x.CompanyId == CompanyId && itemIds.Contains(x.InventoryItemId) && x.QuantityOnHand > 0m)
                .Select(x => new { x.InventoryItemId, x.WarehouseId, x.QuantityOnHand,
                    x.IsQuarantined, x.ExpiryDate, x.LotNumber, x.SerialNumber })
                .ToListAsync(ct);
            var reserved = await (from line in _db.SalesOrderLines
                join order in _db.SalesOrders on line.SalesOrderId equals order.Id
                where order.CompanyId == CompanyId && itemIds.Contains(line.InventoryItemId) &&
                    (order.Status == SalesOrderStatus.Confirmed || order.Status == SalesOrderStatus.Invoiced)
                group line by line.InventoryItemId into g
                select new { ItemId = g.Key, Quantity = g.Sum(x => x.Quantity) }).ToListAsync(ct);
            var reservedByItem = reserved.ToDictionary(x => x.ItemId, x => x.Quantity);
            var rows = items.Select(item =>
            {
                var itemMovements = movements.Where(x => x.InventoryItemId == item.Id).ToList();
                var itemLayers = layers.Where(x => x.InventoryItemId == item.Id).ToList();
                var itemTraces = traces.Where(x => x.InventoryItemId == item.Id).ToList();
                var movementTotal = itemMovements.Sum(x => x.Quantity);
                var layerTotal = itemLayers.Sum(x => x.Quantity);
                var traceTotal = itemTraces.Sum(x => x.QuantityOnHand);
                var quarantineTotal = itemTraces.Where(x => x.IsQuarantined).Sum(x => x.QuantityOnHand);
                var expiredOrMissingExpiry = item.RequiresExpiryTracking
                    ? itemTraces.Where(x => !x.IsQuarantined &&
                        (!x.ExpiryDate.HasValue || x.ExpiryDate.Value.Date < asOfDate))
                        .Sum(x => x.QuantityOnHand)
                    : 0m;
                var unavailableTraceQuantity = itemTraces.Where(x => x.IsQuarantined ||
                    (item.RequiresExpiryTracking && (!x.ExpiryDate.HasValue || x.ExpiryDate.Value.Date < asOfDate)))
                    .Sum(x => x.QuantityOnHand);
                var alreadyReserved = reservedByItem.GetValueOrDefault(item.Id);
                var requiresTraceability = item.RequiresLotTracking || item.RequiresSerialTracking ||
                    item.RequiresExpiryTracking || itemTraces.Count > 0;
                var quantityReconciled = Math.Abs(movementTotal - item.QuantityOnHand) <= 0.000001m;
                var traceabilityReconciled = !requiresTraceability ||
                    Math.Abs(traceTotal - movementTotal) <= 0.000001m;
                var fifoReconciled = item.ValuationMethod != ValuationMethod.FIFO ||
                    Math.Abs(layerTotal - movementTotal) <= 0.000001m;
                var negativeLocations = itemMovements.Where(x => x.Quantity < 0m)
                    .Select(x => new { warehouseId = x.WarehouseId, quantity = x.Quantity }).ToList();
                var noNegativeLocations = negativeLocations.Count == 0;
                var locationRows = warehouses.Select(w =>
                {
                    var movementQty = itemMovements.Where(x => x.WarehouseId == w.Id).Sum(x => x.Quantity);
                    var layerQty = itemLayers.Where(x => x.WarehouseId == w.Id).Sum(x => x.Quantity);
                    var quarantineQty = itemTraces.Where(x => x.WarehouseId == w.Id && x.IsQuarantined).Sum(x => x.QuantityOnHand);
                    var expiredQty = item.RequiresExpiryTracking
                        ? itemTraces.Where(x => x.WarehouseId == w.Id && !x.IsQuarantined &&
                            (!x.ExpiryDate.HasValue || x.ExpiryDate.Value.Date < asOfDate)).Sum(x => x.QuantityOnHand)
                        : 0m;
                    var traceQty = itemTraces.Where(x => x.WarehouseId == w.Id).Sum(x => x.QuantityOnHand);
                    var traceLocationReconciled = !requiresTraceability ||
                        Math.Abs(traceQty - movementQty) <= 0.000001m;
                    var value = item.ValuationMethod == ValuationMethod.FIFO
                        ? itemLayers.Where(x => x.WarehouseId == w.Id).Sum(x => x.Value)
                        : Math.Round(movementQty * item.AverageCost, 6);
                    return new
                    {
                        w.Id, w.Code, w.Name, Quantity = movementQty, TraceabilityQuantity = traceQty,
                        TraceabilityReconciled = traceLocationReconciled,
                        QuarantinedQuantity = quarantineQty, ExpiredOrMissingExpiryQuantity = expiredQty,
                        EligibleQuantity = movementQty - quarantineQty - expiredQty,
                        InventoryValue = value,
                        FifoLayerQuantity = item.ValuationMethod == ValuationMethod.FIFO ? layerQty : (decimal?)null,
                        FifoLayerDifference = item.ValuationMethod == ValuationMethod.FIFO ? movementQty - layerQty : (decimal?)null,
                        HasNegativeBalance = movementQty < 0m
                    };
                }).ToList();
                var unassignedMovement = itemMovements.Where(x => !x.WarehouseId.HasValue).Sum(x => x.Quantity);
                var unassignedQuarantine = itemTraces.Where(x => !x.WarehouseId.HasValue && x.IsQuarantined).Sum(x => x.QuantityOnHand);
                var unassignedExpiry = item.RequiresExpiryTracking
                    ? itemTraces.Where(x => !x.WarehouseId.HasValue && !x.IsQuarantined &&
                        (!x.ExpiryDate.HasValue || x.ExpiryDate.Value.Date < asOfDate)).Sum(x => x.QuantityOnHand)
                    : 0m;
                var unassignedTraceReconciled = !requiresTraceability ||
                    Math.Abs(unassignedMovement - itemTraces.Where(x => !x.WarehouseId.HasValue)
                        .Sum(x => x.QuantityOnHand)) <= 0.000001m;
                var traceLocationsReconciled = locationRows.All(x => x.TraceabilityReconciled) &&
                    unassignedTraceReconciled;
                var eligiblePhysical = !quantityReconciled || !traceabilityReconciled ||
                    !traceLocationsReconciled || !noNegativeLocations
                    ? 0m : item.QuantityOnHand - unavailableTraceQuantity;
                var reservationsCovered = alreadyReserved <= eligiblePhysical + 0.000001m;
                return new
                {
                    item.Id, item.Sku, item.Name, item.ValuationMethod, item.QuantityOnHand,
                    MovementLedgerQuantity = movementTotal, TraceabilityQuantity = traceTotal,
                    FifoLayerQuantity = item.ValuationMethod == ValuationMethod.FIFO ? layerTotal : (decimal?)null,
                    QuarantinedQuantity = quarantineTotal, ExpiredOrMissingExpiryQuantity = expiredOrMissingExpiry,
                    ReservedQuantity = alreadyReserved, AvailableToPromise = eligiblePhysical - alreadyReserved,
                    UnassignedQuantity = unassignedMovement,
                    UnassignedQuarantinedQuantity = unassignedQuarantine,
                    UnassignedExpiredOrMissingExpiryQuantity = unassignedExpiry,
                    WarehouseBalances = locationRows, NegativeLocations = negativeLocations,
                    QuantityReconciled = quantityReconciled, TraceabilityReconciled = traceabilityReconciled,
                    TraceabilityLocationsReconciled = traceLocationsReconciled,
                    FifoLayersReconciled = fifoReconciled, NoNegativeLocations = noNegativeLocations,
                    ReservationsCovered = reservationsCovered,
                    IntegrityPassed = quantityReconciled && traceabilityReconciled && traceLocationsReconciled &&
                        fifoReconciled && noNegativeLocations && reservationsCovered
                };
            }).ToList();
            return Ok(new
            {
                asOfDate, rows,
                totalItems = rows.Count,
                failedItems = rows.Count(x => !x.IntegrityPassed),
                totalQuarantinedQuantity = rows.Sum(x => x.QuarantinedQuantity),
                totalExpiredOrMissingExpiryQuantity = rows.Sum(x => x.ExpiredOrMissingExpiryQuantity),
                totalAvailableToPromise = rows.Sum(x => x.AvailableToPromise),
                integrityPassed = rows.All(x => x.IntegrityPassed)
            });
        }

        [HttpPost("movements/transfer")]
        public async Task<IActionResult> Transfer(TransferStockRequest req, CancellationToken ct)
        {
            try
            {
                var result = await _inventory.TransferAsync(CompanyId, req.ItemId, req.SourceWarehouseId,
                    req.DestinationWarehouseId, req.Quantity, req.TransferDate, ct);
                return Ok(new
                {
                    reference = result.Outbound.Reference?.Replace("-OUT", ""),
                    sourceMovement = result.Outbound,
                    destinationMovement = result.Inbound,
                    result.UnitCost,
                    transferredValue = Math.Round(req.Quantity * result.UnitCost, 6)
                });
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("movements/allocate-opening")]
        [HasPermission(Permissions.InventoryWrite)]
        public async Task<IActionResult> AllocateOpeningStock(AllocateOpeningStockRequest req, CancellationToken ct)
        {
            try
            {
                var movement = await _inventory.AllocateOpeningStockAsync(CompanyId, req.ItemId,
                    req.WarehouseId, req.Quantity, req.OpeningDate, req.EvidenceReference,
                    UserId, req.FifoUnitCost, ct);
                return Ok(movement);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("movements/receive")]
        public async Task<IActionResult> Receive(ReceiveStockRequest req)
        {
            try
            {
                var movement = await _inventory.ReceiveAsync(CompanyId, req.ItemId, req.WarehouseId, req.Quantity,
                    req.UnitCost, req.Date, MovementType.Adjustment, req.Reference, req.CostCentreId,
                    lotNumber: req.LotNumber, serialNumber: req.SerialNumber, expiryDate: req.ExpiryDate);
                return Ok(movement);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("movements/issue")]
        public async Task<IActionResult> Issue(IssueStockRequest req)
        {
            try
            {
                var movement = await _inventory.IssueAsync(CompanyId, req.ItemId, req.WarehouseId, req.Quantity,
                    req.Date, MovementType.Adjustment, req.Reference, req.CostCentreId,
                    lotNumber: req.LotNumber, serialNumber: req.SerialNumber);
                return Ok(movement);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }
    }
}
