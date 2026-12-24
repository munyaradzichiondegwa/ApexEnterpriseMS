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
    public record CloseProjectRequest(DateTime CloseoutDate, string Reason);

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
            if (!await _db.Users.AnyAsync(u => u.Id == p.ManagerId && u.CompanyId == CompanyId && u.IsActive, ct))
                return BadRequest(new { error = "The project manager must be an active user in this company." });
            if (await _db.Projects.AnyAsync(x => x.CompanyId == CompanyId && x.ProjectNo == p.ProjectNo.Trim(), ct))
                return Conflict(new { error = "The project number already exists in this company." });
            if (p.EndDate.HasValue && p.EndDate.Value.Date < p.StartDate.Date)
                return BadRequest(new { error = "The project end date cannot precede its start date." });

            p.CompanyId = CompanyId;
            p.ProjectNo = p.ProjectNo.Trim();
            p.Name = p.Name.Trim();
            p.Status = ProjectStatus.Planning;
            _db.Projects.Add(p);
            await _db.SaveChangesAsync(ct);
            _audit.Record(CompanyId, UserId, "Project.Created", "Projects", nameof(Project), p.Id,
                before: null, after: new { p.ProjectNo, p.Name, p.ManagerId, p.StartDate, p.EndDate, p.Budget });
            await _db.SaveChangesAsync(ct);
            return Ok(p);
        }

        [HttpGet("{id}/tasks")]
        public async Task<IActionResult> GetTasks(Guid id) => Ok(await _db.ProjectTasks.Where(t => t.CompanyId == CompanyId && t.ProjectId == id).ToListAsync());

        [HttpPost("{id}/tasks")]
        public Task<IActionResult> CreateTask(Guid id, [FromBody] ProjectTask task, CancellationToken ct)
        {
            return _db.InTransactionAsync<IActionResult>(async token =>
            {
                await _db.AcquireTransactionLockAsync($"project:closeout:{CompanyId:N}:{id:N}", token);
                var project = await _db.Projects.FirstOrDefaultAsync(p => p.Id == id && p.CompanyId == CompanyId, token);
                if (project == null) return NotFound();
                if (project.Status is not (ProjectStatus.Planning or ProjectStatus.Active))
                    return Conflict(new { error = "Tasks cannot be added to a completed or on-hold project." });
                if (string.IsNullOrWhiteSpace(task.Name) || task.BudgetedHours < 0m)
                    return BadRequest(new { error = "A task name and non-negative budgeted hours are required." });
                if (task.AssignedTo.HasValue && !await _db.Users.AnyAsync(
                    u => u.Id == task.AssignedTo.Value && u.CompanyId == CompanyId && u.IsActive, token))
                    return BadRequest(new { error = "The task assignee must be an active user in this company." });
                if (task.DueDate.HasValue && task.DueDate.Value.Date < project.StartDate.Date)
                    return BadRequest(new { error = "The task due date cannot precede the project start date." });

                task.CompanyId = CompanyId;
                task.ProjectId = id;
                task.Name = task.Name.Trim();
                task.IsComplete = false;
                _db.ProjectTasks.Add(task);
                await _db.SaveChangesAsync(token);
                _audit.Record(CompanyId, UserId, "Project.TaskCreated", "Projects", nameof(ProjectTask), task.Id,
                    before: null, after: new { task.ProjectId, task.Name, task.AssignedTo, task.DueDate, task.BudgetedHours });
                await _db.SaveChangesAsync(token);
                return Ok(task);
            }, ct);
        }

        [HttpPut("{id}/tasks/{taskId}/completion")]
        public Task<IActionResult> SetTaskCompletion(Guid id, Guid taskId, [FromBody] bool isComplete, CancellationToken ct)
        {
            return _db.InTransactionAsync<IActionResult>(async token =>
            {
                await _db.AcquireTransactionLockAsync($"project:closeout:{CompanyId:N}:{id:N}", token);
                var project = await _db.Projects.FirstOrDefaultAsync(p => p.Id == id && p.CompanyId == CompanyId, token);
                if (project == null) return NotFound();
                if (project.Status is not (ProjectStatus.Planning or ProjectStatus.Active))
                    return Conflict(new { error = "Tasks cannot be changed after project closeout." });
                var task = await _db.ProjectTasks.FirstOrDefaultAsync(
                    t => t.Id == taskId && t.ProjectId == id && t.CompanyId == CompanyId, token);
                if (task == null) return NotFound();
                var before = new { task.IsComplete };
                task.IsComplete = isComplete;
                _audit.Record(CompanyId, UserId, "Project.TaskCompletionChanged", "Projects", nameof(ProjectTask), task.Id,
                    before, new { task.IsComplete });
                await _db.SaveChangesAsync(token);
                return Ok(task);
            }, ct);
        }

        [HttpGet("{id}/closeout-readiness")]
        public async Task<IActionResult> GetCloseoutReadiness(Guid id, [FromQuery] DateTime closeoutDate, CancellationToken ct)
        {
            try
            {
                var date = closeoutDate == default ? DateTime.UtcNow.Date : closeoutDate.Date;
                return Ok(await _projects.GetCloseoutReadinessAsync(CompanyId, id, date, ct));
            }
            catch (InvalidOperationException ex) { return NotFound(new { error = ex.Message }); }
        }

        [HttpPost("{id}/closeout")]
        public async Task<IActionResult> CloseProject(Guid id, [FromBody] CloseProjectRequest req, CancellationToken ct)
        {
            try
            {
                var project = await _projects.CloseProjectAsync(CompanyId, id, req.CloseoutDate,
                    req.Reason, UserId, ct);
                return Ok(project);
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
    }
}
