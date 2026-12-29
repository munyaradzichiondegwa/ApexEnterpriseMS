using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
namespace ApexERP.Application.Services;

public static class FxSettlementPosting
{
    public const string LockKey = "fx-settlement-and-revaluation:";
    public static async Task<decimal> RateAsync(ApexErpDbContext db, Guid companyId,
        string currency, string functional, DateTime date, CancellationToken ct)
    {
        if (string.Equals(currency, functional, StringComparison.OrdinalIgnoreCase)) return 1m;
        var end = date.Date.AddDays(1);
        var start = date.Date.AddDays(-7);
        var rates = await db.ExchangeRates.Where(x => x.CompanyId == companyId &&
            x.RateDate >= start && x.RateDate < end && x.Rate > 0 &&
            ((x.FromCurrency.ToUpper() == currency && x.ToCurrency.ToUpper() == functional) ||
             (x.FromCurrency.ToUpper() == functional && x.ToCurrency.ToUpper() == currency))).ToListAsync(ct);
        var selected = ExchangeRateResolver.SelectEffectiveRate(
            rates.Where(x => x.FromCurrency.Equals(currency, StringComparison.OrdinalIgnoreCase)),
            rates.Where(x => x.FromCurrency.Equals(functional, StringComparison.OrdinalIgnoreCase)), date)
            ?? throw new InvalidOperationException("A settlement-date exchange rate within seven days is required.");
        return selected.IsInverse ? 1m / selected.Rate.Rate : selected.Rate.Rate;
    }
    public static async Task<Guid> AccountAsync(ApexErpDbContext db, Guid companyId, bool gain, CancellationToken ct)
    {
        var key = gain ? "gl.fx.realisedGainAccountId" : "gl.fx.realisedLossAccountId";
        var value = await db.CompanySettings.Where(x => x.CompanyId == companyId && x.Key == key)
            .Select(x => x.Value).SingleOrDefaultAsync(ct);
        if (!Guid.TryParse(value, out var id) || !await db.GlAccounts.AnyAsync(x =>
            x.CompanyId == companyId && x.Id == id && x.IsActive && x.IsPostable &&
            x.Type == (gain ? GlAccountType.Income : GlAccountType.Expense), ct))
            throw new InvalidOperationException($"Configure an active postable FX account in {key}.");
        return id;
    }
    /// <summary>Release the exact remaining source carrying amount, including rounding
    /// from earlier partial settlements. Previous allocations must have their own
    /// posted journal evidence; credits are rejected by the caller.</summary>
    public static async Task<decimal> OriginalCarryingAsync(ApexErpDbContext db, Guid companyId,
        Guid control, Guid invoiceId, bool receivable, decimal outstanding, decimal applied,
        decimal sourceBase, DateTime settlementDate, CancellationToken ct)
    {
        var ids = receivable
            ? await (from a in db.ArReceiptAllocations join p in db.ArReceipts on a.ArReceiptId equals p.Id
                where a.ArInvoiceId == invoiceId && p.CompanyId == companyId
                select p.JournalEntryId).ToListAsync(ct)
            : await (from a in db.ApPaymentAllocations join p in db.ApPayments on a.ApPaymentId equals p.Id
                where a.ApInvoiceId == invoiceId && p.CompanyId == companyId
                select p.JournalEntryId).ToListAsync(ct);
        if (ids.Any(x => !x.HasValue))
            throw new InvalidOperationException("Prior settlements lack journal evidence.");
        var journalIds = ids.Select(x => x!.Value).Distinct().ToArray();
        var label = $"{(receivable ? "AR" : "AP")} settlement invoice {invoiceId:N}";
        var adjustmentLabel = $"Revalued {(receivable ? "AR" : "AP")} settlement invoice {invoiceId:N}";
        var rows = await db.JournalLines.AsNoTracking().Where(l => journalIds.Contains(l.JournalEntryId) &&
            l.GlAccountId == control && l.JournalEntry!.CompanyId == companyId &&
            l.JournalEntry.Status == JournalStatus.Posted && l.JournalEntry.EntryDate < settlementDate.Date.AddDays(1) &&
            (l.Narrative == label || l.Narrative == adjustmentLabel))
            .Select(l => new { l.JournalEntryId, l.BaseDebit, l.BaseCredit }).ToListAsync(ct);
        if (rows.Select(x => x.JournalEntryId).Distinct().Count() != journalIds.Length)
            throw new InvalidOperationException("Prior settlement carrying releases cannot be verified.");
        var released = rows.Sum(x => receivable ? x.BaseCredit - x.BaseDebit : x.BaseDebit - x.BaseCredit);
        var remaining = sourceBase - released;
        if (remaining < 0m)
            throw new InvalidOperationException("Prior settlements exceed the invoice carrying amount.");
        return RealisedFxSettlement.Calculate(outstanding, remaining, applied, 1m, receivable).CarryingReleased;
    }

    /// <summary>For an isolated open invoice, reconcile the entire control balance to
    /// the invoice before releasing its share of the revalued carrying amount.
    /// Shared pools require explicit per-invoice revaluation allocations.</summary>
    public static async Task<decimal?> RevaluedCarryingAsync(ApexErpDbContext db, Guid companyId,
        Guid control, Guid invoiceId, bool receivable, string currency, string functional,
        DateTime date, decimal outstanding, decimal applied, CancellationToken ct)
    {
        var hasRevaluation = await db.JournalLines.AnyAsync(l => l.GlAccountId == control &&
            l.JournalEntry!.CompanyId == companyId && l.JournalEntry.Source == JournalSource.FxRevaluation, ct);
        if (!hasRevaluation) return null;
        var end = date.Date.AddDays(1);
        // Refuse to consume legacy aggregate revaluations: there is no defensible
        // way to infer their invoice ownership after the fact. New revaluations carry
        // explicit invoice tokens in the posted journal-line narrative.
        var hasAnyInvoiceAllocation = await db.JournalLines.AsNoTracking().AnyAsync(line =>
            line.GlAccountId == control && line.JournalEntry!.CompanyId == companyId &&
            line.JournalEntry.Source == JournalSource.FxRevaluation &&
            line.JournalEntry.EntryDate < end && line.Narrative != null &&
            line.Narrative.Contains("ApexERP-FX-INV:"), ct);
        var hasLegacyRevaluation = await db.JournalLines.AsNoTracking().AnyAsync(line =>
            line.GlAccountId == control && line.JournalEntry!.CompanyId == companyId &&
            line.JournalEntry.Source == JournalSource.FxRevaluation &&
            line.JournalEntry.EntryDate < end && line.Narrative != null &&
            !line.Narrative.Contains("ApexERP-FX-INV:"), ct);
        if (hasLegacyRevaluation && !hasAnyInvoiceAllocation)
            throw new InvalidOperationException("The control account has historical aggregate FX revaluation without invoice allocation evidence; reverse and repost the revaluation using invoice-level allocation before settlement.");

        // Invoice-level allocations are immutable posted GL evidence emitted by
        // FxRevaluationService. They allow shared control accounts to settle without
        // guessing how an account-level adjustment belongs to an individual document.
        decimal originalRate;
        decimal revaluationAdjustment;
        if (receivable)
        {
            var invoice = await db.ArInvoices.AsNoTracking().SingleOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Id == invoiceId, ct)
                ?? throw new InvalidOperationException("The AR invoice for FX settlement allocation was not found.");
            originalRate = invoice.ExchangeRate;
            revaluationAdjustment = await (from line in db.JournalLines.AsNoTracking()
                join journal in db.JournalEntries.AsNoTracking() on line.JournalEntryId equals journal.Id
                where line.GlAccountId == control && journal.CompanyId == companyId &&
                    journal.Source == JournalSource.FxRevaluation &&
                    (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                    journal.EntryDate < end && line.Narrative != null &&
                    line.Narrative.Contains($"ApexERP-FX-INV:{invoiceId:N}")
                select line.BaseDebit - line.BaseCredit).SumAsync(ct);
        }
        else
        {
            var invoice = await db.ApInvoices.AsNoTracking().SingleOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Id == invoiceId, ct)
                ?? throw new InvalidOperationException("The AP invoice for FX settlement allocation was not found.");
            originalRate = invoice.ExchangeRate;
            revaluationAdjustment = await (from line in db.JournalLines.AsNoTracking()
                join journal in db.JournalEntries.AsNoTracking() on line.JournalEntryId equals journal.Id
                where line.GlAccountId == control && journal.CompanyId == companyId &&
                    journal.Source == JournalSource.FxRevaluation &&
                    (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                    journal.EntryDate < end && line.Narrative != null &&
                    line.Narrative.Contains($"ApexERP-FX-INV:{invoiceId:N}")
                select line.BaseCredit - line.BaseDebit).SumAsync(ct);
        }
        var carryingBalance = JournalValidator.Round(outstanding * originalRate) + revaluationAdjustment;
        if (carryingBalance < 0m)
            throw new InvalidOperationException("Invoice-level FX revaluation evidence produces a negative carrying balance.");
        return RealisedFxSettlement.Calculate(outstanding, carryingBalance, applied, 1m, receivable).CarryingReleased;
    }
}
