using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class InventoryReconciliationIntegrationTests
{
    [PostgresFact]
    public async Task Inventory_reconciliation_uses_fifo_layers_and_stays_unreconciled_when_layer_quantity_does_not_reconcile()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid();
        var offsetAccountId = Guid.NewGuid();
        var fifoItemId = Guid.NewGuid();
        var avcoItemId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId,
                Name = "Inventory Reconciliation Test Tenant"
            });
            seed.Companies.Add(new Company
            {
                Id = companyId,
                TenantId = tenantId,
                Name = "Inventory Reconciliation Test Entity",
                BaseCurrency = "USD",
                FunctionalCurrency = "USD"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId,
                CompanyId = companyId,
                Year = 2026,
                PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1),
                EndDate = new DateTime(2026, 12, 31)
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = assetAccountId, CompanyId = companyId, Code = "1300", Name = "Inventory", Type = GlAccountType.Asset },
                new GlAccount { Id = offsetAccountId, CompanyId = companyId, Code = "3000", Name = "Opening Equity", Type = GlAccountType.Equity });
            seed.InventoryItems.AddRange(
                new InventoryItem
                {
                    Id = fifoItemId, CompanyId = companyId, Sku = "FIFO-001", Name = "FIFO stock",
                    AssetAccountId = assetAccountId, CogsAccountId = offsetAccountId,
                    ValuationMethod = ValuationMethod.FIFO, QuantityOnHand = 10m, AverageCost = 2m, IsActive = true
                },
                new InventoryItem
                {
                    Id = avcoItemId, CompanyId = companyId, Sku = "AVCO-001", Name = "AVCO stock",
                    AssetAccountId = assetAccountId, CogsAccountId = offsetAccountId,
                    ValuationMethod = ValuationMethod.AVCO, QuantityOnHand = 4m, AverageCost = 3m, IsActive = true
                });
            seed.InventoryCostLayers.Add(new InventoryCostLayer
            {
                CompanyId = companyId,
                InventoryItemId = fifoItemId,
                ReceiptDate = new DateTime(2026, 12, 1),
                OriginalQuantity = 10m,
                RemainingQuantity = 8m,
                UnitCost = 5m,
                SourceMovementId = Guid.NewGuid()
            });
            var journal = new JournalEntry
            {
                CompanyId = companyId,
                PeriodId = periodId,
                EntryNo = "INV-RECON-001",
                EntryDate = new DateTime(2026, 12, 15),
                Source = JournalSource.Manual,
                Status = JournalStatus.Posted
            };
            seed.JournalEntries.Add(journal);
            seed.JournalLines.AddRange(
                new JournalLine
                {
                    JournalEntryId = journal.Id, GlAccountId = assetAccountId,
                    Debit = 52m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 52m
                },
                new JournalLine
                {
                    JournalEntryId = journal.Id, GlAccountId = offsetAccountId,
                    Credit = 52m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 52m
                });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, tenantId: tenantId);
        var audit = new AuditService(ctx);
        var settings = new SettingsService(ctx);
        var governance = new GovernanceService(ctx, audit, settings);
        var gl = new GlPostingService(ctx, audit, new JournalControlOptions());
        var service = new ReconciliationService(ctx, gl, governance, settings, audit);

        var result = await service.RunAsync(companyId, "Inventory", new DateTime(2026, 12, 15), Guid.NewGuid());

        // FIFO is valued at 8 x 5 = 40; AVCO is 4 x 3 = 12. The old all-AVCO
        // calculation returned 32 and incorrectly ignored FIFO cost layers.
        Assert.Equal(52m, result.SubledgerTotal);
        Assert.Equal(52m, result.GlTotal);
        Assert.Equal(0m, result.Difference);
        Assert.Equal("Unreconciled", result.Status);
        Assert.Contains("valuation exceptions", result.Explanation, StringComparison.OrdinalIgnoreCase);
    }
    [PostgresFact]
    public async Task Warehouse_fifo_issue_cannot_consume_another_warehouses_stock_and_uses_local_cost_layers()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var avcoItemId = Guid.NewGuid();
        var warehouseA = Guid.NewGuid();
        var warehouseB = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid();
        var cogsAccountId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Warehouse FIFO test tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Warehouse FIFO test company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31)
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = assetAccountId, CompanyId = companyId, Code = "1300", Name = "Inventory", Type = GlAccountType.Asset, Currency = "USD" },
                new GlAccount { Id = cogsAccountId, CompanyId = companyId, Code = "5100", Name = "Cost of sales", Type = GlAccountType.Expense, Currency = "USD" });
            seed.Warehouses.AddRange(
                new Warehouse { Id = warehouseA, CompanyId = companyId, Code = "A", Name = "Warehouse A", IsActive = true },
                new Warehouse { Id = warehouseB, CompanyId = companyId, Code = "B", Name = "Warehouse B", IsActive = true });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = itemId, CompanyId = companyId, Sku = "WH-FIFO-001", Name = "Warehouse FIFO item",
                AssetAccountId = assetAccountId, CogsAccountId = cogsAccountId,
                ValuationMethod = ValuationMethod.FIFO, QuantityOnHand = 5m, AverageCost = 10m, IsActive = true
            });
            seed.InventoryMovements.Add(new InventoryMovement
            {
                CompanyId = companyId, InventoryItemId = itemId, WarehouseId = warehouseB,
                MovementDate = new DateTime(2026, 12, 1), MovementType = MovementType.GRN,
                Quantity = 5m, UnitCost = 10m, Reference = "OPENING-B"
            });
            seed.InventoryCostLayers.Add(new InventoryCostLayer
            {
                CompanyId = companyId, InventoryItemId = itemId, WarehouseId = warehouseB,
                ReceiptDate = new DateTime(2026, 12, 1), OriginalQuantity = 5m,
                RemainingQuantity = 5m, UnitCost = 10m, SourceMovementId = Guid.NewGuid()
            });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = avcoItemId, CompanyId = companyId, Sku = "WH-AVCO-001", Name = "Warehouse AVCO item",
                AssetAccountId = assetAccountId, CogsAccountId = cogsAccountId,
                ValuationMethod = ValuationMethod.AVCO, QuantityOnHand = 10m, AverageCost = 6.2m, IsActive = true
            });
            seed.InventoryMovements.AddRange(
                new InventoryMovement
                {
                    CompanyId = companyId, InventoryItemId = avcoItemId, WarehouseId = warehouseA,
                    MovementDate = new DateTime(2026, 12, 1), MovementType = MovementType.GRN,
                    Quantity = 3m, UnitCost = 2m, Reference = "AVCO-A"
                },
                new InventoryMovement
                {
                    CompanyId = companyId, InventoryItemId = avcoItemId, WarehouseId = warehouseB,
                    MovementDate = new DateTime(2026, 12, 1), MovementType = MovementType.GRN,
                    Quantity = 7m, UnitCost = 8m, Reference = "AVCO-B"
                });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, tenantId: tenantId);
        var audit = new AuditService(ctx);
        var service = new InventoryService(ctx, new GlPostingService(ctx, audit, new JournalControlOptions()));

        var missingWarehouseStock = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.IssueAsync(companyId, itemId, warehouseA, 1m, new DateTime(2026, 12, 16),
                MovementType.Sale, "ISSUE-A"));
        Assert.Contains("warehouse on hand 0", missingWarehouseStock.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(5m, (await ctx.InventoryItems.SingleAsync(x => x.Id == itemId)).QuantityOnHand);
        Assert.Empty(await ctx.JournalEntries.ToListAsync());

        var issue = await service.IssueAsync(companyId, itemId, warehouseB, 2m,
            new DateTime(2026, 12, 16), MovementType.Sale, "ISSUE-B");
        Assert.Equal(-2m, issue.Quantity);
        Assert.Equal(10m, issue.UnitCost);
        Assert.Equal(3m, (await ctx.InventoryItems.SingleAsync(x => x.Id == itemId)).QuantityOnHand);
        Assert.Equal(3m, (await ctx.InventoryCostLayers.SingleAsync(x => x.InventoryItemId == itemId)).RemainingQuantity);
        var posted = await ctx.JournalEntries.Include(x => x.Lines).SingleAsync();
        Assert.Equal(20m, posted.Lines.Sum(x => x.BaseDebit));
        Assert.Equal(20m, posted.Lines.Sum(x => x.BaseCredit));

        var avcoIssue = await service.IssueAsync(companyId, avcoItemId, warehouseA, 1m,
            new DateTime(2026, 12, 16), MovementType.Sale, "AVCO-ISSUE-A");
        Assert.Equal(2m, avcoIssue.UnitCost);
        Assert.Equal(9m, (await ctx.InventoryItems.SingleAsync(x => x.Id == avcoItemId)).QuantityOnHand);

        var transfer = await service.TransferAsync(companyId, itemId, warehouseB, warehouseA, 2m,
            new DateTime(2026, 12, 17), "TRANSFER-B-A");
        Assert.Equal(-2m, transfer.Outbound.Quantity);
        Assert.Equal(2m, transfer.Inbound.Quantity);
        Assert.Equal(3m, (await ctx.InventoryItems.SingleAsync(x => x.Id == itemId)).QuantityOnHand);
        var layers = await ctx.InventoryCostLayers.Where(x => x.InventoryItemId == itemId).ToListAsync();
        Assert.Equal(1m, layers.Where(x => x.WarehouseId == warehouseB).Sum(x => x.RemainingQuantity));
        Assert.Equal(2m, layers.Where(x => x.WarehouseId == warehouseA).Sum(x => x.RemainingQuantity));
        Assert.Equal(2, await ctx.InventoryMovements.CountAsync(x =>
            x.InventoryItemId == itemId && x.MovementType == MovementType.Transfer));
    }

}
