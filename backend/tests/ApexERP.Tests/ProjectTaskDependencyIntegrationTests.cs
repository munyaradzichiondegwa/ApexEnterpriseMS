using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class ProjectTaskDependencyIntegrationTests
{
    [PostgresFact]
    public async Task Task_completion_obeys_predecessor_sequence_and_prevents_reopening_a_completed_predecessor()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var managerId = Guid.NewGuid();
        var roleId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Task dependency tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Task dependency company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Roles.Add(new Role { Id = roleId, CompanyId = companyId, Name = "Project Manager" });
            seed.Users.Add(new User
            {
                Id = managerId, CompanyId = companyId, Email = "task-dependency-manager@example.test",
                PasswordHash = "test-hash", RoleId = roleId, FirstName = "Task", LastName = "Manager", IsActive = true
            });
            seed.Employees.Add(new Employee
            {
                Id = Guid.NewGuid(), CompanyId = companyId, EmployeeNo = "EMP-TASK-01",
                FirstName = "Timesheet", LastName = "Worker", Email = "task-worker@example.test",
                HireDate = new DateTime(2025, 1, 1), IsActive = true
            });
            seed.Projects.Add(new Project
            {
                Id = projectId, CompanyId = companyId, ProjectNo = "PRJ-DEPENDENCY",
                Name = "Dependency sequencing", ManagerId = managerId,
                StartDate = new DateTime(2026, 1, 1), Budget = 1000m,
                Status = ProjectStatus.Active
            });
            await seed.SaveChangesAsync();
        }

        Guid predecessorId;
        Guid dependentId;
        await using (var ctx = db.NewContext(companyId, tenantId: tenantId))
        {
            var service = new ProjectService(ctx);
            var predecessor = await service.CreateTaskAsync(companyId, projectId, "Complete design",
                null, new DateTime(2026, 12, 10), 8m, null);
            var dependent = await service.CreateTaskAsync(companyId, projectId, "Start implementation",
                null, new DateTime(2026, 12, 20), 24m, predecessor.Id);
            var employeeId = await ctx.Employees.Select(x => x.Id).SingleAsync();
            var pendingTimesheet = await service.SubmitTimesheetAsync(companyId, employeeId, projectId,
                predecessor.Id, new DateTime(2026, 12, 9), 2m, "Design work");
            predecessorId = predecessor.Id;
            dependentId = dependent.Id;

            var blocked = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.SetTaskCompletionAsync(companyId, projectId, dependentId, true));
            Assert.Contains("predecessor task", blocked.Message);

            var pendingTimeBlocked = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.SetTaskCompletionAsync(companyId, projectId, predecessorId, true));
            Assert.Contains("submitted timesheets remain unapproved", pendingTimeBlocked.Message);
            await service.ApproveTimesheetAsync(companyId, pendingTimesheet.Id, managerId);
            await service.SetTaskCompletionAsync(companyId, projectId, predecessorId, true);
            await service.SetTaskCompletionAsync(companyId, projectId, dependentId, true);

            var cannotReopen = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.SetTaskCompletionAsync(companyId, projectId, predecessorId, false));
            Assert.Contains("dependent task remains complete", cannotReopen.Message);

            await service.SetTaskCompletionAsync(companyId, projectId, dependentId, false);
            await service.SetTaskCompletionAsync(companyId, projectId, predecessorId, false);
        }

        await using var verify = db.NewContext(companyId, tenantId: tenantId);
        var savedPredecessor = await verify.ProjectTasks.SingleAsync(x => x.Id == predecessorId);
        var savedDependent = await verify.ProjectTasks.SingleAsync(x => x.Id == dependentId);
        Assert.False(savedPredecessor.IsComplete);
        Assert.False(savedDependent.IsComplete);
        Assert.Equal(predecessorId, savedDependent.PredecessorTaskId);
    }

    [PostgresFact]
    public async Task Task_dependency_rejects_a_predecessor_from_another_project_or_company()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var otherCompanyId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var otherProjectId = Guid.NewGuid();
        var managerId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var foreignRoleId = Guid.NewGuid();
        var foreignManagerId = Guid.NewGuid();
        var foreignTaskId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Task scope tenant" });
            seed.Companies.AddRange(
                new Company { Id = companyId, TenantId = tenantId, Name = "Task company", BaseCurrency = "USD", FunctionalCurrency = "USD" },
                new Company { Id = otherCompanyId, Name = "Other task company", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.Roles.AddRange(
                new Role { Id = roleId, CompanyId = companyId, Name = "Project Manager" },
                new Role { Id = foreignRoleId, CompanyId = otherCompanyId, Name = "Foreign Project Manager" });
            seed.Users.Add(new User
            {
                Id = managerId, CompanyId = companyId, Email = "task-scope-manager@example.test",
                PasswordHash = "test-hash", RoleId = roleId, FirstName = "Scope", LastName = "Manager", IsActive = true
            });
            seed.Users.Add(new User
            {
                Id = foreignManagerId, CompanyId = otherCompanyId, Email = "foreign-task-manager@example.test",
                PasswordHash = "test-hash", RoleId = foreignRoleId, FirstName = "Foreign", LastName = "Manager", IsActive = true
            });
            seed.Projects.AddRange(
                new Project { Id = projectId, CompanyId = companyId, ProjectNo = "PRJ-LOCAL", Name = "Local", ManagerId = managerId, StartDate = new DateTime(2026, 1, 1), Budget = 100m },
                new Project { Id = otherProjectId, CompanyId = otherCompanyId, ProjectNo = "PRJ-FOREIGN", Name = "Foreign", ManagerId = foreignManagerId, StartDate = new DateTime(2026, 1, 1), Budget = 100m });
            seed.ProjectTasks.Add(new ProjectTask
            {
                Id = foreignTaskId, CompanyId = otherCompanyId, ProjectId = otherProjectId,
                Name = "Foreign predecessor"
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, tenantId: tenantId);
        var service = new ProjectService(ctx);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateTaskAsync(companyId, projectId, "Invalid dependent", null,
                new DateTime(2026, 12, 20), 2m, foreignTaskId));
        Assert.Contains("same project and company", error.Message);
        Assert.Empty(await ctx.ProjectTasks.Where(x => x.ProjectId == projectId).ToListAsync());

        await using var direct = db.NewContext(null);
        direct.ProjectTasks.Add(new ProjectTask
        {
            CompanyId = companyId, ProjectId = projectId, Name = "Cross-project FK violation",
            PredecessorTaskId = foreignTaskId
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => direct.SaveChangesAsync());
    }
}
