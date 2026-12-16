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
    }
}
