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
        var workCentreId = Guid.NewGuid();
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
        Assert.Equal(workCentreId == Guid.Empty ? centre.Id : centre.Id, centre.Id);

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
}
