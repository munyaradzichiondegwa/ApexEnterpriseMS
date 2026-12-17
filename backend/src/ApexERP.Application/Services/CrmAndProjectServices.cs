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
            var lead = await _db.CrmLeads.FirstOrDefaultAsync(l => l.Id == leadId && l.CompanyId == companyId, ct)
                ?? throw new InvalidOperationException("Lead not found.");
            lead.Status = newStatus;
            await _db.SaveChangesAsync(ct);
            return lead;
        }

        public async Task<SalesOrder> CreateSalesOrderAsync(Guid companyId, Guid customerId, DateTime orderDate,
            IEnumerable<SalesOrderLineRequest> lines, CancellationToken ct = default)
        {
            var requestedLines = lines.ToList();
            if (requestedLines.Count == 0 || requestedLines.Any(l => l.InventoryItemId == Guid.Empty || l.Quantity <= 0m || l.UnitPrice < 0m))
                throw new InvalidOperationException("A sales order requires at least one valid item line with positive quantity and non-negative unit price.");
            if (!await _db.Customers.AnyAsync(c => c.Id == customerId && c.CompanyId == companyId && c.IsActive, ct))
                throw new InvalidOperationException("The customer must be active and belong to this company.");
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
                if (order.Status == SalesOrderStatus.Invoiced && order.ArInvoiceId.HasValue)
                    return await _db.ArInvoices.FirstOrDefaultAsync(i =>
                        i.Id == order.ArInvoiceId.Value && i.CompanyId == companyId, token)
                        ?? throw new InvalidOperationException("The sales order is marked invoiced but its linked AR invoice is missing.");

                if (order.Status != SalesOrderStatus.Confirmed)
                    throw new InvalidOperationException("Only confirmed sales orders can be invoiced.");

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
                    return new ArInvoiceLineRequest(item.Name, l.Quantity, l.UnitPrice, null, item.SalesAccountId ?? incomeAccountId);
                });

                var company = await _db.Companies.FirstOrDefaultAsync(c => c.Id == companyId, token)
                    ?? throw new InvalidOperationException("Company not found.");
                var functionalCurrency = company.FunctionalCurrency.Trim().ToUpperInvariant();
                var invoiceCurrency = customer.Currency.Trim().ToUpperInvariant();
                var fxRate = 1m;
                if (!string.Equals(invoiceCurrency, functionalCurrency, StringComparison.OrdinalIgnoreCase))
                {
                    var direct = await _db.ExchangeRates.Where(r => r.CompanyId == companyId &&
                        r.FromCurrency == invoiceCurrency && r.ToCurrency == functionalCurrency &&
                        r.RateDate <= order.OrderDate.Date && r.Rate > 0)
                        .OrderByDescending(r => r.RateDate).FirstOrDefaultAsync(token);
                    if (direct != null) fxRate = direct.Rate;
                    else
                    {
                        var inverse = await _db.ExchangeRates.Where(r => r.CompanyId == companyId &&
                            r.FromCurrency == functionalCurrency && r.ToCurrency == invoiceCurrency &&
                            r.RateDate <= order.OrderDate.Date && r.Rate > 0)
                            .OrderByDescending(r => r.RateDate).FirstOrDefaultAsync(token);
                        if (inverse == null)
                            throw new InvalidOperationException($"No exchange rate is configured from {invoiceCurrency} to {functionalCurrency} for the invoice date.");
                        fxRate = 1m / inverse.Rate;
                    }
                }

                var invoice = await _ar.CreateInvoiceAsync(companyId, order.CustomerId, order.OrderDate,
                    invoiceCurrency, fxRate, lineRequests, vatControlAccountId, null, token);
                order.ArInvoiceId = invoice.Id;
                order.Status = SalesOrderStatus.Invoiced;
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

        public ProjectService(ApexErpDbContext db)
        {
            _db = db;
        }

        public async Task<Timesheet> SubmitTimesheetAsync(Guid companyId, Guid employeeId, Guid projectId, Guid? taskId,
            DateTime date, decimal hours, string? description, decimal? billRate = null, CancellationToken ct = default)
        {
            if (date == default || hours <= 0m || hours > 24m || (billRate.HasValue && billRate.Value < 0m))
                throw new InvalidOperationException("A valid date, hours between 0 and 24, and a non-negative hourly cost rate are required.");

            if (!await _db.Employees.AnyAsync(e => e.Id == employeeId && e.CompanyId == companyId && e.IsActive, ct))
                throw new InvalidOperationException("The employee must be active and belong to this company.");
            if (!await _db.Projects.AnyAsync(p => p.Id == projectId && p.CompanyId == companyId, ct))
                throw new InvalidOperationException("The project does not belong to this company.");
            if (taskId.HasValue && !await _db.ProjectTasks.AnyAsync(t =>
                t.Id == taskId.Value && t.ProjectId == projectId && t.CompanyId == companyId, ct))
                throw new InvalidOperationException("The selected task does not belong to this project and company.");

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
            await _db.SaveChangesAsync(ct);
            return ts;
        }

        public Task<Timesheet> ApproveTimesheetAsync(Guid companyId, Guid timesheetId, Guid approvedBy, CancellationToken ct = default)
        {
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"project:timesheet:{companyId:N}:{timesheetId:N}", token);
                var ts = await _db.Timesheets.FirstOrDefaultAsync(
                    t => t.Id == timesheetId && t.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Timesheet not found.");
                if (ts.IsApproved)
                    throw new InvalidOperationException("The timesheet has already been approved.");
                if (ts.CreatedBy.HasValue && ts.CreatedBy.Value == approvedBy)
                    throw new InvalidOperationException("The timesheet preparer cannot approve their own submission.");
                ts.IsApproved = true;
                ts.ApprovedBy = approvedBy;
                await _db.SaveChangesAsync(token);
                return ts;
            }, ct);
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
