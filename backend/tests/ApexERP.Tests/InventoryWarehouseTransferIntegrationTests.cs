using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class InventoryWarehouseTransferIntegrationTests
{
    [PostgresFact]
    public async Task Fifo_transfer_moves_cost_layers_and_keeps_company_quantity_and_gl_unchanged()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var sourceId = Guid.NewGuid();
        var destinationId = Guid.NewGuid();
        var openingMovementId = Guid.NewGuid();

        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Warehouse transfer acceptance",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Warehouses.AddRange(
                new Warehouse { Id = sourceId, CompanyId = companyId, Code = "WH-A", Name = "Source" },
                new Warehouse { Id = destinationId, CompanyId = companyId, Code = "WH-B", Name = "Destination" });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = itemId, CompanyId = companyId, Sku = "FIFO-TRANSFER", Name = "FIFO transfer item",
                ValuationMethod = ValuationMethod.FIFO, QuantityOnHand = 10m, AverageCost = 12m
            });
            seed.InventoryMovements.Add(new InventoryMovement
            {
                Id = openingMovementId, CompanyId = companyId, InventoryItemId = itemId,
                WarehouseId = sourceId, MovementDate = new DateTime(2026, 12, 1),
                MovementType = MovementType.GRN, Quantity = 10m, UnitCost = 12m, Reference = "OPENING"
            });
            seed.InventoryCostLayers.AddRange(
                new InventoryCostLayer
                {
                    CompanyId = companyId, InventoryItemId = itemId, WarehouseId = sourceId,
                    ReceiptDate = new DateTime(2026, 12, 1), OriginalQuantity = 4m,
                    RemainingQuantity = 4m, UnitCost = 10m, SourceMovementId = openingMovementId
                },
                new InventoryCostLayer
                {
                    CompanyId = companyId, InventoryItemId = itemId, WarehouseId = sourceId,
                    ReceiptDate = new DateTime(2026, 12, 2), OriginalQuantity = 6m,
                    RemainingQuantity = 6m, UnitCost = 14m, SourceMovementId = openingMovementId
                });
            await seed.SaveChangesAsync();
        }

        await using (var ctx = db.NewContext(companyId))
        {
            var service = new InventoryService(ctx,
                new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions()));
            var transfer = await service.TransferAsync(companyId, itemId, sourceId, destinationId,
                5m, new DateTime(2026, 12, 20));

            Assert.Equal(-5m, transfer.Outbound.Quantity);
            Assert.Equal(5m, transfer.Inbound.Quantity);
            Assert.Equal(10.8m, transfer.UnitCost);
            Assert.StartsWith("WH-TRANSFER-", transfer.Outbound.Reference);
            Assert.Equal(transfer.Outbound.Reference!.Replace("-OUT", "-IN"), transfer.Inbound.Reference);
            Assert.Null(transfer.Outbound.JournalEntryId);
            Assert.Null(transfer.Inbound.JournalEntryId);
        }

        await using var verify = db.NewContext(companyId);
        var item = await verify.InventoryItems.SingleAsync(x => x.Id == itemId);
        Assert.Equal(10m, item.QuantityOnHand);
        var movements = await verify.InventoryMovements.Where(x => x.InventoryItemId == itemId).ToListAsync();
        Assert.Equal(10m, movements.Sum(x => x.Quantity));
        Assert.Equal(5m, movements.Where(x => x.WarehouseId == sourceId).Sum(x => x.Quantity));
        Assert.Equal(5m, movements.Where(x => x.WarehouseId == destinationId).Sum(x => x.Quantity));
        Assert.Empty(await verify.JournalEntries.ToListAsync());

        var layers = await verify.InventoryCostLayers.Where(x => x.InventoryItemId == itemId).ToListAsync();
        Assert.Equal(5m, layers.Where(x => x.WarehouseId == sourceId).Sum(x => x.RemainingQuantity));
        Assert.Equal(5m, layers.Where(x => x.WarehouseId == destinationId).Sum(x => x.RemainingQuantity));
        Assert.Equal(70m, layers.Where(x => x.WarehouseId == sourceId)
            .Sum(x => x.RemainingQuantity * x.UnitCost));
        Assert.Equal(54m, layers.Where(x => x.WarehouseId == destinationId)
            .Sum(x => x.RemainingQuantity * x.UnitCost));
        Assert.Equal(124m, layers.Sum(x => x.RemainingQuantity * x.UnitCost));
    }

    [PostgresFact]
    public async Task Transfer_cannot_consume_stock_from_another_warehouse_or_mutate_anything_on_failure()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var sourceId = Guid.NewGuid();
        var otherId = Guid.NewGuid();
        var destinationId = Guid.NewGuid();

        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Warehouse isolation acceptance",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Warehouses.AddRange(
                new Warehouse { Id = sourceId, CompanyId = companyId, Code = "WH-S", Name = "Source" },
                new Warehouse { Id = otherId, CompanyId = companyId, Code = "WH-O", Name = "Other" },
                new Warehouse { Id = destinationId, CompanyId = companyId, Code = "WH-D", Name = "Destination" });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = itemId, CompanyId = companyId, Sku = "AVCO-TRANSFER", Name = "AVCO transfer item",
                ValuationMethod = ValuationMethod.AVCO, QuantityOnHand = 10m, AverageCost = 7m
            });
            seed.InventoryMovements.AddRange(
                new InventoryMovement
                {
                    CompanyId = companyId, InventoryItemId = itemId, WarehouseId = sourceId,
                    MovementDate = new DateTime(2026, 12, 1), MovementType = MovementType.GRN,
                    Quantity = 2m, UnitCost = 7m
                },
                new InventoryMovement
                {
                    CompanyId = companyId, InventoryItemId = itemId, WarehouseId = otherId,
                    MovementDate = new DateTime(2026, 12, 1), MovementType = MovementType.GRN,
                    Quantity = 8m, UnitCost = 7m
                });
            await seed.SaveChangesAsync();
        }

        await using (var ctx = db.NewContext(companyId))
        {
            var service = new InventoryService(ctx,
                new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions()));
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.TransferAsync(companyId, itemId, sourceId, destinationId, 3m,
                    new DateTime(2026, 12, 20)));
            Assert.Contains("Insufficient stock in the source warehouse", error.Message);
        }

        await using var verify = db.NewContext(companyId);
        Assert.Equal(10m, (await verify.InventoryItems.SingleAsync(x => x.Id == itemId)).QuantityOnHand);
        Assert.Equal(2, await verify.InventoryMovements.CountAsync());
        Assert.Empty(await verify.InventoryCostLayers.ToListAsync());
        Assert.Empty(await verify.JournalEntries.ToListAsync());
    }

    [PostgresFact]
    public async Task Transfer_rejects_cross_company_or_inactive_warehouse_and_same_warehouse()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var sourceId = Guid.NewGuid();
        var destinationId = Guid.NewGuid();

        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Warehouse scope acceptance",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Warehouses.AddRange(
                new Warehouse { Id = sourceId, CompanyId = companyId, Code = "WH-1", Name = "One" },
                new Warehouse { Id = destinationId, CompanyId = Guid.NewGuid(), Code = "WH-2", Name = "Foreign" });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = itemId, CompanyId = companyId, Sku = "SCOPE-TRANSFER", Name = "Scope transfer",
                ValuationMethod = ValuationMethod.AVCO, QuantityOnHand = 1m, AverageCost = 1m
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId);
        var service = new InventoryService(ctx,
            new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions()));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.TransferAsync(companyId, itemId, sourceId, sourceId, 1m, new DateTime(2026, 12, 20)));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.TransferAsync(companyId, itemId, sourceId, destinationId, 1m, new DateTime(2026, 12, 20)));
        Assert.Empty(await ctx.InventoryMovements.ToListAsync());
    }
}
