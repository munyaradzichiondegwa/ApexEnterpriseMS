using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.API.Controllers
{
    public record CreateBomLineRequest(Guid ComponentItemId, decimal QtyPerUnit, string UnitOfMeasure, decimal ScrapFactor, decimal? StandardUnitCost = null);
    public record CreateBomRequest(Guid FinishedItemId, DateTime EffectiveDate, decimal StandardBatchQty, List<CreateBomLineRequest> Lines);
    public record CreateWorkOrderRequest(Guid BomHeaderId, decimal QtyToProduce, DateTime? ScheduledStart, DateTime? ScheduledEnd, Guid? CostCentreId, Guid? ProjectId = null, Guid? WarehouseId = null, bool RequiresRouting = false);
    public record CompleteWorkOrderRequest(decimal QtyProduced, decimal LabourCost, decimal OverheadCost, DateTime Date);
    public record CreateWorkCentreRequest(string Code, string Name, decimal CapacityHoursPerDay,
        decimal LabourRatePerHour, decimal OverheadRatePerHour, Guid? CostCentreId);
    public record ScheduleRoutingOperationRequest(int Sequence, Guid WorkCentreId, string OperationName,
        decimal PlannedSetupHours, decimal PlannedRunHours, DateTime ScheduledStart, DateTime ScheduledEnd);
    public record StartRoutingOperationRequest(DateTime ActualStart);
    public record RescheduleRoutingOperationRequest(DateTime ScheduledStart, DateTime ScheduledEnd,
        decimal? PlannedSetupHours = null, decimal? PlannedRunHours = null);
    public record CompleteRoutingOperationRequest(decimal ActualHours, decimal ActualOutputQuantity, DateTime ActualEnd);
    public record RecordManufacturingInspectionRequest(Guid? OperationId, string InspectionType,
        decimal InspectedQuantity, decimal AcceptedQuantity, decimal RejectedQuantity, decimal ReworkQuantity,
        DateTime InspectionDate, string? EvidenceReference);
    public record PrepareManufacturingScrapRequest(decimal Quantity, string ReasonCode);
    public record PostManufacturingScrapRequest(DateTime PostingDate);
    public record PrepareManufacturingReworkRequest(Guid OperationId, decimal Quantity, decimal ReworkCost, string Reason);
    public record PostManufacturingReworkRequest(DateTime PostingDate);

    [Route("api/v1/manufacturing")]
    public class ManufacturingController : ApiControllerBase
    {
        private readonly ApexErpDbContext _db;
        private readonly ManufacturingService _mfg;
        private readonly AuditService _audit;

        public ManufacturingController(ApexErpDbContext db, ManufacturingService mfg, AuditService audit)
        {
            _db = db;
            _mfg = mfg;
            _audit = audit;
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
                string.IsNullOrWhiteSpace(l.UnitOfMeasure) || l.ScrapFactor < 0m ||
                (l.StandardUnitCost.HasValue && l.StandardUnitCost.Value <= 0m)))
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
                    ScrapFactor = l.ScrapFactor,
                    StandardUnitCost = l.StandardUnitCost ?? 0m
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
                if (bom.Lines.Any(l => l.QtyPerUnit <= 0m || l.ScrapFactor < 0m ||
                    (l.StandardUnitCost < 0m)))
                    return BadRequest(new { error = "The BOM contains an invalid component quantity, scrap factor or standard unit cost." });

                // Freeze material standards at BOM activation. An explicitly supplied standard
                // takes precedence; otherwise use the current inventory valuation as the roll-up basis.
                var components = await _db.InventoryItems.Where(i =>
                    i.CompanyId == CompanyId && itemIds.Contains(i.Id)).ToDictionaryAsync(i => i.Id, ct);
                foreach (var line in bom.Lines)
                {
                    if (line.StandardUnitCost == 0m)
                        line.StandardUnitCost = components[line.ComponentItemId].AverageCost;
                    if (line.StandardUnitCost < 0m)
                        return BadRequest(new { error = $"Component {components[line.ComponentItemId].Sku} has a negative standard cost." });
                }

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
            if (req.ScheduledStart.HasValue && req.ScheduledStart.Value.Date < bom.EffectiveDate.Date)
                return BadRequest(new { error = "The work-order schedule cannot precede the BOM effective date." });
            if (req.CostCentreId.HasValue && !await _db.CostCentres.AnyAsync(
                c => c.Id == req.CostCentreId.Value && c.CompanyId == CompanyId, ct))
                return BadRequest(new { error = "The selected cost centre does not belong to this company." });
            if (req.ProjectId.HasValue)
            {
                var project = await _db.Projects.FirstOrDefaultAsync(
                    p => p.Id == req.ProjectId.Value && p.CompanyId == CompanyId, ct);
                if (project == null)
                    return BadRequest(new { error = "The selected project does not belong to this company." });
                if (project.Status is not (ProjectStatus.Planning or ProjectStatus.Active))
                    return BadRequest(new { error = "A work order can only be planned against an open project." });
                if (project.CostCentreId.HasValue && project.CostCentreId != req.CostCentreId)
                    return BadRequest(new { error = "The work order cost centre must match the selected project's configured cost centre." });
                if (req.ScheduledStart.HasValue && req.ScheduledStart.Value.Date < project.StartDate.Date ||
                    req.ScheduledEnd.HasValue && project.EndDate.HasValue &&
                    req.ScheduledEnd.Value.Date > project.EndDate.Value.Date)
                    return BadRequest(new { error = "The work-order schedule must fall within the linked project's dates." });
                if (project.GrantId.HasValue && !await _db.Grants.AnyAsync(g =>
                    g.Id == project.GrantId.Value && g.CompanyId == CompanyId && g.Status == GrantStatus.Active, ct))
                    return BadRequest(new { error = "The linked project grant must remain active in this company." });
            }
            if (req.WarehouseId.HasValue && !await _db.Warehouses.AnyAsync(w =>
                w.Id == req.WarehouseId.Value && w.CompanyId == CompanyId && w.IsActive, ct))
                return BadRequest(new { error = "The selected production warehouse must be active and belong to this company." });

            var wo = await _db.InTransactionAsync(async token =>
            {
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
                    WarehouseId = req.WarehouseId,
                    ProjectId = req.ProjectId,
                    RequiresRouting = req.RequiresRouting,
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
                var wo = await _mfg.CompleteAsync(CompanyId, id, req.QtyProduced, req.LabourCost, req.OverheadCost, req.Date, ct, UserId);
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

        [HttpGet("work-centres")]
        public async Task<IActionResult> GetWorkCentres(CancellationToken ct) =>
            Ok(await _db.ManufacturingWorkCentres.Where(x => x.CompanyId == CompanyId)
                .OrderBy(x => x.Code).ToListAsync(ct));

        [HttpPost("work-centres")]
        public async Task<IActionResult> CreateWorkCentre(CreateWorkCentreRequest request, CancellationToken ct)
        {
            try
            {
                var centre = await _mfg.CreateWorkCentreAsync(CompanyId, request.Code, request.Name,
                    request.CapacityHoursPerDay, request.LabourRatePerHour, request.OverheadRatePerHour,
                    request.CostCentreId, ct);
                _audit.Record(CompanyId, UserId, "Manufacturing.WorkCentreCreated", "Manufacturing",
                    nameof(ManufacturingWorkCentre), centre.Id, before: null,
                    after: new { centre.Code, centre.CapacityHoursPerDay, centre.LabourRatePerHour, centre.OverheadRatePerHour });
                await _db.SaveChangesAsync(ct);
                return Ok(centre);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpGet("work-orders/{workOrderId:guid}/routing")]
        public async Task<IActionResult> GetRouting(Guid workOrderId, CancellationToken ct)
        {
            var operations = await _db.WorkOrderRoutingOperations.Where(x =>
                x.CompanyId == CompanyId && x.WorkOrderId == workOrderId).OrderBy(x => x.Sequence).ToListAsync(ct);
            return Ok(operations);
        }

        [HttpPost("work-orders/{workOrderId:guid}/routing")]
        public async Task<IActionResult> ScheduleOperation(Guid workOrderId,
            ScheduleRoutingOperationRequest request, CancellationToken ct)
        {
            try
            {
                var operation = await _mfg.ScheduleOperationAsync(CompanyId, workOrderId,
                    request.Sequence, request.WorkCentreId, request.OperationName,
                    request.PlannedSetupHours, request.PlannedRunHours,
                    request.ScheduledStart, request.ScheduledEnd, ct);
                _audit.Record(CompanyId, UserId, "Manufacturing.OperationScheduled", "Manufacturing",
                    nameof(WorkOrderRoutingOperation), operation.Id, before: null,
                    after: new { operation.WorkOrderId, operation.Sequence, operation.WorkCentreId,
                        operation.PlannedSetupHours, operation.PlannedRunHours, operation.Status });
                await _db.SaveChangesAsync(ct);
                return Ok(operation);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPut("routing-operations/{operationId:guid}/schedule")]
        public async Task<IActionResult> RescheduleOperation(Guid operationId,
            RescheduleRoutingOperationRequest request, CancellationToken ct)
        {
            try
            {
                var operation = await _mfg.RescheduleOperationAsync(CompanyId, operationId,
                    request.ScheduledStart, request.ScheduledEnd, ct,
                    request.PlannedSetupHours, request.PlannedRunHours);
                _audit.Record(CompanyId, UserId, "Manufacturing.OperationRescheduled", "Manufacturing",
                    nameof(WorkOrderRoutingOperation), operation.Id,
                    before: null,
                    after: new { operation.WorkOrderId, operation.Sequence, operation.ScheduledStart,
                        operation.ScheduledEnd, operation.Status });
                await _db.SaveChangesAsync(ct);
                return Ok(operation);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("routing-operations/{operationId:guid}/start")]
        public async Task<IActionResult> StartOperation(Guid operationId, StartRoutingOperationRequest request,
            CancellationToken ct)
        {
            try
            {
                var operation = await _mfg.StartOperationAsync(CompanyId, operationId, UserId, request.ActualStart, ct);
                _audit.Record(CompanyId, UserId, "Manufacturing.OperationStarted", "Manufacturing",
                    nameof(WorkOrderRoutingOperation), operation.Id, before: new { Status = "Planned" },
                    after: new { operation.Status, operation.OperatorId, operation.ActualStart });
                await _db.SaveChangesAsync(ct);
                return Ok(operation);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("routing-operations/{operationId:guid}/complete")]
        public async Task<IActionResult> CompleteOperation(Guid operationId,
            CompleteRoutingOperationRequest request, CancellationToken ct)
        {
            try
            {
                var operation = await _mfg.CompleteOperationAsync(CompanyId, operationId,
                    request.ActualHours, request.ActualOutputQuantity, request.ActualEnd, UserId, ct);
                _audit.Record(CompanyId, UserId, "Manufacturing.OperationCompleted", "Manufacturing",
                    nameof(WorkOrderRoutingOperation), operation.Id, before: new { Status = "InProgress" },
                    after: new { operation.Status, operation.ActualHours, operation.ActualOutputQuantity, operation.LabourCost,
                        operation.OverheadCost, operation.CompletedBy });
                await _db.SaveChangesAsync(ct);
                return Ok(operation);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpGet("work-orders/{workOrderId:guid}/inspections")]
        public async Task<IActionResult> GetInspections(Guid workOrderId, CancellationToken ct) =>
            Ok(await _db.ManufacturingInspections.Where(x =>
                x.CompanyId == CompanyId && x.WorkOrderId == workOrderId)
                .OrderBy(x => x.InspectionDate).ToListAsync(ct));

        [HttpPost("work-orders/{workOrderId:guid}/inspections")]
        public async Task<IActionResult> RecordInspection(Guid workOrderId,
            RecordManufacturingInspectionRequest request, CancellationToken ct)
        {
            try
            {
                var inspection = await _mfg.RecordInspectionAsync(CompanyId, workOrderId,
                    request.OperationId, request.InspectionType, request.InspectedQuantity,
                    request.AcceptedQuantity, request.RejectedQuantity, request.ReworkQuantity,
                    request.InspectionDate, UserId, request.EvidenceReference, ct);
                _audit.Record(CompanyId, UserId, "Manufacturing.InspectionRecorded", "Manufacturing",
                    nameof(ManufacturingInspection), inspection.Id, before: null,
                    after: new { inspection.WorkOrderId, inspection.InspectionType, inspection.InspectedQuantity,
                        inspection.AcceptedQuantity, inspection.RejectedQuantity, inspection.ReworkQuantity,
                        inspection.Result });
                await _db.SaveChangesAsync(ct);
                return Ok(inspection);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpGet("work-orders/{workOrderId:guid}/scrap")]
        public async Task<IActionResult> GetScrap(Guid workOrderId, CancellationToken ct) =>
            Ok(await _db.ManufacturingScrapRecords.Where(x =>
                x.CompanyId == CompanyId && x.WorkOrderId == workOrderId).OrderBy(x => x.CreatedAt).ToListAsync(ct));

        [HttpPost("work-orders/{workOrderId:guid}/scrap")]
        public async Task<IActionResult> PrepareScrap(Guid workOrderId,
            PrepareManufacturingScrapRequest request, CancellationToken ct)
        {
            try
            {
                var scrap = await _mfg.PrepareScrapAsync(CompanyId, workOrderId,
                    request.Quantity, request.ReasonCode, UserId, ct);
                _audit.Record(CompanyId, UserId, "Manufacturing.ScrapPrepared", "Manufacturing",
                    nameof(ManufacturingScrapRecord), scrap.Id, before: null,
                    after: new { scrap.WorkOrderId, scrap.Quantity, scrap.ScrapCost, scrap.ReasonCode });
                await _db.SaveChangesAsync(ct);
                return Ok(scrap);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("scrap/{scrapId:guid}/approve")]
        public async Task<IActionResult> ApproveScrap(Guid scrapId, CancellationToken ct)
        {
            try
            {
                var scrap = await _mfg.ApproveScrapAsync(CompanyId, scrapId, UserId, ct);
                _audit.Record(CompanyId, UserId, "Manufacturing.ScrapApproved", "Manufacturing",
                    nameof(ManufacturingScrapRecord), scrap.Id, before: new { Status = "Draft" },
                    after: new { scrap.Status, scrap.ApprovedBy });
                await _db.SaveChangesAsync(ct);
                return Ok(scrap);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("scrap/{scrapId:guid}/post")]
        public async Task<IActionResult> PostScrap(Guid scrapId, PostManufacturingScrapRequest request,
            CancellationToken ct)
        {
            try
            {
                var scrap = await _mfg.PostScrapAsync(CompanyId, scrapId, UserId, request.PostingDate, ct);
                _audit.Record(CompanyId, UserId, "Manufacturing.ScrapPosted", "Manufacturing",
                    nameof(ManufacturingScrapRecord), scrap.Id, before: new { Status = "Approved" },
                    after: new { scrap.Status, scrap.ScrapCost, scrap.JournalEntryId });
                await _db.SaveChangesAsync(ct);
                return Ok(scrap);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpGet("work-orders/{workOrderId:guid}/rework")]
        public async Task<IActionResult> GetRework(Guid workOrderId, CancellationToken ct) =>
            Ok(await _db.ManufacturingReworkRecords.Where(x =>
                x.CompanyId == CompanyId && x.WorkOrderId == workOrderId).OrderBy(x => x.CreatedAt).ToListAsync(ct));

        [HttpPost("work-orders/{workOrderId:guid}/rework")]
        public async Task<IActionResult> PrepareRework(Guid workOrderId,
            PrepareManufacturingReworkRequest request, CancellationToken ct)
        {
            try
            {
                var rework = await _mfg.PrepareReworkAsync(CompanyId, workOrderId,
                    request.OperationId, request.Quantity, request.ReworkCost, request.Reason, UserId, ct);
                _audit.Record(CompanyId, UserId, "Manufacturing.ReworkPrepared", "Manufacturing",
                    nameof(ManufacturingReworkRecord), rework.Id, before: null,
                    after: new { rework.WorkOrderId, rework.OperationId, rework.Quantity, rework.ReworkCost });
                await _db.SaveChangesAsync(ct);
                return Ok(rework);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("rework/{reworkId:guid}/approve")]
        public async Task<IActionResult> ApproveRework(Guid reworkId, CancellationToken ct)
        {
            try
            {
                var rework = await _mfg.ApproveReworkAsync(CompanyId, reworkId, UserId, ct);
                _audit.Record(CompanyId, UserId, "Manufacturing.ReworkApproved", "Manufacturing",
                    nameof(ManufacturingReworkRecord), rework.Id, before: new { Status = "Draft" },
                    after: new { rework.Status, rework.ApprovedBy });
                await _db.SaveChangesAsync(ct);
                return Ok(rework);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("rework/{reworkId:guid}/post")]
        public async Task<IActionResult> PostRework(Guid reworkId, PostManufacturingReworkRequest request,
            CancellationToken ct)
        {
            try
            {
                var rework = await _mfg.PostReworkAsync(CompanyId, reworkId, UserId, request.PostingDate, ct);
                _audit.Record(CompanyId, UserId, "Manufacturing.ReworkPosted", "Manufacturing",
                    nameof(ManufacturingReworkRecord), rework.Id, before: new { Status = "Approved" },
                    after: new { rework.Status, rework.ReworkCost, rework.JournalEntryId });
                await _db.SaveChangesAsync(ct);
                return Ok(rework);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpGet("work-orders/{workOrderId:guid}/variance")]
        public async Task<IActionResult> GetProductionVariance(Guid workOrderId, CancellationToken ct)
        {
            var variance = await _db.ManufacturingVariances.FirstOrDefaultAsync(x =>
                x.CompanyId == CompanyId && x.WorkOrderId == workOrderId, ct);
            return variance == null ? NotFound() : Ok(variance);
        }

    }
}