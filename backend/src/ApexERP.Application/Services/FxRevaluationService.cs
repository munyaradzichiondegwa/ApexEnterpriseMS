using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services;

public sealed record FxRevaluationLine(
    Guid GlAccountId, string AccountCode, string AccountName, string Currency,
    decimal ForeignCurrencyBalance, decimal CurrentFunctionalBalance, decimal ClosingRate,
    DateTime RateDate, bool IsManualOverride, string RateSource, string? SourceReference,
    bool IsInverseRate, decimal RevaluedFunctionalBalance, decimal Adjustment);

public sealed record FxRevaluationPreview(
    Guid CompanyId, string FunctionalCurrency, DateTime AsOfDate,
    IReadOnlyList<FxRevaluationLine> Lines, IReadOnlyList<string> MissingRates,
    decimal NetAdjustment);

/// <summary>
/// IAS 21 monetary-item revaluation worksheet and controlled GL posting.
/// Revaluation is based on the outstanding foreign-currency monetary balance and its
/// existing functional-currency carrying amount; it does not retranslate non-monetary
/// historical-cost items or rewrite posted source transactions.
/// </summary>
public sealed class FxRevaluationService
{
    private readonly ApexErpDbContext _db;
    private readonly GlPostingService _gl;

    public FxRevaluationService(ApexErpDbContext db, GlPostingService gl)
    {
        _db = db;
        _gl = gl;
    }

    public async Task<FxRevaluationPreview> PreviewAsync(Guid companyId, DateTime asOfDate, CancellationToken ct = default)
    {
        asOfDate = DateTime.SpecifyKind(asOfDate.Date, DateTimeKind.Utc);
        var company = await _db.Companies.IgnoreQueryFilters().FirstOrDefaultAsync(c => c.Id == companyId && _db.CurrentCompanyId == companyId, ct)
            ?? throw new InvalidOperationException("Company not found.");
        var functionalCurrency = company.FunctionalCurrency.Trim().ToUpperInvariant();
        var configuredMaxAge = await _db.CompanySettings
            .Where(setting => setting.CompanyId == companyId && setting.Key == "gl.fx.rateMaxAgeDays")
            .Select(setting => setting.Value).SingleOrDefaultAsync(ct);
        var maxRateAgeDays = ExchangeRateResolver.ResolveMaximumAgeDays(configuredMaxAge);
        var asOfExclusive = ReportingDates.EndExclusive(asOfDate);

        var balances = await _db.JournalLines
            .Where(l => l.JournalEntry!.CompanyId == companyId &&
                (l.JournalEntry.Status == JournalStatus.Posted || l.JournalEntry.Status == JournalStatus.Reversed) &&
                l.JournalEntry.EntryDate < asOfExclusive &&
                l.Currency.ToUpper() != functionalCurrency)
            .GroupBy(l => new { l.GlAccountId, l.Currency })
            .Select(g => new
            {
                g.Key.GlAccountId,
                Currency = g.Key.Currency,
                ForeignBalance = g.Sum(x => x.Debit - x.Credit),
                FunctionalBalance = g.Sum(x => x.BaseDebit - x.BaseCredit)
            })
            .Where(x => x.ForeignBalance != 0m || x.FunctionalBalance != 0m)
            .ToListAsync(ct);

        var accountIds = balances.Select(x => x.GlAccountId).Distinct().ToList();
        var accounts = await _db.GlAccounts.Where(a => a.CompanyId == companyId && accountIds.Contains(a.Id) &&
            (a.Type == GlAccountType.Asset || a.Type == GlAccountType.Liability) && a.IsMonetary).ToDictionaryAsync(a => a.Id, ct);

        // A prior revaluation changes the functional-currency carrying amount of the
        // monetary account without changing its foreign-currency quantity. Include those
        // posted adjustments (and their posted reversals) so the next period posts only
        // the movement since the last carrying-value measurement.
        var priorFxJournals = await _db.JournalEntries.AsNoTracking().Include(j => j.Lines)
            .Where(j => j.CompanyId == companyId && j.Source == JournalSource.FxRevaluation &&
                !j.ReversalOfId.HasValue &&
                (j.Status == JournalStatus.Posted || j.Status == JournalStatus.Reversed) &&
                j.EntryDate < asOfExclusive && j.Lines.Any(line => accountIds.Contains(line.GlAccountId)))
            .ToListAsync(ct);
        var priorFxJournalIds = priorFxJournals.Select(j => j.Id).ToArray();
        var priorFxReversals = priorFxJournalIds.Length == 0
            ? new List<JournalEntry>()
            : await _db.JournalEntries.AsNoTracking().Include(j => j.Lines)
                .Where(j => j.CompanyId == companyId && j.ReversalOfId.HasValue &&
                    priorFxJournalIds.Contains(j.ReversalOfId.Value))
                .ToListAsync(ct);
        var priorFxReversalsByOriginal = priorFxReversals
            .GroupBy(j => j.ReversalOfId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());
        foreach (var original in priorFxJournals)
        {
            var linked = priorFxReversalsByOriginal.GetValueOrDefault(original.Id) ?? new List<JournalEntry>();
            if ((original.Status == JournalStatus.Posted && linked.Count != 0) ||
                (original.Status == JournalStatus.Reversed &&
                    (linked.Count != 1 || !ReconciliationService.JournalReversesExactly(original, linked[0]))) ||
                original.Status is not (JournalStatus.Posted or JournalStatus.Reversed))
                throw new InvalidOperationException("A prior FX revaluation has missing, duplicated or altered reversal evidence; subsequent carrying-value measurement is blocked.");
        }
        var priorFxReversalIds = priorFxReversals
            .Where(j => j.Status == JournalStatus.Posted && j.EntryDate < asOfExclusive)
            .Select(j => j.Id).ToArray();
        var priorFxAdjustmentJournalIds = priorFxJournalIds.Concat(priorFxReversalIds).Distinct().ToArray();
        var priorFxAdjustments = priorFxAdjustmentJournalIds.Length == 0
            ? new Dictionary<Guid, decimal>()
            : await _db.JournalLines.AsNoTracking()
                .Where(l => accountIds.Contains(l.GlAccountId) &&
                    priorFxAdjustmentJournalIds.Contains(l.JournalEntryId) &&
                    l.Currency.ToUpper() == functionalCurrency)
                .GroupBy(l => l.GlAccountId)
                .Select(g => new { AccountId = g.Key, Amount = g.Sum(x => x.Debit - x.Credit) })
                .ToDictionaryAsync(x => x.AccountId, x => x.Amount, ct);

        // Prior foreign-currency settlements can post a functional-currency carrying
        // release directly to the AR/AP control account (for example, the portion of
        // an invoice-level revaluation consumed by a partial receipt/payment). Those
        // posted releases are part of the account's carrying amount at the next close.
        // Include the original release and any posted reversal as-of the requested date.
        var settlementAdjustmentRows = await _db.JournalLines.AsNoTracking()
            .Where(line => accountIds.Contains(line.GlAccountId) &&
                line.Currency.ToUpper() == functionalCurrency &&
                line.Narrative != null &&
                (line.Narrative.StartsWith("Revalued AR settlement invoice ") ||
                 line.Narrative.StartsWith("Revalued AP settlement invoice ")) &&
                line.JournalEntry!.CompanyId == companyId &&
                (line.JournalEntry.Source == JournalSource.AR || line.JournalEntry.Source == JournalSource.AP) &&
                !line.JournalEntry.ReversalOfId.HasValue &&
                (line.JournalEntry.Status == JournalStatus.Posted || line.JournalEntry.Status == JournalStatus.Reversed) &&
                line.JournalEntry.EntryDate < asOfExclusive)
            .Select(line => new { AccountId = line.GlAccountId, JournalId = line.JournalEntryId,
                Amount = line.BaseDebit - line.BaseCredit })
            .ToListAsync(ct);
        var settlementJournalIds = settlementAdjustmentRows.Select(line => line.JournalId).Distinct().ToArray();
        var settlementJournals = settlementJournalIds.Length == 0
            ? new List<JournalEntry>()
            : await _db.JournalEntries.AsNoTracking().Include(j => j.Lines)
                .Where(j => j.CompanyId == companyId && settlementJournalIds.Contains(j.Id))
                .ToListAsync(ct);
        var settlementReversals = settlementJournalIds.Length == 0
            ? new List<JournalEntry>()
            : await _db.JournalEntries.AsNoTracking().Include(j => j.Lines)
                .Where(j => j.CompanyId == companyId && j.ReversalOfId.HasValue &&
                    settlementJournalIds.Contains(j.ReversalOfId.Value))
                .ToListAsync(ct);
        var settlementReversalsByOriginal = settlementReversals
            .GroupBy(j => j.ReversalOfId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());
        if (settlementJournals.Count != settlementJournalIds.Length)
            throw new InvalidOperationException("A prior AR/AP FX settlement adjustment has no same-company source journal.");
        foreach (var original in settlementJournals)
        {
            var linked = settlementReversalsByOriginal.GetValueOrDefault(original.Id) ?? new List<JournalEntry>();
            if (original.ReversalOfId.HasValue ||
                original.Source is not (JournalSource.AR or JournalSource.AP) ||
                (original.Status == JournalStatus.Posted && linked.Count != 0) ||
                (original.Status == JournalStatus.Reversed &&
                    (linked.Count != 1 || !ReconciliationService.JournalReversesExactly(original, linked[0]))) ||
                original.Status is not (JournalStatus.Posted or JournalStatus.Reversed))
                throw new InvalidOperationException("A prior AR/AP FX settlement adjustment has missing, duplicated or altered reversal evidence; subsequent carrying-value measurement is blocked.");
        }
        var settlementReversalRows = settlementReversals
            .Where(j => j.Status == JournalStatus.Posted && j.EntryDate < asOfExclusive)
            .SelectMany(j => j.Lines.Where(line => accountIds.Contains(line.GlAccountId) &&
                line.Currency.ToUpper() == functionalCurrency)
                .Select(line => (AccountId: line.GlAccountId, Amount: line.BaseDebit - line.BaseCredit)))
            .ToList();
        var priorSettlementAdjustments = settlementAdjustmentRows
            .Select(line => (line.AccountId, line.Amount))
            .Concat(settlementReversalRows)
            .GroupBy(line => line.AccountId)
            .ToDictionary(group => group.Key, group => group.Sum(line => line.Amount));

        var currencies = balances.Select(x => x.Currency.ToUpper()).Distinct().ToList();
        var directRates = await _db.ExchangeRates
            .Where(r => r.CompanyId == companyId && currencies.Contains(r.FromCurrency.ToUpper()) &&
                r.ToCurrency.ToUpper() == functionalCurrency && r.RateDate < asOfExclusive &&
                r.RateDate >= asOfDate.Date.AddDays(-maxRateAgeDays) && r.Rate > 0 &&
                r.ApprovedBy.HasValue && r.ApprovedAt.HasValue &&
                !string.IsNullOrWhiteSpace(r.RateSource) &&
                !string.Equals(r.RateSource.Trim(), "Unspecified", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(r.SourceReference))
            .OrderByDescending(r => r.RateDate)
            .ThenByDescending(r => r.IsManualOverride)
            .ThenBy(r => r.Id)
            .ToListAsync(ct);
        var inverseRates = await _db.ExchangeRates
            .Where(r => r.CompanyId == companyId && currencies.Contains(r.ToCurrency.ToUpper()) &&
                r.FromCurrency.ToUpper() == functionalCurrency && r.RateDate < asOfExclusive &&
                r.RateDate >= asOfDate.Date.AddDays(-maxRateAgeDays) && r.Rate > 0 &&
                r.ApprovedBy.HasValue && r.ApprovedAt.HasValue &&
                !string.IsNullOrWhiteSpace(r.RateSource) &&
                !string.Equals(r.RateSource.Trim(), "Unspecified", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(r.SourceReference))
            .OrderByDescending(r => r.RateDate)
            .ThenByDescending(r => r.IsManualOverride)
            .ThenBy(r => r.Id)
            .ToListAsync(ct);

        var lines = new List<FxRevaluationLine>();
        var missing = new List<string>();
        foreach (var balance in balances)
        {
            if (!accounts.TryGetValue(balance.GlAccountId, out var account))
                continue; // Non-monetary / non-balance-sheet accounts are not revalued here.
            if (!string.Equals(account.Currency, balance.Currency, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Monetary account {account.Code} is configured for {account.Currency}, but its ledger contains {balance.Currency} balances.");

            var directRateCandidates = directRates.Where(r =>
                string.Equals(r.FromCurrency, balance.Currency, StringComparison.OrdinalIgnoreCase));
            var inverseRateCandidates = inverseRates.Where(r =>
                string.Equals(r.ToCurrency, balance.Currency, StringComparison.OrdinalIgnoreCase));
            var selectedRate = ExchangeRateResolver.SelectEffectiveRate(
                directRateCandidates, inverseRateCandidates, asOfDate);
            if (selectedRate == null)
            {
                missing.Add(balance.Currency.ToUpperInvariant());
                continue;
            }

            var rate = selectedRate.Rate;
            var inverse = selectedRate.IsInverse;
            var closingRate = inverse ? 1m / rate.Rate : rate.Rate;
            var existingFunctionalCarryingAmount = balance.FunctionalBalance +
                (priorFxAdjustments.TryGetValue(balance.GlAccountId, out var priorFxAdjustment)
                    ? priorFxAdjustment
                    : 0m) +
                (priorSettlementAdjustments.TryGetValue(balance.GlAccountId, out var priorSettlementAdjustment)
                    ? priorSettlementAdjustment
                    : 0m);
            var revalued = decimal.Round(balance.ForeignBalance * closingRate, 2, MidpointRounding.AwayFromZero);
            var adjustment = decimal.Round(revalued - existingFunctionalCarryingAmount, 2, MidpointRounding.AwayFromZero);
            if (adjustment == 0m) continue;

            lines.Add(new FxRevaluationLine(account.Id, account.Code, account.Name, balance.Currency.ToUpperInvariant(),
                balance.ForeignBalance, existingFunctionalCarryingAmount, closingRate, rate.RateDate.Date,
                rate.IsManualOverride, rate.RateSource, rate.SourceReference, inverse, revalued, adjustment));
        }

        return new FxRevaluationPreview(companyId, functionalCurrency, asOfDate.Date,
            lines.OrderBy(x => x.AccountCode).ThenBy(x => x.Currency).ToList(),
            missing.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList(),
            lines.Sum(x => x.Adjustment));
    }

    public Task<JournalEntry> PostAsync(Guid companyId, DateTime asOfDate, Guid fxGainAccountId,
        Guid fxLossAccountId, Guid postedBy, CancellationToken ct = default)
    {
        asOfDate = DateTime.SpecifyKind(asOfDate.Date, DateTimeKind.Utc);
        return _db.InTransactionAsync(async token =>
        {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
            await _db.AcquireTransactionLockAsync(FxSettlementPosting.LockKey + companyId.ToString("N"), token);
            await _db.AcquireTransactionLockAsync($"fx-revaluation:{companyId:N}:{asOfDate:yyyyMMdd}", token);
            var preview = await PreviewAsync(companyId, asOfDate, token);
            if (preview.MissingRates.Count > 0)
                throw new InvalidOperationException($"Missing closing exchange rates for: {string.Join(", ", preview.MissingRates)}.");
            if (preview.Lines.Count == 0)
                throw new InvalidOperationException("There are no foreign-currency monetary balances requiring revaluation.");

            var gainAccount = await _db.GlAccounts.FirstOrDefaultAsync(a => a.Id == fxGainAccountId &&
                a.CompanyId == companyId && a.IsActive && a.IsPostable, token)
                ?? throw new InvalidOperationException("The foreign-exchange gain account is not an active postable account in this company.");
            var lossAccount = await _db.GlAccounts.FirstOrDefaultAsync(a => a.Id == fxLossAccountId &&
                a.CompanyId == companyId && a.IsActive && a.IsPostable, token)
                ?? throw new InvalidOperationException("The foreign-exchange loss account is not an active postable account in this company.");
            if (gainAccount.Type != GlAccountType.Income || lossAccount.Type != GlAccountType.Expense)
                throw new InvalidOperationException("Configure an Income account for FX gains and an Expense account for FX losses.");
            if (gainAccount.Id == lossAccount.Id)
                throw new InvalidOperationException("FX gain and loss accounts must be different.");

            var reference = $"FX-REVAL-{asOfDate:yyyyMMdd}";
            if (await _db.JournalEntries.AnyAsync(j => j.CompanyId == companyId && j.Reference == reference &&
                (j.Status == JournalStatus.Posted || j.Status == JournalStatus.Reversed), token))
                throw new InvalidOperationException($"An FX revaluation journal already exists for {asOfDate:yyyy-MM-dd}.");

            var journalLines = new List<GlLineRequest>();
            decimal totalGains = 0m, totalLosses = 0m;
            foreach (var line in preview.Lines)
            {
                var allocations = await AllocateInvoiceRevaluationAsync(companyId, line, asOfDate, token);
                foreach (var allocation in allocations)
                {
                    var amount = Math.Abs(allocation.Amount);
                    var narrative = allocation.InvoiceId.HasValue
                        ? $"{BuildRateEvidenceNarrative(line)}; ApexERP-FX-INV:{allocation.InvoiceId.Value:N}; ApexERP-FX-FOREIGN:{allocation.ForeignAmount.ToString(System.Globalization.CultureInfo.InvariantCulture)}"
                        : BuildRateEvidenceNarrative(line);
                    if (allocation.Amount > 0m)
                    {
                        journalLines.Add(new GlLineRequest(line.GlAccountId, amount, 0m,
                            preview.FunctionalCurrency, 1m, Narrative: narrative));
                        totalGains += amount;
                    }
                    else if (allocation.Amount < 0m)
                    {
                        journalLines.Add(new GlLineRequest(line.GlAccountId, 0m, amount,
                            preview.FunctionalCurrency, 1m, Narrative: narrative));
                        totalLosses += amount;
                    }
                }
            }

            if (totalGains > 0)
                journalLines.Add(new GlLineRequest(gainAccount.Id, 0m, totalGains, preview.FunctionalCurrency, 1m,
                    Narrative: "Unrealised foreign-exchange gain"));
            if (totalLosses > 0)
                journalLines.Add(new GlLineRequest(lossAccount.Id, totalLosses, 0m, preview.FunctionalCurrency, 1m,
                    Narrative: "Unrealised foreign-exchange loss"));

            return await _gl.PostAsync(companyId, asOfDate.Date, JournalSource.FxRevaluation,
                "IAS 21 foreign-currency monetary-item revaluation", reference, journalLines, token, postedBy);
        }, ct);
    }

    private sealed record InvoiceRevaluationAllocation(Guid? InvoiceId, decimal Amount, decimal ForeignAmount);

    // Persist the allocation in the posted journal-line narrative itself. This keeps
    // the allocation immutable, auditable and available to settlement without a
    // second mutable allocation ledger that could drift from the GL.
    private async Task<IReadOnlyList<InvoiceRevaluationAllocation>> AllocateInvoiceRevaluationAsync(
        Guid companyId, FxRevaluationLine line, DateTime asOfDate, CancellationToken ct)
    {
        var ar = await (from invoice in _db.ArInvoices
            join sourceLine in _db.JournalLines on invoice.JournalEntryId equals (Guid?)sourceLine.JournalEntryId
            where invoice.CompanyId == companyId && invoice.Outstanding > 0m &&
                (invoice.Status == InvoiceStatus.Posted || invoice.Status == InvoiceStatus.Partial) &&
                invoice.Currency.ToUpper() == line.Currency.ToUpper() &&
                sourceLine.GlAccountId == line.GlAccountId && sourceLine.Debit == invoice.Total &&
                sourceLine.Currency.ToUpper() == line.Currency.ToUpper() &&
                sourceLine.JournalEntry!.CompanyId == companyId &&
                sourceLine.JournalEntry.Source == JournalSource.AR &&
                sourceLine.JournalEntry.Status == JournalStatus.Posted &&
                sourceLine.JournalEntry.Reference == invoice.InvoiceNo
            select new { invoice.Id, invoice.Outstanding }).ToListAsync(ct);
        var ap = await (from invoice in _db.ApInvoices
            join sourceLine in _db.JournalLines on invoice.JournalEntryId equals (Guid?)sourceLine.JournalEntryId
            where invoice.CompanyId == companyId && invoice.Outstanding > 0m &&
                (invoice.Status == InvoiceStatus.Posted || invoice.Status == InvoiceStatus.Partial) &&
                invoice.Currency.ToUpper() == line.Currency.ToUpper() &&
                sourceLine.GlAccountId == line.GlAccountId &&
                sourceLine.Credit == invoice.Total - invoice.WhtAmount &&
                sourceLine.Currency.ToUpper() == line.Currency.ToUpper() &&
                sourceLine.JournalEntry!.CompanyId == companyId &&
                sourceLine.JournalEntry.Source == JournalSource.AP &&
                sourceLine.JournalEntry.Status == JournalStatus.Posted &&
                sourceLine.JournalEntry.Reference == invoice.InvoiceNo
            select new { invoice.Id, invoice.Outstanding }).ToListAsync(ct);

        // A control account may legitimately contain AR or AP invoices, but never
        // allocate the same GL movement to both subledgers.
        if (ar.Count > 0 && ap.Count > 0)
            throw new InvalidOperationException($"FX revaluation account {line.AccountCode} contains both AR and AP invoice sources; subledger allocation is ambiguous.");
        var invoices = ar.Count > 0 ? ar : ap;
        if (invoices.Count == 0)
        {
            var asOfExclusiveForHistory = ReportingDates.EndExclusive(asOfDate.Date);
            var hasHistoricalArInvoice = await (from invoice in _db.ArInvoices
                join sourceLine in _db.JournalLines on invoice.JournalEntryId equals (Guid?)sourceLine.JournalEntryId
                where invoice.CompanyId == companyId && invoice.Currency.ToUpper() == line.Currency.ToUpper() &&
                    sourceLine.GlAccountId == line.GlAccountId && sourceLine.Debit > 0m &&
                    sourceLine.JournalEntry!.CompanyId == companyId &&
                    sourceLine.JournalEntry.Source == JournalSource.AR &&
                    (sourceLine.JournalEntry.Status == JournalStatus.Posted ||
                     sourceLine.JournalEntry.Status == JournalStatus.Reversed) &&
                    sourceLine.JournalEntry.EntryDate < asOfExclusiveForHistory
                select invoice.Id).AnyAsync(ct);
            var hasHistoricalApInvoice = await (from invoice in _db.ApInvoices
                join sourceLine in _db.JournalLines on invoice.JournalEntryId equals (Guid?)sourceLine.JournalEntryId
                where invoice.CompanyId == companyId && invoice.Currency.ToUpper() == line.Currency.ToUpper() &&
                    sourceLine.GlAccountId == line.GlAccountId && sourceLine.Credit > 0m &&
                    sourceLine.JournalEntry!.CompanyId == companyId &&
                    sourceLine.JournalEntry.Source == JournalSource.AP &&
                    (sourceLine.JournalEntry.Status == JournalStatus.Posted ||
                     sourceLine.JournalEntry.Status == JournalStatus.Reversed) &&
                    sourceLine.JournalEntry.EntryDate < asOfExclusiveForHistory
                select invoice.Id).AnyAsync(ct);
            if (hasHistoricalArInvoice || hasHistoricalApInvoice)
                throw new InvalidOperationException($"FX revaluation account {line.AccountCode}/{line.Currency} has historical invoice sources but no current open-invoice allocation; reconstruct the reporting-date subledger or clear subsequent settlement chronology before posting.");
            return new[] { new InvoiceRevaluationAllocation(null, line.Adjustment, line.ForeignCurrencyBalance) };
        }

        var totalOpen = invoices.Sum(x => x.Outstanding);
        if (totalOpen <= 0m)
            throw new InvalidOperationException($"FX revaluation account {line.AccountCode}/{line.Currency} has no positive open invoice balance for its subledger allocation.");
        var asOfExclusive = ReportingDates.EndExclusive(asOfDate.Date);
        var ledgerForeignBalance = await _db.JournalLines
            .Where(x => x.GlAccountId == line.GlAccountId &&
                x.JournalEntry!.CompanyId == companyId &&
                (x.JournalEntry.Status == JournalStatus.Posted || x.JournalEntry.Status == JournalStatus.Reversed) &&
                x.JournalEntry.EntryDate < asOfExclusive &&
                x.Currency.ToUpper() == line.Currency.ToUpper())
            .SumAsync(x => x.Debit - x.Credit, ct);
        var expectedLedgerBalance = ar.Count > 0 ? totalOpen : -totalOpen;
        if (ledgerForeignBalance != expectedLedgerBalance ||
            line.ForeignCurrencyBalance != expectedLedgerBalance)
            throw new InvalidOperationException($"FX revaluation account {line.AccountCode}/{line.Currency} contains non-invoice or unreconciled control movements; invoice allocations cannot be certified.");
        var result = new List<InvoiceRevaluationAllocation>(invoices.Count);
        decimal allocated = 0m;
        for (var index = 0; index < invoices.Count; index++)
        {
            var invoice = invoices[index];
            var amount = index == invoices.Count - 1
                ? line.Adjustment - allocated
                : decimal.Round(line.Adjustment * invoice.Outstanding / totalOpen, 2, MidpointRounding.AwayFromZero);
            allocated += amount;
            if (amount != 0m)
                result.Add(new InvoiceRevaluationAllocation(invoice.Id, amount, invoice.Outstanding));
        }
        if (result.Sum(x => x.Amount) != line.Adjustment)
            throw new InvalidOperationException("Invoice-level FX revaluation allocations do not reconcile to the control-account adjustment.");
        return result;
    }

    private static string BuildRateEvidenceNarrative(FxRevaluationLine line)
    {
        var overrideLabel = line.IsManualOverride ? "manual override" : "recorded rate";
        var direction = line.IsInverseRate ? "inverse" : "direct";
        var reference = string.IsNullOrWhiteSpace(line.SourceReference) ? "no source reference supplied" : $"reference {line.SourceReference}";
        return $"IAS 21 {line.Currency} closing-rate revaluation; rate {line.ClosingRate}; " +
            $"{direction} {line.RateSource} ({overrideLabel}), {reference}, dated {line.RateDate:yyyy-MM-dd}";
    }

    public static decimal CalculateAdjustment(decimal foreignCurrencyBalance, decimal currentFunctionalBalance, decimal closingRate)
    {
        if (closingRate <= 0m) throw new ArgumentOutOfRangeException(nameof(closingRate), "Closing exchange rate must be positive.");
        var revalued = decimal.Round(foreignCurrencyBalance * closingRate, 2, MidpointRounding.AwayFromZero);
        return decimal.Round(revalued - currentFunctionalBalance, 2, MidpointRounding.AwayFromZero);
    }
}
