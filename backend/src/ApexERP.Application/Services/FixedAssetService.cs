using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services
{
    /// <summary>PRD Module 7 (Fixed Assets): asset register, straight-line and reducing-balance
    /// depreciation, monthly batch depreciation run, and disposal accounting.</summary>
    public class FixedAssetService
    {
        private readonly ApexErpDbContext _db;
        private readonly GlPostingService _gl;

        public FixedAssetService(ApexErpDbContext db, GlPostingService gl)
        {
            _db = db;
            _gl = gl;
        }

        public Task<FixedAsset> RegisterAssetAsync(Guid companyId, string assetNo, string name, Guid categoryId,
            DateTime acquisitionDate, decimal acquisitionCost, DepreciationMethod method, int usefulLifeMonths,
            decimal residualValue, Guid? costCentreId, CancellationToken ct = default,
            Guid? parentAssetId = null, string? assetTagValue = null)
        {
            if (string.IsNullOrWhiteSpace(assetNo) || string.IsNullOrWhiteSpace(name))
                throw new InvalidOperationException("An asset number and name are required.");
            if (acquisitionDate == default || acquisitionCost <= 0m || usefulLifeMonths <= 0 ||
                residualValue < 0m || residualValue > acquisitionCost)
                throw new InvalidOperationException("Asset acquisition date, cost, useful life and residual value are invalid.");
            if (!Enum.IsDefined(typeof(DepreciationMethod), method))
                throw new InvalidOperationException("A supported depreciation method is required.");

            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"fixed-assets:number:{companyId:N}:{assetNo.Trim().ToUpperInvariant()}", token);
                if (parentAssetId.HasValue)
                    await _db.AcquireTransactionLockAsync($"fixed-assets:asset:{companyId:N}:{parentAssetId.Value:N}", token);
                if (assetTagValue != null)
                    await _db.AcquireTransactionLockAsync($"fixed-assets:tag:{companyId:N}:{assetTagValue.Trim().ToUpperInvariant()}", token);
                if (!await _db.AssetCategories.AnyAsync(c => c.Id == categoryId && c.CompanyId == companyId, token))
                    throw new InvalidOperationException("The asset category does not belong to this company.");
                if (costCentreId.HasValue && !await _db.CostCentres.AnyAsync(c =>
                    c.Id == costCentreId.Value && c.CompanyId == companyId, token))
                    throw new InvalidOperationException("The cost centre does not belong to this company.");
                if (await _db.FixedAssets.AnyAsync(a => a.CompanyId == companyId && a.AssetNo == assetNo.Trim(), token))
                    throw new InvalidOperationException("The asset number already exists in this company.");
                if (parentAssetId == Guid.Empty)
                    throw new InvalidOperationException("A component parent asset identifier must be valid.");
                if (parentAssetId.HasValue)
                {
                    var parent = await _db.FixedAssets.FirstOrDefaultAsync(a =>
                        a.Id == parentAssetId.Value && a.CompanyId == companyId && a.Status == AssetStatus.Active, token)
                        ?? throw new InvalidOperationException("The component parent must be an active fixed asset in this company.");
                    if (acquisitionDate.Date < parent.AcquisitionDate.Date)
                        throw new InvalidOperationException("A component acquisition date cannot precede its parent asset.");
                }
                var assetTag = string.IsNullOrWhiteSpace(assetTagValue) ? null : assetTagValue.Trim();
                if (assetTag != null && await _db.FixedAssets.AnyAsync(a =>
                    a.CompanyId == companyId && a.AssetTagValue == assetTag, token))
                    throw new InvalidOperationException("The physical asset tag is already assigned to another asset in this company.");

                var asset = new FixedAsset
                {
                    CompanyId = companyId,
                    AssetNo = assetNo.Trim(),
                    Name = name.Trim(),
                    CategoryId = categoryId,
                    AcquisitionDate = acquisitionDate,
                    AcquisitionCost = acquisitionCost,
                    DepreciationMethod = method,
                    UsefulLifeMonths = usefulLifeMonths,
                    ResidualValue = residualValue,
                    AccumulatedDepreciation = 0m,
                    CurrentNbv = acquisitionCost,
                    Status = AssetStatus.Active,
                    CostCentreId = costCentreId,
                    ParentAssetId = parentAssetId,
                    AssetTagValue = assetTag
                };
                _db.FixedAssets.Add(asset);
                await _db.SaveChangesAsync(token);
                return asset;
            }, ct);
        }

        /// <summary>Computes one period's depreciation charge for a single asset without persisting it.
        /// Straight-line: (Cost - Residual) / UsefulLifeMonths.
        /// Reducing-balance: NBV * (2 / UsefulLifeMonths) -- double-declining-balance rate, floored at residual.</summary>
        public decimal CalculateMonthlyDepreciation(FixedAsset asset)
        {
            if (asset.UsefulLifeMonths <= 0)
                throw new InvalidOperationException($"Asset {asset.AssetNo} has an invalid useful life.");
            if (asset.Status != AssetStatus.Active || asset.CurrentNbv <= asset.ResidualValue) return 0m;

            decimal charge = asset.DepreciationMethod switch
            {
                DepreciationMethod.StraightLine => (asset.AcquisitionCost - asset.ResidualValue) / asset.UsefulLifeMonths,
                DepreciationMethod.ReducingBalance => asset.CurrentNbv * (2m / asset.UsefulLifeMonths),
                _ => 0m
            };

            var maxAllowable = asset.CurrentNbv - asset.ResidualValue;
            return Math.Round(Math.Min(charge, maxAllowable), 6);
        }

        /// <summary>Runs depreciation for every active asset for the given period and posts one
        /// consolidated journal per asset category (Dr Depreciation Expense, Cr Accumulated Depreciation).</summary>
        public Task<List<DepreciationEntry>> RunMonthlyDepreciationAsync(Guid companyId, DateTime periodDate, CancellationToken ct = default)
        {
            if (periodDate == default)
                throw new InvalidOperationException("A valid depreciation period date is required.");

            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"fixed-assets:depreciation:{companyId:N}:{periodDate:yyyyMM}", token);
                if (await _db.DepreciationEntries.AnyAsync(d => d.CompanyId == companyId &&
                    d.PeriodDate.Year == periodDate.Year && d.PeriodDate.Month == periodDate.Month, token))
                    throw new InvalidOperationException($"Depreciation has already been posted for {periodDate:yyyy-MM}. Use a controlled correction or reversal.");

                if (_db.CurrentCompanyId != companyId)
                    throw new InvalidOperationException("The active company context does not match the fixed-asset company.");
                var functionalCurrency = await _db.Companies.IgnoreQueryFilters().Where(x => x.Id == companyId)
                    .Select(x => x.FunctionalCurrency).FirstOrDefaultAsync(token);
                if (string.IsNullOrWhiteSpace(functionalCurrency))
                    throw new InvalidOperationException("Company functional currency is not configured.");
                var assets = await _db.FixedAssets.Include(a => a.Category)
                    .Where(a => a.CompanyId == companyId && a.Status == AssetStatus.Active)
                    .OrderBy(a => a.CategoryId).ThenBy(a => a.AssetNo).ToListAsync(token);
                var entries = new List<DepreciationEntry>();

                foreach (var group in assets.GroupBy(a => a.CategoryId))
                {
                    var category = group.First().Category
                        ?? throw new InvalidOperationException("An active asset has no valid category.");
                    if (category.CompanyId != companyId)
                        throw new InvalidOperationException("An active asset has a category outside this company.");

                    decimal categoryTotal = 0m;
                    var lineEntries = new List<(FixedAsset Asset, decimal Amount)>();
                    foreach (var asset in group)
                    {
                        await _db.AcquireTransactionLockAsync($"fixed-assets:asset:{companyId:N}:{asset.Id:N}", token);
                        var amount = CalculateMonthlyDepreciation(asset);
                        if (amount <= 0m) continue;
                        asset.AccumulatedDepreciation += amount;
                        asset.CurrentNbv -= amount;
                        categoryTotal += amount;
                        lineEntries.Add((asset, amount));
                    }

                    if (categoryTotal <= 0m) continue;
                    var journal = await _gl.PostAsync(companyId, periodDate, JournalSource.Assets,
                        $"Depreciation - {category.Name} - {periodDate:yyyy-MM}",
                        $"DEPR-{periodDate:yyyyMM}-{category.Id.ToString()[..8]}",
                        new[]
                        {
                            new GlLineRequest(category.DepreciationExpenseAccountId, categoryTotal, 0, functionalCurrency, 1m, null, "Depreciation expense"),
                            new GlLineRequest(category.AccumulatedDepreciationAccountId, 0, categoryTotal, functionalCurrency, 1m, null, "Accumulated depreciation")
                        }, token);

                    foreach (var (asset, amount) in lineEntries)
                    {
                        entries.Add(new DepreciationEntry
                        {
                            CompanyId = companyId,
                            FixedAssetId = asset.Id,
                            PeriodDate = periodDate,
                            Amount = amount,
                            NbvAfter = asset.CurrentNbv,
                            JournalEntryId = journal.Id
                        });
                    }
                }

                _db.DepreciationEntries.AddRange(entries);
                await _db.SaveChangesAsync(token);
                return entries;
            }, ct);
        }

        /// <summary>Disposes an asset: writes off remaining NBV against proceeds, posting the gain/loss.</summary>
        public Task<FixedAsset> DisposeAsync(Guid companyId, Guid assetId, DateTime disposalDate, decimal proceeds,
            Guid bankOrReceivableAccountId, Guid gainLossOnDisposalAccountId, CancellationToken ct = default)
        {
            if (disposalDate == default || proceeds < 0m)
                throw new InvalidOperationException("A valid disposal date and non-negative proceeds are required.");

            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"fixed-assets:asset:{companyId:N}:{assetId:N}", token);
                var asset = await _db.FixedAssets.Include(a => a.Category)
                    .FirstOrDefaultAsync(a => a.Id == assetId && a.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Asset not found.");
                if (asset.Status != AssetStatus.Active)
                    throw new InvalidOperationException("Asset is already disposed.");
                if (await _db.FixedAssets.AnyAsync(a => a.CompanyId == companyId &&
                    a.ParentAssetId == assetId && a.Status == AssetStatus.Active, token))
                    throw new InvalidOperationException("Dispose or reassign all active component assets before disposing their parent asset.");
                if (disposalDate.Date < asset.AcquisitionDate.Date)
                    throw new InvalidOperationException("The disposal date cannot precede the acquisition date.");

                var category = asset.Category
                    ?? throw new InvalidOperationException("The asset category is missing.");
                if (category.CompanyId != companyId)
                    throw new InvalidOperationException("The asset category does not belong to this company.");
                if (_db.CurrentCompanyId != companyId)
                    throw new InvalidOperationException("The active company context does not match the fixed-asset company.");
                var functionalCurrency = await _db.Companies.IgnoreQueryFilters().Where(x => x.Id == companyId)
                    .Select(x => x.FunctionalCurrency).FirstOrDefaultAsync(token);
                if (string.IsNullOrWhiteSpace(functionalCurrency))
                    throw new InvalidOperationException("Company functional currency is not configured.");
                var gainLoss = proceeds - asset.CurrentNbv;

                var glLines = new List<GlLineRequest>
                {
                    new(category.AccumulatedDepreciationAccountId, asset.AccumulatedDepreciation, 0, functionalCurrency, 1m, null, "Clear accumulated depreciation"),
                    new(bankOrReceivableAccountId, proceeds, 0, functionalCurrency, 1m, null, "Disposal proceeds"),
                    new(category.AssetAccountId, 0, asset.AcquisitionCost, functionalCurrency, 1m, null, "Remove asset at cost")
                };

                if (gainLoss > 0m)
                    glLines.Add(new GlLineRequest(gainLossOnDisposalAccountId, 0, gainLoss, functionalCurrency, 1m, null, "Gain on disposal"));
                else if (gainLoss < 0m)
                    glLines.Add(new GlLineRequest(gainLossOnDisposalAccountId, -gainLoss, 0, functionalCurrency, 1m, null, "Loss on disposal"));

                await _gl.PostAsync(companyId, disposalDate, JournalSource.Assets,
                    $"Disposal of {asset.AssetNo}", asset.AssetNo, glLines, token);

                asset.Status = AssetStatus.Disposed;
                asset.DisposalDate = disposalDate;
                asset.DisposalProceeds = proceeds;
                asset.CurrentNbv = 0m;
                asset.AccumulatedDepreciation = 0m;
                await _db.SaveChangesAsync(token);
                return asset;
            }, ct);
        }

        /// <summary>
        /// IAS 16 revaluation accounting: increases are recognised in OCI; decreases first reverse
        /// the asset's accumulated revaluation surplus and recognise any excess in profit or loss.
        /// A configured same-company expense account is mandatory for the excess loss.
        /// </summary>
        public Task<AssetRevaluation> RevalueAsync(Guid companyId, Guid assetId, DateTime revaluationDate,
            decimal fairValue, string? valuerName, CancellationToken ct = default)
        {
            if (revaluationDate == default || fairValue < 0m)
                throw new InvalidOperationException("A valid revaluation date and non-negative fair value are required.");

            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"fixed-assets:asset:{companyId:N}:{assetId:N}", token);
                var asset = await _db.FixedAssets.Include(a => a.Category)
                    .FirstOrDefaultAsync(a => a.Id == assetId && a.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Asset not found.");
                if (asset.Status != AssetStatus.Active)
                    throw new InvalidOperationException("Cannot revalue a disposed asset.");
                if (revaluationDate.Date < asset.AcquisitionDate.Date)
                    throw new InvalidOperationException("The revaluation date cannot precede the asset acquisition date.");
                if (asset.CumulativeRevaluationSurplus < 0m)
                    throw new InvalidOperationException("The asset has an invalid negative accumulated revaluation surplus; reconcile its revaluation history before proceeding.");
                var category = asset.Category
                    ?? throw new InvalidOperationException("The asset category is missing.");
                if (category.CompanyId != companyId)
                    throw new InvalidOperationException("The asset category does not belong to this company.");
                if (_db.CurrentCompanyId != companyId)
                    throw new InvalidOperationException("The active company context does not match the fixed-asset company.");
                var functionalCurrency = await _db.Companies.IgnoreQueryFilters().Where(x => x.Id == companyId)
                    .Select(x => x.FunctionalCurrency).FirstOrDefaultAsync(token);
                if (string.IsNullOrWhiteSpace(functionalCurrency))
                    throw new InvalidOperationException("Company functional currency is not configured.");

                var nbvBefore = asset.CurrentNbv;
                var surplus = fairValue - nbvBefore;
                if ((surplus > 0m || (surplus < 0m && asset.CumulativeRevaluationSurplus > 0m)) &&
                    !category.RevaluationSurplusEquityAccountId.HasValue)
                    throw new InvalidOperationException($"Asset category '{category.Name}' requires a Revaluation Surplus equity account for this revaluation treatment.");
                if (surplus > 0m)
                {
                    var postedImpairmentJournalIds = _db.ImpairmentAssessments
                        .Where(a => a.CompanyId == companyId && a.FixedAssetId == assetId &&
                            a.Status == "Posted" && a.JournalEntryId.HasValue)
                        .Select(a => a.JournalEntryId!.Value);
                    if (await _db.JournalEntries.AnyAsync(j => postedImpairmentJournalIds.Contains(j.Id) &&
                        j.CompanyId == companyId && j.Status == JournalStatus.Posted, token))
                        throw new InvalidOperationException("An upward revaluation after a posted impairment requires the separately approved IAS 16 profit-or-loss reversal allocation; an OCI-only posting is blocked until that treatment is implemented.");
                }
                JournalEntry? journal = null;
                if (surplus != 0m)
                {
                    var lines = new List<GlLineRequest>();
                    if (surplus > 0m)
                    {
                        lines.Add(new GlLineRequest(category.AssetAccountId, surplus, 0m, functionalCurrency, 1m,
                            null, "Revaluation increase"));
                        lines.Add(new GlLineRequest(category.RevaluationSurplusEquityAccountId.Value, 0m, surplus,
                            functionalCurrency, 1m, null, "Revaluation surplus (OCI)"));
                        asset.CumulativeRevaluationSurplus += surplus;
                    }
                    else
                    {
                        var decrease = -surplus;
                        var surplusReversal = Math.Min(asset.CumulativeRevaluationSurplus, decrease);
                        var profitOrLoss = decrease - surplusReversal;
                        if (surplusReversal > 0m)
                        {
                            lines.Add(new GlLineRequest(category.RevaluationSurplusEquityAccountId.Value,
                                surplusReversal, 0m, functionalCurrency, 1m, null,
                                "Reversal of prior revaluation surplus (OCI)"));
                            lines.Add(new GlLineRequest(category.AssetAccountId, 0m, surplusReversal,
                                functionalCurrency, 1m, null, "Revaluation decrease against prior surplus"));
                            asset.CumulativeRevaluationSurplus -= surplusReversal;
                        }
                        if (profitOrLoss > 0m)
                        {
                            const string settingKey = "fixed-assets.accounting.revaluationLossExpenseAccountId";
                            var setting = await _db.CompanySettings.FirstOrDefaultAsync(
                                x => x.CompanyId == companyId && x.Key == settingKey, token);
                            if (setting == null || !Guid.TryParse(setting.Value, out var lossAccountId))
                                throw new InvalidOperationException("Configure the fixed-asset revaluation loss Expense account before recognising a decrease beyond the remaining revaluation surplus.");
                            if (!await _db.GlAccounts.AnyAsync(a => a.Id == lossAccountId &&
                                a.CompanyId == companyId && a.IsActive && a.IsPostable &&
                                a.Type == GlAccountType.Expense, token))
                                throw new InvalidOperationException("The configured revaluation loss account must be an active, postable Expense account in this company.");
                            lines.Add(new GlLineRequest(lossAccountId, profitOrLoss, 0m,
                                functionalCurrency, 1m, null, "Revaluation decrease recognised in profit or loss"));
                            lines.Add(new GlLineRequest(category.AssetAccountId, 0m, profitOrLoss,
                                functionalCurrency, 1m, null, "Revaluation decrease recognised in profit or loss"));
                        }
                    }

                    journal = await _gl.PostAsync(companyId, revaluationDate, JournalSource.Assets,
                        $"Revaluation of {asset.AssetNo}", asset.AssetNo, lines, token);
                }

                asset.CurrentNbv = fairValue;
                var revaluation = new AssetRevaluation
                {
                    CompanyId = companyId,
                    FixedAssetId = assetId,
                    RevaluationDate = revaluationDate,
                    NbvBeforeRevaluation = nbvBefore,
                    FairValue = fairValue,
                    SurplusAmount = surplus,
                    JournalEntryId = journal?.Id,
                    ValuerName = valuerName
                };
                _db.AssetRevaluations.Add(revaluation);
                await _db.SaveChangesAsync(token);
                return revaluation;
            }, ct);
        }

    }
}
