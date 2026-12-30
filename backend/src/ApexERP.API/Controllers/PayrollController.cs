using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ApexERP.Application.Security;
using ApexERP.API.Authorization;
using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.API.Controllers
{
    public record RunPayrollRequest(int Month, int Year, Dictionary<Guid, decimal>? Allowances, string? Currency = null);
    public record ApprovePayrollRequest(Guid SalariesExpenseAccountId, Guid NssaEmployerExpenseAccountId,
        Guid PayeControlAccountId, Guid NssaControlAccountId, Guid AidsLevyControlAccountId, Guid NetPayControlAccountId);
    public record CreateLeaveRequest(Guid EmployeeId, DateTime StartDate, DateTime EndDate, string LeaveType = "Annual", string? Reason = null);
    public record DecideLeaveRequest(bool Approve, string? Reason = null);
    public record UpdatePayrollDepartmentRequest(string Name, Guid? ManagerId, Guid? CostCentreId, Guid? BranchId, Guid? FundCentreId, Guid? GrantId, bool IsActive, Guid? ProjectId = null);
    public record UpdateEmployeeRequest(string EmployeeNo, string FirstName, string LastName, string? IdNo, string? NssaNo, string? Tin,
        Guid? DepartmentId, string? Position, DateTime StartDate, decimal BasicSalary, string Currency, string? BankAccountNo, int LeaveDaysBalance);
    public record SetEmployeeActiveRequest(bool IsActive);
    public record EmployeeLifecycleRequest(string EventType, DateTime EffectiveDate, string Reason, Guid? DepartmentId = null, string? Position = null, decimal? BasicSalary = null, string? Currency = null);
    public record CancelLeaveRequest(string Reason);
    public record PreparePayrollStatutoryReturnRequest(int Year, int Month, string? Currency = null);
    public record SubmitPayrollStatutoryReturnRequest(DateTime SubmittedAt, string SubmissionReference, string EvidenceReference, string Agency = "ZIMRA");
    public record AcknowledgePayrollStatutoryReturnRequest(DateTime AcknowledgedAt, bool Accepted, string AcknowledgementReference, string EvidenceReference, string Agency = "ZIMRA");
    public record ConfirmPayrollStatutoryPaymentRequest(DateTime PaidAt, decimal Amount, string PaymentReference, string EvidenceReference, Guid BankTransactionId, string Agency = "ZIMRA");
    public record PayrollStatutoryReturnSnapshot(Guid FilingId, Guid CompanyId, string TaxpayerTin, int Year, int Month,
        string Currency, int EmployeeCount, decimal GrossPayroll, decimal Paye, decimal NssaEmployee, decimal NssaEmployer,
        decimal AidsLevy, decimal TotalLiability, decimal YtdGrossPayroll, decimal YtdPaye, decimal YtdNssaEmployee,
        decimal YtdNssaEmployer, decimal YtdAidsLevy, decimal YtdTotalLiability, List<Guid> PayrollRunIds, DateTime PreparedAtUtc, string SnapshotHash);
    public record PayrollStatutoryPaymentEvidence(DateTime PaidAt, decimal Amount, string PaymentReference, string EvidenceReference, string Agency, Guid BankTransactionId, Guid JournalEntryId, Guid StatementLineId);
    public record PayrollStatutorySubmissionEvidence(DateTime SubmittedAt, string SubmissionReference, string EvidenceReference, string Agency);
    public record PayrollStatutoryAcknowledgementEvidence(DateTime AcknowledgedAt, bool Accepted, string AcknowledgementReference, string EvidenceReference, string Agency);
    public record PayrollRunReviewEvidence(Guid RunId, string Fingerprint, int IssueCount, Guid ReviewerId, DateTime ReviewedAtUtc, string Comment);
    public record ConfirmPayrollRunReviewRequest(string? Comment = null);
    public record PayrollRunExceptionEvidence(Guid RunId, string Fingerprint, int IssueCount, List<string> Issues, Guid ObservedBy, DateTime ObservedAtUtc);
    public record RecalculatePayrollRunRequest(Dictionary<Guid, decimal>? Allowances = null);

    [Route("api/v1/payroll")]
    public class PayrollController : ApiControllerBase
    {
        private readonly ApexErpDbContext _db;
        private readonly PayrollService _payroll;
        private readonly AuditService _audit;
        private readonly EvidenceService _evidence;

        public PayrollController(ApexErpDbContext db, PayrollService payroll, AuditService audit, EvidenceService evidence)
        {
            _db = db;
            _payroll = payroll;
            _audit = audit;
            _evidence = evidence;
        }

        [HttpGet("departments")]
        public async Task<IActionResult> GetDepartments() => Ok(await _db.Departments.Where(d => d.CompanyId == CompanyId).ToListAsync());

        [HttpPost("departments")]
        public async Task<IActionResult> CreateDepartment([FromBody] Department d, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(d.Name) || d.Name.Trim().Length > 120)
                return BadRequest(new { error = "Department name is required and cannot exceed 120 characters." });
            var name = d.Name.Trim();
            if (d.CostCentreId.HasValue && !await _db.CostCentres.AnyAsync(x => x.Id == d.CostCentreId && x.CompanyId == CompanyId, ct))
                return BadRequest(new { error = "The cost centre must belong to this company." });
            if (d.ManagerId.HasValue && !await _db.Employees.AnyAsync(x => x.Id == d.ManagerId && x.CompanyId == CompanyId && x.IsActive, ct))
                return BadRequest(new { error = "The department manager must be an active employee in this company." });
            if (d.BranchId.HasValue && !await _db.OrganisationalBranches.AnyAsync(x => x.Id == d.BranchId && x.CompanyId == CompanyId, ct))
                return BadRequest(new { error = "The branch must belong to this company." });
            if (d.FundCentreId.HasValue && !await _db.FundCentres.AnyAsync(x => x.Id == d.FundCentreId && x.CompanyId == CompanyId, ct))
                return BadRequest(new { error = "The fund centre must belong to this company." });
            if (d.GrantId.HasValue && !await _db.Grants.AnyAsync(x => x.Id == d.GrantId && x.CompanyId == CompanyId, ct))
                return BadRequest(new { error = "The grant must belong to this company." });
            if (d.ProjectId.HasValue)
            {
                var project = await _db.Projects.FirstOrDefaultAsync(x =>
                    x.Id == d.ProjectId.Value && x.CompanyId == CompanyId &&
                    (x.Status == ProjectStatus.Planning || x.Status == ProjectStatus.Active), ct);
                if (project == null) return BadRequest(new { error = "The department project must be in planning/active status and belong to this company." });
                if (project.CostCentreId.HasValue && project.CostCentreId != d.CostCentreId)
                    return BadRequest(new { error = "The department cost centre must match its dedicated project's cost centre." });
                if (project.GrantId.HasValue && project.GrantId != d.GrantId)
                    return BadRequest(new { error = "The department grant must match its dedicated project's grant." });
            }
            try
            {
                await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireTransactionLockAsync($"department-name:{CompanyId:N}:{name.ToUpperInvariant()}", token);
                    if (await _db.Departments.AnyAsync(x => x.CompanyId == CompanyId && x.Name == name, token))
                        throw new InvalidOperationException("A department with this name already exists.");
                    d.Id = Guid.NewGuid(); d.CompanyId = CompanyId; d.Name = name;
                    _db.Departments.Add(d);
                    _audit.Record(CompanyId, UserId, "Payroll.Department.Created", "Payroll", "Department", d.Id, null,
                        new { d.Name, d.ManagerId, d.CostCentreId, d.BranchId, d.FundCentreId, d.GrantId, d.ProjectId, d.IsActive });
                    await _db.SaveChangesAsync(token);
                }, ct);
                return Ok(d);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPut("departments/{id:guid}")]
        public async Task<IActionResult> UpdateDepartment(Guid id, [FromBody] UpdatePayrollDepartmentRequest request, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Trim().Length > 120)
                return BadRequest(new { error = "Department name is required and cannot exceed 120 characters." });
            var name = request.Name.Trim();
            try
            {
                var department = await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireTransactionLockAsync($"department:{CompanyId:N}:{id:N}", token);
                    await _db.AcquireTransactionLockAsync($"department-name:{CompanyId:N}:{name.ToUpperInvariant()}", token);
                    var current = await _db.Departments.FirstOrDefaultAsync(x => x.Id == id && x.CompanyId == CompanyId, token)
                        ?? throw new KeyNotFoundException("Department not found.");
                    if (await _db.Departments.AnyAsync(x => x.CompanyId == CompanyId && x.Id != id && x.Name == name, token))
                        throw new InvalidOperationException("A department with this name already exists.");
                    if (request.CostCentreId.HasValue && !await _db.CostCentres.AnyAsync(x => x.Id == request.CostCentreId && x.CompanyId == CompanyId, token))
                        throw new InvalidOperationException("The cost centre must belong to this company.");
                    if (request.ManagerId.HasValue && !await _db.Employees.AnyAsync(x => x.Id == request.ManagerId && x.CompanyId == CompanyId && x.IsActive, token))
                        throw new InvalidOperationException("The department manager must be an active employee in this company.");
                    if (request.BranchId.HasValue && !await _db.OrganisationalBranches.AnyAsync(x => x.Id == request.BranchId && x.CompanyId == CompanyId, token))
                        throw new InvalidOperationException("The branch must belong to this company.");
                    if (request.FundCentreId.HasValue && !await _db.FundCentres.AnyAsync(x => x.Id == request.FundCentreId && x.CompanyId == CompanyId, token))
                        throw new InvalidOperationException("The fund centre must belong to this company.");
                    if (request.GrantId.HasValue && !await _db.Grants.AnyAsync(x => x.Id == request.GrantId && x.CompanyId == CompanyId, token))
                        throw new InvalidOperationException("The grant must belong to this company.");
                    if (request.ProjectId.HasValue)
                    {
                        var project = await _db.Projects.FirstOrDefaultAsync(x =>
                            x.Id == request.ProjectId.Value && x.CompanyId == CompanyId &&
                            (x.Status == ProjectStatus.Planning || x.Status == ProjectStatus.Active), token)
                            ?? throw new InvalidOperationException("The department project must be in planning/active status and belong to this company.");
                        if (project.CostCentreId.HasValue && project.CostCentreId != request.CostCentreId)
                            throw new InvalidOperationException("The department cost centre must match its dedicated project's cost centre.");
                        if (project.GrantId.HasValue && project.GrantId != request.GrantId)
                            throw new InvalidOperationException("The department grant must match its dedicated project's grant.");
                    }
                    if (!request.IsActive && request.ManagerId.HasValue)
                        throw new InvalidOperationException("Remove or reassign the department manager before deactivating this department.");
                    if (!request.IsActive && await _db.Employees.AnyAsync(x => x.CompanyId == CompanyId && x.DepartmentId == id && x.IsActive, token))
                        throw new InvalidOperationException("Reassign or deactivate active employees before deactivating this department.");
                    var before = new { current.Name, current.ManagerId, current.CostCentreId, current.BranchId, current.FundCentreId, current.GrantId, current.ProjectId, current.IsActive };
                    current.Name = name; current.ManagerId = request.ManagerId; current.CostCentreId = request.CostCentreId;
                    current.BranchId = request.BranchId; current.FundCentreId = request.FundCentreId;
                    current.GrantId = request.GrantId; current.ProjectId = request.ProjectId; current.IsActive = request.IsActive; current.UpdatedBy = UserId;
                    var after = new { current.Name, current.ManagerId, current.CostCentreId, current.BranchId, current.FundCentreId, current.GrantId, current.IsActive };
                    _audit.Record(CompanyId, UserId, "Payroll.Department.Updated", "Payroll", "Department", id, before, after);
                    await _db.SaveChangesAsync(token);
                    return current;
                }, ct);
                return Ok(department);
            }
            catch (KeyNotFoundException) { return NotFound(); }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpGet("employees")]
        public async Task<IActionResult> GetEmployees() => Ok(await _db.Employees.Where(e => e.CompanyId == CompanyId).ToListAsync());

        [HttpPost("employees")]
        public async Task<IActionResult> CreateEmployee([FromBody] Employee e, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(e.EmployeeNo) || string.IsNullOrWhiteSpace(e.FirstName) ||
                string.IsNullOrWhiteSpace(e.LastName) || e.StartDate == default || e.BasicSalary < 0m)
                return BadRequest(new { error = "Employee number, names, start date and a non-negative salary are required." });

            return await _db.InTransactionAsync<IActionResult>(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(CompanyId, token);
                var companyCurrency = await _db.Companies.Where(x => x.Id == CompanyId)
                    .Select(x => x.FunctionalCurrency).SingleOrDefaultAsync(token);
                var currency = JournalValidator.NormaliseCurrency(
                    string.IsNullOrWhiteSpace(e.Currency) ? companyCurrency : e.Currency);
                if (currency == null)
                    return BadRequest(new { error = "A valid employee or company functional currency is required." });
                var employeeNo = e.EmployeeNo.Trim();
                if (await _db.Employees.AnyAsync(x => x.CompanyId == CompanyId && x.EmployeeNo == employeeNo, token))
                    return Conflict(new { error = "The employee number already exists in this company." });
                if (e.DepartmentId.HasValue && !await _db.Departments.AnyAsync(x =>
                    x.Id == e.DepartmentId && x.CompanyId == CompanyId && x.IsActive, token))
                    return BadRequest(new { error = "The department must be active and belong to this company." });

                e.Id = Guid.NewGuid(); e.CompanyId = CompanyId; e.EmployeeNo = employeeNo; e.Currency = currency;
                e.FirstName = e.FirstName.Trim(); e.LastName = e.LastName.Trim(); e.Position = e.Position?.Trim();
                e.StartDate = DateTime.SpecifyKind(e.StartDate.Date, DateTimeKind.Utc);
                _db.Employees.Add(e);
                _audit.Record(CompanyId, UserId, "Payroll.EmployeeLifecycle.Hired", "Payroll", "Employee", e.Id, null,
                    new { EventType = "Hire", EffectiveDate = e.StartDate, Reason = "Initial employee record created",
                        e.EmployeeNo, e.DepartmentId, e.Position, e.BasicSalary, e.Currency, e.IsActive });
                await _db.SaveChangesAsync(token);
                return Ok(e);
            }, ct);
        }

        [HttpPut("employees/{id:guid}")]
        public async Task<IActionResult> UpdateEmployee(Guid id, [FromBody] UpdateEmployeeRequest request, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(request.EmployeeNo) || string.IsNullOrWhiteSpace(request.FirstName) ||
                string.IsNullOrWhiteSpace(request.LastName) || request.StartDate == default || request.BasicSalary < 0m ||
                request.LeaveDaysBalance < 0 || string.IsNullOrWhiteSpace(request.Currency))
                return BadRequest(new { error = "Employee number, names, start date, currency, non-negative salary and leave balance are required." });
            var employeeNo = request.EmployeeNo.Trim();
            var currency = request.Currency.Trim().ToUpperInvariant();
            if (employeeNo.Length > 40 || request.FirstName.Trim().Length > 100 || request.LastName.Trim().Length > 100 ||
                currency.Length != 3 || request.BasicSalary > 999999999999m)
                return BadRequest(new { error = "One or more employee fields exceed their permitted range." });
            try
            {
                var employee = await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireTransactionLockAsync($"employee-activity:{CompanyId:N}:{id:N}", token);
                    var current = await _db.Employees.FirstOrDefaultAsync(x => x.Id == id && x.CompanyId == CompanyId, token)
                        ?? throw new KeyNotFoundException("Employee not found.");
                    if (await _db.Employees.AnyAsync(x => x.CompanyId == CompanyId && x.Id != id && x.EmployeeNo == employeeNo, token))
                        throw new InvalidOperationException("The employee number already exists in this company.");
                    if (request.DepartmentId.HasValue && !await _db.Departments.AnyAsync(x => x.Id == request.DepartmentId && x.CompanyId == CompanyId && x.IsActive, token))
                        throw new InvalidOperationException("The department must be active and belong to this company.");
                    var before = new { current.EmployeeNo, current.FirstName, current.LastName, current.IdNo, current.NssaNo, current.Tin,
                        current.DepartmentId, current.Position, current.StartDate, current.BasicSalary, current.Currency, current.BankAccountNo, current.LeaveDaysBalance };
                    current.EmployeeNo = employeeNo; current.FirstName = request.FirstName.Trim(); current.LastName = request.LastName.Trim();
                    current.IdNo = request.IdNo?.Trim(); current.NssaNo = request.NssaNo?.Trim(); current.Tin = request.Tin?.Trim();
                    current.DepartmentId = request.DepartmentId; current.Position = request.Position?.Trim();
                    current.StartDate = DateTime.SpecifyKind(request.StartDate.Date, DateTimeKind.Utc); current.BasicSalary = request.BasicSalary;
                    current.Currency = currency; current.BankAccountNo = request.BankAccountNo?.Trim();
                    current.LeaveDaysBalance = request.LeaveDaysBalance; current.UpdatedBy = UserId;
                    var after = new { current.EmployeeNo, current.FirstName, current.LastName, current.IdNo, current.NssaNo, current.Tin,
                        current.DepartmentId, current.Position, current.StartDate, current.BasicSalary, current.Currency, current.BankAccountNo, current.LeaveDaysBalance };
                    _audit.Record(CompanyId, UserId, "Payroll.EmployeeProfile.Updated", "Payroll", "Employee", id, before, after);
                    await _db.SaveChangesAsync(token);
                    return current;
                }, ct);
                return Ok(employee);
            }
            catch (KeyNotFoundException) { return NotFound(); }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("employees/{id:guid}/status")]
        public async Task<IActionResult> SetEmployeeStatus(Guid id, [FromBody] SetEmployeeActiveRequest request, CancellationToken ct)
        {
            try
            {
                var employee = await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireTransactionLockAsync($"employee-activity:{CompanyId:N}:{id:N}", token);
                    var current = await _db.Employees.FirstOrDefaultAsync(x => x.Id == id && x.CompanyId == CompanyId, token)
                        ?? throw new KeyNotFoundException("Employee not found.");
                    if (current.IsActive == request.IsActive)
                        throw new InvalidOperationException("The employee already has the requested status.");
                    if (request.IsActive)
                        throw new InvalidOperationException("Use the effective-dated Rehire lifecycle event to reactivate an employee.");
                    if (!request.IsActive && await _db.LeaveRequests.AnyAsync(x => x.CompanyId == CompanyId && x.EmployeeId == id && x.Status == WorkflowStatus.Pending, token))
                        throw new InvalidOperationException("Pending leave requests must be decided or cancelled before the employee is deactivated.");
                    if (!request.IsActive && await _db.Departments.AnyAsync(x => x.CompanyId == CompanyId && x.ManagerId == id && x.IsActive, token))
                        throw new InvalidOperationException("Reassign active department manager responsibilities before deactivating this employee.");
                    if (request.IsActive && current.DepartmentId.HasValue &&
                        !await _db.Departments.AnyAsync(x => x.Id == current.DepartmentId && x.CompanyId == CompanyId && x.IsActive, token))
                        throw new InvalidOperationException("Reassign the employee to an active department before reactivation.");
                    var before = new { current.IsActive, current.DepartmentId };
                    current.IsActive = request.IsActive; current.UpdatedBy = UserId;
                    _audit.Record(CompanyId, UserId, "Payroll.EmployeeLifecycle.StatusChanged", "Payroll", "Employee", id,
                        before, new { current.IsActive, current.DepartmentId, EffectiveDate = DateTime.UtcNow.Date, Reason = "Employee register status action" });
                    await _db.SaveChangesAsync(token);
                    return current;
                }, ct);
                return Ok(new { employee.Id, employee.EmployeeNo, employee.IsActive, employee.UpdatedAt });
            }
            catch (KeyNotFoundException) { return NotFound(); }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpGet("employees/{id:guid}/history")]
        public async Task<IActionResult> GetEmployeeHistory(Guid id, CancellationToken ct)
        {
            if (!await _db.Employees.AnyAsync(x => x.Id == id && x.CompanyId == CompanyId, ct)) return NotFound();
            var history = await _db.AuditLogs
                .Where(x => x.CompanyId == CompanyId && x.Module == "Payroll" && x.EntityType == "Employee" &&
                    x.EntityId == id && (x.Action.StartsWith("Payroll.EmployeeLifecycle.") || x.Action == "Payroll.EmployeeProfile.Updated"))
                .OrderByDescending(x => x.Timestamp)
                .Select(x => new { x.Id, x.UserId, x.Timestamp, x.Action, x.BeforeValueJson, x.AfterValueJson })
                .ToListAsync(ct);
            return Ok(history);
        }

        [HttpPost("employees/{id:guid}/lifecycle")]
        public async Task<IActionResult> RecordEmployeeLifecycle(Guid id, [FromBody] EmployeeLifecycleRequest request, CancellationToken ct)
        {
            var eventType = request.EventType?.Trim();
            var allowed = new[] { "Transfer", "Promotion", "SalaryChange", "Suspension", "Termination", "Rehire" };
            if (string.IsNullOrWhiteSpace(eventType) || !allowed.Contains(eventType, StringComparer.OrdinalIgnoreCase) ||
                request.EffectiveDate == default || string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Trim().Length > 1000)
                return BadRequest(new { error = "Choose a supported employee event, effective date and reason of no more than 1,000 characters." });
            eventType = allowed.First(x => string.Equals(x, eventType, StringComparison.OrdinalIgnoreCase));
            if (eventType == "SalaryChange" && (!request.BasicSalary.HasValue || request.BasicSalary.Value < 0m))
                return BadRequest(new { error = "A non-negative new salary is required for a salary change." });
            if (request.BasicSalary.HasValue && request.BasicSalary.Value < 0m)
                return BadRequest(new { error = "Salary cannot be negative." });
            var currency = (request.Currency ?? string.Empty).Trim().ToUpperInvariant();
            if (!string.IsNullOrEmpty(currency) && currency.Length != 3)
                return BadRequest(new { error = "Currency must be a three-letter code." });
            try
            {
                var result = await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireTransactionLockAsync($"employee-activity:{CompanyId:N}:{id:N}", token);
                    var employee = await _db.Employees.FirstOrDefaultAsync(x => x.Id == id && x.CompanyId == CompanyId, token)
                        ?? throw new KeyNotFoundException("Employee not found.");
                    if (request.DepartmentId.HasValue &&
                        !await _db.Departments.AnyAsync(x => x.Id == request.DepartmentId && x.CompanyId == CompanyId && x.IsActive, token))
                        throw new InvalidOperationException("The destination department must be active and belong to this company.");
                    if (eventType == "Transfer" && (!request.DepartmentId.HasValue || request.DepartmentId == employee.DepartmentId))
                        throw new InvalidOperationException("A transfer requires a different active department in this company.");
                    if (eventType == "Promotion" && string.IsNullOrWhiteSpace(request.Position))
                        throw new InvalidOperationException("A promotion requires the new position title.");
                    if (eventType == "SalaryChange" && !request.BasicSalary.HasValue)
                        throw new InvalidOperationException("A salary change requires the new salary.");
                    if ((eventType == "Suspension" || eventType == "Termination") && !employee.IsActive)
                        throw new InvalidOperationException("Only an active employee can be suspended or terminated.");
                    if (eventType == "Rehire" && employee.IsActive)
                        throw new InvalidOperationException("Only an inactive employee can be rehired.");
                    if (eventType != "Rehire" && !employee.IsActive)
                        throw new InvalidOperationException("Only an active employee can receive a transfer, promotion, salary change, suspension or termination event.");
                    if (eventType == "Suspension" || eventType == "Termination")
                    {
                        if (await _db.LeaveRequests.AnyAsync(x => x.CompanyId == CompanyId && x.EmployeeId == id &&
                                (x.Status == WorkflowStatus.Pending || (x.Status == WorkflowStatus.Approved && x.EndDate >= request.EffectiveDate.Date)), token))
                            throw new InvalidOperationException("Pending or future approved leave must be decided or cancelled before suspension or termination.");
                        if (await _db.Departments.AnyAsync(x => x.CompanyId == CompanyId && x.ManagerId == id && x.IsActive, token))
                            throw new InvalidOperationException("Reassign active department manager responsibilities before suspension or termination.");
                    }
                    var before = new { employee.DepartmentId, employee.Position, employee.BasicSalary, employee.Currency, employee.StartDate, employee.IsActive };
                    switch (eventType)
                    {
                        case "Transfer": employee.DepartmentId = request.DepartmentId; break;
                        case "Promotion":
                            employee.Position = request.Position!.Trim();
                            if (request.DepartmentId.HasValue) employee.DepartmentId = request.DepartmentId;
                            if (request.BasicSalary.HasValue) employee.BasicSalary = request.BasicSalary.Value;
                            if (!string.IsNullOrEmpty(currency)) employee.Currency = currency;
                            break;
                        case "SalaryChange":
                            employee.BasicSalary = request.BasicSalary!.Value;
                            if (!string.IsNullOrEmpty(currency)) employee.Currency = currency;
                            break;
                        case "Suspension":
                        case "Termination": employee.IsActive = false; break;
                        case "Rehire":
                            if (request.DepartmentId.HasValue) employee.DepartmentId = request.DepartmentId;
                            if (employee.DepartmentId.HasValue &&
                                !await _db.Departments.AnyAsync(x => x.Id == employee.DepartmentId && x.CompanyId == CompanyId && x.IsActive, token))
                                throw new InvalidOperationException("Assign the employee to an active department before rehire.");
                            employee.IsActive = true;
                            employee.StartDate = DateTime.SpecifyKind(request.EffectiveDate.Date, DateTimeKind.Utc);
                            break;
                    }
                    employee.UpdatedBy = UserId;
                    var after = new { employee.DepartmentId, employee.Position, employee.BasicSalary, employee.Currency, employee.StartDate, employee.IsActive,
                        EventType = eventType, EffectiveDate = request.EffectiveDate.Date, Reason = request.Reason.Trim() };
                    _audit.Record(CompanyId, UserId, $"Payroll.EmployeeLifecycle.{eventType}", "Payroll", "Employee", id, before, after);
                    await _db.SaveChangesAsync(token);
                    return new { employee.Id, employee.EmployeeNo, employee.DepartmentId, employee.Position, employee.BasicSalary, employee.Currency,
                        employee.StartDate, employee.IsActive, EventType = eventType, EffectiveDate = request.EffectiveDate.Date };
                }, ct);
                return Ok(result);
            }
            catch (KeyNotFoundException) { return NotFound(); }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpGet("statutory-returns")]
        public async Task<IActionResult> GetStatutoryReturns(CancellationToken ct)
        {
            var prepared = await _db.AuditLogs
                .Where(x => x.CompanyId == CompanyId && x.Module == "Payroll" &&
                    x.EntityType == "PayrollStatutoryReturn" && x.Action == "PayrollStatutoryReturn.Prepared")
                .OrderByDescending(x => x.Timestamp)
                .Select(x => new { filingId = x.EntityId, preparedAt = x.Timestamp, snapshot = x.AfterValueJson })
                .ToListAsync(ct);
            return Ok(prepared);
        }

        [HttpGet("statutory-returns/{id:guid}")]
        public async Task<IActionResult> GetStatutoryReturn(Guid id, CancellationToken ct)
        {
            var events = await _db.AuditLogs
                .Where(x => x.CompanyId == CompanyId && x.Module == "Payroll" &&
                    x.EntityType == "PayrollStatutoryReturn" && x.EntityId == id)
                .OrderBy(x => x.Timestamp)
                .Select(x => new { x.Id, x.Action, x.Timestamp, x.BeforeValueJson, x.AfterValueJson })
                .ToListAsync(ct);
            return events.Count == 0 ? NotFound() : Ok(events);
        }

        [HttpGet("statutory-returns/{id:guid}/evidence")]
        public async Task<IActionResult> ListStatutoryEvidence(Guid id, CancellationToken ct)
        {
            if (await GetPayrollStatutoryPreparedEventAsync(id, ct) == null) return NotFound();
            return Ok(await _evidence.ListAsync(CompanyId, "PayrollStatutoryReturn", id, ct));
        }

        [HttpPost("statutory-returns/{id:guid}/evidence")]
        [RequestSizeLimit(EvidenceService.MaxBytes + 4096)]
        public async Task<IActionResult> UploadStatutoryEvidence(Guid id, IFormFile file, [FromForm] string? description, CancellationToken ct)
        {
            if (file == null || file.Length == 0) return BadRequest(new { error = "Choose a filing evidence file." });
            if (await GetPayrollStatutoryPreparedEventAsync(id, ct) == null) return NotFound();
            try
            {
                await using var stream = new MemoryStream();
                await file.CopyToAsync(stream, ct);
                var evidence = await _evidence.AttachAsync(CompanyId, "PayrollStatutoryReturn", id,
                    file.FileName, file.ContentType, stream.ToArray(), description, UserId, ct);
                return Ok(new { evidence.Id, evidence.FileName, evidence.ContentType, evidence.SizeBytes, evidence.Sha256, evidence.CreatedAt });
            }
            catch (UnauthorizedAccessException ex) { return StatusCode(403, new { error = ex.Message }); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpGet("statutory-returns/evidence/{evidenceId:guid}")]
        public async Task<IActionResult> DownloadStatutoryEvidence(Guid evidenceId, CancellationToken ct)
        {
            if (!await _db.AuditEvidenceReferences.AnyAsync(x => x.Id == evidenceId && x.CompanyId == CompanyId &&
                    x.EntityType == "PayrollStatutoryReturn", ct)) return NotFound();
            try
            {
                var (file, integrityOk) = await _evidence.DownloadAsync(CompanyId, evidenceId, UserId, ct);
                Response.Headers["X-Content-Integrity"] = integrityOk ? "verified" : "MISMATCH";
                Response.Headers["X-Content-Type-Options"] = "nosniff";
                return File(file.Content, file.ContentType, file.FileName);
            }
            catch (EvidenceDisposedException ex) { return StatusCode(410, new { error = ex.Message, code = "EVIDENCE_DISPOSED" }); }
            catch (InvalidOperationException) { return NotFound(); }
        }

        [HttpGet("statutory-returns/{id:guid}/schedule/{agency}")]
        public async Task<IActionResult> GetStatutoryReturnSchedule(Guid id, string agency, CancellationToken ct)
        {
            var agencyCode = agency.Trim().ToUpperInvariant();
            if (agencyCode != "ZIMRA" && agencyCode != "NSSA")
                return BadRequest(new { error = "Select ZIMRA or NSSA for the statutory management schedule." });
            var prepared = await GetPayrollStatutoryPreparedEventAsync(id, ct);
            if (prepared?.AfterValueJson == null) return NotFound();
            PayrollStatutoryReturnSnapshot? snapshot;
            try { snapshot = JsonSerializer.Deserialize<PayrollStatutoryReturnSnapshot>(prepared.AfterValueJson); }
            catch (JsonException) { return Conflict(new { error = "The immutable statutory snapshot is unreadable." }); }
            if (snapshot == null || snapshot.CompanyId != CompanyId) return NotFound();
            if (!VerifyPayrollStatutorySnapshot(snapshot))
                return Conflict(new { error = "The statutory-return snapshot hash does not match its immutable contents." });
            var runs = await _db.PayrollRuns.Include(x => x.Lines)
                .Where(x => x.CompanyId == CompanyId && snapshot.PayrollRunIds.Contains(x.Id) &&
                    x.Status == PayrollRunStatus.Posted && x.JournalEntryId != null)
                .ToListAsync(ct);
            if (runs.Count != snapshot.PayrollRunIds.Count)
                return Conflict(new { error = "One or more payroll runs referenced by the immutable snapshot are unavailable in this company." });
            var lines = runs.SelectMany(x => x.Lines).ToList();
            var employeeIdsForSchedule = lines.Select(x => x.EmployeeId).Distinct().ToList();
            var employeesForSchedule = await _db.Employees.Where(x => x.CompanyId == CompanyId && employeeIdsForSchedule.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, ct);
            if (employeesForSchedule.Count != employeeIdsForSchedule.Count)
                return Conflict(new { error = "A statutory schedule employee reference is missing or outside this company." });
            if (agencyCode == "ZIMRA")
            {
                var rows = lines.GroupBy(x => x.EmployeeId).Select(g =>
                {
                    var employee = employeesForSchedule[g.Key];
                    return new { employee.EmployeeNo, EmployeeName = employee.FirstName + " " + employee.LastName, employee.Tin,
                        GrossRemuneration = g.Sum(x => x.GrossPay), Paye = g.Sum(x => x.Paye), AidsLevy = g.Sum(x => x.AidsLevy) };
                }).OrderBy(x => x.EmployeeNo).ToList();
                return Ok(new { agency = "ZIMRA", scheduleType = "Management schedule — confirm the current official agency template before filing.",
                    snapshot.FilingId, snapshot.TaxpayerTin, snapshot.Year, snapshot.Month, snapshot.Currency, rows,
                    totals = new { snapshot.GrossPayroll, snapshot.Paye, snapshot.AidsLevy },
                    yearToDate = new { snapshot.YtdGrossPayroll, snapshot.YtdPaye, snapshot.YtdAidsLevy } });
            }
            var nssaRows = lines.GroupBy(x => x.EmployeeId).Select(g =>
            {
                var employee = employeesForSchedule[g.Key];
                return new { employee.EmployeeNo, EmployeeName = employee.FirstName + " " + employee.LastName, employee.NssaNo,
                    InsurableEarnings = g.Sum(x => x.BasicPay + x.Allowances),
                    EmployeeContribution = g.Sum(x => x.NssaEmployee), EmployerContribution = g.Sum(x => x.NssaEmployer) };
            }).OrderBy(x => x.EmployeeNo).ToList();
            return Ok(new { agency = "NSSA", scheduleType = "Management schedule — confirm the current official agency template before filing.",
                snapshot.FilingId, snapshot.TaxpayerTin, snapshot.Year, snapshot.Month, snapshot.Currency, rows = nssaRows,
                totals = new { EmployeeContribution = snapshot.NssaEmployee, EmployerContribution = snapshot.NssaEmployer },
                yearToDate = new { EmployeeContribution = snapshot.YtdNssaEmployee, EmployerContribution = snapshot.YtdNssaEmployer } });
        }

        [HttpGet("statutory-returns/{id:guid}/eligible-bank-transactions")]
        [HasPermission("payroll.write")]
        public async Task<IActionResult> GetEligibleStatutoryBankTransactions(
            Guid id, [FromQuery] string agency, CancellationToken ct)
        {
            var agencyCode = (agency ?? string.Empty).Trim().ToUpperInvariant();
            if (agencyCode != "ZIMRA" && agencyCode != "NSSA")
                return BadRequest(new { error = "Select ZIMRA or NSSA for the statutory payment." });
            var prepared = await GetPayrollStatutoryPreparedEventAsync(id, ct);
            if (prepared?.AfterValueJson == null) return NotFound();
            PayrollStatutoryReturnSnapshot? snapshot;
            try { snapshot = JsonSerializer.Deserialize<PayrollStatutoryReturnSnapshot>(prepared.AfterValueJson); }
            catch (JsonException) { return Conflict(new { error = "The immutable statutory snapshot is unreadable." }); }
            if (snapshot == null || snapshot.FilingId != id || snapshot.CompanyId != CompanyId ||
                snapshot.PayrollRunIds == null || snapshot.PayrollRunIds.Count == 0 ||
                !VerifyPayrollStatutorySnapshot(snapshot))
                return Conflict(new { error = "The statutory-return snapshot is invalid or outside the active company." });

            var events = await GetPayrollStatutoryEventsAsync(id, ct);
            var agencyAcknowledgements = events.Where(x =>
                    x.Action == "PayrollStatutoryReturn.Acknowledged" ||
                    x.Action == "PayrollStatutoryReturn.Rejected")
                .Select(x => JsonSerializer.Deserialize<PayrollStatutoryAcknowledgementEvidence>(x.AfterValueJson ?? string.Empty))
                .Where(x => x != null && x.Agency == agencyCode).ToList();
            if (agencyAcknowledgements.Count != 1 || !agencyAcknowledgements[0]!.Accepted)
                return Ok(Array.Empty<object>());
            var acknowledgedAt = agencyAcknowledgements[0]!.AcknowledgedAt;

            var usedIds = await _db.AuditLogs.AsNoTracking().Where(x =>
                x.CompanyId == CompanyId && x.EntityType == "PayrollStatutoryReturn" &&
                x.Action == "PayrollStatutoryReturn.PaymentConfirmed")
                .Select(x => x.AfterValueJson).ToListAsync(ct);
            var usedBankTransactions = new HashSet<Guid>();
            foreach (var json in usedIds)
            {
                try
                {
                    var evidence = JsonSerializer.Deserialize<PayrollStatutoryPaymentEvidence>(json ?? string.Empty);
                    if (evidence != null && evidence.BankTransactionId != Guid.Empty)
                        usedBankTransactions.Add(evidence.BankTransactionId);
                }
                catch (JsonException) { }
            }

            var expectedJournalReference = $"PAYROLL-STATUTORY:{id:N}:{agencyCode}";
            var candidates = await (
                from transaction in _db.BankTransactions.AsNoTracking()
                join account in _db.BankAccounts.AsNoTracking() on transaction.BankAccountId equals account.Id
                join journal in _db.JournalEntries.AsNoTracking() on transaction.JournalEntryId equals journal.Id
                join statementLine in _db.BankStatementImportedTransactions.AsNoTracking()
                    on transaction.MatchedStatementLineHash equals (Guid?)statementLine.Id
                join batch in _db.BankStatementImportBatches.AsNoTracking()
                    on statementLine.ImportBatchId equals batch.Id
                where transaction.CompanyId == CompanyId && account.CompanyId == CompanyId &&
                    journal.CompanyId == CompanyId && statementLine.CompanyId == CompanyId &&
                    batch.CompanyId == CompanyId && transaction.IsReconciled &&
                    transaction.Debit > 0m && transaction.Credit == 0m &&
                    transaction.MatchedStatementLineHash == statementLine.Id &&
                    statementLine.MatchedBankTransactionId == transaction.Id &&
                    statementLine.Status == BankStatementImportedTransactionStatus.Matched &&
                    batch.BankAccountId == account.Id && batch.Status == BankStatementImportStatus.Certified &&
                    batch.AuthenticationMethod != BankStatementOriginAuthenticationMethod.UnverifiedUpload &&
                    batch.AuthenticatedBy.HasValue && batch.AuthenticatedAt.HasValue &&
                    batch.AuthenticationEvidenceReference != null && batch.AuthenticationEvidenceReference != "" &&
                    journal.Status == JournalStatus.Posted && !journal.ReversalOfId.HasValue &&
                    !_db.JournalEntries.Any(reversal =>
                        reversal.CompanyId == CompanyId && reversal.ReversalOfId == journal.Id) &&
                    (journal.Source == JournalSource.Bank || journal.Source == JournalSource.Manual) &&
                    journal.Reference == expectedJournalReference &&
                    journal.EntryDate.Date == transaction.TransactionDate.Date &&
                    statementLine.TransactionDate.Date == transaction.TransactionDate.Date &&
                    statementLine.Debit == transaction.Debit && statementLine.Credit == transaction.Credit &&
                    statementLine.Reference is { } statementReference &&
                    transaction.Reference is { } transactionReference &&
                    string.Equals(statementReference.Trim(), transactionReference.Trim(), StringComparison.Ordinal) &&
                    statementLine.Currency == account.Currency &&
                    account.Currency == snapshot.Currency &&
                    transaction.TransactionDate >= batch.PeriodStart &&
                    transaction.TransactionDate < batch.PeriodEnd &&
                    transaction.TransactionDate.Date >= acknowledgedAt.Date &&
                    transaction.TransactionDate.Date <= DateTime.UtcNow.Date
                orderby transaction.TransactionDate descending
                select new
                {
                    transaction.Id, transaction.BankAccountId, BankAccountName = account.Name,
                    account.Currency, transaction.TransactionDate, Amount = transaction.Debit,
                    transaction.Reference
                }).ToListAsync(ct);

            var eligible = new List<object>();
            foreach (var candidate in candidates)
            {
                if (usedBankTransactions.Contains(candidate.Id)) continue;
                var validation = await PayrollStatutoryPaymentEvidenceValidator.ValidateAsync(
                    _db, CompanyId, id, snapshot.PayrollRunIds, snapshot.Currency, agencyCode,
                    candidate.Amount, candidate.TransactionDate, candidate.Reference ?? string.Empty,
                    candidate.Id, ct);
                if (validation.IsValid)
                    eligible.Add(new
                    {
                        candidate.Id, candidate.BankAccountId, candidate.BankAccountName,
                        candidate.Currency, candidate.TransactionDate, candidate.Amount,
                        candidate.Reference, validation.JournalEntryId, validation.StatementLineId
                    });
            }
            return Ok(eligible);
        }

        /// <summary>Creates an immutable payroll statutory-return snapshot. It prepares figures and does not transmit to ZIMRA or NSSA.</summary>
        [HttpPost("statutory-returns/prepare")]
        public async Task<IActionResult> PrepareStatutoryReturn([FromBody] PreparePayrollStatutoryReturnRequest request, CancellationToken ct)
        {
            if (request.Year is < 2000 or > 2200 || request.Month is < 1 or > 12)
                return BadRequest(new { error = "A valid payroll tax period is required." });
            try
            {
                var snapshot = await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireCompanyAccountingConfigurationLockAsync(CompanyId, token);
                    var company = await _db.Companies.FirstOrDefaultAsync(x => x.Id == CompanyId, token);
                    if (company == null || string.IsNullOrWhiteSpace(company.ZimbabweTaxpayerTin))
                        throw new InvalidOperationException("Configure the company's Zimbabwe taxpayer TIN before preparing a payroll statutory return.");
                    var currency = JournalValidator.NormaliseCurrency(
                        string.IsNullOrWhiteSpace(request.Currency) ? company.FunctionalCurrency : request.Currency)
                        ?? throw new InvalidOperationException("A valid company functional or requested payroll filing currency is required.");
                    await _db.AcquireTransactionLockAsync(
                        $"payroll-statutory-period:{CompanyId:N}:{request.Year}:{request.Month}:{currency}", token);
                    var runs = await _db.PayrollRuns.Include(x => x.Lines)
                        .Where(x => x.CompanyId == CompanyId && x.PeriodYear == request.Year && x.PeriodMonth == request.Month &&
                            x.Currency == currency && x.Status == PayrollRunStatus.Posted)
                        .OrderBy(x => x.CreatedAt).ToListAsync(token);
                    if (runs.Count == 0)
                        throw new InvalidOperationException("No posted payroll runs exist for the selected period and currency.");
                    if (runs.Any(x => !x.JournalEntryId.HasValue))
                        throw new InvalidOperationException("Every included posted payroll run must have a linked general-ledger journal.");
                    var employeeIds = runs.SelectMany(x => x.Lines).Select(x => x.EmployeeId).Distinct().ToList();
                    var employees = await _db.Employees.Where(x => x.CompanyId == CompanyId && employeeIds.Contains(x.Id)).ToListAsync(token);
                    if (employees.Count != employeeIds.Count)
                        throw new InvalidOperationException("A payroll line references an employee outside this company or a missing employee.");
                    var missingNssa = employees.Where(x => string.IsNullOrWhiteSpace(x.NssaNo)).Select(x => x.EmployeeNo).ToList();
                    if (missingNssa.Count > 0)
                        throw new InvalidOperationException("NSSA numbers are missing for: " + string.Join(", ", missingNssa));
                    var lines = runs.SelectMany(x => x.Lines).ToList();
                    if (lines.Count == 0)
                        throw new InvalidOperationException("The selected period has no payroll lines to report.");
                    var ytdRuns = await _db.PayrollRuns.Include(x => x.Lines)
                        .Where(x => x.CompanyId == CompanyId && x.PeriodYear == request.Year && x.PeriodMonth <= request.Month &&
                            x.Currency == currency && x.Status == PayrollRunStatus.Posted)
                        .ToListAsync(token);
                    if (ytdRuns.Any(x => !x.JournalEntryId.HasValue))
                        throw new InvalidOperationException("Every year-to-date posted payroll run must have a linked general-ledger journal.");
                    var ytdLines = ytdRuns.SelectMany(x => x.Lines).ToList();
                    var ytdEmployeeIds = ytdLines.Select(x => x.EmployeeId).Distinct().ToList();
                    var ytdEmployees = await _db.Employees.Where(x => x.CompanyId == CompanyId && ytdEmployeeIds.Contains(x.Id)).ToListAsync(token);
                    if (ytdEmployees.Count != ytdEmployeeIds.Count)
                        throw new InvalidOperationException("A year-to-date payroll line references an employee outside this company or a missing employee.");
                    var missingYtdNssa = ytdEmployees.Where(x => string.IsNullOrWhiteSpace(x.NssaNo)).Select(x => x.EmployeeNo).ToList();
                    if (missingYtdNssa.Count > 0)
                        throw new InvalidOperationException("NSSA numbers are missing for year-to-date employees: " + string.Join(", ", missingYtdNssa));
                    var filingId = Guid.NewGuid();
                    var preparedAt = DateTime.UtcNow;
                    var payload = new
                    {
                        FilingId = filingId, CompanyId, TaxpayerTin = company.ZimbabweTaxpayerTin.Trim(),
                        Year = request.Year, Month = request.Month, Currency = currency,
                        EmployeeCount = employeeIds.Count, GrossPayroll = lines.Sum(x => x.GrossPay),
                        Paye = lines.Sum(x => x.Paye), NssaEmployee = lines.Sum(x => x.NssaEmployee),
                        NssaEmployer = lines.Sum(x => x.NssaEmployer), AidsLevy = lines.Sum(x => x.AidsLevy),
                        TotalLiability = lines.Sum(x => x.Paye + x.NssaEmployee + x.NssaEmployer + x.AidsLevy),
                        YtdGrossPayroll = ytdLines.Sum(x => x.GrossPay), YtdPaye = ytdLines.Sum(x => x.Paye),
                        YtdNssaEmployee = ytdLines.Sum(x => x.NssaEmployee), YtdNssaEmployer = ytdLines.Sum(x => x.NssaEmployer),
                        YtdAidsLevy = ytdLines.Sum(x => x.AidsLevy),
                        YtdTotalLiability = ytdLines.Sum(x => x.Paye + x.NssaEmployee + x.NssaEmployer + x.AidsLevy),
                        PayrollRunIds = runs.Select(x => x.Id).OrderBy(x => x).ToList(), PreparedAtUtc = preparedAt
                    };
                    var canonical = JsonSerializer.Serialize(payload);
                    var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
                    var result = new PayrollStatutoryReturnSnapshot(payload.FilingId, payload.CompanyId, payload.TaxpayerTin,
                        payload.Year, payload.Month, payload.Currency, payload.EmployeeCount, payload.GrossPayroll, payload.Paye,
                        payload.NssaEmployee, payload.NssaEmployer, payload.AidsLevy, payload.TotalLiability,
                        payload.YtdGrossPayroll, payload.YtdPaye, payload.YtdNssaEmployee, payload.YtdNssaEmployer,
                        payload.YtdAidsLevy, payload.YtdTotalLiability, payload.PayrollRunIds, payload.PreparedAtUtc, hash);
                    _audit.Record(CompanyId, UserId, "PayrollStatutoryReturn.Prepared", "Payroll",
                        "PayrollStatutoryReturn", filingId, null, result);
                    await _db.SaveChangesAsync(token);
                    return result;
                }, ct);
                return Ok(snapshot);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("statutory-returns/{id:guid}/submission")]
        public async Task<IActionResult> RecordStatutoryReturnSubmission(Guid id, [FromBody] SubmitPayrollStatutoryReturnRequest request, CancellationToken ct)
        {
            var agency = (request.Agency ?? string.Empty).Trim().ToUpperInvariant();
            if (agency != "ZIMRA" && agency != "NSSA")
                return BadRequest(new { error = "Submission agency must be ZIMRA or NSSA." });
            if (string.IsNullOrWhiteSpace(request.SubmissionReference) || string.IsNullOrWhiteSpace(request.EvidenceReference) ||
                request.SubmissionReference.Trim().Length > 200 || request.EvidenceReference.Trim().Length > 1000 || request.SubmittedAt == default)
                return BadRequest(new { error = "Submission date, reference and evidence reference are required." });
            try
            {
                var result = await _db.InTransactionAsync(async token =>
                {
                    // Keep payment evidence validation in the same configuration-first lock order
                    // as every posting/reversal path that depends on company currency and GL mappings.
                    await _db.AcquireCompanyAccountingConfigurationLockAsync(CompanyId, token);
                    await _db.AcquireTransactionLockAsync($"payroll-statutory-filing:{CompanyId:N}:{id:N}", token);
                    if (await GetPayrollStatutoryPreparedEventAsync(id, token) == null)
                        throw new KeyNotFoundException("Prepared statutory return not found.");
                    var prior = await GetPayrollStatutoryEventsAsync(id, token);
                    var submissions = prior.Where(x => x.Action == "PayrollStatutoryReturn.Submitted")
                        .Select(x => JsonSerializer.Deserialize<PayrollStatutorySubmissionEvidence>(x.AfterValueJson ?? string.Empty))
                        .Where(x => x != null && x.Agency == agency).ToList();
                    if (submissions.Count > 0)
                        throw new InvalidOperationException($"A {agency} submission event already exists for this immutable return snapshot.");
                    var evidence = new PayrollStatutorySubmissionEvidence(request.SubmittedAt, request.SubmissionReference.Trim(),
                        request.EvidenceReference.Trim(), agency);
                    _audit.Record(CompanyId, UserId, "PayrollStatutoryReturn.Submitted", "Payroll", "PayrollStatutoryReturn", id,
                        new { Status = "Prepared", Agency = agency }, evidence);
                    await _db.SaveChangesAsync(token);
                    return new { filingId = id, agency, status = "Submitted" };
                }, ct);
                return Ok(result);
            }
            catch (KeyNotFoundException) { return NotFound(); }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("statutory-returns/{id:guid}/acknowledgement")]
        public async Task<IActionResult> RecordStatutoryReturnAcknowledgement(Guid id, [FromBody] AcknowledgePayrollStatutoryReturnRequest request, CancellationToken ct)
        {
            var agency = (request.Agency ?? string.Empty).Trim().ToUpperInvariant();
            if (agency != "ZIMRA" && agency != "NSSA")
                return BadRequest(new { error = "Acknowledgement agency must be ZIMRA or NSSA." });
            if (request.AcknowledgedAt == default || string.IsNullOrWhiteSpace(request.AcknowledgementReference) ||
                string.IsNullOrWhiteSpace(request.EvidenceReference) || request.AcknowledgementReference.Trim().Length > 200 ||
                request.EvidenceReference.Trim().Length > 1000)
                return BadRequest(new { error = "Acknowledgement date, reference and evidence reference are required." });
            try
            {
                var result = await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireTransactionLockAsync($"payroll-statutory-filing:{CompanyId:N}:{id:N}", token);
                    if (await GetPayrollStatutoryPreparedEventAsync(id, token) == null)
                        throw new KeyNotFoundException("Prepared statutory return not found.");
                    var prior = await GetPayrollStatutoryEventsAsync(id, token);
                    var submissions = prior.Where(x => x.Action == "PayrollStatutoryReturn.Submitted")
                        .Select(x => JsonSerializer.Deserialize<PayrollStatutorySubmissionEvidence>(x.AfterValueJson ?? string.Empty))
                        .Where(x => x != null && x.Agency == agency).ToList();
                    if (submissions.Count == 0)
                        throw new InvalidOperationException($"The {agency} return must be marked submitted before its acknowledgement can be recorded.");
                    var acknowledgements = prior.Where(x => x.Action == "PayrollStatutoryReturn.Acknowledged" || x.Action == "PayrollStatutoryReturn.Rejected")
                        .Select(x => JsonSerializer.Deserialize<PayrollStatutoryAcknowledgementEvidence>(x.AfterValueJson ?? string.Empty))
                        .Where(x => x != null && x.Agency == agency).ToList();
                    if (acknowledgements.Count > 0)
                        throw new InvalidOperationException($"An acknowledgement or rejection has already been recorded for the {agency} return.");
                    var evidence = new PayrollStatutoryAcknowledgementEvidence(request.AcknowledgedAt, request.Accepted,
                        request.AcknowledgementReference.Trim(), request.EvidenceReference.Trim(), agency);
                    var action = request.Accepted ? "PayrollStatutoryReturn.Acknowledged" : "PayrollStatutoryReturn.Rejected";
                    _audit.Record(CompanyId, UserId, action, "Payroll", "PayrollStatutoryReturn", id,
                        new { Status = "Submitted", Agency = agency }, evidence);
                    await _db.SaveChangesAsync(token);
                    return new { filingId = id, agency, status = request.Accepted ? "Acknowledged" : "Rejected" };
                }, ct);
                return Ok(result);
            }
            catch (KeyNotFoundException) { return NotFound(); }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("statutory-returns/{id:guid}/payment")]
        public async Task<IActionResult> RecordStatutoryReturnPayment(Guid id, [FromBody] ConfirmPayrollStatutoryPaymentRequest request, CancellationToken ct)
        {
            var agency = (request.Agency ?? string.Empty).Trim().ToUpperInvariant();
            if (agency != "ZIMRA" && agency != "NSSA")
                return BadRequest(new { error = "Payment agency must be ZIMRA or NSSA." });
            if (request.PaidAt == default || request.PaidAt.Date > DateTime.UtcNow.Date ||
                request.Amount <= 0m || request.BankTransactionId == Guid.Empty ||
                string.IsNullOrWhiteSpace(request.PaymentReference) ||
                string.IsNullOrWhiteSpace(request.EvidenceReference) || request.PaymentReference.Trim().Length > 200 ||
                request.EvidenceReference.Trim().Length > 1000)
                return BadRequest(new { error = "A non-future payment date, positive amount, reconciled bank transaction, payment reference and evidence reference are required." });
            try
            {
                var result = await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireTransactionLockAsync($"payroll-statutory-filing:{CompanyId:N}:{id:N}", token);
                    await _db.AcquireTransactionLockAsync($"payroll-statutory-banktx:{CompanyId:N}:{request.BankTransactionId:N}", token);
                    var prepared = await GetPayrollStatutoryPreparedEventAsync(id, token);
                    if (prepared == null) throw new KeyNotFoundException("Prepared statutory return not found.");
                    var snapshot = JsonSerializer.Deserialize<PayrollStatutoryReturnSnapshot>(prepared.AfterValueJson ?? string.Empty);
                    if (snapshot == null || snapshot.FilingId != id || snapshot.CompanyId != CompanyId ||
                        snapshot.PayrollRunIds == null || snapshot.PayrollRunIds.Count == 0 ||
                        !VerifyPayrollStatutorySnapshot(snapshot))
                        throw new InvalidOperationException("The immutable statutory-return snapshot is unreadable, altered or outside the active company.");
                    var prior = await GetPayrollStatutoryEventsAsync(id, token);
                    var acknowledgements = prior.Where(x =>
                            x.Action == "PayrollStatutoryReturn.Acknowledged" ||
                            x.Action == "PayrollStatutoryReturn.Rejected")
                        .Select(x => JsonSerializer.Deserialize<PayrollStatutoryAcknowledgementEvidence>(x.AfterValueJson ?? string.Empty))
                        .Where(x => x != null && x.Agency == agency).ToList();
                    if (acknowledgements.Count != 1 || !acknowledgements[0]!.Accepted)
                        throw new InvalidOperationException($"Payment evidence requires exactly one accepted {agency} acknowledgement and no later rejection.");
                    var acknowledgedAt = acknowledgements[0]!.AcknowledgedAt;
                    if (request.PaidAt.Date < acknowledgedAt.Date)
                        throw new InvalidOperationException("The statutory payment date cannot precede the accepted agency acknowledgement.");
                    var priorPayments = prior.Where(x => x.Action == "PayrollStatutoryReturn.PaymentConfirmed")
                        .Select(x => JsonSerializer.Deserialize<PayrollStatutoryPaymentEvidence>(x.AfterValueJson ?? string.Empty))
                        .Where(x => x != null && x.Agency == agency).ToList();
                    if (priorPayments.Any(x => x!.BankTransactionId == Guid.Empty ||
                        x.JournalEntryId == Guid.Empty || x.StatementLineId == Guid.Empty))
                        throw new InvalidOperationException("A previous statutory payment event lacks bank-statement and posted-journal linkage; resolve that evidence before recording another payment.");
                    if (priorPayments.Any(x => request.PaidAt.Date < x!.PaidAt.Date))
                        throw new InvalidOperationException("A statutory payment cannot be backdated before an earlier recorded payment.");
                    var paymentReferences = priorPayments.Select(x => x!.PaymentReference).ToHashSet(StringComparer.Ordinal);
                    if (!paymentReferences.Add(request.PaymentReference.Trim()))
                        throw new InvalidOperationException("This statutory payment reference has already been recorded for the agency.");
                    foreach (var previous in priorPayments)
                    {
                        var previousValidation = await PayrollStatutoryPaymentEvidenceValidator.ValidateAsync(
                            _db, CompanyId, id, snapshot.PayrollRunIds, snapshot.Currency, agency,
                            previous!.Amount, previous.PaidAt, previous.PaymentReference,
                            previous.BankTransactionId, token);
                        if (!previousValidation.IsValid ||
                            previousValidation.JournalEntryId != previous.JournalEntryId ||
                            previousValidation.StatementLineId != previous.StatementLineId)
                            throw new InvalidOperationException("A previous statutory payment no longer has exact bank, statement and GL evidence.");
                    }
                    var companyPaymentEvents = await _db.AuditLogs.Where(x =>
                        x.CompanyId == CompanyId && x.EntityType == "PayrollStatutoryReturn" &&
                        x.Action == "PayrollStatutoryReturn.PaymentConfirmed")
                        .Select(x => x.AfterValueJson).ToListAsync(token);
                    if (companyPaymentEvents.Any(json =>
                    {
                        try
                        {
                            var evidence = JsonSerializer.Deserialize<PayrollStatutoryPaymentEvidence>(json ?? string.Empty);
                            return evidence?.BankTransactionId == request.BankTransactionId;
                        }
                        catch (JsonException) { return false; }
                    }))
                        throw new InvalidOperationException("This reconciled bank transaction has already been allocated to another statutory payment.");
                    var validation = await PayrollStatutoryPaymentEvidenceValidator.ValidateAsync(
                        _db, CompanyId, id, snapshot.PayrollRunIds, snapshot.Currency, agency,
                        request.Amount, request.PaidAt, request.PaymentReference.Trim(),
                        request.BankTransactionId, token);
                    if (!validation.IsValid || !validation.JournalEntryId.HasValue || !validation.StatementLineId.HasValue)
                        throw new InvalidOperationException(validation.Error ?? "The statutory payment bank/GL evidence is invalid.");
                    var previousPayments = priorPayments.Sum(x => x!.Amount);
                    var agencyLiability = agency == "ZIMRA" ? snapshot.Paye + snapshot.AidsLevy : snapshot.NssaEmployee + snapshot.NssaEmployer;
                    if (previousPayments + request.Amount > agencyLiability)
                        throw new InvalidOperationException($"Recorded {agency} payments would exceed the agency liability in the prepared snapshot.");
                    var payment = new PayrollStatutoryPaymentEvidence(request.PaidAt, request.Amount,
                        request.PaymentReference.Trim(), request.EvidenceReference.Trim(), agency,
                        request.BankTransactionId, validation.JournalEntryId.Value, validation.StatementLineId.Value);
                    _audit.Record(CompanyId, UserId, "PayrollStatutoryReturn.PaymentConfirmed", "Payroll",
                        "PayrollStatutoryReturn", id,
                        new { Agency = agency, Outstanding = agencyLiability - previousPayments,
                            request.BankTransactionId, JournalEntryId = validation.JournalEntryId,
                            StatementLineId = validation.StatementLineId }, payment);
                    await _db.SaveChangesAsync(token);
                    return new { filingId = id, agency, bankTransactionId = request.BankTransactionId,
                        journalEntryId = validation.JournalEntryId, statementLineId = validation.StatementLineId,
                        recordedPayments = previousPayments + request.Amount,
                        outstanding = agencyLiability - previousPayments - request.Amount };
                }, ct);
                return Ok(result);
            }
            catch (KeyNotFoundException) { return NotFound(); }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        private static bool VerifyPayrollStatutorySnapshot(PayrollStatutoryReturnSnapshot snapshot)
        {
            var canonical = JsonSerializer.Serialize(new
            {
                snapshot.FilingId, snapshot.CompanyId, snapshot.TaxpayerTin, snapshot.Year, snapshot.Month, snapshot.Currency,
                snapshot.EmployeeCount, snapshot.GrossPayroll, snapshot.Paye, snapshot.NssaEmployee, snapshot.NssaEmployer,
                snapshot.AidsLevy, snapshot.TotalLiability, snapshot.YtdGrossPayroll, snapshot.YtdPaye,
                snapshot.YtdNssaEmployee, snapshot.YtdNssaEmployer, snapshot.YtdAidsLevy, snapshot.YtdTotalLiability,
                snapshot.PayrollRunIds, snapshot.PreparedAtUtc
            });
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
            return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(hash), Encoding.UTF8.GetBytes(snapshot.SnapshotHash));
        }

        private Task<AuditLogEntry?> GetPayrollStatutoryPreparedEventAsync(Guid id, CancellationToken ct) =>
            _db.AuditLogs.FirstOrDefaultAsync(x => x.CompanyId == CompanyId && x.Module == "Payroll" &&
                x.EntityType == "PayrollStatutoryReturn" && x.EntityId == id &&
                x.Action == "PayrollStatutoryReturn.Prepared", ct);

        private Task<List<AuditLogEntry>> GetPayrollStatutoryEventsAsync(Guid id, CancellationToken ct) =>
            _db.AuditLogs.Where(x => x.CompanyId == CompanyId && x.Module == "Payroll" &&
                x.EntityType == "PayrollStatutoryReturn" && x.EntityId == id)
                .OrderBy(x => x.Timestamp).ToListAsync(ct);

        [HttpGet("paye-bands")]
        public async Task<IActionResult> GetPayeBands() =>
            Ok(await _db.PayeTaxBands.Where(b => b.CompanyId == CompanyId).OrderBy(b => b.LowerBound).ToListAsync());

        [HttpPost("paye-bands")]
        [HasPermission(Permissions.PayrollConfigManage)]
        public async Task<IActionResult> CreatePayeBand([FromBody] PayeTaxBand b, CancellationToken ct)
        {
            var currency = JournalValidator.NormaliseCurrency(b.Currency);
            if (currency == null || b.EffectiveFrom == default || b.LowerBound < 0m ||
                b.Rate is < 0m or > 1m || b.Deduct < 0m ||
                (b.UpperBound.HasValue && b.UpperBound.Value <= b.LowerBound) ||
                (b.EffectiveTo.HasValue && b.EffectiveTo.Value.Date < b.EffectiveFrom.Date))
                return BadRequest(new { error = "A valid currency, effective date, non-negative lower bound and deduction, rate from zero to one, and upper/effective date ranges are required." });

            try
            {
                var created = await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireCompanyAccountingConfigurationLockAsync(CompanyId, token);
                    await _db.AcquireTransactionLockAsync(
                        $"payroll-paye-bands:{CompanyId:N}:{currency}", token);

                    var effectiveFrom = b.EffectiveFrom.Date;
                    var allBands = await _db.PayeTaxBands.Where(x =>
                        x.CompanyId == CompanyId && x.Currency == currency).ToListAsync(token);
                    var sameSchedule = allBands.Where(x => x.EffectiveFrom.Date == effectiveFrom).ToList();
                    DateTime? effectiveTo;

                    if (sameSchedule.Count > 0)
                    {
                        effectiveTo = sameSchedule[0].EffectiveTo?.Date;
                        if (sameSchedule.Any(x => x.EffectiveTo?.Date != effectiveTo) ||
                            (b.EffectiveTo.HasValue && b.EffectiveTo.Value.Date != effectiveTo))
                            throw new InvalidOperationException("Every band in the same currency/effective-date schedule must share one effective-to date.");
                    }
                    else
                    {
                        var nextEffectiveFrom = allBands.Where(x => x.EffectiveFrom.Date > effectiveFrom)
                            .Select(x => x.EffectiveFrom.Date).OrderBy(x => x).FirstOrDefault();
                        effectiveTo = b.EffectiveTo?.Date;
                        if (nextEffectiveFrom != default)
                        {
                            var beforeNextSchedule = nextEffectiveFrom.AddDays(-1);
                            if (!effectiveTo.HasValue || effectiveTo.Value > beforeNextSchedule)
                                effectiveTo = beforeNextSchedule;
                        }
                        if (effectiveTo.HasValue && effectiveTo.Value < effectiveFrom)
                            throw new InvalidOperationException("The PAYE band schedule overlaps a later effective schedule.");

                        foreach (var previous in allBands.Where(x => x.EffectiveFrom.Date < effectiveFrom &&
                            (!x.EffectiveTo.HasValue || x.EffectiveTo.Value.Date >= effectiveFrom)))
                            previous.EffectiveTo = effectiveFrom.AddDays(-1);
                    }

                    var upper = b.UpperBound ?? decimal.MaxValue;
                    if (sameSchedule.Any(x =>
                        b.LowerBound <= (x.UpperBound ?? decimal.MaxValue) && x.LowerBound <= upper))
                        throw new InvalidOperationException("This PAYE band overlaps an existing band in the same currency/effective-date schedule.");

                    b.Id = Guid.NewGuid();
                    b.CompanyId = CompanyId;
                    b.Currency = currency;
                    b.EffectiveFrom = effectiveFrom;
                    b.EffectiveTo = effectiveTo;
                    b.CreatedBy = UserId;
                    _db.PayeTaxBands.Add(b);
                    _audit.Record(CompanyId, UserId, "Payroll.PayeTaxBand.Created", "Payroll",
                        nameof(PayeTaxBand), b.Id, null,
                        new { b.Currency, b.LowerBound, b.UpperBound, b.Rate, b.Deduct, b.EffectiveFrom, b.EffectiveTo });
                    await _db.SaveChangesAsync(token);
                    return b;
                }, ct);
                return Ok(created);
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
        }

        [HttpGet("runs")]
        public async Task<IActionResult> GetRuns() =>
            Ok(await _db.PayrollRuns.Where(r => r.CompanyId == CompanyId).OrderByDescending(r => r.PeriodYear).ThenByDescending(r => r.PeriodMonth).ToListAsync());

        [HttpGet("runs/{id}")]
        public async Task<IActionResult> GetRun(Guid id)
        {
            var run = await _db.PayrollRuns.Include(r => r.Lines).FirstOrDefaultAsync(r => r.Id == id && r.CompanyId == CompanyId);
            return run == null ? NotFound() : Ok(run);
        }

        [HttpGet("runs/{id:guid}/review")]
        public async Task<IActionResult> ReviewPayrollRun(Guid id, CancellationToken ct)
        {
            var run = await _db.PayrollRuns.Include(r => r.Lines)
                .FirstOrDefaultAsync(r => r.Id == id && r.CompanyId == CompanyId, ct);
            if (run == null) return NotFound();
            var issues = await GetPayrollReviewIssuesAsync(run, ct);
            var fingerprint = GetPayrollReviewFingerprint(run);
            var latestReview = await _db.AuditLogs.Where(x => x.CompanyId == CompanyId && x.Module == "Payroll" &&
                    x.EntityType == "PayrollRun" && x.EntityId == id && x.Action == "PayrollRun.Reviewed")
                .OrderByDescending(x => x.Timestamp).FirstOrDefaultAsync(ct);
            PayrollRunReviewEvidence? evidence = null;
            if (latestReview?.AfterValueJson != null)
            {
                try { evidence = JsonSerializer.Deserialize<PayrollRunReviewEvidence>(latestReview.AfterValueJson); }
                catch (JsonException) { evidence = null; }
            }
            var currentReview = evidence != null && evidence.Fingerprint == fingerprint && evidence.IssueCount == 0 &&
                evidence.ReviewerId != run.CreatedBy;
            var exceptionEvent = await _db.AuditLogs.Where(x => x.CompanyId == CompanyId && x.Module == "Payroll" &&
                    x.EntityType == "PayrollRun" && x.EntityId == id && x.Action == "PayrollRun.ExceptionsObserved")
                .OrderByDescending(x => x.Timestamp).FirstOrDefaultAsync(ct);
            PayrollRunExceptionEvidence? exceptionEvidence = null;
            if (exceptionEvent?.AfterValueJson != null)
            {
                try { exceptionEvidence = JsonSerializer.Deserialize<PayrollRunExceptionEvidence>(exceptionEvent.AfterValueJson); }
                catch (JsonException) { exceptionEvidence = null; }
            }
            var currentExceptions = exceptionEvidence != null && exceptionEvidence.Fingerprint == fingerprint;
            return Ok(new { run.Id, run.Status, issueCount = issues.Count, issues, fingerprint,
                reviewed = currentReview, reviewerId = currentReview ? evidence!.ReviewerId : (Guid?)null,
                exceptionRecorded = currentExceptions, exceptionEvidence = currentExceptions ? exceptionEvidence : null,
                canRecordExceptions = run.Status == PayrollRunStatus.Draft && issues.Count > 0 && !currentExceptions,
                canReview = run.Status == PayrollRunStatus.Draft && issues.Count == 0 && run.CreatedBy != UserId && !currentReview,
                canPost = run.Status == PayrollRunStatus.Draft && issues.Count == 0 && currentReview && evidence!.ReviewerId != UserId && run.CreatedBy != UserId });
        }

        [HttpPost("runs/{id:guid}/recalculate")]
        public async Task<IActionResult> RecalculatePayrollRun(Guid id, [FromBody] RecalculatePayrollRunRequest request, CancellationToken ct)
        {
            try
            {
                var result = await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireTransactionLockAsync($"payroll-approval:{CompanyId:N}:{id:N}", token);
                    var current = await _db.PayrollRuns.Include(x => x.Lines)
                        .FirstOrDefaultAsync(x => x.Id == id && x.CompanyId == CompanyId, token)
                        ?? throw new KeyNotFoundException("Payroll run not found.");
                    if (current.Status != PayrollRunStatus.Draft)
                        throw new InvalidOperationException("Only a draft payroll run can be recalculated. Posted payroll must be corrected by a reversal and replacement run.");
                    var beforeFingerprint = GetPayrollReviewFingerprint(current);
                    var beforeLineCount = current.Lines.Count;
                    var recalculated = await _payroll.RecalculateDraftAsync(CompanyId, id, request.Allowances, UserId, token);
                    var afterFingerprint = GetPayrollReviewFingerprint(recalculated.Run);
                    _audit.Record(CompanyId, UserId, "PayrollRun.Recalculated", "Payroll", "PayrollRun", id,
                        new { Fingerprint = beforeFingerprint, LineCount = beforeLineCount },
                        new { Fingerprint = afterFingerprint, LineCount = recalculated.Lines.Count, RecalculatedAtUtc = DateTime.UtcNow });
                    await _db.SaveChangesAsync(token);
                    return new { run = recalculated.Run, lines = recalculated.Lines, beforeFingerprint, fingerprint = afterFingerprint };
                }, ct);
                return Ok(result);
            }
            catch (KeyNotFoundException) { return NotFound(); }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("runs/{id:guid}/review/exceptions")]
        public async Task<IActionResult> RecordPayrollRunExceptions(Guid id, CancellationToken ct)
        {
            try
            {
                var evidence = await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireTransactionLockAsync($"payroll-approval:{CompanyId:N}:{id:N}", token);
                    var run = await _db.PayrollRuns.Include(x => x.Lines)
                        .FirstOrDefaultAsync(x => x.Id == id && x.CompanyId == CompanyId, token)
                        ?? throw new KeyNotFoundException("Payroll run not found.");
                    if (run.Status != PayrollRunStatus.Draft)
                        throw new InvalidOperationException("Only a draft payroll run can have review exceptions recorded.");
                    var issues = await GetPayrollReviewIssuesAsync(run, token);
                    if (issues.Count == 0)
                        throw new InvalidOperationException("No current payroll exceptions exist to record.");
                    var snapshot = new PayrollRunExceptionEvidence(id, GetPayrollReviewFingerprint(run), issues.Count,
                        issues, UserId, DateTime.UtcNow);
                    _audit.Record(CompanyId, UserId, "PayrollRun.ExceptionsObserved", "Payroll", "PayrollRun", id, null, snapshot);
                    await _db.SaveChangesAsync(token);
                    return snapshot;
                }, ct);
                return Ok(evidence);
            }
            catch (KeyNotFoundException) { return NotFound(); }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("runs/{id:guid}/review/confirm")]
        public async Task<IActionResult> ConfirmPayrollRunReview(Guid id, [FromBody] ConfirmPayrollRunReviewRequest request, CancellationToken ct)
        {
            try
            {
                var evidence = await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireTransactionLockAsync($"payroll-approval:{CompanyId:N}:{id:N}", token);
                    var run = await _db.PayrollRuns.Include(x => x.Lines)
                        .FirstOrDefaultAsync(x => x.Id == id && x.CompanyId == CompanyId, token)
                        ?? throw new KeyNotFoundException("Payroll run not found.");
                    if (run.Status != PayrollRunStatus.Draft)
                        throw new InvalidOperationException("Only a draft payroll run can be reviewed.");
                    if (run.CreatedBy == UserId)
                        throw new UnauthorizedAccessException("The payroll preparer cannot independently review their own payroll run.");
                    var issues = await GetPayrollReviewIssuesAsync(run, token);
                    if (issues.Count > 0)
                        throw new InvalidOperationException("Payroll review has unresolved exceptions: " + string.Join(" ", issues));
                    var priorReviewEvent = await _db.AuditLogs.Where(x => x.CompanyId == CompanyId && x.Module == "Payroll" &&
                            x.EntityType == "PayrollRun" && x.EntityId == id && x.Action == "PayrollRun.Reviewed")
                        .OrderByDescending(x => x.Timestamp).FirstOrDefaultAsync(token);
                    if (priorReviewEvent?.AfterValueJson != null)
                    {
                        try
                        {
                            var priorReview = JsonSerializer.Deserialize<PayrollRunReviewEvidence>(priorReviewEvent.AfterValueJson);
                            if (priorReview != null && priorReview.Fingerprint == GetPayrollReviewFingerprint(run) &&
                                priorReview.IssueCount == 0 && priorReview.ReviewerId != run.CreatedBy)
                                throw new InvalidOperationException("A valid independent review already exists for this unchanged draft.");
                        }
                        catch (JsonException) { }
                    }
                    var review = new PayrollRunReviewEvidence(id, GetPayrollReviewFingerprint(run), 0, UserId, DateTime.UtcNow,
                        string.IsNullOrWhiteSpace(request.Comment) ? "Independent payroll review completed." : request.Comment.Trim());
                    _audit.Record(CompanyId, UserId, "PayrollRun.Reviewed", "Payroll", "PayrollRun", id, null, review);
                    await _db.SaveChangesAsync(token);
                    return review;
                }, ct);
                return Ok(evidence);
            }
            catch (KeyNotFoundException) { return NotFound(); }
            catch (UnauthorizedAccessException ex) { return StatusCode(403, new { error = ex.Message }); }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        private static string GetPayrollReviewFingerprint(PayrollRun run)
        {
            var canonical = JsonSerializer.Serialize(new
            {
                run.Id, run.CompanyId, run.PeriodMonth, run.PeriodYear, run.Currency, run.Status,
                Lines = run.Lines.OrderBy(x => x.EmployeeId).Select(x => new
                {
                    x.EmployeeId, x.BasicPay, x.Allowances, x.GrossPay, x.Paye, x.NssaEmployee,
                    x.NssaEmployer, x.AidsLevy, x.OtherDeductions, x.NetPay
                }).ToList()
            });
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
        }

        private async Task<List<string>> GetPayrollReviewIssuesAsync(PayrollRun run, CancellationToken ct)
        {
            var issues = new List<string>();
            if (run.Lines.Count == 0) issues.Add("The payroll run has no employee lines.");
            var duplicateEmployees = run.Lines.GroupBy(x => x.EmployeeId).Where(x => x.Count() > 1).Select(x => x.Key).ToList();
            if (duplicateEmployees.Count > 0) issues.Add($"Duplicate payroll lines exist for {duplicateEmployees.Count} employee(s).");
            var employeeIds = run.Lines.Select(x => x.EmployeeId).Distinct().ToList();
            var employeeRecords = await _db.Employees.Where(x => x.CompanyId == CompanyId && employeeIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, ct);
            if (employeeRecords.Count != employeeIds.Count) issues.Add("One or more payroll lines reference an employee outside this company or a missing employee.");
            foreach (var line in run.Lines)
            {
                if (employeeRecords.TryGetValue(line.EmployeeId, out var employee) &&
                    (employee.BasicSalary != line.BasicPay || !string.Equals(employee.Currency, run.Currency, StringComparison.OrdinalIgnoreCase)))
                    issues.Add($"Employee {employee.EmployeeNo}: salary or currency changed after calculation; recalculate the draft before review.");
                if (line.BasicPay < 0m || line.Allowances < 0m || line.GrossPay < 0m || line.Paye < 0m ||
                    line.NssaEmployee < 0m || line.NssaEmployer < 0m || line.AidsLevy < 0m || line.OtherDeductions < 0m || line.NetPay < 0m)
                    issues.Add($"Employee {line.EmployeeId}: payroll amounts must not be negative.");
                if (Math.Abs(line.GrossPay - (line.BasicPay + line.Allowances)) > 0.000001m)
                    issues.Add($"Employee {line.EmployeeId}: gross pay does not reconcile to basic pay plus allowances.");
                var expectedNet = line.GrossPay - line.Paye - line.NssaEmployee - line.AidsLevy - line.OtherDeductions;
                if (Math.Abs(line.NetPay - expectedNet) > 0.000001m)
                    issues.Add($"Employee {line.EmployeeId}: net pay does not reconcile to gross pay and deductions.");
            }
            if (run.Status == PayrollRunStatus.Posted && !run.JournalEntryId.HasValue)
                issues.Add("The posted payroll run has no linked general-ledger journal.");
            return issues;
        }

        /// <summary>Runs payroll using company-configured PAYE bands and approved, effective-dated statutory rates.</summary>
        [HttpPost("run")]
        public async Task<IActionResult> RunPayroll(RunPayrollRequest req, CancellationToken ct)
        {
            try
            {
                if (req.Month is < 1 or > 12 || req.Year is < 2000 or > 2200 ||
                    (req.Allowances?.Any(x => x.Value < 0m) ?? false))
                    return BadRequest(new { error = "Select a valid payroll period and non-negative employee allowances." });

                // PayrollService resolves an omitted currency from the company functional currency
                // inside the company-configuration transaction, before acquiring the period lock.
                var result = await _payroll.RunAsync(
                    CompanyId, req.Month, req.Year, req.Allowances, req.Currency, ct);
                return Ok(new { run = result.Run, lines = result.Lines });
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("runs/{id}/approve-and-post")]
        [HasPermission(Permissions.PayrollRunsPost)]
        public async Task<IActionResult> ApproveAndPost(Guid id, ApprovePayrollRequest req)
        {
            try
            {
                var run = await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireTransactionLockAsync($"payroll-approval:{CompanyId:N}:{id:N}", token);
                    var draft = await _db.PayrollRuns.Include(x => x.Lines)
                        .FirstOrDefaultAsync(x => x.Id == id && x.CompanyId == CompanyId, token)
                        ?? throw new InvalidOperationException("Payroll run not found.");
                    var issues = await GetPayrollReviewIssuesAsync(draft, token);
                    if (issues.Count > 0)
                        throw new InvalidOperationException("Payroll run review failed: " + string.Join(" ", issues));
                    if (draft.CreatedBy == UserId)
                        throw new UnauthorizedAccessException("The payroll preparer cannot approve and post their own payroll run.");
                    var reviewEvent = await _db.AuditLogs.Where(x => x.CompanyId == CompanyId && x.Module == "Payroll" &&
                            x.EntityType == "PayrollRun" && x.EntityId == id && x.Action == "PayrollRun.Reviewed")
                        .OrderByDescending(x => x.Timestamp).FirstOrDefaultAsync(token);
                    PayrollRunReviewEvidence? reviewEvidence = null;
                    if (reviewEvent?.AfterValueJson != null)
                    {
                        try { reviewEvidence = JsonSerializer.Deserialize<PayrollRunReviewEvidence>(reviewEvent.AfterValueJson); }
                        catch (JsonException) { reviewEvidence = null; }
                    }
                    if (reviewEvidence == null || reviewEvidence.Fingerprint != GetPayrollReviewFingerprint(draft) ||
                        reviewEvidence.IssueCount != 0 || reviewEvidence.ReviewerId == UserId || reviewEvidence.ReviewerId == draft.CreatedBy)
                        throw new InvalidOperationException("A current independent review by a different user is required before posting. Re-review the run if any payroll data changed.");
                    return await _payroll.ApproveAndPostAsync(CompanyId, id, UserId, req.SalariesExpenseAccountId,
                        req.NssaEmployerExpenseAccountId, req.PayeControlAccountId, req.NssaControlAccountId,
                        req.AidsLevyControlAccountId, req.NetPayControlAccountId, token);
                });
                return Ok(run);
            }
            catch (UnauthorizedAccessException ex) { return StatusCode(403, new { error = ex.Message }); }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        /// <summary>Payslip for a single employee within a run -- gross, PAYE, NSSA, AIDS Levy, net.</summary>
        [HttpGet("runs/{runId}/payslip/{employeeId}")]
        public async Task<IActionResult> GetPayslip(Guid runId, Guid employeeId)
        {
            var run = await _db.PayrollRuns.FirstOrDefaultAsync(r => r.Id == runId && r.CompanyId == CompanyId);
            if (run == null) return NotFound();
            var line = await _db.PayrollLines.FirstOrDefaultAsync(l => l.PayrollRunId == runId && l.EmployeeId == employeeId);
            var employee = await _db.Employees.FirstOrDefaultAsync(e => e.Id == employeeId && e.CompanyId == CompanyId);
            if (line == null || employee == null) return NotFound();
            return Ok(new { employee, run, payslip = line });
        }

        // Leave management remains part of HR; dates and employee ownership are validated server-side.
        [HttpGet("leave-requests")]
        public async Task<IActionResult> GetLeaveRequests()
        {
            var requests = await _db.LeaveRequests
                .Where(r => r.CompanyId == CompanyId)
                .OrderByDescending(r => r.CreatedAt)
                .Select(r => new { r.Id, r.EmployeeId, r.StartDate, r.EndDate, r.Days, r.LeaveType, r.Status, r.Reason, r.CreatedAt, r.UpdatedAt })
                .ToListAsync();
            return Ok(requests);
        }

        [HttpPost("leave-requests")]
        public async Task<IActionResult> CreateLeaveRequest([FromBody] CreateLeaveRequest request, CancellationToken ct)
        {
            if (request.EmployeeId == Guid.Empty || request.StartDate.Date == default ||
                request.EndDate.Date < request.StartDate.Date)
                return BadRequest(new { error = "A valid employee and leave date range are required." });
            var start = DateTime.SpecifyKind(request.StartDate.Date, DateTimeKind.Utc);
            var end = DateTime.SpecifyKind(request.EndDate.Date, DateTimeKind.Utc);
            var days = checked((end - start).Days + 1);
            if (days <= 0 || days > 366) return BadRequest(new { error = "Leave duration must be between 1 and 366 calendar days." });
            var leaveType = string.IsNullOrWhiteSpace(request.LeaveType) ? "Annual" : request.LeaveType.Trim();
            if (leaveType.Length > 40 || (request.Reason?.Length ?? 0) > 2000)
                return BadRequest(new { error = "Leave type or reason exceeds its permitted length." });

            try
            {
                var leave = await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireTransactionLockAsync($"employee-activity:{CompanyId:N}:{request.EmployeeId:N}", token);
                    var employee = await _db.Employees.FirstOrDefaultAsync(e => e.Id == request.EmployeeId && e.CompanyId == CompanyId && e.IsActive, token);
                    if (employee == null) throw new InvalidOperationException("Active employee not found in the current company.");
                    if (string.Equals(leaveType, "Annual", StringComparison.OrdinalIgnoreCase) && days > employee.LeaveDaysBalance)
                        throw new InvalidOperationException("The requested annual leave exceeds the employee's available balance.");
                    var overlaps = await _db.LeaveRequests.AnyAsync(r => r.CompanyId == CompanyId && r.EmployeeId == employee.Id &&
                        r.Status != WorkflowStatus.Rejected && r.Status != WorkflowStatus.Cancelled && r.StartDate <= end && r.EndDate >= start, token);
                    if (overlaps) throw new InvalidOperationException("This employee already has a pending or approved leave request overlapping these dates.");
                    var entity = new LeaveRequest
                    {
                        CompanyId = CompanyId, CreatedBy = UserId, EmployeeId = employee.Id, StartDate = start, EndDate = end,
                        Days = days, LeaveType = leaveType, Reason = request.Reason?.Trim()
                    };
                    _db.LeaveRequests.Add(entity);
                    await _db.SaveChangesAsync(token);
                    return entity;
                }, ct);
                return Ok(leave);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("leave-requests/{id:guid}/decision")]
        public async Task<IActionResult> DecideLeaveRequest(Guid id, [FromBody] DecideLeaveRequest decision, CancellationToken ct)
        {
            try
            {
                var result = await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireTransactionLockAsync($"leave-request:{CompanyId:N}:{id:N}", token);
                    var leave = await _db.LeaveRequests.FirstOrDefaultAsync(r => r.Id == id && r.CompanyId == CompanyId, token);
                    if (leave == null) throw new KeyNotFoundException("Leave request not found.");
                    if (leave.Status != WorkflowStatus.Pending) throw new InvalidOperationException("Only pending leave requests can be decided.");
                    if (leave.CreatedBy == UserId) throw new UnauthorizedAccessException("A requester cannot approve or reject their own leave request.");
                    await _db.AcquireTransactionLockAsync($"employee-activity:{CompanyId:N}:{leave.EmployeeId:N}", token);
                    var employee = await _db.Employees.FirstOrDefaultAsync(e => e.Id == leave.EmployeeId && e.CompanyId == CompanyId, token);
                    if (employee == null) throw new InvalidOperationException("The employee record for this leave request no longer exists.");
                    if (decision.Approve && string.Equals(leave.LeaveType, "Annual", StringComparison.OrdinalIgnoreCase))
                    {
                        if (employee.LeaveDaysBalance < leave.Days)
                            throw new InvalidOperationException("The employee's available annual leave balance has changed and is now insufficient.");
                        employee.LeaveDaysBalance -= leave.Days;
                    }
                    leave.Status = decision.Approve ? WorkflowStatus.Approved : WorkflowStatus.Rejected;
                    leave.UpdatedBy = UserId;
                    if (!string.IsNullOrWhiteSpace(decision.Reason))
                        leave.Reason = string.IsNullOrWhiteSpace(leave.Reason) ? decision.Reason.Trim() : $"{leave.Reason}\nDecision: {decision.Reason.Trim()}";
                    await _db.SaveChangesAsync(token);
                    return new { leave, employee.LeaveDaysBalance };
                }, ct);
                return Ok(result);
            }
            catch (KeyNotFoundException) { return NotFound(); }
            catch (UnauthorizedAccessException ex) { return StatusCode(403, new { error = ex.Message }); }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("leave-requests/{id:guid}/cancel")]
        public async Task<IActionResult> CancelLeaveRequest(Guid id, [FromBody] CancelLeaveRequest request, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Trim().Length > 1000)
                return BadRequest(new { error = "A cancellation reason of no more than 1,000 characters is required." });
            try
            {
                var result = await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireTransactionLockAsync($"leave-request:{CompanyId:N}:{id:N}", token);
                    var leave = await _db.LeaveRequests.FirstOrDefaultAsync(r => r.Id == id && r.CompanyId == CompanyId, token);
                    if (leave == null) throw new KeyNotFoundException("Leave request not found.");
                    if (leave.Status != WorkflowStatus.Pending && leave.Status != WorkflowStatus.Approved)
                        throw new InvalidOperationException("Only pending or approved leave requests can be cancelled.");
                    if (leave.Status == WorkflowStatus.Approved && (leave.UpdatedBy == UserId || leave.CreatedBy == UserId))
                        throw new UnauthorizedAccessException("Neither the requester nor the approver may unilaterally reverse an approved leave request; an independent reviewer is required.");
                    await _db.AcquireTransactionLockAsync($"employee-activity:{CompanyId:N}:{leave.EmployeeId:N}", token);
                    var employee = await _db.Employees.FirstOrDefaultAsync(e => e.Id == leave.EmployeeId && e.CompanyId == CompanyId, token);
                    if (employee == null) throw new InvalidOperationException("The employee record for this leave request no longer exists.");
                    if (leave.Status == WorkflowStatus.Approved && string.Equals(leave.LeaveType, "Annual", StringComparison.OrdinalIgnoreCase))
                        employee.LeaveDaysBalance = checked(employee.LeaveDaysBalance + leave.Days);
                    leave.Status = WorkflowStatus.Cancelled;
                    leave.UpdatedBy = UserId;
                    leave.Reason = string.IsNullOrWhiteSpace(leave.Reason) ? $"Cancelled: {request.Reason.Trim()}" : $"{leave.Reason}\nCancelled: {request.Reason.Trim()}";
                    await _db.SaveChangesAsync(token);
                    return new { leave, employee.LeaveDaysBalance };
                }, ct);
                return Ok(result);
            }
            catch (KeyNotFoundException) { return NotFound(); }
            catch (UnauthorizedAccessException ex) { return StatusCode(403, new { error = ex.Message }); }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }
    }
}
