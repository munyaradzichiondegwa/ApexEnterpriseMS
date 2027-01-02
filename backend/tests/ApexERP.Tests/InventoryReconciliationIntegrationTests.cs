using System.Text.Json;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Http;
using ApexERP.API.Controllers;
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

        var result = await service.RunAsync(companyId, "Inventory", DateTime.UtcNow.Date, Guid.NewGuid());

        // FIFO is valued at 8 x 5 = 40; AVCO is 4 x 3 = 12. The old all-AVCO
        // calculation returned 32 and incorrectly ignored FIFO cost layers.
        Assert.Equal(52m, result.SubledgerTotal);
        Assert.Equal(52m, result.GlTotal);
        Assert.Equal(0m, result.Difference);
        Assert.Equal("Unreconciled", result.Status);
        Assert.Contains("valuation exceptions", result.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [PostgresFact]
    public async Task Inventory_reconciliation_detects_warehouse_lot_balance_divergence_even_when_total_value_matches_GL()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid();
        var offsetAccountId = Guid.NewGuid();
        var expenseAccountId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var warehouseOneId = Guid.NewGuid();
        var warehouseTwoId = Guid.NewGuid();
        var movementOneId = Guid.NewGuid();
        var movementTwoId = Guid.NewGuid();
        var today = DateTime.UtcNow.Date;

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Inventory location reconciliation tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Inventory location reconciliation company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId,
                Year = today.Year, PeriodNo = today.Month,
                StartDate = new DateTime(today.Year, today.Month, 1),
                EndDate = new DateTime(today.Year, today.Month, DateTime.DaysInMonth(today.Year, today.Month))
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = assetAccountId, CompanyId = companyId, Code = "1300", Name = "Inventory", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = offsetAccountId, CompanyId = companyId, Code = "3000", Name = "Opening equity", Type = GlAccountType.Equity, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = expenseAccountId, CompanyId = companyId, Code = "5100", Name = "COGS", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true });
            seed.Warehouses.AddRange(
                new Warehouse { Id = warehouseOneId, CompanyId = companyId, Code = "LOC-A", Name = "Location A", IsActive = true },
                new Warehouse { Id = warehouseTwoId, CompanyId = companyId, Code = "LOC-B", Name = "Location B", IsActive = true });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = itemId, CompanyId = companyId, Sku = "LOT-RECON-01",
                Name = "Lot-controlled inventory", AssetAccountId = assetAccountId, CogsAccountId = expenseAccountId,
                ValuationMethod = ValuationMethod.AVCO, QuantityOnHand = 5m, AverageCost = 2m,
                RequiresLotTracking = true, RequiresExpiryTracking = true, IsActive = true
            });
            seed.InventoryMovements.AddRange(
                new InventoryMovement { Id = movementOneId, CompanyId = companyId, InventoryItemId = itemId, WarehouseId = warehouseOneId, MovementDate = today, MovementType = MovementType.GRN, Quantity = 3m, UnitCost = 2m, Reference = "LOC-A-RECEIPT" },
                new InventoryMovement { Id = movementTwoId, CompanyId = companyId, InventoryItemId = itemId, WarehouseId = warehouseTwoId, MovementDate = today, MovementType = MovementType.GRN, Quantity = 2m, UnitCost = 2m, Reference = "LOC-B-RECEIPT" });
            seed.InventoryLotBalances.AddRange(
                new InventoryLotBalance { CompanyId = companyId, InventoryItemId = itemId, WarehouseId = warehouseOneId, LotNumber = "LOT-A", ExpiryDate = today.AddDays(30), QuantityOnHand = 3m, UnitCost = 2m, SourceMovementId = movementOneId },
                new InventoryLotBalance { CompanyId = companyId, InventoryItemId = itemId, WarehouseId = warehouseTwoId, LotNumber = "LOT-B", ExpiryDate = today.AddDays(30), QuantityOnHand = 1m, UnitCost = 2m, SourceMovementId = movementTwoId });
            seed.JournalEntries.Add(new JournalEntry
            {
                Id = Guid.NewGuid(), CompanyId = companyId, EntryNo = "INV-LOC-RECON",
                EntryDate = today, PeriodId = periodId, Source = JournalSource.Manual,
                Reference = "LOT-RECON-01", Status = JournalStatus.Posted,
                Lines = new List<JournalLine>
                {
                    new() { Id = Guid.NewGuid(), GlAccountId = assetAccountId, Debit = 10m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 10m },
                    new() { Id = Guid.NewGuid(), GlAccountId = offsetAccountId, Credit = 10m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 10m }
                }
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, tenantId: tenantId);
        var audit = new AuditService(ctx);
        var settings = new SettingsService(ctx);
        var governance = new GovernanceService(ctx, audit, settings);
        var gl = new GlPostingService(ctx, audit, new JournalControlOptions());
        var service = new ReconciliationService(ctx, gl, governance, settings, audit);

        var result = await service.RunAsync(companyId, "Inventory", today, Guid.NewGuid());
        Assert.Equal(10m, result.SubledgerTotal);
        Assert.Equal(10m, result.GlTotal);
        Assert.Equal(0m, result.Difference);
        Assert.Equal("Unreconciled", result.Status);
        Assert.Contains("warehouse/lot balance exceptions: 1", result.Explanation, StringComparison.OrdinalIgnoreCase);
    }
    [PostgresFact]
    public async Task AVCO_issue_uses_the_selected_warehouses_moving_average_not_the_company_average()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var warehouseAId = Guid.NewGuid();
        var warehouseBId = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid();
        var adjustmentLossAccountId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId, Name = "Warehouse AVCO test tenant"
            });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Warehouse AVCO test company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31)
            });
            seed.GlAccounts.AddRange(
                new GlAccount
                {
                    Id = assetAccountId, CompanyId = companyId, Code = "1300",
                    Name = "Inventory", Type = GlAccountType.Asset, Currency = "USD",
                    IsActive = true, IsPostable = true
                },
                new GlAccount
                {
                    Id = adjustmentLossAccountId, CompanyId = companyId, Code = "5190",
                    Name = "Inventory adjustment loss", Type = GlAccountType.Expense, Currency = "USD",
                    IsActive = true, IsPostable = true
                });
            seed.Warehouses.AddRange(
                new Warehouse { Id = warehouseAId, CompanyId = companyId, Code = "WH-A", Name = "Warehouse A", IsActive = true },
                new Warehouse { Id = warehouseBId, CompanyId = companyId, Code = "WH-B", Name = "Warehouse B", IsActive = true });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = itemId, CompanyId = companyId, Sku = "AVCO-WH-001", Name = "Warehouse AVCO stock",
                AssetAccountId = assetAccountId, CogsAccountId = adjustmentLossAccountId,
                ValuationMethod = ValuationMethod.AVCO, QuantityOnHand = 10m, AverageCost = 6.2m, IsActive = true
            });
            seed.InventoryMovements.AddRange(
                new InventoryMovement
                {
                    CompanyId = companyId, InventoryItemId = itemId, WarehouseId = warehouseAId,
                    MovementDate = new DateTime(2026, 12, 1), MovementType = MovementType.GRN,
                    Quantity = 3m, UnitCost = 2m, Reference = "AVCO-WH-A-RECEIPT"
                },
                new InventoryMovement
                {
                    CompanyId = companyId, InventoryItemId = itemId, WarehouseId = warehouseBId,
                    MovementDate = new DateTime(2026, 12, 1), MovementType = MovementType.GRN,
                    Quantity = 7m, UnitCost = 8m, Reference = "AVCO-WH-B-RECEIPT"
                });
            seed.CompanySettings.Add(new CompanySetting
            {
                CompanyId = companyId, Key = "inventory.accounting.adjustmentLossAccountId",
                Value = adjustmentLossAccountId.ToString()
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, tenantId: tenantId);
        var gl = new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions());
        var inventory = new InventoryService(ctx, gl);
        var issue = await inventory.IssueAsync(companyId, itemId, warehouseAId, 1m,
            new DateTime(2026, 12, 16), MovementType.Adjustment, "AVCO-WH-A-ISSUE");

        Assert.Equal(2m, issue.UnitCost);
        Assert.Equal(9m, (await ctx.InventoryItems.SingleAsync(x => x.Id == itemId)).QuantityOnHand);

        var controller = new InventoryController(ctx, inventory)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        new[] { new Claim("company_id", companyId.ToString()) }, "acceptance"))
                }
            }
        };
        var balancesResult = Assert.IsType<OkObjectResult>(
            await controller.GetWarehouseBalances(itemId, CancellationToken.None));
        using var balancesJson = JsonDocument.Parse(JsonSerializer.Serialize(
            balancesResult.Value, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var warehouseValues = balancesJson.RootElement.GetProperty("warehouseBalances")
            .EnumerateArray().ToDictionary(
                row => row.GetProperty("id").GetGuid(),
                row => row.GetProperty("inventoryValue").GetDecimal());
        Assert.Equal(4m, warehouseValues[warehouseAId]);
        Assert.Equal(56m, warehouseValues[warehouseBId]);

        var journal = await ctx.JournalEntries.Include(x => x.Lines).SingleAsync();
        Assert.Equal(2m, journal.Lines.Sum(x => x.Debit));
        Assert.Equal(2m, journal.Lines.Sum(x => x.Credit));
    }


    [PostgresFact]
    public async Task Historical_inventory_reconciliation_requires_exact_nrv_reversal_and_nets_it_by_reversal_date()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var inventoryAccountId = Guid.NewGuid();
        var expenseAccountId = Guid.NewGuid();
        var equityAccountId = Guid.NewGuid();
        var assessmentId = Guid.NewGuid();
        var originalJournalId = Guid.NewGuid();
        var reversalJournalId = Guid.NewGuid();
        var asOf = new DateTime(2026, 12, 29);
        var assessmentDate = new DateTime(2026, 12, 15);
        var reversalDate = new DateTime(2026, 12, 28);
        var reference = $"INV-NrvWriteDown-{assessmentId.ToString("N")[..8]}";

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId, Name = "Historical NRV reversal tenant"
            });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Historical NRV reversal company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31)
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = inventoryAccountId, CompanyId = companyId, Code = "1300", Name = "Inventory", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = expenseAccountId, CompanyId = companyId, Code = "5100", Name = "Inventory write-down expense", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = equityAccountId, CompanyId = companyId, Code = "3000", Name = "Opening equity", Type = GlAccountType.Equity, Currency = "USD", IsActive = true, IsPostable = true });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = itemId, CompanyId = companyId, Sku = "NRV-REV-001", Name = "NRV reversal stock",
                AssetAccountId = inventoryAccountId, CogsAccountId = expenseAccountId,
                ValuationMethod = ValuationMethod.AVCO, QuantityOnHand = 10m, AverageCost = 5m, IsActive = true
            });
            seed.InventoryMovements.Add(new InventoryMovement
            {
                CompanyId = companyId, InventoryItemId = itemId, MovementDate = new DateTime(2026, 12, 1),
                MovementType = MovementType.GRN, Quantity = 10m, UnitCost = 5m, Reference = "NRV-REV-RECEIPT"
            });
            seed.InventoryMovements.Add(new InventoryMovement
            {
                CompanyId = companyId, InventoryItemId = itemId, MovementDate = assessmentDate,
                MovementType = MovementType.Adjustment, Quantity = 0m, UnitCost = 5m,
                Reference = "NrvWriteDown", JournalEntryId = originalJournalId
            });
            seed.InventoryNrvAssessments.Add(new InventoryNrvAssessment
            {
                Id = assessmentId, CompanyId = companyId, InventoryItemId = itemId,
                AssessmentDate = assessmentDate, Quantity = 10m, UnitCost = 5m,
                EstimatedSellingPrice = 4.5m, CostsToSell = 0m, NetRealisableValue = 4.5m,
                WriteDownAmount = 5m, Kind = "NrvWriteDown", Reason = "Subsequent reversal control",
                Status = "Posted", JournalEntryId = originalJournalId,
                WriteDownExpenseAccountId = expenseAccountId
            });
            seed.JournalEntries.AddRange(
                new JournalEntry
                {
                    Id = Guid.NewGuid(), CompanyId = companyId, PeriodId = periodId,
                    EntryNo = "NRV-OPENING", Reference = "NRV-OPENING",
                    EntryDate = new DateTime(2026, 12, 1), Source = JournalSource.Manual,
                    Status = JournalStatus.Posted,
                    Lines = new List<JournalLine>
                    {
                        new() { Id = Guid.NewGuid(), GlAccountId = inventoryAccountId, Debit = 50m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 50m },
                        new() { Id = Guid.NewGuid(), GlAccountId = equityAccountId, Credit = 50m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 50m }
                    }
                },
                new JournalEntry
                {
                    Id = originalJournalId, CompanyId = companyId, PeriodId = periodId,
                    EntryNo = "NRV-WRITEDOWN", Reference = reference,
                    EntryDate = assessmentDate, Source = JournalSource.Inventory,
                    Status = JournalStatus.Reversed,
                    Lines = new List<JournalLine>
                    {
                        new() { Id = Guid.NewGuid(), GlAccountId = expenseAccountId, Debit = 5m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 5m },
                        new() { Id = Guid.NewGuid(), GlAccountId = inventoryAccountId, Credit = 5m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 5m }
                    }
                },
                new JournalEntry
                {
                    Id = reversalJournalId, CompanyId = companyId, PeriodId = periodId,
                    EntryNo = "NRV-WRITEDOWN-REV", Reference = reference,
                    EntryDate = reversalDate, Source = JournalSource.Inventory,
                    Status = JournalStatus.Posted, ReversalOfId = originalJournalId,
                    Lines = new List<JournalLine>
                    {
                        new() { Id = Guid.NewGuid(), GlAccountId = inventoryAccountId, Debit = 5m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 5m },
                        new() { Id = Guid.NewGuid(), GlAccountId = expenseAccountId, Credit = 5m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 5m }
                    }
                });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, tenantId: tenantId);
        var audit = new AuditService(ctx);
        var settings = new SettingsService(ctx);
        var governance = new GovernanceService(ctx, audit, settings);
        var gl = new GlPostingService(ctx, audit, new JournalControlOptions());
        var service = new ReconciliationService(ctx, gl, governance, settings, audit);

        var beforeReversal = await service.RunAsync(companyId, "Inventory",
            new DateTime(2026, 12, 20), Guid.NewGuid());
        Assert.Equal(45m, beforeReversal.SubledgerTotal);
        Assert.Equal(45m, beforeReversal.GlTotal);
        Assert.Equal("Reconciled", beforeReversal.Status);

        var valid = await service.RunAsync(companyId, "Inventory", asOf, Guid.NewGuid());
        Assert.Equal(50m, valid.SubledgerTotal);
        Assert.Equal(50m, valid.GlTotal);
        Assert.Equal("Reconciled", valid.Status);

        await using (var tamperContext = db.NewContext(companyId, tenantId: tenantId))
        {
            var alteredLine = await tamperContext.JournalLines.FirstAsync(x =>
                x.JournalEntryId == reversalJournalId);
            alteredLine.Debit += 1m;
            alteredLine.BaseDebit += 1m;
            var immutabilityError = await Assert.ThrowsAsync<InvalidOperationException>(
                () => tamperContext.SaveChangesAsync());
            Assert.Contains("immutable", immutabilityError.Message, StringComparison.OrdinalIgnoreCase);
        }

        var protectedReconciliation = await service.RunAsync(companyId, "Inventory", asOf, Guid.NewGuid());
        Assert.Equal("Reconciled", protectedReconciliation.Status);
        Assert.Equal(50m, protectedReconciliation.SubledgerTotal);
        Assert.Equal(50m, protectedReconciliation.GlTotal);
    }

    [PostgresFact]
    public async Task Inventory_nrv_write_down_uses_the_company_functional_currency_not_usd()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid();
        var expenseAccountId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var date = new DateTime(2026, 12, 15);

        await using (var seed = db.NewContext(companyId, tenantId: companyId))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = companyId, Name = "Test tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "ZWL inventory valuation company",
                BaseCurrency = "ZWL", FunctionalCurrency = "ZWL"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2027, 1, 1),
                Status = PeriodStatus.Open
            });
            seed.GlAccounts.AddRange(
                new GlAccount
                {
                    Id = assetAccountId, CompanyId = companyId, Code = "1300",
                    Name = "Inventory asset", Type = GlAccountType.Asset, Currency = "ZWL",
                    IsActive = true, IsPostable = true
                },
                new GlAccount
                {
                    Id = expenseAccountId, CompanyId = companyId, Code = "5100",
                    Name = "Inventory write-down expense", Type = GlAccountType.Expense, Currency = "ZWL",
                    IsActive = true, IsPostable = true
                });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = itemId, CompanyId = companyId, Sku = "NRV-ZWL-001",
                Name = "ZWL inventory", AssetAccountId = assetAccountId, CogsAccountId = expenseAccountId,
                ValuationMethod = ValuationMethod.AVCO, QuantityOnHand = 10m, AverageCost = 5m, IsActive = true
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, userId, companyId);
        var audit = new AuditService(context);
        var settings = new SettingsService(context);
        var governance = new GovernanceService(context, audit, settings);
        var gl = new GlPostingService(context, audit, new JournalControlOptions());
        var service = new InventoryValuationService(context, gl, governance, audit);

        var assessment = await service.AssessAsync(companyId, itemId, date,
            estimatedSellingPrice: 4m, costsToSell: 0m, kind: "NrvWriteDown",
            writeOffQuantity: null, reason: "NRV is below cost",
            writeDownExpenseAccountId: expenseAccountId, userId: userId);
        assessment.Status = "Approved";
        assessment.ApprovedBy = Guid.NewGuid();
        await context.SaveChangesAsync();

        var posted = await service.PostAsync(companyId, assessment.Id, Guid.NewGuid());
        var journal = await context.JournalEntries.Include(x => x.Lines)
            .SingleAsync(x => x.Id == posted.JournalEntryId);
        Assert.Equal(JournalStatus.Posted, journal.Status);
        Assert.Equal(2, journal.Lines.Count);
        Assert.All(journal.Lines, line =>
        {
            Assert.Equal("ZWL", line.Currency);
            Assert.Equal(1m, line.ExchangeRate);
        });
        Assert.Equal(10m, journal.Lines.Sum(x => x.Debit));
        Assert.Equal(10m, journal.Lines.Sum(x => x.Credit));

        var nrvReversalError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            gl.ReverseAsync(companyId, journal.Id, date.AddDays(1), "Attempted GL-only NRV reversal"));
        Assert.Contains("source-aware valuation adjustment", nrvReversalError.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(JournalStatus.Posted,
            (await context.JournalEntries.SingleAsync(x => x.Id == journal.Id)).Status);
        Assert.False(await context.JournalEntries.AnyAsync(x => x.ReversalOfId == journal.Id));

        var writeOff = await service.AssessAsync(companyId, itemId, date.AddDays(2),
            estimatedSellingPrice: 0m, costsToSell: 0m, kind: "WriteOff",
            writeOffQuantity: 2m, reason: "Damaged stock confirmed by physical inspection",
            writeDownExpenseAccountId: expenseAccountId, userId: userId);
        writeOff.Status = "Approved";
        writeOff.ApprovedBy = Guid.NewGuid();
        await context.SaveChangesAsync();
        var postedWriteOff = await service.PostAsync(companyId, writeOff.Id, userId);
        var writeOffReversalError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            gl.ReverseAsync(companyId, postedWriteOff.JournalEntryId!.Value,
                date.AddDays(3), "Attempted GL-only write-off reversal"));
        Assert.Contains("physical inventory count", writeOffReversalError.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(JournalStatus.Posted,
            (await context.JournalEntries.SingleAsync(x => x.Id == postedWriteOff.JournalEntryId)).Status);
        Assert.False(await context.JournalEntries.AnyAsync(x => x.ReversalOfId == postedWriteOff.JournalEntryId));
        Assert.Equal(8m, (await context.InventoryItems.SingleAsync(x => x.Id == itemId)).QuantityOnHand);

        // A zero-carrying-value write-off still removes the physically inspected stock.
        var zeroCostItemId = Guid.NewGuid();
        context.InventoryItems.Add(new InventoryItem
        {
            Id = zeroCostItemId, CompanyId = companyId, Sku = "NRV-ZWL-ZERO",
            Name = "Zero-cost damaged inventory", AssetAccountId = assetAccountId,
            CogsAccountId = expenseAccountId, ValuationMethod = ValuationMethod.AVCO,
            QuantityOnHand = 3m, AverageCost = 0m, IsActive = true
        });
        await context.SaveChangesAsync();
        var zeroCostWriteOff = await service.AssessAsync(companyId, zeroCostItemId, date.AddDays(4),
            estimatedSellingPrice: 0m, costsToSell: 0m, kind: "WriteOff",
            writeOffQuantity: 2m, reason: "Zero-value damaged stock confirmed by count",
            writeDownExpenseAccountId: expenseAccountId, userId: userId);
        zeroCostWriteOff.Status = "Approved";
        zeroCostWriteOff.ApprovedBy = Guid.NewGuid();
        await context.SaveChangesAsync();

        var postedZeroCostWriteOff = await service.PostAsync(companyId, zeroCostWriteOff.Id, userId);

        Assert.Equal("Posted", postedZeroCostWriteOff.Status);
        Assert.Null(postedZeroCostWriteOff.JournalEntryId);
        Assert.Equal(1m, (await context.InventoryItems.SingleAsync(x => x.Id == zeroCostItemId)).QuantityOnHand);
        var zeroCostMovement = await context.InventoryMovements.SingleAsync(x =>
            x.CompanyId == companyId && x.InventoryItemId == zeroCostItemId &&
            x.Reference == "WriteOff");
        Assert.Equal(-2m, zeroCostMovement.Quantity);
        Assert.Null(zeroCostMovement.JournalEntryId);
    }


    [PostgresFact]
    public async Task IAS2_FIFO_NRV_assessment_uses_remaining_cost_layers_instead_of_item_AVCO()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var inventoryAccountId = Guid.NewGuid();
        var writeDownExpenseAccountId = Guid.NewGuid();
        var today = DateTime.UtcNow.Date;

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId, Name = "FIFO NRV assessment tenant"
            });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "FIFO NRV assessment company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.GlAccounts.AddRange(
                new GlAccount
                {
                    Id = inventoryAccountId, CompanyId = companyId, Code = "1300",
                    Name = "Inventory", Type = GlAccountType.Asset, IsActive = true, IsPostable = true
                },
                new GlAccount
                {
                    Id = writeDownExpenseAccountId, CompanyId = companyId, Code = "5105",
                    Name = "Inventory write-down", Type = GlAccountType.Expense,
                    IsActive = true, IsPostable = true
                });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = itemId, CompanyId = companyId, Sku = "FIFO-NRV-001",
                Name = "FIFO valuation stock", AssetAccountId = inventoryAccountId,
                CogsAccountId = writeDownExpenseAccountId, ValuationMethod = ValuationMethod.FIFO,
                QuantityOnHand = 10m, AverageCost = 2m, IsActive = true
            });
            seed.InventoryCostLayers.AddRange(
                new InventoryCostLayer
                {
                    CompanyId = companyId, InventoryItemId = itemId,
                    ReceiptDate = today.AddDays(-2), OriginalQuantity = 4m,
                    RemainingQuantity = 4m, UnitCost = 5m, SourceMovementId = Guid.NewGuid()
                },
                new InventoryCostLayer
                {
                    CompanyId = companyId, InventoryItemId = itemId,
                    ReceiptDate = today.AddDays(-1), OriginalQuantity = 6m,
                    RemainingQuantity = 6m, UnitCost = 10m, SourceMovementId = Guid.NewGuid()
                });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var audit = new AuditService(context);
        var settings = new SettingsService(context);
        var governance = new GovernanceService(context, audit, settings);
        var gl = new GlPostingService(context, audit, new JournalControlOptions());
        var service = new InventoryValuationService(context, gl, governance, audit);

        var assessment = await service.AssessAsync(companyId, itemId, today,
            estimatedSellingPrice: 8m, costsToSell: 1m, kind: "NrvWriteDown",
            writeOffQuantity: null, reason: "IAS 2 FIFO lower of cost and NRV test",
            writeDownExpenseAccountId: writeDownExpenseAccountId, userId: Guid.NewGuid());

        // FIFO carrying value is (4 x 5) + (6 x 10) = 80; NRV is 7 per unit,
        // so the required write-down is 80 - (10 x 7) = 10. The stale item-level
        // AVCO field (2) would incorrectly produce no write-down.
        Assert.Equal(10m, assessment.Quantity);
        Assert.Equal(8m, assessment.UnitCost);
        Assert.Equal(7m, assessment.NetRealisableValue);
        Assert.Equal(10m, assessment.WriteDownAmount);
        Assert.Equal("Draft", assessment.Status);
    }
}
