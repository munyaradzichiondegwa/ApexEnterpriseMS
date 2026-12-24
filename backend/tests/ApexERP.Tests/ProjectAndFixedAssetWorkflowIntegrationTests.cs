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
    public async Task Asset_revaluation_decrease_reverses_prior_oci_surplus_before_recognising_excess_loss_in_profit_or_loss()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid();
        var depreciationExpenseId = Guid.NewGuid();
        var accumulatedDepreciationId = Guid.NewGuid();
        var revaluationEquityId = Guid.NewGuid();
        var revaluationLossExpenseId = Guid.NewGuid();

        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "IAS 16 revaluation test",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
                Status = PeriodStatus.Open
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = assetAccountId, CompanyId = companyId, Code = "1500", Name = "PPE", Type = GlAccountType.Asset, Currency = "USD" },
                new GlAccount { Id = depreciationExpenseId, CompanyId = companyId, Code = "6100", Name = "Depreciation", Type = GlAccountType.Expense, Currency = "USD" },
                new GlAccount { Id = accumulatedDepreciationId, CompanyId = companyId, Code = "1590", Name = "Accumulated depreciation", Type = GlAccountType.Asset, Currency = "USD" },
                new GlAccount { Id = revaluationEquityId, CompanyId = companyId, Code = "3200", Name = "Revaluation surplus", Type = GlAccountType.Equity, Currency = "USD" },
                new GlAccount { Id = revaluationLossExpenseId, CompanyId = companyId, Code = "6190", Name = "Revaluation loss", Type = GlAccountType.Expense, Currency = "USD" });
            seed.CompanySettings.Add(new CompanySetting
            {
                CompanyId = companyId, Key = "fixed-assets.accounting.revaluationLossExpenseAccountId",
                Value = revaluationLossExpenseId.ToString()
            });
            seed.AssetCategories.Add(new AssetCategory
            {
                Id = categoryId, CompanyId = companyId, Name = "Revalued PPE",
                AssetAccountId = assetAccountId, DepreciationExpenseAccountId = depreciationExpenseId,
                AccumulatedDepreciationAccountId = accumulatedDepreciationId,
                RevaluationSurplusEquityAccountId = revaluationEquityId
            });
            seed.FixedAssets.Add(new FixedAsset
            {
                Id = assetId, CompanyId = companyId, AssetNo = "PPE-REVAL-001", Name = "Revalued asset",
                CategoryId = categoryId, AcquisitionDate = new DateTime(2025, 1, 1),
                AcquisitionCost = 100m, DepreciationMethod = DepreciationMethod.StraightLine,
                UsefulLifeMonths = 120, ResidualValue = 0m, AccumulatedDepreciation = 0m,
                CurrentNbv = 120m, CumulativeRevaluationSurplus = 30m, Status = AssetStatus.Active
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId);
        var audit = new AuditService(ctx);
        var service = new FixedAssetService(ctx,
            new GlPostingService(ctx, audit, new JournalControlOptions()));

        var revaluation = await service.RevalueAsync(companyId, assetId,
            new DateTime(2026, 12, 15), 80m, "Independent valuer");

        Assert.Equal(-40m, revaluation.SurplusAmount);
        var asset = await ctx.FixedAssets.SingleAsync(x => x.Id == assetId);
        Assert.Equal(80m, asset.CurrentNbv);
        Assert.Equal(0m, asset.CumulativeRevaluationSurplus);
        var journal = await ctx.JournalEntries.Include(x => x.Lines).SingleAsync();
        Assert.Equal(JournalStatus.Posted, journal.Status);
        Assert.Equal(30m, journal.Lines.Where(x => x.GlAccountId == revaluationEquityId).Sum(x => x.Debit));
        Assert.Equal(10m, journal.Lines.Where(x => x.GlAccountId == revaluationLossExpenseId).Sum(x => x.Debit));
        Assert.Equal(40m, journal.Lines.Where(x => x.GlAccountId == assetAccountId).Sum(x => x.Credit));
        Assert.Equal(40m, journal.Lines.Sum(x => x.Debit));
        Assert.Equal(40m, journal.Lines.Sum(x => x.Credit));
    }

    [PostgresFact]
    public async Task Fixed_asset_components_are_company_scoped_and_parent_disposal_waits_for_active_components()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();

        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Asset component test",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.AssetCategories.Add(new AssetCategory
            {
                Id = categoryId, CompanyId = companyId, Name = "Plant and machinery",
                AssetAccountId = Guid.NewGuid(), DepreciationExpenseAccountId = Guid.NewGuid(),
                AccumulatedDepreciationAccountId = Guid.NewGuid()
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId);
        var audit = new AuditService(ctx);
        var service = new FixedAssetService(ctx,
            new GlPostingService(ctx, audit, new JournalControlOptions()));
        var parent = await service.RegisterAssetAsync(companyId, "PLANT-001", "Production line",
            categoryId, new DateTime(2025, 1, 1), 100000m, DepreciationMethod.StraightLine,
            120, 10000m, null);
        var component = await service.RegisterAssetAsync(companyId, "PLANT-001-MOTOR",
            "Production line motor", categoryId, new DateTime(2025, 3, 1), 12000m,
            DepreciationMethod.StraightLine, 60, 0m, null, default,
            parent.Id, "TAG-MOTOR-001");

        Assert.Equal(parent.Id, component.ParentAssetId);
        Assert.Equal("TAG-MOTOR-001", component.AssetTagValue);
        Assert.Equal(60, component.UsefulLifeMonths);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.DisposeAsync(companyId, parent.Id, new DateTime(2026, 12, 1),
                0m, Guid.NewGuid(), Guid.NewGuid()));
        Assert.Contains("component assets", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(AssetStatus.Active, (await ctx.FixedAssets.SingleAsync(x => x.Id == parent.Id)).Status);
    }

    [PostgresFact]
    public async Task Fixed_asset_subledger_reconciles_acquisition_and_accumulated_depreciation_to_posted_gl()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid();
        var accumulatedDepreciationId = Guid.NewGuid();
        var depreciationExpenseId = Guid.NewGuid();
        var payableAccountId = Guid.NewGuid();

        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Fixed asset reconciliation test",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
                Status = PeriodStatus.Open
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = assetAccountId, CompanyId = companyId, Code = "1500", Name = "PPE cost", Type = GlAccountType.Asset, Currency = "USD" },
                new GlAccount { Id = accumulatedDepreciationId, CompanyId = companyId, Code = "1590", Name = "Accumulated depreciation", Type = GlAccountType.Asset, Currency = "USD" },
                new GlAccount { Id = depreciationExpenseId, CompanyId = companyId, Code = "6100", Name = "Depreciation expense", Type = GlAccountType.Expense, Currency = "USD" },
                new GlAccount { Id = payableAccountId, CompanyId = companyId, Code = "2100", Name = "Trade payables", Type = GlAccountType.Liability, Currency = "USD" });
            seed.AssetCategories.Add(new AssetCategory
            {
                Id = categoryId, CompanyId = companyId, Name = "Equipment",
                AssetAccountId = assetAccountId, AccumulatedDepreciationAccountId = accumulatedDepreciationId,
                DepreciationExpenseAccountId = depreciationExpenseId
            });
            seed.FixedAssets.Add(new FixedAsset
            {
                Id = assetId, CompanyId = companyId, AssetNo = "RECON-001", Name = "Recon equipment",
                CategoryId = categoryId, AcquisitionDate = new DateTime(2026, 1, 1),
                AcquisitionCost = 100m, DepreciationMethod = DepreciationMethod.StraightLine,
                UsefulLifeMonths = 60, ResidualValue = 0m, AccumulatedDepreciation = 20m,
                CurrentNbv = 80m, Status = AssetStatus.Active
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId);
        var audit = new AuditService(ctx);
        var gl = new GlPostingService(ctx, audit, new JournalControlOptions());
        await gl.PostAsync(companyId, new DateTime(2026, 12, 1), JournalSource.Assets,
            "Asset acquisition", "RECON-001",
            new[]
            {
                new GlLineRequest(assetAccountId, 100m, 0m, "USD", 1m, null, "PPE acquisition"),
                new GlLineRequest(payableAccountId, 0m, 100m, "USD", 1m, null, "Supplier payable")
            });
        await gl.PostAsync(companyId, new DateTime(2026, 12, 15), JournalSource.Assets,
            "Monthly depreciation", "RECON-001",
            new[]
            {
                new GlLineRequest(depreciationExpenseId, 20m, 0m, "USD", 1m, null, "Depreciation charge"),
                new GlLineRequest(accumulatedDepreciationId, 0m, 20m, "USD", 1m, null, "Accumulated depreciation")
            });

        var service = new FixedAssetService(ctx, gl);
        var result = await service.GetSubledgerReconciliationAsync(companyId);

        Assert.True(result.Reconciled, string.Join(Environment.NewLine, result.Exceptions));
        Assert.Equal(1, result.ActiveAssetCount);
        Assert.Equal(100m, result.AcquisitionCost);
        Assert.Equal(20m, result.AccumulatedDepreciation);
        Assert.Equal(80m, result.NetBookValue);
        Assert.Equal(80m, result.GlNetBookValue);
        Assert.Equal(0m, result.NetBookValueVariance);
        Assert.All(result.Accounts, account => Assert.Equal(0m, account.Variance));
    }

    [PostgresFact]
    public async Task Downward_revaluation_without_prior_surplus_does_not_require_an_oci_equity_mapping()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid();
        var depreciationExpenseId = Guid.NewGuid();
        var accumulatedDepreciationId = Guid.NewGuid();
        var revaluationLossExpenseId = Guid.NewGuid();

        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "P&L revaluation test",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
                Status = PeriodStatus.Open
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = assetAccountId, CompanyId = companyId, Code = "1500", Name = "PPE", Type = GlAccountType.Asset, Currency = "USD" },
                new GlAccount { Id = depreciationExpenseId, CompanyId = companyId, Code = "6100", Name = "Depreciation", Type = GlAccountType.Expense, Currency = "USD" },
                new GlAccount { Id = accumulatedDepreciationId, CompanyId = companyId, Code = "1590", Name = "Accumulated depreciation", Type = GlAccountType.Asset, Currency = "USD" },
                new GlAccount { Id = revaluationLossExpenseId, CompanyId = companyId, Code = "6190", Name = "Revaluation loss", Type = GlAccountType.Expense, Currency = "USD" });
            seed.CompanySettings.Add(new CompanySetting
            {
                CompanyId = companyId, Key = "fixed-assets.accounting.revaluationLossExpenseAccountId",
                Value = revaluationLossExpenseId.ToString()
            });
            seed.AssetCategories.Add(new AssetCategory
            {
                Id = categoryId, CompanyId = companyId, Name = "Non-revalued category",
                AssetAccountId = assetAccountId, DepreciationExpenseAccountId = depreciationExpenseId,
                AccumulatedDepreciationAccountId = accumulatedDepreciationId,
                RevaluationSurplusEquityAccountId = null
            });
            seed.FixedAssets.Add(new FixedAsset
            {
                Id = assetId, CompanyId = companyId, AssetNo = "PPE-LOSS-001", Name = "PPE without surplus",
                CategoryId = categoryId, AcquisitionDate = new DateTime(2025, 1, 1),
                AcquisitionCost = 100m, DepreciationMethod = DepreciationMethod.StraightLine,
                UsefulLifeMonths = 120, ResidualValue = 0m, AccumulatedDepreciation = 0m,
                CurrentNbv = 100m, CumulativeRevaluationSurplus = 0m, Status = AssetStatus.Active
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId);
        var audit = new AuditService(ctx);
        var service = new FixedAssetService(ctx,
            new GlPostingService(ctx, audit, new JournalControlOptions()));
        await service.RevalueAsync(companyId, assetId, new DateTime(2026, 12, 15), 80m, "Valuation evidence");

        var journal = await ctx.JournalEntries.Include(x => x.Lines).SingleAsync();
        Assert.Equal(20m, journal.Lines.Where(x => x.GlAccountId == revaluationLossExpenseId).Sum(x => x.Debit));
        Assert.Equal(20m, journal.Lines.Where(x => x.GlAccountId == assetAccountId).Sum(x => x.Credit));
        Assert.Equal(2, journal.Lines.Count);
    }

    [PostgresFact]
    public async Task Project_closeout_requires_clean_operational_balances_and_records_controlled_completion()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var managerId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Closeout tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Closeout company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Roles.Add(new Role { Id = roleId, CompanyId = companyId, Name = "Project manager", PermissionsJson = "[\"projects.read\",\"projects.write\"]" });
            seed.Users.Add(new User
            {
                Id = managerId, CompanyId = companyId, Email = "closeout-manager@example.test",
                PasswordHash = "test-hash", RoleId = roleId, FirstName = "Closeout", LastName = "Manager", IsActive = true
            });
            seed.Projects.Add(new Project
            {
                Id = projectId, CompanyId = companyId, ProjectNo = "PRJ-CLOSE-01",
                Name = "Ready project", ManagerId = managerId, StartDate = new DateTime(2026, 1, 1),
                Budget = 1000m, Status = ProjectStatus.Active
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, tenantId: tenantId);
        var service = new ProjectService(ctx);
        var closeoutDate = new DateTime(2026, 12, 20);
        var readiness = await service.GetCloseoutReadinessAsync(companyId, projectId, closeoutDate);
        Assert.True(readiness.ReadyToClose, string.Join(Environment.NewLine, readiness.Exceptions));
        var closed = await service.CloseProjectAsync(companyId, projectId, closeoutDate,
            "Delivery completed and all operational balances cleared.", managerId);
        Assert.Equal(ProjectStatus.Completed, closed.Status);
        Assert.Equal(closeoutDate, closed.EndDate);
        Assert.True(await ctx.AuditLogs.AnyAsync(x => x.EntityId == projectId && x.Action == "Project.Closed"));
    }

    [PostgresFact]
    public async Task Project_closeout_is_blocked_by_nonzero_project_tagged_manufacturing_wip()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var managerId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var wipAccountId = Guid.NewGuid();
        var offsetAccountId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "WIP closeout tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "WIP closeout company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Roles.Add(new Role { Id = roleId, CompanyId = companyId, Name = "Project manager", PermissionsJson = "[\"projects.read\",\"projects.write\"]" });
            seed.Users.Add(new User
            {
                Id = managerId, CompanyId = companyId, Email = "wip-closeout-manager@example.test",
                PasswordHash = "test-hash", RoleId = roleId, FirstName = "WIP", LastName = "Manager", IsActive = true
            });
            seed.Projects.Add(new Project
            {
                Id = projectId, CompanyId = companyId, ProjectNo = "PRJ-WIP-CLOSE",
                Name = "Project with WIP", ManagerId = managerId, StartDate = new DateTime(2026, 1, 1),
                Budget = 1000m, Status = ProjectStatus.Active
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
                Status = PeriodStatus.Open
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = wipAccountId, CompanyId = companyId, Code = "1450", Name = "Manufacturing WIP", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = offsetAccountId, CompanyId = companyId, Code = "6150", Name = "Manufacturing absorption", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true });
            seed.CompanySettings.Add(new CompanySetting
            {
                CompanyId = companyId, Key = "inventory.accounting.wipAccountId", Value = wipAccountId.ToString()
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, tenantId: tenantId);
        var gl = new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions());
        await gl.PostAsync(companyId, new DateTime(2026, 12, 15), JournalSource.Manufacturing,
            "Project WIP", "PRJ-WIP-CLOSE",
            new[]
            {
                new GlLineRequest(wipAccountId, 50m, 0m, "USD", 1m, null, "WIP balance", ProjectId: projectId),
                new GlLineRequest(offsetAccountId, 0m, 50m, "USD", 1m, null, "WIP offset", ProjectId: projectId)
            });

        var readiness = await new ProjectService(ctx).GetCloseoutReadinessAsync(companyId, projectId,
            new DateTime(2026, 12, 20));
        Assert.False(readiness.ReadyToClose);
        Assert.Equal(50m, readiness.ProjectWipBalance);
        Assert.Contains(readiness.Exceptions, x => x.Contains("WIP", StringComparison.OrdinalIgnoreCase));
    }

    [PostgresFact]
    public async Task Project_closeout_is_blocked_by_incomplete_tasks_and_unapproved_timesheets()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var managerId = Guid.NewGuid();
        var employeeId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var taskId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Blocked closeout tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Blocked closeout company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Roles.Add(new Role { Id = roleId, CompanyId = companyId, Name = "Project manager", PermissionsJson = "[\"projects.read\",\"projects.write\"]" });
            seed.Users.Add(new User
            {
                Id = managerId, CompanyId = companyId, Email = "blocked-closeout-manager@example.test",
                PasswordHash = "test-hash", RoleId = roleId, FirstName = "Blocked", LastName = "Manager", IsActive = true
            });
            seed.Employees.Add(new Employee
            {
                Id = employeeId, CompanyId = companyId, EmployeeNo = "CLOSE-EMP",
                FirstName = "Project", LastName = "Worker", StartDate = new DateTime(2025, 1, 1),
                BasicSalary = 1000m, Currency = "USD", IsActive = true
            });
            seed.Projects.Add(new Project
            {
                Id = projectId, CompanyId = companyId, ProjectNo = "PRJ-CLOSE-02",
                Name = "Blocked project", ManagerId = managerId, StartDate = new DateTime(2026, 1, 1),
                Budget = 1000m, Status = ProjectStatus.Active
            });
            seed.ProjectTasks.Add(new ProjectTask
            {
                Id = taskId, CompanyId = companyId, ProjectId = projectId, Name = "Unfinished task", IsComplete = false
            });
            seed.Timesheets.AddRange(
                new Timesheet
                {
                    CompanyId = companyId, EmployeeId = employeeId, ProjectId = projectId, TaskId = taskId,
                    Date = new DateTime(2026, 12, 15), Hours = 4m, IsApproved = false
                },
                new Timesheet
                {
                    CompanyId = companyId, EmployeeId = employeeId, ProjectId = projectId, TaskId = taskId,
                    Date = new DateTime(2026, 12, 16), Hours = 3m, IsApproved = true
                });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, tenantId: tenantId);
        var service = new ProjectService(ctx);
        var readiness = await service.GetCloseoutReadinessAsync(companyId, projectId, new DateTime(2026, 12, 20));
        Assert.False(readiness.ReadyToClose);
        Assert.Equal(1, readiness.OpenTaskCount);
        Assert.Equal(1, readiness.UnapprovedTimesheetCount);
        Assert.Equal(1, readiness.UnallocatedApprovedTimesheetCount);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CloseProjectAsync(companyId,
            projectId, new DateTime(2026, 12, 20), "Attempted early closeout.", managerId));
        Assert.Equal(ProjectStatus.Active, (await ctx.Projects.SingleAsync(x => x.Id == projectId)).Status);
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
