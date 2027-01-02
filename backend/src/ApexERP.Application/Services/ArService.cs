using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services
{
    public record SettlementComponentInput(Guid InvoiceId, Guid? InvoiceLineId, Guid? TaxComponentId, decimal AmountApplied);

    public record ArInvoiceLineRequest(string Description, decimal Quantity, decimal UnitPrice, Guid? TaxCodeId, Guid GlAccountId, Guid? CostCentreId = null, Guid? ProjectId = null, Guid? SalesOrderLineId = null, Guid? InventoryItemId = null);

    /// <summary>PRD Module 3 (Accounts Receivable): invoicing, VAT calculation on standard/zero/exempt
    /// codes, receipting with multi-invoice allocation, ageing, and GL auto-posting.</summary>
    public class ArService
    {
        private readonly ApexErpDbContext _db;
        private readonly GlPostingService _gl;

        public ArService(ApexErpDbContext db, GlPostingService gl)
        {
            _db = db;
            _gl = gl;
        }

        public Task<ArInvoice> CreateInvoiceAsync(Guid companyId, Guid customerId, DateTime invoiceDate,
            string currency, decimal exchangeRate, IEnumerable<ArInvoiceLineRequest> lineRequests,
            Guid vatControlAccountId, Guid? grantId = null, CancellationToken ct = default, Guid? fundCentreId = null)
        {
            // Hold the shared accounting-configuration lock before reading any source document.
            // Currency/fiscal-year changes use this same lock and recheck the full source inventory.
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                return await CreateInvoiceCoreAsync(companyId, customerId, invoiceDate, currency, exchangeRate,
                    lineRequests, vatControlAccountId, grantId, token, fundCentreId);
            }, ct);
        }

        private async Task<ArInvoice> CreateInvoiceCoreAsync(Guid companyId, Guid customerId, DateTime invoiceDate,
            string currency, decimal exchangeRate, IEnumerable<ArInvoiceLineRequest> lineRequests,
            Guid vatControlAccountId, Guid? grantId, CancellationToken ct, Guid? fundCentreId) 
        {
            var customer = await _db.Customers.FirstOrDefaultAsync(c => c.Id == customerId && c.CompanyId == companyId, ct)
                ?? throw new InvalidOperationException("Customer not found.");
            if (!customer.IsActive)
                throw new InvalidOperationException("An inactive customer cannot be used for a new AR invoice.");
            if (customer.PaymentTermsDays < 0)
                throw new InvalidOperationException("Customer payment terms cannot be negative.");
            if (invoiceDate == default)
                throw new InvalidOperationException("AR invoice date is required.");
            var normalisedCurrency = (currency ?? string.Empty).Trim().ToUpperInvariant();
            if (normalisedCurrency.Length != 3 || normalisedCurrency.Any(ch => ch < 'A' || ch > 'Z'))
                throw new InvalidOperationException("AR invoice currency must be a valid three-letter ISO currency code.");
            if (exchangeRate <= 0m)
                throw new InvalidOperationException("AR invoice exchange rate must be greater than zero.");
            currency = normalisedCurrency;
            if (lineRequests == null)
                throw new ArgumentNullException(nameof(lineRequests));
            var requestedLines = lineRequests.ToList();
            if (requestedLines.Count == 0)
                throw new InvalidOperationException("An AR invoice must contain at least one line.");
            if (requestedLines.Any(line => string.IsNullOrWhiteSpace(line.Description) ||
                line.Quantity <= 0m || line.UnitPrice < 0m || line.GlAccountId == Guid.Empty))
                throw new InvalidOperationException("AR invoice lines require a description, positive quantity, non-negative unit price and income account.");
            var incomeAccountIds = requestedLines.Select(line => line.GlAccountId).Distinct().ToArray();
            var validIncomeAccounts = await _db.GlAccounts.CountAsync(account =>
                account.CompanyId == companyId && incomeAccountIds.Contains(account.Id) &&
                account.IsActive && account.IsPostable && account.Type == GlAccountType.Income, ct);
            if (validIncomeAccounts != incomeAccountIds.Length)
                throw new InvalidOperationException("Every AR invoice line must use an active, postable income account belonging to this company.");
            var projectIds = requestedLines.Where(line => line.ProjectId.HasValue)
                .Select(line => line.ProjectId!.Value).Distinct().ToArray();
            if (projectIds.Length > 0 && await _db.Projects.CountAsync(project =>
                project.CompanyId == companyId && projectIds.Contains(project.Id), ct) != projectIds.Length)
                throw new InvalidOperationException("Every AR invoice project dimension must belong to this company.");
            var inventoryItemIds = requestedLines.Where(line => line.InventoryItemId.HasValue)
                .Select(line => line.InventoryItemId!.Value).Distinct().ToArray();
            if (inventoryItemIds.Length > 0 && await _db.InventoryItems.CountAsync(item =>
                item.CompanyId == companyId && inventoryItemIds.Contains(item.Id), ct) != inventoryItemIds.Length)
                throw new InvalidOperationException("Every AR invoice inventory item must belong to this company.");
            if (fundCentreId.HasValue && !await _db.FundCentres.AnyAsync(f =>
                f.Id == fundCentreId.Value && f.CompanyId == companyId && !f.IsClosed, ct))
                throw new InvalidOperationException("Invoice fund centre is closed or does not belong to this company.");

            var taxCodeIds = requestedLines.Where(l => l.TaxCodeId.HasValue).Select(l => l.TaxCodeId!.Value).Distinct().ToList();
            var taxCodes = await _db.TaxCodes.Where(t => t.CompanyId == companyId && taxCodeIds.Contains(t.Id) &&
                t.IsActive && t.EffectiveFrom <= invoiceDate && (!t.EffectiveTo.HasValue || t.EffectiveTo >= invoiceDate))
                .ToDictionaryAsync(t => t.Id, ct);
            if (taxCodeIds.Any(id => !taxCodes.ContainsKey(id)))
                throw new InvalidOperationException("One or more selected tax codes are inactive or not effective on the invoice date.");

            var lines = new List<ArInvoiceLine>();
            decimal subtotal = 0, vatTotal = 0;
            foreach (var lr in requestedLines)
            {
                if (lr.CostCentreId.HasValue && !await _db.CostCentres.AnyAsync(x =>
                    x.Id == lr.CostCentreId.Value && x.CompanyId == companyId && x.IsActive, ct))
                    throw new InvalidOperationException("Invoice line cost centre is not active in this company.");
                var lineSubtotal = JournalValidator.Round(lr.Quantity * lr.UnitPrice);
                var rate = lr.TaxCodeId.HasValue && taxCodes.TryGetValue(lr.TaxCodeId.Value, out var tc) ? tc.Rate : 0m;
                var lineVat = decimal.Round(lineSubtotal * rate, 2, MidpointRounding.AwayFromZero);
                subtotal += lineSubtotal;
                vatTotal += lineVat;

                lines.Add(new ArInvoiceLine
                {
                    Description = lr.Description,
                    Quantity = lr.Quantity,
                    UnitPrice = lr.UnitPrice,
                    TaxCodeId = lr.TaxCodeId,
                    LineSubtotal = lineSubtotal,
                    LineVat = lineVat,
                    LineTotal = lineSubtotal + lineVat,
                    GlAccountId = lr.GlAccountId,
                    SalesOrderLineId = lr.SalesOrderLineId,
                    InventoryItemId = lr.InventoryItemId,
                    CostCentreId = lr.CostCentreId,
                    ProjectId = lr.ProjectId
                });
            }

            var invoice = new ArInvoice
            {
                CompanyId = companyId,
                InvoiceNo = string.Empty,
                CustomerId = customerId,
                InvoiceDate = invoiceDate,
                DueDate = invoiceDate.AddDays(customer.PaymentTermsDays),
                Currency = currency,
                ExchangeRate = exchangeRate,
                Subtotal = subtotal,
                VatAmount = vatTotal,
                Total = subtotal + vatTotal,
                Outstanding = subtotal + vatTotal,
                Status = InvoiceStatus.Draft,
                GrantId = grantId,
                FundCentreId = fundCentreId,
                Lines = lines
            };
            await _db.InTransactionAsync(async token =>
            {
                // Generate the document number under a transaction-scoped lock and commit
                // the invoice in the same transaction, avoiding duplicate numbers under load.
                invoice.InvoiceNo = await GenerateNoAsync(companyId, "INV", token);
                _db.ArInvoices.Add(invoice);
                await _db.SaveChangesAsync(token);
            }, ct);
            return invoice;
        }

        /// <summary>Posts a draft invoice: Dr Trade Debtors (AR control), Cr Income per line, Cr VAT Output.
        /// GL lines are tagged with the invoice's GrantId (if any) so grant budget-vs-actual and
        /// donor reporting reflect actual revenue/reimbursement against that grant.</summary>
        public Task<ArInvoice> PostInvoiceAsync(Guid companyId, Guid invoiceId, Guid arControlAccountId,
            Guid vatOutputAccountId, CancellationToken ct = default)
        {
            return _db.InTransactionAsync(async token =>
            {
            await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
            await _db.AcquireTransactionLockAsync($"ar-invoice-post:{companyId:N}:{invoiceId:N}", token);
            var invoice = await _db.ArInvoices.Include(i => i.Lines)
                .FirstOrDefaultAsync(i => i.Id == invoiceId && i.CompanyId == companyId, token)
                ?? throw new InvalidOperationException("Invoice not found.");
            if (invoice.Status != InvoiceStatus.Draft)
                throw new InvalidOperationException("Only draft invoices can be posted.");
            var customer = await _db.Customers.FirstOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Id == invoice.CustomerId, token)
                ?? throw new InvalidOperationException("The AR invoice customer no longer belongs to this company.");
            if (!customer.IsActive)
                throw new InvalidOperationException("An AR invoice cannot be posted while its customer is inactive.");
            var approvedVatMappings = new List<TaxAccountMapping>();
            var approvedVatRates = new Dictionary<Guid, decimal>();

            if (invoice.VatAmount > 0m)
            {
                var taxableLines = invoice.Lines.Where(x => x.LineVat > 0m).ToList();
                if (taxableLines.Count == 0 || taxableLines.Any(x => !x.TaxCodeId.HasValue))
                    throw new InvalidOperationException("Every VAT-bearing AR invoice line must identify its tax code.");
                var taxCodeIds = taxableLines.Select(x => x.TaxCodeId!.Value).Distinct().ToArray();
                var taxCodes = await _db.TaxCodes.Where(x => x.CompanyId == companyId && taxCodeIds.Contains(x.Id)).ToListAsync(token);
                if (taxCodes.Count != taxCodeIds.Length || taxCodes.Any(x => !x.IsActive || x.Type != TaxType.VAT ||
                    x.EffectiveFrom.Date > invoice.InvoiceDate.Date || (x.EffectiveTo.HasValue && x.EffectiveTo.Value.Date < invoice.InvoiceDate.Date)))
                    throw new InvalidOperationException("AR invoice VAT requires active, company-owned VAT tax codes effective on the invoice date.");
                approvedVatRates = taxCodes.ToDictionary(x => x.Id, x => x.Rate);
                foreach (var line in taxableLines)
                {
                    var taxCode = taxCodes.Single(x => x.Id == line.TaxCodeId!.Value);
                    var expectedVat = decimal.Round(line.LineSubtotal * taxCode.Rate, 2, MidpointRounding.AwayFromZero);
                    if (Math.Abs(expectedVat - line.LineVat) > 0.01m)
                        throw new InvalidOperationException("An AR invoice line VAT amount does not agree with its effective tax-code rate.");
                }
                if (taxableLines.Sum(x => x.LineVat) != invoice.VatAmount ||
                    invoice.Lines.Sum(x => x.LineSubtotal) != invoice.Subtotal)
                    throw new InvalidOperationException("AR invoice line tax and subtotal amounts must reconcile exactly to the invoice header.");
                var mappingCandidates = await _db.TaxAccountMappings.Where(x =>
                    x.CompanyId == companyId && x.Purpose == "AR-VAT-OUTPUT" &&
                    x.TaxCodeId.HasValue && taxCodeIds.Contains(x.TaxCodeId.Value) &&
                    x.Status == TaxConfigurationStatus.Approved && x.EffectiveFrom <= invoice.InvoiceDate &&
                    (!x.EffectiveTo.HasValue || x.EffectiveTo.Value > invoice.InvoiceDate))
                    .ToListAsync(token);
                var mappings = mappingCandidates.GroupBy(x => x.TaxCodeId)
                    .Select(g => g.OrderByDescending(x => x.EffectiveFrom).ThenByDescending(x => x.VersionNumber).First()).ToList();
                approvedVatMappings = mappings;
                if (mappings.Count != taxCodeIds.Length ||
                    mappings.Select(x => x.TaxCodeId).Distinct().Count() != taxCodeIds.Length ||
                    mappings.Any(x => x.GlAccountId != vatOutputAccountId))
                    throw new InvalidOperationException("Each AR VAT tax code requires one approved, effective AR-VAT-OUTPUT account mapping matching the requested control account.");
                var taxAccount = await _db.GlAccounts.SingleOrDefaultAsync(x =>
                    x.Id == vatOutputAccountId && x.CompanyId == companyId && x.IsActive && x.IsPostable, token);
                if (taxAccount == null || taxAccount.Type != GlAccountType.Liability)
                    throw new InvalidOperationException("VAT output must post to an active, postable liability account belonging to this company.");
                invoice.VatOutputAccountId = taxAccount.Id;
            }

            var glLines = new List<GlLineRequest>
            {
                new(arControlAccountId, invoice.Total, 0, invoice.Currency, invoice.ExchangeRate, null, $"AR: {invoice.InvoiceNo}")
            };
            foreach (var group in invoice.Lines.GroupBy(l => new { l.GlAccountId, l.CostCentreId, l.ProjectId }))
                glLines.Add(new GlLineRequest(group.Key.GlAccountId, 0, group.Sum(l => l.LineSubtotal), invoice.Currency,
                    invoice.ExchangeRate, group.Key.CostCentreId, "Sales income", invoice.FundCentreId, invoice.GrantId,
                    null, group.Key.ProjectId));
            if (invoice.VatAmount > 0)
            {
                var taxCodes = invoice.Lines.Where(x => x.LineVat > 0m).Select(x => new { TaxCodeId = x.TaxCodeId!.Value, x.ProjectId }).Distinct().ToArray();
                foreach (var taxGroup in taxCodes)
                {
                    var taxAmount = invoice.Lines.Where(x => x.TaxCodeId == taxGroup.TaxCodeId && x.ProjectId == taxGroup.ProjectId).Sum(x => x.LineVat);
                    glLines.Add(new GlLineRequest(vatOutputAccountId, 0, taxAmount, invoice.Currency,
                        invoice.ExchangeRate, null, "VAT output", invoice.FundCentreId, invoice.GrantId, taxGroup.TaxCodeId, taxGroup.ProjectId));
                }
            }

            var je = await _gl.PostAsync(companyId, invoice.InvoiceDate, JournalSource.AR, $"AR Invoice {invoice.InvoiceNo}", invoice.InvoiceNo, glLines, token);
            invoice.JournalEntryId = je.Id;
            if (invoice.VatAmount > 0m)
            {
                var taxCodeIdsForComponents = invoice.Lines.Where(x => x.LineVat > 0m).Select(x => x.TaxCodeId!.Value).Distinct().ToArray();
                foreach (var taxCodeId in taxCodeIdsForComponents)
                {
                    var mapping = approvedVatMappings.Single(x => x.TaxCodeId == taxCodeId);
                    var journalLine = je.Lines.Single(x => x.TaxCodeId == taxCodeId &&
                        x.GlAccountId == mapping.GlAccountId && x.Credit ==
                        invoice.Lines.Where(l => l.TaxCodeId == taxCodeId).Sum(l => l.LineVat));
                    foreach (var invoiceLine in invoice.Lines.Where(x => x.TaxCodeId == taxCodeId && x.LineVat > 0m))
                    {
                        _db.InvoiceTaxComponents.Add(new InvoiceTaxComponent
                        {
                            CompanyId = companyId, InvoiceKind = "AR", InvoiceId = invoice.Id,
                            InvoiceLineId = invoiceLine.Id, TaxCodeId = taxCodeId, TaxType = TaxType.VAT,
                            TaxableBase = invoiceLine.LineSubtotal,
                            Rate = approvedVatRates[taxCodeId],
                            Amount = invoiceLine.LineVat, GlAccountId = mapping.GlAccountId,
                            TaxAccountMappingId = mapping.Id, MappingVersionNumber = mapping.VersionNumber,
                            JournalEntryId = je.Id, JournalLineId = journalLine.Id
                        });
                    }
                }
            }
            invoice.Status = InvoiceStatus.Posted;
            await _db.SaveChangesAsync(token);
            return invoice;
        
            }, ct);
        }

        /// <summary>Records a customer receipt and allocates it against one or more open invoices,
        /// updating each invoice's outstanding balance and status. Posts Dr Bank/Cash, Cr Trade Debtors.</summary>
        /// <summary>Atomically reverses an unpaid posted AR invoice and its original ledger posting.</summary>
        public Task<ArInvoice> ReverseInvoiceAsync(Guid companyId, Guid invoiceId, DateTime reversalDate,
            string reason, Guid? userId = null, CancellationToken ct = default)
        {
            if (reversalDate == default || string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 1000)
                throw new InvalidOperationException("A valid reversal date and a reason between 1 and 1000 characters are required.");
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync($"ar-invoice-reversal:{companyId:N}:{invoiceId:N}", token);
                await _db.AcquireTransactionLockAsync($"ar-settlement:{companyId:N}:{invoiceId:N}", token);
                var invoice = await _db.ArInvoices.FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Id == invoiceId, token)
                    ?? throw new InvalidOperationException("AR invoice not found.");
                if (invoice.Status == InvoiceStatus.Cancelled)
                    throw new InvalidOperationException("This AR invoice has already been reversed.");
                if (invoice.Status is not (InvoiceStatus.Posted or InvoiceStatus.Partial) || !invoice.JournalEntryId.HasValue)
                    throw new InvalidOperationException("Only a posted, unpaid AR invoice with its original GL journal can be reversed.");
                if (invoice.FdmsSubmissionId.HasValue)
                    throw new InvalidOperationException("A fiscalised AR invoice must be corrected through the ZIMRA fiscal credit-note or cancellation workflow; a local-only GL reversal is blocked.");
                if (await _db.ArInvoiceLines.AnyAsync(line =>
                    line.ArInvoiceId == invoiceId && line.InventoryItemId.HasValue, token))
                    throw new InvalidOperationException("An inventory-linked AR invoice must be reversed through a coordinated customer-return, inventory and cost-of-sales workflow; a local-only GL reversal is blocked.");
                if (reversalDate.Date < invoice.InvoiceDate.Date)
                    throw new InvalidOperationException("An AR invoice cannot be reversed before its original invoice date.");
                var hasReceipts = await _db.ArReceiptAllocations.AnyAsync(x => x.ArInvoiceId == invoiceId, token);
                var hasComponentSettlements = await _db.SettlementComponentAllocations.AnyAsync(x =>
                    x.CompanyId == companyId && x.SettlementKind == "AR" && x.InvoiceId == invoiceId, token);
                if (hasReceipts || hasComponentSettlements || invoice.Outstanding != invoice.Total)
                    throw new InvalidOperationException("An AR invoice cannot be reversed after any customer receipt or settlement-component allocation. Unwind the settlement through its own controlled workflow first.");
                var activeCreditNotes = await _db.ArCreditNotes.AnyAsync(x =>
                    x.CompanyId == companyId && x.ArInvoiceId == invoiceId &&
                    x.Status != "Cancelled" && x.Status != "Rejected", token);
                if (activeCreditNotes)
                    throw new InvalidOperationException("An AR invoice with a draft, approved or posted credit note cannot be reversed. Reject or reverse the credit-note workflow first.");
                var customer = await _db.Customers.FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Id == invoice.CustomerId, token)
                    ?? throw new InvalidOperationException("The AR invoice customer no longer belongs to this company.");
                if (customer.LinkedCompanyId.HasValue)
                    throw new InvalidOperationException("An intercompany AR invoice must be reversed through a coordinated group reversal workflow; a local-only reversal is blocked.");
                var original = await _db.JournalEntries.Include(x => x.Lines).FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Id == invoice.JournalEntryId.Value, token);
                if (original == null || original.Source != JournalSource.AR ||
                    original.Status != JournalStatus.Posted || original.ReversalOfId.HasValue ||
                    original.Reference != invoice.InvoiceNo ||
                    original.EntryDate.Date != invoice.InvoiceDate.Date ||
                    original.Lines.Count < 2 ||
                    original.Lines.Any(x => !string.Equals(x.Currency, invoice.Currency, StringComparison.OrdinalIgnoreCase) ||
                        x.ExchangeRate != invoice.ExchangeRate) ||
                    original.Lines.Sum(x => x.Debit) != invoice.Total ||
                    original.Lines.Sum(x => x.Credit) != invoice.Total ||
                    Math.Abs(original.Lines.Sum(x => x.Debit) - original.Lines.Sum(x => x.Credit)) > 0.005m)
                    throw new InvalidOperationException("AR invoice reversal requires its exact same-company balanced posted source journal, invoice amount, currency and exchange rate.");
                var actorId = userId ?? _db.CurrentUserId
                    ?? throw new InvalidOperationException("An authenticated actor is required to reverse an AR invoice.");
                await _gl.ReverseAsync(companyId, original.Id, reversalDate,
                    $"AR invoice {invoice.InvoiceNo} reversal: {reason.Trim()}", token, actorId);
                invoice.Status = InvoiceStatus.Cancelled;
                invoice.Outstanding = 0m;
                await _db.SaveChangesAsync(token);
                return invoice;
            }, ct);
        }

        public Task<ArReceipt> ReceiveAndAllocateAsync(Guid companyId, Guid customerId, DateTime receiptDate,
            string currency, decimal amount, PaymentMethod method, string? reference, Guid bankGlAccountId,
            Guid arControlAccountId, Dictionary<Guid, decimal> allocations, CancellationToken ct = default,
            IReadOnlyCollection<SettlementComponentInput>? componentAllocations = null)
        {
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                return await ReceiveAndAllocateCoreAsync(companyId, customerId, receiptDate, currency, amount,
                    method, reference, bankGlAccountId, arControlAccountId, allocations, token, componentAllocations);
            }, ct);
        }

        private async Task<ArReceipt> ReceiveAndAllocateCoreAsync(Guid companyId, Guid customerId, DateTime receiptDate,
            string currency, decimal amount, PaymentMethod method, string? reference, Guid bankGlAccountId,
            Guid arControlAccountId, Dictionary<Guid, decimal> allocations, CancellationToken ct,
            IReadOnlyCollection<SettlementComponentInput>? componentAllocations = null)
        {
            if (!Enum.IsDefined(typeof(PaymentMethod), method))
                throw new InvalidOperationException("A supported AR receipt method is required.");
            var normalisedCurrency = (currency ?? string.Empty).Trim().ToUpperInvariant();
            if (amount <= 0m || receiptDate == default || normalisedCurrency.Length != 3 ||
                normalisedCurrency.Any(ch => ch < 'A' || ch > 'Z') ||
                allocations == null || allocations.Count == 0 || allocations.Any(x => x.Key == Guid.Empty || x.Value <= 0m))
                throw new InvalidOperationException("An AR receipt requires a valid date, positive amount, ISO currency and positive allocation for at least one invoice.");
            currency = normalisedCurrency;
            var functionalCurrency = await _db.Companies.IgnoreQueryFilters().Where(x => x.Id == companyId && _db.CurrentCompanyId == companyId)
                .Select(x => x.FunctionalCurrency).SingleOrDefaultAsync(ct)
                ?? throw new InvalidOperationException("Company functional currency is not configured.");
            functionalCurrency = functionalCurrency.Trim().ToUpperInvariant();
            var foreignSettlement = currency != functionalCurrency;
            await _db.AcquireTransactionLockAsync(FxSettlementPosting.LockKey + companyId.ToString("N"), ct);
            decimal settlementRate;
            var settlementLines = new List<GlLineRequest>();
            decimal carryingTotal = 0m;
            if (allocations.Values.Sum() != amount)
                throw new InvalidOperationException("AR receipt amount must equal the total invoice allocations; unapplied customer cash is not supported.");

            var customer = await _db.Customers.FirstOrDefaultAsync(x => x.CompanyId == companyId && x.Id == customerId, ct)
                ?? throw new InvalidOperationException("Customer not found.");
            if (!customer.IsActive)
                throw new InvalidOperationException($"Customer {customer.Name} is inactive.");

            var bankAccounts = await _db.BankAccounts
                .Where(x => x.CompanyId == companyId && x.GlAccountId == bankGlAccountId)
                .OrderBy(x => x.Id).Take(2).ToListAsync(ct);
            if (bankAccounts.Count > 1)
                throw new InvalidOperationException("The selected bank GL account maps to more than one bank account; AR receipt origin is ambiguous.");
            Guid? bankAccountId = null;
            if (bankAccounts.Count == 1)
            {
                if (!string.Equals(bankAccounts[0].Currency, currency, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The selected bank account currency does not match the AR receipt currency.");
                bankAccountId = bankAccounts[0].Id;
            }

            // Lock every affected invoice in deterministic order so concurrent partial receipts
            // cannot consume the same remaining line/tax-component balance.
            foreach (var invoiceId in allocations.Keys.OrderBy(x => x))
                await _db.AcquireTransactionLockAsync($"ar-settlement:{companyId:N}:{invoiceId:N}", ct);

            var receiptNo = await GenerateNoAsync(companyId, "RCT", ct);
            var receipt = new ArReceipt
            {
                CompanyId = companyId,
                ReceiptNo = receiptNo,
                CustomerId = customerId,
                ReceiptDate = receiptDate,
                Currency = currency,
                Amount = amount,
                PaymentMethod = method,
                Reference = reference
            };

            foreach (var (invoiceId, appliedAmount) in allocations)
            {
                var invoice = await _db.ArInvoices.FirstOrDefaultAsync(i => i.Id == invoiceId && i.CompanyId == companyId, ct)
                    ?? throw new InvalidOperationException($"Invoice {invoiceId} not found.");
                if (invoice.CustomerId != customerId)
                    throw new InvalidOperationException($"Invoice {invoice.InvoiceNo} belongs to a different customer.");
                if (invoice.Status is not (InvoiceStatus.Posted or InvoiceStatus.Partial))
                    throw new InvalidOperationException($"Invoice {invoice.InvoiceNo} is not in a receivable posted state.");
                if (!invoice.JournalEntryId.HasValue)
                    throw new InvalidOperationException($"AR invoice {invoice.InvoiceNo} has no posted source journal and cannot receive settlement.");
                var sourceJournal = await _db.JournalEntries.FirstOrDefaultAsync(j =>
                    j.Id == invoice.JournalEntryId.Value && j.CompanyId == companyId, ct);
                if (sourceJournal == null || sourceJournal.Source != JournalSource.AR ||
                    sourceJournal.Status != JournalStatus.Posted || sourceJournal.ReversalOfId.HasValue ||
                    sourceJournal.Reference != invoice.InvoiceNo ||
                    sourceJournal.EntryDate.Date != invoice.InvoiceDate.Date)
                    throw new InvalidOperationException($"AR invoice {invoice.InvoiceNo} no longer has its exact posted, unreversed source journal.");
                if (!string.Equals(invoice.Currency, currency, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Invoice {invoice.InvoiceNo} currency does not match the AR receipt currency.");
                if (receiptDate.Date < invoice.InvoiceDate.Date)
                    throw new InvalidOperationException($"AR receipt date {receiptDate:yyyy-MM-dd} cannot precede invoice {invoice.InvoiceNo} dated {invoice.InvoiceDate:yyyy-MM-dd}.");
                if (appliedAmount <= 0m || appliedAmount > invoice.Outstanding)
                    throw new InvalidOperationException($"Allocation of {appliedAmount} exceeds outstanding {invoice.Outstanding} on invoice {invoice.InvoiceNo} or is not positive.");

                var controlLines = await _db.JournalLines.Where(l => l.JournalEntryId == sourceJournal.Id &&
                    l.GlAccountId == arControlAccountId && l.Debit == invoice.Total).ToListAsync(ct);
                if (controlLines.Count != 1 || !string.Equals(controlLines[0].Currency, currency, StringComparison.OrdinalIgnoreCase) ||
                    controlLines[0].ExchangeRate != invoice.ExchangeRate)
                    throw new InvalidOperationException("AR settlement requires the exact invoice control-account posting.");
                // Verify the functional carrying amount on the immutable invoice source journal
                // before either original-rate or revalued settlement releases it.
                FxSettlementPosting.ValidateOriginalSourceCarrying(
                    invoice.Total, invoice.ExchangeRate, controlLines[0].BaseDebit, invoice.InvoiceNo);
                // Outstanding already reflects approved credit-note applications. The FX
                // carrying calculation below uses this residual balance and its own
                // posted invoice-level revaluation allocations.
                var originalCarrying = JournalValidator.Round(appliedAmount * invoice.ExchangeRate);
                decimal carrying = originalCarrying;
                if (foreignSettlement)
                {
                    var revalued = await FxSettlementPosting.RevaluedCarryingAsync(_db, companyId, arControlAccountId,
                        invoice.Id, true, currency, functionalCurrency, receiptDate,
                        invoice.Outstanding, appliedAmount, ct);
                    if (revalued.HasValue)
                    {
    carrying = revalued.Value;
                    }
                    else
                        carrying = await FxSettlementPosting.OriginalCarryingAsync(_db, companyId,
                            arControlAccountId, invoice.Id, true, invoice.Outstanding,
                            appliedAmount, controlLines[0].BaseDebit, receiptDate, ct);
                }
                carryingTotal += carrying;
                settlementLines.Add(new GlLineRequest(arControlAccountId, 0m, appliedAmount, currency, invoice.ExchangeRate,
                    Narrative: $"AR settlement invoice {invoice.Id:N}"));
                var adjustment = carrying - originalCarrying;
                if (adjustment != 0m)
                {
                    var debit = adjustment < 0m;
                    settlementLines.Add(new GlLineRequest(arControlAccountId, debit ? Math.Abs(adjustment) : 0m,
                        debit ? 0m : Math.Abs(adjustment), functionalCurrency, 1m,
                        Narrative: $"Revalued AR settlement invoice {invoice.Id:N}"));
                }
                invoice.Outstanding -= appliedAmount;
                invoice.Status = invoice.Outstanding == 0 ? InvoiceStatus.Paid : InvoiceStatus.Partial;
                var parentAllocation = new ArReceiptAllocation { ArInvoiceId = invoiceId, AmountApplied = appliedAmount };
                receipt.Allocations.Add(parentAllocation);
                await AddSettlementComponentsAsync(companyId, invoice, parentAllocation.Id, appliedAmount, componentAllocations, ct);
            }

            // Validate source invoice journals, allocations and settlement components before
            // requiring market data, so missing FX quotes cannot mask invalid provenance.
            settlementRate = await FxSettlementPosting.RateAsync(
                _db, companyId, currency, functionalCurrency, receiptDate, ct);
            var cashBase = JournalValidator.Round(amount * settlementRate);
            var gain = cashBase - carryingTotal;
            settlementLines.Add(new GlLineRequest(bankGlAccountId, amount, 0m, currency, settlementRate,
                Narrative: "Cash/bank received"));
            if (gain != 0m)
            {
                var fxAccount = await FxSettlementPosting.AccountAsync(_db, companyId, gain > 0m, ct);
                settlementLines.Add(new GlLineRequest(fxAccount, gain < 0m ? -gain : 0m,
                    gain > 0m ? gain : 0m, functionalCurrency, 1m, Narrative: "Realised FX gain/loss"));
            }
            var je = await _gl.PostAsync(companyId, receiptDate, JournalSource.AR, $"Receipt {receiptNo}", receiptNo, settlementLines, ct);

            receipt.JournalEntryId = je.Id;
            receipt.BankAccountId = bankAccountId;
            _db.ArReceipts.Add(receipt);
            if (bankAccountId.HasValue)
            {
                _db.BankTransactions.Add(new BankTransaction
                {
                    CompanyId = companyId,
                    BankAccountId = bankAccountId.Value,
                    TransactionDate = receiptDate,
                    Description = $"AR receipt {receiptNo}",
                    Debit = 0m,
                    Credit = amount,
                    Reference = string.IsNullOrWhiteSpace(reference) ? receiptNo : reference.Trim(),
                    IsReconciled = false,
                    JournalEntryId = je.Id
                });
            }
            await _db.SaveChangesAsync(ct);
            return receipt;
        }

        /// <summary>Historical ageing reconstructed from posted AR invoices and dated, journal-backed receipt allocations in functional currency.</summary>
        public async Task<List<(Guid CustomerId, string CustomerName, decimal Current, decimal Days30, decimal Days60, decimal Days90Plus, decimal Total)>>
            GetAgeingAsync(Guid companyId, DateTime asOfDate, CancellationToken ct = default)
        {
            var endExclusive = ReportingDates.EndExclusive(asOfDate);
            var invoiceCandidates = await _db.ArInvoices.IgnoreQueryFilters().Include(x => x.Customer)
                .Where(x => x.CompanyId == companyId && x.InvoiceDate < endExclusive &&
                    (x.Status == InvoiceStatus.Posted || x.Status == InvoiceStatus.Partial ||
                     x.Status == InvoiceStatus.Paid ||
                     (x.Status == InvoiceStatus.Cancelled && x.JournalEntryId.HasValue)))
                .ToListAsync(ct);
            if (invoiceCandidates.Any(x => !x.JournalEntryId.HasValue))
            {
                var unjournaledInvoice = invoiceCandidates.First(x => !x.JournalEntryId.HasValue);
                throw new InvalidOperationException($"AR ageing is blocked by invoice {unjournaledInvoice.InvoiceNo} without a source journal.");
            }
            if (invoiceCandidates.Count == 0)
                return new List<(Guid, string, decimal, decimal, decimal, decimal, decimal)>();
            var candidateJournalIds = invoiceCandidates.Select(x => x.JournalEntryId!.Value).Distinct().ToArray();
            var invoiceJournals = await _db.JournalEntries.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.CompanyId == companyId && candidateJournalIds.Contains(x.Id))
                .Select(x => new { x.Id, x.Status, x.EntryDate, x.Source, x.Reference, x.ReversalOfId })
                .ToListAsync(ct);
            var invoiceJournalById = invoiceJournals.ToDictionary(x => x.Id);
            var reversedInvoiceJournalIds = invoiceJournals
                .Where(x => x.Status == JournalStatus.Reversed).Select(x => x.Id).ToArray();
            var reversedInvoiceJournals = await _db.JournalEntries.IgnoreQueryFilters().AsNoTracking()
                .Include(x => x.Lines)
                .Where(x => x.CompanyId == companyId && reversedInvoiceJournalIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, ct);
            var invoiceReversals = await _db.JournalEntries.IgnoreQueryFilters().AsNoTracking()
                .Include(x => x.Lines)
                .Where(x => x.CompanyId == companyId && x.ReversalOfId.HasValue &&
                    candidateJournalIds.Contains(x.ReversalOfId.Value))
                .ToListAsync(ct);
            var invoiceReversalsByOriginal = invoiceReversals.GroupBy(x => x.ReversalOfId!.Value)
                .ToDictionary(x => x.Key, x => x.ToList());
            if (invoiceReversalsByOriginal.Any(x => x.Value.Count != 1))
                throw new InvalidOperationException("AR ageing is blocked by duplicate invoice reversal journals.");
            var invoices = new List<ArInvoice>();
            foreach (var invoice in invoiceCandidates)
            {
                if (!invoiceJournalById.TryGetValue(invoice.JournalEntryId!.Value, out var sourceJournal))
                    throw new InvalidOperationException("AR ageing requires every invoice to have a same-company source journal.");
                if (sourceJournal.EntryDate >= endExclusive)
                    continue; // The invoice was not posted at the requested historical date.
                if (sourceJournal.Source != JournalSource.AR || sourceJournal.ReversalOfId.HasValue ||
                    sourceJournal.Reference != invoice.InvoiceNo ||
                    sourceJournal.EntryDate.Date != invoice.InvoiceDate.Date)
                    throw new InvalidOperationException("AR ageing requires the exact same-company AR source journal, invoice reference and invoice date.");
                if (sourceJournal.Status == JournalStatus.Reversed)
                {
                    if (!invoiceReversalsByOriginal.TryGetValue(sourceJournal.Id, out var reversalRows) ||
                        reversalRows[0].Status != JournalStatus.Posted ||
                        reversalRows[0].Source != JournalSource.AR ||
                        reversalRows[0].ReversalOfId != sourceJournal.Id ||
                        reversalRows[0].Reference != sourceJournal.Reference ||
                        reversalRows[0].EntryDate < sourceJournal.EntryDate ||
                        !reversedInvoiceJournals.TryGetValue(sourceJournal.Id, out var reversedInvoiceJournal) ||
                        !ReconciliationService.JournalReversesExactly(reversedInvoiceJournal, reversalRows[0]))
                        throw new InvalidOperationException("A reversed AR invoice requires its exact same-company posted reversal journal.");
                    if (reversalRows[0].EntryDate < endExclusive)
                        continue; // The receivable had already been reversed at the reporting date.
                }
                else if (sourceJournal.Status != JournalStatus.Posted ||
                    invoiceReversalsByOriginal.ContainsKey(sourceJournal.Id) ||
                    invoice.Status == InvoiceStatus.Cancelled)
                    throw new InvalidOperationException("AR ageing requires a posted invoice journal with no inconsistent reversal history.");
                invoices.Add(invoice);
            }
            if (invoices.Count == 0)
                return new List<(Guid, string, decimal, decimal, decimal, decimal, decimal)>();
            var invoiceIds = invoices.Select(x => x.Id).ToArray();
            var rawAllocationRows = await (
                from allocation in _db.ArReceiptAllocations.IgnoreQueryFilters()
                join receipt in _db.ArReceipts.IgnoreQueryFilters() on allocation.ArReceiptId equals receipt.Id
                join journal in _db.JournalEntries.IgnoreQueryFilters() on receipt.JournalEntryId equals (Guid?)journal.Id
                where receipt.CompanyId == companyId && receipt.JournalEntryId.HasValue &&
                    journal.CompanyId == companyId && invoiceIds.Contains(allocation.ArInvoiceId)
                select new
                {
                    allocation.ArInvoiceId, receipt.ReceiptDate, receipt.ReceiptNo,
                    JournalId = journal.Id, journal.EntryDate, JournalStatus = journal.Status,
                    JournalSource = journal.Source, JournalReference = journal.Reference,
                    JournalReversalOfId = journal.ReversalOfId, allocation.AmountApplied
                }
            ).ToListAsync(ct);
            var allocationCounts = await _db.ArReceiptAllocations.IgnoreQueryFilters()
                .Where(x => invoiceIds.Contains(x.ArInvoiceId)).GroupBy(x => x.ArInvoiceId)
                .Select(group => new { InvoiceId = group.Key, Count = group.Count() }).ToListAsync(ct);
            if (allocationCounts.Any(x => rawAllocationRows.Count(row => row.ArInvoiceId == x.InvoiceId) != x.Count))
                throw new InvalidOperationException("AR ageing is blocked by receipt allocations without valid same-company receipt journals.");
            var receiptJournalIds = rawAllocationRows.Select(x => x.JournalId).Distinct().ToArray();
            var reversedReceiptJournalIds = rawAllocationRows
                .Where(x => x.JournalStatus == JournalStatus.Reversed).Select(x => x.JournalId).Distinct().ToArray();
            var reversedReceiptJournals = await _db.JournalEntries.IgnoreQueryFilters().AsNoTracking()
                .Include(x => x.Lines)
                .Where(x => x.CompanyId == companyId && reversedReceiptJournalIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, ct);
            var receiptReversals = await _db.JournalEntries.IgnoreQueryFilters().AsNoTracking()
                .Include(x => x.Lines)
                .Where(x => x.CompanyId == companyId && x.ReversalOfId.HasValue &&
                    receiptJournalIds.Contains(x.ReversalOfId.Value))
                .ToListAsync(ct);
            var receiptReversalsByOriginal = receiptReversals.GroupBy(x => x.ReversalOfId!.Value)
                .ToDictionary(x => x.Key, x => x.ToList());
            if (receiptReversalsByOriginal.Any(x => x.Value.Count != 1) ||
                rawAllocationRows.Any(x =>
                    x.JournalSource != JournalSource.AR || x.JournalReference != x.ReceiptNo ||
                    x.JournalReversalOfId.HasValue || x.EntryDate.Date != x.ReceiptDate.Date ||
                    (x.JournalStatus != JournalStatus.Posted && x.JournalStatus != JournalStatus.Reversed) ||
                    (x.JournalStatus == JournalStatus.Reversed &&
                        (!receiptReversalsByOriginal.TryGetValue(x.JournalId, out var reversal) ||
                         reversal[0].Status != JournalStatus.Posted ||
                         reversal[0].Source != JournalSource.AR ||
                         reversal[0].ReversalOfId != x.JournalId ||
                         reversal[0].Reference != x.ReceiptNo ||
                         reversal[0].EntryDate < x.EntryDate ||
                          !reversedReceiptJournals.TryGetValue(x.JournalId, out var reversedReceiptJournal) ||
                          !ReconciliationService.JournalReversesExactly(reversedReceiptJournal, reversal[0]))) ||
                    (x.JournalStatus == JournalStatus.Posted && receiptReversalsByOriginal.ContainsKey(x.JournalId))))
                throw new InvalidOperationException("AR ageing is blocked by receipt allocations with an invalid or incomplete receipt-reversal journal history.");
            var allocationRows = rawAllocationRows.Select(x => new
            {
                x.ArInvoiceId, x.ReceiptDate, x.EntryDate, x.AmountApplied, x.JournalStatus,
                ReversalEntryDate = receiptReversalsByOriginal.TryGetValue(x.JournalId, out var reversal)
                    ? (DateTime?)reversal[0].EntryDate : null
            }).ToList();
            var rawCreditNoteRows = await (
                from creditNote in _db.ArCreditNotes.IgnoreQueryFilters()
                join journal in _db.JournalEntries.IgnoreQueryFilters() on creditNote.JournalEntryId equals (Guid?)journal.Id
                where creditNote.CompanyId == companyId && invoiceIds.Contains(creditNote.ArInvoiceId) &&
                    creditNote.Status == "Posted" && creditNote.JournalEntryId.HasValue &&
                    journal.CompanyId == companyId
                select new
                {
                    creditNote.Id, creditNote.ArInvoiceId, creditNote.Amount, creditNote.CreditNoteNo,
                    JournalId = journal.Id, journal.EntryDate, JournalStatus = journal.Status,
                    JournalSource = journal.Source, JournalReference = journal.Reference,
                    JournalReversalOfId = journal.ReversalOfId
                }
            ).ToListAsync(ct);
            var creditNoteCounts = await _db.ArCreditNotes.IgnoreQueryFilters()
                .Where(x => x.CompanyId == companyId && invoiceIds.Contains(x.ArInvoiceId) && x.Status == "Posted")
                .GroupBy(x => x.ArInvoiceId).Select(group => new { InvoiceId = group.Key, Count = group.Count() })
                .ToListAsync(ct);
            if (creditNoteCounts.Any(x => rawCreditNoteRows.Count(row => row.ArInvoiceId == x.InvoiceId) != x.Count))
                throw new InvalidOperationException("Posted AR credit notes without valid same-company source journals prevent historical ageing.");
            var creditNoteJournalIds = rawCreditNoteRows.Select(x => x.JournalId).Distinct().ToArray();
            var reversedCreditNoteJournalIds = rawCreditNoteRows
                .Where(x => x.JournalStatus == JournalStatus.Reversed).Select(x => x.JournalId).Distinct().ToArray();
            var reversedCreditNoteJournals = await _db.JournalEntries.IgnoreQueryFilters().AsNoTracking()
                .Include(x => x.Lines)
                .Where(x => x.CompanyId == companyId && reversedCreditNoteJournalIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, ct);
            var creditNoteReversals = await _db.JournalEntries.IgnoreQueryFilters().AsNoTracking()
                .Include(x => x.Lines)
                .Where(x => x.CompanyId == companyId && x.ReversalOfId.HasValue &&
                    creditNoteJournalIds.Contains(x.ReversalOfId.Value))
                .ToListAsync(ct);
            var creditNoteReversalsByOriginal = creditNoteReversals.GroupBy(x => x.ReversalOfId!.Value)
                .ToDictionary(x => x.Key, x => x.ToList());
            if (creditNoteReversalsByOriginal.Any(x => x.Value.Count != 1) ||
                rawCreditNoteRows.Any(x =>
                    x.JournalSource != JournalSource.AR || x.JournalReference != x.CreditNoteNo ||
                    x.JournalReversalOfId.HasValue ||
                    (x.JournalStatus != JournalStatus.Posted && x.JournalStatus != JournalStatus.Reversed) ||
                    (x.JournalStatus == JournalStatus.Reversed &&
                        (!creditNoteReversalsByOriginal.TryGetValue(x.JournalId, out var reversal) ||
                         reversal[0].Status != JournalStatus.Posted ||
                         reversal[0].Source != JournalSource.AR ||
                         reversal[0].ReversalOfId != x.JournalId ||
                         reversal[0].Reference != x.CreditNoteNo ||
                         reversal[0].EntryDate < x.EntryDate ||
                          !reversedCreditNoteJournals.TryGetValue(x.JournalId, out var reversedCreditNoteJournal) ||
                          !ReconciliationService.JournalReversesExactly(reversedCreditNoteJournal, reversal[0]))) ||
                    (x.JournalStatus == JournalStatus.Posted && creditNoteReversalsByOriginal.ContainsKey(x.JournalId))))
                throw new InvalidOperationException("AR ageing is blocked by credit notes with an invalid or incomplete source-journal reversal history.");
            var creditNoteRows = rawCreditNoteRows.Select(x => new
            {
                x.Id, x.ArInvoiceId, x.Amount, x.EntryDate, x.JournalStatus,
                ReversalEntryDate = creditNoteReversalsByOriginal.TryGetValue(x.JournalId, out var reversal)
                    ? (DateTime?)reversal[0].EntryDate : null
            }).ToList();
            var fxRates = await _db.ExchangeRates.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.CompanyId == companyId && x.RateDate < endExclusive && x.Rate > 0m)
                .ToListAsync(ct);
            var companyCurrency = await _db.Companies.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.Id == companyId).Select(x => x.FunctionalCurrency).SingleAsync(ct);
            var customerTotals = new Dictionary<Guid, (string Name, decimal Current, decimal Days30, decimal Days60, decimal Days90)>();
            foreach (var invoice in invoices)
            {
                var allocations = allocationRows.Where(x => x.ArInvoiceId == invoice.Id).ToArray();
                var credits = creditNoteRows.Where(x => x.ArInvoiceId == invoice.Id).ToArray();
                var appliedNow = allocations.Where(x => x.JournalStatus == JournalStatus.Posted)
                    .Sum(x => x.AmountApplied);
                var creditedNow = credits.Where(x => x.JournalStatus == JournalStatus.Posted)
                    .Sum(x => x.Amount);
                if (allocations.Any(x => x.AmountApplied < 0m) || credits.Any(x => x.Amount < 0m) ||
                    invoice.Total < 0m || appliedNow + creditedNow > invoice.Total ||
                    (invoice.Status == InvoiceStatus.Cancelled
                        ? invoice.Outstanding != 0m
                        : Math.Abs(invoice.Outstanding - Math.Max(0m, invoice.Total - appliedNow - creditedNow)) > 0.01m))
                    throw new InvalidOperationException($"AR invoice {invoice.InvoiceNo} does not reconcile to its posted receipt-allocation and credit-note history.");
                var appliedAtDate = allocations.Where(x => x.ReceiptDate < endExclusive && x.EntryDate < endExclusive &&
                    (!x.ReversalEntryDate.HasValue || x.ReversalEntryDate.Value >= endExclusive))
                    .Sum(x => x.AmountApplied);
                var creditedAtDate = credits.Where(x => x.EntryDate < endExclusive &&
                    (!x.ReversalEntryDate.HasValue || x.ReversalEntryDate.Value >= endExclusive))
                    .Sum(x => x.Amount);
                var outstandingAtDate = Math.Max(0m, invoice.Total - appliedAtDate - creditedAtDate);
                if (outstandingAtDate <= 0m) continue;
                var from = invoice.Currency.Trim().ToUpperInvariant();
                var to = companyCurrency.Trim().ToUpperInvariant();
                decimal rate;
                if (from == to) rate = 1m;
                else
                {
                    var direct = fxRates.Where(x => x.FromCurrency.Equals(from, StringComparison.OrdinalIgnoreCase) &&
                        x.ToCurrency.Equals(to, StringComparison.OrdinalIgnoreCase));
                    var inverse = fxRates.Where(x => x.FromCurrency.Equals(to, StringComparison.OrdinalIgnoreCase) &&
                        x.ToCurrency.Equals(from, StringComparison.OrdinalIgnoreCase));
                    var selected = ExchangeRateResolver.SelectEffectiveRate(direct, inverse, asOfDate.Date);
                    if (selected == null)
                        throw new InvalidOperationException($"AR invoice {invoice.InvoiceNo} has no effective {from}/{to} closing rate for historical ageing.");
                    rate = selected.IsInverse ? 1m / selected.Rate.Rate : selected.Rate.Rate;
                }
                var functionalOutstanding = Math.Round(outstandingAtDate * rate, 2, MidpointRounding.ToEven);
                var daysOverdue = (asOfDate.Date - invoice.DueDate.Date).Days;
                var name = invoice.Customer?.Name ?? "Unknown";
                var current = customerTotals.GetValueOrDefault(invoice.CustomerId,
                    (Name: name, Current: 0m, Days30: 0m, Days60: 0m, Days90: 0m));
                if (daysOverdue <= 0) current.Current += functionalOutstanding;
                else if (daysOverdue <= 30) current.Days30 += functionalOutstanding;
                else if (daysOverdue <= 60) current.Days60 += functionalOutstanding;
                else current.Days90 += functionalOutstanding;
                customerTotals[invoice.CustomerId] = current;
            }
            return customerTotals.Select(x =>
                (x.Key, x.Value.Name, x.Value.Current, x.Value.Days30, x.Value.Days60,
                    x.Value.Days90, x.Value.Current + x.Value.Days30 + x.Value.Days60 + x.Value.Days90)).ToList();
        }


        private async Task AddSettlementComponentsAsync(Guid companyId, ArInvoice invoice, Guid allocationId,
            decimal appliedAmount, IReadOnlyCollection<SettlementComponentInput>? requested, CancellationToken ct)
        {
            var invoiceLines = await _db.ArInvoiceLines.Where(x => x.ArInvoiceId == invoice.Id).ToListAsync(ct);
            var taxComponents = await _db.InvoiceTaxComponents.Where(x => x.CompanyId == companyId &&
                x.InvoiceKind == "AR" && x.InvoiceId == invoice.Id).ToListAsync(ct);
            var details = requested?.Where(x => x.InvoiceId == invoice.Id).ToList();
            if (details == null || details.Count == 0)
            {
                if (invoice.VatAmount != 0m)
                    throw new InvalidOperationException("VAT-bearing AR receipts require explicit settlement allocations to invoice lines and their tax components.");
                if (appliedAmount < invoice.Total && invoiceLines.Count > 1)
                    throw new InvalidOperationException("A partial AR settlement across multiple dimensions requires explicit settlement component allocations.");
                if (invoiceLines.Count == 0 || invoiceLines.Sum(x => x.LineSubtotal) != invoice.Total)
                    throw new InvalidOperationException("Tax-free AR invoice lines must reconcile to the invoice total before automatic settlement allocation.");
                details = invoiceLines.Select(x => new SettlementComponentInput(invoice.Id, x.Id, null,
                    appliedAmount == invoice.Total ? x.LineSubtotal : appliedAmount)).ToList();
            }
            if (details.Any(x => x.AmountApplied <= 0m || x.InvoiceLineId.HasValue == x.TaxComponentId.HasValue) ||
                details.Sum(x => x.AmountApplied) != appliedAmount ||
                details.Select(x => (x.InvoiceLineId, x.TaxComponentId)).Distinct().Count() != details.Count)
                throw new InvalidOperationException("AR settlement component allocations must be positive, unique and sum exactly to the invoice settlement amount.");

            foreach (var detail in details)
            {
                if (detail.InvoiceLineId is Guid invoiceLineId)
                {
                    var sourceLine = invoiceLines.SingleOrDefault(x => x.Id == invoiceLineId)
                        ?? throw new InvalidOperationException("An AR settlement line must belong to the allocated invoice.");
                    var prior = await _db.SettlementComponentAllocations.Where(x => x.CompanyId == companyId &&
                        x.SettlementKind == "AR" && x.InvoiceLineId == sourceLine.Id).SumAsync(x => (decimal?)x.AmountApplied, ct) ?? 0m;
                    if (prior + details.Where(x => x.InvoiceLineId == sourceLine.Id).Sum(x => x.AmountApplied) > sourceLine.LineSubtotal)
                        throw new InvalidOperationException("AR settlements cannot allocate more than the invoice-line revenue amount.");
                }
                else
                {
                    var taxComponentId = detail.TaxComponentId
                        ?? throw new InvalidOperationException("An AR settlement tax component identifier is required.");
                    var tax = taxComponents.SingleOrDefault(x => x.Id == taxComponentId)
                        ?? throw new InvalidOperationException("An AR settlement tax component must belong to the allocated invoice.");
                    if (tax.TaxType != TaxType.VAT)
                        throw new InvalidOperationException("Only VAT tax components can be settled through an AR customer receipt.");
                    var prior = await _db.SettlementComponentAllocations.Where(x => x.CompanyId == companyId &&
                        x.SettlementKind == "AR" && x.TaxComponentId == tax.Id).SumAsync(x => (decimal?)x.AmountApplied, ct) ?? 0m;
                    if (prior + details.Where(x => x.TaxComponentId == tax.Id).Sum(x => x.AmountApplied) > tax.Amount)
                        throw new InvalidOperationException("AR settlements cannot allocate more than the posted VAT component amount.");
                }
                _db.SettlementComponentAllocations.Add(new SettlementComponentAllocation
                {
                    CompanyId = companyId, SettlementKind = "AR", SettlementAllocationId = allocationId,
                    InvoiceId = invoice.Id,
                    ComponentKind = detail.InvoiceLineId.HasValue ? SettlementComponentKind.InvoiceLine : SettlementComponentKind.TaxComponent,
                    InvoiceLineId = detail.InvoiceLineId, TaxComponentId = detail.TaxComponentId,
                    AmountApplied = detail.AmountApplied
                });
            }
        }

        private async Task<string> GenerateNoAsync(Guid companyId, string prefix, CancellationToken ct)
        {
            var yearPrefix = $"{prefix}-{DateTime.UtcNow:yyyy}-";
            // Serialise concurrent number generation (the lock lasts until the request's transaction ends).
            await _db.TryAcquireTransactionLockAsync($"docno:{companyId:N}:{yearPrefix}", ct);
            var count = prefix == "INV"
                ? await _db.ArInvoices.IgnoreQueryFilters().CountAsync(i => i.CompanyId == companyId && i.InvoiceNo.StartsWith(yearPrefix), ct)
                : await _db.ArReceipts.IgnoreQueryFilters().CountAsync(r => r.CompanyId == companyId && r.ReceiptNo.StartsWith(yearPrefix), ct);
            return $"{yearPrefix}{(count + 1):D5}";
        }
    }
}
