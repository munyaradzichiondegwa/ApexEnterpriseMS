using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services
{
    public record VatReturnResult(decimal OutputVat, decimal InputVat, decimal NetVatPayable, DateTime PeriodStart, DateTime PeriodEnd);
    public record WhtReportLine(string SupplierName, string InvoiceNo, decimal GrossAmount,
        decimal WhtRate, decimal WhtAmount, bool IsReversal = false);

    /// <summary>
    /// Tax returns use immutable invoice amounts and exact same-company posted journal evidence.
    /// A controlled AP reversal contributes the original invoice movement on its invoice date and
    /// an equal negative movement on the reversal journal date; the reversal is never silently lost.
    /// </summary>
    public class TaxComplianceService
    {
        private readonly ApexErpDbContext _db;

        public TaxComplianceService(ApexErpDbContext db) => _db = db;

        public async Task<VatReturnResult> GenerateVatReturnAsync(
            Guid companyId, DateTime periodStart, DateTime periodEnd, CancellationToken ct = default)
        {
            var (start, endExclusive) = PeriodBounds(periodStart, periodEnd);
            var outputVat = await _db.ArInvoices
                .Where(i => i.CompanyId == companyId && i.Status != InvoiceStatus.Draft &&
                    i.Status != InvoiceStatus.Cancelled && i.JournalEntryId.HasValue &&
                    _db.JournalEntries.Any(j => j.Id == i.JournalEntryId.Value &&
                        j.CompanyId == companyId && j.Source == JournalSource.AR &&
                        j.Status == JournalStatus.Posted && j.Reference == i.InvoiceNo &&
                        j.EntryDate.Date == i.InvoiceDate.Date) &&
                    i.InvoiceDate >= start && i.InvoiceDate < endExclusive)
                .SumAsync(i => i.VatAmount, ct);

            var apInvoices = await LoadApTaxInvoicesAsync(companyId, start, endExclusive, ct);
            var inputVat = apInvoices.Sum(x =>
                (x.IncludeOriginal ? x.Invoice.VatAmount : 0m) -
                (x.IncludeReversal ? x.Invoice.VatAmount : 0m));
            return new VatReturnResult(outputVat, inputVat, outputVat - inputVat,
                start, endExclusive.AddTicks(-1));
        }

        public async Task<List<WhtReportLine>> GenerateWhtReportAsync(
            Guid companyId, DateTime periodStart, DateTime periodEnd, CancellationToken ct = default)
        {
            var (start, endExclusive) = PeriodBounds(periodStart, periodEnd);
            var apInvoices = await LoadApTaxInvoicesAsync(companyId, start, endExclusive, ct);
            var result = new List<WhtReportLine>();
            foreach (var item in apInvoices)
            {
                var invoice = item.Invoice;
                var supplierName = invoice.Supplier?.Name ?? "Unknown";
                if (item.IncludeOriginal && invoice.WhtAmount > 0m)
                    result.Add(new WhtReportLine(supplierName, invoice.InvoiceNo, invoice.Subtotal,
                        invoice.Subtotal > 0m ? Math.Round(invoice.WhtAmount / invoice.Subtotal, 6) : 0m,
                        invoice.WhtAmount));
                if (item.IncludeReversal && invoice.WhtAmount > 0m)
                    result.Add(new WhtReportLine(supplierName, invoice.InvoiceNo, -invoice.Subtotal,
                        invoice.Subtotal > 0m ? Math.Round(invoice.WhtAmount / invoice.Subtotal, 6) : 0m,
                        -invoice.WhtAmount, true));
            }
            return result.OrderBy(x => x.InvoiceNo, StringComparer.Ordinal)
                .ThenBy(x => x.IsReversal).ToList();
        }

        private sealed record ApTaxMovement(ApInvoice Invoice, bool IncludeOriginal, bool IncludeReversal);

        private async Task<List<ApTaxMovement>> LoadApTaxInvoicesAsync(
            Guid companyId, DateTime start, DateTime endExclusive, CancellationToken ct)
        {
            var invoices = await _db.ApInvoices.AsNoTracking().Include(x => x.Supplier)
                .Where(x => x.CompanyId == companyId &&
                    (x.InvoiceDate >= start && x.InvoiceDate < endExclusive ||
                     x.ReversalJournalEntryId.HasValue))
                .ToListAsync(ct);
            var journalIds = invoices.SelectMany(x => new[] { x.JournalEntryId, x.ReversalJournalEntryId })
                .Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToList();
            var journals = journalIds.Count == 0
                ? new Dictionary<Guid, JournalEntry>()
                : await _db.JournalEntries.AsNoTracking().Include(x => x.Lines)
                    .Where(x => x.CompanyId == companyId && journalIds.Contains(x.Id))
                    .ToDictionaryAsync(x => x.Id, ct);

            var result = new List<ApTaxMovement>();
            foreach (var invoice in invoices)
            {
                if (!invoice.JournalEntryId.HasValue ||
                    !journals.TryGetValue(invoice.JournalEntryId.Value, out var original) ||
                    original.Source != JournalSource.AP ||
                    original.Reference != invoice.InvoiceNo ||
                    original.EntryDate.Date != invoice.InvoiceDate.Date)
                    continue;

                var hasReversal = invoice.ReversalJournalEntryId.HasValue;
                JournalEntry? reversal = null;
                if (hasReversal)
                {
                    if (!journals.TryGetValue(invoice.ReversalJournalEntryId!.Value, out reversal) ||
                        original.Status != JournalStatus.Reversed ||
                        reversal.Source != JournalSource.AP ||
                        reversal.Status != JournalStatus.Posted ||
                        reversal.ReversalOfId != original.Id ||
                        reversal.Reference != original.Reference ||
                        !HasExactOppositeLines(original, reversal))
                        continue;
                }
                else if (invoice.Status is not (InvoiceStatus.Posted or InvoiceStatus.Partial or InvoiceStatus.Paid) ||
                         original.Status != JournalStatus.Posted)
                {
                    continue;
                }

                var includeOriginal = invoice.InvoiceDate >= start && invoice.InvoiceDate < endExclusive;
                var includeReversal = reversal != null &&
                    reversal.EntryDate >= start && reversal.EntryDate < endExclusive;
                if (includeOriginal || includeReversal)
                    result.Add(new ApTaxMovement(invoice, includeOriginal, includeReversal));
            }
            return result;
        }

        private static bool HasExactOppositeLines(JournalEntry original, JournalEntry reversal)
        {
            if (original.Lines.Count == 0 || original.Lines.Count != reversal.Lines.Count)
                return false;
            var remaining = reversal.Lines.ToList();
            foreach (var source in original.Lines)
            {
                var matches = remaining.Where(candidate =>
                    candidate.GlAccountId == source.GlAccountId &&
                    candidate.Debit == source.Credit && candidate.Credit == source.Debit &&
                    candidate.BaseDebit == source.BaseCredit && candidate.BaseCredit == source.BaseDebit &&
                    string.Equals(candidate.Currency, source.Currency, StringComparison.OrdinalIgnoreCase) &&
                    candidate.ExchangeRate == source.ExchangeRate &&
                    candidate.CostCentreId == source.CostCentreId &&
                    candidate.FundCentreId == source.FundCentreId &&
                    candidate.GrantId == source.GrantId &&
                    candidate.TaxCodeId == source.TaxCodeId &&
                    candidate.ProjectId == source.ProjectId).ToList();
                if (matches.Count != 1) return false;
                remaining.Remove(matches[0]);
            }
            return remaining.Count == 0 &&
                Math.Abs(reversal.Lines.Sum(x => x.Debit) - original.Lines.Sum(x => x.Credit)) <= 0.005m &&
                Math.Abs(reversal.Lines.Sum(x => x.Credit) - original.Lines.Sum(x => x.Debit)) <= 0.005m;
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
