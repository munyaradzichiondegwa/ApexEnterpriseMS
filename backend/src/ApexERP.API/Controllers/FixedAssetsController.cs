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
        Guid? ParentAssetId = null, string? AssetTagValue = null);
    public record DisposeAssetRequest(DateTime DisposalDate, decimal Proceeds, Guid BankOrReceivableAccountId, Guid GainLossAccountId);
    public record RunDepreciationRequest(DateTime PeriodDate);
    public record FixedAssetAccountingSettingsRequest(Guid RevaluationLossExpenseAccountId);

    [Route("api/v1/fixed-assets")]
    public class FixedAssetsController : ApiControllerBase
    {
        private readonly ApexErpDbContext _db;
        private readonly FixedAssetService _assets;

        public FixedAssetsController(ApexErpDbContext db, FixedAssetService assets)
        {
            _db = db;
            _assets = assets;
        }

        [HttpGet("accounting-settings")]
        public async Task<IActionResult> GetAccountingSettings(CancellationToken ct)
        {
            var setting = await _db.CompanySettings.FirstOrDefaultAsync(x =>
                x.CompanyId == CompanyId && x.Key == "fixed-assets.accounting.revaluationLossExpenseAccountId", ct);
            return Ok(new
            {
                revaluationLossExpenseAccountId = setting != null && Guid.TryParse(setting.Value, out var id)
                    ? id : (Guid?)null
            });
        }

        [HttpPut("accounting-settings")]
        [HasPermission(Permissions.FixedAssetsRevalue)]
        public async Task<IActionResult> UpdateAccountingSettings(FixedAssetAccountingSettingsRequest request, CancellationToken ct)
        {
            if (request.RevaluationLossExpenseAccountId == Guid.Empty ||
                !await _db.GlAccounts.AnyAsync(a => a.Id == request.RevaluationLossExpenseAccountId &&
                    a.CompanyId == CompanyId && a.IsActive && a.IsPostable && a.Type == GlAccountType.Expense, ct))
                return BadRequest(new { error = "The revaluation loss mapping must reference an active, postable same-company Expense account." });

            await _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"fixed-assets:accounting-settings:{CompanyId:N}", token);
                var setting = await _db.CompanySettings.FirstOrDefaultAsync(x =>
                    x.CompanyId == CompanyId && x.Key == "fixed-assets.accounting.revaluationLossExpenseAccountId", token);
                if (setting == null)
                    _db.CompanySettings.Add(new CompanySetting
                    {
                        CompanyId = CompanyId,
                        Key = "fixed-assets.accounting.revaluationLossExpenseAccountId",
                        Value = request.RevaluationLossExpenseAccountId.ToString()
                    });
                else
                    setting.Value = request.RevaluationLossExpenseAccountId.ToString();
                await _db.SaveChangesAsync(token);
            }, ct);
            return Ok(new { message = "Fixed-asset revaluation loss mapping saved." });
        }

        [HttpGet("categories")]
        public async Task<IActionResult> GetCategories() =>
            Ok(await _db.AssetCategories.Where(c => c.CompanyId == CompanyId).OrderBy(c => c.Name).ToListAsync());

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

        [HttpGet("reconciliation")]
        [HasPermission(Permissions.FixedAssetsRead)]
        public async Task<IActionResult> GetSubledgerReconciliation(CancellationToken ct) =>
            Ok(await _assets.GetSubledgerReconciliationAsync(CompanyId, ct));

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
                    req.ParentAssetId, req.AssetTagValue);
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