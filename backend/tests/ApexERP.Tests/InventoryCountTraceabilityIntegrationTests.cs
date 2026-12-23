using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class InventoryCountTraceabilityIntegrationTests
{
    [PostgresFact]
    public async Task Physical_count_can_add_and_post_new_lot_and_serial_identities()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid();
        var cogsAccountId = Guid.NewGuid();
        var gainAccountId = Guid.NewGuid();
        var lotItemId = Guid.NewGuid();
        var serialItemId = Guid.NewGuid();
        var lotMovementId = Guid.NewGuid();
        var serialMovementId = Guid.NewGuid();
        var preparerId = Guid.NewGuid();
        var counterId = Guid.NewGuid();
        var posterId = Guid.NewGuid();
        var countDate = new DateTime(2026, 12, 1);

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId, Name = "Traceability count tenant"
            });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Traceability count company",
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
                new GlAccount { Id = cogsAccountId, CompanyId = companyId, Code = "5100", Name = "Cost of sales", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = gainAccountId, CompanyId = companyId, Code = "4900", Name = "Inventory adjustment gain", Type = GlAccountType.Income, Currency = "USD", IsActive = true, IsPostable = true });
            seed.CompanySettings.Add(new CompanySetting
            {
                CompanyId = companyId, Key = "inventory.accounting.adjustmentGainAccountId",
                Value = gainAccountId.ToString()
            });
            seed.Warehouses.Add(new Warehouse
            {
                Id = warehouseId, CompanyId = companyId, Code = "COUNT-WH",
                Name = "Count warehouse", IsActive = true
            });
            seed.InventoryItems.AddRange(
                new InventoryItem
                {
                    Id = lotItemId, CompanyId = companyId, Sku = "COUNT-LOT",
                    Name = "Expiry tracked lot item", AssetAccountId = assetAccountId,
                    CogsAccountId = cogsAccountId, QuantityOnHand = 1m, AverageCost = 5m,
                    ValuationMethod = ValuationMethod.AVCO, IsActive = true,
                    RequiresLotTracking = true, RequiresExpiryTracking = true
                },
                new InventoryItem
                {
                    Id = serialItemId, CompanyId = companyId, Sku = "COUNT-SERIAL",
                    Name = "Serial tracked item", AssetAccountId = assetAccountId,
                    CogsAccountId = cogsAccountId, QuantityOnHand = 1m, AverageCost = 7m,
                    ValuationMethod = ValuationMethod.AVCO, IsActive = true,
                    RequiresSerialTracking = true
                });
            seed.InventoryMovements.AddRange(
                new InventoryMovement
                {
                    Id = lotMovementId, CompanyId = companyId, InventoryItemId = lotItemId,
                    WarehouseId = warehouseId, MovementDate = countDate, MovementType = MovementType.GRN,
                    Quantity = 1m, UnitCost = 5m, Reference = "COUNT-LOT-OPENING"
                },
                new InventoryMovement
                {
                    Id = serialMovementId, CompanyId = companyId, InventoryItemId = serialItemId,
                    WarehouseId = warehouseId, MovementDate = countDate, MovementType = MovementType.GRN,
                    Quantity = 1m, UnitCost = 7m, Reference = "COUNT-SERIAL-OPENING"
                });
            seed.InventoryLotBalances.AddRange(
                new InventoryLotBalance
                {
                    CompanyId = companyId, InventoryItemId = lotItemId, WarehouseId = warehouseId,
                    LotNumber = "LOT-EXISTING", ExpiryDate = new DateTime(2027, 12, 31),
                    QuantityOnHand = 1m, UnitCost = 5m, SourceMovementId = lotMovementId
                },
                new InventoryLotBalance
                {
                    CompanyId = companyId, InventoryItemId = serialItemId, WarehouseId = warehouseId,
                    SerialNumber = "SERIAL-EXISTING", QuantityOnHand = 1m, UnitCost = 7m,
                    SourceMovementId = serialMovementId
                });
            await seed.SaveChangesAsync();
        }

        await using (var ctx = db.NewContext(companyId, tenantId: tenantId))
        {
            var gl = new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions());
            var service = new InventoryService(ctx, gl);
            var count = await service.CreateCountAsync(companyId, warehouseId, countDate, preparerId);
            var originalLines = await ctx.InventoryCountLines.Where(x => x.InventoryCountId == count.Id).ToListAsync();
            Assert.Equal(2, originalLines.Count);

            var newLotLine = await service.AddCountLineAsync(companyId, count.Id, lotItemId,
                counterId, "LOT-NEW", null, new DateTime(2027, 12, 31));
            var newSerialLine = await service.AddCountLineAsync(companyId, count.Id, serialItemId,
                counterId, null, "SERIAL-NEW", null);
            Assert.Equal(0m, newLotLine.ExpectedQuantity);
            Assert.Equal(0m, newSerialLine.ExpectedQuantity);

            foreach (var line in originalLines)
                await service.RecordCountAsync(companyId, count.Id, line.Id,
                    line.InventoryItemId == lotItemId ? 2m : 1m, counterId);
            await service.RecordCountAsync(companyId, count.Id, newLotLine.Id, 2m, counterId);
            await service.RecordCountAsync(companyId, count.Id, newSerialLine.Id, 1m, counterId);

            var posted = await service.PostCountAsync(companyId, count.Id, posterId);
            Assert.Equal("Posted", posted.Status);
        }

        await using var verify = db.NewContext(companyId, tenantId: tenantId);
        Assert.Equal(4m, (await verify.InventoryItems.SingleAsync(x => x.Id == lotItemId)).QuantityOnHand);
        Assert.Equal(2m, (await verify.InventoryItems.SingleAsync(x => x.Id == serialItemId)).QuantityOnHand);
        Assert.Equal(2m, await verify.InventoryLotBalances.Where(x =>
            x.CompanyId == companyId && x.InventoryItemId == lotItemId && x.LotNumber == "LOT-EXISTING")
            .SumAsync(x => x.QuantityOnHand));
        Assert.Equal(2m, await verify.InventoryLotBalances.Where(x =>
            x.CompanyId == companyId && x.InventoryItemId == lotItemId && x.LotNumber == "LOT-NEW")
            .SumAsync(x => x.QuantityOnHand));
        Assert.Equal(1m, await verify.InventoryLotBalances.Where(x =>
            x.CompanyId == companyId && x.InventoryItemId == serialItemId && x.SerialNumber == "SERIAL-NEW")
            .SumAsync(x => x.QuantityOnHand));
        Assert.Equal(5, await verify.InventoryMovements.CountAsync(x => x.CompanyId == companyId));
        Assert.Equal(3, await verify.JournalEntries.CountAsync(x => x.CompanyId == companyId));
    }
}
