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
        Assert.Contains("No inventory items, movements or cost layers", run.Explanation, StringComparison.OrdinalIgnoreCase);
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
        Assert.Contains("No fixed asset was active", run.Explanation, StringComparison.OrdinalIgnoreCase);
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
}
