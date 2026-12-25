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
    public async Task Physical_verification_matches_tags_flags_missing_assets_and_freezes_completed_batch()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var foundAssetId = Guid.NewGuid();
        var missingAssetId = Guid.NewGuid();
        var untaggedAssetId = Guid.NewGuid();
        var disposedAssetId = Guid.NewGuid();
        var actorId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Asset verification tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Asset verification company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.AssetCategories.Add(new AssetCategory
            {
                Id = categoryId, CompanyId = companyId, Name = "Verification assets",
                DefaultUsefulLifeMonths = 60
            });
            seed.FixedAssets.AddRange(
                new FixedAsset
                {
                    Id = foundAssetId, CompanyId = companyId, AssetNo = "FA-VERIFY-01",
                    Name = "Found asset", CategoryId = categoryId, AcquisitionDate = new DateTime(2025, 1, 1),
                    AcquisitionCost = 100m, DepreciationMethod = DepreciationMethod.StraightLine,
                    UsefulLifeMonths = 60, CurrentNbv = 100m, AssetTagValue = "TAG-FOUND",
                    Status = AssetStatus.Active
                },
                new FixedAsset
                {
                    Id = missingAssetId, CompanyId = companyId, AssetNo = "FA-VERIFY-02",
                    Name = "Missing asset", CategoryId = categoryId, AcquisitionDate = new DateTime(2025, 1, 1),
                    AcquisitionCost = 200m, DepreciationMethod = DepreciationMethod.StraightLine,
                    UsefulLifeMonths = 60, CurrentNbv = 200m, AssetTagValue = "TAG-MISSING",
                    Status = AssetStatus.Active
                },
                new FixedAsset
                {
                    Id = untaggedAssetId, CompanyId = companyId, AssetNo = "FA-VERIFY-03",
                    Name = "Untagged asset", CategoryId = categoryId, AcquisitionDate = new DateTime(2025, 1, 1),
                    AcquisitionCost = 50m, DepreciationMethod = DepreciationMethod.StraightLine,
                    UsefulLifeMonths = 60, CurrentNbv = 50m, Status = AssetStatus.Active
                },
                new FixedAsset
                {
                    Id = disposedAssetId, CompanyId = companyId, AssetNo = "FA-VERIFY-04",
                    Name = "Disposed asset", CategoryId = categoryId, AcquisitionDate = new DateTime(2025, 1, 1),
                    AcquisitionCost = 75m, DepreciationMethod = DepreciationMethod.StraightLine,
                    UsefulLifeMonths = 60, CurrentNbv = 0m, AssetTagValue = "TAG-DISPOSED",
                    Status = AssetStatus.Disposed
                });
            await seed.SaveChangesAsync();
        }

        Guid batchId;
        await using (var ctx = db.NewContext(companyId, tenantId: tenantId))
        {
            var service = new AssetVerificationService(ctx);
            var batch = await service.StartBatchAsync(companyId, "Warehouse A", actorId);
            batchId = batch.Id;
            var scan = await service.RecordScanAsync(companyId, batch.Id, " TAG-FOUND ", "Physical casing damaged");
            Assert.Equal(foundAssetId, scan.FixedAssetId);
            Assert.Equal(AssetVerificationResult.ConditionChanged, scan.Result);
            Assert.Equal("Physical casing damaged", scan.ConditionNotes);

            var unknown = await service.RecordScanAsync(companyId, batch.Id, "TAG-UNREGISTERED", null);
            Assert.Null(unknown.FixedAssetId);
            Assert.Equal(AssetVerificationResult.Unregistered, unknown.Result);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.RecordScanAsync(companyId, batch.Id, "tag-found", null));

            var completed = await service.CompleteBatchAsync(companyId, batch.Id, completedBy: actorId);
            Assert.True(completed.IsComplete);
            Assert.Equal(3, completed.Scans.Count);
            Assert.Contains(completed.Scans, x => x.FixedAssetId == missingAssetId &&
                x.Result == AssetVerificationResult.Missing);
            Assert.DoesNotContain(completed.Scans, x => x.FixedAssetId == untaggedAssetId);
            Assert.DoesNotContain(completed.Scans, x => x.FixedAssetId == disposedAssetId);

        }

        await using (var reopened = db.NewContext(companyId, tenantId: tenantId))
        {
            var reopenedService = new AssetVerificationService(reopened);
            var repeatedCompletion = await reopenedService.CompleteBatchAsync(companyId, batchId, completedBy: actorId);
            Assert.True(repeatedCompletion.IsComplete);
            Assert.Equal(3, repeatedCompletion.Scans.Count);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                reopenedService.RecordScanAsync(companyId, batchId, "TAG-ANOTHER", null));
        }

        await using var verify = db.NewContext(companyId, tenantId: tenantId);
        var saved = await verify.AssetVerificationBatches.Include(x => x.Scans)
            .SingleAsync(x => x.Id == batchId);
        Assert.True(saved.IsComplete);
        Assert.Equal(3, saved.Scans.Count);
        Assert.Single(saved.Scans.Where(x => x.Result == AssetVerificationResult.Missing));
        Assert.Single(saved.Scans.Where(x => x.Result == AssetVerificationResult.Unregistered));
        Assert.Equal(2, await verify.AuditLogs.CountAsync(x => x.CompanyId == companyId &&
            x.EntityType == nameof(AssetVerificationScan) && x.Action == "AssetVerificationScan.Recorded"));
        Assert.Equal(1, await verify.AuditLogs.CountAsync(x => x.CompanyId == companyId && x.EntityId == batchId &&
            x.Action == "AssetVerificationBatch.Completed"));
    }

    [PostgresFact]
    public async Task Physical_verification_batch_is_company_scoped()
    {
        await using var db = await TestDb.CreateAsync();
        var companyA = Guid.NewGuid();
        var companyB = Guid.NewGuid();
        Guid batchB;

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.AddRange(
                new Company { Id = companyA, Name = "Verification A", BaseCurrency = "USD", FunctionalCurrency = "USD" },
                new Company { Id = companyB, Name = "Verification B", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            await seed.SaveChangesAsync();
        }
        await using (var other = db.NewContext(companyB))
        {
            batchB = (await new AssetVerificationService(other).StartBatchAsync(
                companyB, null, Guid.NewGuid())).Id;
        }
        await using var ctx = db.NewContext(companyA);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new AssetVerificationService(ctx).RecordScanAsync(companyA, batchB, "FOREIGN-TAG", null));
        Assert.Empty(await ctx.AssetVerificationScans.ToListAsync());
    }
    [PostgresFact]
    public async Task Concurrent_duplicate_asset_tag_scans_are_serialized_and_audited_once()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        Guid batchId;

        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Asset verification concurrency",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            await seed.SaveChangesAsync();
        }

        await using (var setup = db.NewContext(companyId))
        {
            var batch = await new AssetVerificationService(setup)
                .StartBatchAsync(companyId, "Plant C", actorId);
            batchId = batch.Id;
        }

        async Task<bool> TryRecordAsync()
        {
            await using var context = db.NewContext(companyId);
            try
            {
                await new AssetVerificationService(context).RecordScanAsync(
                    companyId, batchId, "UNKNOWN-CONCURRENT", null, scannedBy: actorId);
                return true;
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        var outcomes = await Task.WhenAll(TryRecordAsync(), TryRecordAsync());
        Assert.Single(outcomes.Where(x => x));

        await using var verify = db.NewContext(companyId);
        var scan = await verify.AssetVerificationScans.SingleAsync(x => x.AssetVerificationBatchId == batchId);
        Assert.Equal(AssetVerificationResult.Unregistered, scan.Result);
        Assert.Equal(1, await verify.AuditLogs.CountAsync(x => x.CompanyId == companyId &&
            x.EntityType == nameof(AssetVerificationScan) && x.EntityId == scan.Id &&
            x.Action == "AssetVerificationScan.Recorded"));
    }

}
