using ApexERP.Application.Security;
using ApexERP.API.Authorization;
using ApexERP.Application.Services;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.API.Controllers
{
    public record RunPayrollRequest(int Month, int Year, Dictionary<Guid, decimal>? Allowances, string Currency = "USD");
    public record ApprovePayrollRequest(Guid SalariesExpenseAccountId, Guid NssaEmployerExpenseAccountId,
        Guid PayeControlAccountId, Guid NssaControlAccountId, Guid AidsLevyControlAccountId, Guid NetPayControlAccountId);

    [Route("api/v1/payroll")]
    public class PayrollController : ApiControllerBase
    {
        private readonly ApexErpDbContext _db;
        private readonly PayrollService _payroll;

        public PayrollController(ApexErpDbContext db, PayrollService payroll)
        {
            _db = db;
            _payroll = payroll;
        }

        [HttpGet("departments")]
        public async Task<IActionResult> GetDepartments() => Ok(await _db.Departments.Where(d => d.CompanyId == CompanyId).ToListAsync());

        [HttpPost("departments")]
        public async Task<IActionResult> CreateDepartment([FromBody] Department d, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(d.Name)) return BadRequest(new { error = "Department name is required." });
            var name = d.Name.Trim();
            if (await _db.Departments.AnyAsync(x => x.CompanyId == CompanyId && x.Name == name, ct))
                return Conflict(new { error = "A department with this name already exists." });
            if (d.CostCentreId.HasValue && !await _db.CostCentres.AnyAsync(x => x.Id == d.CostCentreId && x.CompanyId == CompanyId, ct))
                return BadRequest(new { error = "The cost centre must belong to this company." });
            d.Id = Guid.NewGuid(); d.CompanyId = CompanyId; d.Name = name;
            _db.Departments.Add(d); await _db.SaveChangesAsync(ct); return Ok(d);
        }

        [HttpGet("employees")]
        public async Task<IActionResult> GetEmployees() => Ok(await _db.Employees.Where(e => e.CompanyId == CompanyId).ToListAsync());

        [HttpPost("employees")]
        public async Task<IActionResult> CreateEmployee([FromBody] Employee e, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(e.EmployeeNo) || string.IsNullOrWhiteSpace(e.FirstName) ||
                string.IsNullOrWhiteSpace(e.LastName) || e.StartDate == default || e.BasicSalary < 0m ||
                string.IsNullOrWhiteSpace(e.Currency))
                return BadRequest(new { error = "Employee number, names, start date, currency and a non-negative salary are required." });
            var employeeNo = e.EmployeeNo.Trim();
            var currency = e.Currency.Trim().ToUpperInvariant();
            if (await _db.Employees.AnyAsync(x => x.CompanyId == CompanyId && x.EmployeeNo == employeeNo, ct))
                return Conflict(new { error = "The employee number already exists in this company." });
            if (e.DepartmentId.HasValue && !await _db.Departments.AnyAsync(x => x.Id == e.DepartmentId && x.CompanyId == CompanyId && x.IsActive, ct))
                return BadRequest(new { error = "The department must be active and belong to this company." });
            e.Id = Guid.NewGuid(); e.CompanyId = CompanyId; e.EmployeeNo = employeeNo; e.Currency = currency;
            e.FirstName = e.FirstName.Trim(); e.LastName = e.LastName.Trim(); e.Position = e.Position?.Trim();
            _db.Employees.Add(e); await _db.SaveChangesAsync(ct); return Ok(e);
        }

        [HttpGet("paye-bands")]
        public async Task<IActionResult> GetPayeBands() =>
            Ok(await _db.PayeTaxBands.Where(b => b.CompanyId == CompanyId).OrderBy(b => b.LowerBound).ToListAsync());

        [HttpPost("paye-bands")]
        [HasPermission(Permissions.PayrollConfigManage)]
        public async Task<IActionResult> CreatePayeBand([FromBody] PayeTaxBand b)
        {
            b.CompanyId = CompanyId;
            _db.PayeTaxBands.Add(b);
            await _db.SaveChangesAsync();
            return Ok(b);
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

        /// <summary>Runs payroll for every active employee: PAYE via ZIMRA tax bands, NSSA 3%/3%,
        /// AIDS Levy 3% of PAYE. Target: completes well within the PRD's 60-second/500-employee SLA.</summary>
        [HttpPost("run")]
        public async Task<IActionResult> RunPayroll(RunPayrollRequest req)
        {
            try
            {
                if (req.Month is < 1 or > 12 || req.Year is < 2000 or > 2200 ||
                    string.IsNullOrWhiteSpace(req.Currency) ||
                    (req.Allowances?.Any(x => x.Value < 0m) ?? false))
                    return BadRequest(new { error = "Select a valid payroll period, currency and non-negative employee allowances." });
                var currency = req.Currency.Trim().ToUpperInvariant();
                var result = await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireTransactionLockAsync($"payroll-run:{CompanyId:N}:{req.Year}:{req.Month}:{currency}", token);
                    return await _payroll.RunAsync(CompanyId, req.Month, req.Year, req.Allowances, currency, token);
                });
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
                    return await _payroll.ApproveAndPostAsync(CompanyId, id, UserId, req.SalariesExpenseAccountId,
                        req.NssaEmployerExpenseAccountId, req.PayeControlAccountId, req.NssaControlAccountId,
                        req.AidsLevyControlAccountId, req.NetPayControlAccountId, token);
                });
                return Ok(run);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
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
    }
}
