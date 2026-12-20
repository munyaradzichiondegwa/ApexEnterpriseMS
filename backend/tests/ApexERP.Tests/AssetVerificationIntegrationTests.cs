using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class AssetVerificationIntegrationTests
{
    [PostgresFact]
    public async Task Asset_verification_distinguishes_unregistered_tags_and_completes_the_register_population()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var assetId = Guid.NewGuid();

        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Asset verification test",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.AssetCategories.Add(new AssetCategory
            {
                Id = categoryId, CompanyId = companyId, Name = "Equipment",
                AssetAccountId = Guid.NewGuid(), DepreciationExpenseAccountId = Guid.NewGuid(),
                AccumulatedDepreciationAccountId = Guid.NewGuid()
            });
            seed.FixedAssets.Add(new FixedAsset
            {
                Id = assetId, CompanyId = companyId, AssetNo = "AV-001", Name = "Tagged equipment",
                CategoryId = categoryId, AcquisitionDate = new DateTime(2025, 1, 1),
                AcquisitionCost = 1000m, DepreciationMethod = DepreciationMethod.StraightLine,
                UsefulLifeMonths = 60, ResidualValue = 0m, CurrentNbv = 1000m,
                Status = AssetStatus.Active, AssetTagValue = "TAG-001"
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId);
        var service = new AssetVerificationService(ctx);
        var batch = await service.StartBatchAsync(companyId, "Plant A", Guid.NewGuid());
        var unregistered = await service.RecordScanAsync(companyId, batch.Id, "TAG-UNKNOWN", "Observed on site");
        var registered = await service.RecordScanAsync(companyId, batch.Id, "TAG-001", null);

        Assert.Equal(AssetVerificationResult.Unregistered, unregistered.Result);
        Assert.Null(unregistered.FixedAssetId);
        Assert.Equal(AssetVerificationResult.Found, registered.Result);
        Assert.Equal(assetId, registered.FixedAssetId);

        var completed = await service.CompleteBatchAsync(companyId, batch.Id);
        Assert.True(completed.IsComplete);
        var scans = await ctx.AssetVerificationScans
            .Where(x => x.AssetVerificationBatchId == batch.Id).ToListAsync();
        Assert.Equal(2, scans.Count);
        Assert.DoesNotContain(scans, x => x.Result == AssetVerificationResult.Missing);
    }

    [PostgresFact]
    public async Task Completing_asset_verification_batch_marks_unscanned_active_tagged_assets_missing()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var assetId = Guid.NewGuid();

        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Asset verification missing test",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.AssetCategories.Add(new AssetCategory
            {
                Id = categoryId, CompanyId = companyId, Name = "Equipment",
                AssetAccountId = Guid.NewGuid(), DepreciationExpenseAccountId = Guid.NewGuid(),
                AccumulatedDepreciationAccountId = Guid.NewGuid()
            });
            seed.FixedAssets.Add(new FixedAsset
            {
                Id = assetId, CompanyId = companyId, AssetNo = "AV-002", Name = "Missing equipment",
                CategoryId = categoryId, AcquisitionDate = new DateTime(2025, 1, 1),
                AcquisitionCost = 1000m, DepreciationMethod = DepreciationMethod.StraightLine,
                UsefulLifeMonths = 60, ResidualValue = 0m, CurrentNbv = 1000m,
                Status = AssetStatus.Active, AssetTagValue = "TAG-002"
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId);
        var service = new AssetVerificationService(ctx);
        var batch = await service.StartBatchAsync(companyId, "Plant B", Guid.NewGuid());
        var completed = await service.CompleteBatchAsync(companyId, batch.Id);

        var missing = await ctx.AssetVerificationScans.SingleAsync(x =>
            x.AssetVerificationBatchId == batch.Id && x.FixedAssetId == assetId);
        Assert.Equal(AssetVerificationResult.Missing, missing.Result);
        Assert.True(completed.IsComplete);
        Assert.True(await ctx.AuditLogs.AnyAsync(x => x.EntityId == batch.Id &&
            x.Action == "AssetVerificationBatch.Completed"));
    }
}
