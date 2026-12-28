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

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.PostCountAsync(companyId, count.Id, counterId));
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

    [PostgresFact]
    public async Task Expiry_alerts_classify_expired_due_soon_and_missing_dates_with_company_isolation()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var otherCompanyId = Guid.NewGuid();
        var otherTenantId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var otherItemId = Guid.NewGuid();
        var otherLotBalanceId = Guid.NewGuid();
        var expiredLotBalanceId = Guid.NewGuid();
        var initialQuarantineActorId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid();
        var expenseAccountId = Guid.NewGuid();
        var otherAssetAccountId = Guid.NewGuid();
        var otherExpenseAccountId = Guid.NewGuid();
        var today = DateTime.UtcNow.Date;
        var movementIds = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.AddRange(
                new CustomerOrganisation { Id = tenantId, Name = "Expiry alerts tenant" },
                new CustomerOrganisation { Id = otherTenantId, Name = "Other expiry tenant" });
            seed.Companies.AddRange(
                new Company { Id = companyId, TenantId = tenantId, Name = "Expiry alerts company", BaseCurrency = "USD", FunctionalCurrency = "USD" },
                new Company { Id = otherCompanyId, TenantId = otherTenantId, Name = "Other expiry company", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = assetAccountId, CompanyId = companyId, Code = "1300", Name = "Inventory", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = expenseAccountId, CompanyId = companyId, Code = "5100", Name = "COGS", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = otherAssetAccountId, CompanyId = otherCompanyId, Code = "1300", Name = "Other inventory", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = otherExpenseAccountId, CompanyId = otherCompanyId, Code = "5100", Name = "Other COGS", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true });
            seed.Warehouses.Add(new Warehouse { Id = warehouseId, CompanyId = companyId, Code = "EXP-WH", Name = "Expiry warehouse", IsActive = true });
            seed.InventoryItems.AddRange(
                new InventoryItem { Id = itemId, CompanyId = companyId, Sku = "EXP-TRACKED", Name = "Expiry controlled item", AssetAccountId = assetAccountId, CogsAccountId = expenseAccountId, QuantityOnHand = 3m, AverageCost = 4m, IsActive = true, RequiresLotTracking = true, RequiresExpiryTracking = true },
                new InventoryItem { Id = otherItemId, CompanyId = otherCompanyId, Sku = "OTHER-EXP", Name = "Other company item", AssetAccountId = otherAssetAccountId, CogsAccountId = otherExpenseAccountId, QuantityOnHand = 1m, AverageCost = 8m, IsActive = true, RequiresExpiryTracking = true });
            seed.InventoryMovements.AddRange(movementIds.Select((id, index) => new InventoryMovement
            {
                Id = id, CompanyId = index == 3 ? otherCompanyId : companyId,
                InventoryItemId = index == 3 ? otherItemId : itemId,
                WarehouseId = index == 3 ? null : warehouseId,
                MovementDate = today.AddDays(-30), MovementType = MovementType.GRN,
                Quantity = 1m, UnitCost = 4m, Reference = "EXPIRY-ALERT-SEED-" + index
            }));
            seed.InventoryLotBalances.AddRange(
                new InventoryLotBalance { Id = expiredLotBalanceId, CompanyId = companyId, InventoryItemId = itemId, WarehouseId = warehouseId, LotNumber = "LOT-EXPIRED", ExpiryDate = today.AddDays(-1), QuantityOnHand = 1m, UnitCost = 4m, SourceMovementId = movementIds[0], IsQuarantined = true, QuarantineReason = "Expired batch held for controlled disposal", QuarantinedAt = today.AddDays(-1), QuarantinedBy = initialQuarantineActorId },
                new InventoryLotBalance { CompanyId = companyId, InventoryItemId = itemId, WarehouseId = warehouseId, LotNumber = "LOT-DUE", ExpiryDate = today.AddDays(10), QuantityOnHand = 1m, UnitCost = 4m, SourceMovementId = movementIds[1] },
                new InventoryLotBalance { CompanyId = companyId, InventoryItemId = itemId, WarehouseId = warehouseId, LotNumber = "LOT-NO-DATE", ExpiryDate = null, QuantityOnHand = 1m, UnitCost = 4m, SourceMovementId = movementIds[2] },
                new InventoryLotBalance { Id = otherLotBalanceId, CompanyId = otherCompanyId, InventoryItemId = otherItemId, LotNumber = "OTHER-LOT", ExpiryDate = today.AddDays(-2), QuantityOnHand = 1m, UnitCost = 8m, SourceMovementId = movementIds[3] });
            seed.InventoryLotQuarantineEvents.Add(new InventoryLotQuarantineEvent
            {
                CompanyId = companyId, InventoryLotBalanceId = expiredLotBalanceId,
                Action = "Quarantined", Reason = "Expired batch held for controlled disposal",
                ActorId = initialQuarantineActorId, OccurredAt = today.AddDays(-1)
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, tenantId: tenantId);
        var service = new InventoryService(ctx,
            new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions()));
        var alerts = await service.GetExpiryAlertsAsync(companyId, today, 90);

        Assert.Equal(3, alerts.Count);
        Assert.Contains(alerts, x => x.LotNumber == "LOT-EXPIRED" && x.Status == "Expired" &&
            x.DaysToExpiry == -1 && x.IsQuarantined &&
            x.QuarantineReason == "Expired batch held for controlled disposal");
        Assert.Contains(alerts, x => x.LotNumber == "LOT-DUE" && x.Status == "DueSoon" && x.DaysToExpiry == 10);
        Assert.Contains(alerts, x => x.LotNumber == "LOT-NO-DATE" && x.Status == "MissingExpiry" && x.DaysToExpiry == null);
        Assert.DoesNotContain(alerts, x => x.LotNumber == "OTHER-LOT");

        var dueLot = alerts.Single(x => x.LotNumber == "LOT-DUE");
        var quarantined = await service.SetLotQuarantineAsync(companyId, dueLot.LotBalanceId,
            true, "Packaging integrity inspection hold", Guid.NewGuid());
        Assert.True(quarantined.IsQuarantined);
        Assert.Equal("Packaging integrity inspection hold", quarantined.QuarantineReason);
        var blockedIssue = await Assert.ThrowsAsync<InvalidOperationException>(() => service.IssueAsync(
            companyId, itemId, warehouseId, 1m, today.AddDays(1), MovementType.Adjustment,
            "QUARANTINE-ISSUE-BLOCK", lotNumber: "LOT-DUE"));
        Assert.Contains("quarantined", blockedIssue.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SetLotQuarantineAsync(
            companyId, dueLot.LotBalanceId, false, "Release after inspection", quarantined.QuarantinedBy!.Value,
            "Inspection certificate QI-001 passed."));
        var released = await service.SetLotQuarantineAsync(companyId, dueLot.LotBalanceId,
            false, "Release after inspection", Guid.NewGuid(), "Inspection certificate QI-001 passed.");
        Assert.False(released.IsQuarantined);
        Assert.Null(released.QuarantineReason);
        var history = await service.GetLotQuarantineHistoryAsync(companyId, dueLot.LotBalanceId);
        Assert.Equal(new[] { "Quarantined", "Released" }, history.Select(x => x.Action).ToArray());
        Assert.All(history, x => Assert.Equal(companyId, x.CompanyId));

        async Task<bool> TryConcurrentQuarantineAsync(Guid actorId)
        {
            await using var independent = db.NewContext(companyId, tenantId: tenantId);
            var independentService = new InventoryService(independent,
                new GlPostingService(independent, new AuditService(independent), new JournalControlOptions()));
            try
            {
                await independentService.SetLotQuarantineAsync(companyId, dueLot.LotBalanceId,
                    true, "Concurrent quality hold confirmation", actorId);
                return true;
            }
            catch (InvalidOperationException) { return false; }
        }
        var quarantineOutcomes = await Task.WhenAll(
            TryConcurrentQuarantineAsync(Guid.NewGuid()),
            TryConcurrentQuarantineAsync(Guid.NewGuid()));
        Assert.Single(quarantineOutcomes.Where(x => x));
        Assert.Single(quarantineOutcomes.Where(x => !x));
        await using var quarantineVerify = db.NewContext(companyId, tenantId: tenantId);
        Assert.True((await quarantineVerify.InventoryLotBalances.SingleAsync(x =>
            x.Id == dueLot.LotBalanceId)).IsQuarantined);
        var quarantineVerifyService = new InventoryService(quarantineVerify,
            new GlPostingService(quarantineVerify, new AuditService(quarantineVerify), new JournalControlOptions()));
        var concurrentHistory = await quarantineVerifyService.GetLotQuarantineHistoryAsync(companyId, dueLot.LotBalanceId);
        Assert.Equal(new[] { "Quarantined", "Released", "Quarantined" },
            concurrentHistory.Select(x => x.Action).ToArray());

        await using (var bypass = db.NewContext(companyId, tenantId: tenantId))
        {
            var bypassBalance = await bypass.InventoryLotBalances.SingleAsync(x =>
                x.Id == dueLot.LotBalanceId);
            bypassBalance.IsQuarantined = false;
            bypassBalance.QuarantineReason = null;
            bypassBalance.QuarantinedAt = null;
            bypassBalance.QuarantinedBy = null;
            await Assert.ThrowsAsync<DbUpdateException>(() => bypass.SaveChangesAsync());
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SetLotQuarantineAsync(
            companyId, otherLotBalanceId,
            true, "Cross-company quarantine attempt", Guid.NewGuid()));
        var expiredLot = alerts.Single(x => x.LotNumber == "LOT-EXPIRED");
        var expiredRelease = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SetLotQuarantineAsync(companyId, expiredLot.LotBalanceId, false,
                "Independent expiry disposition review", Guid.NewGuid(),
                "Expired batch reviewed; write-off evidence EXP-2026-001."));
        Assert.Contains("Expired stock cannot be released", expiredRelease.Message);
        Assert.True((await ctx.InventoryLotBalances.SingleAsync(x =>
            x.Id == expiredLot.LotBalanceId)).IsQuarantined);
        var expiredIssue = await Assert.ThrowsAsync<InvalidOperationException>(() => service.IssueAsync(
            companyId, itemId, warehouseId, 1m, today.AddDays(1), MovementType.Adjustment,
            "NORMAL-EXPIRED-ISSUE-BLOCK", lotNumber: "LOT-EXPIRED"));
        Assert.Contains("quarantined", expiredIssue.Message);
        var missingExpiry = alerts.Single(x => x.LotNumber == "LOT-NO-DATE");
        await service.SetLotQuarantineAsync(companyId, missingExpiry.LotBalanceId, true,
            "Missing expiry documentation", Guid.NewGuid());
        var missingExpiryRelease = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.SetLotQuarantineAsync(companyId, missingExpiry.LotBalanceId, false,
                "Documentation supplied", Guid.NewGuid(), "No valid expiry certificate was found."));
        Assert.Contains("no recorded expiry date", missingExpiryRelease.Message);
        history[0].Notes = "Tampered historical evidence";
        await Assert.ThrowsAsync<DbUpdateException>(() => ctx.SaveChangesAsync());
        ctx.Entry(history[0]).State = EntityState.Unchanged;
        var referencedBalance = await ctx.InventoryLotBalances.SingleAsync(x => x.Id == dueLot.LotBalanceId);
        Assert.Throws<InvalidOperationException>(() => ctx.InventoryLotBalances.Remove(referencedBalance));

        await using (var crossCompanyEvidence = db.NewContext(null))
        {
            crossCompanyEvidence.InventoryLotQuarantineEvents.Add(new InventoryLotQuarantineEvent
            {
                CompanyId = otherCompanyId, InventoryLotBalanceId = dueLot.LotBalanceId,
                Action = "Quarantined", Reason = "Attempted cross-company evidence",
                ActorId = Guid.NewGuid(), OccurredAt = DateTime.UtcNow
            });
            await Assert.ThrowsAsync<DbUpdateException>(() => crossCompanyEvidence.SaveChangesAsync());
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetExpiryAlertsAsync(companyId, today, 366));
    }

    [PostgresFact]
    public async Task Physical_count_can_write_off_an_expired_quarantined_lot_with_exact_source_provenance()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid();
        var lossAccountId = Guid.NewGuid();
        var sourceMovementId = Guid.NewGuid();
        var lotBalanceId = Guid.NewGuid();
        var initialQuarantineActorId = Guid.NewGuid();
        var preparerId = Guid.NewGuid();
        var counterId = Guid.NewGuid();
        var posterId = Guid.NewGuid();
        var countDate = new DateTime(2026, 12, 23);

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Expired quarantine count write-off",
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
                new GlAccount { Id = lossAccountId, CompanyId = companyId, Code = "5100", Name = "Inventory adjustment loss", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true });
            seed.CompanySettings.Add(new CompanySetting
            {
                CompanyId = companyId, Key = "inventory.accounting.adjustmentLossAccountId",
                Value = lossAccountId.ToString()
            });
            seed.Warehouses.Add(new Warehouse
            {
                Id = warehouseId, CompanyId = companyId, Code = "EXP-WRITEOFF",
                Name = "Expiry write-off warehouse", IsActive = true
            });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = itemId, CompanyId = companyId, Sku = "EXP-WRITEOFF",
                Name = "Expired quarantined stock", AssetAccountId = assetAccountId,
                CogsAccountId = lossAccountId, QuantityOnHand = 1m, AverageCost = 5m,
                ValuationMethod = ValuationMethod.AVCO, IsActive = true,
                RequiresLotTracking = true, RequiresExpiryTracking = true
            });
            seed.InventoryMovements.Add(new InventoryMovement
            {
                Id = sourceMovementId, CompanyId = companyId, InventoryItemId = itemId,
                WarehouseId = warehouseId, MovementDate = new DateTime(2026, 12, 1),
                MovementType = MovementType.GRN, Quantity = 1m, UnitCost = 5m,
                Reference = "EXPIRED-QUARANTINE-GRN"
            });
            seed.InventoryLotBalances.Add(new InventoryLotBalance
            {
                Id = lotBalanceId, CompanyId = companyId, InventoryItemId = itemId, WarehouseId = warehouseId,
                LotNumber = "EXPIRED-LOT", ExpiryDate = new DateTime(2026, 12, 22),
                QuantityOnHand = 1m, UnitCost = 5m, SourceMovementId = sourceMovementId,
                IsQuarantined = true, QuarantineReason = "Expired stock held for disposal",
                QuarantinedAt = DateTime.SpecifyKind(countDate.AddDays(-1), DateTimeKind.Utc), QuarantinedBy = initialQuarantineActorId
            });
            seed.InventoryLotQuarantineEvents.Add(new InventoryLotQuarantineEvent
            {
                CompanyId = companyId, InventoryLotBalanceId = lotBalanceId,
                Action = "Quarantined", Reason = "Expired stock held for disposal",
                ActorId = initialQuarantineActorId, OccurredAt = DateTime.SpecifyKind(countDate.AddDays(-1), DateTimeKind.Utc)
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
            var line = await ctx.InventoryCountLines.SingleAsync(x =>
                x.InventoryCountId == countId && x.InventoryItemId == itemId);
            await service.RecordCountAsync(companyId, countId, line.Id, 0m, counterId);
            var posted = await service.PostCountAsync(companyId, countId, posterId);
            Assert.Equal("Posted", posted.Status);
        }

        await using var verify = db.NewContext(companyId);
        var item = await verify.InventoryItems.SingleAsync(x => x.Id == itemId);
        var lot = await verify.InventoryLotBalances.SingleAsync(x =>
            x.CompanyId == companyId && x.InventoryItemId == itemId && x.LotNumber == "EXPIRED-LOT");
        var writeOff = await verify.InventoryMovements.SingleAsync(x =>
            x.CompanyId == companyId && x.Reference != null && x.Reference.StartsWith("EXPIRY-WRITEOFF:COUNT:"));
        Assert.Equal(0m, item.QuantityOnHand);
        Assert.Equal(0m, lot.QuantityOnHand);
        Assert.True(lot.IsQuarantined);
        Assert.Equal(MovementType.Adjustment, writeOff.MovementType);
        Assert.Equal(-1m, writeOff.Quantity);
        Assert.NotNull(writeOff.JournalEntryId);
        Assert.Equal(1, await verify.JournalEntries.CountAsync(x => x.CompanyId == companyId));
    }

    [PostgresFact]
    public async Task Caller_cannot_force_an_unexpired_quarantined_lot_through_expiry_writeoff_reference()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var warehouseId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid();
        var cogsAccountId = Guid.NewGuid();
        var sourceMovementId = Guid.NewGuid();
        var lotBalanceId = Guid.NewGuid();
        var writeOffDate = new DateTime(2026, 12, 28);

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Expiry write-off boundary company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Warehouses.Add(new Warehouse
            {
                Id = warehouseId, CompanyId = companyId, Code = "EXP-BOUNDARY",
                Name = "Expiry boundary warehouse", IsActive = true
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = assetAccountId, CompanyId = companyId, Code = "1300", Name = "Inventory", Type = GlAccountType.Asset, IsActive = true, IsPostable = true },
                new GlAccount { Id = cogsAccountId, CompanyId = companyId, Code = "5100", Name = "Inventory loss", Type = GlAccountType.Expense, IsActive = true, IsPostable = true });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = itemId, CompanyId = companyId, Sku = "EXP-BOUNDARY",
                Name = "Unexpired quarantined stock", AssetAccountId = assetAccountId,
                CogsAccountId = cogsAccountId, QuantityOnHand = 1m,
                AverageCost = 5m, ValuationMethod = ValuationMethod.AVCO,
                IsActive = true, RequiresLotTracking = true, RequiresExpiryTracking = true
            });
            seed.InventoryMovements.Add(new InventoryMovement
            {
                Id = sourceMovementId, CompanyId = companyId, InventoryItemId = itemId,
                WarehouseId = warehouseId, MovementDate = new DateTime(2026, 12, 1),
                MovementType = MovementType.GRN, Quantity = 1m, UnitCost = 5m,
                Reference = "UNEXPIRED-QUARANTINE-GRN"
            });
            seed.InventoryLotBalances.Add(new InventoryLotBalance
            {
                Id = lotBalanceId, CompanyId = companyId, InventoryItemId = itemId,
                WarehouseId = warehouseId, LotNumber = "UNEXPIRED-LOT",
                ExpiryDate = new DateTime(2026, 12, 31), QuantityOnHand = 1m,
                UnitCost = 5m, SourceMovementId = sourceMovementId,
                IsQuarantined = true, QuarantineReason = "Quality review pending",
                QuarantinedAt = DateTime.SpecifyKind(new DateTime(2026, 12, 27), DateTimeKind.Utc),
                QuarantinedBy = Guid.NewGuid()
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId);
        var service = new InventoryService(context,
            new GlPostingService(context, new AuditService(context), new JournalControlOptions()));
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.IssueAsync(companyId, itemId, warehouseId, 1m, writeOffDate,
                MovementType.Adjustment, "EXPIRY-WRITEOFF:FORGED",
                traceBalanceId: lotBalanceId, sourceMovementId: sourceMovementId));
        Assert.Contains("expired on or before the write-off date", exception.Message);
        Assert.Single(await context.InventoryMovements.Where(x =>
            x.CompanyId == companyId && x.Id == sourceMovementId).ToListAsync());
        Assert.Equal(1m, (await context.InventoryItems.SingleAsync(x => x.Id == itemId)).QuantityOnHand);
        Assert.Equal(1m, (await context.InventoryLotBalances.SingleAsync(x => x.Id == lotBalanceId)).QuantityOnHand);
    }
}
