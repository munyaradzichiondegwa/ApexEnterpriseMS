using System.Text.Json;
using ApexERP.Domain.Common;
using ApexERP.Domain.Controls;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services
{
    // =================================================================================================
    // IAS 36 impairment (spec 6)
    // =================================================================================================
    public class ImpairmentService : PostingServiceBase
    {
        public ImpairmentService(ApexErpDbContext db, GlPostingService gl, GovernanceService gov, AuditService audit) : base(db, gl, gov, audit) { }

        public Task<ImpairmentAssessment> AssessAsync(Guid companyId, Guid assetId, DateTime date, decimal fairValueLessCostsToSell,
            IReadOnlyList<decimal>? annualCashFlows, decimal? valueInUseOverride, decimal discountRatePct, string indicators, string assumptions,
            Guid lossAccountId, Guid userId, CancellationToken ct = default)
        {
            if (date == default || fairValueLessCostsToSell < 0m ||
                (valueInUseOverride.HasValue && valueInUseOverride.Value < 0m) ||
                discountRatePct <= -100m || userId == Guid.Empty)
                throw new InvalidOperationException("A valid assessment date, non-negative valuation inputs and authenticated preparer are required.");
            if (!valueInUseOverride.HasValue && (annualCashFlows == null || annualCashFlows.Count == 0))
                throw new InvalidOperationException("Provide projected cash flows or an explicit value-in-use estimate; missing valuation evidence cannot be treated as zero.");
            if (string.IsNullOrWhiteSpace(indicators))
                throw new InvalidOperationException("Record the impairment indicators that triggered the assessment.");
            if (string.IsNullOrWhiteSpace(assumptions))
                throw new InvalidOperationException("Record the assumptions used (cash flows, discount rate, fair-value source).");

            return Db.InTransactionAsync(async token =>
            {
                await Db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await Db.AcquireTransactionLockAsync($"fixed-assets:asset:{companyId:N}:{assetId:N}", token);
                var asset = await Db.FixedAssets.FirstOrDefaultAsync(a =>
                    a.Id == assetId && a.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Asset not found.");
                if (asset.Status != AssetStatus.Active)
                    throw new InvalidOperationException("Only active assets can be assessed.");
                if (date.Date < asset.AcquisitionDate.Date)
                    throw new InvalidOperationException("The impairment assessment date cannot precede acquisition.");
                var latestDepreciationDate = await Db.DepreciationEntries.Where(x =>
                    x.CompanyId == companyId && x.FixedAssetId == assetId)
                    .Select(x => (DateTime?)x.PeriodDate).MaxAsync(token);
                var latestRevaluationDate = await Db.AssetRevaluations.Where(x =>
                    x.CompanyId == companyId && x.FixedAssetId == assetId)
                    .Select(x => (DateTime?)x.RevaluationDate).MaxAsync(token);
                var latestImpairmentDate = await Db.ImpairmentAssessments.Where(x =>
                    x.CompanyId == companyId && x.FixedAssetId == assetId && x.Status == "Posted")
                    .Select(x => (DateTime?)x.AssessmentDate).MaxAsync(token);
                var latestComponentAllocationDate = await Db.FixedAssetComponentAllocations.Where(x =>
                    x.CompanyId == companyId && x.Status == "Posted" &&
                    (x.ParentAssetId == assetId || x.ComponentAssetId == assetId))
                    .Select(x => (DateTime?)x.AllocationDate).MaxAsync(token);
                var latestComponentDisposalDate = await Db.FixedAssets.Where(x =>
                    x.CompanyId == companyId && x.ParentAssetId == assetId &&
                    x.Status == AssetStatus.Disposed && x.DisposalDate.HasValue)
                    .Select(x => x.DisposalDate).MaxAsync(token);
                var latestEventDate = new[] { latestDepreciationDate, latestRevaluationDate,
                    latestImpairmentDate, latestComponentAllocationDate, latestComponentDisposalDate }
                    .Where(x => x.HasValue).Select(x => x!.Value).DefaultIfEmpty(asset.AcquisitionDate).Max();
                if (date.Date < latestEventDate.Date)
                    throw new InvalidOperationException("The impairment assessment date cannot precede the asset's latest depreciation, revaluation, impairment, component-allocation or component-disposal event.");
                if (await Db.ImpairmentAssessments.AnyAsync(x => x.CompanyId == companyId &&
                    x.FixedAssetId == assetId && (x.Status == "Draft" || x.Status == "Approved"), token))
                    throw new InvalidOperationException("Resolve the existing draft or approved impairment assessment before creating another assessment for this asset.");

                var lossAccount = await Db.GlAccounts.FirstOrDefaultAsync(x =>
                    x.Id == lossAccountId && x.CompanyId == companyId && x.IsActive &&
                    x.IsPostable && x.Type == GlAccountType.Expense, token)
                    ?? throw new InvalidOperationException("The impairment loss account must be an active, postable same-company Expense account.");
                var viu = valueInUseOverride ??
                    (annualCashFlows is { Count: > 0 } ? ValuationRules.PresentValue(annualCashFlows, discountRatePct) : 0m);
                if (viu < 0m)
                    throw new InvalidOperationException("The calculated value in use cannot be negative.");
                var (recoverable, loss) = ValuationRules.Impairment(asset.CurrentNbv, fairValueLessCostsToSell, viu);
                var assessment = new ImpairmentAssessment
                {
                    CompanyId = companyId, FixedAssetId = assetId, AssessmentDate = date.Date,
                    CarryingAmount = asset.CurrentNbv, FairValueLessCostsToSell = fairValueLessCostsToSell,
                    ValueInUse = viu, DiscountRatePct = discountRatePct, RecoverableAmount = recoverable,
                    ImpairmentLoss = loss, Indicators = indicators.Trim(), Assumptions = assumptions.Trim(),
                    ImpairmentLossAccountId = lossAccount.Id, CreatedBy = userId
                };
                Db.ImpairmentAssessments.Add(assessment);
                Audit.Record(companyId, userId, "Impairment.Assessed", "FixedAssets",
                    nameof(ImpairmentAssessment), assessment.Id, null, new { assetId, loss, recoverable });
                await Db.SaveChangesAsync(token);
                return assessment;
            }, ct);
        }

        public Task<ImpairmentAssessment> ApproveAsync(Guid companyId, Guid id, Guid approver, CancellationToken ct = default) =>
            Db.InTransactionAsync(async token =>
            {
                await Db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                var assessment = await Load(companyId, id, token);
                if (assessment.Status != "Draft")
                    throw new InvalidOperationException("Only draft assessments can be approved.");
                if (approver == Guid.Empty || assessment.CreatedBy == approver)
                    throw new InvalidOperationException("The impairment preparer cannot approve their own assessment.");
                await Db.AcquireTransactionLockAsync(
                    $"fixed-assets:asset:{companyId:N}:{assessment.FixedAssetId:N}", token);
                await Db.Entry(assessment).ReloadAsync(token);
                if (assessment.Status != "Draft" || approver == Guid.Empty || assessment.CreatedBy == approver)
                    throw new InvalidOperationException("The impairment assessment changed while waiting for approval; reload it before retrying.");
                var asset = await Db.FixedAssets.FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Id == assessment.FixedAssetId, token)
                    ?? throw new InvalidOperationException("The assessed asset no longer belongs to this company.");
                if (asset.Status != AssetStatus.Active || asset.CurrentNbv != assessment.CarryingAmount)
                    throw new InvalidOperationException("The asset status or carrying amount changed after assessment; reassess before approval.");
                var latestDepreciationDate = await Db.DepreciationEntries.Where(x =>
                    x.CompanyId == companyId && x.FixedAssetId == asset.Id)
                    .Select(x => (DateTime?)x.PeriodDate).MaxAsync(token);
                var latestRevaluationDate = await Db.AssetRevaluations.Where(x =>
                    x.CompanyId == companyId && x.FixedAssetId == asset.Id)
                    .Select(x => (DateTime?)x.RevaluationDate).MaxAsync(token);
                var latestImpairmentDate = await Db.ImpairmentAssessments.Where(x =>
                    x.CompanyId == companyId && x.FixedAssetId == asset.Id &&
                    x.Status == "Posted" && x.Id != assessment.Id)
                    .Select(x => (DateTime?)x.AssessmentDate).MaxAsync(token);
                var latestComponentAllocationDate = await Db.FixedAssetComponentAllocations.Where(x =>
                    x.CompanyId == companyId && x.Status == "Posted" &&
                    (x.ParentAssetId == asset.Id || x.ComponentAssetId == asset.Id))
                    .Select(x => (DateTime?)x.AllocationDate).MaxAsync(token);
                var latestComponentDisposalDate = await Db.FixedAssets.Where(x =>
                    x.CompanyId == companyId && x.ParentAssetId == asset.Id &&
                    x.Status == AssetStatus.Disposed && x.DisposalDate.HasValue)
                    .Select(x => x.DisposalDate).MaxAsync(token);
                var latestEventDate = new[] { latestDepreciationDate, latestRevaluationDate,
                    latestImpairmentDate, latestComponentAllocationDate, latestComponentDisposalDate }
                    .Where(x => x.HasValue).Select(x => x!.Value).DefaultIfEmpty(asset.AcquisitionDate).Max();
                if (assessment.AssessmentDate.Date < latestEventDate.Date)
                    throw new InvalidOperationException("The impairment assessment is stale; reassess after the latest asset event before approval.");
                await RequireApprovalAsync(companyId, approver, "Impairment",
                    assessment.ImpairmentLoss, assessment.CreatedBy, token);
                assessment.Status = "Approved";
                assessment.ApprovedBy = approver;
                Audit.Record(companyId, approver, "Impairment.Approved", "FixedAssets",
                    nameof(ImpairmentAssessment), assessment.Id, null,
                    new { assessment.ImpairmentLoss, assessment.CarryingAmount });
                await Db.SaveChangesAsync(token);
                return assessment;
            }, ct);

        public Task<ImpairmentAssessment> PostAsync(Guid companyId, Guid id, Guid userId, CancellationToken ct = default) =>
            Db.InTransactionAsync(async token =>
            {
                await Db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                if (userId == Guid.Empty)
                    throw new InvalidOperationException("An authenticated posting user is required.");
                var assessment = await Load(companyId, id, token);
                if (assessment.Status != "Approved" || !assessment.ApprovedBy.HasValue)
                    throw new InvalidOperationException("Only independently approved impairment assessments can be posted.");
                if (assessment.CreatedBy == assessment.ApprovedBy ||
                    userId == assessment.CreatedBy || userId == assessment.ApprovedBy)
                    throw new InvalidOperationException("The impairment preparer, approver and posting user must be independent.");
                await Db.AcquireTransactionLockAsync(
                    $"fixed-assets:asset:{companyId:N}:{assessment.FixedAssetId:N}", token);
                await Db.Entry(assessment).ReloadAsync(token);
                if (assessment.Status != "Approved" || !assessment.ApprovedBy.HasValue ||
                    assessment.CreatedBy == assessment.ApprovedBy || userId == assessment.CreatedBy ||
                    userId == assessment.ApprovedBy)
                    throw new InvalidOperationException("The impairment assessment changed while waiting for posting; reload it before retrying.");

                var asset = await Db.FixedAssets.Include(x => x.Category).FirstOrDefaultAsync(x =>
                    x.Id == assessment.FixedAssetId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("The assessed asset no longer belongs to this company.");
                if (asset.Status != AssetStatus.Active)
                    throw new InvalidOperationException("Only active assets can receive an impairment posting.");
                if (asset.CurrentNbv != assessment.CarryingAmount)
                    throw new InvalidOperationException("The asset carrying amount changed after assessment; reassess before posting.");
                var latestDepreciationDate = await Db.DepreciationEntries.Where(x =>
                    x.CompanyId == companyId && x.FixedAssetId == asset.Id)
                    .Select(x => (DateTime?)x.PeriodDate).MaxAsync(token);
                var latestRevaluationDate = await Db.AssetRevaluations.Where(x =>
                    x.CompanyId == companyId && x.FixedAssetId == asset.Id)
                    .Select(x => (DateTime?)x.RevaluationDate).MaxAsync(token);
                var latestPostedImpairmentDate = await Db.ImpairmentAssessments.Where(x =>
                    x.CompanyId == companyId && x.FixedAssetId == asset.Id &&
                    x.Status == "Posted" && x.Id != assessment.Id)
                    .Select(x => (DateTime?)x.AssessmentDate).MaxAsync(token);
                var latestComponentAllocationDate = await Db.FixedAssetComponentAllocations.Where(x =>
                    x.CompanyId == companyId && x.Status == "Posted" &&
                    (x.ParentAssetId == asset.Id || x.ComponentAssetId == asset.Id))
                    .Select(x => (DateTime?)x.AllocationDate).MaxAsync(token);
                var latestComponentDisposalDate = await Db.FixedAssets.Where(x =>
                    x.CompanyId == companyId && x.ParentAssetId == asset.Id &&
                    x.Status == AssetStatus.Disposed && x.DisposalDate.HasValue)
                    .Select(x => x.DisposalDate).MaxAsync(token);
                var latestEventDate = new[] { latestDepreciationDate, latestRevaluationDate,
                    latestPostedImpairmentDate, latestComponentAllocationDate, latestComponentDisposalDate }
                    .Where(x => x.HasValue).Select(x => x!.Value).DefaultIfEmpty(asset.AcquisitionDate).Max();
                if (assessment.AssessmentDate.Date < latestEventDate.Date)
                    throw new InvalidOperationException("The impairment assessment is stale because a later depreciation, revaluation, impairment or component-allocation event has been posted; reassess.");
                if (assessment.ImpairmentLoss < 0m || assessment.ImpairmentLoss > assessment.CarryingAmount ||
                    assessment.RecoverableAmount < 0m)
                    throw new InvalidOperationException("The impairment assessment contains invalid carrying, recoverable or loss amounts.");

                if (assessment.ImpairmentLoss <= 0m)
                {
                    assessment.Status = "Posted";
                    await Db.SaveChangesAsync(token);
                    return assessment;
                }

                var category = asset.Category
                    ?? throw new InvalidOperationException("The assessed asset has no valid category.");
                if (category.CompanyId != companyId)
                    throw new InvalidOperationException("The asset category does not belong to this company.");
                var companyCurrency = await Db.Companies.IgnoreQueryFilters().Where(x => x.Id == companyId)
                    .Select(x => x.FunctionalCurrency).FirstOrDefaultAsync(token);
                if (string.IsNullOrWhiteSpace(companyCurrency))
                    throw new InvalidOperationException("Company functional currency is required for impairment posting.");

                var accumulatedAccountValid = await Db.GlAccounts.AnyAsync(x =>
                    x.Id == category.AccumulatedDepreciationAccountId && x.CompanyId == companyId &&
                    x.IsActive && x.IsPostable && x.Type == GlAccountType.Asset, token);
                if (!accumulatedAccountValid)
                    throw new InvalidOperationException("The asset category accumulated-depreciation account must remain active, postable and same-company Asset type.");
                var lossAccountId = assessment.ImpairmentLossAccountId
                    ?? throw new InvalidOperationException("The approved impairment assessment has no loss account.");
                var lossAccountValid = await Db.GlAccounts.AnyAsync(x =>
                    x.Id == lossAccountId && x.CompanyId == companyId && x.IsActive &&
                    x.IsPostable && x.Type == GlAccountType.Expense, token);
                if (!lossAccountValid)
                    throw new InvalidOperationException("The impairment loss account must remain active, postable and same-company Expense type.");

                var ociReversal = Math.Min(assessment.ImpairmentLoss,
                    Math.Max(0m, asset.CumulativeRevaluationSurplus));
                var profitOrLoss = assessment.ImpairmentLoss - ociReversal;
                var lines = new List<GlLineRequest>();
                if (ociReversal > 0m)
                {
                    var surplusAccountId = category.RevaluationSurplusEquityAccountId
                        ?? throw new InvalidOperationException("The asset has a revaluation surplus but its category has no Revaluation Surplus equity account; reconcile the valuation policy before impairment posting.");
                    if (!await Db.GlAccounts.AnyAsync(x => x.Id == surplusAccountId &&
                        x.CompanyId == companyId && x.IsActive && x.IsPostable &&
                        x.Type == GlAccountType.Equity, token))
                        throw new InvalidOperationException("The revaluation surplus account must remain active, postable and same-company Equity type.");
                    lines.Add(new GlLineRequest(surplusAccountId, ociReversal, 0m,
                        companyCurrency, 1m, asset.CostCentreId,
                        "Reverse revaluation surplus for impairment (OCI)"));
                }
                if (profitOrLoss > 0m)
                    lines.Add(new GlLineRequest(lossAccountId, profitOrLoss, 0m,
                        companyCurrency, 1m, asset.CostCentreId, "Impairment loss"));
                lines.Add(new GlLineRequest(category.AccumulatedDepreciationAccountId, 0m,
                    assessment.ImpairmentLoss, companyCurrency, 1m, asset.CostCentreId,
                    "Accumulated impairment"));

                var journal = await Gl.PostAsync(companyId, assessment.AssessmentDate,
                    JournalSource.Impairment, $"Impairment of {asset.AssetNo}",
                    $"IMP-{assessment.Id.ToString("N")[..8]}", lines, token, userId);
                asset.AccumulatedDepreciation += assessment.ImpairmentLoss;
                asset.CurrentNbv -= assessment.ImpairmentLoss;
                asset.CumulativeRevaluationSurplus = Math.Max(0m,
                    asset.CumulativeRevaluationSurplus - ociReversal);
                assessment.Status = "Posted";
                assessment.JournalEntryId = journal.Id;
                Audit.Record(companyId, userId, "Impairment.Posted", "FixedAssets",
                    nameof(ImpairmentAssessment), assessment.Id, null,
                    new { journal.EntryNo, assessment.ImpairmentLoss, ociReversal, profitOrLoss });
                await Db.SaveChangesAsync(token);
                return assessment;
            }, ct);

        public Task<List<ImpairmentAssessment>> ListAsync(Guid companyId, CancellationToken ct = default) =>
            Db.ImpairmentAssessments.Where(a => a.CompanyId == companyId).OrderByDescending(a => a.AssessmentDate).Take(300).ToListAsync(ct);

        private async Task<ImpairmentAssessment> Load(Guid companyId, Guid id, CancellationToken ct) =>
            await Db.ImpairmentAssessments.FirstOrDefaultAsync(a => a.Id == id && a.CompanyId == companyId, ct) ?? throw new InvalidOperationException("Assessment not found.");
    }

    // =================================================================================================
    // IAS 2 NRV, obsolescence and approved write-offs (spec 19)
    // =================================================================================================
    public class InventoryValuationService : PostingServiceBase
    {
        public InventoryValuationService(ApexErpDbContext db, GlPostingService gl, GovernanceService gov, AuditService audit) : base(db, gl, gov, audit) { }

        public Task<InventoryNrvAssessment> AssessAsync(Guid companyId, Guid itemId, DateTime date,
            decimal estimatedSellingPrice, decimal costsToSell, string kind, decimal? writeOffQuantity,
            string reason, Guid writeDownExpenseAccountId, Guid userId, CancellationToken ct = default)
        {
            return Db.InTransactionAsync(async token =>
            {
                await Db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                return await AssessCoreAsync(companyId, itemId, date, estimatedSellingPrice, costsToSell,
                    kind, writeOffQuantity, reason, writeDownExpenseAccountId, userId, token);
            }, ct);
        }

        private async Task<InventoryNrvAssessment> AssessCoreAsync(Guid companyId, Guid itemId, DateTime date, decimal estimatedSellingPrice, decimal costsToSell,
            string kind, decimal? writeOffQuantity, string reason, Guid writeDownExpenseAccountId, Guid userId, CancellationToken ct = default)
        {
            if (userId == Guid.Empty) throw new InvalidOperationException("An authenticated inventory assessment preparer is required.");
            if (kind is not ("NrvWriteDown" or "Obsolescence" or "WriteOff")) throw new InvalidOperationException("Kind must be NrvWriteDown, Obsolescence or WriteOff.");
            if (date == default) throw new InvalidOperationException("An inventory valuation date is required.");
            if (estimatedSellingPrice < 0m || costsToSell < 0m)
                throw new InvalidOperationException("Estimated selling price and costs to sell cannot be negative.");
            if (string.IsNullOrWhiteSpace(reason)) throw new InvalidOperationException("A reason is required.");
            await Db.AcquireTransactionLockAsync($"inventory:item:{companyId:N}:{itemId:N}", ct);
            var item = await Db.InventoryItems.FirstOrDefaultAsync(i => i.Id == itemId && i.CompanyId == companyId, ct) ?? throw new InvalidOperationException("Item not found.");
            if (item.QuantityOnHand <= 0) throw new InvalidOperationException("There is no stock to assess.");
            await EnsureAccountsAsync(companyId, ct, writeDownExpenseAccountId);

            var layers = item.ValuationMethod == ValuationMethod.FIFO
                ? await Db.InventoryCostLayers.Where(l => l.CompanyId == companyId &&
                    l.InventoryItemId == itemId && l.RemainingQuantity > 0m)
                    .OrderBy(l => l.ReceiptDate).ThenBy(l => l.Id).ToListAsync(ct)
                : new List<InventoryCostLayer>();
            var layerQuantity = layers.Sum(l => l.RemainingQuantity);
            var carryingValue = item.ValuationMethod == ValuationMethod.FIFO
                ? layers.Sum(l => l.RemainingQuantity * l.UnitCost)
                : item.QuantityOnHand * item.AverageCost;
            if (item.ValuationMethod == ValuationMethod.FIFO &&
                (layerQuantity != item.QuantityOnHand || layers.Any(l => l.UnitCost < 0m)))
                throw new InvalidOperationException("FIFO cost layers must reconcile exactly to stock on hand before an IAS 2 valuation can be assessed.");
            if (carryingValue < 0m)
                throw new InvalidOperationException("Inventory carrying value cannot be negative.");

            decimal qty = item.QuantityOnHand, writeDown, nrv;
            var assessedUnitCost = item.QuantityOnHand == 0m ? 0m : carryingValue / item.QuantityOnHand;
            if (kind == "WriteOff")
            {
                qty = writeOffQuantity ?? item.QuantityOnHand;
                if (qty <= 0m || qty > item.QuantityOnHand)
                    throw new InvalidOperationException("The write-off quantity must be between 0 and the quantity on hand.");
                var writeOffCarryingValue = item.ValuationMethod == ValuationMethod.FIFO
                    ? CalculateFifoCarryingValue(layers, qty)
                    : qty * item.AverageCost;
                nrv = 0m;
                writeDown = decimal.Round(writeOffCarryingValue, 6, MidpointRounding.AwayFromZero);
            }
            else
            {
                nrv = Math.Max(0m, estimatedSellingPrice - costsToSell);
                // IAS 2 compares the total carrying amount with total NRV. FIFO must use
                // its remaining cost layers; the item-level AVCO field is not a FIFO cost.
                writeDown = decimal.Round(Math.Max(0m, carryingValue - nrv * qty),
                    6, MidpointRounding.AwayFromZero);
            }
            assessedUnitCost = decimal.Round(assessedUnitCost, 6, MidpointRounding.AwayFromZero);

            var a = new InventoryNrvAssessment
            {
                CompanyId = companyId, InventoryItemId = itemId, AssessmentDate = date.Date, Quantity = qty, UnitCost = assessedUnitCost, EstimatedSellingPrice = estimatedSellingPrice,
                CostsToSell = costsToSell, NetRealisableValue = nrv, WriteDownAmount = writeDown, Kind = kind, Reason = reason, PreparedBy = userId, CreatedBy = userId,
                WriteDownExpenseAccountId = writeDownExpenseAccountId
            };
            Db.InventoryNrvAssessments.Add(a);
            Audit.Record(companyId, userId, "InventoryAssessment.Created", "Inventory", nameof(InventoryNrvAssessment), a.Id, null, new { kind, writeDown });
            await Db.SaveChangesAsync(ct);
            return a;
        }

        public Task<InventoryNrvAssessment> ApproveAsync(Guid companyId, Guid id, Guid approver, CancellationToken ct = default) =>
            Db.InTransactionAsync(async token =>
            {
                await Db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await Db.AcquireTransactionLockAsync($"inventory:valuation-assessment:{companyId:N}:{id:N}", token);
                var a = await Load(companyId, id, token);
                if (a.Status != "Draft") throw new InvalidOperationException("Only draft assessments can be approved.");
                await RequireApprovalAsync(companyId, approver, "InventoryWriteOff", a.WriteDownAmount, a.PreparedBy, token);
                a.Status = "Approved";
                a.ApprovedBy = approver;
                Audit.Record(companyId, approver, "InventoryAssessment.Approved", "Inventory", nameof(InventoryNrvAssessment), a.Id, null, new { a.WriteDownAmount });
                await Db.SaveChangesAsync(token);
                return a;
            }, ct);

        public Task<InventoryNrvAssessment> PostAsync(Guid companyId, Guid id, Guid userId, CancellationToken ct = default) =>
            Db.InTransactionAsync(async token =>
            {
                await Db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await Db.AcquireTransactionLockAsync($"inventory:valuation-assessment:{companyId:N}:{id:N}", token);
                var a = await Load(companyId, id, token);
                if (a.Status != "Approved") throw new InvalidOperationException("Only approved assessments can be posted.");
                if (userId == Guid.Empty || !a.ApprovedBy.HasValue || a.ApprovedBy.Value == Guid.Empty ||
                    !a.PreparedBy.HasValue || a.PreparedBy.Value == Guid.Empty || a.PreparedBy.Value == a.ApprovedBy.Value ||
                    userId == a.PreparedBy || userId == a.ApprovedBy.Value)
                    throw new InvalidOperationException("Inventory assessment preparation, approval and posting require independent authenticated users.");
                await Db.AcquireTransactionLockAsync($"inventory:item:{companyId:N}:{a.InventoryItemId:N}", token);
                var item = await Db.InventoryItems.FirstAsync(i => i.Id == a.InventoryItemId && i.CompanyId == companyId, token);
                var currentLayers = item.ValuationMethod == ValuationMethod.FIFO
                    ? await Db.InventoryCostLayers.Where(l => l.CompanyId == companyId &&
                        l.InventoryItemId == item.Id && l.RemainingQuantity > 0m)
                        .OrderBy(l => l.ReceiptDate).ThenBy(l => l.Id).ToListAsync(token)
                    : new List<InventoryCostLayer>();
                var currentLayerQuantity = currentLayers.Sum(l => l.RemainingQuantity);
                var currentCarryingValue = item.ValuationMethod == ValuationMethod.FIFO
                    ? currentLayers.Sum(l => l.RemainingQuantity * l.UnitCost)
                    : item.QuantityOnHand * item.AverageCost;
                if (item.ValuationMethod == ValuationMethod.FIFO &&
                    currentLayerQuantity != item.QuantityOnHand)
                    throw new InvalidOperationException("FIFO cost layers no longer reconcile to stock on hand; reassess before posting.");
                if (a.Kind == "WriteOff")
                {
                    if (item.QuantityOnHand < a.Quantity)
                        throw new InvalidOperationException("Stock on hand has fallen below the assessed write-off quantity; reassess.");
                    var currentWriteOffValue = item.ValuationMethod == ValuationMethod.FIFO
                        ? CalculateFifoCarryingValue(currentLayers, a.Quantity)
                        : a.Quantity * item.AverageCost;
                    if (Math.Abs(currentWriteOffValue - a.WriteDownAmount) > 0.000001m)
                        throw new InvalidOperationException("Inventory costs changed after the write-off assessment; reassess before posting.");
                }
                else
                {
                    var currentNrv = Math.Max(0m, a.EstimatedSellingPrice - a.CostsToSell);
                    var currentWriteDown = decimal.Round(Math.Max(0m,
                        currentCarryingValue - currentNrv * item.QuantityOnHand),
                        6, MidpointRounding.AwayFromZero);
                    if (item.QuantityOnHand != a.Quantity ||
                        Math.Abs(currentWriteDown - a.WriteDownAmount) > 0.000001m)
                        throw new InvalidOperationException("Inventory quantity or carrying cost changed after the NRV assessment; reassess before posting.");
                }
                if (a.WriteDownAmount <= 0m && a.Kind != "WriteOff")
                {
                    a.Status = "Posted";
                    await Db.SaveChangesAsync(token);
                    return a;
                }

                // A physical write-off is a quantity event even when the stock has zero
                // carrying value. A zero-value posting must not suppress the stock movement.
                // For FIFO, the movement unit cost is the exact cost of the layers consumed,
                // not the weighted average of the layers left behind.
                var movementUnitCost = a.Kind == "WriteOff"
                    ? a.WriteDownAmount / a.Quantity
                    : item.AverageCost;
                JournalEntry? je = null;
                if (a.WriteDownAmount > 0m)
                {
                    var functionalCurrency = await Db.Companies.IgnoreQueryFilters()
                        .Where(c => c.Id == companyId && Db.CurrentCompanyId == companyId)
                        .Select(c => c.FunctionalCurrency).SingleOrDefaultAsync(token);
                    if (string.IsNullOrWhiteSpace(functionalCurrency) ||
                        functionalCurrency.Trim().Length != 3 ||
                        functionalCurrency.Trim().Any(ch => ch < 'A' || ch > 'Z'))
                        throw new InvalidOperationException("A valid company functional currency is required for inventory valuation posting.");
                    functionalCurrency = functionalCurrency.Trim().ToUpperInvariant();

                    je = await Gl.PostAsync(companyId, a.AssessmentDate,
                        JournalSource.Inventory, $"{a.Kind}: {item.Name}",
                        $"INV-{a.Kind}-{a.Id.ToString("N")[..8]}",
                        new[]
                        {
                            new GlLineRequest(a.WriteDownExpenseAccountId!.Value, a.WriteDownAmount, 0, functionalCurrency, 1m, null, a.Reason),
                            new GlLineRequest(item.AssetAccountId, 0, a.WriteDownAmount, functionalCurrency, 1m, null, "Inventory written down")
                        }, token, userId);
                }

                if (a.Kind == "WriteOff")
                {
                    var left = a.Quantity;
                    if (item.ValuationMethod == ValuationMethod.FIFO)
                    {
                        foreach (var layer in currentLayers)
                        {
                            if (left <= 0m) break;
                            var take = Math.Min(layer.RemainingQuantity, left);
                            layer.RemainingQuantity -= take;
                            left -= take;
                        }
                        if (left > 0m)
                            throw new InvalidOperationException("The FIFO cost layers no longer contain the assessed write-off quantity.");
                    }
                    item.QuantityOnHand -= a.Quantity;
                    if (item.ValuationMethod == ValuationMethod.FIFO)
                    {
                        var remainingValue = currentLayers.Sum(layer => layer.RemainingQuantity * layer.UnitCost);
                        item.AverageCost = item.QuantityOnHand <= 0m ? 0m :
                            decimal.Round(remainingValue / item.QuantityOnHand, 6, MidpointRounding.AwayFromZero);
                    }
                }
                else
                {
                    var targetCarryingValue = Math.Max(0m, currentCarryingValue - a.WriteDownAmount);
                    var factor = currentCarryingValue <= 0m ? 1m :
                        targetCarryingValue / currentCarryingValue;
                    foreach (var layer in currentLayers)
                        layer.UnitCost = decimal.Round(layer.UnitCost * factor, 6, MidpointRounding.AwayFromZero);

                    if (item.ValuationMethod == ValuationMethod.FIFO && currentLayers.Count > 0)
                    {
                        // Absorb any six-decimal layer-rounding remainder into the final
                        // remaining layer so the stock subledger continues to equal the
                        // exact amount credited to inventory in the GL journal.
                        var lastLayer = currentLayers.Last();
                        var roundedLayerValue = currentLayers.Sum(layer =>
                            layer.RemainingQuantity * layer.UnitCost);
                        var residual = targetCarryingValue - roundedLayerValue;
                        if (residual != 0m)
                        {
                            lastLayer.UnitCost = decimal.Round(
                                lastLayer.UnitCost + residual / lastLayer.RemainingQuantity,
                                6, MidpointRounding.AwayFromZero);
                        }
                        var resultingCarryingValue = currentLayers.Sum(layer =>
                            layer.RemainingQuantity * layer.UnitCost);
                        if (Math.Abs(resultingCarryingValue - targetCarryingValue) > 0.000001m)
                            throw new InvalidOperationException("FIFO layer rounding cannot reconcile the assessed write-down to the inventory control-account amount.");
                        item.AverageCost = item.QuantityOnHand <= 0m ? 0m :
                            decimal.Round(resultingCarryingValue / item.QuantityOnHand,
                                6, MidpointRounding.AwayFromZero);
                    }
                    else
                    {
                        item.AverageCost = item.QuantityOnHand <= 0m ? 0m :
                            decimal.Round(targetCarryingValue / item.QuantityOnHand,
                                6, MidpointRounding.AwayFromZero);
                    }
                }
                Db.InventoryMovements.Add(new InventoryMovement
                {
                    CompanyId = companyId, InventoryItemId = item.Id, MovementDate = a.AssessmentDate, MovementType = MovementType.Adjustment,
                    Quantity = a.Kind == "WriteOff" ? -a.Quantity : 0m, UnitCost = movementUnitCost, Reference = a.Kind, JournalEntryId = je?.Id
                });
                a.Status = "Posted"; a.JournalEntryId = je?.Id;
                Audit.Record(companyId, userId, "InventoryAssessment.Posted", "Inventory", nameof(InventoryNrvAssessment), a.Id, null, new { journalEntryNo = je?.EntryNo, movementUnitCost });
                await Db.SaveChangesAsync(token); return a;
            }, ct);

        private static decimal CalculateFifoCarryingValue(
            IReadOnlyList<InventoryCostLayer> layers, decimal quantity)
        {
            var remaining = quantity;
            var value = 0m;
            foreach (var layer in layers.OrderBy(x => x.ReceiptDate).ThenBy(x => x.Id))
            {
                if (remaining <= 0m) break;
                var consumed = Math.Min(layer.RemainingQuantity, remaining);
                value += consumed * layer.UnitCost;
                remaining -= consumed;
            }
            if (remaining > 0m)
                throw new InvalidOperationException("FIFO cost layers do not contain the assessed quantity.");
            return value;
        }

        public Task<List<InventoryNrvAssessment>> ListAsync(Guid companyId, CancellationToken ct = default) =>
            Db.InventoryNrvAssessments.Where(a => a.CompanyId == companyId).OrderByDescending(a => a.AssessmentDate).Take(300).ToListAsync(ct);

        private async Task<InventoryNrvAssessment> Load(Guid companyId, Guid id, CancellationToken ct) =>
            await Db.InventoryNrvAssessments.FirstOrDefaultAsync(a => a.Id == id && a.CompanyId == companyId, ct) ?? throw new InvalidOperationException("Assessment not found.");
    }

    // =================================================================================================
    // IFRS 9 expected credit loss, credit limits, credit notes (spec 17)
    // =================================================================================================
    public sealed record CustomerReturnCreditInput(Guid CustomerReturnLineId, decimal Quantity);

    public class ReceivablesControlService : PostingServiceBase
    {
        public ReceivablesControlService(ApexErpDbContext db, GlPostingService gl, GovernanceService gov, AuditService audit) : base(db, gl, gov, audit) { }

        // ---- credit limits ----
        public async Task EnsureWithinCreditLimitAsync(Guid companyId, Guid customerId, decimal newAmount, CancellationToken ct = default)
        {
            var c = await Db.Customers.FirstOrDefaultAsync(x => x.Id == customerId && x.CompanyId == companyId, ct) ?? throw new InvalidOperationException("Customer not found.");
            var open = await Db.ArInvoices.Where(i => i.CompanyId == companyId && i.CustomerId == customerId && i.Outstanding > 0 && i.Status != InvoiceStatus.Cancelled).SumAsync(i => (decimal?)i.Outstanding, ct) ?? 0m;
            var over = await Db.CreditLimitOverrides.Where(o => o.CompanyId == companyId && o.CustomerId == customerId && o.ApprovedBy != null && o.ExpiresAt > DateTime.UtcNow)
                .OrderByDescending(o => o.TemporaryLimit).Select(o => (decimal?)o.TemporaryLimit).FirstOrDefaultAsync(ct);
            if (!ValuationRules.WithinCreditLimit(c.CreditLimit, over, open, newAmount))
                throw new InvalidOperationException($"This sale would take {c.Name} to {(open + newAmount):N2}, above the credit limit of {Math.Max(c.CreditLimit, over ?? 0m):N2}. Request an approved credit-limit override first.");
        }

        public Task<CreditLimitOverride> RequestOverrideAsync(Guid companyId, Guid customerId,
            decimal limit, string reason, DateTime expiresAt, Guid userId, CancellationToken ct = default)
        {
            return Db.InTransactionAsync(async token =>
            {
                await Db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                return await RequestOverrideCoreAsync(companyId, customerId, limit, reason, expiresAt, userId, token);
            }, ct);
        }

        private async Task<CreditLimitOverride> RequestOverrideCoreAsync(Guid companyId, Guid customerId, decimal limit, string reason, DateTime expiresAt, Guid userId, CancellationToken ct = default)
        {
            if (limit <= 0 || expiresAt <= DateTime.UtcNow) throw new InvalidOperationException("Provide a positive limit and a future expiry.");
            if (string.IsNullOrWhiteSpace(reason)) throw new InvalidOperationException("A reason is required.");
            if (!await Db.Customers.AnyAsync(x => x.Id == customerId && x.CompanyId == companyId && x.IsActive, ct))
                throw new InvalidOperationException("The credit-limit override customer must belong to this company.");
            var o = new CreditLimitOverride { CompanyId = companyId, CustomerId = customerId, TemporaryLimit = limit, Reason = reason, ExpiresAt = expiresAt, CreatedBy = userId };
            Db.CreditLimitOverrides.Add(o);
            Audit.Record(companyId, userId, "CreditLimit.OverrideRequested", "AR", nameof(CreditLimitOverride), o.Id, null, new { limit, expiresAt });
            await Db.SaveChangesAsync(ct); return o;
        }

        public Task<CreditLimitOverride> ApproveOverrideAsync(Guid companyId, Guid id, Guid approver, CancellationToken ct = default) =>
            Db.InTransactionAsync(async token =>
            {
                await Db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await Db.AcquireTransactionLockAsync($"credit-limit-override:{companyId:N}:{id:N}", token);
                var o = await Db.CreditLimitOverrides.FirstOrDefaultAsync(x => x.Id == id && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Override not found.");
                await Db.Entry(o).ReloadAsync(token);
                if (o.ApprovedBy.HasValue || o.ExpiresAt <= DateTime.UtcNow)
                    throw new InvalidOperationException("Only an unapproved, unexpired credit-limit override can be approved.");
                if (approver == Guid.Empty || o.CreatedBy == Guid.Empty || approver == o.CreatedBy)
                    throw new InvalidOperationException("Credit-limit override preparation and approval require independent authenticated users.");
                if (!await Db.Customers.AnyAsync(x => x.Id == o.CustomerId && x.CompanyId == companyId && x.IsActive, token))
                    throw new InvalidOperationException("The credit-limit override customer must remain active in this company.");
                await RequireApprovalAsync(companyId, approver, "CreditLimitOverride", o.TemporaryLimit, o.CreatedBy, token);
                o.ApprovedBy = approver;
                Audit.Record(companyId, approver, "CreditLimit.OverrideApproved", "AR", nameof(CreditLimitOverride), o.Id, null, new { o.TemporaryLimit });
                await Db.SaveChangesAsync(token);
                return o;
            }, ct);

        // ---- credit notes ----
        public Task<ArCreditNote> CreateCreditNoteAsync(Guid companyId, Guid invoiceId, decimal amount, string reason, Guid revenueReversalAccountId, Guid arControlAccountId,
            Guid? vatOutputAccountId, Guid userId, CancellationToken ct = default) =>
            Db.InTransactionAsync(async token =>
        {
                await Db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
            await Db.AcquireTransactionLockAsync($"ar-settlement:{companyId:N}:{invoiceId:N}", token);
            var inv = await Db.ArInvoices.FirstOrDefaultAsync(i => i.Id == invoiceId && i.CompanyId == companyId, token) ?? throw new InvalidOperationException("Invoice not found.");
            if (inv.Status is InvoiceStatus.Draft or InvoiceStatus.Cancelled) throw new InvalidOperationException("Only posted invoices can be credited.");
            if (amount <= 0 || amount > inv.Outstanding) throw new InvalidOperationException("The credit amount must be positive and no more than the invoice's outstanding balance.");
            // Aggregate credits cannot safely coexist with source-line credits: the former
            // have no quantities or tax allocation to reconcile against a return.
            if (await Db.ArCreditNotes.AnyAsync(x => x.CompanyId == companyId && x.ArInvoiceId == invoiceId &&
                x.CustomerReturnId != null && x.Status != "Cancelled" && x.Status != "Rejected", token))
                throw new InvalidOperationException("This invoice has return-linked credits; use the source-linked return workflow.");
            if (string.IsNullOrWhiteSpace(reason)) throw new InvalidOperationException("A reason is required.");
            if (inv.VatAmount > 0 && vatOutputAccountId == null) throw new InvalidOperationException("This invoice carries VAT; supply the VAT output account.");
            if (inv.VatAmount > 0 && inv.VatOutputAccountId.HasValue && inv.VatOutputAccountId != vatOutputAccountId)
                throw new InvalidOperationException("VAT output account must match the posted invoice.");
            await EnsureAccountsAsync(companyId, token, revenueReversalAccountId, arControlAccountId, vatOutputAccountId);
            await Db.AcquireTransactionLockAsync($"docno:{companyId:N}:AR-CN", token);
            var count = await Db.ArCreditNotes.IgnoreQueryFilters().CountAsync(n => n.CompanyId == companyId, token);
            var cn = new ArCreditNote
            {
                CompanyId = companyId, CreditNoteNo = $"CN-{DateTime.UtcNow:yyyy}-{count + 1:D5}", ArInvoiceId = invoiceId, CustomerId = inv.CustomerId, Amount = amount, Reason = reason,
                PreparedBy = userId, CreatedBy = userId, RevenueReversalAccountId = revenueReversalAccountId, ArControlAccountId = arControlAccountId, VatOutputAccountId = vatOutputAccountId
            };
            Db.ArCreditNotes.Add(cn);
            Audit.Record(companyId, userId, "CreditNote.Created", "AR", nameof(ArCreditNote), cn.Id, null, new { cn.CreditNoteNo, amount });
            await Db.SaveChangesAsync(token); return cn;
        }, ct);

        public Task<ArCreditNote> CreateCreditNoteFromReturnAsync(Guid companyId, Guid customerReturnId,
            IReadOnlyCollection<CustomerReturnCreditInput> creditLines, Guid arControlAccountId,
            Guid? vatOutputAccountId, string reason, Guid userId, CancellationToken ct = default) =>
            Db.InTransactionAsync(async token =>
            {
                await Db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                if (customerReturnId == Guid.Empty || userId == Guid.Empty || string.IsNullOrWhiteSpace(reason) ||
                    reason.Trim().Length < 5 || reason.Trim().Length > 1000 ||
                    creditLines == null || creditLines.Count == 0 ||
                    creditLines.Any(x => x.CustomerReturnLineId == Guid.Empty || x.Quantity <= 0m) ||
                    creditLines.Select(x => x.CustomerReturnLineId).Distinct().Count() != creditLines.Count)
                    throw new InvalidOperationException("A return, reason and unique positive credit quantities are required.");

                var invoiceId = await (from r in Db.CustomerReturns.AsNoTracking()
                    join o in Db.SalesOrders.AsNoTracking() on r.SalesOrderId equals o.Id
                    where r.Id == customerReturnId && r.CompanyId == companyId
                    select (Guid?)o.ArInvoiceId).FirstOrDefaultAsync(token)
                    ?? throw new InvalidOperationException("The customer return must be linked to an invoiced sales order.");
                await Db.AcquireTransactionLockAsync($"sales-return:{companyId:N}:{customerReturnId:N}", token);
                await Db.AcquireTransactionLockAsync($"ar-settlement:{companyId:N}:{invoiceId:N}", token);

                var customerReturn = await Db.CustomerReturns.Include(x => x.Lines)
                    .FirstOrDefaultAsync(x => x.Id == customerReturnId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Customer return not found.");
                if (customerReturn.Status is not ("Inspected" or "Posted"))
                    throw new InvalidOperationException("Only an inspected or physically posted customer return can be credited.");
                var order = await Db.SalesOrders.FirstAsync(x => x.Id == customerReturn.SalesOrderId && x.CompanyId == companyId, token);
                if (order.ArInvoiceId != invoiceId)
                    throw new InvalidOperationException("The original sales invoice link changed; refresh the return before creating a credit note.");
                var invoice = await Db.ArInvoices.Include(x => x.Lines).FirstOrDefaultAsync(x =>
                    x.Id == invoiceId && x.CompanyId == companyId && x.CustomerId == customerReturn.CustomerId, token)
                    ?? throw new InvalidOperationException("The original customer invoice was not found.");
                if (invoice.Status is not (InvoiceStatus.Posted or InvoiceStatus.Partial))
                    throw new InvalidOperationException("Only an open posted invoice can be credited.");
                if (await Db.ArCreditNotes.AnyAsync(x => x.CompanyId == companyId && x.ArInvoiceId == invoiceId &&
                    x.CustomerReturnId == null && x.Status != "Cancelled" && x.Status != "Rejected", token))
                    throw new InvalidOperationException("This invoice has an existing aggregate credit note without line-level source evidence; reconcile it before issuing a return-linked credit.");
                if (invoice.VatAmount > 0m && !vatOutputAccountId.HasValue)
                    throw new InvalidOperationException("The original invoice carries VAT; select its VAT output control account.");
                if (invoice.VatAmount > 0m && invoice.VatOutputAccountId.HasValue && invoice.VatOutputAccountId != vatOutputAccountId)
                    throw new InvalidOperationException("The VAT output account must match the posted invoice.");
                var customer = await Db.Customers.FirstOrDefaultAsync(x =>
                    x.Id == customerReturn.CustomerId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("The customer linked to the original invoice was not found.");
                if (customer.ArAccountId.HasValue && customer.ArAccountId.Value != arControlAccountId)
                    throw new InvalidOperationException("The credit note must use the customer's configured AR control account.");
                await EnsureAccountsAsync(companyId, token, arControlAccountId, vatOutputAccountId);

                var pendingCredits = await (from line in Db.ArCreditNoteLines
                    join note in Db.ArCreditNotes on line.ArCreditNoteId equals note.Id
                    where line.CompanyId == companyId && note.CompanyId == companyId &&
                        note.ArInvoiceId == invoiceId && note.Status != "Cancelled" && note.Status != "Rejected"
                    group line by line.CustomerReturnLineId into grouped
                    select new { ReturnLineId = grouped.Key, Quantity = grouped.Sum(x => x.Quantity) })
                    .ToDictionaryAsync(x => x.ReturnLineId, x => x.Quantity, token);
                var pendingInvoiceLineCreditRows = await (from line in Db.ArCreditNoteLines
                    join note in Db.ArCreditNotes on line.ArCreditNoteId equals note.Id
                    where line.CompanyId == companyId && note.CompanyId == companyId &&
                        note.ArInvoiceId == invoiceId && note.Status != "Cancelled" && note.Status != "Rejected"
                    group line by line.ArInvoiceLineId into grouped
                    select new
                    {
                        InvoiceLineId = grouped.Key,
                        Quantity = grouped.Sum(x => x.Quantity),
                        Net = grouped.Sum(x => x.NetAmount),
                        Vat = grouped.Sum(x => x.VatAmount)
                    }).ToListAsync(token);
                var pendingInvoiceLineCredits = pendingInvoiceLineCreditRows.ToDictionary(
                    x => x.InvoiceLineId, x => (x.Quantity, x.Net, x.Vat));

                var prepared = new List<(CustomerReturnLine ReturnLine, ArInvoiceLine InvoiceLine, decimal Quantity, decimal Net, decimal Vat)>();
                foreach (var input in creditLines)
                {
                    var returnLine = customerReturn.Lines.SingleOrDefault(x => x.Id == input.CustomerReturnLineId)
                        ?? throw new InvalidOperationException("Every credit quantity must reference a line on this customer return.");
                    if (!returnLine.ArInvoiceLineId.HasValue || returnLine.QuantityAccepted <= 0m)
                        throw new InvalidOperationException("Only accepted return quantities linked to an original invoice line can be credited.");
                    var deliveryLine = await Db.DeliveryNoteLines.FirstOrDefaultAsync(x =>
                        x.Id == returnLine.DeliveryNoteLineId && x.CompanyId == companyId, token)
                        ?? throw new InvalidOperationException("The original delivery line for this return no longer exists.");
                    var invoiceLine = invoice.Lines.SingleOrDefault(x => x.Id == returnLine.ArInvoiceLineId.Value &&
                        x.InventoryItemId == returnLine.InventoryItemId &&
                        x.SalesOrderLineId == deliveryLine.SalesOrderLineId)
                        ?? throw new InvalidOperationException("The return line must match the exact sales-order line and inventory line on the original invoice.");
                    var remaining = returnLine.QuantityAccepted - pendingCredits.GetValueOrDefault(returnLine.Id);
                    if (input.Quantity > remaining)
                        throw new InvalidOperationException("The requested credit quantity exceeds the accepted return quantity not already credited.");
                    var priorInvoiceLine = pendingInvoiceLineCredits.GetValueOrDefault(invoiceLine.Id);
                    var preparedForInvoiceLine = prepared.Where(x => x.InvoiceLine.Id == invoiceLine.Id).ToList();
                    var alreadyCreditedOnInvoiceLine = priorInvoiceLine.Quantity + preparedForInvoiceLine.Sum(x => x.Quantity);
                    if (alreadyCreditedOnInvoiceLine + input.Quantity > invoiceLine.Quantity)
                        throw new InvalidOperationException("Cumulative credit quantities cannot exceed the original invoice line quantity.");
                    if (invoiceLine.Quantity <= 0m)
                        throw new InvalidOperationException("The original invoice line has an invalid quantity.");
                    if (!await Db.GlAccounts.AnyAsync(a => a.Id == invoiceLine.GlAccountId &&
                        a.CompanyId == companyId && a.IsActive && a.IsPostable && a.Type == GlAccountType.Income, token))
                        throw new InvalidOperationException("An original invoice revenue account is no longer active and postable.");
                    var isFinalInvoiceLineCredit = alreadyCreditedOnInvoiceLine + input.Quantity == invoiceLine.Quantity;
                    var net = isFinalInvoiceLineCredit
                        ? invoiceLine.LineSubtotal - priorInvoiceLine.Net - preparedForInvoiceLine.Sum(x => x.Net)
                        : Math.Round(invoiceLine.LineSubtotal * input.Quantity / invoiceLine.Quantity, 6, MidpointRounding.ToEven);
                    var vat = isFinalInvoiceLineCredit
                        ? invoiceLine.LineVat - priorInvoiceLine.Vat - preparedForInvoiceLine.Sum(x => x.Vat)
                        : Math.Round(invoiceLine.LineVat * input.Quantity / invoiceLine.Quantity, 6, MidpointRounding.ToEven);
                    prepared.Add((returnLine, invoiceLine, input.Quantity, net, vat));
                }

                var amount = prepared.Sum(x => x.Net + x.Vat);
                var alreadyPreparedAmount = await Db.ArCreditNotes.Where(x =>
                    x.CompanyId == companyId && x.ArInvoiceId == invoiceId &&
                    (x.Status == "Draft" || x.Status == "Approved"))
                    .SumAsync(x => (decimal?)x.Amount, token) ?? 0m;
                if (amount <= 0m || alreadyPreparedAmount + amount > invoice.Outstanding)
                    throw new InvalidOperationException("The source-linked credit and all other draft or approved credits cannot exceed the invoice's remaining receivable.");
                await Db.AcquireTransactionLockAsync($"docno:{companyId:N}:AR-CN", token);
                var count = await Db.ArCreditNotes.IgnoreQueryFilters().CountAsync(x => x.CompanyId == companyId, token);
                var revenueAccounts = prepared.Select(x => x.InvoiceLine.GlAccountId).Distinct().ToArray();
                var cn = new ArCreditNote
                {
                    CompanyId = companyId,
                    CreditNoteNo = $"CN-{DateTime.UtcNow:yyyy}-{count + 1:D5}",
                    ArInvoiceId = invoice.Id,
                    CustomerId = invoice.CustomerId,
                    CustomerReturnId = customerReturn.Id,
                    Amount = amount,
                    Reason = reason.Trim(),
                    PreparedBy = userId,
                    CreatedBy = userId,
                    RevenueReversalAccountId = revenueAccounts.Length == 1 ? revenueAccounts[0] : null,
                    ArControlAccountId = arControlAccountId,
                    VatOutputAccountId = vatOutputAccountId
                };
                Db.ArCreditNotes.Add(cn);
                foreach (var row in prepared)
                    Db.ArCreditNoteLines.Add(new ArCreditNoteLine
                    {
                        CompanyId = companyId,
                        ArCreditNoteId = cn.Id,
                        CustomerReturnLineId = row.ReturnLine.Id,
                        ArInvoiceLineId = row.InvoiceLine.Id,
                        Quantity = row.Quantity,
                        NetAmount = row.Net,
                        VatAmount = row.Vat,
                        TotalAmount = row.Net + row.Vat,
                        CreatedBy = userId
                    });
                Audit.Record(companyId, userId, "CreditNote.ReturnLinkedCreated", "AR", nameof(ArCreditNote), cn.Id, null,
                    new { cn.CreditNoteNo, cn.CustomerReturnId, cn.Amount, LineCount = prepared.Count });
                await Db.SaveChangesAsync(token);
                return cn;
            }, ct);

        public Task<ArCreditNote> ApproveCreditNoteAsync(Guid companyId, Guid id, Guid approver, CancellationToken ct = default) =>
            Db.InTransactionAsync(async token =>
            {
                await Db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                var invoiceId = await Db.ArCreditNotes.AsNoTracking()
                    .Where(x => x.Id == id && x.CompanyId == companyId)
                    .Select(x => (Guid?)x.ArInvoiceId).FirstOrDefaultAsync(token)
                    ?? throw new InvalidOperationException("Credit note not found.");
                await Db.AcquireTransactionLockAsync($"ar-settlement:{companyId:N}:{invoiceId:N}", token);
                var cn = await Db.ArCreditNotes.FirstOrDefaultAsync(x => x.Id == id && x.CompanyId == companyId && x.ArInvoiceId == invoiceId, token)
                    ?? throw new InvalidOperationException("Credit note not found.");
                if (cn.Status != "Draft") throw new InvalidOperationException("Only draft credit notes can be approved.");
                var approvalInvoice = await Db.ArInvoices.FirstOrDefaultAsync(x =>
                    x.Id == invoiceId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("The original invoice was not found.");
                if (approvalInvoice.Status is not (InvoiceStatus.Posted or InvoiceStatus.Partial))
                    throw new InvalidOperationException("Only an open posted invoice can have a credit note approved.");
                var preparedCreditTotal = await Db.ArCreditNotes.Where(x =>
                    x.CompanyId == companyId && x.ArInvoiceId == invoiceId &&
                    (x.Status == "Draft" || x.Status == "Approved"))
                    .SumAsync(x => (decimal?)x.Amount, token) ?? 0m;
                if (preparedCreditTotal > approvalInvoice.Outstanding)
                    throw new InvalidOperationException("Draft and approved credit notes now exceed the invoice's remaining receivable; reconcile the credits before approval.");
                if (!cn.CustomerReturnId.HasValue && await Db.ArCreditNotes.AnyAsync(x =>
                    x.CompanyId == companyId && x.ArInvoiceId == invoiceId && x.CustomerReturnId != null &&
                    x.Status != "Cancelled" && x.Status != "Rejected", token))
                    throw new InvalidOperationException("This invoice has return-linked credits; reconcile the aggregate credit before proceeding.");
                if (cn.CustomerReturnId.HasValue && await Db.ArCreditNotes.AnyAsync(x =>
                    x.CompanyId == companyId && x.ArInvoiceId == invoiceId && x.CustomerReturnId == null &&
                    x.Status != "Cancelled" && x.Status != "Rejected", token))
                    throw new InvalidOperationException("An aggregate credit note exists for this invoice; reconcile it before approving a return-linked credit.");
                await RequireApprovalAsync(companyId, approver, "ArCreditNote", cn.Amount, cn.PreparedBy, token);
                cn.Status = "Approved"; cn.ApprovedBy = approver;
                Audit.Record(companyId, approver, "CreditNote.Approved", "AR", nameof(ArCreditNote), cn.Id, null, new { cn.Amount });
                await Db.SaveChangesAsync(token); return cn;
            }, ct);

        public Task<ArCreditNote> PostCreditNoteAsync(Guid companyId, Guid id, Guid userId, CancellationToken ct = default) =>
            Db.InTransactionAsync(async token =>
            {
                await Db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                // Read only the immutable source key before taking the shared settlement lock.
                // Loading a tracked note before waiting would retain stale status after another post.
                var invoiceId = await Db.ArCreditNotes.AsNoTracking()
                    .Where(x => x.Id == id && x.CompanyId == companyId)
                    .Select(x => (Guid?)x.ArInvoiceId).FirstOrDefaultAsync(token)
                    ?? throw new InvalidOperationException("Credit note not found.");
                // Receipts use this same lock, so a receipt and a credit cannot both consume
                // the same outstanding balance. Reload the note only after acquiring it.
                await Db.AcquireTransactionLockAsync($"ar-settlement:{companyId:N}:{invoiceId:N}", token);
                var cn = await Db.ArCreditNotes.FirstOrDefaultAsync(x => x.Id == id && x.CompanyId == companyId && x.ArInvoiceId == invoiceId, token)
                    ?? throw new InvalidOperationException("Credit note not found.");
                if (cn.Status != "Approved") throw new InvalidOperationException("Only approved credit notes can be posted.");
                if (!cn.CustomerReturnId.HasValue && await Db.ArCreditNotes.AnyAsync(x =>
                    x.CompanyId == companyId && x.ArInvoiceId == invoiceId && x.CustomerReturnId != null &&
                    x.Status != "Cancelled" && x.Status != "Rejected", token))
                    throw new InvalidOperationException("This invoice has return-linked credits; reconcile the aggregate credit before proceeding.");
                if (cn.CustomerReturnId.HasValue && await Db.ArCreditNotes.AnyAsync(x =>
                    x.CompanyId == companyId && x.ArInvoiceId == invoiceId && x.CustomerReturnId == null &&
                    x.Status != "Cancelled" && x.Status != "Rejected", token))
                    throw new InvalidOperationException("An aggregate credit note exists for this invoice; reconcile it before posting a return-linked credit.");
                var inv = await Db.ArInvoices.FirstAsync(i => i.Id == cn.ArInvoiceId && i.CompanyId == companyId, token);
                if (inv.Status is not (InvoiceStatus.Posted or InvoiceStatus.Partial))
                    throw new InvalidOperationException("Only an open posted invoice can be credited.");
                if (cn.Amount > inv.Outstanding) throw new InvalidOperationException("The invoice's outstanding balance is now lower than the credit amount.");
                var approvedCreditTotal = await Db.ArCreditNotes.Where(x =>
                    x.CompanyId == companyId && x.ArInvoiceId == invoiceId && x.Status == "Approved")
                    .SumAsync(x => (decimal?)x.Amount, token) ?? 0m;
                if (approvedCreditTotal > inv.Outstanding)
                    throw new InvalidOperationException("Approved credit notes now exceed the invoice's remaining receivable; reconcile the settlement before posting.");
                List<GlLineRequest> lines;
                if (cn.CustomerReturnId.HasValue)
                {
                    var sourceLines = await Db.ArCreditNoteLines.Where(x =>
                        x.CompanyId == companyId && x.ArCreditNoteId == cn.Id).ToListAsync(token);
                    if (sourceLines.Count == 0 || sourceLines.Sum(x => x.TotalAmount) != cn.Amount)
                        throw new InvalidOperationException("The return-linked credit note lines do not reconcile to the header amount.");
                    var invoiceLines = await Db.ArInvoiceLines.Where(x =>
                        sourceLines.Select(y => y.ArInvoiceLineId).Contains(x.Id)).ToDictionaryAsync(x => x.Id, token);
                    if (invoiceLines.Count != sourceLines.Select(x => x.ArInvoiceLineId).Distinct().Count())
                        throw new InvalidOperationException("An original invoice line for this credit note is missing.");
                    lines = sourceLines.GroupBy(x => invoiceLines[x.ArInvoiceLineId].GlAccountId)
                        .Select(group => new GlLineRequest(group.Key, group.Sum(x => x.NetAmount), 0m,
                            inv.Currency, inv.ExchangeRate, null, $"Returned goods revenue reversal: {cn.CreditNoteNo}"))
                        .ToList();
                    var sourceVat = sourceLines.Sum(x => x.VatAmount);
                    if (sourceVat > 0m)
                    {
                        if (!cn.VatOutputAccountId.HasValue || cn.VatOutputAccountId != inv.VatOutputAccountId)
                            throw new InvalidOperationException("The return credit VAT account must match the original posted invoice.");
                        lines.Add(new GlLineRequest(cn.VatOutputAccountId.Value, sourceVat, 0m,
                            inv.Currency, inv.ExchangeRate, null, "Source-line VAT output reversed"));
                    }
                    lines.Add(new GlLineRequest(cn.ArControlAccountId!.Value, 0m, cn.Amount,
                        inv.Currency, inv.ExchangeRate, null, $"Receivable reduced: {inv.InvoiceNo}"));
                }
                else
                {
                    var vat = inv.VatAmount > 0 && inv.Total > 0 ? Math.Round(cn.Amount * inv.VatAmount / inv.Total, 2, MidpointRounding.ToEven) : 0m;
                    var net = cn.Amount - vat;
                    lines = new List<GlLineRequest> { new(cn.RevenueReversalAccountId!.Value, net, 0, inv.Currency, inv.ExchangeRate, null, $"Credit note {cn.CreditNoteNo}") };
                    if (vat > 0) lines.Add(new GlLineRequest(cn.VatOutputAccountId!.Value, vat, 0, inv.Currency, inv.ExchangeRate, null, "VAT output reversed"));
                    lines.Add(new GlLineRequest(cn.ArControlAccountId!.Value, 0, cn.Amount, inv.Currency, inv.ExchangeRate, null, $"Receivable reduced: {inv.InvoiceNo}"));
                }
                var je = await Gl.PostAsync(companyId, DateTime.UtcNow.Date, JournalSource.AR, $"Credit note {cn.CreditNoteNo}", cn.CreditNoteNo, lines, token, userId);
                inv.Outstanding -= cn.Amount; inv.Status = inv.Outstanding == 0 ? InvoiceStatus.Paid : InvoiceStatus.Partial;
                cn.Status = "Posted"; cn.JournalEntryId = je.Id;
                Audit.Record(companyId, userId, "CreditNote.Posted", "AR", nameof(ArCreditNote), cn.Id, null, new { je.EntryNo });
                await Db.SaveChangesAsync(token); return cn;
            }, ct);

        public Task<List<ArCreditNote>> ListCreditNotesAsync(Guid companyId, CancellationToken ct = default) =>
            Db.ArCreditNotes.Where(n => n.CompanyId == companyId).OrderByDescending(n => n.CreatedAt).Take(300).ToListAsync(ct);

        // ---- expected credit loss ----
        public Task<List<EclLossRate>> ReplaceLossRatesAsync(Guid companyId, IReadOnlyList<(int From, int To, decimal Pct)> buckets, Guid userId, CancellationToken ct = default)
        {
            if (buckets.Count == 0) throw new InvalidOperationException("Provide at least one bucket.");
            var ordered = buckets.OrderBy(b => b.From).ToList();
            if (ordered[0].From != 0) throw new InvalidOperationException("The first bucket must start at 0 days.");
            for (var i = 0; i < ordered.Count; i++)
            {
                if (ordered[i].From < 0 || ordered[i].To < ordered[i].From ||
                    ordered[i].Pct < 0m || ordered[i].Pct > 100m)
                    throw new InvalidOperationException("Each bucket needs a non-negative start, To >= From and a rate between 0 and 100.");
                if (i > 0 && ordered[i].From != ordered[i - 1].To + 1)
                    throw new InvalidOperationException("Buckets must be contiguous with no gaps or overlaps.");
            }

            return Db.InTransactionAsync(async token =>
            {
                await Db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await Db.AcquireTransactionLockAsync($"ar:ecl-loss-rates:{companyId:N}", token);
                var latest = await Db.EclLossRates.Where(r => r.CompanyId == companyId)
                    .Select(r => (DateTime?)r.EffectiveFrom).MaxAsync(token);
                var effectiveFrom = DateTime.UtcNow;
                if (latest.HasValue && effectiveFrom <= latest.Value)
                    effectiveFrom = latest.Value.AddTicks(1);

                // Preserve prior versions: historical ECL runs must be reproducible with the
                // loss-rate matrix that was effective on their own reporting date.
                var rows = ordered.Select(b => new EclLossRate
                {
                    CompanyId = companyId, FromDays = b.From, ToDays = b.To,
                    LossRatePct = b.Pct, EffectiveFrom = effectiveFrom,
                    IsActive = true, CreatedBy = userId
                }).ToList();
                Db.EclLossRates.AddRange(rows);
                Audit.Record(companyId, userId, "Ecl.RatesVersioned", "AR", nameof(EclLossRate),
                    Guid.Empty, null, new { effectiveFrom, buckets = ordered });
                await Db.SaveChangesAsync(token);
                return rows;
            }, ct);
        }

        public Task<EclProvisionRun> CalculateAsync(Guid companyId, DateTime asOf,
            Guid badDebtExpenseAccountId, Guid allowanceAccountId, Guid userId, CancellationToken ct = default)
        {
            if (asOf == default || asOf.Date > DateTime.UtcNow.Date || userId == Guid.Empty)
                throw new InvalidOperationException("An ECL reporting date no later than today and an authenticated preparer are required.");
            asOf = DateTime.SpecifyKind(asOf.Date, DateTimeKind.Utc);
            return Db.InTransactionAsync(async token =>
            {
                await Db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await Db.AcquireTransactionLockAsync($"ar:ecl-provision:{companyId:N}:{asOf:yyyyMMdd}", token);
                if (await Db.EclProvisionRuns.AnyAsync(run => run.CompanyId == companyId &&
                    run.AsOfDate == asOf.Date, token))
                    throw new InvalidOperationException("An ECL provision run already exists for this company and reporting date. Use the controlled correction/reversal workflow rather than creating a duplicate run.");
                return await CalculateCoreAsync(companyId, asOf, badDebtExpenseAccountId,
                    allowanceAccountId, userId, token);
            }, ct);
        }

        private async Task<EclProvisionRun> CalculateCoreAsync(Guid companyId, DateTime asOf, Guid badDebtExpenseAccountId, Guid allowanceAccountId, Guid userId, CancellationToken ct = default)
        {
            var rateVersions = await Db.EclLossRates.AsNoTracking()
                .Where(r => r.CompanyId == companyId && r.EffectiveFrom.Date <= asOf.Date)
                .Select(r => new { r.EffectiveFrom, r.FromDays, r.ToDays, r.LossRatePct })
                .ToListAsync(ct);
            var selectedMatrix = ValuationRules.SelectEffectiveLossRateMatrix(
                rateVersions.Select(r => (r.EffectiveFrom, r.FromDays, r.ToDays, r.LossRatePct)), asOf);
            var rates = selectedMatrix.Select(r => new EclLossRate
            {
                CompanyId = companyId, FromDays = r.FromDays, ToDays = r.ToDays,
                LossRatePct = r.LossRatePct, EffectiveFrom = rateVersions.Max(x => x.EffectiveFrom)
            }).ToList();
            await EnsureAccountsAsync(companyId, ct, badDebtExpenseAccountId, allowanceAccountId);
            // Use the same historical source-evidence and IAS 21 closing-rate population
            // as the IFRS 9 disclosure engine. Current invoice.Outstanding values are not a
            // reporting-date population when receipts or credit notes were posted later.
            var populationService = new NotesToFinancialStatementsService(
                Db, new ArService(Db, Gl), new ApService(Db, Gl));
            var population = await populationService.GetReceivableCreditLossPopulationAsync(companyId, asOf.Date, ct);
            var lastBucketEnd = rates.Max(r => r.ToDays);
            var balances = population.Exposures.Select(x => new ReceivableBalance(
                x.CustomerReference, Math.Min(Math.Max(0, x.DaysPastDue), lastBucketEnd), x.Exposure)).ToList();
            var matrix = rates.Select(r => new AgeingBucket(r.FromDays, r.ToDays, r.LossRatePct)).ToList();
            var required = ExpectedCreditLoss.Provision(balances, matrix);
            var totalReceivables = population.Exposures.Sum(x => x.Exposure);
            // A backdated reporting run must roll forward from the latest posted
            // allowance strictly before its own reporting date, never from a later close.
            var previous = await Db.EclProvisionRuns.Where(r => r.CompanyId == companyId &&
                    r.Status == "Posted" && r.AsOfDate < asOf.Date)
                .OrderByDescending(r => r.AsOfDate)
                .Select(r => (decimal?)r.RequiredAllowance)
                .FirstOrDefaultAsync(ct) ?? 0m;
            var run = new EclProvisionRun
            {
                CompanyId = companyId, AsOfDate = asOf.Date, TotalReceivables = totalReceivables,
                RequiredAllowance = required, PreviousAllowance = previous, Movement = required - previous,
                MatrixSnapshotJson = JsonSerializer.Serialize(new
                {
                    functionalCurrency = population.Basis.Currency,
                    lossRateMatrix = matrix,
                    sourceEvidenceReferences = population.Basis.SourceEvidenceReferences,
                    exposures = population.Exposures
                }),
                BadDebtExpenseAccountId = badDebtExpenseAccountId, AllowanceAccountId = allowanceAccountId,
                CreatedBy = userId
            };
            Db.EclProvisionRuns.Add(run);
            Audit.Record(companyId, userId, "Ecl.Calculated", "AR", nameof(EclProvisionRun), run.Id, null, new { required, previous });
            await Db.SaveChangesAsync(ct); return run;
        }

        public Task<EclProvisionRun> ApproveRunAsync(Guid companyId, Guid id, Guid approver, CancellationToken ct = default) =>
            Db.InTransactionAsync(async token =>
            {
                await Db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await Db.AcquireTransactionLockAsync($"ar:ecl-provision-run:{companyId:N}:{id:N}", token);
                var r = await Db.EclProvisionRuns.FirstOrDefaultAsync(x =>
                    x.Id == id && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Provision run not found.");
                await Db.Entry(r).ReloadAsync(token);
                if (r.Status != "Draft")
                    throw new InvalidOperationException("Only draft runs can be approved.");
                if (approver == Guid.Empty || approver == r.CreatedBy)
                    throw new InvalidOperationException("The ECL preparer and approver must be different authenticated users.");
                await RequireApprovalAsync(companyId, approver, "EclProvision", Math.Abs(r.Movement), r.CreatedBy, token);
                r.Status = "Approved";
                r.ApprovedBy = approver;
                Audit.Record(companyId, approver, "Ecl.Approved", "AR", nameof(EclProvisionRun),
                    r.Id, null, new { r.Movement });
                await Db.SaveChangesAsync(token);
                return r;
            }, ct);

        public Task<EclProvisionRun> PostRunAsync(Guid companyId, Guid id, Guid userId, CancellationToken ct = default) =>
            Db.InTransactionAsync(async token =>
            {
                await Db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await Db.AcquireTransactionLockAsync($"ar:ecl-provision-run:{companyId:N}:{id:N}", token);
                var r = await Db.EclProvisionRuns.FirstOrDefaultAsync(x =>
                    x.Id == id && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Provision run not found.");
                await Db.Entry(r).ReloadAsync(token);
                if (r.Status != "Approved" || !r.ApprovedBy.HasValue)
                    throw new InvalidOperationException("Only independently approved ECL runs can be posted.");
                if (userId == Guid.Empty || userId == r.CreatedBy ||
                    userId == r.ApprovedBy || r.CreatedBy == r.ApprovedBy)
                    throw new InvalidOperationException("The ECL preparer, approver and posting user must be independent authenticated users.");
                // A later posted allowance or a changed opening allowance makes this
                // snapshot stale. Never post a historical movement out of sequence.
                if (await Db.EclProvisionRuns.AnyAsync(x => x.CompanyId == companyId &&
                    x.Status == "Posted" && x.AsOfDate >= r.AsOfDate && x.Id != r.Id, token))
                    throw new InvalidOperationException("A later or same-date ECL allowance is already posted; use a controlled correction.");
                var openingAllowance = await Db.EclProvisionRuns.Where(x => x.CompanyId == companyId &&
                    x.Status == "Posted" && x.AsOfDate < r.AsOfDate)
                    .OrderByDescending(x => x.AsOfDate).Select(x => (decimal?)x.RequiredAllowance)
                    .FirstOrDefaultAsync(token) ?? 0m;
                if (openingAllowance != r.PreviousAllowance || r.Movement != r.RequiredAllowance - openingAllowance)
                    throw new InvalidOperationException("The ECL opening allowance has changed; recalculate through a controlled correction before posting.");
                if (r.Movement != 0m)
                {
                    var functionalCurrency = await Db.Companies.Where(c => c.Id == companyId)
                        .Select(c => c.FunctionalCurrency).SingleOrDefaultAsync(token);
                    if (string.IsNullOrWhiteSpace(functionalCurrency) ||
                        functionalCurrency.Trim().Length != 3 ||
                        functionalCurrency.Trim().Any(ch => ch < 'A' || ch > 'Z'))
                        throw new InvalidOperationException("A valid company functional currency is required for ECL posting.");
                    functionalCurrency = functionalCurrency.Trim().ToUpperInvariant();

                    var expenseAccountId = r.BadDebtExpenseAccountId
                        ?? throw new InvalidOperationException("The ECL run has no bad-debt expense account.");
                    var allowanceAccountId = r.AllowanceAccountId
                        ?? throw new InvalidOperationException("The ECL run has no loss-allowance account.");
                    var accounts = await Db.GlAccounts.Where(account =>
                        account.CompanyId == companyId &&
                        (account.Id == expenseAccountId || account.Id == allowanceAccountId) &&
                        account.IsActive && account.IsPostable).ToListAsync(token);
                    var expense = accounts.SingleOrDefault(account => account.Id == expenseAccountId);
                    var allowance = accounts.SingleOrDefault(account => account.Id == allowanceAccountId);
                    if (expense == null || expense.Type != GlAccountType.Expense)
                        throw new InvalidOperationException("The ECL bad-debt account must remain active, postable, same-company and Expense type.");
                    if (allowance == null || allowance.Type != GlAccountType.Asset)
                        throw new InvalidOperationException("The ECL loss-allowance account must remain active, postable, same-company and Asset type.");
                    if (expenseAccountId == allowanceAccountId)
                        throw new InvalidOperationException("The ECL expense and loss-allowance accounts must be different.");

                    var amt = Math.Abs(r.Movement);
                    var increase = r.Movement > 0;
                    var je = await Gl.PostAsync(companyId, r.AsOfDate, JournalSource.Provision,
                        "Expected credit loss allowance", $"ECL-{r.AsOfDate:yyyyMMdd}-{r.Id.ToString("N")[..6]}",
                        new[]
                        {
                            new GlLineRequest(increase ? expenseAccountId : allowanceAccountId,
                                amt, 0, functionalCurrency, 1m, null, "ECL movement"),
                            new GlLineRequest(increase ? allowanceAccountId : expenseAccountId,
                                0, amt, functionalCurrency, 1m, null, "ECL movement")
                        }, token, userId);
                    r.JournalEntryId = je.Id;
                }
                r.Status = "Posted";
                Audit.Record(companyId, userId, "Ecl.Posted", "AR", nameof(EclProvisionRun),
                    r.Id, null, new { r.Movement });
                await Db.SaveChangesAsync(token);
                return r;
            }, ct);

        public Task<List<EclProvisionRun>> ListRunsAsync(Guid companyId, CancellationToken ct = default) =>
            Db.EclProvisionRuns.Where(r => r.CompanyId == companyId).OrderByDescending(r => r.AsOfDate).Take(100).ToListAsync(ct);

        /// <summary>Customer statement: open invoices with age, for sending to the customer (spec 17).</summary>
        public async Task<object> StatementAsync(Guid companyId, Guid customerId, DateTime asOf, CancellationToken ct = default)
        {
            var c = await Db.Customers.FirstOrDefaultAsync(x => x.Id == customerId && x.CompanyId == companyId, ct) ?? throw new InvalidOperationException("Customer not found.");
            var endExclusive = ReportingDates.EndExclusive(asOf);
            // This operational statement uses current outstanding balances, not a historical ledger reconstruction.
            // Exclude invoices not yet issued at the requested date and expose the basis to callers.
            var open = await Db.ArInvoices.Where(i => i.CompanyId == companyId && i.CustomerId == customerId && i.InvoiceDate < endExclusive && i.Outstanding > 0 && (i.Status == InvoiceStatus.Posted || i.Status == InvoiceStatus.Partial)).OrderBy(i => i.InvoiceDate).ToListAsync(ct);
            return new
            {
                Customer = new { c.Id, c.Name, c.Code }, AsOf = asOf.Date, CreditLimit = c.CreditLimit, Currency = c.Currency,
                Basis = "Current outstanding balances for invoices issued by the requested date; not a historical balance reconstruction.",
                Items = open.Select(i => new { i.InvoiceNo, i.InvoiceDate, i.DueDate, i.Currency, i.Total, i.Outstanding, DaysOverdue = Math.Max(0, (asOf.Date - i.DueDate.Date).Days) }),
                OutstandingByCurrency = open.GroupBy(i => i.Currency).Select(g => new { Currency = g.Key, Amount = g.Sum(i => i.Outstanding) }).ToArray(),
                TotalOutstanding = open.Select(i => i.Currency).Distinct().Count() <= 1 ? (decimal?)open.Sum(i => i.Outstanding) : null
            };
        }
    }
}
