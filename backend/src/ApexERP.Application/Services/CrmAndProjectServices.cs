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

        public async Task<ProjectTask> CreateTaskAsync(Guid companyId, Guid projectId, string name,
            Guid? assignedTo, DateTime? dueDate, decimal budgetedHours, Guid? predecessorTaskId,
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(name) || budgetedHours < 0m)
                throw new InvalidOperationException("A task name and non-negative budgeted hours are required.");
            var project = await _db.Projects.FirstOrDefaultAsync(x =>
                x.Id == projectId && x.CompanyId == companyId, ct)
                ?? throw new InvalidOperationException("Project not found in this company.");
            if (project.Status is not (ProjectStatus.Planning or ProjectStatus.Active))
                throw new InvalidOperationException("Tasks cannot be created on a closed project.");
            if (assignedTo.HasValue && !await _db.Users.AnyAsync(x =>
                x.Id == assignedTo.Value && x.CompanyId == companyId && x.IsActive, ct))
                throw new InvalidOperationException("The task assignee must be an active user in this company.");
            if (dueDate.HasValue && dueDate.Value.Date < project.StartDate.Date)
                throw new InvalidOperationException("The task due date cannot precede the project start date.");
            if (dueDate.HasValue && project.EndDate.HasValue &&
                dueDate.Value.Date > project.EndDate.Value.Date)
                throw new InvalidOperationException("The task due date cannot exceed the project end date.");

            if (predecessorTaskId.HasValue)
            {
                var predecessor = await _db.ProjectTasks.FirstOrDefaultAsync(x =>
                    x.Id == predecessorTaskId.Value && x.CompanyId == companyId &&
                    x.ProjectId == projectId, ct)
                    ?? throw new InvalidOperationException("The predecessor task must belong to the same project and company.");
                if (predecessorTaskId == Guid.Empty)
                    throw new InvalidOperationException("A valid predecessor task is required.");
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
            await _db.SaveChangesAsync(ct);
            return task;
        }

        public Task<ProjectTask> SetTaskCompletionAsync(Guid companyId, Guid projectId,
            Guid taskId, bool isComplete, CancellationToken ct = default) =>
            _db.InTransactionAsync(async token =>
            {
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
                await _db.AcquireTransactionLockAsync($"project:timesheet:{companyId:N}:{timesheetId:N}", token);
                var ts = await _db.Timesheets.FirstOrDefaultAsync(
                    t => t.Id == timesheetId && t.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Timesheet not found.");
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
                await _db.AcquireTransactionLockAsync($"project:timesheet-labour:{companyId:N}:{timesheetId:N}", token);
                var timesheet = await _db.Timesheets.FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Id == timesheetId, token)
                    ?? throw new InvalidOperationException("Timesheet not found in this company.");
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
                if (payrollLine.ProjectId == project.Id)
                    throw new InvalidOperationException("This payroll line is already attributed directly to the timesheet project; a second allocation would double-count its cost.");
                if (project.GrantId.HasValue && !await _db.Grants.AnyAsync(x =>
                    x.CompanyId == companyId && x.Id == project.GrantId.Value && x.Status == GrantStatus.Active, token))
                    throw new InvalidOperationException("The project grant must remain active before labour can be allocated.");

                var reference = $"PROJECT-LABOUR-{timesheet.Id:N}";
                var priorAllocationsForTimesheet = await _db.JournalEntries.IgnoreQueryFilters().AsNoTracking()
                    .Where(x => x.CompanyId == companyId && x.Reference == reference && x.ReversalOfId == null)
                    .Select(x => new { x.Id, x.Status }).ToListAsync(token);
                if (priorAllocationsForTimesheet.Any(x => x.Status != JournalStatus.Reversed))
                    throw new InvalidOperationException("This timesheet already has an active project labour allocation journal. Reverse it through the controlled GL reversal workflow before any correction.");
                var reversedAllocationIds = priorAllocationsForTimesheet
                    .Where(x => x.Status == JournalStatus.Reversed).Select(x => x.Id).ToArray();
                if (reversedAllocationIds.Length > 0)
                {
                    var verifiedReversalIds = await _db.JournalEntries.IgnoreQueryFilters().AsNoTracking()
                        .Where(x => x.CompanyId == companyId && x.ReversalOfId.HasValue &&
                            reversedAllocationIds.Contains(x.ReversalOfId.Value) && x.Status == JournalStatus.Posted)
                        .Select(x => x.ReversalOfId!.Value).Distinct().ToListAsync(token);
                    if (verifiedReversalIds.Count != reversedAllocationIds.Length)
                        throw new InvalidOperationException("A prior project labour allocation is marked reversed without a current posted reversal journal; correction is blocked.");
                }

                var payrollJournal = await _db.JournalEntries.Include(x => x.Lines).FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Id == run.JournalEntryId.Value &&
                    x.Source == JournalSource.Payroll && x.Status == JournalStatus.Posted, token)
                    ?? throw new InvalidOperationException("The payroll run's linked posted payroll journal is missing or invalid.");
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
