using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services
{
    public record RunPayrollResult(PayrollRun Run, List<PayrollLine> Lines);

    /// <summary>
    /// Implements PRD Module 8 (Payroll & HR): per-employee gross-to-net calculation using ZIMRA
    /// PAYE tax bands stored in the database (config-driven, no redeploy needed for annual budget
    /// changes), NSSA (4.5% employee / 4.5% employer, subject to the currency-specific insurable ceiling), and the
    /// AIDS Levy (3% of PAYE). Auto-posts the payroll run to the GL on approval.
    /// </summary>
    public class PayrollService
    {
        private readonly ApexErpDbContext _db;
        private readonly GlPostingService _gl;

        // Statutory contributions must come from an approved, effective-dated jurisdiction pack.
        // No hard-coded rate or foreign-currency ceiling is used as a fallback.

        public PayrollService(ApexErpDbContext db, GlPostingService gl)
        {
            _db = db;
            _gl = gl;
        }

        /// <summary>Calculates PAYE for a given monthly gross using the effective ZIMRA tax bands
        /// (cumulative "deduct" tax-table technique: tax = gross * marginalRate - deduct).</summary>
        public async Task<decimal> CalculatePayeAsync(Guid companyId, decimal monthlyGross, DateTime asOf, string? currency = null, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(currency))
                currency = await _db.Companies.IgnoreQueryFilters().Where(c => c.Id == companyId && _db.CurrentCompanyId == companyId)
                    .Select(c => c.FunctionalCurrency).SingleOrDefaultAsync(ct);
            currency = JournalValidator.NormaliseCurrency(currency)
                ?? throw new InvalidOperationException("A valid company functional or requested PAYE currency is required.");
            var bands = await _db.PayeTaxBands
                .Where(b => b.CompanyId == companyId && b.Currency == currency && b.EffectiveFrom <= asOf && (b.EffectiveTo == null || b.EffectiveTo >= asOf))
                .OrderBy(b => b.LowerBound)
                .ToListAsync(ct);

            if (!bands.Any())
                throw new InvalidOperationException("No PAYE tax bands configured for this company/period. Configure ZW Tax Compliance > PAYE Tables first.");

            var scheduleVersions = bands.Select(b => (From: b.EffectiveFrom.Date, To: b.EffectiveTo?.Date))
                .Distinct().ToList();
            if (scheduleVersions.Count != 1)
                throw new InvalidOperationException(
                    $"Multiple approved PAYE band schedules overlap for {currency} on {asOf:yyyy-MM-dd}. Correct the effective-dated tax table before calculating payroll.");

            var orderedBands = bands.OrderBy(b => b.LowerBound).ToList();
            if (orderedBands[0].LowerBound != 0m ||
                orderedBands.Any(b => b.Rate is < 0m or > 1m || b.Deduct < 0m ||
                    (b.UpperBound.HasValue && b.UpperBound.Value <= b.LowerBound)) ||
                orderedBands[^1].UpperBound.HasValue)
                throw new InvalidOperationException(
                    $"The active {currency} PAYE band schedule is incomplete or invalid. It must start at zero, contain valid non-overlapping bands and end with an open upper bound.");

            for (var index = 1; index < orderedBands.Count; index++)
            {
                var previous = orderedBands[index - 1];
                if (!previous.UpperBound.HasValue ||
                    orderedBands[index].LowerBound <= previous.UpperBound.Value)
                    throw new InvalidOperationException(
                        $"The active {currency} PAYE band schedule contains overlapping or unbounded intermediate bands.");
            }

            var band = orderedBands.LastOrDefault(b => monthlyGross >= b.LowerBound) ?? orderedBands.First();
            if (band.UpperBound.HasValue && monthlyGross > band.UpperBound.Value)
                throw new InvalidOperationException(
                    $"The active {currency} PAYE band schedule has no bracket covering gross pay of {monthlyGross}. Correct the tax table before calculating payroll.");
            var paye = (monthlyGross * band.Rate) - band.Deduct;
            return Math.Max(0m, JournalValidator.Round(paye));
        }

        // Statutory rates are effective-dated, approved configuration (StatutoryRate rows).
        // Payroll execution fails closed when the required currency-specific rate is not configured.
        private static StatutoryRate? Pick(IReadOnlyList<StatutoryRate>? rates, string code, string currency) =>
            rates?.Where(r => r.Code == code && string.Equals(r.Currency, currency, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(r => r.EffectiveFrom).FirstOrDefault();

        public decimal CalculateNssaEmployee(decimal monthlyGross, IReadOnlyList<StatutoryRate>? rates = null, string? currency = null)
        {
            currency = JournalValidator.NormaliseCurrency(currency)
                ?? throw new InvalidOperationException("A valid NSSA employee currency is required.");
            var r = Pick(rates, "NSSA_EMPLOYEE", currency)
                ?? throw new InvalidOperationException($"No approved NSSA employee rate and insurable ceiling are configured for {currency}.");
            var insurable = r.Ceiling.HasValue ? Math.Min(monthlyGross, r.Ceiling.Value) : monthlyGross;
            return JournalValidator.Round(insurable * r.RatePct / 100m);
        }

        public decimal CalculateNssaEmployer(decimal monthlyGross, IReadOnlyList<StatutoryRate>? rates = null, string? currency = null)
        {
            currency = JournalValidator.NormaliseCurrency(currency)
                ?? throw new InvalidOperationException("A valid NSSA employer currency is required.");
            var r = Pick(rates, "NSSA_EMPLOYER", currency)
                ?? throw new InvalidOperationException($"No approved NSSA employer rate and insurable ceiling are configured for {currency}.");
            var insurable = r.Ceiling.HasValue ? Math.Min(monthlyGross, r.Ceiling.Value) : monthlyGross;
            return JournalValidator.Round(insurable * r.RatePct / 100m);
        }

        public decimal CalculateAidsLevy(decimal paye, IReadOnlyList<StatutoryRate>? rates = null, string? currency = null)
        {
            currency = JournalValidator.NormaliseCurrency(currency)
                ?? throw new InvalidOperationException("A valid AIDS Levy currency is required.");
            var r = Pick(rates, "AIDS_LEVY", currency)
                ?? throw new InvalidOperationException($"No approved AIDS Levy rate is configured for {currency}.");
            return JournalValidator.Round(paye * r.RatePct / 100m);
        }

        /// <summary>
        /// Runs payroll for every active employee for the given month/year, computing gross-to-net
        /// per employee. Does NOT post to GL (draft state) -- posting happens on ApproveAndPostAsync,
        /// matching the PRD's draft -> approved -> posted workflow.
        /// </summary>
        public async Task<RunPayrollResult> RunAsync(Guid companyId, int month, int year,
            Dictionary<Guid, decimal>? allowancesByEmployee = null, string? currency = null, CancellationToken ct = default)
        {
            if (month is < 1 or > 12 || year is < 2000 or > 2200)
                throw new InvalidOperationException("A valid payroll month and year are required.");
            if (allowancesByEmployee?.Any(x => x.Value < 0m) == true)
                throw new InvalidOperationException("Employee allowances cannot be negative.");

            return await _db.InTransactionAsync(async token =>
            {
                // Resolve an omitted payroll currency from the current company configuration
                // only after acquiring the same lock used by currency-change protection.
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                var selectedCurrency = string.IsNullOrWhiteSpace(currency)
                    ? await _db.Companies.IgnoreQueryFilters().Where(c => c.Id == companyId && _db.CurrentCompanyId == companyId)
                        .Select(c => c.FunctionalCurrency).SingleOrDefaultAsync(token)
                    : currency;
                var payrollCurrency = JournalValidator.NormaliseCurrency(selectedCurrency)
                    ?? throw new InvalidOperationException("A valid company functional or requested payroll currency is required.");
                await _db.AcquireTransactionLockAsync(
                    $"payroll-run-period:{companyId:N}:{year}:{month:D2}:{payrollCurrency}", token);
                var already = await _db.PayrollRuns.AnyAsync(
                    p => p.CompanyId == companyId && p.PeriodMonth == month &&
                        p.PeriodYear == year && p.Currency == payrollCurrency, token);
                if (already)
                    throw new InvalidOperationException($"A {payrollCurrency} payroll run for {month}/{year} already exists.");

                var run = new PayrollRun
                {
                    CompanyId = companyId, PeriodMonth = month, PeriodYear = year,
                    Currency = payrollCurrency, Status = PayrollRunStatus.Draft
                };
                var lines = await BuildLinesAsync(companyId, run.Id, month, year,
                    allowancesByEmployee, payrollCurrency, token);
                run.Lines = lines;
                _db.PayrollRuns.Add(run);
                await _db.SaveChangesAsync(token);
                return new RunPayrollResult(run, lines);
            }, ct);
        }

        public async Task<RunPayrollResult> RecalculateDraftAsync(Guid companyId, Guid payrollRunId,
            Dictionary<Guid, decimal>? allowancesByEmployee, Guid userId, CancellationToken ct = default)
        {
            if (companyId == Guid.Empty || payrollRunId == Guid.Empty || userId == Guid.Empty)
                throw new InvalidOperationException("Company, payroll run and acting user are required.");
            if (allowancesByEmployee?.Any(x => x.Value < 0m) == true)
                throw new InvalidOperationException("Employee allowances cannot be negative.");

            return await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync($"payroll-run:{companyId:N}:{payrollRunId:N}", token);
                var run = await _db.PayrollRuns.Include(x => x.Lines)
                    .FirstOrDefaultAsync(x => x.Id == payrollRunId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Payroll run not found.");
                if (run.Status != PayrollRunStatus.Draft)
                    throw new InvalidOperationException("Only a draft payroll run can be recalculated.");
                var lines = await BuildLinesAsync(companyId, run.Id, run.PeriodMonth, run.PeriodYear,
                    allowancesByEmployee, run.Currency, token);
                _db.PayrollLines.RemoveRange(run.Lines);
                run.Lines = lines;
                run.UpdatedBy = userId;
                _db.PayrollLines.AddRange(lines);
                await _db.SaveChangesAsync(token);
                return new RunPayrollResult(run, lines);
            }, ct);
        }

        private async Task<List<PayrollLine>> BuildLinesAsync(Guid companyId, Guid runId, int month, int year,
            Dictionary<Guid, decimal>? allowancesByEmployee, string currency, CancellationToken ct)
        {
            var asOf = new DateTime(year, month, DateTime.DaysInMonth(year, month), 23, 59, 59, DateTimeKind.Utc);
            var employees = await _db.Employees.Where(e => e.CompanyId == companyId && e.IsActive &&
                e.StartDate <= asOf && e.Currency.ToUpper() == currency).OrderBy(e => e.EmployeeNo).ToListAsync(ct);
            if (employees.Count == 0)
                throw new InvalidOperationException($"No active employees with an effective start date are configured for payroll currency {currency}.");
            var departmentIds = employees.Where(x => x.DepartmentId.HasValue)
                .Select(x => x.DepartmentId!.Value).Distinct().ToList();
            var departments = await _db.Departments.Where(x =>
                x.CompanyId == companyId && x.IsActive && departmentIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, ct);
            var projectIds = departments.Values.Where(x => x.ProjectId.HasValue)
                .Select(x => x.ProjectId!.Value).Distinct().ToList();
            var projects = await _db.Projects.Where(x => x.CompanyId == companyId &&
                (x.Status == ProjectStatus.Planning || x.Status == ProjectStatus.Active) &&
                projectIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
            if (projectIds.Any(id => !projects.ContainsKey(id)))
                throw new InvalidOperationException("Every project-linked payroll department must reference a planning/active project in this company.");
            var payrollPeriodEnd = new DateTime(year, month, DateTime.DaysInMonth(year, month));
            foreach (var department in departments.Values.Where(x => x.ProjectId.HasValue))
            {
                var project = projects[department.ProjectId!.Value];
                if (payrollPeriodEnd < project.StartDate.Date ||
                    (project.EndDate.HasValue && payrollPeriodEnd > project.EndDate.Value.Date))
                    throw new InvalidOperationException($"Department project {project.ProjectNo} is not active through the payroll period end.");
                if (project.CostCentreId.HasValue && project.CostCentreId != department.CostCentreId)
                    throw new InvalidOperationException($"Department cost centre must match project {project.ProjectNo}.");
                if (project.GrantId.HasValue && project.GrantId != department.GrantId)
                    throw new InvalidOperationException($"Department grant must match project {project.ProjectNo}.");
            }
            var company = await _db.Companies.IgnoreQueryFilters().FirstAsync(x => x.Id == companyId && _db.CurrentCompanyId == companyId, ct);
            var companyIsPublicSector = company.IsPublicSectorEntity;
            var financialYear = FiscalCalendar.FiscalYearStart(
                new DateTime(year, month, DateTime.DaysInMonth(year, month)), company.FiscalYearStartMonth).Year;
            if (employees.Any(e => e.DepartmentId.HasValue && !departments.ContainsKey(e.DepartmentId.Value)))
                throw new InvalidOperationException("Every assigned employee department must remain active and belong to this company during payroll calculation.");
            if (companyIsPublicSector && employees.Any(e => !e.DepartmentId.HasValue ||
                !departments.TryGetValue(e.DepartmentId.Value, out var department) || !department.FundCentreId.HasValue))
                throw new InvalidOperationException("Public-sector payroll requires every employee to be assigned to an active department with an approved fund centre before payroll can be calculated.");

            var dimensionIds = departments.Values.ToList();
            var costCentreIds = dimensionIds.Where(x => x.CostCentreId.HasValue).Select(x => x.CostCentreId!.Value).Distinct().ToList();
            var fundCentreIds = dimensionIds.Where(x => x.FundCentreId.HasValue).Select(x => x.FundCentreId!.Value).Distinct().ToList();
            var grantIds = dimensionIds.Where(x => x.GrantId.HasValue).Select(x => x.GrantId!.Value).Distinct().ToList();
            if (costCentreIds.Count > 0 && await _db.CostCentres.CountAsync(x => x.CompanyId == companyId && x.IsActive && costCentreIds.Contains(x.Id), ct) != costCentreIds.Count)
                throw new InvalidOperationException("A payroll department references a cost centre that is inactive or outside this company.");
            if (fundCentreIds.Count > 0 && await _db.FundCentres.CountAsync(x => x.CompanyId == companyId && !x.IsClosed && fundCentreIds.Contains(x.Id), ct) != fundCentreIds.Count)
                throw new InvalidOperationException("A payroll department references a closed or foreign fund centre.");
            if (fundCentreIds.Count > 0 && await _db.FundCentres.CountAsync(x =>
                x.CompanyId == companyId && x.FinancialYear == financialYear && fundCentreIds.Contains(x.Id), ct) != fundCentreIds.Count)
                throw new InvalidOperationException("A payroll department fund centre must belong to the payroll financial year.");
            if (grantIds.Count > 0 && await _db.Grants.CountAsync(x => x.CompanyId == companyId && grantIds.Contains(x.Id), ct) != grantIds.Count)
                throw new InvalidOperationException("A payroll department references a grant outside this company.");

            var rates = await _db.StatutoryRates
                .Where(r => r.CompanyId == companyId && r.Currency == currency && r.ApprovedBy != null &&
                    r.EffectiveFrom <= asOf && (r.EffectiveTo == null || r.EffectiveTo >= asOf))
                .ToListAsync(ct);
            var overlappingRates = rates.GroupBy(r => r.Code, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1).Select(group => group.Key).OrderBy(code => code).ToList();
            if (overlappingRates.Count > 0)
                throw new InvalidOperationException(
                    $"Payroll cannot calculate because multiple approved {currency} statutory rates overlap on {asOf:yyyy-MM-dd}: {string.Join(", ", overlappingRates)}. Correct the effective-dated rate history before recalculating.");

            var lines = new List<PayrollLine>();
            foreach (var employee in employees)
            {
                var allowances = allowancesByEmployee != null && allowancesByEmployee.TryGetValue(employee.Id, out var amount) ? amount : 0m;
                if (employee.BasicSalary < 0m || employee.BasicSalary + allowances < 0m)
                    throw new InvalidOperationException($"Employee {employee.EmployeeNo} has an invalid payroll amount.");
                var gross = employee.BasicSalary + allowances;
                var paye = await CalculatePayeAsync(companyId, gross, asOf, currency, ct);
                var nssaEmployee = CalculateNssaEmployee(gross, rates, currency);
                var nssaEmployer = CalculateNssaEmployer(gross, rates, currency);
                var aidsLevy = CalculateAidsLevy(paye, rates, currency);
                var net = gross - paye - nssaEmployee - aidsLevy;
                if (net < 0m)
                    throw new InvalidOperationException($"Statutory deductions exceed gross pay for employee {employee.EmployeeNo}.");
                var department = employee.DepartmentId.HasValue
                    ? departments.GetValueOrDefault(employee.DepartmentId.Value) : null;
                var project = department?.ProjectId.HasValue == true
                    ? projects.GetValueOrDefault(department.ProjectId.Value) : null;
                lines.Add(new PayrollLine
                {
                    PayrollRunId = runId, EmployeeId = employee.Id, BasicPay = employee.BasicSalary,
                    Allowances = allowances, GrossPay = gross, Paye = paye, NssaEmployee = nssaEmployee,
                    NssaEmployer = nssaEmployer, AidsLevy = aidsLevy, NetPay = JournalValidator.Round(net),
                    CostCentreId = project?.CostCentreId ?? department?.CostCentreId,
                    FundCentreId = department?.FundCentreId,
                    GrantId = project?.GrantId ?? department?.GrantId,
                    ProjectId = project?.Id
                });
            }
            if (allowancesByEmployee != null && allowancesByEmployee.Keys.Any(id => employees.All(e => e.Id != id)))
                throw new InvalidOperationException("Allowances may only be supplied for active employees in this company and payroll currency.");
            return lines;
        }

        /// <summary>Approves the run and posts a single consolidated journal entry:
        /// Dr Salaries Expense (gross); Cr PAYE Payable, Cr NSSA Payable (employee+employer),
        /// Cr AIDS Levy Payable, Cr Net Salaries Payable. Employer NSSA is also expensed.</summary>
        public async Task<PayrollRun> ApproveAndPostAsync(Guid companyId, Guid payrollRunId, Guid approvedByUserId,
            Guid salariesExpenseAccountId, Guid nssaEmployerExpenseAccountId, Guid payeControlAccountId,
            Guid nssaControlAccountId, Guid aidsLevyControlAccountId, Guid netPayControlAccountId,
            CancellationToken ct = default)
        {
            if (companyId == Guid.Empty || payrollRunId == Guid.Empty || approvedByUserId == Guid.Empty)
                throw new InvalidOperationException("Company, payroll run and approving user are required.");

            return await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync($"payroll-run:{companyId:N}:{payrollRunId:N}", token);
                var run = await _db.PayrollRuns.Include(r => r.Lines)
                    .FirstOrDefaultAsync(r => r.Id == payrollRunId && r.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Payroll run not found.");

                if (run.Status != PayrollRunStatus.Draft)
                    throw new InvalidOperationException("Only draft payroll runs can be approved and posted.");

                // A draft is a snapshot, not permission to post stale payroll inputs. Rebuild
                // under the same company-configuration lock and compare every employee amount
                // and allocation before posting; changed salary, rates, bands or dimensions
                // require an explicit recalculation and fresh approval.
                var allowances = run.Lines.ToDictionary(line => line.EmployeeId, line => line.Allowances);
                var recalculatedLines = await BuildLinesAsync(companyId, run.Id, run.PeriodMonth,
                    run.PeriodYear, allowances, run.Currency, token);
                var savedLines = run.Lines.ToDictionary(line => line.EmployeeId);
                var payrollInputsChanged = recalculatedLines.Count != run.Lines.Count ||
                    recalculatedLines.Any(current =>
                    {
                        if (!savedLines.TryGetValue(current.EmployeeId, out var saved)) return true;
                        return saved.BasicPay != current.BasicPay ||
                            saved.Allowances != current.Allowances ||
                            saved.GrossPay != current.GrossPay ||
                            saved.Paye != current.Paye ||
                            saved.NssaEmployee != current.NssaEmployee ||
                            saved.NssaEmployer != current.NssaEmployer ||
                            saved.AidsLevy != current.AidsLevy ||
                            saved.OtherDeductions != current.OtherDeductions ||
                            saved.NetPay != current.NetPay ||
                            saved.CostCentreId != current.CostCentreId ||
                            saved.FundCentreId != current.FundCentreId ||
                            saved.GrantId != current.GrantId ||
                            saved.ProjectId != current.ProjectId;
                    });
                if (payrollInputsChanged)
                    throw new InvalidOperationException(
                        "Payroll inputs or effective-dated statutory rates changed after this draft was calculated. Recalculate the draft and obtain fresh approval before posting.");

                var entryDate = new DateTime(run.PeriodYear, run.PeriodMonth,
                    DateTime.DaysInMonth(run.PeriodYear, run.PeriodMonth));
                var company = await _db.Companies.FirstOrDefaultAsync(c => c.Id == companyId, token)
                    ?? throw new InvalidOperationException("Company not found.");
                if (company.IsPublicSectorEntity && run.Lines.Any(x => !x.FundCentreId.HasValue))
                    throw new InvalidOperationException("Public-sector payroll posting requires every payroll line to carry its approved fund-centre dimension.");
                var lineCostCentreIds = run.Lines.Where(x => x.CostCentreId.HasValue).Select(x => x.CostCentreId!.Value).Distinct().ToList();
                var lineFundCentreIds = run.Lines.Where(x => x.FundCentreId.HasValue).Select(x => x.FundCentreId!.Value).Distinct().ToList();
                var lineGrantIds = run.Lines.Where(x => x.GrantId.HasValue).Select(x => x.GrantId!.Value).Distinct().ToList();
                var lineProjectIds = run.Lines.Where(x => x.ProjectId.HasValue).Select(x => x.ProjectId!.Value).Distinct().ToList();
                if (lineCostCentreIds.Count > 0 && await _db.CostCentres.CountAsync(x =>
                    x.CompanyId == companyId && x.IsActive && lineCostCentreIds.Contains(x.Id), token) != lineCostCentreIds.Count)
                    throw new InvalidOperationException("Payroll cost-centre dimensions changed or became inactive after calculation; recalculate the draft.");
                if (lineFundCentreIds.Count > 0 && await _db.FundCentres.CountAsync(x =>
                    x.CompanyId == companyId && !x.IsClosed && lineFundCentreIds.Contains(x.Id), token) != lineFundCentreIds.Count)
                    throw new InvalidOperationException("Payroll fund-centre dimensions changed or closed after calculation; recalculate the draft.");
                if (lineGrantIds.Count > 0 && await _db.Grants.CountAsync(x =>
                    x.CompanyId == companyId && lineGrantIds.Contains(x.Id), token) != lineGrantIds.Count)
                    throw new InvalidOperationException("Payroll grant dimensions changed or became unavailable after calculation; recalculate the draft.");
                if (lineProjectIds.Count > 0 && await _db.Projects.CountAsync(x =>
                    x.CompanyId == companyId && (x.Status == ProjectStatus.Planning || x.Status == ProjectStatus.Active) &&
                    lineProjectIds.Contains(x.Id), token) != lineProjectIds.Count)
                    throw new InvalidOperationException("Payroll project dimensions changed or became inactive after calculation; recalculate the draft.");

                var functionalCurrency = company.FunctionalCurrency.Trim().ToUpperInvariant();
                var fxRate = 1m;
                if (!string.Equals(run.Currency, functionalCurrency, StringComparison.OrdinalIgnoreCase))
                {
                    var configuredMaxAge = await _db.CompanySettings
                        .Where(setting => setting.CompanyId == companyId && setting.Key == "gl.fx.rateMaxAgeDays")
                        .Select(setting => setting.Value).SingleOrDefaultAsync(token);
                    var maxAgeDays = ExchangeRateResolver.ResolveMaximumAgeDays(configuredMaxAge);
                    var rates = await _db.ExchangeRates.Where(rate => rate.CompanyId == companyId &&
                        rate.RateDate <= entryDate.Date && rate.RateDate >= entryDate.Date.AddDays(-maxAgeDays) &&
                        rate.Rate > 0m &&
                        ((rate.FromCurrency.ToUpper() == run.Currency.ToUpper() &&
                          rate.ToCurrency.ToUpper() == functionalCurrency) ||
                         (rate.FromCurrency.ToUpper() == functionalCurrency &&
                          rate.ToCurrency.ToUpper() == run.Currency.ToUpper())))
                        .ToListAsync(token);
                    var selectedRate = ExchangeRateResolver.SelectEffectiveRate(
                        rates.Where(rate => rate.FromCurrency.Equals(run.Currency, StringComparison.OrdinalIgnoreCase)),
                        rates.Where(rate => rate.FromCurrency.Equals(functionalCurrency, StringComparison.OrdinalIgnoreCase)),
                        entryDate.Date);
                    if (selectedRate == null)
                        throw new InvalidOperationException($"No approved payroll exchange rate is configured from {run.Currency} to {functionalCurrency} within {maxAgeDays} days of {entryDate:yyyy-MM-dd}.");
                    fxRate = selectedRate.IsInverse ? 1m / selectedRate.Rate.Rate : selectedRate.Rate.Rate;
                }

                var glLines = new List<GlLineRequest>();
                foreach (var dimension in run.Lines.GroupBy(line => new
                    { line.CostCentreId, line.FundCentreId, line.GrantId, line.ProjectId }))
                {
                    var gross = dimension.Sum(line => line.GrossPay);
                    var employerNssa = dimension.Sum(line => line.NssaEmployer);
                    var paye = dimension.Sum(line => line.Paye);
                    var employeeNssa = dimension.Sum(line => line.NssaEmployee);
                    var aidsLevy = dimension.Sum(line => line.AidsLevy);
                    var net = dimension.Sum(line => line.NetPay);
                    glLines.Add(new GlLineRequest(salariesExpenseAccountId, gross, 0m, run.Currency,
                        fxRate, dimension.Key.CostCentreId, "Gross salaries expense",
                        dimension.Key.FundCentreId, dimension.Key.GrantId, ProjectId: dimension.Key.ProjectId));
                    glLines.Add(new GlLineRequest(nssaEmployerExpenseAccountId, employerNssa, 0m, run.Currency,
                        fxRate, dimension.Key.CostCentreId, "NSSA employer contribution expense",
                        dimension.Key.FundCentreId, dimension.Key.GrantId, ProjectId: dimension.Key.ProjectId));
                    glLines.Add(new GlLineRequest(payeControlAccountId, 0m, paye, run.Currency,
                        fxRate, dimension.Key.CostCentreId, "PAYE payable to ZIMRA",
                        dimension.Key.FundCentreId, dimension.Key.GrantId));
                    glLines.Add(new GlLineRequest(nssaControlAccountId, 0m, employeeNssa + employerNssa, run.Currency,
                        fxRate, dimension.Key.CostCentreId, "NSSA payable (employee + employer)",
                        dimension.Key.FundCentreId, dimension.Key.GrantId));
                    glLines.Add(new GlLineRequest(aidsLevyControlAccountId, 0m, aidsLevy, run.Currency,
                        fxRate, dimension.Key.CostCentreId, "AIDS Levy payable",
                        dimension.Key.FundCentreId, dimension.Key.GrantId));
                    glLines.Add(new GlLineRequest(netPayControlAccountId, 0m, net, run.Currency,
                        fxRate, dimension.Key.CostCentreId, "Net salaries payable to employees",
                        dimension.Key.FundCentreId, dimension.Key.GrantId));
                }

                // GL journal and payroll state commit together. Nested PostAsync joins this transaction.
                var je = await _gl.PostAsync(companyId, entryDate, JournalSource.Payroll,
                    $"Payroll {run.PeriodMonth}/{run.PeriodYear} {run.Currency}",
                    $"PAYROLL-{run.PeriodYear}{run.PeriodMonth:D2}-{run.Currency}", glLines, token, approvedByUserId);
                run.JournalEntryId = je.Id;
                run.Status = PayrollRunStatus.Posted;
                run.ApprovedBy = approvedByUserId;
                run.ApprovedAt = DateTime.UtcNow;
                await _db.SaveChangesAsync(token);
                return run;
            }, ct);
        }
    }
}
