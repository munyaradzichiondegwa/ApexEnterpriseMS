using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services
{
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
                Guid? projectGrantId = null;
                if (wo.ProjectId.HasValue)
                {
                    var project = await _db.Projects.FirstOrDefaultAsync(
                        p => p.Id == wo.ProjectId.Value && p.CompanyId == companyId, token)
                        ?? throw new InvalidOperationException("The work order project does not belong to this company.");
                    if (date.Date < project.StartDate.Date || (project.EndDate.HasValue && date.Date > project.EndDate.Value.Date))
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
                if (bom.StandardBatchQty <= 0m || bom.Lines.Count == 0 ||
                    bom.Lines.Any(l => l.QtyPerUnit <= 0m || l.ScrapFactor < 0m))
                    throw new InvalidOperationException("The bill of materials has invalid batch or component quantities.");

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
                    var movement = await _inventory.IssueAsync(companyId, line.ComponentItemId, null, requiredQty, date,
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
                if (qtyProduced <= 0m || labourCost < 0m || overheadCost < 0m || date == default)
                    throw new InvalidOperationException("Completion requires a positive produced quantity, non-negative labour and overhead costs, and a valid completion date.");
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
                    if (date.Date < project.StartDate.Date ||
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
                        lines.Add(new GlLineRequest(labourAbsorptionAccountId, 0m, labourCost, company.BaseCurrency,
                            1m, wo.CostCentreId, "Apply direct manufacturing labour to WIP",
                            ProjectId: wo.ProjectId));
                    }
                    if (overheadCost > 0m)
                    {
                        var overheadAbsorptionAccountId = await ResolveConfiguredAccountAsync(companyId,
                            "manufacturing.accounting.overheadAbsorptionAccountId", GlAccountType.Expense,
                            "manufacturing overhead absorption", token);
                        lines.Add(new GlLineRequest(wipAccountId, overheadCost, 0m, company.BaseCurrency,
                            1m, wo.CostCentreId, "Absorb manufacturing overhead into WIP",
                            ProjectId: wo.ProjectId));
                        lines.Add(new GlLineRequest(overheadAbsorptionAccountId, 0m, overheadCost, company.BaseCurrency,
                            1m, wo.CostCentreId, "Apply manufacturing overhead to WIP",
                            ProjectId: wo.ProjectId));
                    }
                    await _gl.PostAsync(companyId, date, JournalSource.Manufacturing,
                        $"Manufacturing labour and overhead absorption: {wo.WoNo}",
                        $"MFG-ABSORB-{wo.WoNo}", lines, token);
                }

                await _inventory.ReceiveAsync(companyId, finishedItem.Id, null, qtyProduced, unitCost, date,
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