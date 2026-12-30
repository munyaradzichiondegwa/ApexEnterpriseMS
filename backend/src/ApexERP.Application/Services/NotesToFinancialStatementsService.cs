using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services
{
    public record PpeMovementLine(string CategoryName, decimal OpeningCost, decimal Additions, decimal DisposalsAtCost,
        decimal Revaluations, decimal ClosingCost, decimal OpeningAccDep, decimal DepreciationCharge,
        decimal AccDepOnDisposals, decimal ClosingAccDep, decimal ClosingNbv)
    {
        public decimal ComponentCostTransfersIn { get; init; }
        public decimal ComponentCostTransfersOut { get; init; }
        public decimal ComponentAccumulatedDepreciationTransfersIn { get; init; }
        public decimal ComponentAccumulatedDepreciationTransfersOut { get; init; }
        public decimal ComponentRevaluationSurplusTransfersIn { get; init; }
        public decimal ComponentRevaluationSurplusTransfersOut { get; init; }
        public decimal CostMovementReconciliationDifference { get; init; }
        public decimal AccumulatedDepreciationMovementReconciliationDifference { get; init; }
        public IReadOnlyList<string> ComponentTransferSourceReferences { get; init; } = Array.Empty<string>();
        public IReadOnlyList<string> ComponentTransferEvidenceExceptions { get; init; } = Array.Empty<string>();
        public bool IsReconciled => Math.Abs(CostMovementReconciliationDifference) < 0.01m &&
            Math.Abs(AccumulatedDepreciationMovementReconciliationDifference) < 0.01m &&
            ComponentTransferEvidenceExceptions.Count == 0;
    }
    public record InventoryNoteLine(Guid ItemId, string ItemName, string ValuationMethod, decimal QuantityOnHand,
        decimal AverageCost, decimal TotalValue, bool MovementHistoryComplete);
    public record ShareCapitalNoteLine(DateTime Date, string Description, decimal Amount);
    public record RelatedPartyNoteLine(string CounterpartyCompanyName, decimal Amount, string Direction, IntercompanyStatus Status);
    public record SegmentNoteLine(string SegmentName, decimal Revenue, decimal Expense, decimal Result);
    public record FinancingLiabilityMovementLine(
        string AccountCode, string AccountName, decimal OpeningBalance, decimal FinancingCashFlows,
        decimal ForeignExchangeChanges, decimal OtherChanges, decimal ClosingBalance,
        decimal ReconciliationDifference, IReadOnlyList<string> OtherChangeSourceReferences)
    {
        public bool RequiresOtherChangeExplanation => Math.Abs(OtherChanges) >= 0.01m;
        public bool IsReconciled => Math.Abs(ReconciliationDifference) < 0.01m;
    }

    /// <summary>IAS 7.44F–44H supplier-finance disclosure, with AP balances kept distinct from provider financing balances.</summary>
    public record SupplierFinanceArrangementDisclosureLine(
        string ArrangementReference, string FinanceProviderName, string TermsAndConditions,
        string? SecurityAndGuarantees, string StatementOfFinancialPositionLineItem,
        int LinkedLiabilityCount, decimal OpeningSupplierPayableBalance, decimal ClosingSupplierPayableBalance,
        decimal OpeningAmountPaidByFinanceProviders, decimal ClosingAmountPaidByFinanceProviders,
        DateTime? ArrangementOpeningDueDateFrom, DateTime? ArrangementOpeningDueDateTo,
        DateTime? ArrangementClosingDueDateFrom, DateTime? ArrangementClosingDueDateTo,
        DateTime? ComparableOpeningDueDateFrom, DateTime? ComparableOpeningDueDateTo,
        DateTime? ComparableClosingDueDateFrom, DateTime? ComparableClosingDueDateTo,
        int ProviderPaymentCount, IReadOnlyList<string> EvidenceExceptions)
    {
        public bool IsComplete => EvidenceExceptions.Count == 0;
        public bool RequiresLedgerReconciliation =>
            ClosingAmountPaidByFinanceProviders > 0m || OpeningAmountPaidByFinanceProviders > 0m;
    }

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
        /// <summary>IAS 7.44A–44E roll-forward for liabilities whose cash flows are classified as financing.</summary>
        public List<FinancingLiabilityMovementLine> FinancingLiabilityMovements { get; init; } = new();
        public string FinancingLiabilityMovementStatus { get; init; } =
            "No financing-liability movement schedule has been generated.";
        public string PpeMovementStatus { get; init; } =
            "No PPE movement reconciliation has been generated.";
        /// <summary>IAS 7.44F–44H supplier-finance arrangements, provider settlements and payment-date ranges.</summary>
        public List<SupplierFinanceArrangementDisclosureLine> SupplierFinanceArrangements { get; init; } = new();
        public string SupplierFinanceDisclosureStatus { get; init; } =
            "No supplier-finance disclosure assessment has been generated.";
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
            if (companyId == Guid.Empty || periodStart == default || periodEnd == default || periodStart.Date > periodEnd.Date)
                throw new ArgumentException("A valid company and financial-statement note period are required.");
            var periodStartInclusive = ReportingDates.StartInclusive(periodStart);
            var periodEndExclusive = ReportingDates.EndExclusive(periodEnd);

            // Group reporting calls this service for each controlled legal entity while the request
            // remains authenticated as the parent company. Scope the subsidiary read explicitly and
            // retain company predicates on every query; PostgreSQL RLS is bypassed only for this
            // deliberate group-note operation, never by IgnoreQueryFilters alone.
            using var crossTenant = _db.CrossTenantScope();
            var company = await _db.Companies.FirstOrDefaultAsync(c => c.Id == companyId, ct)
                ?? throw new InvalidOperationException("Company not found.");

            var policies = BuildAccountingPoliciesNote(company);
            var ppe = await BuildPpeMovementAsync(companyId, periodStartInclusive, periodEnd.Date, ct);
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

            var shareCapital = await BuildShareCapitalNoteAsync(companyId, periodStartInclusive, periodEnd.Date, ct);
            var relatedParty = await BuildRelatedPartyNoteAsync(companyId, periodStartInclusive, periodEnd.Date, ct);
            var segments = await BuildSegmentNoteAsync(companyId, periodStartInclusive, periodEnd.Date, ct);

            var otherDisclosures = await _db.FinancialStatementNotes
                .Where(n => n.CompanyId == companyId && n.FinancialYear == periodEnd.Year)
                .OrderBy(n => n.DisplayOrder)
                .ToListAsync(ct);
            var financingLiabilityMovements = await BuildFinancingLiabilityMovementsAsync(
                companyId, periodStart, periodEnd, ct);
            var supplierFinance = await BuildSupplierFinanceDisclosuresAsync(
                companyId, periodStart, periodEnd, ct);

            return new NotesToFinancialStatementsResult(policies, ppe, inventory, arAgeing, apAgeing, shareCapital, relatedParty, segments, otherDisclosures)
            {
                FinancingLiabilityMovements = financingLiabilityMovements,
                FinancingLiabilityMovementStatus = financingLiabilityMovements.Any(x => !x.IsReconciled)
                    ? "One or more financing-liability roll-forwards do not reconcile to the posted general ledger. Financial statement approval must be blocked pending investigation."
                    : financingLiabilityMovements.Any(x => x.RequiresOtherChangeExplanation)
                        ? "Opening and closing balances reconcile to the general ledger. Other non-cash movements are sourced to posted journals but require preparer explanation and independent review before approval."
                        : "Opening and closing balances reconcile to the general ledger; no other movements were identified.",
                SupplierFinanceArrangements = supplierFinance.Lines,
                SupplierFinanceDisclosureStatus = supplierFinance.Status,
                PpeMovementStatus = ppe.Any(x => !x.IsReconciled)
                    ? "PPE gross-cost, accumulated-depreciation or component-transfer evidence does not reconcile. Financial-statement approval must remain blocked pending investigation."
                    : "PPE gross-cost, accumulated-depreciation and component-transfer movements reconcile to the asset register and posted transfer journals."
            };
        }

        public async Task<EclScheduleResult> CalculateReceivableExpectedCreditLossAsync(
            Guid companyId, Guid approvedPolicyRuleId, DateTime asOfDate,
            IReadOnlyList<EclScenario> scenarios, CancellationToken ct = default)
        {
            var population = await GetReceivableCreditLossPopulationAsync(companyId, approvedPolicyRuleId, asOfDate, ct);
            return FrameworkSourceScheduleEngine.CalculateExpectedCreditLoss(population.Basis, population.Exposures, scenarios);
        }

        /// <summary>
        /// Returns the reporting-date AR exposure population for the legacy provision-matrix posting
        /// workflow. This shares the same source-journal, receipt, credit-note, reversal and IAS 21
        /// closing-rate reconstruction as the policy-driven IFRS 9 schedule engine.
        /// </summary>
        public Task<(SourceScheduleBasis Basis, IReadOnlyList<EclReceivable> Exposures)> GetReceivableCreditLossPopulationAsync(
            Guid companyId, DateTime asOfDate, CancellationToken ct = default)
            => GetReceivableCreditLossPopulationAsync(companyId, Guid.Empty, asOfDate, ct);

        public async Task<(SourceScheduleBasis Basis, IReadOnlyList<EclReceivable> Exposures)> GetReceivableCreditLossPopulationAsync(
            Guid companyId, Guid approvedPolicyRuleId, DateTime asOfDate, CancellationToken ct = default)
        {
            if (companyId == Guid.Empty || asOfDate == default)
                throw new InvalidOperationException("A company, approved policy rule and reporting date are required.");
            using var crossTenant = _db.CrossTenantScope();
            var company = await _db.Companies.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == companyId && (_db.CurrentCompanyId == companyId || _db.AllowCrossTenant), ct)
                ?? throw new InvalidOperationException("Company not found in the authorised tenant scope.");
            var endExclusive = ReportingDates.EndExclusive(asOfDate);
            var postedInvoicesWithoutJournal = await _db.ArInvoices.IgnoreQueryFilters()
                .AnyAsync(x => x.CompanyId == companyId && x.InvoiceDate < endExclusive &&
                    (x.Status == InvoiceStatus.Posted || x.Status == InvoiceStatus.Partial ||
                     x.Status == InvoiceStatus.Paid) && !x.JournalEntryId.HasValue, ct);
            if (postedInvoicesWithoutJournal)
                throw new InvalidOperationException("Posted, partially paid or paid AR invoices without source journals prevent a complete ECL exposure population.");

            var invoiceCandidates = await _db.ArInvoices.IgnoreQueryFilters()
                .Where(x => x.CompanyId == companyId && x.InvoiceDate < endExclusive &&
                    x.JournalEntryId.HasValue &&
                    (x.Status == InvoiceStatus.Posted || x.Status == InvoiceStatus.Partial ||
                     x.Status == InvoiceStatus.Paid || x.Status == InvoiceStatus.Cancelled))
                .OrderBy(x => x.InvoiceDate).ThenBy(x => x.InvoiceNo).ToListAsync(ct);
            var candidateInvoiceJournalIds = invoiceCandidates.Select(x => x.JournalEntryId!.Value)
                .Distinct().ToList();
            var invoiceJournalRows = await _db.JournalEntries.IgnoreQueryFilters()
                .Where(x => x.CompanyId == companyId && candidateInvoiceJournalIds.Contains(x.Id))
                .Select(x => new { x.Id, x.Source, x.Reference, x.EntryDate, x.Status, x.ReversalOfId })
                .ToListAsync(ct);
            var invoiceJournalById = invoiceJournalRows.ToDictionary(x => x.Id);
            var reversedInvoiceJournalIds = invoiceJournalRows
                .Where(x => x.Status == JournalStatus.Reversed).Select(x => x.Id).ToList();
            var reversedInvoiceJournals = await _db.JournalEntries.IgnoreQueryFilters().AsNoTracking()
                .Include(x => x.Lines)
                .Where(x => x.CompanyId == companyId && reversedInvoiceJournalIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, ct);
            var invoiceReversalRows = await _db.JournalEntries.IgnoreQueryFilters().AsNoTracking()
                .Include(x => x.Lines)
                .Where(x => x.CompanyId == companyId && x.ReversalOfId.HasValue &&
                    candidateInvoiceJournalIds.Contains(x.ReversalOfId.Value))
                .ToListAsync(ct);
            var invoiceReversalsByOriginal = invoiceReversalRows
                .GroupBy(x => x.ReversalOfId!.Value).ToDictionary(x => x.Key, x => x.ToList());
            var invoices = new List<ArInvoice>();
            var invoiceJournalIds = new List<Guid>();
            foreach (var invoice in invoiceCandidates)
            {
                if (!invoiceJournalById.TryGetValue(invoice.JournalEntryId!.Value, out var sourceJournal))
                    throw new InvalidOperationException($"AR invoice {invoice.InvoiceNo} has no source journal.");
                if (sourceJournal.Source != JournalSource.AR || sourceJournal.Reference != invoice.InvoiceNo ||
                    sourceJournal.EntryDate.Date != invoice.InvoiceDate.Date || sourceJournal.ReversalOfId.HasValue)
                    throw new InvalidOperationException($"AR invoice {invoice.InvoiceNo} has invalid source-journal provenance.");
                var reversals = invoiceReversalsByOriginal.GetValueOrDefault(sourceJournal.Id);
                if (sourceJournal.Status == JournalStatus.Reversed)
                {
                    if (reversals == null || reversals.Count != 1 || reversals[0].Status != JournalStatus.Posted ||
                        reversals[0].Source != JournalSource.AR || reversals[0].ReversalOfId != sourceJournal.Id ||
                        reversals[0].Reference != invoice.InvoiceNo ||
                        reversals[0].EntryDate.Date < sourceJournal.EntryDate.Date ||
                        (!reversedInvoiceJournals.TryGetValue(sourceJournal.Id, out var reversalSource) ||
                            !ReconciliationService.JournalReversesExactly(reversalSource, reversals[0])))
                        throw new InvalidOperationException($"AR invoice {invoice.InvoiceNo} has an incomplete or ambiguous source-journal reversal chain.");
                    if (reversals[0].EntryDate < endExclusive) continue;
                }
                else if (sourceJournal.Status != JournalStatus.Posted || (reversals?.Count ?? 0) != 0 ||
                    invoice.Status == InvoiceStatus.Cancelled)
                    throw new InvalidOperationException($"AR invoice {invoice.InvoiceNo} has inconsistent posting or cancellation evidence.");
                invoices.Add(invoice);
                invoiceJournalIds.Add(sourceJournal.Id);
            }

            var invoiceIds = invoices.Select(x => x.Id).Distinct().ToList();
            var allocationCounts = await _db.ArReceiptAllocations.IgnoreQueryFilters()
                .Where(x => invoiceIds.Contains(x.ArInvoiceId))
                .GroupBy(x => x.ArInvoiceId)
                .Select(x => new { InvoiceId = x.Key, Count = x.Count() })
                .ToDictionaryAsync(x => x.InvoiceId, x => x.Count, ct);
            var rawAllocationRows = await (
                from allocation in _db.ArReceiptAllocations.IgnoreQueryFilters()
                join receipt in _db.ArReceipts.IgnoreQueryFilters() on allocation.ArReceiptId equals receipt.Id
                join journal in _db.JournalEntries.IgnoreQueryFilters() on receipt.JournalEntryId equals journal.Id
                where invoiceIds.Contains(allocation.ArInvoiceId) && receipt.CompanyId == companyId &&
                    journal.CompanyId == companyId
                select new
                {
                    AllocationId = allocation.Id, allocation.ArInvoiceId, ReceiptId = receipt.Id,
                    receipt.ReceiptNo, receipt.ReceiptDate, allocation.AmountApplied,
                    ReceiptJournalId = journal.Id, JournalEntryDate = journal.EntryDate,
                    JournalStatus = journal.Status, JournalSource = journal.Source,
                    JournalReference = journal.Reference, JournalReversalOfId = journal.ReversalOfId
                }).ToListAsync(ct);
            if (allocationCounts.Any(x => rawAllocationRows.Count(row => row.ArInvoiceId == x.Key) != x.Value))
                throw new InvalidOperationException("AR receipt allocations without complete receipt journal evidence prevent an ECL population.");
            var receiptJournalIds = rawAllocationRows.Select(x => x.ReceiptJournalId).Distinct().ToList();
            var reversedReceiptJournalIds = rawAllocationRows
                .Where(x => x.JournalStatus == JournalStatus.Reversed)
                .Select(x => x.ReceiptJournalId).Distinct().ToList();
            var receiptJournals = await _db.JournalEntries.IgnoreQueryFilters().AsNoTracking()
                .Include(x => x.Lines)
                .Where(x => x.CompanyId == companyId && reversedReceiptJournalIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, ct);
            var receiptReversalRows = await _db.JournalEntries.IgnoreQueryFilters().AsNoTracking()
                .Include(x => x.Lines)
                .Where(x => x.CompanyId == companyId && x.ReversalOfId.HasValue &&
                    receiptJournalIds.Contains(x.ReversalOfId.Value))
                .ToListAsync(ct);
            var receiptReversalsByOriginal = receiptReversalRows
                .GroupBy(x => x.ReversalOfId!.Value).ToDictionary(x => x.Key, x => x.ToList());
            foreach (var row in rawAllocationRows)
            {
                var reversals = receiptReversalsByOriginal.GetValueOrDefault(row.ReceiptJournalId);
                JournalEntry? receiptJournal = null;
                var hasReceiptJournal = row.JournalStatus != JournalStatus.Reversed ||
                    receiptJournals.TryGetValue(row.ReceiptJournalId, out receiptJournal);
                if (!hasReceiptJournal ||
                    row.JournalSource != JournalSource.AR || row.JournalReference != row.ReceiptNo ||
                    row.JournalReversalOfId.HasValue || row.JournalEntryDate.Date != row.ReceiptDate.Date ||
                    (row.JournalStatus != JournalStatus.Posted && row.JournalStatus != JournalStatus.Reversed) ||
                    (row.JournalStatus == JournalStatus.Posted && (reversals?.Count ?? 0) != 0) ||
                    (row.JournalStatus == JournalStatus.Reversed &&
                        (reversals == null || reversals.Count != 1 || reversals[0].Status != JournalStatus.Posted ||
                         reversals[0].Source != JournalSource.AR ||
                         reversals[0].ReversalOfId != row.ReceiptJournalId ||
                         reversals[0].Reference != row.ReceiptNo ||
                         reversals[0].EntryDate.Date < row.JournalEntryDate.Date ||
                         (!hasReceiptJournal || !ReconciliationService.JournalReversesExactly(receiptJournal!, reversals[0])))))
                    throw new InvalidOperationException("An AR receipt allocation has incomplete or ambiguous source/reversal journal evidence.");
            }
            var allocationRows = rawAllocationRows.Select(row => new
            {
                row.AllocationId, row.ArInvoiceId, row.ReceiptId, row.ReceiptJournalId,
                row.ReceiptDate, row.JournalEntryDate, row.JournalStatus, row.AmountApplied,
                ReversalEntryDate = receiptReversalsByOriginal.TryGetValue(row.ReceiptJournalId, out var set)
                    ? (DateTime?)set.Single().EntryDate : null
            }).ToList();

            var creditNoteCounts = await _db.ArCreditNotes.IgnoreQueryFilters()
                .Where(x => x.CompanyId == companyId && invoiceIds.Contains(x.ArInvoiceId) &&
                    x.Status == "Posted")
                .GroupBy(x => x.ArInvoiceId)
                .Select(x => new { InvoiceId = x.Key, Count = x.Count() })
                .ToDictionaryAsync(x => x.InvoiceId, x => x.Count, ct);
            var rawCreditNoteRows = await (
                from creditNote in _db.ArCreditNotes.IgnoreQueryFilters()
                join journal in _db.JournalEntries.IgnoreQueryFilters() on creditNote.JournalEntryId equals journal.Id
                where creditNote.CompanyId == companyId && invoiceIds.Contains(creditNote.ArInvoiceId) &&
                    creditNote.Status == "Posted" && journal.CompanyId == companyId
                select new
                {
                    CreditNoteId = creditNote.Id, creditNote.ArInvoiceId, creditNote.CreditNoteNo,
                    creditNote.Amount, JournalId = journal.Id, JournalEntryDate = journal.EntryDate,
                    JournalStatus = journal.Status, JournalSource = journal.Source,
                    JournalReference = journal.Reference, JournalReversalOfId = journal.ReversalOfId
                }).ToListAsync(ct);
            if (creditNoteCounts.Any(x => rawCreditNoteRows.Count(row => row.ArInvoiceId == x.Key) != x.Value))
                throw new InvalidOperationException("AR credit notes without complete source journal evidence prevent an ECL population.");
            var creditNoteJournalIds = rawCreditNoteRows.Select(x => x.JournalId).Distinct().ToList();
            var reversedCreditNoteJournalIds = rawCreditNoteRows
                .Where(x => x.JournalStatus == JournalStatus.Reversed)
                .Select(x => x.JournalId).Distinct().ToList();
            var creditNoteJournals = await _db.JournalEntries.IgnoreQueryFilters().AsNoTracking()
                .Include(x => x.Lines)
                .Where(x => x.CompanyId == companyId && reversedCreditNoteJournalIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, ct);
            var creditNoteReversalRows = await _db.JournalEntries.IgnoreQueryFilters().AsNoTracking()
                .Include(x => x.Lines)
                .Where(x => x.CompanyId == companyId && x.ReversalOfId.HasValue &&
                    creditNoteJournalIds.Contains(x.ReversalOfId.Value))
                .ToListAsync(ct);
            var creditNoteReversalsByOriginal = creditNoteReversalRows
                .GroupBy(x => x.ReversalOfId!.Value).ToDictionary(x => x.Key, x => x.ToList());
            foreach (var row in rawCreditNoteRows)
            {
                var reversals = creditNoteReversalsByOriginal.GetValueOrDefault(row.JournalId);
                JournalEntry? creditNoteJournal = null;
                var hasCreditNoteJournal = row.JournalStatus != JournalStatus.Reversed ||
                    creditNoteJournals.TryGetValue(row.JournalId, out creditNoteJournal);
                var invoice = invoices.Single(x => x.Id == row.ArInvoiceId);
                if (!hasCreditNoteJournal ||
                    row.JournalSource != JournalSource.AR || row.JournalReference != row.CreditNoteNo ||
                    row.JournalReversalOfId.HasValue || row.JournalEntryDate.Date < invoice.InvoiceDate.Date ||
                    (row.JournalStatus != JournalStatus.Posted && row.JournalStatus != JournalStatus.Reversed) ||
                    (row.JournalStatus == JournalStatus.Posted && (reversals?.Count ?? 0) != 0) ||
                    (row.JournalStatus == JournalStatus.Reversed &&
                        (reversals == null || reversals.Count != 1 || reversals[0].Status != JournalStatus.Posted ||
                         reversals[0].Source != JournalSource.AR ||
                         reversals[0].ReversalOfId != row.JournalId ||
                         reversals[0].Reference != row.CreditNoteNo ||
                         reversals[0].EntryDate.Date < row.JournalEntryDate.Date ||
                         (!hasCreditNoteJournal || !ReconciliationService.JournalReversesExactly(creditNoteJournal!, reversals[0])))))
                    throw new InvalidOperationException("An AR credit note has incomplete or ambiguous source/reversal journal evidence.");
            }
            var creditNoteRows = rawCreditNoteRows.Select(row => new
            {
                row.CreditNoteId, row.ArInvoiceId, row.JournalId, row.JournalEntryDate,
                row.JournalStatus, row.Amount,
                ReversalEntryDate = creditNoteReversalsByOriginal.TryGetValue(row.JournalId, out var set)
                    ? (DateTime?)set.Single().EntryDate : null
            }).ToList();

            var fxRates = await _db.ExchangeRates.IgnoreQueryFilters()
                .Where(x => x.CompanyId == companyId && x.RateDate < endExclusive)
                .ToListAsync(ct);
            var fxRateEvidence = new List<string>();
            var exposures = new List<EclReceivable>();
            foreach (var invoice in invoices)
            {
                var invoiceAllocations = allocationRows.Where(x => x.ArInvoiceId == invoice.Id).ToList();
                var invoiceCredits = creditNoteRows.Where(x => x.ArInvoiceId == invoice.Id).ToList();
                var appliedNow = invoiceAllocations.Where(x => x.JournalStatus == JournalStatus.Posted)
                    .Sum(x => x.AmountApplied);
                var creditedNow = invoiceCredits.Where(x => x.JournalStatus == JournalStatus.Posted)
                    .Sum(x => x.Amount);
                if (invoice.Status == InvoiceStatus.Cancelled)
                {
                    if (invoice.Outstanding != 0m)
                        throw new InvalidOperationException($"Cancelled AR invoice {invoice.InvoiceNo} retains an outstanding balance.");
                }
                else if (Math.Abs(invoice.Outstanding - Math.Max(0m, invoice.Total - appliedNow - creditedNow)) > 0.01m)
                    throw new InvalidOperationException($"AR invoice {invoice.InvoiceNo} outstanding balance does not reconcile to posted receipts and credit notes.");
                var appliedAtDate = invoiceAllocations.Where(x => x.ReceiptDate < endExclusive &&
                    x.JournalEntryDate < endExclusive &&
                    (!x.ReversalEntryDate.HasValue || x.ReversalEntryDate.Value >= endExclusive))
                    .Sum(x => x.AmountApplied);
                var creditedAtDate = invoiceCredits.Where(x => x.JournalEntryDate < endExclusive &&
                    (!x.ReversalEntryDate.HasValue || x.ReversalEntryDate.Value >= endExclusive))
                    .Sum(x => x.Amount);
                var outstandingAtDate = Math.Max(0m, invoice.Total - appliedAtDate - creditedAtDate);
                if (outstandingAtDate <= 0m) continue;
                var fromCurrency = invoice.Currency.Trim().ToUpperInvariant();
                var toCurrency = company.FunctionalCurrency.Trim().ToUpperInvariant();
                decimal closingRate;
                if (string.Equals(fromCurrency, toCurrency, StringComparison.OrdinalIgnoreCase))
                    closingRate = 1m;
                else
                {
                    var direct = fxRates.Where(x =>
                        x.FromCurrency.Equals(fromCurrency, StringComparison.OrdinalIgnoreCase) &&
                        x.ToCurrency.Equals(toCurrency, StringComparison.OrdinalIgnoreCase));
                    var inverse = fxRates.Where(x =>
                        x.FromCurrency.Equals(toCurrency, StringComparison.OrdinalIgnoreCase) &&
                        x.ToCurrency.Equals(fromCurrency, StringComparison.OrdinalIgnoreCase));
                    var selected = ExchangeRateResolver.SelectEffectiveRate(direct, inverse, asOfDate.Date);
                    if (selected == null)
                        throw new InvalidOperationException($"AR invoice {invoice.InvoiceNo} has no effective {fromCurrency}/{toCurrency} closing rate at the ECL reporting date.");
                    closingRate = selected.IsInverse ? 1m / selected.Rate.Rate : selected.Rate.Rate;
                    fxRateEvidence.Add(
                        $"AR-CLOSING-FX-RATE:{invoice.InvoiceNo}:{selected.Rate.Id:N}:{fromCurrency}/{toCurrency}:" +
                        $"{closingRate.ToString(System.Globalization.CultureInfo.InvariantCulture)}:" +
                        $"{selected.Rate.RateDate:yyyy-MM-dd}:{selected.Rate.RateSource}:{selected.Rate.SourceReference}:" +
                        $"{(selected.IsInverse ? "Inverse" : "Direct")}");
                }
                var functionalExposure = JournalValidator.Round(outstandingAtDate * closingRate);
                var daysPastDue = Math.Max(0, (asOfDate.Date - invoice.DueDate.Date).Days);
                exposures.Add(new EclReceivable(
                    invoice.Id.ToString("N"), invoice.CustomerId.ToString("N"), daysPastDue, functionalExposure));
            }

            var basis = new SourceScheduleBasis(approvedPolicyRuleId, company.FunctionalCurrency,
                new[]
                {
                    $"AR-INVOICE-IDS:{string.Join(",", invoiceIds.Select(x => x.ToString("N")))}",
                    $"AR-INVOICE-JOURNAL-IDS:{string.Join(",", invoiceJournalIds.Select(x => x.ToString("N")))}",
                    $"AR-RECEIPT-ALLOCATION-IDS:{string.Join(",", allocationRows.Select(x => x.AllocationId.ToString("N")))}",
                    $"AR-RECEIPT-IDS:{string.Join(",", allocationRows.Select(x => x.ReceiptId.ToString("N")).Distinct())}",
                    $"AR-RECEIPT-JOURNAL-IDS:{string.Join(",", allocationRows.Select(x => x.ReceiptJournalId.ToString("N")).Distinct())}",
                    $"AR-CREDIT-NOTE-IDS:{string.Join(",", creditNoteRows.Select(x => x.CreditNoteId.ToString("N")))}",
                    $"AR-CREDIT-NOTE-JOURNAL-IDS:{string.Join(",", creditNoteRows.Select(x => x.JournalId.ToString("N")).Distinct())}",
                    $"AR-CLOSING-FX-RATE-IDS:{string.Join(",", fxRates.Select(x => x.Id.ToString("N")))}"
                }.Concat(fxRateEvidence).ToArray(),
                "IFRS 9 simplified-approach lifetime ECL provision matrix; invoice, receipt, credit-note and reversal history effective at the reporting date, reconciled to current outstanding balances and translated at reporting-date closing rates.");
            return (basis, exposures);
        }

        private async Task<(List<SupplierFinanceArrangementDisclosureLine> Lines, string Status)>
            BuildSupplierFinanceDisclosuresAsync(Guid companyId, DateTime periodStart, DateTime periodEnd, CancellationToken ct)
        {
            var arrangements = await _db.SupplierFinanceArrangements.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.CompanyId == companyId && x.EffectiveFrom.Date <= periodEnd.Date &&
                    (!x.EffectiveTo.HasValue || x.EffectiveTo.Value.Date >= periodStart.Date))
                .OrderBy(x => x.ArrangementReference).ToListAsync(ct);
            if (arrangements.Count == 0)
                return (new List<SupplierFinanceArrangementDisclosureLine>(),
                    "No supplier-finance arrangements are registered for this period. Management must confirm whether any arrangements exist before financial-statement approval.");

            var arrangementIds = arrangements.Select(x => x.Id).ToArray();
            var liabilities = await _db.SupplierFinanceLiabilities.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.CompanyId == companyId && arrangementIds.Contains(x.ArrangementId))
                .OrderBy(x => x.ArrangementId).ThenBy(x => x.ApInvoiceId).ToListAsync(ct);
            var liabilityIds = liabilities.Select(x => x.Id).ToArray();
            var invoiceIds = liabilities.Select(x => x.ApInvoiceId).Distinct().ToArray();
            var invoices = invoiceIds.Length == 0 ? new List<ApInvoice>() :
                await _db.ApInvoices.IgnoreQueryFilters().AsNoTracking()
                    .Where(x => x.CompanyId == companyId && invoiceIds.Contains(x.Id)).ToListAsync(ct);
            var invoiceById = invoices.ToDictionary(x => x.Id);
            var sourceJournalIds = invoices.Where(x => x.JournalEntryId.HasValue)
                .Select(x => x.JournalEntryId!.Value).Distinct().ToArray();
            var sourceJournals = sourceJournalIds.Length == 0 ? new List<JournalEntry>() :
                await _db.JournalEntries.IgnoreQueryFilters().AsNoTracking().Include(x => x.Lines)
                    .Where(x => x.CompanyId == companyId && sourceJournalIds.Contains(x.Id)).ToListAsync(ct);
            var journalById = sourceJournals.ToDictionary(x => x.Id);
            var reversalRows = sourceJournalIds.Length == 0 ? new List<JournalEntry>() :
                await _db.JournalEntries.IgnoreQueryFilters().AsNoTracking().Include(x => x.Lines)
                    .Where(x => x.CompanyId == companyId && x.ReversalOfId.HasValue &&
                        sourceJournalIds.Contains(x.ReversalOfId.Value)).ToListAsync(ct);
            var reversalsByOriginal = reversalRows.GroupBy(x => x.ReversalOfId!.Value)
                .ToDictionary(x => x.Key, x => (IReadOnlyCollection<JournalEntry>)x.ToArray());
            var providerPayments = liabilityIds.Length == 0 ? new List<SupplierFinanceProviderPayment>() :
                await _db.SupplierFinanceProviderPayments.IgnoreQueryFilters().AsNoTracking()
                    .Where(x => x.CompanyId == companyId && liabilityIds.Contains(x.SupplierFinanceLiabilityId) &&
                        x.PaymentDate < ReportingDates.EndExclusive(periodEnd))
                    .OrderBy(x => x.PaymentDate).ThenBy(x => x.Id).ToListAsync(ct);

            // Reuse the AP subledger's dated allocation/credit/reversal reconstruction. Do not
            // use the mutable ApInvoice.Outstanding field as a historical reporting balance.
            var openingOutstanding = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            var closingOutstanding = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            await _ap.GetAgeingAsync(companyId, periodStart.Date.AddDays(-1), ct,
                onDocument: (invoiceNo, _, amount) => openingOutstanding[invoiceNo] = amount);
            await _ap.GetAgeingAsync(companyId, periodEnd.Date, ct,
                onDocument: (invoiceNo, _, amount) => closingOutstanding[invoiceNo] = amount);

            var allInvoiceDates = await _db.ApInvoices.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.CompanyId == companyId)
                .Select(x => new { x.Id, x.InvoiceNo, x.DueDate })
                .ToListAsync(ct);
            var invoiceByNumber = allInvoiceDates.ToDictionary(x => x.InvoiceNo, StringComparer.OrdinalIgnoreCase);
            var linkedInvoiceIds = liabilities.Select(x => x.ApInvoiceId).ToHashSet();
            var openingComparableDueDates = openingOutstanding.Keys
                .Where(number => invoiceByNumber.TryGetValue(number, out var invoice) && !linkedInvoiceIds.Contains(invoice.Id))
                .Select(number => invoiceByNumber[number].DueDate.Date).ToArray();
            var closingComparableDueDates = closingOutstanding.Keys
                .Where(number => invoiceByNumber.TryGetValue(number, out var invoice) && !linkedInvoiceIds.Contains(invoice.Id))
                .Select(number => invoiceByNumber[number].DueDate.Date).ToArray();

            var lines = new List<SupplierFinanceArrangementDisclosureLine>();
            foreach (var arrangement in arrangements)
            {
                var arrangementLiabilities = liabilities.Where(x => x.ArrangementId == arrangement.Id).ToList();
                var arrangementExceptions = new List<string>();
                if (string.IsNullOrWhiteSpace(arrangement.ArrangementReference) ||
                    string.IsNullOrWhiteSpace(arrangement.FinanceProviderName) ||
                    string.IsNullOrWhiteSpace(arrangement.TermsAndConditions))
                    arrangementExceptions.Add("Arrangement reference, finance provider and contractual terms must all be recorded.");
                if (arrangementLiabilities.Count == 0)
                    arrangementExceptions.Add("No AP liabilities are linked to this supplier-finance arrangement.");

                foreach (var liability in arrangementLiabilities)
                {
                    if (!invoiceById.TryGetValue(liability.ApInvoiceId, out var invoice))
                    {
                        arrangementExceptions.Add($"Supplier-finance liability {liability.Id} references a missing or cross-company AP invoice.");
                        continue;
                    }
                    if (string.IsNullOrWhiteSpace(liability.EvidenceReference))
                        arrangementExceptions.Add($"AP invoice {invoice.InvoiceNo} has no supplier-finance linkage evidence reference.");
                    if (string.IsNullOrWhiteSpace(liability.StatementOfFinancialPositionLineItem))
                        arrangementExceptions.Add($"AP invoice {invoice.InvoiceNo} has no statement-of-financial-position line-item classification.");
                    if (liability.EntityPaymentDueDate == default ||
                        liability.EntityPaymentDueDate.Date < invoice.DueDate.Date)
                        arrangementExceptions.Add($"AP invoice {invoice.InvoiceNo} has an invalid entity-to-provider payment due date.");
                    if (!invoice.JournalEntryId.HasValue ||
                        !journalById.TryGetValue(invoice.JournalEntryId.Value, out var sourceJournal) ||
                        sourceJournal.Source != JournalSource.AP || sourceJournal.Reference != invoice.InvoiceNo ||
                        sourceJournal.EntryDate.Date != invoice.InvoiceDate.Date ||
                        !ReconciliationService.HasExactJournalReversalLifecycle(
                            sourceJournal, reversalsByOriginal.GetValueOrDefault(sourceJournal.Id) ?? Array.Empty<JournalEntry>(),
                            invoice.ReversalJournalEntryId))
                        arrangementExceptions.Add($"AP invoice {invoice.InvoiceNo} lacks exact same-company AP source-journal and reversal lifecycle evidence.");
                    else if (invoice.Status is not (InvoiceStatus.Posted or InvoiceStatus.Partial or InvoiceStatus.Paid or InvoiceStatus.Cancelled))
                        arrangementExceptions.Add($"AP invoice {invoice.InvoiceNo} is not in a reportable posted lifecycle state.");
                }

                var paymentsByLiability = providerPayments.Where(x =>
                    arrangementLiabilities.Any(l => l.Id == x.SupplierFinanceLiabilityId)).ToList();
                foreach (var payment in paymentsByLiability)
                    if (payment.Amount <= 0m || payment.PaymentDate == default ||
                        string.IsNullOrWhiteSpace(payment.ProviderReference) ||
                        string.IsNullOrWhiteSpace(payment.EvidenceReference))
                        arrangementExceptions.Add($"Supplier-finance provider payment {payment.Id} has incomplete amount, date, reference or evidence.");

                foreach (var liability in arrangementLiabilities)
                {
                    if (!invoiceById.TryGetValue(liability.ApInvoiceId, out var invoice)) continue;
                    var providerPaid = paymentsByLiability.Where(x => x.SupplierFinanceLiabilityId == liability.Id)
                        .Sum(x => x.Amount);
                    if (providerPaid > Math.Max(0m, invoice.Total - invoice.WhtAmount) + 0.01m)
                        arrangementExceptions.Add($"Provider payments for AP invoice {invoice.InvoiceNo} exceed its supplier-payable amount.");
                    if (providerPaid > 0m)
                        arrangementExceptions.Add($"AP invoice {invoice.InvoiceNo} records supplier payment by a finance provider, but the register has no linked entity-to-provider repayment or reclassification journal. The financing-liability carrying amount cannot yet be reconciled to the ledger.");
                }

                var lineItems = arrangementLiabilities
                    .Select(x => string.IsNullOrWhiteSpace(x.StatementOfFinancialPositionLineItem)
                        ? "Unclassified" : x.StatementOfFinancialPositionLineItem.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if (lineItems.Length == 0) lineItems = new[] { "Unclassified" };
                foreach (var lineItem in lineItems)
                {
                    var selected = arrangementLiabilities.Where(x =>
                        string.Equals(string.IsNullOrWhiteSpace(x.StatementOfFinancialPositionLineItem)
                            ? "Unclassified" : x.StatementOfFinancialPositionLineItem.Trim(),
                            lineItem, StringComparison.OrdinalIgnoreCase)).ToList();
                    var selectedInvoiceNumbers = selected.Where(x => invoiceById.ContainsKey(x.ApInvoiceId))
                        .Select(x => invoiceById[x.ApInvoiceId].InvoiceNo).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var selectedPayments = paymentsByLiability.Where(x => selected.Any(l => l.Id == x.SupplierFinanceLiabilityId)).ToList();
                    var openingAsOfExclusive = ReportingDates.EndExclusive(periodStart.Date.AddDays(-1));
                    var closingAsOfExclusive = ReportingDates.EndExclusive(periodEnd.Date);
                    var openingDates = selected.Where(x =>
                        invoiceById.TryGetValue(x.ApInvoiceId, out var invoice) &&
                        (openingOutstanding.ContainsKey(invoice.InvoiceNo) ||
                         selectedPayments.Any(payment => payment.SupplierFinanceLiabilityId == x.Id &&
                             payment.PaymentDate < openingAsOfExclusive)))
                        .Select(x => x.EntityPaymentDueDate.Date).ToArray();
                    var closingDates = selected.Where(x =>
                        invoiceById.TryGetValue(x.ApInvoiceId, out var invoice) &&
                        (closingOutstanding.ContainsKey(invoice.InvoiceNo) ||
                         selectedPayments.Any(payment => payment.SupplierFinanceLiabilityId == x.Id &&
                             payment.PaymentDate < closingAsOfExclusive)))
                        .Select(x => x.EntityPaymentDueDate.Date).ToArray();
                    decimal Outstanding(Dictionary<string, decimal> balances) =>
                        selected.Sum(x => invoiceById.TryGetValue(x.ApInvoiceId, out var invoice)
                            ? balances.GetValueOrDefault(invoice.InvoiceNo) : 0m);
                    decimal PaidByProvider(DateTime asOfExclusive) => selectedPayments
                        .Where(x => x.PaymentDate < asOfExclusive).Sum(x => x.Amount);
                    var exceptions = arrangementExceptions.Distinct(StringComparer.Ordinal).ToArray();
                    lines.Add(new SupplierFinanceArrangementDisclosureLine(
                        arrangement.ArrangementReference, arrangement.FinanceProviderName,
                        arrangement.TermsAndConditions, arrangement.SecurityAndGuarantees, lineItem,
                        selected.Count, Outstanding(openingOutstanding), Outstanding(closingOutstanding),
                        PaidByProvider(ReportingDates.EndExclusive(periodStart.Date.AddDays(-1))),
                        PaidByProvider(ReportingDates.EndExclusive(periodEnd.Date)),
                        openingDates.Length == 0 ? null : openingDates.Min(),
                        openingDates.Length == 0 ? null : openingDates.Max(),
                        closingDates.Length == 0 ? null : closingDates.Min(),
                        closingDates.Length == 0 ? null : closingDates.Max(),
                        openingComparableDueDates.Length == 0 ? null : openingComparableDueDates.Min(),
                        openingComparableDueDates.Length == 0 ? null : openingComparableDueDates.Max(),
                        closingComparableDueDates.Length == 0 ? null : closingComparableDueDates.Min(),
                        closingComparableDueDates.Length == 0 ? null : closingComparableDueDates.Max(),
                        selectedPayments.Count, exceptions));
                }
            }

            var complete = lines.Count > 0 && lines.All(x => x.IsComplete);
            return (lines, complete
                ? "Supplier-finance arrangements, AP source balances, provider-payment events and opening/closing payment-date ranges are reconciled from the recorded source data."
                : "Supplier-finance disclosure is incomplete. Financial-statement approval must remain blocked until every arrangement, provider settlement, financing-liability ledger balance and comparative payment-date range is supported by exact source evidence.");
        }

        private async Task<List<FinancingLiabilityMovementLine>> BuildFinancingLiabilityMovementsAsync(
            Guid companyId, DateTime periodStart, DateTime periodEnd, CancellationToken ct)
        {
            // IAS 7.44C scope is defined by the cash-flow classification of the liability, not by
            // a generic net-debt label. Only explicitly classified liability accounts are included.
            var accounts = await _db.GlAccounts
                .Where(a => a.CompanyId == companyId && a.Type == GlAccountType.Liability &&
                    a.CashFlowCategory == CashFlowCategory.Financing)
                .OrderBy(a => a.Code).ToListAsync(ct);
            if (accounts.Count == 0) return new List<FinancingLiabilityMovementLine>();

            var cashAccountIds = await _db.GlAccounts
                .Where(a => a.CompanyId == companyId)
                .ToListAsync(ct);
            var eligibleCashIds = cashAccountIds
                .Where(Ias7CashFlowCategoryResolver.IsCashAndCashEquivalentAccount)
                .Select(a => a.Id).ToHashSet();
            var financingAccountIds = accounts.Select(a => a.Id).ToHashSet();

            // Use the same posted-ledger trial-balance engine as the primary statements. The
            // reporting service validates exact reversal evidence and includes reversed originals
            // together with their posted reversals, preserving historical balances.
            var reporting = new ReportingService(_db);
            var openingTb = await reporting.GetTrialBalanceAsync(companyId, periodStart.Date.AddDays(-1), ct);
            var closingTb = await reporting.GetTrialBalanceAsync(companyId, periodEnd.Date, ct);
            var openingByCode = openingTb.ToDictionary(x => x.Code, x => x.Credit - x.Debit, StringComparer.OrdinalIgnoreCase);
            var closingByCode = closingTb.ToDictionary(x => x.Code, x => x.Credit - x.Debit, StringComparer.OrdinalIgnoreCase);

            var start = ReportingDates.StartInclusive(periodStart);
            var end = ReportingDates.EndExclusive(periodEnd);
            var rows = await _db.JournalLines
                .Where(line => financingAccountIds.Contains(line.GlAccountId) &&
                    line.JournalEntry!.CompanyId == companyId &&
                    (line.JournalEntry.Status == JournalStatus.Posted || line.JournalEntry.Status == JournalStatus.Reversed) &&
                    line.JournalEntry.EntryDate >= start && line.JournalEntry.EntryDate < end)
                .Select(line => new
                {
                    line.GlAccountId,
                    line.BaseDebit,
                    line.BaseCredit,
                    JournalId = line.JournalEntryId,
                    EntryNo = line.JournalEntry!.EntryNo,
                    Description = line.JournalEntry.Description,
                    Reference = line.JournalEntry.Reference,
                    Source = line.JournalEntry.Source,
                    EntryDate = line.JournalEntry.EntryDate
                }).ToListAsync(ct);
            var journalIds = rows.Select(x => x.JournalId).Distinct().ToList();
            var cashJournalIds = journalIds.Count == 0 || eligibleCashIds.Count == 0
                ? new HashSet<Guid>()
                : (await _db.JournalLines
                    .Where(line => journalIds.Contains(line.JournalEntryId) && eligibleCashIds.Contains(line.GlAccountId))
                    .Select(line => line.JournalEntryId).Distinct().ToListAsync(ct)).ToHashSet();

            var result = new List<FinancingLiabilityMovementLine>();
            foreach (var account in accounts)
            {
                var opening = openingByCode.GetValueOrDefault(account.Code);
                var closing = closingByCode.GetValueOrDefault(account.Code);
                var accountRows = rows.Where(x => x.GlAccountId == account.Id).ToList();
                var cashFlows = accountRows.Where(x => cashJournalIds.Contains(x.JournalId) &&
                        x.Source != JournalSource.FxRevaluation)
                    .Sum(x => x.BaseCredit - x.BaseDebit);
                var fxChanges = accountRows.Where(x => x.Source == JournalSource.FxRevaluation)
                    .Sum(x => x.BaseCredit - x.BaseDebit);
                var otherChanges = accountRows.Where(x => !cashJournalIds.Contains(x.JournalId) &&
                        x.Source != JournalSource.FxRevaluation)
                    .Sum(x => x.BaseCredit - x.BaseDebit);
                var otherReferences = accountRows
                    .Where(x => !cashJournalIds.Contains(x.JournalId) && x.Source != JournalSource.FxRevaluation)
                    .Select(x => $"{x.EntryNo} | {x.EntryDate:yyyy-MM-dd} | {x.Source} | {x.Reference ?? x.Description ?? "No journal description"}")
                    .Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList();

                result.Add(new FinancingLiabilityMovementLine(account.Code, account.Name,
                    opening, cashFlows, fxChanges, otherChanges, closing,
                    Math.Round(opening + cashFlows + fxChanges + otherChanges - closing, 2),
                    otherReferences));
            }
            return result;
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
                            && l.JournalEntry.EntryDate >= ReportingDates.StartInclusive(periodStart) && l.JournalEntry.EntryDate < periodEndExclusive)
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
                            && t.TransactionDate >= ReportingDates.StartInclusive(periodStart) && t.TransactionDate < ReportingDates.EndExclusive(periodEnd))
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
            var segments = await _db.Segments.Where(s => s.CompanyId == companyId).ToListAsync(ct);
            if (!segments.Any()) return new List<SegmentNoteLine>();

            var costCentresBySegment = await _db.CostCentres.Where(c => c.CompanyId == companyId && c.SegmentId != null).ToListAsync(ct);

            var movements = await _db.JournalLines
                .Where(l => l.JournalEntry!.CompanyId == companyId && (l.JournalEntry.Status == JournalStatus.Posted || l.JournalEntry.Status == JournalStatus.Reversed)
                            && l.JournalEntry.Source != JournalSource.YearEnd
                            && l.JournalEntry.EntryDate >= ReportingDates.StartInclusive(periodStart) && l.JournalEntry.EntryDate < periodEndExclusive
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
