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
                if (!await _db.AssetCategories.AnyAsync(c => c.Id == categoryId && c.CompanyId == companyId, token))
                    throw new InvalidOperationException("The asset category does not belong to this company.");
                if (costCentreId.HasValue && !await _db.CostCentres.AnyAsync(c =>
                    c.Id == costCentreId.Value && c.CompanyId == companyId, token))
                    throw new InvalidOperationException("The cost centre does not belong to this company.");
                if (parentAssetId.HasValue)
                {
                    var parent = await _db.FixedAssets.FirstOrDefaultAsync(a =>
                        a.Id == parentAssetId.Value && a.CompanyId == companyId && a.Status == AssetStatus.Active, token);
                    if (parent == null)
                        throw new InvalidOperationException("A component parent must be an active fixed asset in this company.");
                    if (acquisitionDate.Date < parent.AcquisitionDate.Date)
                        throw new InvalidOperationException("A component acquisition date cannot precede its parent asset.");
                }
                var normalizedTag = string.IsNullOrWhiteSpace(assetTagValue) ? null : assetTagValue.Trim();
                if (normalizedTag != null)
                {
                    await _db.AcquireTransactionLockAsync($"fixed-asset:tag:{companyId:N}:{normalizedTag.ToUpperInvariant()}", token);
                    if (await _db.FixedAssets.AnyAsync(a => a.CompanyId == companyId && a.AssetTagValue != null &&
                        a.AssetTagValue.ToUpper() == normalizedTag.ToUpper(), token))
                        throw new InvalidOperationException("The asset tag value already exists in this company.");
                }
                if (await _db.FixedAssets.AnyAsync(a => a.CompanyId == companyId && a.AssetNo == assetNo.Trim(), token))
                    throw new InvalidOperationException("The asset number already exists in this company.");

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
                    AssetTagValue = normalizedTag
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

        /// <summary>IAS 16 revaluation model: restates an asset to fair value. An increase is
        /// recognised in Other Comprehensive Income (Revaluation Surplus equity account); this
        /// implementation does not yet handle the reversal-through-P&amp;L case for a decrease below
        /// a prior surplus (a refinement for a future pass -- flagged here rather than silently
        /// mishandled) and simply posts the OCI side for any surplus amount, positive or negative.</summary>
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
                var category = asset.Category
                    ?? throw new InvalidOperationException("The asset category is missing.");
                if (category.CompanyId != companyId)
                    throw new InvalidOperationException("The asset category does not belong to this company.");
                if (!category.RevaluationSurplusEquityAccountId.HasValue)
                    throw new InvalidOperationException($"Asset category '{category.Name}' has no Revaluation Surplus equity account configured.");
                if (_db.CurrentCompanyId != companyId)
                    throw new InvalidOperationException("The active company context does not match the fixed-asset company.");
                var functionalCurrency = await _db.Companies.IgnoreQueryFilters().Where(x => x.Id == companyId)
                    .Select(x => x.FunctionalCurrency).FirstOrDefaultAsync(token);
                if (string.IsNullOrWhiteSpace(functionalCurrency))
                    throw new InvalidOperationException("Company functional currency is not configured.");

                // Reconstruct the asset-specific reserve and un-reversed P&L loss from the immutable
                // revaluation history. Older records store the full fair-value movement; replaying
                // them in order derives the reserve actually available for OCI reversals.
                var history = await _db.AssetRevaluations.Where(x => x.CompanyId == companyId &&
                    x.FixedAssetId == assetId).OrderBy(x => x.RevaluationDate).ThenBy(x => x.CreatedAt)
                    .ToListAsync(token);
                var reserveBalance = history.Count == 0 ? asset.CumulativeRevaluationSurplus : 0m;
                var pnlLossBalance = 0m;
                var historicalJournalIds = history.Where(x => x.JournalEntryId.HasValue)
                    .Select(x => x.JournalEntryId!.Value).Distinct().ToList();
                if (historicalJournalIds.Count > 0)
                {
                    var historicalJournals = await _db.JournalEntries.Include(x => x.Lines)
                        .Where(x => x.CompanyId == companyId && historicalJournalIds.Contains(x.Id))
                        .ToListAsync(token);
                    if (historicalJournals.Count != historicalJournalIds.Count)
                        throw new InvalidOperationException("A historical asset revaluation references a missing or inaccessible journal.");
                    var accountTypes = await _db.GlAccounts.Where(x => x.CompanyId == companyId &&
                        (x.Type == GlAccountType.Expense || x.Type == GlAccountType.Equity))
                        .Select(x => new { x.Id, x.Type }).ToListAsync(token);
                    var expenseAccountIds = accountTypes.Where(x => x.Type == GlAccountType.Expense).Select(x => x.Id).ToHashSet();
                    var equityAccountIds = accountTypes.Where(x => x.Type == GlAccountType.Equity).Select(x => x.Id).ToHashSet();
                    foreach (var historicalJournal in historicalJournals)
                    {
                        reserveBalance += historicalJournal.Lines
                            .Where(x => equityAccountIds.Contains(x.GlAccountId))
                            .Sum(x => x.BaseCredit - x.BaseDebit);
                        pnlLossBalance += historicalJournal.Lines
                            .Where(x => expenseAccountIds.Contains(x.GlAccountId))
                            .Sum(x => x.BaseDebit - x.BaseCredit);
                    }
                }
                // Legacy records without a journal can occur in migrated/imported asset registers.
                reserveBalance += history.Where(x => !x.JournalEntryId.HasValue).Sum(x => x.SurplusAmount);
                var legacyDeficit = Math.Max(0m, -reserveBalance);
                if (legacyDeficit > 0m)
                {
                    // The former implementation could drive the OCI reserve below zero. Reclassify
                    // that historical excess to P&L before applying the new revaluation movement.
                    reserveBalance = 0m;
                    pnlLossBalance += legacyDeficit;
                }
                pnlLossBalance = Math.Max(0m, pnlLossBalance);

                var nbvBefore = asset.CurrentNbv;
                var movement = fairValue - nbvBefore;
                var ociIncrease = 0m;
                var ociDecrease = 0m;
                var pnlLoss = 0m;
                var pnlLossReversal = 0m;
                if (movement > 0m)
                {
                    pnlLossReversal = Math.Min(movement, pnlLossBalance);
                    ociIncrease = movement - pnlLossReversal;
                }
                else if (movement < 0m)
                {
                    var decrease = -movement;
                    ociDecrease = Math.Min(decrease, reserveBalance);
                    pnlLoss = decrease - ociDecrease;
                }

                Guid? pnlAccountId = null;
                if (legacyDeficit > 0m || pnlLoss > 0m || pnlLossReversal > 0m)
                {
                    var configured = await _db.CompanySettings.Where(x => x.CompanyId == companyId &&
                        x.Key == "fixed-assets.revaluationLossExpenseAccountId")
                        .Select(x => x.Value).FirstOrDefaultAsync(token);
                    if (!Guid.TryParse(configured, out var accountId))
                        throw new InvalidOperationException("Configure the fixed-assets revaluation loss/reversal expense account before posting a revaluation movement that affects profit or loss.");
                    var pnlAccount = await _db.GlAccounts.FirstOrDefaultAsync(x => x.Id == accountId &&
                        x.CompanyId == companyId && x.IsActive && x.IsPostable && x.Type == GlAccountType.Expense, token);
                    if (pnlAccount == null)
                        throw new InvalidOperationException("The fixed-assets revaluation loss/reversal mapping must reference an active, postable same-company Expense account.");
                    pnlAccountId = pnlAccount.Id;
                }

                JournalEntry? journal = null;
                if (movement != 0m || legacyDeficit > 0m)
                {
                    var lines = new List<GlLineRequest>();
                    if (movement > 0m)
                        lines.Add(new GlLineRequest(category.AssetAccountId, movement, 0m, functionalCurrency, 1m, null, "Revaluation increase"));
                    else if (movement < 0m)
                        lines.Add(new GlLineRequest(category.AssetAccountId, 0m, -movement, functionalCurrency, 1m, null, "Revaluation decrease"));

                    var reserveCredit = legacyDeficit + ociIncrease;
                    if (reserveCredit > 0m)
                        lines.Add(new GlLineRequest(category.RevaluationSurplusEquityAccountId.Value, 0m, reserveCredit,
                            functionalCurrency, 1m, null, legacyDeficit > 0m
                                ? "Reclassify historical negative revaluation reserve and record OCI surplus"
                                : "Revaluation surplus (OCI)"));
                    if (ociDecrease > 0m)
                        lines.Add(new GlLineRequest(category.RevaluationSurplusEquityAccountId.Value, ociDecrease, 0m,
                            functionalCurrency, 1m, null, "Revaluation decrease against prior surplus (OCI)"));

                    var netExpense = legacyDeficit + pnlLoss - pnlLossReversal;
                    if (netExpense > 0m)
                        lines.Add(new GlLineRequest(pnlAccountId!.Value, netExpense, 0m,
                            functionalCurrency, 1m, null, "Revaluation loss / correction recognised in profit or loss"));
                    else if (netExpense < 0m)
                        lines.Add(new GlLineRequest(pnlAccountId!.Value, 0m, -netExpense,
                            functionalCurrency, 1m, null, "Reversal of prior revaluation loss in profit or loss"));

                    journal = await _gl.PostAsync(companyId, revaluationDate, JournalSource.Assets,
                        $"Revaluation of {asset.AssetNo}", asset.AssetNo, lines, token);
                }

                asset.CurrentNbv = fairValue;
                asset.CumulativeRevaluationSurplus = reserveBalance + ociIncrease - ociDecrease;
                var revaluation = new AssetRevaluation
                {
                    CompanyId = companyId,
                    FixedAssetId = assetId,
                    RevaluationDate = revaluationDate,
                    NbvBeforeRevaluation = nbvBefore,
                    FairValue = fairValue,
                    SurplusAmount = movement,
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
