using ApexERP.Infrastructure.Data;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services
{
    public partial class ApService
    {
        public Task<List<ApSupplierCreditNote>> CreateSupplierCreditNotesFromReturnAsync(
            Guid companyId, Guid supplierReturnId, DateTime creditNoteDate, CancellationToken ct = default)
        {
            if (creditNoteDate == default)
                throw new InvalidOperationException("A supplier credit-note date is required.");

            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                var supplierReturn = await _db.SupplierReturns.Include(x => x.Lines)
                    .FirstOrDefaultAsync(x => x.CompanyId == companyId && x.Id == supplierReturnId, token)
                    ?? throw new InvalidOperationException("Supplier return not found.");
                await _db.AcquireTransactionLockAsync("purchase-order:" + companyId.ToString("N") + ":" +
                    supplierReturn.PurchaseOrderId.ToString("N"), token);
                await _db.AcquireTransactionLockAsync("supplier-credit-return:" + companyId.ToString("N") + ":" +
                    supplierReturnId.ToString("N"), token);
                await _db.Entry(supplierReturn).ReloadAsync(token);
                await EnsureSupplierCreditPeriodOpenAsync(companyId, creditNoteDate, token);
                if (supplierReturn.Status != "Posted")
                    throw new InvalidOperationException("Only a posted supplier return can create an AP supplier credit note.");
                var sourceReceipt = await _db.GoodsReceipts.Include(x => x.Lines).FirstOrDefaultAsync(x =>
                    x.Id == supplierReturn.GoodsReceiptId && x.CompanyId == companyId &&
                    x.PurchaseOrderId == supplierReturn.PurchaseOrderId, token)
                    ?? throw new InvalidOperationException("The supplier return's exact source goods receipt is missing or belongs to another purchase order.");
                var sourcePurchaseOrder = await _db.PurchaseOrders.Include(x => x.Lines).FirstOrDefaultAsync(x =>
                    x.Id == supplierReturn.PurchaseOrderId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("The supplier return's source purchase order is missing.");
                if (creditNoteDate.Date < supplierReturn.ReturnDate.Date)
                    throw new InvalidOperationException("A supplier credit note cannot be backdated before its supplier return.");

                var returnedLines = supplierReturn.Lines.Where(x => x.ApInvoiceLineId.HasValue).ToList();
                if (returnedLines.Count == 0)
                    throw new InvalidOperationException("This supplier return contains no invoiced goods requiring an AP credit note.");
                await EnsurePostedSourceGrnEvidenceAsync(companyId, supplierReturn,
                    returnedLines.Select(x => x.Id).ToArray(), token);
                var sourceLineIds = returnedLines.Select(x => x.ApInvoiceLineId!.Value).Distinct().ToArray();
                var sourceLines = await _db.ApInvoiceLines.Where(x => sourceLineIds.Contains(x.Id)).ToListAsync(token);
                if (sourceLines.Count != sourceLineIds.Length)
                    throw new InvalidOperationException("A supplier return references a missing AP invoice line.");
                var invoiceIds = sourceLines.Select(x => x.ApInvoiceId).Distinct().ToArray();
                var invoices = await _db.ApInvoices.Where(x => x.CompanyId == companyId && invoiceIds.Contains(x.Id)).ToListAsync(token);
                if (invoices.Count != invoiceIds.Length)
                    throw new InvalidOperationException("A returned AP invoice line must belong to an invoice in this company.");
                var invoiceById = invoices.ToDictionary(x => x.Id);
                var lineById = sourceLines.ToDictionary(x => x.Id);
                var allPriorNotes = await _db.ApSupplierCreditNotes.Include(x => x.Lines)
                    .Where(x => x.CompanyId == companyId && invoiceIds.Contains(x.ApInvoiceId)).ToListAsync(token);
                if (allPriorNotes.Any(x => x.SupplierReturnId == supplierReturnId &&
                    x.Status != ApSupplierCreditNoteStatus.Reversed))
                    throw new InvalidOperationException("An active supplier credit note already exists for this return and source invoice.");
                // A replacement must not overlap the historical life of a reversed
                // credit for the same return, even when the current balance is clear.
                if (allPriorNotes.Any(x => x.SupplierReturnId == supplierReturnId &&
                    x.Status == ApSupplierCreditNoteStatus.Reversed &&
                    (!x.ReversedAtUtc.HasValue || creditNoteDate.Date < x.ReversedAtUtc.Value.Date)))
                    throw new InvalidOperationException("A replacement credit note cannot precede the reversal of an earlier credit for this return.");
                var priorNotes = allPriorNotes.Where(x => x.Status != ApSupplierCreditNoteStatus.Reversed).ToList();
                var taxComponents = await _db.InvoiceTaxComponents.Where(x => x.CompanyId == companyId &&
                    x.InvoiceKind == "AP" && invoiceIds.Contains(x.InvoiceId)).ToListAsync(token);
                var journalIds = invoices.Where(x => x.JournalEntryId.HasValue).Select(x => x.JournalEntryId!.Value).ToArray();
                var journals = await _db.JournalEntries.Include(x => x.Lines)
                    .Where(x => x.CompanyId == companyId && journalIds.Contains(x.Id)).ToListAsync(token);
                var journalById = journals.ToDictionary(x => x.Id);
                var poLines = await _db.PurchaseOrderLines.Where(x => x.PurchaseOrderId == supplierReturn.PurchaseOrderId).ToListAsync(token);
                var poLineById = poLines.ToDictionary(x => x.Id);
                var created = new List<ApSupplierCreditNote>();
                var functionalCurrency = await _db.Companies.IgnoreQueryFilters()
                    .Where(x => x.Id == companyId && _db.CurrentCompanyId == companyId)
                    .Select(x => x.FunctionalCurrency ?? x.BaseCurrency)
                    .SingleOrDefaultAsync(token);
                if (string.IsNullOrWhiteSpace(functionalCurrency))
                    throw new InvalidOperationException("The company's functional currency is required to recognise a supplier credit note.");

                foreach (var invoiceGroup in returnedLines.GroupBy(x => lineById[x.ApInvoiceLineId!.Value].ApInvoiceId))
                {
                    var invoice = invoiceById[invoiceGroup.Key];
                    // A supplier credit note is a new foreign-currency transaction on its
                    // own credit-note date; it must not inherit the source invoice's historic rate.
                    var creditNoteRate = await FxSettlementPosting.RateAsync(
                        _db, companyId, invoice.Currency, functionalCurrency, creditNoteDate, token);
                    if (invoice.Status is not (InvoiceStatus.Posted or InvoiceStatus.Partial or InvoiceStatus.Paid) ||
                        !invoice.JournalEntryId.HasValue || !journalById.TryGetValue(invoice.JournalEntryId.Value, out var sourceJournal) ||
                        sourceJournal.Status != JournalStatus.Posted)
                        throw new InvalidOperationException("A supplier credit requires an unreversed, posted source AP invoice.");
                    var sourceSupplier = await _db.Suppliers.FirstOrDefaultAsync(x =>
                        x.Id == invoice.SupplierId && x.CompanyId == companyId, token);
                    if (invoice.PurchaseOrderId != sourcePurchaseOrder.Id ||
                        invoice.ProjectId != sourcePurchaseOrder.ProjectId ||
                        invoice.FundCentreId != sourcePurchaseOrder.FundCentreId ||
                        invoice.GrantId != sourcePurchaseOrder.GrantId || sourceSupplier == null ||
                        sourceSupplier.ProcurementVendorId != sourcePurchaseOrder.VendorId ||
                        !await _db.Vendors.AnyAsync(x => x.Id == sourcePurchaseOrder.VendorId && x.CompanyId == companyId, token))
                        throw new InvalidOperationException("The source AP invoice must link to the exact supplier-return purchase order, and its AP supplier must have an explicit, same-company procurement vendor crosswalk to that PO vendor.");
                    if (sourceJournal.Source != JournalSource.AP || sourceJournal.ReversalOfId.HasValue ||
                        sourceJournal.Reference != invoice.InvoiceNo ||
                        await _db.JournalEntries.AnyAsync(x => x.CompanyId == companyId &&
                            x.ReversalOfId == sourceJournal.Id && x.Status == JournalStatus.Posted, token))
                        throw new InvalidOperationException("The source AP invoice journal must be the exact, unreversed AP journal for this invoice.");
                    if (creditNoteDate.Date < invoice.InvoiceDate.Date || invoice.Subtotal <= 0m ||
                        invoice.PurchaseOrderId != supplierReturn.PurchaseOrderId)
                        throw new InvalidOperationException("The credit-note date, source invoice subtotal and source purchase order must agree with the posted supplier return.");
                    var apControlLine = sourceJournal.Lines.SingleOrDefault(x =>
                        x.Narrative == "AP: " + invoice.InvoiceNo && x.Credit > 0m)
                        ?? throw new InvalidOperationException("The source AP control journal line cannot be identified.");
                    var expectedPayable = invoice.Total - invoice.WhtAmount;
                    var sourceVatDebit = sourceJournal.Lines.Where(x =>
                        x.Narrative == "VAT input" && x.Debit > 0m).Sum(x => x.Debit);
                    var sourceWhtCredit = sourceJournal.Lines.Where(x =>
                        x.Narrative == "WHT withheld, payable to ZIMRA" && x.Credit > 0m).Sum(x => x.Credit);
                    // A below-GRNI AP invoice can contain a credit-side purchase-price
                    // variance. That variance increases both gross journal sides without
                    // changing the invoice or supplier payable amount.
                    var sourceInvoiceLines = await _db.ApInvoiceLines.Where(x =>
                        x.ApInvoiceId == invoice.Id).ToListAsync(token);
                    if (sourceInvoiceLines.Count == 0)
                        throw new InvalidOperationException("The source AP invoice has no persisted invoice lines.");
                    var expectedVarianceByPoLine = new Dictionary<Guid, decimal>();
                    if (invoice.PurchaseOrderId.HasValue)
                    {
                        foreach (var group in sourceInvoiceLines.GroupBy(x => x.PurchaseOrderLineId))
                        {
                            if (!group.Key.HasValue || !poLineById.TryGetValue(group.Key.Value, out var sourcePoLine))
                                throw new InvalidOperationException("Every source PO invoice line must retain its exact purchase-order line for credit-note reconciliation.");
                            expectedVarianceByPoLine[group.Key.Value] = decimal.Round(
                                group.Sum(x => x.LineSubtotal) -
                                group.Sum(x => x.Quantity) * sourcePoLine.UnitCost, 6,
                                MidpointRounding.AwayFromZero);
                        }
                    }
                    var varianceJournalLines = sourceJournal.Lines.Where(x =>
                        x.Narrative != null && x.Narrative.StartsWith(
                            "Purchase price variance for purchase-order line ", StringComparison.Ordinal)).ToList();
                    var varianceByPoLine = new Dictionary<Guid, (decimal Debit, decimal Credit)>();
                    foreach (var group in varianceJournalLines.GroupBy(x =>
                        x.Narrative!["Purchase price variance for purchase-order line ".Length..]))
                    {
                        if (!Guid.TryParseExact(group.Key, "N", out var poLineId) ||
                            !expectedVarianceByPoLine.TryGetValue(poLineId, out var expectedVariance))
                            throw new InvalidOperationException("The source AP journal contains a purchase-price variance for an unrelated PO line.");
                        varianceByPoLine[poLineId] = (group.Sum(x => x.Debit), group.Sum(x => x.Credit));
                        if (Math.Abs(varianceByPoLine[poLineId].Debit - Math.Max(0m, expectedVariance)) > 0.01m ||
                            Math.Abs(varianceByPoLine[poLineId].Credit - Math.Max(0m, -expectedVariance)) > 0.01m)
                            throw new InvalidOperationException("The source AP journal purchase-price variance does not reconcile to its exact PO invoice lines.");
                    }
                    if (expectedVarianceByPoLine.Any(pair =>
                        Math.Abs(pair.Value) > 0.0001m && !varianceByPoLine.ContainsKey(pair.Key)))
                        throw new InvalidOperationException("The source AP journal is missing a purchase-price variance for an exact PO invoice line.");
                    var sourceNegativePriceVarianceCredit = expectedVarianceByPoLine.Values
                        .Where(x => x < 0m).Sum(x => -x);
                    var expectedJournalGross = invoice.Total + sourceNegativePriceVarianceCredit;
                    if (sourceJournal.Lines.Count < 2 ||
                        sourceJournal.Lines.Any(x => x.Debit < 0m || x.Credit < 0m ||
                            (x.Debit > 0m && x.Credit > 0m) ||
                            !string.Equals(x.Currency, invoice.Currency, StringComparison.OrdinalIgnoreCase) ||
                            Math.Abs(x.ExchangeRate - invoice.ExchangeRate) > 0.0000001m) ||
                        Math.Abs(sourceJournal.Lines.Sum(x => x.Debit) - expectedJournalGross) > 0.01m ||
                        Math.Abs(sourceJournal.Lines.Sum(x => x.Credit) - expectedJournalGross) > 0.01m ||
                        Math.Abs(sourceJournal.Lines.Sum(x => x.BaseDebit) -
                            sourceJournal.Lines.Sum(x => x.BaseCredit)) > 0.01m ||
                        sourceJournal.Lines.Any(x =>
                            Math.Abs(x.BaseDebit - Math.Round(x.Debit * invoice.ExchangeRate, 2,
                                MidpointRounding.AwayFromZero)) > 0.01m ||
                            Math.Abs(x.BaseCredit - Math.Round(x.Credit * invoice.ExchangeRate, 2,
                                MidpointRounding.AwayFromZero)) > 0.01m) ||
                        Math.Abs(apControlLine.Credit - expectedPayable) > 0.01m ||
                        sourceJournal.Lines.Where(x => x.Narrative == "AP: " + invoice.InvoiceNo)
                            .Sum(x => x.Debit) != 0m ||
                        Math.Abs(sourceVatDebit - invoice.VatAmount) > 0.01m ||
                        Math.Abs(sourceWhtCredit - invoice.WhtAmount) > 0.01m ||
                        (invoice.VatAmount == 0m && sourceJournal.Lines.Any(x => x.Narrative == "VAT input")) ||
                        (invoice.WhtAmount == 0m && sourceJournal.Lines.Any(x =>
                            x.Narrative == "WHT withheld, payable to ZIMRA")))
                        throw new InvalidOperationException("The source AP invoice journal does not reconcile to its exact invoice, VAT, WHT, currency or functional-currency amounts.");
                    var sourceWht = taxComponents.SingleOrDefault(x => x.InvoiceId == invoice.Id && x.TaxType == TaxType.WHT);
                    if (invoice.WhtAmount > 0m && (sourceWht == null || sourceWht.Amount != invoice.WhtAmount))
                        throw new InvalidOperationException("The source WHT tax component does not reconcile to the AP invoice.");
                    Guid? projectCostCentreId = null;
                    if (invoice.ProjectId.HasValue)
                    {
                        var project = await _db.Projects.FirstOrDefaultAsync(x =>
                            x.CompanyId == companyId && x.Id == invoice.ProjectId.Value, token)
                            ?? throw new InvalidOperationException("The source AP invoice project no longer belongs to this company.");
                        projectCostCentreId = project.CostCentreId;
                    }
                    if (sourceJournal.Lines.Any(x => x.ProjectId != invoice.ProjectId ||
                        (projectCostCentreId.HasValue && x.CostCentreId != projectCostCentreId)))
                        throw new InvalidOperationException("The source AP invoice journal does not preserve its project and configured cost-centre dimensions on every line.");

                    var previousLines = priorNotes.Where(x => x.ApInvoiceId == invoice.Id)
                        .SelectMany(x => x.Lines).ToList();
                    var note = new ApSupplierCreditNote
                    {
                        CompanyId = companyId,
                        CreditNoteNo = (await GenerateNoAsync(companyId, "SCN", token)) + "-" + (created.Count + 1).ToString("D2"),
                        SupplierId = invoice.SupplierId,
                        SupplierReturnId = supplierReturnId,
                        ApInvoiceId = invoice.Id,
                        CreditNoteDate = creditNoteDate,
                        Currency = invoice.Currency,
                        ExchangeRate = creditNoteRate,
                        ApControlAccountId = apControlLine.GlAccountId,
                        WhtPayableAccountId = sourceWht?.GlAccountId,
                        SourceWhtTaxComponentId = sourceWht?.Id,
                        FundCentreId = invoice.FundCentreId,
                        GrantId = invoice.GrantId,
                        ProjectId = invoice.ProjectId,
                        Status = ApSupplierCreditNoteStatus.Draft
                    };

                    var calculated = new List<(SupplierReturnLine ReturnLine, ApInvoiceLine SourceLine,
                        InvoiceTaxComponent? Vat, decimal Subtotal, decimal VatAmount, decimal Grni,
                        decimal Variance, Guid? GrniAccount, Guid? VarianceAccount)>();
                    foreach (var sourceLineGroup in invoiceGroup.GroupBy(x => x.ApInvoiceLineId!.Value))
                    {
                        var sourceLine = lineById[sourceLineGroup.Key];
                        if (sourceLine.Quantity <= 0m)
                            throw new InvalidOperationException("A source AP invoice line has no valid quantity.");
                        foreach (var returnedLine in sourceLineGroup)
                        {
                            var receiptLine = sourceReceipt.Lines.SingleOrDefault(x =>
                                x.Id == returnedLine.GoodsReceiptLineId);
                            var poLine = sourcePurchaseOrder.Lines.SingleOrDefault(x =>
                                x.Id == receiptLine?.PurchaseOrderLineId);
                            if (receiptLine == null || poLine == null ||
                                returnedLine.InventoryItemId != receiptLine.InventoryItemId ||
                                returnedLine.InventoryItemId != sourceLine.InventoryItemId ||
                                returnedLine.UnitCost != receiptLine.UnitCost ||
                                sourceLine.PurchaseOrderLineId != receiptLine.PurchaseOrderLineId ||
                                poLine.InventoryItemId != returnedLine.InventoryItemId)
                                throw new InvalidOperationException("Each supplier credit line must preserve the exact return, goods-receipt, purchase-order and AP invoice item/line chain.");
                        }
                        var priorSourceLines = previousLines.Where(x => x.ApInvoiceLineId == sourceLine.Id).ToList();
                        var priorQuantity = priorSourceLines.Sum(x => x.Quantity);
                        var currentQuantity = sourceLineGroup.Sum(x => x.Quantity);
                        if (priorQuantity + currentQuantity > sourceLine.Quantity + 0.000001m)
                            throw new InvalidOperationException("Supplier credits exceed the exact source AP invoice-line quantity.");
                        var currentSubtotal = decimal.Round(sourceLine.LineSubtotal *
                            (priorQuantity + currentQuantity) / sourceLine.Quantity, 2, MidpointRounding.AwayFromZero)
                            - priorSourceLines.Sum(x => x.Subtotal);
                        if (currentSubtotal < 0m)
                            throw new InvalidOperationException("The cumulative supplier credit subtotal is inconsistent.");
                        var vat = taxComponents.SingleOrDefault(x => x.InvoiceId == invoice.Id &&
                            x.InvoiceLineId == sourceLine.Id && x.TaxType == TaxType.VAT);
                        if (sourceLine.LineVat > 0m && vat == null)
                            throw new InvalidOperationException("A VAT-bearing invoice line has no source VAT component.");
                        if (vat != null && (vat.Amount != sourceLine.LineVat || vat.TaxCodeId != sourceLine.TaxCodeId))
                            throw new InvalidOperationException("The source VAT component no longer agrees with its exact AP invoice line.");
                        var currentVat = vat == null ? 0m :
                            decimal.Round(vat.Amount * (priorQuantity + currentQuantity) / sourceLine.Quantity, 2, MidpointRounding.AwayFromZero)
                            - priorSourceLines.Sum(x => x.VatAmount);
                        if (currentVat < 0m)
                            throw new InvalidOperationException("The cumulative source VAT reversal is inconsistent.");
                        var remainingSubtotal = currentSubtotal;
                        var remainingVat = currentVat;
                        var returns = sourceLineGroup.ToList();
                        for (var i = 0; i < returns.Count; i++)
                        {
                            var returned = returns[i];
                            var last = i == returns.Count - 1;
                            var lineSubtotal = last ? remainingSubtotal : Math.Min(remainingSubtotal,
                                decimal.Round(currentSubtotal * returned.Quantity / currentQuantity, 2, MidpointRounding.AwayFromZero));
                            var lineVat = last ? remainingVat : Math.Min(remainingVat,
                                decimal.Round(currentVat * returned.Quantity / currentQuantity, 2, MidpointRounding.AwayFromZero));
                            remainingSubtotal -= lineSubtotal;
                            remainingVat -= lineVat;
                            decimal grni = 0m, variance = 0m;
                            Guid? grniAccount = null, varianceAccount = null;
                            if (invoice.PurchaseOrderId.HasValue)
                            {
                                if (!sourceLine.PurchaseOrderLineId.HasValue ||
                                    !poLineById.TryGetValue(sourceLine.PurchaseOrderLineId.Value, out var poLine))
                                    throw new InvalidOperationException("The PO-linked invoice line must retain its exact purchase-order line.");
                                var grniSource = sourceJournal.Lines.FirstOrDefault(x =>
                                    x.Narrative == "GRNI clearing for purchase-order line " + poLine.Id.ToString("N") && x.Debit > 0m)
                                    ?? throw new InvalidOperationException("The source GRNI account cannot be identified.");
                                grniAccount = grniSource.GlAccountId;
                                grni = decimal.Round(returned.Quantity * poLine.UnitCost, 6, MidpointRounding.AwayFromZero);
                                variance = decimal.Round(lineSubtotal - grni, 6, MidpointRounding.AwayFromZero);
                                var varianceSource = sourceJournal.Lines.FirstOrDefault(x =>
                                    x.Narrative == "Purchase price variance for purchase-order line " + poLine.Id.ToString("N"));
                                if (Math.Abs(variance) > 0.000001m)
                                    varianceAccount = varianceSource?.GlAccountId ??
                                        await ResolveInventoryAccountAsync(companyId, "inventory.accounting.purchasePriceVarianceAccountId",
                                            GlAccountType.Expense, "purchase price variance expense", token);
                            }
                            calculated.Add((returned, sourceLine, vat, lineSubtotal, lineVat, grni, variance, grniAccount, varianceAccount));
                        }
                    }

                    var priorWht = previousLines.Sum(x => x.WhtAmount);
                    var priorSubtotal = previousLines.Sum(x => x.Subtotal);
                    var currentSubtotalTotal = calculated.Sum(x => x.Subtotal);
                    var cumulativeWht = sourceWht == null ? 0m : Math.Min(sourceWht.Amount,
                        decimal.Round(sourceWht.Amount * (priorSubtotal + currentSubtotalTotal) / invoice.Subtotal,
                            2, MidpointRounding.AwayFromZero));
                    var currentWht = cumulativeWht - priorWht;
                    if (currentWht < 0m)
                        throw new InvalidOperationException("The cumulative WHT reversal is inconsistent with earlier supplier credits.");
                    var remainingWht = currentWht;
                    for (var i = 0; i < calculated.Count; i++)
                    {
                        var item = calculated[i];
                        var last = i == calculated.Count - 1;
                        var lineWht = last ? remainingWht :
                            currentSubtotalTotal == 0m ? 0m : Math.Min(remainingWht,
                                decimal.Round(currentWht * item.Subtotal / currentSubtotalTotal, 2, MidpointRounding.AwayFromZero));
                        remainingWht -= lineWht;
                        note.Lines.Add(new ApSupplierCreditNoteLine
                        {
                            CompanyId = companyId,
                            SupplierReturnLineId = item.ReturnLine.Id,
                            ApInvoiceLineId = item.SourceLine.Id,
                            SourceVatTaxComponentId = item.Vat?.Id,
                            Quantity = item.ReturnLine.Quantity,
                            Subtotal = item.Subtotal,
                            VatAmount = item.VatAmount,
                            WhtAmount = lineWht,
                            GrniAmount = item.Grni,
                            PriceVarianceAmount = item.Variance,
                            ExpenseOrAssetAccountId = item.SourceLine.GlAccountId,
                            GrniAccountId = item.GrniAccount,
                            PriceVarianceAccountId = item.VarianceAccount,
                            VatInputAccountId = item.Vat?.GlAccountId,
                            TaxCodeId = item.SourceLine.TaxCodeId,
                            CostCentreId = item.SourceLine.CostCentreId ?? projectCostCentreId
                        });
                    }

                    note.Subtotal = note.Lines.Sum(x => x.Subtotal);
                    note.VatAmount = note.Lines.Sum(x => x.VatAmount);
                    note.WhtAmount = note.Lines.Sum(x => x.WhtAmount);
                    note.Total = note.Subtotal + note.VatAmount;
                    note.SupplierCreditAmount = note.Total - note.WhtAmount;
                    note.CreditBalance = note.SupplierCreditAmount;
                    if (note.SupplierCreditAmount <= 0m)
                        throw new InvalidOperationException("The returned invoice lines do not produce a positive supplier credit.");
                    _db.ApSupplierCreditNotes.Add(note);
                    created.Add(note);
                }
                await _db.SaveChangesAsync(token);
                return created;
            }, ct);
        }

        public Task<ApSupplierCreditNote> PostSupplierCreditNoteAsync(
            Guid companyId, Guid creditNoteId, Guid postedBy, CancellationToken ct = default)
        {
            if (postedBy == Guid.Empty)
                throw new InvalidOperationException("An authenticated posting user is required.");
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync("ap-supplier-credit:" + companyId.ToString("N") + ":" + creditNoteId.ToString("N"), token);
                var note = await _db.ApSupplierCreditNotes.Include(x => x.Lines)
                    .FirstOrDefaultAsync(x => x.CompanyId == companyId && x.Id == creditNoteId, token)
                    ?? throw new InvalidOperationException("Supplier credit note not found.");
                var supplierReturn = await _db.SupplierReturns.Include(x => x.Lines)
                    .FirstOrDefaultAsync(x => x.CompanyId == companyId && x.Id == note.SupplierReturnId, token)
                    ?? throw new InvalidOperationException("The source supplier return no longer exists.");
                await _db.AcquireTransactionLockAsync("purchase-order:" + companyId.ToString("N") + ":" +
                    supplierReturn.PurchaseOrderId.ToString("N"), token);
                // The return was loaded before the PO lock. A concurrent cancel/post may have
                // committed while this operation waited, so re-read its persisted state before
                // using the source return as authority for a financial journal.
                await _db.Entry(supplierReturn).ReloadAsync(token);
                await EnsureSupplierCreditPeriodOpenAsync(companyId, note.CreditNoteDate, token);
                if (note.Status != ApSupplierCreditNoteStatus.Draft || note.JournalEntryId.HasValue)
                    throw new InvalidOperationException("Only a draft supplier credit note can be posted.");
                if (supplierReturn.Status != "Posted" || note.Lines.Count == 0 ||
                    note.Lines.Any(x => supplierReturn.Lines.All(r => r.Id != x.SupplierReturnLineId ||
                        r.ApInvoiceLineId != x.ApInvoiceLineId || r.Quantity < x.Quantity)))
                    throw new InvalidOperationException("The credit-note lines no longer agree with the posted supplier return.");
                var sourceReceipt = await _db.GoodsReceipts.Include(x => x.Lines).FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Id == supplierReturn.GoodsReceiptId &&
                    x.PurchaseOrderId == supplierReturn.PurchaseOrderId, token)
                    ?? throw new InvalidOperationException("The supplier return's source goods receipt no longer matches its purchase order.");
                var sourcePurchaseOrder = await _db.PurchaseOrders.Include(x => x.Lines).FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Id == supplierReturn.PurchaseOrderId, token)
                    ?? throw new InvalidOperationException("The supplier return's source purchase order no longer exists.");
                await EnsurePostedSourceGrnEvidenceAsync(companyId, supplierReturn,
                    note.Lines.Select(x => x.SupplierReturnLineId).Distinct().ToArray(), token);
                var invoice = await _db.ApInvoices.FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Id == note.ApInvoiceId, token)
                    ?? throw new InvalidOperationException("The source AP invoice no longer exists.");
                var sourceSupplier = await _db.Suppliers.FirstOrDefaultAsync(x =>
                    x.Id == invoice.SupplierId && x.CompanyId == companyId, token);
                if (invoice.PurchaseOrderId != sourcePurchaseOrder.Id ||
                    invoice.ProjectId != sourcePurchaseOrder.ProjectId ||
                    invoice.FundCentreId != sourcePurchaseOrder.FundCentreId ||
                    invoice.GrantId != sourcePurchaseOrder.GrantId ||
                    invoice.SupplierId != note.SupplierId || sourceSupplier == null ||
                    sourceSupplier.ProcurementVendorId != sourcePurchaseOrder.VendorId ||
                    !await _db.Vendors.AnyAsync(x => x.Id == sourcePurchaseOrder.VendorId && x.CompanyId == companyId, token) ||
                    invoice.Status is not
                    (InvoiceStatus.Posted or InvoiceStatus.Partial or InvoiceStatus.Paid) || !invoice.JournalEntryId.HasValue)
                    throw new InvalidOperationException("The source AP invoice must remain linked to the exact return purchase order, and its AP supplier must retain an explicit, same-company procurement vendor crosswalk to that PO vendor.");
                var sourceJournal = await _db.JournalEntries.Include(x => x.Lines).SingleOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Id == invoice.JournalEntryId.Value && x.Status == JournalStatus.Posted, token)
                    ?? throw new InvalidOperationException("The original AP invoice journal is no longer posted.");
                if (await _db.JournalEntries.AnyAsync(x => x.CompanyId == companyId &&
                    x.ReversalOfId == sourceJournal.Id && x.Status == JournalStatus.Posted, token))
                    throw new InvalidOperationException("The original AP invoice journal has already been reversed.");
                Guid? projectCostCentreId = null;
                if (invoice.ProjectId.HasValue)
                {
                    var project = await _db.Projects.FirstOrDefaultAsync(x =>
                        x.CompanyId == companyId && x.Id == invoice.ProjectId.Value, token)
                        ?? throw new InvalidOperationException("The source AP invoice project no longer belongs to this company.");
                    projectCostCentreId = project.CostCentreId;
                }
                if (sourceJournal.Lines.Any(x => x.ProjectId != invoice.ProjectId ||
                    (projectCostCentreId.HasValue && x.CostCentreId != projectCostCentreId)))
                    throw new InvalidOperationException("The source AP invoice journal does not preserve its project and configured cost-centre dimensions on every line.");
                var sourceApControl = sourceJournal.Lines.SingleOrDefault(x =>
                    x.Narrative == "AP: " + invoice.InvoiceNo && x.Credit > 0m);
                if (sourceApControl == null || sourceApControl.GlAccountId != note.ApControlAccountId)
                    throw new InvalidOperationException("The credit note AP control account no longer matches the original invoice journal.");
                var sourceWht = note.SourceWhtTaxComponentId.HasValue
                    ? await _db.InvoiceTaxComponents.SingleOrDefaultAsync(x => x.CompanyId == companyId &&
                        x.Id == note.SourceWhtTaxComponentId.Value && x.InvoiceKind == "AP" &&
                        x.InvoiceId == invoice.Id && x.TaxType == TaxType.WHT, token)
                    : null;
                if (note.Currency != invoice.Currency || note.ExchangeRate <= 0m ||
                    note.FundCentreId != invoice.FundCentreId || note.GrantId != invoice.GrantId ||
                    note.ProjectId != invoice.ProjectId ||
                    note.Subtotal != note.Lines.Sum(x => x.Subtotal) ||
                    note.VatAmount != note.Lines.Sum(x => x.VatAmount) ||
                    note.WhtAmount != note.Lines.Sum(x => x.WhtAmount) ||
                    note.Total != note.Subtotal + note.VatAmount ||
                    note.SupplierCreditAmount != note.Total - note.WhtAmount ||
                    note.CreditBalance != note.SupplierCreditAmount)
                    throw new InvalidOperationException("Supplier credit header totals, dimensions or currency no longer reconcile to its source lines and invoice.");
                if (note.WhtAmount > 0m && (sourceWht == null || sourceWht.GlAccountId != note.WhtPayableAccountId ||
                    sourceWht.Amount != invoice.WhtAmount))
                    throw new InvalidOperationException("The source WHT component no longer agrees with the credit note.");

                var sourceLineIds = note.Lines.Select(x => x.ApInvoiceLineId).Distinct().ToArray();
                var sourceLines = await _db.ApInvoiceLines.Where(x =>
                    sourceLineIds.Contains(x.Id) && x.ApInvoiceId == invoice.Id).ToListAsync(token);
                if (sourceLines.Count != sourceLineIds.Length)
                    throw new InvalidOperationException("A supplier credit line no longer resolves to its exact source AP invoice line.");
                var sourceLineById = sourceLines.ToDictionary(x => x.Id);
                var vatComponentIds = note.Lines.Where(x => x.SourceVatTaxComponentId.HasValue)
                    .Select(x => x.SourceVatTaxComponentId!.Value).Distinct().ToArray();
                var sourceVatComponents = vatComponentIds.Length == 0
                    ? new List<InvoiceTaxComponent>()
                    : await _db.InvoiceTaxComponents.Where(x => x.CompanyId == companyId &&
                        x.InvoiceKind == "AP" && x.InvoiceId == invoice.Id && x.TaxType == TaxType.VAT &&
                        vatComponentIds.Contains(x.Id)).ToListAsync(token);
                var sourcePoLines = await _db.PurchaseOrderLines.Where(x =>
                    x.PurchaseOrderId == supplierReturn.PurchaseOrderId).ToListAsync(token);
                var sourcePoLineById = sourcePoLines.ToDictionary(x => x.Id);
                foreach (var creditLine in note.Lines)
                {
                    var sourceLine = sourceLineById[creditLine.ApInvoiceLineId];
                    var returnLine = supplierReturn.Lines.SingleOrDefault(x =>
                        x.Id == creditLine.SupplierReturnLineId && x.ApInvoiceLineId == creditLine.ApInvoiceLineId);
                    var receiptLine = returnLine == null ? null : sourceReceipt.Lines.SingleOrDefault(x =>
                        x.Id == returnLine.GoodsReceiptLineId);
                    var sourcePoLine = receiptLine == null ? null : sourcePoLineById.GetValueOrDefault(receiptLine.PurchaseOrderLineId);
                    if (returnLine == null || receiptLine == null || sourcePoLine == null ||
                        returnLine.InventoryItemId != receiptLine.InventoryItemId ||
                        returnLine.InventoryItemId != sourceLine.InventoryItemId ||
                        returnLine.UnitCost != receiptLine.UnitCost ||
                        sourceLine.PurchaseOrderLineId != receiptLine.PurchaseOrderLineId ||
                        sourcePoLine.InventoryItemId != returnLine.InventoryItemId)
                        throw new InvalidOperationException("A supplier credit line no longer matches its exact return, goods-receipt, purchase-order and AP invoice item/line source chain.");
                    if (sourceLine.GlAccountId != creditLine.ExpenseOrAssetAccountId ||
                        (sourceLine.CostCentreId ?? projectCostCentreId) != creditLine.CostCentreId ||
                        sourceLine.TaxCodeId != creditLine.TaxCodeId)
                        throw new InvalidOperationException("A supplier credit line has changed its source GL, cost-centre or tax-code attribution.");
                    if (creditLine.VatAmount > 0m)
                    {
                        var vat = sourceVatComponents.SingleOrDefault(x => x.Id == creditLine.SourceVatTaxComponentId);
                        if (vat == null || vat.InvoiceLineId != sourceLine.Id ||
                            vat.GlAccountId != creditLine.VatInputAccountId || vat.TaxCodeId != creditLine.TaxCodeId ||
                            vat.Amount < creditLine.VatAmount)
                            throw new InvalidOperationException("A supplier credit VAT reversal no longer matches its exact source invoice-line tax component.");
                    }
                    if (!sourceLine.PurchaseOrderLineId.HasValue)
                        throw new InvalidOperationException("A supplier credit line no longer has its exact source purchase-order line.");
                    if (!sourcePoLineById.TryGetValue(sourceLine.PurchaseOrderLineId.Value, out var poLine))
                        throw new InvalidOperationException("A supplier credit line no longer has its exact source purchase-order line.");
                    var grniSource = sourceJournal.Lines.FirstOrDefault(x =>
                        x.Narrative == "GRNI clearing for purchase-order line " + poLine.Id.ToString("N") && x.Debit > 0m);
                    var expectedGrni = decimal.Round(creditLine.Quantity * poLine.UnitCost, 6, MidpointRounding.AwayFromZero);
                    var expectedVariance = decimal.Round(creditLine.Subtotal - expectedGrni, 6, MidpointRounding.AwayFromZero);
                    if (grniSource == null || creditLine.GrniAccountId != grniSource.GlAccountId ||
                        creditLine.GrniAmount != expectedGrni || creditLine.PriceVarianceAmount != expectedVariance ||
                        (Math.Abs(expectedVariance) > 0.000001m && !creditLine.PriceVarianceAccountId.HasValue))
                        throw new InvalidOperationException("A supplier credit GRNI or purchase-price-variance attribution no longer reconciles to its source PO line.");
                }

                var glLines = new List<GlLineRequest>
                {
                    new(note.ApControlAccountId, note.SupplierCreditAmount, 0m, note.Currency, note.ExchangeRate,
                        projectCostCentreId, "Supplier credit " + note.CreditNoteNo,
                        note.FundCentreId, note.GrantId, ProjectId: note.ProjectId)
                };
                if (note.WhtAmount > 0m)
                {
                    if (!note.WhtPayableAccountId.HasValue)
                        throw new InvalidOperationException("The source WHT payable account is required.");
                    glLines.Add(new GlLineRequest(note.WhtPayableAccountId.Value, note.WhtAmount, 0m,
                        note.Currency, note.ExchangeRate, projectCostCentreId, "WHT reversal for " + note.CreditNoteNo,
                        note.FundCentreId, note.GrantId, ProjectId: note.ProjectId));
                }
                foreach (var group in note.Lines.Where(x => x.GrniAccountId.HasValue)
                    .GroupBy(x => new { Account = x.GrniAccountId!.Value, CostCentreId = x.CostCentreId ?? projectCostCentreId }))
                    glLines.Add(new GlLineRequest(group.Key.Account, 0m, group.Sum(x => x.GrniAmount),
                        note.Currency, note.ExchangeRate, group.Key.CostCentreId, "GRNI reversal for supplier return",
                        note.FundCentreId, note.GrantId, ProjectId: note.ProjectId));
                foreach (var group in note.Lines.Where(x => !x.GrniAccountId.HasValue)
                    .GroupBy(x => new { x.ExpenseOrAssetAccountId, CostCentreId = x.CostCentreId ?? projectCostCentreId }))
                    glLines.Add(new GlLineRequest(group.Key.ExpenseOrAssetAccountId, 0m, group.Sum(x => x.Subtotal),
                        note.Currency, note.ExchangeRate, group.Key.CostCentreId, "Expense/asset reversal for supplier return",
                        note.FundCentreId, note.GrantId, ProjectId: note.ProjectId));
                foreach (var group in note.Lines.Where(x => x.PriceVarianceAmount > 0m && x.PriceVarianceAccountId.HasValue)
                    .GroupBy(x => new { Account = x.PriceVarianceAccountId!.Value, CostCentreId = x.CostCentreId ?? projectCostCentreId }))
                    glLines.Add(new GlLineRequest(group.Key.Account, 0m, group.Sum(x => x.PriceVarianceAmount),
                        note.Currency, note.ExchangeRate, group.Key.CostCentreId, "Purchase price variance reversal",
                        note.FundCentreId, note.GrantId, ProjectId: note.ProjectId));
                foreach (var group in note.Lines.Where(x => x.PriceVarianceAmount < 0m && x.PriceVarianceAccountId.HasValue)
                    .GroupBy(x => new { Account = x.PriceVarianceAccountId!.Value, CostCentreId = x.CostCentreId ?? projectCostCentreId }))
                    glLines.Add(new GlLineRequest(group.Key.Account, group.Sum(x => -x.PriceVarianceAmount), 0m,
                        note.Currency, note.ExchangeRate, group.Key.CostCentreId, "Purchase price variance reversal",
                        note.FundCentreId, note.GrantId, ProjectId: note.ProjectId));
                foreach (var group in note.Lines.Where(x => x.VatAmount > 0m && x.VatInputAccountId.HasValue)
                    .GroupBy(x => new { Account = x.VatInputAccountId!.Value, x.TaxCodeId, CostCentreId = projectCostCentreId }))
                    glLines.Add(new GlLineRequest(group.Key.Account, 0m, group.Sum(x => x.VatAmount),
                        note.Currency, note.ExchangeRate, group.Key.CostCentreId, "VAT input reversal",
                        note.FundCentreId, note.GrantId, group.Key.TaxCodeId, note.ProjectId));
                if (note.Lines.Any(x => x.VatAmount > 0m && !x.VatInputAccountId.HasValue))
                    throw new InvalidOperationException("Every VAT reversal requires its exact source VAT input account.");

                var journal = await _gl.PostAsync(companyId, note.CreditNoteDate, JournalSource.AP,
                    "AP supplier credit note " + note.CreditNoteNo, note.CreditNoteNo, glLines, token, postedBy);
                note.JournalEntryId = journal.Id;
                note.Status = ApSupplierCreditNoteStatus.Posted;
                await _db.SaveChangesAsync(token);
                return note;
            }, ct);
        }

        public Task<ApSupplierCreditApplication> ApplySupplierCreditAsync(
            Guid companyId, Guid creditNoteId, Guid targetInvoiceId, decimal amount, DateTime applicationDate,
            Guid appliedBy, CancellationToken ct = default)
        {
            if (amount <= 0m || applicationDate == default || appliedBy == Guid.Empty ||
                applicationDate.Date > DateTime.UtcNow.Date)
                throw new InvalidOperationException("A positive amount, non-future application date and authenticated actor are required.");
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync("ap-supplier-credit:" + companyId.ToString("N") + ":" + creditNoteId.ToString("N"), token);
                if (!await _db.TryAcquireTransactionLockAsync("ap-settlement:" + companyId.ToString("N") + ":" + targetInvoiceId.ToString("N"), token))
                    throw new InvalidOperationException("Another AP settlement is already changing the target invoice; retry this credit application.");
                await EnsureSupplierCreditPeriodOpenAsync(companyId, applicationDate, token);
                var note = await _db.ApSupplierCreditNotes.FirstOrDefaultAsync(x => x.CompanyId == companyId && x.Id == creditNoteId, token)
                    ?? throw new InvalidOperationException("Supplier credit note not found.");
                var invoice = await _db.ApInvoices.FirstOrDefaultAsync(x => x.CompanyId == companyId && x.Id == targetInvoiceId, token)
                    ?? throw new InvalidOperationException("Target AP invoice not found.");
                var noteJournal = note.JournalEntryId.HasValue
                    ? await _db.JournalEntries.Include(x => x.Lines).FirstOrDefaultAsync(x =>
                        x.CompanyId == companyId && x.Id == note.JournalEntryId.Value, token)
                    : null;
                var noteJournalHasReversal = noteJournal != null && await _db.JournalEntries.AnyAsync(x =>
                    x.CompanyId == companyId && x.ReversalOfId == noteJournal.Id &&
                    x.Status == JournalStatus.Posted, token);
                var noteJournalPosted = noteJournal != null &&
                    noteJournal.Status == JournalStatus.Posted &&
                    noteJournal.Source == JournalSource.AP &&
                    noteJournal.ReversalOfId == null &&
                    noteJournal.Reference == note.CreditNoteNo &&
                    !noteJournalHasReversal &&
                    noteJournal.Lines.Count >= 2 &&
                    noteJournal.Lines.All(x => x.Debit >= 0m && x.Credit >= 0m &&
                        !(x.Debit > 0m && x.Credit > 0m) &&
                        string.Equals(x.Currency, note.Currency, StringComparison.OrdinalIgnoreCase) &&
                        Math.Abs(x.ExchangeRate - note.ExchangeRate) <= 0.0000001m) &&
                    Math.Abs(noteJournal.Lines.Sum(x => x.Debit) - note.Total) <= 0.01m &&
                    Math.Abs(noteJournal.Lines.Sum(x => x.Credit) - note.Total) <= 0.01m &&
                    Math.Abs(noteJournal.Lines.Sum(x => x.BaseDebit) -
                        noteJournal.Lines.Sum(x => x.BaseCredit)) <= 0.01m &&
                    noteJournal.Lines.All(x =>
                        Math.Abs(x.BaseDebit - Math.Round(x.Debit * note.ExchangeRate, 2,
                            MidpointRounding.AwayFromZero)) <= 0.01m &&
                        Math.Abs(x.BaseCredit - Math.Round(x.Credit * note.ExchangeRate, 2,
                            MidpointRounding.AwayFromZero)) <= 0.01m) &&
                    Math.Abs(noteJournal.Lines.Where(x => x.GlAccountId == note.ApControlAccountId)
                        .Sum(x => x.Debit) - note.SupplierCreditAmount) <= 0.01m &&
                    noteJournal.Lines.Where(x => x.GlAccountId == note.ApControlAccountId)
                        .Sum(x => x.Credit) == 0m &&
                    (note.WhtAmount == 0m
                        ? !note.WhtPayableAccountId.HasValue || noteJournal.Lines
                            .Where(x => x.GlAccountId == note.WhtPayableAccountId.Value)
                            .Sum(x => x.Debit) == 0m
                        : note.WhtPayableAccountId.HasValue &&
                            Math.Abs(noteJournal.Lines.Where(x => x.GlAccountId == note.WhtPayableAccountId.Value)
                                .Sum(x => x.Debit) - note.WhtAmount) <= 0.01m);
                var activeNoteApplications = await _db.ApSupplierCreditApplications.Where(x =>
                    x.CompanyId == companyId && x.ApSupplierCreditNoteId == note.Id && !x.ReversedAtUtc.HasValue)
                    .SumAsync(x => (decimal?)x.AppliedAmount, token) ?? 0m;
                if (note.Status != ApSupplierCreditNoteStatus.Posted || !noteJournalPosted ||
                    Math.Abs(note.CreditBalance - (note.SupplierCreditAmount - activeNoteApplications)) > 0.01m ||
                    note.CreditBalance < amount)
                    throw new InvalidOperationException("The supplier credit must have a posted journal and reconciled unapplied balance.");
                if (invoice.SupplierId != note.SupplierId || !string.Equals(invoice.Currency, note.Currency, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Supplier credit can only be applied to an invoice for the same supplier and currency.");
                await EnsureInvoiceSettlementEvidenceAsync(companyId, invoice, token);
                var targetJournal = invoice.JournalEntryId.HasValue
                    ? await _db.JournalEntries.Include(x => x.Lines).FirstOrDefaultAsync(x =>
                        x.CompanyId == companyId && x.Id == invoice.JournalEntryId.Value, token)
                    : null;
                var targetJournalHasReversal = targetJournal != null && await _db.JournalEntries.AnyAsync(x =>
                    x.CompanyId == companyId && x.ReversalOfId == targetJournal.Id &&
                    x.Status == JournalStatus.Posted, token);
                var targetJournalPosted = targetJournal != null &&
                    targetJournal.Status == JournalStatus.Posted &&
                    targetJournal.Source == JournalSource.AP &&
                    targetJournal.ReversalOfId == null &&
                    targetJournal.Reference == invoice.InvoiceNo &&
                    !targetJournalHasReversal &&
                    targetJournal.Lines.Count >= 2 &&
                    targetJournal.Lines.All(x => x.Debit >= 0m && x.Credit >= 0m &&
                        !(x.Debit > 0m && x.Credit > 0m) &&
                        string.Equals(x.Currency, invoice.Currency, StringComparison.OrdinalIgnoreCase) &&
                        Math.Abs(x.ExchangeRate - invoice.ExchangeRate) <= 0.0000001m) &&
                    Math.Abs(targetJournal.Lines.Sum(x => x.Debit) - invoice.Total) <= 0.01m &&
                    Math.Abs(targetJournal.Lines.Sum(x => x.Credit) - invoice.Total) <= 0.01m &&
                    Math.Abs(targetJournal.Lines.Sum(x => x.BaseDebit) -
                        targetJournal.Lines.Sum(x => x.BaseCredit)) <= 0.01m &&
                    targetJournal.Lines.All(x =>
                        Math.Abs(x.BaseDebit - Math.Round(x.Debit * invoice.ExchangeRate, 2,
                            MidpointRounding.AwayFromZero)) <= 0.01m &&
                        Math.Abs(x.BaseCredit - Math.Round(x.Credit * invoice.ExchangeRate, 2,
                            MidpointRounding.AwayFromZero)) <= 0.01m);
                if (!targetJournalPosted || invoice.Status is not (InvoiceStatus.Posted or InvoiceStatus.Partial) ||
                    invoice.MatchStatus == "Discrepancy" || invoice.Outstanding <= 0m ||
                    invoice.Outstanding > invoice.Total - invoice.WhtAmount || invoice.Outstanding < amount)
                    throw new InvalidOperationException("The target invoice must have a posted journal, no unresolved match discrepancy and a reconciled sufficient supplier balance.");
                var targetControlLines = targetJournal!.Lines.Where(x =>
                    x.Narrative == "AP: " + invoice.InvoiceNo && x.Credit > 0m).ToList();
                if (targetControlLines.Count != 1 ||
                    targetControlLines[0].GlAccountId != note.ApControlAccountId)
                    throw new InvalidOperationException("The supplier credit and target invoice must use the same AP control account; a journal-backed control-account transfer is required.");
                var sourceControlLines = noteJournal!.Lines.Where(x =>
                    x.GlAccountId == note.ApControlAccountId && x.Debit > 0m && x.Credit == 0m).ToList();
                if (sourceControlLines.Count != 1)
                    throw new InvalidOperationException("The supplier credit must have one exact AP-control source line.");
                var sourceControl = sourceControlLines[0];
                var targetControl = targetControlLines[0];
                var sourceCostCentreId = await GetProjectCostCentreIdAsync(companyId, note.ProjectId, token);
                var targetCostCentreId = await GetProjectCostCentreIdAsync(companyId, invoice.ProjectId, token);
                if (sourceControl.ProjectId != note.ProjectId ||
                    sourceControl.FundCentreId != note.FundCentreId ||
                    sourceControl.GrantId != note.GrantId ||
                    sourceControl.CostCentreId != sourceCostCentreId ||
                    targetControl.ProjectId != invoice.ProjectId ||
                    targetControl.FundCentreId != invoice.FundCentreId ||
                    targetControl.GrantId != invoice.GrantId ||
                    targetControl.CostCentreId != targetCostCentreId)
                    throw new InvalidOperationException("Supplier-credit and target-invoice AP control lines must retain their exact project, cost-centre, fund-centre and grant dimensions.");
                if (applicationDate.Date < note.CreditNoteDate.Date || applicationDate.Date < invoice.InvoiceDate.Date)
                    throw new InvalidOperationException("A credit application cannot precede its source credit note or target invoice.");

                note.CreditBalance -= amount;
                invoice.Outstanding -= amount;
                invoice.Status = invoice.Outstanding == 0m ? InvoiceStatus.Paid : InvoiceStatus.Partial;
                var application = new ApSupplierCreditApplication
                {
                    CompanyId = companyId, ApSupplierCreditNoteId = note.Id, ApInvoiceId = invoice.Id,
                    AppliedAmount = amount, ApplicationDate = applicationDate
                };
                _db.ApSupplierCreditApplications.Add(application);
                await _db.SaveChangesAsync(token);

                // Different document rates create a realised exchange difference when the
                // foreign-currency credit is applied against the target AP liability.
                var creditCarrying = JournalValidator.Round(amount * note.ExchangeRate);
                var invoiceCarrying = JournalValidator.Round(amount * invoice.ExchangeRate);
                var realisedDifference = JournalValidator.Round(creditCarrying - invoiceCarrying);
                var dimensionsMatch = sourceControl.ProjectId == targetControl.ProjectId &&
                    sourceControl.CostCentreId == targetControl.CostCentreId &&
                    sourceControl.FundCentreId == targetControl.FundCentreId &&
                    sourceControl.GrantId == targetControl.GrantId;
                if (realisedDifference != 0m || !dimensionsMatch)
                {
                    var functionalCurrency = await _db.Companies.IgnoreQueryFilters()
                        .Where(x => x.Id == companyId && _db.CurrentCompanyId == companyId)
                        .Select(x => x.FunctionalCurrency ?? x.BaseCurrency)
                        .SingleOrDefaultAsync(token);
                    if (string.IsNullOrWhiteSpace(functionalCurrency))
                        throw new InvalidOperationException("The company's functional currency is required for supplier-credit FX settlement.");
                    functionalCurrency = functionalCurrency.Trim().ToUpperInvariant();
                    var journalLines = new List<GlLineRequest>();
                    if (dimensionsMatch)
                    {
                        if (realisedDifference != 0m)
                        {
                            var apDebit = realisedDifference < 0m ? -realisedDifference : 0m;
                            var apCredit = realisedDifference > 0m ? realisedDifference : 0m;
                            journalLines.Add(new GlLineRequest(note.ApControlAccountId, apDebit, apCredit,
                                functionalCurrency, 1m, targetControl.CostCentreId,
                                Narrative: "Supplier credit application FX control adjustment",
                                FundCentreId: invoice.FundCentreId, GrantId: invoice.GrantId, ProjectId: invoice.ProjectId));
                        }
                    }
                    else
                    {
                        journalLines.Add(new GlLineRequest(note.ApControlAccountId, invoiceCarrying, 0m,
                            functionalCurrency, 1m, targetControl.CostCentreId,
                            Narrative: "Supplier credit application target AP control clearance",
                            FundCentreId: invoice.FundCentreId, GrantId: invoice.GrantId, ProjectId: invoice.ProjectId));
                        journalLines.Add(new GlLineRequest(note.ApControlAccountId, 0m, creditCarrying,
                            functionalCurrency, 1m, sourceControl.CostCentreId,
                            Narrative: "Supplier credit application source AP control clearance",
                            FundCentreId: note.FundCentreId, GrantId: note.GrantId, ProjectId: note.ProjectId));
                    }
                    if (realisedDifference != 0m)
                    {
                        var fxAccount = await FxSettlementPosting.AccountAsync(
                            _db, companyId, realisedDifference < 0m, token);
                        var fxDebit = realisedDifference > 0m ? realisedDifference : 0m;
                        var fxCredit = realisedDifference < 0m ? -realisedDifference : 0m;
                        journalLines.Add(new GlLineRequest(fxAccount, fxDebit, fxCredit,
                            functionalCurrency, 1m, targetControl.CostCentreId,
                            Narrative: "Realised FX gain/loss on supplier credit application",
                            FundCentreId: invoice.FundCentreId, GrantId: invoice.GrantId, ProjectId: invoice.ProjectId));
                    }
                    var reference = "AP-SUPPLIER-CREDIT-APPLICATION:" + application.Id.ToString("N");
                    await _gl.PostAsync(companyId, applicationDate, JournalSource.AP,
                        "Supplier credit application settlement " + application.Id.ToString("N"), reference,
                        journalLines, token, appliedBy);
                }
                return application;
            }, ct);
        }

        public Task<ApSupplierCreditApplication> ReverseSupplierCreditApplicationAsync(
            Guid companyId, Guid applicationId, DateTime reversalDate, Guid reversedBy, string reason,
            CancellationToken ct = default)
        {
            if (reversalDate == default || reversalDate.Date > DateTime.UtcNow.Date || reversedBy == Guid.Empty ||
                string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 1000)
                throw new InvalidOperationException("A non-future reversal date, authenticated actor and reason are required.");
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                var application = await _db.ApSupplierCreditApplications.FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Id == applicationId, token)
                    ?? throw new InvalidOperationException("Supplier credit application not found.");
                await _db.AcquireTransactionLockAsync("ap-supplier-credit:" + companyId.ToString("N") + ":" +
                    application.ApSupplierCreditNoteId.ToString("N"), token);
                if (!await _db.TryAcquireTransactionLockAsync("ap-settlement:" + companyId.ToString("N") + ":" +
                    application.ApInvoiceId.ToString("N"), token))
                    throw new InvalidOperationException("Another AP settlement is already changing the target invoice; retry this application reversal.");
                await EnsureSupplierCreditPeriodOpenAsync(companyId, reversalDate, token);
                // The application was read before taking the credit lock. Refresh it after
                // acquiring both locks so a competing reversal cannot restore balances twice.
                await _db.Entry(application).ReloadAsync(token);
                if (application.ReversedAtUtc.HasValue || reversalDate.Date < application.ApplicationDate.Date)
                    throw new InvalidOperationException("The application is already reversed or the reversal date precedes its application.");
                var note = await _db.ApSupplierCreditNotes.FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Id == application.ApSupplierCreditNoteId, token)
                    ?? throw new InvalidOperationException("The source supplier credit note no longer exists.");
                var invoice = await _db.ApInvoices.FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Id == application.ApInvoiceId, token)
                    ?? throw new InvalidOperationException("The target AP invoice no longer exists.");
                // Refresh tracked balances after acquiring both settlement locks.
                await _db.Entry(note).ReloadAsync(token);
                await _db.Entry(invoice).ReloadAsync(token);
                var noteJournal = note.JournalEntryId.HasValue
                    ? await _db.JournalEntries.Include(x => x.Lines).FirstOrDefaultAsync(x =>
                        x.CompanyId == companyId && x.Id == note.JournalEntryId.Value, token)
                    : null;
                var noteJournalHasReversal = noteJournal != null && await _db.JournalEntries.AnyAsync(x =>
                    x.CompanyId == companyId && x.ReversalOfId == noteJournal.Id &&
                    x.Status == JournalStatus.Posted, token);
                var noteJournalPosted = noteJournal != null &&
                    noteJournal.Status == JournalStatus.Posted && noteJournal.Source == JournalSource.AP &&
                    noteJournal.ReversalOfId == null && noteJournal.Reference == note.CreditNoteNo &&
                    !noteJournalHasReversal && noteJournal.Lines.Count >= 2 &&
                    noteJournal.Lines.All(x => x.Debit >= 0m && x.Credit >= 0m &&
                        !(x.Debit > 0m && x.Credit > 0m) &&
                        string.Equals(x.Currency, note.Currency, StringComparison.OrdinalIgnoreCase) &&
                        Math.Abs(x.ExchangeRate - note.ExchangeRate) <= 0.0000001m) &&
                    Math.Abs(noteJournal.Lines.Sum(x => x.Debit) - note.Total) <= 0.01m &&
                    Math.Abs(noteJournal.Lines.Sum(x => x.Credit) - note.Total) <= 0.01m &&
                    Math.Abs(noteJournal.Lines.Sum(x => x.BaseDebit) - note.Total * note.ExchangeRate) <= 0.01m &&
                    Math.Abs(noteJournal.Lines.Sum(x => x.BaseCredit) - note.Total * note.ExchangeRate) <= 0.01m &&
                    Math.Abs(noteJournal.Lines.Where(x => x.GlAccountId == note.ApControlAccountId)
                        .Sum(x => x.Debit) - note.SupplierCreditAmount) <= 0.01m &&
                    noteJournal.Lines.Where(x => x.GlAccountId == note.ApControlAccountId)
                        .Sum(x => x.Credit) == 0m;
                if (note.Status != ApSupplierCreditNoteStatus.Posted || !noteJournalPosted)
                    throw new InvalidOperationException("A supplier credit application can only be reversed while its exact source credit note journal remains posted and unreversed.");
                var targetJournal = invoice.JournalEntryId.HasValue
                    ? await _db.JournalEntries.Include(x => x.Lines).FirstOrDefaultAsync(x =>
                        x.CompanyId == companyId && x.Id == invoice.JournalEntryId.Value, token)
                    : null;
                var targetJournalHasReversal = targetJournal != null && await _db.JournalEntries.AnyAsync(x =>
                    x.CompanyId == companyId && x.ReversalOfId == targetJournal.Id &&
                    x.Status == JournalStatus.Posted, token);
                var targetJournalPosted = targetJournal != null &&
                    targetJournal.Status == JournalStatus.Posted && targetJournal.Source == JournalSource.AP &&
                    targetJournal.ReversalOfId == null && targetJournal.Reference == invoice.InvoiceNo &&
                    !targetJournalHasReversal && targetJournal.Lines.Count >= 2 &&
                    targetJournal.Lines.All(x => x.Debit >= 0m && x.Credit >= 0m &&
                        !(x.Debit > 0m && x.Credit > 0m) &&
                        string.Equals(x.Currency, invoice.Currency, StringComparison.OrdinalIgnoreCase) &&
                        Math.Abs(x.ExchangeRate - invoice.ExchangeRate) <= 0.0000001m) &&
                    Math.Abs(targetJournal.Lines.Sum(x => x.Debit) - invoice.Total) <= 0.01m &&
                    Math.Abs(targetJournal.Lines.Sum(x => x.Credit) - invoice.Total) <= 0.01m &&
                    Math.Abs(targetJournal.Lines.Sum(x => x.BaseDebit) - invoice.Total * invoice.ExchangeRate) <= 0.01m &&
                    Math.Abs(targetJournal.Lines.Sum(x => x.BaseCredit) - invoice.Total * invoice.ExchangeRate) <= 0.01m;
                if (!targetJournalPosted || invoice.Status is InvoiceStatus.Cancelled or InvoiceStatus.Draft)
                    throw new InvalidOperationException("A supplier credit application can only be reversed while its target AP invoice journal remains posted and unreversed.");
                await EnsureInvoiceSettlementEvidenceAsync(companyId, invoice, token);
                var applicationFxJournal = await ValidateSupplierCreditApplicationFxJournalAsync(
                    companyId, application, note, invoice, token);
                if (applicationFxJournal != null)
                {
                    if (applicationFxJournal.Status != JournalStatus.Posted)
                        throw new InvalidOperationException("The supplier-credit FX settlement journal is not in a reversible posted state.");
                    await _gl.ReverseAsync(companyId, applicationFxJournal.Id, reversalDate,
                        "Supplier credit application reversal: " + reason.Trim(), token, reversedBy);
                }
                var activeAppliedBeforeReversal = await _db.ApSupplierCreditApplications.Where(x =>
                    x.CompanyId == companyId && x.ApSupplierCreditNoteId == note.Id && !x.ReversedAtUtc.HasValue)
                    .SumAsync(x => (decimal?)x.AppliedAmount, token) ?? 0m;
                if (Math.Abs(note.CreditBalance - (note.SupplierCreditAmount - activeAppliedBeforeReversal)) > 0.01m)
                    throw new InvalidOperationException("The supplier credit balance does not reconcile to active applications.");
                note.CreditBalance += application.AppliedAmount;
                invoice.Outstanding += application.AppliedAmount;
                if (note.CreditBalance > note.SupplierCreditAmount + 0.000001m ||
                    invoice.Outstanding > invoice.Total - invoice.WhtAmount + 0.000001m)
                    throw new InvalidOperationException("The application reversal would over-restore an AP balance.");
                invoice.Status = invoice.Outstanding == 0m ? InvoiceStatus.Paid :
                    invoice.Outstanding >= invoice.Total - invoice.WhtAmount ? InvoiceStatus.Posted : InvoiceStatus.Partial;
                application.ReversedAtUtc = reversalDate;
                application.ReversedBy = reversedBy;
                application.ReversalReason = reason.Trim();
                await _db.SaveChangesAsync(token);
                return application;
            }, ct);
        }

        public async Task ValidateSupplierCreditApplicationEvidenceAsync(
            Guid companyId, DateTime asOfDate, Guid? supplierFilter = null, CancellationToken ct = default)
        {
            var endExclusive = ReportingDates.EndExclusive(asOfDate);
            var query = _db.ApSupplierCreditApplications.IgnoreQueryFilters()
                .Where(x => x.CompanyId == companyId && x.ApplicationDate < endExclusive);
            if (supplierFilter.HasValue)
                query = query.Where(x => _db.ApSupplierCreditNotes.IgnoreQueryFilters().Any(note =>
                    note.CompanyId == companyId && note.Id == x.ApSupplierCreditNoteId &&
                    note.SupplierId == supplierFilter.Value));
            var applications = await query.OrderBy(x => x.ApplicationDate).ThenBy(x => x.Id).ToListAsync(ct);
            foreach (var application in applications)
            {
                var note = await _db.ApSupplierCreditNotes.IgnoreQueryFilters().SingleOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Id == application.ApSupplierCreditNoteId, ct);
                var invoice = await _db.ApInvoices.IgnoreQueryFilters().SingleOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Id == application.ApInvoiceId, ct);
                if (note == null || invoice == null)
                    throw new InvalidOperationException("A supplier-credit application references a missing source credit note or target AP invoice.");
                if (note.SupplierId != invoice.SupplierId ||
                    !string.Equals(note.Currency, invoice.Currency, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("A supplier-credit application must retain the same supplier, AP control account and transaction currency.");
                if (application.AppliedAmount <= 0m ||
                    application.ApplicationDate.Date < note.CreditNoteDate.Date ||
                    application.ApplicationDate.Date < invoice.InvoiceDate.Date ||
                    (application.ReversedAtUtc.HasValue &&
                     application.ReversedAtUtc.Value.Date < application.ApplicationDate.Date))
                    throw new InvalidOperationException("A supplier-credit application has an invalid amount or source/reversal date.");
                if (note.Status != ApSupplierCreditNoteStatus.Posted &&
                    note.Status != ApSupplierCreditNoteStatus.Reversed)
                    throw new InvalidOperationException("A supplier-credit application must reference a posted or controlled-reversed credit note.");
                if (note.Status == ApSupplierCreditNoteStatus.Reversed && !application.ReversedAtUtc.HasValue)
                    throw new InvalidOperationException("A reversed supplier credit note still has an active application.");
                if (invoice.Status == InvoiceStatus.Cancelled && !application.ReversedAtUtc.HasValue)
                    throw new InvalidOperationException("A cancelled target AP invoice still has an active supplier-credit application.");
                await ValidateSupplierCreditApplicationFxJournalAsync(companyId, application, note, invoice, ct);
            }
        }

        private async Task<Guid?> GetProjectCostCentreIdAsync(Guid companyId, Guid? projectId, CancellationToken ct)
        {
            if (!projectId.HasValue) return null;
            var project = await _db.Projects.IgnoreQueryFilters().SingleOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Id == projectId.Value, ct)
                ?? throw new InvalidOperationException("The project dimension no longer belongs to this company.");
            return project.CostCentreId;
        }

        private async Task<JournalEntry?> ValidateSupplierCreditApplicationFxJournalAsync(
            Guid companyId, ApSupplierCreditApplication application, ApSupplierCreditNote note,
            ApInvoice invoice, CancellationToken ct)
        {
            var creditCarrying = JournalValidator.Round(application.AppliedAmount * note.ExchangeRate);
            var invoiceCarrying = JournalValidator.Round(application.AppliedAmount * invoice.ExchangeRate);
            var difference = JournalValidator.Round(creditCarrying - invoiceCarrying);
            var reference = "AP-SUPPLIER-CREDIT-APPLICATION:" + application.Id.ToString("N");
            var noteJournal = note.JournalEntryId.HasValue
                ? await _db.JournalEntries.Include(x => x.Lines).SingleOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Id == note.JournalEntryId.Value, ct)
                : null;
            var invoiceJournal = invoice.JournalEntryId.HasValue
                ? await _db.JournalEntries.Include(x => x.Lines).SingleOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Id == invoice.JournalEntryId.Value, ct)
                : null;
            if (noteJournal == null || invoiceJournal == null ||
                noteJournal.Source != JournalSource.AP || noteJournal.Reference != note.CreditNoteNo ||
                noteJournal.ReversalOfId.HasValue ||
                (noteJournal.Status != JournalStatus.Posted && noteJournal.Status != JournalStatus.Reversed) ||
                invoiceJournal.Source != JournalSource.AP || invoiceJournal.Reference != invoice.InvoiceNo ||
                invoiceJournal.ReversalOfId.HasValue ||
                (invoiceJournal.Status != JournalStatus.Posted && invoiceJournal.Status != JournalStatus.Reversed))
                throw new InvalidOperationException("Supplier-credit application source invoice journals are unavailable or have invalid source, reference or status evidence.");
            if ((noteJournal.Status == JournalStatus.Reversed || invoiceJournal.Status == JournalStatus.Reversed) &&
                !application.ReversedAtUtc.HasValue)
                throw new InvalidOperationException("A supplier-credit application cannot remain active after its source credit note or target invoice is reversed.");
            var sourceControls = noteJournal.Lines.Where(x =>
                x.GlAccountId == note.ApControlAccountId && x.Debit > 0m && x.Credit == 0m).ToList();
            var targetControls = invoiceJournal.Lines.Where(x =>
                x.GlAccountId == note.ApControlAccountId && x.Narrative == "AP: " + invoice.InvoiceNo &&
                x.Credit > 0m && x.Debit == 0m).ToList();
            if (sourceControls.Count != 1 || targetControls.Count != 1)
                throw new InvalidOperationException("Supplier-credit application source and target AP control evidence is ambiguous.");
            var sourceControl = sourceControls[0];
            var targetControl = targetControls[0];
            var sourceCostCentreId = await GetProjectCostCentreIdAsync(companyId, note.ProjectId, ct);
            var targetCostCentreId = await GetProjectCostCentreIdAsync(companyId, invoice.ProjectId, ct);
            if (sourceControl.ProjectId != note.ProjectId || sourceControl.FundCentreId != note.FundCentreId ||
                sourceControl.GrantId != note.GrantId || sourceControl.CostCentreId != sourceCostCentreId ||
                targetControl.ProjectId != invoice.ProjectId || targetControl.FundCentreId != invoice.FundCentreId ||
                targetControl.GrantId != invoice.GrantId || targetControl.CostCentreId != targetCostCentreId)
                throw new InvalidOperationException("Supplier-credit application source and target AP control dimensions do not match their originating documents.");
            var dimensionsMatch = sourceControl.ProjectId == targetControl.ProjectId &&
                sourceControl.CostCentreId == targetControl.CostCentreId &&
                sourceControl.FundCentreId == targetControl.FundCentreId &&
                sourceControl.GrantId == targetControl.GrantId;
            var requiresJournal = difference != 0m || !dimensionsMatch;
            var journals = await _db.JournalEntries.Include(x => x.Lines).Where(x =>
                x.CompanyId == companyId && x.Source == JournalSource.AP &&
                x.Reference == reference && !x.ReversalOfId.HasValue)
                .ToListAsync(ct);
            if (!requiresJournal)
            {
                if (journals.Count != 0)
                    throw new InvalidOperationException("A same-rate, same-dimension supplier-credit application must not carry a settlement adjustment journal.");
                return null;
            }
            if (journals.Count != 1)
                throw new InvalidOperationException("A supplier-credit application with an FX difference or dimension transfer requires exactly one source-linked settlement journal.");
            var journal = journals[0];
            var functionalCurrency = await _db.Companies.IgnoreQueryFilters()
                .Where(x => x.Id == companyId && _db.CurrentCompanyId == companyId)
                .Select(x => x.FunctionalCurrency ?? x.BaseCurrency)
                .SingleOrDefaultAsync(ct);
            if (string.IsNullOrWhiteSpace(functionalCurrency))
                throw new InvalidOperationException("The company's functional currency is unavailable for supplier-credit settlement evidence.");
            var apLines = journal.Lines.Where(x => x.GlAccountId == note.ApControlAccountId).ToList();
            var fxLines = journal.Lines.Where(x => x.GlAccountId != note.ApControlAccountId).ToList();
            var expectedApCount = dimensionsMatch ? 1 : 2;
            var expectedFxCount = difference == 0m ? 0 : 1;
            var expectedFxDebit = difference > 0m ? difference : 0m;
            var expectedFxCredit = difference < 0m ? -difference : 0m;
            var expectedFxType = difference > 0m ? GlAccountType.Expense : GlAccountType.Income;
            var fxAccount = expectedFxCount == 1 && fxLines.Count == 1
                ? await _db.GlAccounts.FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Id == fxLines[0].GlAccountId, ct)
                : null;
            bool HasDimensions(JournalLine line, JournalLine source) =>
                line.ProjectId == source.ProjectId && line.CostCentreId == source.CostCentreId &&
                line.FundCentreId == source.FundCentreId && line.GrantId == source.GrantId;
            var apLinesValid = dimensionsMatch
                ? apLines.Count == 1 &&
                    apLines[0].Debit == (difference < 0m ? -difference : 0m) &&
                    apLines[0].Credit == (difference > 0m ? difference : 0m) &&
                    HasDimensions(apLines[0], targetControl)
                : apLines.Count == 2 &&
                    apLines.Count(x => x.Debit == invoiceCarrying && x.Credit == 0m && HasDimensions(x, targetControl)) == 1 &&
                    apLines.Count(x => x.Debit == 0m && x.Credit == creditCarrying && HasDimensions(x, sourceControl)) == 1;
            var fxLinesValid = expectedFxCount == 0
                ? fxLines.Count == 0
                : fxLines.Count == 1 && fxAccount != null && fxAccount.Type == expectedFxType &&
                    fxLines[0].Debit == expectedFxDebit && fxLines[0].Credit == expectedFxCredit &&
                    HasDimensions(fxLines[0], targetControl);
            var expectedJournalTotal = dimensionsMatch ? Math.Abs(difference) : Math.Max(creditCarrying, invoiceCarrying);
            if (journal.EntryDate.Date != application.ApplicationDate.Date ||
                journal.ReversalOfId.HasValue || journal.Lines.Count != expectedApCount + expectedFxCount ||
                !apLinesValid || !fxLinesValid ||
                journal.Lines.Any(x => !string.Equals(x.Currency, functionalCurrency, StringComparison.OrdinalIgnoreCase) ||
                    Math.Abs(x.ExchangeRate - 1m) > 0.0000001m ||
                    Math.Abs(x.BaseDebit - x.Debit) > 0.01m ||
                    Math.Abs(x.BaseCredit - x.Credit) > 0.01m) ||
                Math.Abs(journal.Lines.Sum(x => x.Debit) - expectedJournalTotal) > 0.01m ||
                Math.Abs(journal.Lines.Sum(x => x.Credit) - expectedJournalTotal) > 0.01m)
                throw new InvalidOperationException("The supplier-credit application settlement journal does not reconcile the exact source and target AP carrying values, FX difference and both project/cost-centre/fund/grant dimensions.");

            var reversals = await _db.JournalEntries.Include(x => x.Lines).Where(x =>
                x.CompanyId == companyId && x.ReversalOfId == journal.Id).ToListAsync(ct);
            if (journal.Status == JournalStatus.Posted)
            {
                if (application.ReversedAtUtc.HasValue || reversals.Count != 0)
                    throw new InvalidOperationException("A posted supplier-credit application journal has an unexpected reversal state.");
            }
            else if (journal.Status == JournalStatus.Reversed)
            {
                if (reversals.Count != 1 || !ApJournalReversesExactly(journal, reversals[0]))
                    throw new InvalidOperationException("The supplier-credit application journal has an invalid or incomplete reversal chain.");
                if (!application.ReversedAtUtc.HasValue ||
                    reversals[0].EntryDate.Date != application.ReversedAtUtc.Value.Date)
                    throw new InvalidOperationException("The supplier-credit application reversal date does not match its recorded reversal date.");
            }
            else
                throw new InvalidOperationException("The supplier-credit application journal is not posted or reversed.");
            return journal;
        }

        public Task<ApSupplierCreditNote> ReverseSupplierCreditNoteAsync(
            Guid companyId, Guid creditNoteId, DateTime reversalDate, Guid reversedBy, string reason,
            CancellationToken ct = default)
        {
            if (reversalDate == default || reversalDate.Date > DateTime.UtcNow.Date || reversedBy == Guid.Empty ||
                string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 1000)
                throw new InvalidOperationException("A non-future reversal date, authenticated actor and reason are required.");
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync("ap-supplier-credit:" + companyId.ToString("N") + ":" + creditNoteId.ToString("N"), token);
                var note = await _db.ApSupplierCreditNotes.FirstOrDefaultAsync(x => x.CompanyId == companyId && x.Id == creditNoteId, token)
                    ?? throw new InvalidOperationException("Supplier credit note not found.");
                await EnsureSupplierCreditPeriodOpenAsync(companyId, reversalDate, token);
                if (note.Status != ApSupplierCreditNoteStatus.Posted || !note.JournalEntryId.HasValue)
                    throw new InvalidOperationException("Only a posted supplier credit note can be reversed.");
                if (reversalDate.Date < note.CreditNoteDate.Date)
                    throw new InvalidOperationException("A credit note reversal cannot precede its posting date.");
                var activeApplications = await _db.ApSupplierCreditApplications.Where(x =>
                    x.CompanyId == companyId && x.ApSupplierCreditNoteId == note.Id && !x.ReversedAtUtc.HasValue)
                    .SumAsync(x => (decimal?)x.AppliedAmount, token) ?? 0m;
                if (note.CreditBalance != note.SupplierCreditAmount || Math.Abs(activeApplications) > 0.01m)
                    throw new InvalidOperationException("All credit applications must be reversed before the credit note.");
                // A note cannot be reversed historically before an application was
                // reversed: that would leave an allocation against a non-existent credit.
                if (await _db.ApSupplierCreditApplications.AnyAsync(x =>
                    x.CompanyId == companyId && x.ApSupplierCreditNoteId == note.Id &&
                    x.ReversedAtUtc.HasValue && x.ReversedAtUtc.Value.Date > reversalDate.Date, token))
                    throw new InvalidOperationException("A credit note reversal cannot precede the reversal of its applications.");
                var priorApplications = await _db.ApSupplierCreditApplications.Where(x =>
                    x.CompanyId == companyId && x.ApSupplierCreditNoteId == note.Id).ToListAsync(token);
                foreach (var priorApplication in priorApplications)
                {
                    var targetInvoice = await _db.ApInvoices.FirstOrDefaultAsync(x =>
                        x.CompanyId == companyId && x.Id == priorApplication.ApInvoiceId, token)
                        ?? throw new InvalidOperationException("A historical supplier-credit application target invoice is missing.");
                    var fxJournal = await ValidateSupplierCreditApplicationFxJournalAsync(
                        companyId, priorApplication, note, targetInvoice, token);
                    if (fxJournal != null && (!priorApplication.ReversedAtUtc.HasValue ||
                        fxJournal.Status != JournalStatus.Reversed ||
                        !await _db.JournalEntries.AnyAsync(x => x.CompanyId == companyId &&
                            x.ReversalOfId == fxJournal.Id && x.Status == JournalStatus.Posted &&
                            x.EntryDate.Date == priorApplication.ReversedAtUtc.Value.Date, token)))
                        throw new InvalidOperationException("A supplier credit note cannot be reversed while an application FX journal lacks its exact posted reversal evidence.");
                }
                var originalJournalPosted = await _db.JournalEntries.AnyAsync(x =>
                    x.CompanyId == companyId && x.Id == note.JournalEntryId.Value && x.Status == JournalStatus.Posted, token);
                if (!originalJournalPosted || await _db.JournalEntries.AnyAsync(x =>
                    x.CompanyId == companyId && x.ReversalOfId == note.JournalEntryId.Value &&
                    x.Status == JournalStatus.Posted, token))
                    throw new InvalidOperationException("The original supplier credit journal is not in a reversible posted state.");
                var reversal = await _gl.ReverseAsync(companyId, note.JournalEntryId.Value, reversalDate,
                    "AP supplier credit note " + note.CreditNoteNo + " reversal: " + reason.Trim(), token, reversedBy);
                note.ReversalJournalEntryId = reversal.Id;
                note.ReversedAtUtc = reversalDate;
                note.ReversedBy = reversedBy;
                note.ReversalReason = reason.Trim();
                note.Status = ApSupplierCreditNoteStatus.Reversed;
                note.CreditBalance = 0m;
                await _db.SaveChangesAsync(token);
                return note;
            }, ct);
        }

        private static bool ApJournalReversesExactly(JournalEntry original, JournalEntry reversal)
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
                    candidate.TaxCodeId == source.TaxCodeId).ToList();
                if (matches.Count != 1) return false;
                remaining.Remove(matches[0]);
            }
            return remaining.Count == 0;
        }

        private async Task EnsureInvoiceSettlementEvidenceAsync(
            Guid companyId, ApInvoice invoice, CancellationToken ct)
        {
            var supplierPayable = invoice.Total - invoice.WhtAmount;
            var sourceInvoiceJournal = invoice.JournalEntryId.HasValue
                ? await _db.JournalEntries.Include(x => x.Lines).FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Id == invoice.JournalEntryId.Value, ct)
                : null;
            var invoiceControlLine = sourceInvoiceJournal?.Lines.SingleOrDefault(x =>
                x.Narrative == "AP: " + invoice.InvoiceNo && x.Credit > 0m);
            var invoiceProjectCostCentreId = await GetProjectCostCentreIdAsync(companyId, invoice.ProjectId, ct);
            if (invoiceControlLine == null || sourceInvoiceJournal!.Source != JournalSource.AP ||
                sourceInvoiceJournal.Status != JournalStatus.Posted ||
                sourceInvoiceJournal.ReversalOfId.HasValue ||
                sourceInvoiceJournal.Reference != invoice.InvoiceNo ||
                invoiceControlLine.ProjectId != invoice.ProjectId ||
                invoiceControlLine.FundCentreId != invoice.FundCentreId ||
                invoiceControlLine.GrantId != invoice.GrantId ||
                invoiceControlLine.CostCentreId != invoiceProjectCostCentreId)
                throw new InvalidOperationException("The target invoice's exact posted AP control journal is unavailable for settlement-evidence reconciliation.");

            var targetPayments = await _db.ApPayments.Include(x => x.Allocations)
                .Where(x => x.CompanyId == companyId &&
                    x.Allocations.Any(allocation => allocation.ApInvoiceId == invoice.Id))
                .ToListAsync(ct);
            var paymentJournalIds = targetPayments.Where(x => x.JournalEntryId.HasValue)
                .Select(x => x.JournalEntryId!.Value).Distinct().ToArray();
            var paymentJournals = paymentJournalIds.Length == 0
                ? new List<JournalEntry>()
                : await _db.JournalEntries.Include(x => x.Lines).Where(x =>
                    x.CompanyId == companyId && paymentJournalIds.Contains(x.Id)).ToListAsync(ct);
            var paymentJournalsById = paymentJournals.ToDictionary(x => x.Id);
            var paymentReversals = paymentJournalIds.Length == 0
                ? new List<JournalEntry>()
                : await _db.JournalEntries.Include(x => x.Lines).Where(x =>
                    x.CompanyId == companyId && x.ReversalOfId.HasValue &&
                    paymentJournalIds.Contains(x.ReversalOfId.Value) &&
                    x.Status == JournalStatus.Posted).ToListAsync(ct);
            var paymentReversalsByOriginal = paymentReversals
                .GroupBy(x => x.ReversalOfId!.Value).ToDictionary(x => x.Key, x => x.ToList());
            var activePaymentIds = new HashSet<Guid>();
            foreach (var payment in targetPayments)
            {
                if (!payment.JournalEntryId.HasValue ||
                    !paymentJournalsById.TryGetValue(payment.JournalEntryId.Value, out var paymentJournal) ||
                    paymentJournal.Source != JournalSource.AP ||
                    paymentJournal.ReversalOfId.HasValue ||
                    paymentJournal.Reference != payment.PaymentNo ||
                    paymentJournal.EntryDate.Date != payment.PaymentDate.Date ||
                    !string.Equals(payment.Currency, invoice.Currency, StringComparison.OrdinalIgnoreCase) ||
                    payment.Allocations.Count == 0 ||
                    payment.Allocations.Any(allocation => allocation.AmountApplied <= 0m) ||
                    Math.Abs(payment.Allocations.Sum(allocation => allocation.AmountApplied) - payment.Amount) > 0.01m ||
                    paymentJournal.Lines.Count(line => line.Narrative != null &&
                        line.Narrative.StartsWith("AP settlement invoice ", StringComparison.Ordinal) &&
                        line.Debit > 0m && line.Credit == 0m) != payment.Allocations.Count ||
                    Math.Abs(paymentJournal.Lines.Where(line => line.Narrative != null &&
                        line.Narrative.StartsWith("AP settlement invoice ", StringComparison.Ordinal))
                        .Sum(line => line.Debit) - payment.Amount) > 0.01m ||
                    payment.Allocations.Any(allocation =>
                    {
                        var settlementLine = paymentJournal.Lines.SingleOrDefault(line =>
                            line.Narrative == "AP settlement invoice " + allocation.ApInvoiceId.ToString("N"));
                        return settlementLine == null || settlementLine.Debit != allocation.AmountApplied ||
                            settlementLine.Credit != 0m ||
                            allocation.ApInvoiceId == invoice.Id &&
                                (settlementLine.GlAccountId != invoiceControlLine.GlAccountId ||
                                 settlementLine.ProjectId != invoice.ProjectId ||
                                 settlementLine.FundCentreId != invoice.FundCentreId ||
                                 settlementLine.GrantId != invoice.GrantId ||
                                 settlementLine.CostCentreId != invoiceProjectCostCentreId);
                    }))
                    throw new InvalidOperationException("The target invoice has a payment allocation without an exact AP payment journal and project attribution.");
                var invoiceAdjustmentLines = paymentJournal.Lines.Where(line =>
                    line.Narrative == "Revalued AP settlement invoice " + invoice.Id.ToString("N") ||
                    line.Narrative == "Realised FX gain/loss AP settlement invoice " + invoice.Id.ToString("N"));
                if (invoiceAdjustmentLines.Any(line => line.ProjectId != invoice.ProjectId ||
                    line.FundCentreId != invoice.FundCentreId || line.GrantId != invoice.GrantId ||
                    line.CostCentreId != invoiceProjectCostCentreId))
                    throw new InvalidOperationException("The target invoice's AP revaluation and realised-FX lines must preserve its project and configured cost-centre dimensions.");

                var reversals = paymentReversalsByOriginal.GetValueOrDefault(paymentJournal.Id) ??
                    new List<JournalEntry>();
                if (paymentJournal.Status == JournalStatus.Posted && reversals.Count == 0)
                    activePaymentIds.Add(payment.Id);
                else if (paymentJournal.Status != JournalStatus.Reversed || reversals.Count != 1 ||
                    !ApJournalReversesExactly(paymentJournal, reversals[0]))
                    throw new InvalidOperationException("The target invoice has an AP payment with an invalid or incomplete reversal lifecycle.");
            }

            var paymentApplied = targetPayments.Where(x => activePaymentIds.Contains(x.Id))
                .SelectMany(x => x.Allocations).Where(x => x.ApInvoiceId == invoice.Id)
                .Sum(x => x.AmountApplied);
            var activeInvoiceCredits = await (from application in _db.ApSupplierCreditApplications
                join credit in _db.ApSupplierCreditNotes on application.ApSupplierCreditNoteId equals credit.Id
                where application.CompanyId == companyId && application.ApInvoiceId == invoice.Id &&
                    !application.ReversedAtUtc.HasValue
                select new { application.AppliedAmount, application.ApplicationDate,
                    credit.SupplierId, credit.Currency, credit.Status, credit.CreditNoteDate,
                    credit.JournalEntryId, credit.CreditNoteNo, credit.Total,
                    credit.SupplierCreditAmount, credit.ApControlAccountId, credit.ExchangeRate })
                .ToListAsync(ct);
            var activeCreditJournalIds = activeInvoiceCredits.Where(x => x.JournalEntryId.HasValue)
                .Select(x => x.JournalEntryId!.Value).Distinct().ToArray();
            var activeCreditJournals = activeCreditJournalIds.Length == 0
                ? new List<JournalEntry>()
                : await _db.JournalEntries.Include(x => x.Lines).Where(x => x.CompanyId == companyId &&
                    activeCreditJournalIds.Contains(x.Id)).ToListAsync(ct);
            var activeCreditJournalsById = activeCreditJournals.ToDictionary(x => x.Id);
            if (activeInvoiceCredits.Any(x => x.AppliedAmount <= 0m ||
                x.Status != ApSupplierCreditNoteStatus.Posted ||
                x.SupplierId != invoice.SupplierId ||
                !string.Equals(x.Currency, invoice.Currency, StringComparison.OrdinalIgnoreCase) ||
                x.ApplicationDate.Date < x.CreditNoteDate.Date ||
                x.ApplicationDate.Date < invoice.InvoiceDate.Date ||
                !x.JournalEntryId.HasValue ||
                !activeCreditJournalsById.TryGetValue(x.JournalEntryId.Value, out var sourceCreditJournal) ||
                sourceCreditJournal.Source != JournalSource.AP ||
                sourceCreditJournal.Status != JournalStatus.Posted ||
                sourceCreditJournal.ReversalOfId.HasValue ||
                sourceCreditJournal.Reference != x.CreditNoteNo ||
                sourceCreditJournal.Lines.Count < 2 ||
                sourceCreditJournal.Lines.Any(line =>
                    !string.Equals(line.Currency, x.Currency, StringComparison.OrdinalIgnoreCase) ||
                    Math.Abs(line.ExchangeRate - x.ExchangeRate) > 0.0000001m) ||
                Math.Abs(sourceCreditJournal.Lines.Sum(line => line.Debit) - x.Total) > 0.01m ||
                Math.Abs(sourceCreditJournal.Lines.Sum(line => line.Credit) - x.Total) > 0.01m ||
                Math.Abs(sourceCreditJournal.Lines.Where(line => line.GlAccountId == x.ApControlAccountId)
                    .Sum(line => line.Debit) - x.SupplierCreditAmount) > 0.01m ||
                sourceCreditJournal.Lines.Where(line => line.GlAccountId == x.ApControlAccountId)
                    .Sum(line => line.Credit) != 0m))
                throw new InvalidOperationException("The target invoice has a supplier-credit application without a valid posted source credit note.");

            var activeCreditApplied = activeInvoiceCredits.Sum(x => x.AppliedAmount);
            var evidenceOutstanding = supplierPayable - paymentApplied - activeCreditApplied;
            if (evidenceOutstanding < -0.01m ||
                Math.Abs(invoice.Outstanding - evidenceOutstanding) > 0.01m)
                throw new InvalidOperationException("The target invoice outstanding balance does not reconcile to its posted AP payments and active supplier-credit applications.");
        }

        /// <summary>
        /// Supplier-credit applications change AP subledger balances without creating a second GL
        /// journal. They must still obey the accounting-period lock shared with journal posting
        /// and period close, otherwise a closed period could be changed after certification.
        /// </summary>
        private async Task EnsureSupplierCreditPeriodOpenAsync(
            Guid companyId, DateTime applicationDate, CancellationToken ct)
        {
            var date = applicationDate.Date;
            var periodMeta = await _db.AccountingPeriods.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.CompanyId == companyId && x.StartDate.Date <= date && x.EndDate.Date >= date)
                .Select(x => new { x.Id, x.Year, x.PeriodNo })
                .SingleOrDefaultAsync(ct)
                ?? throw new InvalidOperationException("Supplier credit application date does not belong to an accounting period.");

            await _db.AcquireTransactionLockAsync(
                JournalNumbering.PeriodLockKey(companyId, periodMeta.Year, periodMeta.PeriodNo), ct);
            var period = await _db.AccountingPeriods.IgnoreQueryFilters()
                .SingleAsync(x => x.CompanyId == companyId && x.Id == periodMeta.Id, ct);
            if (period.Status != PeriodStatus.Open)
                throw new InvalidOperationException(
                    $"Supplier credit applications cannot be created or reversed in closed or locked period {period.Year}-{period.PeriodNo:D2}.");
        }

        private async Task EnsurePostedSourceGrnEvidenceAsync(
            Guid companyId, SupplierReturn supplierReturn, Guid[] supplierReturnLineIds,
            CancellationToken ct)
        {
            if (supplierReturnLineIds.Length == 0)
                throw new InvalidOperationException("A supplier credit requires source return lines.");
            var evidenced = await (from returnLine in _db.SupplierReturnLines
                join receiptLine in _db.GoodsReceiptLines on returnLine.GoodsReceiptLineId equals receiptLine.Id
                join receipt in _db.GoodsReceipts on receiptLine.GoodsReceiptId equals receipt.Id
                join movement in _db.InventoryMovements on receiptLine.InventoryMovementId equals movement.Id
                join journal in _db.JournalEntries on movement.JournalEntryId equals journal.Id
                where returnLine.CompanyId == companyId &&
                    returnLine.SupplierReturnId == supplierReturn.Id &&
                    supplierReturnLineIds.Contains(returnLine.Id) &&
                    receipt.CompanyId == companyId && receipt.Id == supplierReturn.GoodsReceiptId &&
                    receipt.PurchaseOrderId == supplierReturn.PurchaseOrderId &&
                    returnLine.InventoryItemId == receiptLine.InventoryItemId &&
                    returnLine.UnitCost == receiptLine.UnitCost &&
                    movement.CompanyId == companyId && movement.InventoryItemId == receiptLine.InventoryItemId &&
                    movement.WarehouseId == receipt.WarehouseId && movement.MovementType == MovementType.GRN && movement.Reference == receipt.GrnNo &&
                    movement.MovementDate.Date == receipt.ReceiptDate.Date &&
                    movement.Quantity == receiptLine.QuantityReceived && movement.UnitCost == receiptLine.UnitCost &&
                    movement.JournalEntryId.HasValue &&
                    journal.CompanyId == companyId && journal.Source == JournalSource.Procurement &&
                    journal.Reference == receipt.GrnNo &&
                    journal.EntryDate.Date == receipt.ReceiptDate.Date &&
                    journal.Status == JournalStatus.Posted
                select returnLine.Id).Distinct().CountAsync(ct);
            if (evidenced != supplierReturnLineIds.Distinct().Count())
                throw new InvalidOperationException("The supplier credit return lines must retain exact source GRN lines, inventory movements and posted GRN journals.");
        }
    }
}
