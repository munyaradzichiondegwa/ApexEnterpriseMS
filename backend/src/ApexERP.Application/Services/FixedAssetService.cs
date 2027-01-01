using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services
{
    public record AssetComponentAllocationRequest(Guid ComponentAssetId, decimal AllocatedCost);
    public record FixedAssetLifecycleReconciliationRow(Guid AssetId, string AssetNo, AssetStatus Status,
        decimal AcquisitionCost, decimal AccumulatedDepreciation, decimal CurrentNbv,
        int DepreciationCount, int RevaluationCount, int ImpairmentCount, int ComponentAllocationCount,
        bool JournalEvidenceComplete, bool DisposalEvidenceComplete, bool ChronologyValid,
        IReadOnlyList<string> Exceptions);
    public record FixedAssetControlAccountReconciliation(Guid AccountId, string AccountCode, string AccountName,
        string AccountRole, decimal SubledgerBalance, decimal LedgerBalance, decimal Difference,
        bool Reconciled, string? Exception);
    public record FixedAssetLifecycleReconciliation(Guid CompanyId, int AssetCount, int ExceptionCount,
        bool Reconciled, IReadOnlyList<FixedAssetLifecycleReconciliationRow> Rows,
        IReadOnlyList<FixedAssetControlAccountReconciliation> ControlAccounts);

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

        public Task<Guid> PrepareComponentCostAllocationAsync(Guid companyId, Guid parentAssetId,
            DateTime allocationDate, string reason, IEnumerable<AssetComponentAllocationRequest> requestedAllocations,
            Guid preparedBy, CancellationToken ct = default)
        {
            var requests = requestedAllocations?.ToList()
                ?? throw new ArgumentNullException(nameof(requestedAllocations));
            if (allocationDate == default || string.IsNullOrWhiteSpace(reason) || preparedBy == Guid.Empty ||
                requests.Count == 0 || requests.Any(x => x.ComponentAssetId == Guid.Empty || x.AllocatedCost <= 0m) ||
                requests.Select(x => x.ComponentAssetId).Distinct().Count() != requests.Count)
                throw new InvalidOperationException("A valid date, reason, preparer and unique positive component allocations are required.");

            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync("fixed-asset-component-allocation:" +
                    companyId.ToString("N") + ":" + parentAssetId.ToString("N"), token);
                // Share the asset lifecycle locks with depreciation, revaluation, impairment
                // and disposal. Stable ordering avoids deadlocks for multi-component batches.
                foreach (var assetId in requests.Select(x => x.ComponentAssetId).Append(parentAssetId)
                    .Distinct().OrderBy(x => x))
                    await _db.AcquireTransactionLockAsync(
                        $"fixed-assets:asset:{companyId:N}:{assetId:N}", token);
                if (await _db.FixedAssetComponentAllocations.AnyAsync(x =>
                    x.CompanyId == companyId && x.ParentAssetId == parentAssetId && x.Status == "Draft", token))
                    throw new InvalidOperationException("This parent asset already has an open component allocation batch.");

                var parent = await _db.FixedAssets.Include(x => x.Category).FirstOrDefaultAsync(x =>
                    x.Id == parentAssetId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("The parent asset does not belong to this company.");
                if (parent.Status != AssetStatus.Active || parent.ParentAssetId.HasValue)
                    throw new InvalidOperationException("Only an active top-level asset can transfer acquisition cost to its components.");
                if (allocationDate.Date < parent.AcquisitionDate.Date)
                    throw new InvalidOperationException("A component cost allocation cannot precede the parent asset acquisition date.");
                var totalCost = requests.Sum(x => x.AllocatedCost);
                if (parent.AcquisitionCost <= 0m || parent.CurrentNbv < 0m || parent.ResidualValue < 0m ||
                    totalCost <= 0m || parent.AcquisitionCost - totalCost < parent.ResidualValue)
                    throw new InvalidOperationException("The requested component cost exceeds the parent's remaining depreciable cost or carrying amount.");

                var componentIds = requests.Select(x => x.ComponentAssetId).ToList();
                var components = await _db.FixedAssets.Include(x => x.Category)
                    .Where(x => x.CompanyId == companyId && componentIds.Contains(x.Id)).ToListAsync(token);
                if (components.Count != requests.Count || components.Any(x =>
                    x.Status != AssetStatus.Active || x.ParentAssetId != parentAssetId))
                    throw new InvalidOperationException("Every allocation target must be an active component of the selected parent asset.");
                foreach (var asset in components.Append(parent))
                {
                    var latestEventDate = await GetLatestAssetEventDateAsync(
                        companyId, asset.Id, asset.AcquisitionDate, token);
                    if (allocationDate.Date < latestEventDate.Date)
                        throw new InvalidOperationException("Component allocation cannot precede an existing depreciation, revaluation, impairment or component-transfer event for asset " + asset.AssetNo + ".");
                }

                var totalAccumulatedDepreciation = Math.Round(
                    parent.AccumulatedDepreciation * totalCost / parent.AcquisitionCost, 2,
                    MidpointRounding.AwayFromZero);
                if (totalAccumulatedDepreciation < 0m || totalAccumulatedDepreciation > parent.AccumulatedDepreciation)
                    throw new InvalidOperationException("The component allocation produces an invalid accumulated-depreciation transfer.");
                if (parent.CumulativeRevaluationSurplus < 0m)
                    throw new InvalidOperationException("The parent asset has an invalid negative cumulative revaluation surplus.");
                var totalRevaluationSurplus = Math.Round(
                    parent.CumulativeRevaluationSurplus * totalCost / parent.AcquisitionCost, 2,
                    MidpointRounding.AwayFromZero);
                var carryingValueToTransfer = totalCost - totalAccumulatedDepreciation + totalRevaluationSurplus;
                if (parent.CurrentNbv + 0.01m < carryingValueToTransfer ||
                    parent.CurrentNbv - carryingValueToTransfer < parent.ResidualValue - 0.01m)
                    throw new InvalidOperationException("The parent's current carrying amount cannot support the requested transfer while preserving its residual value.");

                var batchId = Guid.NewGuid();
                var remainingAccumulatedDepreciation = totalAccumulatedDepreciation;
                var remainingRevaluationSurplus = totalRevaluationSurplus;
                var orderedRequests = requests.OrderBy(x => x.ComponentAssetId).ToList();
                for (var index = 0; index < orderedRequests.Count; index++)
                {
                    var request = orderedRequests[index];
                    var component = components.Single(x => x.Id == request.ComponentAssetId);
                    var allocatedAccumulatedDepreciation = index == orderedRequests.Count - 1
                        ? remainingAccumulatedDepreciation
                        : Math.Round(totalAccumulatedDepreciation * request.AllocatedCost / totalCost, 2,
                            MidpointRounding.AwayFromZero);
                    var allocatedRevaluationSurplus = index == orderedRequests.Count - 1
                        ? remainingRevaluationSurplus
                        : Math.Round(totalRevaluationSurplus * request.AllocatedCost / totalCost, 2,
                            MidpointRounding.AwayFromZero);
                    remainingAccumulatedDepreciation -= allocatedAccumulatedDepreciation;
                    remainingRevaluationSurplus -= allocatedRevaluationSurplus;
                    if (component.AccumulatedDepreciation + allocatedAccumulatedDepreciation >
                        component.AcquisitionCost + request.AllocatedCost - component.ResidualValue ||
                        component.CurrentNbv + request.AllocatedCost - allocatedAccumulatedDepreciation +
                        allocatedRevaluationSurplus < component.ResidualValue)
                        throw new InvalidOperationException("A component's allocated depreciation or revaluation-adjusted carrying value would breach its residual value.");
                    _db.FixedAssetComponentAllocations.Add(new FixedAssetComponentAllocation
                    {
                        CompanyId = companyId, BatchId = batchId, ParentAssetId = parentAssetId,
                        ComponentAssetId = component.Id, AllocatedCost = request.AllocatedCost,
                        AllocatedAccumulatedDepreciation = allocatedAccumulatedDepreciation,
                        AllocatedRevaluationSurplus = allocatedRevaluationSurplus,
                        AllocationDate = allocationDate, Reason = reason.Trim(), Status = "Draft",
                        PreparedBy = preparedBy, PreparedAt = DateTime.UtcNow
                    });
                }

                await _db.SaveChangesAsync(token);
                return batchId;
            }, ct);
        }

        public Task<IReadOnlyList<FixedAssetComponentAllocation>> PostComponentCostAllocationAsync(
            Guid companyId, Guid batchId, Guid postedBy, CancellationToken ct = default)
        {
            if (postedBy == Guid.Empty)
                throw new InvalidOperationException("An independent posting user is required.");
            return _db.InTransactionAsync<IReadOnlyList<FixedAssetComponentAllocation>>(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                var allocations = await _db.FixedAssetComponentAllocations.Where(x =>
                    x.CompanyId == companyId && x.BatchId == batchId).OrderBy(x => x.ComponentAssetId).ToListAsync(token);
                if (allocations.Count == 0 || allocations.Any(x => x.Status != "Draft"))
                    throw new InvalidOperationException("Only a complete, unposted component allocation batch can be posted.");
                var preparedBy = allocations[0].PreparedBy;
                if (allocations.Any(x => x.PreparedBy != preparedBy) || preparedBy == postedBy)
                    throw new InvalidOperationException("The component allocation preparer cannot post the batch.");
                var parentAssetId = allocations[0].ParentAssetId;
                if (allocations.Any(x => x.ParentAssetId != parentAssetId))
                    throw new InvalidOperationException("A component allocation batch cannot span multiple parent assets.");

                await _db.AcquireTransactionLockAsync("fixed-asset-component-allocation:" +
                    companyId.ToString("N") + ":" + parentAssetId.ToString("N"), token);
                foreach (var assetId in allocations.Select(x => x.ComponentAssetId).Append(parentAssetId)
                    .Distinct().OrderBy(x => x))
                    await _db.AcquireTransactionLockAsync(
                        $"fixed-assets:asset:{companyId:N}:{assetId:N}", token);

                // A competing poster may have loaded the same draft batch before waiting on
                // the parent lock. Refresh every row after acquiring the lifecycle locks so a waiter cannot
                // post stale Draft entities a second time.
                foreach (var allocation in allocations)
                    await _db.Entry(allocation).ReloadAsync(token);
                if (allocations.Any(x => _db.Entry(x).State == EntityState.Detached ||
                    x.CompanyId != companyId || x.BatchId != batchId || x.Status != "Draft"))
                    throw new InvalidOperationException("The component allocation batch was changed by another posting operation; reload it before retrying.");

                var parent = await _db.FixedAssets.Include(x => x.Category).FirstOrDefaultAsync(x =>
                    x.Id == parentAssetId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("The parent asset no longer exists in this company.");
                if (parent.Status != AssetStatus.Active || parent.ParentAssetId.HasValue)
                    throw new InvalidOperationException("The parent asset is no longer eligible for component allocation.");
                var totalCost = allocations.Sum(x => x.AllocatedCost);
                var totalAccumulatedDepreciation = allocations.Sum(x => x.AllocatedAccumulatedDepreciation);
                var totalRevaluationSurplus = allocations.Sum(x => x.AllocatedRevaluationSurplus);
                if (parent.AcquisitionCost <= 0m)
                    throw new InvalidOperationException("The parent asset has no remaining gross acquisition cost to allocate.");
                var expectedAccumulatedDepreciation = Math.Round(
                    parent.AccumulatedDepreciation * totalCost / parent.AcquisitionCost, 2,
                    MidpointRounding.AwayFromZero);
                var expectedRevaluationSurplus = Math.Round(
                    parent.CumulativeRevaluationSurplus * totalCost / parent.AcquisitionCost, 2,
                    MidpointRounding.AwayFromZero);
                if (Math.Abs(expectedAccumulatedDepreciation - totalAccumulatedDepreciation) > 0.01m ||
                    Math.Abs(expectedRevaluationSurplus - allocations.Sum(x => x.AllocatedRevaluationSurplus)) > 0.01m ||
                    parent.AcquisitionCost - totalCost < parent.ResidualValue ||
                    parent.CurrentNbv + 0.01m < totalCost - totalAccumulatedDepreciation + totalRevaluationSurplus ||
                    parent.CurrentNbv - (totalCost - totalAccumulatedDepreciation + totalRevaluationSurplus) <
                        parent.ResidualValue - 0.01m ||
                    parent.CumulativeRevaluationSurplus < totalRevaluationSurplus)
                    throw new InvalidOperationException("The parent asset's cost, depreciation or revaluation surplus changed after preparation; prepare a new allocation batch.");

                var componentIds = allocations.Select(x => x.ComponentAssetId).ToList();
                var components = await _db.FixedAssets.Include(x => x.Category)
                    .Where(x => x.CompanyId == companyId && componentIds.Contains(x.Id)).ToListAsync(token);
                if (components.Count != allocations.Count || components.Any(x =>
                    x.Status != AssetStatus.Active || x.ParentAssetId != parentAssetId))
                    throw new InvalidOperationException("Every allocation target must remain an active component of the parent asset.");
                var remainingDepreciation = totalAccumulatedDepreciation;
                var remainingSurplus = allocations.Sum(x => x.AllocatedRevaluationSurplus);
                foreach (var allocation in allocations)
                {
                    var expectedDepreciation = allocation == allocations[^1]
                        ? remainingDepreciation
                        : Math.Round(totalAccumulatedDepreciation * allocation.AllocatedCost / totalCost, 2,
                            MidpointRounding.AwayFromZero);
                    var expectedSurplus = allocation == allocations[^1]
                        ? remainingSurplus
                        : Math.Round(allocations.Sum(x => x.AllocatedRevaluationSurplus) *
                            allocation.AllocatedCost / totalCost, 2, MidpointRounding.AwayFromZero);
                    if (Math.Abs(expectedDepreciation - allocation.AllocatedAccumulatedDepreciation) > 0.01m ||
                        Math.Abs(expectedSurplus - allocation.AllocatedRevaluationSurplus) > 0.01m)
                        throw new InvalidOperationException("Component depreciation and revaluation-surplus allocations must follow the approved proportional allocation schedule.");
                    remainingDepreciation -= expectedDepreciation;
                    remainingSurplus -= expectedSurplus;
                    var component = components.Single(x => x.Id == allocation.ComponentAssetId);
                    if (component.CurrentNbv + allocation.AllocatedCost - allocation.AllocatedAccumulatedDepreciation +
                        allocation.AllocatedRevaluationSurplus < component.ResidualValue ||
                        component.AccumulatedDepreciation + allocation.AllocatedAccumulatedDepreciation >
                        component.AcquisitionCost + allocation.AllocatedCost - component.ResidualValue)
                        throw new InvalidOperationException("The component allocation would reduce carrying value below its residual value.");
                }

                var allocationDate = allocations[0].AllocationDate;
                if (allocations.Any(x => x.AllocationDate != allocationDate))
                    throw new InvalidOperationException("All component allocations in a batch must use one accounting date.");
                foreach (var asset in components.Append(parent))
                {
                    var latestAssetEvent = await GetLatestAssetEventDateAsync(
                        companyId, asset.Id, asset.AcquisitionDate, token);
                    if (allocationDate.Date < latestAssetEvent.Date)
                        throw new InvalidOperationException("Component allocation cannot be backdated before depreciation, revaluation or impairment for asset " + asset.AssetNo + ".");
                }

                if (_db.CurrentCompanyId != companyId)
                    throw new InvalidOperationException("The active company context does not match the component allocation company.");
                // Preserve the tenant boundary while allowing legacy tenantless companies to resolve.
                var company = await _db.Companies.IgnoreQueryFilters().FirstOrDefaultAsync(x =>
                    x.Id == companyId && x.TenantId == _db.CurrentTenantId, token)
                    ?? throw new InvalidOperationException("Company not found in the active tenant.");
                var glLines = new List<GlLineRequest>();
                foreach (var allocation in allocations)
                {
                    var component = components.Single(x => x.Id == allocation.ComponentAssetId);
                    glLines.Add(new GlLineRequest(component.Category!.AssetAccountId,
                        allocation.AllocatedCost + allocation.AllocatedRevaluationSurplus, 0m,
                        company.FunctionalCurrency, 1m, component.CostCentreId ?? parent.CostCentreId,
                        "Transfer acquisition cost and revaluation uplift to component " + component.AssetNo));
                }
                glLines.Add(new GlLineRequest(parent.Category!.AssetAccountId, 0m,
                    totalCost + totalRevaluationSurplus,
                    company.FunctionalCurrency, 1m, parent.CostCentreId,
                    "Transfer acquisition cost and revaluation uplift from parent " + parent.AssetNo));
                if (totalAccumulatedDepreciation > 0m)
                {
                    glLines.Add(new GlLineRequest(parent.Category.AccumulatedDepreciationAccountId,
                        totalAccumulatedDepreciation, 0m, company.FunctionalCurrency, 1m,
                        parent.CostCentreId, "Transfer parent accumulated depreciation"));
                    foreach (var allocation in allocations.Where(x => x.AllocatedAccumulatedDepreciation > 0m))
                    {
                        var component = components.Single(x => x.Id == allocation.ComponentAssetId);
                        glLines.Add(new GlLineRequest(component.Category!.AccumulatedDepreciationAccountId, 0m,
                            allocation.AllocatedAccumulatedDepreciation, company.FunctionalCurrency, 1m,
                            component.CostCentreId ?? parent.CostCentreId,
                            "Transfer accumulated depreciation to component " + component.AssetNo));
                    }
                }
                if (totalRevaluationSurplus > 0m)
                {
                    var parentEquityAccountId = parent.Category!.RevaluationSurplusEquityAccountId;
                    if (!parentEquityAccountId.HasValue || !await _db.GlAccounts.AnyAsync(x =>
                        x.CompanyId == companyId && x.Id == parentEquityAccountId.Value &&
                        x.IsActive && x.IsPostable && x.Type == GlAccountType.Equity, token))
                        throw new InvalidOperationException("The parent asset requires an active, postable revaluation-surplus Equity account before component allocation.");
                    glLines.Add(new GlLineRequest(parentEquityAccountId.Value, totalRevaluationSurplus, 0m,
                        company.FunctionalCurrency, 1m, parent.CostCentreId,
                        "Transfer parent revaluation surplus to component assets"));
                    foreach (var allocation in allocations.Where(x => x.AllocatedRevaluationSurplus > 0m))
                    {
                        var component = components.Single(x => x.Id == allocation.ComponentAssetId);
                        var componentEquityAccountId = component.Category!.RevaluationSurplusEquityAccountId;
                        if (!componentEquityAccountId.HasValue || !await _db.GlAccounts.AnyAsync(x =>
                            x.CompanyId == companyId && x.Id == componentEquityAccountId.Value &&
                            x.IsActive && x.IsPostable && x.Type == GlAccountType.Equity, token))
                            throw new InvalidOperationException("Every component category requires an active, postable revaluation-surplus Equity account.");
                        glLines.Add(new GlLineRequest(componentEquityAccountId.Value, 0m,
                            allocation.AllocatedRevaluationSurplus, company.FunctionalCurrency, 1m,
                            component.CostCentreId ?? parent.CostCentreId,
                            "Transfer revaluation surplus to component " + component.AssetNo));
                    }
                }

                var journal = await _gl.PostAsync(companyId, allocationDate, JournalSource.Assets,
                    "Fixed-asset component cost allocation " + batchId.ToString("N"),
                    "ASSET-COMPONENT-ALLOC-" + batchId.ToString("N"), glLines, token);

                parent.AcquisitionCost -= totalCost;
                parent.AccumulatedDepreciation -= totalAccumulatedDepreciation;
                parent.CurrentNbv -= totalCost - totalAccumulatedDepreciation + totalRevaluationSurplus;
                parent.CumulativeRevaluationSurplus -= totalRevaluationSurplus;
                foreach (var allocation in allocations)
                {
                    var component = components.Single(x => x.Id == allocation.ComponentAssetId);
                    component.AcquisitionCost += allocation.AllocatedCost;
                    component.AccumulatedDepreciation += allocation.AllocatedAccumulatedDepreciation;
                    component.CurrentNbv += allocation.AllocatedCost -
                        allocation.AllocatedAccumulatedDepreciation + allocation.AllocatedRevaluationSurplus;
                    component.CumulativeRevaluationSurplus += allocation.AllocatedRevaluationSurplus;
                    allocation.Status = "Posted";
                    allocation.PostedBy = postedBy;
                    allocation.PostedAt = DateTime.UtcNow;
                    allocation.JournalEntryId = journal.Id;
                }
                await _db.SaveChangesAsync(token);
                return allocations;
            }, ct);
        }

        public Task<FixedAsset> RegisterAssetAsync(Guid companyId, string assetNo, string name, Guid categoryId,
            DateTime acquisitionDate, decimal acquisitionCost, DepreciationMethod method, int usefulLifeMonths,
            decimal residualValue, Guid? costCentreId, CancellationToken ct = default,
            Guid? parentAssetId = null, Guid? acquisitionJournalLineId = null, string? assetTagValue = null,
            DateTime? availableForUseDate = null)
        {
            if (string.IsNullOrWhiteSpace(assetNo) || string.IsNullOrWhiteSpace(name))
                throw new InvalidOperationException("An asset number and name are required.");
            if (acquisitionDate == default || acquisitionCost <= 0m || usefulLifeMonths <= 0 ||
                residualValue < 0m || residualValue > acquisitionCost ||
                (availableForUseDate.HasValue && (availableForUseDate.Value == default || availableForUseDate.Value.Date < acquisitionDate.Date)))
                throw new InvalidOperationException("Asset acquisition date, cost, useful life and residual value are invalid.");
            if (!Enum.IsDefined(typeof(DepreciationMethod), method))
                throw new InvalidOperationException("A supported depreciation method is required.");

            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                // Serialize registration with disposal and component transfers. A parent
                // must not be disposed while a new active component is being registered.
                await _db.AcquireTransactionLockAsync($"fixed-assets:number:{companyId:N}:{assetNo.Trim()}", token);
                if (parentAssetId.HasValue)
                    await _db.AcquireTransactionLockAsync($"fixed-assets:asset:{companyId:N}:{parentAssetId.Value:N}", token);
                var category = await _db.AssetCategories.FirstOrDefaultAsync(c =>
                    c.Id == categoryId && c.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("The asset category does not belong to this company.");
                if (parentAssetId == Guid.Empty)
                    throw new InvalidOperationException("A component parent asset must be a valid identifier.");
                if (parentAssetId.HasValue && !await _db.FixedAssets.AnyAsync(a =>
                    a.Id == parentAssetId.Value && a.CompanyId == companyId && a.Status == AssetStatus.Active, token))
                    throw new InvalidOperationException("A component must reference an active parent asset in this company.");
                var normalizedTag = string.IsNullOrWhiteSpace(assetTagValue) ? null : assetTagValue.Trim();
                if (normalizedTag != null)
                {
                    if (normalizedTag.Length > 200)
                        throw new InvalidOperationException("An asset tag value cannot exceed 200 characters.");
                    await _db.AcquireTransactionLockAsync(
                        $"fixed-assets:tag:{companyId:N}:{normalizedTag.ToUpperInvariant()}", token);
                    if (await _db.FixedAssets.AnyAsync(a => a.CompanyId == companyId &&
                        a.AssetTagValue != null && a.AssetTagValue.ToUpper() == normalizedTag.ToUpper(), token))
                        throw new InvalidOperationException("The asset tag value already exists in this company.");
                }
                var requiredAccounts = await _db.GlAccounts.Where(a =>
                    a.CompanyId == companyId && a.IsActive && a.IsPostable &&
                    new[] { category.AssetAccountId, category.DepreciationExpenseAccountId,
                        category.AccumulatedDepreciationAccountId }.Contains(a.Id)).ToListAsync(token);
                if (requiredAccounts.Count != 3 ||
                    !requiredAccounts.Any(a => a.Id == category.AssetAccountId && a.Type == GlAccountType.Asset) ||
                    !requiredAccounts.Any(a => a.Id == category.DepreciationExpenseAccountId && a.Type == GlAccountType.Expense) ||
                    !requiredAccounts.Any(a => a.Id == category.AccumulatedDepreciationAccountId && a.Type == GlAccountType.Asset))
                    throw new InvalidOperationException("The asset category must have active, postable same-company Asset, Expense and accumulated-depreciation Asset accounts.");
                if (costCentreId.HasValue && !await _db.CostCentres.AnyAsync(c =>
                    c.Id == costCentreId.Value && c.CompanyId == companyId, token))
                    throw new InvalidOperationException("The cost centre does not belong to this company.");
                if (await _db.FixedAssets.AnyAsync(a => a.CompanyId == companyId && a.AssetNo == assetNo.Trim(), token))
                    throw new InvalidOperationException("The asset number already exists in this company.");

                if (acquisitionJournalLineId.HasValue)
                {
                    var sourceId = acquisitionJournalLineId.Value;
                    await _db.AcquireTransactionLockAsync($"fixed-assets:acquisition:{companyId:N}:{sourceId:N}", token);
                    var source = await (from line in _db.JournalLines
                        join journal in _db.JournalEntries on line.JournalEntryId equals journal.Id
                        where line.Id == sourceId && journal.CompanyId == companyId
                        select new { line.GlAccountId, line.Debit, line.Credit, line.Currency, line.ExchangeRate,
                            line.BaseDebit, line.BaseCredit, line.CostCentreId, line.FundCentreId, line.GrantId, line.ProjectId, line.Narrative, journal.Status, journal.ReversalOfId,
                            journal.EntryDate, journal.Source, journal.Reference, JournalId = journal.Id })
                        .SingleOrDefaultAsync(token);
                    if (source == null || source.Status != JournalStatus.Posted || source.ReversalOfId != null ||
                        source.Source is not (JournalSource.AP or JournalSource.Assets) ||
                        (source.Source == JournalSource.Assets &&
                            source.Reference != assetNo.Trim() && source.Reference != assetNo.Trim() + "-OPENING") ||
                        source.GlAccountId != category.AssetAccountId || source.Debit <= 0m ||
                        source.Credit != 0m || source.BaseCredit != 0m ||
                        source.BaseDebit != acquisitionCost || string.IsNullOrWhiteSpace(source.Currency) ||
                        source.ExchangeRate <= 0m || source.EntryDate.Date > acquisitionDate.Date)
                        throw new InvalidOperationException("Acquisition source must be a posted AP invoice or asset-specific opening journal debit in this company, matching the asset-cost account, functional-currency cost and acquisition date.");
                    if (source.Source == JournalSource.AP && !await HasApAcquisitionEvidenceAsync(companyId, source.JournalId, source.GlAccountId, source.CostCentreId, source.FundCentreId, source.GrantId, source.ProjectId, source.Narrative, source.Debit, source.Currency, source.ExchangeRate, source.EntryDate, source.Reference, token))
                        throw new InvalidOperationException("The acquisition debit does not match an exact posted AP invoice line population.");
                    await _db.AcquireTransactionLockAsync($"journal:{source.JournalId:N}", token);
                    if (!await _db.JournalEntries.AnyAsync(j => j.Id == source.JournalId && j.CompanyId == companyId && j.Status == JournalStatus.Posted, token) ||
                        await _db.JournalEntries.AnyAsync(j => j.CompanyId == companyId &&
                        j.ReversalOfId == source.JournalId, token))
                        throw new InvalidOperationException("The acquisition source journal has been reversed.");
                    if (await _db.FixedAssets.AnyAsync(a => a.CompanyId == companyId &&
                        a.AcquisitionJournalLineId == sourceId, token))
                        throw new InvalidOperationException("The acquisition source line is already linked to an asset.");
                }

                var asset = new FixedAsset
                {
                    CompanyId = companyId,
                    AssetNo = assetNo.Trim(),
                    Name = name.Trim(),
                    CategoryId = categoryId,
                    AcquisitionDate = acquisitionDate,
                    AvailableForUseDate = availableForUseDate ?? acquisitionDate,
                    AcquisitionCost = acquisitionCost,
                    DepreciationMethod = method,
                    UsefulLifeMonths = usefulLifeMonths,
                    ResidualValue = residualValue,
                    AccumulatedDepreciation = 0m,
                    CurrentNbv = acquisitionCost,
                    Status = AssetStatus.Active,
                    CostCentreId = costCentreId,
                    ParentAssetId = parentAssetId,
                    AcquisitionJournalLineId = acquisitionJournalLineId,
                    AssetTagValue = normalizedTag
                };
                _db.FixedAssets.Add(asset);
                await _db.SaveChangesAsync(token);
                return asset;
            }, ct);
        }

        /// <summary>Computes one period's depreciation charge for a single asset without persisting it.
        /// Straight-line allocates current depreciable carrying amount over remaining useful life;
        /// reducing-balance applies the double-declining rate to current NBV, floored at residual.</summary>
        public decimal CalculateMonthlyDepreciation(FixedAsset asset, int depreciationPeriodsElapsed = 0)
        {
            if (asset.UsefulLifeMonths <= 0 || depreciationPeriodsElapsed < 0 ||
                depreciationPeriodsElapsed >= asset.UsefulLifeMonths && asset.CurrentNbv > asset.ResidualValue)
                throw new InvalidOperationException($"Asset {asset.AssetNo} has an invalid useful life or elapsed depreciation period count.");
            if (!Enum.IsDefined(typeof(DepreciationMethod), asset.DepreciationMethod))
                throw new InvalidOperationException($"Asset {asset.AssetNo} has an unsupported depreciation method.");
            if (asset.AcquisitionDate == default || asset.ResidualValue < 0m ||
                asset.AcquisitionCost < 0m || asset.CurrentNbv < 0m || asset.CurrentNbv < asset.ResidualValue)
                throw new InvalidOperationException($"Asset {asset.AssetNo} has invalid carrying-value or acquisition data.");
            if (asset.Status != AssetStatus.Active || asset.CurrentNbv <= asset.ResidualValue) return 0m;

            // Under the IAS 16 cost model, straight-line depreciation allocates the
            // depreciable carrying amount over the remaining useful life. Using original
            // acquisition cost here ignores subsequent revaluations, impairments and
            // component transfers, and can materially under/overstate later charges.
            var remainingLife = asset.UsefulLifeMonths - depreciationPeriodsElapsed;
            decimal charge = asset.DepreciationMethod switch
            {
                DepreciationMethod.StraightLine =>
                    (asset.CurrentNbv - asset.ResidualValue) / remainingLife,
                DepreciationMethod.ReducingBalance => asset.CurrentNbv * (2m / asset.UsefulLifeMonths),
                _ => 0m
            };

            var maxAllowable = asset.CurrentNbv - asset.ResidualValue;
            return JournalValidator.Round(Math.Min(charge, maxAllowable));
        }

        /// <summary>Runs depreciation for every active asset for the given period and posts one
        /// consolidated journal per asset category (Dr Depreciation Expense, Cr Accumulated Depreciation).</summary>
        public Task<List<DepreciationEntry>> RunMonthlyDepreciationAsync(Guid companyId, DateTime periodDate, CancellationToken ct = default)
        {
            if (periodDate == default)
                throw new InvalidOperationException("A valid depreciation period date is required.");

            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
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
                    .Where(a => a.CompanyId == companyId && a.Status == AssetStatus.Active &&
                        (a.AvailableForUseDate ?? a.AcquisitionDate).Date <= periodDate.Date)
                    .OrderBy(a => a.CategoryId).ThenBy(a => a.AssetNo).ToListAsync(token);
                var costCentreIds = assets.Where(a => a.CostCentreId.HasValue)
                    .Select(a => a.CostCentreId!.Value).Distinct().ToList();
                if (costCentreIds.Count > 0 && await _db.CostCentres.CountAsync(c =>
                    c.CompanyId == companyId && costCentreIds.Contains(c.Id), token) != costCentreIds.Count)
                    throw new InvalidOperationException("Every depreciated asset cost centre must remain valid in this company.");
                var entries = new List<DepreciationEntry>();
                var assetIds = assets.Select(a => a.Id).ToList();
                var elapsedDepreciationPeriods = assetIds.Count == 0
                    ? new Dictionary<Guid, int>()
                    : await _db.DepreciationEntries
                        .Where(d => d.CompanyId == companyId && assetIds.Contains(d.FixedAssetId) &&
                            d.JournalEntryId.HasValue &&
                            _db.JournalEntries.Any(j => j.Id == d.JournalEntryId.Value &&
                                j.CompanyId == companyId && j.Source == JournalSource.Assets &&
                                j.Status == JournalStatus.Posted) &&
                            !_db.JournalEntries.Any(reversal => reversal.CompanyId == companyId &&
                                reversal.ReversalOfId == d.JournalEntryId.Value))
                        .GroupBy(d => d.FixedAssetId)
                        .Select(g => new { AssetId = g.Key, Count = g.Count() })
                        .ToDictionaryAsync(x => x.AssetId, x => x.Count, token);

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
                        var latestAssetEventDate = await GetLatestAssetEventDateAsync(
                            companyId, asset.Id, asset.AvailableForUseDate ?? asset.AcquisitionDate, token);
                        if (periodDate.Date < latestAssetEventDate.Date)
                            throw new InvalidOperationException($"Depreciation for asset {asset.AssetNo} cannot be backdated before its latest depreciation, revaluation, impairment, component-allocation or component-disposal event.");
                        var amount = CalculateMonthlyDepreciation(asset, elapsedDepreciationPeriods.GetValueOrDefault(asset.Id));
                        if (amount <= 0m) continue;
                        asset.AccumulatedDepreciation += amount;
                        asset.CurrentNbv -= amount;
                        categoryTotal += amount;
                        lineEntries.Add((asset, amount));
                    }

                    if (categoryTotal <= 0m) continue;
                    var depreciationLines = lineEntries.GroupBy(x => x.Asset.CostCentreId)
                        .SelectMany(costCentreGroup =>
                        {
                            var costCentreTotal = costCentreGroup.Sum(x => x.Amount);
                            return new[]
                            {
                                new GlLineRequest(category.DepreciationExpenseAccountId, costCentreTotal, 0,
                                    functionalCurrency, 1m, costCentreGroup.Key, "Depreciation expense"),
                                new GlLineRequest(category.AccumulatedDepreciationAccountId, 0, costCentreTotal,
                                    functionalCurrency, 1m, costCentreGroup.Key, "Accumulated depreciation")
                            };
                        }).ToList();
                    var journal = await _gl.PostAsync(companyId, periodDate, JournalSource.Assets,
                        $"Depreciation - {category.Name} - {periodDate:yyyy-MM}",
                        $"DEPR-{periodDate:yyyyMM}-{category.Id.ToString()[..8]}",
                        depreciationLines, token);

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
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync($"fixed-assets:asset:{companyId:N}:{assetId:N}", token);
                var asset = await _db.FixedAssets.Include(a => a.Category)
                    .FirstOrDefaultAsync(a => a.Id == assetId && a.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Asset not found.");
                if (asset.Status != AssetStatus.Active)
                    throw new InvalidOperationException("Asset is already disposed.");
                if (await _db.FixedAssets.AnyAsync(child => child.CompanyId == companyId &&
                    child.ParentAssetId == assetId && child.Status == AssetStatus.Active, token))
                    throw new InvalidOperationException("An asset with active components cannot be disposed; dispose or transfer every component through its controlled lifecycle first.");
                if (disposalDate.Date < asset.AcquisitionDate.Date)
                    throw new InvalidOperationException("The disposal date cannot precede the acquisition date.");
                var latestAssetEventDate = await GetLatestAssetEventDateAsync(
                    companyId, assetId, asset.AcquisitionDate, token);
                if (disposalDate.Date < latestAssetEventDate.Date)
                    throw new InvalidOperationException("The disposal date cannot precede the asset's latest depreciation, revaluation, impairment, component-allocation or component-disposal event.");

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
                var categoryAccounts = await _db.GlAccounts.Where(a =>
                    a.CompanyId == companyId &&
                    (a.Id == category.AssetAccountId || a.Id == category.AccumulatedDepreciationAccountId))
                    .ToDictionaryAsync(a => a.Id, token);
                if (categoryAccounts.Count != 2 ||
                    categoryAccounts[category.AssetAccountId].Type != GlAccountType.Asset ||
                    categoryAccounts[category.AssetAccountId].IsActive == false ||
                    categoryAccounts[category.AssetAccountId].IsPostable == false ||
                    categoryAccounts[category.AccumulatedDepreciationAccountId].Type != GlAccountType.Asset ||
                    categoryAccounts[category.AccumulatedDepreciationAccountId].IsActive == false ||
                    categoryAccounts[category.AccumulatedDepreciationAccountId].IsPostable == false)
                    throw new InvalidOperationException("Fixed-asset disposal requires active, postable same-company asset-cost and accumulated-depreciation control accounts.");
                var gainLoss = proceeds - asset.CurrentNbv;
                BankAccount? proceedsBankAccount = null;
                if (proceeds > 0m)
                {
                    var proceedsAccount = await _db.GlAccounts.FirstOrDefaultAsync(a =>
                        a.Id == bankOrReceivableAccountId && a.CompanyId == companyId &&
                        a.IsActive && a.IsPostable && a.Type == GlAccountType.Asset, token)
                        ?? throw new InvalidOperationException("Disposal proceeds require an active, postable same-company asset account.");
                    if (proceedsAccount.Id == category.AssetAccountId ||
                        proceedsAccount.Id == category.AccumulatedDepreciationAccountId)
                        throw new InvalidOperationException("Disposal proceeds cannot use the asset-cost or accumulated-depreciation control account.");
                    if (!string.Equals(proceedsAccount.Currency, functionalCurrency, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Asset disposal proceeds must use a functional-currency GL account.");
                    if (proceedsAccount.IsBankAccount)
                    {
                        var bankRegisters = await _db.BankAccounts.Where(x =>
                            x.CompanyId == companyId && x.GlAccountId == proceedsAccount.Id)
                            .OrderBy(x => x.Id).Take(2).ToListAsync(token);
                        if (bankRegisters.Count != 1)
                            throw new InvalidOperationException("Cash proceeds from an asset disposal require exactly one registered bank account mapped to the selected bank GL account.");
                        proceedsBankAccount = bankRegisters[0];
                        if (!string.Equals(proceedsAccount.Currency, functionalCurrency, StringComparison.OrdinalIgnoreCase) ||
                            !string.Equals(proceedsBankAccount.Currency, functionalCurrency, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("Asset disposal bank proceeds must use the company functional currency in both the GL and bank register.");
                    }
                }
                if (gainLoss != 0m)
                {
                    var expectedType = gainLoss > 0m ? GlAccountType.Income : GlAccountType.Expense;
                    if (!await _db.GlAccounts.AnyAsync(a => a.Id == gainLossOnDisposalAccountId &&
                        a.CompanyId == companyId && a.IsActive && a.IsPostable && a.Type == expectedType, token))
                        throw new InvalidOperationException("The disposal gain or loss account must be active, postable and of the appropriate type in this company.");
                }

                var glLines = new List<GlLineRequest>();
                if (asset.AccumulatedDepreciation > 0m)
                    glLines.Add(new GlLineRequest(category.AccumulatedDepreciationAccountId, asset.AccumulatedDepreciation, 0, functionalCurrency, 1m, asset.CostCentreId, "Clear accumulated depreciation"));
                if (proceeds > 0m)
                    glLines.Add(new GlLineRequest(bankOrReceivableAccountId, proceeds, 0, functionalCurrency, 1m,
                        asset.CostCentreId, "Disposal proceeds"));
                glLines.Add(new GlLineRequest(category.AssetAccountId, 0, asset.CurrentNbv + asset.AccumulatedDepreciation,
                    functionalCurrency, 1m, asset.CostCentreId, "Remove gross carrying amount"));

                if (gainLoss > 0m)
                    glLines.Add(new GlLineRequest(gainLossOnDisposalAccountId, 0, gainLoss, functionalCurrency, 1m, asset.CostCentreId, "Gain on disposal"));
                else if (gainLoss < 0m)
                    glLines.Add(new GlLineRequest(gainLossOnDisposalAccountId, -gainLoss, 0, functionalCurrency, 1m, asset.CostCentreId, "Loss on disposal"));

                var disposalJournal = await _gl.PostAsync(companyId, disposalDate, JournalSource.Assets,
                    $"Disposal of {asset.AssetNo}", asset.AssetNo, glLines, token);
                if (proceedsBankAccount != null)
                {
                    _db.BankTransactions.Add(new BankTransaction
                    {
                        CompanyId = companyId,
                        BankAccountId = proceedsBankAccount.Id,
                        TransactionDate = disposalDate.Date,
                        Description = $"Fixed asset disposal proceeds {asset.AssetNo}",
                        Debit = 0m,
                        Credit = proceeds,
                        Reference = asset.AssetNo,
                        IsReconciled = false,
                        JournalEntryId = disposalJournal.Id
                    });
                }

                asset.Status = AssetStatus.Disposed;
                asset.DisposalJournalEntryId = disposalJournal.Id;
                asset.DisposalDate = disposalDate;
                asset.DisposalProceeds = proceeds;
                asset.CurrentNbv = 0m;
                asset.AccumulatedDepreciation = 0m;
                await _db.SaveChangesAsync(token);
                return asset;
            }, ct);
        }

        /// <summary>
        /// Applies IAS 16 revaluation movements using the asset-specific reserve and the
        /// un-reversed revaluation losses recognised in profit or loss. Posted history is
        /// replayed so a later increase reverses prior P&amp;L losses before creating OCI.
        /// </summary>
        public Task<AssetRevaluation> RevalueAsync(Guid companyId, Guid assetId, DateTime revaluationDate,
            decimal fairValue, string? valuerName, CancellationToken ct = default)
        {
            if (revaluationDate == default || fairValue < 0m)
                throw new InvalidOperationException("A valid revaluation date and non-negative fair value are required.");

            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync($"fixed-assets:asset:{companyId:N}:{assetId:N}", token);
                var asset = await _db.FixedAssets.Include(a => a.Category)
                    .FirstOrDefaultAsync(a => a.Id == assetId && a.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Asset not found.");
                if (asset.Status != AssetStatus.Active)
                    throw new InvalidOperationException("Cannot revalue a disposed asset.");
                if (revaluationDate.Date < asset.AcquisitionDate.Date)
                    throw new InvalidOperationException("The revaluation date cannot precede acquisition.");
                var latestAssetEventDate = await GetLatestAssetEventDateAsync(
                    companyId, assetId, asset.AcquisitionDate, token);
                if (revaluationDate.Date < latestAssetEventDate.Date)
                    throw new InvalidOperationException("The revaluation date cannot precede the asset's latest depreciation, revaluation, impairment, component-allocation or component-disposal event.");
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

                // Reconstruct the remaining reserve and un-reversed P&L loss from immutable
                // posted revaluation journals. This also supports records imported without journals.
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
                    // Revaluation reserve and prior P&L loss are reconstructed from immutable
                    // posted evidence only. A Draft/Pending, wrong-source, wrong-asset or
                    // reversed journal must never influence the next measurement.
                    if (historicalJournals.Any(x => x.Status != JournalStatus.Posted ||
                        x.Source != JournalSource.Assets || x.Reference != asset.AssetNo ||
                        x.ReversalOfId.HasValue))
                        throw new InvalidOperationException("Historical asset revaluation evidence must reference posted, asset-specific, unreversed Assets journals.");
                    if (await _db.JournalEntries.AnyAsync(x => x.CompanyId == companyId &&
                        x.ReversalOfId.HasValue && historicalJournalIds.Contains(x.ReversalOfId.Value), token))
                        throw new InvalidOperationException("A historical asset revaluation journal has a direct reversal; reconcile or correct the revaluation history before posting another revaluation.");
                    var accountTypes = await _db.GlAccounts.Where(x => x.CompanyId == companyId &&
                        (x.Type == GlAccountType.Expense || x.Type == GlAccountType.Equity))
                        .Select(x => new { x.Id, x.Type }).ToListAsync(token);
                    var expenseAccountIds = accountTypes.Where(x => x.Type == GlAccountType.Expense)
                        .Select(x => x.Id).ToHashSet();
                    var equityAccountIds = accountTypes.Where(x => x.Type == GlAccountType.Equity)
                        .Select(x => x.Id).ToHashSet();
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
                reserveBalance += history.Where(x => !x.JournalEntryId.HasValue)
                    .Sum(x => x.SurplusAmount);
                var legacyDeficit = Math.Max(0m, -reserveBalance);
                if (legacyDeficit > 0m)
                {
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
                        x.Key == "fixed-assets.revaluationLossAccountId")
                        .Select(x => x.Value).FirstOrDefaultAsync(token);
                    if (!Guid.TryParse(configured, out var accountId))
                        throw new InvalidOperationException("Configure fixed-assets.revaluationLossAccountId with an active, postable same-company Expense account before posting a revaluation movement that affects profit or loss.");
                    var pnlAccount = await _db.GlAccounts.FirstOrDefaultAsync(x => x.Id == accountId &&
                        x.CompanyId == companyId && x.IsActive && x.IsPostable &&
                        x.Type == GlAccountType.Expense, token);
                    if (pnlAccount == null)
                        throw new InvalidOperationException("fixed-assets.revaluationLossAccountId must reference an active, postable same-company Expense account.");
                    pnlAccountId = pnlAccount.Id;
                }

                JournalEntry? journal = null;
                if (movement != 0m || legacyDeficit > 0m)
                {
                    var lines = new List<GlLineRequest>();
                    if (movement > 0m)
                        lines.Add(new GlLineRequest(category.AssetAccountId, movement, 0m,
                            functionalCurrency, 1m, asset.CostCentreId, "Revaluation increase"));
                    else if (movement < 0m)
                        lines.Add(new GlLineRequest(category.AssetAccountId, 0m, -movement,
                            functionalCurrency, 1m, asset.CostCentreId, "Revaluation decrease"));

                    var reserveCredit = legacyDeficit + ociIncrease;
                    if (reserveCredit > 0m)
                        lines.Add(new GlLineRequest(category.RevaluationSurplusEquityAccountId.Value, 0m,
                            reserveCredit, functionalCurrency, 1m, asset.CostCentreId,
                            legacyDeficit > 0m
                                ? "Reclassify historical negative revaluation reserve and record OCI surplus"
                                : "Revaluation surplus (OCI)"));
                    if (ociDecrease > 0m)
                        lines.Add(new GlLineRequest(category.RevaluationSurplusEquityAccountId.Value,
                            ociDecrease, 0m, functionalCurrency, 1m, asset.CostCentreId,
                            "Revaluation decrease against prior surplus (OCI)"));

                    var netExpense = legacyDeficit + pnlLoss - pnlLossReversal;
                    if (netExpense > 0m)
                        lines.Add(new GlLineRequest(pnlAccountId!.Value, netExpense, 0m,
                            functionalCurrency, 1m, asset.CostCentreId,
                            "Revaluation loss / correction recognised in profit or loss"));
                    else if (netExpense < 0m)
                        lines.Add(new GlLineRequest(pnlAccountId!.Value, 0m, -netExpense,
                            functionalCurrency, 1m, asset.CostCentreId,
                            "Reversal of prior revaluation loss in profit or loss"));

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

        public async Task<FixedAssetLifecycleReconciliation> GetLifecycleReconciliationAsync(
            Guid companyId, CancellationToken ct = default)
        {
            if (companyId == Guid.Empty || _db.CurrentCompanyId != companyId)
                throw new UnauthorizedAccessException("Fixed-asset reconciliation requires an authenticated legal-company context matching the requested company.");
            var functionalCurrency = await _db.Companies.IgnoreQueryFilters()
                .Where(x => x.Id == companyId && x.TenantId == _db.CurrentTenantId)
                .Select(x => x.FunctionalCurrency).SingleOrDefaultAsync(ct);
            if (string.IsNullOrWhiteSpace(functionalCurrency))
                throw new InvalidOperationException("Company functional currency is not configured for fixed-asset reconciliation.");

            var assets = await _db.FixedAssets.Where(x => x.CompanyId == companyId)
                .OrderBy(x => x.AssetNo).ToListAsync(ct);
            var assetIds = assets.Select(x => x.Id).ToArray();
            var depreciation = await _db.DepreciationEntries.Where(x =>
                x.CompanyId == companyId && assetIds.Contains(x.FixedAssetId))
                .Select(x => new { x.FixedAssetId, x.PeriodDate, x.Amount, x.JournalEntryId }).ToListAsync(ct);
            var revaluations = await _db.AssetRevaluations.Where(x =>
                x.CompanyId == companyId && assetIds.Contains(x.FixedAssetId))
                .Select(x => new { x.FixedAssetId, x.RevaluationDate, x.JournalEntryId,
                    x.NbvBeforeRevaluation, x.FairValue, x.SurplusAmount }).ToListAsync(ct);
            var impairments = await _db.ImpairmentAssessments.Where(x =>
                x.CompanyId == companyId && assetIds.Contains(x.FixedAssetId))
                .Select(x => new { x.Id, x.FixedAssetId, x.AssessmentDate, x.JournalEntryId,
                    x.Status, x.ImpairmentLoss, x.ImpairmentLossAccountId }).ToListAsync(ct);
            var allocations = await _db.FixedAssetComponentAllocations.Where(x =>
                x.CompanyId == companyId && (assetIds.Contains(x.ParentAssetId) ||
                    assetIds.Contains(x.ComponentAssetId)))
                .Select(x => new { x.Id, x.ParentAssetId, x.ComponentAssetId, x.AllocationDate,
                    x.AllocatedCost, x.AllocatedAccumulatedDepreciation, x.AllocatedRevaluationSurplus,
                    x.JournalEntryId, x.Status }).ToListAsync(ct);
            var journalIds = depreciation.Where(x => x.JournalEntryId.HasValue).Select(x => x.JournalEntryId!.Value)
                .Concat(revaluations.Where(x => x.JournalEntryId.HasValue).Select(x => x.JournalEntryId!.Value))
                .Concat(impairments.Where(x => x.JournalEntryId.HasValue).Select(x => x.JournalEntryId!.Value))
                .Concat(allocations.Where(x => x.JournalEntryId.HasValue).Select(x => x.JournalEntryId!.Value))
                .Concat(assets.Where(x => x.DisposalJournalEntryId.HasValue).Select(x => x.DisposalJournalEntryId!.Value))
                .Distinct().ToArray();
            var journals = await _db.JournalEntries.AsNoTracking().Include(x => x.Lines).Where(x =>
                x.CompanyId == companyId && journalIds.Contains(x.Id)).ToListAsync(ct);
            // Any direct reversal sibling makes a lifecycle source non-active. Do not
            // ignore Draft/Pending siblings: the ledger, subledger and close evidence
            // paths all require zero siblings for a Posted original.
            var reversedLifecycleJournalIds = (await _db.JournalEntries.AsNoTracking().Where(x =>
                x.CompanyId == companyId && x.ReversalOfId.HasValue &&
                journalIds.Contains(x.ReversalOfId.Value))
                .Select(x => x.ReversalOfId!.Value).ToListAsync(ct)).ToHashSet();
            var journalById = journals.ToDictionary(x => x.Id);
            var assetById = assets.ToDictionary(x => x.Id);
            var acquisitionLineIds = assets.Where(x => x.AcquisitionJournalLineId.HasValue)
                .Select(x => x.AcquisitionJournalLineId!.Value).ToArray();
            var acquisitionSources = await (from line in _db.JournalLines
                join journal in _db.JournalEntries on line.JournalEntryId equals journal.Id
                where acquisitionLineIds.Contains(line.Id) && journal.CompanyId == companyId
                select new { line.Id, line.GlAccountId, line.Debit, line.Credit, line.Currency,
                    line.ExchangeRate, line.BaseDebit, line.BaseCredit, line.CostCentreId, line.FundCentreId, line.GrantId, line.ProjectId, line.Narrative, journal.Status,
                    journal.ReversalOfId, journal.EntryDate, journal.Source, journal.Reference,
                    JournalId = journal.Id })
                .ToDictionaryAsync(x => x.Id, ct);
            var acquisitionJournalIds = acquisitionSources.Values.Select(x => x.JournalId).ToArray();
            var reversedAcquisitions = await _db.JournalEntries.Where(x => x.CompanyId == companyId &&
                x.ReversalOfId.HasValue && acquisitionJournalIds.Contains(x.ReversalOfId.Value))
                .Select(x => x.ReversalOfId!.Value).ToListAsync(ct);
            var rows = new List<FixedAssetLifecycleReconciliationRow>();

            foreach (var asset in assets)
            {
                var exceptions = new List<string>();
                var assetDepreciation = depreciation.Where(x => x.FixedAssetId == asset.Id).ToList();
                var assetRevaluations = revaluations.Where(x => x.FixedAssetId == asset.Id).ToList();
                var assetImpairments = impairments.Where(x => x.FixedAssetId == asset.Id).ToList();
                var assetAllocations = allocations.Where(x =>
                    x.ParentAssetId == asset.Id || x.ComponentAssetId == asset.Id).ToList();
                bool JournalIsPosted(Guid? id) => id.HasValue &&
                    journalById.TryGetValue(id.Value, out var journal) &&
                    journal.Status == JournalStatus.Posted && journal.ReversalOfId == null &&
                    !reversedLifecycleJournalIds.Contains(id.Value);

                var journalEvidenceComplete = true;
                var acquisitionSourceEvidenceComplete = true;
                if (asset.AcquisitionJournalLineId.HasValue)
                {
                    var category = await _db.AssetCategories.FirstOrDefaultAsync(x =>
                        x.CompanyId == companyId && x.Id == asset.CategoryId, ct);
                    // Component allocations change the register's current gross cost but not
                    // the original acquisition debit. Restore transferred cost and remove
                    // incoming component cost to recover this asset's historical source amount.
                    var transferredComponentCost = assetAllocations
                        .Where(x => x.ParentAssetId == asset.Id && x.Status == "Posted")
                        .Sum(x => x.AllocatedCost);
                    var receivedComponentCost = assetAllocations
                        .Where(x => x.ComponentAssetId == asset.Id && x.Status == "Posted")
                        .Sum(x => x.AllocatedCost);
                    var expectedHistoricalAcquisitionCost = asset.AcquisitionCost -
                        receivedComponentCost + transferredComponentCost;
                    var hasSource = acquisitionSources.TryGetValue(
                        asset.AcquisitionJournalLineId.Value, out var source);
                    var isOpeningSource = hasSource && source!.Source == JournalSource.Assets &&
                        (source.Reference == asset.AssetNo + "-OPENING" ||
                            (source.Reference == asset.AssetNo &&
                                source.EntryDate.Date > asset.AcquisitionDate.Date));
                    var isValidAcquisitionSource = hasSource &&
                        (source!.Source == JournalSource.AP || isOpeningSource ||
                            (source.Source == JournalSource.Assets && source.Reference == asset.AssetNo));
                    var expectedOpeningRevaluationSurplus = 0m;
                    if (isOpeningSource)
                    {
                        var surplusAccountIds = category?.RevaluationSurplusEquityAccountId is Guid surplusAccountId
                            ? new HashSet<Guid> { surplusAccountId } : new HashSet<Guid>();
                        var postOpeningRevaluationMovement = revaluations
                            .Where(x => x.FixedAssetId == asset.Id && x.JournalEntryId.HasValue &&
                                x.RevaluationDate.Date >= source!.EntryDate.Date)
                            .Select(x => journalById.GetValueOrDefault(x.JournalEntryId!.Value))
                            .Where(x => x != null)
                            .Sum(x => x!.Lines.Where(line => surplusAccountIds.Contains(line.GlAccountId))
                                .Sum(line => line.BaseCredit - line.BaseDebit));
                        var postOpeningImpairmentSurplusMovement = impairments
                            .Where(x => x.FixedAssetId == asset.Id && x.Status == "Posted" &&
                                x.JournalEntryId.HasValue && x.AssessmentDate.Date >= source!.EntryDate.Date)
                            .Select(x => journalById.GetValueOrDefault(x.JournalEntryId!.Value))
                            .Where(x => x != null)
                            .Sum(x => x!.Lines.Where(line => surplusAccountIds.Contains(line.GlAccountId))
                                .Sum(line => line.BaseCredit - line.BaseDebit));
                        var transferredComponentSurplus = allocations
                            .Where(x => x.ParentAssetId == asset.Id && x.Status == "Posted")
                            .Sum(x => x.AllocatedRevaluationSurplus);
                        var receivedComponentSurplus = allocations
                            .Where(x => x.ComponentAssetId == asset.Id && x.Status == "Posted")
                            .Sum(x => x.AllocatedRevaluationSurplus);
                        expectedOpeningRevaluationSurplus = asset.CumulativeRevaluationSurplus +
                            transferredComponentSurplus - receivedComponentSurplus -
                            postOpeningRevaluationMovement - postOpeningImpairmentSurplusMovement;
                    }
                    var apEvidenceComplete = !hasSource || source!.Source != JournalSource.AP ||
                        await HasApAcquisitionEvidenceAsync(companyId, source.JournalId, source.GlAccountId, source.CostCentreId, source.FundCentreId, source.GrantId, source.ProjectId, source.Narrative, source.Debit, source.Currency, source.ExchangeRate, source.EntryDate, source.Reference, ct);
                    if (!hasSource || category == null || !isValidAcquisitionSource || !apEvidenceComplete ||
                        source!.GlAccountId != category.AssetAccountId ||
                        source.Status != JournalStatus.Posted || source.ReversalOfId != null ||
                        source.Debit <= 0m || source.Credit != 0m ||
                        string.IsNullOrWhiteSpace(source.Currency) || source.ExchangeRate <= 0m ||
                        source.BaseCredit != 0m ||
                        (source.BaseDebit != expectedHistoricalAcquisitionCost &&
                            (!isOpeningSource || source.BaseDebit !=
                                expectedHistoricalAcquisitionCost + expectedOpeningRevaluationSurplus)) ||
                        (!isOpeningSource && source.EntryDate.Date > asset.AcquisitionDate.Date) ||
                        reversedAcquisitions.Contains(source.JournalId))
                    {
                        journalEvidenceComplete = false;
                        acquisitionSourceEvidenceComplete = false;
                        exceptions.Add("Acquisition source is missing, reversed or inconsistent with the asset category and acquisition date.");
                    }
                }
                else
                {
                    // A component may derive its initial cost from a posted parent-to-component
                    // allocation journal. A top-level asset without a linked acquisition line has
                    // no auditable source for its opening gross cost and must not reconcile cleanly.
                    var allocatedSourceExists = asset.ParentAssetId.HasValue &&
                        assetAllocations.Any(x => x.ComponentAssetId == asset.Id && x.Status == "Posted" &&
                            JournalIsPosted(x.JournalEntryId));
                    if (!allocatedSourceExists)
                    {
                        journalEvidenceComplete = false;
                        acquisitionSourceEvidenceComplete = false;
                        exceptions.Add("Acquisition source journal line is not linked to this asset and no posted component-allocation source exists.");
                    }
                }
                foreach (var entry in assetDepreciation)
                {
                    if (!JournalIsPosted(entry.JournalEntryId))
                    {
                        journalEvidenceComplete = false;
                        exceptions.Add("Depreciation entry is missing a posted, unreversed journal.");
                        continue;
                    }

                    var depreciationJournal = journalById[entry.JournalEntryId!.Value];
                    var category = await _db.AssetCategories.SingleOrDefaultAsync(x =>
                        x.CompanyId == companyId && x.Id == asset.CategoryId, ct);
                    var linkedEntries = depreciation.Where(x =>
                        x.JournalEntryId == entry.JournalEntryId).ToList();
                    var linkedAssets = linkedEntries.Where(x => assetById.ContainsKey(x.FixedAssetId))
                        .Select(x => assetById[x.FixedAssetId]).ToList();
                    var expectedReference = category == null ? string.Empty :
                        $"DEPR-{entry.PeriodDate:yyyyMM}-{category.Id.ToString()[..8]}";
                    // Guid.Empty represents the null cost-centre group because
                    // Dictionary<TKey, TValue> cannot accept a nullable key with no value.
                    var expectedByCostCentre = linkedEntries
                        .Where(x => assetById.ContainsKey(x.FixedAssetId))
                        .GroupBy(x => assetById[x.FixedAssetId].CostCentreId ?? Guid.Empty)
                        .ToDictionary(x => x.Key, x => x.Sum(y => y.Amount));
                    var journalPeriodMatches = await _db.AccountingPeriods.AnyAsync(x =>
                        x.CompanyId == companyId && x.Id == depreciationJournal.PeriodId &&
                        x.StartDate.Date <= entry.PeriodDate.Date && x.EndDate.Date >= entry.PeriodDate.Date, ct);
                    var exactLines = category != null && journalPeriodMatches && linkedEntries.Count > 0 &&
                        linkedAssets.Count == linkedEntries.Count &&
                        linkedAssets.All(x => x.CategoryId == category.Id) &&
                        linkedEntries.All(x => x.PeriodDate.Year == entry.PeriodDate.Year &&
                            x.PeriodDate.Month == entry.PeriodDate.Month) &&
                        depreciationJournal.Source == JournalSource.Assets &&
                        depreciationJournal.Reference == expectedReference &&
                        depreciationJournal.EntryDate.Date == entry.PeriodDate.Date &&
                        depreciationJournal.Lines.Count == expectedByCostCentre.Count * 2;

                    if (exactLines)
                    {
                        foreach (var (costCentreKey, amount) in expectedByCostCentre)
                        {
                            var costCentreId = costCentreKey == Guid.Empty ? (Guid?)null : costCentreKey;
                            var expenseLines = depreciationJournal.Lines.Where(x =>
                                x.GlAccountId == category!.DepreciationExpenseAccountId &&
                                x.CostCentreId == costCentreId).ToList();
                            var accumulatedLines = depreciationJournal.Lines.Where(x =>
                                x.GlAccountId == category!.AccumulatedDepreciationAccountId &&
                                x.CostCentreId == costCentreId).ToList();
                            if (expenseLines.Count != 1 || accumulatedLines.Count != 1 ||
                                expenseLines[0].Debit != amount || expenseLines[0].Credit != 0m ||
                                expenseLines[0].BaseDebit != amount || expenseLines[0].BaseCredit != 0m ||
                                expenseLines[0].Currency != functionalCurrency || expenseLines[0].ExchangeRate != 1m ||
                                accumulatedLines[0].Debit != 0m || accumulatedLines[0].Credit != amount ||
                                accumulatedLines[0].BaseDebit != 0m || accumulatedLines[0].BaseCredit != amount ||
                                accumulatedLines[0].Currency != functionalCurrency || accumulatedLines[0].ExchangeRate != 1m)
                            {
                                exactLines = false;
                                break;
                            }
                        }
                    }

                    if (!exactLines)
                    {
                        journalEvidenceComplete = false;
                        exceptions.Add("Depreciation journal does not reconcile to the exact expense and accumulated-depreciation lines by cost centre.");
                    }
                }
                foreach (var entry in assetRevaluations)
                {
                    var revaluationJournal = journalById.GetValueOrDefault(entry.JournalEntryId ?? Guid.Empty);
                    var category = await _db.AssetCategories.SingleOrDefaultAsync(x =>
                        x.CompanyId == companyId && x.Id == asset.CategoryId, ct);
                    var movement = entry.FairValue - entry.NbvBeforeRevaluation;
                    var revaluationLines = revaluationJournal?.Lines.ToList() ?? new List<JournalLine>();
                    var assetLines = category == null ? new List<JournalLine>() : revaluationLines
                        .Where(x => x.GlAccountId == category.AssetAccountId).ToList();
                    var reserveLines = category?.RevaluationSurplusEquityAccountId is Guid reserveId
                        ? revaluationLines.Where(x => x.GlAccountId == reserveId).ToList()
                        : new List<JournalLine>();
                    var expenseLines = revaluationLines.Where(x => x.GlAccountId != category?.AssetAccountId &&
                        x.GlAccountId != category?.RevaluationSurplusEquityAccountId).ToList();
                    var configuredLossAccount = await _db.CompanySettings.Where(x =>
                        x.CompanyId == companyId && x.Key == "fixed-assets.revaluationLossAccountId")
                        .Select(x => x.Value).FirstOrDefaultAsync(ct);
                    var configuredLossAccountId = Guid.TryParse(configuredLossAccount, out var parsedLossAccountId)
                        ? parsedLossAccountId : Guid.Empty;
                    var periodMatches = revaluationJournal != null &&
                        await _db.AccountingPeriods.AnyAsync(x => x.CompanyId == companyId &&
                            x.Id == revaluationJournal.PeriodId &&
                            x.StartDate.Date <= entry.RevaluationDate.Date &&
                            x.EndDate.Date >= entry.RevaluationDate.Date, ct);
                    var permittedAccounts = category == null
                        ? new HashSet<Guid>()
                        : new HashSet<Guid> { category.AssetAccountId }
                            .Concat(category.RevaluationSurplusEquityAccountId.HasValue
                                ? new[] { category.RevaluationSurplusEquityAccountId.Value } : Array.Empty<Guid>())
                            .Concat(configuredLossAccountId != Guid.Empty
                                ? new[] { configuredLossAccountId } : Array.Empty<Guid>()).ToHashSet();
                    var exactAssetMovement = movement > 0m
                        ? assetLines.Count == 1 && assetLines[0].Debit == movement &&
                            assetLines[0].Credit == 0m && assetLines[0].BaseDebit == movement &&
                            assetLines[0].BaseCredit == 0m
                        : movement < 0m
                            ? assetLines.Count == 1 && assetLines[0].Debit == 0m &&
                                assetLines[0].Credit == -movement && assetLines[0].BaseDebit == 0m &&
                                assetLines[0].BaseCredit == -movement
                            : assetLines.Count == 0;
                    var reserveAccountValid = reserveLines.Count == 0 ||
                        (category?.RevaluationSurplusEquityAccountId is Guid configuredReserveId &&
                            await _db.GlAccounts.AnyAsync(x => x.Id == configuredReserveId &&
                                x.CompanyId == companyId && x.IsActive && x.IsPostable &&
                                x.Type == GlAccountType.Equity, ct));
                    var expenseAccountValid = expenseLines.Count == 0 ||
                        (expenseLines.Count == 1 && expenseLines[0].GlAccountId == configuredLossAccountId &&
                            await _db.GlAccounts.AnyAsync(x => x.Id == configuredLossAccountId &&
                                x.CompanyId == companyId && x.IsActive && x.IsPostable &&
                                x.Type == GlAccountType.Expense, ct));
                    var nonAssetMovement = revaluationLines
                        .Where(x => x.GlAccountId != category?.AssetAccountId)
                        .Sum(x => x.BaseCredit - x.BaseDebit);
                    var exactRevaluationJournal = entry.JournalEntryId.HasValue
                        ? JournalIsPosted(entry.JournalEntryId) && revaluationJournal != null &&
                            revaluationJournal.Source == JournalSource.Assets &&
                            revaluationJournal.Reference == asset.AssetNo &&
                            revaluationJournal.EntryDate.Date == entry.RevaluationDate.Date &&
                            periodMatches && exactAssetMovement && entry.SurplusAmount == movement &&
                            entry.NbvBeforeRevaluation >= 0m && entry.FairValue >= 0m &&
                            reserveLines.Count <= 1 && reserveAccountValid &&
                            expenseAccountValid && nonAssetMovement == movement &&
                            revaluationLines.Count <= 3 &&
                            revaluationLines.All(x => permittedAccounts.Contains(x.GlAccountId) &&
                                x.Currency.Equals(functionalCurrency, StringComparison.OrdinalIgnoreCase) &&
                                Math.Abs(x.ExchangeRate - 1m) <= 0.0000001m &&
                                x.BaseDebit == x.Debit && x.BaseCredit == x.Credit &&
                                x.Debit >= 0m && x.Credit >= 0m &&
                                !(x.Debit > 0m && x.Credit > 0m) &&
                                x.CostCentreId == asset.CostCentreId) &&
                            revaluationLines.Sum(x => x.BaseDebit) == revaluationLines.Sum(x => x.BaseCredit)
                        : movement == 0m && entry.SurplusAmount == 0m;
                    if (!exactRevaluationJournal)
                    {
                        journalEvidenceComplete = false;
                        exceptions.Add("Revaluation does not reconcile to its exact asset-cost movement, configured reserve/profit-or-loss accounts, functional currency, posting date and accounting period.");
                    }
                }
                foreach (var entry in assetImpairments.Where(x => x.Status == "Posted"))
                {
                    if (entry.ImpairmentLoss <= 0m)
                    {
                        if (entry.JournalEntryId.HasValue)
                        {
                            journalEvidenceComplete = false;
                            exceptions.Add("A no-loss impairment assessment unexpectedly references a journal.");
                        }
                        continue;
                    }

                    var impairmentJournal = journalById.GetValueOrDefault(entry.JournalEntryId ?? Guid.Empty);
                    var category = await _db.AssetCategories.SingleOrDefaultAsync(x =>
                        x.CompanyId == companyId && x.Id == asset.CategoryId, ct);
                    var impairmentLines = impairmentJournal?.Lines.ToList() ?? new List<JournalLine>();
                    var accumulatedLines = category == null ? new List<JournalLine>() : impairmentLines.Where(x =>
                        x.GlAccountId == category.AccumulatedDepreciationAccountId).ToList();
                    var lossLines = entry.ImpairmentLossAccountId.HasValue
                        ? impairmentLines.Where(x => x.GlAccountId == entry.ImpairmentLossAccountId.Value).ToList()
                        : new List<JournalLine>();
                    var surplusAccountId = category?.RevaluationSurplusEquityAccountId;
                    var surplusLines = surplusAccountId.HasValue
                        ? impairmentLines.Where(x => x.GlAccountId == surplusAccountId.Value).ToList()
                        : new List<JournalLine>();
                    var ociReversal = surplusLines.Sum(x => x.Debit - x.Credit);
                    var profitOrLoss = lossLines.Sum(x => x.Debit - x.Credit);
                    var lossAccountIsExpense = entry.ImpairmentLossAccountId.HasValue &&
                        await _db.GlAccounts.AnyAsync(x => x.Id == entry.ImpairmentLossAccountId.Value &&
                            x.CompanyId == companyId && x.Type == GlAccountType.Expense, ct);
                    var surplusAccountIsEquity = surplusAccountId.HasValue &&
                        await _db.GlAccounts.AnyAsync(x => x.Id == surplusAccountId.Value &&
                            x.CompanyId == companyId && x.Type == GlAccountType.Equity, ct);
                    var onlyExpectedAccounts = category != null && impairmentLines.All(x =>
                        x.GlAccountId == category.AccumulatedDepreciationAccountId ||
                        (entry.ImpairmentLossAccountId.HasValue && x.GlAccountId == entry.ImpairmentLossAccountId.Value) ||
                        (surplusAccountId.HasValue && x.GlAccountId == surplusAccountId.Value));
                    if (!JournalIsPosted(entry.JournalEntryId) || impairmentJournal == null ||
                        impairmentJournal.Source != JournalSource.Impairment ||
                        impairmentJournal.Reference != "IMP-" + entry.Id.ToString("N")[..8] ||
                        accumulatedLines.Count != 1 || accumulatedLines[0].Debit != 0m ||
                        accumulatedLines[0].Credit != entry.ImpairmentLoss ||
                        lossLines.Count > 1 || surplusLines.Count > 1 ||
                        profitOrLoss < 0m || ociReversal < 0m ||
                        Math.Abs(profitOrLoss + ociReversal - entry.ImpairmentLoss) > 0.000001m ||
                        (profitOrLoss > 0m && (!lossAccountIsExpense || lossLines[0].Debit != profitOrLoss || lossLines[0].Credit != 0m)) ||
                        (ociReversal > 0m && (!surplusAccountIsEquity || surplusLines[0].Debit != ociReversal || surplusLines[0].Credit != 0m)) ||
                        !onlyExpectedAccounts ||
                        impairmentLines.Sum(x => x.Debit) != impairmentLines.Sum(x => x.Credit))
                    {
                        journalEvidenceComplete = false;
                        exceptions.Add("Posted impairment does not reconcile to its exact accumulated-impairment, OCI-reversal and profit-or-loss journal lines.");
                    }
                }
                foreach (var entry in assetAllocations.Where(x => x.Status == "Posted"))
                    if (!JournalIsPosted(entry.JournalEntryId))
                    { journalEvidenceComplete = false; exceptions.Add("Posted component allocation is missing a posted, unreversed journal."); }
                if (assetImpairments.Any(x => x.Status is "Draft" or "Approved") ||
                    assetAllocations.Any(x => x.Status is "Draft" or "Approved"))
                {
                    journalEvidenceComplete = false;
                    exceptions.Add("Asset has an unposted valuation, impairment or component-allocation workflow.");
                }

                foreach (var allocation in assetAllocations)
                {
                    if (!assetById.ContainsKey(allocation.ParentAssetId) ||
                        !assetById.ContainsKey(allocation.ComponentAssetId))
                        exceptions.Add("Component allocation references an asset outside the company register.");
                    if (allocation.AllocatedCost <= 0m ||
                        allocation.AllocatedAccumulatedDepreciation < 0m ||
                        allocation.AllocatedAccumulatedDepreciation > allocation.AllocatedCost ||
                        allocation.AllocatedRevaluationSurplus < 0m)
                        exceptions.Add("Component allocation contains invalid transferred cost, depreciation or surplus.");
                }

                var eventDates = assetDepreciation.Select(x => x.PeriodDate)
                    .Concat(assetRevaluations.Select(x => x.RevaluationDate))
                    .Concat(assetImpairments.Where(x => x.Status == "Posted").Select(x => x.AssessmentDate))
                    .Concat(assetAllocations.Where(x => x.Status == "Posted").Select(x => x.AllocationDate))
                    .Concat(asset.DisposalDate.HasValue
                        ? new[] { asset.DisposalDate.Value } : Array.Empty<DateTime>())
                    .Concat(assets.Where(x => x.ParentAssetId == asset.Id && x.DisposalDate.HasValue)
                        .Select(x => x.DisposalDate!.Value))
                    .ToList();
                var availableForUseDate = (asset.AvailableForUseDate ?? asset.AcquisitionDate).Date;
                var depreciationBeforeAvailableForUse = assetDepreciation.Any(x =>
                    x.PeriodDate.Date < availableForUseDate);
                var chronologyValid = eventDates.All(x => x.Date >= asset.AcquisitionDate.Date) &&
                    (!asset.DisposalDate.HasValue || eventDates.All(x => x.Date <= asset.DisposalDate.Value.Date)) &&
                    !depreciationBeforeAvailableForUse;
                if (!chronologyValid)
                    exceptions.Add("A posted asset event falls outside the acquisition-to-disposal date window.");
                if (depreciationBeforeAvailableForUse)
                {
                    journalEvidenceComplete = false;
                    exceptions.Add("Depreciation was posted before the asset was available for use under IAS 16.");
                }

                var disposalEvidenceComplete = false;
                if (asset.Status == AssetStatus.Disposed)
                {
                    var disposalJournal = journalById.GetValueOrDefault(asset.DisposalJournalEntryId ?? Guid.Empty);
                    var disposalPeriodMatches = disposalJournal != null &&
                        await _db.AccountingPeriods.AnyAsync(x =>
                            x.CompanyId == companyId && x.Id == disposalJournal.PeriodId &&
                            x.StartDate.Date <= asset.DisposalDate!.Value.Date &&
                            x.EndDate.Date >= asset.DisposalDate.Value.Date, ct);
                    disposalEvidenceComplete = asset.DisposalDate.HasValue &&
                        asset.DisposalDate.Value.Date >= asset.AcquisitionDate.Date &&
                        asset.DisposalProceeds.HasValue && JournalIsPosted(asset.DisposalJournalEntryId) &&
                        disposalJournal != null && disposalJournal.EntryDate.Date == asset.DisposalDate.Value.Date &&
                        disposalJournal.Source == JournalSource.Assets && disposalJournal.Reference == asset.AssetNo &&
                        !disposalJournal.ReversalOfId.HasValue && disposalPeriodMatches;
                    if (disposalEvidenceComplete && disposalJournal != null)
                    {
                        var category = await _db.AssetCategories.SingleOrDefaultAsync(x =>
                            x.CompanyId == companyId && x.Id == asset.CategoryId, ct);
                        var lines = disposalJournal.Lines.ToList();
                        var assetCredits = category == null ? new List<JournalLine>() : lines.Where(x =>
                            x.GlAccountId == category.AssetAccountId && x.BaseCredit > 0m && x.BaseDebit == 0m).ToList();
                        var accumulatedDebits = category == null ? new List<JournalLine>() : lines.Where(x =>
                            x.GlAccountId == category.AccumulatedDepreciationAccountId &&
                            x.BaseDebit >= 0m && x.BaseCredit == 0m).ToList();
                        var lineAccountIds = lines.Select(x => x.GlAccountId).Distinct().ToArray();
                        var accountTypes = await _db.GlAccounts.Where(x =>
                            x.CompanyId == companyId && lineAccountIds.Contains(x.Id))
                            .ToDictionaryAsync(x => x.Id, x => x.Type, ct);
                        var proceedsLines = lines.Where(x => x.GlAccountId != category?.AssetAccountId &&
                            x.GlAccountId != category?.AccumulatedDepreciationAccountId &&
                            accountTypes.TryGetValue(x.GlAccountId, out var type) && type == GlAccountType.Asset &&
                            x.BaseDebit > 0m && x.BaseCredit == 0m).ToList();
                        var gainLossLines = lines.Where(x => x.GlAccountId != category?.AssetAccountId &&
                            x.GlAccountId != category?.AccumulatedDepreciationAccountId &&
                            accountTypes.TryGetValue(x.GlAccountId, out var type) &&
                            type is GlAccountType.Income or GlAccountType.Expense &&
                            (x.BaseDebit > 0m || x.BaseCredit > 0m)).ToList();
                        var disposedGrossCost = assetCredits.Sum(x => x.BaseCredit);
                        // The asset register carries acquisition cost after component transfers.
                        // Revaluation journals adjust the asset-cost control account without
                        // changing that historical-cost field, so include their net movement.
                        var revaluationCostMovement = assetRevaluations
                            .Where(x => x.JournalEntryId.HasValue)
                            .Select(x => journalById.GetValueOrDefault(x.JournalEntryId!.Value))
                            .Where(x => x != null)
                            .Sum(x => x!.Lines.Where(line => line.GlAccountId == category?.AssetAccountId)
                                .Sum(line => line.BaseDebit - line.BaseCredit));
                        var acquisitionSourceGross = asset.AcquisitionJournalLineId.HasValue &&
                            acquisitionSources.TryGetValue(asset.AcquisitionJournalLineId.Value, out var acquisitionSource)
                                ? acquisitionSource.BaseDebit : 0m;
                        var incomingComponentGross = assetAllocations
                            .Where(x => x.ComponentAssetId == asset.Id && x.Status == "Posted")
                            .Sum(x => x.AllocatedCost + x.AllocatedRevaluationSurplus);
                        var outgoingComponentGross = assetAllocations
                            .Where(x => x.ParentAssetId == asset.Id && x.Status == "Posted")
                            .Sum(x => x.AllocatedCost + x.AllocatedRevaluationSurplus);
                        // Start from the immutable acquisition debit (or the posted component
                        // allocation source), then reconcile all later revaluation and component
                        // transfers against the asset-cost control account.
                        var expectedDisposedGrossCost = acquisitionSourceGross + revaluationCostMovement +
                            incomingComponentGross - outgoingComponentGross;
                        var openingAccumulatedDepreciation = 0m;
                        if (category != null && asset.AcquisitionJournalLineId.HasValue &&
                            acquisitionSources.TryGetValue(asset.AcquisitionJournalLineId.Value, out acquisitionSource))
                        {
                            openingAccumulatedDepreciation = await _db.JournalLines
                                .Where(x => x.JournalEntryId == acquisitionSource.JournalId &&
                                    x.GlAccountId == category.AccumulatedDepreciationAccountId)
                                .SumAsync(x => x.BaseCredit - x.BaseDebit, ct);
                        }
                        var incomingComponentDepreciation = assetAllocations
                            .Where(x => x.ComponentAssetId == asset.Id && x.Status == "Posted")
                            .Sum(x => x.AllocatedAccumulatedDepreciation);
                        var outgoingComponentDepreciation = assetAllocations
                            .Where(x => x.ParentAssetId == asset.Id && x.Status == "Posted")
                            .Sum(x => x.AllocatedAccumulatedDepreciation);
                        var expectedDisposedAccumulatedDepreciation = openingAccumulatedDepreciation +
                            assetDepreciation.Sum(x => x.Amount) +
                            assetImpairments.Where(x => x.Status == "Posted").Sum(x => x.ImpairmentLoss) +
                            incomingComponentDepreciation - outgoingComponentDepreciation;
                        var disposedAccumulatedDepreciation = accumulatedDebits.Sum(x => x.BaseDebit);
                        var disposedNbv = disposedGrossCost - disposedAccumulatedDepreciation;
                        var expectedGainLoss = asset.DisposalProceeds!.Value - disposedNbv;
                        var expectedGainLossLine = expectedGainLoss > 0m
                            ? gainLossLines.Count == 1 && gainLossLines[0].BaseCredit == expectedGainLoss &&
                                gainLossLines[0].BaseDebit == 0m && accountTypes[gainLossLines[0].GlAccountId] == GlAccountType.Income
                            : expectedGainLoss < 0m
                                ? gainLossLines.Count == 1 && gainLossLines[0].BaseDebit == -expectedGainLoss &&
                                    gainLossLines[0].BaseCredit == 0m && accountTypes[gainLossLines[0].GlAccountId] == GlAccountType.Expense
                                : gainLossLines.Count == 0;
                        var proceedsMatch = asset.DisposalProceeds == 0m
                            ? proceedsLines.Count == 0
                            : proceedsLines.Count == 1 && proceedsLines[0].BaseDebit == asset.DisposalProceeds &&
                                proceedsLines[0].BaseCredit == 0m;
                        var onlyExpectedAccounts = category != null && lines.All(x =>
                            x.GlAccountId == category.AssetAccountId ||
                            x.GlAccountId == category.AccumulatedDepreciationAccountId ||
                            proceedsLines.Any(p => p.GlAccountId == x.GlAccountId) ||
                            gainLossLines.Any(g => g.GlAccountId == x.GlAccountId));
                        var disposalLinesUseFunctionalCurrency = lines.All(x =>
                            string.Equals(x.Currency, functionalCurrency, StringComparison.OrdinalIgnoreCase) &&
                            Math.Abs(x.ExchangeRate - 1m) <= 0.0000001m &&
                            x.BaseDebit == x.Debit && x.BaseCredit == x.Credit &&
                            x.Debit >= 0m && x.Credit >= 0m &&
                            !(x.Debit > 0m && x.Credit > 0m) &&
                            x.CostCentreId == asset.CostCentreId);
                        disposalEvidenceComplete = journalEvidenceComplete &&
                            acquisitionSourceEvidenceComplete && category != null &&
                            disposalLinesUseFunctionalCurrency &&
                            assetCredits.Count == 1 &&
                            (expectedDisposedAccumulatedDepreciation == 0m
                                ? accumulatedDebits.Count == 0
                                : accumulatedDebits.Count == 1) &&
                            proceedsMatch && expectedGainLossLine && onlyExpectedAccounts &&
                            lines.Sum(x => x.BaseDebit) == lines.Sum(x => x.BaseCredit) &&
                            disposedGrossCost > 0m && disposedGrossCost == expectedDisposedGrossCost &&
                            disposedAccumulatedDepreciation == expectedDisposedAccumulatedDepreciation &&
                            disposedAccumulatedDepreciation <= disposedGrossCost;
                    }
                }
                else
                {
                    disposalEvidenceComplete = !asset.DisposalDate.HasValue &&
                        !asset.DisposalProceeds.HasValue && !asset.DisposalJournalEntryId.HasValue;
                }
                if (!disposalEvidenceComplete)
                    exceptions.Add("Disposal status, date, proceeds and posted disposal journal lines do not reconcile to the asset, accumulated-depreciation, proceeds and gain/loss accounts.");
                if (asset.AcquisitionCost < 0m || asset.AccumulatedDepreciation < 0m ||
                    asset.CurrentNbv < 0m || asset.CumulativeRevaluationSurplus < 0m)
                    exceptions.Add("Asset carrying-value fields contain a negative balance.");

                rows.Add(new FixedAssetLifecycleReconciliationRow(asset.Id, asset.AssetNo, asset.Status,
                    asset.AcquisitionCost, asset.AccumulatedDepreciation, asset.CurrentNbv,
                    assetDepreciation.Count, assetRevaluations.Count, assetImpairments.Count,
                    assetAllocations.Count, journalEvidenceComplete, disposalEvidenceComplete,
                    chronologyValid, exceptions));
            }

            var categories = await _db.AssetCategories.Where(x => x.CompanyId == companyId)
                .OrderBy(x => x.Name).ToListAsync(ct);
            var accountRoles = new List<(Guid AccountId, string Role, Guid CategoryId, GlAccountType ExpectedType)>();
            foreach (var category in categories)
            {
                accountRoles.Add((category.AssetAccountId, "Asset cost", category.Id, GlAccountType.Asset));
                accountRoles.Add((category.AccumulatedDepreciationAccountId, "Accumulated depreciation", category.Id, GlAccountType.Asset));
                if (category.RevaluationSurplusEquityAccountId.HasValue)
                    accountRoles.Add((category.RevaluationSurplusEquityAccountId.Value, "Revaluation surplus", category.Id, GlAccountType.Equity));
            }

            var accountIds = accountRoles.Select(x => x.AccountId).Distinct().ToArray();
            var accountById = accountIds.Length == 0
                ? new Dictionary<Guid, GlAccount>()
                : await _db.GlAccounts.Where(x => x.CompanyId == companyId && accountIds.Contains(x.Id))
                    .ToDictionaryAsync(x => x.Id, ct);
            var ledgerRows = accountIds.Length == 0
                ? new List<(Guid AccountId, decimal Debit, decimal Credit)>()
                : (await (from line in _db.JournalLines
                          join journal in _db.JournalEntries on line.JournalEntryId equals journal.Id
                          where journal.CompanyId == companyId && accountIds.Contains(line.GlAccountId) &&
                              (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed)
                          group line by line.GlAccountId into grouped
                          select new { AccountId = grouped.Key, Debit = grouped.Sum(x => x.BaseDebit), Credit = grouped.Sum(x => x.BaseCredit) })
                    .ToListAsync(ct)).Select(x => (x.AccountId, x.Debit, x.Credit)).ToList();
            var ledgerByAccount = ledgerRows.ToDictionary(x => x.AccountId,
                x => (Debit: x.Debit, Credit: x.Credit));
            var controlAccounts = new List<FixedAssetControlAccountReconciliation>();
            foreach (var group in accountRoles.GroupBy(x => x.AccountId).OrderBy(x => accountById.GetValueOrDefault(x.Key)?.Code ?? x.Key.ToString("N")))
            {
                var roleNames = group.Select(x => x.Role).Distinct().ToArray();
                var ledger = ledgerByAccount.GetValueOrDefault(group.Key, (Debit: 0m, Credit: 0m));
                var account = accountById.GetValueOrDefault(group.Key);
                if (roleNames.Length != 1)
                {
                    var actual = ledger.Debit - ledger.Credit;
                    controlAccounts.Add(new FixedAssetControlAccountReconciliation(group.Key,
                        account?.Code ?? group.Key.ToString("N"), account?.Name ?? "Missing GL account",
                        "Conflicting roles: " + string.Join(", ", roleNames), 0m, actual, actual, false,
                        "A GL account is mapped to more than one fixed-asset control-account role."));
                    continue;
                }

                var role = roleNames[0];
                var categoryIds = group.Select(x => x.CategoryId).ToHashSet();
                var roleAssets = assets.Where(x => categoryIds.Contains(x.CategoryId)).ToList();
                var expected = role switch
                {
                    "Asset cost" => roleAssets.Sum(x => x.CurrentNbv + x.AccumulatedDepreciation),
                    "Accumulated depreciation" => roleAssets.Sum(x => x.AccumulatedDepreciation),
                    _ => roleAssets.Sum(x => x.CumulativeRevaluationSurplus)
                };
                var actualBalance = role == "Asset cost"
                    ? ledger.Debit - ledger.Credit
                    : ledger.Credit - ledger.Debit;
                var difference = actualBalance - expected;
                var expectedType = group.First().ExpectedType;
                string? exception = null;
                if (account == null)
                    exception = "The mapped fixed-asset control account does not exist in this company.";
                else if (account.Type != expectedType)
                    exception = $"The {role} control account must be classified as {expectedType}.";
                else if (Math.Abs(difference) > 0.01m)
                    exception = $"Ledger balance {actualBalance:N2} differs from subledger balance {expected:N2} by {difference:N2}.";
                controlAccounts.Add(new FixedAssetControlAccountReconciliation(group.Key,
                    account?.Code ?? group.Key.ToString("N"), account?.Name ?? "Missing GL account",
                    role, expected, actualBalance, difference, exception == null, exception));
            }

            var unmappedSurplus = assets.Where(x => x.CumulativeRevaluationSurplus > 0m &&
                categories.Any(c => c.Id == x.CategoryId && !c.RevaluationSurplusEquityAccountId.HasValue)).ToList();
            if (unmappedSurplus.Count > 0)
            {
                var expected = unmappedSurplus.Sum(x => x.CumulativeRevaluationSurplus);
                controlAccounts.Add(new FixedAssetControlAccountReconciliation(Guid.Empty, "UNMAPPED",
                    "Unmapped revaluation surplus", "Revaluation surplus", expected, 0m, -expected, false,
                    "One or more assets carry a revaluation surplus but their category has no mapped equity control account."));
            }

            var exceptionCount = rows.Sum(x => x.Exceptions.Count) + controlAccounts.Count(x => !x.Reconciled);
            return new FixedAssetLifecycleReconciliation(companyId, rows.Count, exceptionCount,
                exceptionCount == 0, rows, controlAccounts.OrderBy(x => x.AccountCode).ToList());
        }

        private async Task<DateTime> GetLatestAssetEventDateAsync(
            Guid companyId, Guid assetId, DateTime acquisitionDate, CancellationToken ct)
        {
            var latestDepreciationDate = await _db.DepreciationEntries.Where(x =>
                x.CompanyId == companyId && x.FixedAssetId == assetId)
                .Select(x => (DateTime?)x.PeriodDate).MaxAsync(ct);
            var latestRevaluationDate = await _db.AssetRevaluations.Where(x =>
                x.CompanyId == companyId && x.FixedAssetId == assetId)
                .Select(x => (DateTime?)x.RevaluationDate).MaxAsync(ct);
            var latestImpairmentDate = await _db.ImpairmentAssessments.Where(x =>
                x.CompanyId == companyId && x.FixedAssetId == assetId && x.Status == "Posted")
                .Select(x => (DateTime?)x.AssessmentDate).MaxAsync(ct);
            var latestComponentAllocationDate = await _db.FixedAssetComponentAllocations.Where(x =>
                x.CompanyId == companyId && x.Status == "Posted" &&
                (x.ParentAssetId == assetId || x.ComponentAssetId == assetId))
                .Select(x => (DateTime?)x.AllocationDate).MaxAsync(ct);
            var latestComponentDisposalDate = await _db.FixedAssets.Where(x =>
                x.CompanyId == companyId && x.ParentAssetId == assetId &&
                x.Status == AssetStatus.Disposed && x.DisposalDate.HasValue)
                .Select(x => x.DisposalDate).MaxAsync(ct);
            return new[] { latestDepreciationDate, latestRevaluationDate, latestImpairmentDate,
                    latestComponentAllocationDate, latestComponentDisposalDate }
                .Where(x => x.HasValue).Select(x => x!.Value)
                .DefaultIfEmpty(acquisitionDate).Max();
        }

        private async Task<bool> HasApAcquisitionEvidenceAsync(Guid companyId, Guid journalId, Guid accountId,
            Guid? costCentreId, Guid? fundCentreId, Guid? grantId, Guid? projectId, string? narrative,
            decimal debit, string currency, decimal rate, DateTime entryDate, string? reference, CancellationToken ct)
        {
            // PO-matched invoices clear GRNI rather than debit the asset account directly.
            if (narrative != "Purchase expense/asset") return false;
            var invoices = await _db.ApInvoices.AsNoTracking().Include(x => x.Lines)
                .Where(x => x.CompanyId == companyId && x.JournalEntryId == journalId).ToListAsync(ct);
            if (invoices.Count != 1) return false;
            var invoice = invoices[0];
            if (invoice.Status is not (InvoiceStatus.Posted or InvoiceStatus.Partial or InvoiceStatus.Paid) ||
                invoice.PurchaseOrderId.HasValue || invoice.ReversalJournalEntryId.HasValue ||
                invoice.InvoiceNo != reference || invoice.InvoiceDate.Date != entryDate.Date ||
                invoice.Currency != currency || invoice.ExchangeRate != rate ||
                invoice.FundCentreId != fundCentreId || invoice.GrantId != grantId || invoice.ProjectId != projectId)
                return false;
            var lines = invoice.Lines.Where(x => x.GlAccountId == accountId && x.CostCentreId == costCentreId).ToList();
            return lines.Count > 0 && lines.Sum(x => x.LineSubtotal) == debit;
        }

    }
}
