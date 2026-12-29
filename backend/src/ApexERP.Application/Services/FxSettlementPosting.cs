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
    /// <summary>Release the residual invoice carrying amount at its original transaction rate.
    /// Current outstanding already incorporates prior receipts/payments and approved credit notes.</summary>
    public static async Task<decimal> OriginalCarryingAsync(ApexErpDbContext db, Guid companyId,
        Guid control, Guid invoiceId, bool receivable, decimal outstanding, decimal applied,
        decimal sourceBase, DateTime settlementDate, CancellationToken ct)
    {
        var rate = receivable
            ? await db.ArInvoices.AsNoTracking().Where(x => x.CompanyId == companyId && x.Id == invoiceId)
                .Select(x => (decimal?)x.ExchangeRate).SingleOrDefaultAsync(ct)
            : await db.ApInvoices.AsNoTracking().Where(x => x.CompanyId == companyId && x.Id == invoiceId)
                .Select(x => (decimal?)x.ExchangeRate).SingleOrDefaultAsync(ct);
        if (!rate.HasValue || rate.Value <= 0m)
            throw new InvalidOperationException("The invoice's original exchange rate is unavailable for FX settlement.");
        await ValidatePriorSettlementEvidenceAsync(db, companyId, control, invoiceId, receivable, settlementDate, ct);
        var remainingCarrying = JournalValidator.Round(outstanding * rate.Value);
        return RealisedFxSettlement.Calculate(outstanding, remainingCarrying, applied, 1m, receivable).CarryingReleased;
    }

    private static async Task ValidatePriorSettlementEvidenceAsync(ApexErpDbContext db,
        Guid companyId, Guid control, Guid invoiceId, bool receivable, DateTime settlementDate,
        CancellationToken ct)
    {
        var journalIds = receivable
            ? await (from allocation in db.ArReceiptAllocations
                join receipt in db.ArReceipts on allocation.ArReceiptId equals receipt.Id
                where allocation.ArInvoiceId == invoiceId && receipt.CompanyId == companyId
                select receipt.JournalEntryId).ToListAsync(ct)
            : await (from allocation in db.ApPaymentAllocations
                join payment in db.ApPayments on allocation.ApPaymentId equals payment.Id
                where allocation.ApInvoiceId == invoiceId && payment.CompanyId == companyId
                select payment.JournalEntryId).ToListAsync(ct);
        if (journalIds.Any(x => !x.HasValue))
            throw new InvalidOperationException("Prior settlements lack journal evidence.");
        var ids = journalIds.Select(x => x!.Value).Distinct().ToArray();
        if (ids.Length == 0) return;
        var label = (receivable ? "AR" : "AP") + " settlement invoice " + invoiceId.ToString("N");
        var adjustmentLabel = "Revalued " + (receivable ? "AR" : "AP") +
            " settlement invoice " + invoiceId.ToString("N");
        var evidenced = await db.JournalLines.AsNoTracking().Where(line =>
            ids.Contains(line.JournalEntryId) && line.GlAccountId == control &&
            line.JournalEntry!.CompanyId == companyId &&
            line.JournalEntry.Status == JournalStatus.Posted &&
            line.JournalEntry.EntryDate < settlementDate.Date.AddDays(1) &&
            (line.Narrative == label || line.Narrative == adjustmentLabel))
            .Select(line => line.JournalEntryId).Distinct().ToListAsync(ct);
        if (evidenced.Count != ids.Length)
            throw new InvalidOperationException("Prior settlement carrying releases cannot be verified against posted control-account journals.");
    }

    private sealed record RevaluationAllocationRow(string? Narrative, decimal Amount);
    private sealed record RevaluationReversalRow(Guid OriginalId, decimal Amount);

    private static decimal RemainingRevaluation(
        IReadOnlyCollection<RevaluationAllocationRow> rows, decimal outstanding, Guid invoiceId)
    {
        decimal remaining = 0m;
        foreach (var row in rows)
        {
            const string marker = "ApexERP-FX-FOREIGN:";
            var index = row.Narrative?.IndexOf(marker, StringComparison.Ordinal) ?? -1;
            decimal foreignAtRevaluation;
            if (index < 0 || !decimal.TryParse(row.Narrative!.Substring(index + marker.Length),
                System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture,
                out foreignAtRevaluation) || foreignAtRevaluation <= 0m)
                throw new InvalidOperationException("FX revaluation allocation for invoice " + invoiceId.ToString("N") + " has no valid foreign-balance provenance.");
            if (outstanding > foreignAtRevaluation)
                throw new InvalidOperationException("Open balance for invoice " + invoiceId.ToString("N") + " exceeds the foreign balance captured by its FX revaluation allocation.");
            remaining += JournalValidator.Round(row.Amount * outstanding / foreignAtRevaluation);
        }
        return JournalValidator.Round(remaining);
    }

    /// <summary>Release the invoice's remaining carrying value, including its allocated share of shared-account revaluations.</summary>
    public static async Task<decimal?> RevaluedCarryingAsync(ApexErpDbContext db, Guid companyId,
        Guid control, Guid invoiceId, bool receivable, string currency, string functional,
        DateTime date, decimal outstanding, decimal applied, CancellationToken ct)
    {
        var end = date.Date.AddDays(1);
        var hasRevaluation = await db.JournalLines.AnyAsync(l => l.GlAccountId == control &&
            l.JournalEntry!.CompanyId == companyId && l.JournalEntry.Source == JournalSource.FxRevaluation &&
            (l.JournalEntry.Status == JournalStatus.Posted || l.JournalEntry.Status == JournalStatus.Reversed) &&
            l.JournalEntry.EntryDate < end, ct);
        if (!hasRevaluation) return null;
        // Refuse to consume legacy aggregate revaluations: there is no defensible
        // way to infer their invoice ownership after the fact. New revaluations carry
        // explicit invoice tokens in the posted journal-line narrative.
        var hasLegacyRevaluation = await db.JournalLines.AsNoTracking().AnyAsync(line =>
            line.GlAccountId == control && line.JournalEntry!.CompanyId == companyId &&
            line.JournalEntry.Source == JournalSource.FxRevaluation &&
            !line.JournalEntry.ReversalOfId.HasValue && line.JournalEntry.EntryDate < end &&
            (line.Narrative == null || !line.Narrative.Contains("ApexERP-FX-INV:")), ct);
        if (hasLegacyRevaluation)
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
            var originalRows = await (from line in db.JournalLines.AsNoTracking()
                join journal in db.JournalEntries.AsNoTracking() on line.JournalEntryId equals journal.Id
                where line.GlAccountId == control && journal.CompanyId == companyId &&
                    journal.Source == JournalSource.FxRevaluation && !journal.ReversalOfId.HasValue &&
                    (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                    journal.EntryDate < end && line.Narrative != null &&
                    line.Narrative.Contains($"ApexERP-FX-INV:{invoiceId:N}")
                select new { journal.Id, line.Narrative, Amount = line.BaseDebit - line.BaseCredit }).ToListAsync(ct);
            var originalIds = originalRows.Select(x => x.Id).ToArray();
            var reversals = originalIds.Length == 0 ? new List<RevaluationReversalRow>() :
                (await (from reversal in db.JournalEntries.AsNoTracking()
                    join line in db.JournalLines.AsNoTracking() on reversal.Id equals line.JournalEntryId
                    where reversal.CompanyId == companyId && reversal.ReversalOfId.HasValue &&
                        originalIds.Contains(reversal.ReversalOfId.Value) && reversal.Status == JournalStatus.Posted &&
                        reversal.EntryDate < end && line.GlAccountId == control &&
                        line.Narrative != null && line.Narrative.Contains("ApexERP-FX-INV:" + invoiceId.ToString("N"))
                    select new { OriginalId = reversal.ReversalOfId.Value, Amount = line.BaseDebit - line.BaseCredit }).ToListAsync(ct))
                    .Select(x => new RevaluationReversalRow(x.OriginalId, x.Amount)).ToList();
            var allocationRows = originalRows.Select(x => new RevaluationAllocationRow(x.Narrative, x.Amount))
                .Concat(reversals.Select(x => new RevaluationAllocationRow(
                    originalRows.Single(o => o.Id == x.OriginalId).Narrative, x.Amount))).ToList();
            revaluationAdjustment = RemainingRevaluation(allocationRows, outstanding, invoiceId);
        }
        else
        {
            var invoice = await db.ApInvoices.AsNoTracking().SingleOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Id == invoiceId, ct)
                ?? throw new InvalidOperationException("The AP invoice for FX settlement allocation was not found.");
            originalRate = invoice.ExchangeRate;
            var originalRows = await (from line in db.JournalLines.AsNoTracking()
                join journal in db.JournalEntries.AsNoTracking() on line.JournalEntryId equals journal.Id
                where line.GlAccountId == control && journal.CompanyId == companyId &&
                    journal.Source == JournalSource.FxRevaluation && !journal.ReversalOfId.HasValue &&
                    (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                    journal.EntryDate < end && line.Narrative != null &&
                    line.Narrative.Contains($"ApexERP-FX-INV:{invoiceId:N}")
                select new { journal.Id, line.Narrative, Amount = line.BaseCredit - line.BaseDebit }).ToListAsync(ct);
            var originalIds = originalRows.Select(x => x.Id).ToArray();
            var reversals = originalIds.Length == 0 ? new List<RevaluationReversalRow>() :
                (await (from reversal in db.JournalEntries.AsNoTracking()
                    join line in db.JournalLines.AsNoTracking() on reversal.Id equals line.JournalEntryId
                    where reversal.CompanyId == companyId && reversal.ReversalOfId.HasValue &&
                        originalIds.Contains(reversal.ReversalOfId.Value) && reversal.Status == JournalStatus.Posted &&
                        reversal.EntryDate < end && line.GlAccountId == control &&
                        line.Narrative != null && line.Narrative.Contains("ApexERP-FX-INV:" + invoiceId.ToString("N"))
                    select new { OriginalId = reversal.ReversalOfId.Value, Amount = line.BaseCredit - line.BaseDebit }).ToListAsync(ct))
                    .Select(x => new RevaluationReversalRow(x.OriginalId, x.Amount)).ToList();
            var allocationRows = originalRows.Select(x => new RevaluationAllocationRow(x.Narrative, x.Amount))
                .Concat(reversals.Select(x => new RevaluationAllocationRow(
                    originalRows.Single(o => o.Id == x.OriginalId).Narrative, x.Amount))).ToList();
            revaluationAdjustment = RemainingRevaluation(allocationRows, outstanding, invoiceId);
        }
        var carryingBalance = JournalValidator.Round(outstanding * originalRate) + revaluationAdjustment;
        if (carryingBalance < 0m)
            throw new InvalidOperationException("Invoice-level FX revaluation evidence produces a negative carrying balance.");
        return RealisedFxSettlement.Calculate(outstanding, carryingBalance, applied, 1m, receivable).CarryingReleased;
    }
}
, reconcile the entire control balance to
    /// the invoice before releasing its share of the revalued carrying amount.
    /// Shared pools require explicit per-invoice revaluation allocations.</summary>
    public static async Task<decimal?> RevaluedCarryingAsync(ApexErpDbContext db, Guid companyId,
        Guid control, Guid invoiceId, bool receivable, string currency, string functional,
        DateTime date, decimal outstanding, decimal applied, CancellationToken ct)
    {
        var end = date.Date.AddDays(1);
        var hasRevaluation = await db.JournalLines.AnyAsync(l => l.GlAccountId == control &&
            l.JournalEntry!.CompanyId == companyId && l.JournalEntry.Source == JournalSource.FxRevaluation &&
            (l.JournalEntry.Status == JournalStatus.Posted || l.JournalEntry.Status == JournalStatus.Reversed) &&
            l.JournalEntry.EntryDate < end, ct);
        if (!hasRevaluation) return null;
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
            var allocationRows = await (from line in db.JournalLines.AsNoTracking()
                join journal in db.JournalEntries.AsNoTracking() on line.JournalEntryId equals journal.Id
                where line.GlAccountId == control && journal.CompanyId == companyId &&
                    journal.Source == JournalSource.FxRevaluation &&
                    (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                    journal.EntryDate < end && line.Narrative != null &&
                    line.Narrative.Contains($"ApexERP-FX-INV:{invoiceId:N}")
                select new RevaluationAllocationRow(line.Narrative, line.BaseDebit - line.BaseCredit)).ToListAsync(ct);
            revaluationAdjustment = RemainingRevaluation(allocationRows, outstanding, invoiceId);
        }
        else
        {
            var invoice = await db.ApInvoices.AsNoTracking().SingleOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Id == invoiceId, ct)
                ?? throw new InvalidOperationException("The AP invoice for FX settlement allocation was not found.");
            originalRate = invoice.ExchangeRate;
            var allocationRows = await (from line in db.JournalLines.AsNoTracking()
                join journal in db.JournalEntries.AsNoTracking() on line.JournalEntryId equals journal.Id
                where line.GlAccountId == control && journal.CompanyId == companyId &&
                    journal.Source == JournalSource.FxRevaluation &&
                    (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                    journal.EntryDate < end && line.Narrative != null &&
                    line.Narrative.Contains($"ApexERP-FX-INV:{invoiceId:N}")
                select new RevaluationAllocationRow(line.Narrative, line.BaseCredit - line.BaseDebit)).ToListAsync(ct);
            revaluationAdjustment = RemainingRevaluation(allocationRows, outstanding, invoiceId);
        }
        var carryingBalance = JournalValidator.Round(outstanding * originalRate) + revaluationAdjustment;
        if (carryingBalance < 0m)
            throw new InvalidOperationException("Invoice-level FX revaluation evidence produces a negative carrying balance.");
        return RealisedFxSettlement.Calculate(outstanding, carryingBalance, applied, 1m, receivable).CarryingReleased;
    }
}
