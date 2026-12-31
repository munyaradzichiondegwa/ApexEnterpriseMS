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
    public async Task Inventory_receipts_and_issues_reject_backdating_before_the_latest_item_movement()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Inventory chronology acceptance",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = itemId, CompanyId = companyId, Sku = "CHRONOLOGY-1",
                Name = "Chronology item", QuantityOnHand = 5m, AverageCost = 10m,
                ValuationMethod = ValuationMethod.AVCO
            });
            seed.InventoryMovements.Add(new InventoryMovement
            {
                CompanyId = companyId, InventoryItemId = itemId,
                MovementDate = new DateTime(2026, 12, 20), MovementType = MovementType.GRN,
                Quantity = 5m, UnitCost = 10m, Reference = "LATEST-RECEIPT"
            });
            await seed.SaveChangesAsync();
        }

        await using (var ctx = db.NewContext(companyId))
        {
            var service = new InventoryService(ctx,
                new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions()));
            var receipt = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ReceiveAsync(companyId, itemId, null, 2m, 11m,
                    new DateTime(2026, 12, 19), MovementType.GRN, "BACKDATED-RECEIPT"));
            Assert.Contains("receipt cannot be backdated", receipt.Message);
            var issue = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.IssueAsync(companyId, itemId, null, 2m,
                    new DateTime(2026, 12, 19), MovementType.Sale, "BACKDATED-ISSUE"));
            Assert.Contains("issue cannot be backdated", issue.Message);
        }

        await using var verify = db.NewContext(companyId);
        Assert.Equal(5m, (await verify.InventoryItems.SingleAsync(x => x.Id == itemId)).QuantityOnHand);
        Assert.Single(await verify.InventoryMovements.ToListAsync());
        Assert.Empty(await verify.InventoryCostLayers.ToListAsync());
        Assert.Empty(await verify.JournalEntries.ToListAsync());
    }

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

    [PostgresFact]
    public async Task Warehouse_transfer_preserves_lot_expiry_and_unique_serial_identity()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var sourceId = Guid.NewGuid();
        var destinationId = Guid.NewGuid();
        var lotItemId = Guid.NewGuid();
        var serialItemId = Guid.NewGuid();
        var lotReceiptId = Guid.NewGuid();
        var serialReceiptId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Traceable warehouse transfer",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Warehouses.AddRange(
                new Warehouse { Id = sourceId, CompanyId = companyId, Code = "TRACE-S", Name = "Trace source" },
                new Warehouse { Id = destinationId, CompanyId = companyId, Code = "TRACE-D", Name = "Trace destination" });
            seed.InventoryItems.AddRange(
                new InventoryItem
                {
                    Id = lotItemId, CompanyId = companyId, Sku = "LOT-XFER", Name = "Expiry tracked lot",
                    QuantityOnHand = 10m, AverageCost = 5m, ValuationMethod = ValuationMethod.AVCO,
                    RequiresLotTracking = true, RequiresExpiryTracking = true
                },
                new InventoryItem
                {
                    Id = serialItemId, CompanyId = companyId, Sku = "SERIAL-XFER", Name = "Serial tracked unit",
                    QuantityOnHand = 1m, AverageCost = 20m, ValuationMethod = ValuationMethod.AVCO,
                    RequiresSerialTracking = true
                });
            seed.InventoryMovements.AddRange(
                new InventoryMovement
                {
                    Id = lotReceiptId, CompanyId = companyId, InventoryItemId = lotItemId,
                    WarehouseId = sourceId, MovementDate = new DateTime(2026, 12, 1),
                    MovementType = MovementType.GRN, Quantity = 10m, UnitCost = 5m, Reference = "LOT-RECEIPT"
                },
                new InventoryMovement
                {
                    Id = serialReceiptId, CompanyId = companyId, InventoryItemId = serialItemId,
                    WarehouseId = sourceId, MovementDate = new DateTime(2026, 12, 1),
                    MovementType = MovementType.GRN, Quantity = 1m, UnitCost = 20m, Reference = "SERIAL-RECEIPT"
                });
            seed.InventoryLotBalances.AddRange(
                new InventoryLotBalance
                {
                    CompanyId = companyId, InventoryItemId = lotItemId, WarehouseId = sourceId,
                    LotNumber = "LOT-EXP-01", ExpiryDate = new DateTime(2027, 1, 15),
                    QuantityOnHand = 4m, UnitCost = 4m, SourceMovementId = lotReceiptId
                },
                new InventoryLotBalance
                {
                    CompanyId = companyId, InventoryItemId = lotItemId, WarehouseId = sourceId,
                    LotNumber = "LOT-EXP-02", ExpiryDate = new DateTime(2027, 2, 15),
                    QuantityOnHand = 6m, UnitCost = 6m, SourceMovementId = lotReceiptId
                },
                new InventoryLotBalance
                {
                    CompanyId = companyId, InventoryItemId = serialItemId, WarehouseId = sourceId,
                    LotNumber = "SERIAL-001", SerialNumber = "SERIAL-001",
                    QuantityOnHand = 1m, UnitCost = 20m, SourceMovementId = serialReceiptId
                });
            await seed.SaveChangesAsync();
        }

        await using (var ctx = db.NewContext(companyId))
        {
            var service = new InventoryService(ctx,
                new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions()));
            await service.TransferAsync(companyId, lotItemId, sourceId, destinationId,
                5m, new DateTime(2026, 12, 20));
            await service.TransferAsync(companyId, serialItemId, sourceId, destinationId,
                1m, new DateTime(2026, 12, 20));
        }

        await using var verify = db.NewContext(companyId);
        var lotBalances = await verify.InventoryLotBalances.Where(x => x.InventoryItemId == lotItemId).ToListAsync();
        Assert.Equal(5m, lotBalances.Where(x => x.WarehouseId == sourceId).Sum(x => x.QuantityOnHand));
        Assert.Equal(5m, lotBalances.Where(x => x.WarehouseId == destinationId).Sum(x => x.QuantityOnHand));
        Assert.Equal(4m, lotBalances.Single(x => x.WarehouseId == destinationId && x.LotNumber == "LOT-EXP-01").QuantityOnHand);
        Assert.Equal(1m, lotBalances.Single(x => x.WarehouseId == destinationId && x.LotNumber == "LOT-EXP-02").QuantityOnHand);
        Assert.Equal(new DateTime(2027, 1, 15),
            lotBalances.Single(x => x.WarehouseId == destinationId && x.LotNumber == "LOT-EXP-01").ExpiryDate!.Value);
        var serial = await verify.InventoryLotBalances.SingleAsync(x =>
            x.InventoryItemId == serialItemId && x.SerialNumber == "SERIAL-001");
        Assert.Equal(destinationId, serial.WarehouseId);
        Assert.Equal(1m, serial.QuantityOnHand);
        Assert.Equal(10m, (await verify.InventoryItems.SingleAsync(x => x.Id == lotItemId)).QuantityOnHand);
        Assert.Equal(1m, (await verify.InventoryItems.SingleAsync(x => x.Id == serialItemId)).QuantityOnHand);
    }

    [PostgresFact]
    public async Task Stock_issue_cannot_consume_quantity_allocated_to_a_different_warehouse()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var requestedWarehouseId = Guid.NewGuid();
        var stockedWarehouseId = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid();
        var expenseAccountId = Guid.NewGuid();

        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Warehouse issue isolation",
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
                new GlAccount { Id = expenseAccountId, CompanyId = companyId, Code = "5100", Name = "Cost of sales", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true });
            seed.Warehouses.AddRange(
                new Warehouse { Id = requestedWarehouseId, CompanyId = companyId, Code = "WH-REQUEST", Name = "Requested warehouse" },
                new Warehouse { Id = stockedWarehouseId, CompanyId = companyId, Code = "WH-STOCK", Name = "Stocked warehouse" });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = itemId, CompanyId = companyId, Sku = "WAREHOUSE-ISSUE",
                Name = "Warehouse issue item", AssetAccountId = assetAccountId,
                CogsAccountId = expenseAccountId, ValuationMethod = ValuationMethod.AVCO,
                QuantityOnHand = 10m, AverageCost = 5m
            });
            seed.InventoryMovements.Add(new InventoryMovement
            {
                CompanyId = companyId, InventoryItemId = itemId, WarehouseId = stockedWarehouseId,
                MovementDate = new DateTime(2026, 12, 1), MovementType = MovementType.GRN,
                Quantity = 10m, UnitCost = 5m, Reference = "STOCKED-ELSEWHERE"
            });
            await seed.SaveChangesAsync();
        }

        await using (var ctx = db.NewContext(companyId))
        {
            var service = new InventoryService(ctx,
                new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions()));
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.IssueAsync(companyId, itemId, requestedWarehouseId, 1m,
                    new DateTime(2026, 12, 20), MovementType.Adjustment, "WRONG-WAREHOUSE"));
            Assert.Contains("selected warehouse", error.Message);
        }

        await using var verify = db.NewContext(companyId);
        Assert.Equal(10m, (await verify.InventoryItems.SingleAsync(x => x.Id == itemId)).QuantityOnHand);
        Assert.Single(await verify.InventoryMovements.ToListAsync());
        Assert.Empty(await verify.JournalEntries.ToListAsync());
    }


    [PostgresFact]
    public async Task Warehouse_transfer_cannot_move_quarantined_lot_and_leaves_both_locations_unchanged()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var sourceId = Guid.NewGuid();
        var destinationId = Guid.NewGuid();
        var receiptId = Guid.NewGuid();
        var lotId = Guid.NewGuid();
        var quarantineActorId = Guid.NewGuid();
        var quarantineDate = new DateTime(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc);
        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Quarantine transfer acceptance",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Warehouses.AddRange(
                new Warehouse { Id = sourceId, CompanyId = companyId, Code = "Q-SRC", Name = "Quarantine source" },
                new Warehouse { Id = destinationId, CompanyId = companyId, Code = "Q-DST", Name = "Quarantine destination" });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = itemId, CompanyId = companyId, Sku = "Q-LOT", Name = "Quarantined lot",
                QuantityOnHand = 5m, AverageCost = 7m, ValuationMethod = ValuationMethod.AVCO,
                RequiresLotTracking = true
            });
            seed.InventoryMovements.Add(new InventoryMovement
            {
                Id = receiptId, CompanyId = companyId, InventoryItemId = itemId,
                WarehouseId = sourceId, MovementDate = new DateTime(2026, 12, 1),
                MovementType = MovementType.GRN, Quantity = 5m, UnitCost = 7m, Reference = "Q-RECEIPT"
            });
            seed.InventoryLotBalances.Add(new InventoryLotBalance
            {
                Id = lotId, CompanyId = companyId, InventoryItemId = itemId, WarehouseId = sourceId,
                LotNumber = "Q-LOT-001", QuantityOnHand = 5m, UnitCost = 7m,
                SourceMovementId = receiptId, IsQuarantined = true,
                QuarantineReason = "Supplier quality nonconformance",
                QuarantinedAt = quarantineDate, QuarantinedBy = quarantineActorId
            });
            seed.InventoryLotQuarantineEvents.Add(new InventoryLotQuarantineEvent
            {
                CompanyId = companyId, InventoryLotBalanceId = lotId,
                Action = "Quarantined", Reason = "Supplier quality nonconformance",
                ActorId = quarantineActorId, OccurredAt = quarantineDate
            });
            await seed.SaveChangesAsync();
        }

        await using (var ctx = db.NewContext(companyId))
        {
            var service = new InventoryService(ctx,
                new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions()));
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.TransferAsync(companyId, itemId, sourceId, destinationId, 2m,
                    new DateTime(2026, 12, 20)));
            Assert.Contains("non-quarantined stock", error.Message);
        }

        await using var verify = db.NewContext(companyId);
        var balance = await verify.InventoryLotBalances.SingleAsync(x => x.Id == lotId);
        Assert.Equal(5m, balance.QuantityOnHand);
        Assert.True(balance.IsQuarantined);
        Assert.Equal(5m, await verify.InventoryMovements.Where(x => x.InventoryItemId == itemId)
            .SumAsync(x => x.Quantity));
        Assert.Empty(await verify.InventoryCostLayers.ToListAsync());
    }

    [PostgresFact]
    public async Task Fifo_opening_stock_allocation_preserves_company_quantity_and_moves_cost_layers_with_evidence()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var sourceMovementId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Opening stock allocation",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Warehouses.Add(new Warehouse
            {
                Id = warehouseId, CompanyId = companyId, Code = "OPEN-WH", Name = "Opening warehouse"
            });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = itemId, CompanyId = companyId, Sku = "OPEN-FIFO",
                Name = "Opening FIFO stock", QuantityOnHand = 10m, AverageCost = 6m,
                ValuationMethod = ValuationMethod.FIFO
            });
            seed.InventoryMovements.Add(new InventoryMovement
            {
                Id = sourceMovementId, CompanyId = companyId, InventoryItemId = itemId,
                MovementDate = new DateTime(2026, 12, 1), MovementType = MovementType.Adjustment,
                Quantity = 4m, UnitCost = 5m, Reference = "LEGACY-UNASSIGNED"
            });
            seed.InventoryCostLayers.Add(new InventoryCostLayer
            {
                CompanyId = companyId, InventoryItemId = itemId,
                ReceiptDate = new DateTime(2026, 12, 1), OriginalQuantity = 4m,
                RemainingQuantity = 4m, UnitCost = 5m, SourceMovementId = sourceMovementId
            });
            await seed.SaveChangesAsync();
        }

        await using (var ctx = db.NewContext(companyId))
        {
            var service = new InventoryService(ctx,
                new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions()));
            var allocated = await service.AllocateOpeningStockAsync(companyId, itemId, warehouseId,
                6m, new DateTime(2026, 12, 1), "OPENING-EVIDENCE-001", actorId, 7m);
            Assert.Equal(6m, allocated.Quantity);
            Assert.Equal("OPENING-ALLOC:OPENING-EVIDENCE-001", allocated.Reference);
            Assert.Equal(actorId, allocated.CreatedBy);
            Assert.Null(allocated.JournalEntryId);

            var duplicate = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.AllocateOpeningStockAsync(companyId, itemId, warehouseId,
                    1m, new DateTime(2026, 12, 1), "OPENING-EVIDENCE-001", actorId, 7m));
            Assert.Contains("already been allocated", duplicate.Message);
        }

        await using var verify = db.NewContext(companyId);
        Assert.Equal(10m, (await verify.InventoryItems.SingleAsync(x => x.Id == itemId)).QuantityOnHand);
        Assert.Equal(0m, await verify.InventoryMovements.Where(x =>
            x.CompanyId == companyId && x.InventoryItemId == itemId && x.WarehouseId == null)
            .SumAsync(x => x.Quantity));
        Assert.Equal(6m, await verify.InventoryMovements.Where(x =>
            x.CompanyId == companyId && x.InventoryItemId == itemId && x.WarehouseId == warehouseId)
            .SumAsync(x => x.Quantity));
        var layers = await verify.InventoryCostLayers.Where(x =>
            x.CompanyId == companyId && x.InventoryItemId == itemId).ToListAsync();
        Assert.Equal(0m, layers.Where(x => x.WarehouseId == null).Sum(x => x.RemainingQuantity));
        Assert.Equal(6m, layers.Where(x => x.WarehouseId == warehouseId).Sum(x => x.RemainingQuantity));
        Assert.Equal(34m, layers.Where(x => x.WarehouseId == warehouseId)
            .Sum(x => x.RemainingQuantity * x.UnitCost));
        var openingSource = await verify.InventoryMovements.SingleAsync(x =>
            x.CompanyId == companyId && x.InventoryItemId == itemId &&
            x.MovementType == MovementType.OpeningBalance);
        Assert.Equal(2m, openingSource.Quantity);
        Assert.Equal(7m, openingSource.UnitCost);
        Assert.Equal(34m, await verify.InventoryMovements.Where(x =>
            x.CompanyId == companyId && x.InventoryItemId == itemId && x.WarehouseId == null)
            .SumAsync(x => x.Quantity * x.UnitCost) +
            await verify.InventoryMovements.Where(x =>
                x.CompanyId == companyId && x.InventoryItemId == itemId && x.WarehouseId == warehouseId)
                .SumAsync(x => x.Quantity * x.UnitCost));
        Assert.Empty(await verify.JournalEntries.ToListAsync());
    }

    [PostgresFact]
    public async Task Avco_opening_stock_allocation_uses_existing_company_average_cost_without_reposting_value()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "AVCO opening allocation",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Warehouses.Add(new Warehouse
            {
                Id = warehouseId, CompanyId = companyId, Code = "AVCO-OPEN", Name = "AVCO opening warehouse"
            });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = itemId, CompanyId = companyId, Sku = "OPEN-AVCO",
                Name = "Opening AVCO stock", QuantityOnHand = 5m, AverageCost = 4m,
                ValuationMethod = ValuationMethod.AVCO
            });
            await seed.SaveChangesAsync();
        }

        await using (var ctx = db.NewContext(companyId))
        {
            var service = new InventoryService(ctx,
                new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions()));
            var allocated = await service.AllocateOpeningStockAsync(companyId, itemId, warehouseId,
                3m, new DateTime(2026, 12, 1), "AVCO-OPENING-001", actorId);
            Assert.Equal(4m, allocated.UnitCost);
            Assert.Equal(3m, allocated.Quantity);
        }

        await using var verify = db.NewContext(companyId);
        Assert.Equal(5m, (await verify.InventoryItems.SingleAsync(x => x.Id == itemId)).QuantityOnHand);
        Assert.Equal(3m, await verify.InventoryMovements.Where(x =>
            x.CompanyId == companyId && x.InventoryItemId == itemId && x.WarehouseId == warehouseId)
            .SumAsync(x => x.Quantity));
        Assert.Equal(0m, await verify.InventoryMovements.Where(x =>
            x.CompanyId == companyId && x.InventoryItemId == itemId && x.WarehouseId == null)
            .SumAsync(x => x.Quantity));
        Assert.Empty(await verify.JournalEntries.ToListAsync());
    }

    [PostgresFact]
    public async Task Tracked_opening_stock_allocation_preserves_lot_identity_and_quarantine_state()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var sourceMovementId = Guid.NewGuid();
        var lotBalanceId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var quarantinedAt = new DateTime(2026, 12, 1);
        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Tracked opening allocation",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Warehouses.Add(new Warehouse
            {
                Id = warehouseId, CompanyId = companyId, Code = "LOT-OPEN", Name = "Lot opening warehouse"
            });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = itemId, CompanyId = companyId, Sku = "OPEN-LOT",
                Name = "Opening lot stock", QuantityOnHand = 3m, AverageCost = 8m,
                ValuationMethod = ValuationMethod.AVCO, RequiresLotTracking = true
            });
            seed.InventoryMovements.Add(new InventoryMovement
            {
                Id = sourceMovementId, CompanyId = companyId, InventoryItemId = itemId,
                MovementDate = new DateTime(2026, 12, 1), MovementType = MovementType.Adjustment,
                Quantity = 3m, UnitCost = 8m, Reference = "LOT-UNASSIGNED"
            });
            seed.InventoryLotBalances.Add(new InventoryLotBalance
            {
                Id = lotBalanceId, CompanyId = companyId, InventoryItemId = itemId, WarehouseId = null,
                LotNumber = "LOT-OPEN-01", ExpiryDate = new DateTime(2027, 12, 31),
                QuantityOnHand = 3m, UnitCost = 8m, SourceMovementId = sourceMovementId,
                IsQuarantined = true, QuarantineReason = "Opening inspection pending",
                QuarantinedAt = quarantinedAt, QuarantinedBy = actorId
            });
            seed.InventoryLotQuarantineEvents.Add(new InventoryLotQuarantineEvent
            {
                CompanyId = companyId, InventoryLotBalanceId = lotBalanceId,
                Action = "Quarantined", Reason = "Opening inspection pending",
                ActorId = actorId, OccurredAt = quarantinedAt
            });
            await seed.SaveChangesAsync();
        }

        await using (var ctx = db.NewContext(companyId))
        {
            var service = new InventoryService(ctx,
                new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions()));
            await service.AllocateOpeningStockAsync(companyId, itemId, warehouseId,
                2m, new DateTime(2026, 12, 1), "LOT-OPENING-001", actorId);
        }

        await using var verify = db.NewContext(companyId);
        var source = await verify.InventoryLotBalances.SingleAsync(x =>
            x.CompanyId == companyId && x.InventoryItemId == itemId && x.WarehouseId == null);
        var destination = await verify.InventoryLotBalances.SingleAsync(x =>
            x.CompanyId == companyId && x.InventoryItemId == itemId && x.WarehouseId == warehouseId);
        Assert.Equal(1m, source.QuantityOnHand);
        Assert.Equal(2m, destination.QuantityOnHand);
        Assert.Equal("LOT-OPEN-01", destination.LotNumber);
        Assert.True(destination.IsQuarantined);
        Assert.Equal("Opening inspection pending", destination.QuarantineReason);
        var carriedEvidence = Assert.Single(await verify.InventoryLotQuarantineEvents
            .Where(x => x.CompanyId == companyId && x.InventoryLotBalanceId == destination.Id)
            .ToListAsync());
        Assert.Equal("Quarantined", carriedEvidence.Action);
        Assert.Equal("Opening inspection pending", carriedEvidence.Reason);
        Assert.Equal(actorId, carriedEvidence.ActorId);
        Assert.Equal(quarantinedAt, carriedEvidence.OccurredAt);
        Assert.Contains("preserved", carriedEvidence.Notes, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(3m, await verify.InventoryMovements.Where(x =>
            x.CompanyId == companyId && x.InventoryItemId == itemId).SumAsync(x => x.Quantity));
    }



    [PostgresFact]
    public async Task Serial_opening_stock_allocation_moves_the_unique_serial_row_instead_of_duplicating_it()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var sourceMovementId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Serial opening allocation",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Warehouses.Add(new Warehouse
            {
                Id = warehouseId, CompanyId = companyId, Code = "SERIAL-OPEN", Name = "Serial opening warehouse"
            });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = itemId, CompanyId = companyId, Sku = "OPEN-SERIAL",
                Name = "Opening serial stock", QuantityOnHand = 1m, AverageCost = 12m,
                ValuationMethod = ValuationMethod.AVCO, RequiresSerialTracking = true
            });
            seed.InventoryMovements.Add(new InventoryMovement
            {
                Id = sourceMovementId, CompanyId = companyId, InventoryItemId = itemId,
                MovementDate = new DateTime(2026, 12, 1), MovementType = MovementType.Adjustment,
                Quantity = 1m, UnitCost = 12m, Reference = "SERIAL-UNASSIGNED"
            });
            seed.InventoryLotBalances.Add(new InventoryLotBalance
            {
                CompanyId = companyId, InventoryItemId = itemId, WarehouseId = null,
                LotNumber = string.Empty, SerialNumber = "SER-OPEN-001", QuantityOnHand = 1m,
                UnitCost = 12m, SourceMovementId = sourceMovementId
            });
            await seed.SaveChangesAsync();
        }

        await using (var ctx = db.NewContext(companyId))
        {
            var service = new InventoryService(ctx,
                new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions()));
            await service.AllocateOpeningStockAsync(companyId, itemId, warehouseId,
                1m, new DateTime(2026, 12, 1), "SERIAL-OPENING-001", actorId);
        }

        await using var verify = db.NewContext(companyId);
        var serial = await verify.InventoryLotBalances.SingleAsync(x =>
            x.CompanyId == companyId && x.InventoryItemId == itemId &&
            x.SerialNumber == "SER-OPEN-001");
        Assert.Equal(warehouseId, serial.WarehouseId);
        Assert.Equal(1m, serial.QuantityOnHand);
        Assert.Equal(1, await verify.InventoryLotBalances.CountAsync(x =>
            x.CompanyId == companyId && x.InventoryItemId == itemId &&
            x.SerialNumber == "SER-OPEN-001"));
    }


    [PostgresFact]
    public async Task Opening_stock_allocation_rejects_negative_existing_warehouse_balances_without_mutation()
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
                Id = companyId, Name = "Negative warehouse allocation guard",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Warehouses.AddRange(
                new Warehouse { Id = sourceId, CompanyId = companyId, Code = "NEG-SRC", Name = "Negative source" },
                new Warehouse { Id = destinationId, CompanyId = companyId, Code = "NEG-DST", Name = "Destination" });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = itemId, CompanyId = companyId, Sku = "OPEN-NEG",
                Name = "Negative warehouse balance item", QuantityOnHand = 4m,
                AverageCost = 5m, ValuationMethod = ValuationMethod.AVCO
            });
            seed.InventoryMovements.Add(new InventoryMovement
            {
                CompanyId = companyId, InventoryItemId = itemId, WarehouseId = sourceId,
                MovementDate = new DateTime(2026, 12, 1), MovementType = MovementType.Sale,
                Quantity = -1m, UnitCost = 5m, Reference = "NEGATIVE-LOCATION-ISSUE"
            });
            await seed.SaveChangesAsync();
        }

        await using (var ctx = db.NewContext(companyId))
        {
            var service = new InventoryService(ctx,
                new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions()));
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.AllocateOpeningStockAsync(companyId, itemId, destinationId,
                    1m, new DateTime(2026, 12, 1), "OPENING-NEGATIVE-001", Guid.NewGuid()));
            Assert.Contains("negative movement balance", error.Message);
        }

        await using var verify = db.NewContext(companyId);
        Assert.Equal(4m, (await verify.InventoryItems.SingleAsync(x => x.Id == itemId)).QuantityOnHand);
        Assert.Single(await verify.InventoryMovements.ToListAsync());
        Assert.Empty(await verify.InventoryCostLayers.ToListAsync());
    }


    [PostgresFact]
    public async Task Opening_stock_allocation_rejects_partial_movement_of_a_serial_identified_lot()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var sourceMovementId = Guid.NewGuid();
        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Serial identified lot allocation",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Warehouses.Add(new Warehouse
            {
                Id = warehouseId, CompanyId = companyId, Code = "SER-LOT-OPEN", Name = "Serial lot warehouse"
            });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = itemId, CompanyId = companyId, Sku = "OPEN-SERIAL-LOT",
                Name = "Serial identified lot", QuantityOnHand = 2m, AverageCost = 4m,
                ValuationMethod = ValuationMethod.AVCO, RequiresLotTracking = true
            });
            seed.InventoryMovements.Add(new InventoryMovement
            {
                Id = sourceMovementId, CompanyId = companyId, InventoryItemId = itemId,
                MovementDate = new DateTime(2026, 12, 1), MovementType = MovementType.Adjustment,
                Quantity = 2m, UnitCost = 4m, Reference = "SERIAL-LOT-UNASSIGNED"
            });
            seed.InventoryLotBalances.Add(new InventoryLotBalance
            {
                CompanyId = companyId, InventoryItemId = itemId, WarehouseId = null,
                LotNumber = "SERIAL-LOT-01", SerialNumber = "SERIAL-IDENTITY-01",
                QuantityOnHand = 2m, UnitCost = 4m, SourceMovementId = sourceMovementId
            });
            await seed.SaveChangesAsync();
        }

        await using (var ctx = db.NewContext(companyId))
        {
            var service = new InventoryService(ctx,
                new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions()));
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.AllocateOpeningStockAsync(companyId, itemId, warehouseId,
                    1m, new DateTime(2026, 12, 1), "SERIAL-LOT-OPENING-001", Guid.NewGuid()));
            Assert.Contains("complete identity", error.Message);
        }

        await using var verify = db.NewContext(companyId);
        var balance = await verify.InventoryLotBalances.SingleAsync(x =>
            x.CompanyId == companyId && x.InventoryItemId == itemId);
        Assert.Null(balance.WarehouseId);
        Assert.Equal(2m, balance.QuantityOnHand);
        Assert.Single(await verify.InventoryMovements.ToListAsync());
    }

    [PostgresFact]
    public async Task Repeated_fifo_lot_transfers_preserve_each_source_layer_provenance()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var sourceId = Guid.NewGuid();
        var middleId = Guid.NewGuid();
        var destinationId = Guid.NewGuid();
        var receiptId = Guid.NewGuid();
        var date = new DateTime(2026, 12, 1);
        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "FIFO lot provenance transfer",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Warehouses.AddRange(
                new Warehouse { Id = sourceId, CompanyId = companyId, Code = "FIFO-S", Name = "FIFO source" },
                new Warehouse { Id = middleId, CompanyId = companyId, Code = "FIFO-M", Name = "FIFO middle" },
                new Warehouse { Id = destinationId, CompanyId = companyId, Code = "FIFO-D", Name = "FIFO destination" });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = itemId, CompanyId = companyId, Sku = "FIFO-LOT-PROVENANCE",
                Name = "FIFO lot provenance", QuantityOnHand = 10m, AverageCost = 4m,
                ValuationMethod = ValuationMethod.FIFO, RequiresLotTracking = true
            });
            seed.InventoryMovements.Add(new InventoryMovement
            {
                Id = receiptId, CompanyId = companyId, InventoryItemId = itemId,
                WarehouseId = sourceId, MovementDate = date, MovementType = MovementType.GRN,
                Quantity = 10m, UnitCost = 4m, Reference = "FIFO-LOT-RECEIPT"
            });
            seed.InventoryLotBalances.Add(new InventoryLotBalance
            {
                CompanyId = companyId, InventoryItemId = itemId, WarehouseId = sourceId,
                LotNumber = "LOT-PROVENANCE-1", QuantityOnHand = 10m,
                UnitCost = 4m, SourceMovementId = receiptId
            });
            seed.InventoryCostLayers.Add(new InventoryCostLayer
            {
                CompanyId = companyId, InventoryItemId = itemId, WarehouseId = sourceId,
                ReceiptDate = date, OriginalQuantity = 10m, RemainingQuantity = 10m,
                UnitCost = 4m, SourceMovementId = receiptId
            });
            await seed.SaveChangesAsync();
        }

        await using (var ctx = db.NewContext(companyId))
        {
            var service = new InventoryService(ctx,
                new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions()));
            await service.TransferAsync(companyId, itemId, sourceId, middleId, 4m, new DateTime(2026, 12, 10));
            await service.TransferAsync(companyId, itemId, sourceId, middleId, 3m, new DateTime(2026, 12, 11));
            await service.TransferAsync(companyId, itemId, middleId, destinationId, 7m, new DateTime(2026, 12, 12));
        }

        await using var verify = db.NewContext(companyId);
        var layers = await verify.InventoryCostLayers.Where(x => x.CompanyId == companyId && x.InventoryItemId == itemId).ToListAsync();
        Assert.Equal(3m, layers.Where(x => x.WarehouseId == sourceId).Sum(x => x.RemainingQuantity));
        Assert.Equal(0m, layers.Where(x => x.WarehouseId == middleId).Sum(x => x.RemainingQuantity));
        Assert.Equal(7m, layers.Where(x => x.WarehouseId == destinationId).Sum(x => x.RemainingQuantity));
        Assert.Equal(40m, layers.Sum(x => x.RemainingQuantity * x.UnitCost));
        var balances = await verify.InventoryLotBalances.Where(x => x.CompanyId == companyId && x.InventoryItemId == itemId).ToListAsync();
        Assert.Equal(3m, balances.Where(x => x.WarehouseId == sourceId).Sum(x => x.QuantityOnHand));
        Assert.Equal(0m, balances.Where(x => x.WarehouseId == middleId).Sum(x => x.QuantityOnHand));
        Assert.Equal(7m, balances.Where(x => x.WarehouseId == destinationId).Sum(x => x.QuantityOnHand));
        Assert.Equal(10m, (await verify.InventoryItems.SingleAsync(x => x.Id == itemId)).QuantityOnHand);
        Assert.Equal(7, await verify.InventoryMovements.CountAsync(x => x.CompanyId == companyId && x.InventoryItemId == itemId));
        Assert.Empty(await verify.JournalEntries.ToListAsync());
    }


}
