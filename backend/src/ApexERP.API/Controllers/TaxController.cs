using System.Text;
using ApexERP.Application.Services;
using ApexERP.Domain.Entities;
using ApexERP.Domain.Common;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.API.Controllers
{
    public sealed record CreateTaxCodeRequest(string Code, string Name, decimal Rate, TaxType Type,
        DateTime EffectiveFrom, DateTime? EffectiveTo = null);
    public sealed record ZimbabweDswtCertificateRequest(string CertificateNumber, DateTime IssuedAt);
    public sealed record ZimbabweDswtRemittanceRequest(DateTime RemittedAt, string EvidenceReference);
    public sealed record ZimbabweDswtApPaymentReconciliationRequest(Guid ApPaymentId);
    public sealed record ZimbabweDswtBankReconciliationRequest(Guid StatementTransactionId);
    public sealed record ZimbabweEcotFilingPrepareRequest(Guid OperatorId, int TaxYear, int Quarter, int ReturnVersion);

    [Route("api/v1/tax")]
    public class TaxController : ApiControllerBase
    {
        private readonly ApexErpDbContext _db;
        private readonly TaxComplianceService _tax;
        private readonly ZimbabweDswtWithholdingRegisterService _dswt;
        private readonly ZimbabweDswtFilingWorkflowService _dswtFilings;
        private readonly ZimbabweElectronicCommerceTaxRegisterService _ecot;
        private readonly ZimbabweElectronicCommerceFilingWorkflowService _ecotFilings;

        public TaxController(ApexErpDbContext db, TaxComplianceService tax,
            ZimbabweDswtWithholdingRegisterService dswt, ZimbabweDswtFilingWorkflowService dswtFilings,
            ZimbabweElectronicCommerceTaxRegisterService ecot,
            ZimbabweElectronicCommerceFilingWorkflowService ecotFilings)
        {
            _db = db;
            _tax = tax;
            _dswt = dswt;
            _dswtFilings = dswtFilings;
            _ecot = ecot;
            _ecotFilings = ecotFilings;
        }

        [HttpGet("codes")]
        public async Task<IActionResult> GetTaxCodes() => Ok(await _db.TaxCodes.Where(t => t.CompanyId == CompanyId).ToListAsync());

        [HttpPost("codes")]
        public async Task<IActionResult> CreateTaxCode([FromBody] CreateTaxCodeRequest request, CancellationToken ct)
        {
            var code = request.Code?.Trim().ToUpperInvariant();
            var name = request.Name?.Trim();
            if (code is null || code.Length is < 2 or > 50 || name is null || name.Length is < 2 or > 150 ||
                request.Rate is < 0m or > 1m || !Enum.IsDefined(request.Type) || request.EffectiveFrom == default ||
                (request.EffectiveTo.HasValue && request.EffectiveTo.Value.Date < request.EffectiveFrom.Date))
                return BadRequest(new { error = "Tax code, name, rate, type or effective-date range is invalid." });

            return await _db.InTransactionAsync<IActionResult>(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(CompanyId, token);
                await _db.AcquireTransactionLockAsync($"tax-code:{CompanyId:N}:{code}", token);
                if (await _db.TaxCodes.AnyAsync(x => x.CompanyId == CompanyId && x.Code == code, token))
                    return Conflict(new { error = "A tax code with this code already exists in the company." });

                var taxCode = new TaxCode
                {
                    CompanyId = CompanyId, Code = code, Name = name, Rate = request.Rate,
                    Type = request.Type, EffectiveFrom = request.EffectiveFrom.Date,
                    EffectiveTo = request.EffectiveTo?.Date, IsActive = true
                };
                _db.TaxCodes.Add(taxCode);
                await _db.SaveChangesAsync(token);
                return Ok(taxCode);
            }, ct);
        }

        /// <summary>ZIMRA VAT return: Output VAT (from AR sales) minus Input VAT (from AP purchases)
        /// for the period = net amount payable/(refundable). Actual e-filing submission to the
        /// ZIMRA portal is a placeholder integration -- see README "External Integrations".</summary>
        [HttpGet("vat-return")]
        public async Task<IActionResult> GetVatReturn([FromQuery] DateTime from, [FromQuery] DateTime to, CancellationToken ct)
        {
            try { return Ok(await _tax.GenerateVatReturnAsync(CompanyId, from, to, ct)); }
            catch (ArgumentException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpGet("wht-report")]
        public async Task<IActionResult> GetWhtReport([FromQuery] DateTime from, [FromQuery] DateTime to, CancellationToken ct)
        {
            try { return Ok(await _tax.GenerateWhtReportAsync(CompanyId, from, to, ct)); }
            catch (ArgumentException ex) { return BadRequest(new { error = ex.Message }); }
        }
        /// <summary>Records an intermediary-confirmed DSWT deduction with its source evidence.</summary>
        [HttpPost("dswt/withholdings")]
        public async Task<IActionResult> RecordDswtWithholding([FromBody] ZimbabweDswtRecordRequest request)
        {
            var record = await _dswt.RecordWithholdingAsync(CompanyId, request);
            return Ok(record);
        }


        /// <summary>Returns a USD-validated DSWT monthly preparation summary; it does not submit to TaRMS.</summary>
        [HttpGet("dswt/monthly-return")]
        public async Task<IActionResult> GetDswtMonthlyReturn(
            [FromQuery] int year, [FromQuery] int month, [FromQuery] string tin)
        {
            try
            {
                return Ok(await _dswt.GenerateMonthlyReturnSummaryAsync(CompanyId, year, month, tin));
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                return BadRequest(new { error = ex.Message });
            }
        }

        /// <summary>Downloads the monthly DSWT preparation schedule as CSV for review before TaRMS filing.</summary>
        [HttpGet("dswt/monthly-return.csv")]
        public async Task<IActionResult> ExportDswtMonthlyReturnCsv(
            [FromQuery] int year, [FromQuery] int month, [FromQuery] string tin)
        {
            try
            {
                var csv = await _dswt.GenerateMonthlyReturnCsvAsync(CompanyId, year, month, tin);
                return File(System.Text.Encoding.UTF8.GetBytes(csv), "text/csv",
                    $"DSWT_{year}_{month:00}_preparation.csv");
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            {
                return BadRequest(new { error = ex.Message });
            }
        }

        /// <summary>Returns the company-scoped DSWT monthly register for reconciliation and TaRMS preparation.</summary>
        [HttpGet("dswt/monthly-register")]
        public async Task<IActionResult> GetDswtMonthlyRegister([FromQuery] int year, [FromQuery] int month)
        {
            return Ok(await _dswt.GenerateMonthlyRegisterAsync(CompanyId, year, month));
        }


        [HttpPut("dswt/withholdings/{id:guid}/ap-payment-reconciliation")]
        public async Task<IActionResult> ReconcileDswtToApPayment(Guid id, [FromBody] ZimbabweDswtApPaymentReconciliationRequest request)
        {
            return Ok(await _dswt.ReconcileToApPaymentAsync(CompanyId, id, request.ApPaymentId));
        }


        [HttpPut("dswt/withholdings/{id:guid}/bank-reconciliation")]
        public async Task<IActionResult> ReconcileDswtToBankStatement(Guid id, [FromBody] ZimbabweDswtBankReconciliationRequest request)
        {
            return Ok(await _dswt.ReconcileToBankStatementAsync(CompanyId, id, request.StatementTransactionId));
        }

        [HttpPut("dswt/withholdings/{id:guid}/certificate")]
        public async Task<IActionResult> IssueDswtCertificate(Guid id, [FromBody] ZimbabweDswtCertificateRequest request)
        {
            return Ok(await _dswt.IssueCertificateAsync(CompanyId, id, request.CertificateNumber, request.IssuedAt));
        }

        [HttpPut("dswt/withholdings/{id:guid}/remittance")]
        public async Task<IActionResult> MarkDswtRemitted(Guid id, [FromBody] ZimbabweDswtRemittanceRequest request)
        {
            return Ok(await _dswt.MarkRemittedToZimraAsync(CompanyId, id, request.RemittedAt, request.EvidenceReference));
        }

        /// <summary>Creates an immutable DSWT return snapshot for subsequent manual TaRMS filing.</summary>
        [HttpPost("dswt/filings/prepare")]
        public async Task<IActionResult> PrepareDswtFiling(
            [FromBody] ZimbabweDswtFilingPreparationRequest request, CancellationToken ct)
        {
            try { return Ok(await _dswtFilings.PrepareAsync(CompanyId, request, ct)); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            { return BadRequest(new { error = ex.Message }); }
        }

        [HttpGet("dswt/filings/{id:guid}")]
        public async Task<IActionResult> GetDswtFiling(Guid id, CancellationToken ct)
        {
            var filing = await _dswtFilings.GetAsync(CompanyId, id, ct);
            return filing is null ? NotFound() : Ok(filing);
        }

        /// <summary>Records a human-confirmed TaRMS submission and its evidence; no API transmission occurs.</summary>
        [HttpPut("dswt/filings/{id:guid}/submission")]
        public async Task<IActionResult> MarkDswtFilingSubmitted(
            Guid id, [FromBody] ZimbabweDswtFilingSubmissionRequest request, CancellationToken ct)
        {
            try { return Ok(await _dswtFilings.MarkSubmittedAsync(CompanyId, id, request, ct)); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPut("dswt/filings/{id:guid}/acknowledgement")]
        public async Task<IActionResult> RecordDswtFilingAcknowledgement(
            Guid id, [FromBody] ZimbabweDswtFilingAcknowledgementRequest request, CancellationToken ct)
        {
            try { return Ok(await _dswtFilings.RecordAcknowledgementAsync(CompanyId, id, request, ct)); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPut("dswt/filings/{id:guid}/payment")]
        public async Task<IActionResult> ConfirmDswtFilingPayment(
            Guid id, [FromBody] ZimbabweDswtFilingPaymentRequest request, CancellationToken ct)
        {
            try { return Ok(await _dswtFilings.ConfirmPaymentAsync(CompanyId, id, request, ct)); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            { return BadRequest(new { error = ex.Message }); }
        }
        /// <summary>Creates a foreign operator profile for the separate 5% operator-level ECOT.</summary>
        [HttpPost("ecot/operators")]
        public async Task<IActionResult> CreateEcotOperator(
            [FromBody] ZimbabweEcotOperatorRequest request, CancellationToken ct)
        {
            try { return Ok(await _ecot.CreateOperatorAsync(CompanyId, request, ct)); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            { return BadRequest(new { error = ex.Message }); }
        }

        [HttpGet("ecot/operators/{id:guid}")]
        public async Task<IActionResult> GetEcotOperator(Guid id, CancellationToken ct)
        {
            var item = await _ecot.GetOperatorAsync(CompanyId, id, ct);
            return item is null ? NotFound() : Ok(item);
        }

        [HttpPut("ecot/operators/{id:guid}/representative")]
        public async Task<IActionResult> RecordEcotRepresentative(
            Guid id, [FromBody] ZimbabweEcotRepresentativeAppointmentRequest request, CancellationToken ct)
        {
            try { return Ok(await _ecot.RecordRepresentativeAppointmentAsync(CompanyId, id, request, ct)); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("ecot/operators/{id:guid}/revenues")]
        public async Task<IActionResult> RecordEcotRevenue(
            Guid id, [FromBody] ZimbabweEcotRevenueRequest request, CancellationToken ct)
        {
            try { return Ok(await _ecot.RecordRevenueAsync(CompanyId, id, request, ct)); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            { return BadRequest(new { error = ex.Message }); }
        }

        [HttpGet("ecot/operators/{id:guid}/quarterly-return")]
        public async Task<IActionResult> GetEcotQuarterlyReturn(
            Guid id, [FromQuery] int taxYear, [FromQuery] int quarter, CancellationToken ct)
        {
            try { return Ok(await _ecot.GenerateQuarterlySummaryAsync(CompanyId, id, taxYear, quarter, ct)); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            { return BadRequest(new { error = ex.Message }); }
        }

        [HttpGet("ecot/operators/{id:guid}/quarterly-return.csv")]
        public async Task<IActionResult> ExportEcotQuarterlyReturn(
            Guid id, [FromQuery] int taxYear, [FromQuery] int quarter, CancellationToken ct)
        {
            try
            {
                var csv = await _ecot.GenerateQuarterlyCsvAsync(CompanyId, id, taxYear, quarter, ct);
                return File(Encoding.UTF8.GetBytes(csv), "text/csv",
                    $"ECOT-{taxYear}-Q{quarter}.csv");
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("ecot/operators/{id:guid}/revenues/{recordId:guid}/reverse")]
        public async Task<IActionResult> ReverseEcotRevenue(
            Guid id, Guid recordId, [FromBody] ZimbabweEcotRevenueReversalRequest request, CancellationToken ct)
        {
            try { return Ok(await _ecot.ReverseRevenueAsync(CompanyId, id, recordId, request, ct)); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            { return BadRequest(new { error = ex.Message }); }
        }

        /// <summary>Creates an immutable quarterly ECOT return snapshot for manual TaRMS filing.</summary>
        [HttpPost("ecot/filings/prepare")]
        public async Task<IActionResult> PrepareEcotFiling(
            [FromBody] ZimbabweEcotFilingPrepareRequest request, CancellationToken ct)
        {
            try
            {
                return Ok(await _ecotFilings.PrepareAsync(CompanyId, request.OperatorId,
                    new ZimbabweEcotFilingPreparationRequest(request.TaxYear, request.Quarter, request.ReturnVersion), ct));
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            { return BadRequest(new { error = ex.Message }); }
        }

        [HttpGet("ecot/filings/{id:guid}")]
        public async Task<IActionResult> GetEcotFiling(Guid id, CancellationToken ct)
        {
            var filing = await _ecotFilings.GetAsync(CompanyId, id, ct);
            return filing is null ? NotFound() : Ok(filing);
        }

        /// <summary>Records a human-confirmed TaRMS filing; no direct electronic submission occurs.</summary>
        [HttpPut("ecot/filings/{id:guid}/submission")]
        public async Task<IActionResult> MarkEcotFilingSubmitted(
            Guid id, [FromBody] ZimbabweEcotFilingSubmissionRequest request, CancellationToken ct)
        {
            try { return Ok(await _ecotFilings.MarkSubmittedAsync(CompanyId, id, request, ct)); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPut("ecot/filings/{id:guid}/acknowledgement")]
        public async Task<IActionResult> RecordEcotFilingAcknowledgement(
            Guid id, [FromBody] ZimbabweEcotFilingAcknowledgementRequest request, CancellationToken ct)
        {
            try { return Ok(await _ecotFilings.RecordAcknowledgementAsync(CompanyId, id, request, ct)); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPut("ecot/filings/{id:guid}/payment")]
        public async Task<IActionResult> ConfirmEcotFilingPayment(
            Guid id, [FromBody] ZimbabweEcotFilingPaymentRequest request, CancellationToken ct)
        {
            try { return Ok(await _ecotFilings.ConfirmPaymentAsync(CompanyId, id, request, ct)); }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
            { return BadRequest(new { error = ex.Message }); }
        }

    }
}
