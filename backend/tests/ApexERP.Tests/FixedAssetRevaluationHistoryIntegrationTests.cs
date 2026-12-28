using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class FixedAssetRevaluationHistoryIntegrationTests
{
    [PostgresFact]
    public async Task Revaluation_increase_reverses_unreversed_profit_or_loss_before_creating_new_oci_surplus()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid();
        var reserveAccountId = Guid.NewGuid();
        var lossAccountId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
                { Id = tenantId, Name = "Revaluation history tenant" });
            seed.Companies.Add(new Company
                { Id = companyId, TenantId = tenantId, Name = "Revaluation history company",
                  BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.AccountingPeriods.Add(new AccountingPeriod
                { CompanyId = companyId, Year = 2026, PeriodNo = 12,
                  StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
                  Status = PeriodStatus.Open });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = assetAccountId, CompanyId = companyId, Code = "1500",
                    Name = "Fixed asset", Type = GlAccountType.Asset, Currency = "USD",
                    IsActive = true, IsPostable = true },
                new GlAccount { Id = reserveAccountId, CompanyId = companyId, Code = "3200",
                    Name = "Revaluation surplus", Type = GlAccountType.Equity, Currency = "USD",
                    IsActive = true, IsPostable = true },
                new GlAccount { Id = lossAccountId, CompanyId = companyId, Code = "6500",
                    Name = "Revaluation loss", Type = GlAccountType.Expense, Currency = "USD",
                    IsActive = true, IsPostable = true });
            seed.CompanySettings.Add(new CompanySetting
                { CompanyId = companyId, Key = "fixed-assets.revaluationLossAccountId",
                  Value = lossAccountId.ToString("D") });
            seed.AssetCategories.Add(new AssetCategory
                { Id = categoryId, CompanyId = companyId, Name = "Revaluable equipment",
                  DefaultMethod = DepreciationMethod.StraightLine, DefaultUsefulLifeMonths = 120,
                  AssetAccountId = assetAccountId, DepreciationExpenseAccountId = lossAccountId,
                  AccumulatedDepreciationAccountId = assetAccountId,
                  RevaluationSurplusEquityAccountId = reserveAccountId });
            seed.FixedAssets.Add(new FixedAsset
                { Id = assetId, CompanyId = companyId, AssetNo = "FA-HISTORY-01",
                  Name = "Revaluation history asset", CategoryId = categoryId,
                  AcquisitionDate = new DateTime(2025, 1, 1), AcquisitionCost = 100m,
                  DepreciationMethod = DepreciationMethod.StraightLine, UsefulLifeMonths = 120,
                  ResidualValue = 0m, CurrentNbv = 100m, Status = AssetStatus.Active });
            await seed.SaveChangesAsync();
        }

        await using (var ctx = db.NewContext(companyId, tenantId: tenantId))
        {
            var service = new FixedAssetService(ctx,
                new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions()));

            // Establish an asset-specific OCI reserve, then consume it and recognise
            // the excess decrease in P&L.
            await service.RevalueAsync(companyId, assetId, new DateTime(2026, 12, 20),
                130m, "Independent valuer");
            await service.RevalueAsync(companyId, assetId, new DateTime(2026, 12, 21),
                80m, "Independent valuer");

            var afterDecrease = await ctx.FixedAssets.SingleAsync(x => x.Id == assetId);
            Assert.Equal(80m, afterDecrease.CurrentNbv);
            Assert.Equal(0m, afterDecrease.CumulativeRevaluationSurplus);

            // The next increase reverses 15 of the 20 P&L loss; it must not create OCI.
            await service.RevalueAsync(companyId, assetId, new DateTime(2026, 12, 22),
                95m, "Independent valuer");
            var reversalJournal = await ctx.JournalEntries.Include(x => x.Lines)
                .SingleAsync(x => x.EntryDate == new DateTime(2026, 12, 22));
            Assert.Equal(15m, reversalJournal.Lines
                .Where(x => x.GlAccountId == lossAccountId).Sum(x => x.BaseCredit));
            Assert.Equal(0m, reversalJournal.Lines
                .Where(x => x.GlAccountId == reserveAccountId)
                .Sum(x => x.BaseCredit - x.BaseDebit));
            Assert.Equal(15m, reversalJournal.Lines
                .Where(x => x.GlAccountId == assetAccountId).Sum(x => x.BaseDebit));

            // The following increase clears the remaining P&L loss, then recognises
            // only the excess as new OCI surplus.
            await service.RevalueAsync(companyId, assetId, new DateTime(2026, 12, 23),
                105m, "Independent valuer");
            var finalJournal = await ctx.JournalEntries.Include(x => x.Lines)
                .SingleAsync(x => x.EntryDate == new DateTime(2026, 12, 23));
            Assert.Equal(5m, finalJournal.Lines
                .Where(x => x.GlAccountId == lossAccountId).Sum(x => x.BaseCredit));
            Assert.Equal(5m, finalJournal.Lines
                .Where(x => x.GlAccountId == reserveAccountId).Sum(x => x.BaseCredit));
            Assert.Equal(10m, finalJournal.Lines
                .Where(x => x.GlAccountId == assetAccountId).Sum(x => x.BaseDebit));
            Assert.Equal(5m, (await ctx.FixedAssets.SingleAsync(x => x.Id == assetId))
                .CumulativeRevaluationSurplus);
        }
    }
}
