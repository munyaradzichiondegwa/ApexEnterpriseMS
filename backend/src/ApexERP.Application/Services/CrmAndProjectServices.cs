using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services
{
    public record SalesOrderLineRequest(Guid InventoryItemId, decimal Quantity, decimal UnitPrice);

    /// <summary>PRD Module 12 (CRM & Sales): lead pipeline management and sales order to AR-invoice conversion.</summary>
    public class CrmService
    {
        private readonly ApexErpDbContext _db;
        private readonly ArService _ar;

        public CrmService(ApexErpDbContext db, ArService ar)
        {
            _db = db;
            _ar = ar;
        }

        public async Task<CrmLead> ConvertLeadStatusAsync(Guid companyId, Guid leadId, LeadStatus newStatus, CancellationToken ct = default)
        {
            if (!Enum.IsDefined(newStatus))
                throw new InvalidOperationException("The requested lead status is not recognised.");

            var lead = await _db.CrmLeads.FirstOrDefaultAsync(l => l.Id == leadId && l.CompanyId == companyId, ct)
                ?? throw new InvalidOperationException("Lead not found.");

            var allowed = lead.Status switch
            {
                LeadStatus.New => newStatus is LeadStatus.Contacted or LeadStatus.Lost,
                LeadStatus.Contacted => newStatus is LeadStatus.Qualified or LeadStatus.Lost,
                LeadStatus.Qualified => newStatus is LeadStatus.Won or LeadStatus.Lost,
                // A lost prospect may be deliberately re-opened after a new engagement.
                LeadStatus.Lost => newStatus == LeadStatus.Contacted,
                // Won is terminal; subsequent commercial activity belongs to the customer
                // and sales-order lifecycle, not to a prospect lead.
                LeadStatus.Won => false,
                _ => false
            };

            if (newStatus == lead.Status)
                return lead;
            if (!allowed)
                throw new InvalidOperationException($"Lead status cannot move from {lead.Status} to {newStatus}.");

            lead.Status = newStatus;
            await _db.SaveChangesAsync(ct);
            return lead;
        }

        public Task<SalesOrder> CreateSalesOrderAsync(Guid companyId, Guid customerId, DateTime orderDate,
            IEnumerable<SalesOrderLineRequest> lines, CancellationToken ct = default)
        {
            var requestedLines = lines?.ToList();
            if (requestedLines == null || requestedLines.Count == 0 ||
                requestedLines.Any(l => l.InventoryItemId == Guid.Empty || l.Quantity <= 0m || l.UnitPrice < 0m))
                throw new InvalidOperationException("A sales order requires at least one valid item line with positive quantity and non-negative unit price.");

            return _db.InTransactionAsync(async token =>
            {
                // Sales orders are currency-bearing records in the company-configuration guard.
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                return await CreateSalesOrderCoreAsync(companyId, customerId, orderDate, requestedLines, token);
            }, ct);
        }

        private async Task<SalesOrder> CreateSalesOrderCoreAsync(Guid companyId, Guid customerId, DateTime orderDate,
            IEnumerable<SalesOrderLineRequest> lines, CancellationToken ct = default)
        {
            var requestedLines = lines.ToList();
            if (requestedLines.Count == 0 || requestedLines.Any(l => l.InventoryItemId == Guid.Empty || l.Quantity <= 0m || l.UnitPrice < 0m))
                throw new InvalidOperationException("A sales order requires at least one valid item line with positive quantity and non-negative unit price.");
            var customer = await _db.Customers.FirstOrDefaultAsync(c => c.Id == customerId &&
                c.CompanyId == companyId && c.IsActive, ct)
                ?? throw new InvalidOperationException("The customer must be active and belong to this company.");
            var orderCurrency = customer.Currency.Trim().ToUpperInvariant();
            if (orderCurrency.Length != 3 || orderCurrency.Any(c => c < 'A' || c > 'Z'))
                throw new InvalidOperationException("The customer must have a valid three-letter transaction currency.");
            var itemIds = requestedLines.Select(l => l.InventoryItemId).Distinct().ToList();
            var items = await _db.InventoryItems.Where(i => itemIds.Contains(i.Id) && i.CompanyId == companyId && i.IsActive).ToListAsync(ct);
            if (items.Count != itemIds.Count)
                throw new InvalidOperationException("Every sales-order item must be active and belong to this company.");
            var lineEntities = requestedLines.Select(l => new SalesOrderLine
            {
                InventoryItemId = l.InventoryItemId,
                Quantity = l.Quantity,
                UnitPrice = l.UnitPrice,
                LineTotal = Math.Round(l.Quantity * l.UnitPrice, 6)
            }).ToList();

            var prefix = $"SO-{DateTime.UtcNow:yyyy}-";
            // Serialise concurrent number generation (the lock lasts until the request's transaction ends).
            await _db.TryAcquireTransactionLockAsync($"docno:{companyId:N}:{prefix}", ct);
            var count = await _db.SalesOrders.IgnoreQueryFilters().CountAsync(o => o.CompanyId == companyId && o.OrderNo.StartsWith(prefix), ct);

            var order = new SalesOrder
            {
                CompanyId = companyId,
                OrderNo = $"{prefix}{(count + 1):D5}",
                CustomerId = customerId,
                OrderDate = orderDate,
                Currency = orderCurrency,
                Status = SalesOrderStatus.Draft,
                Total = lineEntities.Sum(l => l.LineTotal),
                Lines = lineEntities
            };
            _db.SalesOrders.Add(order);
            await _db.SaveChangesAsync(ct);
            return order;
        }

        /// <summary>Converts a confirmed sales order into a draft AR invoice, carrying over lines
        /// (no VAT code applied here -- assigned by the AR clerk before posting, per PRD workflow).</summary>
        public async Task<ArInvoice> ConvertToInvoiceAsync(Guid companyId, Guid salesOrderId, Guid incomeAccountId,
            Guid vatControlAccountId, CancellationToken ct = default)
        {
            return await _db.InTransactionAsync(async token =>
            {
                // Global lock order: accounting configuration before the sales-order document lock.
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                // The order-state check, invoice creation and order transition form one atomic
                // operation. Serialise retries across API instances so two concurrent requests
                // cannot both convert the same confirmed order into separate AR invoices.
                await _db.AcquireTransactionLockAsync(
                    $"crm:sales-order-invoice:{companyId:N}:{salesOrderId:N}", token);

                var order = await _db.SalesOrders.Include(o => o.Lines)
                    .FirstOrDefaultAsync(o => o.Id == salesOrderId && o.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Sales order not found.");

                // A retry after a successful conversion is idempotent: return the same invoice
                // rather than reporting a misleading failure or creating a duplicate receivable.
                if (order.ArInvoiceId.HasValue)
                    return await _db.ArInvoices.FirstOrDefaultAsync(i =>
                        i.Id == order.ArInvoiceId.Value && i.CompanyId == companyId, token)
                        ?? throw new InvalidOperationException("The sales order has a linked AR invoice identifier but the invoice is missing.");

                if (order.Status is not (SalesOrderStatus.Confirmed or SalesOrderStatus.Fulfilled))
                    throw new InvalidOperationException("Only confirmed or fulfilled sales orders can be invoiced.");

                var wasFulfilled = order.Status == SalesOrderStatus.Fulfilled;
                var customer = await _db.Customers.FirstOrDefaultAsync(c =>
                    c.Id == order.CustomerId && c.CompanyId == companyId && c.IsActive, token)
                    ?? throw new InvalidOperationException("The sales-order customer must remain active and belong to this company.");
                var itemIds = order.Lines.Select(l => l.InventoryItemId).Distinct().ToList();
                var items = await _db.InventoryItems.Where(i =>
                    itemIds.Contains(i.Id) && i.CompanyId == companyId && i.IsActive).ToListAsync(token);
                if (items.Count != itemIds.Count)
                    throw new InvalidOperationException("Every sales-order item must remain active and belong to this company before invoicing.");
                var incomeAccountIds = items.Where(i => i.SalesAccountId.HasValue)
                    .Select(i => i.SalesAccountId!.Value).Append(incomeAccountId).Distinct().ToList();
                var validIncomeAccounts = await _db.GlAccounts.Where(a =>
                    incomeAccountIds.Contains(a.Id) && a.CompanyId == companyId &&
                    a.IsActive && a.Type == GlAccountType.Income).Select(a => a.Id).ToListAsync(token);
                if (validIncomeAccounts.Count != incomeAccountIds.Count)
                    throw new InvalidOperationException("Sales income accounts must be active same-company Income accounts.");
                var lineRequests = order.Lines.Select(l =>
                {
                    var item = items.First(i => i.Id == l.InventoryItemId);
                    return new ArInvoiceLineRequest(item.Name, l.Quantity, l.UnitPrice, null,
                        item.SalesAccountId ?? incomeAccountId, SalesOrderLineId: l.Id, InventoryItemId: l.InventoryItemId);
                });

                var company = await _db.Companies.FirstOrDefaultAsync(c => c.Id == companyId, token)
                    ?? throw new InvalidOperationException("Company not found.");
                var functionalCurrency = company.FunctionalCurrency.Trim().ToUpperInvariant();
                // Legacy orders pre-dating the immutable currency snapshot must be reconciled
                // explicitly. Falling back to the customer's current currency can silently
                // redenominate an already-agreed sale.
                if (string.IsNullOrWhiteSpace(order.Currency) || order.Currency.Length != 3 ||
                    order.Currency.Any(c => c < 'A' || c > 'Z'))
                    throw new InvalidOperationException("The sales order has no valid transaction-currency snapshot. Reconcile its original currency before invoicing.");
                var invoiceCurrency = order.Currency;
                var fxRate = 1m;
                if (!string.Equals(invoiceCurrency, functionalCurrency, StringComparison.OrdinalIgnoreCase))
                {
                    var direct = await _db.ExchangeRates.Where(r => r.CompanyId == companyId &&
                        r.FromCurrency == invoiceCurrency && r.ToCurrency == functionalCurrency &&
                        r.RateDate <= order.OrderDate.Date && r.Rate > 0 &&
                        r.ApprovedBy.HasValue && r.ApprovedAt.HasValue &&
                        !string.IsNullOrWhiteSpace(r.RateSource) &&
                        !string.Equals(r.RateSource.Trim(), "Unspecified", StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(r.SourceReference))
                        .OrderByDescending(r => r.RateDate).FirstOrDefaultAsync(token);
                    if (direct != null) fxRate = direct.Rate;
                    else
                    {
                        var inverse = await _db.ExchangeRates.Where(r => r.CompanyId == companyId &&
                            r.FromCurrency == functionalCurrency && r.ToCurrency == invoiceCurrency &&
                            r.RateDate <= order.OrderDate.Date && r.Rate > 0 &&
                        r.ApprovedBy.HasValue && r.ApprovedAt.HasValue &&
                        !string.IsNullOrWhiteSpace(r.RateSource) &&
                        !string.Equals(r.RateSource.Trim(), "Unspecified", StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(r.SourceReference))
                            .OrderByDescending(r => r.RateDate).FirstOrDefaultAsync(token);
                        if (inverse == null)
                            throw new InvalidOperationException($"No exchange rate is configured from {invoiceCurrency} to {functionalCurrency} for the invoice date.");
                        fxRate = 1m / inverse.Rate;
                    }
                }

                var invoice = await _ar.CreateInvoiceAsync(companyId, order.CustomerId, order.OrderDate,
                    invoiceCurrency, fxRate, lineRequests, vatControlAccountId, null, token);
                order.ArInvoiceId = invoice.Id;
                order.Status = wasFulfilled ? SalesOrderStatus.Fulfilled : SalesOrderStatus.Invoiced;
                await _db.SaveChangesAsync(token);
                return invoice;
            }, ct);
        }
    }

    /// <summary>PRD Module 13 (Project Management): project cost tracking via approved timesheets
    /// rolled up against budget, feeding cost-centre reporting.</summary>
    public class ProjectService
    {
        private readonly ApexErpDbContext _db;
        private readonly GlPostingService? _gl;
        private readonly ArService? _ar;

        // The one-argument constructor keeps read-only project reporting callers lightweight.
        public ProjectService(ApexErpDbContext db)
        {
            _db = db;
        }

        public ProjectService(ApexErpDbContext db, GlPostingService gl)
        {
            _db = db;
            _gl = gl;
        }

        public ProjectService(ApexErpDbContext db, GlPostingService gl, ArService ar)
        {
            _db = db;
            _gl = gl;
            _ar = ar;
        }

        public async Task<ProjectResourcePlan> CreateResourcePlanAsync(Guid companyId, Guid projectId,
            string resourceType, string resourceName, Guid? employeeId, Guid? inventoryItemId, Guid? vendorId,
            Guid? warehouseId, string unitOfMeasure, decimal plannedQuantity, decimal plannedUnitCost,
            DateTime startDate, DateTime? endDate, Guid preparedBy, string? notes = null,
            CancellationToken ct = default)
        {
            var normalizedType = (resourceType ?? string.Empty).Trim();
            if (preparedBy == Guid.Empty || string.IsNullOrWhiteSpace(resourceName) ||
                string.IsNullOrWhiteSpace(unitOfMeasure) || plannedQuantity <= 0m || plannedUnitCost < 0m ||
                startDate == default || (endDate.HasValue && endDate.Value.Date < startDate.Date))
                throw new InvalidOperationException("A resource name, unit, positive quantity, non-negative unit cost, valid dates and preparer are required.");
            var targetCount = (employeeId.HasValue ? 1 : 0) + (inventoryItemId.HasValue ? 1 : 0) + (vendorId.HasValue ? 1 : 0);
            if (targetCount != 1 ||
                (normalizedType == "Employee" && !employeeId.HasValue) ||
                (normalizedType == "InventoryItem" && !inventoryItemId.HasValue) ||
                (normalizedType == "Vendor" && !vendorId.HasValue) ||
                normalizedType is not ("Employee" or "InventoryItem" or "Vendor"))
                throw new InvalidOperationException("A resource plan must identify exactly one company-owned Employee, InventoryItem or Vendor matching its resource type.");

            return await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync("project-closeout:" + companyId.ToString("N") + ":" + projectId.ToString("N"), token);
                await _db.AcquireTransactionLockAsync("project-resource-plan:" + companyId.ToString("N") + ":" + projectId.ToString("N"), token);
                var project = await _db.Projects.FirstOrDefaultAsync(x => x.Id == projectId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Project not found in this company.");
                if (project.Status is not (ProjectStatus.Planning or ProjectStatus.Active))
                    throw new InvalidOperationException("Resource plans cannot be created for a closed or completed project.");
                if (startDate.Date < project.StartDate.Date || (project.EndDate.HasValue &&
                    (startDate.Date > project.EndDate.Value.Date || (endDate.HasValue && endDate.Value.Date > project.EndDate.Value.Date))))
                    throw new InvalidOperationException("Resource plan dates must fall within the project delivery window.");

                if (employeeId.HasValue && !await _db.Employees.AnyAsync(x =>
                    x.Id == employeeId.Value && x.CompanyId == companyId, token))
                    throw new InvalidOperationException("The planned employee does not belong to this company.");
                if (inventoryItemId.HasValue)
                {
                    var inventoryItem = await _db.InventoryItems.FirstOrDefaultAsync(x =>
                        x.Id == inventoryItemId.Value && x.CompanyId == companyId && x.IsActive, token)
                        ?? throw new InvalidOperationException("The planned inventory item is not active in this company.");
                    if (!string.Equals(inventoryItem.UnitOfMeasure.Trim(), unitOfMeasure.Trim(),
                        StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("The resource-plan unit of measure must match the inventory item's base unit; convert quantities before creating the plan.");
                }
                if (vendorId.HasValue && !await _db.Vendors.AnyAsync(x =>
                    x.Id == vendorId.Value && x.CompanyId == companyId && x.IsApproved && !x.IsBlacklisted, token))
                    throw new InvalidOperationException("The planned vendor is not active in this company.");
                if (warehouseId.HasValue && !await _db.Warehouses.AnyAsync(x =>
                    x.Id == warehouseId.Value && x.CompanyId == companyId && x.IsActive, token))
                    throw new InvalidOperationException("The resource warehouse is not active in this company.");

                // Actuals are reconciled from employee timesheets, project stock issues or
                // vendor receipts/returns. Those source records do not carry a resource-plan
                // identifier, so overlapping plans for the same source identity would claim
                // the same actual activity twice. Serialize on the project plan lock above and
                // reject overlapping active/completed allocations until source-level splitting
                // is explicitly supported.
                var overlappingResourcePlan = await _db.ProjectResourcePlans.AnyAsync(x =>
                    x.CompanyId == companyId && x.ProjectId == projectId &&
                    (x.Status == "Draft" || x.Status == "Approved" || x.Status == "Completed") &&
                    (!endDate.HasValue || x.StartDate.Date <= endDate.Value.Date) &&
                    (!x.EndDate.HasValue || x.EndDate.Value.Date >= startDate.Date) &&
                    ((normalizedType == "Employee" && x.ResourceType == "Employee" && x.EmployeeId == employeeId) ||
                     (normalizedType == "InventoryItem" && x.ResourceType == "InventoryItem" &&
                        x.InventoryItemId == inventoryItemId && x.WarehouseId == warehouseId) ||
                     (normalizedType == "Vendor" && x.ResourceType == "Vendor" &&
                        x.VendorId == vendorId && x.WarehouseId == warehouseId)), token);
                if (overlappingResourcePlan)
                    throw new InvalidOperationException("This employee, inventory item/warehouse or vendor/warehouse already has a resource plan whose delivery dates overlap; split source activity by non-overlapping periods so actuals cannot be claimed twice.");

                var existingPlans = await _db.ProjectResourcePlans.Where(x =>
                    x.CompanyId == companyId && x.ProjectId == projectId &&
                    (x.Status == "Draft" || x.Status == "Approved"))
                    .SumAsync(x => x.PlannedQuantity * x.PlannedUnitCost, token);
                var postedCosts = await _db.ProjectCostJournals.Where(x =>
                    x.CompanyId == companyId && x.ProjectId == projectId && x.Status == "Posted")
                    .SumAsync(x => x.Amount, token);
                var plannedCost = plannedQuantity * plannedUnitCost;
                if (project.Budget > 0m && existingPlans + postedCosts + plannedCost > project.Budget)
                    throw new InvalidOperationException("The resource plan would exceed the remaining project budget.");

                var plan = new ProjectResourcePlan
                {
                    CompanyId = companyId, ProjectId = projectId, ResourceType = normalizedType,
                    ResourceName = resourceName.Trim(), EmployeeId = employeeId, InventoryItemId = inventoryItemId,
                    VendorId = vendorId, WarehouseId = warehouseId, UnitOfMeasure = unitOfMeasure.Trim(),
                    PlannedQuantity = plannedQuantity, PlannedUnitCost = plannedUnitCost,
                    StartDate = startDate, EndDate = endDate, Status = "Draft",
                    PreparedBy = preparedBy, Notes = notes
                };
                _db.ProjectResourcePlans.Add(plan);
                await _db.SaveChangesAsync(token);
                return plan;
            }, ct);
        }

        public async Task<ProjectResourcePlan> ApproveResourcePlanAsync(Guid companyId, Guid planId,
            Guid approvedBy, CancellationToken ct = default)
        {
            if (approvedBy == Guid.Empty) throw new InvalidOperationException("An approving user is required.");
            return await _db.InTransactionAsync(async token =>
            {
                var plan = await _db.ProjectResourcePlans.FirstOrDefaultAsync(x =>
                    x.Id == planId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Project resource plan not found.");
                await _db.AcquireTransactionLockAsync("project-closeout:" + companyId.ToString("N") + ":" + plan.ProjectId.ToString("N"), token);
                await _db.AcquireTransactionLockAsync("project-resource-plan:" + companyId.ToString("N") + ":" + plan.ProjectId.ToString("N"), token);
                // Refresh the tracked record after waiting for the transaction lock.
                await _db.Entry(plan).ReloadAsync(token);
                if (plan.Status != "Draft" || plan.PreparedBy == approvedBy)
                    throw new InvalidOperationException("Only a draft resource plan may be approved by a user other than its preparer.");
                var project = await _db.Projects.FirstOrDefaultAsync(x =>
                    x.Id == plan.ProjectId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Project not found.");
                if (project.Status is not (ProjectStatus.Planning or ProjectStatus.Active))
                    throw new InvalidOperationException("A resource plan cannot be approved for a closed project.");
                plan.Status = "Approved";
                plan.ApprovedBy = approvedBy;
                plan.ApprovedAt = DateTime.UtcNow;
                await _db.SaveChangesAsync(token);
                return plan;
            }, ct);
        }

        public async Task<ProjectResourcePlan> CompleteResourcePlanAsync(Guid companyId, Guid planId,
            decimal actualQuantity, decimal actualCost, Guid completedBy, CancellationToken ct = default)
        {
            if (actualQuantity < 0m || actualCost < 0m || completedBy == Guid.Empty)
                throw new InvalidOperationException("Actual resource quantity and cost must be non-negative, with a completing user.");
            return await _db.InTransactionAsync(async token =>
            {
                var plan = await _db.ProjectResourcePlans.FirstOrDefaultAsync(x =>
                    x.Id == planId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Project resource plan not found.");
                await _db.AcquireTransactionLockAsync("project-closeout:" + companyId.ToString("N") + ":" + plan.ProjectId.ToString("N"), token);
                await _db.AcquireTransactionLockAsync("project-resource-plan:" + companyId.ToString("N") + ":" + plan.ProjectId.ToString("N"), token);
                // Refresh the tracked record after waiting for the transaction lock.
                await _db.Entry(plan).ReloadAsync(token);
                if (plan.Status != "Approved" || plan.ApprovedBy == completedBy)
                    throw new InvalidOperationException("Only an approved resource plan may be completed by a user other than its approver.");
                if (actualQuantity > plan.PlannedQuantity)
                    throw new InvalidOperationException("Actual resource quantity exceeds the approved plan; replan and reapprove the overrun before completion.");
                var project = await _db.Projects.FirstOrDefaultAsync(x =>
                    x.Id == plan.ProjectId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Project not found.");
                if (project.Status is not (ProjectStatus.Planning or ProjectStatus.Active))
                    throw new InvalidOperationException("A resource plan cannot be completed after project closure.");
                if (plan.ResourceType == "Employee")
                {
                    var approvedHours = await _db.Timesheets.Where(x =>
                        x.CompanyId == companyId && x.ProjectId == project.Id &&
                        x.EmployeeId == plan.EmployeeId && x.IsApproved &&
                        x.Date >= plan.StartDate && (!plan.EndDate.HasValue || x.Date <= plan.EndDate.Value))
                        .SumAsync(x => x.Hours, token);
                    if (Math.Abs(approvedHours - actualQuantity) > 0.000001m)
                        throw new InvalidOperationException("Employee resource actual quantity must reconcile exactly to approved project timesheet hours within the resource-plan dates.");
                    var evidencedEmployeeCost = Math.Round(approvedHours * plan.PlannedUnitCost, 2, MidpointRounding.AwayFromZero);
                    if (Math.Abs(evidencedEmployeeCost - actualCost) > 0.01m)
                        throw new InvalidOperationException("Employee resource actual cost must reconcile to approved timesheet hours at the approved resource-plan rate.");
                }
                else if (plan.ResourceType == "InventoryItem")
                {
                    // Material actuals are derived only from project-tagged stock issues. GRN
                    // receipts and supplier returns are not consumption and must not inflate use.
                    var projectIssues = _db.InventoryMovements.Where(x =>
                        x.CompanyId == companyId && x.ProjectId == project.Id &&
                        x.InventoryItemId == plan.InventoryItemId &&
                        x.WarehouseId == plan.WarehouseId &&
                        x.MovementDate >= plan.StartDate &&
                        (!plan.EndDate.HasValue || x.MovementDate <= plan.EndDate.Value) &&
                        x.Quantity < 0m && x.MovementType != MovementType.SupplierReturn);
                    var issuedQuantity = await projectIssues.SumAsync(x => (decimal?)(-x.Quantity), token) ?? 0m;
                    var issuedCost = Math.Round(await projectIssues.SumAsync(
                        x => (decimal?)(-x.Quantity * x.UnitCost), token) ?? 0m, 2, MidpointRounding.AwayFromZero);
                    if (Math.Abs(issuedQuantity - actualQuantity) > 0.000001m)
                        throw new InvalidOperationException("Inventory resource actual quantity must reconcile exactly to project-tagged stock issues for the planned item, warehouse and delivery dates.");
                    if (Math.Abs(issuedCost - actualCost) > 0.01m)
                        throw new InvalidOperationException("Inventory resource actual cost must reconcile to the carrying cost of project-tagged stock issues.");
                }
                else if (plan.ResourceType == "Vendor")
                {
                    // Vendor actuals are net accepted GRN quantities and values, less posted
                    // supplier returns, for purchase orders explicitly committed to this project.
                    var receipts = await (from line in _db.GoodsReceiptLines
                        join receipt in _db.GoodsReceipts on line.GoodsReceiptId equals receipt.Id
                        join po in _db.PurchaseOrders on receipt.PurchaseOrderId equals po.Id
                        where receipt.CompanyId == companyId && po.CompanyId == companyId &&
                            line.InventoryMovementId.HasValue &&
                            _db.InventoryMovements.Any(m => m.CompanyId == companyId &&
                                m.Id == line.InventoryMovementId.Value &&
                                m.InventoryItemId == line.InventoryItemId &&
                                m.WarehouseId == receipt.WarehouseId &&
                                m.MovementType == MovementType.GRN && m.Reference == receipt.GrnNo &&
                                m.MovementDate.Date == receipt.ReceiptDate.Date &&
                                m.Quantity == line.QuantityReceived && m.UnitCost == line.UnitCost &&
                                m.JournalEntryId.HasValue &&
                                _db.JournalEntries.Any(j => j.CompanyId == companyId &&
                                    j.Id == m.JournalEntryId.Value && j.Source == JournalSource.Inventory &&
                                    j.Reference == receipt.GrnNo && j.EntryDate.Date == receipt.ReceiptDate.Date &&
                                    j.Status == JournalStatus.Posted)) &&
                            po.ProjectId == project.Id && po.VendorId == plan.VendorId &&
                            receipt.WarehouseId == plan.WarehouseId &&
                            receipt.ReceiptDate >= plan.StartDate &&
                            (!plan.EndDate.HasValue || receipt.ReceiptDate <= plan.EndDate.Value)
                        select new { line.QuantityReceived, line.UnitCost }).ToListAsync(token);
                    var returned = await (from line in _db.SupplierReturnLines
                        join supplierReturn in _db.SupplierReturns on line.SupplierReturnId equals supplierReturn.Id
                        join receiptLine in _db.GoodsReceiptLines on line.GoodsReceiptLineId equals receiptLine.Id
                        join receipt in _db.GoodsReceipts on supplierReturn.GoodsReceiptId equals receipt.Id
                        join po in _db.PurchaseOrders on supplierReturn.PurchaseOrderId equals po.Id
                        where line.CompanyId == companyId && supplierReturn.CompanyId == companyId &&
                            receiptLine.GoodsReceiptId == receipt.Id &&
                            receiptLine.InventoryMovementId.HasValue &&
                            _db.InventoryMovements.Any(m => m.CompanyId == companyId &&
                                m.Id == receiptLine.InventoryMovementId.Value &&
                                m.InventoryItemId == receiptLine.InventoryItemId &&
                                m.MovementType == MovementType.GRN && m.Reference == receipt.GrnNo &&
                                m.MovementDate.Date == receipt.ReceiptDate.Date &&
                                m.Quantity == receiptLine.QuantityReceived && m.UnitCost == receiptLine.UnitCost &&
                                m.JournalEntryId.HasValue &&
                                _db.JournalEntries.Any(j => j.CompanyId == companyId &&
                                    j.Id == m.JournalEntryId.Value && j.Source == JournalSource.Inventory &&
                                    j.Reference == receipt.GrnNo && j.EntryDate.Date == receipt.ReceiptDate.Date &&
                                    j.Status == JournalStatus.Posted)) &&
                            po.CompanyId == companyId && receipt.CompanyId == companyId &&
                            supplierReturn.Status == "Posted" &&
                            po.ProjectId == project.Id &&
                            po.VendorId == plan.VendorId && receipt.WarehouseId == plan.WarehouseId &&
                            supplierReturn.ReturnDate >= plan.StartDate &&
                            (!plan.EndDate.HasValue || supplierReturn.ReturnDate <= plan.EndDate.Value)
                        select new { line.Quantity, line.UnitCost }).ToListAsync(token);
                    var receivedQuantity = receipts.Sum(x => x.QuantityReceived);
                    var receivedCost = receipts.Sum(x => x.QuantityReceived * x.UnitCost);
                    var returnedQuantity = returned.Sum(x => x.Quantity);
                    var returnedCost = returned.Sum(x => x.Quantity * x.UnitCost);
                    var netReceivedQuantity = receivedQuantity - returnedQuantity;
                    var netReceivedCost = Math.Round(receivedCost - returnedCost, 2, MidpointRounding.AwayFromZero);
                    if (Math.Abs(netReceivedQuantity - actualQuantity) > 0.000001m)
                        throw new InvalidOperationException("Vendor resource actual quantity must reconcile to project purchase-order goods receipts net of posted supplier returns.");
                    if (Math.Abs(netReceivedCost - actualCost) > 0.01m)
                        throw new InvalidOperationException("Vendor resource actual cost must reconcile to project goods receipts net of posted supplier returns.");
                }
                var postedCosts = await _db.ProjectCostJournals.Where(x =>
                    x.CompanyId == companyId && x.ProjectId == project.Id && x.Status == "Posted")
                    .SumAsync(x => x.Amount, token);
                var planTimesheetIds = await _db.Timesheets.Where(x =>
                    x.CompanyId == companyId && x.ProjectId == project.Id && x.EmployeeId == plan.EmployeeId &&
                    x.IsApproved && x.Date >= plan.StartDate && (!plan.EndDate.HasValue || x.Date <= plan.EndDate.Value))
                    .Select(x => x.Id).ToListAsync(token);
                var alreadyPostedPlanTimesheetCost = await _db.ProjectCostJournals.Where(x =>
                    x.CompanyId == companyId && x.ProjectId == project.Id && x.Status == "Posted" &&
                    x.SourceType == "Timesheet" && planTimesheetIds.Contains(x.SourceId))
                    .SumAsync(x => x.Amount, token);
                var otherApprovedPlans = await _db.ProjectResourcePlans.Where(x =>
                    x.CompanyId == companyId && x.ProjectId == project.Id && x.Id != plan.Id &&
                    (x.Status == "Draft" || x.Status == "Approved"))
                    .SumAsync(x => x.PlannedQuantity * x.PlannedUnitCost, token);
                var budgetConsumed = postedCosts - alreadyPostedPlanTimesheetCost +
                    Math.Max(actualCost, alreadyPostedPlanTimesheetCost) + otherApprovedPlans;
                if (project.Budget > 0m && budgetConsumed > project.Budget)
                    throw new InvalidOperationException("Actual resource cost would exceed the remaining project budget.");
                plan.ActualQuantity = actualQuantity;
                plan.ActualCost = actualCost;
                plan.Status = "Completed";
                plan.CompletedBy = completedBy;
                plan.CompletedAt = DateTime.UtcNow;
                await _db.SaveChangesAsync(token);
                return plan;
            }, ct);
        }

        public async Task<ProjectMilestone> CreateMilestoneAsync(Guid companyId, Guid projectId,
            string name, string? description, DateTime dueDate, decimal amount, string? currency,
            decimal exchangeRate, Guid revenueAccountId, Guid arControlAccountId,
            Guid vatControlAccountId, Guid vatOutputAccountId, Guid? taxCodeId,
            Guid preparedBy, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(name) || dueDate == default || amount <= 0m ||
                exchangeRate <= 0m || preparedBy == Guid.Empty)
                throw new InvalidOperationException("A milestone name, due date, positive amount, exchange rate and preparer are required; currency defaults to the company functional currency.");
            return await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                var companyCurrency = await _db.Companies.Where(c => c.Id == companyId)
                    .Select(c => c.FunctionalCurrency).SingleOrDefaultAsync(token);
                currency = (string.IsNullOrWhiteSpace(currency) ? companyCurrency : currency)?.Trim().ToUpperInvariant();
                if (string.IsNullOrWhiteSpace(currency) || currency.Length != 3 ||
                    currency.Any(ch => ch < 'A' || ch > 'Z'))
                    throw new InvalidOperationException("Project milestone currency must be a valid company functional or explicitly selected ISO currency.");
                await _db.AcquireTransactionLockAsync("project-closeout:" + companyId.ToString("N") + ":" + projectId.ToString("N"), token);
                await _db.AcquireTransactionLockAsync("project-milestone:" + companyId.ToString("N") + ":" + projectId.ToString("N"), token);
                var project = await _db.Projects.FirstOrDefaultAsync(x => x.Id == projectId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Project not found in this company.");
                if (project.Status is not (ProjectStatus.Planning or ProjectStatus.Active) || !project.ClientId.HasValue)
                    throw new InvalidOperationException("A milestone requires an open project linked to a customer.");
                if (dueDate.Date < project.StartDate.Date || (project.EndDate.HasValue && dueDate.Date > project.EndDate.Value.Date))
                    throw new InvalidOperationException("The milestone due date must fall within the project delivery window.");
                var accounts = await _db.GlAccounts.Where(x => x.CompanyId == companyId &&
                    new[] { revenueAccountId, arControlAccountId, vatControlAccountId, vatOutputAccountId }.Contains(x.Id) &&
                    x.IsActive && x.IsPostable).Select(x => x.Id).ToListAsync(token);
                if (accounts.Count != 4)
                    throw new InvalidOperationException("All milestone revenue, AR control, VAT control and VAT output accounts must be active and postable in this company.");
                if (taxCodeId.HasValue && !await _db.TaxCodes.AnyAsync(x =>
                    x.Id == taxCodeId.Value && x.CompanyId == companyId && x.IsActive &&
                    x.Type == TaxType.VAT && x.EffectiveFrom.Date <= dueDate.Date &&
                    (!x.EffectiveTo.HasValue || x.EffectiveTo.Value.Date >= dueDate.Date), token))
                    throw new InvalidOperationException("The milestone tax code must be an active VAT code effective on the billing date.");
                var sequence = await _db.ProjectMilestones.CountAsync(x =>
                    x.CompanyId == companyId && x.ProjectId == projectId, token) + 1;
                var milestone = new ProjectMilestone
                {
                    CompanyId = companyId, ProjectId = projectId,
                    MilestoneNumber = "MS-" + project.ProjectNo + "-" + sequence.ToString("D3"),
                    Name = name.Trim(), Description = description, DueDate = dueDate,
                    Amount = amount, Currency = currency.Trim().ToUpperInvariant(),
                    ExchangeRate = exchangeRate, RevenueAccountId = revenueAccountId,
                    ArControlAccountId = arControlAccountId, VatControlAccountId = vatControlAccountId,
                    VatOutputAccountId = vatOutputAccountId, TaxCodeId = taxCodeId,
                    Status = "Draft", PreparedBy = preparedBy
                };
                _db.ProjectMilestones.Add(milestone);
                await _db.SaveChangesAsync(token);
                return milestone;
            }, ct);
        }

        public async Task<ProjectMilestone> ApproveMilestoneAsync(Guid companyId, Guid milestoneId,
            Guid approvedBy, CancellationToken ct = default)
        {
            if (approvedBy == Guid.Empty) throw new InvalidOperationException("An approving user is required.");
            return await _db.InTransactionAsync(async token =>
            {
                var milestone = await _db.ProjectMilestones.FirstOrDefaultAsync(x =>
                    x.Id == milestoneId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Project milestone not found.");
                await _db.AcquireTransactionLockAsync("project-closeout:" + companyId.ToString("N") + ":" + milestone.ProjectId.ToString("N"), token);
                await _db.Entry(milestone).ReloadAsync(token);
                if (milestone.Status != "Draft" || milestone.PreparedBy == approvedBy)
                    throw new InvalidOperationException("Only a draft milestone may be approved by a user other than its preparer.");
                var project = await _db.Projects.FirstOrDefaultAsync(x =>
                    x.Id == milestone.ProjectId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Project not found.");
                if (project.Status is not (ProjectStatus.Planning or ProjectStatus.Active))
                    throw new InvalidOperationException("Milestones cannot be approved for a closed project.");
                milestone.Status = "Approved";
                milestone.ApprovedBy = approvedBy;
                milestone.ApprovedAt = DateTime.UtcNow;
                await _db.SaveChangesAsync(token);
                return milestone;
            }, ct);
        }

        public async Task<ProjectMilestone> BillMilestoneAsync(Guid companyId, Guid milestoneId,
            Guid billedBy, CancellationToken ct = default, decimal? amountToBill = null)
        {
            if (_ar == null) throw new InvalidOperationException("The accounts-receivable service is unavailable.");
            return await _db.InTransactionAsync(async token =>
            {
                var projectId = await _db.ProjectMilestones.Where(x => x.Id == milestoneId && x.CompanyId == companyId)
                    .Select(x => (Guid?)x.ProjectId).FirstOrDefaultAsync(token)
                    ?? throw new InvalidOperationException("Project milestone not found.");
                await _db.AcquireTransactionLockAsync("project-closeout:" + companyId.ToString("N") + ":" + projectId.ToString("N"), token);
                await _db.AcquireTransactionLockAsync("project-milestone-bill:" + companyId.ToString("N") + ":" + milestoneId.ToString("N"), token);
                var milestone = await _db.ProjectMilestones.FirstOrDefaultAsync(x =>
                    x.Id == milestoneId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Project milestone not found.");
                if (milestone.Status is not ("Approved" or "PartiallyBilled") ||
                    milestone.ApprovedBy == billedBy || billedBy == Guid.Empty)
                    throw new InvalidOperationException("Only an approved milestone with an outstanding balance may be billed by a user other than its approver.");
                var remainingAmount = Math.Round(milestone.Amount - (milestone.BilledAmount - milestone.CreditedAmount), 6);
                var billingAmount = amountToBill ?? remainingAmount;
                if (billingAmount <= 0m || billingAmount > remainingAmount + 0.000001m)
                    throw new InvalidOperationException("The milestone billing amount must be positive and cannot exceed the remaining approved milestone value.");
                var recordedBillingTotal = await _db.ProjectMilestoneBillings.Where(x =>
                    x.CompanyId == companyId && x.ProjectMilestoneId == milestoneId)
                    .SumAsync(x => (decimal?)x.Amount, token) ?? 0m;
                if (milestone.BilledAmount > 0m &&
                    Math.Abs(recordedBillingTotal - milestone.BilledAmount) > 0.01m)
                    throw new InvalidOperationException("Milestone billing history does not reconcile to the recorded billed amount; reconcile invoice evidence before further billing.");
                var project = await _db.Projects.FirstOrDefaultAsync(x =>
                    x.Id == milestone.ProjectId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Project not found.");
                if (project.Status is not (ProjectStatus.Planning or ProjectStatus.Active) || !project.ClientId.HasValue)
                    throw new InvalidOperationException("The project must remain open and linked to a customer before milestone billing.");
                var invoice = await _ar.CreateInvoiceAsync(companyId, project.ClientId.Value,
                    milestone.DueDate, milestone.Currency, milestone.ExchangeRate,
                    new[] { new ArInvoiceLineRequest(milestone.Name, 1m, billingAmount,
                        milestone.TaxCodeId, milestone.RevenueAccountId, project.CostCentreId, project.Id) },
                    milestone.VatControlAccountId, project.GrantId, token);
                await _ar.PostInvoiceAsync(companyId, invoice.Id, milestone.ArControlAccountId,
                    milestone.VatOutputAccountId, token);
                var billedAt = DateTime.UtcNow;
                _db.ProjectMilestoneBillings.Add(new ProjectMilestoneBilling
                {
                    CompanyId = companyId, ProjectMilestoneId = milestone.Id,
                    InvoiceId = invoice.Id, Amount = billingAmount,
                    BilledBy = billedBy, BilledAt = billedAt
                });
                milestone.BilledAmount = Math.Round(milestone.BilledAmount + billingAmount, 6);
                milestone.InvoiceId = invoice.Id;
                milestone.Status = milestone.BilledAmount - milestone.CreditedAmount >= milestone.Amount - 0.000001m
                    ? "Billed" : "PartiallyBilled";
                milestone.BilledBy = billedBy;
                milestone.BilledAt = billedAt;
                await _db.SaveChangesAsync(token);
                return milestone;
            }, ct);
        }

        public async Task<ProjectMilestoneCredit> LinkMilestoneCreditNoteAsync(Guid companyId,
            Guid milestoneId, Guid creditNoteId, Guid linkedBy, CancellationToken ct = default)
        {
            if (linkedBy == Guid.Empty || creditNoteId == Guid.Empty)
                throw new InvalidOperationException("A credit note and authenticated linking user are required.");
            return await _db.InTransactionAsync(async token =>
            {
                var projectId = await _db.ProjectMilestones.Where(x => x.Id == milestoneId && x.CompanyId == companyId)
                    .Select(x => (Guid?)x.ProjectId).FirstOrDefaultAsync(token)
                    ?? throw new InvalidOperationException("Project milestone not found.");
                await _db.AcquireTransactionLockAsync("project-closeout:" +
                    companyId.ToString("N") + ":" + projectId.ToString("N"), token);
                await _db.AcquireTransactionLockAsync("project-milestone-bill:" +
                    companyId.ToString("N") + ":" + milestoneId.ToString("N"), token);
                var milestone = await _db.ProjectMilestones.FirstOrDefaultAsync(x =>
                    x.Id == milestoneId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Project milestone not found.");
                if (milestone.Status is not ("Billed" or "PartiallyBilled"))
                    throw new InvalidOperationException("Only a billed milestone with an outstanding net billing balance can accept a credit note.");
                var creditNote = await _db.ArCreditNotes.FirstOrDefaultAsync(x =>
                    x.Id == creditNoteId && x.CompanyId == companyId && x.Status == "Posted" &&
                    x.JournalEntryId.HasValue, token)
                    ?? throw new InvalidOperationException("The credit note must be posted and belong to this company.");
                var billing = await _db.ProjectMilestoneBillings.FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.ProjectMilestoneId == milestoneId &&
                    x.InvoiceId == creditNote.ArInvoiceId, token)
                    ?? throw new InvalidOperationException("The credit note invoice is not linked to a billing record for this milestone.");
                var project = await _db.Projects.FirstOrDefaultAsync(x =>
                    x.Id == milestone.ProjectId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Project not found.");
                if (project.Status is not (ProjectStatus.Planning or ProjectStatus.Active))
                    throw new InvalidOperationException("A closed or cancelled project cannot accept milestone credit linkage.");
                if (!project.ClientId.HasValue || project.ClientId.Value != creditNote.CustomerId)
                    throw new InvalidOperationException("The credit note customer does not match the project's approved customer.");
                if (await _db.ProjectMilestoneCredits.AnyAsync(x =>
                    x.CompanyId == companyId && x.CreditNoteId == creditNoteId, token))
                    throw new InvalidOperationException("This posted credit note has already been linked to a project milestone.");
                var invoice = await _db.ArInvoices.FirstOrDefaultAsync(x =>
                    x.Id == creditNote.ArInvoiceId && x.CompanyId == companyId &&
                    x.CustomerId == creditNote.CustomerId && x.Status != InvoiceStatus.Draft &&
                    x.Status != InvoiceStatus.Cancelled, token)
                    ?? throw new InvalidOperationException("The credit note must reference a valid posted invoice in this company.");
                if (!invoice.JournalEntryId.HasValue || !await _db.JournalEntries.AnyAsync(x =>
                    x.Id == invoice.JournalEntryId.Value && x.CompanyId == companyId &&
                    x.Status == JournalStatus.Posted && x.Source == JournalSource.AR &&
                    x.ReversalOfId == null, token))
                    throw new InvalidOperationException("The linked milestone invoice does not have a valid posted AR journal.");
                if (await _db.JournalEntries.AnyAsync(x => x.CompanyId == companyId &&
                    (x.ReversalOfId == invoice.JournalEntryId || x.ReversalOfId == creditNote.JournalEntryId), token))
                    throw new InvalidOperationException("A reversed invoice or credit journal cannot support milestone credit linkage.");
                var creditJournalId = creditNote.JournalEntryId ??
                    throw new InvalidOperationException("The credit note does not have a linked posted AR journal.");
                var journal = await _db.JournalEntries.Include(x => x.Lines).FirstOrDefaultAsync(x =>
                    x.Id == creditJournalId && x.CompanyId == companyId &&
                    x.Status == JournalStatus.Posted && x.Source == JournalSource.AR &&
                    x.Reference == creditNote.CreditNoteNo && x.ReversalOfId == null, token)
                    ?? throw new InvalidOperationException("The credit note does not have a valid posted AR journal.");
                var journalLines = journal.Lines.ToList();
                if (journalLines.Count == 0 || journalLines.Any(x =>
                    x.Debit < 0m || x.Credit < 0m || (x.Debit > 0m && x.Credit > 0m) ||
                    !string.Equals(x.Currency, invoice.Currency, StringComparison.OrdinalIgnoreCase) ||
                    Math.Abs(x.ExchangeRate - invoice.ExchangeRate) > 0.0000001m))
                    throw new InvalidOperationException("The credit-note journal has missing, invalid or foreign-currency posting lines.");

                if (!creditNote.ArControlAccountId.HasValue)
                    throw new InvalidOperationException("The credit note must retain its exact AR control account.");
                if (invoice.VatAmount > 0m &&
                    (!invoice.VatOutputAccountId.HasValue ||
                     creditNote.VatOutputAccountId != invoice.VatOutputAccountId))
                    throw new InvalidOperationException("A VAT-bearing milestone invoice requires the exact VAT output account from its posted source.");
                var expectedDebits = new Dictionary<Guid, decimal>();
                decimal netCreditAmount;
                decimal vatCreditAmount;
                var sourceCreditLines = await _db.ArCreditNoteLines.Where(x =>
                    x.CompanyId == companyId && x.ArCreditNoteId == creditNote.Id).ToListAsync(token);
                if (creditNote.CustomerReturnId.HasValue)
                {
                    if (sourceCreditLines.Count == 0 ||
                        sourceCreditLines.Any(x => x.Quantity <= 0m || x.NetAmount < 0m ||
                            x.VatAmount < 0m || Math.Abs(x.TotalAmount - x.NetAmount - x.VatAmount) > 0.01m) ||
                        Math.Abs(sourceCreditLines.Sum(x => x.TotalAmount) - creditNote.Amount) > 0.01m)
                        throw new InvalidOperationException("The return-linked credit-note lines do not reconcile to the posted credit-note header.");
                    var sourceInvoiceLineIds = sourceCreditLines.Select(x => x.ArInvoiceLineId).Distinct().ToArray();
                    var sourceInvoiceLines = await _db.ArInvoiceLines.Where(x =>
                        sourceInvoiceLineIds.Contains(x.Id) && x.ArInvoiceId == invoice.Id)
                        .ToDictionaryAsync(x => x.Id, token);
                    if (sourceInvoiceLines.Count != sourceInvoiceLineIds.Length)
                        throw new InvalidOperationException("A source invoice line for the return-linked credit note is missing.");
                    foreach (var group in sourceCreditLines.GroupBy(x => sourceInvoiceLines[x.ArInvoiceLineId].GlAccountId))
                        expectedDebits[group.Key] = group.Sum(x => x.NetAmount);
                    netCreditAmount = sourceCreditLines.Sum(x => x.NetAmount);
                    vatCreditAmount = sourceCreditLines.Sum(x => x.VatAmount);
                    if (vatCreditAmount > 0m &&
                        (!creditNote.VatOutputAccountId.HasValue ||
                         creditNote.VatOutputAccountId != invoice.VatOutputAccountId))
                        throw new InvalidOperationException("The return credit VAT account must match the original posted invoice.");
                }
                else
                {
                    if (!creditNote.RevenueReversalAccountId.HasValue ||
                        creditNote.RevenueReversalAccountId == creditNote.ArControlAccountId ||
                        creditNote.RevenueReversalAccountId == creditNote.VatOutputAccountId ||
                        creditNote.ArControlAccountId == creditNote.VatOutputAccountId)
                        throw new InvalidOperationException("The aggregate credit note must retain distinct revenue, VAT and AR control accounts.");
                    netCreditAmount = journalLines.Where(x =>
                        x.GlAccountId == creditNote.RevenueReversalAccountId.Value && x.Debit > 0m)
                        .Sum(x => x.Debit);
                    vatCreditAmount = creditNote.VatOutputAccountId.HasValue
                        ? journalLines.Where(x => x.GlAccountId == creditNote.VatOutputAccountId.Value && x.Debit > 0m)
                            .Sum(x => x.Debit)
                        : 0m;
                    expectedDebits[creditNote.RevenueReversalAccountId.Value] = netCreditAmount;
                }

                if (netCreditAmount <= 0m || vatCreditAmount < 0m ||
                    Math.Abs(netCreditAmount + vatCreditAmount - creditNote.Amount) > 0.01m)
                    throw new InvalidOperationException("The posted credit-note revenue and VAT legs do not reconcile to its gross header amount.");
                if (vatCreditAmount > 0m)
                {
                    if (!creditNote.VatOutputAccountId.HasValue)
                        throw new InvalidOperationException("The posted credit note requires its exact VAT output account.");
                    expectedDebits[creditNote.VatOutputAccountId.Value] =
                        expectedDebits.GetValueOrDefault(creditNote.VatOutputAccountId.Value) + vatCreditAmount;
                }

                var expectedCredits = new Dictionary<Guid, decimal>
                {
                    [creditNote.ArControlAccountId.Value] = creditNote.Amount
                };
                var actualDebits = journalLines.Where(x => x.Debit > 0m)
                    .GroupBy(x => x.GlAccountId).ToDictionary(x => x.Key, x => x.Sum(y => y.Debit));
                var actualCredits = journalLines.Where(x => x.Credit > 0m)
                    .GroupBy(x => x.GlAccountId).ToDictionary(x => x.Key, x => x.Sum(y => y.Credit));
                bool AmountsMatch(IReadOnlyDictionary<Guid, decimal> actual,
                    IReadOnlyDictionary<Guid, decimal> expected) =>
                    actual.Count == expected.Count && expected.All(x =>
                        actual.TryGetValue(x.Key, out var amount) && Math.Abs(amount - x.Value) <= 0.01m);
                if (!AmountsMatch(actualDebits, expectedDebits) ||
                    !AmountsMatch(actualCredits, expectedCredits))
                    throw new InvalidOperationException("The posted credit-note journal does not reconcile by exact revenue, VAT and AR control account to the credit-note header.");

                var alreadyCreditedOnBilling = await _db.ProjectMilestoneCredits.Where(x =>
                    x.CompanyId == companyId && x.ProjectMilestoneBillingId == billing.Id)
                    .SumAsync(x => (decimal?)x.Amount, token) ?? 0m;
                if (creditNote.Amount <= 0m || netCreditAmount > billing.Amount - alreadyCreditedOnBilling + 0.000001m)
                    throw new InvalidOperationException("The net revenue portion of the credit note cannot exceed the uncredited value of its specific milestone invoice.");
                var recordedCredits = await _db.ProjectMilestoneCredits.Where(x =>
                    x.CompanyId == companyId && x.ProjectMilestoneId == milestoneId)
                    .SumAsync(x => (decimal?)x.Amount, token) ?? 0m;
                if (Math.Abs(recordedCredits - milestone.CreditedAmount) > 0.01m)
                    throw new InvalidOperationException("Existing milestone credit-note linkage does not reconcile to the credited amount.");
                var remainingBilledValue = milestone.BilledAmount - milestone.CreditedAmount;
                // Milestone values and linked credit amounts are net revenue. The AP/AR credit
                // note amount includes VAT, so only its net revenue component may be compared
                // with the milestone's remaining billed balance.
                if (netCreditAmount > remainingBilledValue + 0.000001m)
                    throw new InvalidOperationException("The net revenue portion of the credit note exceeds the milestone's remaining billed value.");
                var credit = new ProjectMilestoneCredit
                {
                    CompanyId = companyId, ProjectMilestoneId = milestoneId,
                    ProjectMilestoneBillingId = billing.Id, CreditNoteId = creditNote.Id,
                    InvoiceId = creditNote.ArInvoiceId, Amount = netCreditAmount,
                    LinkedBy = linkedBy, LinkedAt = DateTime.UtcNow
                };
                _db.ProjectMilestoneCredits.Add(credit);
                milestone.CreditedAmount = Math.Round(milestone.CreditedAmount + netCreditAmount, 6);
                var netBilled = milestone.BilledAmount - milestone.CreditedAmount;
                milestone.Status = netBilled >= milestone.Amount - 0.000001m
                    ? "Billed" : netBilled <= 0.000001m ? "Approved" : "PartiallyBilled";
                await _db.SaveChangesAsync(token);
                return credit;
            }, ct);
        }

        public async Task<ProjectCostJournal> PrepareProjectCostJournalAsync(Guid companyId, Guid projectId,
            string sourceType, Guid sourceId, DateTime costDate, decimal amount,
            Guid debitAccountId, Guid creditAccountId, Guid preparedBy, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(sourceType) || sourceId == Guid.Empty || costDate == default ||
                amount <= 0m || debitAccountId == Guid.Empty || creditAccountId == Guid.Empty || preparedBy == Guid.Empty ||
                debitAccountId == creditAccountId)
                throw new InvalidOperationException("A source, date, positive amount, distinct posting accounts and preparer are required.");
            var normalizedSource = sourceType.Trim();
            return await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync("project-closeout:" + companyId.ToString("N") + ":" + projectId.ToString("N"), token);
                await _db.AcquireTransactionLockAsync("project-cost-source:" + companyId.ToString("N") + ":" + normalizedSource + ":" + sourceId.ToString("N"), token);
                var priorSourceJournals = await _db.ProjectCostJournals.Where(x =>
                    x.CompanyId == companyId && x.SourceType == normalizedSource && x.SourceId == sourceId)
                    .ToListAsync(token);
                foreach (var prior in priorSourceJournals)
                {
                    if (prior.Status != "Reversed" || !prior.JournalEntryId.HasValue ||
                        !prior.ReversalJournalEntryId.HasValue)
                        throw new InvalidOperationException("This source already has an active or unreconciled project-cost journal.");
                    var original = await _db.JournalEntries.AsNoTracking().Include(x => x.Lines)
                        .FirstOrDefaultAsync(x => x.CompanyId == companyId && x.Id == prior.JournalEntryId.Value, token);
                    var reversals = await _db.JournalEntries.AsNoTracking().Include(x => x.Lines)
                        .Where(x => x.CompanyId == companyId && x.ReversalOfId == prior.JournalEntryId.Value)
                        .ToListAsync(token);
                    if (original == null ||
                        !ReconciliationService.IsExactProjectCostJournalSource(prior, original, JournalStatus.Reversed) ||
                        reversals.Count != 1 || reversals[0].Id != prior.ReversalJournalEntryId.Value ||
                        !ReconciliationService.JournalReversesExactly(original, reversals[0]))
                        throw new InvalidOperationException("A replacement project-cost journal requires exactly one posted, dimension-preserving reversal of the original.");
                }
                var project = await _db.Projects.FirstOrDefaultAsync(x => x.Id == projectId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Project not found in this company.");
                if (project.Status is not (ProjectStatus.Planning or ProjectStatus.Active))
                    throw new InvalidOperationException("Project costs cannot be prepared for a closed project.");
                if (project.GrantId.HasValue && !await _db.Grants.AnyAsync(x =>
                    x.Id == project.GrantId.Value && x.CompanyId == companyId && x.Status == GrantStatus.Active, token))
                    throw new InvalidOperationException("The project's linked grant must remain active before project costs can be prepared.");
                if (normalizedSource == "InventoryMovement")
                {
                    var movement = await _db.InventoryMovements.FirstOrDefaultAsync(x =>
                        x.Id == sourceId && x.CompanyId == companyId && x.ProjectId == projectId, token)
                        ?? throw new InvalidOperationException("The source inventory movement is not linked to this project.");
                    var expected = Math.Abs(movement.Quantity * movement.UnitCost);
                    if (Math.Abs(expected - amount) > 0.01m || movement.Quantity >= 0m)
                        throw new InvalidOperationException("Project inventory cost must equal the value of a negative project-linked inventory movement.");
                }
                else if (normalizedSource == "ApInvoice")
                {
                    var invoice = await _db.ApInvoices.FirstOrDefaultAsync(x =>
                        x.Id == sourceId && x.CompanyId == companyId && x.Status != InvoiceStatus.Draft &&
                        x.Status != InvoiceStatus.Cancelled, token)
                        ?? throw new InvalidOperationException("The source AP invoice must be posted and company-owned.");
                    var linkedPo = invoice.PurchaseOrderId.HasValue
                        ? await _db.PurchaseOrders.FirstOrDefaultAsync(x => x.Id == invoice.PurchaseOrderId.Value &&
                            x.CompanyId == companyId && x.ProjectId == projectId, token)
                        : null;
                    if (linkedPo == null || invoice.ProjectId != projectId ||
                        invoice.GrantId != project.GrantId || Math.Abs(invoice.Total - amount) > 0.01m)
                        throw new InvalidOperationException("The AP invoice must belong to this project, retain its linked grant dimension and match its posted amount.");
                    await _db.AcquireTransactionLockAsync("project-vendor-cost:" + companyId.ToString("N") + ":" +
                        projectId.ToString("N") + ":" + linkedPo.VendorId.ToString("N"), token);
                    var vendorPlanIds = await _db.ProjectResourcePlans.Where(x =>
                        x.CompanyId == companyId && x.ProjectId == projectId &&
                        x.ResourceType == "Vendor" && x.VendorId == linkedPo.VendorId &&
                        x.Status == "Completed").Select(x => x.Id).ToListAsync(token);
                    if (vendorPlanIds.Count > 0 && await _db.ProjectCostJournals.AnyAsync(x =>
                        x.CompanyId == companyId && x.ProjectId == projectId &&
                        x.SourceType == "ResourcePlan" && vendorPlanIds.Contains(x.SourceId) &&
                        x.Status != "Cancelled", token))
                        throw new InvalidOperationException("A vendor resource-plan journal already represents this delivery; do not also journal its AP invoice.");
                }
                else if (normalizedSource == "Timesheet")
                {
                    var timesheet = await _db.Timesheets.FirstOrDefaultAsync(x =>
                        x.Id == sourceId && x.CompanyId == companyId && x.ProjectId == projectId && x.IsApproved, token)
                        ?? throw new InvalidOperationException("The source timesheet must be approved and belong to this project.");
                    var plan = await _db.ProjectResourcePlans.Where(x =>
                        x.CompanyId == companyId && x.ProjectId == projectId && x.EmployeeId == timesheet.EmployeeId &&
                        (x.Status == "Approved" || x.Status == "Completed") && x.StartDate <= timesheet.Date &&
                        (!x.EndDate.HasValue || x.EndDate.Value >= timesheet.Date))
                        .OrderByDescending(x => x.StartDate).FirstOrDefaultAsync(token);
                    if (plan == null || Math.Abs(timesheet.Hours * plan.PlannedUnitCost - amount) > 0.01m)
                        throw new InvalidOperationException("Timesheet cost must match an approved employee resource plan rate for the timesheet date.");
                    var labourAllocationReference = "PROJECT-LABOUR-" + timesheet.Id.ToString("N");
                    if (await _db.JournalEntries.AnyAsync(x => x.CompanyId == companyId &&
                        x.Source == JournalSource.Payroll && x.Reference == labourAllocationReference &&
                        x.Status == JournalStatus.Posted && !x.ReversalOfId.HasValue, token))
                        throw new InvalidOperationException("This timesheet already has an active payroll-to-WIP allocation; a separate project-cost journal would double-count its labour.");
                }
                else if (normalizedSource == "ResourcePlan")
                {
                    var plan = await _db.ProjectResourcePlans.FirstOrDefaultAsync(x =>
                        x.Id == sourceId && x.CompanyId == companyId && x.ProjectId == projectId &&
                        x.Status == "Completed", token)
                        ?? throw new InvalidOperationException("The source resource plan must be completed and belong to this project.");
                    if (plan.ResourceType != "Vendor" || Math.Abs(plan.ActualCost - amount) > 0.01m || amount <= 0m)
                        throw new InvalidOperationException("Aggregate resource-plan journals are reserved for completed vendor plans without AP invoice source journals.");
                    if (!plan.VendorId.HasValue)
                        throw new InvalidOperationException("A vendor resource plan must identify its vendor.");
                    await _db.AcquireTransactionLockAsync("project-vendor-cost:" + companyId.ToString("N") + ":" +
                        projectId.ToString("N") + ":" + plan.VendorId.Value.ToString("N"), token);
                    var vendorPoIds = await _db.PurchaseOrders.Where(x =>
                        x.CompanyId == companyId && x.ProjectId == projectId && x.VendorId == plan.VendorId)
                        .Select(x => x.Id).ToListAsync(token);
                    if (await _db.ApInvoices.AnyAsync(x => x.CompanyId == companyId &&
                        x.PurchaseOrderId.HasValue && vendorPoIds.Contains(x.PurchaseOrderId.Value) &&
                        x.Status != InvoiceStatus.Draft && x.Status != InvoiceStatus.Cancelled, token))
                        throw new InvalidOperationException("A vendor plan with an AP invoice must be costed through its AP invoice source, not an aggregate resource-plan journal.");
                }
                else
                    throw new InvalidOperationException("Project cost journals support only project-linked InventoryMovement, AP invoice, approved Timesheet and completed ResourcePlan sources.");

                var accounts = await _db.GlAccounts.Where(x => x.CompanyId == companyId &&
                    (x.Id == debitAccountId || x.Id == creditAccountId) && x.IsActive && x.IsPostable)
                    .Select(x => x.Id).ToListAsync(token);
                if (accounts.Count != 2)
                    throw new InvalidOperationException("Both project cost posting accounts must be active and postable in this company.");
                var record = new ProjectCostJournal
                {
                    CompanyId = companyId, ProjectId = projectId, SourceType = normalizedSource,
                    SourceId = sourceId, CostDate = costDate, Amount = amount,
                    DebitAccountId = debitAccountId, CreditAccountId = creditAccountId,
                    Status = "Draft", PreparedBy = preparedBy
                };
                _db.ProjectCostJournals.Add(record);
                await _db.SaveChangesAsync(token);
                return record;
            }, ct);
        }

        public async Task<ProjectCostJournal> PostProjectCostJournalAsync(Guid companyId, Guid costJournalId,
            Guid postedBy, CancellationToken ct = default)
        {
            if (_gl == null) throw new InvalidOperationException("The general-ledger posting service is unavailable.");
            if (postedBy == Guid.Empty) throw new InvalidOperationException("A posting user is required.");
            return await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                var record = await _db.ProjectCostJournals.FirstOrDefaultAsync(x =>
                    x.Id == costJournalId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Project cost journal not found.");
                await _db.AcquireTransactionLockAsync("project-closeout:" + companyId.ToString("N") + ":" + record.ProjectId.ToString("N"), token);
                await _db.AcquireTransactionLockAsync("project-cost-source:" + companyId.ToString("N") + ":" +
                    record.SourceType + ":" + record.SourceId.ToString("N"), token);
                // Refresh the tracked record after waiting for the transaction lock.
                await _db.Entry(record).ReloadAsync(token);
                if (record.Status != "Draft" || record.PreparedBy == postedBy || record.JournalEntryId.HasValue)
                    throw new InvalidOperationException("Only a draft project cost journal may be posted by a user other than its preparer.");
                if (await _db.ProjectCostJournals.AnyAsync(x => x.CompanyId == companyId &&
                    x.Id != record.Id && x.SourceType == record.SourceType && x.SourceId == record.SourceId &&
                    x.Status == "Posted", token))
                    throw new InvalidOperationException("Another project-cost journal has already posted this source; duplicate posting is blocked.");
                var project = await _db.Projects.FirstOrDefaultAsync(x =>
                    x.Id == record.ProjectId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Project not found.");
                if (project.Status is not (ProjectStatus.Planning or ProjectStatus.Active))
                    throw new InvalidOperationException("Project costs cannot be posted after project closure.");
                if (project.GrantId.HasValue && !await _db.Grants.AnyAsync(x =>
                    x.Id == project.GrantId.Value && x.CompanyId == companyId && x.Status == GrantStatus.Active, token))
                    throw new InvalidOperationException("The project's linked grant must remain active before project costs can be posted.");
                if (record.SourceType == "InventoryMovement")
                {
                    var source = await _db.InventoryMovements.FirstOrDefaultAsync(x =>
                        x.Id == record.SourceId && x.CompanyId == companyId && x.ProjectId == project.Id &&
                        x.Quantity < 0m, token);
                    if (source == null || Math.Abs(Math.Abs(source.Quantity * source.UnitCost) - record.Amount) > 0.01m)
                        throw new InvalidOperationException("The project inventory source changed after cost-journal preparation.");
                }
                else if (record.SourceType == "ApInvoice")
                {
                    var source = await _db.ApInvoices.FirstOrDefaultAsync(x =>
                        x.Id == record.SourceId && x.CompanyId == companyId &&
                        x.Status != InvoiceStatus.Draft && x.Status != InvoiceStatus.Cancelled, token);
                    var linkedPo = source?.PurchaseOrderId.HasValue == true
                        ? await _db.PurchaseOrders.FirstOrDefaultAsync(x => x.Id == source.PurchaseOrderId.Value &&
                            x.CompanyId == companyId && x.ProjectId == project.Id, token)
                        : null;
                    if (source == null || linkedPo == null || source.ProjectId != project.Id ||
                        source.GrantId != project.GrantId || Math.Abs(source.Total - record.Amount) > 0.01m)
                        throw new InvalidOperationException("The project AP invoice source or its linked grant dimension changed after cost-journal preparation.");
                    await _db.AcquireTransactionLockAsync("project-vendor-cost:" + companyId.ToString("N") + ":" +
                        project.Id.ToString("N") + ":" + linkedPo.VendorId.ToString("N"), token);
                    var vendorPlanIds = await _db.ProjectResourcePlans.Where(x =>
                        x.CompanyId == companyId && x.ProjectId == project.Id &&
                        x.ResourceType == "Vendor" && x.VendorId == linkedPo.VendorId &&
                        x.Status == "Completed").Select(x => x.Id).ToListAsync(token);
                    if (vendorPlanIds.Count > 0 && await _db.ProjectCostJournals.AnyAsync(x =>
                        x.CompanyId == companyId && x.ProjectId == project.Id &&
                        x.SourceType == "ResourcePlan" && vendorPlanIds.Contains(x.SourceId) &&
                        x.Status == "Posted", token))
                        throw new InvalidOperationException("A posted vendor resource-plan journal already represents this delivery; duplicate AP invoice cost posting is blocked.");
                }
                else if (record.SourceType == "Timesheet")
                {
                    var timesheet = await _db.Timesheets.FirstOrDefaultAsync(x =>
                        x.Id == record.SourceId && x.CompanyId == companyId && x.ProjectId == project.Id && x.IsApproved, token)
                        ?? throw new InvalidOperationException("The project timesheet source is no longer approved.");
                    var labourAllocationReference = "PROJECT-LABOUR-" + timesheet.Id.ToString("N");
                    if (await _db.JournalEntries.AnyAsync(x => x.CompanyId == companyId &&
                        x.Source == JournalSource.Payroll && x.Reference == labourAllocationReference &&
                        x.Status == JournalStatus.Posted && !x.ReversalOfId.HasValue, token))
                        throw new InvalidOperationException("An active payroll-to-WIP allocation already represents this timesheet; duplicate project-cost posting is blocked.");
                    var ratePlan = await _db.ProjectResourcePlans.Where(x =>
                        x.CompanyId == companyId && x.ProjectId == project.Id && x.EmployeeId == timesheet.EmployeeId &&
                        (x.Status == "Approved" || x.Status == "Completed") && x.StartDate <= timesheet.Date &&
                        (!x.EndDate.HasValue || x.EndDate.Value >= timesheet.Date))
                        .OrderByDescending(x => x.StartDate).FirstOrDefaultAsync(token);
                    if (ratePlan == null || Math.Abs(timesheet.Hours * ratePlan.PlannedUnitCost - record.Amount) > 0.01m)
                        throw new InvalidOperationException("The project timesheet cost rate changed after cost-journal preparation.");
                }
                else if (record.SourceType == "ResourcePlan")
                {
                    var plan = await _db.ProjectResourcePlans.FirstOrDefaultAsync(x =>
                        x.Id == record.SourceId && x.CompanyId == companyId && x.ProjectId == project.Id &&
                        x.Status == "Completed", token);
                    if (plan == null || plan.ResourceType != "Vendor" || !plan.VendorId.HasValue ||
                        Math.Abs(plan.ActualCost - record.Amount) > 0.01m)
                        throw new InvalidOperationException("Only a completed vendor resource plan with a vendor may use an aggregate resource-plan cost journal.");
                    await _db.AcquireTransactionLockAsync("project-vendor-cost:" + companyId.ToString("N") + ":" +
                        project.Id.ToString("N") + ":" + plan.VendorId.Value.ToString("N"), token);
                    var vendorPoIds = await _db.PurchaseOrders.Where(x =>
                        x.CompanyId == companyId && x.ProjectId == project.Id && x.VendorId == plan.VendorId)
                        .Select(x => x.Id).ToListAsync(token);
                    if (await _db.ApInvoices.AnyAsync(x => x.CompanyId == companyId &&
                        x.PurchaseOrderId.HasValue && vendorPoIds.Contains(x.PurchaseOrderId.Value) &&
                        x.Status != InvoiceStatus.Draft && x.Status != InvoiceStatus.Cancelled, token))
                        throw new InvalidOperationException("A vendor plan with an AP invoice must be costed through its AP invoice source; aggregate posting is blocked.");
                }

                var company = await _db.Companies.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == companyId, token)
                    ?? throw new InvalidOperationException("Company not found.");
                var journal = await _gl.PostAsync(companyId, record.CostDate, JournalSource.Manual,
                    "Project cost journal " + record.SourceType + " " + record.SourceId.ToString("N"),
                    "PROJECT-COST-" + record.Id.ToString("N"),
                    new[]
                    {
                        new GlLineRequest(record.DebitAccountId, record.Amount, 0m, company.FunctionalCurrency,
                            1m, project.CostCentreId, "Project cost debit", GrantId: project.GrantId,
                            ProjectId: project.Id),
                        new GlLineRequest(record.CreditAccountId, 0m, record.Amount, company.FunctionalCurrency,
                            1m, project.CostCentreId, "Project cost credit", GrantId: project.GrantId,
                            ProjectId: project.Id)
                    }, token);
                record.JournalEntryId = journal.Id;
                record.Status = "Posted";
                record.PostedBy = postedBy;
                record.PostedAt = DateTime.UtcNow;
                await _db.SaveChangesAsync(token);
                return record;
            }, ct);
        }

        public async Task<ProjectCostJournal> ReverseProjectCostJournalAsync(Guid companyId,
            Guid costJournalId, DateTime reversalDate, string reason, Guid reversedBy,
            CancellationToken ct = default)
        {
            if (_gl == null) throw new InvalidOperationException("The general-ledger posting service is unavailable.");
            if (reversalDate == default || string.IsNullOrWhiteSpace(reason) || reversedBy == Guid.Empty)
                throw new InvalidOperationException("A reversal date, reason and authenticated reversing user are required.");
            return await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                var record = await _db.ProjectCostJournals.FirstOrDefaultAsync(x =>
                    x.Id == costJournalId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Project cost journal not found.");
                await _db.AcquireTransactionLockAsync("project-closeout:" + companyId.ToString("N") + ":" + record.ProjectId.ToString("N"), token);
                await _db.AcquireTransactionLockAsync("project-cost-source:" + companyId.ToString("N") + ":" +
                    record.SourceType + ":" + record.SourceId.ToString("N"), token);
                await _db.Entry(record).ReloadAsync(token);
                if (record.Status != "Posted" || !record.JournalEntryId.HasValue ||
                    record.PreparedBy == reversedBy || record.PostedBy == reversedBy)
                    throw new InvalidOperationException("Only a posted project cost journal may be reversed by a user independent of its preparer and poster.");
                if (record.ReversalJournalEntryId.HasValue)
                    throw new InvalidOperationException("This project cost journal already has recorded reversal evidence.");
                var project = await _db.Projects.FirstOrDefaultAsync(x =>
                    x.Id == record.ProjectId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Project not found in this company.");
                if (project.Status == ProjectStatus.Completed)
                    throw new InvalidOperationException("A project cost journal cannot be reversed after project closeout.");
                var reversal = await _gl.ReverseAsync(companyId, record.JournalEntryId.Value,
                    reversalDate, reason.Trim(), token, reversedBy);
                record.Status = "Reversed";
                record.ReversalJournalEntryId = reversal.Id;
                await _db.SaveChangesAsync(token);
                return record;
            }, ct);
        }

        public async Task<ProjectCloseout> PrepareProjectCloseoutAsync(Guid companyId, Guid projectId,
            Guid preparedBy, string? notes = null, CancellationToken ct = default)
        {
            if (preparedBy == Guid.Empty) throw new InvalidOperationException("A closeout preparer is required.");
            return await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync("project-closeout:" + companyId.ToString("N") + ":" + projectId.ToString("N"), token);
                var project = await _db.Projects.FirstOrDefaultAsync(x => x.Id == projectId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Project not found in this company.");
                if (project.Status == ProjectStatus.Completed)
                    throw new InvalidOperationException("The project is already completed.");
                if (await _db.ProjectCloseouts.AnyAsync(x => x.CompanyId == companyId &&
                    x.ProjectId == projectId && (x.Status == "Draft" || x.Status == "Blocked" || x.Status == "Approved"), token))
                    throw new InvalidOperationException("An open project closeout batch already exists; refresh or resolve that batch before preparing another.");
                var evidence = await BuildProjectCloseoutEvidenceAsync(companyId, projectId, token);
                var closeout = new ProjectCloseout
                {
                    CompanyId = companyId, ProjectId = projectId, Status = evidence.BlockerCount == 0 ? "Draft" : "Blocked",
                    PreparedBy = preparedBy, PreparedAt = DateTime.UtcNow,
                    OpenTaskCount = evidence.OpenTaskCount, UnapprovedTimesheetCount = evidence.UnapprovedTimesheetCount,
                    OpenResourcePlanCount = evidence.OpenResourcePlanCount, UnbilledMilestoneCount = evidence.UnbilledMilestoneCount,
                    UnreconciledCostCount = evidence.UnreconciledCostCount, TotalActualCost = evidence.TotalActualCost,
                    TotalBilled = evidence.TotalBilled, EvidenceJson = evidence.Json, Notes = notes
                };
                _db.ProjectCloseouts.Add(closeout);
                await _db.SaveChangesAsync(token);
                return closeout;
            }, ct);
        }

        public async Task<ProjectCloseout> ApproveProjectCloseoutAsync(Guid companyId, Guid closeoutId,
            Guid approvedBy, CancellationToken ct = default)
        {
            if (approvedBy == Guid.Empty) throw new InvalidOperationException("A closeout approver is required.");
            return await _db.InTransactionAsync(async token =>
            {
                var closeout = await _db.ProjectCloseouts.FirstOrDefaultAsync(x =>
                    x.Id == closeoutId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Project closeout not found.");
                await _db.AcquireTransactionLockAsync("project-closeout:" + companyId.ToString("N") + ":" + closeout.ProjectId.ToString("N"), token);
                // Refresh the tracked record after waiting for the transaction lock.
                await _db.Entry(closeout).ReloadAsync(token);
                if (closeout.Status is not ("Draft" or "Blocked") || closeout.PreparedBy == approvedBy)
                    throw new InvalidOperationException("Only a draft closeout may be approved by a user other than its preparer.");
                var evidence = await BuildProjectCloseoutEvidenceAsync(companyId, closeout.ProjectId, token);
                closeout.OpenTaskCount = evidence.OpenTaskCount;
                closeout.UnapprovedTimesheetCount = evidence.UnapprovedTimesheetCount;
                closeout.OpenResourcePlanCount = evidence.OpenResourcePlanCount;
                closeout.UnbilledMilestoneCount = evidence.UnbilledMilestoneCount;
                closeout.UnreconciledCostCount = evidence.UnreconciledCostCount;
                closeout.TotalActualCost = evidence.TotalActualCost;
                closeout.TotalBilled = evidence.TotalBilled;
                closeout.EvidenceJson = evidence.Json;
                if (evidence.BlockerCount > 0)
                {
                    closeout.Status = "Blocked";
                    await _db.SaveChangesAsync(token);
                    return closeout;
                }
                closeout.Status = "Approved";
                closeout.ApprovedBy = approvedBy;
                closeout.ApprovedAt = DateTime.UtcNow;
                await _db.SaveChangesAsync(token);
                return closeout;
            }, ct);
        }

        public async Task<ProjectCloseout> CloseProjectAsync(Guid companyId, Guid closeoutId,
            Guid closedBy, CancellationToken ct = default)
        {
            if (closedBy == Guid.Empty) throw new InvalidOperationException("A project closer is required.");
            return await _db.InTransactionAsync(async token =>
            {
                var closeout = await _db.ProjectCloseouts.FirstOrDefaultAsync(x =>
                    x.Id == closeoutId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Project closeout not found.");
                await _db.AcquireTransactionLockAsync("project-closeout:" + companyId.ToString("N") + ":" + closeout.ProjectId.ToString("N"), token);
                // Refresh the tracked record after waiting for the transaction lock.
                await _db.Entry(closeout).ReloadAsync(token);
                if (closeout.Status != "Approved" || closeout.PreparedBy == closedBy || closeout.ApprovedBy == closedBy)
                    throw new InvalidOperationException("Only an approved closeout may be closed by a third, independent user.");
                var evidence = await BuildProjectCloseoutEvidenceAsync(companyId, closeout.ProjectId, token);
                // Approval applies to the exact evidence reviewed, not merely to a zero-blocker count.
                // Invalidate it durably so the batch can be reviewed and approved again.
                if (evidence.BlockerCount > 0 || !SameCloseoutEvidence(closeout.EvidenceJson, evidence.Json))
                {
                    closeout.Status = evidence.BlockerCount > 0 ? "Blocked" : "Draft";
                    closeout.ApprovedBy = null;
                    closeout.ApprovedAt = null;
                    closeout.OpenTaskCount = evidence.OpenTaskCount;
                    closeout.UnapprovedTimesheetCount = evidence.UnapprovedTimesheetCount;
                    closeout.OpenResourcePlanCount = evidence.OpenResourcePlanCount;
                    closeout.UnbilledMilestoneCount = evidence.UnbilledMilestoneCount;
                    closeout.UnreconciledCostCount = evidence.UnreconciledCostCount;
                    closeout.TotalActualCost = evidence.TotalActualCost;
                    closeout.TotalBilled = evidence.TotalBilled;
                    closeout.EvidenceJson = evidence.Json;
                    await _db.SaveChangesAsync(token);
                    return closeout;
                }
                var project = await _db.Projects.FirstOrDefaultAsync(x =>
                    x.Id == closeout.ProjectId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Project not found.");
                if (project.Status == ProjectStatus.Completed)
                    throw new InvalidOperationException("The project is already completed.");
                project.Status = ProjectStatus.Completed;
                closeout.Status = "Closed";
                closeout.ClosedAt = DateTime.UtcNow;
                closeout.EvidenceJson = evidence.Json;
                closeout.OpenTaskCount = evidence.OpenTaskCount;
                closeout.UnapprovedTimesheetCount = evidence.UnapprovedTimesheetCount;
                closeout.OpenResourcePlanCount = evidence.OpenResourcePlanCount;
                closeout.UnbilledMilestoneCount = evidence.UnbilledMilestoneCount;
                closeout.UnreconciledCostCount = evidence.UnreconciledCostCount;
                closeout.TotalActualCost = evidence.TotalActualCost;
                closeout.TotalBilled = evidence.TotalBilled;
                await _db.SaveChangesAsync(token);
                return closeout;
            }, ct);
        }

        // Evidence collections are sets; database enumeration order and generation time
        // must not invalidate an otherwise unchanged approval.
        private static bool SameCloseoutEvidence(string? approved, string current)
        {
            if (string.IsNullOrWhiteSpace(approved)) return false;
            try
            {
                var a = System.Text.Json.Nodes.JsonNode.Parse(approved) as System.Text.Json.Nodes.JsonObject;
                var b = System.Text.Json.Nodes.JsonNode.Parse(current) as System.Text.Json.Nodes.JsonObject;
                if (a == null || b == null) return false;
                a.Remove("GeneratedAt");
                b.Remove("GeneratedAt");
                return CanonicalEvidence(a) == CanonicalEvidence(b);
            }
            catch (System.Text.Json.JsonException) { return false; }
        }

        private static string CanonicalEvidence(System.Text.Json.Nodes.JsonNode? node)
        {
            if (node is System.Text.Json.Nodes.JsonObject obj)
                return "{" + string.Join(",", obj.OrderBy(x => x.Key, StringComparer.Ordinal)
                    .Select(x => System.Text.Json.JsonSerializer.Serialize(x.Key) + ":" + CanonicalEvidence(x.Value))) + "}";
            if (node is System.Text.Json.Nodes.JsonArray arr)
                return "[" + string.Join(",", arr.Select(CanonicalEvidence).OrderBy(x => x, StringComparer.Ordinal)) + "]";
            return node?.ToJsonString() ?? "null";
        }

        private async Task<(int OpenTaskCount, int UnapprovedTimesheetCount, int OpenResourcePlanCount,
            int UnbilledMilestoneCount, int UnreconciledCostCount, int BlockerCount,
            decimal TotalActualCost, decimal TotalBilled, string Json)> BuildProjectCloseoutEvidenceAsync(
                Guid companyId, Guid projectId, CancellationToken ct)
        {
            var openTasks = await _db.ProjectTasks.Where(x => x.CompanyId == companyId &&
                x.ProjectId == projectId && !x.IsComplete).Select(x => new { x.Id, x.Name }).ToListAsync(ct);
            var unapprovedTimesheets = await _db.Timesheets.Where(x => x.CompanyId == companyId &&
                x.ProjectId == projectId && !x.IsApproved).Select(x => x.Id).ToListAsync(ct);
            var openPlans = await _db.ProjectResourcePlans.Where(x => x.CompanyId == companyId &&
                x.ProjectId == projectId && (x.Status == "Draft" || x.Status == "Approved"))
                .Select(x => x.Id).ToListAsync(ct);
            var unbilledMilestones = await _db.ProjectMilestones.Where(x => x.CompanyId == companyId &&
                x.ProjectId == projectId && x.Status != "Billed" && x.Status != "Cancelled")
                .Select(x => x.Id).ToListAsync(ct);
            // A billed status alone is not evidence of an intact receivable. Recheck
            // every source invoice and its journal at closeout, including partial billings.
            var milestoneBillings = await (from billing in _db.ProjectMilestoneBillings
                join milestone in _db.ProjectMilestones on billing.ProjectMilestoneId equals milestone.Id
                where billing.CompanyId == companyId && milestone.CompanyId == companyId &&
                    milestone.ProjectId == projectId
                select new { billing.Id, billing.ProjectMilestoneId, billing.InvoiceId, billing.Amount })
                .ToListAsync(ct);
            var billingInvoiceIds = milestoneBillings.Select(x => x.InvoiceId).Distinct().ToArray();
            var billingInvoices = await _db.ArInvoices.Where(x => x.CompanyId == companyId &&
                billingInvoiceIds.Contains(x.Id)).Select(x => new
                { x.Id, x.InvoiceNo, x.Subtotal, x.JournalEntryId, x.Status, x.Currency, x.ExchangeRate,
                    x.VatAmount, x.VatOutputAccountId }).ToListAsync(ct);
            var billingJournalIds = billingInvoices.Where(x => x.JournalEntryId.HasValue)
                .Select(x => x.JournalEntryId!.Value).ToArray();
            var validBillingJournals = (await _db.JournalEntries.Where(x =>
                x.CompanyId == companyId && billingJournalIds.Contains(x.Id) &&
                x.Status == JournalStatus.Posted && x.Source == JournalSource.AR && x.ReversalOfId == null &&
                !_db.JournalEntries.Any(reversal => reversal.CompanyId == companyId &&
                    reversal.ReversalOfId == x.Id))
                .Select(x => new { x.Id, x.Reference }).ToListAsync(ct)).ToDictionary(x => x.Id);
            var invalidBillings = milestoneBillings.Where(b =>
            {
                var invoice = billingInvoices.FirstOrDefault(i => i.Id == b.InvoiceId);
                return invoice == null || invoice.Status is InvoiceStatus.Draft or InvoiceStatus.Cancelled ||
                    !invoice.JournalEntryId.HasValue || !validBillingJournals.TryGetValue(invoice.JournalEntryId.Value, out var journal) ||
                    journal.Reference != invoice.InvoiceNo ||
                    Math.Abs(invoice.Subtotal - b.Amount) > 0.01m;
            }).Select(x => x.Id).ToList();
            var billedMilestones = await _db.ProjectMilestones.Where(x =>
                x.CompanyId == companyId && x.ProjectId == projectId)
                .Select(x => new { x.Id, x.BilledAmount }).ToListAsync(ct);
            var inconsistentMilestones = billedMilestones.Where(x =>
                Math.Abs(milestoneBillings.Where(b => b.ProjectMilestoneId == x.Id).Sum(b => b.Amount) -
                    x.BilledAmount) > 0.01m).Select(x => x.Id).ToList();
            var milestoneIds = await _db.ProjectMilestones.Where(x =>
                x.CompanyId == companyId && x.ProjectId == projectId).Select(x => x.Id).ToArrayAsync(ct);
            var milestoneCredits = await _db.ProjectMilestoneCredits.Where(x =>
                x.CompanyId == companyId && milestoneIds.Contains(x.ProjectMilestoneId))
                .Select(x => new { x.Id, x.ProjectMilestoneId, x.ProjectMilestoneBillingId,
                    x.CreditNoteId, x.InvoiceId, x.Amount }).ToListAsync(ct);
            var creditIds = milestoneCredits.Select(x => x.CreditNoteId).Distinct().ToArray();
            var creditNotes = await _db.ArCreditNotes.Where(x => x.CompanyId == companyId &&
                creditIds.Contains(x.Id)).Select(x => new { x.Id, x.ArInvoiceId, x.Status,
                    x.JournalEntryId, x.CreditNoteNo, x.Amount, x.ArControlAccountId,
                    x.VatOutputAccountId }).ToListAsync(ct);
            var creditJournalIds = creditNotes.Where(x => x.JournalEntryId.HasValue)
                .Select(x => x.JournalEntryId!.Value).ToArray();
            var validCreditJournals = (await _db.JournalEntries.Include(x => x.Lines).Where(x =>
                x.CompanyId == companyId && creditJournalIds.Contains(x.Id) &&
                x.Status == JournalStatus.Posted && x.Source == JournalSource.AR && x.ReversalOfId == null &&
                !_db.JournalEntries.Any(reversal => reversal.CompanyId == companyId &&
                    reversal.ReversalOfId == x.Id))
                .ToListAsync(ct)).ToDictionary(x => x.Id);
            var invalidCredits = milestoneCredits.Where(c =>
            {
                var note = creditNotes.FirstOrDefault(x => x.Id == c.CreditNoteId);
                var billing = milestoneBillings.FirstOrDefault(x => x.Id == c.ProjectMilestoneBillingId);
                var invoice = billingInvoices.FirstOrDefault(x => x.Id == c.InvoiceId);
                if (note == null || billing == null || invoice == null ||
                    billing.ProjectMilestoneId != c.ProjectMilestoneId || billing.InvoiceId != c.InvoiceId ||
                    note.ArInvoiceId != c.InvoiceId || note.Status != "Posted" ||
                    !note.JournalEntryId.HasValue ||
                    !validCreditJournals.TryGetValue(note.JournalEntryId.Value, out var journal) ||
                    journal.Reference != note.CreditNoteNo || !note.ArControlAccountId.HasValue ||
                    (invoice.VatAmount > 0m && (!invoice.VatOutputAccountId.HasValue ||
                        note.VatOutputAccountId != invoice.VatOutputAccountId)) ||
                    journal.Lines.Count == 0 || journal.Lines.Any(line =>
                        line.Debit < 0m || line.Credit < 0m || (line.Debit > 0m && line.Credit > 0m) ||
                        !string.Equals(line.Currency, invoice.Currency, StringComparison.OrdinalIgnoreCase) ||
                        Math.Abs(line.ExchangeRate - invoice.ExchangeRate) > 0.0000001m))
                    return true;

                var journalNetRevenue = journal.Lines.Where(line => line.Debit > 0m &&
                    (!note.VatOutputAccountId.HasValue || line.GlAccountId != note.VatOutputAccountId.Value))
                    .Sum(line => line.Debit);
                var journalVat = note.VatOutputAccountId.HasValue
                    ? journal.Lines.Where(line => line.GlAccountId == note.VatOutputAccountId.Value && line.Debit > 0m)
                        .Sum(line => line.Debit)
                    : 0m;
                var journalArCredit = journal.Lines.Where(line =>
                    line.GlAccountId == note.ArControlAccountId.Value && line.Credit > 0m)
                    .Sum(line => line.Credit);
                var journalDebitTotal = journal.Lines.Sum(line => line.Debit);
                var journalCreditTotal = journal.Lines.Sum(line => line.Credit);
                var unexpectedCredit = journal.Lines.Any(line => line.Credit > 0m &&
                    line.GlAccountId != note.ArControlAccountId.Value);
                var unexpectedArDebit = journal.Lines.Any(line => line.Debit > 0m &&
                    line.GlAccountId == note.ArControlAccountId.Value);
                return c.Amount <= 0m || note.Amount <= 0m ||
                    Math.Abs(c.Amount - journalNetRevenue) > 0.01m ||
                    Math.Abs(journalNetRevenue + journalVat - note.Amount) > 0.01m ||
                    (invoice.VatAmount <= 0m && journalVat > 0m) ||
                    Math.Abs(journalArCredit - note.Amount) > 0.01m ||
                    Math.Abs(journalDebitTotal - journalCreditTotal) > 0.01m ||
                    unexpectedCredit || unexpectedArDebit;
            }).Select(x => new { CreditLinkId = x.Id, CreditNoteId = x.CreditNoteId }).ToList();
            var inconsistentCreditTotals = await _db.ProjectMilestones.Where(x =>
                x.CompanyId == companyId && x.ProjectId == projectId)
                .Select(x => new { x.Id, x.CreditedAmount }).ToListAsync(ct);
            var invalidCreditTotals = inconsistentCreditTotals.Where(x =>
                Math.Abs(milestoneCredits.Where(c => c.ProjectMilestoneId == x.Id).Sum(c => c.Amount) -
                    x.CreditedAmount) > 0.01m).Select(x => x.Id).ToList();
            var projectCostJournals = await _db.ProjectCostJournals.Where(x =>
                x.CompanyId == companyId && x.ProjectId == projectId)
                .Select(x => new { x.Id, x.Status, x.JournalEntryId, x.ReversalJournalEntryId, x.SourceType, x.SourceId, x.Amount })
                .ToListAsync(ct);
            var linkedJournalIds = projectCostJournals.Where(x => x.JournalEntryId.HasValue)
                .Select(x => x.JournalEntryId!.Value).Distinct().ToList();
            var verifiedPostedJournalIds = linkedJournalIds.Count == 0
                ? new HashSet<Guid>()
                : (await _db.JournalEntries.Where(x => x.CompanyId == companyId &&
                    linkedJournalIds.Contains(x.Id) && x.Status == JournalStatus.Posted &&
                    x.ReversalOfId == null && !_db.JournalEntries.Any(reversal =>
                        reversal.CompanyId == x.CompanyId && reversal.ReversalOfId == x.Id))
                    .Select(x => x.Id).ToListAsync(ct)).ToHashSet();
            var reversalIds = projectCostJournals.Where(x => x.ReversalJournalEntryId.HasValue)
                .Select(x => x.ReversalJournalEntryId!.Value).Distinct().ToList();
            var verifiedReversalIds = reversalIds.Count == 0
                ? new HashSet<Guid>()
                : (await _db.JournalEntries.Where(x => x.CompanyId == companyId &&
                    reversalIds.Contains(x.Id) && x.Status == JournalStatus.Posted &&
                    x.ReversalOfId.HasValue)
                    .Select(x => new { x.Id, x.ReversalOfId }).ToListAsync(ct))
                    .Where(x => projectCostJournals.Any(p => p.Status == "Reversed" &&
                        p.JournalEntryId == x.ReversalOfId && p.ReversalJournalEntryId == x.Id))
                    .Select(x => x.Id).ToHashSet();
            // Closeout must use the same source-journal checks as reconciliation for every
            // supported source, not merely trust a posted status or a linked journal ID.
            var costRecords = await _db.ProjectCostJournals.AsNoTracking()
                .Where(x => x.CompanyId == companyId && x.ProjectId == projectId)
                .ToListAsync(ct);
            var evidenceIds = costRecords.SelectMany(x => new[] { x.JournalEntryId, x.ReversalJournalEntryId })
                .Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToList();
            var costEvidence = await _db.JournalEntries.AsNoTracking().Include(x => x.Lines)
                .Where(x => x.CompanyId == companyId && evidenceIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, ct);
            var originals = costRecords.Where(x => x.JournalEntryId.HasValue)
                .Select(x => x.JournalEntryId!.Value).Distinct().ToList();
            var postedReversals = await _db.JournalEntries.AsNoTracking().Include(x => x.Lines)
                .Where(x => x.CompanyId == companyId && x.ReversalOfId.HasValue &&
                    originals.Contains(x.ReversalOfId.Value))
                .ToListAsync(ct);
            foreach (var record in costRecords)
            {
                var expected = record.Status == "Reversed" ? JournalStatus.Reversed : JournalStatus.Posted;
                var exact = record.JournalEntryId.HasValue &&
                    costEvidence.TryGetValue(record.JournalEntryId.Value, out var original) &&
                    ReconciliationService.IsExactProjectCostJournalSource(record, original, expected);
                if (exact && record.Status == "Reversed")
                {
                    var reversals = postedReversals.Where(x => x.ReversalOfId == record.JournalEntryId).ToList();
                    exact = record.ReversalJournalEntryId.HasValue && reversals.Count == 1 &&
                        reversals[0].Id == record.ReversalJournalEntryId.Value &&
                        ReconciliationService.JournalReversesExactly(costEvidence[record.JournalEntryId!.Value], reversals[0]);
                }
                else if (exact && record.Status == "Posted")
                    exact = !postedReversals.Any(x => x.ReversalOfId == record.JournalEntryId);
                if (!exact)
                {
                    if (record.JournalEntryId.HasValue) verifiedPostedJournalIds.Remove(record.JournalEntryId.Value);
                    if (record.ReversalJournalEntryId.HasValue) verifiedReversalIds.Remove(record.ReversalJournalEntryId.Value);
                }
            }
            var unreconciledCostJournals = projectCostJournals
                .Where(x => x.Status == "Reversed"
                    ? !x.JournalEntryId.HasValue || !x.ReversalJournalEntryId.HasValue ||
                      !verifiedReversalIds.Contains(x.ReversalJournalEntryId.Value)
                    : x.Status != "Posted" || !x.JournalEntryId.HasValue ||
                      !verifiedPostedJournalIds.Contains(x.JournalEntryId.Value))
                .Select(x => x.Id).ToList();
            var postedSources = projectCostJournals
                .Where(x => x.Status == "Posted" && x.JournalEntryId.HasValue &&
                    verifiedPostedJournalIds.Contains(x.JournalEntryId.Value))
                .Select(x => new { x.SourceType, x.SourceId, x.Amount }).ToList();
            var postedTimesheetIds = postedSources.Where(x => x.SourceType == "Timesheet").Select(x => x.SourceId).ToHashSet();
            var postedResourcePlanIds = postedSources.Where(x => x.SourceType == "ResourcePlan").Select(x => x.SourceId).ToHashSet();
            var postedMovementIds = postedSources.Where(x => x.SourceType == "InventoryMovement").Select(x => x.SourceId).ToHashSet();
            var postedInvoiceIds = postedSources.Where(x => x.SourceType == "ApInvoice").Select(x => x.SourceId).ToHashSet();
            var unjournaledTimesheets = await _db.Timesheets.Where(x => x.CompanyId == companyId &&
                x.ProjectId == projectId && x.IsApproved && !postedTimesheetIds.Contains(x.Id))
                .Select(x => x.Id).ToListAsync(ct);
            var completedPlans = await _db.ProjectResourcePlans.Where(x =>
                x.CompanyId == companyId && x.ProjectId == projectId && x.Status == "Completed" && x.ActualCost > 0m)
                .ToListAsync(ct);
            var unjournaledResourcePlans = new List<Guid>();
            foreach (var plan in completedPlans.Where(x => !postedResourcePlanIds.Contains(x.Id)))
            {
                if (plan.ResourceType == "InventoryItem")
                {
                    // Inventory plans are costed by their source stock-issue journals, not by
                    // a second aggregate resource-plan journal that would duplicate the expense.
                    var planMovements = await _db.InventoryMovements.Where(x =>
                        x.CompanyId == companyId && x.ProjectId == projectId &&
                        x.InventoryItemId == plan.InventoryItemId && x.WarehouseId == plan.WarehouseId &&
                        x.MovementDate >= plan.StartDate &&
                        (!plan.EndDate.HasValue || x.MovementDate <= plan.EndDate.Value) &&
                        x.Quantity < 0m && x.MovementType != MovementType.SupplierReturn)
                        .Select(x => new { x.Id, x.Quantity, x.UnitCost }).ToListAsync(ct);
                    var movementCost = Math.Round(planMovements.Sum(x => -x.Quantity * x.UnitCost), 2,
                        MidpointRounding.AwayFromZero);
                    if (planMovements.Count == 0 || planMovements.Any(x => !postedMovementIds.Contains(x.Id)) ||
                        Math.Abs(movementCost - plan.ActualCost) > 0.01m)
                        unjournaledResourcePlans.Add(plan.Id);
                    continue;
                }
                if (plan.ResourceType == "Vendor")
                {
                    var vendorPoIds = await _db.PurchaseOrders.Where(x =>
                        x.CompanyId == companyId && x.ProjectId == projectId && x.VendorId == plan.VendorId)
                        .Select(x => x.Id).ToListAsync(ct);
                    var vendorInvoices = await _db.ApInvoices.Where(x =>
                        x.CompanyId == companyId && x.PurchaseOrderId.HasValue &&
                        vendorPoIds.Contains(x.PurchaseOrderId.Value) &&
                        x.Status != InvoiceStatus.Draft && x.Status != InvoiceStatus.Cancelled)
                        .Select(x => new { x.Id, x.Total }).ToListAsync(ct);
                    var postedVendorInvoiceCost = postedSources.Where(x => x.SourceType == "ApInvoice" &&
                        vendorInvoices.Any(invoice => invoice.Id == x.SourceId)).Sum(x => x.Amount);
                    if (vendorInvoices.Count == 0 ||
                        vendorInvoices.Any(invoice => !postedInvoiceIds.Contains(invoice.Id)) ||
                        Math.Abs(postedVendorInvoiceCost - plan.ActualCost) > 0.01m)
                        unjournaledResourcePlans.Add(plan.Id);
                    continue;
                }
                var planTimesheetIds = await _db.Timesheets.Where(x =>
                    x.CompanyId == companyId && x.ProjectId == projectId && x.EmployeeId == plan.EmployeeId &&
                    x.IsApproved && x.Date >= plan.StartDate && (!plan.EndDate.HasValue || x.Date <= plan.EndDate.Value))
                    .Select(x => x.Id).ToListAsync(ct);
                var planTimesheets = await _db.Timesheets.Where(x =>
                    x.CompanyId == companyId && x.ProjectId == projectId && x.EmployeeId == plan.EmployeeId &&
                    x.IsApproved && x.Date >= plan.StartDate &&
                    (!plan.EndDate.HasValue || x.Date <= plan.EndDate.Value))
                    .Select(x => new { x.Id, x.Hours }).ToListAsync(ct);
                var timesheetCost = postedSources.Where(x => x.SourceType == "Timesheet" &&
                    planTimesheetIds.Contains(x.SourceId)).Sum(x => x.Amount);
                var approvedHours = planTimesheets.Sum(x => x.Hours);
                var evidencedCost = Math.Round(approvedHours * plan.PlannedUnitCost, 2,
                    MidpointRounding.AwayFromZero);
                if (planTimesheetIds.Count == 0 || planTimesheetIds.Any(x => !postedTimesheetIds.Contains(x)) ||
                    Math.Abs(timesheetCost - plan.ActualCost) > 0.01m ||
                    Math.Abs(approvedHours - plan.ActualQuantity) > 0.000001m ||
                    Math.Abs(evidencedCost - plan.ActualCost) > 0.01m)
                    unjournaledResourcePlans.Add(plan.Id);
            }
            var unjournaledMovements = await _db.InventoryMovements.Where(x => x.CompanyId == companyId &&
                x.ProjectId == projectId && x.Quantity < 0m &&
                x.MovementType != MovementType.SupplierReturn && !postedMovementIds.Contains(x.Id))
                .Select(x => x.Id).ToListAsync(ct);
            var projectPurchaseOrderIds = await _db.PurchaseOrders.Where(x =>
                x.CompanyId == companyId && x.ProjectId == projectId).Select(x => x.Id).ToListAsync(ct);
            var unjournaledInvoices = await _db.ApInvoices.Where(x => x.CompanyId == companyId &&
                x.PurchaseOrderId.HasValue && projectPurchaseOrderIds.Contains(x.PurchaseOrderId.Value) &&
                x.Status != InvoiceStatus.Draft && x.Status != InvoiceStatus.Cancelled && !postedInvoiceIds.Contains(x.Id))
                .Select(x => x.Id).ToListAsync(ct);
            // A reversed/orphaned cost journal and its underlying source can describe the
            // same missing cost evidence. Count that source once, while retaining the separate
            // journal/source lists in the evidence payload for diagnosis.
            var unreconciledCostSources = projectCostJournals
                .Where(x => unreconciledCostJournals.Contains(x.Id))
                .Select(x => $"{x.SourceType}:{x.SourceId:N}");
            var unreconciledCosts = unreconciledCostSources
                .Concat(unjournaledTimesheets.Select(x => $"Timesheet:{x:N}"))
                .Concat(unjournaledMovements.Select(x => $"InventoryMovement:{x:N}"))
                .Concat(unjournaledInvoices.Select(x => $"ApInvoice:{x:N}"))
                .Concat(unjournaledResourcePlans.Select(x => $"ResourcePlan:{x:N}"))
                .Distinct(StringComparer.Ordinal).ToList();
            // Only include source costs whose linked journal is verified posted and unreversed.
            // Unreconciled/orphaned ProjectCostJournal rows remain blockers but must not inflate actuals.
            var totalActualCost = postedSources.Sum(x => x.Amount);
            var totalBilled = await _db.ProjectMilestones.Where(x => x.CompanyId == companyId &&
                x.ProjectId == projectId && x.Status != "Cancelled")
                .SumAsync(x => (decimal?)(x.BilledAmount - x.CreditedAmount), ct) ?? 0m;
            var blockerCount = openTasks.Count + unapprovedTimesheets.Count + openPlans.Count +
                unbilledMilestones.Count + unreconciledCosts.Count +
                invalidBillings.Count + inconsistentMilestones.Count + invalidCredits.Count + invalidCreditTotals.Count;
            var payload = new
            {
                ProjectId = projectId, GeneratedAt = DateTime.UtcNow,
                Project = await _db.Projects.Where(x => x.CompanyId == companyId && x.Id == projectId)
                    .Select(x => new { x.Id, x.Budget, x.StartDate, x.EndDate }).SingleAsync(ct),
                MilestoneBillings = milestoneBillings,
                BillingInvoices = billingInvoices,
                MilestoneCredits = milestoneCredits,
                CreditNotes = creditNotes,
                CostJournals = projectCostJournals,
                CompletedResourcePlans = completedPlans.Select(x => new { x.Id, x.ProjectId, x.ResourceType, x.ResourceName, x.EmployeeId, x.InventoryItemId, x.WarehouseId, x.VendorId, x.UnitOfMeasure, x.PlannedQuantity, x.PlannedUnitCost, x.ActualQuantity, x.ActualCost, x.StartDate, x.EndDate, x.Status, x.PreparedBy, x.ApprovedBy, x.ApprovedAt, x.CompletedBy, x.CompletedAt, x.Notes }),
                Milestones = billedMilestones,
                CreditTotals = inconsistentCreditTotals,
                OpenTasks = openTasks, UnapprovedTimesheets = unapprovedTimesheets,
                OpenResourcePlans = openPlans, UnbilledMilestones = unbilledMilestones,
                UnreconciledCostJournals = unreconciledCostJournals,
                UnjournaledTimesheets = unjournaledTimesheets,
                UnjournaledInventoryMovements = unjournaledMovements,
                UnjournaledApInvoices = unjournaledInvoices,
                UnjournaledResourcePlans = unjournaledResourcePlans,
                InvalidMilestoneBillings = invalidBillings, InconsistentMilestones = inconsistentMilestones,
                InvalidMilestoneCredits = invalidCredits, InconsistentCreditTotals = invalidCreditTotals,
                TotalActualCost = totalActualCost, TotalBilled = totalBilled, BlockerCount = blockerCount
            };
            return (openTasks.Count, unapprovedTimesheets.Count, openPlans.Count, unbilledMilestones.Count,
                unreconciledCosts.Count, blockerCount, totalActualCost, totalBilled,
                System.Text.Json.JsonSerializer.Serialize(payload));
        }

        public Task<ProjectTask> CreateTaskAsync(Guid companyId, Guid projectId, string name,
            Guid? assignedTo, DateTime? dueDate, decimal budgetedHours, Guid? predecessorTaskId,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(name) || budgetedHours < 0m)
                throw new InvalidOperationException("A task name and non-negative budgeted hours are required.");
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"project-closeout:{companyId:N}:{projectId:N}", token);
                await _db.AcquireTransactionLockAsync($"project:task-dependency-graph:{companyId:N}:{projectId:N}", token);
                var project = await _db.Projects.FirstOrDefaultAsync(x =>
                    x.Id == projectId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Project not found in this company.");
                if (project.Status is not (ProjectStatus.Planning or ProjectStatus.Active))
                    throw new InvalidOperationException("Tasks cannot be created on a closed project.");
                if (assignedTo.HasValue && !await _db.Users.AnyAsync(x =>
                    x.Id == assignedTo.Value && x.CompanyId == companyId && x.IsActive, token))
                    throw new InvalidOperationException("The task assignee must be an active user in this company.");
                if (dueDate.HasValue && dueDate.Value.Date < project.StartDate.Date)
                    throw new InvalidOperationException("The task due date cannot precede the project start date.");
                if (dueDate.HasValue && project.EndDate.HasValue &&
                    dueDate.Value.Date > project.EndDate.Value.Date)
                    throw new InvalidOperationException("The task due date cannot exceed the project end date.");

                if (predecessorTaskId.HasValue)
                {
                    if (predecessorTaskId == Guid.Empty)
                        throw new InvalidOperationException("A valid predecessor task is required.");
                    var predecessor = await _db.ProjectTasks.FirstOrDefaultAsync(x =>
                        x.Id == predecessorTaskId.Value && x.CompanyId == companyId &&
                        x.ProjectId == projectId, token)
                        ?? throw new InvalidOperationException("The predecessor task must belong to the same project and company.");
                    if (dueDate.HasValue && predecessor.DueDate.HasValue &&
                        dueDate.Value.Date < predecessor.DueDate.Value.Date)
                        throw new InvalidOperationException("A dependent task cannot be due before its predecessor.");
                }

                var task = new ProjectTask
                {
                    Id = Guid.NewGuid(), CompanyId = companyId, ProjectId = projectId,
                    Name = name.Trim(), AssignedTo = assignedTo, DueDate = dueDate?.Date,
                    BudgetedHours = budgetedHours, PredecessorTaskId = predecessorTaskId,
                    IsComplete = false
                };
                _db.ProjectTasks.Add(task);
                await _db.SaveChangesAsync(token);
                return task;
            }, ct);
        }

        public Task<ProjectTask> SetTaskCompletionAsync(Guid companyId, Guid projectId,
            Guid taskId, bool isComplete, CancellationToken ct = default) =>
            _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"project-closeout:{companyId:N}:{projectId:N}", token);
                await _db.AcquireTransactionLockAsync($"project:task-dependency-graph:{companyId:N}:{projectId:N}", token);
                var task = await _db.ProjectTasks.FirstOrDefaultAsync(x =>
                    x.Id == taskId && x.ProjectId == projectId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Task not found in this project and company.");
                // Share the exact task-hours lock used by timesheet submission and approval.
                // This makes the pending-timesheet closeout check atomic with new submissions.
                await _db.AcquireTransactionLockAsync($"project:task-hours:{companyId:N}:{task.Id:N}", token);
                if (!await _db.Projects.AnyAsync(x => x.Id == projectId && x.CompanyId == companyId &&
                    (x.Status == ProjectStatus.Planning || x.Status == ProjectStatus.Active), token))
                    throw new InvalidOperationException("Tasks cannot be changed on a closed project.");
                if (isComplete && task.PredecessorTaskId.HasValue &&
                    !await _db.ProjectTasks.AnyAsync(x => x.Id == task.PredecessorTaskId.Value &&
                        x.CompanyId == companyId && x.ProjectId == projectId && x.IsComplete, token))
                    throw new InvalidOperationException("Complete the predecessor task before completing this task.");
                if (isComplete && await _db.Timesheets.AnyAsync(x =>
                    x.CompanyId == companyId && x.ProjectId == projectId &&
                    x.TaskId == task.Id && !x.IsApproved, token))
                    throw new InvalidOperationException("A task cannot be completed while submitted timesheets remain unapproved; resolve the pending time evidence first.");
                if (!isComplete && await _db.ProjectTasks.AnyAsync(x =>
                    x.CompanyId == companyId && x.ProjectId == projectId &&
                    x.PredecessorTaskId == task.Id && x.IsComplete, token))
                    throw new InvalidOperationException("A completed task cannot be reopened while a dependent task remains complete.");
                task.IsComplete = isComplete;
                await _db.SaveChangesAsync(token);
                return task;
            }, ct);

        public Task<Timesheet> SubmitTimesheetAsync(Guid companyId, Guid employeeId, Guid projectId, Guid? taskId,
            DateTime date, decimal hours, string? description, decimal? billRate = null, CancellationToken ct = default)
        {
            if (date == default || hours <= 0m || hours > 24m || (billRate.HasValue && billRate.Value < 0m))
                throw new InvalidOperationException("A valid date, hours between 0 and 24, and a non-negative hourly cost rate are required.");

            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"project-closeout:{companyId:N}:{projectId:N}", token);
                if (taskId.HasValue)
                    await _db.AcquireTransactionLockAsync($"project:task-hours:{companyId:N}:{taskId.Value:N}", token);
                if (!await _db.Employees.AnyAsync(e => e.Id == employeeId && e.CompanyId == companyId && e.IsActive, token))
                    throw new InvalidOperationException("The employee must be active and belong to this company.");
                var project = await _db.Projects.FirstOrDefaultAsync(p => p.Id == projectId && p.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("The project does not belong to this company.");
                if (project.Status is not (ProjectStatus.Planning or ProjectStatus.Active) ||
                    date.Date < project.StartDate.Date ||
                    (project.EndDate.HasValue && date.Date > project.EndDate.Value.Date))
                    throw new InvalidOperationException("The timesheet date must fall within an open project's dates.");
                if (taskId.HasValue)
                {
                    var task = await _db.ProjectTasks.FirstOrDefaultAsync(t =>
                        t.Id == taskId.Value && t.ProjectId == projectId && t.CompanyId == companyId, token)
                        ?? throw new InvalidOperationException("The selected task does not belong to this project and company.");
                    if (task.IsComplete)
                        throw new InvalidOperationException("Timesheets cannot be submitted against a completed project task.");
                    if (task.DueDate.HasValue && date.Date > task.DueDate.Value.Date)
                        throw new InvalidOperationException("The timesheet date cannot be after the assigned task due date.");
                    if (task.BudgetedHours > 0m)
                    {
                        var alreadyReserved = await _db.Timesheets.Where(t =>
                            t.CompanyId == companyId && t.ProjectId == projectId && t.TaskId == taskId.Value)
                            .SumAsync(t => (decimal?)t.Hours, token) ?? 0m;
                        if (alreadyReserved + hours > task.BudgetedHours)
                            throw new InvalidOperationException($"The timesheet would exceed the task's budgeted hours. Remaining: {task.BudgetedHours - alreadyReserved:0.######}.");
                    }
                }

                var ts = new Timesheet
                {
                    CompanyId = companyId,
                    EmployeeId = employeeId,
                    ProjectId = projectId,
                    TaskId = taskId,
                    Date = date,
                    Hours = hours,
                    Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
                    BillRate = billRate,
                    IsApproved = false
                };
                _db.Timesheets.Add(ts);
                await _db.SaveChangesAsync(token);
                return ts;
            }, ct);
        }

        public Task<Timesheet> ApproveTimesheetAsync(Guid companyId, Guid timesheetId, Guid approvedBy, CancellationToken ct = default)
        {
            return _db.InTransactionAsync(async token =>
            {
                var ts = await _db.Timesheets.FirstOrDefaultAsync(
                    t => t.Id == timesheetId && t.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Timesheet not found.");
                await _db.AcquireTransactionLockAsync($"project-closeout:{companyId:N}:{ts.ProjectId:N}", token);
                await _db.AcquireTransactionLockAsync($"project:timesheet:{companyId:N}:{timesheetId:N}", token);
                await _db.Entry(ts).ReloadAsync(token);
                if (ts.IsApproved)
                    throw new InvalidOperationException("The timesheet has already been approved.");
                if (ts.CreatedBy.HasValue && ts.CreatedBy.Value == approvedBy)
                    throw new InvalidOperationException("The timesheet preparer cannot approve their own submission.");
                if (ts.TaskId.HasValue)
                {
                    await _db.AcquireTransactionLockAsync($"project:task-hours:{companyId:N}:{ts.TaskId.Value:N}", token);
                    var task = await _db.ProjectTasks.FirstOrDefaultAsync(x =>
                        x.Id == ts.TaskId.Value && x.ProjectId == ts.ProjectId && x.CompanyId == companyId, token);
                    if (task == null || task.IsComplete ||
                        (task.DueDate.HasValue && ts.Date.Date > task.DueDate.Value.Date))
                        throw new InvalidOperationException("The timesheet task must remain open and valid for the recorded work date.");
                    if (task.BudgetedHours > 0m)
                    {
                        var reservedTaskHours = await _db.Timesheets.Where(x =>
                            x.CompanyId == companyId && x.ProjectId == ts.ProjectId && x.TaskId == task.Id)
                            .SumAsync(x => (decimal?)x.Hours, token) ?? 0m;
                        if (reservedTaskHours > task.BudgetedHours)
                            throw new InvalidOperationException("The task's approved budgeted hours were reduced below submitted timesheet commitments; reconcile the task allocation before approval.");
                    }
                }
                var project = await _db.Projects.FirstOrDefaultAsync(x =>
                    x.Id == ts.ProjectId && x.CompanyId == companyId, token);
                if (project == null || project.Status is not (ProjectStatus.Planning or ProjectStatus.Active) ||
                    ts.Date.Date < project.StartDate.Date ||
                    (project.EndDate.HasValue && ts.Date.Date > project.EndDate.Value.Date))
                    throw new InvalidOperationException("The timesheet cannot be approved outside an open project's dates.");
                if (!await _db.Employees.AnyAsync(x =>
                    x.Id == ts.EmployeeId && x.CompanyId == companyId && x.IsActive, token))
                    throw new InvalidOperationException("The timesheet employee must still be active in this company.");
                ts.IsApproved = true;
                ts.ApprovedBy = approvedBy;
                await _db.SaveChangesAsync(token);
                return ts;
            }, ct);
        }

        /// <summary>
        /// Reclassifies a specified portion of a posted payroll employee's gross salary cost to project WIP,
        /// using an independently approved timesheet as evidence. The source payroll expense is credited and
        /// project WIP is debited in the payroll currency/rate. A stable timesheet reference plus a transaction
        /// lock makes retries idempotent; the employee's period gross pay is the hard allocation ceiling.
        /// </summary>
        public Task<JournalEntry> AllocateApprovedTimesheetLabourAsync(Guid companyId, Guid timesheetId,
            Guid payrollRunId, decimal costAmount, Guid actorId, CancellationToken ct = default)
        {
            if (costAmount <= 0m || actorId == Guid.Empty)
                throw new InvalidOperationException("A positive labour cost and authenticated allocating user are required.");
            if (_gl == null)
                throw new InvalidOperationException("GL posting is unavailable for project labour allocation.");

            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                var timesheet = await _db.Timesheets.FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Id == timesheetId, token)
                    ?? throw new InvalidOperationException("Timesheet not found in this company.");
                await _db.AcquireTransactionLockAsync($"project-closeout:{companyId:N}:{timesheet.ProjectId:N}", token);
                await _db.AcquireTransactionLockAsync(
                    $"project-cost-source:{companyId:N}:Timesheet:{timesheetId:N}", token);
                await _db.AcquireTransactionLockAsync($"project:timesheet-labour:{companyId:N}:{timesheetId:N}", token);
                if (await _db.ProjectCostJournals.AnyAsync(x => x.CompanyId == companyId &&
                    x.ProjectId == timesheet.ProjectId && x.SourceType == "Timesheet" &&
                    x.SourceId == timesheetId && (x.Status == "Draft" || x.Status == "Posted"), token))
                    throw new InvalidOperationException("This timesheet already has a project-cost journal; payroll WIP allocation would double-count the same labour source.");
                await _db.Entry(timesheet).ReloadAsync(token);
                if (!timesheet.IsApproved || !timesheet.ApprovedBy.HasValue)
                    throw new InvalidOperationException("Only independently approved timesheets can be allocated to payroll labour cost.");
                if (timesheet.CreatedBy == actorId || timesheet.ApprovedBy == actorId)
                    throw new InvalidOperationException("The timesheet preparer and approver cannot allocate its payroll cost.");

                var run = await _db.PayrollRuns.Include(x => x.Lines).FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Id == payrollRunId, token)
                    ?? throw new InvalidOperationException("Payroll run not found in this company.");
                if (run.Status != PayrollRunStatus.Posted || !run.JournalEntryId.HasValue)
                    throw new InvalidOperationException("Project labour can only be allocated from a posted payroll run.");
                if (timesheet.Date.Year != run.PeriodYear || timesheet.Date.Month != run.PeriodMonth)
                    throw new InvalidOperationException("The approved timesheet date must fall within the selected payroll period.");
                var payrollLine = run.Lines.SingleOrDefault(x => x.EmployeeId == timesheet.EmployeeId)
                    ?? throw new InvalidOperationException("The posted payroll run has no unique line for the timesheet employee.");

                // Different approved timesheets for the same employee can be allocated concurrently.
                // Serialise the period-level ceiling check across all of them, not only retries of
                // the same timesheet, so concurrent allocations cannot overdraw payroll cost.
                await _db.AcquireTransactionLockAsync(
                    $"project:payroll-labour:{companyId:N}:{payrollRunId:N}:{timesheet.EmployeeId:N}", token);

                var project = await _db.Projects.FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Id == timesheet.ProjectId, token)
                    ?? throw new InvalidOperationException("The timesheet project does not belong to this company.");
                if (project.Status is not (ProjectStatus.Planning or ProjectStatus.Active) ||
                    timesheet.Date.Date < project.StartDate.Date ||
                    (project.EndDate.HasValue && timesheet.Date.Date > project.EndDate.Value.Date))
                    throw new InvalidOperationException("The timesheet project must be active for the approved work date.");
                if (payrollLine.ProjectId.HasValue)
                    throw new InvalidOperationException(
                        $"The payroll line is already attributed to project {payrollLine.ProjectId.Value}; it cannot be reallocated to project {project.Id}.");
                if (payrollLine.GrantId.HasValue && payrollLine.GrantId != project.GrantId)
                    throw new InvalidOperationException(
                        "The payroll line's grant attribution does not match the project's linked grant; cross-grant labour reallocation is blocked.");
                if (project.GrantId.HasValue && !await _db.Grants.AnyAsync(x =>
                    x.CompanyId == companyId && x.Id == project.GrantId.Value && x.Status == GrantStatus.Active, token))
                    throw new InvalidOperationException("The project grant must remain active before labour can be allocated.");

                var reference = $"PROJECT-LABOUR-{timesheet.Id:N}";
                var priorAllocationsForTimesheet = await _db.JournalEntries.IgnoreQueryFilters().AsNoTracking()
                    .Include(x => x.Lines)
                    .Where(x => x.CompanyId == companyId && x.Reference == reference && x.ReversalOfId == null)
                    .ToListAsync(token);
                if (priorAllocationsForTimesheet.Any(x => x.Status != JournalStatus.Reversed))
                    throw new InvalidOperationException("This timesheet already has an active project labour allocation journal. Reverse it through the controlled GL reversal workflow before any correction.");
                var reversedAllocationIds = priorAllocationsForTimesheet.Select(x => x.Id).ToArray();
                if (reversedAllocationIds.Length > 0)
                {
                    var priorReversals = await _db.JournalEntries.IgnoreQueryFilters().AsNoTracking()
                        .Include(x => x.Lines)
                        .Where(x => x.CompanyId == companyId && x.ReversalOfId.HasValue &&
                            reversedAllocationIds.Contains(x.ReversalOfId.Value))
                        .ToListAsync(token);


                    foreach (var original in priorAllocationsForTimesheet)
                    {
                        var reversals = priorReversals.Where(x => x.ReversalOfId == original.Id).ToList();
                        if (reversals.Count != 1 || !ReconciliationService.JournalReversesExactly(original, reversals[0]))
                            throw new InvalidOperationException("A prior project labour allocation is marked reversed without exactly one posted, dimension-preserving equal-and-opposite reversal; correction is blocked.");
                    }
                }

                var payrollJournal = await _db.JournalEntries.Include(x => x.Lines).FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Id == run.JournalEntryId.Value &&
                    x.Source == JournalSource.Payroll && x.Status == JournalStatus.Posted &&
                    !_db.JournalEntries.Any(reversal => reversal.CompanyId == companyId &&
                        reversal.ReversalOfId == x.Id), token)
                    ?? throw new InvalidOperationException("The payroll run's linked posted payroll journal is missing or invalid.");
                if (payrollJournal.ReversalOfId.HasValue ||
                    payrollJournal.EntryDate.Year != run.PeriodYear ||
                    payrollJournal.EntryDate.Month != run.PeriodMonth ||
                    payrollJournal.Reference != $"PAYROLL-{run.PeriodYear}{run.PeriodMonth:D2}-{run.Currency}" ||
                    payrollJournal.Lines.Count < 2 ||
                    payrollJournal.Lines.Sum(x => x.Debit) != payrollJournal.Lines.Sum(x => x.Credit) ||
                    payrollJournal.Lines.Sum(x => x.BaseDebit) != payrollJournal.Lines.Sum(x => x.BaseCredit))
                    throw new InvalidOperationException("The payroll source journal must be the balanced original for this payroll period and currency before project labour can be capitalised.");
                var salaryExpenseLines = payrollJournal.Lines.Where(x =>
                    x.Narrative == "Gross salaries expense" && x.Debit > 0m).ToList();
                var salaryAccountIds = salaryExpenseLines.Select(x => x.GlAccountId).Distinct().ToList();
                var salaryRates = salaryExpenseLines.Select(x => x.ExchangeRate).Distinct().ToList();
                if (salaryAccountIds.Count != 1 || salaryRates.Count != 1 ||
                    salaryExpenseLines.Any(x => !string.Equals(x.Currency, run.Currency, StringComparison.OrdinalIgnoreCase)) ||
                    salaryExpenseLines.Sum(x => x.Debit) != run.Lines.Sum(x => x.GrossPay))
                    throw new InvalidOperationException("The payroll journal gross-salary expense does not reconcile to the posted payroll run or has inconsistent account/currency/rate provenance.");
                var salaryExpenseAccountId = salaryAccountIds[0];
                if (!await _db.GlAccounts.AnyAsync(x => x.CompanyId == companyId && x.Id == salaryExpenseAccountId &&
                    x.IsActive && x.IsPostable && x.Type == GlAccountType.Expense, token))
                    throw new InvalidOperationException("The posted payroll salary expense account is no longer active and postable.");

                const string employerExpenseNarrative = "NSSA employer contribution expense";
                var employerExpenseLines = payrollJournal.Lines.Where(x =>
                    x.Narrative == employerExpenseNarrative && x.Debit > 0m).ToList();
                var employerContributionTotal = run.Lines.Sum(x => x.NssaEmployer);
                Guid? employerExpenseAccountId = null;
                if (employerContributionTotal > 0m)
                {
                    var employerAccountIds = employerExpenseLines.Select(x => x.GlAccountId).Distinct().ToList();
                    var employerRates = employerExpenseLines.Select(x => x.ExchangeRate).Distinct().ToList();
                    if (employerAccountIds.Count != 1 || employerRates.Count != 1 ||
                        employerRates[0] != salaryRates[0] ||
                        employerExpenseLines.Any(x => !string.Equals(x.Currency, run.Currency, StringComparison.OrdinalIgnoreCase)) ||
                        employerExpenseLines.Sum(x => x.Debit) != employerContributionTotal)
                        throw new InvalidOperationException("The payroll journal employer NSSA expense does not reconcile to the posted payroll run or has inconsistent account/currency/rate provenance.");
                    employerExpenseAccountId = employerAccountIds[0];
                    if (!await _db.GlAccounts.AnyAsync(x => x.CompanyId == companyId && x.Id == employerExpenseAccountId.Value &&
                        x.IsActive && x.IsPostable && x.Type == GlAccountType.Expense, token))
                        throw new InvalidOperationException("The posted employer NSSA expense account is no longer active and postable.");
                }

                var periodStart = new DateTime(run.PeriodYear, run.PeriodMonth, 1);
                var periodEnd = periodStart.AddMonths(1);
                var periodTimesheetIds = await _db.Timesheets.Where(x => x.CompanyId == companyId &&
                    x.EmployeeId == timesheet.EmployeeId && x.IsApproved &&
                    x.Date >= periodStart && x.Date < periodEnd).Select(x => x.Id).ToListAsync(token);
                var allocationReferences = periodTimesheetIds.Select(x => $"PROJECT-LABOUR-{x:N}").ToList();
                var priorAllocations = await _db.JournalEntries.Include(x => x.Lines).Where(x =>
                    x.CompanyId == companyId && x.Status == JournalStatus.Posted && x.ReversalOfId == null &&
                    allocationReferences.Contains(x.Reference!)).ToListAsync(token);
                var alreadyAllocated = priorAllocations.SelectMany(x => x.Lines).Where(x =>
                    x.Narrative == "Project labour allocation - salary reclassification" ||
                    x.Narrative == "Project labour allocation - employer contribution reclassification")
                    .Sum(x => x.Credit);
                var employeeLabourCost = payrollLine.GrossPay + payrollLine.NssaEmployer;
                var remainingLabourCost = employeeLabourCost - alreadyAllocated;
                if (costAmount > remainingLabourCost)
                    throw new InvalidOperationException($"The requested project labour allocation exceeds the employee's unallocated gross salary plus employer NSSA cost. Remaining: {remainingLabourCost:0.######} {run.Currency}.");
                var salaryAllocation = employeeLabourCost == 0m ? 0m :
                    Math.Round(costAmount * payrollLine.GrossPay / employeeLabourCost, 6, MidpointRounding.AwayFromZero);
                var employerAllocation = costAmount - salaryAllocation;

                var setting = await _db.CompanySettings.FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Key == "inventory.accounting.wipAccountId", token);
                if (setting == null || !Guid.TryParse(setting.Value, out var wipAccountId) ||
                    !await _db.GlAccounts.AnyAsync(x => x.CompanyId == companyId && x.Id == wipAccountId &&
                        x.IsActive && x.IsPostable && x.Type == GlAccountType.Asset, token))
                    throw new InvalidOperationException("Configure an active, postable WIP asset account before allocating project labour.");

                var costCentreId = project.CostCentreId ?? payrollLine.CostCentreId;
                var journal = await _gl.PostAsync(companyId, timesheet.Date, JournalSource.Payroll,
                    $"Project labour allocation: {project.ProjectNo} / {timesheet.EmployeeId:D}", reference,
                    new[]
                    {
                        new GlLineRequest(wipAccountId, costAmount, 0m, run.Currency, salaryRates[0],
                            costCentreId, "Capitalise approved project timesheet labour into WIP",
                            payrollLine.FundCentreId, project.GrantId, ProjectId: project.Id),
                        new GlLineRequest(salaryExpenseAccountId, 0m, salaryAllocation, run.Currency, salaryRates[0],
                            payrollLine.CostCentreId, "Project labour allocation - salary reclassification",
                            payrollLine.FundCentreId, payrollLine.GrantId, ProjectId: payrollLine.ProjectId)
                    }.Concat(employerAllocation > 0m && employerExpenseAccountId.HasValue
                        ? new[]
                        {
                            new GlLineRequest(employerExpenseAccountId.Value, 0m, employerAllocation, run.Currency,
                                salaryRates[0], payrollLine.CostCentreId,
                                "Project labour allocation - employer contribution reclassification",
                                payrollLine.FundCentreId, payrollLine.GrantId, ProjectId: payrollLine.ProjectId)
                        }
                        : Array.Empty<GlLineRequest>()), token, actorId);

                _auditProjectAllocation(companyId, actorId, timesheet, payrollRunId, project.Id, costAmount, run.Currency, journal.Id);
                await _db.SaveChangesAsync(token);
                return journal;
            }, ct);
        }

        private void _auditProjectAllocation(Guid companyId, Guid actorId, Timesheet timesheet,
            Guid payrollRunId, Guid projectId, decimal amount, string currency, Guid journalId)
        {
            // The journal itself is the immutable accounting evidence; the audit row binds it to its source timesheet.
            var audit = new AuditService(_db);
            audit.Record(companyId, actorId, "Project.TimesheetLabourAllocated", "Projects", nameof(Timesheet),
                timesheet.Id, before: new { labourAllocationJournalId = (Guid?)null },
                after: new { payrollRunId, projectId, amount, currency, journalId });
        }

        /// <summary>Budget vs actual: sums approved timesheet hours multiplied by bill rate against the project budget.</summary>
        public async Task<(decimal BudgetedCost, decimal ActualCost, decimal VariancePct)> GetBudgetVsActualAsync(
            Guid companyId, Guid projectId, CancellationToken ct = default)
        {
            var project = await _db.Projects.FirstOrDefaultAsync(p => p.Id == projectId && p.CompanyId == companyId, ct)
                ?? throw new InvalidOperationException("Project not found.");

            var actual = await _db.Timesheets
                .Where(t => t.CompanyId == companyId && t.ProjectId == projectId && t.IsApproved)
                .SumAsync(t => t.Hours * (t.BillRate ?? 0m), ct);

            var variance = project.Budget == 0m ? 0m : Math.Round((actual - project.Budget) / project.Budget * 100m, 2);
            return (project.Budget, actual, variance);
        }
    }
}
