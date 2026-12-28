using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class ManufacturingExecutionIntegrationTests
{
    [PostgresFact]
    public async Task Concurrent_routing_reservations_cannot_overbook_a_work_centre_day()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var finishedItemId = Guid.NewGuid();
        var bomId = Guid.NewGuid();
        var firstWorkOrderId = Guid.NewGuid();
        var secondWorkOrderId = Guid.NewGuid();
        var scheduledDate = new DateTime(2026, 12, 21);

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId, Name = "Manufacturing capacity tenant"
            });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Manufacturing capacity company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = finishedItemId, CompanyId = companyId, Sku = "CAPACITY-FG",
                Name = "Capacity finished good", AssetAccountId = Guid.NewGuid(),
                CogsAccountId = Guid.NewGuid(), ValuationMethod = ValuationMethod.AVCO,
                IsActive = true, IsManufactured = true
            });
            seed.BomHeaders.Add(new BomHeader
            {
                Id = bomId, CompanyId = companyId, FinishedItemId = finishedItemId,
                EffectiveDate = new DateTime(2026, 12, 1), StandardBatchQty = 1m,
                Status = BomStatus.Active
            });
            seed.WorkOrders.AddRange(
                new WorkOrder
                {
                    Id = firstWorkOrderId, CompanyId = companyId, WoNo = "WO-CAP-001",
                    BomHeaderId = bomId, QtyToProduce = 1m, Status = WorkOrderStatus.Draft
                },
                new WorkOrder
                {
                    Id = secondWorkOrderId, CompanyId = companyId, WoNo = "WO-CAP-002",
                    BomHeaderId = bomId, QtyToProduce = 1m, Status = WorkOrderStatus.Draft
                });
            await seed.SaveChangesAsync();
        }

        await using var firstContext = db.NewContext(companyId, tenantId: tenantId);
        await using var secondContext = db.NewContext(companyId, tenantId: tenantId);
        var firstGl = new GlPostingService(firstContext, new AuditService(firstContext), new JournalControlOptions());
        var secondGl = new GlPostingService(secondContext, new AuditService(secondContext), new JournalControlOptions());
        var firstService = new ManufacturingService(firstContext, new InventoryService(firstContext, firstGl), firstGl);
        var secondService = new ManufacturingService(secondContext, new InventoryService(secondContext, secondGl), secondGl);

        var centre = await firstService.CreateWorkCentreAsync(companyId, "WC-CAP-01",
            "Capacity constrained centre", 8m, 25m, 10m, null);

        async Task<bool> TryReserve(ManufacturingService service, Guid workOrderId)
        {
            try
            {
                await service.ScheduleOperationAsync(companyId, workOrderId, 1, centre.Id,
                    "Production operation", 0m, 6m, scheduledDate, scheduledDate);
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        var outcomes = await Task.WhenAll(
            TryReserve(firstService, firstWorkOrderId),
            TryReserve(secondService, secondWorkOrderId));

        Assert.Single(outcomes.Where(x => x));
        Assert.Single(outcomes.Where(x => !x));

        await using var verify = db.NewContext(companyId, tenantId: tenantId);
        var reservations = await verify.WorkOrderRoutingOperations.Where(x =>
            x.CompanyId == companyId && x.WorkCentreId == centre.Id).ToListAsync();
        Assert.Single(reservations);
        Assert.Equal(6m, reservations.Sum(x => x.PlannedSetupHours + x.PlannedRunHours));
        Assert.True(reservations.Sum(x => x.PlannedSetupHours + x.PlannedRunHours) <= centre.CapacityHoursPerDay);
    }


    [PostgresFact]
    public async Task Multi_day_routing_capacity_is_reserved_per_calendar_day_and_rejects_overload_on_one_day()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var finishedItemId = Guid.NewGuid();
        var bomId = Guid.NewGuid();
        var workOrderIds = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToArray();
        var start = new DateTime(2026, 12, 21);
        var end = new DateTime(2026, 12, 22);

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId, Name = "Multi-day capacity tenant"
            });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Multi-day capacity company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = finishedItemId, CompanyId = companyId, Sku = "MULTIDAY-FG",
                Name = "Multi-day finished good", AssetAccountId = Guid.NewGuid(),
                CogsAccountId = Guid.NewGuid(), ValuationMethod = ValuationMethod.AVCO,
                IsActive = true, IsManufactured = true
            });
            seed.BomHeaders.Add(new BomHeader
            {
                Id = bomId, CompanyId = companyId, FinishedItemId = finishedItemId,
                EffectiveDate = new DateTime(2026, 12, 1), StandardBatchQty = 1m,
                Status = BomStatus.Active
            });
            seed.WorkOrders.AddRange(workOrderIds.Select((id, index) => new WorkOrder
            {
                Id = id, CompanyId = companyId, WoNo = "WO-MULTIDAY-" + (index + 1),
                BomHeaderId = bomId, QtyToProduce = 1m, Status = WorkOrderStatus.Draft
            }));
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, tenantId: tenantId);
        var gl = new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions());
        var service = new ManufacturingService(ctx, new InventoryService(ctx, gl), gl);
        var centre = await service.CreateWorkCentreAsync(companyId, "WC-MULTIDAY",
            "Multi-day capacity centre", 8m, 20m, 5m, null);

        await service.ScheduleOperationAsync(companyId, workOrderIds[0], 1, centre.Id,
            "Two-day operation", 0m, 12m, start, end);
        var overload = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ScheduleOperationAsync(companyId, workOrderIds[1], 1, centre.Id,
                "Overload second day", 0m, 3m, end, end));
        Assert.Contains("over capacity on 2026-12-22", overload.Message);

        var boundary = await service.ScheduleOperationAsync(companyId, workOrderIds[2], 1, centre.Id,
            "Exact remaining second-day capacity", 0m, 2m, end, end);
        Assert.Equal(2m, boundary.PlannedRunHours);
        var reservations = await ctx.WorkOrderRoutingOperations.Where(x =>
            x.CompanyId == companyId && x.WorkCentreId == centre.Id).ToListAsync();
        Assert.Equal(2, reservations.Count);
        var bookedOnSecondDay = reservations.Where(x => x.ScheduledStart.Date <= end.Date &&
            x.ScheduledEnd.Date >= end.Date).Sum(x =>
                (x.PlannedSetupHours + x.PlannedRunHours) /
                ((x.ScheduledEnd.Date - x.ScheduledStart.Date).Days + 1));
        Assert.Equal(8m, bookedOnSecondDay);
    }

    [PostgresFact]
    public async Task Routed_production_posts_rework_scrap_and_standard_cost_variance_before_finished_goods()
    {
        await using var db = await TestDb.CreateAsync();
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
        var date = new DateTime(2026, 12, 20);
        var operatorId = Guid.NewGuid();
        var operationCompleter = Guid.NewGuid();
        var inProcessInspector = Guid.NewGuid();
        var reworkPreparer = Guid.NewGuid();
        var reworkApprover = Guid.NewGuid();
        var reworkPoster = Guid.NewGuid();
        var finalInspector = Guid.NewGuid();
        var scrapPreparer = Guid.NewGuid();
        var scrapApprover = Guid.NewGuid();
        var scrapPoster = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId, Name = "Routed production tenant"
            });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Routed production company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
                Status = PeriodStatus.Open
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = assetAccountId, CompanyId = companyId, Code = "1300", Name = "Inventory", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = wipAccountId, CompanyId = companyId, Code = "1310", Name = "Work in progress", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = expenseAccountId, CompanyId = companyId, Code = "5100", Name = "Manufacturing expense and variance", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true });
            seed.CompanySettings.AddRange(
                new CompanySetting { CompanyId = companyId, Key = "inventory.accounting.wipAccountId", Value = wipAccountId.ToString() },
                new CompanySetting { CompanyId = companyId, Key = "manufacturing.accounting.labourAbsorptionAccountId", Value = expenseAccountId.ToString() },
                new CompanySetting { CompanyId = companyId, Key = "manufacturing.accounting.overheadAbsorptionAccountId", Value = expenseAccountId.ToString() },
                new CompanySetting { CompanyId = companyId, Key = "manufacturing.accounting.reworkAbsorptionAccountId", Value = expenseAccountId.ToString() },
                new CompanySetting { CompanyId = companyId, Key = "manufacturing.accounting.scrapExpenseAccountId", Value = expenseAccountId.ToString() },
                new CompanySetting { CompanyId = companyId, Key = "manufacturing.accounting.productionVarianceAccountId", Value = expenseAccountId.ToString() });
            seed.InventoryItems.AddRange(
                new InventoryItem
                {
                    Id = firstComponentId, CompanyId = companyId, Sku = "ROUTED-COMP-1",
                    Name = "Routed component one", AssetAccountId = assetAccountId, CogsAccountId = expenseAccountId,
                    QuantityOnHand = 10m, AverageCost = 2m, ValuationMethod = ValuationMethod.AVCO, IsActive = true
                },
                new InventoryItem
                {
                    Id = secondComponentId, CompanyId = companyId, Sku = "ROUTED-COMP-2",
                    Name = "Routed component two", AssetAccountId = assetAccountId, CogsAccountId = expenseAccountId,
                    QuantityOnHand = 10m, AverageCost = 3m, ValuationMethod = ValuationMethod.AVCO, IsActive = true
                },
                new InventoryItem
                {
                    Id = finishedItemId, CompanyId = companyId, Sku = "ROUTED-FG",
                    Name = "Routed finished good", AssetAccountId = assetAccountId, CogsAccountId = expenseAccountId,
                    QuantityOnHand = 0m, AverageCost = 0m, ValuationMethod = ValuationMethod.AVCO,
                    IsActive = true, IsManufactured = true
                });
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
                Id = workOrderId, CompanyId = companyId, WoNo = "WO-ROUTED-001",
                BomHeaderId = bomId, QtyToProduce = 1m, Status = WorkOrderStatus.Draft
            });
            seed.InventoryMovements.AddRange(
                new InventoryMovement
                {
                    CompanyId = companyId, InventoryItemId = firstComponentId,
                    MovementDate = new DateTime(2026, 12, 1), MovementType = MovementType.GRN,
                    Quantity = 10m, UnitCost = 2m, Reference = "ROUTED-OPENING-1"
                },
                new InventoryMovement
                {
                    CompanyId = companyId, InventoryItemId = secondComponentId,
                    MovementDate = new DateTime(2026, 12, 1), MovementType = MovementType.GRN,
                    Quantity = 10m, UnitCost = 3m, Reference = "ROUTED-OPENING-2"
                });
            await seed.SaveChangesAsync();
        }

        await using (var ctx = db.NewContext(companyId, tenantId: tenantId))
        {
            var gl = new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions());
            var inventory = new InventoryService(ctx, gl);
            var service = new ManufacturingService(ctx, inventory, gl);
            var centre = await service.CreateWorkCentreAsync(companyId, "ROUTED-WC-01",
                "Routed production centre", 8m, 10m, 5m, null);
            var operation = await service.ScheduleOperationAsync(companyId, workOrderId, 1,
                centre.Id, "Assembly and test", 0m, 1m, date, date.AddDays(1));
            await service.ReleaseAsync(companyId, workOrderId, date);
            await service.StartOperationAsync(companyId, operation.Id, operatorId, date);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RecordInspectionAsync(companyId, workOrderId, operation.Id,
                    "InProcess", 1m, 0m, 0m, 1m, date, inProcessInspector, "QC-INPROCESS-TOO-EARLY"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CompleteOperationAsync(companyId, operation.Id, 1.1m, 1m, date, operationCompleter));
            await service.CompleteOperationAsync(companyId, operation.Id, 1m, 1m, date, operationCompleter);
            Assert.Equal(1m, operation.ActualOutputQuantity);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RecordInspectionAsync(companyId, workOrderId, operation.Id,
                    "InProcess", 1.1m, 0m, 0m, 1.1m, date, inProcessInspector, "QC-INPROCESS-OVEROUTPUT"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RecordInspectionAsync(companyId, workOrderId, operation.Id,
                    "InProcess", 1m, 0m, 0m, 1m, date, operationCompleter, "QC-INPROCESS-SELF"));

            await service.RecordInspectionAsync(companyId, workOrderId, operation.Id,
                "InProcess", 1m, 0m, 0m, 1m, date, inProcessInspector, "QC-INPROCESS-001");
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RecordInspectionAsync(companyId, workOrderId, operation.Id,
                    "InProcess", 1m, 1m, 0m, 0m, date, inProcessInspector, "QC-INPROCESS-DUPLICATE"));
            // A final inspection cannot bypass the unresolved in-process rework.
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RecordInspectionAsync(companyId, workOrderId, null,
                    "Final", 1m, 1m, 0m, 0m, date, finalInspector, "QC-FINAL-UNRESOLVED"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.PrepareReworkAsync(companyId, workOrderId, operation.Id, 1.1m, 2m,
                    "Rework quantity exceeds inspected operation output", reworkPreparer));
            var rework = await service.PrepareReworkAsync(companyId, workOrderId,
                operation.Id, 1m, 2m, "Rework one rejected assembly", reworkPreparer);
            await service.ApproveReworkAsync(companyId, rework.Id, reworkApprover);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.PostReworkAsync(companyId, rework.Id, reworkPoster, date.AddDays(-1)));
            await service.PostReworkAsync(companyId, rework.Id, reworkPoster, date.AddDays(1));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RecordInspectionAsync(companyId, workOrderId, operation.Id,
                    "Reinspection", 1m, 0.8m, 0.2m, 0m, date, finalInspector, "QC-REINSPECTION-BACKDATED"));

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RecordInspectionAsync(companyId, workOrderId, null,
                    "Final", 1m, 0.8m, 0.2m, 0m, date.AddDays(1), operationCompleter, "QC-FINAL-SELF"));
            // Final disposition is terminal: unresolved rework must not freeze the batch.
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RecordInspectionAsync(companyId, workOrderId, null,
                    "Final", 1m, 0.8m, 0m, 0.2m, date.AddDays(1), finalInspector, "QC-FINAL-PENDING"));
            Assert.False(await ctx.ManufacturingInspections.AnyAsync(x =>
                x.CompanyId == companyId && x.WorkOrderId == workOrderId && x.InspectionType == "Final"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RecordInspectionAsync(companyId, workOrderId, null,
                    "Final", 1m, 0.8m, 0.2m, 0m, date.AddDays(1), finalInspector, "QC-FINAL-NO-REINSPECTION"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RecordInspectionAsync(companyId, workOrderId, operation.Id,
                    "Reinspection", 1m, 0.8m, 0.2m, 0m, date.AddDays(1), reworkPoster, "QC-REINSPECTION-SELF"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RecordInspectionAsync(companyId, workOrderId, operation.Id,
                    "Reinspection", 0.5m, 0.5m, 0m, 0m, date.AddDays(1), finalInspector, "QC-REINSPECTION-PARTIAL"));
            await service.RecordInspectionAsync(companyId, workOrderId, operation.Id,
                "Reinspection", 1m, 0.8m, 0.2m, 0m, date.AddDays(1), finalInspector, "QC-REINSPECTION-001");
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RecordInspectionAsync(companyId, workOrderId, operation.Id,
                    "Reinspection", 1m, 0.8m, 0.2m, 0m, date.AddDays(1), finalInspector, "QC-REINSPECTION-DUPLICATE"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RecordInspectionAsync(companyId, workOrderId, null,
                    "Final", 1m, 1m, 0m, 0m, date.AddDays(1), finalInspector, "QC-FINAL-IGNORE-REJECTS"));
            // A final disposition cannot predate the reinspection it relies on.
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RecordInspectionAsync(companyId, workOrderId, null,
                    "Final", 1m, 0.8m, 0.2m, 0m, date, finalInspector, "QC-FINAL-BACKDATED"));
            await service.RecordInspectionAsync(companyId, workOrderId, null,
                "Final", 1m, 0.8m, 0.2m, 0m, date.AddDays(1), finalInspector, "QC-FINAL-001");
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RecordInspectionAsync(companyId, workOrderId, null,
                    "Final", 1m, 0.8m, 0.2m, 0m, date.AddDays(1), finalInspector, "QC-FINAL-DUPLICATE"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.PrepareScrapAsync(companyId, workOrderId, 0.3m,
                    "NON_RECOVERABLE_REJECT", scrapPreparer));
            var scrap = await service.PrepareScrapAsync(companyId, workOrderId,
                0.2m, "NON_RECOVERABLE_REJECT", scrapPreparer);
            Assert.Equal(4.4m, scrap.ScrapCost);
            await service.ApproveScrapAsync(companyId, scrap.Id, scrapApprover);
            var workOrderBeforeScrapPosting = await ctx.WorkOrders.SingleAsync(x => x.Id == workOrderId);
            workOrderBeforeScrapPosting.TotalReworkCost += 1m;
            await ctx.SaveChangesAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.PostScrapAsync(companyId, scrap.Id, scrapPoster, date.AddDays(1)));
            workOrderBeforeScrapPosting.TotalReworkCost -= 1m;
            await ctx.SaveChangesAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.PostScrapAsync(companyId, scrap.Id, scrapPoster, date));
            await service.PostScrapAsync(companyId, scrap.Id, scrapPoster, date.AddDays(1));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.PostScrapAsync(companyId, scrap.Id, Guid.NewGuid(), date.AddDays(1)));

            var exactScrapJournalId = scrap.JournalEntryId!.Value;
            var exactReworkJournalId = rework.JournalEntryId!.Value;
            var forgedScrapJournalId = Guid.NewGuid();
            var forgedReworkJournalId = Guid.NewGuid();
            var periodId = await ctx.AccountingPeriods.Select(x => x.Id).FirstAsync();
            // Seed forged but balanced Manufacturing journals at insertion time. Posted ledger
            // rows remain immutable; only the operational record's source link is challenged.
            ctx.JournalEntries.AddRange(
                new JournalEntry
                {
                    Id = forgedScrapJournalId, CompanyId = companyId, EntryNo = "MFG-SCRAP-FORGED",
                    EntryDate = date.AddDays(1), PeriodId = periodId, Source = JournalSource.Manufacturing,
                    Reference = "MFG-SCRAP-FORGED", Status = JournalStatus.Posted,
                    Lines = new List<JournalLine>
                    {
                        new() { Id = Guid.NewGuid(), GlAccountId = expenseAccountId, Debit = 4.4m, Credit = 0m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 4.4m, BaseCredit = 0m, Narrative = "Forged scrap expense" },
                        new() { Id = Guid.NewGuid(), GlAccountId = wipAccountId, Debit = 0m, Credit = 4.4m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 0m, BaseCredit = 4.4m, Narrative = "Forged WIP credit" }
                    }
                },
                new JournalEntry
                {
                    Id = forgedReworkJournalId, CompanyId = companyId, EntryNo = "MFG-REWORK-FORGED",
                    EntryDate = date.AddDays(1), PeriodId = periodId, Source = JournalSource.Manufacturing,
                    Reference = "MFG-REWORK-FORGED", Status = JournalStatus.Posted,
                    Lines = new List<JournalLine>
                    {
                        new() { Id = Guid.NewGuid(), GlAccountId = wipAccountId, Debit = 2m, Credit = 0m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 2m, BaseCredit = 0m, Narrative = "Forged rework WIP" },
                        new() { Id = Guid.NewGuid(), GlAccountId = expenseAccountId, Debit = 0m, Credit = 2m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 0m, BaseCredit = 2m, Narrative = "Forged rework absorption" }
                    }
                });
            await ctx.SaveChangesAsync();
            scrap.JournalEntryId = forgedScrapJournalId;
            rework.JournalEntryId = forgedReworkJournalId;
            await ctx.SaveChangesAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CompleteAsync(companyId, workOrderId, 0.8m, 10m, 5m, date.AddDays(1),
                    completedBy: Guid.NewGuid()));
            scrap.JournalEntryId = exactScrapJournalId;
            rework.JournalEntryId = exactReworkJournalId;
            await ctx.SaveChangesAsync();

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CompleteAsync(companyId, workOrderId, 0.8m, 11m, 5m, date.AddDays(1),
                    completedBy: Guid.NewGuid()));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CompleteAsync(companyId, workOrderId, 0.8m, 10m, 5m, date,
                    completedBy: Guid.NewGuid()));
            var completed = await service.CompleteAsync(companyId, workOrderId,
                0.8m, 10m, 5m, date.AddDays(1), completedBy: Guid.NewGuid());
            Assert.Equal(WorkOrderStatus.Completed, completed.Status);
            Assert.Equal(0.8m, completed.QtyProduced);
            Assert.Equal(0.2m, completed.TotalScrapQuantity);
            Assert.Equal(4.4m, completed.TotalScrapCost);
            Assert.Equal(2m, completed.TotalReworkCost);
            Assert.Equal(16m, completed.StandardProductionCost);
            Assert.Equal(1.6m, completed.ProductionVariance);

            var reconciliation = await service.GetWipReconciliationAsync(companyId, workOrderId);
            Assert.True(reconciliation.Reconciled, string.Join("; ", reconciliation.Exceptions));
            Assert.Equal(5m, reconciliation.MaterialIssues);
            Assert.Equal(10m, reconciliation.LabourAbsorbed);
            Assert.Equal(5m, reconciliation.OverheadAbsorbed);
            Assert.Equal(16m, reconciliation.FinishedGoodsReceived);
            Assert.Equal(0m, reconciliation.ExpectedWip);
            Assert.Equal(0m, reconciliation.LedgerWip);
        }

        await using var verify = db.NewContext(companyId, tenantId: tenantId);
        var finished = await verify.InventoryItems.SingleAsync(x => x.Id == finishedItemId);
        Assert.Equal(0.8m, finished.QuantityOnHand);
        Assert.Equal(20m, finished.AverageCost);
        Assert.Equal(1, await verify.ManufacturingVariances.CountAsync(x => x.WorkOrderId == workOrderId));
        var varianceRecord = await verify.ManufacturingVariances.SingleAsync(x => x.WorkOrderId == workOrderId);
        Assert.True(varianceRecord.JournalEntryId.HasValue);
        Assert.Equal(4m, varianceRecord.StandardMaterialCost);
        Assert.Equal(5m, varianceRecord.ActualMaterialCost);
        Assert.Equal(8m, varianceRecord.StandardLabourCost);
        Assert.Equal(10m, varianceRecord.ActualLabourCost);
        Assert.Equal(4m, varianceRecord.StandardOverheadCost);
        Assert.Equal(5m, varianceRecord.ActualOverheadCost);
        Assert.Equal(4.4m, varianceRecord.ScrapCost);
        Assert.Equal(2m, varianceRecord.ReworkCost);
        Assert.Equal(1.6m, varianceRecord.TotalVariance);
        var varianceJournal = await verify.JournalEntries.SingleAsync(x => x.Id == varianceRecord.JournalEntryId.Value);
        Assert.Equal(JournalStatus.Posted, varianceJournal.Status);
    }

    [PostgresFact]
    public async Task Operation_rescheduling_rechecks_finite_capacity_and_updates_work_order_window_atomically()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var finishedItemId = Guid.NewGuid();
        var bomId = Guid.NewGuid();
        var firstWorkOrderId = Guid.NewGuid();
        var secondWorkOrderId = Guid.NewGuid();
        var dayOne = new DateTime(2026, 12, 21);
        var dayTwo = new DateTime(2026, 12, 22);
        var dayThree = new DateTime(2026, 12, 23);

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Manufacturing reschedule tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Manufacturing reschedule company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = finishedItemId, CompanyId = companyId, Sku = "RESCHEDULE-FG",
                Name = "Reschedule finished good", AssetAccountId = Guid.NewGuid(),
                CogsAccountId = Guid.NewGuid(), ValuationMethod = ValuationMethod.AVCO,
                IsActive = true, IsManufactured = true
            });
            seed.BomHeaders.Add(new BomHeader
            {
                Id = bomId, CompanyId = companyId, FinishedItemId = finishedItemId,
                EffectiveDate = new DateTime(2026, 12, 1), StandardBatchQty = 1m,
                Status = BomStatus.Active
            });
            seed.WorkOrders.AddRange(
                new WorkOrder { Id = firstWorkOrderId, CompanyId = companyId, WoNo = "WO-RESCHEDULE-001", BomHeaderId = bomId, QtyToProduce = 1m, Status = WorkOrderStatus.Draft },
                new WorkOrder { Id = secondWorkOrderId, CompanyId = companyId, WoNo = "WO-RESCHEDULE-002", BomHeaderId = bomId, QtyToProduce = 1m, Status = WorkOrderStatus.Draft });
            await seed.SaveChangesAsync();
        }

        Guid centreId;
        Guid firstOperationId;
        Guid secondOperationId;
        await using (var ctx = db.NewContext(companyId, tenantId: tenantId))
        {
            var gl = new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions());
            var service = new ManufacturingService(ctx, new InventoryService(ctx, gl), gl);
            var centre = await service.CreateWorkCentreAsync(companyId, "WC-RESCHEDULE",
                "Reschedule capacity centre", 8m, 20m, 5m, null);
            centreId = centre.Id;
            var first = await service.ScheduleOperationAsync(companyId, firstWorkOrderId, 1,
                centre.Id, "First operation", 0m, 6m, dayOne, dayOne);
            firstOperationId = first.Id;
            var invalidSchedule = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ScheduleOperationAsync(companyId, secondWorkOrderId, 1, centre.Id,
                    "Invalid operation", 0m, 1m, dayTwo.AddHours(12), dayTwo.AddHours(11)));
            Assert.Contains("valid schedule dates", invalidSchedule.Message);
            var invalidReschedule = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RescheduleOperationAsync(companyId, firstOperationId,
                    dayOne.AddHours(12), dayOne.AddHours(11)));
            Assert.Contains("valid start and end dates", invalidReschedule.Message);
            var second = await service.ScheduleOperationAsync(companyId, secondWorkOrderId, 1,
                centre.Id, "Second operation", 0m, 6m, dayTwo, dayTwo);
            secondOperationId = second.Id;

            centre.LabourRatePerHour = 99m;
            centre.OverheadRatePerHour = 88m;
            await ctx.SaveChangesAsync();
            var frozenOperation = await ctx.WorkOrderRoutingOperations.SingleAsync(x => x.Id == firstOperationId);
            Assert.Equal(20m, frozenOperation.StandardLabourRatePerHour);
            Assert.Equal(5m, frozenOperation.StandardOverheadRatePerHour);

            var capacityError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RescheduleOperationAsync(companyId, firstOperationId, dayTwo, dayTwo));
            Assert.Contains("over capacity", capacityError.Message);

            var unchanged = await ctx.WorkOrderRoutingOperations.SingleAsync(x => x.Id == firstOperationId);
            Assert.Equal(dayOne, unchanged.ScheduledStart);
            Assert.Equal(dayOne, unchanged.ScheduledEnd);

            var moved = await service.RescheduleOperationAsync(companyId, firstOperationId, dayThree, dayThree);
            Assert.Equal(dayThree, moved.ScheduledStart);
            Assert.Equal(dayThree, moved.ScheduledEnd);
            var negativePlan = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RescheduleOperationAsync(companyId, firstOperationId, dayTwo, dayTwo,
                    plannedSetupHours: -1m));
            Assert.Contains("non-negative", negativePlan.Message);
            var reduced = await service.RescheduleOperationAsync(companyId, firstOperationId, dayTwo, dayTwo,
                plannedSetupHours: 0m, plannedRunHours: 2m);
            Assert.Equal(dayTwo, reduced.ScheduledStart);
            Assert.Equal(0m, reduced.PlannedSetupHours);
            Assert.Equal(2m, reduced.PlannedRunHours);
        }

        await using var verify = db.NewContext(companyId, tenantId: tenantId);
        var firstOrder = await verify.WorkOrders.SingleAsync(x => x.Id == firstWorkOrderId);
        Assert.Equal(dayTwo, firstOrder.ScheduledStart);
        Assert.Equal(dayTwo, firstOrder.ScheduledEnd);
        var bookings = await verify.WorkOrderRoutingOperations.Where(x =>
            x.CompanyId == companyId && x.WorkCentreId == centreId).ToListAsync();
        Assert.Equal(2, bookings.Count);
        Assert.Equal(2m, bookings.Single(x => x.Id == firstOperationId).PlannedRunHours);
        Assert.Equal(6m, bookings.Single(x => x.Id == secondOperationId).PlannedRunHours);
    }

}
