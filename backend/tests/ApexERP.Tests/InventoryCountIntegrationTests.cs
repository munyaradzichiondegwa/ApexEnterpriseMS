using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class InventoryCountIntegrationTests
{
    [PostgresFact]
    public async Task Inventory_count_requires_independent_capture_and_posts_variances_atomically()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        var gainId = Guid.NewGuid();
        var lossId = Guid.NewGuid();
        var increaseItemId = Guid.NewGuid();
        var decreaseItemId = Guid.NewGuid();
        var driftItemId = Guid.NewGuid();
        var preparerId = Guid.NewGuid();
        var counterId = Guid.NewGuid();
        var posterId = Guid.NewGuid();
        var countDate = new DateTime(2026, 12, 20);

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Inventory count acceptance",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
                Status = PeriodStatus.Open
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = assetId, CompanyId = companyId, Code = "1300", Name = "Inventory", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = gainId, CompanyId = companyId, Code = "4100", Name = "Inventory count gain", Type = GlAccountType.Income, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = lossId, CompanyId = companyId, Code = "5100", Name = "Inventory count loss", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true });
            seed.CompanySettings.AddRange(
                new CompanySetting { CompanyId = companyId, Key = "inventory.accounting.adjustmentGainAccountId", Value = gainId.ToString() },
                new CompanySetting { CompanyId = companyId, Key = "inventory.accounting.adjustmentLossAccountId", Value = lossId.ToString() });
            seed.Warehouses.Add(new Warehouse
            {
                Id = warehouseId, CompanyId = companyId, Code = "COUNT-WH", Name = "Count warehouse"
            });
            seed.InventoryItems.AddRange(
                new InventoryItem
                {
                    Id = increaseItemId, CompanyId = companyId, Sku = "COUNT-INCREASE",
                    Name = "Count increase", AssetAccountId = assetId, CogsAccountId = lossId,
                    QuantityOnHand = 10m, AverageCost = 2m, ValuationMethod = ValuationMethod.AVCO
                },
                new InventoryItem
                {
                    Id = decreaseItemId, CompanyId = companyId, Sku = "COUNT-DECREASE",
                    Name = "Count decrease", AssetAccountId = assetId, CogsAccountId = lossId,
                    QuantityOnHand = 5m, AverageCost = 3m, ValuationMethod = ValuationMethod.AVCO
                },
                new InventoryItem
                {
                    Id = driftItemId, CompanyId = companyId, Sku = "COUNT-DRIFT",
                    Name = "Ledger drift item", AssetAccountId = assetId, CogsAccountId = lossId,
                    QuantityOnHand = 99m, AverageCost = 4m, ValuationMethod = ValuationMethod.AVCO
                });
            seed.InventoryMovements.AddRange(
                new InventoryMovement
                {
                    CompanyId = companyId, InventoryItemId = increaseItemId, WarehouseId = warehouseId,
                    MovementDate = new DateTime(2026, 12, 1), MovementType = MovementType.GRN,
                    Quantity = 10m, UnitCost = 2m
                },
                new InventoryMovement
                {
                    CompanyId = companyId, InventoryItemId = decreaseItemId, WarehouseId = warehouseId,
                    MovementDate = new DateTime(2026, 12, 1), MovementType = MovementType.GRN,
                    Quantity = 5m, UnitCost = 3m
                },
                new InventoryMovement
                {
                    CompanyId = companyId, InventoryItemId = driftItemId, WarehouseId = warehouseId,
                    MovementDate = new DateTime(2026, 12, 1), MovementType = MovementType.GRN,
                    Quantity = 2m, UnitCost = 4m
                });
            await seed.SaveChangesAsync();
        }

        Guid countId;
        await using (var ctx = db.NewContext(companyId))
        {
            var service = new InventoryService(ctx,
                new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions()));
            var driftError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateCountAsync(companyId, warehouseId, countDate, preparerId));
            Assert.Contains("item-master quantity does not reconcile", driftError.Message);
            var driftItem = await ctx.InventoryItems.SingleAsync(x => x.Id == driftItemId);
            driftItem.QuantityOnHand = 2m;
            await ctx.SaveChangesAsync();

            var count = await service.CreateCountAsync(companyId, warehouseId, countDate, preparerId);
            countId = count.Id;
            var lines = await ctx.InventoryCountLines.Where(x => x.InventoryCountId == countId).ToListAsync();
            Assert.Equal(3, lines.Count);
            Assert.Equal(10m, lines.Single(x => x.InventoryItemId == increaseItemId).ExpectedQuantity);
            Assert.Equal(5m, lines.Single(x => x.InventoryItemId == decreaseItemId).ExpectedQuantity);
            Assert.Equal(2m, lines.Single(x => x.InventoryItemId == driftItemId).ExpectedQuantity);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.PostCountAsync(companyId, countId, posterId));

            var increase = lines.Single(x => x.InventoryItemId == increaseItemId);
            var decrease = lines.Single(x => x.InventoryItemId == decreaseItemId);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RecordCountAsync(companyId, countId, increase.Id, 12m, preparerId));
            await service.RecordCountAsync(companyId, countId, increase.Id, 12m, counterId);
            await service.RecordCountAsync(companyId, countId, decrease.Id, 4m, counterId);
            await service.RecordCountAsync(companyId, countId,
                lines.Single(x => x.InventoryItemId == driftItemId).Id, 2m, counterId);
            var posted = await service.PostCountAsync(companyId, countId, posterId);
            Assert.Equal("Posted", posted.Status);
            Assert.Equal(posterId, posted.PostedBy);
        }

        await using var verify = db.NewContext(companyId);
        Assert.Equal(12m, (await verify.InventoryItems.SingleAsync(x => x.Id == increaseItemId)).QuantityOnHand);
        Assert.Equal(4m, (await verify.InventoryItems.SingleAsync(x => x.Id == decreaseItemId)).QuantityOnHand);
        Assert.Equal(5, await verify.InventoryMovements.CountAsync());
        Assert.Equal(2, await verify.JournalEntries.CountAsync());
        var recordedLines = await verify.InventoryCountLines.Where(x => x.InventoryCountId == countId).ToListAsync();
        Assert.All(recordedLines, line => Assert.True(line.IsCounted));
        Assert.All(recordedLines, line => Assert.Equal(counterId, line.CountedBy));
        Assert.All(recordedLines, line => Assert.NotNull(line.CountedAt));

        // A second count must not overwrite stock moved after its snapshot.
        await using var next = db.NewContext(companyId);
        var nextService = new InventoryService(next,
            new GlPostingService(next, new AuditService(next), new JournalControlOptions()));
        var nextCount = await nextService.CreateCountAsync(companyId, warehouseId, countDate, preparerId);
        var nextLines = await next.InventoryCountLines.Where(x => x.InventoryCountId == nextCount.Id).ToListAsync();
        foreach (var line in nextLines)
            await nextService.RecordCountAsync(companyId, nextCount.Id, line.Id, line.ExpectedQuantity, counterId);
        await nextService.ReceiveAsync(companyId, increaseItemId, warehouseId, 1m, 2m,
            countDate, MovementType.Adjustment, "AFTER-COUNT-SNAPSHOT");
        var stale = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            nextService.PostCountAsync(companyId, nextCount.Id, posterId));
        Assert.Contains("changed after the count snapshot", stale.Message);
        Assert.Equal("Draft", (await next.InventoryCounts.AsNoTracking().SingleAsync(x => x.Id == nextCount.Id)).Status);

    }
    [PostgresFact]
    public async Task Physical_count_positive_variances_create_identified_lot_and_serial_balances()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        var gainId = Guid.NewGuid();
        var lossId = Guid.NewGuid();
        var grniId = Guid.NewGuid();
        var lotItemId = Guid.NewGuid();
        var serialItemId = Guid.NewGuid();
        var sourceMovementId = Guid.NewGuid();
        var expiredMovementId = Guid.NewGuid();
        var countDate = new DateTime(2026, 12, 20);
        var expiryDate = new DateTime(2027, 6, 30);
        var preparerId = Guid.NewGuid();
        var counterId = Guid.NewGuid();
        var posterId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Traceable count variance company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
                Status = PeriodStatus.Open
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = assetId, CompanyId = companyId, Code = "1300", Name = "Inventory", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = gainId, CompanyId = companyId, Code = "4100", Name = "Count gain", Type = GlAccountType.Income, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = lossId, CompanyId = companyId, Code = "5100", Name = "Count loss", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = grniId, CompanyId = companyId, Code = "2100", Name = "GRNI", Type = GlAccountType.Liability, Currency = "USD", IsActive = true, IsPostable = true });
            seed.CompanySettings.AddRange(
                new CompanySetting { CompanyId = companyId, Key = "inventory.accounting.adjustmentGainAccountId", Value = gainId.ToString() },
                new CompanySetting { CompanyId = companyId, Key = "inventory.accounting.adjustmentLossAccountId", Value = lossId.ToString() },
                new CompanySetting { CompanyId = companyId, Key = "inventory.accounting.grniAccountId", Value = grniId.ToString() },
                new CompanySetting { CompanyId = companyId, Key = "inventory.accounting.wipAccountId", Value = assetId.ToString() });
            seed.Warehouses.Add(new Warehouse { Id = warehouseId, CompanyId = companyId, Code = "TRACE-COUNT", Name = "Traceable count warehouse", IsActive = true });
            seed.InventoryItems.AddRange(
                new InventoryItem
                {
                    Id = lotItemId, CompanyId = companyId, Sku = "LOT-COUNT", Name = "Lot tracked stock",
                    AssetAccountId = assetId, CogsAccountId = lossId, QuantityOnHand = 7m,
                    AverageCost = 4m, ValuationMethod = ValuationMethod.AVCO, IsActive = true,
                    RequiresLotTracking = true, RequiresExpiryTracking = true
                },
                new InventoryItem
                {
                    Id = serialItemId, CompanyId = companyId, Sku = "SERIAL-COUNT", Name = "Serial tracked stock",
                    AssetAccountId = assetId, CogsAccountId = lossId, QuantityOnHand = 0m,
                    AverageCost = 10m, ValuationMethod = ValuationMethod.FIFO, IsActive = true,
                    RequiresLotTracking = true, RequiresSerialTracking = true, RequiresExpiryTracking = true
                });
            seed.InventoryMovements.Add(new InventoryMovement
            {
                Id = sourceMovementId, CompanyId = companyId, InventoryItemId = lotItemId,
                WarehouseId = warehouseId, MovementDate = new DateTime(2026, 12, 1),
                MovementType = MovementType.GRN, Quantity = 5m, UnitCost = 4m
            });
            seed.InventoryMovements.Add(new InventoryMovement
            {
                Id = expiredMovementId, CompanyId = companyId, InventoryItemId = lotItemId,
                WarehouseId = warehouseId, MovementDate = new DateTime(2026, 11, 1),
                MovementType = MovementType.GRN, Quantity = 2m, UnitCost = 4m
            });
            seed.InventoryLotBalances.AddRange(
                new InventoryLotBalance
                {
                    CompanyId = companyId, InventoryItemId = lotItemId, WarehouseId = warehouseId,
                    LotNumber = "LOT-A", ExpiryDate = expiryDate, QuantityOnHand = 5m,
                    UnitCost = 4m, SourceMovementId = sourceMovementId
                },
                new InventoryLotBalance
                {
                    CompanyId = companyId, InventoryItemId = lotItemId, WarehouseId = warehouseId,
                    LotNumber = "LOT-EXPIRED", ExpiryDate = new DateTime(2026, 11, 30),
                    QuantityOnHand = 2m, UnitCost = 4m, SourceMovementId = expiredMovementId
                });
            await seed.SaveChangesAsync();
        }

        Guid countId;
        await using (var ctx = db.NewContext(companyId))
        {
            var service = new InventoryService(ctx,
                new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions()));
            var count = await service.CreateCountAsync(companyId, warehouseId, countDate, preparerId);
            countId = count.Id;
            var lines = await ctx.InventoryCountLines.Where(x => x.InventoryCountId == countId).ToListAsync();
            var lotAId = await ctx.InventoryLotBalances.Where(x => x.CompanyId == companyId &&
                x.InventoryItemId == lotItemId && x.LotNumber == "LOT-A").Select(x => x.Id).SingleAsync();
            var expiredLotId = await ctx.InventoryLotBalances.Where(x => x.CompanyId == companyId &&
                x.InventoryItemId == lotItemId && x.LotNumber == "LOT-EXPIRED").Select(x => x.Id).SingleAsync();
            var lotLine = lines.Single(x => x.InventoryItemId == lotItemId && x.InventoryLotBalanceId == lotAId);
            var expiredLine = lines.Single(x => x.InventoryItemId == lotItemId && x.InventoryLotBalanceId == expiredLotId);
            var serialLine = lines.Single(x => x.InventoryItemId == serialItemId);
            await service.RecordCountAsync(companyId, countId, lotLine.Id, 7m, counterId);
            await service.RecordCountAsync(companyId, countId, expiredLine.Id, 1m, counterId);
            await service.RecordCountAsync(companyId, countId, serialLine.Id, 1m, counterId,
                countedLotNumber: "LOT-SERIAL", countedSerialNumber: "SN-COUNT-0001",
                countedExpiryDate: expiryDate);
            await service.PostCountAsync(companyId, countId, posterId);
        }

        await using var verify = db.NewContext(companyId);
        Assert.Equal(8m, (await verify.InventoryItems.SingleAsync(x => x.Id == lotItemId)).QuantityOnHand);
        Assert.Equal(1m, (await verify.InventoryItems.SingleAsync(x => x.Id == serialItemId)).QuantityOnHand);
        var lotBalances = await verify.InventoryLotBalances.Where(x => x.InventoryItemId == lotItemId).ToListAsync();
        Assert.Equal(8m, lotBalances.Sum(x => x.QuantityOnHand));
        Assert.Equal(1m, lotBalances.Single(x => x.LotNumber == "LOT-EXPIRED").QuantityOnHand);
        Assert.Contains(lotBalances, x => x.LotNumber == "LOT-A" && x.ExpiryDate == expiryDate);
        var serialBalance = await verify.InventoryLotBalances.SingleAsync(x => x.InventoryItemId == serialItemId);
        Assert.Equal("SN-COUNT-0001", serialBalance.SerialNumber);
        Assert.Equal("LOT-SERIAL", serialBalance.LotNumber);
        Assert.Equal(expiryDate, serialBalance.ExpiryDate);
        Assert.Equal(3, await verify.InventoryMovements.CountAsync(x => x.MovementType == MovementType.Adjustment));
        var expiredWriteOff = await verify.InventoryMovements.SingleAsync(x =>
            x.Reference != null && x.Reference.StartsWith($"EXPIRY-WRITEOFF:COUNT:{countId:N}:"));
        Assert.Equal(MovementType.Adjustment, expiredWriteOff.MovementType);
        Assert.Equal(-1m, expiredWriteOff.Quantity);
        Assert.Equal("Posted", (await verify.InventoryCounts.SingleAsync(x => x.Id == countId)).Status);
    }

    [PostgresFact]
    public async Task Serial_tracked_receipts_and_issues_preserve_exact_lot_identity_and_reject_reuse()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        var grniId = Guid.NewGuid();
        var lossId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var expiredItemId = Guid.NewGuid();
        var date = new DateTime(2026, 12, 20);

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Serial traceability acceptance",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
                Status = PeriodStatus.Open
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = assetId, CompanyId = companyId, Code = "1300", Name = "Inventory", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = grniId, CompanyId = companyId, Code = "2100", Name = "GRNI", Type = GlAccountType.Liability, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = lossId, CompanyId = companyId, Code = "5100", Name = "Inventory loss", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true });
            seed.CompanySettings.AddRange(
                new CompanySetting { CompanyId = companyId, Key = "inventory.accounting.grniAccountId", Value = grniId.ToString() },
                new CompanySetting { CompanyId = companyId, Key = "inventory.accounting.adjustmentLossAccountId", Value = lossId.ToString() },
                new CompanySetting { CompanyId = companyId, Key = "inventory.accounting.wipAccountId", Value = assetId.ToString() });
            seed.InventoryItems.AddRange(
                new InventoryItem
                {
                    Id = itemId, CompanyId = companyId, Sku = "SERIAL-01", Name = "Serialized device",
                    AssetAccountId = assetId, CogsAccountId = lossId,
                    ValuationMethod = ValuationMethod.FIFO, RequiresLotTracking = true,
                    RequiresSerialTracking = true
                },
                new InventoryItem
                {
                    Id = expiredItemId, CompanyId = companyId, Sku = "EXPIRED-LOT-01", Name = "Expired lot-controlled material",
                    AssetAccountId = assetId, CogsAccountId = lossId,
                    ValuationMethod = ValuationMethod.FIFO, RequiresLotTracking = true,
                    RequiresExpiryTracking = true
                });
            await seed.SaveChangesAsync();
        }

        await using (var ctx = db.NewContext(companyId))
        {
            var service = new InventoryService(ctx,
                new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions()));
            var receipt = await service.ReceiveAsync(companyId, itemId, null, 1m, 15m,
                date, MovementType.GRN, "SERIAL-RECEIPT", lotNumber: "LOT-A",
                serialNumber: "SER-0001", expiryDate: new DateTime(2027, 12, 31));
            var lot = await ctx.InventoryLotBalances.SingleAsync(x => x.InventoryItemId == itemId);
            Assert.Equal(receipt.Id, lot.SourceMovementId);
            Assert.Equal("SER-0001", lot.SerialNumber);
            Assert.Equal(1m, lot.QuantityOnHand);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ReceiveAsync(companyId, itemId, null, 1m, 15m, date,
                    MovementType.GRN, "DUPLICATE-SERIAL", lotNumber: "LOT-A",
                    serialNumber: "SER-0001"));

            var issue = await service.IssueAsync(companyId, itemId, null, 1m, date,
                MovementType.Adjustment, "SERIAL-ISSUE", lotNumber: "LOT-A",
                serialNumber: "SER-0001");
            Assert.Equal(-1m, issue.Quantity);
            Assert.Equal(0m, lot.QuantityOnHand);

            var expiredItem = await ctx.InventoryItems.SingleAsync(x => x.Sku == "EXPIRED-LOT-01");
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ReceiveAsync(companyId, expiredItem.Id, null, 3m, 4m,
                    new DateTime(2026, 12, 1), MovementType.GRN, "MISSING-EXPIRY", lotNumber: "LOT-MISSING"));
            var expiredReceipt = await service.ReceiveAsync(companyId, expiredItem.Id, null, 3m, 4m,
                new DateTime(2026, 12, 1), MovementType.GRN, "EXPIRED-LOT-RECEIPT",
                lotNumber: "LOT-EXPIRED", expiryDate: new DateTime(2026, 12, 15));
            var expiredBalance = await ctx.InventoryLotBalances.SingleAsync(x =>
                x.InventoryItemId == expiredItem.Id && x.LotNumber == "LOT-EXPIRED");
            await service.SetLotQuarantineAsync(companyId, expiredBalance.Id, true,
                "Expired batch controlled write-off", Guid.NewGuid());
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.IssueAsync(companyId, expiredItem.Id, null, 1m, date,
                    MovementType.ProductionIssue, "EXPIRED-PRODUCTION-ISSUE",
                    lotNumber: "LOT-EXPIRED"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.IssueAsync(companyId, expiredItem.Id, null, 1m, date,
                    MovementType.Adjustment, "EXPIRED-GENERAL-ADJUSTMENT",
                    lotNumber: "LOT-EXPIRED"));
            await service.IssueAsync(companyId, expiredItem.Id, null, 1m, date,
                MovementType.Adjustment, "EXPIRY-WRITEOFF:damaged stock",
                lotNumber: "LOT-EXPIRED", traceBalanceId: expiredBalance.Id,
                sourceMovementId: expiredReceipt.Id);
        }

        await using var verify = db.NewContext(companyId);
        Assert.Equal(0m, (await verify.InventoryItems.SingleAsync(x => x.Id == itemId)).QuantityOnHand);
        Assert.Equal(0m, (await verify.InventoryLotBalances.SingleAsync(x => x.InventoryItemId == itemId)).QuantityOnHand);
        Assert.Equal(2m, (await verify.InventoryItems.SingleAsync(x => x.Id == expiredItemId)).QuantityOnHand);
        Assert.Equal(2m, (await verify.InventoryLotBalances.SingleAsync(x => x.InventoryItemId == expiredItemId)).QuantityOnHand);
        Assert.Equal(4, await verify.InventoryMovements.CountAsync());
        Assert.Single(await verify.InventoryCostLayers.Where(x => x.InventoryItemId == itemId).ToListAsync());
    }

    [PostgresFact]
    public async Task Expiry_tracked_issue_uses_FEFO_and_keeps_FIFO_valuation_sequence()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        var grniId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var date = new DateTime(2026, 12, 20);
        var longExpiryDate = new DateTime(2027, 6, 30);
        var soonExpiryDate = new DateTime(2027, 1, 15);

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "FEFO and FIFO separation acceptance",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
                Status = PeriodStatus.Open
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = assetId, CompanyId = companyId, Code = "1300", Name = "Inventory and WIP", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = grniId, CompanyId = companyId, Code = "2100", Name = "GRNI", Type = GlAccountType.Liability, Currency = "USD", IsActive = true, IsPostable = true });
            seed.CompanySettings.AddRange(
                new CompanySetting { CompanyId = companyId, Key = "inventory.accounting.grniAccountId", Value = grniId.ToString() },
                new CompanySetting { CompanyId = companyId, Key = "inventory.accounting.wipAccountId", Value = assetId.ToString() });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = itemId, CompanyId = companyId, Sku = "FEFO-FIFO-01",
                Name = "Expiry-controlled FIFO material", AssetAccountId = assetId,
                CogsAccountId = assetId, ValuationMethod = ValuationMethod.FIFO,
                RequiresLotTracking = true, RequiresExpiryTracking = true,
                IsActive = true
            });
            await seed.SaveChangesAsync();
        }

        Guid longReceiptId;
        Guid soonReceiptId;
        Guid expiredReceiptId;
        await using (var ctx = db.NewContext(companyId))
        {
            var service = new InventoryService(ctx,
                new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions()));

            var longReceipt = await service.ReceiveAsync(companyId, itemId, null, 2m, 10m,
                new DateTime(2026, 12, 1), MovementType.GRN, "FEFO-LONG-EXPIRY",
                lotNumber: "LOT-LONG", expiryDate: longExpiryDate);
            var soonReceipt = await service.ReceiveAsync(companyId, itemId, null, 2m, 20m,
                new DateTime(2026, 12, 2), MovementType.GRN, "FEFO-SOON-EXPIRY",
                lotNumber: "LOT-SOON", expiryDate: soonExpiryDate);
            var expiredReceipt = await service.ReceiveAsync(companyId, itemId, null, 2m, 30m,
                new DateTime(2026, 12, 3), MovementType.GRN, "FEFO-ALREADY-EXPIRED",
                lotNumber: "LOT-EXPIRED", expiryDate: new DateTime(2026, 12, 15));
            longReceiptId = longReceipt.Id;
            soonReceiptId = soonReceipt.Id;
            expiredReceiptId = expiredReceipt.Id;

            // No lot is specified: the service must physically consume the earliest-expiring
            // eligible lot first, while financial FIFO remains based on receipt chronology.
            var issue = await service.IssueAsync(companyId, itemId, null, 3m, date,
                MovementType.ProductionIssue, "FEFO-PRODUCTION-ISSUE");
            Assert.Equal(-3m, issue.Quantity);
            Assert.Equal(40m, Math.Round(issue.UnitCost * 3m, 2));
        }

        await using var verify = db.NewContext(companyId);
        var balances = await verify.InventoryLotBalances.Where(x =>
            x.CompanyId == companyId && x.InventoryItemId == itemId).ToListAsync();
        Assert.Equal(0m, balances.Single(x => x.SourceMovementId == soonReceiptId).QuantityOnHand);
        Assert.Equal(1m, balances.Single(x => x.SourceMovementId == longReceiptId).QuantityOnHand);
        Assert.Equal(2m, balances.Single(x => x.SourceMovementId == expiredReceiptId).QuantityOnHand);

        var layers = await verify.InventoryCostLayers.Where(x =>
            x.CompanyId == companyId && x.InventoryItemId == itemId).ToListAsync();
        Assert.Equal(0m, layers.Single(x => x.SourceMovementId == longReceiptId).RemainingQuantity);
        Assert.Equal(1m, layers.Single(x => x.SourceMovementId == soonReceiptId).RemainingQuantity);
        Assert.Equal(2m, layers.Single(x => x.SourceMovementId == expiredReceiptId).RemainingQuantity);

        var issueMovement = await verify.InventoryMovements.SingleAsync(x =>
            x.CompanyId == companyId && x.Reference == "FEFO-PRODUCTION-ISSUE");
        Assert.Equal(40m / 3m, issueMovement.UnitCost, 6);
        Assert.Equal(3m, (await verify.InventoryItems.SingleAsync(x => x.Id == itemId)).QuantityOnHand);
        Assert.Equal(4, await verify.InventoryMovements.CountAsync(x => x.CompanyId == companyId));
        Assert.Equal(4, await verify.JournalEntries.CountAsync(x => x.CompanyId == companyId));
    }

}
