using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.API.Controllers
{
    public record SubmitTimesheetRequest(Guid EmployeeId, Guid ProjectId, Guid? TaskId, DateTime Date, decimal Hours, string? Description, decimal? BillRate = null);
    public record AllocateTimesheetLabourRequest(Guid PayrollRunId, decimal CostAmount);
    public record CreateProjectResourcePlanRequest(string ResourceType, string ResourceName, Guid? EmployeeId,
        Guid? InventoryItemId, Guid? VendorId, Guid? WarehouseId, string UnitOfMeasure,
        decimal PlannedQuantity, decimal PlannedUnitCost, DateTime StartDate, DateTime? EndDate, string? Notes);
    public record CompleteProjectResourcePlanRequest(decimal ActualQuantity, decimal ActualCost);
    public record CreateProjectMilestoneRequest(string Name, string? Description, DateTime DueDate,
        decimal Amount, string Currency, decimal ExchangeRate, Guid RevenueAccountId, Guid ArControlAccountId,
        Guid VatControlAccountId, Guid VatOutputAccountId, Guid? TaxCodeId);
    public record PrepareProjectCostJournalRequest(string SourceType, Guid SourceId, DateTime CostDate,
        decimal Amount, Guid DebitAccountId, Guid CreditAccountId);
    public record PrepareProjectCloseoutRequest(string? Notes);
    public record ReverseProjectCostJournalRequest(DateTime ReversalDate, string Reason);
    public record LinkProjectMilestoneCreditNoteRequest(Guid CreditNoteId);

    [Route("api/v1/projects")]
    public class ProjectsController : ApiControllerBase
    {
        private readonly ApexErpDbContext _db;
        private readonly ProjectService _projects;
        private readonly AuditService _audit;

        public ProjectsController(ApexErpDbContext db, ProjectService projects, AuditService audit)
        {
            _db = db;
            _projects = projects;
            _audit = audit;
        }

        [HttpGet]
        public async Task<IActionResult> GetProjects() => Ok(await _db.Projects.Where(p => p.CompanyId == CompanyId).ToListAsync());

        [HttpPost]
        public async Task<IActionResult> CreateProject([FromBody] Project p, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(p.ProjectNo) || string.IsNullOrWhiteSpace(p.Name) ||
                p.StartDate == default || p.Budget < 0m)
                return BadRequest(new { error = "Project number, name, start date and a non-negative budget are required." });

            return await _db.InTransactionAsync<IActionResult>(async token =>
            {
                // Project budgets use the company's functional-currency measurement basis.
                // Acquire the shared lock before reading manager, grant or cost-centre records.
                await _db.AcquireCompanyAccountingConfigurationLockAsync(CompanyId, token);
                if (!await _db.Users.AnyAsync(u => u.Id == p.ManagerId && u.CompanyId == CompanyId && u.IsActive, token))
                    return BadRequest(new { error = "The project manager must be an active user in this company." });
                if (await _db.Projects.AnyAsync(x => x.CompanyId == CompanyId && x.ProjectNo == p.ProjectNo.Trim(), token))
                    return Conflict(new { error = "The project number already exists in this company." });
                if (p.EndDate.HasValue && p.EndDate.Value.Date < p.StartDate.Date)
                    return BadRequest(new { error = "The project end date cannot precede its start date." });
                if (p.CostCentreId.HasValue && !await _db.CostCentres.AnyAsync(x =>
                    x.Id == p.CostCentreId.Value && x.CompanyId == CompanyId, token))
                    return BadRequest(new { error = "The project cost centre must belong to this company." });
                if (p.GrantId.HasValue && !await _db.Grants.AnyAsync(x =>
                    x.Id == p.GrantId.Value && x.CompanyId == CompanyId && x.Status == GrantStatus.Active, token))
                    return BadRequest(new { error = "The project grant must be active and belong to this company." });

                p.CompanyId = CompanyId;
                p.ProjectNo = p.ProjectNo.Trim();
                p.Name = p.Name.Trim();
                p.Status = ProjectStatus.Planning;
                _db.Projects.Add(p);
                _audit.Record(CompanyId, UserId, "Project.Created", "Projects", nameof(Project), p.Id,
                    before: null, after: new { p.ProjectNo, p.Name, p.ManagerId, p.StartDate, p.EndDate, p.Budget });
                await _db.SaveChangesAsync(token);
                return Ok(p);
            }, ct);
        }

        [HttpGet("{id}/tasks")]
        public async Task<IActionResult> GetTasks(Guid id) => Ok(await _db.ProjectTasks.Where(t => t.CompanyId == CompanyId && t.ProjectId == id).ToListAsync());

        [HttpPost("{id}/tasks")]
        public async Task<IActionResult> CreateTask(Guid id, [FromBody] ProjectTask task, CancellationToken ct)
        {
            try
            {
                var created = await _projects.CreateTaskAsync(CompanyId, id, task.Name,
                    task.AssignedTo, task.DueDate, task.BudgetedHours, task.PredecessorTaskId, ct);
                _audit.Record(CompanyId, UserId, "Project.TaskCreated", "Projects", nameof(ProjectTask), created.Id,
                    before: null, after: new { created.ProjectId, created.Name, created.AssignedTo,
                        created.DueDate, created.BudgetedHours, created.PredecessorTaskId });
                await _db.SaveChangesAsync(ct);
                return Ok(created);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPut("{id}/tasks/{taskId}/completion")]
        public async Task<IActionResult> SetTaskCompletion(Guid id, Guid taskId,
            [FromBody] bool isComplete, CancellationToken ct)
        {
            try
            {
                var task = await _projects.SetTaskCompletionAsync(CompanyId, id, taskId, isComplete, ct);
                _audit.Record(CompanyId, UserId, "Project.TaskCompletionChanged", "Projects", nameof(ProjectTask), task.Id,
                    before: new { IsComplete = !isComplete }, after: new { task.IsComplete });
                await _db.SaveChangesAsync(ct);
                return Ok(task);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpGet("{id}/budget-vs-actual")]
        public async Task<IActionResult> GetBudgetVsActual(Guid id)
        {
            try
            {
                var (budget, actual, variance) = await _projects.GetBudgetVsActualAsync(CompanyId, id);
                return Ok(new { budget, actual, variancePct = variance });
            }
            catch (InvalidOperationException ex) { return NotFound(new { error = ex.Message }); }
        }

        [HttpPost("timesheets")]
        public async Task<IActionResult> SubmitTimesheet(SubmitTimesheetRequest req)
        {
            try
            {
                var ts = await _projects.SubmitTimesheetAsync(CompanyId, req.EmployeeId, req.ProjectId, req.TaskId, req.Date, req.Hours, req.Description, req.BillRate);
                _audit.Record(CompanyId, UserId, "Project.TimesheetSubmitted", "Projects", nameof(Timesheet), ts.Id,
                    before: null, after: new { ts.EmployeeId, ts.ProjectId, ts.TaskId, ts.Date, ts.Hours, ts.BillRate });
                await _db.SaveChangesAsync();
                return Ok(ts);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpGet("timesheets")]
        public async Task<IActionResult> GetTimesheets([FromQuery] Guid? projectId, [FromQuery] Guid? employeeId)
        {
            var q = _db.Timesheets.Where(t => t.CompanyId == CompanyId);
            if (projectId.HasValue) q = q.Where(t => t.ProjectId == projectId);
            if (employeeId.HasValue) q = q.Where(t => t.EmployeeId == employeeId);
            return Ok(await q.OrderByDescending(t => t.Date).ToListAsync());
        }

        [HttpPost("timesheets/{id}/approve")]
        public async Task<IActionResult> ApproveTimesheet(Guid id)
        {
            try
            {
                var ts = await _projects.ApproveTimesheetAsync(CompanyId, id, UserId);
                _audit.Record(CompanyId, UserId, "Project.TimesheetApproved", "Projects", nameof(Timesheet), ts.Id,
                    before: new { IsApproved = false }, after: new { ts.IsApproved, ts.ApprovedBy });
                await _db.SaveChangesAsync();
                return Ok(ts);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("timesheets/{id}/allocate-labour")]
        public async Task<IActionResult> AllocateTimesheetLabour(Guid id,
            [FromBody] AllocateTimesheetLabourRequest request, CancellationToken ct)
        {
            try
            {
                var journal = await _projects.AllocateApprovedTimesheetLabourAsync(
                    CompanyId, id, request.PayrollRunId, request.CostAmount, UserId, ct);
                return Ok(new
                {
                    journal.Id,
                    journal.EntryNo,
                    journal.EntryDate,
                    journal.Source,
                    journal.Reference,
                    journal.Status,
                    journal.Lines
                });
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpGet("{projectId:guid}/resource-plans")]
        public async Task<IActionResult> GetResourcePlans(Guid projectId, CancellationToken ct) =>
            Ok(await _db.ProjectResourcePlans.Where(x => x.CompanyId == CompanyId && x.ProjectId == projectId)
                .OrderBy(x => x.StartDate).ToListAsync(ct));

        [HttpPost("{projectId:guid}/resource-plans")]
        public async Task<IActionResult> CreateResourcePlan(Guid projectId, CreateProjectResourcePlanRequest request,
            CancellationToken ct)
        {
            try
            {
                var plan = await _projects.CreateResourcePlanAsync(CompanyId, projectId,
                    request.ResourceType, request.ResourceName, request.EmployeeId, request.InventoryItemId,
                    request.VendorId, request.WarehouseId, request.UnitOfMeasure, request.PlannedQuantity,
                    request.PlannedUnitCost, request.StartDate, request.EndDate, UserId, request.Notes, ct);
                _audit.Record(CompanyId, UserId, "Project.ResourcePlanPrepared", "Projects",
                    nameof(ProjectResourcePlan), plan.Id, before: null,
                    after: new { plan.ProjectId, plan.ResourceType, plan.ResourceName,
                        plan.PlannedQuantity, plan.PlannedUnitCost, plan.Status });
                await _db.SaveChangesAsync(ct);
                return CreatedAtAction(nameof(GetResourcePlans), new { projectId }, plan);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("resource-plans/{planId:guid}/approve")]
        public async Task<IActionResult> ApproveResourcePlan(Guid planId, CancellationToken ct)
        {
            try
            {
                var plan = await _projects.ApproveResourcePlanAsync(CompanyId, planId, UserId, ct);
                _audit.Record(CompanyId, UserId, "Project.ResourcePlanApproved", "Projects",
                    nameof(ProjectResourcePlan), plan.Id, before: new { Status = "Draft" },
                    after: new { plan.Status, plan.ApprovedBy, plan.ApprovedAt });
                await _db.SaveChangesAsync(ct);
                return Ok(plan);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("resource-plans/{planId:guid}/complete")]
        public async Task<IActionResult> CompleteResourcePlan(Guid planId,
            CompleteProjectResourcePlanRequest request, CancellationToken ct)
        {
            try
            {
                var plan = await _projects.CompleteResourcePlanAsync(CompanyId, planId,
                    request.ActualQuantity, request.ActualCost, UserId, ct);
                _audit.Record(CompanyId, UserId, "Project.ResourcePlanCompleted", "Projects",
                    nameof(ProjectResourcePlan), plan.Id, before: new { Status = "Approved" },
                    after: new { plan.Status, plan.ActualQuantity, plan.ActualCost });
                await _db.SaveChangesAsync(ct);
                return Ok(plan);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpGet("{projectId:guid}/milestones")]
        public async Task<IActionResult> GetMilestones(Guid projectId, CancellationToken ct) =>
            Ok(await _db.ProjectMilestones.Where(x => x.CompanyId == CompanyId && x.ProjectId == projectId)
                .OrderBy(x => x.DueDate).ThenBy(x => x.MilestoneNumber).ToListAsync(ct));

        [HttpPost("{projectId:guid}/milestones")]
        public async Task<IActionResult> CreateMilestone(Guid projectId, CreateProjectMilestoneRequest request,
            CancellationToken ct)
        {
            try
            {
                var milestone = await _projects.CreateMilestoneAsync(CompanyId, projectId,
                    request.Name, request.Description, request.DueDate, request.Amount, request.Currency,
                    request.ExchangeRate, request.RevenueAccountId, request.ArControlAccountId,
                    request.VatControlAccountId, request.VatOutputAccountId, request.TaxCodeId, UserId, ct);
                _audit.Record(CompanyId, UserId, "Project.MilestonePrepared", "Projects",
                    nameof(ProjectMilestone), milestone.Id, before: null,
                    after: new { milestone.ProjectId, milestone.MilestoneNumber, milestone.Amount, milestone.Status });
                await _db.SaveChangesAsync(ct);
                return CreatedAtAction(nameof(GetMilestones), new { projectId }, milestone);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("milestones/{milestoneId:guid}/approve")]
        public async Task<IActionResult> ApproveMilestone(Guid milestoneId, CancellationToken ct)
        {
            try
            {
                var milestone = await _projects.ApproveMilestoneAsync(CompanyId, milestoneId, UserId, ct);
                _audit.Record(CompanyId, UserId, "Project.MilestoneApproved", "Projects",
                    nameof(ProjectMilestone), milestone.Id, before: new { Status = "Draft" },
                    after: new { milestone.Status, milestone.ApprovedBy, milestone.ApprovedAt });
                await _db.SaveChangesAsync(ct);
                return Ok(milestone);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpGet("{projectId:guid}/milestone-billings")]
        public async Task<IActionResult> GetProjectMilestoneBillings(Guid projectId, CancellationToken ct)
        {
            var milestoneIds = _db.ProjectMilestones.Where(x =>
                x.CompanyId == CompanyId && x.ProjectId == projectId).Select(x => x.Id);
            var billings = await _db.ProjectMilestoneBillings.Where(x =>
                x.CompanyId == CompanyId && milestoneIds.Contains(x.ProjectMilestoneId))
                .OrderBy(x => x.BilledAt).ThenBy(x => x.Id).ToListAsync(ct);
            return Ok(billings);
        }

        [HttpGet("milestones/{milestoneId:guid}/billings")]
        public async Task<IActionResult> GetMilestoneBillings(Guid milestoneId, CancellationToken ct)
        {
            if (!await _db.ProjectMilestones.AnyAsync(x =>
                x.Id == milestoneId && x.CompanyId == CompanyId, ct)) return NotFound();
            return Ok(await _db.ProjectMilestoneBillings.Where(x =>
                x.CompanyId == CompanyId && x.ProjectMilestoneId == milestoneId)
                .OrderBy(x => x.BilledAt).ThenBy(x => x.Id).ToListAsync(ct));
        }

        [HttpGet("{projectId:guid}/milestone-credits")]
        public async Task<IActionResult> GetProjectMilestoneCredits(Guid projectId, CancellationToken ct)
        {
            var milestoneIds = _db.ProjectMilestones.Where(x =>
                x.CompanyId == CompanyId && x.ProjectId == projectId).Select(x => x.Id);
            var credits = await _db.ProjectMilestoneCredits.Where(x =>
                x.CompanyId == CompanyId && milestoneIds.Contains(x.ProjectMilestoneId))
                .OrderBy(x => x.LinkedAt).ThenBy(x => x.Id).ToListAsync(ct);
            return Ok(credits);
        }

        [HttpPost("milestones/{milestoneId:guid}/credit-notes")]
        public async Task<IActionResult> LinkMilestoneCreditNote(Guid milestoneId,
            LinkProjectMilestoneCreditNoteRequest request, CancellationToken ct)
        {
            try
            {
                var credit = await _projects.LinkMilestoneCreditNoteAsync(
                    CompanyId, milestoneId, request.CreditNoteId, UserId, ct);
                _audit.Record(CompanyId, UserId, "Project.MilestoneCreditNoteLinked", "Projects",
                    nameof(ProjectMilestoneCredit), credit.Id, before: null,
                    after: new { credit.ProjectMilestoneId, credit.CreditNoteId, credit.InvoiceId, credit.Amount });
                await _db.SaveChangesAsync(ct);
                return Ok(credit);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("milestones/{milestoneId:guid}/bill")]
        public async Task<IActionResult> BillMilestone(Guid milestoneId,
            [FromQuery] decimal? amount, CancellationToken ct)
        {
            try
            {
                var milestone = await _projects.BillMilestoneAsync(
                    CompanyId, milestoneId, UserId, ct, amount);
                _audit.Record(CompanyId, UserId, "Project.MilestoneBilled", "Projects",
                    nameof(ProjectMilestone), milestone.Id,
                    before: new { milestone.BilledAmount, Status = "Approved/PartiallyBilled" },
                    after: new { milestone.Status, milestone.InvoiceId, milestone.BilledAmount,
                        milestone.Amount, milestone.BilledBy, milestone.BilledAt });
                await _db.SaveChangesAsync(ct);
                return Ok(milestone);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpGet("{projectId:guid}/cost-journals")]
        public async Task<IActionResult> GetProjectCostJournals(Guid projectId, CancellationToken ct) =>
            Ok(await _db.ProjectCostJournals.Where(x => x.CompanyId == CompanyId && x.ProjectId == projectId)
                .OrderByDescending(x => x.CostDate).ToListAsync(ct));

        [HttpPost("{projectId:guid}/cost-journals")]
        public async Task<IActionResult> PrepareProjectCostJournal(Guid projectId,
            PrepareProjectCostJournalRequest request, CancellationToken ct)
        {
            try
            {
                var record = await _projects.PrepareProjectCostJournalAsync(CompanyId, projectId,
                    request.SourceType, request.SourceId, request.CostDate, request.Amount,
                    request.DebitAccountId, request.CreditAccountId, UserId, ct);
                _audit.Record(CompanyId, UserId, "Project.CostJournalPrepared", "Projects",
                    nameof(ProjectCostJournal), record.Id, before: null,
                    after: new { record.ProjectId, record.SourceType, record.SourceId, record.Amount, record.Status });
                await _db.SaveChangesAsync(ct);
                return CreatedAtAction(nameof(GetProjectCostJournals), new { projectId }, record);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("cost-journals/{costJournalId:guid}/post")]
        public async Task<IActionResult> PostProjectCostJournal(Guid costJournalId, CancellationToken ct)
        {
            try
            {
                var record = await _projects.PostProjectCostJournalAsync(CompanyId, costJournalId, UserId, ct);
                _audit.Record(CompanyId, UserId, "Project.CostJournalPosted", "Projects",
                    nameof(ProjectCostJournal), record.Id, before: new { Status = "Draft" },
                    after: new { record.Status, record.JournalEntryId, record.PostedBy, record.PostedAt });
                await _db.SaveChangesAsync(ct);
                return Ok(record);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("cost-journals/{costJournalId:guid}/reverse")]
        public async Task<IActionResult> ReverseProjectCostJournal(Guid costJournalId,
            ReverseProjectCostJournalRequest request, CancellationToken ct)
        {
            try
            {
                var record = await _projects.ReverseProjectCostJournalAsync(CompanyId, costJournalId,
                    request.ReversalDate, request.Reason, UserId, ct);
                _audit.Record(CompanyId, UserId, "Project.CostJournalReversed", "Projects",
                    nameof(ProjectCostJournal), record.Id,
                    before: new { Status = "Posted", record.JournalEntryId },
                    after: new { record.Status, record.ReversalJournalEntryId });
                await _db.SaveChangesAsync(ct);
                return Ok(record);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpGet("{projectId:guid}/closeouts")]
        public async Task<IActionResult> GetProjectCloseouts(Guid projectId, CancellationToken ct) =>
            Ok(await _db.ProjectCloseouts.Where(x => x.CompanyId == CompanyId && x.ProjectId == projectId)
                .OrderByDescending(x => x.PreparedAt).ToListAsync(ct));

        [HttpPost("{projectId:guid}/closeouts")]
        public async Task<IActionResult> PrepareProjectCloseout(Guid projectId,
            PrepareProjectCloseoutRequest request, CancellationToken ct)
        {
            try
            {
                var closeout = await _projects.PrepareProjectCloseoutAsync(CompanyId, projectId,
                    UserId, request.Notes, ct);
                _audit.Record(CompanyId, UserId, "Project.CloseoutPrepared", "Projects",
                    nameof(ProjectCloseout), closeout.Id, before: null,
                    after: new { closeout.Status, closeout.OpenTaskCount, closeout.UnapprovedTimesheetCount,
                        closeout.OpenResourcePlanCount, closeout.UnbilledMilestoneCount,
                        closeout.UnreconciledCostCount, closeout.EvidenceJson });
                await _db.SaveChangesAsync(ct);
                return CreatedAtAction(nameof(GetProjectCloseouts), new { projectId }, closeout);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("closeouts/{closeoutId:guid}/approve")]
        public async Task<IActionResult> ApproveProjectCloseout(Guid closeoutId, CancellationToken ct)
        {
            try
            {
                var closeout = await _projects.ApproveProjectCloseoutAsync(CompanyId, closeoutId, UserId, ct);
                _audit.Record(CompanyId, UserId, "Project.CloseoutApproved", "Projects",
                    nameof(ProjectCloseout), closeout.Id, before: null,
                    after: new { closeout.Status, closeout.ApprovedBy, closeout.ApprovedAt,
                        closeout.OpenTaskCount, closeout.UnapprovedTimesheetCount,
                        closeout.OpenResourcePlanCount, closeout.UnbilledMilestoneCount,
                        closeout.UnreconciledCostCount });
                await _db.SaveChangesAsync(ct);
                return closeout.Status == "Approved" ? Ok(closeout) : Conflict(closeout);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("closeouts/{closeoutId:guid}/close")]
        public async Task<IActionResult> CloseProject(Guid closeoutId, CancellationToken ct)
        {
            try
            {
                var closeout = await _projects.CloseProjectAsync(CompanyId, closeoutId, UserId, ct);
                _audit.Record(CompanyId, UserId, "Project.Closed", "Projects",
                    nameof(ProjectCloseout), closeout.Id, before: new { Status = "Approved" },
                    after: new { closeout.Status, closeout.ClosedAt, closeout.ProjectId });
                await _db.SaveChangesAsync(ct);
                return Ok(closeout);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

    }
}
