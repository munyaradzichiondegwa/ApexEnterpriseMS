using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class ProjectAndFixedAssetWorkflowIntegrationTests
{
    [PostgresFact]
    public async Task Timesheet_requires_employee_and_task_to_belong_to_the_same_company_and_project()
    {
        await using var db = await TestDb.CreateAsync();
        var companyA = Guid.NewGuid();
        var companyB = Guid.NewGuid();
        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();
        var employeeA = Guid.NewGuid();
        var employeeB = Guid.NewGuid();
        var projectA = Guid.NewGuid();
        var otherProjectA = Guid.NewGuid();
        var taskB = Guid.NewGuid();
        var managerA = Guid.NewGuid();
        var roleA = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.AddRange(
                new CustomerOrganisation { Id = tenantA, Name = "Project tenant A" },
                new CustomerOrganisation { Id = tenantB, Name = "Project tenant B" });
            seed.Companies.AddRange(
                new Company { Id = companyA, TenantId = tenantA, Name = "Project company A", BaseCurrency = "USD", FunctionalCurrency = "USD" },
                new Company { Id = companyB, TenantId = tenantB, Name = "Project company B", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.Roles.Add(new Role { Id = roleA, CompanyId = companyA, Name = "Project Manager" });
            seed.Users.Add(new User { Id = managerA, CompanyId = companyA, Email = "manager-a@example.test", PasswordHash = "test-hash", RoleId = roleA, FirstName = "Project", LastName = "Manager" });
            seed.Employees.Add(new Employee
            {
                Id = employeeA, CompanyId = companyA, EmployeeNo = "EMP-A",
                FirstName = "Local", LastName = "Employee", StartDate = new DateTime(2026, 1, 1), BasicSalary = 100m
            });
            seed.Employees.Add(new Employee
            {
                Id = employeeB, CompanyId = companyB, EmployeeNo = "EMP-B",
                FirstName = "Other", LastName = "Company", StartDate = new DateTime(2026, 1, 1), BasicSalary = 100m
            });
            seed.Projects.Add(new Project
            {
                Id = projectA, CompanyId = companyA, ProjectNo = "PRJ-A", Name = "Project A",
                ManagerId = managerA, StartDate = new DateTime(2026, 1, 1),
                EndDate = new DateTime(2026, 12, 31), Budget = 1000m
            });
            seed.Projects.Add(new Project
            {
                Id = otherProjectA, CompanyId = companyA, ProjectNo = "PRJ-A2", Name = "Other local project",
                ManagerId = managerA, StartDate = new DateTime(2026, 1, 1), Budget = 100m
            });
            seed.ProjectTasks.Add(new ProjectTask
            {
                Id = taskB, CompanyId = companyA, ProjectId = otherProjectA, Name = "Task on another project"
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyA, tenantId: tenantA);
        var service = new ProjectService(ctx);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SubmitTimesheetAsync(companyA, employeeB, projectA, null,
                new DateTime(2026, 12, 15), 2m, "Cross-company employee", 20m));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SubmitTimesheetAsync(companyA, employeeA, projectA, taskB,
                new DateTime(2026, 12, 15), 2m, "Foreign task", 20m));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SubmitTimesheetAsync(companyA, employeeA, projectA, null,
                new DateTime(2025, 12, 31), 2m, "Before project start", 20m));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateTaskAsync(companyA, projectA, "Beyond project end", null,
                new DateTime(2027, 1, 1), 2m, null));
        Assert.Empty(await ctx.Timesheets.ToListAsync());
        Assert.Empty(await ctx.ProjectTasks.Where(x => x.ProjectId == projectA).ToListAsync());
    }

    [PostgresFact]
    public async Task Task_timesheets_reserve_budgeted_hours_and_reject_completed_or_late_work()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var employeeId = Guid.NewGuid();
        var managerId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var taskId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Task hours tenant" });
            seed.Companies.Add(new Company { Id = companyId, TenantId = tenantId, Name = "Task hours company", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.Roles.Add(new Role { Id = roleId, CompanyId = companyId, Name = "Manager" });
            seed.Users.Add(new User { Id = managerId, CompanyId = companyId, Email = "task-hours-manager@example.test", PasswordHash = "test-hash", RoleId = roleId, FirstName = "Task", LastName = "Manager" });
            seed.Employees.Add(new Employee
            {
                Id = employeeId, CompanyId = companyId, EmployeeNo = "TASK-HOURS-1",
                FirstName = "Task", LastName = "Worker", StartDate = new DateTime(2026, 1, 1), BasicSalary = 100m
            });
            seed.Projects.Add(new Project
            {
                Id = projectId, CompanyId = companyId, ProjectNo = "TASK-HOURS-PROJ",
                Name = "Task hours project", ManagerId = managerId,
                StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 12, 31), Budget = 1000m
            });
            seed.ProjectTasks.Add(new ProjectTask
            {
                Id = taskId, CompanyId = companyId, ProjectId = projectId,
                Name = "Capped task", DueDate = new DateTime(2026, 12, 20), BudgetedHours = 4m
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, tenantId: tenantId);
        var service = new ProjectService(ctx);
        var submitted = await service.SubmitTimesheetAsync(companyId, employeeId, projectId, taskId,
            new DateTime(2026, 12, 15), 3m, "Within task allowance", 20m);
        var taskForBudgetChange = await ctx.ProjectTasks.SingleAsync(x => x.Id == taskId);
        taskForBudgetChange.BudgetedHours = 2m;
        await ctx.SaveChangesAsync();
        var reducedBudgetApproval = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ApproveTimesheetAsync(companyId, submitted.Id, Guid.NewGuid()));
        Assert.Contains("reduced below submitted timesheet commitments", reducedBudgetApproval.Message);
        taskForBudgetChange.BudgetedHours = 4m;
        await ctx.SaveChangesAsync();
        var overBudget = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SubmitTimesheetAsync(companyId, employeeId, projectId, taskId,
                new DateTime(2026, 12, 16), 2m, "Exceeds task allowance", 20m));
        Assert.Contains("budgeted hours", overBudget.Message);
        var late = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SubmitTimesheetAsync(companyId, employeeId, projectId, taskId,
                new DateTime(2026, 12, 21), 1m, "After task due date", 20m));
        Assert.Contains("due date", late.Message);

        var task = await ctx.ProjectTasks.SingleAsync(x => x.Id == taskId);
        task.IsComplete = true;
        await ctx.SaveChangesAsync();
        var closedTask = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SubmitTimesheetAsync(companyId, employeeId, projectId, taskId,
                new DateTime(2026, 12, 17), 1m, "After task completion", 20m));
        Assert.Contains("completed project task", closedTask.Message);
        Assert.Single(await ctx.Timesheets.ToListAsync());
    }

    [PostgresFact]
    public async Task Closed_projects_reject_task_creation_and_completion_changes()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var managerId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var taskId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Closed project tenant" });
            seed.Companies.Add(new Company { Id = companyId, TenantId = tenantId, Name = "Closed project company", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.Roles.Add(new Role { Id = roleId, CompanyId = companyId, Name = "Manager" });
            seed.Users.Add(new User { Id = managerId, CompanyId = companyId, Email = "closed-manager@example.test", PasswordHash = "test-hash", RoleId = roleId, FirstName = "Project", LastName = "Manager" });
            seed.Projects.Add(new Project { Id = projectId, CompanyId = companyId, ProjectNo = "CLOSED-1", Name = "Closed project", ManagerId = managerId, StartDate = new DateTime(2026, 1, 1), Status = ProjectStatus.Completed });
            seed.ProjectTasks.Add(new ProjectTask { Id = taskId, CompanyId = companyId, ProjectId = projectId, Name = "Existing task" });
            await seed.SaveChangesAsync();
        }
        await using var ctx = db.NewContext(companyId, tenantId: tenantId);
        var service = new ProjectService(ctx);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateTaskAsync(companyId, projectId, "New task", null, null, 1m, null));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SetTaskCompletionAsync(companyId, projectId, taskId, true));
        Assert.False((await ctx.ProjectTasks.SingleAsync(x => x.Id == taskId)).IsComplete);
        Assert.Single(await ctx.ProjectTasks.ToListAsync());
    }

    [PostgresFact]
    public async Task Project_timesheets_require_independent_approval_and_feed_budget_to_actual_cost()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var employeeId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var preparerId = Guid.NewGuid();
        var approverId = Guid.NewGuid();
        var managerId = Guid.NewGuid();
        var roleId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Project cost tenant" });
            seed.Companies.Add(new Company { Id = companyId, TenantId = tenantId, Name = "Project cost company", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.Roles.Add(new Role { Id = roleId, CompanyId = companyId, Name = "Project Manager" });
            seed.Users.Add(new User { Id = managerId, CompanyId = companyId, Email = "manager@example.test", PasswordHash = "test-hash", RoleId = roleId, FirstName = "Project", LastName = "Manager" });
            seed.Employees.Add(new Employee
            {
                Id = employeeId, CompanyId = companyId, EmployeeNo = "EMP-001",
                FirstName = "Project", LastName = "Worker", StartDate = new DateTime(2026, 1, 1), BasicSalary = 1000m
            });
            seed.Projects.Add(new Project
            {
                Id = projectId, CompanyId = companyId, ProjectNo = "PRJ-001", Name = "Costed project",
                ManagerId = managerId, StartDate = new DateTime(2026, 1, 1), Budget = 500m
            });
            await seed.SaveChangesAsync();
        }

        Guid timesheetId;
        await using (var submit = db.NewContext(companyId, tenantId: tenantId))
        {
            submit.CurrentUserId = preparerId;
            var service = new ProjectService(submit);
            var timesheet = await service.SubmitTimesheetAsync(companyId, employeeId, projectId, null,
                new DateTime(2026, 12, 15), 3m, "Project implementation", 25m);
            timesheetId = timesheet.Id;
            Assert.False(timesheet.IsApproved);
            Assert.Equal(25m, timesheet.BillRate);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ApproveTimesheetAsync(companyId, timesheetId, preparerId));
        }

        // A project schedule can change after submission; approval must revalidate it.
        await using (var reschedule = db.NewContext(companyId, tenantId: tenantId))
        {
            var project = await reschedule.Projects.SingleAsync(x => x.Id == projectId);
            project.EndDate = new DateTime(2026, 12, 14);
            await reschedule.SaveChangesAsync();
        }
        await using (var rejected = db.NewContext(companyId, tenantId: tenantId))
        {
            var service = new ProjectService(rejected);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ApproveTimesheetAsync(companyId, timesheetId, approverId));
            Assert.Contains("open project's dates", error.Message);
            Assert.False((await rejected.Timesheets.SingleAsync(x => x.Id == timesheetId)).IsApproved);
            var project = await rejected.Projects.SingleAsync(x => x.Id == projectId);
            project.EndDate = null;
            await rejected.SaveChangesAsync();
        }

        await using (var approve = db.NewContext(companyId, tenantId: tenantId))
        {
            approve.CurrentUserId = approverId;
            var service = new ProjectService(approve);
            await service.ApproveTimesheetAsync(companyId, timesheetId, approverId);
            var result = await service.GetBudgetVsActualAsync(companyId, projectId);
            Assert.Equal(500m, result.BudgetedCost);
            Assert.Equal(75m, result.ActualCost);
            Assert.Equal(-85m, result.VariancePct);
        }
    }

    [PostgresFact]
    public async Task Project_gl_bridge_withholds_shared_or_missing_cost_centre_actuals()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var managerId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var costCentreId = Guid.NewGuid();
        var sharedProjectId = Guid.NewGuid();
        var secondSharedProjectId = Guid.NewGuid();
        var unallocatedProjectId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Project GL tenant" });
            seed.Companies.Add(new Company { Id = companyId, TenantId = tenantId, Name = "Project GL company", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.Roles.Add(new Role { Id = roleId, CompanyId = companyId, Name = "Project Manager" });
            seed.Users.Add(new User { Id = managerId, CompanyId = companyId, Email = "project-gl-manager@example.test", PasswordHash = "test-hash", RoleId = roleId, FirstName = "Project", LastName = "Manager" });
            seed.CostCentres.Add(new CostCentre { Id = costCentreId, CompanyId = companyId, Code = "SHARED", Name = "Shared delivery centre" });
            seed.Projects.AddRange(
                new Project { Id = sharedProjectId, CompanyId = companyId, ProjectNo = "PRJ-S1", Name = "Shared project one", ManagerId = managerId, StartDate = new DateTime(2026, 1, 1), Budget = 1000m, CostCentreId = costCentreId },
                new Project { Id = secondSharedProjectId, CompanyId = companyId, ProjectNo = "PRJ-S2", Name = "Shared project two", ManagerId = managerId, StartDate = new DateTime(2026, 1, 1), Budget = 2000m, CostCentreId = costCentreId },
                new Project { Id = unallocatedProjectId, CompanyId = companyId, ProjectNo = "PRJ-U1", Name = "Unallocated project", ManagerId = managerId, StartDate = new DateTime(2026, 1, 1), Budget = 3000m });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, tenantId: tenantId);
        var reporting = new BudgetPerformanceReportingService(ctx, null!, null!, null!);
        var shared = await reporting.GetProjectGlBridgeAsync(companyId, sharedProjectId);
        Assert.False(shared.Comparable);
        Assert.Equal("SharedCostCentreNotAllocated", shared.AllocationStatus);
        Assert.Null(shared.PostedGlExpense);
        Assert.Null(shared.BudgetVariance);
        Assert.Empty(shared.PostedExpenseByAccount);

        var unallocated = await reporting.GetProjectGlBridgeAsync(companyId, unallocatedProjectId);
        Assert.False(unallocated.Comparable);
        Assert.Equal("NoProjectCostCentre", unallocated.AllocationStatus);
        Assert.Null(unallocated.PostedGlExpense);
        Assert.Null(unallocated.BudgetVariance);
    }

    [PostgresFact]
    public async Task Project_gl_bridge_uses_direct_project_journal_attribution_without_cost_centre()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var managerId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var expenseId = Guid.NewGuid();
        var clearingId = Guid.NewGuid();
        var periodId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Direct project GL tenant" });
            seed.Companies.Add(new Company { Id = companyId, TenantId = tenantId, Name = "Direct project GL company", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.Roles.Add(new Role { Id = roleId, CompanyId = companyId, Name = "Project Manager" });
            seed.Users.Add(new User { Id = managerId, CompanyId = companyId, Email = "direct-project-manager@example.test", PasswordHash = "test-hash", RoleId = roleId, FirstName = "Direct", LastName = "Manager" });
            seed.Projects.Add(new Project
            {
                Id = projectId, CompanyId = companyId, ProjectNo = "PRJ-DIRECT",
                Name = "Directly attributed project", ManagerId = managerId,
                StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 3, 31),
                Status = ProjectStatus.Completed, Budget = 1000m
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 3,
                StartDate = new DateTime(2026, 3, 1), EndDate = new DateTime(2026, 3, 31)
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = expenseId, CompanyId = companyId, Code = "6400", Name = "Project delivery expense", Type = GlAccountType.Expense, Currency = "USD", IsActive = true },
                new GlAccount { Id = clearingId, CompanyId = companyId, Code = "2100", Name = "Project clearing liability", Type = GlAccountType.Liability, Currency = "USD", IsActive = true });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, tenantId: tenantId);
        var audit = new AuditService(ctx);
        var posting = new GlPostingService(ctx, audit, new JournalControlOptions());
        await posting.PostAsync(companyId, new DateTime(2026, 3, 15), JournalSource.Manual,
            "Direct project expense", "PROJECT-DIRECT-001",
            new[]
            {
                new GlLineRequest(expenseId, 250m, 0m, "USD", 1m, ProjectId: projectId),
                new GlLineRequest(clearingId, 0m, 250m, "USD", 1m)
            });
        var reporting = new BudgetPerformanceReportingService(ctx, null!, null!, null!);
        var report = await reporting.GetProjectGlBridgeAsync(companyId, projectId);

        Assert.True(report.Comparable);
        Assert.Equal("DirectProjectTag", report.AllocationStatus);
        Assert.Equal(250m, report.PostedGlExpense);
        Assert.Equal(750m, report.BudgetVariance);
        var expense = Assert.Single(report.PostedExpenseByAccount);
        Assert.Equal("6400", expense.AccountCode);
        Assert.Equal(250m, expense.PostedExpense);

        // A lifetime budget is not comparable to partial-life actuals, even with direct attribution.
        var project = await ctx.Projects.SingleAsync(x => x.Id == projectId);
        project.Status = ProjectStatus.Active;
        await ctx.SaveChangesAsync();
        var openReport = await reporting.GetProjectGlBridgeAsync(companyId, projectId);
        Assert.False(openReport.Comparable);
        Assert.Equal(250m, openReport.PostedGlExpense);
        Assert.Null(openReport.BudgetVariance);

        var original = await ctx.JournalEntries.SingleAsync(x => x.Reference == "PROJECT-DIRECT-001");
        var originalAttribution = await ctx.JournalLines
            .Where(line => line.JournalEntryId == original.Id)
            .ToDictionaryAsync(line => line.GlAccountId, line => line.ProjectId);
        var reversal = await posting.ReverseAsync(companyId, original.Id,
            new DateTime(2026, 3, 16), "Project attribution reversal test");
        Assert.Equal(originalAttribution.Count, reversal.Lines.Count);
        Assert.All(reversal.Lines, line =>
            Assert.Equal(originalAttribution[line.GlAccountId], line.ProjectId));
    }

    [PostgresFact]
    public async Task Monthly_depreciation_posts_once_and_updates_asset_and_ledger_atomically()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid();
        var accumulatedDepreciationAccountId = Guid.NewGuid();
        var expenseAccountId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var costCentreId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        var futureAssetId = Guid.NewGuid();
        var notYetAvailableAssetId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Fixed asset tenant" });
            seed.Companies.Add(new Company { Id = companyId, TenantId = tenantId, Name = "Fixed asset company", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31)
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                CompanyId = companyId, Year = 2027, PeriodNo = 1,
                StartDate = new DateTime(2027, 1, 1), EndDate = new DateTime(2027, 1, 31),
                Status = PeriodStatus.Open
            });
            seed.CostCentres.Add(new CostCentre
            {
                Id = costCentreId, CompanyId = companyId, Code = "FA-OPS", Name = "Asset operations"
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = assetAccountId, CompanyId = companyId, Code = "1500", Name = "Property and equipment", Type = GlAccountType.Asset, Currency = "USD" },
                new GlAccount { Id = accumulatedDepreciationAccountId, CompanyId = companyId, Code = "1590", Name = "Accumulated depreciation", Type = GlAccountType.Asset, Currency = "USD" },
                new GlAccount { Id = expenseAccountId, CompanyId = companyId, Code = "6100", Name = "Depreciation expense", Type = GlAccountType.Expense, Currency = "USD" });
            seed.AssetCategories.Add(new AssetCategory
            {
                Id = categoryId, CompanyId = companyId, Name = "Office equipment",
                DefaultMethod = DepreciationMethod.StraightLine, DefaultUsefulLifeMonths = 12,
                AssetAccountId = assetAccountId, DepreciationExpenseAccountId = expenseAccountId,
                AccumulatedDepreciationAccountId = accumulatedDepreciationAccountId
            });
            // Keep the depreciation population on one cost centre so the journal attribution assertion
            // verifies both sides of every generated journal line, rather than treating an unallocated asset as allocated.
            seed.FixedAssets.AddRange(
                new FixedAsset
                {
                    Id = assetId, CompanyId = companyId, AssetNo = "FA-001", Name = "Test equipment",
                    CategoryId = categoryId, AcquisitionDate = new DateTime(2026, 1, 1),
                    AcquisitionCost = 1200m, DepreciationMethod = DepreciationMethod.StraightLine,
                    UsefulLifeMonths = 12, ResidualValue = 0m, AccumulatedDepreciation = 0m,
                    CurrentNbv = 1200m, Status = AssetStatus.Active, CostCentreId = costCentreId
                },
                new FixedAsset
                {
                    Id = futureAssetId, CompanyId = companyId, AssetNo = "FA-FUTURE", Name = "Not yet acquired",
                    CategoryId = categoryId, AcquisitionDate = new DateTime(2026, 12, 15),
                    AcquisitionCost = 2400m, DepreciationMethod = DepreciationMethod.StraightLine,
                    CostCentreId = costCentreId,
                    UsefulLifeMonths = 24, ResidualValue = 0m, AccumulatedDepreciation = 0m,
                    CurrentNbv = 2400m, Status = AssetStatus.Active
                },
                new FixedAsset
                {
                    Id = notYetAvailableAssetId, CompanyId = companyId, AssetNo = "FA-NOT-READY",
                    Name = "Acquired but not yet available", CategoryId = categoryId,
                    AcquisitionDate = new DateTime(2026, 1, 1), AvailableForUseDate = new DateTime(2026, 12, 15),
                    AcquisitionCost = 3600m, DepreciationMethod = DepreciationMethod.StraightLine,
                    CostCentreId = costCentreId,
                    UsefulLifeMonths = 36, ResidualValue = 0m, AccumulatedDepreciation = 0m,
                    CurrentNbv = 3600m, Status = AssetStatus.Active
                });
            await seed.SaveChangesAsync();
        }

        await using (var ctx = db.NewContext(companyId, tenantId: tenantId))
        {
            var audit = new AuditService(ctx);
            var service = new FixedAssetService(ctx, new GlPostingService(ctx, audit, new JournalControlOptions()));
            var entries = await service.RunMonthlyDepreciationAsync(companyId, new DateTime(2026, 12, 1));
            Assert.Single(entries);
            Assert.Equal(100m, entries[0].Amount);
            Assert.DoesNotContain(entries, x => x.FixedAssetId == notYetAvailableAssetId);
            Assert.Equal(1100m, entries[0].NbvAfter);
        }

        await using (var retry = db.NewContext(companyId, tenantId: tenantId))
        {
            var audit = new AuditService(retry);
            var service = new FixedAssetService(retry, new GlPostingService(retry, audit, new JournalControlOptions()));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RunMonthlyDepreciationAsync(companyId, new DateTime(2026, 12, 31)));
        }

        await using (var january = db.NewContext(companyId, tenantId: tenantId))
        {
            var audit = new AuditService(january);
            var service = new FixedAssetService(january, new GlPostingService(january, audit, new JournalControlOptions()));
            var januaryEntries = await service.RunMonthlyDepreciationAsync(companyId, new DateTime(2027, 1, 1));
            Assert.Equal(3, januaryEntries.Count);
            Assert.Contains(januaryEntries, x => x.FixedAssetId == notYetAvailableAssetId && x.Amount == 100m);
        }

        await using var verify = db.NewContext(companyId, tenantId: tenantId);
        Assert.Equal(1000m, (await verify.FixedAssets.SingleAsync(a => a.Id == assetId)).CurrentNbv);
        Assert.Equal(2300m, (await verify.FixedAssets.SingleAsync(a => a.Id == futureAssetId)).CurrentNbv);
        Assert.Equal(3500m, (await verify.FixedAssets.SingleAsync(a => a.Id == notYetAvailableAssetId)).CurrentNbv);
        Assert.Equal(4, (await verify.DepreciationEntries.ToListAsync()).Count);
        var depreciationJournals = await verify.JournalEntries.Include(x => x.Lines).ToListAsync();
        Assert.Equal(2, depreciationJournals.Count);
        Assert.All(depreciationJournals.SelectMany(x => x.Lines),
            line => Assert.Equal(costCentreId, line.CostCentreId));
    }

    [PostgresFact]
    public async Task Approved_timesheet_labour_allocation_posts_to_project_wip_once_and_cannot_exceed_payroll_gross()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var employeeId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var preparerId = Guid.NewGuid();
        var approverId = Guid.NewGuid();
        var allocatorId = Guid.NewGuid();
        var managerId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var payrollRunId = Guid.NewGuid();
        var payrollJournalId = Guid.NewGuid();
        var payrollLineId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var salaryExpenseId = Guid.NewGuid();
        var payrollControlId = Guid.NewGuid();
        var wipAccountId = Guid.NewGuid();
        var firstTimesheetId = Guid.NewGuid();
        var secondTimesheetId = Guid.NewGuid();
        var thirdTimesheetId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Project labour tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Project labour company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Roles.Add(new Role { Id = roleId, CompanyId = companyId, Name = "Project Manager" });
            seed.Users.Add(new User
            {
                Id = managerId, CompanyId = companyId, Email = "labour-manager@example.test",
                PasswordHash = "test-hash", RoleId = roleId, FirstName = "Project", LastName = "Manager"
            });
            seed.Employees.Add(new Employee
            {
                Id = employeeId, CompanyId = companyId, EmployeeNo = "EMP-LABOUR",
                FirstName = "Project", LastName = "Worker", StartDate = new DateTime(2026, 1, 1),
                BasicSalary = 1000m, Currency = "USD"
            });
            seed.Projects.Add(new Project
            {
                Id = projectId, CompanyId = companyId, ProjectNo = "PRJ-LABOUR",
                Name = "Project labour allocation", ManagerId = managerId,
                StartDate = new DateTime(2026, 1, 1), Budget = 5000m
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
                Status = PeriodStatus.Open
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = salaryExpenseId, CompanyId = companyId, Code = "6100", Name = "Salaries expense", Type = GlAccountType.Expense, Currency = "USD", IsActive = true },
                new GlAccount { Id = payrollControlId, CompanyId = companyId, Code = "2200", Name = "Payroll control", Type = GlAccountType.Liability, Currency = "USD", IsActive = true },
                new GlAccount { Id = wipAccountId, CompanyId = companyId, Code = "1450", Name = "Project work in progress", Type = GlAccountType.Asset, Currency = "USD", IsActive = true });
            seed.CompanySettings.Add(new CompanySetting
            {
                CompanyId = companyId, Key = "inventory.accounting.wipAccountId", Value = wipAccountId.ToString("D")
            });
            seed.JournalEntries.Add(new JournalEntry
            {
                Id = payrollJournalId, CompanyId = companyId, EntryNo = "JE-202612-00001",
                EntryDate = new DateTime(2026, 12, 31), PeriodId = periodId, Source = JournalSource.Payroll,
                Reference = "PAYROLL-202612-USD", Status = JournalStatus.Posted,
                Lines = new List<JournalLine>
                {
                    new JournalLine { GlAccountId = salaryExpenseId, Debit = 1000m, Credit = 0m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 1000m, BaseCredit = 0m, Narrative = "Gross salaries expense" },
                    new JournalLine { GlAccountId = payrollControlId, Debit = 0m, Credit = 1000m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 0m, BaseCredit = 1000m, Narrative = "Net salaries payable" }
                }
            });
            seed.PayrollRuns.Add(new PayrollRun
            {
                Id = payrollRunId, CompanyId = companyId, PeriodMonth = 12, PeriodYear = 2026,
                Currency = "USD", Status = PayrollRunStatus.Posted, JournalEntryId = payrollJournalId,
                Lines = new List<PayrollLine>
                {
                    new PayrollLine { Id = payrollLineId, PayrollRunId = payrollRunId, EmployeeId = employeeId, GrossPay = 1000m, NetPay = 1000m }
                }
            });
            seed.Timesheets.AddRange(
                new Timesheet { Id = firstTimesheetId, CompanyId = companyId, EmployeeId = employeeId, ProjectId = projectId, Date = new DateTime(2026, 12, 10), Hours = 4m, IsApproved = true, ApprovedBy = approverId, CreatedBy = preparerId },
                new Timesheet { Id = secondTimesheetId, CompanyId = companyId, EmployeeId = employeeId, ProjectId = projectId, Date = new DateTime(2026, 12, 11), Hours = 4m, IsApproved = true, ApprovedBy = approverId, CreatedBy = preparerId },
                new Timesheet { Id = thirdTimesheetId, CompanyId = companyId, EmployeeId = employeeId, ProjectId = projectId, Date = new DateTime(2026, 12, 12), Hours = 4m, IsApproved = true, ApprovedBy = approverId, CreatedBy = preparerId });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, userId: allocatorId, tenantId: tenantId);
        var audit = new AuditService(ctx);
        var posting = new GlPostingService(ctx, audit, new JournalControlOptions());
        var service = new ProjectService(ctx, posting);
        await using var competingContext = db.NewContext(companyId, userId: allocatorId, tenantId: tenantId);
        var competingAudit = new AuditService(competingContext);
        var competingPosting = new GlPostingService(competingContext, competingAudit, new JournalControlOptions());
        var competingService = new ProjectService(competingContext, competingPosting);

        // Two different approved timesheets race to allocate 600 each against a 1,000 payroll
        // cost ceiling. The employee-period lock must allow only one journal to commit.
        async Task<bool> TryAllocateAsync(ProjectService allocator, Guid timesheetId)
        {
            try
            {
                await allocator.AllocateApprovedTimesheetLabourAsync(
                    companyId, timesheetId, payrollRunId, 600m, allocatorId);
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }
        var outcomes = await Task.WhenAll(
            TryAllocateAsync(service, firstTimesheetId),
            TryAllocateAsync(competingService, secondTimesheetId));
        Assert.Single(outcomes.Where(x => x));
        var allocatedJournals = await ctx.JournalEntries.Include(x => x.Lines)
            .Where(x => x.Reference != null && x.Reference.StartsWith("PROJECT-LABOUR-") && x.Status == JournalStatus.Posted)
            .ToListAsync();
        var allocatedJournal = Assert.Single(allocatedJournals);
        Assert.Equal(JournalSource.Payroll, allocatedJournal.Source);
        var debit = Assert.Single(allocatedJournal.Lines.Where(x => x.GlAccountId == wipAccountId));
        Assert.Equal(600m, debit.Debit);
        Assert.Equal(projectId, debit.ProjectId);
        var credit = Assert.Single(allocatedJournal.Lines.Where(x =>
            x.GlAccountId == salaryExpenseId && x.Narrative == "Project labour allocation - salary reclassification"));
        Assert.Equal(600m, credit.Credit);

        var winningTimesheetId = outcomes[0] ? firstTimesheetId : secondTimesheetId;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.AllocateApprovedTimesheetLabourAsync(companyId, winningTimesheetId, payrollRunId, 1m, allocatorId));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.AllocateApprovedTimesheetLabourAsync(companyId, thirdTimesheetId, payrollRunId, 400.01m, allocatorId));
        ctx.ProjectCostJournals.Add(new ProjectCostJournal
        {
            CompanyId = companyId, ProjectId = projectId, SourceType = "Timesheet",
            SourceId = thirdTimesheetId, CostDate = new DateTime(2026, 12, 12),
            Amount = 100m, DebitAccountId = salaryExpenseId, CreditAccountId = payrollControlId,
            Status = "Draft", PreparedBy = preparerId
        });
        await ctx.SaveChangesAsync();
        var duplicateCost = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.AllocateApprovedTimesheetLabourAsync(companyId, thirdTimesheetId, payrollRunId, 400.01m, allocatorId));
        Assert.Contains("project-cost journal", duplicateCost.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(600m, await ctx.JournalEntries.Include(x => x.Lines)
            .Where(x => x.Reference != null && x.Reference.StartsWith("PROJECT-LABOUR-") && x.Status == JournalStatus.Posted && x.ReversalOfId == null)
            .SelectMany(x => x.Lines)
            .Where(x => x.GlAccountId == salaryExpenseId && x.Narrative == "Project labour allocation - salary reclassification")
            .SumAsync(x => x.Credit));

        var reversal = await posting.ReverseAsync(companyId, allocatedJournal.Id,
            allocatedJournal.EntryDate.Date, "Correct approved labour allocation", userId: allocatorId);
        Assert.Equal(allocatedJournal.Id, reversal.ReversalOfId);
        var persistedReversal = await ctx.JournalEntries.Include(x => x.Lines)
            .SingleAsync(x => x.Id == reversal.Id);
        var reversedWipLine = Assert.Single(persistedReversal.Lines.Where(x => x.GlAccountId == wipAccountId));
        Assert.Equal(projectId, reversedWipLine.ProjectId);

        var correctedAllocation = await service.AllocateApprovedTimesheetLabourAsync(
            companyId, winningTimesheetId, payrollRunId, 600m, allocatorId);
        Assert.NotEqual(allocatedJournal.Id, correctedAllocation.Id);
        Assert.Equal(JournalStatus.Reversed, (await ctx.JournalEntries.SingleAsync(x => x.Id == allocatedJournal.Id)).Status);
        Assert.Equal(600m, await ctx.JournalEntries.Include(x => x.Lines)
            .Where(x => x.CompanyId == companyId && x.Reference == $"PROJECT-LABOUR-{winningTimesheetId:N}" &&
                x.Status == JournalStatus.Posted && x.ReversalOfId == null)
            .SelectMany(x => x.Lines)
            .Where(x => x.GlAccountId == salaryExpenseId && x.Narrative == "Project labour allocation - salary reclassification")
            .SumAsync(x => x.Credit));
    }

    [PostgresFact]
    public async Task Project_labour_reconciliation_accepts_the_unique_original_posted_payroll_allocation_journal()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedProjectLabourReconciliationAsync(db, JournalSource.Payroll);

        await using var ctx = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var audit = new AuditService(ctx);
        var settings = new SettingsService(ctx);
        var governance = new GovernanceService(ctx, audit, settings);
        var gl = new GlPostingService(ctx, audit, new JournalControlOptions());
        var reconciliation = new ReconciliationService(ctx, gl, governance, settings, audit);
        var run = await reconciliation.RunAsync(scenario.CompanyId, "Project",
            new DateTime(2026, 12, 31), Guid.NewGuid());

        Assert.True(run.Status == "Reconciled", run.Explanation);
        Assert.DoesNotContain("fail the original posted payroll journal", run.Explanation,
            StringComparison.OrdinalIgnoreCase);
    }

    [PostgresFact]
    public async Task Project_labour_reconciliation_rejects_a_matching_reference_without_a_payroll_source_journal()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedProjectLabourReconciliationAsync(db, JournalSource.Manual);

        await using var ctx = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var reconciliation = new ReconciliationService(ctx, null!, null!, null!, new AuditService(ctx));
        var run = await reconciliation.RunAsync(scenario.CompanyId, "Project",
            new DateTime(2026, 12, 31), Guid.NewGuid());

        Assert.Equal("Unreconciled", run.Status);
        Assert.Contains("fail the original posted payroll journal", run.Explanation,
            StringComparison.OrdinalIgnoreCase);
    }

    [PostgresFact]
    public async Task Project_labour_reconciliation_rejects_payroll_from_another_period_reference()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedProjectLabourReconciliationAsync(db, JournalSource.Payroll, "PAYROLL-202611-USD");
        await using var ctx = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var reconciliation = new ReconciliationService(ctx, null!, null!, null!, new AuditService(ctx));
        var run = await reconciliation.RunAsync(scenario.CompanyId, "Project",
            new DateTime(2026, 12, 31), Guid.NewGuid());
        Assert.Equal("Unreconciled", run.Status);
    }

    private static async Task<ProjectLabourScenario> SeedProjectLabourReconciliationAsync(
        TestDb db, JournalSource allocationSource, string payrollReference = "PAYROLL-202612-USD")
    {
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var managerId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var employeeId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var timesheetId = Guid.NewGuid();
        var wipAccountId = Guid.NewGuid();
        var salaryAccountId = Guid.NewGuid();
        var journalId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var payrollRunId = Guid.NewGuid();
        var payrollJournalId = Guid.NewGuid();
        var payrollLiabilityAccountId = Guid.NewGuid();

        await using var seed = db.NewContext(null);
        seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Project labour reconciliation tenant" });
        seed.Companies.Add(new Company
        {
            Id = companyId, TenantId = tenantId, Name = "Project labour reconciliation company",
            BaseCurrency = "USD", FunctionalCurrency = "USD"
        });
        seed.Roles.Add(new Role { Id = roleId, CompanyId = companyId, Name = "Project Manager" });
        seed.Users.Add(new User
        {
            Id = managerId, CompanyId = companyId, Email = $"manager-{companyId:N}@example.test",
            PasswordHash = "test-hash", RoleId = roleId, FirstName = "Project", LastName = "Manager"
        });
        seed.Employees.Add(new Employee
        {
            Id = employeeId, CompanyId = companyId, EmployeeNo = "EMP-RECON",
            FirstName = "Project", LastName = "Worker", StartDate = new DateTime(2026, 1, 1),
            BasicSalary = 1000m
        });
        seed.Projects.Add(new Project
        {
            Id = projectId, CompanyId = companyId, ProjectNo = "PRJ-RECON",
            Name = "Payroll allocation project", ManagerId = managerId,
            StartDate = new DateTime(2026, 1, 1), Budget = 1000m
        });
        seed.Timesheets.Add(new Timesheet
        {
            Id = timesheetId, CompanyId = companyId, EmployeeId = employeeId, ProjectId = projectId,
            Date = new DateTime(2026, 12, 15), Hours = 2m, Description = "Approved project labour",
            IsApproved = true, ApprovedBy = Guid.NewGuid(), CreatedBy = Guid.NewGuid()
        });
        seed.GlAccounts.AddRange(
            new GlAccount
            {
                Id = wipAccountId, CompanyId = companyId, Code = "1500", Name = "Project WIP",
                Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true
            },
            new GlAccount
            {
                Id = salaryAccountId, CompanyId = companyId, Code = "6100", Name = "Salary expense",
                Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true
            },
            new GlAccount
            {
                Id = payrollLiabilityAccountId, CompanyId = companyId, Code = "2200", Name = "Net salaries payable",
                Type = GlAccountType.Liability, Currency = "USD", IsActive = true, IsPostable = true
            });
        seed.CompanySettings.Add(new CompanySetting
        {
            CompanyId = companyId, Key = "inventory.accounting.wipAccountId", Value = wipAccountId.ToString("D")
        });
        seed.AccountingPeriods.Add(new AccountingPeriod
        {
            Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 12,
            StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
            Status = PeriodStatus.Open
        });
        seed.JournalEntries.Add(new JournalEntry
        {
            Id = payrollJournalId, CompanyId = companyId, EntryNo = "JE-PAYROLL-RECON",
            Description = "Original posted payroll source", EntryDate = new DateTime(2026, 12, 31),
            PeriodId = periodId, Source = JournalSource.Payroll, Status = JournalStatus.Posted,
            Reference = payrollReference,
            Lines = new List<JournalLine>
            {
                new JournalLine { GlAccountId = salaryAccountId, Debit = 1000m, Currency = "USD",
                    ExchangeRate = 1m, BaseDebit = 1000m, Narrative = "Gross salaries expense" },
                new JournalLine { GlAccountId = payrollLiabilityAccountId, Credit = 1000m, Currency = "USD",
                    ExchangeRate = 1m, BaseCredit = 1000m, Narrative = "Net salaries payable" }
            }
        });
        seed.PayrollRuns.Add(new PayrollRun
        {
            Id = payrollRunId, CompanyId = companyId, PeriodMonth = 12, PeriodYear = 2026,
            Currency = "USD", Status = PayrollRunStatus.Posted, JournalEntryId = payrollJournalId,
            Lines = new List<PayrollLine>
            {
                new PayrollLine { PayrollRunId = payrollRunId, EmployeeId = employeeId,
                    GrossPay = 1000m, NssaEmployer = 0m, NetPay = 1000m }
            }
        });
        seed.JournalEntries.Add(new JournalEntry
        {
            Id = journalId, CompanyId = companyId, EntryNo = "JE-PROJ-RECON",
            Description = "Project labour allocation", EntryDate = new DateTime(2026, 12, 15),
            PeriodId = periodId, Source = allocationSource, Status = JournalStatus.Posted,
            Reference = $"PROJECT-LABOUR-{timesheetId:N}"
        });
        seed.JournalLines.AddRange(
            new JournalLine
            {
                JournalEntryId = journalId, GlAccountId = wipAccountId, ProjectId = projectId,
                Debit = 50m, Credit = 0m, Currency = "USD", ExchangeRate = 1m,
                BaseDebit = 50m, BaseCredit = 0m,
                Narrative = "Capitalise approved project timesheet labour into WIP"
            },
            new JournalLine
            {
                JournalEntryId = journalId, GlAccountId = salaryAccountId,
                Debit = 0m, Credit = 50m, Currency = "USD", ExchangeRate = 1m,
                BaseDebit = 0m, BaseCredit = 50m,
                Narrative = "Project labour allocation - salary reclassification"
            });
        seed.AuditLogs.Add(new AuditLogEntry
        {
            CompanyId = companyId, UserId = managerId, Module = "Projects",
            Action = "Project.TimesheetLabourAllocated", EntityType = nameof(Timesheet),
            EntityId = timesheetId, Timestamp = new DateTime(2026, 12, 15),
            AfterValueJson = System.Text.Json.JsonSerializer.Serialize(new
            {
                payrollRunId, projectId, amount = 50m, currency = "USD", journalId
            })
        });
        await seed.SaveChangesAsync();
        return new ProjectLabourScenario(tenantId, companyId);
    }

    private sealed record ProjectLabourScenario(Guid TenantId, Guid CompanyId);


    [PostgresFact]
    public async Task Impairment_posting_uses_functional_currency_and_reverses_revaluation_surplus_before_expense()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var assessmentId = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid();
        var accumulatedAccountId = Guid.NewGuid();
        var expenseAccountId = Guid.NewGuid();
        var surplusAccountId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Impairment tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Impairment company",
                BaseCurrency = "EUR", FunctionalCurrency = "EUR"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
                Status = PeriodStatus.Open
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = assetAccountId, CompanyId = companyId, Code = "1500", Name = "Fixed assets", Type = GlAccountType.Asset, Currency = "EUR", IsActive = true, IsPostable = true },
                new GlAccount { Id = accumulatedAccountId, CompanyId = companyId, Code = "1590", Name = "Accumulated impairment", Type = GlAccountType.Asset, Currency = "EUR", IsActive = true, IsPostable = true },
                new GlAccount { Id = expenseAccountId, CompanyId = companyId, Code = "6500", Name = "Impairment expense", Type = GlAccountType.Expense, Currency = "EUR", IsActive = true, IsPostable = true },
                new GlAccount { Id = surplusAccountId, CompanyId = companyId, Code = "3200", Name = "Revaluation surplus", Type = GlAccountType.Equity, Currency = "EUR", IsActive = true, IsPostable = true });
            seed.AssetCategories.Add(new AssetCategory
            {
                Id = categoryId, CompanyId = companyId, Name = "Impairment class",
                AssetAccountId = assetAccountId, DepreciationExpenseAccountId = expenseAccountId,
                AccumulatedDepreciationAccountId = accumulatedAccountId,
                RevaluationSurplusEquityAccountId = surplusAccountId
            });
            seed.FixedAssets.Add(new FixedAsset
            {
                Id = assetId, CompanyId = companyId, AssetNo = "FA-IMP-01", Name = "Impairment test asset",
                CategoryId = categoryId, AcquisitionDate = new DateTime(2025, 1, 1),
                AcquisitionCost = 100m, DepreciationMethod = DepreciationMethod.StraightLine,
                UsefulLifeMonths = 120, ResidualValue = 0m, CurrentNbv = 100m,
                CumulativeRevaluationSurplus = 30m, Status = AssetStatus.Active
            });
            seed.ImpairmentAssessments.Add(new ImpairmentAssessment
            {
                Id = assessmentId, CompanyId = companyId, FixedAssetId = assetId,
                AssessmentDate = new DateTime(2026, 12, 20), CarryingAmount = 100m,
                FairValueLessCostsToSell = 40m, ValueInUse = 40m, DiscountRatePct = 10m,
                RecoverableAmount = 40m, ImpairmentLoss = 60m,
                Indicators = "External market decline", Assumptions = "Independent valuation and discounted cash flows",
                Status = "Approved", ApprovedBy = Guid.NewGuid(),
                CreatedBy = Guid.NewGuid(), ImpairmentLossAccountId = expenseAccountId
            });
            await seed.SaveChangesAsync();
        }

        await using (var ctx = db.NewContext(companyId, tenantId: tenantId))
        {
            var audit = new AuditService(ctx);
            var gl = new GlPostingService(ctx, audit, new JournalControlOptions());
            var governance = new GovernanceService(ctx, audit, new SettingsService(ctx));
            var service = new ImpairmentService(ctx, gl, governance, audit);
            var posted = await service.PostAsync(companyId, assessmentId, Guid.NewGuid());
            Assert.Equal("Posted", posted.Status);
            Assert.NotNull(posted.JournalEntryId);
        }

        await using (var staleDepreciation = db.NewContext(companyId, tenantId: tenantId))
        {
            var fixedAssets = new FixedAssetService(staleDepreciation,
                new GlPostingService(staleDepreciation, new AuditService(staleDepreciation), new JournalControlOptions()));
            var stale = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                fixedAssets.RunMonthlyDepreciationAsync(companyId, new DateTime(2026, 12, 19)));
            Assert.Contains("latest depreciation, revaluation, impairment, component-allocation or component-disposal event", stale.Message);
        }

        await using var verify = db.NewContext(companyId, tenantId: tenantId);
        var asset = await verify.FixedAssets.SingleAsync(x => x.Id == assetId);
        Assert.Equal(40m, asset.CurrentNbv);
        Assert.Equal(60m, asset.AccumulatedDepreciation);
        Assert.Equal(0m, asset.CumulativeRevaluationSurplus);
        var impairmentReference = $"IMP-{assessmentId.ToString("N")[..8]}";
        var journal = await verify.JournalEntries.Include(x => x.Lines)
            .SingleAsync(x => x.Reference == impairmentReference);
        Assert.Equal(30m, journal.Lines.Where(x => x.GlAccountId == surplusAccountId).Sum(x => x.Debit));
        Assert.Equal(30m, journal.Lines.Where(x => x.GlAccountId == expenseAccountId).Sum(x => x.Debit));
        Assert.Equal(60m, journal.Lines.Where(x => x.GlAccountId == accumulatedAccountId).Sum(x => x.Credit));
        Assert.All(journal.Lines, line => Assert.Equal("EUR", line.Currency));
        Assert.Equal(journal.Lines.Sum(x => x.Debit), journal.Lines.Sum(x => x.Credit));
    }

    [PostgresFact]
    public async Task Revaluation_decrease_reverses_remaining_oci_surplus_before_recognising_excess_loss_in_profit_or_loss()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid();
        var accumulatedAccountId = Guid.NewGuid();
        var surplusAccountId = Guid.NewGuid();
        var lossAccountId = Guid.NewGuid();
        var bankAccountId = Guid.NewGuid();
        var openingBalanceAccountId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Revaluation tenant" });
            seed.Companies.Add(new Company { Id = companyId, TenantId = tenantId, Name = "Revaluation company", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
                Status = PeriodStatus.Open
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = assetAccountId, CompanyId = companyId, Code = "1500", Name = "Revalued asset", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = accumulatedAccountId, CompanyId = companyId, Code = "1590", Name = "Accumulated depreciation", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = surplusAccountId, CompanyId = companyId, Code = "3200", Name = "Revaluation surplus", Type = GlAccountType.Equity, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = lossAccountId, CompanyId = companyId, Code = "6500", Name = "Revaluation loss", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = bankAccountId, CompanyId = companyId, Code = "1100", Name = "Bank", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = openingBalanceAccountId, CompanyId = companyId, Code = "3000", Name = "Opening balance equity", Type = GlAccountType.Equity, Currency = "USD", IsActive = true, IsPostable = true });
            seed.CompanySettings.Add(new CompanySetting
            {
                CompanyId = companyId, Key = "fixed-assets.revaluationLossAccountId", Value = lossAccountId.ToString("D")
            });
            seed.AssetCategories.Add(new AssetCategory
            {
                Id = categoryId, CompanyId = companyId, Name = "Revalued class",
                AssetAccountId = assetAccountId, DepreciationExpenseAccountId = lossAccountId,
                AccumulatedDepreciationAccountId = accumulatedAccountId,
                RevaluationSurplusEquityAccountId = surplusAccountId
            });
            seed.FixedAssets.Add(new FixedAsset
            {
                Id = assetId, CompanyId = companyId, AssetNo = "FA-REVAL-01", Name = "Revaluation test asset",
                CategoryId = categoryId, AcquisitionDate = new DateTime(2025, 1, 1), AcquisitionCost = 100m,
                DepreciationMethod = DepreciationMethod.StraightLine, UsefulLifeMonths = 120,
                ResidualValue = 0m, CurrentNbv = 100m, CumulativeRevaluationSurplus = 30m,
                Status = AssetStatus.Active
            });
            await seed.SaveChangesAsync();
        }

        await using (var ctx = db.NewContext(companyId, tenantId: tenantId))
        {
            var audit = new AuditService(ctx);
            var gl = new GlPostingService(ctx, audit, new JournalControlOptions());
            var service = new FixedAssetService(ctx, gl);
            // Seed opening control-account balances for the parent asset and its
            // pre-existing revaluation surplus before testing subsequent lifecycle journals.
            var openingAssetJournal = await gl.PostAsync(companyId, new DateTime(2026, 12, 1), JournalSource.Assets,
                "Opening fixed-asset balances", "FA-REVAL-01-OPENING",
                new[]
                {
                    new GlLineRequest(assetAccountId, 100m, 0m, "USD", 1m, Narrative: "Opening asset cost"),
                    new GlLineRequest(surplusAccountId, 0m, 30m, "USD", 1m, Narrative: "Opening revaluation surplus"),
                    new GlLineRequest(openingBalanceAccountId, 0m, 70m, "USD", 1m, Narrative: "Opening balance offset")
                });
            var parent = await ctx.FixedAssets.SingleAsync(x => x.Id == assetId);
            parent.AcquisitionJournalLineId = openingAssetJournal.Lines.Single(x => x.GlAccountId == assetAccountId).Id;
            await ctx.SaveChangesAsync();

            var component = await service.RegisterAssetAsync(companyId, "FA-REVAL-01-C1",
                "Component asset", categoryId, new DateTime(2025, 1, 1), 10m,
                DepreciationMethod.StraightLine, 120, 0m, null, default, assetId);
            Assert.Equal(assetId, component.ParentAssetId);
            var openingComponentJournal = await gl.PostAsync(companyId, new DateTime(2026, 12, 1), JournalSource.Assets,
                "Opening component cost", "FA-REVAL-01-C1-OPENING",
                new[]
                {
                    new GlLineRequest(assetAccountId, 10m, 0m, "USD", 1m, Narrative: "Opening component cost"),
                    new GlLineRequest(openingBalanceAccountId, 0m, 10m, "USD", 1m, Narrative: "Opening component offset")
                });
            var savedComponent = await ctx.FixedAssets.SingleAsync(x => x.Id == component.Id);
            savedComponent.AcquisitionJournalLineId = openingComponentJournal.Lines.Single(x => x.GlAccountId == assetAccountId).Id;
            await ctx.SaveChangesAsync();

            var revaluation = await service.RevalueAsync(companyId, assetId,
                new DateTime(2026, 12, 20), 50m, "Independent valuer");
            Assert.Equal(-50m, revaluation.SurplusAmount);
            Assert.NotNull(revaluation.JournalEntryId);
        }

        await using var verify = db.NewContext(companyId, tenantId: tenantId);
        var asset = await verify.FixedAssets.SingleAsync(x => x.Id == assetId);
        Assert.Equal(50m, asset.CurrentNbv);
        Assert.Equal(0m, asset.CumulativeRevaluationSurplus);
        var journal = await verify.JournalEntries.Include(x => x.Lines)
            .SingleAsync(x => x.Reference == "FA-REVAL-01");
        Assert.Equal(30m, journal.Lines.Where(x => x.GlAccountId == surplusAccountId).Sum(x => x.Debit));
        Assert.Equal(20m, journal.Lines.Where(x => x.GlAccountId == lossAccountId).Sum(x => x.Debit));
        Assert.Equal(50m, journal.Lines.Where(x => x.GlAccountId == assetAccountId).Sum(x => x.Credit));
        Assert.Equal(50m, journal.Lines.Sum(x => x.Debit));
        Assert.Equal(50m, journal.Lines.Sum(x => x.Credit));

        // Disposal must remove the revalued gross carrying amount, not historical acquisition cost.
        await using (var dispose = db.NewContext(companyId, tenantId: tenantId))
        {
            var service = new FixedAssetService(dispose,
                new GlPostingService(dispose, new AuditService(dispose), new JournalControlOptions()));
            var parentWithActiveComponent = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.DisposeAsync(companyId, assetId, new DateTime(2026, 12, 21), 50m,
                    bankAccountId, lossAccountId));
            Assert.Contains("active components", parentWithActiveComponent.Message);
            var component = await dispose.FixedAssets.SingleAsync(x => x.ParentAssetId == assetId);
            var disposedComponent = await service.DisposeAsync(companyId, component.Id,
                new DateTime(2026, 12, 21), 10m, bankAccountId, lossAccountId);
            Assert.NotNull(disposedComponent.DisposalJournalEntryId);
            var backdatedRevaluation = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RevalueAsync(companyId, assetId, new DateTime(2026, 12, 19), 55m, "Independent valuer"));
            Assert.Contains("latest depreciation, revaluation, impairment, component-allocation or component-disposal event", backdatedRevaluation.Message);
            var backdatedDisposal = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.DisposeAsync(companyId, assetId, new DateTime(2026, 12, 19), 50m,
                    bankAccountId, lossAccountId));
            Assert.Contains("latest depreciation, revaluation, impairment, component-allocation or component-disposal event", backdatedDisposal.Message);
            var beforeChildDisposalRevaluation = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RevalueAsync(companyId, assetId, new DateTime(2026, 12, 20), 52m, "Revaluation before component disposal"));
            Assert.Contains("component-disposal event", beforeChildDisposalRevaluation.Message);
            var beforeChildDisposal = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.DisposeAsync(companyId, assetId, new DateTime(2026, 12, 20), 50m,
                    bankAccountId, lossAccountId));
            Assert.Contains("component-disposal event", beforeChildDisposal.Message);
            var invalid = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.DisposeAsync(companyId, assetId, new DateTime(2026, 12, 21), 60m,
                    bankAccountId, lossAccountId));
            Assert.Contains("disposal gain or loss account", invalid.Message);
            var disposedParent = await service.DisposeAsync(companyId, assetId,
                new DateTime(2026, 12, 21), 50m, bankAccountId, lossAccountId);
            Assert.NotNull(disposedParent.DisposalJournalEntryId);
        }
        await using var disposalCheck = db.NewContext(companyId, tenantId: tenantId);
        var disposedAsset = await disposalCheck.FixedAssets.SingleAsync(x => x.Id == assetId);
        Assert.Equal(AssetStatus.Disposed, disposedAsset.Status);
        Assert.NotNull(disposedAsset.DisposalJournalEntryId);
        Assert.Equal(new DateTime(2026, 12, 21), disposedAsset.DisposalDate);
        var savedDisposalJournal = await disposalCheck.JournalEntries.SingleAsync(x =>
            x.Id == disposedAsset.DisposalJournalEntryId.Value);
        Assert.Equal(JournalStatus.Posted, savedDisposalJournal.Status);
        var lifecycleService = new FixedAssetService(disposalCheck,
            new GlPostingService(disposalCheck, new AuditService(disposalCheck), new JournalControlOptions()));
        var lifecycle = await lifecycleService.GetLifecycleReconciliationAsync(companyId);
        Assert.True(lifecycle.Reconciled, string.Join("; ",
            lifecycle.Rows.SelectMany(x => x.Exceptions).Concat(
                lifecycle.ControlAccounts.Where(x => !x.Reconciled).Select(x =>
                    $"{x.AccountRole} ({x.AccountCode}) difference {x.Difference:N2}: {x.Exception}"))));
        Assert.Contains(lifecycle.Rows, x => x.AssetId == assetId && x.DisposalEvidenceComplete);

        // The register's proceeds field must reconcile to the posted journal, not merely
        // point at a posted journal with the right reference.
        disposedAsset.DisposalProceeds = 51m;
        await disposalCheck.SaveChangesAsync();
        var alteredProceeds = await lifecycleService.GetLifecycleReconciliationAsync(companyId);
        var alteredDisposalRow = alteredProceeds.Rows.Single(x => x.AssetId == assetId);
        Assert.False(alteredDisposalRow.DisposalEvidenceComplete);
        Assert.Contains(alteredDisposalRow.Exceptions, x => x.Contains("journal lines do not reconcile"));
        disposedAsset.DisposalProceeds = 50m;
        await disposalCheck.SaveChangesAsync();

        var disposal = await disposalCheck.JournalEntries.Include(x => x.Lines)
            .SingleAsync(x => x.Reference == "FA-REVAL-01" && x.Id != journal.Id);
        Assert.Equal(50m, disposal.Lines.Where(x => x.GlAccountId == assetAccountId).Sum(x => x.Credit));
        Assert.Equal(disposal.Lines.Sum(x => x.Debit), disposal.Lines.Sum(x => x.Credit));
        Assert.Equal(disposal.Id, disposedAsset.DisposalJournalEntryId);
    }

    [PostgresFact]
    public async Task Revaluation_decrease_beyond_oci_surplus_fails_closed_without_a_loss_account_mapping()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid();
        var surplusAccountId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Revaluation guard tenant" });
            seed.Companies.Add(new Company { Id = companyId, TenantId = tenantId, Name = "Revaluation guard company", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
                Status = PeriodStatus.Open
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = assetAccountId, CompanyId = companyId, Code = "1500", Name = "Asset", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = surplusAccountId, CompanyId = companyId, Code = "3200", Name = "Revaluation surplus", Type = GlAccountType.Equity, Currency = "USD", IsActive = true, IsPostable = true });
            seed.AssetCategories.Add(new AssetCategory
            {
                Id = categoryId, CompanyId = companyId, Name = "Revaluation class",
                AssetAccountId = assetAccountId, DepreciationExpenseAccountId = assetAccountId,
                AccumulatedDepreciationAccountId = assetAccountId,
                RevaluationSurplusEquityAccountId = surplusAccountId
            });
            seed.FixedAssets.Add(new FixedAsset
            {
                Id = assetId, CompanyId = companyId, AssetNo = "FA-REVAL-02", Name = "Guard test asset",
                CategoryId = categoryId, AcquisitionDate = new DateTime(2025, 1, 1), AcquisitionCost = 100m,
                DepreciationMethod = DepreciationMethod.StraightLine, UsefulLifeMonths = 120,
                ResidualValue = 0m, CurrentNbv = 100m, CumulativeRevaluationSurplus = 0m,
                Status = AssetStatus.Active
            });
            await seed.SaveChangesAsync();
        }

        await using (var ctx = db.NewContext(companyId, tenantId: tenantId))
        {
            var service = new FixedAssetService(ctx,
                new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions()));
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RevalueAsync(companyId, assetId, new DateTime(2026, 12, 20), 80m, "Independent valuer"));
            Assert.Contains("fixed-assets.revaluationLossAccountId", error.Message);
        }

        await using var verify = db.NewContext(companyId, tenantId: tenantId);
        Assert.Equal(100m, (await verify.FixedAssets.SingleAsync(x => x.Id == assetId)).CurrentNbv);
        Assert.Empty(await verify.AssetRevaluations.ToListAsync());
        Assert.Empty(await verify.JournalEntries.ToListAsync());
    }

}
