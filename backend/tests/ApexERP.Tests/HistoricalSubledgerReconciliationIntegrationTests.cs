using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Xunit;

namespace ApexERP.Tests;

public sealed class HistoricalSubledgerReconciliationIntegrationTests
{
    private static ReconciliationService CreateService(ApexErpDbContext context)
    {
        var audit = new AuditService(context);
        var settings = new SettingsService(context);
        var governance = new GovernanceService(context, audit, settings);
        var gl = new GlPostingService(context, audit, new JournalControlOptions());
        return new ReconciliationService(context, gl, governance, settings, audit);
    }

    [PostgresFact]
    public async Task Inventory_historical_balance_is_zero_when_only_post_period_movements_exist()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid(); var inventoryAccountId = Guid.NewGuid(); var cogsAccountId = Guid.NewGuid(); var itemId = Guid.NewGuid();
        var asOf = new DateTime(2026, 12, 10);
        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company { Id = companyId, Name = "Historical inventory", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = inventoryAccountId, CompanyId = companyId, Code = "1300", Name = "Inventory", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = cogsAccountId, CompanyId = companyId, Code = "5000", Name = "Cost of sales", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true });
            seed.InventoryItems.Add(new InventoryItem { Id = itemId, CompanyId = companyId, Sku = "HIST-INV-001", Name = "Future stock",
                CreatedAt = asOf.AddDays(4), ValuationMethod = ValuationMethod.AVCO,
                AssetAccountId = inventoryAccountId, CogsAccountId = cogsAccountId,
                QuantityOnHand = 5m, AverageCost = 10m, IsActive = true });
            seed.InventoryMovements.Add(new InventoryMovement { CompanyId = companyId, InventoryItemId = itemId,
                MovementDate = asOf.AddDays(5), MovementType = MovementType.GRN, Quantity = 5m, UnitCost = 10m, Reference = "POST-PERIOD-RECEIPT" });
            await seed.SaveChangesAsync();
        }
        await using var context = db.NewContext(companyId);
        var run = await CreateService(context).RunAsync(companyId, "Inventory", asOf, Guid.NewGuid());
        Assert.Equal("Reconciled", run.Status);
        Assert.Equal(0m, run.SubledgerTotal);
        Assert.Equal(0m, run.GlTotal);
        Assert.Contains("No inventory items or dated movements existed", run.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [PostgresFact]
    public async Task Fixed_asset_historical_balance_excludes_opening_source_posted_after_period_end()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid(); var costAccountId = Guid.NewGuid();
        var accumulatedAccountId = Guid.NewGuid(); var depreciationExpenseAccountId = Guid.NewGuid();
        var offsetAccountId = Guid.NewGuid(); var categoryId = Guid.NewGuid(); var assetId = Guid.NewGuid();
        var periodId = Guid.NewGuid(); var journalId = Guid.NewGuid(); var acquisitionLineId = Guid.NewGuid();
        var asOf = new DateTime(2026, 12, 10); var acquisitionDate = asOf.AddDays(-30);
        var openingJournalDate = asOf.AddDays(5); const string assetNo = "HIST-OPENING-FUTURE-01";
        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company { Id = companyId, Name = "Historical opening asset recognition",
                BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = costAccountId, CompanyId = companyId, Code = "1500",
                    Name = "Fixed asset cost", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = accumulatedAccountId, CompanyId = companyId, Code = "1590",
                    Name = "Accumulated depreciation", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = depreciationExpenseAccountId, CompanyId = companyId, Code = "6100",
                    Name = "Depreciation expense", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = offsetAccountId, CompanyId = companyId, Code = "3200",
                    Name = "Opening asset reserve", Type = GlAccountType.Equity, Currency = "USD", IsActive = true, IsPostable = true });
            seed.AssetCategories.Add(new AssetCategory { Id = categoryId, CompanyId = companyId,
                Name = "Opening assets", DefaultMethod = DepreciationMethod.StraightLine,
                DefaultUsefulLifeMonths = 60, AssetAccountId = costAccountId,
                DepreciationExpenseAccountId = depreciationExpenseAccountId,
                AccumulatedDepreciationAccountId = accumulatedAccountId });
            seed.AccountingPeriods.Add(new AccountingPeriod { Id = periodId, CompanyId = companyId,
                FiscalYear = 2026, PeriodNo = 12, Name = "December 2026",
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31), IsClosed = false });
            seed.FixedAssets.Add(new FixedAsset { Id = assetId, CompanyId = companyId, AssetNo = assetNo,
                Name = "Opening asset posted after reporting date", CategoryId = categoryId,
                AcquisitionDate = acquisitionDate, AcquisitionCost = 100m,
                DepreciationMethod = DepreciationMethod.StraightLine, UsefulLifeMonths = 60,
                ResidualValue = 0m, AccumulatedDepreciation = 0m, CurrentNbv = 100m,
                Status = AssetStatus.Active, AcquisitionJournalLineId = acquisitionLineId });
            seed.JournalEntries.Add(new JournalEntry { Id = journalId, CompanyId = companyId,
                EntryNo = "HIST-OPENING-FUTURE", EntryDate = openingJournalDate, PeriodId = periodId,
                Source = JournalSource.Assets, Reference = assetNo + "-OPENING", Status = JournalStatus.Posted,
                Lines = new List<JournalLine>
                {
                    new() { Id = acquisitionLineId, GlAccountId = costAccountId, Debit = 100m,
                        BaseDebit = 100m, Currency = "USD", ExchangeRate = 1m },
                    new() { GlAccountId = offsetAccountId, Credit = 100m,
                        BaseCredit = 100m, Currency = "USD", ExchangeRate = 1m }
                }});
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId);
        var run = await CreateService(context).RunAsync(companyId, "FixedAssets", asOf, Guid.NewGuid());

        Assert.Equal("Reconciled", run.Status);
        Assert.Equal(0m, run.SubledgerTotal);
        Assert.Equal(0m, run.GlTotal);
        Assert.Contains("No fixed asset had a posted acquisition", run.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [PostgresFact]
    public async Task Fixed_asset_historical_balance_excludes_assets_acquired_after_period_end()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid(); var categoryId = Guid.NewGuid(); var assetAccountId = Guid.NewGuid();
        var accumulatedDepreciationAccountId = Guid.NewGuid(); var depreciationExpenseAccountId = Guid.NewGuid();
        var assetId = Guid.NewGuid(); var asOf = new DateTime(2026, 12, 10);
        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company { Id = companyId, Name = "Future asset exclusion", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = assetAccountId, CompanyId = companyId, Code = "1500", Name = "Equipment cost", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = accumulatedDepreciationAccountId, CompanyId = companyId, Code = "1590", Name = "Accumulated depreciation", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = depreciationExpenseAccountId, CompanyId = companyId, Code = "6100", Name = "Depreciation expense", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true });
            seed.AssetCategories.Add(new AssetCategory { Id = categoryId, CompanyId = companyId, Name = "Equipment",
                AssetAccountId = assetAccountId, AccumulatedDepreciationAccountId = accumulatedDepreciationAccountId, DepreciationExpenseAccountId = depreciationExpenseAccountId });
            seed.FixedAssets.Add(new FixedAsset { Id = assetId, CompanyId = companyId, AssetNo = "FA-FUTURE-001",
                Name = "Future equipment", CategoryId = categoryId, AcquisitionDate = asOf.AddDays(5), AcquisitionCost = 100m,
                DepreciationMethod = DepreciationMethod.StraightLine, UsefulLifeMonths = 60, ResidualValue = 0m,
                AccumulatedDepreciation = 0m, CurrentNbv = 100m, Status = AssetStatus.Active });
            await seed.SaveChangesAsync();
        }
        await using var context = db.NewContext(companyId);
        var run = await CreateService(context).RunAsync(companyId, "FixedAssets", asOf, Guid.NewGuid());
        Assert.Equal("Reconciled", run.Status);
        Assert.Equal(0m, run.SubledgerTotal);
        Assert.Equal(0m, run.GlTotal);
        Assert.Contains("No fixed asset had a posted acquisition", run.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [PostgresFact]
    public async Task Fixed_asset_reconciliation_detects_category_control_balances_without_active_assets()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid(); var periodId = Guid.NewGuid(); var categoryId = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid(); var accumulatedDepreciationAccountId = Guid.NewGuid();
        var depreciationExpenseAccountId = Guid.NewGuid(); var offsetAccountId = Guid.NewGuid(); var journalId = Guid.NewGuid();
        var asOf = DateTime.UtcNow.Date;
        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company { Id = companyId, Name = "Orphan fixed asset control balance", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.AccountingPeriods.Add(new AccountingPeriod { Id = periodId, CompanyId = companyId, Year = asOf.Year, PeriodNo = asOf.Month,
                StartDate = new DateTime(asOf.Year, asOf.Month, 1),
                EndDate = new DateTime(asOf.Year, asOf.Month, DateTime.DaysInMonth(asOf.Year, asOf.Month)), Status = PeriodStatus.Open });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = assetAccountId, CompanyId = companyId, Code = "1500", Name = "Equipment cost", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = accumulatedDepreciationAccountId, CompanyId = companyId, Code = "1590", Name = "Accumulated depreciation", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = depreciationExpenseAccountId, CompanyId = companyId, Code = "6100", Name = "Depreciation expense", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = offsetAccountId, CompanyId = companyId, Code = "2000", Name = "Clearing", Type = GlAccountType.Liability, Currency = "USD", IsActive = true, IsPostable = true });
            seed.AssetCategories.Add(new AssetCategory { Id = categoryId, CompanyId = companyId, Name = "Equipment",
                AssetAccountId = assetAccountId, AccumulatedDepreciationAccountId = accumulatedDepreciationAccountId, DepreciationExpenseAccountId = depreciationExpenseAccountId });
            seed.JournalEntries.Add(new JournalEntry { Id = journalId, CompanyId = companyId, PeriodId = periodId,
                EntryNo = "ORPHAN-FA-001", EntryDate = asOf, Source = JournalSource.Manual, Reference = "ORPHAN-FA-001", Status = JournalStatus.Posted,
                Lines = new List<JournalLine>
                {
                    new() { GlAccountId = assetAccountId, Debit = 100m, BaseDebit = 100m, Currency = "USD", ExchangeRate = 1m },
                    new() { GlAccountId = offsetAccountId, Credit = 100m, BaseCredit = 100m, Currency = "USD", ExchangeRate = 1m }
                }});
            await seed.SaveChangesAsync();
        }
        await using var context = db.NewContext(companyId);
        var run = await CreateService(context).RunAsync(companyId, "FixedAssets", asOf, Guid.NewGuid());
        Assert.Equal("Unreconciled", run.Status);
        Assert.Equal(0m, run.SubledgerTotal);
        Assert.Equal(100m, run.GlTotal);
        Assert.Equal(-100m, run.Difference);
    }

    [PostgresFact]
    public async Task Inventory_historical_value_uses_dated_movements_and_nrv_write_downs_instead_of_current_stock_register()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid(); var inventoryAccountId = Guid.NewGuid();
        var offsetAccountId = Guid.NewGuid(); var expenseAccountId = Guid.NewGuid(); var itemId = Guid.NewGuid();
        var receiptJournalId = Guid.NewGuid(); var nrvJournalId = Guid.NewGuid();
        var assessmentId = Guid.NewGuid();
        var asOf = new DateTime(2026, 12, 10); var nrvDate = asOf.AddDays(-3);
        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company { Id = companyId, Name = "Historical inventory movement valuation",
                BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = inventoryAccountId, CompanyId = companyId, Code = "1300",
                    Name = "Inventory", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = offsetAccountId, CompanyId = companyId, Code = "2100",
                    Name = "GRNI", Type = GlAccountType.Liability, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = expenseAccountId, CompanyId = companyId, Code = "5100",
                    Name = "Inventory write-down expense", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true });
            seed.InventoryItems.Add(new InventoryItem { Id = itemId, CompanyId = companyId, Sku = "HIST-AVCO-001",
                Name = "Historical AVCO stock", CreatedAt = asOf.AddDays(-10), ValuationMethod = ValuationMethod.AVCO,
                AssetAccountId = inventoryAccountId, CogsAccountId = Guid.NewGuid(),
                QuantityOnHand = 6m, AverageCost = 4.5m, IsActive = true });
            seed.JournalEntries.AddRange(
                new JournalEntry { Id = receiptJournalId, CompanyId = companyId,
                    EntryNo = "HIST-INV-RECEIPT", EntryDate = asOf.AddDays(-5), Source = JournalSource.Procurement,
                    Reference = "HIST-INV-RECEIPT", Status = JournalStatus.Posted,
                    Lines = new List<JournalLine>
                    {
                        new() { GlAccountId = inventoryAccountId, Debit = 50m, BaseDebit = 50m, Currency = "USD", ExchangeRate = 1m },
                        new() { GlAccountId = offsetAccountId, Credit = 50m, BaseCredit = 50m, Currency = "USD", ExchangeRate = 1m }
                    }},
                new JournalEntry { Id = nrvJournalId, CompanyId = companyId,
                    EntryNo = "HIST-INV-NRV", EntryDate = nrvDate, Source = JournalSource.Inventory,
                    Reference = $"INV-NrvWriteDown-{assessmentId.ToString("N")[..8]}", Status = JournalStatus.Posted,
                    Lines = new List<JournalLine>
                    {
                        new() { GlAccountId = expenseAccountId, Debit = 5m, BaseDebit = 5m, Currency = "USD", ExchangeRate = 1m },
                        new() { GlAccountId = inventoryAccountId, Credit = 5m, BaseCredit = 5m, Currency = "USD", ExchangeRate = 1m }
                    }});
            seed.InventoryNrvAssessments.Add(new InventoryNrvAssessment
            {
                Id = assessmentId, CompanyId = companyId, InventoryItemId = itemId, AssessmentDate = nrvDate,
                Quantity = 10m, UnitCost = 5m, EstimatedSellingPrice = 4.5m, CostsToSell = 0m,
                NetRealisableValue = 4.5m, WriteDownAmount = 5m, Kind = "NrvWriteDown",
                Reason = "Historical NRV reduction", Status = "Posted", JournalEntryId = nrvJournalId,
                WriteDownExpenseAccountId = expenseAccountId
            });
            seed.InventoryMovements.AddRange(
                new InventoryMovement { CompanyId = companyId, InventoryItemId = itemId,
                    MovementDate = asOf.AddDays(-5), MovementType = MovementType.GRN, Quantity = 10m,
                    UnitCost = 5m, Reference = "HIST-INV-RECEIPT", JournalEntryId = receiptJournalId },
                new InventoryMovement { CompanyId = companyId, InventoryItemId = itemId,
                    MovementDate = nrvDate, MovementType = MovementType.Adjustment, Quantity = 0m,
                    UnitCost = 4.5m, Reference = "NrvWriteDown", JournalEntryId = nrvJournalId },
                new InventoryMovement { CompanyId = companyId, InventoryItemId = itemId,
                    MovementDate = asOf.AddDays(5), MovementType = MovementType.Sale, Quantity = -4m,
                    UnitCost = 4.5m, Reference = "POST-PERIOD-ISSUE" });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId);
        var run = await CreateService(context).RunAsync(companyId, "Inventory", asOf, Guid.NewGuid());

        Assert.Equal("Reconciled", run.Status);
        Assert.Equal(45m, run.SubledgerTotal);
        Assert.Equal(45m, run.GlTotal);
        Assert.Contains("historical", run.Explanation, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("NRV", run.Explanation, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("not reconstructed", run.Explanation, StringComparison.OrdinalIgnoreCase);
    }

    [PostgresFact]
    public async Task Fixed_asset_historical_nbv_reconstructs_acquisition_before_later_depreciation()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid(); var periodId = Guid.NewGuid(); var categoryId = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid(); var accumulatedDepreciationAccountId = Guid.NewGuid();
        var depreciationExpenseAccountId = Guid.NewGuid(); var offsetAccountId = Guid.NewGuid();
        var assetId = Guid.NewGuid(); var acquisitionJournalId = Guid.NewGuid(); var depreciationJournalId = Guid.NewGuid();
        var acquisitionLineId = Guid.NewGuid(); var assetNo = "FA-HIST-001";
        var asOf = new DateTime(2026, 12, 10); var acquisitionDate = new DateTime(2026, 12, 1);
        var depreciationDate = new DateTime(2026, 12, 15);
        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company { Id = companyId, Name = "Historical fixed asset NBV",
                BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.AccountingPeriods.Add(new AccountingPeriod { Id = periodId, CompanyId = companyId,
                Year = 2026, PeriodNo = 12, StartDate = new DateTime(2026, 12, 1),
                EndDate = new DateTime(2026, 12, 31), Status = PeriodStatus.Open });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = assetAccountId, CompanyId = companyId, Code = "1500",
                    Name = "Equipment cost", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = accumulatedDepreciationAccountId, CompanyId = companyId, Code = "1590",
                    Name = "Accumulated depreciation", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = depreciationExpenseAccountId, CompanyId = companyId, Code = "6100",
                    Name = "Depreciation expense", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = offsetAccountId, CompanyId = companyId, Code = "2100",
                    Name = "Asset clearing", Type = GlAccountType.Liability, Currency = "USD", IsActive = true, IsPostable = true });
            seed.AssetCategories.Add(new AssetCategory { Id = categoryId, CompanyId = companyId, Name = "Equipment",
                AssetAccountId = assetAccountId, AccumulatedDepreciationAccountId = accumulatedDepreciationAccountId,
                DepreciationExpenseAccountId = depreciationExpenseAccountId });
            var acquisitionLine = new JournalLine { Id = acquisitionLineId, GlAccountId = assetAccountId,
                Debit = 100m, BaseDebit = 100m, Currency = "USD", ExchangeRate = 1m };
            seed.JournalEntries.AddRange(
                new JournalEntry { Id = acquisitionJournalId, CompanyId = companyId, PeriodId = periodId,
                    EntryNo = "FA-HIST-ACQ", EntryDate = acquisitionDate, Source = JournalSource.Assets,
                    Reference = assetNo, Status = JournalStatus.Posted,
                    Lines = new List<JournalLine>
                    {
                        acquisitionLine,
                        new() { GlAccountId = offsetAccountId, Credit = 100m, BaseCredit = 100m,
                            Currency = "USD", ExchangeRate = 1m }
                    }},
                new JournalEntry { Id = depreciationJournalId, CompanyId = companyId, PeriodId = periodId,
                    EntryNo = "FA-HIST-DEPR", EntryDate = depreciationDate, Source = JournalSource.Assets,
                    Reference = $"DEPR-{depreciationDate:yyyyMM}-{categoryId.ToString()[..8]}",
                    Status = JournalStatus.Posted,
                    Lines = new List<JournalLine>
                    {
                        new() { GlAccountId = depreciationExpenseAccountId, Debit = 10m, BaseDebit = 10m,
                            Currency = "USD", ExchangeRate = 1m },
                        new() { GlAccountId = accumulatedDepreciationAccountId, Credit = 10m, BaseCredit = 10m,
                            Currency = "USD", ExchangeRate = 1m }
                    }});
            seed.FixedAssets.Add(new FixedAsset { Id = assetId, CompanyId = companyId, AssetNo = assetNo,
                Name = "Historical equipment", CategoryId = categoryId, AcquisitionDate = acquisitionDate,
                AcquisitionCost = 100m, AcquisitionJournalLineId = acquisitionLineId,
                DepreciationMethod = DepreciationMethod.StraightLine, UsefulLifeMonths = 60,
                ResidualValue = 0m, AccumulatedDepreciation = 10m, CurrentNbv = 90m,
                Status = AssetStatus.Active });
            seed.DepreciationEntries.Add(new DepreciationEntry { CompanyId = companyId, FixedAssetId = assetId,
                PeriodDate = depreciationDate, Amount = 10m, NbvAfter = 90m, JournalEntryId = depreciationJournalId });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId);
        var run = await CreateService(context).RunAsync(companyId, "FixedAssets", asOf, Guid.NewGuid());

        Assert.Equal("Reconciled", run.Status);
        Assert.Equal(100m, run.SubledgerTotal);
        Assert.Equal(100m, run.GlTotal);
        Assert.Contains("historical", run.Explanation, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("not reconstructed", run.Explanation, StringComparison.OrdinalIgnoreCase);
    }

}
