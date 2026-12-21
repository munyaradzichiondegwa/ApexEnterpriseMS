using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.API.Controllers
{
    public record CreateBomLineRequest(Guid ComponentItemId, decimal QtyPerUnit, string UnitOfMeasure, decimal ScrapFactor);
    public record CreateBomRequest(Guid FinishedItemId, DateTime EffectiveDate, decimal StandardBatchQty, List<CreateBomLineRequest> Lines);
    public record CreateWorkOrderRequest(Guid BomHeaderId, decimal QtyToProduce, DateTime? ScheduledStart, DateTime? ScheduledEnd, Guid? CostCentreId, Guid? ProjectId = null, Guid? WarehouseId = null);
    public record CompleteWorkOrderRequest(decimal QtyProduced, decimal LabourCost, decimal OverheadCost, DateTime Date);

    [Route("api/v1/manufacturing")]
    public class ManufacturingController : ApiControllerBase
    {
        private readonly ApexErpDbContext _db;
        private readonly ManufacturingService _mfg;

        public ManufacturingController(ApexErpDbContext db, ManufacturingService mfg)
        {
            _db = db;
            _mfg = mfg;
        }

        [HttpGet("boms")]
        public async Task<IActionResult> GetBoms() =>
            Ok(await _db.BomHeaders.Include(b => b.Lines).Where(b => b.CompanyId == CompanyId)
                .OrderByDescending(b => b.EffectiveDate).ToListAsync());

        [HttpPost("boms")]
        public async Task<IActionResult> CreateBom(CreateBomRequest req, CancellationToken ct)
        {
            if (req.Lines == null || req.Lines.Count == 0 || req.StandardBatchQty <= 0m || req.EffectiveDate == default)
                return BadRequest(new { error = "A BOM requires an effective date, positive standard batch quantity and at least one component line." });
            if (req.Lines.Any(l => l.ComponentItemId == Guid.Empty || l.QtyPerUnit <= 0m ||
                string.IsNullOrWhiteSpace(l.UnitOfMeasure) || l.ScrapFactor < 0m))
                return BadRequest(new { error = "Each BOM line requires an item, positive quantity, unit of measure and non-negative scrap factor." });
            if (req.Lines.GroupBy(l => l.ComponentItemId).Any(g => g.Count() > 1))
                return BadRequest(new { error = "A component item may appear only once in a BOM. Combine its quantities into one line." });
            if (req.Lines.Any(l => l.ComponentItemId == req.FinishedItemId))
                return BadRequest(new { error = "A finished good cannot be listed as its own direct component." });

            var finishedItem = await _db.InventoryItems.FirstOrDefaultAsync(
                i => i.Id == req.FinishedItemId && i.CompanyId == CompanyId && i.IsActive, ct);
            if (finishedItem == null)
                return BadRequest(new { error = "The finished-good item must be active and belong to this company." });

            var componentIds = req.Lines.Select(l => l.ComponentItemId).ToList();
            var componentCount = await _db.InventoryItems.CountAsync(
                i => i.CompanyId == CompanyId && i.IsActive && componentIds.Contains(i.Id), ct);
            if (componentCount != componentIds.Count)
                return BadRequest(new { error = "Every BOM component must be active and belong to this company." });

            var bom = new BomHeader
            {
                CompanyId = CompanyId,
                FinishedItemId = finishedItem.Id,
                EffectiveDate = req.EffectiveDate,
                StandardBatchQty = req.StandardBatchQty,
                Status = BomStatus.Draft,
                Lines = req.Lines.Select(l => new BomLine
                {
                    ComponentItemId = l.ComponentItemId,
                    QtyPerUnit = l.QtyPerUnit,
                    UnitOfMeasure = l.UnitOfMeasure.Trim(),
                    ScrapFactor = l.ScrapFactor
                }).ToList()
            };

            await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"bom-version:{CompanyId:N}:{finishedItem.Id:N}", token);
                var latestVersion = await _db.BomHeaders
                    .Where(b => b.CompanyId == CompanyId && b.FinishedItemId == finishedItem.Id)
                    .MaxAsync(b => (int?)b.Version, token) ?? 0;
                bom.Version = latestVersion + 1;
                finishedItem.IsManufactured = true;
                _db.BomHeaders.Add(bom);
                await _db.SaveChangesAsync(token);
            }, ct);
            return Ok(bom);
        }

        [HttpPost("boms/{id}/activate")]
        public async Task<IActionResult> ActivateBom(Guid id, CancellationToken ct)
        {
            try
            {
                var bom = await _db.BomHeaders.Include(b => b.Lines)
                    .FirstOrDefaultAsync(b => b.Id == id && b.CompanyId == CompanyId, ct);
                if (bom == null) return NotFound();
                if (bom.Status == BomStatus.Active) return Ok(bom);
                if (bom.Status != BomStatus.Draft)
                    return BadRequest(new { error = "Only a draft BOM can be activated." });
                if (bom.StandardBatchQty <= 0m || bom.Lines.Count == 0)
                    return BadRequest(new { error = "A BOM requires a positive batch quantity and at least one component." });

                var itemIds = bom.Lines.Select(l => l.ComponentItemId).Append(bom.FinishedItemId).Distinct().ToList();
                var activeCount = await _db.InventoryItems.CountAsync(
                    i => i.CompanyId == CompanyId && i.IsActive && itemIds.Contains(i.Id), ct);
                if (activeCount != itemIds.Count)
                    return BadRequest(new { error = "The finished good and every component must remain active in this company." });
                if (bom.Lines.Any(l => l.QtyPerUnit <= 0m || l.ScrapFactor < 0m))
                    return BadRequest(new { error = "The BOM contains an invalid component quantity or scrap factor." });

                bom.Status = BomStatus.Active;
                await _db.SaveChangesAsync(ct);
                return Ok(bom);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpGet("boms/{id}/standard-cost")]
        public async Task<IActionResult> GetStandardCost(Guid id, CancellationToken ct)
        {
            try { return Ok(new { unitCost = await _mfg.CalculateStandardUnitCostAsync(CompanyId, id, ct) }); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpGet("work-orders")]
        public async Task<IActionResult> GetWorkOrders() =>
            Ok(await _db.WorkOrders.Where(w => w.CompanyId == CompanyId)
                .OrderByDescending(w => w.CreatedAt).ToListAsync());

        [HttpPost("work-orders")]
        public async Task<IActionResult> CreateWorkOrder(CreateWorkOrderRequest req, CancellationToken ct)
        {
            if (req.QtyToProduce <= 0m)
                return BadRequest(new { error = "The planned production quantity must be greater than zero." });
            if (req.ScheduledStart.HasValue && req.ScheduledEnd.HasValue &&
                req.ScheduledEnd.Value.Date < req.ScheduledStart.Value.Date)
                return BadRequest(new { error = "The scheduled end date cannot precede the scheduled start date." });

            var bom = await _db.BomHeaders.FirstOrDefaultAsync(
                b => b.Id == req.BomHeaderId && b.CompanyId == CompanyId && b.Status == BomStatus.Active, ct);
            if (bom == null)
                return BadRequest(new { error = "Select an active bill of materials belonging to this company." });
            if (req.CostCentreId.HasValue && !await _db.CostCentres.AnyAsync(
                c => c.Id == req.CostCentreId.Value && c.CompanyId == CompanyId, ct))
                return BadRequest(new { error = "The selected cost centre does not belong to this company." });
            if (req.WarehouseId.HasValue && !await _db.Warehouses.AnyAsync(
                w => w.Id == req.WarehouseId.Value && w.CompanyId == CompanyId && w.IsActive, ct))
                return BadRequest(new { error = "Select an active warehouse belonging to this company." });
            if (req.ProjectId.HasValue)
            {
                var project = await _db.Projects.FirstOrDefaultAsync(
                    p => p.Id == req.ProjectId.Value && p.CompanyId == CompanyId, ct);
                if (project == null)
                    return BadRequest(new { error = "The selected project does not belong to this company." });
                if (project.Status is not (ProjectStatus.Planning or ProjectStatus.Active))
                    return Conflict(new { error = "A work order cannot be created for a completed or on-hold project." });
                if (project.CostCentreId.HasValue && project.CostCentreId != req.CostCentreId)
                    return BadRequest(new { error = "The work order cost centre must match the selected project's configured cost centre." });
            }

            var wo = await _db.InTransactionAsync(async token =>
            {
                if (req.ProjectId.HasValue)
                {
                    await _db.AcquireTransactionLockAsync($"project:closeout:{CompanyId:N}:{req.ProjectId.Value:N}", token);
                    var lockedProject = await _db.Projects.FirstOrDefaultAsync(p =>
                        p.Id == req.ProjectId.Value && p.CompanyId == CompanyId, token);
                    if (lockedProject == null || lockedProject.Status is not (ProjectStatus.Planning or ProjectStatus.Active))
                        throw new InvalidOperationException("A work order cannot be created for a missing, completed or on-hold project.");
                    if ((req.ScheduledStart.HasValue && req.ScheduledStart.Value.Date < lockedProject.StartDate.Date) ||
                        (req.ScheduledEnd.HasValue && lockedProject.EndDate.HasValue && req.ScheduledEnd.Value.Date > lockedProject.EndDate.Value.Date))
                        throw new InvalidOperationException("The work-order schedule must remain within the linked project dates.");
                }
                var prefix = $"WO-{DateTime.UtcNow:yyyy}-";
                await _db.AcquireTransactionLockAsync($"docno:{CompanyId:N}:{prefix}", token);
                var count = await _db.WorkOrders.IgnoreQueryFilters()
                    .CountAsync(w => w.CompanyId == CompanyId && w.WoNo.StartsWith(prefix), token);
                var created = new WorkOrder
                {
                    CompanyId = CompanyId,
                    WoNo = $"{prefix}{(count + 1):D5}",
                    BomHeaderId = bom.Id,
                    QtyToProduce = req.QtyToProduce,
                    ScheduledStart = req.ScheduledStart,
                    ScheduledEnd = req.ScheduledEnd,
                    CostCentreId = req.CostCentreId,
                    ProjectId = req.ProjectId,
                    WarehouseId = req.WarehouseId,
                    Status = WorkOrderStatus.Draft
                };
                _db.WorkOrders.Add(created);
                await _db.SaveChangesAsync(token);
                return created;
            }, ct);
            return Ok(wo);
        }

        [HttpPost("work-orders/{id}/release")]
        public async Task<IActionResult> ReleaseWorkOrder(Guid id, CancellationToken ct)
        {
            try
            {
                var wo = await _mfg.ReleaseAsync(CompanyId, id, DateTime.UtcNow, ct);
                return Ok(wo);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("work-orders/{id}/complete")]
        public async Task<IActionResult> CompleteWorkOrder(Guid id, CompleteWorkOrderRequest req, CancellationToken ct)
        {
            try
            {
                var wo = await _mfg.CompleteAsync(CompanyId, id, req.QtyProduced, req.LabourCost, req.OverheadCost, req.Date, ct);
                return Ok(wo);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpGet("work-orders/{id}/wip-reconciliation")]
        public async Task<IActionResult> GetWorkOrderWipReconciliation(Guid id, CancellationToken ct)
        {
            try { return Ok(await _mfg.GetWipReconciliationAsync(CompanyId, id, ct)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }
    }
}