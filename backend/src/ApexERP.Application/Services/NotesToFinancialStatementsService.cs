using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services
{
    public record PpeMovementLine(string CategoryName, decimal OpeningCost, decimal Additions, decimal DisposalsAtCost,
        decimal Revaluations, decimal ClosingCost, decimal OpeningAccDep, decimal DepreciationCharge,
        decimal AccDepOnDisposals, decimal ClosingAccDep, decimal ClosingNbv);
    public record InventoryNoteLine(Guid ItemId, string ItemName, string ValuationMethod, decimal QuantityOnHand,
        decimal AverageCost, decimal TotalValue, bool MovementHistoryComplete);
    public record ShareCapitalNoteLine(DateTime Date, string Description, decimal Amount);
    public record RelatedPartyNoteLine(string CounterpartyCompanyName, decimal Amount, string Direction, IntercompanyStatus Status);
    public record SegmentNoteLine(string SegmentName, decimal Revenue, decimal Expense, decimal Result);

    public record NotesToFinancialStatementsResult(
        string AccountingPoliciesNote,
        List<PpeMovementLine> PropertyPlantEquipment,
        List<InventoryNoteLine> Inventory,
        object TradeReceivablesAgeing,
        object TradePayablesAgeing,
        List<ShareCapitalNoteLine> ShareCapital,
        List<RelatedPartyNoteLine> RelatedPartyTransactions,
        List<SegmentNoteLine> SegmentReporting,
        List<FinancialStatementNote> OtherDisclosures)
    {
        public EclScheduleResult? ExpectedCreditLossSchedule { get; init; }
        public string ExpectedCreditLossScheduleStatus { get; init; } =
            "No approved, effective IFRS 9 ECL schedule has been executed from posted AR source records.";
    }

    /// <summary>
    /// Necessary Financial Report #5: Notes to the Financial Statements. Every section here is
    /// derived from real posted data (not lorem-ipsum placeholders) except free-text disclosures
    /// (contingent liabilities, subsequent events) which are inherently qualitative and captured via
    /// FinancialStatementNote for the preparer to complete.
    /// </summary>
    public class NotesToFinancialStatementsService
    {
        private readonly ApexErpDbContext _db;
        private readonly ArService _ar;
        private readonly ApService _ap;

        public NotesToFinancialStatementsService(ApexErpDbContext db, ArService ar, ApService ap)
        {
            _db = db;
            _ar = ar;
            _ap = ap;
        }

        public async Task<NotesToFinancialStatementsResult> GetNotesAsync(Guid companyId, DateTime periodStart, DateTime periodEnd, CancellationToken ct = default)
        {
            // Group reporting calls this service for each controlled legal entity while the request
            // remains authenticated as the parent company. Scope the subsidiary read explicitly and
            // retain company predicates on every query; PostgreSQL RLS is bypassed only for this
            // deliberate group-note operation, never by IgnoreQueryFilters alone.
            using var crossTenant = _db.CrossTenantScope();
            var company = await _db.Companies.FirstOrDefaultAsync(c => c.Id == companyId, ct)
                ?? throw new InvalidOperationException("Company not found.");

            var policies = BuildAccountingPoliciesNote(company);
            var ppe = await BuildPpeMovementAsync(companyId, periodStart, periodEnd, ct);
            var inventoryItems = await _db.InventoryItems.IgnoreQueryFilters()
                .Where(i => i.CompanyId == companyId)
                .ToListAsync(ct);
            var inventoryEndExclusive = ReportingDates.EndExclusive(periodEnd);
            var inventoryMovements = await _db.InventoryMovements.IgnoreQueryFilters()
                .Where(m => m.CompanyId == companyId && m.MovementDate < inventoryEndExclusive)
                .OrderBy(m => m.MovementDate).ThenBy(m => m.Id)
                .ToListAsync(ct);
            var inventory = new List<InventoryNoteLine>();
            foreach (var item in inventoryItems)
            {
                var movements = inventoryMovements.Where(m => m.InventoryItemId == item.Id).ToList();
                decimal quantity = 0m, value = 0m;
                var historyComplete = movements.Count > 0 || item.QuantityOnHand == 0m;
                if (item.ValuationMethod == ValuationMethod.FIFO)
                {
                    var layers = new List<(DateTime Date, decimal Quantity, decimal UnitCost)>();
                    foreach (var movement in movements)
                    {
                        if (movement.Quantity > 0m)
                            layers.Add((movement.MovementDate, movement.Quantity, movement.UnitCost));
                        else if (movement.Quantity < 0m)
                        {
                            var toIssue = Math.Abs(movement.Quantity);
                            for (var index = 0; index < layers.Count && toIssue > 0m;)
                            {
                                var layer = layers[index];
                                var consumed = Math.Min(layer.Quantity, toIssue);
                                layers[index] = (layer.Date, layer.Quantity - consumed, layer.UnitCost);
                                toIssue -= consumed;
                                if (layers[index].Quantity <= 0.000001m) layers.RemoveAt(index);
                                else index++;
                            }
                            if (toIssue > 0.000001m) { historyComplete = false; break; }
                        }
                    }
                    quantity = layers.Sum(x => x.Quantity);
                    value = layers.Sum(x => x.Quantity * x.UnitCost);
                }
                else
                {
                    foreach (var movement in movements)
                    {
                        if (movement.Quantity > 0m)
                        {
                            quantity += movement.Quantity;
                            value += movement.Quantity * movement.UnitCost;
                        }
                        else if (movement.Quantity < 0m)
                        {
                            var issue = Math.Abs(movement.Quantity);
                            if (quantity <= 0m || issue > quantity + 0.000001m)
                            { historyComplete = false; break; }
                            var average = value / quantity;
                            quantity -= issue;
                            value -= issue * average;
                        }
                    }
                }

                if (quantity <= 0.000001m) { quantity = 0m; value = 0m; }
                var averageCost = quantity == 0m ? 0m : value / quantity;
                if (quantity != 0m || !historyComplete)
                    inventory.Add(new InventoryNoteLine(item.Id, item.Name, item.ValuationMethod.ToString(),
                        quantity, averageCost, value, historyComplete));
            }

            var arAgeing = await _ar.GetAgeingAsync(companyId, periodEnd, ct);
            var apAgeing = await _ap.GetAgeingAsync(companyId, periodEnd, ct);

            var shareCapital = await BuildShareCapitalNoteAsync(companyId, periodStart, periodEnd, ct);
            var relatedParty = await BuildRelatedPartyNoteAsync(companyId, periodStart, periodEnd, ct);
            var segments = await BuildSegmentNoteAsync(companyId, periodStart, periodEnd, ct);

            var otherDisclosures = await _db.FinancialStatementNotes
                .Where(n => n.CompanyId == companyId && n.FinancialYear == periodEnd.Year)
                .OrderBy(n => n.DisplayOrder)
                .ToListAsync(ct);

            return new NotesToFinancialStatementsResult(policies, ppe, inventory, arAgeing, apAgeing, shareCapital, relatedParty, segments, otherDisclosures);
        }

        public async Task<EclScheduleResult> CalculateReceivableExpectedCreditLossAsync(
            Guid companyId, Guid approvedPolicyRuleId, DateTime asOfDate,
            IReadOnlyList<EclScenario> scenarios, CancellationToken ct = default)
        {
            var population = await GetReceivableCreditLossPopulationAsync(companyId, approvedPolicyRuleId, asOfDate, ct);
            return FrameworkSourceScheduleEngine.CalculateExpectedCreditLoss(population.Basis, population.Exposures, scenarios);
        }

        public async Task<(SourceScheduleBasis Basis, IReadOnlyList<EclReceivable> Exposures)> GetReceivableCreditLossPopulationAsync(
            Guid companyId, Guid approvedPolicyRuleId, DateTime asOfDate, CancellationToken ct = default)
        {
            if (companyId == Guid.Empty || approvedPolicyRuleId == Guid.Empty || asOfDate == default)
                throw new InvalidOperationException("A company, approved policy rule and reporting date are required.");
            using var crossTenant = _db.CrossTenantScope();
            var company = await _db.Companies.AsNoTracking().SingleOrDefaultAsync(x => x.Id == companyId, ct)
                ?? throw new InvalidOperationException("Company not found in the authorised tenant scope.");
            var endExclusive = ReportingDates.EndExclusive(asOfDate);
            var postedInvoicesWithoutJournal = await _db.ArInvoices.IgnoreQueryFilters()
                .AnyAsync(x => x.CompanyId == companyId && x.InvoiceDate < endExclusive &&
                    x.Status == InvoiceStatus.Posted && !x.JournalEntryId.HasValue, ct);
            if (postedInvoicesWithoutJournal)
                throw new InvalidOperationException("Posted AR invoices without source journals prevent a complete ECL exposure population.");
            var invoices = await _db.ArInvoices.IgnoreQueryFilters()
                .Where(x => x.CompanyId == companyId && x.InvoiceDate < endExclusive &&
                    x.Status == InvoiceStatus.Posted && x.JournalEntryId.HasValue)
                .ToListAsync(ct);
            var invoiceIds = invoices.Select(x => x.Id).ToArray();
            var invoiceJournalIds = invoices.Select(x => x.JournalEntryId!.Value).Distinct().ToArray();
            var postedInvoiceJournalIds = await _db.JournalEntries.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.CompanyId == companyId && invoiceJournalIds.Contains(x.Id) &&
                    x.Status == JournalStatus.Posted && x.EntryDate < endExclusive)
                .Select(x => x.Id).ToListAsync(ct);
            if (invoices.Any(x => !postedInvoiceJournalIds.Contains(x.JournalEntryId!.Value)))
                throw new InvalidOperationException("Every AR exposure must reconcile to a same-company posted source journal at the reporting date.");
            var allocationRows = await (
                from allocation in _db.ArReceiptAllocations.IgnoreQueryFilters()
                join receipt in _db.ArReceipts.IgnoreQueryFilters() on allocation.ArReceiptId equals receipt.Id
                join journal in _db.JournalEntries.IgnoreQueryFilters() on receipt.JournalEntryId equals (Guid?)journal.Id
                where receipt.CompanyId == companyId && receipt.JournalEntryId.HasValue &&
                    journal.CompanyId == companyId && journal.Status == JournalStatus.Posted &&
                    invoiceIds.Contains(allocation.ArInvoiceId)
                select new { AllocationId = allocation.Id, allocation.ArInvoiceId,
                    ReceiptId = receipt.Id, ReceiptJournalId = journal.Id,
                    receipt.ReceiptDate, journal.EntryDate, allocation.AmountApplied }
            ).ToListAsync(ct);
            var allocationCounts = await _db.ArReceiptAllocations.IgnoreQueryFilters()
                .Where(x => invoiceIds.Contains(x.ArInvoiceId))
                .GroupBy(x => x.ArInvoiceId)
                .Select(group => new { InvoiceId = group.Key, Count = group.Count() })
                .ToListAsync(ct);
            if (allocationCounts.Any(x => allocationRows.Count(row => row.ArInvoiceId == x.InvoiceId) != x.Count))
                throw new InvalidOperationException("AR receipt allocations without valid same-company posted receipt journals prevent ECL source reconciliation.");
            var creditNoteRows = await (
                from creditNote in _db.ArCreditNotes.IgnoreQueryFilters()
                join journal in _db.JournalEntries.IgnoreQueryFilters() on creditNote.JournalEntryId equals (Guid?)journal.Id
                where creditNote.CompanyId == companyId && invoiceIds.Contains(creditNote.ArInvoiceId) &&
                    creditNote.Status == "Posted" && creditNote.JournalEntryId.HasValue &&
                    journal.CompanyId == companyId && journal.Status == JournalStatus.Posted
                select new { CreditNoteId = creditNote.Id, creditNote.ArInvoiceId,
                    creditNote.Amount, journal.EntryDate, JournalId = journal.Id }
            ).ToListAsync(ct);
            var creditNoteCounts = await _db.ArCreditNotes.IgnoreQueryFilters()
                .Where(x => x.CompanyId == companyId && invoiceIds.Contains(x.ArInvoiceId) && x.Status == "Posted")
                .GroupBy(x => x.ArInvoiceId)
                .Select(group => new { InvoiceId = group.Key, Count = group.Count() })
                .ToListAsync(ct);
            if (creditNoteCounts.Any(x => creditNoteRows.Count(row => row.ArInvoiceId == x.InvoiceId) != x.Count))
                throw new InvalidOperationException("Posted AR credit notes without valid same-company posted journals prevent ECL source reconciliation.");
            var fxRates = await _db.ExchangeRates.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.CompanyId == companyId && x.RateDate < endExclusive && x.Rate > 0m)
                .ToListAsync(ct);
            var exposures = new List<EclReceivable>();
            foreach (var invoice in invoices)
            {
                var allocations = allocationRows.Where(x => x.ArInvoiceId == invoice.Id).ToArray();
                var credits = creditNoteRows.Where(x => x.ArInvoiceId == invoice.Id).ToArray();
                var allocationTotal = allocations.Sum(x => x.AmountApplied);
                var creditTotal = credits.Sum(x => x.Amount);
                if (allocations.Any(x => x.AmountApplied < 0m) || credits.Any(x => x.Amount < 0m) ||
                    invoice.Total < 0m || allocationTotal + creditTotal > invoice.Total ||
                    Math.Abs(invoice.Outstanding - Math.Max(0m, invoice.Total - allocationTotal - creditTotal)) > 0.01m)
                    throw new InvalidOperationException($"AR invoice {invoice.InvoiceNo} does not reconcile to its posted receipt-allocation and credit-note history; ECL is blocked until the source movement is classified.");
                var appliedAtDate = allocations.Where(x => x.ReceiptDate < endExclusive && x.EntryDate < endExclusive)
                    .Sum(x => x.AmountApplied);
                var creditedAtDate = credits.Where(x => x.EntryDate < endExclusive).Sum(x => x.Amount);
                var outstandingAtDate = Math.Max(0m, invoice.Total - appliedAtDate - creditedAtDate);
                if (outstandingAtDate <= 0m) continue;
                var from = invoice.Currency.Trim().ToUpperInvariant();
                var to = company.FunctionalCurrency.Trim().ToUpperInvariant();
                decimal closingRate;
                if (from == to) closingRate = 1m;
                else
                {
                    var direct = fxRates.Where(x => x.FromCurrency.Equals(from, StringComparison.OrdinalIgnoreCase) &&
                        x.ToCurrency.Equals(to, StringComparison.OrdinalIgnoreCase));
                    var inverse = fxRates.Where(x => x.FromCurrency.Equals(to, StringComparison.OrdinalIgnoreCase) &&
                        x.ToCurrency.Equals(from, StringComparison.OrdinalIgnoreCase));
                    var selected = ExchangeRateResolver.SelectEffectiveRate(direct, inverse, asOfDate.Date);
                    if (selected == null)
                        throw new InvalidOperationException($"AR invoice {invoice.InvoiceNo} has no effective {from}/{to} closing rate at the ECL reporting date.");
                    closingRate = selected.IsInverse ? 1m / selected.Rate.Rate : selected.Rate.Rate;
                }
                var daysPastDue = Math.Max(0, (asOfDate.Date - invoice.DueDate.Date).Days);
                exposures.Add(new EclReceivable(invoice.Id.ToString("N"),
                    invoice.CustomerId.ToString("N"), daysPastDue,
                    Math.Round(outstandingAtDate * closingRate, 2, MidpointRounding.ToEven)));
            }
            var basis = new SourceScheduleBasis(approvedPolicyRuleId, company.FunctionalCurrency,
                new[]
                {
                    $"AR-POSTED-INVOICE-IDS:{string.Join(",", invoiceIds.Select(x => x.ToString("N")))}",
                    $"AR-POSTED-INVOICE-JOURNAL-IDS:{string.Join(",", invoiceJournalIds.Select(x => x.ToString("N")))}",
                    $"AR-RECEIPT-ALLOCATION-IDS:{string.Join(",", allocationRows.Select(x => x.AllocationId.ToString("N")))}",
                    $"AR-RECEIPT-IDS:{string.Join(",", allocationRows.Select(x => x.ReceiptId.ToString("N")).Distinct())}",
                    $"AR-RECEIPT-JOURNAL-IDS:{string.Join(",", allocationRows.Select(x => x.ReceiptJournalId.ToString("N")).Distinct())}",
                    $"AR-CREDIT-NOTE-IDS:{string.Join(",", creditNoteRows.Select(x => x.CreditNoteId.ToString("N")))}",
                    $"AR-CREDIT-NOTE-JOURNAL-IDS:{string.Join(",", creditNoteRows.Select(x => x.JournalId.ToString("N")).Distinct())}",
                    $"AR-CLOSING-FX-RATE-IDS:{string.Join(",", fxRates.Select(x => x.Id.ToString("N")))}"
                },
                "IFRS 9 simplified-approach lifetime ECL provision matrix; dated posted invoice and receipt-allocation history, reconciled to current outstanding balances, translated at reporting-date closing rates.");
            return (basis, exposures);
        }

        private static string BuildAccountingPoliciesNote(Company company)
        {
            var basis = company.AccountingBasis == AccountingBasis.Accrual ? "accrual" : "cash";
            var preparation = company.AccountingBasis == AccountingBasis.Accrual
                ? "The entity is configured for accrual-basis reporting. Recognition, measurement, presentation and disclosure policies must be selected and approved under the entity's effective reporting framework. This generated summary does not prescribe IFRS, IFRS for SMEs, US GAAP or IPSAS treatments and does not certify framework compliance."
                : "The entity is configured for cash-basis reporting. The applicable cash-basis recognition and disclosure requirements must be confirmed under the entity's authorised framework and jurisdiction. This generated summary does not assert IPSAS Cash Basis compliance and does not convert accrual schedules into cash-basis statements.";
            return $"Basis of preparation: {basis}. {preparation} Functional currency: {company.FunctionalCurrency}. " +
                "The schedules presented in these notes are derived from records available in ApexERP at the reporting date. Management remains responsible for documenting material accounting policy choices, judgements, estimation uncertainty, restrictions on cash, commitments, contingencies and subsequent events where applicable. Missing policy or disclosure evidence must be completed and independently reviewed before financial statements are approved or issued.";
        }

        private async Task<List<PpeMovementLine>> BuildPpeMovementAsync(Guid companyId, DateTime periodStart,
            DateTime periodEnd, CancellationToken ct)
        {
            var categories = await _db.AssetCategories.IgnoreQueryFilters()
                .Where(c => c.CompanyId == companyId).ToListAsync(ct);
            var assets = await _db.FixedAssets.IgnoreQueryFilters()
                .Where(a => a.CompanyId == companyId &&
                    a.AcquisitionDate < ReportingDates.EndExclusive(periodEnd)).ToListAsync(ct);
            var assetIds = assets.Select(x => x.Id).ToList();
            var revaluations = assetIds.Count == 0 ? new List<AssetRevaluation>() :
                await _db.AssetRevaluations.IgnoreQueryFilters().Where(x => x.CompanyId == companyId &&
                    assetIds.Contains(x.FixedAssetId) && x.RevaluationDate < ReportingDates.EndExclusive(periodEnd))
                    .OrderBy(x => x.RevaluationDate).ToListAsync(ct);
            var depreciation = assetIds.Count == 0 ? new List<DepreciationEntry>() :
                await _db.DepreciationEntries.IgnoreQueryFilters().Where(x => x.CompanyId == companyId &&
                    assetIds.Contains(x.FixedAssetId) && x.PeriodDate < ReportingDates.EndExclusive(periodEnd))
                    .ToListAsync(ct);
            var result = new List<PpeMovementLine>();

            foreach (var category in categories)
            {
                var inCategory = assets.Where(a => a.CategoryId == category.Id).ToList();
                if (inCategory.Count == 0) continue;
                var categoryIds = inCategory.Select(x => x.Id).ToHashSet();
                var openingAssets = inCategory.Where(a => a.AcquisitionDate.Date < periodStart.Date &&
                    (a.DisposalDate == null || a.DisposalDate.Value.Date >= periodStart.Date)).ToList();
                var closingAssets = inCategory.Where(a => a.DisposalDate == null ||
                    a.DisposalDate.Value.Date > periodEnd.Date).ToList();
                var disposedInPeriod = inCategory.Where(a => a.DisposalDate.HasValue &&
                    a.DisposalDate.Value.Date >= periodStart.Date && a.DisposalDate.Value.Date <= periodEnd.Date).ToList();
                var openingIds = openingAssets.Select(x => x.Id).ToHashSet();
                var closingIds = closingAssets.Select(x => x.Id).ToHashSet();
                var disposedIds = disposedInPeriod.Select(x => x.Id).ToHashSet();

                var periodRevaluations = revaluations.Where(x => categoryIds.Contains(x.FixedAssetId) &&
                    x.RevaluationDate.Date >= periodStart.Date && x.RevaluationDate.Date <= periodEnd.Date).ToList();
                var openingDepreciation = depreciation.Where(x => openingIds.Contains(x.FixedAssetId) &&
                    x.PeriodDate.Date < periodStart.Date).Sum(x => x.Amount);
                var periodDepreciation = depreciation.Where(x => categoryIds.Contains(x.FixedAssetId) &&
                    x.PeriodDate.Date >= periodStart.Date && x.PeriodDate.Date <= periodEnd.Date &&
                    (!disposedInPeriod.Any(a => a.Id == x.FixedAssetId) ||
                     x.PeriodDate.Date <= disposedInPeriod.First(a => a.Id == x.FixedAssetId).DisposalDate!.Value.Date))
                    .Sum(x => x.Amount);
                var depreciationOnDisposals = depreciation.Where(x => disposedIds.Contains(x.FixedAssetId) &&
                    x.PeriodDate.Date <= disposedInPeriod.First(a => a.Id == x.FixedAssetId).DisposalDate!.Value.Date)
                    .GroupBy(x => x.FixedAssetId).Sum(g => g.Sum(x => x.Amount));

                var openingCost = openingAssets.Sum(x => x.AcquisitionCost);
                var additions = inCategory.Where(x => x.AcquisitionDate.Date >= periodStart.Date &&
                    x.AcquisitionDate.Date <= periodEnd.Date).Sum(x => x.AcquisitionCost);
                var disposalsAtCost = disposedInPeriod.Sum(x => x.AcquisitionCost);
                var revaluationMovement = periodRevaluations.Sum(x => x.SurplusAmount);
                var closingCost = closingAssets.Sum(x => x.AcquisitionCost);
                var closingAccDep = depreciation.Where(x => closingIds.Contains(x.FixedAssetId)).Sum(x => x.Amount);
                decimal closingNbv = 0m;
                foreach (var asset in closingAssets)
                {
                    var latestRevaluation = revaluations.LastOrDefault(x =>
                        x.FixedAssetId == asset.Id && x.RevaluationDate.Date <= periodEnd.Date);
                    var basis = latestRevaluation?.FairValue ?? asset.AcquisitionCost;
                    var depreciationAfterBasis = depreciation.Where(x => x.FixedAssetId == asset.Id &&
                        x.PeriodDate.Date <= periodEnd.Date &&
                        (latestRevaluation == null || x.PeriodDate.Date > latestRevaluation.RevaluationDate.Date))
                        .Sum(x => x.Amount);
                    closingNbv += Math.Max(asset.ResidualValue, basis - depreciationAfterBasis);
                }

                result.Add(new PpeMovementLine(category.Name, openingCost, additions, disposalsAtCost,
                    revaluationMovement, closingCost, Math.Max(openingDepreciation, 0m),
                    periodDepreciation, depreciationOnDisposals, closingAccDep, closingNbv));
            }
            return result;
        }

        private async Task<List<ShareCapitalNoteLine>> BuildShareCapitalNoteAsync(Guid companyId, DateTime periodStart, DateTime periodEnd, CancellationToken ct)
        {
            var periodEndExclusive = ReportingDates.EndExclusive(periodEnd);
            // Group-note generation deliberately traverses each member entity while a
            // controlled cross-tenant scope is active. Keep the legal-entity predicate explicit
            // while bypassing the ambient tenant query filter, otherwise subsidiary share-capital
            // movements disappear from the IAS 21 historical-rate disclosure schedule.
            var shareCapitalAccountIds = await _db.GlAccounts.IgnoreQueryFilters()
                .Where(a => a.CompanyId == companyId && a.Type == GlAccountType.Equity && a.Name.Contains("Share Capital"))
                .Select(a => a.Id).ToListAsync(ct);

            var lines = await _db.JournalLines.IgnoreQueryFilters()
                .Where(l => shareCapitalAccountIds.Contains(l.GlAccountId) && l.JournalEntry!.CompanyId == companyId
                            && (l.JournalEntry.Status == JournalStatus.Posted || l.JournalEntry.Status == JournalStatus.Reversed)
                            && l.JournalEntry.EntryDate >= periodStart && l.JournalEntry.EntryDate < periodEndExclusive)
                .Select(l => new ShareCapitalNoteLine(l.JournalEntry!.EntryDate, l.Narrative ?? l.JournalEntry.Description ?? "Share capital movement", l.BaseCredit - l.BaseDebit))
                .ToListAsync(ct);
            return lines;
        }

        private async Task<List<RelatedPartyNoteLine>> BuildRelatedPartyNoteAsync(Guid companyId, DateTime periodStart, DateTime periodEnd, CancellationToken ct)
        {
            // Cross-company access is needed only for the explicitly linked related-party disclosure.
            // Keep the RLS bypass out of the other notes queries (PPE, inventory, AR/AP, segments and disclosures).
            using var crossTenant = _db.CrossTenantScope();
            var transactions = await _db.IntercompanyTransactions.IgnoreQueryFilters()
                .Where(t => (t.FromCompanyId == companyId || t.ToCompanyId == companyId)
                            && t.TransactionDate >= periodStart && t.TransactionDate <= periodEnd)
                .ToListAsync(ct);

            var companyIds = transactions.Select(t => t.FromCompanyId).Concat(transactions.Select(t => t.ToCompanyId)).Distinct().ToList();
            var companies = await _db.Companies.Where(c => companyIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, ct);

            return transactions.Select(t =>
            {
                var isSender = t.FromCompanyId == companyId;
                var counterpartyId = isSender ? t.ToCompanyId : t.FromCompanyId;
                var counterpartyName = companies.TryGetValue(counterpartyId, out var c) ? c.Name : "Unknown group entity";
                return new RelatedPartyNoteLine(counterpartyName, t.Amount, isSender ? "Owed by" : "Owed to", t.Status);
            }).ToList();
        }

        private async Task<List<SegmentNoteLine>> BuildSegmentNoteAsync(Guid companyId, DateTime periodStart, DateTime periodEnd, CancellationToken ct)
        {
            var periodEndExclusive = ReportingDates.EndExclusive(periodEnd);
            var segments = await _db.Segments.Where(s => s.CompanyId == companyId && s.IsActive).ToListAsync(ct);
            if (!segments.Any()) return new List<SegmentNoteLine>();

            var costCentresBySegment = await _db.CostCentres.Where(c => c.CompanyId == companyId && c.SegmentId != null).ToListAsync(ct);

            var movements = await _db.JournalLines
                .Where(l => l.JournalEntry!.CompanyId == companyId && (l.JournalEntry.Status == JournalStatus.Posted || l.JournalEntry.Status == JournalStatus.Reversed)
                            && l.JournalEntry.Source != JournalSource.YearEnd
                            && l.JournalEntry.EntryDate >= periodStart && l.JournalEntry.EntryDate < periodEndExclusive
                            && l.CostCentreId != null)
                .Select(l => new { l.CostCentreId, l.BaseDebit, l.BaseCredit, l.GlAccountId })
                .ToListAsync(ct);

            var accountTypes = await _db.GlAccounts.Where(a => a.CompanyId == companyId).ToDictionaryAsync(a => a.Id, a => a.Type, ct);

            var result = new List<SegmentNoteLine>();
            foreach (var seg in segments)
            {
                var ccIds = costCentresBySegment.Where(c => c.SegmentId == seg.Id).Select(c => c.Id).ToList();
                var segMovements = movements.Where(m => ccIds.Contains(m.CostCentreId!.Value)).ToList();
                var revenue = segMovements.Where(m => accountTypes.GetValueOrDefault(m.GlAccountId) == GlAccountType.Income).Sum(m => m.BaseCredit - m.BaseDebit);
                var expense = segMovements.Where(m => accountTypes.GetValueOrDefault(m.GlAccountId) == GlAccountType.Expense).Sum(m => m.BaseDebit - m.BaseCredit);
                result.Add(new SegmentNoteLine(seg.Name, revenue, expense, revenue - expense));
            }
            return result;
        }
    }
}
