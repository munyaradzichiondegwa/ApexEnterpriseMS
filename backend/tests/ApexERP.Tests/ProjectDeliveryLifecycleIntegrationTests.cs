using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class ProjectDeliveryLifecycleIntegrationTests
{
    [PostgresFact]
    public async Task Resource_plan_cost_journal_and_three_party_project_closeout_are_controlled()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var managerId = Guid.NewGuid();
        var employeeId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var timesheetId = Guid.NewGuid();
        var debitAccountId = Guid.NewGuid();
        var creditAccountId = Guid.NewGuid();
        var preparedBy = Guid.NewGuid();
        var approvedBy = Guid.NewGuid();
        var completedBy = Guid.NewGuid();
        var journalPoster = Guid.NewGuid();
        var closeoutPreparer = Guid.NewGuid();
        var closeoutApprover = Guid.NewGuid();
        var closer = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Project delivery tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Project delivery company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
                Status = PeriodStatus.Open
            });
            seed.Roles.Add(new Role { Id = roleId, CompanyId = companyId, Name = "Project manager" });
            seed.Users.Add(new User
            {
                Id = managerId, CompanyId = companyId, Email = "delivery-manager@example.test",
                PasswordHash = "test-hash", RoleId = roleId, FirstName = "Delivery", LastName = "Manager"
            });
            seed.Employees.Add(new Employee
            {
                Id = employeeId, CompanyId = companyId, EmployeeNo = "PROJ-EMP-01",
                FirstName = "Project", LastName = "Engineer", StartDate = new DateTime(2026, 1, 1),
                BasicSalary = 1000m
            });
            seed.Projects.Add(new Project
            {
                Id = projectId, CompanyId = companyId, ProjectNo = "PRJ-DELIVERY",
                Name = "Project delivery lifecycle", ManagerId = managerId,
                StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 12, 31),
                Budget = 1000m, Status = ProjectStatus.Active
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = debitAccountId, CompanyId = companyId, Code = "6200", Name = "Project labour cost", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = creditAccountId, CompanyId = companyId, Code = "2200", Name = "Accrued project labour", Type = GlAccountType.Liability, Currency = "USD", IsActive = true, IsPostable = true });
            seed.Timesheets.Add(new Timesheet
            {
                Id = timesheetId, CompanyId = companyId, EmployeeId = employeeId, ProjectId = projectId,
                Date = new DateTime(2026, 12, 10), Hours = 10m, IsApproved = true,
                ApprovedBy = approvedBy
            });
            await seed.SaveChangesAsync();
        }

        Guid planId;
        Guid costJournalId;
        Guid closeoutId;
        await using (var ctx = db.NewContext(companyId, tenantId: tenantId))
        {
            var gl = new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions());
            var service = new ProjectService(ctx, gl);
            var plan = await service.CreateResourcePlanAsync(companyId, projectId, "Employee",
                "Project engineer hours", employeeId, null, null, null, "Hours", 10m, 20m,
                new DateTime(2026, 12, 1), new DateTime(2026, 12, 31), preparedBy);
            planId = plan.Id;
            Assert.Equal("Draft", plan.Status);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ApproveResourcePlanAsync(companyId, planId, preparedBy));
            await service.ApproveResourcePlanAsync(companyId, planId, approvedBy);

            var cost = await service.PrepareProjectCostJournalAsync(companyId, projectId,
                "Timesheet", timesheetId, new DateTime(2026, 12, 10), 200m,
                debitAccountId, creditAccountId, preparedBy);
            costJournalId = cost.Id;
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.PostProjectCostJournalAsync(companyId, costJournalId, preparedBy));
            var postedCost = await service.PostProjectCostJournalAsync(companyId, costJournalId, journalPoster);
            Assert.Equal("Posted", postedCost.Status);
            Assert.NotNull(postedCost.JournalEntryId);

            var completedPlan = await service.CompleteResourcePlanAsync(companyId, planId, 10m, 200m, completedBy);
            Assert.Equal("Completed", completedPlan.Status);
            Assert.Equal(200m, completedPlan.ActualCost);

            var closeout = await service.PrepareProjectCloseoutAsync(companyId, projectId, closeoutPreparer);
            closeoutId = closeout.Id;
            Assert.Equal("Draft", closeout.Status);
            Assert.Equal(0, closeout.OpenTaskCount);
            Assert.Equal(0, closeout.UnapprovedTimesheetCount);
            Assert.Equal(0, closeout.OpenResourcePlanCount);
            Assert.Equal(0, closeout.UnbilledMilestoneCount);
            Assert.Equal(0, closeout.UnreconciledCostCount);
            Assert.Equal(200m, closeout.TotalActualCost);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ApproveProjectCloseoutAsync(companyId, closeoutId, closeoutPreparer));
            var approvedCloseout = await service.ApproveProjectCloseoutAsync(companyId, closeoutId, closeoutApprover);
            Assert.Equal("Approved", approvedCloseout.Status);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CloseProjectAsync(companyId, closeoutId, closeoutApprover));
            var closed = await service.CloseProjectAsync(companyId, closeoutId, closer);
            Assert.Equal("Closed", closed.Status);
        }

        await using var verify = db.NewContext(companyId, tenantId: tenantId);
        Assert.Equal(ProjectStatus.Completed, (await verify.Projects.SingleAsync(x => x.Id == projectId)).Status);
        var savedPlan = await verify.ProjectResourcePlans.SingleAsync(x => x.Id == planId);
        Assert.Equal(10m, savedPlan.ActualQuantity);
        Assert.Equal(200m, savedPlan.ActualCost);
        var savedJournal = await verify.ProjectCostJournals.SingleAsync(x => x.Id == costJournalId);
        Assert.Equal("Posted", savedJournal.Status);
        Assert.NotNull(savedJournal.JournalEntryId);
        var savedCloseout = await verify.ProjectCloseouts.SingleAsync(x => x.Id == closeoutId);
        Assert.Equal("Closed", savedCloseout.Status);
        Assert.Contains("\"BlockerCount\":0", savedCloseout.EvidenceJson);
    }
}
