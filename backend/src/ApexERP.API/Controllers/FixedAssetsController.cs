using ApexERP.Application.Security;
using ApexERP.API.Authorization;
using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.API.Controllers
{
    public record RegisterAssetRequest(string AssetNo, string Name, Guid CategoryId, DateTime AcquisitionDate,
        decimal AcquisitionCost, DepreciationMethod Method, int UsefulLifeMonths, decimal ResidualValue, Guid? CostCentreId,
        Guid? ParentAssetId = null, Guid? AcquisitionJournalLineId = null, string? AssetTagValue = null,
        DateTime? AvailableForUseDate = null);
    public record DisposeAssetRequest(DateTime DisposalDate, decimal Proceeds, Guid BankOrReceivableAccountId, Guid GainLossAccountId);
    public record RunDepreciationRequest(DateTime PeriodDate);
    public record RevaluationLossAccountRequest(Guid AccountId);
    public record PrepareComponentAllocationRequest(Guid ParentAssetId, DateTime AllocationDate, string Reason, List<AssetComponentAllocationRequest> Allocations);
    public record StartAssetVerificationBatchRequest(string? Location);
    public record RecordAssetVerificationScanRequest(string ScannedTagValue, string? ObservedConditionNotes = null);

    [Route("api/v1/fixed-assets")]
    public class FixedAssetsController : ApiControllerBase
    {
        private readonly ApexErpDbContext _db;
        private readonly FixedAssetService _assets;
        private readonly AuditService _audit;
        private readonly AssetVerificationService _verification;

        public FixedAssetsController(ApexErpDbContext db, FixedAssetService assets, AuditService audit,
            AssetVerificationService verification)
        {
            _db = db;
            _assets = assets;
            _audit = audit;
            _verification = verification;
        }

        [HttpGet("asset-verification/batches")]
        [HasPermission(Permissions.FixedAssetsRead)]
        public async Task<IActionResult> GetAssetVerificationBatches(CancellationToken ct)
        {
            var batches = await _db.AssetVerificationBatches.AsNoTracking()
                .Where(x => x.CompanyId == CompanyId)
                .OrderByDescending(x => x.VerificationDate).ThenByDescending(x => x.BatchNo)
                .Take(100)
                .Select(x => new
                {
                    x.Id, x.BatchNo, x.VerificationDate, x.Location, x.PerformedBy,
                    IsComplete = x.IsComplete || _db.AuditLogs.Any(a =>
                        a.CompanyId == CompanyId && a.EntityType == nameof(AssetVerificationBatch) &&
                        a.EntityId == x.Id && a.Action == "AssetVerificationBatch.Completed"),
                    ScanCount = _db.AssetVerificationScans.Count(s => s.AssetVerificationBatchId == x.Id)
                }).ToListAsync(ct);
            return Ok(batches);
        }

        [HttpGet("asset-verification/batches/{batchId:guid}")]
        [HasPermission(Permissions.FixedAssetsRead)]
        public async Task<IActionResult> GetAssetVerificationBatch(Guid batchId, CancellationToken ct)
        {
            var batch = await _db.AssetVerificationBatches.AsNoTracking()
                .Where(x => x.CompanyId == CompanyId && x.Id == batchId)
                .Select(x => new
                {
                    x.Id, x.BatchNo, x.VerificationDate, x.Location, x.PerformedBy,
                    IsComplete = x.IsComplete || _db.AuditLogs.Any(a =>
                        a.CompanyId == CompanyId && a.EntityType == nameof(AssetVerificationBatch) &&
                        a.EntityId == x.Id && a.Action == "AssetVerificationBatch.Completed"),
                    Scans = _db.AssetVerificationScans.Where(s => s.AssetVerificationBatchId == x.Id)
                        .OrderBy(s => s.ScannedAt).ThenBy(s => s.Id)
                        .Select(s => new
                        {
                            s.Id, s.FixedAssetId, s.ScannedTagValue, s.Result,
                            s.ConditionNotes, s.ScannedAt
                        }).ToList()
                }).FirstOrDefaultAsync(ct);
            return batch == null ? NotFound() : Ok(batch);
        }

        [HttpPost("asset-verification/batches")]
        [HasPermission(Permissions.FixedAssetsWrite)]
        public async Task<IActionResult> StartAssetVerificationBatch(
            StartAssetVerificationBatchRequest request, CancellationToken ct)
        {
            try
            {
                var batch = await _verification.StartBatchAsync(CompanyId, request.Location, UserId, ct);
                return CreatedAtAction(nameof(GetAssetVerificationBatch),
                    new { batchId = batch.Id }, batch);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("asset-verification/batches/{batchId:guid}/scans")]
        [HasPermission(Permissions.FixedAssetsWrite)]
        public async Task<IActionResult> RecordAssetVerificationScan(Guid batchId,
            RecordAssetVerificationScanRequest request, CancellationToken ct)
        {
            try
            {
                var scan = await _verification.RecordScanAsync(CompanyId, batchId,
                    request.ScannedTagValue, request.ObservedConditionNotes, ct, UserId);
                return Ok(scan);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("asset-verification/batches/{batchId:guid}/complete")]
        [HasPermission(Permissions.FixedAssetsWrite)]
        public async Task<IActionResult> CompleteAssetVerificationBatch(Guid batchId, CancellationToken ct)
        {
            try
            {
                var batch = await _verification.CompleteBatchAsync(CompanyId, batchId, ct, UserId);
                return Ok(new
                {
                    batch.Id, batch.BatchNo, batch.VerificationDate, batch.Location,
                    batch.PerformedBy, IsComplete = true, Scans = batch.Scans
                });
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpGet("reconciliation/lifecycle")]
        [HasPermission(Permissions.FixedAssetsRead)]
        public async Task<IActionResult> GetLifecycleReconciliation(CancellationToken ct)
        {
            var reconciliation = await _assets.GetLifecycleReconciliationAsync(CompanyId, ct);
            return Ok(reconciliation);
        }

        [HttpGet("categories")]
        public async Task<IActionResult> GetCategories() =>
            Ok(await _db.AssetCategories.Where(c => c.CompanyId == CompanyId).OrderBy(c => c.Name).ToListAsync());

        [HttpGet("accounting-settings/revaluation-loss")]
        public async Task<IActionResult> GetRevaluationLossAccount(CancellationToken ct)
        {
            var setting = await _db.CompanySettings.FirstOrDefaultAsync(x =>
                x.CompanyId == CompanyId && x.Key == "fixed-assets.revaluationLossAccountId", ct);
            return Ok(new { accountId = Guid.TryParse(setting?.Value, out var id) ? id : (Guid?)null });
        }

        [HttpPut("accounting-settings/revaluation-loss")]
        public async Task<IActionResult> SetRevaluationLossAccount(RevaluationLossAccountRequest request, CancellationToken ct)
        {
            if (request.AccountId == Guid.Empty || !await _db.GlAccounts.AnyAsync(x =>
                x.Id == request.AccountId && x.CompanyId == CompanyId && x.IsActive &&
                x.IsPostable && x.Type == GlAccountType.Expense, ct))
                return BadRequest(new { error = "Select an active, postable same-company Expense account." });

            await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"fixed-assets:revaluation-loss-account:{CompanyId:N}", token);
                var setting = await _db.CompanySettings.FirstOrDefaultAsync(x =>
                    x.CompanyId == CompanyId && x.Key == "fixed-assets.revaluationLossAccountId", token);
                if (setting == null)
                    _db.CompanySettings.Add(new CompanySetting
                    {
                        CompanyId = CompanyId, Key = "fixed-assets.revaluationLossAccountId",
                        Value = request.AccountId.ToString("D")
                    });
                else setting.Value = request.AccountId.ToString("D");
                await _db.SaveChangesAsync(token);
            }, ct);
            return Ok(new { accountId = request.AccountId });
        }

        [HttpPost("categories")]
        public async Task<IActionResult> CreateCategory([FromBody] AssetCategory c, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(c.Name) || c.DefaultUsefulLifeMonths <= 0 ||
                !Enum.IsDefined(typeof(DepreciationMethod), c.DefaultMethod))
                return BadRequest(new { error = "A category name, supported depreciation method and positive default useful life are required." });
            if (await _db.AssetCategories.AnyAsync(x => x.CompanyId == CompanyId && x.Name == c.Name.Trim(), ct))
                return Conflict(new { error = "The asset category name already exists in this company." });
            var accounts = await _db.GlAccounts.Where(a => a.CompanyId == CompanyId && a.IsActive &&
                new[] { c.AssetAccountId, c.DepreciationExpenseAccountId, c.AccumulatedDepreciationAccountId }.Contains(a.Id))
                .ToListAsync(ct);
            if (accounts.Count != 3 ||
                !accounts.Any(a => a.Id == c.AssetAccountId && a.Type == GlAccountType.Asset) ||
                !accounts.Any(a => a.Id == c.DepreciationExpenseAccountId && a.Type == GlAccountType.Expense) ||
                !accounts.Any(a => a.Id == c.AccumulatedDepreciationAccountId && a.Type == GlAccountType.Asset))
                return BadRequest(new { error = "Select same-company GL accounts: asset and accumulated depreciation accounts must be Asset type; depreciation expense must be Expense type." });
            if (c.RevaluationSurplusEquityAccountId.HasValue && !await _db.GlAccounts.AnyAsync(a =>
                a.Id == c.RevaluationSurplusEquityAccountId.Value && a.CompanyId == CompanyId && a.Type == GlAccountType.Equity, ct))
                return BadRequest(new { error = "The revaluation surplus account must be an Equity account in this company." });

            c.Id = Guid.NewGuid();
            c.CompanyId = CompanyId;
            c.Name = c.Name.Trim();
            _db.AssetCategories.Add(c);
            await _db.SaveChangesAsync(ct);
            return Ok(c);
        }

        [HttpGet("assets")]
        public async Task<IActionResult> GetAssets() =>
            Ok(await _db.FixedAssets.Include(a => a.Category).Where(a => a.CompanyId == CompanyId)
                .OrderBy(a => a.AssetNo).ToListAsync());

        [HttpPost("assets")]
        public async Task<IActionResult> RegisterAsset(RegisterAssetRequest req, CancellationToken ct)
        {
            try
            {
                var asset = await _assets.RegisterAssetAsync(CompanyId, req.AssetNo, req.Name, req.CategoryId, req.AcquisitionDate,
                    req.AcquisitionCost, req.Method, req.UsefulLifeMonths, req.ResidualValue, req.CostCentreId, ct,
                    req.ParentAssetId, req.AcquisitionJournalLineId, req.AssetTagValue, req.AvailableForUseDate);
                return Ok(asset);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpGet("assets/{id}/depreciation-schedule")]
        public async Task<IActionResult> GetDepreciationSchedule(Guid id, CancellationToken ct)
        {
            if (!await _db.FixedAssets.AnyAsync(a => a.Id == id && a.CompanyId == CompanyId, ct))
                return NotFound();
            return Ok(await _db.DepreciationEntries.Where(d => d.CompanyId == CompanyId && d.FixedAssetId == id)
                .OrderBy(d => d.PeriodDate).ToListAsync(ct));
        }

        [HttpGet("component-allocations/{batchId}")]
        [HasPermission(Permissions.FixedAssetsRead)]
        public async Task<IActionResult> GetComponentAllocation(Guid batchId, CancellationToken ct)
        {
            var allocations = await _db.FixedAssetComponentAllocations
                .Where(x => x.CompanyId == CompanyId && x.BatchId == batchId)
                .OrderBy(x => x.ComponentAssetId).ToListAsync(ct);
            return allocations.Count == 0 ? NotFound() : Ok(allocations);
        }

        [HttpPost("component-allocations")]
        [HasPermission(Permissions.FixedAssetsWrite)]
        public async Task<IActionResult> PrepareComponentAllocation(PrepareComponentAllocationRequest request,
            CancellationToken ct)
        {
            try
            {
                var batchId = await _assets.PrepareComponentCostAllocationAsync(CompanyId,
                    request.ParentAssetId, request.AllocationDate, request.Reason,
                    request.Allocations, UserId, ct);
                _audit.Record(CompanyId, UserId, "FixedAsset.ComponentAllocationPrepared",
                    "FixedAssets", nameof(FixedAssetComponentAllocation), batchId,
                    before: null, after: new { request.ParentAssetId, request.AllocationDate,
                        request.Reason, ComponentCount = request.Allocations.Count });
                await _db.SaveChangesAsync(ct);
                return CreatedAtAction(nameof(GetComponentAllocation), new { batchId }, new { batchId });
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("component-allocations/{batchId}/post")]
        [HasPermission(Permissions.FixedAssetsWrite)]
        public async Task<IActionResult> PostComponentAllocation(Guid batchId, CancellationToken ct)
        {
            try
            {
                var result = await _assets.PostComponentCostAllocationAsync(CompanyId, batchId, UserId, ct);
                var journalId = result.Select(x => x.JournalEntryId).FirstOrDefault(x => x.HasValue);
                _audit.Record(CompanyId, UserId, "FixedAsset.ComponentAllocationPosted",
                    "FixedAssets", nameof(FixedAssetComponentAllocation), batchId,
                    before: new { Status = "Draft" },
                    after: new { Status = "Posted", JournalEntryId = journalId,
                        ComponentCount = result.Count });
                await _db.SaveChangesAsync(ct);
                return Ok(result);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("run-depreciation")]
        [HasPermission(Permissions.FixedAssetsDepreciate)]
        public async Task<IActionResult> RunDepreciation(RunDepreciationRequest req, CancellationToken ct)
        {
            try
            {
                var entries = await _assets.RunMonthlyDepreciationAsync(CompanyId, req.PeriodDate, ct);
                return Ok(new { count = entries.Count, totalAmount = entries.Sum(e => e.Amount), entries });
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("assets/{id}/dispose")]
        [HasPermission(Permissions.FixedAssetsDispose)]
        public async Task<IActionResult> Dispose(Guid id, DisposeAssetRequest req, CancellationToken ct)
        {
            try
            {
                var asset = await _assets.DisposeAsync(CompanyId, id, req.DisposalDate, req.Proceeds,
                    req.BankOrReceivableAccountId, req.GainLossAccountId, ct);
                return Ok(asset);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }
    }
}