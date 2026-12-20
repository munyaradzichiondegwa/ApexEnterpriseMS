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
    public record ProjectCloseoutReadiness(
        Guid ProjectId, string ProjectNo, DateTime ProposedCloseoutDate, bool ReadyToClose,
        int OpenTaskCount, int UnapprovedTimesheetCount, int UnallocatedApprovedTimesheetCount,
        int OpenWorkOrderCount, int OpenPurchaseOrderCount, int OutstandingApInvoiceCount, decimal OutstandingApAmount,
        decimal OutstandingCommitmentAmount, decimal ProjectWipBalance,
        IReadOnlyList<string> Exceptions);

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

        public Task<Timesheet> SubmitTimesheetAsync(Guid companyId, Guid employeeId, Guid projectId, Guid? taskId,
            DateTime date, decimal hours, string? description, decimal? billRate = null, CancellationToken ct = default)
        {
            if (date == default || hours <= 0m || hours > 24m || (billRate.HasValue && billRate.Value < 0m))
                throw new InvalidOperationException("A valid date, hours between 0 and 24, and a non-negative hourly cost rate are required.");

            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"project:closeout:{companyId:N}:{projectId:N}", token);
                if (!await _db.Employees.AnyAsync(e => e.Id == employeeId && e.CompanyId == companyId && e.IsActive, token))
                    throw new InvalidOperationException("The employee must be active and belong to this company.");
                var project = await _db.Projects.FirstOrDefaultAsync(p =>
                    p.Id == projectId && p.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("The project does not belong to this company.");
                if (project.Status is not (ProjectStatus.Planning or ProjectStatus.Active) ||
                    date.Date < project.StartDate.Date || (project.EndDate.HasValue && date.Date > project.EndDate.Value.Date))
                    throw new InvalidOperationException("Timesheets can only be submitted for dates within an open project.");
                if (taskId.HasValue && !await _db.ProjectTasks.AnyAsync(t =>
                    t.Id == taskId.Value && t.ProjectId == projectId && t.CompanyId == companyId, token))
                    throw new InvalidOperationException("The selected task does not belong to this project and company.");

                var ts = new Timesheet
                {
                    CompanyId = companyId, EmployeeId = employeeId, ProjectId = projectId,
                    TaskId = taskId, Date = date, Hours = hours,
                    Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim(),
                    BillRate = billRate, IsApproved = false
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
                await _db.AcquireTransactionLockAsync($"project:closeout:{companyId:N}:{ts.ProjectId:N}", token);
                var project = await _db.Projects.FirstOrDefaultAsync(p =>
                    p.Id == ts.ProjectId && p.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("The timesheet project no longer belongs to this company.");
                if (project.Status is not (ProjectStatus.Planning or ProjectStatus.Active) ||
                    ts.Date.Date < project.StartDate.Date || (project.EndDate.HasValue && ts.Date.Date > project.EndDate.Value.Date))
                    throw new InvalidOperationException("Timesheets cannot be approved after project closeout or outside the project dates.");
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
                await _db.AcquireTransactionLockAsync($"project:closeout:{companyId:N}:{timesheet.ProjectId:N}", token);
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

        /// <summary>
        /// Evaluates project closeout against operational source records, outstanding AP and procurement
        /// commitments, and project-tagged posted WIP. This is a readiness control, not an independent
        /// accounting certification.
        /// </summary>
        public async Task<ProjectCloseoutReadiness> GetCloseoutReadinessAsync(
            Guid companyId, Guid projectId, DateTime proposedCloseoutDate, CancellationToken ct = default)
        {
            var project = await _db.Projects.FirstOrDefaultAsync(p =>
                p.Id == projectId && p.CompanyId == companyId, ct)
                ?? throw new InvalidOperationException("Project not found in this company.");
            var exceptions = new List<string>();
            if (project.Status == ProjectStatus.Completed)
                exceptions.Add("The project is already completed.");
            if (project.Status is not (ProjectStatus.Planning or ProjectStatus.Active or ProjectStatus.OnHold))
                exceptions.Add("The project status does not permit closeout.");
            if (proposedCloseoutDate == default || proposedCloseoutDate.Date < project.StartDate.Date ||
                proposedCloseoutDate.Date > DateTime.UtcNow.Date)
                exceptions.Add("The proposed closeout date must be on or after the project start date and cannot be in the future.");

            var openTaskCount = await _db.ProjectTasks.CountAsync(t =>
                t.CompanyId == companyId && t.ProjectId == projectId && !t.IsComplete, ct);
            if (openTaskCount > 0)
                exceptions.Add($"{openTaskCount} project task(s) remain incomplete.");

            var unapprovedTimesheetCount = await _db.Timesheets.CountAsync(t =>
                t.CompanyId == companyId && t.ProjectId == projectId && !t.IsApproved, ct);
            if (unapprovedTimesheetCount > 0)
                exceptions.Add($"{unapprovedTimesheetCount} project timesheet(s) remain unapproved.");

            var approvedTimesheets = await _db.Timesheets.Where(t =>
                t.CompanyId == companyId && t.ProjectId == projectId && t.IsApproved).ToListAsync(ct);
            var approvedTimesheetIds = approvedTimesheets.Select(t => t.Id).ToArray();
            var allocatedTimesheetIds = approvedTimesheetIds.Length == 0 ? new HashSet<Guid>() :
                (await _db.AuditLogs.Where(a => a.CompanyId == companyId &&
                    a.EntityType == nameof(Timesheet) && a.Action == "Project.TimesheetLabourAllocated" &&
                    approvedTimesheetIds.Contains(a.EntityId)).Select(a => a.EntityId).ToListAsync(ct)).ToHashSet();
            var directProjectPayroll = await (from line in _db.PayrollLines
                join run in _db.PayrollRuns on line.PayrollRunId equals run.Id
                where line.CompanyId == companyId && line.ProjectId == projectId &&
                    run.CompanyId == companyId && run.Status == PayrollRunStatus.Posted
                select new { line.EmployeeId, run.PeriodYear, run.PeriodMonth }).ToListAsync(ct);
            var unallocatedApprovedTimesheetCount = approvedTimesheets.Count(t =>
                !allocatedTimesheetIds.Contains(t.Id) &&
                !directProjectPayroll.Any(p => p.EmployeeId == t.EmployeeId &&
                    p.PeriodYear == t.Date.Year && p.PeriodMonth == t.Date.Month));
            if (unallocatedApprovedTimesheetCount > 0)
                exceptions.Add($"{unallocatedApprovedTimesheetCount} approved project timesheet(s) have no posted payroll cost allocation.");

            var openWorkOrderCount = await _db.WorkOrders.CountAsync(w =>
                w.CompanyId == companyId && w.ProjectId == projectId &&
                w.Status != WorkOrderStatus.Completed && w.Status != WorkOrderStatus.Cancelled, ct);
            if (openWorkOrderCount > 0)
                exceptions.Add($"{openWorkOrderCount} manufacturing work order(s) remain open.");

            var apInvoices = await _db.ApInvoices.Where(i => i.CompanyId == companyId &&
                i.ProjectId == projectId && i.Outstanding > 0m).ToListAsync(ct);
            var outstandingApAmount = apInvoices.Sum(i => i.Outstanding);
            if (apInvoices.Count > 0)
                exceptions.Add($"{apInvoices.Count} project AP invoice(s) retain an outstanding balance of {outstandingApAmount:N2}.");

            var projectPurchaseOrders = await _db.PurchaseOrders.Where(p =>
                p.CompanyId == companyId && p.ProjectId == projectId).ToListAsync(ct);
            var openPurchaseOrderCount = projectPurchaseOrders.Count(p =>
                p.Status != PurchaseOrderStatus.Fulfilled && p.Status != PurchaseOrderStatus.Cancelled);
            if (openPurchaseOrderCount > 0)
                exceptions.Add($"{openPurchaseOrderCount} project purchase order(s) remain open or partially received.");
            var purchaseOrderIds = projectPurchaseOrders.Select(p => p.Id).ToArray();
            var commitments = purchaseOrderIds.Length == 0 ? new List<Commitment>() :
                await _db.Commitments.Where(c => c.CompanyId == companyId &&
                    purchaseOrderIds.Contains(c.PurchaseOrderId) && c.Status == CommitmentStatus.Active)
                    .ToListAsync(ct);
            var outstandingCommitmentAmount = commitments.Sum(c => Math.Max(0m, c.Amount - c.RealisedAmount));
            if (outstandingCommitmentAmount > 0.01m)
                exceptions.Add($"Project procurement commitments retain {outstandingCommitmentAmount:N2} outstanding.");

            var wipBalance = 0m;
            var wipSetting = await _db.CompanySettings.FirstOrDefaultAsync(s =>
                s.CompanyId == companyId && s.Key == "inventory.accounting.wipAccountId", ct);
            if (wipSetting == null || !Guid.TryParse(wipSetting.Value, out var wipAccountId) ||
                !await _db.GlAccounts.AnyAsync(a => a.CompanyId == companyId && a.Id == wipAccountId &&
                    a.IsActive && a.IsPostable && a.Type == GlAccountType.Asset, ct))
            {
                if (openWorkOrderCount > 0 || await _db.JournalLines.AnyAsync(l =>
                    l.ProjectId == projectId && _db.JournalEntries.Any(j =>
                        j.Id == l.JournalEntryId && j.CompanyId == companyId &&
                        j.Status == JournalStatus.Posted && j.Source == JournalSource.Manufacturing), ct))
                    exceptions.Add("The project has manufacturing activity but no valid active WIP asset account is configured; project WIP cannot be certified.");
            }
            else
            {
                wipBalance = await _db.JournalLines.Where(l => l.ProjectId == projectId &&
                    l.GlAccountId == wipAccountId && _db.JournalEntries.Any(j =>
                        j.Id == l.JournalEntryId && j.CompanyId == companyId && j.Status == JournalStatus.Posted))
                    .SumAsync(l => l.BaseDebit - l.BaseCredit, ct);
                if (Math.Abs(wipBalance) > 0.01m)
                    exceptions.Add($"Project WIP remains uncleared at {wipBalance:N2}.");
            }

            var orderedExceptions = exceptions.Distinct(StringComparer.Ordinal)
                .OrderBy(x => x, StringComparer.Ordinal).ToArray();
            return new ProjectCloseoutReadiness(project.Id, project.ProjectNo, proposedCloseoutDate.Date,
                orderedExceptions.Length == 0, openTaskCount, unapprovedTimesheetCount,
                unallocatedApprovedTimesheetCount, openWorkOrderCount, openPurchaseOrderCount,
                apInvoices.Count, outstandingApAmount, outstandingCommitmentAmount,
                wipBalance, orderedExceptions);
        }

        /// <summary>
        /// Closes a project only after a transaction-locked readiness check. Source workflows share the
        /// project closeout lock so no new tasks, timesheets, POs, work orders or AP invoices can race closure.
        /// </summary>
        public Task<Project> CloseProjectAsync(Guid companyId, Guid projectId, DateTime closeoutDate,
            string reason, Guid actorId, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 500 || actorId == Guid.Empty)
                throw new InvalidOperationException("An authenticated actor and closeout reason of 500 characters or fewer are required.");
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"project:closeout:{companyId:N}:{projectId:N}", token);
                var readiness = await GetCloseoutReadinessAsync(companyId, projectId, closeoutDate, token);
                if (!readiness.ReadyToClose)
                    throw new InvalidOperationException("Project closeout is blocked: " + string.Join(" ", readiness.Exceptions));
                var project = await _db.Projects.FirstAsync(p =>
                    p.Id == projectId && p.CompanyId == companyId, token);
                var before = new { project.Status, project.EndDate };
                project.Status = ProjectStatus.Completed;
                project.EndDate = closeoutDate.Date;
                new AuditService(_db).Record(companyId, actorId, "Project.Closed", "Projects",
                    nameof(Project), project.Id, before,
                    new { project.Status, project.EndDate, reason = reason.Trim(), readiness });
                await _db.SaveChangesAsync(token);
                return project;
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
