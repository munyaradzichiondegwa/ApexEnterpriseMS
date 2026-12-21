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
            var components = await _db.InventoryItems
                .Where(i => i.CompanyId == companyId && i.IsActive && componentIds.Contains(i.Id))
                .ToDictionaryAsync(i => i.Id, ct);

            if (components.Count != componentIds.Count)
                throw new InvalidOperationException("Every BOM component must be an active inventory item in this company.");

            decimal totalBatchCost = 0m;
            foreach (var line in bom.Lines)
            {
                var component = components[line.ComponentItemId];
                var quantityIncludingScrap = line.QtyPerUnit * (1m + line.ScrapFactor);
                totalBatchCost += quantityIncludingScrap * component.AverageCost;
            }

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
            decimal labourCost, decimal overheadCost, DateTime date, CancellationToken ct = default)
        {
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"manufacturing:work-order:{companyId:N}:{workOrderId:N}", token);

                var wo = await _db.WorkOrders.FirstOrDefaultAsync(
                    w => w.Id == workOrderId && w.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Work order not found.");
                if (wo.Status != WorkOrderStatus.InProgress)
                    throw new InvalidOperationException("Only in-progress work orders can be completed.");
                if (qtyProduced <= 0m || qtyProduced > wo.QtyToProduce || labourCost < 0m || overheadCost < 0m || date == default)
                    throw new InvalidOperationException("Completion requires a positive produced quantity not exceeding the released work-order quantity, non-negative labour and overhead costs, and a valid completion date.");
                if (Math.Abs(qtyProduced - wo.QtyToProduce) > 0.000001m)
                    throw new InvalidOperationException("Partial production closeout is not supported until scrap, rework and residual WIP are recorded separately; the completed quantity must equal the released quantity.");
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
                var totalCost = wo.TotalMaterialCost + labourCost + overheadCost;
                var unitCost = Math.Round(totalCost / qtyProduced, 6);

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
            var absorptionReference = $"MFG-ABSORB-{workOrder.WoNo}";
            var journals = await _db.JournalEntries.Include(x => x.Lines).Where(x =>
                x.CompanyId == companyId && x.Source == JournalSource.Manufacturing &&
                (x.Reference == workOrder.WoNo || x.Reference == absorptionReference ||
                 movementJournalIds.Contains(x.Id))).ToListAsync(ct);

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
                x.Narrative.Contains("Capitalise direct manufacturing labour into WIP", StringComparison.Ordinal))
                .Sum(x => x.Debit - x.Credit);
            var overheadWip = absorptionLines.Where(x =>
                x.Narrative.Contains("Absorb manufacturing overhead into WIP", StringComparison.Ordinal))
                .Sum(x => x.Debit - x.Credit);
            if (Math.Abs(labourWip - workOrder.TotalLabourCost) > 0.000001m)
                exceptions.Add("Direct manufacturing labour does not reconcile between the work order and WIP GL.");
            if (Math.Abs(overheadWip - workOrder.TotalOverheadCost) > 0.000001m)
                exceptions.Add("Manufacturing overhead does not reconcile between the work order and WIP GL.");
            if (Math.Abs(materialIssues - workOrder.TotalMaterialCost) > 0.000001m)
                exceptions.Add("Material issue movements do not reconcile to the work-order material cost.");

            if (workOrder.Status == WorkOrderStatus.Completed)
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
                workOrder.TotalOverheadCost - finishedGoodsReceived, 6);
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