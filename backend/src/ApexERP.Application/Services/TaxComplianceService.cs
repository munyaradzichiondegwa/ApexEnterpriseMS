using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services
{
    public record VatReturnResult(decimal OutputVat, decimal InputVat, decimal NetVatPayable, DateTime PeriodStart, DateTime PeriodEnd);
    public record WhtReportLine(string SupplierName, string InvoiceNo, decimal GrossAmount, decimal WhtRate, decimal WhtAmount);

    /// <summary>PRD Module 9 (ZW Tax Compliance): rules-based ZIMRA VAT return generation (Output
    /// VAT from AR - Input VAT from AP = net payable) and WHT reporting for certificate issuance.
    /// VAT and WHT source rows must be backed by a same-company posted journal. Actual e-filing submission
    /// to the ZIMRA portal is a placeholder -- see README.</summary>
    public class TaxComplianceService
    {
        private readonly ApexErpDbContext _db;

        public TaxComplianceService(ApexErpDbContext db)
        {
            _db = db;
        }

        public async Task<VatReturnResult> GenerateVatReturnAsync(Guid companyId, DateTime periodStart, DateTime periodEnd, CancellationToken ct = default)
        {
            var (start, endExclusive) = PeriodBounds(periodStart, periodEnd);
            var outputVat = await _db.ArInvoices
                .Where(i => i.CompanyId == companyId && i.Status != InvoiceStatus.Draft && i.Status != InvoiceStatus.Cancelled
                            && i.JournalEntryId.HasValue
                            && _db.JournalEntries.Any(j => j.Id == i.JournalEntryId.Value &&
                                j.CompanyId == companyId && j.Status == JournalStatus.Posted)
                            && i.InvoiceDate >= start && i.InvoiceDate < endExclusive)
                .SumAsync(i => i.VatAmount, ct);

            var inputVat = await _db.ApInvoices
                .Where(i => i.CompanyId == companyId && i.Status != InvoiceStatus.Draft && i.Status != InvoiceStatus.Cancelled
                            && i.JournalEntryId.HasValue
                            && _db.JournalEntries.Any(j => j.Id == i.JournalEntryId.Value &&
                                j.CompanyId == companyId && j.Status == JournalStatus.Posted)
                            && i.InvoiceDate >= start && i.InvoiceDate < endExclusive)
                .SumAsync(i => i.VatAmount, ct);

            return new VatReturnResult(outputVat, inputVat, outputVat - inputVat, start, endExclusive.AddTicks(-1));
        }

        public async Task<List<WhtReportLine>> GenerateWhtReportAsync(Guid companyId, DateTime periodStart, DateTime periodEnd, CancellationToken ct = default)
        {
            var (start, endExclusive) = PeriodBounds(periodStart, periodEnd);
            var invoices = await _db.ApInvoices
                .Include(i => i.Supplier)
                .Where(i => i.CompanyId == companyId && i.WhtAmount > 0
                            && i.InvoiceDate >= start && i.InvoiceDate < endExclusive
                            && i.Status != InvoiceStatus.Draft && i.Status != InvoiceStatus.Cancelled
                            && i.JournalEntryId.HasValue
                            && _db.JournalEntries.Any(j => j.Id == i.JournalEntryId.Value &&
                                j.CompanyId == companyId && j.Status == JournalStatus.Posted))
                .ToListAsync(ct);

            return invoices.Select(i => new WhtReportLine(
                i.Supplier?.Name ?? "Unknown",
                i.InvoiceNo,
                i.Subtotal,
                // Supplier rates can change after an invoice is captured. Reconstruct the effective
                // rate from the immutable invoice WHT amount and VAT-exclusive base, not today's master data.
                i.Subtotal > 0m ? Math.Round(i.WhtAmount / i.Subtotal, 6) : 0m,
                i.WhtAmount
            )).ToList();
        }

        private static (DateTime Start, DateTime EndExclusive) PeriodBounds(DateTime periodStart, DateTime periodEnd)
        {
            if (periodStart.Date > periodEnd.Date)
                throw new ArgumentException("The reporting period start must not be after its end.");
            return (ReportingDates.StartInclusive(periodStart), ReportingDates.EndExclusive(periodEnd));
        }

        /// <summary>Computes realised FX gain/loss for a settled AR/AP transaction (paid at a different
        /// rate than invoiced) -- used by the FX revaluation batch job at period end.</summary>
        public decimal CalculateRealisedFxGainLoss(decimal foreignAmount, decimal invoicedRate, decimal settlementRate)
        {
            var invoicedBase = foreignAmount * invoicedRate;
            var settledBase = foreignAmount * settlementRate;
            return Math.Round(settledBase - invoicedBase, 6); // positive = gain, negative = loss
        }
    }
}
