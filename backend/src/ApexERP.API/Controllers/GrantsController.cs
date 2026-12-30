using ApexERP.Domain.Common;
using ApexERP.Application.Services;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.API.Controllers
{
    public record CreateGrantRequest(string GrantNo, string Title, Guid DonorCustomerId, decimal AwardAmount, string Currency,
        DateTime StartDate, DateTime EndDate, decimal IndirectCostRatePct, string RestrictionsJson, bool EnforceRestriction);
    public record SetBudgetLineRequest(Guid GlAccountId, int Year, int? Month, decimal Amount, Guid? CostCentreId = null);
    public record IndirectCostRecoveryRequest(DateTime PeriodDate, Guid IndirectCostExpenseAccountId, Guid OverheadRecoveryIncomeAccountId);
    public record CreateSubAwardRequest(string SubAwardeeName, Guid? VendorId, decimal Amount, string Currency, DateTime StartDate, DateTime EndDate, string? ReportingRequirements);
    public record RecordDisbursementRequest(decimal Amount, DateTime Date, Guid? ApPaymentId);
    public record CreateDistributionRequest(Guid BeneficiaryId, DateTime DistributionDate, string ItemsOrServices, decimal Quantity);
    public record UpdateCloseoutRequest(bool AllExpendituresPosted, bool SubAwardsClosed, bool IndirectCostCalculated,
        bool FinalReportGenerated, decimal? SurplusAmount, string? SurplusDisposition);
    public record FrameworkGrantAccountingRequest(string JurisdictionCode, string FrameworkCode,
        DateTime AsOfDate, DateTime PeriodStart, DateTime PeriodEnd, GrantAccountingInput Input);

    [Route("api/v1/grants")]
    public class GrantsController : ApiControllerBase
    {
        private readonly ApexErpDbContext _db;
        private readonly GrantService _grants;

        public GrantsController(ApexErpDbContext db, GrantService grants)
        {
            _db = db;
            _grants = grants;
        }

        [HttpGet]
        public async Task<IActionResult> GetGrants() => Ok(await _db.Grants.Where(g => g.CompanyId == CompanyId).ToListAsync());

        [HttpPost]
        public async Task<IActionResult> CreateGrant(CreateGrantRequest req)
        {
            try
            {
                var grant = await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireCompanyAccountingConfigurationLockAsync(CompanyId, token);
                    await _db.AcquireTransactionLockAsync($"grant-number:{CompanyId:N}:{req.GrantNo.Trim()}", token);
                    return await _grants.CreateGrantAsync(CompanyId, req.GrantNo, req.Title,
                    req.DonorCustomerId, req.AwardAmount, req.Currency, req.StartDate, req.EndDate, req.IndirectCostRatePct,
                    req.RestrictionsJson, req.EnforceRestriction, token);
                });
                return Ok(grant);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("{id}/budget-lines")]
        public async Task<IActionResult> SetBudgetLine(Guid id, SetBudgetLineRequest req)
        {
            try
            {
                var line = await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireTransactionLockAsync($"grant-budget-line:{CompanyId:N}:{id:N}:{req.GlAccountId:N}:{req.CostCentreId?.ToString("N") ?? "unallocated"}:{req.Year}:{req.Month}", token);
                    return await _grants.SetBudgetLineAsync(CompanyId, id, req.GlAccountId, req.Year, req.Month, req.Amount, req.CostCentreId, token);
                });
                return Ok(line);
            }
            catch (InvalidOperationException ex) { return NotFound(new { error = ex.Message }); }
        }

        [HttpGet("{id}/budget-vs-actual")]
        public async Task<IActionResult> GetBudgetVsActual(Guid id)
        {
            try { return Ok(await _grants.GetBudgetVsActualAsync(CompanyId, id)); }
            catch (InvalidOperationException ex) { return NotFound(new { error = ex.Message }); }
        }

        [HttpPost("{id}/indirect-cost-recovery")]
        public async Task<IActionResult> RecoverIndirectCost(Guid id, IndirectCostRecoveryRequest req)
        {
            try
            {
                var je = await _grants.CalculateAndPostIndirectCostRecoveryAsync(CompanyId, id, req.PeriodDate, req.IndirectCostExpenseAccountId, req.OverheadRecoveryIncomeAccountId);
                return Ok(je);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpGet("{id}/donor-report")]
        public async Task<IActionResult> GetDonorReport(Guid id, [FromQuery] DateTime from, [FromQuery] DateTime to)
        {
            if (from == default || to < from) return BadRequest(new { error = "A valid donor-report date range is required." });
            try { return Ok(await _grants.GenerateDonorReportAsync(CompanyId, id, from, to)); }
            catch (InvalidOperationException ex) { return NotFound(new { error = ex.Message }); }
        }

        [HttpPost("{id}/framework-accounting")]
        public async Task<IActionResult> ExecuteFrameworkAccounting(Guid id, [FromBody] FrameworkGrantAccountingRequest req)
        {
            try
            {
                var result = await _grants.ExecuteFrameworkGrantAccountingAsync(CompanyId, id,
                    req.JurisdictionCode, req.FrameworkCode, req.AsOfDate, req.PeriodStart, req.PeriodEnd, req.Input);
                return Ok(result);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        // ---- Sub-awards ----
        [HttpGet("{id}/sub-awards")]
        public async Task<IActionResult> GetSubAwards(Guid id) => Ok(await _db.SubAwards.Where(s => s.GrantId == id && s.CompanyId == CompanyId).ToListAsync());

        [HttpPost("{id}/sub-awards")]
        public async Task<IActionResult> CreateSubAward(Guid id, CreateSubAwardRequest req)
        {
            try
            {
                var result = await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireCompanyAccountingConfigurationLockAsync(CompanyId, token);
                    await _db.AcquireTransactionLockAsync($"grant-subaward:{CompanyId:N}:{id:N}", token);
                    return await _grants.CreateSubAwardAsync(CompanyId, id, req.SubAwardeeName, req.VendorId, req.Amount, req.Currency, req.StartDate, req.EndDate, req.ReportingRequirements, token);
                });
                return Ok(result);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("sub-awards/{subAwardId}/disbursements")]
        public async Task<IActionResult> RecordDisbursement(Guid subAwardId, RecordDisbursementRequest req)
        {
            try { return Ok(await _grants.RecordDisbursementAsync(CompanyId, subAwardId, req.Amount, req.Date, req.ApPaymentId)); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        // ---- Beneficiaries & Distributions ----
        [HttpGet("beneficiaries")]
        public async Task<IActionResult> GetBeneficiaries() => Ok(await _db.Beneficiaries.Where(b => b.CompanyId == CompanyId).ToListAsync());

        [HttpPost("beneficiaries")]
        public async Task<IActionResult> CreateBeneficiary([FromBody] Beneficiary b)
        {
            b.CompanyId = CompanyId;
            _db.Beneficiaries.Add(b);
            await _db.SaveChangesAsync();
            return Ok(b);
        }

        [HttpPost("{id}/distributions")]
        public async Task<IActionResult> CreateDistribution(Guid id, CreateDistributionRequest req)
        {
            if (req.BeneficiaryId == Guid.Empty || string.IsNullOrWhiteSpace(req.ItemsOrServices) || req.Quantity <= 0m)
                return BadRequest(new { error = "A same-company beneficiary, distribution description and positive quantity are required." });
            var grant = await _db.Grants.FirstOrDefaultAsync(g => g.Id == id && g.CompanyId == CompanyId && g.Status == GrantStatus.Active);
            if (req.DistributionDate == default || grant == null || req.DistributionDate.Date < grant.StartDate.Date || req.DistributionDate.Date > grant.EndDate.Date ||
                !await _db.Beneficiaries.AnyAsync(b => b.Id == req.BeneficiaryId && b.CompanyId == CompanyId))
                return BadRequest(new { error = "The grant and beneficiary must both belong to this company; the grant must be active." });
            var dist = new Distribution
            {
                CompanyId = CompanyId,
                GrantId = id,
                BeneficiaryId = req.BeneficiaryId,
                DistributionDate = req.DistributionDate,
                ItemsOrServices = req.ItemsOrServices,
                Quantity = req.Quantity
            };
            _db.Distributions.Add(dist);
            await _db.SaveChangesAsync();
            return Ok(dist);
        }

        // ---- Closeout ----
        [HttpPost("{id}/closeout/initiate")]
        public async Task<IActionResult> InitiateCloseout(Guid id)
        {
            try { return Ok(await _db.InTransactionAsync(token => _grants.InitiateCloseoutAsync(CompanyId, id, token))); }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPut("closeout/{checklistId}")]
        public async Task<IActionResult> UpdateCloseout(Guid checklistId, UpdateCloseoutRequest req)
        {
            try
            {
                var checklist = await _grants.UpdateCloseoutChecklistAsync(CompanyId, checklistId, req.AllExpendituresPosted,
                    req.SubAwardsClosed, req.IndirectCostCalculated, req.FinalReportGenerated, req.SurplusAmount, req.SurplusDisposition, UserId);
                return Ok(checklist);
            }
            catch (InvalidOperationException ex) { return NotFound(new { error = ex.Message }); }
        }
    }
}
