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
        var arOther = await (from i in db.ArInvoices
            join l in db.JournalLines on i.JournalEntryId equals (Guid?)l.JournalEntryId
            where i.CompanyId == companyId && l.GlAccountId == control && i.Outstanding > 0 &&
                (!receivable || i.Id != invoiceId)
            select i.Id).AnyAsync(ct);
        var apOther = await (from i in db.ApInvoices
            join l in db.JournalLines on i.JournalEntryId equals (Guid?)l.JournalEntryId
            where i.CompanyId == companyId && l.GlAccountId == control && i.Outstanding > 0 &&
                (receivable || i.Id != invoiceId)
            select i.Id).AnyAsync(ct);
        if (arOther || apOther)
            throw new InvalidOperationException("Shared revalued control accounts require invoice-level allocation evidence.");
        var rows = await db.JournalLines.AsNoTracking()
            .Where(l => l.GlAccountId == control && l.JournalEntry!.CompanyId == companyId &&
                (l.JournalEntry.Status == JournalStatus.Posted || l.JournalEntry.Status == JournalStatus.Reversed))
            .Select(l => new { l.Currency, l.Debit, l.Credit, l.BaseDebit, l.BaseCredit,
                l.JournalEntry!.EntryDate, l.JournalEntry.Source, l.JournalEntry.ReversalOfId })
            .ToListAsync(ct);
        if (rows.Any(l => l.EntryDate >= end))
            throw new InvalidOperationException("A backdated settlement cannot use a control account with later postings.");
        if (rows.Any(l => !l.Currency.Equals(currency, StringComparison.OrdinalIgnoreCase) &&
            (!l.Currency.Equals(functional, StringComparison.OrdinalIgnoreCase) ||
             (l.Source != JournalSource.FxRevaluation && !l.ReversalOfId.HasValue))))
            throw new InvalidOperationException("The revalued control account contains unrelated currency movements.");
        var foreign = rows.Where(l => l.Currency.Equals(currency, StringComparison.OrdinalIgnoreCase))
            .Sum(l => l.Debit - l.Credit);
        var carrying = rows.Sum(l => l.BaseDebit - l.BaseCredit);
        if (!receivable) { foreign = -foreign; carrying = -carrying; }
        if (foreign != outstanding || carrying < 0m)
            throw new InvalidOperationException("The revalued control balance does not reconcile to the open invoice.");
        return RealisedFxSettlement.Calculate(outstanding, carrying, applied, 1m, receivable).CarryingReleased;
    }
}
