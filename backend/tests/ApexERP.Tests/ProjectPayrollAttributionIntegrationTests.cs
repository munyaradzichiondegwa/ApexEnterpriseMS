using ApexERP.Domain.Common;
using ApexERP.Application.Services;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class ProjectPayrollAttributionIntegrationTests
{
    [PostgresFact]
    public async Task Payroll_wip_allocation_rejects_a_payroll_line_already_attributed_to_another_project()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var employeeId = Guid.NewGuid();
        var sourceProjectId = Guid.NewGuid();
        var targetProjectId = Guid.NewGuid();
        var managerId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var preparerId = Guid.NewGuid();
        var approverId = Guid.NewGuid();
        var allocatorId = Guid.NewGuid();
        var payrollRunId = Guid.NewGuid();
        var payrollJournalId = Guid.NewGuid();
        var payrollLineId = Guid.NewGuid();
        var timesheetId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var salaryExpenseId = Guid.NewGuid();
        var payrollControlId = Guid.NewGuid();
        var wipAccountId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId,
                Name = "Project payroll attribution tenant"
            });
            seed.Companies.Add(new Company
            {
                Id = companyId,
                TenantId = tenantId,
                Name = "Project payroll attribution company",
                BaseCurrency = "USD",
                FunctionalCurrency = "USD"
            });
            seed.Roles.Add(new Role
            {
                Id = roleId,
                CompanyId = companyId,
                Name = "Project Manager"
            });
            seed.Users.Add(new User
            {
                Id = managerId,
                CompanyId = companyId,
                Email = "project-payroll-manager@example.test",
                PasswordHash = "test-hash",
                RoleId = roleId,
                FirstName = "Project",
                LastName = "Manager"
            });
            seed.Employees.Add(new Employee
            {
                Id = employeeId,
                CompanyId = companyId,
                EmployeeNo = "EMP-PROJECT-ATTR",
                FirstName = "Payroll",
                LastName = "Worker",
                StartDate = new DateTime(2026, 1, 1),
                BasicSalary = 1000m,
                Currency = "USD"
            });
            seed.Projects.AddRange(
                new Project
                {
                    Id = sourceProjectId,
                    CompanyId = companyId,
                    ProjectNo = "PRJ-SOURCE",
                    Name = "Existing payroll attribution",
                    ManagerId = managerId,
                    StartDate = new DateTime(2026, 1, 1),
                    EndDate = new DateTime(2026, 12, 31),
                    Budget = 5000m,
                    Status = ProjectStatus.Active
                },
                new Project
                {
                    Id = targetProjectId,
                    CompanyId = companyId,
                    ProjectNo = "PRJ-TARGET",
                    Name = "Requested WIP project",
                    ManagerId = managerId,
                    StartDate = new DateTime(2026, 1, 1),
                    EndDate = new DateTime(2026, 12, 31),
                    Budget = 5000m,
                    Status = ProjectStatus.Active
                });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId,
                CompanyId = companyId,
                Year = 2026,
                PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1),
                EndDate = new DateTime(2026, 12, 31),
                Status = PeriodStatus.Open
            });
            seed.GlAccounts.AddRange(
                new GlAccount
                {
                    Id = salaryExpenseId,
                    CompanyId = companyId,
                    Code = "6100",
                    Name = "Salaries expense",
                    Type = GlAccountType.Expense,
                    Currency = "USD",
                    IsActive = true,
                    IsPostable = true
                },
                new GlAccount
                {
                    Id = payrollControlId,
                    CompanyId = companyId,
                    Code = "2200",
                    Name = "Payroll control",
                    Type = GlAccountType.Liability,
                    Currency = "USD",
                    IsActive = true,
                    IsPostable = true
                },
                new GlAccount
                {
                    Id = wipAccountId,
                    CompanyId = companyId,
                    Code = "1450",
                    Name = "Project work in progress",
                    Type = GlAccountType.Asset,
                    Currency = "USD",
                    IsActive = true,
                    IsPostable = true
                });
            seed.CompanySettings.Add(new CompanySetting
            {
                CompanyId = companyId,
                Key = "inventory.accounting.wipAccountId",
                Value = wipAccountId.ToString("D")
            });
            seed.JournalEntries.Add(new JournalEntry
            {
                Id = payrollJournalId,
                CompanyId = companyId,
                EntryNo = "JE-202612-PRJATTR",
                EntryDate = new DateTime(2026, 12, 31),
                PeriodId = periodId,
                Source = JournalSource.Payroll,
                Reference = "PAYROLL-202612-USD",
                Status = JournalStatus.Posted,
                Lines = new List<JournalLine>
                {
                    new()
                    {
                        GlAccountId = salaryExpenseId,
                        Debit = 1000m,
                        Currency = "USD",
                        ExchangeRate = 1m,
                        BaseDebit = 1000m,
                        ProjectId = sourceProjectId,
                        Narrative = "Gross salaries expense"
                    },
                    new()
                    {
                        GlAccountId = payrollControlId,
                        Credit = 1000m,
                        Currency = "USD",
                        ExchangeRate = 1m,
                        BaseCredit = 1000m,
                        ProjectId = sourceProjectId,
                        Narrative = "Net salaries payable"
                    }
                }
            });
            seed.PayrollRuns.Add(new PayrollRun
            {
                Id = payrollRunId,
                CompanyId = companyId,
                PeriodMonth = 12,
                PeriodYear = 2026,
                Currency = "USD",
                Status = PayrollRunStatus.Posted,
                JournalEntryId = payrollJournalId,
                Lines = new List<PayrollLine>
                {
                    new()
                    {
                        Id = payrollLineId,
                        PayrollRunId = payrollRunId,
                        EmployeeId = employeeId,
                        GrossPay = 1000m,
                        NetPay = 1000m,
                        ProjectId = sourceProjectId
                    }
                }
            });
            seed.Timesheets.Add(new Timesheet
            {
                Id = timesheetId,
                CompanyId = companyId,
                EmployeeId = employeeId,
                ProjectId = targetProjectId,
                Date = new DateTime(2026, 12, 10),
                Hours = 4m,
                IsApproved = true,
                ApprovedBy = approverId,
                CreatedBy = preparerId
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, userId: allocatorId, tenantId: tenantId);
        var posting = new GlPostingService(context, new AuditService(context), new JournalControlOptions());
        var service = new ProjectService(context, posting);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.AllocateApprovedTimesheetLabourAsync(
                companyId, timesheetId, payrollRunId, 100m, allocatorId));

        Assert.Contains("already attributed to project", error.Message, StringComparison.OrdinalIgnoreCase);

        var draftReversal = new JournalEntry
        {
            CompanyId = companyId, PeriodId = periodId,
            EntryNo = "JE-PRJATTR-DRAFT-REV", EntryDate = new DateTime(2026, 12, 31),
            Source = JournalSource.Payroll, Reference = "PAYROLL-202612-USD",
            Status = JournalStatus.Draft, ReversalOfId = payrollJournalId
        };
        context.JournalEntries.Add(draftReversal);
        await context.SaveChangesAsync();
        var draftSiblingError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.AllocateApprovedTimesheetLabourAsync(
                companyId, timesheetId, payrollRunId, 100m, allocatorId));
        Assert.Contains("payroll journal is missing or invalid", draftSiblingError.Message,
            StringComparison.OrdinalIgnoreCase);
        context.JournalEntries.Remove(draftReversal);
        await context.SaveChangesAsync();

        Assert.Empty(await context.JournalEntries.Where(x =>
            x.CompanyId == companyId && x.Reference == $"PROJECT-LABOUR-{timesheetId:N}").ToListAsync());
    }
}
