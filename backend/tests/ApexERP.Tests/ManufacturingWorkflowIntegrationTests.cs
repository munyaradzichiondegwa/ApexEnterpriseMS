using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class ManufacturingWorkflowIntegrationTests
{
    [PostgresFact]
    public async Task Work_order_release_rolls_back_every_component_issue_when_a_later_component_is_short()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedScenarioAsync(db, secondComponentQuantity: 0m, workOrderStatus: WorkOrderStatus.Draft);

        await using (var ctx = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId))
        {
            var service = CreateService(ctx);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ReleaseAsync(scenario.CompanyId, scenario.WorkOrderId, new DateTime(2026, 12, 16)));
            Assert.Contains("Insufficient", error.Message);
        }

        await using var verify = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        Assert.Equal(10m, (await verify.InventoryItems.SingleAsync(i => i.Id == scenario.FirstComponentId)).QuantityOnHand);
        Assert.Equal(0m, (await verify.InventoryItems.SingleAsync(i => i.Id == scenario.SecondComponentId)).QuantityOnHand);
        Assert.Empty(await verify.InventoryMovements.ToListAsync());
        Assert.Empty(await verify.JournalEntries.ToListAsync());
        var workOrder = await verify.WorkOrders.SingleAsync(w => w.Id == scenario.WorkOrderId);
        Assert.Equal(WorkOrderStatus.Draft, workOrder.Status);
        Assert.Equal(0m, workOrder.TotalMaterialCost);
    }

    [PostgresFact]
    public async Task Work_order_release_rejects_a_start_before_its_scheduled_production_date()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedScenarioAsync(db, secondComponentQuantity: 10m, workOrderStatus: WorkOrderStatus.Draft);
        await using (var setup = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId))
        {
            var workOrder = await setup.WorkOrders.SingleAsync(x => x.Id == scenario.WorkOrderId);
            workOrder.ScheduledStart = new DateTime(2026, 12, 17);
            workOrder.ScheduledEnd = new DateTime(2026, 12, 20);
            await setup.SaveChangesAsync();
        }
        await using (var ctx = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId))
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                CreateService(ctx).ReleaseAsync(scenario.CompanyId, scenario.WorkOrderId, new DateTime(2026, 12, 16)));
            Assert.Contains("scheduled production start date", error.Message);
        }
        await using var verify = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        Assert.Empty(await verify.InventoryMovements.ToListAsync());
        Assert.Empty(await verify.JournalEntries.ToListAsync());
        Assert.Equal(WorkOrderStatus.Draft, (await verify.WorkOrders.SingleAsync()).Status);
        Assert.Equal(10m, (await verify.InventoryItems.SingleAsync(x => x.Id == scenario.FirstComponentId)).QuantityOnHand);
        Assert.Equal(10m, (await verify.InventoryItems.SingleAsync(x => x.Id == scenario.SecondComponentId)).QuantityOnHand);
    }

    [PostgresFact]
    public async Task Work_order_release_rejects_a_bom_before_its_effective_date_without_mutation()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedScenarioAsync(db, secondComponentQuantity: 10m, workOrderStatus: WorkOrderStatus.Draft);
        await using (var setup = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId))
        {
            var bom = await setup.BomHeaders.SingleAsync(x => x.CompanyId == scenario.CompanyId);
            bom.EffectiveDate = new DateTime(2026, 12, 17);
            await setup.SaveChangesAsync();
        }
        await using (var ctx = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId))
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                CreateService(ctx).ReleaseAsync(scenario.CompanyId, scenario.WorkOrderId, new DateTime(2026, 12, 16)));
            Assert.Contains("BOM effective date", error.Message);
        }
        await using var verify = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        Assert.Empty(await verify.InventoryMovements.ToListAsync());
        Assert.Empty(await verify.JournalEntries.ToListAsync());
        Assert.Equal(WorkOrderStatus.Draft, (await verify.WorkOrders.SingleAsync()).Status);
        Assert.Equal(10m, (await verify.InventoryItems.SingleAsync(x => x.Id == scenario.FirstComponentId)).QuantityOnHand);
    }

    [PostgresFact]
    public async Task Work_order_completion_rejects_zero_output_and_negative_conversion_costs_without_mutation()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedScenarioAsync(db, secondComponentQuantity: 10m, workOrderStatus: WorkOrderStatus.InProgress);

        await using var ctx = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var service = CreateService(ctx);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CompleteAsync(scenario.CompanyId, scenario.WorkOrderId, 0m, 0m, 0m, new DateTime(2026, 12, 16)));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CompleteAsync(scenario.CompanyId, scenario.WorkOrderId, 1m, -1m, 0m, new DateTime(2026, 12, 16)));

        Assert.Empty(await ctx.InventoryMovements.ToListAsync());
        Assert.Empty(await ctx.JournalEntries.ToListAsync());
        var workOrder = await ctx.WorkOrders.SingleAsync(w => w.Id == scenario.WorkOrderId);
        Assert.Equal(WorkOrderStatus.InProgress, workOrder.Status);
        Assert.Equal(0m, workOrder.QtyProduced);
    }

    [PostgresFact]
    public async Task Work_order_completion_receives_finished_goods_at_actual_material_labour_and_overhead_cost()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedScenarioAsync(db, secondComponentQuantity: 10m, workOrderStatus: WorkOrderStatus.Draft);

        await using (var ctx = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId))
        {
            var service = CreateService(ctx);
            await service.ReleaseAsync(scenario.CompanyId, scenario.WorkOrderId, new DateTime(2026, 12, 15));
            var completed = await service.CompleteAsync(
                scenario.CompanyId, scenario.WorkOrderId, 1m, 5m, 3m, new DateTime(2026, 12, 16));
            Assert.Equal(WorkOrderStatus.Completed, completed.Status);
            Assert.Equal(1m, completed.QtyProduced);
            Assert.Equal(8m, completed.TotalLabourCost + completed.TotalOverheadCost);
            var reconciliation = await service.GetWipReconciliationAsync(scenario.CompanyId, scenario.WorkOrderId);
            Assert.True(reconciliation.Reconciled, string.Join("; ", reconciliation.Exceptions));
            Assert.Equal(5m, reconciliation.MaterialIssues);
            Assert.Equal(5m, reconciliation.LabourAbsorbed);
            Assert.Equal(3m, reconciliation.OverheadAbsorbed);
            Assert.Equal(13m, reconciliation.FinishedGoodsReceived);
            Assert.Equal(0m, reconciliation.ExpectedWip);
            Assert.Equal(0m, reconciliation.LedgerWip);
            Assert.Equal(0m, reconciliation.Variance);
            var audit = new AuditService(ctx);
            var settings = new SettingsService(ctx);
            var governance = new GovernanceService(ctx, audit, settings);
            var gl = new GlPostingService(ctx, audit, new JournalControlOptions());
            var sourceToLedger = new ReconciliationService(ctx, gl, governance, settings, audit, service);
            var integrated = await sourceToLedger.RunAsync(scenario.CompanyId, "Manufacturing", DateTime.UtcNow.Date, Guid.NewGuid());
            Assert.Equal("Reconciled", integrated.Status);
            Assert.Equal(0m, integrated.Difference);
            Assert.Contains("work orders assessed: 1", integrated.Explanation, StringComparison.OrdinalIgnoreCase);
        }

        await using var verify = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var finished = await verify.InventoryItems.SingleAsync(i => i.Id == scenario.FinishedItemId);
        Assert.Equal(1m, finished.QuantityOnHand);
        Assert.Equal(13m, finished.AverageCost);
        var movement = await verify.InventoryMovements.SingleAsync(m => m.InventoryItemId == scenario.FinishedItemId);
        Assert.Equal(MovementType.ProductionReceipt, movement.MovementType);
        Assert.Equal(13m, movement.UnitCost);
        var journals = await verify.JournalEntries.Include(x => x.Lines).ToListAsync();
        Assert.Equal(4, journals.Count);
        var absorption = journals.Single(x => x.Source == JournalSource.Manufacturing &&
            x.Reference == $"MFG-ABSORB-WO-2026-00001");
        Assert.Equal(8m, absorption.Lines.Where(x => x.GlAccountId == scenario.WipAccountId).Sum(x => x.BaseDebit));
        Assert.Equal(8m, absorption.Lines.Where(x => x.GlAccountId == scenario.ExpenseAccountId).Sum(x => x.BaseCredit));
        Assert.Equal(5m, absorption.Lines.Where(x => x.Narrative == "Apply direct manufacturing labour to WIP").Sum(x => x.BaseCredit));
        Assert.Equal(3m, absorption.Lines.Where(x => x.Narrative == "Apply manufacturing overhead to WIP").Sum(x => x.BaseCredit));
    }

    [PostgresFact]
    public async Task Wip_reconciliation_records_missing_company_configuration_as_a_blocking_exception()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedScenarioAsync(db, secondComponentQuantity: 10m, workOrderStatus: WorkOrderStatus.Draft);

        await using var ctx = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var setting = await ctx.CompanySettings.SingleAsync(x =>
            x.CompanyId == scenario.CompanyId && x.Key == "inventory.accounting.wipAccountId");
        ctx.CompanySettings.Remove(setting);
        await ctx.SaveChangesAsync();

        var reconciliation = await CreateService(ctx).GetWipReconciliationAsync(
            scenario.CompanyId, scenario.WorkOrderId);

        Assert.False(reconciliation.Reconciled);
        Assert.Contains(reconciliation.Exceptions, issue =>
            issue.Contains("WIP asset control account", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("USD", reconciliation.Currency);
    }

    [PostgresFact]
    public async Task Wip_reconciliation_records_invalid_work_order_state_as_a_blocking_exception()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedScenarioAsync(db, secondComponentQuantity: 10m, workOrderStatus: WorkOrderStatus.Draft);

        await using var ctx = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var workOrder = await ctx.WorkOrders.SingleAsync(x => x.Id == scenario.WorkOrderId);
        workOrder.QtyToProduce = 0m;
        await ctx.SaveChangesAsync();

        var reconciliation = await CreateService(ctx).GetWipReconciliationAsync(
            scenario.CompanyId, scenario.WorkOrderId);

        Assert.False(reconciliation.Reconciled);
        Assert.Contains(reconciliation.Exceptions, issue =>
            issue.Contains("Work-order validation failed", StringComparison.Ordinal));
    }

    [PostgresFact]
    public async Task Project_reconciliation_records_invalid_work_order_validation_without_aborting_the_run()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedScenarioAsync(db, secondComponentQuantity: 10m, workOrderStatus: WorkOrderStatus.Draft);
        var actorId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var roleId = Guid.NewGuid();

        await using var ctx = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        ctx.Roles.Add(new Role
        {
            Id = roleId, CompanyId = scenario.CompanyId, Name = "Project Manager",
            PermissionsJson = "[]"
        });
        ctx.Users.Add(new User
        {
            Id = actorId, CompanyId = scenario.CompanyId, RoleId = roleId,
            Email = $"project-wip-{actorId:N}@example.test", PasswordHash = "test-hash",
            FirstName = "Project", LastName = "Manager", IsActive = true
        });
        ctx.Projects.Add(new Project
        {
            Id = projectId, CompanyId = scenario.CompanyId, ProjectNo = $"PRJ-WIP-{projectId:N}",
            Name = "Project WIP exception acceptance", ManagerId = actorId,
            StartDate = new DateTime(2026, 12, 1), Budget = 1000m, Status = ProjectStatus.Active
        });
        var workOrder = await ctx.WorkOrders.SingleAsync(x => x.Id == scenario.WorkOrderId);
        workOrder.ProjectId = projectId;
        workOrder.QtyToProduce = 0m;
        await ctx.SaveChangesAsync();

        var audit = new AuditService(ctx);
        var settings = new SettingsService(ctx);
        var governance = new GovernanceService(ctx, audit, settings);
        var gl = new GlPostingService(ctx, audit, new JournalControlOptions());
        var manufacturing = CreateService(ctx);
        var reconciliation = new ReconciliationService(ctx, gl, governance, settings, audit, manufacturing);
        var result = await reconciliation.RunAsync(
            scenario.CompanyId, "Project", new DateTime(2026, 12, 31), actorId);

        Assert.Equal("Unreconciled", result.Status);
        Assert.Contains("Work-order validation failed", result.Explanation, StringComparison.Ordinal);
        Assert.Contains("Recorded WIP/configuration exceptions", result.Explanation, StringComparison.Ordinal);
    }

    [PostgresFact]
    public async Task Work_order_completion_rejects_partial_output_until_scrap_rework_and_residual_wip_are_supported()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedScenarioAsync(db, secondComponentQuantity: 10m, workOrderStatus: WorkOrderStatus.InProgress);

        await using (var ctx = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId))
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                CreateService(ctx).CompleteAsync(scenario.CompanyId, scenario.WorkOrderId,
                    0.5m, 5m, 3m, new DateTime(2026, 12, 16)));
            Assert.Contains("Legacy work orders without controlled routing must complete the full released quantity", error.Message);
            Assert.Empty(await ctx.InventoryMovements.ToListAsync());
            Assert.Empty(await ctx.JournalEntries.ToListAsync());
        }

        await using var verify = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var order = await verify.WorkOrders.SingleAsync(x => x.Id == scenario.WorkOrderId);
        Assert.Equal(WorkOrderStatus.InProgress, order.Status);
        Assert.Equal(0m, order.QtyProduced);
        Assert.Equal(0m, order.TotalLabourCost);
        Assert.Equal(0m, order.TotalOverheadCost);
        Assert.Equal(0m, (await verify.InventoryItems.SingleAsync(x => x.Id == scenario.FinishedItemId)).QuantityOnHand);
    }

    [PostgresFact]
    public async Task Work_order_release_and_completion_reject_dates_outside_the_approved_schedule()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedScenarioAsync(db, secondComponentQuantity: 10m, workOrderStatus: WorkOrderStatus.Draft);
        await using (var setup = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId))
        {
            var order = await setup.WorkOrders.SingleAsync(x => x.Id == scenario.WorkOrderId);
            order.ScheduledStart = new DateTime(2026, 12, 15);
            order.ScheduledEnd = new DateTime(2026, 12, 16);
            await setup.SaveChangesAsync();
        }

        await using (var ctx = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId))
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                CreateService(ctx).ReleaseAsync(scenario.CompanyId, scenario.WorkOrderId, new DateTime(2026, 12, 17)));
            Assert.Contains("scheduled production end date", error.Message);
            Assert.Empty(await ctx.InventoryMovements.ToListAsync());
            Assert.Empty(await ctx.JournalEntries.ToListAsync());
        }

        await using (var setup = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId))
        {
            var order = await setup.WorkOrders.SingleAsync(x => x.Id == scenario.WorkOrderId);
            order.Status = WorkOrderStatus.InProgress;
            order.ActualStart = new DateTime(2026, 12, 15);
            await setup.SaveChangesAsync();
        }
        await using (var ctx = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId))
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                CreateService(ctx).CompleteAsync(scenario.CompanyId, scenario.WorkOrderId,
                    1m, 0m, 0m, new DateTime(2026, 12, 17)));
            Assert.Contains("approved scheduled end date", error.Message);
            Assert.Empty(await ctx.InventoryMovements.ToListAsync());
            Assert.Empty(await ctx.JournalEntries.ToListAsync());
        }

        await using var verify = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        Assert.Equal(WorkOrderStatus.InProgress, (await verify.WorkOrders.SingleAsync()).Status);
    }

    [PostgresFact]
    public async Task Wip_reconciliation_flags_project_dimension_drift_in_manufacturing_source_journals()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedScenarioAsync(db, secondComponentQuantity: 10m, workOrderStatus: WorkOrderStatus.Draft);
        var projectId = Guid.NewGuid();
        var managerId = Guid.NewGuid();
        var roleId = Guid.NewGuid();

        await using (var setup = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId))
        {
            setup.Roles.Add(new Role { Id = roleId, CompanyId = scenario.CompanyId, Name = "Manufacturing project manager" });
            setup.Users.Add(new User
            {
                Id = managerId, CompanyId = scenario.CompanyId, RoleId = roleId,
                Email = $"manufacturing-project-{managerId:N}@example.test", PasswordHash = "test-hash",
                FirstName = "Manufacturing", LastName = "Manager", IsActive = true
            });
            setup.Projects.Add(new Project
            {
                Id = projectId, CompanyId = scenario.CompanyId, ProjectNo = $"MFG-PRJ-{projectId:N}",
                Name = "Manufacturing dimension acceptance", ManagerId = managerId,
                StartDate = new DateTime(2026, 12, 1), Budget = 1000m, Status = ProjectStatus.Active
            });
            var order = await setup.WorkOrders.SingleAsync(x => x.Id == scenario.WorkOrderId);
            order.ProjectId = projectId;
            await setup.SaveChangesAsync();
        }

        await using (var ctx = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId))
        {
            var service = CreateService(ctx);
            await service.ReleaseAsync(scenario.CompanyId, scenario.WorkOrderId, new DateTime(2026, 12, 15));
            await service.CompleteAsync(scenario.CompanyId, scenario.WorkOrderId,
                1m, 5m, 3m, new DateTime(2026, 12, 16));
        }

        // Posted journal lines are intentionally immutable. Simulate source-to-ledger
        // dimensional drift by changing the operational work-order attribution instead;
        // reconciliation must detect that the immutable posted journals no longer agree.
        await using (var drift = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId))
        {
            var order = await drift.WorkOrders.SingleAsync(x => x.Id == scenario.WorkOrderId);
            order.ProjectId = null;
            await drift.SaveChangesAsync();
        }

        await using var verify = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var reconciliation = await CreateService(verify).GetWipReconciliationAsync(
            scenario.CompanyId, scenario.WorkOrderId);
        Assert.False(reconciliation.Reconciled);
        Assert.Contains(reconciliation.Exceptions, issue =>
            issue.Contains("project and grant dimensions", StringComparison.Ordinal));
    }

    private static ManufacturingService CreateService(ApexErpDbContext db)
    {
        var audit = new AuditService(db);
        var gl = new GlPostingService(db, audit, new JournalControlOptions());
        return new ManufacturingService(db, new InventoryService(db, gl), gl);
    }

    [PostgresFact]
    public async Task Work_order_issues_components_from_its_selected_warehouse()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedScenarioAsync(db, 10m, WorkOrderStatus.Draft);
        var warehouseId = Guid.NewGuid();

        await using (var seed = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId))
        {
            seed.Warehouses.Add(new Warehouse
            {
                Id = warehouseId, CompanyId = scenario.CompanyId,
                Code = "MFG-WH", Name = "Production warehouse", IsActive = true
            });
            var order = await seed.WorkOrders.SingleAsync(x => x.Id == scenario.WorkOrderId);
            order.WarehouseId = warehouseId;
            seed.InventoryMovements.AddRange(
                new InventoryMovement
                {
                    CompanyId = scenario.CompanyId, InventoryItemId = scenario.FirstComponentId,
                    WarehouseId = warehouseId, MovementDate = new DateTime(2026, 12, 1),
                    MovementType = MovementType.GRN, Quantity = 10m, UnitCost = 2m,
                    Reference = "MFG-OPENING-1"
                },
                new InventoryMovement
                {
                    CompanyId = scenario.CompanyId, InventoryItemId = scenario.SecondComponentId,
                    WarehouseId = warehouseId, MovementDate = new DateTime(2026, 12, 1),
                    MovementType = MovementType.GRN, Quantity = 10m, UnitCost = 3m,
                    Reference = "MFG-OPENING-2"
                });
            await seed.SaveChangesAsync();
        }

        await using (var ctx = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId))
        {
            var audit = new AuditService(ctx);
            var gl = new GlPostingService(ctx, audit, new JournalControlOptions());
            var service = new ManufacturingService(ctx, new InventoryService(ctx, gl), gl);
            var released = await service.ReleaseAsync(scenario.CompanyId, scenario.WorkOrderId,
                new DateTime(2026, 12, 20));
            Assert.Equal(WorkOrderStatus.InProgress, released.Status);
            Assert.Equal(warehouseId, released.WarehouseId);
        }

        await using var verify = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var issues = await verify.InventoryMovements.Where(x =>
            x.CompanyId == scenario.CompanyId &&
            (x.InventoryItemId == scenario.FirstComponentId || x.InventoryItemId == scenario.SecondComponentId) &&
            x.MovementType == MovementType.ProductionIssue).ToListAsync();
        Assert.Equal(2, issues.Count);
        Assert.All(issues, movement => Assert.Equal(warehouseId, movement.WarehouseId));
        Assert.Equal(-1m, issues.Single(x => x.InventoryItemId == scenario.FirstComponentId).Quantity);
        Assert.Equal(-1m, issues.Single(x => x.InventoryItemId == scenario.SecondComponentId).Quantity);
    }

    [PostgresFact]
    public async Task Routed_work_order_reconciles_capacity_inspection_rework_scrap_and_standard_cost_variance()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedScenarioAsync(db, secondComponentQuantity: 10m, workOrderStatus: WorkOrderStatus.Draft);
        var operatorId = Guid.NewGuid();
        var inspectorId = Guid.NewGuid();
        var reworkPreparer = Guid.NewGuid();
        var reworkApprover = Guid.NewGuid();
        var reworkPoster = Guid.NewGuid();
        var scrapPreparer = Guid.NewGuid();
        var scrapApprover = Guid.NewGuid();
        var scrapPoster = Guid.NewGuid();
        var completionUserId = Guid.NewGuid();
        Guid operationId;

        await using (var setup = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId))
        {
            var wo = await setup.WorkOrders.SingleAsync(x => x.Id == scenario.WorkOrderId);
            wo.RequiresRouting = true;
            var labourAccountId = Guid.NewGuid();
            var overheadAccountId = Guid.NewGuid();
            setup.GlAccounts.AddRange(
                new GlAccount { Id = labourAccountId, CompanyId = scenario.CompanyId, Code = "5110", Name = "Labour absorption", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = overheadAccountId, CompanyId = scenario.CompanyId, Code = "5120", Name = "Overhead absorption", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true });
            var labourSetting = await setup.CompanySettings.SingleAsync(x => x.CompanyId == scenario.CompanyId && x.Key == "manufacturing.accounting.labourAbsorptionAccountId");
            var overheadSetting = await setup.CompanySettings.SingleAsync(x => x.CompanyId == scenario.CompanyId && x.Key == "manufacturing.accounting.overheadAbsorptionAccountId");
            labourSetting.Value = labourAccountId.ToString();
            overheadSetting.Value = overheadAccountId.ToString();
            setup.CompanySettings.AddRange(
                new CompanySetting { CompanyId = scenario.CompanyId, Key = "manufacturing.accounting.scrapExpenseAccountId", Value = scenario.ExpenseAccountId.ToString() },
                new CompanySetting { CompanyId = scenario.CompanyId, Key = "manufacturing.accounting.reworkAbsorptionAccountId", Value = scenario.ExpenseAccountId.ToString() },
                new CompanySetting { CompanyId = scenario.CompanyId, Key = "manufacturing.accounting.productionVarianceAccountId", Value = scenario.ExpenseAccountId.ToString() });
            await setup.SaveChangesAsync();
        }

        await using (var ctx = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId))
        {
            var service = CreateService(ctx);
            var centre = await service.CreateWorkCentreAsync(scenario.CompanyId, "WC-01",
                "Assembly cell", 8m, 10m, 5m, null);
            var operation = await service.ScheduleOperationAsync(scenario.CompanyId, scenario.WorkOrderId,
                1, centre.Id, "Assembly", 1m, 2m,
                new DateTime(2026, 12, 15), new DateTime(2026, 12, 15));
            operationId = operation.Id;
            var competingWorkOrderId = Guid.NewGuid();
            ctx.WorkOrders.Add(new WorkOrder
            {
                Id = competingWorkOrderId, CompanyId = scenario.CompanyId,
                WoNo = "WO-CAPACITY-OVERFLOW", BomHeaderId = (await ctx.WorkOrders.SingleAsync(x => x.Id == scenario.WorkOrderId)).BomHeaderId,
                QtyToProduce = 1m, Status = WorkOrderStatus.Draft
            });
            await ctx.SaveChangesAsync();
            var capacityError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ScheduleOperationAsync(scenario.CompanyId, competingWorkOrderId, 1,
                    centre.Id, "Overflow operation", 0m, 7m,
                    new DateTime(2026, 12, 15), new DateTime(2026, 12, 15)));
            Assert.Contains("over capacity", capacityError.Message);
            await service.ReleaseAsync(scenario.CompanyId, scenario.WorkOrderId, new DateTime(2026, 12, 15));
            await service.StartOperationAsync(scenario.CompanyId, operationId, operatorId,
                new DateTime(2026, 12, 15));
            await service.CompleteOperationAsync(scenario.CompanyId, operationId, 3m, 1m,
                new DateTime(2026, 12, 15, 15, 0, 0), Guid.NewGuid());

            var inProcess = await service.RecordInspectionAsync(scenario.CompanyId, scenario.WorkOrderId,
                operationId, "InProcess", 1m, 0m, 0m, 1m,
                new DateTime(2026, 12, 15, 15, 1, 0), inspectorId, "inspection://in-process/01");
            Assert.Equal("ReworkRequired", inProcess.Result);
            var rework = await service.PrepareReworkAsync(scenario.CompanyId, scenario.WorkOrderId,
                operationId, 1m, 5m, "Correct assembly alignment", reworkPreparer);
            await service.ApproveReworkAsync(scenario.CompanyId, rework.Id, reworkApprover);
            await service.PostReworkAsync(scenario.CompanyId, rework.Id, reworkPoster, new DateTime(2026, 12, 15));

            var earlyFinalInspection = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RecordInspectionAsync(scenario.CompanyId, scenario.WorkOrderId,
                    null, "Final", 1m, 0.5m, 0.5m, 0m,
                    new DateTime(2026, 12, 15, 14, 59, 0), Guid.NewGuid(), "inspection://final/early"));
            Assert.Contains("before the last routing operation", earlyFinalInspection.Message);
            await service.RecordInspectionAsync(scenario.CompanyId, scenario.WorkOrderId,
                operationId, "Reinspection", 1m, 0.5m, 0.5m, 0m,
                new DateTime(2026, 12, 15, 15, 2, 0), Guid.NewGuid(), "inspection://rework/01");
            var finalInspection = await service.RecordInspectionAsync(scenario.CompanyId, scenario.WorkOrderId,
                null, "Final", 1m, 0.5m, 0.5m, 0m,
                new DateTime(2026, 12, 15, 15, 3, 0), Guid.NewGuid(), "inspection://final/01");
            Assert.Equal("Rejected", finalInspection.Result);
            var lateInspection = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RecordInspectionAsync(scenario.CompanyId, scenario.WorkOrderId,
                    operationId, "InProcess", 1m, 1m, 0m, 0m,
                    new DateTime(2026, 12, 15, 15, 4, 0), Guid.NewGuid(), "inspection://late"));
            Assert.Contains("after final disposition", lateInspection.Message);
            var lateRework = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.PrepareReworkAsync(scenario.CompanyId, scenario.WorkOrderId,
                    operationId, 0.1m, 1m, "Late rework", reworkPreparer));
            Assert.Contains("after final disposition", lateRework.Message);
            var scrap = await service.PrepareScrapAsync(scenario.CompanyId, scenario.WorkOrderId,
                0.5m, "FINAL-QUALITY-REJECT", scrapPreparer);
            await service.ApproveScrapAsync(scenario.CompanyId, scrap.Id, scrapApprover);
            await service.PostScrapAsync(scenario.CompanyId, scrap.Id, scrapPoster, new DateTime(2026, 12, 15));

            await service.CompleteAsync(scenario.CompanyId, scenario.WorkOrderId, 0.5m, 30m, 15m,
                new DateTime(2026, 12, 15, 15, 4, 0), CancellationToken.None, completionUserId);
            var reconciliation = await service.GetWipReconciliationAsync(scenario.CompanyId, scenario.WorkOrderId);
            Assert.True(reconciliation.Reconciled, string.Join(" | ", reconciliation.Exceptions));
            Assert.Equal(0m, reconciliation.ExpectedWip);
            Assert.Equal(0m, reconciliation.LedgerWip);

            var persistedScrap = await ctx.ManufacturingScrapRecords.SingleAsync(x => x.WorkOrderId == scenario.WorkOrderId);
            persistedScrap.ScrapCost += 1m;
            await ctx.SaveChangesAsync();
            var alteredScrap = await service.GetWipReconciliationAsync(scenario.CompanyId, scenario.WorkOrderId);
            Assert.False(alteredScrap.Reconciled);
            Assert.Contains(alteredScrap.Exceptions, x => x.Contains("exact posted WIP-credit and scrap-expense journal"));
            persistedScrap.ScrapCost -= 1m;
            await ctx.SaveChangesAsync();

            var persistedRework = await ctx.ManufacturingReworkRecords.SingleAsync(x => x.WorkOrderId == scenario.WorkOrderId);
            persistedRework.ReworkCost += 1m;
            await ctx.SaveChangesAsync();
            var alteredRework = await service.GetWipReconciliationAsync(scenario.CompanyId, scenario.WorkOrderId);
            Assert.False(alteredRework.Reconciled);
            Assert.Contains(alteredRework.Exceptions, x => x.Contains("exact posted WIP-debit and rework-absorption journal"));
            persistedRework.ReworkCost -= 1m;
            await ctx.SaveChangesAsync();
        }

        await using var verify = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var completed = await verify.WorkOrders.SingleAsync(x => x.Id == scenario.WorkOrderId);
        Assert.Equal(WorkOrderStatus.Completed, completed.Status);
        Assert.Equal(0.5m, completed.QtyProduced);
        Assert.Equal(0.5m, completed.TotalScrapQuantity);
        Assert.Equal(5m, completed.TotalReworkCost);
        Assert.Equal(27.5m, completed.TotalScrapCost);
        Assert.Equal(2.5m, completed.ProductionVariance);
        var variance = await verify.ManufacturingVariances.SingleAsync(x => x.WorkOrderId == scenario.WorkOrderId);
        Assert.Equal(2.5m, variance.TotalVariance);
        Assert.Equal(completionUserId, variance.PostedBy);
        Assert.NotNull(variance.JournalEntryId);
        Assert.Equal("Posted", (await verify.ManufacturingScrapRecords.SingleAsync()).Status);
        Assert.Equal("Posted", (await verify.ManufacturingReworkRecords.SingleAsync()).Status);
        Assert.Equal(0.5m, (await verify.InventoryItems.SingleAsync(x => x.Id == scenario.FinishedItemId)).QuantityOnHand);
    }

    private static async Task<Scenario> SeedScenarioAsync(TestDb db, decimal secondComponentQuantity, WorkOrderStatus workOrderStatus)
    {
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid();
        var wipAccountId = Guid.NewGuid();
        var expenseAccountId = Guid.NewGuid();
        var firstComponentId = Guid.NewGuid();
        var secondComponentId = Guid.NewGuid();
        var finishedItemId = Guid.NewGuid();
        var bomId = Guid.NewGuid();
        var workOrderId = Guid.NewGuid();

        await using var seed = db.NewContext(null);
        seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Manufacturing test tenant" });
        seed.Companies.Add(new Company
        {
            Id = companyId, TenantId = tenantId, Name = "Manufacturing test company",
            BaseCurrency = "USD", FunctionalCurrency = "USD"
        });
        seed.AccountingPeriods.Add(new AccountingPeriod
        {
            CompanyId = companyId, Year = 2026, PeriodNo = 12,
            StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31)
        });
        seed.GlAccounts.AddRange(
            new GlAccount { Id = assetAccountId, CompanyId = companyId, Code = "1300", Name = "Inventory", Type = GlAccountType.Asset, Currency = "USD" },
            new GlAccount { Id = wipAccountId, CompanyId = companyId, Code = "1310", Name = "Work in progress", Type = GlAccountType.Asset, Currency = "USD" },
            new GlAccount { Id = expenseAccountId, CompanyId = companyId, Code = "5100", Name = "Production expense", Type = GlAccountType.Expense, Currency = "USD" });
        seed.CompanySettings.Add(new CompanySetting
        {
            CompanyId = companyId, Key = "inventory.accounting.wipAccountId", Value = wipAccountId.ToString()
        });
        seed.CompanySettings.AddRange(
            new CompanySetting { CompanyId = companyId, Key = "manufacturing.accounting.labourAbsorptionAccountId", Value = expenseAccountId.ToString() },
            new CompanySetting { CompanyId = companyId, Key = "manufacturing.accounting.overheadAbsorptionAccountId", Value = expenseAccountId.ToString() });
        seed.InventoryItems.AddRange(
            new InventoryItem { Id = firstComponentId, CompanyId = companyId, Sku = "COMP-1", Name = "Component one", AssetAccountId = assetAccountId, CogsAccountId = expenseAccountId, QuantityOnHand = 10m, AverageCost = 2m, ValuationMethod = ValuationMethod.AVCO, IsActive = true },
            new InventoryItem { Id = secondComponentId, CompanyId = companyId, Sku = "COMP-2", Name = "Component two", AssetAccountId = assetAccountId, CogsAccountId = expenseAccountId, QuantityOnHand = secondComponentQuantity, AverageCost = 3m, ValuationMethod = ValuationMethod.AVCO, IsActive = true },
            new InventoryItem { Id = finishedItemId, CompanyId = companyId, Sku = "FIN-1", Name = "Finished good", AssetAccountId = assetAccountId, CogsAccountId = expenseAccountId, QuantityOnHand = 0m, AverageCost = 0m, ValuationMethod = ValuationMethod.AVCO, IsActive = true, IsManufactured = true });
        seed.BomHeaders.Add(new BomHeader
        {
            Id = bomId, CompanyId = companyId, FinishedItemId = finishedItemId,
            EffectiveDate = new DateTime(2026, 12, 1), StandardBatchQty = 1m, Status = BomStatus.Active,
            Lines = new List<BomLine>
            {
                new() { ComponentItemId = firstComponentId, QtyPerUnit = 1m, UnitOfMeasure = "EA", ScrapFactor = 0m, StandardUnitCost = 2m },
                new() { ComponentItemId = secondComponentId, QtyPerUnit = 1m, UnitOfMeasure = "EA", ScrapFactor = 0m, StandardUnitCost = 3m }
            }
        });
        seed.WorkOrders.Add(new WorkOrder
        {
            Id = workOrderId, CompanyId = companyId, WoNo = "WO-2026-00001",
            BomHeaderId = bomId, QtyToProduce = 1m, Status = workOrderStatus,
            ActualStart = workOrderStatus == WorkOrderStatus.InProgress ? new DateTime(2026, 12, 15) : null,
            TotalMaterialCost = workOrderStatus == WorkOrderStatus.InProgress ? 10m : 0m
        });
        await seed.SaveChangesAsync();
        return new Scenario(companyId, tenantId, firstComponentId, secondComponentId, finishedItemId,
            workOrderId, wipAccountId, expenseAccountId);
    }

    private sealed record Scenario(Guid CompanyId, Guid TenantId, Guid FirstComponentId,
        Guid SecondComponentId, Guid FinishedItemId, Guid WorkOrderId, Guid WipAccountId, Guid ExpenseAccountId);

    [PostgresFact]
    public async Task Standard_material_cost_uses_frozen_bom_cost_not_live_inventory_average()
    {
        await using var db = await TestDb.CreateAsync();
        var scenario = await SeedScenarioAsync(db, secondComponentQuantity: 10m, workOrderStatus: WorkOrderStatus.Draft);
        await using var ctx = db.NewContext(scenario.CompanyId, tenantId: scenario.TenantId);
        var service = CreateService(ctx);
        var bomId = await ctx.WorkOrders.Where(x => x.Id == scenario.WorkOrderId)
            .Select(x => x.BomHeaderId).SingleAsync();

        var originalStandard = await service.CalculateStandardUnitCostAsync(scenario.CompanyId, bomId);
        Assert.Equal(5m, originalStandard);

        var first = await ctx.InventoryItems.SingleAsync(x => x.Id == scenario.FirstComponentId);
        var second = await ctx.InventoryItems.SingleAsync(x => x.Id == scenario.SecondComponentId);
        first.AverageCost = 25m;
        second.AverageCost = 35m;
        await ctx.SaveChangesAsync();

        var recalculatedStandard = await service.CalculateStandardUnitCostAsync(scenario.CompanyId, bomId);
        Assert.Equal(5m, recalculatedStandard);
    }

}
