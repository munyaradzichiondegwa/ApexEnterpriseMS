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
    public async Task Project_resource_plan_reconciles_task_budget_to_approved_and_pending_timesheets()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var managerId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var employeeId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var taskId = Guid.NewGuid();
        var secondTaskId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Resource plan tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Resource plan company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Roles.Add(new Role { Id = roleId, CompanyId = companyId, Name = "Project Manager" });
            seed.Users.Add(new User
            {
                Id = managerId, CompanyId = companyId, RoleId = roleId,
                Email = "resource-plan-manager@example.test", PasswordHash = "test-hash",
                FirstName = "Resource", LastName = "Manager", IsActive = true
            });
            seed.Employees.Add(new Employee
            {
                Id = employeeId, CompanyId = companyId, EmployeeNo = "RP-EMP-01",
                FirstName = "Resource", LastName = "Planner", StartDate = new DateTime(2026, 1, 1),
                BasicSalary = 100m, IsActive = true
            });
            seed.Projects.Add(new Project
            {
                Id = projectId, CompanyId = companyId, ProjectNo = "RP-001", Name = "Resource plan",
                ManagerId = managerId, StartDate = new DateTime(2026, 1, 1), Budget = 1000m,
                Status = ProjectStatus.Active
            });
            seed.ProjectTasks.AddRange(
                new ProjectTask { Id = taskId, CompanyId = companyId, ProjectId = projectId,
                    Name = "Design", AssignedTo = managerId, BudgetedHours = 20m },
                new ProjectTask { Id = secondTaskId, CompanyId = companyId, ProjectId = projectId,
                    Name = "Build", AssignedTo = managerId, BudgetedHours = 10m });
            seed.Timesheets.AddRange(
                new Timesheet { CompanyId = companyId, EmployeeId = employeeId, ProjectId = projectId,
                    TaskId = taskId, Date = new DateTime(2026, 12, 1), Hours = 8m, IsApproved = true },
                new Timesheet { CompanyId = companyId, EmployeeId = employeeId, ProjectId = projectId,
                    TaskId = taskId, Date = new DateTime(2026, 12, 2), Hours = 2m, IsApproved = false },
                new Timesheet { CompanyId = companyId, EmployeeId = employeeId, ProjectId = projectId,
                    TaskId = secondTaskId, Date = new DateTime(2026, 12, 3), Hours = 3m, IsApproved = true },
                new Timesheet { CompanyId = companyId, EmployeeId = employeeId, ProjectId = projectId,
                    TaskId = null, Date = new DateTime(2026, 12, 4), Hours = 1m, IsApproved = false });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, tenantId: tenantId);
        var service = new ProjectService(ctx);
        var plan = await service.GetResourcePlanAsync(companyId, projectId);

        Assert.Equal(3, plan.Count);
        var design = plan.Single(x => x.TaskId == taskId);
        Assert.Equal(20m, design.BudgetedHours);
        Assert.Equal(8m, design.ApprovedHours);
        Assert.Equal(2m, design.PendingHours);
        Assert.Equal(12m, design.RemainingHours);
        Assert.Equal(40m, design.UtilizationPct);
        var unallocated = plan.Single(x => x.TaskId == null);
        Assert.Equal(1m, unallocated.PendingHours);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetResourcePlanAsync(Guid.NewGuid(), projectId));
    }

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
                ManagerId = managerA, StartDate = new DateTime(2026, 1, 1), Budget = 1000m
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
        Assert.Empty(await ctx.Timesheets.ToListAsync());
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
    public async Task Fixed_asset_component_registration_requires_same_company_parent_and_unique_physical_tag()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid();
        var accumulatedAccountId = Guid.NewGuid();
        var expenseAccountId = Guid.NewGuid();
        var parentAssetId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Component asset tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Component asset company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = assetAccountId, CompanyId = companyId, Code = "1500", Name = "Asset cost", Type = GlAccountType.Asset, Currency = "USD" },
                new GlAccount { Id = accumulatedAccountId, CompanyId = companyId, Code = "1590", Name = "Accumulated depreciation", Type = GlAccountType.Asset, Currency = "USD" },
                new GlAccount { Id = expenseAccountId, CompanyId = companyId, Code = "6100", Name = "Depreciation expense", Type = GlAccountType.Expense, Currency = "USD" });
            seed.AssetCategories.Add(new AssetCategory
            {
                Id = categoryId, CompanyId = companyId, Name = "Plant and equipment",
                DefaultMethod = DepreciationMethod.StraightLine, DefaultUsefulLifeMonths = 60,
                AssetAccountId = assetAccountId, DepreciationExpenseAccountId = expenseAccountId,
                AccumulatedDepreciationAccountId = accumulatedAccountId
            });
            seed.FixedAssets.Add(new FixedAsset
            {
                Id = parentAssetId, CompanyId = companyId, AssetNo = "FA-PARENT", Name = "Production line",
                CategoryId = categoryId, AcquisitionDate = new DateTime(2026, 1, 1),
                AcquisitionCost = 100000m, DepreciationMethod = DepreciationMethod.StraightLine,
                UsefulLifeMonths = 120, ResidualValue = 0m, CurrentNbv = 100000m, Status = AssetStatus.Active
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, tenantId: tenantId);
        var audit = new AuditService(ctx);
        var service = new FixedAssetService(ctx, new GlPostingService(ctx, audit, new JournalControlOptions()));
        var component = await service.RegisterAssetAsync(companyId, "FA-COMP-01", "Drive motor",
            categoryId, new DateTime(2026, 2, 1), 5000m, DepreciationMethod.StraightLine,
            36, 0m, null, default, parentAssetId, "RFID-PLANT-0001");

        Assert.Equal(parentAssetId, component.ParentAssetId);
        Assert.Equal("RFID-PLANT-0001", component.AssetTagValue);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.RegisterAssetAsync(companyId, "FA-COMP-02", "Duplicate tag component",
                categoryId, new DateTime(2026, 2, 1), 1000m, DepreciationMethod.StraightLine,
                36, 0m, null, default, parentAssetId, "rfid-plant-0001"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.RegisterAssetAsync(companyId, "FA-COMP-03", "Foreign parent component",
                categoryId, new DateTime(2026, 2, 1), 1000m, DepreciationMethod.StraightLine,
                36, 0m, null, default, Guid.NewGuid(), "RFID-PLANT-0003"));
        Assert.Single(await ctx.FixedAssets.Where(x => x.ParentAssetId == parentAssetId).ToListAsync());
    }

    [PostgresFact]
    public async Task Revaluation_decrease_uses_available_oci_reserve_then_pnl_and_later_increase_reverses_prior_pnl_loss()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        var unmappedAssetId = Guid.NewGuid();
        var legacyAssetId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid();
        var reserveAccountId = Guid.NewGuid();
        var expenseAccountId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Revaluation tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Revaluation company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31)
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = assetAccountId, CompanyId = companyId, Code = "1500", Name = "Fixed asset cost", Type = GlAccountType.Asset, Currency = "USD" },
                new GlAccount { Id = reserveAccountId, CompanyId = companyId, Code = "3200", Name = "Revaluation surplus", Type = GlAccountType.Equity, Currency = "USD" },
                new GlAccount { Id = expenseAccountId, CompanyId = companyId, Code = "6900", Name = "Revaluation losses", Type = GlAccountType.Expense, Currency = "USD" });
            seed.CompanySettings.Add(new CompanySetting
            {
                CompanyId = companyId, Key = "fixed-assets.revaluationLossExpenseAccountId",
                Value = expenseAccountId.ToString()
            });
            seed.AssetCategories.Add(new AssetCategory
            {
                Id = categoryId, CompanyId = companyId, Name = "Revaluable equipment",
                DefaultMethod = DepreciationMethod.StraightLine, DefaultUsefulLifeMonths = 120,
                AssetAccountId = assetAccountId, DepreciationExpenseAccountId = expenseAccountId,
                AccumulatedDepreciationAccountId = assetAccountId,
                RevaluationSurplusEquityAccountId = reserveAccountId
            });
            seed.FixedAssets.Add(new FixedAsset
            {
                Id = assetId, CompanyId = companyId, AssetNo = "FA-REVAL-01", Name = "Revalued plant",
                CategoryId = categoryId, AcquisitionDate = new DateTime(2025, 1, 1),
                AcquisitionCost = 200m, DepreciationMethod = DepreciationMethod.StraightLine,
                UsefulLifeMonths = 120, ResidualValue = 0m, CurrentNbv = 200m,
                CumulativeRevaluationSurplus = 100m, Status = AssetStatus.Active
            });
            seed.FixedAssets.Add(new FixedAsset
            {
                Id = unmappedAssetId, CompanyId = companyId, AssetNo = "FA-REVAL-02", Name = "Unmapped plant",
                CategoryId = categoryId, AcquisitionDate = new DateTime(2025, 1, 1),
                AcquisitionCost = 100m, DepreciationMethod = DepreciationMethod.StraightLine,
                UsefulLifeMonths = 120, ResidualValue = 0m, CurrentNbv = 100m, Status = AssetStatus.Active
            });
            seed.FixedAssets.Add(new FixedAsset
            {
                Id = legacyAssetId, CompanyId = companyId, AssetNo = "FA-REVAL-03", Name = "Legacy reserve deficit plant",
                CategoryId = categoryId, AcquisitionDate = new DateTime(2025, 1, 1),
                AcquisitionCost = 200m, DepreciationMethod = DepreciationMethod.StraightLine,
                UsefulLifeMonths = 120, ResidualValue = 0m, CurrentNbv = 50m,
                CumulativeRevaluationSurplus = -50m, Status = AssetStatus.Active
            });
            seed.AssetRevaluations.AddRange(
                new AssetRevaluation
                {
                    CompanyId = companyId, FixedAssetId = assetId,
                    RevaluationDate = new DateTime(2026, 1, 1), NbvBeforeRevaluation = 100m,
                    FairValue = 200m, SurplusAmount = 100m, ValuerName = "Prior independent valuer"
                },
                new AssetRevaluation
                {
                    CompanyId = companyId, FixedAssetId = legacyAssetId,
                    RevaluationDate = new DateTime(2026, 1, 1), NbvBeforeRevaluation = 100m,
                    FairValue = 200m, SurplusAmount = 100m, ValuerName = "Prior independent valuer"
                },
                new AssetRevaluation
                {
                    CompanyId = companyId, FixedAssetId = legacyAssetId,
                    RevaluationDate = new DateTime(2026, 6, 1), NbvBeforeRevaluation = 200m,
                    FairValue = 50m, SurplusAmount = -150m, ValuerName = "Prior independent valuer"
                });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, tenantId: tenantId);
        var audit = new AuditService(ctx);
        var service = new FixedAssetService(ctx, new GlPostingService(ctx, audit, new JournalControlOptions()));

        var decrease = await service.RevalueAsync(companyId, assetId, new DateTime(2026, 12, 10), 50m, "Independent valuer");
        Assert.Equal(-150m, decrease.SurplusAmount);
        Assert.Equal(0m, (await ctx.FixedAssets.SingleAsync(x => x.Id == assetId)).CumulativeRevaluationSurplus);
        var firstJournal = await ctx.JournalEntries.Include(x => x.Lines).OrderBy(x => x.JournalDate).SingleAsync();
        Assert.Equal(100m, firstJournal.Lines.Where(x => x.GlAccountId == reserveAccountId).Sum(x => x.BaseDebit));
        Assert.Equal(50m, firstJournal.Lines.Where(x => x.GlAccountId == expenseAccountId).Sum(x => x.BaseDebit));
        Assert.Equal(150m, firstJournal.Lines.Sum(x => x.BaseCredit));

        await service.RevalueAsync(companyId, assetId, new DateTime(2026, 12, 11), 80m, "Independent valuer");
        var secondJournal = await ctx.JournalEntries.Include(x => x.Lines).OrderBy(x => x.JournalDate).Skip(1).SingleAsync();
        Assert.Equal(30m, secondJournal.Lines.Where(x => x.GlAccountId == expenseAccountId).Sum(x => x.BaseCredit));
        Assert.Equal(0m, secondJournal.Lines.Where(x => x.GlAccountId == reserveAccountId).Sum(x => x.BaseCredit));

        await service.RevalueAsync(companyId, assetId, new DateTime(2026, 12, 12), 200m, "Independent valuer");
        var thirdJournal = await ctx.JournalEntries.Include(x => x.Lines).OrderBy(x => x.JournalDate).Skip(2).SingleAsync();
        Assert.Equal(20m, thirdJournal.Lines.Where(x => x.GlAccountId == expenseAccountId).Sum(x => x.BaseCredit));
        Assert.Equal(100m, thirdJournal.Lines.Where(x => x.GlAccountId == reserveAccountId).Sum(x => x.BaseCredit));
        Assert.Equal(100m, (await ctx.FixedAssets.SingleAsync(x => x.Id == assetId)).CumulativeRevaluationSurplus);
        Assert.All(await ctx.JournalEntries.Include(x => x.Lines).ToListAsync(), journal =>
            Assert.Equal(journal.Lines.Sum(x => x.BaseDebit), journal.Lines.Sum(x => x.BaseCredit)));

        await service.RevalueAsync(companyId, legacyAssetId, new DateTime(2026, 12, 13), 80m, "Independent valuer");
        var legacyCorrection = await ctx.JournalEntries.Include(x => x.Lines).OrderBy(x => x.JournalDate).LastAsync();
        Assert.Equal(50m, legacyCorrection.Lines.Where(x => x.GlAccountId == reserveAccountId).Sum(x => x.BaseCredit));
        Assert.Equal(20m, legacyCorrection.Lines.Where(x => x.GlAccountId == expenseAccountId).Sum(x => x.BaseDebit));
        Assert.Equal(0m, (await ctx.FixedAssets.SingleAsync(x => x.Id == legacyAssetId)).CumulativeRevaluationSurplus);

        var mapping = await ctx.CompanySettings.SingleAsync(x => x.CompanyId == companyId &&
            x.Key == "fixed-assets.revaluationLossExpenseAccountId");
        ctx.CompanySettings.Remove(mapping);
        await ctx.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.RevalueAsync(companyId, unmappedAssetId, new DateTime(2026, 12, 14), 50m, "Independent valuer"));
        Assert.Equal(100m, (await ctx.FixedAssets.SingleAsync(x => x.Id == unmappedAssetId)).CurrentNbv);
        Assert.Empty(await ctx.AssetRevaluations.Where(x => x.FixedAssetId == unmappedAssetId).ToListAsync());
        Assert.Equal(4, await ctx.JournalEntries.CountAsync());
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
        var assetId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Fixed asset tenant" });
            seed.Companies.Add(new Company { Id = companyId, TenantId = tenantId, Name = "Fixed asset company", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31)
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
            seed.FixedAssets.Add(new FixedAsset
            {
                Id = assetId, CompanyId = companyId, AssetNo = "FA-001", Name = "Test equipment",
                CategoryId = categoryId, AcquisitionDate = new DateTime(2026, 1, 1),
                AcquisitionCost = 1200m, DepreciationMethod = DepreciationMethod.StraightLine,
                UsefulLifeMonths = 12, ResidualValue = 0m, AccumulatedDepreciation = 0m,
                CurrentNbv = 1200m, Status = AssetStatus.Active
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
            Assert.Equal(1100m, entries[0].NbvAfter);
        }

        await using (var retry = db.NewContext(companyId, tenantId: tenantId))
        {
            var audit = new AuditService(retry);
            var service = new FixedAssetService(retry, new GlPostingService(retry, audit, new JournalControlOptions()));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RunMonthlyDepreciationAsync(companyId, new DateTime(2026, 12, 31)));
        }

        await using var verify = db.NewContext(companyId, tenantId: tenantId);
        Assert.Equal(1100m, (await verify.FixedAssets.SingleAsync(a => a.Id == assetId)).CurrentNbv);
        Assert.Single(await verify.DepreciationEntries.ToListAsync());
        Assert.Single(await verify.JournalEntries.ToListAsync());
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
        Assert.Equal(600m, await ctx.JournalEntries.Include(x => x.Lines)
            .Where(x => x.Reference != null && x.Reference.StartsWith("PROJECT-LABOUR-") && x.Status == JournalStatus.Posted && x.ReversalOfId == null)
            .SelectMany(x => x.Lines)
            .Where(x => x.GlAccountId == salaryExpenseId && x.Narrative == "Project labour allocation - salary reclassification")
            .SumAsync(x => x.Credit));

        var reversal = await posting.ReverseAsync(companyId, allocatedJournal.Id,
            allocatedJournal.EntryDate.Date, "Correct approved labour allocation", userId: allocatorId);
        Assert.Equal(allocatedJournal.Id, reversal.ReversalOfId);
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

    private static async Task<ProjectLabourScenario> SeedProjectLabourReconciliationAsync(
        TestDb db, JournalSource allocationSource)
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
            Reference = "PAYROLL-202612-RECON",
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

}
