using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services
{
    public record FixedAssetAccountReconciliation(
        Guid GlAccountId, string AccountCode, string AccountName, string AccountRoles,
        string Categories, decimal ExpectedBalance, decimal ActualBalance, decimal Variance);

    public record FixedAssetSubledgerReconciliation(
        DateTime AsOfDate, int ActiveAssetCount, decimal AcquisitionCost, decimal NetRevaluation,
        decimal AccumulatedDepreciation, decimal NetBookValue, decimal ExpectedNetBookValue,
        decimal GlNetBookValue, decimal NetBookValueVariance, bool Reconciled,
        IReadOnlyList<FixedAssetAccountReconciliation> Accounts, IReadOnlyList<string> Exceptions);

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
                await _db.AcquireTransactionLockAsync($"fixed-assets:register:{companyId:N}", token);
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
                await _db.AcquireTransactionLockAsync($"fixed-assets:register:{companyId:N}", token);
                if (await _db.DepreciationEntries.AnyAsync(d => d.CompanyId == companyId &&
                    d.PeriodDate.Year == periodDate.Year && d.PeriodDate.Month == periodDate.Month, token))
                    throw new InvalidOperationException($"Depreciation has already been posted for {periodDate:yyyy-MM}. Use a controlled correction or reversal.");

                if (_db.CurrentCompanyId != companyId)
                    throw new InvalidOperationException("The active company context does not match the fixed-asset company.");
                var functionalCurrency = await _db.Companies.IgnoreQueryFilters().Where(x => x.Id == companyId)
                    .Select(x => x.FunctionalCurrency).FirstOrDefaultAsync(token);
                if (string.IsNullOrWhiteSpace(functionalCurrency))
                    throw new InvalidOperationException("Company functional currency is not configured.");
                var activeAssetIds = await _db.FixedAssets
                    .Where(a => a.CompanyId == companyId && a.Status == AssetStatus.Active)
                    .OrderBy(a => a.Id).Select(a => a.Id).ToListAsync(token);
                foreach (var activeAssetId in activeAssetIds)
                    await _db.AcquireTransactionLockAsync($"fixed-assets:asset:{companyId:N}:{activeAssetId:N}", token);
                var assets = await _db.FixedAssets.Include(a => a.Category)
                    .Where(a => a.CompanyId == companyId && activeAssetIds.Contains(a.Id) && a.Status == AssetStatus.Active)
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
        /// Reconciles active asset cost and accumulated depreciation to posted GL account balances,
        /// and independently checks each asset's acquisition/revaluation/depreciation roll-forward.
        /// </summary>
        public async Task<FixedAssetSubledgerReconciliation> GetSubledgerReconciliationAsync(
            Guid companyId, CancellationToken ct = default)
        {
            const decimal tolerance = 0.01m;
            var categories = await _db.AssetCategories.Where(c => c.CompanyId == companyId)
                .OrderBy(c => c.Name).ToListAsync(ct);
            var assets = await _db.FixedAssets.Where(a => a.CompanyId == companyId &&
                a.Status == AssetStatus.Active).ToListAsync(ct);
            var assetIds = assets.Select(a => a.Id).ToArray();
            var revaluations = assetIds.Length == 0 ? new List<AssetRevaluation>() :
                await _db.AssetRevaluations.Where(r => r.CompanyId == companyId &&
                    assetIds.Contains(r.FixedAssetId)).ToListAsync(ct);
            var postedJournalIds = await _db.JournalEntries.Where(j => j.CompanyId == companyId &&
                j.Status == JournalStatus.Posted).Select(j => j.Id).ToArrayAsync(ct);
            var postedJournalSet = postedJournalIds.ToHashSet();
            var postedRevaluations = revaluations.Where(r => r.JournalEntryId.HasValue &&
                postedJournalSet.Contains(r.JournalEntryId.Value)).ToList();
            var revaluationByAsset = postedRevaluations.GroupBy(r => r.FixedAssetId)
                .ToDictionary(g => g.Key, g => g.Sum(r => r.SurplusAmount));
            var categoriesById = categories.ToDictionary(c => c.Id);
            var exceptions = new List<string>();
            var expectedByAccount = new Dictionary<Guid, (decimal Expected, HashSet<string> Roles, HashSet<string> Categories)>();

            void AddExpected(Guid accountId, decimal amount, string role, string categoryName)
            {
                if (accountId == Guid.Empty)
                {
                    exceptions.Add($"Asset category {categoryName} has an empty {role} account mapping.");
                    return;
                }
                if (!expectedByAccount.TryGetValue(accountId, out var current))
                    current = (0m, new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));
                current.Expected += amount;
                current.Roles.Add(role);
                current.Categories.Add(categoryName);
                expectedByAccount[accountId] = current;
            }

            foreach (var category in categories)
            {
                var categoryAssets = assets.Where(a => a.CategoryId == category.Id).ToList();
                var categoryRevaluation = categoryAssets.Sum(a =>
                    revaluationByAsset.TryGetValue(a.Id, out var value) ? value : 0m);
                AddExpected(category.AssetAccountId,
                    categoryAssets.Sum(a => a.AcquisitionCost) + categoryRevaluation,
                    "Asset cost and revaluation", category.Name);
                AddExpected(category.AccumulatedDepreciationAccountId,
                    -categoryAssets.Sum(a => a.AccumulatedDepreciation),
                    "Accumulated depreciation and impairment", category.Name);
            }

            foreach (var asset in assets.Where(a => !categoriesById.ContainsKey(a.CategoryId)))
                exceptions.Add($"Active asset {asset.AssetNo} has no same-company asset category.");

            foreach (var revaluation in revaluations.Where(r => r.SurplusAmount != 0m &&
                (!r.JournalEntryId.HasValue || !postedJournalSet.Contains(r.JournalEntryId.Value))))
                exceptions.Add($"Asset revaluation {revaluation.Id} has no active posted GL journal.");

            var accountIds = expectedByAccount.Keys.ToArray();
            var actualBalances = accountIds.Length == 0 ? new Dictionary<Guid, decimal>() :
                await _db.JournalLines.Where(l => accountIds.Contains(l.GlAccountId) &&
                    postedJournalIds.Contains(l.JournalEntryId))
                    .GroupBy(l => l.GlAccountId)
                    .Select(g => new { AccountId = g.Key, Balance = g.Sum(l => l.BaseDebit - l.BaseCredit) })
                    .ToDictionaryAsync(x => x.AccountId, x => x.Balance, ct);
            var glAccounts = accountIds.Length == 0 ? new List<GlAccount>() :
                await _db.GlAccounts.Where(a => a.CompanyId == companyId && accountIds.Contains(a.Id)).ToListAsync(ct);
            var glById = glAccounts.ToDictionary(a => a.Id);
            var accountRows = new List<FixedAssetAccountReconciliation>();
            foreach (var entry in expectedByAccount.OrderBy(x => x.Key))
            {
                if (!glById.TryGetValue(entry.Key, out var account))
                {
                    exceptions.Add($"Fixed-asset GL mapping {entry.Key} does not resolve to an account in this company.");
                    accountRows.Add(new FixedAssetAccountReconciliation(entry.Key, "?", "Missing GL account",
                        string.Join(", ", entry.Value.Roles.OrderBy(x => x)),
                        string.Join(", ", entry.Value.Categories.OrderBy(x => x)),
                        entry.Value.Expected, 0m, -entry.Value.Expected));
                    continue;
                }
                var actual = actualBalances.TryGetValue(entry.Key, out var balance) ? balance : 0m;
                var variance = actual - entry.Value.Expected;
                accountRows.Add(new FixedAssetAccountReconciliation(account.Id, account.Code, account.Name,
                    string.Join(", ", entry.Value.Roles.OrderBy(x => x)),
                    string.Join(", ", entry.Value.Categories.OrderBy(x => x)),
                    entry.Value.Expected, actual, variance));
                if (Math.Abs(variance) > tolerance)
                    exceptions.Add($"GL account {account.Code} ({account.Name}) differs from its fixed-asset subledger by {variance:N2}.");
            }

            foreach (var asset in assets)
            {
                var revaluation = revaluationByAsset.TryGetValue(asset.Id, out var amount) ? amount : 0m;
                var expectedNbv = asset.AcquisitionCost + revaluation - asset.AccumulatedDepreciation;
                if (Math.Abs(asset.CurrentNbv - expectedNbv) > tolerance)
                    exceptions.Add($"Asset {asset.AssetNo} net book value does not reconcile: register {asset.CurrentNbv:N2}, roll-forward {expectedNbv:N2}.");
            }

            var acquisitionCost = assets.Sum(a => a.AcquisitionCost);
            var netRevaluation = postedRevaluations.Sum(r => r.SurplusAmount);
            var accumulatedDepreciation = assets.Sum(a => a.AccumulatedDepreciation);
            var netBookValue = assets.Sum(a => a.CurrentNbv);
            var expectedNetBookValue = acquisitionCost + netRevaluation - accumulatedDepreciation;
            var glNetBookValue = accountRows.Sum(a => a.ActualBalance);
            var netBookValueVariance = glNetBookValue - netBookValue;
            if (Math.Abs(netBookValue - expectedNetBookValue) > tolerance)
                exceptions.Add($"Fixed-asset register NBV differs from its acquisition/revaluation/depreciation roll-forward by {netBookValue - expectedNetBookValue:N2}.");
            if (Math.Abs(netBookValueVariance) > tolerance)
                exceptions.Add($"Fixed-asset GL net balance differs from the register NBV by {netBookValueVariance:N2}.");

            var orderedExceptions = exceptions.Distinct(StringComparer.Ordinal)
                .OrderBy(x => x, StringComparer.Ordinal).ToArray();
            return new FixedAssetSubledgerReconciliation(DateTime.UtcNow.Date, assets.Count,
                acquisitionCost, netRevaluation, accumulatedDepreciation, netBookValue,
                expectedNetBookValue, glNetBookValue, netBookValueVariance,
                orderedExceptions.Length == 0, accountRows, orderedExceptions);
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
