using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services
{
    public sealed record WorkOrderWipReconciliation(
        Guid WorkOrderId, string WorkOrderNumber, string WorkOrderStatus, string Currency,
        decimal MaterialIssues, decimal LabourAbsorbed, decimal OverheadAbsorbed,
        decimal FinishedGoodsReceived, decimal ExpectedWip, decimal LedgerWip,
        decimal Variance, bool Reconciled, IReadOnlyList<string> Exceptions);
    /// <summary>
    /// Manufacturing lifecycle: validate and cost BOMs, atomically issue all required components
    /// when a work order is released, and atomically receive finished goods at actual production cost.
    /// </summary>
    public class ManufacturingService
    {
        private readonly ApexErpDbContext _db;
        private readonly InventoryService _inventory;
        private readonly GlPostingService _gl;

        public ManufacturingService(ApexErpDbContext db, InventoryService inventory, GlPostingService gl)
        {
            _db = db;
            _inventory = inventory;
            _gl = gl;
        }

        public async Task<ManufacturingWorkCentre> CreateWorkCentreAsync(Guid companyId, string code,
            string name, decimal capacityHoursPerDay, decimal labourRatePerHour,
            decimal overheadRatePerHour, Guid? costCentreId, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(name) ||
                capacityHoursPerDay <= 0m || labourRatePerHour < 0m || overheadRatePerHour < 0m)
                throw new InvalidOperationException("A work centre requires a code, name, positive daily capacity and non-negative labour/overhead rates.");
            return await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                var normalizedCode = code.Trim().ToUpperInvariant();
                if (await _db.ManufacturingWorkCentres.AnyAsync(x =>
                    x.CompanyId == companyId && x.Code == normalizedCode, token))
                    throw new InvalidOperationException("A work centre with this code already exists in the company.");
                if (costCentreId.HasValue && !await _db.CostCentres.AnyAsync(x =>
                    x.Id == costCentreId.Value && x.CompanyId == companyId && x.IsActive, token))
                    throw new InvalidOperationException("The work-centre cost centre is not active in this company.");
                var centre = new ManufacturingWorkCentre
                {
                    CompanyId = companyId, Code = normalizedCode, Name = name.Trim(),
                    CapacityHoursPerDay = capacityHoursPerDay, LabourRatePerHour = labourRatePerHour,
                    OverheadRatePerHour = overheadRatePerHour, CostCentreId = costCentreId, IsActive = true
                };
                _db.ManufacturingWorkCentres.Add(centre);
                await _db.SaveChangesAsync(token);
                return centre;
            }, ct);
        }

        public async Task<WorkOrderRoutingOperation> ScheduleOperationAsync(Guid companyId, Guid workOrderId,
            int sequence, Guid workCentreId, string operationName, decimal plannedSetupHours,
            decimal plannedRunHours, DateTime scheduledStart, DateTime scheduledEnd,
            CancellationToken ct = default)
        {
            if (sequence <= 0 || string.IsNullOrWhiteSpace(operationName) ||
                plannedSetupHours < 0m || plannedRunHours < 0m ||
                plannedSetupHours + plannedRunHours <= 0m || scheduledStart == default || scheduledEnd == default ||
                scheduledEnd < scheduledStart)
                throw new InvalidOperationException("A routing operation requires a sequence, name, positive planned hours and valid schedule dates.");
            return await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync("manufacturing:work-order:" + companyId.ToString("N") + ":" + workOrderId.ToString("N"), token);
                var wo = await _db.WorkOrders.FirstOrDefaultAsync(x =>
                    x.Id == workOrderId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Work order not found.");
                if (wo.Status != WorkOrderStatus.Draft)
                    throw new InvalidOperationException("Routing can only be scheduled while the work order is draft.");
                if (wo.ScheduledStart.HasValue && scheduledStart.Date < wo.ScheduledStart.Value.Date ||
                    wo.ScheduledEnd.HasValue && scheduledEnd.Date > wo.ScheduledEnd.Value.Date)
                    throw new InvalidOperationException("The operation schedule must fall within the approved work-order window.");
                await _db.AcquireTransactionLockAsync("manufacturing:work-centre:" + companyId.ToString("N") + ":" + workCentreId.ToString("N"), token);
                var centre = await _db.ManufacturingWorkCentres.FirstOrDefaultAsync(x =>
                    x.Id == workCentreId && x.CompanyId == companyId && x.IsActive, token)
                    ?? throw new InvalidOperationException("The selected work centre is not active in this company.");
                if (await _db.WorkOrderRoutingOperations.AnyAsync(x =>
                    x.CompanyId == companyId && x.WorkOrderId == workOrderId && x.Sequence == sequence, token))
                    throw new InvalidOperationException("The work order already has an operation at this routing sequence.");
                var earlierOperations = await _db.WorkOrderRoutingOperations.Where(x =>
                    x.CompanyId == companyId && x.WorkOrderId == workOrderId && x.Sequence < sequence)
                    .ToListAsync(token);
                var laterOperations = await _db.WorkOrderRoutingOperations.Where(x =>
                    x.CompanyId == companyId && x.WorkOrderId == workOrderId && x.Sequence > sequence)
                    .ToListAsync(token);
                if (earlierOperations.Any(x => x.ScheduledEnd > scheduledStart) ||
                    laterOperations.Any(x => scheduledEnd > x.ScheduledStart))
                    throw new InvalidOperationException("Routing operation schedules must follow the approved operation sequence without overlap.");

                var newDays = (scheduledEnd.Date - scheduledStart.Date).Days + 1;
                var newHoursPerDay = (plannedSetupHours + plannedRunHours) / newDays;
                // Serialize every centre/day reservation before reading current bookings. A
                // work-order lock alone cannot prevent two different orders overbooking one centre.
                for (var day = scheduledStart.Date; day <= scheduledEnd.Date; day = day.AddDays(1))
                    await _db.AcquireTransactionLockAsync("manufacturing:capacity:" + companyId.ToString("N") +
                        ":" + workCentreId.ToString("N") + ":" + day.ToString("yyyyMMdd"), token);

                var existing = await _db.WorkOrderRoutingOperations.Where(x =>
                    x.CompanyId == companyId && x.WorkCentreId == workCentreId &&
                    (x.Status == "Planned" || x.Status == "InProgress" || x.Status == "Completed") &&
                    x.ScheduledStart.Date <= scheduledEnd.Date && x.ScheduledEnd.Date >= scheduledStart.Date)
                    .ToListAsync(token);
                for (var day = scheduledStart.Date; day <= scheduledEnd.Date; day = day.AddDays(1))
                {
                    var booked = existing.Where(x => x.ScheduledStart.Date <= day && x.ScheduledEnd.Date >= day)
                        .Sum(x => (x.PlannedSetupHours + x.PlannedRunHours) /
                            ((x.ScheduledEnd.Date - x.ScheduledStart.Date).Days + 1));
                    if (booked + newHoursPerDay > centre.CapacityHoursPerDay + 0.000001m)
                        throw new InvalidOperationException("The work centre is over capacity on " + day.ToString("yyyy-MM-dd") + "; revise the operation schedule.");
                }

                var operation = new WorkOrderRoutingOperation
                {
                    CompanyId = companyId, WorkOrderId = workOrderId, Sequence = sequence,
                    WorkCentreId = workCentreId, OperationName = operationName.Trim(),
                    PlannedSetupHours = plannedSetupHours, PlannedRunHours = plannedRunHours,
                    StandardLabourRatePerHour = centre.LabourRatePerHour,
                    StandardOverheadRatePerHour = centre.OverheadRatePerHour,
                    ScheduledStart = scheduledStart, ScheduledEnd = scheduledEnd, Status = "Planned"
                };
                _db.WorkOrderRoutingOperations.Add(operation);
                wo.RequiresRouting = true;
                if (!wo.ScheduledStart.HasValue || scheduledStart < wo.ScheduledStart.Value) wo.ScheduledStart = scheduledStart;
                if (!wo.ScheduledEnd.HasValue || scheduledEnd > wo.ScheduledEnd.Value) wo.ScheduledEnd = scheduledEnd;
                await _db.SaveChangesAsync(token);
                return operation;
            }, ct);
        }

        /// <summary>
        /// Replans an uncompleted operation without releasing its existing capacity reservation
        /// until the replacement schedule has passed the same serialized centre/day capacity checks.
        /// This is also the controlled recovery path when an in-progress operation is forecast to overrun.
        /// </summary>
        public async Task<WorkOrderRoutingOperation> RescheduleOperationAsync(Guid companyId, Guid operationId,
            DateTime scheduledStart, DateTime scheduledEnd, CancellationToken ct = default,
            decimal? plannedSetupHours = null, decimal? plannedRunHours = null)
        {
            if (scheduledStart == default || scheduledEnd == default || scheduledEnd < scheduledStart)
                throw new InvalidOperationException("A revised operation schedule requires valid start and end dates.");

            return await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                var operation = await _db.WorkOrderRoutingOperations.FirstOrDefaultAsync(x =>
                    x.Id == operationId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Work-order routing operation not found.");
                await _db.AcquireTransactionLockAsync("manufacturing:work-order:" + companyId.ToString("N") +
                    ":" + operation.WorkOrderId.ToString("N"), token);
                await _db.Entry(operation).ReloadAsync(token);

                if (operation.Status is not ("Planned" or "InProgress"))
                    throw new InvalidOperationException("Only planned or in-progress operations may be rescheduled.");
                var revisedSetupHours = plannedSetupHours ?? operation.PlannedSetupHours;
                var revisedRunHours = plannedRunHours ?? operation.PlannedRunHours;
                if (revisedSetupHours < 0m || revisedRunHours < 0m || revisedSetupHours + revisedRunHours <= 0m)
                    throw new InvalidOperationException("Rescheduled setup and run hours must be non-negative and have a positive total.");
                if (operation.ActualHours > revisedSetupHours + revisedRunHours + 0.0001m)
                    throw new InvalidOperationException("Rescheduled planned hours cannot be lower than actual hours already recorded for the operation.");
                var wo = await _db.WorkOrders.FirstOrDefaultAsync(x =>
                    x.Id == operation.WorkOrderId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Work order not found.");
                if (wo.Status is not (WorkOrderStatus.Draft or WorkOrderStatus.InProgress))
                    throw new InvalidOperationException("Only draft or in-progress work orders may be rescheduled.");
                if (wo.ActualStart.HasValue && scheduledEnd.Date < wo.ActualStart.Value.Date)
                    throw new InvalidOperationException("The revised operation schedule cannot end before production actually started.");
                if (operation.ActualStart.HasValue && scheduledStart.Date > operation.ActualStart.Value.Date)
                    throw new InvalidOperationException("The revised scheduled start cannot move after the operation's actual start.");

                var earlier = await _db.WorkOrderRoutingOperations.Where(x =>
                    x.CompanyId == companyId && x.WorkOrderId == wo.Id &&
                    x.Id != operation.Id && x.Sequence < operation.Sequence).ToListAsync(token);
                var later = await _db.WorkOrderRoutingOperations.Where(x =>
                    x.CompanyId == companyId && x.WorkOrderId == wo.Id &&
                    x.Id != operation.Id && x.Sequence > operation.Sequence).ToListAsync(token);
                if (earlier.Any(x => x.ScheduledEnd > scheduledStart) ||
                    later.Any(x => scheduledEnd > x.ScheduledStart))
                    throw new InvalidOperationException("The revised schedule would overlap or reverse the approved routing sequence.");

                await _db.AcquireTransactionLockAsync("manufacturing:work-centre:" +
                    companyId.ToString("N") + ":" + operation.WorkCentreId.ToString("N"), token);
                var centre = await _db.ManufacturingWorkCentres.FirstOrDefaultAsync(x =>
                    x.Id == operation.WorkCentreId && x.CompanyId == companyId && x.IsActive, token)
                    ?? throw new InvalidOperationException("The operation work centre is not active in this company.");

                for (var day = scheduledStart.Date; day <= scheduledEnd.Date; day = day.AddDays(1))
                    await _db.AcquireTransactionLockAsync("manufacturing:capacity:" + companyId.ToString("N") +
                        ":" + operation.WorkCentreId.ToString("N") + ":" + day.ToString("yyyyMMdd"), token);

                var existing = await _db.WorkOrderRoutingOperations.Where(x =>
                    x.CompanyId == companyId && x.Id != operation.Id &&
                    x.WorkCentreId == operation.WorkCentreId &&
                    (x.Status == "Planned" || x.Status == "InProgress" || x.Status == "Completed") &&
                    x.ScheduledStart.Date <= scheduledEnd.Date && x.ScheduledEnd.Date >= scheduledStart.Date)
                    .ToListAsync(token);
                var days = (scheduledEnd.Date - scheduledStart.Date).Days + 1;
                var revisedHoursPerDay = (revisedSetupHours + revisedRunHours) / days;
                for (var day = scheduledStart.Date; day <= scheduledEnd.Date; day = day.AddDays(1))
                {
                    var booked = existing.Where(x => x.ScheduledStart.Date <= day && x.ScheduledEnd.Date >= day)
                        .Sum(x => (x.PlannedSetupHours + x.PlannedRunHours) /
                            ((x.ScheduledEnd.Date - x.ScheduledStart.Date).Days + 1));
                    if (booked + revisedHoursPerDay > centre.CapacityHoursPerDay + 0.000001m)
                        throw new InvalidOperationException("The work centre is over capacity on " +
                            day.ToString("yyyy-MM-dd") + "; the revised schedule was not saved.");
                }

                operation.ScheduledStart = scheduledStart;
                operation.ScheduledEnd = scheduledEnd;
                operation.PlannedSetupHours = revisedSetupHours;
                operation.PlannedRunHours = revisedRunHours;
                var route = await _db.WorkOrderRoutingOperations.Where(x =>
                    x.CompanyId == companyId && x.WorkOrderId == wo.Id).ToListAsync(token);
                wo.ScheduledStart = route.Min(x => (DateTime?)x.ScheduledStart);
                wo.ScheduledEnd = route.Max(x => (DateTime?)x.ScheduledEnd);
                await _db.SaveChangesAsync(token);
                return operation;
            }, ct);
        }

        public async Task<WorkOrderRoutingOperation> StartOperationAsync(Guid companyId, Guid operationId,
            Guid operatorId, DateTime actualStart, CancellationToken ct = default)
        {
            if (operatorId == Guid.Empty || actualStart == default)
                throw new InvalidOperationException("An operator and actual start date are required.");
            return await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                var operation = await _db.WorkOrderRoutingOperations.FirstOrDefaultAsync(x =>
                    x.Id == operationId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Work-order routing operation not found.");
                await _db.AcquireTransactionLockAsync("manufacturing:work-order:" + companyId.ToString("N") + ":" + operation.WorkOrderId.ToString("N"), token);
                // The entity was loaded before the lock; refresh after waiting for concurrent transitions.
                await _db.Entry(operation).ReloadAsync(token);
                var wo = await _db.WorkOrders.FirstOrDefaultAsync(x =>
                    x.Id == operation.WorkOrderId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Work order not found.");
                if (wo.Status != WorkOrderStatus.InProgress || operation.Status != "Planned")
                    throw new InvalidOperationException("Only a planned operation on an in-progress work order can start.");
                var previous = await _db.WorkOrderRoutingOperations.Where(x =>
                    x.CompanyId == companyId && x.WorkOrderId == wo.Id && x.Sequence < operation.Sequence)
                    .ToListAsync(token);
                if (previous.Any(x => x.Status != "Completed"))
                    throw new InvalidOperationException("Routing operations must be completed in sequence.");
                if (actualStart.Date < operation.ScheduledStart.Date)
                    throw new InvalidOperationException("An operation cannot start before its scheduled start date.");
                if (actualStart.Date > operation.ScheduledEnd.Date)
                    throw new InvalidOperationException("An operation cannot start after its scheduled end date; revise the approved routing schedule first.");
                operation.OperatorId = operatorId;
                operation.ActualStart = actualStart;
                operation.Status = "InProgress";
                await _db.SaveChangesAsync(token);
                return operation;
            }, ct);
        }

        public async Task<WorkOrderRoutingOperation> CompleteOperationAsync(Guid companyId, Guid operationId,
            decimal actualHours, decimal actualOutputQuantity, DateTime actualEnd, Guid completedBy, CancellationToken ct = default)
        {
            if (actualHours <= 0m || actualOutputQuantity <= 0m || actualEnd == default || completedBy == Guid.Empty)
                throw new InvalidOperationException("Operation completion requires positive actual hours, an end date and a completing user.");
            return await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                var operation = await _db.WorkOrderRoutingOperations.FirstOrDefaultAsync(x =>
                    x.Id == operationId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Work-order routing operation not found.");
                await _db.AcquireTransactionLockAsync("manufacturing:work-order:" + companyId.ToString("N") + ":" + operation.WorkOrderId.ToString("N"), token);
                // The entity was loaded before the lock; refresh after waiting for concurrent transitions.
                await _db.Entry(operation).ReloadAsync(token);
                if (operation.Status != "InProgress" || !operation.ActualStart.HasValue ||
                    operation.OperatorId == completedBy || actualEnd < operation.ActualStart.Value)
                    throw new InvalidOperationException("Only an in-progress operation may be completed by a user other than its operator.");
                if (!await _db.WorkOrders.AnyAsync(x =>
                    x.Id == operation.WorkOrderId && x.CompanyId == companyId &&
                    x.Status == WorkOrderStatus.InProgress, token))
                    throw new InvalidOperationException("The routing operation's work order is no longer in progress.");
                var wo = await _db.WorkOrders.FirstOrDefaultAsync(x =>
                    x.Id == operation.WorkOrderId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Work order not found.");
                var precedingOperations = await _db.WorkOrderRoutingOperations.Where(x =>
                    x.CompanyId == companyId && x.WorkOrderId == wo.Id &&
                    x.Sequence < operation.Sequence).OrderBy(x => x.Sequence).ToListAsync(token);
                if (precedingOperations.Any(x => x.Status != "Completed"))
                    throw new InvalidOperationException("A routing operation cannot report output before every preceding operation is completed.");
                var expectedOutput = precedingOperations.Count == 0
                    ? wo.QtyToProduce : precedingOperations[^1].ActualOutputQuantity;
                if (expectedOutput <= 0m || Math.Abs(actualOutputQuantity - expectedOutput) > 0.000001m)
                    throw new InvalidOperationException("Operation output quantity must reconcile to the released quantity or the immediately preceding operation output. Record rejected or rework quantities through the inspection disposition workflow after confirming the full physical stage output.");

                if (actualEnd.Date > operation.ScheduledEnd.Date)
                    throw new InvalidOperationException("An operation cannot complete after its scheduled end date; revise the approved routing schedule first.");
                var plannedHours = operation.PlannedSetupHours + operation.PlannedRunHours;
                if (actualHours > plannedHours + 0.000001m)
                    throw new InvalidOperationException("Actual operation hours exceed the approved capacity reservation; reschedule the in-progress operation before recording completion.");
                var centre = await _db.ManufacturingWorkCentres.FirstOrDefaultAsync(x =>
                    x.Id == operation.WorkCentreId && x.CompanyId == companyId && x.IsActive, token)
                    ?? throw new InvalidOperationException("The operation work centre is no longer active.");
                operation.ActualHours = actualHours;
                operation.ActualOutputQuantity = actualOutputQuantity;
                operation.LabourCost = Math.Round(actualHours * centre.LabourRatePerHour, 6);
                operation.OverheadCost = Math.Round(actualHours * centre.OverheadRatePerHour, 6);
                operation.ActualEnd = actualEnd;
                operation.CompletedBy = completedBy;
                operation.Status = "Completed";
                var completedOperations = await _db.WorkOrderRoutingOperations.Where(x =>
                    x.CompanyId == companyId && x.WorkOrderId == wo.Id).ToListAsync(token);
                wo.TotalLabourCost = completedOperations.Sum(x => x.LabourCost);
                wo.TotalOverheadCost = completedOperations.Sum(x => x.OverheadCost);
                await _db.SaveChangesAsync(token);
                return operation;
            }, ct);
        }

        public async Task<ManufacturingInspection> RecordInspectionAsync(Guid companyId, Guid workOrderId,
            Guid? operationId, string inspectionType, decimal inspectedQuantity, decimal acceptedQuantity,
            decimal rejectedQuantity, decimal reworkQuantity, DateTime inspectionDate, Guid inspectorId,
            string? evidenceReference, CancellationToken ct = default)
        {
            var type = (inspectionType ?? string.Empty).Trim();
            if (type is not ("InProcess" or "Reinspection" or "Final") || inspectedQuantity <= 0m ||
                acceptedQuantity < 0m || rejectedQuantity < 0m || reworkQuantity < 0m ||
                Math.Abs(acceptedQuantity + rejectedQuantity + reworkQuantity - inspectedQuantity) > 0.000001m ||
                inspectionDate == default || inspectorId == Guid.Empty ||
                string.IsNullOrWhiteSpace(evidenceReference))
                throw new InvalidOperationException("Inspection quantities must reconcile exactly and include a valid inspection type, date, inspector and evidence reference.");
            return await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync("manufacturing:work-order:" + companyId.ToString("N") + ":" + workOrderId.ToString("N"), token);
                var wo = await _db.WorkOrders.FirstOrDefaultAsync(x =>
                    x.Id == workOrderId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Work order not found.");
                if (wo.Status != WorkOrderStatus.InProgress || !wo.RequiresRouting)
                    throw new InvalidOperationException("Inspections require an in-progress routed work order.");
                if (inspectedQuantity > wo.QtyToProduce || (wo.ActualStart.HasValue && inspectionDate.Date < wo.ActualStart.Value.Date))
                    throw new InvalidOperationException("Inspection quantity or date falls outside the released work order.");
                if (type is ("InProcess" or "Reinspection") && !operationId.HasValue)
                    throw new InvalidOperationException("An in-process inspection must identify the completed routing operation being inspected.");
                // A final disposition freezes the batch. Later operation inspections would
                // invalidate the quantities already approved for scrap and completion.
                if (type != "Final" && await _db.ManufacturingInspections.AnyAsync(x =>
                    x.CompanyId == companyId && x.WorkOrderId == workOrderId &&
                    x.InspectionType == "Final", token))
                    throw new InvalidOperationException("No further operation inspection is permitted after final disposition.");

                // The current execution model records one controlled inspection disposition per
                // operation and one final batch inspection. Repeated records would otherwise
                // allow the same physical units to be counted as accepted/rejected more than once.
                if (type == "InProcess" && await _db.ManufacturingInspections.AnyAsync(x =>
                    x.CompanyId == companyId && x.WorkOrderId == workOrderId &&
                    x.OperationId == operationId && x.InspectionType == "InProcess", token))
                    throw new InvalidOperationException("This routing operation already has an in-process inspection. Resolve its recorded rework disposition before proceeding; duplicate inspection rounds are not supported.");
                if (type == "Reinspection")
                {
                    if (reworkQuantity != 0m || await _db.ManufacturingInspections.AnyAsync(x =>
                        x.CompanyId == companyId && x.WorkOrderId == workOrderId &&
                        (x.InspectionType == "Final" || (x.InspectionType == "Reinspection" && x.OperationId == operationId)), token))
                        throw new InvalidOperationException("Reinspection must be terminal and unique for the operation, before final inspection.");
                    var original = await _db.ManufacturingInspections.FirstOrDefaultAsync(x =>
                        x.CompanyId == companyId && x.WorkOrderId == workOrderId &&
                        x.OperationId == operationId && x.InspectionType == "InProcess", token)
                        ?? throw new InvalidOperationException("Reinspection requires an original in-process inspection.");
                    var records = await _db.ManufacturingReworkRecords.Where(x =>
                        x.CompanyId == companyId && x.WorkOrderId == workOrderId &&
                        x.OperationId == operationId && x.Status != "Rejected").ToListAsync(token);
                    var journalIds = records.Where(x => x.JournalEntryId.HasValue)
                        .Select(x => x.JournalEntryId!.Value).Distinct().ToList();
                    var journals = await _db.JournalEntries.AsNoTracking().Where(x =>
                        x.CompanyId == companyId && journalIds.Contains(x.Id)).ToListAsync(token);
                    if (records.Any(x => !x.JournalEntryId.HasValue) ||
                        journals.Count != journalIds.Count ||
                        journals.Any(x => x.Status != JournalStatus.Posted || x.Source != JournalSource.Manufacturing ||
                            x.EntryDate.Date > inspectionDate.Date))
                        throw new InvalidOperationException("Reinspection cannot precede the posted manufacturing rework journals.");
                    if (original.ReworkQuantity <= 0m || records.Count == 0 ||
                        records.Any(x => x.Status != "Posted" || !x.PostedAt.HasValue ||
                            x.PreparedBy == inspectorId || x.ApprovedBy == inspectorId || x.PostedBy == inspectorId) ||
                        Math.Abs(records.Sum(x => x.Quantity) - original.ReworkQuantity) > 0.000001m ||
                        Math.Abs(inspectedQuantity - original.ReworkQuantity) > 0.000001m ||
                        inspectionDate < original.InspectionDate)
                        throw new InvalidOperationException("Reinspection requires the full posted rework quantity, a valid date and an independent inspector.");
                }
                if (type == "Final" && await _db.ManufacturingInspections.AnyAsync(x =>
                    x.CompanyId == companyId && x.WorkOrderId == workOrderId &&
                    x.InspectionType == "Final", token))
                    throw new InvalidOperationException("This work order already has a final batch inspection. A second final inspection requires a controlled inspection reversal workflow.");
                if (operationId.HasValue)
                {
                    var operation = await _db.WorkOrderRoutingOperations.FirstOrDefaultAsync(x =>
                        x.Id == operationId.Value && x.CompanyId == companyId && x.WorkOrderId == workOrderId, token)
                        ?? throw new InvalidOperationException("Inspection operation does not belong to this work order.");
                    if (type is "InProcess" or "Reinspection")
                    {
                        if (operation.Status != "Completed" || !operation.ActualEnd.HasValue ||
                            inspectionDate < operation.ActualEnd.Value)
                            throw new InvalidOperationException("An in-process inspection must follow completion of the referenced routing operation.");
                        if (inspectedQuantity > operation.ActualOutputQuantity + 0.000001m)
                            throw new InvalidOperationException("An in-process inspection cannot exceed the physical output recorded for its routing operation.");
                        if (operation.OperatorId == inspectorId || operation.CompletedBy == inspectorId)
                            throw new InvalidOperationException("The operation operator or completer cannot independently inspect their own work.");
                    }
                    if (type == "Final" && operation.Status != "Completed")
                        throw new InvalidOperationException("Final inspection cannot reference an incomplete operation.");
                }
                // Final inspection is the terminal disposition. The current workflow supports
                // rework only against an in-process inspection, not a second final round.
                // Reject unresolved final rework before it can permanently block completion.
                if (type == "Final" && reworkQuantity > 0m)
                    throw new InvalidOperationException("Final inspection cannot leave rework outstanding. Resolve rework at the in-process stage before recording final disposition.");
                if (type == "Final")
                {
                    var operations = await _db.WorkOrderRoutingOperations.Where(x =>
                        x.CompanyId == companyId && x.WorkOrderId == workOrderId).ToListAsync(token);
                    if (operations.Count == 0 || operations.Any(x => x.Status != "Completed"))
                        throw new InvalidOperationException("Final inspection requires every routing operation to be completed.");
                    var finalOperation = operations.OrderBy(x => x.Sequence).Last();
                    if (!finalOperation.ActualEnd.HasValue || inspectionDate < finalOperation.ActualEnd.Value)
                        throw new InvalidOperationException("Final inspection cannot be dated before the last routing operation has physically completed.");
                    var finalOperationOutput = finalOperation.ActualOutputQuantity;
                    if (Math.Abs(finalOperationOutput - wo.QtyToProduce) > 0.000001m ||
                        Math.Abs(inspectedQuantity - finalOperationOutput) > 0.000001m)
                        throw new InvalidOperationException("Final inspection quantity must reconcile to the last routing operation's recorded output and the released production quantity.");
                    if (operations.Any(x => x.OperatorId == inspectorId || x.CompletedBy == inspectorId))
                        throw new InvalidOperationException("A routing operator or operation completer cannot independently perform final inspection.");
                    // A final inspection is the terminal disposition of the batch. Do not
                    // freeze it while an earlier operation still has unresolved rework.
                    // Rejections from an earlier stage must remain visible in the final
                    // disposition; a later inspection cannot silently turn them into good output.
                    var inProcess = await _db.ManufacturingInspections.Where(x =>
                        x.CompanyId == companyId && x.WorkOrderId == workOrderId &&
                        x.InspectionType == "InProcess").ToListAsync(token);
                    var rework = await _db.ManufacturingReworkRecords.Where(x =>
                        x.CompanyId == companyId && x.WorkOrderId == workOrderId &&
                        x.Status != "Rejected").ToListAsync(token);
                    if (inProcess.Any(x => x.InspectionDate > inspectionDate))
                        throw new InvalidOperationException("Final inspection cannot precede an in-process inspection.");
                    if (rework.Any(x => x.Status != "Posted") ||
                        inProcess.Any(x => Math.Abs(rework.Where(r => r.OperationId == x.OperationId)
                            .Sum(r => r.Quantity) - x.ReworkQuantity) > 0.000001m))
                        throw new InvalidOperationException("All in-process rework must be reconciled and posted before final inspection.");
                    var reinspections = await _db.ManufacturingInspections.Where(x =>
                        x.CompanyId == companyId && x.WorkOrderId == workOrderId &&
                        x.InspectionType == "Reinspection").ToListAsync(token);
                    if (reinspections.Any(x => x.InspectionDate > inspectionDate))
                        throw new InvalidOperationException("Final inspection cannot precede a reinspection.");
                    if (inProcess.Any(x => x.ReworkQuantity > 0m && !reinspections.Any(r =>
                        r.OperationId == x.OperationId && r.InspectionDate <= inspectionDate &&
                        Math.Abs(r.InspectedQuantity - x.ReworkQuantity) <= 0.000001m)))
                        throw new InvalidOperationException("Every in-process rework disposition requires an independent reinspection before final inspection.");
                    if (inProcess.Any(x => x.RejectedQuantity + reinspections.Where(r => r.OperationId == x.OperationId)
                        .Sum(r => r.RejectedQuantity) > rejectedQuantity + 0.000001m))
                        throw new InvalidOperationException("Final inspection cannot accept units already rejected by an in-process inspection.");

                }
                var inspection = new ManufacturingInspection
                {
                    CompanyId = companyId, WorkOrderId = workOrderId, OperationId = operationId,
                    InspectionType = type, InspectedQuantity = inspectedQuantity,
                    AcceptedQuantity = acceptedQuantity, RejectedQuantity = rejectedQuantity,
                    ReworkQuantity = reworkQuantity, InspectionDate = inspectionDate,
                    InspectorId = inspectorId,
                    Result = reworkQuantity > 0m ? "ReworkRequired" : rejectedQuantity > 0m ? "Rejected" : "Accepted",
                    EvidenceReference = evidenceReference
                };
                _db.ManufacturingInspections.Add(inspection);
                await _db.SaveChangesAsync(token);
                return inspection;
            }, ct);
        }

        public async Task<ManufacturingScrapRecord> PrepareScrapAsync(Guid companyId, Guid workOrderId,
            decimal quantity, string reasonCode, Guid preparedBy, CancellationToken ct = default)
        {
            if (quantity <= 0m || string.IsNullOrWhiteSpace(reasonCode) || preparedBy == Guid.Empty)
                throw new InvalidOperationException("Scrap preparation requires a positive quantity, reason code and preparer.");
            return await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync("manufacturing:work-order:" + companyId.ToString("N") + ":" + workOrderId.ToString("N"), token);
                var wo = await _db.WorkOrders.FirstOrDefaultAsync(x =>
                    x.Id == workOrderId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Work order not found.");
                if (wo.Status != WorkOrderStatus.InProgress || !wo.RequiresRouting)
                    throw new InvalidOperationException("Scrap can only be recorded against an in-progress routed work order.");
                var route = await _db.WorkOrderRoutingOperations.Where(x =>
                    x.CompanyId == companyId && x.WorkOrderId == workOrderId).ToListAsync(token);
                if (route.Count == 0 || route.Any(x => x.Status != "Completed"))
                    throw new InvalidOperationException("Scrap can only be prepared after every routed operation is complete.");
                if (await _db.ManufacturingReworkRecords.AnyAsync(x =>
                    x.CompanyId == companyId && x.WorkOrderId == workOrderId &&
                    (x.Status == "Draft" || x.Status == "Approved"), token))
                    throw new InvalidOperationException("Complete and post all approved rework before valuing final production scrap.");
                var inspection = await _db.ManufacturingInspections.Where(x =>
                    x.CompanyId == companyId && x.WorkOrderId == workOrderId && x.InspectionType == "Final")
                    .OrderByDescending(x => x.InspectionDate).FirstOrDefaultAsync(token)
                    ?? throw new InvalidOperationException("A final inspection is required before scrap can be prepared.");
                var reservedScrap = await _db.ManufacturingScrapRecords.Where(x =>
                    x.CompanyId == companyId && x.WorkOrderId == workOrderId && x.Status != "Rejected")
                    .SumAsync(x => x.Quantity, token);
                if (reservedScrap + quantity > inspection.RejectedQuantity)
                    throw new InvalidOperationException("Prepared scrap quantity exceeds the latest final-inspection rejected quantity.");
                var routedOperations = await _db.WorkOrderRoutingOperations.Where(x =>
                    x.CompanyId == companyId && x.WorkOrderId == workOrderId && x.Status == "Completed")
                    .ToListAsync(token);
                var conversionCost = wo.RequiresRouting
                    ? routedOperations.Sum(x => x.LabourCost + x.OverheadCost)
                    : wo.TotalLabourCost + wo.TotalOverheadCost;
                var currentCost = wo.TotalMaterialCost + conversionCost + wo.TotalReworkCost;
                if (currentCost <= 0m)
                    throw new InvalidOperationException("Scrap cannot be valued until positive work-in-progress cost has been accumulated.");
                var unitCost = currentCost / wo.QtyToProduce;
                var record = new ManufacturingScrapRecord
                {
                    CompanyId = companyId, WorkOrderId = workOrderId, Quantity = quantity,
                    UnitCost = unitCost, ScrapCost = Math.Round(quantity * currentCost / wo.QtyToProduce, 6, MidpointRounding.AwayFromZero),
                    ReasonCode = reasonCode.Trim(), Status = "Draft", PreparedBy = preparedBy
                };
                _db.ManufacturingScrapRecords.Add(record);
                await _db.SaveChangesAsync(token);
                return record;
            }, ct);
        }

        public async Task<ManufacturingScrapRecord> ApproveScrapAsync(Guid companyId, Guid scrapId,
            Guid approvedBy, CancellationToken ct = default)
        {
            if (approvedBy == Guid.Empty) throw new InvalidOperationException("A scrap approver is required.");
            return await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                var scrap = await _db.ManufacturingScrapRecords.FirstOrDefaultAsync(x =>
                    x.Id == scrapId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Scrap record not found.");
                await _db.AcquireTransactionLockAsync("manufacturing:work-order:" + companyId.ToString("N") + ":" + scrap.WorkOrderId.ToString("N"), token);
                // The entity was loaded before the lock; refresh after waiting for concurrent transitions.
                await _db.Entry(scrap).ReloadAsync(token);
                if (scrap.Status != "Draft" || scrap.PreparedBy == approvedBy)
                    throw new InvalidOperationException("Only draft scrap may be approved by a user other than its preparer.");
                scrap.Status = "Approved";
                scrap.ApprovedBy = approvedBy;
                await _db.SaveChangesAsync(token);
                return scrap;
            }, ct);
        }

        public async Task<ManufacturingScrapRecord> PostScrapAsync(Guid companyId, Guid scrapId,
            Guid postedBy, DateTime postingDate, CancellationToken ct = default)
        {
            if (postedBy == Guid.Empty || postingDate == default)
                throw new InvalidOperationException("A posting user and accounting date are required.");
            return await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                var scrap = await _db.ManufacturingScrapRecords.FirstOrDefaultAsync(x =>
                    x.Id == scrapId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Scrap record not found.");
                await _db.AcquireTransactionLockAsync("manufacturing:work-order:" + companyId.ToString("N") + ":" + scrap.WorkOrderId.ToString("N"), token);
                // The entity was loaded before the lock; refresh after waiting for concurrent transitions.
                await _db.Entry(scrap).ReloadAsync(token);
                if (scrap.Status != "Approved" || scrap.PreparedBy == postedBy || scrap.ApprovedBy == postedBy)
                    throw new InvalidOperationException("Approved scrap must be posted by a third, independent user.");
                var wo = await _db.WorkOrders.FirstOrDefaultAsync(x =>
                    x.Id == scrap.WorkOrderId && x.CompanyId == companyId && x.Status == WorkOrderStatus.InProgress, token)
                    ?? throw new InvalidOperationException("Scrap can only be posted while its work order is in progress.");
                var operations = await _db.WorkOrderRoutingOperations.Where(x =>
                    x.CompanyId == companyId && x.WorkOrderId == wo.Id).ToListAsync(token);
                var finalInspection = await _db.ManufacturingInspections.FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.WorkOrderId == wo.Id && x.InspectionType == "Final", token)
                    ?? throw new InvalidOperationException("A final inspection is required before scrap can be posted.");
                if (postingDate.Date < finalInspection.InspectionDate.Date)
                    throw new InvalidOperationException("Scrap cannot be posted before its source final inspection date.");
                if (operations.Count == 0 || operations.Any(x => x.Status != "Completed") ||
                    await _db.ManufacturingReworkRecords.AnyAsync(x => x.CompanyId == companyId &&
                        x.WorkOrderId == wo.Id && (x.Status == "Draft" || x.Status == "Approved"), token))
                    throw new InvalidOperationException("Scrap posting requires completed routing and no pending rework disposition.");
                var allScrap = await _db.ManufacturingScrapRecords.Where(x =>
                    x.CompanyId == companyId && x.WorkOrderId == wo.Id && x.Status != "Rejected").ToListAsync(token);
                if (allScrap.Sum(x => x.Quantity) > finalInspection.RejectedQuantity + 0.000001m)
                    throw new InvalidOperationException("Posted and pending scrap quantities exceed the final-inspection rejected quantity.");
                var actualConversion = operations.Sum(x => x.LabourCost + x.OverheadCost);
                var currentWipCost = wo.TotalMaterialCost + actualConversion + wo.TotalReworkCost;
                var expectedScrapCost = Math.Round(scrap.Quantity * currentWipCost / wo.QtyToProduce, 6,
                    MidpointRounding.AwayFromZero);
                if (Math.Abs(expectedScrapCost - scrap.ScrapCost) > 0.000001m)
                    throw new InvalidOperationException("WIP cost changed after scrap preparation; reject and prepare a fresh scrap valuation before posting.");

                Guid? projectGrantId = null;
                if (wo.ProjectId.HasValue)
                {
                    projectGrantId = await _db.Projects.Where(x =>
                        x.Id == wo.ProjectId.Value && x.CompanyId == companyId).Select(x => x.GrantId).FirstOrDefaultAsync(token);
                    if (projectGrantId.HasValue && !await _db.Grants.AnyAsync(x =>
                        x.Id == projectGrantId.Value && x.CompanyId == companyId && x.Status == GrantStatus.Active, token))
                        throw new InvalidOperationException("The work-order project grant is no longer active.");
                }
                var company = await _db.Companies.FirstOrDefaultAsync(x => x.Id == companyId, token)
                    ?? throw new InvalidOperationException("Company not found.");
                var wip = await ResolveConfiguredAccountAsync(companyId, "inventory.accounting.wipAccountId",
                    GlAccountType.Asset, "work-in-progress asset", token);
                var scrapExpense = await ResolveConfiguredAccountAsync(companyId,
                    "manufacturing.accounting.scrapExpenseAccountId", GlAccountType.Expense, "manufacturing scrap expense", token);
                var journal = await _gl.PostAsync(companyId, postingDate, JournalSource.Manufacturing,
                    "Manufacturing scrap " + wo.WoNo, "MFG-SCRAP-" + scrap.Id.ToString("N"),
                    new[]
                    {
                        new GlLineRequest(scrapExpense, scrap.ScrapCost, 0m, company.FunctionalCurrency, 1m,
                            wo.CostCentreId, "Recognise production scrap", ProjectId: wo.ProjectId, GrantId: projectGrantId),
                        new GlLineRequest(wip, 0m, scrap.ScrapCost, company.FunctionalCurrency, 1m,
                            wo.CostCentreId, "Remove scrapped production cost from WIP", ProjectId: wo.ProjectId, GrantId: projectGrantId)
                    }, token);
                scrap.Status = "Posted";
                scrap.PostedBy = postedBy;
                scrap.PostedAt = DateTime.UtcNow;
                scrap.JournalEntryId = journal.Id;
                wo.TotalScrapQuantity += scrap.Quantity;
                wo.TotalScrapCost += scrap.ScrapCost;
                await _db.SaveChangesAsync(token);
                return scrap;
            }, ct);
        }

        public async Task<ManufacturingReworkRecord> PrepareReworkAsync(Guid companyId, Guid workOrderId,
            Guid operationId, decimal quantity, decimal reworkCost, string reason, Guid preparedBy,
            CancellationToken ct = default)
        {
            if (quantity <= 0m || reworkCost <= 0m || string.IsNullOrWhiteSpace(reason) || preparedBy == Guid.Empty)
                throw new InvalidOperationException("Rework preparation requires a positive quantity, non-negative cost, reason and preparer.");
            return await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync("manufacturing:work-order:" + companyId.ToString("N") + ":" + workOrderId.ToString("N"), token);
                var wo = await _db.WorkOrders.FirstOrDefaultAsync(x =>
                    x.Id == workOrderId && x.CompanyId == companyId && x.Status == WorkOrderStatus.InProgress, token)
                    ?? throw new InvalidOperationException("Rework can only be prepared for an in-progress work order.");
                var operation = await _db.WorkOrderRoutingOperations.FirstOrDefaultAsync(x =>
                    x.Id == operationId && x.CompanyId == companyId && x.WorkOrderId == workOrderId && x.Status == "Completed", token)
                    ?? throw new InvalidOperationException("Rework must refer to a completed operation in this work order.");
                if (await _db.ManufacturingInspections.AnyAsync(x =>
                    x.CompanyId == companyId && x.WorkOrderId == workOrderId &&
                    x.InspectionType == "Final", token))
                    throw new InvalidOperationException("Rework cannot be prepared after final disposition.");
                var inspection = await _db.ManufacturingInspections.Where(x =>
                    x.CompanyId == companyId && x.WorkOrderId == workOrderId && x.OperationId == operationId &&
                    x.InspectionType == "InProcess")
                    .OrderByDescending(x => x.InspectionDate).FirstOrDefaultAsync(token)
                    ?? throw new InvalidOperationException("An in-process inspection is required before rework can be prepared.");
                if (await _db.ManufacturingScrapRecords.AnyAsync(x =>
                    x.CompanyId == companyId && x.WorkOrderId == workOrderId &&
                    (x.Status == "Draft" || x.Status == "Approved")))
                    throw new InvalidOperationException("Rework cannot be prepared after scrap valuation has started; resolve or reject the pending scrap workflow first.");
                var reservedRework = await _db.ManufacturingReworkRecords.Where(x =>
                    x.CompanyId == companyId && x.WorkOrderId == workOrderId && x.OperationId == operationId &&
                    x.Status != "Rejected").SumAsync(x => x.Quantity, token);
                if (reservedRework + quantity > inspection.ReworkQuantity)
                    throw new InvalidOperationException("Prepared rework quantity exceeds the inspected rework quantity.");
                var record = new ManufacturingReworkRecord
                {
                    CompanyId = companyId, WorkOrderId = workOrderId, OperationId = operation.Id,
                    Quantity = quantity, ReworkCost = reworkCost, Reason = reason.Trim(),
                    Status = "Draft", PreparedBy = preparedBy
                };
                _db.ManufacturingReworkRecords.Add(record);
                await _db.SaveChangesAsync(token);
                return record;
            }, ct);
        }

        public async Task<ManufacturingReworkRecord> ApproveReworkAsync(Guid companyId, Guid reworkId,
            Guid approvedBy, CancellationToken ct = default)
        {
            if (approvedBy == Guid.Empty) throw new InvalidOperationException("A rework approver is required.");
            return await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                var record = await _db.ManufacturingReworkRecords.FirstOrDefaultAsync(x =>
                    x.Id == reworkId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Rework record not found.");
                await _db.AcquireTransactionLockAsync("manufacturing:work-order:" + companyId.ToString("N") + ":" + record.WorkOrderId.ToString("N"), token);
                // The entity was loaded before the lock; refresh after waiting for concurrent transitions.
                await _db.Entry(record).ReloadAsync(token);
                if (record.Status != "Draft" || record.PreparedBy == approvedBy)
                    throw new InvalidOperationException("Only draft rework may be approved by a user other than its preparer.");
                record.Status = "Approved";
                record.ApprovedBy = approvedBy;
                await _db.SaveChangesAsync(token);
                return record;
            }, ct);
        }

        public async Task<ManufacturingReworkRecord> PostReworkAsync(Guid companyId, Guid reworkId,
            Guid postedBy, DateTime postingDate, CancellationToken ct = default)
        {
            if (postedBy == Guid.Empty || postingDate == default)
                throw new InvalidOperationException("A posting user and accounting date are required.");
            return await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                var record = await _db.ManufacturingReworkRecords.FirstOrDefaultAsync(x =>
                    x.Id == reworkId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Rework record not found.");
                await _db.AcquireTransactionLockAsync("manufacturing:work-order:" + companyId.ToString("N") + ":" + record.WorkOrderId.ToString("N"), token);
                // The entity was loaded before the lock; refresh after waiting for concurrent transitions.
                await _db.Entry(record).ReloadAsync(token);
                if (record.Status != "Approved" || record.PreparedBy == postedBy || record.ApprovedBy == postedBy)
                    throw new InvalidOperationException("Approved rework must be posted by a third, independent user.");
                var wo = await _db.WorkOrders.FirstOrDefaultAsync(x =>
                    x.Id == record.WorkOrderId && x.CompanyId == companyId && x.Status == WorkOrderStatus.InProgress, token)
                    ?? throw new InvalidOperationException("Rework can only be posted while its work order is in progress.");
                var originalInspection = await _db.ManufacturingInspections.AsNoTracking().FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.WorkOrderId == record.WorkOrderId &&
                    x.OperationId == record.OperationId && x.InspectionType == "InProcess", token)
                    ?? throw new InvalidOperationException("The source in-process inspection is missing.");
                if (postingDate.Date < originalInspection.InspectionDate.Date)
                    throw new InvalidOperationException("Rework cannot be posted before its source inspection date.");
                Guid? projectGrantId = null;
                if (wo.ProjectId.HasValue)
                {
                    projectGrantId = await _db.Projects.Where(x =>
                        x.Id == wo.ProjectId.Value && x.CompanyId == companyId).Select(x => x.GrantId).FirstOrDefaultAsync(token);
                    if (projectGrantId.HasValue && !await _db.Grants.AnyAsync(x =>
                        x.Id == projectGrantId.Value && x.CompanyId == companyId && x.Status == GrantStatus.Active, token))
                        throw new InvalidOperationException("The work-order project grant is no longer active.");
                }
                var company = await _db.Companies.FirstOrDefaultAsync(x => x.Id == companyId, token)
                    ?? throw new InvalidOperationException("Company not found.");
                var wip = await ResolveConfiguredAccountAsync(companyId, "inventory.accounting.wipAccountId",
                    GlAccountType.Asset, "work-in-progress asset", token);
                var absorption = await ResolveConfiguredAccountAsync(companyId,
                    "manufacturing.accounting.reworkAbsorptionAccountId", GlAccountType.Expense, "manufacturing rework absorption", token);
                var journal = await _gl.PostAsync(companyId, postingDate, JournalSource.Manufacturing,
                    "Manufacturing rework " + wo.WoNo, "MFG-REWORK-" + record.Id.ToString("N"),
                    new[]
                    {
                        new GlLineRequest(wip, record.ReworkCost, 0m, company.FunctionalCurrency, 1m,
                            wo.CostCentreId, "Capitalise approved rework into WIP", ProjectId: wo.ProjectId, GrantId: projectGrantId),
                        new GlLineRequest(absorption, 0m, record.ReworkCost, company.FunctionalCurrency, 1m,
                            wo.CostCentreId, "Apply rework absorption to WIP", ProjectId: wo.ProjectId, GrantId: projectGrantId)
                    }, token);
                record.Status = "Posted";
                record.PostedBy = postedBy;
                record.PostedAt = DateTime.UtcNow;
                record.JournalEntryId = journal.Id;
                wo.TotalReworkCost += record.ReworkCost;
                await _db.SaveChangesAsync(token);
                return record;
            }, ct);
        }

        public async Task<decimal> CalculateStandardUnitCostAsync(Guid companyId, Guid bomHeaderId, CancellationToken ct = default)
        {
            var bom = await _db.BomHeaders.Include(b => b.Lines)
                .FirstOrDefaultAsync(b => b.Id == bomHeaderId && b.CompanyId == companyId, ct)
                ?? throw new InvalidOperationException("BOM not found.");

            if (bom.StandardBatchQty <= 0m || bom.Lines.Count == 0)
                throw new InvalidOperationException("A costable BOM must have a positive batch quantity and at least one component line.");

            if (bom.Lines.Any(l => l.QtyPerUnit <= 0m || l.ScrapFactor < 0m))
                throw new InvalidOperationException("BOM component quantities must be positive and scrap factors cannot be negative.");

            if (bom.Lines.Any(l => l.ComponentItemId == bom.FinishedItemId))
                throw new InvalidOperationException("A BOM cannot consume its own finished item.");
            var componentIds = bom.Lines.Select(l => l.ComponentItemId).Distinct().ToList();
            var activeComponentCount = await _db.InventoryItems.CountAsync(
                i => i.CompanyId == companyId && i.IsActive && componentIds.Contains(i.Id), ct);
            if (activeComponentCount != componentIds.Count)
                throw new InvalidOperationException("Every BOM component must be an active inventory item in this company.");
            if (bom.Lines.Any(l => l.StandardUnitCost < 0m))
                throw new InvalidOperationException("The BOM contains an invalid negative frozen material standard cost.");

            decimal totalBatchCost = 0m;
            foreach (var line in bom.Lines)
            {
                var quantityIncludingScrap = line.QtyPerUnit * (1m + line.ScrapFactor);
                totalBatchCost += quantityIncludingScrap * line.StandardUnitCost;
            }

            if (totalBatchCost <= 0m)
                throw new InvalidOperationException("The BOM has no positive rolled-up material standard cost. Establish component standards before production.");
            return Math.Round(totalBatchCost / bom.StandardBatchQty, 6);
        }

        /// <summary>
        /// All component issues and the work-order state transition commit together. A shortage or
        /// posting failure on any later component rolls back every earlier inventory and GL movement.
        /// </summary>
        public Task<WorkOrder> ReleaseAsync(Guid companyId, Guid workOrderId, DateTime date, CancellationToken ct = default)
        {
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync($"manufacturing:work-order:{companyId:N}:{workOrderId:N}", token);

                var wo = await _db.WorkOrders.FirstOrDefaultAsync(
                    w => w.Id == workOrderId && w.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Work order not found.");
                if (wo.Status != WorkOrderStatus.Draft)
                    throw new InvalidOperationException("Only draft work orders can be released.");
                if (wo.QtyToProduce <= 0m || date == default)
                    throw new InvalidOperationException("A work order requires a positive production quantity and a valid release date.");
                if (wo.ScheduledStart.HasValue && wo.ScheduledEnd.HasValue &&
                    wo.ScheduledEnd.Value.Date < wo.ScheduledStart.Value.Date)
                    throw new InvalidOperationException("The persisted work-order schedule is invalid; scheduled end precedes scheduled start.");
                if (wo.ScheduledStart.HasValue && date.Date < wo.ScheduledStart.Value.Date)
                    throw new InvalidOperationException("A work order cannot be released before its scheduled production start date.");
                if (wo.ScheduledEnd.HasValue && date.Date > wo.ScheduledEnd.Value.Date)
                    throw new InvalidOperationException("A work order cannot be released after its scheduled production end date; revise and approve the schedule first.");
                if (wo.RequiresRouting)
                {
                    var route = await _db.WorkOrderRoutingOperations.Where(x =>
                        x.CompanyId == companyId && x.WorkOrderId == wo.Id).OrderBy(x => x.Sequence).ToListAsync(token);
                    if (route.Count == 0 || route.Any(x => x.Status != "Planned") ||
                        route.Select(x => x.Sequence).Distinct().Count() != route.Count)
                        throw new InvalidOperationException("A routed work order requires a complete, uniquely sequenced set of planned operations before release.");
                    var centreIds = route.Select(x => x.WorkCentreId).Distinct().ToList();
                    var activeCentres = await _db.ManufacturingWorkCentres.CountAsync(x =>
                        x.CompanyId == companyId && x.IsActive && centreIds.Contains(x.Id), token);
                    if (activeCentres != centreIds.Count)
                        throw new InvalidOperationException("Every routed operation must use an active work centre in this company.");
                }

                Guid? projectGrantId = null;
                if (wo.ProjectId.HasValue)
                {
                    var project = await _db.Projects.FirstOrDefaultAsync(
                        p => p.Id == wo.ProjectId.Value && p.CompanyId == companyId, token)
                        ?? throw new InvalidOperationException("The work order project does not belong to this company.");
                    if (project.Status is not (ProjectStatus.Planning or ProjectStatus.Active) || date.Date < project.StartDate.Date || (project.EndDate.HasValue && date.Date > project.EndDate.Value.Date))
                        throw new InvalidOperationException("The work order release date is outside the linked project's active period.");
                    if (project.CostCentreId.HasValue && project.CostCentreId != wo.CostCentreId)
                        throw new InvalidOperationException("The work order cost centre no longer matches its linked project.");
                    projectGrantId = project.GrantId;
                    if (projectGrantId.HasValue && !await _db.Grants.AnyAsync(x =>
                        x.Id == projectGrantId.Value && x.CompanyId == companyId && x.Status == GrantStatus.Active,
                        token))
                        throw new InvalidOperationException("The work-order project grant is not active in this company.");
                }

                var bom = await _db.BomHeaders.Include(b => b.Lines)
                    .FirstOrDefaultAsync(b => b.Id == wo.BomHeaderId && b.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("The work order BOM does not belong to this company.");
                if (bom.Status != BomStatus.Active)
                    throw new InvalidOperationException("Only an active bill of materials can be released to production.");
                if (date.Date < bom.EffectiveDate.Date)
                    throw new InvalidOperationException("A work order cannot be released before its BOM effective date.");
                if (bom.StandardBatchQty <= 0m || bom.Lines.Count == 0 ||
                    bom.Lines.Any(l => l.QtyPerUnit <= 0m || l.ScrapFactor < 0m))
                    throw new InvalidOperationException("The bill of materials has invalid batch or component quantities.");

                if (bom.Lines.Any(l => l.ComponentItemId == bom.FinishedItemId))
                    throw new InvalidOperationException("A BOM cannot consume its own finished item.");
                var componentIds = bom.Lines.Select(l => l.ComponentItemId).Distinct().ToList();
                var activeComponentCount = await _db.InventoryItems.CountAsync(
                    i => i.CompanyId == companyId && i.IsActive && componentIds.Contains(i.Id), token);
                if (activeComponentCount != componentIds.Count)
                    throw new InvalidOperationException("Every BOM component must be active and belong to this company.");

                var scaleFactor = wo.QtyToProduce / bom.StandardBatchQty;
                decimal totalMaterialCost = 0m;

                foreach (var line in bom.Lines)
                {
                    var requiredQty = Math.Round(line.QtyPerUnit * (1m + line.ScrapFactor) * scaleFactor, 6);
                    var movement = await _inventory.IssueAsync(companyId, line.ComponentItemId, wo.WarehouseId, requiredQty, date,
                        MovementType.ProductionIssue, wo.WoNo, wo.CostCentreId, token, wo.ProjectId, grantId: projectGrantId);
                    totalMaterialCost += Math.Abs(movement.Quantity) * movement.UnitCost;
                }

                wo.TotalMaterialCost = Math.Round(totalMaterialCost, 6);
                wo.Status = WorkOrderStatus.InProgress;
                wo.ActualStart = date;
                await _db.SaveChangesAsync(token);
                return wo;
            }, ct);
        }

        /// <summary>
        /// Finished-goods receipt and the Completed transition are one transaction. Invalid
        /// production quantities/costs never create a zero-value or partial production receipt.
        /// </summary>
        public Task<WorkOrder> CompleteAsync(Guid companyId, Guid workOrderId, decimal qtyProduced,
            decimal labourCost, decimal overheadCost, DateTime date, CancellationToken ct = default,
            Guid? completedBy = null)
        {
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync($"manufacturing:work-order:{companyId:N}:{workOrderId:N}", token);

                var wo = await _db.WorkOrders.FirstOrDefaultAsync(
                    w => w.Id == workOrderId && w.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Work order not found.");
                if (wo.Status != WorkOrderStatus.InProgress)
                    throw new InvalidOperationException("Only in-progress work orders can be completed.");
                if (qtyProduced <= 0m || qtyProduced > wo.QtyToProduce || labourCost < 0m || overheadCost < 0m || date == default)
                    throw new InvalidOperationException("Completion requires a positive produced quantity not exceeding the released work-order quantity, non-negative labour and overhead costs, and a valid completion date.");
                if (!wo.RequiresRouting && Math.Abs(qtyProduced - wo.QtyToProduce) > 0.000001m)
                    throw new InvalidOperationException("Legacy work orders without controlled routing must complete the full released quantity.");
                if (wo.RequiresRouting && qtyProduced > wo.QtyToProduce)
                    throw new InvalidOperationException("Accepted finished quantity cannot exceed the released work-order quantity.");
                if (wo.ScheduledEnd.HasValue && date.Date > wo.ScheduledEnd.Value.Date)
                    throw new InvalidOperationException("The actual completion date exceeds the approved scheduled end date; revise and approve the schedule before completing production.");
                if (wo.ScheduledStart.HasValue && date.Date < wo.ScheduledStart.Value.Date)
                    throw new InvalidOperationException("The actual production completion date cannot precede the scheduled start date.");
                if (wo.ActualStart.HasValue && date.Date < wo.ActualStart.Value.Date)
                    throw new InvalidOperationException("The completion date cannot precede the actual production start date.");

                var bom = await _db.BomHeaders.FirstOrDefaultAsync(
                    b => b.Id == wo.BomHeaderId && b.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("The work order BOM does not belong to this company.");
                var finishedItem = await _db.InventoryItems.FirstOrDefaultAsync(
                    i => i.Id == bom.FinishedItemId && i.CompanyId == companyId && i.IsActive, token)
                    ?? throw new InvalidOperationException("The finished-good item must be active and belong to this company.");

                Guid? completionGrantId = null;
                if (wo.ProjectId.HasValue)
                {
                    var project = await _db.Projects.FirstOrDefaultAsync(x =>
                        x.Id == wo.ProjectId.Value && x.CompanyId == companyId, token)
                        ?? throw new InvalidOperationException("The work-order project no longer belongs to this company.");
                    if (project.Status is not (ProjectStatus.Planning or ProjectStatus.Active) || date.Date < project.StartDate.Date ||
                        (project.EndDate.HasValue && date.Date > project.EndDate.Value.Date) ||
                        (project.CostCentreId.HasValue && project.CostCentreId != wo.CostCentreId))
                        throw new InvalidOperationException("The work-order project is not valid for the completion date or configured cost centre.");
                    completionGrantId = project.GrantId;
                    if (completionGrantId.HasValue && !await _db.Grants.AnyAsync(x =>
                        x.Id == completionGrantId.Value && x.CompanyId == companyId && x.Status == GrantStatus.Active,
                        token))
                        throw new InvalidOperationException("The work-order project grant is no longer active in this company.");
                }
                var company = await _db.Companies.FirstOrDefaultAsync(x => x.Id == companyId, token)
                    ?? throw new InvalidOperationException("Company not found.");
                if (string.IsNullOrWhiteSpace(company.FunctionalCurrency))
                    throw new InvalidOperationException("Company functional currency is required for manufacturing cost absorption.");
                decimal unitCost;
                if (wo.RequiresRouting)
                {
                    if (!completedBy.HasValue || completedBy.Value == Guid.Empty)
                        throw new InvalidOperationException("Routed production completion requires an authenticated completing user for variance attestation.");
                    var operations = await _db.WorkOrderRoutingOperations.Where(x =>
                        x.CompanyId == companyId && x.WorkOrderId == wo.Id).OrderBy(x => x.Sequence).ToListAsync(token);
                    if (operations.Count == 0 || operations.Any(x => x.Status != "Completed"))
                        throw new InvalidOperationException("A routed work order cannot complete until every operation is completed.");
                    var routedLabour = operations.Sum(x => x.LabourCost);
                    var routedOverhead = operations.Sum(x => x.OverheadCost);
                    if (Math.Abs(routedLabour - labourCost) > 0.01m || Math.Abs(routedOverhead - overheadCost) > 0.01m)
                        throw new InvalidOperationException("Completion labour and overhead must reconcile to completed routing operations.");

                    var inspection = await _db.ManufacturingInspections.Where(x =>
                        x.CompanyId == companyId && x.WorkOrderId == wo.Id && x.InspectionType == "Final")
                        .OrderByDescending(x => x.InspectionDate).FirstOrDefaultAsync(token)
                        ?? throw new InvalidOperationException("A final inspection is required before routed production can complete.");
                    var scrapRecords = await _db.ManufacturingScrapRecords.Where(x =>
                        x.CompanyId == companyId && x.WorkOrderId == wo.Id).ToListAsync(token);
                    if (date < inspection.InspectionDate)
                        throw new InvalidOperationException("Production completion cannot precede final inspection.");
                    var postedScrap = scrapRecords.Where(x => x.Status == "Posted").ToList();
                    var scrapQuantity = postedScrap.Sum(x => x.Quantity);
                    var scrapCost = postedScrap.Sum(x => x.ScrapCost);
                    if (scrapRecords.Any(x => x.Status != "Posted") ||
                        Math.Abs(inspection.InspectedQuantity - wo.QtyToProduce) > 0.000001m ||
                        Math.Abs(inspection.AcceptedQuantity - qtyProduced) > 0.000001m ||
                        Math.Abs(inspection.RejectedQuantity - scrapQuantity) > 0.000001m ||
                        inspection.ReworkQuantity != 0m ||
                        Math.Abs(qtyProduced + scrapQuantity - wo.QtyToProduce) > 0.000001m ||
                        Math.Abs(scrapCost - wo.TotalScrapCost) > 0.01m ||
                        Math.Abs(scrapQuantity - wo.TotalScrapQuantity) > 0.000001m)
                        throw new InvalidOperationException("Final inspection, accepted output and posted scrap must reconcile to the released production quantity.");

                    var reworkRecords = await _db.ManufacturingReworkRecords.Where(x =>
                        x.CompanyId == companyId && x.WorkOrderId == wo.Id).ToListAsync(token);
                    if (reworkRecords.Any(x => x.Status != "Posted") ||
                        Math.Abs(reworkRecords.Sum(x => x.ReworkCost) - wo.TotalReworkCost) > 0.01m)
                        throw new InvalidOperationException("All rework must be approved and posted before work-order completion.");
                    var dispositionJournalIds = postedScrap.Where(x => x.JournalEntryId.HasValue)
                        .Select(x => x.JournalEntryId!.Value)
                        .Concat(reworkRecords.Where(x => x.JournalEntryId.HasValue).Select(x => x.JournalEntryId!.Value))
                        .Distinct().ToList();
                    var dispositionJournals = await _db.JournalEntries.AsNoTracking().Include(x => x.Lines)
                        .Where(x => x.CompanyId == companyId && dispositionJournalIds.Contains(x.Id))
                        .ToListAsync(token);
                    if (postedScrap.Any(x => !x.JournalEntryId.HasValue) ||
                        reworkRecords.Any(x => !x.JournalEntryId.HasValue) ||
                        dispositionJournals.Count != dispositionJournalIds.Count ||
                        dispositionJournals.Any(x => x.Status != JournalStatus.Posted ||
                            x.Source != JournalSource.Manufacturing || x.EntryDate.Date > date.Date))
                        throw new InvalidOperationException("Production completion requires posted disposition journals dated no later than completion.");

                    var dispositionJournalById = dispositionJournals.ToDictionary(x => x.Id);
                    var dispositionAccountIds = dispositionJournals.SelectMany(x => x.Lines)
                        .Select(x => x.GlAccountId).Distinct().ToArray();
                    var dispositionAccountTypes = await _db.GlAccounts.AsNoTracking()
                        .Where(x => x.CompanyId == companyId && dispositionAccountIds.Contains(x.Id))
                        .ToDictionaryAsync(x => x.Id, x => x.Type, token);

                    bool HasDispositionLine(JournalLine line, GlAccountType accountType,
                        decimal debit, decimal credit) =>
                        dispositionAccountTypes.TryGetValue(line.GlAccountId, out var actualType) &&
                        actualType == accountType && line.Debit == debit && line.Credit == credit &&
                        line.BaseDebit == debit && line.BaseCredit == credit &&
                        string.Equals(line.Currency, company.FunctionalCurrency, StringComparison.OrdinalIgnoreCase) &&
                        Math.Abs(line.ExchangeRate - 1m) <= 0.0000001m &&
                        line.CostCentreId == wo.CostCentreId && line.ProjectId == wo.ProjectId &&
                        line.GrantId == completionGrantId;

                    foreach (var scrap in postedScrap)
                    {
                        var journal = dispositionJournalById[scrap.JournalEntryId!.Value];
                        var lines = journal.Lines.ToList();
                        if (journal.Reference != "MFG-SCRAP-" + scrap.Id.ToString("N") ||
                            lines.Count != 2 ||
                            lines.Count(x => HasDispositionLine(x, GlAccountType.Expense, scrap.ScrapCost, 0m)) != 1 ||
                            lines.Count(x => HasDispositionLine(x, GlAccountType.Asset, 0m, scrap.ScrapCost)) != 1)
                            throw new InvalidOperationException("Each posted scrap record must reconcile to its exact source-linked manufacturing journal, expense and WIP accounts, amount, currency and project dimensions.");
                    }

                    foreach (var rework in reworkRecords)
                    {
                        var journal = dispositionJournalById[rework.JournalEntryId!.Value];
                        var lines = journal.Lines.ToList();
                        if (journal.Reference != "MFG-REWORK-" + rework.Id.ToString("N") ||
                            lines.Count != 2 ||
                            lines.Count(x => HasDispositionLine(x, GlAccountType.Asset, rework.ReworkCost, 0m)) != 1 ||
                            lines.Count(x => HasDispositionLine(x, GlAccountType.Expense, 0m, rework.ReworkCost)) != 1)
                            throw new InvalidOperationException("Each posted rework record must reconcile to its exact source-linked manufacturing journal, WIP and absorption accounts, amount, currency and project dimensions.");
                    }
                    var inProcessInspections = await _db.ManufacturingInspections.Where(x =>
                        x.CompanyId == companyId && x.WorkOrderId == wo.Id && x.InspectionType == "InProcess")
                        .ToListAsync(token);
                    foreach (var inspectionGroup in inProcessInspections.GroupBy(x => x.OperationId))
                    {
                        var latestInspection = inspectionGroup.OrderByDescending(x => x.InspectionDate).First();
                        var completedReworkQuantity = reworkRecords.Where(x =>
                            x.OperationId == latestInspection.OperationId && x.Status == "Posted").Sum(x => x.Quantity);
                        if (Math.Abs(completedReworkQuantity - latestInspection.ReworkQuantity) > 0.000001m)
                            throw new InvalidOperationException("Posted rework quantity must reconcile to the latest in-process inspection for each operation.");
                    }

                    var standardMaterialPlan = await CalculateStandardUnitCostAsync(companyId, bom.Id, token) * wo.QtyToProduce;
                    // Standard conversion cost is frozen on each routing operation at schedule
                    // approval; later work-centre rate changes affect future routings, not this standard.
                    var standardLabourPlan = operations.Sum(x => (x.PlannedSetupHours + x.PlannedRunHours) *
                        x.StandardLabourRatePerHour);
                    var standardOverheadPlan = operations.Sum(x => (x.PlannedSetupHours + x.PlannedRunHours) *
                        x.StandardOverheadRatePerHour);
                    var acceptedRatio = qtyProduced / wo.QtyToProduce;
                    var standardMaterial = Math.Round(standardMaterialPlan * acceptedRatio, 6);
                    var standardLabour = Math.Round(standardLabourPlan * acceptedRatio, 6);
                    var standardOverhead = Math.Round(standardOverheadPlan * acceptedRatio, 6);
                    var standardFinishedGoodsCost = Math.Round(standardMaterial + standardLabour + standardOverhead, 6);
                    var actualWipCost = wo.TotalMaterialCost + labourCost + overheadCost + wo.TotalReworkCost;
                    var variance = Math.Round(actualWipCost - scrapCost - standardFinishedGoodsCost, 6);
                    Guid? varianceJournalId = null;
                    if (Math.Abs(variance) > 0.000001m)
                    {
                        var wipAccountId = await ResolveConfiguredAccountAsync(companyId,
                            "inventory.accounting.wipAccountId", GlAccountType.Asset, "work-in-progress asset", token);
                        var varianceAccountId = await ResolveConfiguredAccountAsync(companyId,
                            "manufacturing.accounting.productionVarianceAccountId", GlAccountType.Expense,
                            "manufacturing production variance", token);
                        var varianceLines = new List<GlLineRequest>();
                        if (variance > 0m)
                        {
                            varianceLines.Add(new GlLineRequest(varianceAccountId, variance, 0m, company.FunctionalCurrency,
                                1m, wo.CostCentreId, "Recognise unfavourable production variance",
                                ProjectId: wo.ProjectId, GrantId: completionGrantId));
                            varianceLines.Add(new GlLineRequest(wipAccountId, 0m, variance, company.FunctionalCurrency,
                                1m, wo.CostCentreId, "Clear unfavourable production variance from WIP",
                                ProjectId: wo.ProjectId, GrantId: completionGrantId));
                        }
                        else
                        {
                            varianceLines.Add(new GlLineRequest(wipAccountId, Math.Abs(variance), 0m, company.FunctionalCurrency,
                                1m, wo.CostCentreId, "Clear favourable production variance from WIP",
                                ProjectId: wo.ProjectId, GrantId: completionGrantId));
                            varianceLines.Add(new GlLineRequest(varianceAccountId, 0m, Math.Abs(variance), company.FunctionalCurrency,
                                1m, wo.CostCentreId, "Recognise favourable production variance",
                                ProjectId: wo.ProjectId, GrantId: completionGrantId));
                        }
                        var varianceJournal = await _gl.PostAsync(companyId, date, JournalSource.Manufacturing,
                            "Manufacturing production variance: " + wo.WoNo,
                            "MFG-VARIANCE-" + wo.WoNo, varianceLines, token);
                        varianceJournalId = varianceJournal.Id;
                    }
                    _db.ManufacturingVariances.Add(new ManufacturingVariance
                    {
                        CompanyId = companyId, WorkOrderId = wo.Id,
                        // Actual cost fields retain the full cost incurred for the released batch.
                        // ScrapCost is a disposition of that actual cost, not an additional cost pool.
                        // The accepted-output ratio applies to standards, not to costs already consumed.
                        StandardMaterialCost = standardMaterial, ActualMaterialCost = Math.Round(wo.TotalMaterialCost, 6),
                        StandardLabourCost = standardLabour, ActualLabourCost = Math.Round(labourCost, 6),
                        StandardOverheadCost = standardOverhead, ActualOverheadCost = Math.Round(overheadCost, 6),
                        ScrapCost = scrapCost, ReworkCost = wo.TotalReworkCost,
                        TotalVariance = variance, JournalEntryId = varianceJournalId, PostedBy = completedBy,
                        Status = "Posted", PostedAt = DateTime.UtcNow
                    });
                    wo.StandardProductionCost = standardFinishedGoodsCost;
                    wo.ProductionVariance = variance;
                    unitCost = Math.Round(standardFinishedGoodsCost / qtyProduced, 6);
                }
                else
                {
                    var totalCost = wo.TotalMaterialCost + labourCost + overheadCost;
                    unitCost = Math.Round(totalCost / qtyProduced, 6);
                }

                // Material issues already debit WIP. Capitalise labour and overhead into the same
                // WIP control before the finished-goods receipt clears WIP. Never accept a cost
                // input without its explicit, company-owned absorption accounts.
                if (labourCost > 0m || overheadCost > 0m)
                {
                    var wipAccountId = await ResolveConfiguredAccountAsync(companyId,
                        "inventory.accounting.wipAccountId", GlAccountType.Asset, "work-in-progress asset", token);
                    var lines = new List<GlLineRequest>();
                    if (labourCost > 0m)
                    {
                        var labourAbsorptionAccountId = await ResolveConfiguredAccountAsync(companyId,
                            "manufacturing.accounting.labourAbsorptionAccountId", GlAccountType.Expense,
                            "manufacturing labour absorption", token);
                        lines.Add(new GlLineRequest(wipAccountId, labourCost, 0m, company.FunctionalCurrency,
                            1m, wo.CostCentreId, "Capitalise direct manufacturing labour into WIP",
                            ProjectId: wo.ProjectId, GrantId: completionGrantId));
                        lines.Add(new GlLineRequest(labourAbsorptionAccountId, 0m, labourCost, company.FunctionalCurrency,
                            1m, wo.CostCentreId, "Apply direct manufacturing labour to WIP",
                            ProjectId: wo.ProjectId, GrantId: completionGrantId));
                    }
                    if (overheadCost > 0m)
                    {
                        var overheadAbsorptionAccountId = await ResolveConfiguredAccountAsync(companyId,
                            "manufacturing.accounting.overheadAbsorptionAccountId", GlAccountType.Expense,
                            "manufacturing overhead absorption", token);
                        lines.Add(new GlLineRequest(wipAccountId, overheadCost, 0m, company.FunctionalCurrency,
                            1m, wo.CostCentreId, "Absorb manufacturing overhead into WIP",
                            ProjectId: wo.ProjectId, GrantId: completionGrantId));
                        lines.Add(new GlLineRequest(overheadAbsorptionAccountId, 0m, overheadCost, company.FunctionalCurrency,
                            1m, wo.CostCentreId, "Apply manufacturing overhead to WIP",
                            ProjectId: wo.ProjectId, GrantId: completionGrantId));
                    }
                    await _gl.PostAsync(companyId, date, JournalSource.Manufacturing,
                        $"Manufacturing labour and overhead absorption: {wo.WoNo}",
                        $"MFG-ABSORB-{wo.WoNo}", lines, token);
                }

                await _inventory.ReceiveAsync(companyId, finishedItem.Id, wo.WarehouseId, qtyProduced, unitCost, date,
                    MovementType.ProductionReceipt, wo.WoNo, wo.CostCentreId, token, wo.ProjectId, grantId: completionGrantId);

                wo.TotalLabourCost = labourCost;
                wo.TotalOverheadCost = overheadCost;
                wo.QtyProduced = qtyProduced;
                wo.Status = WorkOrderStatus.Completed;
                wo.ActualEnd = date;
                await _db.SaveChangesAsync(token);
                return wo;
            }, ct);
        }
        /// <summary>
        /// Reconciles the work-order WIP roll-forward from immutable inventory movements and posted
        /// manufacturing journals. It identifies reversed/missing source postings rather than
        /// silently treating operational work-order totals as ledger evidence.
        /// </summary>
        public async Task<WorkOrderWipReconciliation> GetWipReconciliationAsync(
            Guid companyId, Guid workOrderId, CancellationToken ct = default)
        {
            var workOrder = await _db.WorkOrders.FirstOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Id == workOrderId, ct);
            if (workOrder == null)
                return new WorkOrderWipReconciliation(workOrderId, "UNKNOWN", "NotFound", string.Empty,
                    0m, 0m, 0m, 0m, 0m, 0m, 0m, false,
                    new[] { "Work order does not exist in the selected company; no WIP balance can be certified." });

            var company = await _db.Companies.FirstOrDefaultAsync(x => x.Id == companyId, ct);
            if (company == null)
                return new WorkOrderWipReconciliation(workOrder.Id, workOrder.WoNo, workOrder.Status.ToString(),
                    string.Empty, 0m, workOrder.TotalLabourCost, workOrder.TotalOverheadCost, 0m,
                    0m, 0m, 0m, false,
                    new[] { "Company does not exist; functional currency and WIP control account cannot be validated." });

            var exceptions = new List<string>();
            var functionalCurrency = company.FunctionalCurrency?.Trim().ToUpperInvariant() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(functionalCurrency))
                exceptions.Add("Company functional currency is not configured; the WIP reconciliation cannot be certified.");

            var setting = await _db.CompanySettings.FirstOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Key == "inventory.accounting.wipAccountId", ct);
            var wipAccountId = setting != null && Guid.TryParse(setting.Value, out var parsedWipAccountId)
                ? parsedWipAccountId : Guid.Empty;
            var wipAccountValid = wipAccountId != Guid.Empty &&
                await _db.GlAccounts.AnyAsync(x => x.CompanyId == companyId && x.Id == wipAccountId &&
                    x.IsActive && x.IsPostable && x.Type == GlAccountType.Asset, ct);
            if (!wipAccountValid)
            {
                wipAccountId = Guid.Empty;
                exceptions.Add("Configure an active, postable WIP asset control account before manufacturing WIP can be reconciled.");
            }

            if (workOrder.QtyToProduce <= 0m || workOrder.QtyProduced < 0m ||
                workOrder.TotalMaterialCost < 0m || workOrder.TotalLabourCost < 0m ||
                workOrder.TotalOverheadCost < 0m ||
                (workOrder.Status == WorkOrderStatus.Completed &&
                    (workOrder.ActualEnd == null || workOrder.QtyProduced <= 0m)))
                exceptions.Add("Work-order validation failed: production quantity, completed output, completion date and accumulated costs must be valid and non-negative.");

            var bom = await _db.BomHeaders.AsNoTracking().Include(x => x.Lines)
                .FirstOrDefaultAsync(x => x.CompanyId == companyId && x.Id == workOrder.BomHeaderId, ct);
            if (bom == null)
                exceptions.Add("Work order references a missing or foreign-company bill of materials.");
            else
            {
                if (bom.StandardBatchQty <= 0m || bom.Lines.Count == 0 ||
                    bom.Lines.Any(line => line.QtyPerUnit <= 0m || line.ScrapFactor < 0m))
                    exceptions.Add("Work-order validation failed: the linked bill of materials has an invalid batch quantity or component/scrap quantities.");
                var componentIds = bom.Lines.Select(line => line.ComponentItemId).Distinct().ToList();
                var activeComponents = componentIds.Count == 0 ? 0 :
                    await _db.InventoryItems.AsNoTracking().CountAsync(item =>
                        item.CompanyId == companyId && item.IsActive && componentIds.Contains(item.Id), ct);
                if (activeComponents != componentIds.Count)
                    exceptions.Add("Work-order validation failed: one or more bill-of-material components are inactive or belong to another company.");
            }

            if (!Enum.IsDefined(workOrder.Status))
                exceptions.Add("Work-order validation failed: the lifecycle status is not recognised.");
            if (workOrder.Status == WorkOrderStatus.InProgress && workOrder.ActualStart == null)
                exceptions.Add("Work-order validation failed: an in-progress order has no actual release/start date.");
            Guid? expectedProjectGrantId = null;
            if (workOrder.ProjectId.HasValue)
            {
                var project = await _db.Projects.AsNoTracking().FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Id == workOrder.ProjectId.Value, ct);
                if (project == null)
                    exceptions.Add("Work-order validation failed: the linked project is missing or belongs to another company.");
                else
                {
                    expectedProjectGrantId = project.GrantId;
                    var releaseDate = workOrder.ActualStart ?? workOrder.CreatedAt;
                    if (releaseDate.Date < project.StartDate.Date ||
                        project.EndDate.HasValue && releaseDate.Date > project.EndDate.Value.Date ||
                        project.CostCentreId.HasValue && project.CostCentreId != workOrder.CostCentreId)
                        exceptions.Add("Work-order validation failed: project dates or cost-centre attribution do not match the work order.");
                    if (project.GrantId.HasValue && !await _db.Grants.AsNoTracking().AnyAsync(x =>
                        x.CompanyId == companyId && x.Id == project.GrantId.Value &&
                        x.Status == GrantStatus.Active, ct))
                        exceptions.Add("Work-order validation failed: the linked project grant is not active in this company.");
                }
            }

            var movements = await _db.InventoryMovements.Where(x =>
                x.CompanyId == companyId && x.Reference == workOrder.WoNo &&
                (x.MovementType == MovementType.ProductionIssue ||
                 x.MovementType == MovementType.ProductionReceipt))
                .OrderBy(x => x.MovementDate).ThenBy(x => x.CreatedAt).ToListAsync(ct);
            var movementJournalIds = movements.Where(x => x.JournalEntryId.HasValue)
                .Select(x => x.JournalEntryId!.Value).Distinct().ToList();
            var scrapRecords = await _db.ManufacturingScrapRecords.Where(x =>
                x.CompanyId == companyId && x.WorkOrderId == workOrderId).ToListAsync(ct);
            var reworkRecords = await _db.ManufacturingReworkRecords.Where(x =>
                x.CompanyId == companyId && x.WorkOrderId == workOrderId).ToListAsync(ct);
            var productionVariance = await _db.ManufacturingVariances.FirstOrDefaultAsync(x =>
                x.CompanyId == companyId && x.WorkOrderId == workOrderId, ct);
            var controlJournalIds = scrapRecords.Where(x => x.JournalEntryId.HasValue).Select(x => x.JournalEntryId!.Value)
                .Concat(reworkRecords.Where(x => x.JournalEntryId.HasValue).Select(x => x.JournalEntryId!.Value))
                .Concat(productionVariance?.JournalEntryId.HasValue == true
                    ? new[] { productionVariance.JournalEntryId.Value } : Array.Empty<Guid>())
                .Distinct().ToList();
            var absorptionReference = "MFG-ABSORB-" + workOrder.WoNo;
            var journals = await _db.JournalEntries.Include(x => x.Lines).Where(x =>
                x.CompanyId == companyId && x.Source == JournalSource.Manufacturing &&
                (x.Reference == workOrder.WoNo || x.Reference == absorptionReference ||
                 movementJournalIds.Contains(x.Id) || controlJournalIds.Contains(x.Id))).ToListAsync(ct);

            decimal materialIssues = 0m;
            decimal finishedGoodsReceived = 0m;
            foreach (var movement in movements)
            {
                var movementValue = Math.Round(Math.Abs(movement.Quantity) * movement.UnitCost, 6);
                if (movement.MovementType == MovementType.ProductionIssue)
                    materialIssues += movementValue;
                else
                    finishedGoodsReceived += movementValue;

                if (!movement.JournalEntryId.HasValue)
                {
                    exceptions.Add($"Inventory movement {movement.Id:D} has no linked manufacturing journal.");
                    continue;
                }
                var sourceJournal = journals.FirstOrDefault(x => x.Id == movement.JournalEntryId.Value);
                if (sourceJournal == null || sourceJournal.Source != JournalSource.Manufacturing)
                {
                    exceptions.Add($"Inventory movement {movement.Id:D} has no valid manufacturing journal.");
                    continue;
                }
                if (sourceJournal.Status != JournalStatus.Posted)
                    exceptions.Add($"Inventory movement {movement.Id:D} points to a {sourceJournal.Status} journal; source movement and GL must be corrected together.");
                var expectedWipMovement = movement.MovementType == MovementType.ProductionIssue
                    ? movementValue : -movementValue;
                var actualWipMovement = sourceJournal.Lines.Where(x => x.GlAccountId == wipAccountId)
                    .Sum(x => x.Debit - x.Credit);
                if (Math.Abs(actualWipMovement - expectedWipMovement) > 0.000001m)
                    exceptions.Add($"Inventory movement {movement.Id:D} does not reconcile to its WIP GL journal line.");
            }

            var absorptionJournals = journals.Where(x => x.Reference == absorptionReference).ToList();
            foreach (var line in journals.SelectMany(x => x.Lines))
            {
                if (line.ProjectId != workOrder.ProjectId || line.GrantId != expectedProjectGrantId)
                    exceptions.Add($"Manufacturing journal line {line.Id:D} does not preserve the work order's project and grant dimensions.");
            }
            if ((workOrder.TotalLabourCost > 0m || workOrder.TotalOverheadCost > 0m) &&
                absorptionJournals.Count == 0)
                exceptions.Add("Work-order labour/overhead costs have no linked manufacturing absorption journal.");
            var absorptionLines = absorptionJournals.SelectMany(x => x.Lines)
                .Where(x => x.GlAccountId == wipAccountId).ToList();
            var labourWip = absorptionLines.Where(x =>
                x.Narrative?.Contains("Capitalise direct manufacturing labour into WIP", StringComparison.Ordinal) == true)
                .Sum(x => x.Debit - x.Credit);
            var overheadWip = absorptionLines.Where(x =>
                x.Narrative?.Contains("Absorb manufacturing overhead into WIP", StringComparison.Ordinal) == true)
                .Sum(x => x.Debit - x.Credit);
            if (Math.Abs(labourWip - workOrder.TotalLabourCost) > 0.000001m)
                exceptions.Add("Direct manufacturing labour does not reconcile between the work order and WIP GL.");
            if (Math.Abs(overheadWip - workOrder.TotalOverheadCost) > 0.000001m)
                exceptions.Add("Manufacturing overhead does not reconcile between the work order and WIP GL.");
            if (Math.Abs(materialIssues - workOrder.TotalMaterialCost) > 0.000001m)
                exceptions.Add("Material issue movements do not reconcile to the work-order material cost.");

            var postedScrapCost = scrapRecords.Where(x => x.Status == "Posted").Sum(x => x.ScrapCost);
            var postedReworkCost = reworkRecords.Where(x => x.Status == "Posted").Sum(x => x.ReworkCost);
            var controlAccountIds = journals.SelectMany(x => x.Lines).Select(x => x.GlAccountId).Distinct().ToArray();
            var controlAccountTypes = await _db.GlAccounts.Where(x =>
                x.CompanyId == companyId && controlAccountIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.Type, ct);
            if (scrapRecords.Any(x => x.Status != "Posted" || !x.JournalEntryId.HasValue) ||
                Math.Abs(postedScrapCost - workOrder.TotalScrapCost) > 0.000001m ||
                Math.Abs(scrapRecords.Where(x => x.Status == "Posted").Sum(x => x.Quantity) - workOrder.TotalScrapQuantity) > 0.000001m)
                exceptions.Add("Manufacturing scrap records, approvals and WIP write-off journals do not reconcile to the work order.");
            if (reworkRecords.Any(x => x.Status != "Posted" || !x.JournalEntryId.HasValue) ||
                Math.Abs(postedReworkCost - workOrder.TotalReworkCost) > 0.000001m)
                exceptions.Add("Manufacturing rework records and WIP absorption journals do not reconcile to the work order.");

            foreach (var scrap in scrapRecords.Where(x => x.Status == "Posted"))
            {
                var journal = journals.FirstOrDefault(x => x.Id == scrap.JournalEntryId);
                var wipLines = journal?.Lines.Where(x => x.GlAccountId == wipAccountId).ToList() ?? new();
                var expenseLines = journal?.Lines.Where(x => x.GlAccountId != wipAccountId &&
                    controlAccountTypes.TryGetValue(x.GlAccountId, out var type) && type == GlAccountType.Expense).ToList() ?? new();
                if (journal == null || journal.Status != JournalStatus.Posted ||
                    journal.Reference != "MFG-SCRAP-" + scrap.Id.ToString("N") || journal.Lines.Count != 2 ||
                    wipLines.Count != 1 || wipLines[0].Debit != 0m || wipLines[0].Credit != scrap.ScrapCost ||
                    expenseLines.Count != 1 || expenseLines[0].Debit != scrap.ScrapCost || expenseLines[0].Credit != 0m ||
                    journal.Lines.Sum(x => x.Debit) != journal.Lines.Sum(x => x.Credit))
                    exceptions.Add("Scrap record " + scrap.Id + " does not reconcile to its exact posted WIP-credit and scrap-expense journal.");
            }
            foreach (var rework in reworkRecords.Where(x => x.Status == "Posted"))
            {
                var journal = journals.FirstOrDefault(x => x.Id == rework.JournalEntryId);
                var wipLines = journal?.Lines.Where(x => x.GlAccountId == wipAccountId).ToList() ?? new();
                var absorptionLinesForRework = journal?.Lines.Where(x => x.GlAccountId != wipAccountId &&
                    controlAccountTypes.TryGetValue(x.GlAccountId, out var type) && type == GlAccountType.Expense).ToList() ?? new();
                if (journal == null || journal.Status != JournalStatus.Posted ||
                    journal.Reference != "MFG-REWORK-" + rework.Id.ToString("N") || journal.Lines.Count != 2 ||
                    wipLines.Count != 1 || wipLines[0].Debit != rework.ReworkCost || wipLines[0].Credit != 0m ||
                    absorptionLinesForRework.Count != 1 || absorptionLinesForRework[0].Debit != 0m ||
                    absorptionLinesForRework[0].Credit != rework.ReworkCost ||
                    journal.Lines.Sum(x => x.Debit) != journal.Lines.Sum(x => x.Credit))
                    exceptions.Add("Rework record " + rework.Id + " does not reconcile to its exact posted WIP-debit and rework-absorption journal.");
            }
            if (workOrder.RequiresRouting && workOrder.Status == WorkOrderStatus.Completed)
            {
                if (productionVariance == null ||
                    Math.Abs(productionVariance.TotalVariance - workOrder.ProductionVariance) > 0.000001m)
                    exceptions.Add("The completed routed work order has no matching standard-cost production variance record.");
                else if (Math.Abs(productionVariance.TotalVariance) > 0.000001m)
                {
                    var varianceJournal = productionVariance.JournalEntryId.HasValue
                        ? journals.FirstOrDefault(x => x.Id == productionVariance.JournalEntryId.Value) : null;
                    if (varianceJournal == null || varianceJournal.Status != JournalStatus.Posted ||
                        Math.Abs(varianceJournal.Lines.Where(x => x.GlAccountId == wipAccountId)
                            .Sum(x => x.Debit - x.Credit) + productionVariance.TotalVariance) > 0.000001m)
                        exceptions.Add("Production variance does not reconcile to its posted WIP adjustment journal.");
                }
                var operations = await _db.WorkOrderRoutingOperations.Where(x =>
                    x.CompanyId == companyId && x.WorkOrderId == workOrderId).ToListAsync(ct);
                if (operations.Count == 0 || operations.Any(x => x.Status != "Completed"))
                    exceptions.Add("The completed routed work order has incomplete routing operations.");
                if (Math.Abs(finishedGoodsReceived - workOrder.StandardProductionCost) > 0.000001m)
                    exceptions.Add("Finished-goods receipt value does not reconcile to the standard production cost after variance posting.");
                var finalInspection = await _db.ManufacturingInspections.Where(x =>
                    x.CompanyId == companyId && x.WorkOrderId == workOrderId && x.InspectionType == "Final")
                    .OrderByDescending(x => x.InspectionDate).FirstOrDefaultAsync(ct);
                if (finalInspection == null || Math.Abs(finalInspection.AcceptedQuantity - workOrder.QtyProduced) > 0.000001m ||
                    Math.Abs(finalInspection.RejectedQuantity - workOrder.TotalScrapQuantity) > 0.000001m ||
                    finalInspection.ReworkQuantity != 0m)
                    exceptions.Add("Final inspection quantities do not reconcile to accepted output and scrap.");
            }
            else if (workOrder.Status == WorkOrderStatus.Completed)
            {
                if (Math.Abs(movements.Where(x => x.MovementType == MovementType.ProductionReceipt)
                    .Sum(x => x.Quantity) - workOrder.QtyProduced) > 0.000001m)
                    exceptions.Add("Finished-goods receipt quantity does not reconcile to the completed work order output.");
                var completedCost = workOrder.TotalMaterialCost + workOrder.TotalLabourCost + workOrder.TotalOverheadCost;
                if (Math.Abs(finishedGoodsReceived - completedCost) > 0.000001m)
                    exceptions.Add("Finished-goods receipt value does not reconcile to total material, labour and overhead cost.");
            }
            else if (workOrder.Status == WorkOrderStatus.InProgress && finishedGoodsReceived > 0m)
            {
                exceptions.Add("An in-progress work order has a finished-goods receipt; complete or reverse the production lifecycle.");
            }

            var expectedWip = Math.Round(materialIssues + workOrder.TotalLabourCost +
                workOrder.TotalOverheadCost + postedReworkCost - postedScrapCost -
                (workOrder.RequiresRouting ? workOrder.ProductionVariance : 0m) - finishedGoodsReceived, 6);
            var ledgerWip = Math.Round(journals.SelectMany(x => x.Lines)
                .Where(x => x.GlAccountId == wipAccountId).Sum(x => x.Debit - x.Credit), 6);
            var variance = Math.Round(ledgerWip - expectedWip, 6);
            if (Math.Abs(variance) > 0.000001m)
                exceptions.Add($"WIP ledger balance differs from the source roll-forward by {variance:0.######} {company.FunctionalCurrency}.");

            return new WorkOrderWipReconciliation(workOrder.Id, workOrder.WoNo,
                workOrder.Status.ToString(), functionalCurrency,
                Math.Round(materialIssues, 6), workOrder.TotalLabourCost, workOrder.TotalOverheadCost,
                Math.Round(finishedGoodsReceived, 6), expectedWip, ledgerWip, variance,
                exceptions.Count == 0, exceptions);
        }

        private async Task<Guid> ResolveConfiguredAccountAsync(Guid companyId, string key,
            GlAccountType expectedType, string description, CancellationToken ct)
        {
            var setting = await _db.CompanySettings.FirstOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Key == key, ct);
            if (setting == null || !Guid.TryParse(setting.Value, out var accountId) ||
                !await _db.GlAccounts.AnyAsync(x => x.Id == accountId && x.CompanyId == companyId &&
                    x.IsActive && x.IsPostable && x.Type == expectedType, ct))
                throw new InvalidOperationException($"Configure an active, postable {description} account in Manufacturing > Accounting Setup.");
            return accountId;
        }

    }
}