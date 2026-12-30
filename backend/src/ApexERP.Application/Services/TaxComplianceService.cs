using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services
{
    public record VatReturnResult(decimal OutputVat, decimal InputVat, decimal NetVatPayable, DateTime PeriodStart, DateTime PeriodEnd, IReadOnlyList<string>? Exceptions = null);
    public record WhtReportLine(string SupplierName, string InvoiceNo, decimal GrossAmount,
        decimal WhtRate, decimal WhtAmount, bool IsReversal = false);
    public record WhtReportResult(IReadOnlyList<WhtReportLine> Lines, IReadOnlyList<string> Exceptions);

    /// <summary>
    /// Tax returns use immutable invoice amounts and exact same-company posted journal evidence.
    /// Controlled AR/AP reversals contribute the original movement on its invoice date and an
    /// equal negative movement on the compensating journal date; reversals are never silently lost.
    /// </summary>
    public class TaxComplianceService
    {
        private readonly ApexErpDbContext _db;

        public TaxComplianceService(ApexErpDbContext db) => _db = db;

        public async Task<VatReturnResult> GenerateVatReturnAsync(
            Guid companyId, DateTime periodStart, DateTime periodEnd, CancellationToken ct = default)
        {
            var (start, endExclusive) = PeriodBounds(periodStart, periodEnd);
            var arInvoices = await LoadArOutputVatInvoicesAsync(companyId, start, endExclusive, ct);
            var arCredits = await LoadArCreditNoteVatCreditsAsync(companyId, start, endExclusive, ct);
            var outputVat = arInvoices.OutputVat - arCredits.CreditVat;
            var apTax = await LoadApTaxInvoicesAsync(companyId, start, endExclusive, ct);
            var inputVat = apTax.Movements.Sum(x =>
                (x.IncludeOriginal ? x.Invoice.VatAmount : 0m) -
                (x.IncludeReversal ? x.Invoice.VatAmount : 0m)) +
                apTax.SupplierCredits.Sum(x =>
                    (x.IncludeReversal ? x.CreditNote.VatAmount : 0m) -
                    (x.IncludeOriginal ? x.CreditNote.VatAmount : 0m));
            var exceptions = arInvoices.Exceptions.Concat(arCredits.Exceptions).Concat(apTax.Exceptions).ToList();
            return new VatReturnResult(outputVat, inputVat, outputVat - inputVat,
                start, endExclusive.AddTicks(-1), exceptions);
        }

        public async Task<WhtReportResult> GenerateWhtReportAsync(
            Guid companyId, DateTime periodStart, DateTime periodEnd, CancellationToken ct = default)
        {
            var (start, endExclusive) = PeriodBounds(periodStart, periodEnd);
            var apTax = await LoadApTaxInvoicesAsync(companyId, start, endExclusive, ct);
            var result = new List<WhtReportLine>();
            foreach (var item in apTax.Movements)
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
            foreach (var item in apTax.SupplierCredits)
            {
                var note = item.CreditNote;
                var rate = note.Subtotal > 0m ? Math.Round(note.WhtAmount / note.Subtotal, 6) : 0m;
                if (item.IncludeOriginal && note.WhtAmount > 0m)
                    result.Add(new WhtReportLine(item.SupplierName, note.CreditNoteNo,
                        -note.Subtotal, rate, -note.WhtAmount));
                if (item.IncludeReversal && note.WhtAmount > 0m)
                    result.Add(new WhtReportLine(item.SupplierName, note.CreditNoteNo,
                        note.Subtotal, rate, note.WhtAmount, true));
            }
            return new WhtReportResult(result.OrderBy(x => x.InvoiceNo, StringComparer.Ordinal)
                .ThenBy(x => x.IsReversal).ToList(), apTax.Exceptions);
        }


        private async Task<(decimal OutputVat, List<string> Exceptions)> LoadArOutputVatInvoicesAsync(
            Guid companyId, DateTime start, DateTime endExclusive, CancellationToken ct)
        {
            var invoices = await _db.ArInvoices.AsNoTracking()
                .Where(x => x.CompanyId == companyId &&
                    ((x.InvoiceDate >= start && x.InvoiceDate < endExclusive) ||
                     x.Status == InvoiceStatus.Cancelled))
                .ToListAsync(ct);
            var journalIds = invoices.Where(x => x.JournalEntryId.HasValue)
                .Select(x => x.JournalEntryId!.Value).Distinct().ToList();
            var journals = journalIds.Count == 0
                ? new Dictionary<Guid, JournalEntry>()
                : await _db.JournalEntries.AsNoTracking().Include(x => x.Lines)
                    .Where(x => x.CompanyId == companyId && journalIds.Contains(x.Id))
                    .ToDictionaryAsync(x => x.Id, ct);
            var reversals = journalIds.Count == 0
                ? new List<JournalEntry>()
                : await _db.JournalEntries.AsNoTracking().Include(x => x.Lines)
                    .Where(x => x.CompanyId == companyId && x.ReversalOfId.HasValue &&
                        journalIds.Contains(x.ReversalOfId.Value))
                    .ToListAsync(ct);
            var reversalsByOriginal = reversals.GroupBy(x => x.ReversalOfId!.Value)
                .ToDictionary(x => x.Key, x => x.ToList());
            var accountIds = invoices.Where(x => x.VatOutputAccountId.HasValue)
                .Select(x => x.VatOutputAccountId!.Value).Distinct().ToList();
            var accounts = accountIds.Count == 0
                ? new Dictionary<Guid, GlAccount>()
                : await _db.GlAccounts.AsNoTracking()
                    .Where(x => x.CompanyId == companyId && accountIds.Contains(x.Id))
                    .ToDictionaryAsync(x => x.Id, ct);

            decimal outputVat = 0m;
            var exceptions = new List<string>();
            foreach (var invoice in invoices)
            {
                // Drafts without a ledger posting are not statutory transactions.
                if (invoice.Status == InvoiceStatus.Draft ||
                    (invoice.Status == InvoiceStatus.Cancelled && !invoice.JournalEntryId.HasValue))
                    continue;
                if (!invoice.JournalEntryId.HasValue ||
                    !journals.TryGetValue(invoice.JournalEntryId.Value, out var journal) ||
                    journal.Source != JournalSource.AR || journal.ReversalOfId.HasValue ||
                    journal.Reference != invoice.InvoiceNo ||
                    journal.EntryDate.Date != invoice.InvoiceDate.Date ||
                    Math.Abs(journal.Lines.Sum(x => x.Debit) - journal.Lines.Sum(x => x.Credit)) > 0.005m)
                {
                    if (invoice.InvoiceDate >= start && invoice.InvoiceDate < endExclusive)
                        exceptions.Add($"AR invoice {invoice.InvoiceNo} has no matching same-company balanced AR source journal and was excluded from output VAT.");
                    continue;
                }

                var hasReversalRows = reversalsByOriginal.TryGetValue(journal.Id, out var reversalRows);
                var validReversal = hasReversalRows && reversalRows!.Count == 1 &&
                    reversalRows[0].Source == JournalSource.AR &&
                    reversalRows[0].Status == JournalStatus.Posted &&
                    reversalRows[0].ReversalOfId == journal.Id &&
                    reversalRows[0].Reference == journal.Reference &&
                    reversalRows[0].EntryDate >= journal.EntryDate &&
                    HasExactOppositeLines(journal, reversalRows[0]);
                JournalEntry? reversal = null;
                if (journal.Status == JournalStatus.Reversed && validReversal &&
                    invoice.Status == InvoiceStatus.Cancelled)
                    reversal = reversalRows![0];
                else if (journal.Status != JournalStatus.Posted || hasReversalRows ||
                    invoice.Status == InvoiceStatus.Cancelled)
                {
                    var reversalInPeriod = hasReversalRows && reversalRows!.Any(x =>
                        x.EntryDate >= start && x.EntryDate < endExclusive);
                    if ((invoice.InvoiceDate >= start && invoice.InvoiceDate < endExclusive) || reversalInPeriod)
                        exceptions.Add($"AR invoice {invoice.InvoiceNo} has inconsistent or incomplete invoice-reversal evidence and was excluded from output VAT.");
                    continue;
                }

                if (invoice.VatAmount < 0m || invoice.Total <= 0m ||
                    string.IsNullOrWhiteSpace(invoice.Currency) || invoice.ExchangeRate <= 0m)
                {
                    exceptions.Add($"AR invoice {invoice.InvoiceNo} has invalid VAT, total, currency or exchange-rate values and was excluded from output VAT.");
                    continue;
                }
                if (invoice.VatAmount > 0m)
                {
                    if (!invoice.VatOutputAccountId.HasValue ||
                        !accounts.TryGetValue(invoice.VatOutputAccountId.Value, out var account) ||
                        !account.IsActive || !account.IsPostable || account.Type != GlAccountType.Liability)
                    {
                        exceptions.Add($"AR invoice {invoice.InvoiceNo} has no active same-company VAT output liability account and was excluded from output VAT.");
                        continue;
                    }
                    var vatLines = journal.Lines.Where(x => x.GlAccountId == account.Id).ToList();
                    if (vatLines.Count == 0 || vatLines.Any(x => x.Debit != 0m || x.Credit <= 0m ||
                            !string.Equals(x.Currency, invoice.Currency, StringComparison.OrdinalIgnoreCase) ||
                            x.ExchangeRate != invoice.ExchangeRate ||
                            Math.Abs(x.BaseCredit - x.Credit * invoice.ExchangeRate) > 0.005m ||
                            Math.Abs(x.BaseDebit) > 0.005m) ||
                        vatLines.Where(x => x.TaxCodeId.HasValue).GroupBy(x => x.TaxCodeId).Any(x => x.Count() != 1) ||
                        (vatLines.Count > 1 && vatLines.Any(x => !x.TaxCodeId.HasValue)) ||
                        Math.Abs(vatLines.Sum(x => x.Credit) - invoice.VatAmount) > 0.005m)
                    {
                        exceptions.Add($"AR invoice {invoice.InvoiceNo} VAT component does not match its exact posted VAT output control-account line and was excluded from output VAT.");
                        continue;
                    }
                }

                var includeOriginal = invoice.InvoiceDate >= start && invoice.InvoiceDate < endExclusive;
                var includeReversal = reversal != null &&
                    reversal.EntryDate >= start && reversal.EntryDate < endExclusive;
                outputVat += (includeOriginal ? invoice.VatAmount : 0m) -
                    (includeReversal ? invoice.VatAmount : 0m);
            }

            return (outputVat, exceptions);
        }

        private async Task<(decimal CreditVat, List<string> Exceptions)> LoadArCreditNoteVatCreditsAsync(
            Guid companyId, DateTime start, DateTime endExclusive, CancellationToken ct)
        {
            var notes = await _db.ArCreditNotes.AsNoTracking()
                .Where(x => x.CompanyId == companyId && x.Status == "Posted")
                .ToListAsync(ct);
            var invoiceIds = notes.Select(x => x.ArInvoiceId).Distinct().ToList();
            var invoices = invoiceIds.Count == 0
                ? new Dictionary<Guid, ArInvoice>()
                : await _db.ArInvoices.AsNoTracking()
                    .Where(x => x.CompanyId == companyId && invoiceIds.Contains(x.Id))
                    .ToDictionaryAsync(x => x.Id, ct);
            var journalIds = notes.Where(x => x.JournalEntryId.HasValue)
                .Select(x => x.JournalEntryId!.Value)
                .Concat(invoices.Values.Where(x => x.JournalEntryId.HasValue).Select(x => x.JournalEntryId!.Value))
                .Distinct().ToList();
            var journals = journalIds.Count == 0
                ? new Dictionary<Guid, JournalEntry>()
                : await _db.JournalEntries.AsNoTracking().Include(x => x.Lines)
                    .Where(x => x.CompanyId == companyId && journalIds.Contains(x.Id))
                    .ToDictionaryAsync(x => x.Id, ct);
            var reversals = journalIds.Count == 0
                ? new List<JournalEntry>()
                : await _db.JournalEntries.AsNoTracking().Include(x => x.Lines)
                    .Where(x => x.CompanyId == companyId && x.ReversalOfId.HasValue &&
                        journalIds.Contains(x.ReversalOfId.Value))
                    .ToListAsync(ct);
            var reversalsByOriginal = reversals.GroupBy(x => x.ReversalOfId!.Value)
                .ToDictionary(x => x.Key, x => x.ToList());
            var accountIds = notes.SelectMany(note => new[]
                {
                    note.RevenueReversalAccountId, note.ArControlAccountId, note.VatOutputAccountId
                })
                .Concat(invoices.Values.Select(invoice => invoice.VatOutputAccountId))
                .Where(id => id.HasValue).Select(id => id!.Value).Distinct().ToList();
            var accounts = accountIds.Count == 0
                ? new Dictionary<Guid, GlAccount>()
                : await _db.GlAccounts.AsNoTracking()
                    .Where(x => x.CompanyId == companyId && accountIds.Contains(x.Id))
                    .ToDictionaryAsync(x => x.Id, ct);

            decimal creditVat = 0m;
            var exceptions = new List<string>();
            foreach (var note in notes)
            {
                if (!note.JournalEntryId.HasValue ||
                    !journals.TryGetValue(note.JournalEntryId.Value, out var journal))
                {
                    exceptions.Add($"AR credit note {note.CreditNoteNo} has no same-company journal evidence and was excluded from output VAT.");
                    continue;
                }

                var noteReversals = reversalsByOriginal.GetValueOrDefault(journal.Id) ??
                    new List<JournalEntry>();
                var noteReversalInPeriod = noteReversals.Any(x =>
                    x.EntryDate >= start && x.EntryDate < endExclusive);
                var noteInPeriod = journal.EntryDate >= start && journal.EntryDate < endExclusive;
                if (!noteInPeriod && !noteReversalInPeriod) continue;

                if (!invoices.TryGetValue(note.ArInvoiceId, out var invoice) ||
                    !invoice.JournalEntryId.HasValue ||
                    !journals.TryGetValue(invoice.JournalEntryId.Value, out var originalInvoiceJournal) ||
                    originalInvoiceJournal.Source != JournalSource.AR ||
                    originalInvoiceJournal.Reference != invoice.InvoiceNo ||
                    originalInvoiceJournal.EntryDate.Date != invoice.InvoiceDate.Date ||
                    originalInvoiceJournal.ReversalOfId.HasValue ||
                    originalInvoiceJournal.Status is not (JournalStatus.Posted or JournalStatus.Reversed) ||
                    invoice.Status == InvoiceStatus.Draft ||
                    (invoice.VatAmount > 0m && (!invoice.VatOutputAccountId.HasValue ||
                        !accounts.TryGetValue(invoice.VatOutputAccountId.Value, out var originalVatAccount) ||
                        !originalVatAccount.IsActive || !originalVatAccount.IsPostable ||
                        originalVatAccount.Type != GlAccountType.Liability ||
                        !HasOriginalInvoiceVatEvidence(invoice, originalInvoiceJournal))) ||
                    !HasValidCreditNoteAccounts(note, invoice, accounts) ||
                    journal.Source != JournalSource.AR || journal.ReversalOfId.HasValue ||
                    journal.Reference != note.CreditNoteNo ||
                    journal.EntryDate.Date < invoice.InvoiceDate.Date ||
                    Math.Abs(journal.Lines.Sum(x => x.Debit) - journal.Lines.Sum(x => x.Credit)) > 0.005m ||
                    note.Amount <= 0m || invoice.Total <= 0m || invoice.VatAmount < 0m ||
                    note.Amount > invoice.Total ||
                    !HasExactCreditNoteLines(note, invoice, journal))
                {
                    exceptions.Add($"AR credit note {note.CreditNoteNo} has missing or non-matching source invoice, VAT or posted journal evidence and was excluded from output VAT.");
                    continue;
                }

                var invoiceReversals = reversalsByOriginal.GetValueOrDefault(originalInvoiceJournal.Id) ??
                    new List<JournalEntry>();
                var invoiceReversalValid = originalInvoiceJournal.Status == JournalStatus.Posted
                    ? invoiceReversals.Count == 0 && invoice.Status != InvoiceStatus.Cancelled
                    : invoiceReversals.Count == 1 &&
                        invoiceReversals[0].Source == JournalSource.AR &&
                        invoiceReversals[0].Status == JournalStatus.Posted &&
                        invoiceReversals[0].ReversalOfId == originalInvoiceJournal.Id &&
                        invoiceReversals[0].Reference == originalInvoiceJournal.Reference &&
                        invoiceReversals[0].EntryDate >= originalInvoiceJournal.EntryDate &&
                        invoiceReversals[0].EntryDate >= journal.EntryDate &&
                        HasExactOppositeLines(originalInvoiceJournal, invoiceReversals[0]) &&
                        invoice.Status == InvoiceStatus.Cancelled;
                if (!invoiceReversalValid)
                {
                    exceptions.Add($"AR credit note {note.CreditNoteNo} does not resolve to an invoice that was active when the credit note was posted.");
                    continue;
                }

                var validNoteReversal = noteReversals.Count == 1 &&
                    noteReversals[0].Source == JournalSource.AR &&
                    noteReversals[0].Status == JournalStatus.Posted &&
                    noteReversals[0].ReversalOfId == journal.Id &&
                    noteReversals[0].Reference == journal.Reference &&
                    noteReversals[0].EntryDate >= journal.EntryDate &&
                    HasExactOppositeLines(journal, noteReversals[0]);
                var reversalEvidenceConsistent =
                    journal.Status == JournalStatus.Posted && noteReversals.Count == 0 ||
                    journal.Status == JournalStatus.Reversed && validNoteReversal;
                if (!reversalEvidenceConsistent)
                    exceptions.Add($"AR credit note {note.CreditNoteNo} has incomplete or ambiguous reversal evidence; its original dated VAT movement is retained and no reversal is recognised.");

                var includeOriginal = noteInPeriod;
                var includeReversal = journal.Status == JournalStatus.Reversed && validNoteReversal &&
                    noteReversals[0].EntryDate >= start && noteReversals[0].EntryDate < endExclusive;
                var creditNoteVat = CalculateCreditNoteVat(note.Amount, invoice.VatAmount, invoice.Total);
                creditVat += (includeOriginal ? creditNoteVat : 0m) -
                    (includeReversal ? creditNoteVat : 0m);
            }

            return (creditVat, exceptions);
        }

        private static decimal CalculateCreditNoteVat(decimal creditAmount, decimal invoiceVat, decimal invoiceTotal) =>
            invoiceVat > 0m && invoiceTotal > 0m
                ? Math.Round(creditAmount * invoiceVat / invoiceTotal, 2, MidpointRounding.ToEven)
                : 0m;

        private static bool HasOriginalInvoiceVatEvidence(ArInvoice invoice, JournalEntry journal)
        {
            if (!invoice.VatOutputAccountId.HasValue || invoice.VatAmount <= 0m)
                return invoice.VatAmount <= 0m;
            var matches = journal.Lines.Where(x => x.GlAccountId == invoice.VatOutputAccountId.Value).ToList();
            return matches.Count > 0 && matches.All(x => x.Debit == 0m && x.Credit > 0m &&
                    string.Equals(x.Currency, invoice.Currency, StringComparison.OrdinalIgnoreCase) &&
                    x.ExchangeRate == invoice.ExchangeRate &&
                    Math.Abs(x.BaseCredit - x.Credit * invoice.ExchangeRate) <= 0.005m &&
                    Math.Abs(x.BaseDebit) <= 0.005m) &&
                !(matches.Count > 1 && matches.Any(x => !x.TaxCodeId.HasValue)) &&
                !matches.Where(x => x.TaxCodeId.HasValue).GroupBy(x => x.TaxCodeId).Any(x => x.Count() != 1) &&
                Math.Abs(matches.Sum(x => x.Credit) - invoice.VatAmount) <= 0.005m;
        }

        private static bool HasValidCreditNoteAccounts(
            ArCreditNote note, ArInvoice invoice, IReadOnlyDictionary<Guid, GlAccount> accounts)
        {
            if (!note.RevenueReversalAccountId.HasValue || !note.ArControlAccountId.HasValue ||
                !accounts.TryGetValue(note.RevenueReversalAccountId.Value, out var revenue) ||
                !revenue.IsActive || !revenue.IsPostable ||
                !accounts.TryGetValue(note.ArControlAccountId.Value, out var receivable) ||
                !receivable.IsActive || !receivable.IsPostable || receivable.Type != GlAccountType.Asset)
                return false;

            var vat = CalculateCreditNoteVat(note.Amount, invoice.VatAmount, invoice.Total);
            if (vat <= 0m) return true;
            return invoice.VatOutputAccountId.HasValue &&
                note.VatOutputAccountId == invoice.VatOutputAccountId &&
                accounts.TryGetValue(invoice.VatOutputAccountId.Value, out var vatAccount) &&
                vatAccount.IsActive && vatAccount.IsPostable && vatAccount.Type == GlAccountType.Liability;
        }

        private static bool HasExactCreditNoteLines(ArCreditNote note, ArInvoice invoice, JournalEntry journal)
        {
            var vat = CalculateCreditNoteVat(note.Amount, invoice.VatAmount, invoice.Total);
            var net = note.Amount - vat;
            var expectedCount = vat > 0m ? 3 : 2;
            if (journal.Lines.Count != expectedCount || !invoice.VatOutputAccountId.HasValue && vat > 0m ||
                !note.RevenueReversalAccountId.HasValue || !note.ArControlAccountId.HasValue ||
                (vat > 0m && note.VatOutputAccountId != invoice.VatOutputAccountId))
                return false;

            bool ExactLine(Guid accountId, decimal debit, decimal credit)
            {
                var matches = journal.Lines.Where(x => x.GlAccountId == accountId &&
                    x.Debit == debit && x.Credit == credit &&
                    string.Equals(x.Currency, invoice.Currency, StringComparison.OrdinalIgnoreCase) &&
                    x.ExchangeRate == invoice.ExchangeRate &&
                    Math.Abs(x.BaseDebit - debit * invoice.ExchangeRate) <= 0.005m &&
                    Math.Abs(x.BaseCredit - credit * invoice.ExchangeRate) <= 0.005m).ToList();
                return matches.Count == 1;
            }

            return ExactLine(note.RevenueReversalAccountId.Value, net, 0m) &&
                (vat == 0m || ExactLine(note.VatOutputAccountId!.Value, vat, 0m)) &&
                ExactLine(note.ArControlAccountId.Value, 0m, note.Amount);
        }

        private sealed record ApTaxMovement(ApInvoice Invoice, bool IncludeOriginal, bool IncludeReversal);
        private sealed record ApSupplierCreditTaxMovement(
            ApSupplierCreditNote CreditNote, string SupplierName, bool IncludeOriginal, bool IncludeReversal);
        private sealed record ApTaxLoadResult(
            List<ApTaxMovement> Movements,
            List<ApSupplierCreditTaxMovement> SupplierCredits,
            List<string> Exceptions);

        private async Task<ApTaxLoadResult> LoadApTaxInvoicesAsync(
            Guid companyId, DateTime start, DateTime endExclusive, CancellationToken ct)
        {
            var invoices = await _db.ApInvoices.AsNoTracking().Include(x => x.Supplier)
                .Where(x => x.CompanyId == companyId &&
                    (x.InvoiceDate >= start && x.InvoiceDate < endExclusive ||
                     x.ReversalJournalEntryId.HasValue))
                .ToListAsync(ct);
            var creditNotes = await _db.ApSupplierCreditNotes.AsNoTracking().Include(x => x.Lines)
                .Where(x => x.CompanyId == companyId &&
                    (x.CreditNoteDate >= start && x.CreditNoteDate < endExclusive ||
                     x.ReversalJournalEntryId.HasValue))
                .ToListAsync(ct);
            var invoiceIds = creditNotes.Select(x => x.ApInvoiceId).Distinct().ToArray();
            var sourceInvoices = invoiceIds.Length == 0
                ? new Dictionary<Guid, ApInvoice>()
                : await _db.ApInvoices.AsNoTracking().Where(x =>
                    x.CompanyId == companyId && invoiceIds.Contains(x.Id))
                    .ToDictionaryAsync(x => x.Id, ct);
            var supplierIds = creditNotes.Select(x => x.SupplierId).Distinct().ToArray();
            var suppliers = supplierIds.Length == 0
                ? new Dictionary<Guid, string>()
                : await _db.Suppliers.AsNoTracking().Where(x =>
                    x.CompanyId == companyId && supplierIds.Contains(x.Id))
                    .ToDictionaryAsync(x => x.Id, x => x.Name, ct);
            var creditSourceTaxComponents = invoiceIds.Length == 0
                ? new List<InvoiceTaxComponent>()
                : await _db.InvoiceTaxComponents.AsNoTracking().Where(x =>
                    x.CompanyId == companyId && x.InvoiceKind == "AP" &&
                    invoiceIds.Contains(x.InvoiceId) &&
                    (x.TaxType == TaxType.VAT || x.TaxType == TaxType.WHT))
                    .ToListAsync(ct);
            var journalIds = invoices.SelectMany(x => new[] { x.JournalEntryId, x.ReversalJournalEntryId })
                .Concat(creditNotes.SelectMany(x => new[] { x.JournalEntryId, x.ReversalJournalEntryId }))
                .Concat(sourceInvoices.Values.SelectMany(x => new[] { x.JournalEntryId, x.ReversalJournalEntryId }))
                .Where(x => x.HasValue).Select(x => x!.Value).Distinct().ToList();
            var journals = journalIds.Count == 0
                ? new Dictionary<Guid, JournalEntry>()
                : await _db.JournalEntries.AsNoTracking().Include(x => x.Lines)
                    .Where(x => x.CompanyId == companyId && journalIds.Contains(x.Id))
                    .ToDictionaryAsync(x => x.Id, ct);

            var directReversals = journalIds.Count == 0
                ? new List<JournalEntry>()
                : await _db.JournalEntries.AsNoTracking().Include(x => x.Lines)
                    .Where(x => x.CompanyId == companyId && x.ReversalOfId.HasValue &&
                        journalIds.Contains(x.ReversalOfId.Value))
                    .ToListAsync(ct);
            var directReversalsByOriginal = directReversals
                .GroupBy(x => x.ReversalOfId!.Value)
                .ToDictionary(x => x.Key, x => x.ToList());

            var result = new List<ApTaxMovement>();
            var supplierCreditMovements = new List<ApSupplierCreditTaxMovement>();
            var exceptions = new List<string>();
            foreach (var invoice in invoices)
            {
                var invoiceInPeriod = invoice.InvoiceDate >= start && invoice.InvoiceDate < endExclusive;
                if (invoice.Status == InvoiceStatus.Draft ||
                    !invoice.JournalEntryId.HasValue ||
                    !journals.TryGetValue(invoice.JournalEntryId.Value, out var original) ||
                    original.Source != JournalSource.AP ||
                    original.Reference != invoice.InvoiceNo ||
                    original.EntryDate.Date != invoice.InvoiceDate.Date ||
                    original.Status is not (JournalStatus.Posted or JournalStatus.Reversed) ||
                    !await HasExactApTaxComponentsAsync(companyId, invoice, original, ct))
                {
                    if (invoiceInPeriod)
                        exceptions.Add($"AP invoice {invoice.InvoiceNo} has missing or non-matching same-company posted VAT/WHT source-journal evidence and was excluded from tax returns.");
                    continue;
                }

                var hasReversalLink = invoice.ReversalJournalEntryId.HasValue;
                var invoiceReversalRows = directReversalsByOriginal.GetValueOrDefault(original.Id) ??
                    new List<JournalEntry>();
                JournalEntry? reversal = null;
                var validReversal = false;
                if (hasReversalLink)
                {
                    validReversal =
                        invoiceReversalRows.Count == 1 &&
                        journals.TryGetValue(invoice.ReversalJournalEntryId!.Value, out reversal) &&
                        invoiceReversalRows[0].Id == reversal.Id &&
                        original.Status == JournalStatus.Reversed &&
                        reversal.Source == JournalSource.AP &&
                        reversal.Status == JournalStatus.Posted &&
                        reversal.ReversalOfId == original.Id &&
                        reversal.Reference == original.Reference &&
                        HasExactOppositeLines(original, reversal);
                    if (!validReversal)
                    {
                        var reversalInPeriod = reversal != null &&
                            reversal.EntryDate >= start && reversal.EntryDate < endExclusive;
                        if (invoiceInPeriod || reversalInPeriod)
                            exceptions.Add($"AP invoice {invoice.InvoiceNo} has missing or non-exact posted reversal evidence; only its original invoice-date movement is included.");
                    }
                }
                else if (original.Status == JournalStatus.Reversed || invoiceReversalRows.Count != 0)
                {
                    var reversalInPeriod = invoiceReversalRows.Any(x =>
                        x.EntryDate >= start && x.EntryDate < endExclusive);
                    if (invoiceInPeriod || reversalInPeriod)
                        exceptions.Add($"AP invoice {invoice.InvoiceNo} is marked reversed or has an unlinked reversal sibling; its original invoice-date movement is included with a reconciliation exception.");
                }
                else if (invoice.Status is not (InvoiceStatus.Posted or InvoiceStatus.Partial or InvoiceStatus.Paid))
                {
                    if (invoiceInPeriod)
                        exceptions.Add($"AP invoice {invoice.InvoiceNo} has an unsupported lifecycle status while its original posted tax journal remains effective; the source-backed original movement is retained.");
                }

                var includeOriginal = invoiceInPeriod;
                var includeReversal = validReversal && reversal != null &&
                    reversal.EntryDate >= start && reversal.EntryDate < endExclusive;
                if (includeOriginal || includeReversal)
                    result.Add(new ApTaxMovement(invoice, includeOriginal, includeReversal));
            }

            foreach (var note in creditNotes)
            {
                var noteInPeriod = note.CreditNoteDate >= start && note.CreditNoteDate < endExclusive;
                var sourceInvoiceEvidence = sourceInvoices.GetValueOrDefault(note.ApInvoiceId);
                JournalEntry? sourceInvoiceJournal = null;
                if (sourceInvoiceEvidence?.JournalEntryId is Guid sourceInvoiceJournalId)
                    journals.TryGetValue(sourceInvoiceJournalId, out sourceInvoiceJournal);
                var sourceInvoiceValid = sourceInvoiceEvidence != null &&
                    sourceInvoiceEvidence.CompanyId == companyId &&
                    sourceInvoiceEvidence.SupplierId == note.SupplierId &&
                    sourceInvoiceEvidence.Currency == note.Currency &&
                    sourceInvoiceEvidence.ExchangeRate == note.ExchangeRate &&
                    sourceInvoiceEvidence.JournalEntryId.HasValue &&
                    sourceInvoiceJournal != null &&
                    sourceInvoiceJournal.Source == JournalSource.AP &&
                    !sourceInvoiceJournal.ReversalOfId.HasValue &&
                    sourceInvoiceJournal.Reference == sourceInvoiceEvidence.InvoiceNo &&
                    sourceInvoiceJournal.EntryDate.Date == sourceInvoiceEvidence.InvoiceDate.Date &&
                    sourceInvoiceJournal.Status is JournalStatus.Posted or JournalStatus.Reversed;
                if (sourceInvoiceValid)
                {
                    var sourceInvoiceJournalEvidence = sourceInvoiceJournal!;
                    var sourceInvoiceReversals =
                        directReversalsByOriginal.GetValueOrDefault(sourceInvoiceJournalEvidence.Id) ??
                        new List<JournalEntry>();
                    sourceInvoiceValid = sourceInvoiceJournalEvidence.Status == JournalStatus.Posted
                        ? sourceInvoiceReversals.Count == 0 &&
                            !sourceInvoiceEvidence!.ReversalJournalEntryId.HasValue
                        : sourceInvoiceReversals.Count == 1 &&
                            sourceInvoiceEvidence!.ReversalJournalEntryId == sourceInvoiceReversals[0].Id &&
                            sourceInvoiceReversals[0].Source == JournalSource.AP &&
                            sourceInvoiceReversals[0].Status == JournalStatus.Posted &&
                            sourceInvoiceReversals[0].ReversalOfId == sourceInvoiceJournalEvidence.Id &&
                            sourceInvoiceReversals[0].Reference == sourceInvoiceJournalEvidence.Reference &&
                            sourceInvoiceReversals[0].EntryDate.Date >= note.CreditNoteDate.Date &&
                            sourceInvoiceReversals[0].EntryDate.Date >= sourceInvoiceJournalEvidence.EntryDate.Date &&
                            HasExactOppositeLines(sourceInvoiceJournalEvidence, sourceInvoiceReversals[0]);
                }
                if (!sourceInvoiceValid || !note.JournalEntryId.HasValue ||
                    !journals.TryGetValue(note.JournalEntryId.Value, out var original) ||
                    note.Status == ApSupplierCreditNoteStatus.Draft ||
                    original.Source != JournalSource.AP || original.Reference != note.CreditNoteNo ||
                    original.EntryDate.Date != note.CreditNoteDate.Date ||
                    original.ReversalOfId.HasValue ||
                    original.Status is not (JournalStatus.Posted or JournalStatus.Reversed) ||
                    note.Subtotal < 0m || note.VatAmount < 0m || note.WhtAmount < 0m ||
                    note.Total != note.Subtotal + note.VatAmount ||
                    note.SupplierCreditAmount != note.Total - note.WhtAmount ||
                    note.Lines.Sum(x => x.Subtotal) != note.Subtotal ||
                    note.Lines.Sum(x => x.VatAmount) != note.VatAmount ||
                    note.Lines.Sum(x => x.WhtAmount) != note.WhtAmount ||
                    !HasExactApSupplierCreditTaxLines(note, original))
                {
                    if (noteInPeriod)
                        exceptions.Add($"AP supplier credit note {note.CreditNoteNo} has missing or non-matching source invoice, VAT/WHT or posted journal evidence and was excluded from tax returns.");
                    continue;
                }

                var sourceVatById = creditSourceTaxComponents.Where(x =>
                    x.InvoiceId == note.ApInvoiceId && x.TaxType == TaxType.VAT).ToDictionary(x => x.Id);
                var sourceWht = note.SourceWhtTaxComponentId.HasValue
                    ? creditSourceTaxComponents.SingleOrDefault(x =>
                        x.Id == note.SourceWhtTaxComponentId.Value && x.InvoiceId == note.ApInvoiceId &&
                        x.TaxType == TaxType.WHT)
                    : null;
                var sourceTaxValid = note.Lines.Where(x => x.VatAmount > 0m).All(line =>
                    line.SourceVatTaxComponentId.HasValue &&
                    sourceVatById.TryGetValue(line.SourceVatTaxComponentId.Value, out var component) &&
                    component.InvoiceLineId == line.ApInvoiceLineId &&
                    component.GlAccountId == line.VatInputAccountId &&
                    component.TaxCodeId == line.TaxCodeId &&
                    component.Amount >= line.VatAmount) &&
                    (note.WhtAmount == 0m ||
                     sourceWht != null && sourceWht.Amount >= note.WhtAmount &&
                     sourceWht.GlAccountId == note.WhtPayableAccountId);
                if (!sourceTaxValid)
                {
                    if (noteInPeriod)
                        exceptions.Add($"AP supplier credit note {note.CreditNoteNo} has VAT/WHT amounts not supported by its exact source invoice tax components and was excluded from tax returns.");
                    continue;
                }

                var hasReversal = note.ReversalJournalEntryId.HasValue;
                var noteReversalRows = directReversalsByOriginal.GetValueOrDefault(original.Id) ??
                    new List<JournalEntry>();
                JournalEntry? reversal = null;
                var validReversal = hasReversal && noteReversalRows.Count == 1 &&
                    journals.TryGetValue(note.ReversalJournalEntryId!.Value, out reversal) &&
                    reversal != null && noteReversalRows[0].Id == reversal.Id &&
                    original.Status == JournalStatus.Reversed &&
                    reversal.Source == JournalSource.AP &&
                    reversal.Status == JournalStatus.Posted &&
                    reversal.ReversalOfId == original.Id &&
                    reversal.Reference == original.Reference &&
                    HasExactOppositeLines(original, reversal);
                if (note.Status == ApSupplierCreditNoteStatus.Posted &&
                    original.Status != JournalStatus.Posted)
                {
                    if (noteInPeriod)
                        exceptions.Add($"AP supplier credit note {note.CreditNoteNo} is marked Posted but its original journal is not Posted; it was excluded from tax returns.");
                    continue;
                }
                if (note.Status == ApSupplierCreditNoteStatus.Posted &&
                    (hasReversal || noteReversalRows.Count != 0))
                {
                    if (noteInPeriod || noteReversalRows.Any(x => x.EntryDate >= start && x.EntryDate < endExclusive))
                        exceptions.Add($"AP supplier credit note {note.CreditNoteNo} has an invalid reversal link or unlinked reversal sibling; its original credit-note movement is retained.");
                }
                if (note.Status == ApSupplierCreditNoteStatus.Reversed && !validReversal)
                {
                    var reversalInPeriod = noteReversalRows.Any(x =>
                        x.EntryDate >= start && x.EntryDate < endExclusive);
                    if (noteInPeriod || reversalInPeriod)
                        exceptions.Add($"AP supplier credit note {note.CreditNoteNo} has missing or non-exact posted reversal evidence; only its original credit-note-date movement is included.");
                }
                else if (note.Status is not (ApSupplierCreditNoteStatus.Posted or ApSupplierCreditNoteStatus.Reversed))
                {
                    if (noteInPeriod)
                        exceptions.Add($"AP supplier credit note {note.CreditNoteNo} has an unsupported lifecycle status and was excluded from tax returns.");
                    continue;
                }

                var includeOriginalCredit = noteInPeriod;
                var includeCreditReversal = validReversal && reversal != null &&
                    reversal.EntryDate >= start && reversal.EntryDate < endExclusive;
                if (includeOriginalCredit || includeCreditReversal)
                    supplierCreditMovements.Add(new ApSupplierCreditTaxMovement(
                        note, suppliers.GetValueOrDefault(note.SupplierId) ?? "Unknown",
                        includeOriginalCredit, includeCreditReversal));
            }
            return new ApTaxLoadResult(result, supplierCreditMovements, exceptions);
        }

        private static bool HasExactApSupplierCreditTaxLines(ApSupplierCreditNote note, JournalEntry journal)
        {
            if (journal.Lines.Count < 2 ||
                Math.Abs(journal.Lines.Sum(x => x.Debit) - journal.Lines.Sum(x => x.Credit)) > 0.005m ||
                Math.Abs(journal.Lines.Sum(x => x.BaseDebit) - journal.Lines.Sum(x => x.BaseCredit)) > 0.005m)
                return false;

            bool ExactLine(JournalLine line, decimal debit, decimal credit) =>
                line.Debit == debit && line.Credit == credit &&
                string.Equals(line.Currency, note.Currency, StringComparison.OrdinalIgnoreCase) &&
                line.ExchangeRate == note.ExchangeRate &&
                Math.Abs(line.BaseDebit - debit * note.ExchangeRate) <= 0.005m &&
                Math.Abs(line.BaseCredit - credit * note.ExchangeRate) <= 0.005m;

            var apControlLines = journal.Lines.Where(x =>
                x.GlAccountId == note.ApControlAccountId &&
                x.Narrative == "Supplier credit " + note.CreditNoteNo).ToList();
            if (apControlLines.Count != 1 ||
                !ExactLine(apControlLines[0], note.SupplierCreditAmount, 0m))
                return false;

            if (note.WhtAmount > 0m)
            {
                if (!note.WhtPayableAccountId.HasValue) return false;
                var whtLines = journal.Lines.Where(x =>
                    x.GlAccountId == note.WhtPayableAccountId.Value &&
                    x.Narrative == "WHT reversal for " + note.CreditNoteNo).ToList();
                if (whtLines.Count != 1 || !ExactLine(whtLines[0], note.WhtAmount, 0m))
                    return false;
            }

            foreach (var group in note.Lines.Where(x => x.VatAmount > 0m)
                .GroupBy(x => new { x.VatInputAccountId, x.TaxCodeId }))
            {
                if (!group.Key.VatInputAccountId.HasValue) return false;
                var expectedVat = group.Sum(x => x.VatAmount);
                var vatLines = journal.Lines.Where(x =>
                    x.GlAccountId == group.Key.VatInputAccountId.Value &&
                    x.TaxCodeId == group.Key.TaxCodeId &&
                    x.Narrative == "VAT input reversal").ToList();
                if (vatLines.Count != 1 || !ExactLine(vatLines[0], 0m, expectedVat))
                    return false;
            }

            return true;
        }

        private async Task<bool> HasExactApTaxComponentsAsync(
            Guid companyId, ApInvoice invoice, JournalEntry original, CancellationToken ct)
        {
            if (invoice.VatAmount < 0m || invoice.WhtAmount < 0m ||
                invoice.ExchangeRate <= 0m || string.IsNullOrWhiteSpace(invoice.Currency) ||
                original.Lines.Count < 2 ||
                Math.Abs(original.Lines.Sum(x => x.Debit) - original.Lines.Sum(x => x.Credit)) > 0.005m ||
                Math.Abs(original.Lines.Sum(x => x.BaseDebit) - original.Lines.Sum(x => x.BaseCredit)) > 0.005m)
                return false;

            bool ValidCurrencyAndRate(JournalLine line) =>
                string.Equals(line.Currency, invoice.Currency, StringComparison.OrdinalIgnoreCase) &&
                line.ExchangeRate == invoice.ExchangeRate;

            if (invoice.VatAmount > 0m)
            {
                if (!invoice.VatInputAccountId.HasValue ||
                    !await _db.GlAccounts.AnyAsync(x => x.Id == invoice.VatInputAccountId.Value &&
                        x.CompanyId == companyId && x.IsActive && x.IsPostable &&
                        x.Type == GlAccountType.Asset, ct))
                    return false;

                var vatLines = original.Lines.Where(x => x.GlAccountId == invoice.VatInputAccountId.Value).ToList();
                if (vatLines.Count == 0 || vatLines.Any(x => x.Debit <= 0m || x.Credit != 0m ||
                        !ValidCurrencyAndRate(x) ||
                        Math.Abs(x.BaseDebit - x.Debit * invoice.ExchangeRate) > 0.005m ||
                        x.BaseCredit != 0m) ||
                    Math.Abs(vatLines.Sum(x => x.Debit) - invoice.VatAmount) > 0.005m)
                    return false;
            }

            if (invoice.WhtAmount > 0m)
            {
                if (!invoice.WhtPayableAccountId.HasValue ||
                    !await _db.GlAccounts.AnyAsync(x => x.Id == invoice.WhtPayableAccountId.Value &&
                        x.CompanyId == companyId && x.IsActive && x.IsPostable &&
                        x.Type == GlAccountType.Liability, ct))
                    return false;

                var whtLines = original.Lines.Where(x => x.GlAccountId == invoice.WhtPayableAccountId.Value).ToList();
                if (whtLines.Count != 1 || whtLines[0].Debit != 0m ||
                    Math.Abs(whtLines[0].Credit - invoice.WhtAmount) > 0.005m ||
                    !ValidCurrencyAndRate(whtLines[0]) ||
                    Math.Abs(whtLines[0].BaseCredit - invoice.WhtAmount * invoice.ExchangeRate) > 0.005m ||
                    whtLines[0].BaseDebit != 0m)
                    return false;
            }

            return true;
        }

        private static bool HasExactOppositeLines(JournalEntry original, JournalEntry reversal) =>
            ReconciliationService.JournalReversesExactly(original, reversal);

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
