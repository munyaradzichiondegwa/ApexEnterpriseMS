using ApexERP.Domain.Common;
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
    public static void ValidateOriginalSourceCarrying(
        decimal originalForeignControlAmount, decimal originalExchangeRate,
        decimal sourceBase, string invoiceReference)
    {
        if (originalForeignControlAmount <= 0m || originalExchangeRate <= 0m || sourceBase < 0m)
            throw new InvalidOperationException("The invoice's original foreign control amount, exchange rate and posted functional carrying value must be positive.");
        var expectedBase = JournalValidator.Round(originalForeignControlAmount * originalExchangeRate);
        if (JournalValidator.Round(sourceBase) != expectedBase)
            throw new InvalidOperationException($"Invoice {invoiceReference} source journal carrying value does not reconcile to its original foreign control amount and exchange rate; FX settlement is blocked.");
    }

    /// <summary>Release the residual invoice carrying amount at its original transaction rate.
    /// Current outstanding already incorporates prior receipts/payments and approved credit notes.</summary>
    public static async Task<decimal> OriginalCarryingAsync(ApexErpDbContext db, Guid companyId,
        Guid control, Guid invoiceId, bool receivable, decimal outstanding, decimal applied,
        decimal sourceBase, DateTime settlementDate, CancellationToken ct)
    {
        var invoiceEvidence = receivable
            ? await db.ArInvoices.AsNoTracking().Where(x => x.CompanyId == companyId && x.Id == invoiceId)
                .Select(x => new { x.ExchangeRate, ForeignControlAmount = x.Total }).SingleOrDefaultAsync(ct)
            : await db.ApInvoices.AsNoTracking().Where(x => x.CompanyId == companyId && x.Id == invoiceId)
                .Select(x => new { x.ExchangeRate, ForeignControlAmount = x.Total - x.WhtAmount }).SingleOrDefaultAsync(ct);
        if (invoiceEvidence == null)
            throw new InvalidOperationException("The invoice's original source evidence is unavailable for FX settlement.");
        ValidateOriginalSourceCarrying(invoiceEvidence.ForeignControlAmount, invoiceEvidence.ExchangeRate,
            sourceBase, invoiceId.ToString("N"));
        await ValidatePriorSettlementEvidenceAsync(db, companyId, control, invoiceId, receivable, settlementDate, ct);
        var remainingCarrying = JournalValidator.Round(outstanding * invoiceEvidence.ExchangeRate);
        return RealisedFxSettlement.Calculate(outstanding, remainingCarrying, applied, 1m, receivable).CarryingReleased;
    }

    private static async Task ValidatePriorSettlementEvidenceAsync(ApexErpDbContext db,
        Guid companyId, Guid control, Guid invoiceId, bool receivable, DateTime settlementDate,
        CancellationToken ct)
    {
        var endExclusive = settlementDate.Date.AddDays(1);
        Dictionary<Guid, (string Reference, DateTime Date, decimal Amount)> expectedDocuments;
        if (receivable)
        {
            var rows = await (from allocation in db.ArReceiptAllocations
                join receipt in db.ArReceipts on allocation.ArReceiptId equals receipt.Id
                where allocation.ArInvoiceId == invoiceId && receipt.CompanyId == companyId &&
                    receipt.ReceiptDate < endExclusive
                select new { receipt.JournalEntryId, receipt.ReceiptNo, receipt.ReceiptDate, allocation.AmountApplied }).ToListAsync(ct);
            if (rows.Any(x => !x.JournalEntryId.HasValue))
                throw new InvalidOperationException("Prior AR settlements lack journal evidence.");
            expectedDocuments = rows.GroupBy(x => x.JournalEntryId!.Value).ToDictionary(
                group => group.Key, group => (group.First().ReceiptNo, group.First().ReceiptDate, group.Sum(x => x.AmountApplied)));
        }
        else
        {
            var rows = await (from allocation in db.ApPaymentAllocations
                join payment in db.ApPayments on allocation.ApPaymentId equals payment.Id
                where allocation.ApInvoiceId == invoiceId && payment.CompanyId == companyId &&
                    payment.PaymentDate < endExclusive
                select new { payment.JournalEntryId, payment.PaymentNo, payment.PaymentDate, allocation.AmountApplied }).ToListAsync(ct);
            if (rows.Any(x => !x.JournalEntryId.HasValue))
                throw new InvalidOperationException("Prior AP settlements lack journal evidence.");
            expectedDocuments = rows.GroupBy(x => x.JournalEntryId!.Value).ToDictionary(
                group => group.Key, group => (group.First().PaymentNo, group.First().PaymentDate, group.Sum(x => x.AmountApplied)));
        }
        var ids = expectedDocuments.Keys.ToArray();
        if (ids.Length == 0) return;
        var label = (receivable ? "AR" : "AP") + " settlement invoice " + invoiceId.ToString("N");
        var adjustmentLabel = "Revalued " + (receivable ? "AR" : "AP") +
            " settlement invoice " + invoiceId.ToString("N");
        var invoiceEvidence = receivable
            ? await db.ArInvoices.AsNoTracking().Where(x => x.CompanyId == companyId && x.Id == invoiceId)
                .Select(x => new { x.Currency, x.ExchangeRate, ProjectId = (Guid?)null, FundCentreId = (Guid?)null, GrantId = (Guid?)null }).SingleOrDefaultAsync(ct)
            : await db.ApInvoices.AsNoTracking().Where(x => x.CompanyId == companyId && x.Id == invoiceId)
                .Select(x => new { x.Currency, x.ExchangeRate, x.ProjectId, x.FundCentreId, x.GrantId }).SingleOrDefaultAsync(ct);
        if (invoiceEvidence == null || invoiceEvidence.ExchangeRate <= 0m)
            throw new InvalidOperationException("The invoice currency and original exchange rate are unavailable for prior-settlement evidence.");
        var functionalCurrency = await db.Companies.IgnoreQueryFilters()
            .Where(x => x.Id == companyId && db.CurrentCompanyId == companyId)
            .Select(x => x.FunctionalCurrency ?? x.BaseCurrency).SingleOrDefaultAsync(ct);
        if (string.IsNullOrWhiteSpace(functionalCurrency))
            throw new InvalidOperationException("The company's functional currency is unavailable for prior-settlement evidence.");

        Guid? projectCostCentreId = null;
        if (invoiceEvidence.ProjectId.HasValue)
        {
            var project = await db.Projects.AsNoTracking().SingleOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Id == invoiceEvidence.ProjectId.Value, ct)
                ?? throw new InvalidOperationException("The AP settlement project's configured cost centre is unavailable.");
            projectCostCentreId = project.CostCentreId;
        }
        var journals = await db.JournalEntries.AsNoTracking().Include(x => x.Lines).Where(x =>
            ids.Contains(x.Id) && x.CompanyId == companyId).ToListAsync(ct);
        var reversals = ids.Length == 0
            ? new List<JournalEntry>()
            : await db.JournalEntries.AsNoTracking().Include(x => x.Lines).Where(x =>
                x.CompanyId == companyId && x.Status == JournalStatus.Posted &&
                x.ReversalOfId.HasValue && ids.Contains(x.ReversalOfId.Value)).ToListAsync(ct);
        var reversalsByOriginal = reversals.ToDictionary(x => x.ReversalOfId!.Value);
        var expectedSource = receivable ? JournalSource.AR : JournalSource.AP;
        foreach (var journal in journals)
        {
            var expectedDocument = expectedDocuments[journal.Id];
            var hasReversal = reversalsByOriginal.TryGetValue(journal.Id, out var reversal);
            var lifecycleIsValid = journal.Status == JournalStatus.Posted
                ? !hasReversal
                : journal.Status == JournalStatus.Reversed && hasReversal &&
                    reversal!.EntryDate.Date < settlementDate.Date &&
                    JournalReversesExactly(journal, reversal);
            var settlementLines = journal.Lines.Where(line =>
                line.GlAccountId == control && line.Narrative == label).ToList();
            var adjustmentLines = journal.Lines.Where(line =>
                line.GlAccountId == control && line.Narrative == adjustmentLabel).ToList();
            var settlementLine = settlementLines.Count == 1 ? settlementLines[0] : null;
            var directionIsValid = settlementLine != null &&
                (receivable
                    ? settlementLine.Debit == 0m && settlementLine.Credit == expectedDocument.Amount
                    : settlementLine.Credit == 0m && settlementLine.Debit == expectedDocument.Amount);
            if (!lifecycleIsValid || journal.Source != expectedSource ||
                journal.ReversalOfId.HasValue ||
                journal.Reference != expectedDocument.Reference ||
                journal.EntryDate.Date != expectedDocument.Date.Date ||
                journal.EntryDate >= settlementDate.Date.AddDays(1) ||
                settlementLine == null || !directionIsValid ||
                !string.Equals(settlementLine.Currency, invoiceEvidence.Currency, StringComparison.OrdinalIgnoreCase) ||
                Math.Abs(settlementLine.ExchangeRate - invoiceEvidence.ExchangeRate) > 0.0000001m ||
                settlementLine.ProjectId != invoiceEvidence.ProjectId ||
                settlementLine.FundCentreId != invoiceEvidence.FundCentreId ||
                settlementLine.GrantId != invoiceEvidence.GrantId ||
                settlementLine.CostCentreId != projectCostCentreId ||
                Math.Abs(settlementLine.BaseDebit -
                    JournalValidator.Round(settlementLine.Debit * settlementLine.ExchangeRate)) > 0.01m ||
                Math.Abs(settlementLine.BaseCredit -
                    JournalValidator.Round(settlementLine.Credit * settlementLine.ExchangeRate)) > 0.01m ||
                adjustmentLines.Count > 1 ||
                (!receivable && journal.Lines.Where(line => line.Narrative ==
                    "Realised FX gain/loss AP settlement invoice " + invoiceId.ToString("N"))
                    .Any(line => line.ProjectId != invoiceEvidence.ProjectId ||
                        line.FundCentreId != invoiceEvidence.FundCentreId ||
                        line.GrantId != invoiceEvidence.GrantId || line.CostCentreId != projectCostCentreId ||
                        !string.Equals(line.Currency, functionalCurrency, StringComparison.OrdinalIgnoreCase) ||
                        Math.Abs(line.ExchangeRate - 1m) > 0.0000001m ||
                        Math.Abs(line.BaseDebit - line.Debit) > 0.01m ||
                        Math.Abs(line.BaseCredit - line.Credit) > 0.01m)) ||
                adjustmentLines.Any(line => line.Debit < 0m || line.Credit < 0m ||
                    (line.Debit > 0m && line.Credit > 0m) ||
                    !string.Equals(line.Currency, functionalCurrency, StringComparison.OrdinalIgnoreCase) ||
                    Math.Abs(line.ExchangeRate - 1m) > 0.0000001m ||
                    line.ProjectId != invoiceEvidence.ProjectId ||
                    line.FundCentreId != invoiceEvidence.FundCentreId ||
                    line.GrantId != invoiceEvidence.GrantId ||
                    line.CostCentreId != projectCostCentreId ||
                    Math.Abs(line.BaseDebit - JournalValidator.Round(line.Debit)) > 0.01m ||
                    Math.Abs(line.BaseCredit - JournalValidator.Round(line.Credit)) > 0.01m))
                throw new InvalidOperationException("Prior settlement carrying releases cannot be verified against an exact posted journal and any required reversal evidence. Backdated settlement before a later reversal is not supported.");
        }
        if (journals.Count != ids.Length)
            throw new InvalidOperationException("A prior settlement journal is missing from the company's posted ledger.");
    }

    private static bool JournalReversesExactly(JournalEntry original, JournalEntry reversal)
    {
        if (original.CompanyId != reversal.CompanyId ||
            original.Status != JournalStatus.Reversed ||
            reversal.Status != JournalStatus.Posted ||
            reversal.ReversalOfId != original.Id ||
            original.Source != reversal.Source || original.Reference != reversal.Reference ||
            original.Lines.Count < 2 || original.Lines.Count != reversal.Lines.Count ||
            reversal.EntryDate.Date < original.EntryDate.Date)
            return false;
        var remaining = reversal.Lines.ToList();
        foreach (var source in original.Lines)
        {
            var matches = remaining.Where(candidate =>
                candidate.GlAccountId == source.GlAccountId &&
                candidate.Debit == source.Credit && candidate.Credit == source.Debit &&
                candidate.BaseDebit == source.BaseCredit && candidate.BaseCredit == source.BaseDebit &&
                candidate.Currency == source.Currency && candidate.ExchangeRate == source.ExchangeRate &&
                candidate.CostCentreId == source.CostCentreId &&
                candidate.FundCentreId == source.FundCentreId &&
                candidate.GrantId == source.GrantId &&
                candidate.ProjectId == source.ProjectId &&
                candidate.TaxCodeId == source.TaxCodeId &&
                // FX invoice-allocation narratives are immutable attribution evidence and
                // must match exactly. Other lines are compared as an accounting multiset:
                // identical debit/credit lines are valid duplicates, not ambiguous reversals.
                (!source.Narrative?.Contains("ApexERP-FX-INV:", StringComparison.Ordinal) == true ||
                    string.Equals(candidate.Narrative, source.Narrative, StringComparison.Ordinal))).ToList();
            if (matches.Count == 0) return false;
            remaining.Remove(matches[0]);
        }
        return remaining.Count == 0;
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
        // A shared control account can carry several foreign currencies. Only a
        // revaluation for this invoice currency may affect its carrying amount.
        // Legacy rows without currency provenance remain fail-closed because their
        // relationship to this settlement cannot be established safely.
        var currencyEvidence = $"IAS 21 {currency.ToUpperInvariant()} closing-rate revaluation";
        var hasRevaluation = await db.JournalLines.AnyAsync(l => l.GlAccountId == control &&
            l.JournalEntry!.CompanyId == companyId && l.JournalEntry.Source == JournalSource.FxRevaluation &&
            (l.JournalEntry.Status == JournalStatus.Posted || l.JournalEntry.Status == JournalStatus.Reversed) &&
            l.JournalEntry.EntryDate < end &&
            (l.Narrative == null || l.Narrative.Contains(currencyEvidence)), ct);
        if (!hasRevaluation) return null;
        // Revalued releases must prove the same prior settlement chain as original-rate releases.
        // Otherwise a forged or unjournaled earlier allocation could reduce the outstanding
        // balance while still consuming a proportional share of immutable FX evidence.
        await ValidatePriorSettlementEvidenceAsync(db, companyId, control, invoiceId,
            receivable, date, ct);
        // Refuse to consume legacy aggregate revaluations: there is no defensible
        // way to infer their invoice ownership after the fact. New revaluations carry
        // explicit invoice tokens in the posted journal-line narrative.
        var legacyIds = await db.JournalLines.AsNoTracking().Where(line =>
            line.GlAccountId == control && line.JournalEntry!.CompanyId == companyId &&
            line.JournalEntry.Source == JournalSource.FxRevaluation &&
            (line.JournalEntry.Status == JournalStatus.Posted || line.JournalEntry.Status == JournalStatus.Reversed) &&
            !line.JournalEntry.ReversalOfId.HasValue && line.JournalEntry.EntryDate < end &&
            (line.Narrative == null ||
             (line.Narrative.Contains(currencyEvidence) && !line.Narrative.Contains("ApexERP-FX-INV:"))))
            .Select(line => line.JournalEntryId).Distinct().ToArrayAsync(ct);
        if (legacyIds.Length != 0)
        {
            // Current status alone is not an as-of test: a later reversal must not
            // erase an aggregate adjustment from an earlier settlement date.
            await ValidateRevaluationJournalsAsync(db, companyId, legacyIds, end, ct);
            var reversedByCutoff = await db.JournalEntries.AsNoTracking().Where(j =>
                j.CompanyId == companyId && j.ReversalOfId.HasValue &&
                legacyIds.Contains(j.ReversalOfId.Value) && j.Status == JournalStatus.Posted &&
                j.EntryDate < end).Select(j => j.ReversalOfId!.Value).ToListAsync(ct);
            if (legacyIds.Except(reversedByCutoff).Any())
                throw new InvalidOperationException("The control account has historical aggregate FX revaluation without invoice allocation evidence at the settlement date; reverse and repost using invoice-level allocation before settlement.");
        }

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
            if (originalRate <= 0m)
                throw new InvalidOperationException("The AR invoice's original exchange rate is unavailable for FX settlement.");
            var originalRows = await (from line in db.JournalLines.AsNoTracking()
                join journal in db.JournalEntries.AsNoTracking() on line.JournalEntryId equals journal.Id
                where line.GlAccountId == control && journal.CompanyId == companyId &&
                    journal.Source == JournalSource.FxRevaluation && !journal.ReversalOfId.HasValue &&
                    (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                    journal.EntryDate < end && line.Narrative != null &&
                    line.Narrative.Contains($"ApexERP-FX-INV:{invoiceId:N}")
                select new { journal.Id, line.Narrative, Amount = line.BaseDebit - line.BaseCredit }).ToListAsync(ct);
            var originalIds = originalRows.Select(x => x.Id).ToArray();
            await ValidateRevaluationJournalsAsync(db, companyId, originalIds, end, ct);
            var reversals = originalIds.Length == 0 ? new List<RevaluationReversalRow>() :
                (await (from reversal in db.JournalEntries.AsNoTracking()
                    join line in db.JournalLines.AsNoTracking() on reversal.Id equals line.JournalEntryId
                    where reversal.CompanyId == companyId && reversal.ReversalOfId.HasValue &&
                        originalIds.Contains(reversal.ReversalOfId.GetValueOrDefault()) && reversal.Status == JournalStatus.Posted &&
                        reversal.EntryDate < end && line.GlAccountId == control &&
                        line.Narrative != null && line.Narrative.Contains("ApexERP-FX-INV:" + invoiceId.ToString("N"))
                    select new { OriginalId = reversal.ReversalOfId.GetValueOrDefault(), Amount = line.BaseDebit - line.BaseCredit }).ToListAsync(ct))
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
            if (originalRate <= 0m)
                throw new InvalidOperationException("The AP invoice's original exchange rate is unavailable for FX settlement.");
            var originalRows = await (from line in db.JournalLines.AsNoTracking()
                join journal in db.JournalEntries.AsNoTracking() on line.JournalEntryId equals journal.Id
                where line.GlAccountId == control && journal.CompanyId == companyId &&
                    journal.Source == JournalSource.FxRevaluation && !journal.ReversalOfId.HasValue &&
                    (journal.Status == JournalStatus.Posted || journal.Status == JournalStatus.Reversed) &&
                    journal.EntryDate < end && line.Narrative != null &&
                    line.Narrative.Contains($"ApexERP-FX-INV:{invoiceId:N}")
                select new { journal.Id, line.Narrative, Amount = line.BaseCredit - line.BaseDebit }).ToListAsync(ct);
            var originalIds = originalRows.Select(x => x.Id).ToArray();
            await ValidateRevaluationJournalsAsync(db, companyId, originalIds, end, ct);
            var reversals = originalIds.Length == 0 ? new List<RevaluationReversalRow>() :
                (await (from reversal in db.JournalEntries.AsNoTracking()
                    join line in db.JournalLines.AsNoTracking() on reversal.Id equals line.JournalEntryId
                    where reversal.CompanyId == companyId && reversal.ReversalOfId.HasValue &&
                        originalIds.Contains(reversal.ReversalOfId.GetValueOrDefault()) && reversal.Status == JournalStatus.Posted &&
                        reversal.EntryDate < end && line.GlAccountId == control &&
                        line.Narrative != null && line.Narrative.Contains("ApexERP-FX-INV:" + invoiceId.ToString("N"))
                    select new { OriginalId = reversal.ReversalOfId.GetValueOrDefault(), Amount = line.BaseCredit - line.BaseDebit }).ToListAsync(ct))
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
    private static async Task ValidateRevaluationJournalsAsync(ApexErpDbContext db, Guid companyId,
        Guid[] originalIds, DateTime endExclusive, CancellationToken ct)
    {
        if (originalIds.Length == 0) return;
        if (originalIds.Distinct().Count() != originalIds.Length)
            throw new InvalidOperationException("Duplicate invoice allocation lines in an FX revaluation journal.");
        var originals = await db.JournalEntries.AsNoTracking().Include(j => j.Lines)
            .Where(j => j.CompanyId == companyId && originalIds.Contains(j.Id)).ToListAsync(ct);
        var reversals = await db.JournalEntries.AsNoTracking().Include(j => j.Lines)
            .Where(j => j.CompanyId == companyId && j.ReversalOfId.HasValue &&
                originalIds.Contains(j.ReversalOfId.Value)).ToListAsync(ct);
        foreach (var original in originals)
        {
            var linked = reversals.Where(j => j.ReversalOfId == original.Id).ToList();
            if (original.Source != JournalSource.FxRevaluation || original.ReversalOfId.HasValue ||
                original.Lines.Count < 2 || original.Lines.Sum(l => l.BaseDebit) != original.Lines.Sum(l => l.BaseCredit) ||
                (original.Status == JournalStatus.Posted && linked.Count != 0) ||
                (original.Status == JournalStatus.Reversed &&
                    (linked.Count != 1 || !JournalReversesExactly(original, linked[0]))) ||
                original.Status is not (JournalStatus.Posted or JournalStatus.Reversed))
                throw new InvalidOperationException("FX revaluation journal or its reversal lacks exact balanced evidence.");
            // A later reversal is validated but is not included in the as-of carrying value.
            if (linked.Count == 1 && linked[0].EntryDate >= endExclusive) continue;
        }
    }

}
