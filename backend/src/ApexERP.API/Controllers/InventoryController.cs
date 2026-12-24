using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.API.Controllers
{
    public record ReceiveStockRequest(Guid ItemId, Guid? WarehouseId, decimal Quantity, decimal UnitCost, DateTime Date, string? Reference, Guid? CostCentreId);
    public record IssueStockRequest(Guid ItemId, Guid? WarehouseId, decimal Quantity, DateTime Date, string? Reference, Guid? CostCentreId);
    public record TransferStockRequest(Guid ItemId, Guid SourceWarehouseId, Guid DestinationWarehouseId, decimal Quantity, DateTime Date, string? Reference);
    public record AllocateOpeningStockRequest(Guid ItemId, Guid WarehouseId, decimal Quantity, DateTime OpeningDate, string EvidenceReference, decimal? FifoUnitCost);
    public record InventoryAccountingSettingsRequest(Guid GrniAccountId, Guid WipAccountId, Guid AdjustmentGainAccountId, Guid AdjustmentLossAccountId, Guid PurchasePriceVarianceAccountId);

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

        [HttpGet("items")]
        public async Task<IActionResult> GetItems() => Ok(await _db.InventoryItems.Where(i => i.CompanyId == CompanyId).ToListAsync());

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

        [HttpGet("warehouses/{warehouseId}/balances")]
        public async Task<IActionResult> GetWarehouseBalances(Guid warehouseId, CancellationToken ct)
        {
            if (!await _db.Warehouses.AnyAsync(w => w.Id == warehouseId && w.CompanyId == CompanyId, ct))
                return NotFound();

            var items = await _db.InventoryItems
                .Where(i => i.CompanyId == CompanyId && i.IsActive)
                .OrderBy(i => i.Sku).ToListAsync(ct);
            var movementBalances = await _db.InventoryMovements
                .Where(m => m.CompanyId == CompanyId && m.WarehouseId == warehouseId)
                .GroupBy(m => m.InventoryItemId)
                .Select(g => new { ItemId = g.Key, Quantity = g.Sum(m => m.Quantity) })
                .ToDictionaryAsync(x => x.ItemId, x => x.Quantity, ct);
            var companyMovementBalances = await _db.InventoryMovements
                .Where(m => m.CompanyId == CompanyId && m.WarehouseId != null)
                .GroupBy(m => m.InventoryItemId)
                .Select(g => new { ItemId = g.Key, Quantity = g.Sum(m => m.Quantity) })
                .ToDictionaryAsync(x => x.ItemId, x => x.Quantity, ct);
            var fifoValuations = await _db.InventoryCostLayers
                .Where(l => l.CompanyId == CompanyId && l.WarehouseId == warehouseId && l.RemainingQuantity > 0)
                .GroupBy(l => l.InventoryItemId)
                .Select(g => new
                {
                    ItemId = g.Key,
                    Quantity = g.Sum(l => l.RemainingQuantity),
                    Value = g.Sum(l => l.RemainingQuantity * l.UnitCost)
                }).ToDictionaryAsync(x => x.ItemId, ct);

            return Ok(items.Select(item =>
            {
                var quantity = movementBalances.TryGetValue(item.Id, out var onHand) ? onHand : 0m;
                var hasFifo = fifoValuations.TryGetValue(item.Id, out var fifo);
                var layerQuantity = hasFifo ? fifo!.Quantity : 0m;
                var value = item.ValuationMethod == ValuationMethod.FIFO
                    ? (hasFifo ? fifo!.Value : 0m)
                    : Math.Round(quantity * item.AverageCost, 6);
                var valuationException = item.ValuationMethod == ValuationMethod.FIFO
                    ? Math.Abs(quantity - layerQuantity) > 0.000001m
                    : quantity > 0m && item.AverageCost <= 0m;
                var recordedCompanyQuantity = companyMovementBalances.TryGetValue(item.Id, out var recorded) ? recorded : 0m;
                var unallocatedOpeningQuantity = item.QuantityOnHand - recordedCompanyQuantity;
                return new
                {
                    item.Id, item.Sku, item.Name, item.UnitOfMeasure, item.ValuationMethod,
                    QuantityOnHand = quantity, FifoLayerQuantity = item.ValuationMethod == ValuationMethod.FIFO ? layerQuantity : (decimal?)null,
                    item.AverageCost, InventoryValue = value, ValuationException = valuationException,
                    UnallocatedOpeningQuantity = unallocatedOpeningQuantity,
                    OpeningBalanceAllocationException = unallocatedOpeningQuantity < -0.000001m
                };
            }));
        }

        [HttpGet("items/{itemId}/movements")]
        public async Task<IActionResult> GetMovements(Guid itemId) =>
            Ok(await _db.InventoryMovements.Where(m => m.CompanyId == CompanyId && m.InventoryItemId == itemId)
                .OrderByDescending(m => m.MovementDate).ToListAsync());

        [HttpPost("movements/receive")]
        public async Task<IActionResult> Receive(ReceiveStockRequest req)
        {
            try
            {
                var movement = await _inventory.ReceiveAsync(CompanyId, req.ItemId, req.WarehouseId, req.Quantity,
                    req.UnitCost, req.Date, MovementType.Adjustment, req.Reference, req.CostCentreId);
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
                    req.Date, MovementType.Adjustment, req.Reference, req.CostCentreId);
                return Ok(movement);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("movements/transfer")]
        public async Task<IActionResult> Transfer(TransferStockRequest req, CancellationToken ct)
        {
            try
            {
                var result = await _inventory.TransferAsync(CompanyId, req.ItemId, req.SourceWarehouseId,
                    req.DestinationWarehouseId, req.Quantity, req.Date, req.Reference, ct);
                return Ok(new { outbound = result.Outbound, inbound = result.Inbound });
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("movements/allocate-opening")]
        public async Task<IActionResult> AllocateOpeningStock(AllocateOpeningStockRequest req, CancellationToken ct)
        {
            try
            {
                var movement = await _inventory.AllocateOpeningStockAsync(CompanyId, req.ItemId,
                    req.WarehouseId, req.Quantity, req.OpeningDate, req.EvidenceReference, req.FifoUnitCost, ct);
                return Ok(movement);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }
    }
}
