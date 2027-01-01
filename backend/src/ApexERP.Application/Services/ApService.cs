using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services
{
    public record ApInvoiceLineRequest(string Description, decimal Quantity, decimal UnitCost, Guid? TaxCodeId, Guid GlAccountId, Guid? InventoryItemId = null, Guid? CostCentreId = null, Guid? PurchaseOrderLineId = null);

    /// <summary>PRD Module 4 (Accounts Payable): supplier invoicing with VAT input and Withholding
    /// Tax (WHT) calculation on qualifying non-compliant suppliers, payments, and GL auto-posting.</summary>
    public partial class ApService
    {
        private readonly ApexErpDbContext _db;
        private readonly GlPostingService _gl;
        private readonly ApMatchService? _match;
        private readonly PublicSectorService? _publicSector;

        public ApService(ApexErpDbContext db, GlPostingService gl, ApMatchService? match = null, PublicSectorService? publicSector = null)
        {
            _db = db;
            _gl = gl;
            _match = match;
            _publicSector = publicSector;
        }

        public Task<ApInvoice> CreateInvoiceAsync(Guid companyId, Guid supplierId, DateTime invoiceDate,
            string currency, decimal exchangeRate, IEnumerable<ApInvoiceLineRequest> lineRequests,
            Guid? fundCentreId = null, Guid? grantId = null, Guid? commitmentId = null, CancellationToken ct = default,
            string? supplierInvoiceNo = null, Guid? purchaseOrderId = null)
        {
            // Hold the shared accounting-configuration lock before reading any source document.
            // Currency/fiscal-year changes use this same lock and recheck the full source inventory.
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                return await CreateInvoiceCoreAsync(companyId, supplierId, invoiceDate, currency, exchangeRate,
                    lineRequests, fundCentreId, grantId, commitmentId, token, supplierInvoiceNo, purchaseOrderId);
            }, ct);
        }

        private async Task<ApInvoice> CreateInvoiceCoreAsync(Guid companyId, Guid supplierId, DateTime invoiceDate,
            string currency, decimal exchangeRate, IEnumerable<ApInvoiceLineRequest> lineRequests,
            Guid? fundCentreId, Guid? grantId, Guid? commitmentId, CancellationToken ct,
            string? supplierInvoiceNo, Guid? purchaseOrderId) 
        {
            if (invoiceDate == default)
                throw new InvalidOperationException("AP invoice date is required.");
            var normalisedCurrency = (currency ?? string.Empty).Trim().ToUpperInvariant();
            if (normalisedCurrency.Length != 3 || normalisedCurrency.Any(ch => ch < 'A' || ch > 'Z'))
                throw new InvalidOperationException("AP invoice currency must be a valid three-letter ISO currency code.");
            if (exchangeRate <= 0m)
                throw new InvalidOperationException("AP invoice exchange rate must be greater than zero.");
            currency = normalisedCurrency;
            if (lineRequests == null) throw new ArgumentNullException(nameof(lineRequests));
            var requestedLines = lineRequests.ToList();
            var supplier = await _db.Suppliers.FirstOrDefaultAsync(s => s.Id == supplierId && s.CompanyId == companyId, ct)
                ?? throw new InvalidOperationException("Supplier not found.");
            if (!supplier.IsActive)
                throw new InvalidOperationException("An inactive supplier cannot be used for a new AP invoice.");
            if (supplier.PaymentTermsDays < 0)
                throw new InvalidOperationException("Supplier payment terms cannot be negative.");
            if (supplier.WhtRate < 0m || supplier.WhtRate > 1m)
                throw new InvalidOperationException("The supplier withholding-tax rate must be between zero and one.");

            Guid? projectId = null;
            Guid? projectCostCentreId = null;
            if (purchaseOrderId.HasValue)
            {
                var purchaseOrder = await _db.PurchaseOrders.FirstOrDefaultAsync(p =>
                    p.Id == purchaseOrderId.Value && p.CompanyId == companyId, ct)
                    ?? throw new InvalidOperationException("The linked purchase order was not found in this company.");
                if (purchaseOrder.Status is not (PurchaseOrderStatus.Approved or PurchaseOrderStatus.Partial or PurchaseOrderStatus.Fulfilled))
                    throw new InvalidOperationException("An AP invoice can only be linked to an approved, partially received or fulfilled purchase order.");
                if (string.IsNullOrWhiteSpace(purchaseOrder.Currency))
                    throw new InvalidOperationException("The linked legacy purchase order has no verified currency. Reconcile its contractual denomination before capturing an invoice.");
                if (!string.Equals(currency?.Trim(), purchaseOrder.Currency, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The AP invoice currency must match the immutable purchase-order currency. Record any FX difference through an approved variance process.");
                if (supplier.ProcurementVendorId != purchaseOrder.VendorId)
                    throw new InvalidOperationException("Before capturing a PO-linked AP invoice, record the explicit, same-company AP supplier to procurement vendor crosswalk in the supplier register.");
                if (fundCentreId.HasValue && fundCentreId != purchaseOrder.FundCentreId)
                    throw new InvalidOperationException("The invoice fund centre does not match its purchase order.");
                if (grantId.HasValue && grantId != purchaseOrder.GrantId)
                    throw new InvalidOperationException("The invoice grant does not match its purchase order.");

                fundCentreId ??= purchaseOrder.FundCentreId;
                grantId ??= purchaseOrder.GrantId;
                projectId = purchaseOrder.ProjectId;
                if (projectId.HasValue)
                {
                    var project = await _db.Projects.FirstOrDefaultAsync(p =>
                        p.Id == projectId.Value && p.CompanyId == companyId, ct)
                        ?? throw new InvalidOperationException("The purchase-order project no longer belongs to this company.");
                    if (invoiceDate.Date < project.StartDate.Date ||
                        (project.EndDate.HasValue && invoiceDate.Date > project.EndDate.Value.Date))
                        throw new InvalidOperationException("The AP invoice date is outside the linked project's active period.");
                    projectCostCentreId = project.CostCentreId;
                }
                var poCommitment = await _db.Commitments.FirstOrDefaultAsync(c =>
                    c.CompanyId == companyId && c.PurchaseOrderId == purchaseOrder.Id, ct);
                if (poCommitment != null)
                {
                    if (poCommitment.Status != CommitmentStatus.Active)
                        throw new InvalidOperationException("The purchase order's budget commitment is no longer active.");
                    if (poCommitment.FundCentreId != purchaseOrder.FundCentreId)
                        throw new InvalidOperationException("The purchase order and its budget commitment have inconsistent fund centres.");
                    if (commitmentId.HasValue && commitmentId != poCommitment.Id)
                        throw new InvalidOperationException("The supplied commitment does not belong to the linked purchase order.");
                    commitmentId = poCommitment.Id;
                }
                else
                {
                    if (commitmentId.HasValue)
                        throw new InvalidOperationException("The supplied budget commitment does not belong to the linked purchase order.");
                    if (purchaseOrder.FundCentreId.HasValue)
                        throw new InvalidOperationException("A public-sector purchase order must have an active budget commitment before its invoice can be captured.");
                }
            }
            else if (commitmentId.HasValue)
            {
                throw new InvalidOperationException("A commitment-linked AP invoice must reference its purchase order.");
            }

            if (fundCentreId.HasValue && !await _db.FundCentres.AnyAsync(f =>
                f.Id == fundCentreId.Value && f.CompanyId == companyId && !f.IsClosed, ct))
                throw new InvalidOperationException("Invoice fund centre is closed or does not belong to this company.");

            if (requestedLines.Count == 0)
                throw new InvalidOperationException("An AP invoice must contain at least one line.");
            if (requestedLines.Any(line => string.IsNullOrWhiteSpace(line.Description) ||
                line.Quantity <= 0m || line.UnitCost < 0m ||
                (line.TaxCodeId.HasValue && line.TaxCodeId.Value == Guid.Empty) ||
                (line.GlAccountId == Guid.Empty)))
                throw new InvalidOperationException("AP invoice lines require a description, positive quantity, non-negative unit cost and valid account references.");

            string? normalizedSupplierInvoiceNo = null;
            if (!string.IsNullOrWhiteSpace(supplierInvoiceNo))
            {
                normalizedSupplierInvoiceNo = ApexERP.Domain.Controls.ValuationRules.NormaliseInvoiceNo(supplierInvoiceNo);
                if (string.IsNullOrWhiteSpace(normalizedSupplierInvoiceNo))
                    throw new InvalidOperationException("The supplier invoice number must contain at least one letter or digit.");
            }

            var taxCodeIds = requestedLines.Where(l => l.TaxCodeId.HasValue).Select(l => l.TaxCodeId!.Value).Distinct().ToList();
            var taxCodes = await _db.TaxCodes.Where(t => t.CompanyId == companyId && taxCodeIds.Contains(t.Id) &&
                t.IsActive && t.EffectiveFrom <= invoiceDate && (!t.EffectiveTo.HasValue || t.EffectiveTo >= invoiceDate))
                .ToDictionaryAsync(t => t.Id, ct);
            if (taxCodeIds.Any(id => !taxCodes.ContainsKey(id)))
                throw new InvalidOperationException("One or more selected tax codes are inactive or not effective on the invoice date.");

            var poLinesForInvoice = purchaseOrderId.HasValue
                ? await _db.PurchaseOrderLines.Where(x => x.PurchaseOrderId == purchaseOrderId.Value).ToListAsync(ct)
                : new List<PurchaseOrderLine>();
            var lines = new List<ApInvoiceLine>();
            decimal subtotal = 0, vatTotal = 0;
            foreach (var lr in requestedLines)
            {
                if (projectCostCentreId.HasValue && lr.CostCentreId.HasValue &&
                    lr.CostCentreId != projectCostCentreId)
                    throw new InvalidOperationException("An AP invoice line cost centre must match its linked project's configured cost centre.");
                var lineCostCentreId = lr.CostCentreId ?? projectCostCentreId;
                if (lineCostCentreId.HasValue && !await _db.CostCentres.AnyAsync(x =>
                    x.Id == lineCostCentreId.Value && x.CompanyId == companyId && x.IsActive, ct))
                    throw new InvalidOperationException("Invoice line cost centre is not active in this company.");
                Guid? purchaseOrderLineId = lr.PurchaseOrderLineId;
                if (purchaseOrderLineId.HasValue)
                {
                    var poLine = poLinesForInvoice.SingleOrDefault(x => x.Id == purchaseOrderLineId.Value);
                    if (poLine == null || lr.InventoryItemId != poLine.InventoryItemId)
                        throw new InvalidOperationException("An AP invoice line must reference a purchase-order line for the same inventory item and linked purchase order.");
                }
                else if (purchaseOrderId.HasValue && lr.InventoryItemId.HasValue)
                {
                    var itemPoLines = poLinesForInvoice.Where(x => x.InventoryItemId == lr.InventoryItemId.Value).ToList();
                    // Preserve compatibility for unambiguous legacy callers. Duplicate item lines
                    // require an explicit PO-line selection; matching will fail closed otherwise.
                    if (itemPoLines.Count == 1) purchaseOrderLineId = itemPoLines[0].Id;
                }
                else if (purchaseOrderLineId.HasValue)
                    throw new InvalidOperationException("A purchase-order line reference requires a linked purchase order.");

                var lineSubtotal = JournalValidator.Round(lr.Quantity * lr.UnitCost);
                var rate = lr.TaxCodeId.HasValue && taxCodes.TryGetValue(lr.TaxCodeId.Value, out var tc) ? tc.Rate : 0m;
                var lineVat = JournalValidator.Round(lineSubtotal * rate);
                subtotal += lineSubtotal;
                vatTotal += lineVat;

                lines.Add(new ApInvoiceLine
                {
                    Description = lr.Description,
                    Quantity = lr.Quantity,
                    UnitCost = lr.UnitCost,
                    TaxCodeId = lr.TaxCodeId,
                    LineSubtotal = lineSubtotal,
                    LineVat = lineVat,
                    LineTotal = lineSubtotal + lineVat,
                    GlAccountId = lr.GlAccountId,
                    InventoryItemId = lr.InventoryItemId,
                    PurchaseOrderLineId = purchaseOrderLineId,
                    CostCentreId = lineCostCentreId
                });
            }

            // WHT is applied on the VAT-exclusive amount for qualifying suppliers per ZIMRA rules.
            var whtAmount = supplier.WhtApplicable ? JournalValidator.Round(subtotal * supplier.WhtRate) : 0m;
            var total = subtotal + vatTotal;

            var invoice = new ApInvoice
            {
                CompanyId = companyId,
                InvoiceNo = string.Empty,
                SupplierId = supplierId,
                InvoiceDate = invoiceDate,
                DueDate = invoiceDate.AddDays(supplier.PaymentTermsDays),
                Currency = normalisedCurrency ?? throw new InvalidOperationException("A valid AP invoice currency is required."),
                ExchangeRate = exchangeRate,
                Subtotal = subtotal,
                VatAmount = vatTotal,
                WhtAmount = whtAmount,
                Total = total,
                Outstanding = total - whtAmount, // WHT withheld from supplier, reduces amount owed to them
                Status = InvoiceStatus.Draft,
                FundCentreId = fundCentreId,
                GrantId = grantId,
                ProjectId = projectId,
                CommitmentId = commitmentId,
                SupplierInvoiceNo = string.IsNullOrWhiteSpace(supplierInvoiceNo) ? null : supplierInvoiceNo.Trim(),
                PurchaseOrderId = purchaseOrderId,
                MatchStatus = purchaseOrderId.HasValue ? "Pending" : "NotRequired",
                Lines = lines
            };
            await _db.InTransactionAsync(async token =>
            {
                // Generate the document number inside the same transaction as its insert;
                // GenerateNoAsync uses a transaction-scoped company/prefix lock.
                invoice.InvoiceNo = await GenerateNoAsync(companyId, "PINV", token);
                // Acquire duplicate-detection locks in a stable order. Invoice-number
                // identity and same-supplier/same-date/same-amount heuristics are separate
                // keys because either condition can identify a likely duplicate.
                if (normalizedSupplierInvoiceNo != null)
                    await _db.AcquireTransactionLockAsync(
                        $"ap-supplier-invoice-no:{companyId:N}:{supplierId:N}:{normalizedSupplierInvoiceNo}", token);
                var amountDateKey = invoiceDate.Date.ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture)
                    + ":" + currency + ":" + total.ToString("G29", System.Globalization.CultureInfo.InvariantCulture);
                await _db.AcquireTransactionLockAsync(
                    $"ap-supplier-invoice-amount-date:{companyId:N}:{supplierId:N}:{amountDateKey}", token);

                var supplierInvoices = await _db.ApInvoices.Where(i =>
                    i.CompanyId == companyId && i.SupplierId == supplierId &&
                    i.Status != InvoiceStatus.Cancelled).ToListAsync(token);
                var concurrentDuplicate = supplierInvoices.FirstOrDefault(i =>
                    ApexERP.Domain.Controls.ValuationRules.LikelyDuplicate(
                        i.SupplierInvoiceNo, i.Total, i.Currency, i.InvoiceDate,
                        supplierInvoiceNo, total, currency, invoiceDate));
                if (concurrentDuplicate != null)
                {
                    var duplicateNumber = normalizedSupplierInvoiceNo != null &&
                        ApexERP.Domain.Controls.ValuationRules.NormaliseInvoiceNo(concurrentDuplicate.SupplierInvoiceNo) ==
                        normalizedSupplierInvoiceNo;
                    throw new InvalidOperationException(duplicateNumber
                        ? $"Supplier invoice {supplierInvoiceNo} has already been captured as {concurrentDuplicate.InvoiceNo}."
                        : $"Supplier invoice for {supplier.Name} with amount {total} on {invoiceDate:yyyy-MM-dd} appears to duplicate existing invoice {concurrentDuplicate.InvoiceNo}.");
                }

                _db.ApInvoices.Add(invoice);
                await _db.SaveChangesAsync(token);
            }, ct);
            return invoice;
        }

        /// <summary>Posts PO-linked inventory lines to GRNI (with purchase-price variance separated), non-PO lines to their
        /// selected expense/asset accounts, Dr VAT Input, Cr Trade Creditors net of WHT, and Cr WHT Payable.
        /// If the invoice carries a FundCentreId/GrantId, every GL line is tagged with them so Public
        /// Sector budget utilisation and Grant budget-vs-actual reporting pick up the actual spend.</summary>
        public Task<ApInvoice> PostInvoiceAsync(Guid companyId, Guid invoiceId, Guid apControlAccountId,
            Guid vatInputAccountId, Guid whtPayableAccountId, CancellationToken ct = default)
        {
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                var invoice = await _db.ApInvoices.Include(i => i.Lines)
                    .FirstOrDefaultAsync(i => i.Id == invoiceId && i.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Invoice not found.");

                // Posting and match override share these locks. Reload after waiting so a
                // concurrent reviewer cannot post from a stale invoice or PO-line snapshot.
                await _db.AcquireTransactionLockAsync($"ap-match:invoice:{companyId:N}:{invoiceId:N}", token);
                if (invoice.PurchaseOrderId.HasValue)
                    await _db.AcquireTransactionLockAsync(
                        $"purchase-order:{companyId:N}:{invoice.PurchaseOrderId.Value:N}", token);
                await _db.Entry(invoice).ReloadAsync(token);
                _db.Entry(invoice).Collection(x => x.Lines).IsLoaded = false;
                await _db.Entry(invoice).Collection(x => x.Lines).LoadAsync(token);
                if (invoice.Status != InvoiceStatus.Draft)
                    throw new InvalidOperationException("Only draft invoices can be posted.");
                var supplier = await _db.Suppliers.FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Id == invoice.SupplierId, token)
                    ?? throw new InvalidOperationException("The AP invoice supplier no longer belongs to this company.");
                if (!supplier.IsActive)
                    throw new InvalidOperationException("An AP invoice cannot be posted while its supplier is inactive.");
                var approvedVatMappings = new List<TaxAccountMapping>();
                var approvedVatRates = new Dictionary<Guid, decimal>();
                TaxAccountMapping? approvedWhtMapping = null;

                if (invoice.VatAmount > 0m)
                {
                    var taxableLines = invoice.Lines.Where(x => x.LineVat > 0m).ToList();
                    if (taxableLines.Count == 0 || taxableLines.Any(x => !x.TaxCodeId.HasValue))
                        throw new InvalidOperationException("Every VAT-bearing AP invoice line must identify its tax code.");
                    var taxCodeIds = taxableLines.Select(x => x.TaxCodeId!.Value).Distinct().ToArray();
                    var taxCodes = await _db.TaxCodes.Where(x => x.CompanyId == companyId && taxCodeIds.Contains(x.Id)).ToListAsync(token);
                    if (taxCodes.Count != taxCodeIds.Length || taxCodes.Any(x => !x.IsActive || x.Type != TaxType.VAT ||
                        x.EffectiveFrom.Date > invoice.InvoiceDate.Date || (x.EffectiveTo.HasValue && x.EffectiveTo.Value.Date < invoice.InvoiceDate.Date)))
                        throw new InvalidOperationException("AP invoice VAT requires active, company-owned VAT tax codes effective on the invoice date.");
                    approvedVatRates = taxCodes.ToDictionary(x => x.Id, x => x.Rate);
                    foreach (var line in taxableLines)
                    {
                        var taxCode = taxCodes.Single(x => x.Id == line.TaxCodeId!.Value);
                        var expectedVat = decimal.Round(line.LineSubtotal * taxCode.Rate, 2, MidpointRounding.AwayFromZero);
                        if (Math.Abs(expectedVat - line.LineVat) > 0.01m)
                            throw new InvalidOperationException("An AP invoice line VAT amount does not agree with its effective tax-code rate.");
                    }
                    if (taxableLines.Sum(x => x.LineVat) != invoice.VatAmount ||
                        invoice.Lines.Sum(x => x.LineSubtotal) != invoice.Subtotal)
                        throw new InvalidOperationException("AP invoice line tax and subtotal amounts must reconcile exactly to the invoice header.");
                    var mappingCandidates = await _db.TaxAccountMappings.Where(x =>
                        x.CompanyId == companyId && x.Purpose == "AP-VAT-INPUT" &&
                        x.TaxCodeId.HasValue && taxCodeIds.Contains(x.TaxCodeId.Value) &&
                        x.Status == TaxConfigurationStatus.Approved && x.EffectiveFrom <= invoice.InvoiceDate &&
                        (!x.EffectiveTo.HasValue || x.EffectiveTo.Value > invoice.InvoiceDate))
                        .ToListAsync(token);
                    var mappings = mappingCandidates.GroupBy(x => x.TaxCodeId)
                        .Select(g => g.OrderByDescending(x => x.EffectiveFrom).ThenByDescending(x => x.VersionNumber).First()).ToList();
                    approvedVatMappings = mappings;
                    if (mappings.Count != taxCodeIds.Length ||
                        mappings.Select(x => x.TaxCodeId).Distinct().Count() != taxCodeIds.Length ||
                        mappings.Any(x => x.GlAccountId != vatInputAccountId))
                        throw new InvalidOperationException("Each AP VAT tax code requires one approved, effective AP-VAT-INPUT account mapping matching the requested control account.");
                    var taxAccount = await _db.GlAccounts.SingleOrDefaultAsync(x =>
                        x.Id == vatInputAccountId && x.CompanyId == companyId && x.IsActive && x.IsPostable, token);
                    if (taxAccount == null || taxAccount.Type != GlAccountType.Asset)
                        throw new InvalidOperationException("VAT input must post to an active, postable asset account belonging to this company.");
                    invoice.VatInputAccountId = taxAccount.Id;
                }
                if (invoice.WhtAmount > 0m)
                {
                    approvedWhtMapping = await _db.TaxAccountMappings.Where(x =>
                        x.CompanyId == companyId && x.Purpose == "AP-WHT-PAYABLE" && x.TaxType == TaxType.WHT &&
                        !x.TaxCodeId.HasValue && x.Status == TaxConfigurationStatus.Approved &&
                        x.EffectiveFrom <= invoice.InvoiceDate && (!x.EffectiveTo.HasValue || x.EffectiveTo.Value > invoice.InvoiceDate))
                        .OrderByDescending(x => x.EffectiveFrom).ThenByDescending(x => x.VersionNumber).FirstOrDefaultAsync(token);
                    if (approvedWhtMapping == null || approvedWhtMapping.GlAccountId != whtPayableAccountId)
                        throw new InvalidOperationException("AP withholding requires one approved, effective AP-WHT-PAYABLE mapping matching the requested control account.");
                    var taxAccount = await _db.GlAccounts.SingleOrDefaultAsync(x =>
                        x.Id == whtPayableAccountId && x.CompanyId == companyId && x.IsActive && x.IsPostable, token);
                    if (taxAccount == null || taxAccount.Type != GlAccountType.Liability)
                        throw new InvalidOperationException("WHT payable must post to an active, postable liability account belonging to this company.");
                    invoice.WhtPayableAccountId = taxAccount.Id;
                }

                if (_match != null && invoice.PurchaseOrderId != null)
                {
                    var result = await _match.EvaluateAndStoreAsync(companyId, invoice, token);
                    if (result.Outcome == ApexERP.Domain.Controls.MatchOutcome.Discrepancy &&
                        invoice.MatchStatus == "Discrepancy")
                    {
                        // Commit the review result while leaving the invoice Draft and creating
                        // no journal. Throwing here would roll back the very discrepancy record
                        // that the AP team needs to investigate and authorise.
                        await _db.SaveChangesAsync(token);
                        return invoice;
                    }
                }

                if (invoice.CommitmentId.HasValue)
                {
                    if (_publicSector == null)
                        throw new InvalidOperationException("Public-sector commitment realisation is not configured.");
                    if (!invoice.PurchaseOrderId.HasValue || !invoice.FundCentreId.HasValue)
                        throw new InvalidOperationException("A commitment-linked invoice must retain its purchase order and fund centre.");
                    var commitment = await _db.Commitments.FirstOrDefaultAsync(c =>
                        c.CompanyId == companyId && c.Id == invoice.CommitmentId.Value, token)
                        ?? throw new InvalidOperationException("The linked budget commitment was not found.");
                    if (commitment.PurchaseOrderId != invoice.PurchaseOrderId.Value ||
                        commitment.FundCentreId != invoice.FundCentreId.Value)
                        throw new InvalidOperationException("The invoice purchase order and fund centre do not match its commitment.");
                }

                var glLines = new List<GlLineRequest>();
                Guid? projectCostCentreId = null;
                if (invoice.ProjectId.HasValue)
                {
                    var project = await _db.Projects.FirstOrDefaultAsync(p =>
                        p.Id == invoice.ProjectId.Value && p.CompanyId == companyId, token)
                        ?? throw new InvalidOperationException("The AP invoice project no longer belongs to this company.");
                    projectCostCentreId = project.CostCentreId;
                }
                if (invoice.PurchaseOrderId.HasValue)
                {
                    if (invoice.Lines.Any(l => !l.InventoryItemId.HasValue))
                        throw new InvalidOperationException("Every line on a PO-linked inventory invoice must identify its inventory item for GRNI clearing.");

                    var purchaseOrder = await _db.PurchaseOrders.FirstOrDefaultAsync(p =>
                        p.Id == invoice.PurchaseOrderId.Value && p.CompanyId == companyId, token)
                        ?? throw new InvalidOperationException("The linked purchase order was not found.");
                    if (_db.CurrentCompanyId != companyId)
                        throw new InvalidOperationException("The active company context does not match the AP invoice company.");
                    var company = await _db.Companies.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == companyId, token)
                        ?? throw new InvalidOperationException("Company not found.");
                    if (string.IsNullOrWhiteSpace(purchaseOrder.Currency) ||
                        !string.Equals(purchaseOrder.Currency, invoice.Currency, StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(invoice.Currency, company.FunctionalCurrency, StringComparison.OrdinalIgnoreCase) ||
                        invoice.ExchangeRate != 1m)
                        throw new InvalidOperationException("PO-linked inventory invoices must use the purchase-order and company functional currency. Foreign-currency inventory GRN/GRNI accounting is not yet enabled.");

                    var purchaseOrderLines = await _db.PurchaseOrderLines
                        .Where(l => l.PurchaseOrderId == purchaseOrder.Id).ToListAsync(token);
                    var otherInvoices = await _db.ApInvoices.Include(i => i.Lines)
                        .Where(i => i.CompanyId == companyId && i.PurchaseOrderId == purchaseOrder.Id &&
                            i.Id != invoice.Id && i.Status != InvoiceStatus.Cancelled).ToListAsync(token);
                    var grniAccountId = await ResolveInventoryAccountAsync(companyId,
                        "inventory.accounting.grniAccountId", GlAccountType.Liability, "GRNI liability", token);

                    otherInvoices = otherInvoices.Where(i =>
                        i.Status != InvoiceStatus.Draft && i.Status != InvoiceStatus.Cancelled).ToList();
                    var poLinesById = purchaseOrderLines.ToDictionary(x => x.Id);
                    PurchaseOrderLine ResolvePoLine(ApInvoiceLine line)
                    {
                        if (line.PurchaseOrderLineId.HasValue)
                        {
                            if (!poLinesById.TryGetValue(line.PurchaseOrderLineId.Value, out var attributed))
                                throw new InvalidOperationException("An invoice line references a purchase-order line outside the linked order.");
                            if (line.InventoryItemId.HasValue && line.InventoryItemId.Value != attributed.InventoryItemId)
                                throw new InvalidOperationException("The invoice line inventory item does not match its attributed purchase-order line.");
                            return attributed;
                        }

                        var candidates = purchaseOrderLines.Where(x => x.InventoryItemId == line.InventoryItemId).ToList();
                        if (candidates.Count != 1)
                            throw new InvalidOperationException("An invoice line must be attributed to an exact purchase-order line before posting; legacy item-only attribution is ambiguous.");
                        return candidates[0];
                    }

                    var previousQuantityByPoLine = otherInvoices.SelectMany(x => x.Lines)
                        .GroupBy(ResolvePoLine).ToDictionary(x => x.Key.Id, x => x.Sum(y => y.Quantity));
                    var currentResolved = new List<(ApInvoiceLine Line, PurchaseOrderLine PoLine)>();
                    foreach (var line in invoice.Lines)
                    {
                        var poLine = ResolvePoLine(line);
                        line.PurchaseOrderLineId = poLine.Id;
                        line.InventoryItemId ??= poLine.InventoryItemId;
                        currentResolved.Add((line, poLine));
                    }

                    foreach (var group in currentResolved.GroupBy(x => x.PoLine.Id))
                    {
                        var poLine = group.First().PoLine;
                        var currentQuantity = group.Sum(x => x.Line.Quantity);
                        var previouslyInvoicedQuantity = previousQuantityByPoLine.GetValueOrDefault(group.Key);
                        if (currentQuantity > poLine.QuantityReceived - previouslyInvoicedQuantity + 0.0001m)
                            throw new InvalidOperationException($"Invoice quantity for purchase-order line {poLine.Id:N} exceeds received, unbilled quantity.");
                    }

                    Guid? varianceAccountId = null;
                    foreach (var group in currentResolved.GroupBy(x => new
                    {
                        x.PoLine.Id,
                        CostCentreId = x.Line.CostCentreId ?? projectCostCentreId
                    }))
                    {
                        var poLine = group.First().PoLine;
                        var invoiceQuantity = group.Sum(x => x.Line.Quantity);
                        var grniClearingAmount = decimal.Round(invoiceQuantity * poLine.UnitCost, 6);
                        var invoiceLineAmount = group.Sum(x => x.Line.LineSubtotal);
                        var priceVariance = decimal.Round(invoiceLineAmount - grniClearingAmount, 6);
                        glLines.Add(new GlLineRequest(grniAccountId, grniClearingAmount, 0m, invoice.Currency,
                            invoice.ExchangeRate, group.Key.CostCentreId,
                            $"GRNI clearing for purchase-order line {poLine.Id:N}",
                            invoice.FundCentreId, invoice.GrantId, ProjectId: invoice.ProjectId));
                        if (priceVariance > 0.0001m)
                        {
                            varianceAccountId ??= await ResolveInventoryAccountAsync(companyId,
                                "inventory.accounting.purchasePriceVarianceAccountId", GlAccountType.Expense,
                                "purchase price variance expense", token);
                            glLines.Add(new GlLineRequest(varianceAccountId.Value, priceVariance, 0m, invoice.Currency,
                                invoice.ExchangeRate, group.Key.CostCentreId,
                                $"Purchase price variance for purchase-order line {poLine.Id:N}",
                                invoice.FundCentreId, invoice.GrantId, ProjectId: invoice.ProjectId));
                        }
                        else if (priceVariance < -0.0001m)
                        {
                            varianceAccountId ??= await ResolveInventoryAccountAsync(companyId,
                                "inventory.accounting.purchasePriceVarianceAccountId", GlAccountType.Expense,
                                "purchase price variance expense", token);
                            glLines.Add(new GlLineRequest(varianceAccountId.Value, 0m, -priceVariance, invoice.Currency,
                                invoice.ExchangeRate, group.Key.CostCentreId,
                                $"Purchase price variance for purchase-order line {poLine.Id:N}",
                                invoice.FundCentreId, invoice.GrantId, ProjectId: invoice.ProjectId));
                        }
                    }
                }
                else
                {
                    foreach (var group in invoice.Lines.GroupBy(l => new
                    {
                        l.GlAccountId,
                        CostCentreId = l.CostCentreId ?? projectCostCentreId
                    }))
                        glLines.Add(new GlLineRequest(group.Key.GlAccountId, group.Sum(l => l.LineSubtotal), 0, invoice.Currency,
                            invoice.ExchangeRate, group.Key.CostCentreId, "Purchase expense/asset", invoice.FundCentreId, invoice.GrantId, ProjectId: invoice.ProjectId));
                }
                if (invoice.VatAmount > 0)
                {
                    foreach (var taxCodeId in invoice.Lines.Where(x => x.LineVat > 0m).Select(x => x.TaxCodeId!.Value).Distinct())
                    {
                        var taxAmount = invoice.Lines.Where(x => x.TaxCodeId == taxCodeId).Sum(x => x.LineVat);
                        glLines.Add(new GlLineRequest(vatInputAccountId, taxAmount, 0, invoice.Currency,
                            invoice.ExchangeRate, projectCostCentreId, "VAT input", invoice.FundCentreId, invoice.GrantId,
                            taxCodeId, invoice.ProjectId));
                    }
                }
                if (invoice.WhtAmount > 0)
                    glLines.Add(new GlLineRequest(whtPayableAccountId, 0, invoice.WhtAmount, invoice.Currency,
                        invoice.ExchangeRate, projectCostCentreId, "WHT withheld, payable to ZIMRA",
                        invoice.FundCentreId, invoice.GrantId, ProjectId: invoice.ProjectId));
                glLines.Add(new GlLineRequest(apControlAccountId, 0, invoice.Total - invoice.WhtAmount, invoice.Currency, invoice.ExchangeRate, projectCostCentreId, $"AP: {invoice.InvoiceNo}", invoice.FundCentreId, invoice.GrantId, ProjectId: invoice.ProjectId));

                var journal = await _gl.PostAsync(companyId, invoice.InvoiceDate, JournalSource.AP,
                    $"AP Invoice {invoice.InvoiceNo}", invoice.InvoiceNo, glLines, token);
                invoice.JournalEntryId = journal.Id;
                if (invoice.VatAmount > 0m)
                {
                    foreach (var taxCodeId in invoice.Lines.Where(x => x.LineVat > 0m).Select(x => x.TaxCodeId!.Value).Distinct())
                    {
                        var mapping = approvedVatMappings.Single(x => x.TaxCodeId == taxCodeId);
                        var journalLine = journal.Lines.Single(x => x.TaxCodeId == taxCodeId &&
                            x.GlAccountId == mapping.GlAccountId && x.Debit ==
                            invoice.Lines.Where(l => l.TaxCodeId == taxCodeId).Sum(l => l.LineVat));
                        foreach (var invoiceLine in invoice.Lines.Where(x => x.TaxCodeId == taxCodeId && x.LineVat > 0m))
                        {
                            _db.InvoiceTaxComponents.Add(new InvoiceTaxComponent
                            {
                                CompanyId = companyId, InvoiceKind = "AP", InvoiceId = invoice.Id,
                                InvoiceLineId = invoiceLine.Id, TaxCodeId = taxCodeId, TaxType = TaxType.VAT,
                                TaxableBase = invoiceLine.LineSubtotal,
                                Rate = approvedVatRates[taxCodeId],
                                Amount = invoiceLine.LineVat, GlAccountId = mapping.GlAccountId,
                                TaxAccountMappingId = mapping.Id, MappingVersionNumber = mapping.VersionNumber,
                                JournalEntryId = journal.Id, JournalLineId = journalLine.Id
                            });
                        }
                    }
                }
                if (invoice.WhtAmount > 0m)
                {
                    var whtMapping = approvedWhtMapping ?? throw new InvalidOperationException("The approved WHT mapping changed before posting.");
                    var journalLine = journal.Lines.Single(x => x.GlAccountId == whtMapping.GlAccountId &&
                        x.Credit == invoice.WhtAmount && x.TaxCodeId == null);
                    // The draft's WHT amount is the captured tax basis. Do not silently
                    // substitute a supplier rate edited after invoice capture.
                    var rate = invoice.Subtotal > 0m
                        ? JournalValidator.Round(invoice.WhtAmount / invoice.Subtotal)
                        : 0m;
                    _db.InvoiceTaxComponents.Add(new InvoiceTaxComponent
                    {
                        CompanyId = companyId, InvoiceKind = "AP", InvoiceId = invoice.Id,
                        TaxType = TaxType.WHT, TaxableBase = invoice.Subtotal, Rate = rate,
                        Amount = invoice.WhtAmount, GlAccountId = whtMapping.GlAccountId,
                        TaxAccountMappingId = whtMapping.Id, MappingVersionNumber = whtMapping.VersionNumber,
                        JournalEntryId = journal.Id, JournalLineId = journalLine.Id
                    });
                }
                invoice.Status = InvoiceStatus.Posted;
                await _db.SaveChangesAsync(token);

                if (invoice.CommitmentId.HasValue)
                    await _publicSector!.RealiseCommitmentAsync(companyId, invoice.CommitmentId.Value,
                        decimal.Round(invoice.Subtotal * invoice.ExchangeRate, 2, MidpointRounding.AwayFromZero), token,
                        $"AP:{invoice.InvoiceNo}:{invoice.Id:D}");

                return invoice;
            }, ct);
        }

        /// <summary>Atomically reverses an unpaid posted AP invoice and its commitment realisation.</summary>
        public Task<ApInvoice> ReverseInvoiceAsync(Guid companyId, Guid invoiceId, DateTime reversalDate, string reason, Guid? userId = null, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 1000)
                throw new InvalidOperationException("A reversal reason between 1 and 1000 characters is required.");
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync($"ap-invoice-reversal:{companyId:N}:{invoiceId:N}", token);
                await _db.AcquireTransactionLockAsync($"ap-settlement:{companyId:N}:{invoiceId:N}", token);
                var invoice = await _db.ApInvoices.Include(x => x.Lines).FirstOrDefaultAsync(x => x.CompanyId == companyId && x.Id == invoiceId, token)
                    ?? throw new InvalidOperationException("AP invoice not found.");
                if (invoice.Status == InvoiceStatus.Cancelled || invoice.ReversalJournalEntryId.HasValue)
                    throw new InvalidOperationException("This AP invoice has already been reversed.");
                if (invoice.Status != InvoiceStatus.Posted || !invoice.JournalEntryId.HasValue)
                    throw new InvalidOperationException("Only a posted, unpaid AP invoice with its original GL journal can be reversed.");
                var hasPayments = await _db.ApPaymentAllocations.AnyAsync(x => x.ApInvoiceId == invoiceId, token);
                var hasComponentSettlements = await _db.SettlementComponentAllocations.AnyAsync(x => x.CompanyId == companyId && x.SettlementKind == "AP" && x.InvoiceId == invoiceId, token);
                var hasSupplierFinanceProviderPayments = await (
                    from liability in _db.SupplierFinanceLiabilities
                    join providerPayment in _db.SupplierFinanceProviderPayments
                        on liability.Id equals providerPayment.SupplierFinanceLiabilityId
                    where liability.CompanyId == companyId && liability.ApInvoiceId == invoiceId &&
                        providerPayment.CompanyId == companyId
                    select providerPayment.Id).AnyAsync(token);
                if (hasPayments || hasComponentSettlements || hasSupplierFinanceProviderPayments ||
                    invoice.Outstanding != invoice.Total - invoice.WhtAmount)
                    throw new InvalidOperationException(
                        "An AP invoice cannot be reversed after supplier payments, settlement-component allocations or finance-provider payments. Unwind each linked settlement through its controlled workflow first.");
                var actorId = userId ?? _db.CurrentUserId ?? throw new InvalidOperationException("An authenticated actor is required to reverse an AP invoice.");
                if (invoice.PurchaseOrderId.HasValue)
                {
                    // Serialize reversal with receipt returns and invoice posting. Both use the
                    // same PO lock before calculating available received/invoiced quantities.
                    await _db.AcquireTransactionLockAsync(
                        $"purchase-order:{companyId:N}:{invoice.PurchaseOrderId.Value:N}", token);
                    await ProcurementPaymentMilestoneGuard.EnsureInvoiceNotCertifiedForReversalAsync(
                        _db, companyId, invoice.PurchaseOrderId.Value, invoice.Id, token);
                }
                // A supplier credit note is a separate posted AP subledger/GL event against this
                // invoice. Reversing the source invoice while any draft or posted note remains
                // active would orphan that credit chain. The PO lock above serializes this check
                // with credit-note creation and posting for PO-backed invoices.
                var hasActiveSupplierCreditNotes = await _db.ApSupplierCreditNotes.AnyAsync(x =>
                    x.CompanyId == companyId && x.ApInvoiceId == invoice.Id &&
                    x.Status != ApSupplierCreditNoteStatus.Reversed, token);
                if (hasActiveSupplierCreditNotes)
                    throw new InvalidOperationException(
                        "An AP invoice with an active supplier credit note cannot be reversed. Reverse or cancel the supplier credit note first.");
                // Reversed credit notes still form part of the invoice's dated source history.
                // Do not allow the invoice reversal to be backdated before a credit-note reversal,
                // otherwise the later credit-note reversal would recreate AP against a cancelled invoice.
                var latestSupplierCreditReversalDate = await _db.ApSupplierCreditNotes
                    .Where(x => x.CompanyId == companyId && x.ApInvoiceId == invoice.Id && x.ReversedAtUtc.HasValue)
                    .Select(x => x.ReversedAtUtc)
                    .MaxAsync(token);
                if (latestSupplierCreditReversalDate.HasValue &&
                    reversalDate.Date < latestSupplierCreditReversalDate.Value.Date)
                    throw new InvalidOperationException(
                        "An AP invoice reversal cannot precede the reversal date of a linked supplier credit note.");
                var hasActiveSupplierCreditApplications = await _db.ApSupplierCreditApplications.AnyAsync(x =>
                    x.CompanyId == companyId && x.ApInvoiceId == invoice.Id &&
                    !x.ReversedAtUtc.HasValue, token);
                if (hasActiveSupplierCreditApplications)
                    throw new InvalidOperationException(
                        "An AP invoice with active supplier credit applications cannot be reversed. Reverse the credit applications first.");
                // A reversed credit application still has a dated source effect on its target
                // invoice. Do not backdate the target invoice reversal before that application
                // reversal, or the later application reversal would restore AP on a cancelled invoice.
                var latestCreditApplicationReversalDate = await _db.ApSupplierCreditApplications
                    .Where(x => x.CompanyId == companyId && x.ApInvoiceId == invoice.Id && x.ReversedAtUtc.HasValue)
                    .Select(x => x.ReversedAtUtc)
                    .MaxAsync(token);
                if (latestCreditApplicationReversalDate.HasValue &&
                    reversalDate.Date < latestCreditApplicationReversalDate.Value.Date)
                    throw new InvalidOperationException(
                        "An AP invoice reversal cannot precede the reversal date of a linked supplier credit application.");
                var reversal = await _gl.ReverseAsync(companyId, invoice.JournalEntryId.Value, reversalDate,
                    $"AP invoice {invoice.InvoiceNo} reversal: {reason.Trim()}", token, actorId);
                if (invoice.CommitmentId.HasValue)
                {
                    if (_publicSector == null) throw new InvalidOperationException("Public-sector commitment reversal is not configured; the invoice reversal has been rolled back.");
                    await _publicSector.ReverseCommitmentRealisationAsync(companyId, invoice.CommitmentId.Value,
                        $"AP:{invoice.InvoiceNo}:{invoice.Id:D}", $"Reversal of AP invoice {invoice.InvoiceNo}: {reason.Trim()}", actorId, token);
                }
                invoice.ReversalJournalEntryId = reversal.Id;
                invoice.ReversedAtUtc = DateTime.SpecifyKind(reversalDate.Date, DateTimeKind.Utc);
                invoice.ReversedBy = actorId;
                invoice.ReversalReason = reason.Trim();
                invoice.Status = InvoiceStatus.Cancelled;
                invoice.Outstanding = 0m;
                await _db.SaveChangesAsync(token);
                return invoice;
            }, ct);
        }

        public Task<JournalEntry> ReversePaymentAsync(Guid companyId, Guid paymentId,
            DateTime reversalDate, string reason, Guid reversedBy, CancellationToken ct = default,
            string? reversalBankReference = null)
        {
            if (reversalDate == default || reversalDate.Date > DateTime.UtcNow.Date || string.IsNullOrWhiteSpace(reason) ||
                reason.Trim().Length > 1000 || reversedBy == Guid.Empty ||
                (!string.IsNullOrWhiteSpace(reversalBankReference) && reversalBankReference.Trim().Length > 160))
                throw new InvalidOperationException("A valid reversal date, reason, authenticated actor and bank reference (up to 160 characters) are required.");
            return _db.InTransactionAsync(async token =>
            {
                // Preserve the global lock order used by AP/AR settlement and FX revaluation:
                // company accounting configuration -> FX settlement -> source-document locks.
                // Acquiring FX first here can deadlock against a concurrent settlement that
                // already holds the company lock and is waiting for the FX lock.
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                await _db.AcquireTransactionLockAsync(FxSettlementPosting.LockKey + companyId.ToString("N"), token);
                await _db.AcquireTransactionLockAsync($"ap-payment-reversal:{companyId:N}:{paymentId:N}", token);
                var payment = await _db.ApPayments.Include(x => x.Allocations).FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Id == paymentId, token)
                    ?? throw new InvalidOperationException("AP payment not found in this company.");
                await _db.AcquireTransactionLockAsync($"ap-supplier-bank:{companyId:N}:{payment.SupplierId:N}", token);
                var allocationInvoiceIds = payment.Allocations.Select(x => x.ApInvoiceId).Distinct().OrderBy(x => x).ToArray();
                if (allocationInvoiceIds.Length == 0 ||
                    payment.Allocations.Sum(x => x.AmountApplied) != payment.Amount ||
                    payment.Allocations.Any(x => x.AmountApplied <= 0m))
                    throw new InvalidOperationException("The AP payment has missing, duplicate or inconsistent invoice allocations and cannot be reversed.");
                foreach (var invoiceId in allocationInvoiceIds)
                    await _db.AcquireTransactionLockAsync($"ap-settlement:{companyId:N}:{invoiceId:N}", token);

                await EnsureSupplierCreditPeriodOpenAsync(companyId, reversalDate, token);
                if (!payment.JournalEntryId.HasValue || reversalDate.Date < payment.PaymentDate.Date)
                    throw new InvalidOperationException("An AP payment reversal requires its original journal and cannot precede the payment date.");
                var journal = await _db.JournalEntries.Include(x => x.Lines).FirstOrDefaultAsync(x =>
                    x.CompanyId == companyId && x.Id == payment.JournalEntryId.Value, token)
                    ?? throw new InvalidOperationException("The AP payment's original journal is missing.");
                if (journal.Source != JournalSource.AP || journal.Reference != payment.PaymentNo ||
                    journal.EntryDate.Date != payment.PaymentDate.Date || journal.Status != JournalStatus.Posted ||
                    journal.ReversalOfId.HasValue ||
                    await _db.JournalEntries.AnyAsync(x => x.CompanyId == companyId &&
                        x.ReversalOfId == journal.Id, token))
                    throw new InvalidOperationException("Only the exact, unreversed posted AP payment journal can be reversed.");

                var functionalCurrency = await _db.Companies.IgnoreQueryFilters()
                    .Where(x => x.Id == companyId && _db.CurrentCompanyId == companyId)
                    .Select(x => x.FunctionalCurrency ?? x.BaseCurrency)
                    .SingleOrDefaultAsync(token);
                if (string.IsNullOrWhiteSpace(functionalCurrency))
                    throw new InvalidOperationException("The company's functional currency is not configured.");
                functionalCurrency = functionalCurrency.Trim().ToUpperInvariant();
                if (Math.Abs(journal.Lines.Sum(x => x.BaseDebit) - journal.Lines.Sum(x => x.BaseCredit)) > 0.01m ||
                    journal.Lines.Count < 2 || journal.Lines.Any(x => x.Debit < 0m || x.Credit < 0m ||
                        x.BaseDebit < 0m || x.BaseCredit < 0m ||
                        (x.Debit > 0m && x.Credit > 0m) ||
                        (x.BaseDebit > 0m && x.BaseCredit > 0m) || x.ExchangeRate <= 0m ||
                        Math.Abs(x.BaseDebit - JournalValidator.Round(x.Debit * x.ExchangeRate)) > 0.01m ||
                        Math.Abs(x.BaseCredit - JournalValidator.Round(x.Credit * x.ExchangeRate)) > 0.01m))
                    throw new InvalidOperationException("The AP payment journal is unbalanced or contains invalid functional-currency carrying values.");

                var bankLines = journal.Lines.Where(x => x.Narrative == "Cash/bank paid out" &&
                    x.Debit == 0m && x.Credit == payment.Amount &&
                    string.Equals(x.Currency, payment.Currency, StringComparison.OrdinalIgnoreCase)).ToList();
                if (bankLines.Count != 1)
                    throw new InvalidOperationException("The AP payment journal does not contain its exact single bank/cash disbursement line.");

                var invoices = await _db.ApInvoices.Where(x => x.CompanyId == companyId &&
                    allocationInvoiceIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, token);
                if (invoices.Count != allocationInvoiceIds.Length)
                    throw new InvalidOperationException("An AP payment allocation references an invoice outside this company.");
                var expectedJournalLineIds = new HashSet<Guid>(bankLines.Select(x => x.Id));
                var legacyFxLines = journal.Lines.Where(x => x.Narrative == "Realised FX gain/loss").ToList();
                var expectedLegacyDifference = 0m;
                var hasProjectDimensions = false;
                var hasPerInvoiceFx = false;
                foreach (var allocation in payment.Allocations)
                {
                    var invoice = invoices[allocation.ApInvoiceId];
                    if (invoice.SupplierId != payment.SupplierId ||
                        !string.Equals(invoice.Currency, payment.Currency, StringComparison.OrdinalIgnoreCase) ||
                        reversalDate.Date < payment.PaymentDate.Date ||
                        !invoice.JournalEntryId.HasValue)
                        throw new InvalidOperationException("An AP payment allocation no longer resolves to its original supplier invoice and currency.");
                    var source = await _db.JournalEntries.Include(x => x.Lines).FirstOrDefaultAsync(x =>
                        x.CompanyId == companyId && x.Id == invoice.JournalEntryId.Value, token);
                    if (source == null || source.Source != JournalSource.AP ||
                        source.Reference != invoice.InvoiceNo || source.EntryDate.Date != invoice.InvoiceDate.Date ||
                        source.Status != JournalStatus.Posted ||
                        source.ReversalOfId.HasValue)
                        throw new InvalidOperationException($"AP invoice {invoice.InvoiceNo} no longer has its exact source journal.");
                    var sourceControl = source.Lines.Where(x => x.Narrative == "AP: " + invoice.InvoiceNo &&
                        x.Credit == invoice.Total - invoice.WhtAmount && x.Debit == 0m).ToList();
                    if (sourceControl.Count != 1 || sourceControl[0].Debit != 0m ||
                        Math.Abs(sourceControl[0].BaseCredit -
                            JournalValidator.Round((invoice.Total - invoice.WhtAmount) * invoice.ExchangeRate)) > 0.01m ||
                        !string.Equals(sourceControl[0].Currency, invoice.Currency, StringComparison.OrdinalIgnoreCase) ||
                        sourceControl[0].ExchangeRate != invoice.ExchangeRate ||
                        sourceControl[0].ProjectId != invoice.ProjectId ||
                        sourceControl[0].FundCentreId != invoice.FundCentreId ||
                        sourceControl[0].GrantId != invoice.GrantId)
                        throw new InvalidOperationException($"AP invoice {invoice.InvoiceNo} has ambiguous or unattributed AP control-account evidence.");
                    var settlement = journal.Lines.Where(x =>
                        x.GlAccountId == sourceControl[0].GlAccountId &&
                        x.Narrative == $"AP settlement invoice {invoice.Id:N}").ToList();
                    if (settlement.Count != 1 || settlement[0].Debit != allocation.AmountApplied ||
                        settlement[0].Credit != 0m ||
                        Math.Abs(settlement[0].BaseDebit -
                            JournalValidator.Round(allocation.AmountApplied * invoice.ExchangeRate)) > 0.01m ||
                        settlement[0].BaseCredit != 0m ||
                        !string.Equals(settlement[0].Currency, payment.Currency, StringComparison.OrdinalIgnoreCase) ||
                        settlement[0].ExchangeRate != invoice.ExchangeRate ||
                        settlement[0].ProjectId != invoice.ProjectId ||
                        settlement[0].FundCentreId != invoice.FundCentreId ||
                        settlement[0].GrantId != invoice.GrantId)
                        throw new InvalidOperationException($"AP payment allocation for invoice {invoice.InvoiceNo} has missing or mismatched project/source attribution.");
                    expectedJournalLineIds.Add(settlement[0].Id);

                    var revalued = journal.Lines.Where(x =>
                        x.Narrative == $"Revalued AP settlement invoice {invoice.Id:N}").ToList();
                    if (revalued.Count > 1 || revalued.Any(x =>
                        x.GlAccountId != sourceControl[0].GlAccountId ||
                        !string.Equals(x.Currency, functionalCurrency, StringComparison.OrdinalIgnoreCase) ||
                        x.ExchangeRate != 1m || x.ProjectId != invoice.ProjectId ||
                        x.FundCentreId != invoice.FundCentreId || x.GrantId != invoice.GrantId))
                        throw new InvalidOperationException($"AP payment FX carrying adjustment for invoice {invoice.InvoiceNo} is invalid.");
                    foreach (var line in revalued) expectedJournalLineIds.Add(line.Id);

                    var carryingReleased = settlement[0].BaseDebit +
                        revalued.Sum(x => x.BaseDebit) - revalued.Sum(x => x.BaseCredit);
                    var cashBase = JournalValidator.Round(allocation.AmountApplied * bankLines[0].ExchangeRate);
                    var realisedDifference = JournalValidator.Round(carryingReleased - cashBase);
                    var realisedFx = journal.Lines.Where(x =>
                        x.Narrative == $"Realised FX gain/loss AP settlement invoice {invoice.Id:N}").ToList();
                    if (realisedDifference == 0m && realisedFx.Count != 0 ||
                        realisedDifference != 0m && realisedFx.Count > 1 ||
                        realisedFx.Any(x =>
                            !string.Equals(x.Currency, functionalCurrency, StringComparison.OrdinalIgnoreCase) ||
                            x.ExchangeRate != 1m || x.ProjectId != invoice.ProjectId ||
                            x.FundCentreId != invoice.FundCentreId || x.GrantId != invoice.GrantId ||
                            x.Debit != (realisedDifference < 0m ? -realisedDifference : 0m) ||
                            x.Credit != (realisedDifference > 0m ? realisedDifference : 0m)))
                        throw new InvalidOperationException($"AP payment realised FX amount or project attribution for invoice {invoice.InvoiceNo} is invalid.");
                    if (realisedFx.Count == 1)
                    {
                        hasPerInvoiceFx = true;
                        var expectedFxType = realisedDifference > 0m ? GlAccountType.Income : GlAccountType.Expense;
                        if (!await _db.GlAccounts.AnyAsync(x => x.CompanyId == companyId &&
                            x.Id == realisedFx[0].GlAccountId && x.Type == expectedFxType, token))
                            throw new InvalidOperationException($"AP payment realised FX account for invoice {invoice.InvoiceNo} is invalid.");
                        expectedJournalLineIds.Add(realisedFx[0].Id);
                    }
                    else if (realisedDifference != 0m)
                    {
                        if (invoice.ProjectId.HasValue || invoice.FundCentreId.HasValue || invoice.GrantId.HasValue)
                            throw new InvalidOperationException($"Historical AP payment FX for invoice {invoice.InvoiceNo} lacks project/fund attribution.");
                        expectedLegacyDifference += carryingReleased - allocation.AmountApplied * bankLines[0].ExchangeRate;
                    }

                    hasProjectDimensions = hasProjectDimensions || invoice.ProjectId.HasValue ||
                        invoice.FundCentreId.HasValue || invoice.GrantId.HasValue;
                    var payable = invoice.Total - invoice.WhtAmount;
                    if (invoice.Outstanding < 0m || invoice.Outstanding + allocation.AmountApplied > payable + 0.01m)
                        throw new InvalidOperationException($"Reversing payment {payment.PaymentNo} would overstate AP invoice {invoice.InvoiceNo} beyond its original payable amount.");
                }
                expectedLegacyDifference = JournalValidator.Round(expectedLegacyDifference);
                if (legacyFxLines.Count > 0)
                {
                    if (hasPerInvoiceFx || hasProjectDimensions || legacyFxLines.Count != 1 ||
                        expectedLegacyDifference == 0m)
                        throw new InvalidOperationException("A legacy aggregate AP FX journal cannot be reversed when project attribution is required or its FX lines are ambiguous.");
                    var legacy = legacyFxLines[0];
                    var legacyFxType = expectedLegacyDifference > 0m ? GlAccountType.Income : GlAccountType.Expense;
                    if (!string.Equals(legacy.Currency, functionalCurrency, StringComparison.OrdinalIgnoreCase) ||
                        legacy.ExchangeRate != 1m || legacy.ProjectId.HasValue ||
                        legacy.FundCentreId.HasValue || legacy.GrantId.HasValue ||
                        legacy.Debit != (expectedLegacyDifference < 0m ? -expectedLegacyDifference : 0m) ||
                        legacy.Credit != (expectedLegacyDifference > 0m ? expectedLegacyDifference : 0m) ||
                        !await _db.GlAccounts.AnyAsync(x => x.CompanyId == companyId &&
                            x.Id == legacy.GlAccountId && x.Type == legacyFxType, token))
                        throw new InvalidOperationException("The legacy aggregate AP FX line does not reconcile to the invoice carrying releases.");
                    expectedJournalLineIds.Add(legacy.Id);
                }
                else if (expectedLegacyDifference != 0m)
                    throw new InvalidOperationException("The AP payment journal is missing its realised FX line.");
                if (expectedJournalLineIds.Count != journal.Lines.Count ||
                    journal.Lines.Any(x => !expectedJournalLineIds.Contains(x.Id)))
                    throw new InvalidOperationException("The AP payment journal contains unsupported or unattributed lines and cannot be reversed.");

                if (payment.BankAccountId.HasValue)
                {
                    var bankAccount = await _db.BankAccounts.FirstOrDefaultAsync(x =>
                        x.CompanyId == companyId && x.Id == payment.BankAccountId.Value, token)
                        ?? throw new InvalidOperationException("The AP payment's originating bank account is no longer available.");
                    if (!string.Equals(bankAccount.Currency, payment.Currency, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("The AP payment's originating bank account currency has changed.");
                    var cashbookRows = await _db.BankTransactions.Where(x => x.CompanyId == companyId &&
                        x.JournalEntryId == journal.Id).ToListAsync(token);
                    if (cashbookRows.Count != 1 || cashbookRows[0].BankAccountId != bankAccount.Id ||
                        cashbookRows[0].Debit != payment.Amount || cashbookRows[0].Credit != 0m ||
                        cashbookRows[0].TransactionDate.Date != payment.PaymentDate.Date ||
                        cashbookRows[0].Reference != (payment.BankReference ?? payment.PaymentNo))
                        throw new InvalidOperationException("The AP payment has missing or mismatched originating cashbook evidence.");
                }
                else if (await _db.BankTransactions.AnyAsync(x => x.CompanyId == companyId &&
                    x.JournalEntryId == journal.Id, token))
                    throw new InvalidOperationException("The AP payment has an unlinked bank account identity and cannot be safely reversed.");

                var reversal = await _gl.ReverseAsync(companyId, journal.Id, reversalDate,
                    $"AP payment {payment.PaymentNo} reversal: {reason.Trim()}", token, reversedBy);
                foreach (var allocation in payment.Allocations)
                {
                    var invoice = invoices[allocation.ApInvoiceId];
                    invoice.Outstanding += allocation.AmountApplied;
                    var payable = invoice.Total - invoice.WhtAmount;
                    invoice.Status = invoice.Outstanding == 0m ? InvoiceStatus.Paid :
                        Math.Abs(invoice.Outstanding - payable) <= 0.01m ? InvoiceStatus.Posted : InvoiceStatus.Partial;
                }
                if (payment.BankAccountId.HasValue)
                {
                    _db.BankTransactions.Add(new BankTransaction
                    {
                        CompanyId = companyId, BankAccountId = payment.BankAccountId.Value,
                        TransactionDate = reversalDate, Description = $"Reversal of AP payment {payment.PaymentNo}",
                        Debit = 0m, Credit = payment.Amount,
                        Reference = string.IsNullOrWhiteSpace(reversalBankReference)
                            ? "REV-" + (payment.BankReference ?? payment.PaymentNo)
                            : reversalBankReference.Trim(),
                        IsReconciled = false, JournalEntryId = reversal.Id
                    });
                }
                await _db.SaveChangesAsync(token);
                return reversal;
            }, ct);
        }

        public Task<ApPayment> PayAndAllocateAsync(Guid companyId, Guid supplierId, DateTime paymentDate,
            string currency, decimal amount, PaymentMethod method, Guid bankGlAccountId, Guid apControlAccountId,
            Dictionary<Guid, decimal> allocations, CancellationToken ct = default,
            IReadOnlyCollection<SettlementComponentInput>? componentAllocations = null,
            string? bankReference = null)
        {
            if (!string.IsNullOrWhiteSpace(bankReference) && bankReference.Trim().Length > 160)
                throw new InvalidOperationException("The external bank reference cannot exceed 160 characters.");
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                return await PayAndAllocateCoreAsync(companyId, supplierId, paymentDate, currency, amount,
                    method, bankGlAccountId, apControlAccountId, allocations, token, componentAllocations, bankReference);
            }, ct);
        }

        private async Task<ApPayment> PayAndAllocateCoreAsync(Guid companyId, Guid supplierId, DateTime paymentDate,
            string currency, decimal amount, PaymentMethod method, Guid bankGlAccountId, Guid apControlAccountId,
            Dictionary<Guid, decimal> allocations, CancellationToken ct,
            IReadOnlyCollection<SettlementComponentInput>? componentAllocations = null,
            string? bankReference = null)
        {
            if (!Enum.IsDefined(typeof(PaymentMethod), method))
                throw new InvalidOperationException("A supported AP payment method is required.");
            var normalisedCurrency = (currency ?? string.Empty).Trim().ToUpperInvariant();
            if (amount <= 0m || paymentDate == default || normalisedCurrency.Length != 3 ||
                normalisedCurrency.Any(ch => ch < 'A' || ch > 'Z') ||
                allocations == null || allocations.Count == 0 ||
                allocations.Any(x => x.Key == Guid.Empty || x.Value <= 0m))
                throw new InvalidOperationException("An AP payment requires a valid date, positive amount, ISO currency and positive allocation for at least one invoice.");
            currency = normalisedCurrency;
            var functionalCurrency = await _db.Companies.IgnoreQueryFilters().Where(x => x.Id == companyId && _db.CurrentCompanyId == companyId)
                .Select(x => x.FunctionalCurrency).SingleOrDefaultAsync(ct)
                ?? throw new InvalidOperationException("Company functional currency is not configured.");
            functionalCurrency = functionalCurrency.Trim().ToUpperInvariant();
            var foreignSettlement = currency != functionalCurrency;
            await _db.AcquireTransactionLockAsync(FxSettlementPosting.LockKey + companyId.ToString("N"), ct);
            decimal settlementRate = 0m;
            var settlementLines = new List<GlLineRequest>();
            var invoiceSettlementEvidence = new List<(Guid InvoiceId, Guid? ProjectId, Guid? FundCentreId, Guid? GrantId, Guid? CostCentreId, decimal Amount, decimal Carrying)>();
            if (allocations.Values.Sum() != amount)
                throw new InvalidOperationException("AP payment amount must equal the total invoice allocations; unapplied supplier cash is not supported.");

            // Serialize payment release with bank-detail requests and verification.
            // Reload after acquiring the lock so a tracked supplier cannot bypass a new hold.
            await _db.AcquireTransactionLockAsync($"ap-supplier-bank:{companyId:N}:{supplierId:N}", ct);
            var supplier = await _db.Suppliers.FirstOrDefaultAsync(x =>
                x.CompanyId == companyId && x.Id == supplierId, ct)
                ?? throw new InvalidOperationException("Supplier not found.");
            await _db.Entry(supplier).ReloadAsync(ct);
            if (!supplier.IsActive)
                throw new InvalidOperationException($"Supplier {supplier.Name} is inactive.");
            if (supplier.PaymentHold)
                throw new InvalidOperationException($"Payments to {supplier.Name} are on hold while bank details are verified.");

            // Lock invoices first, then all affected POs in sorted order. This protects partial
            // settlements and serialises payment release against procurement PO/commitment changes.
            var allocationInvoiceIds = allocations.Keys.ToArray();
            foreach (var invoiceId in allocationInvoiceIds.OrderBy(x => x))
                await _db.AcquireTransactionLockAsync($"ap-settlement:{companyId:N}:{invoiceId:N}", ct);

            var paymentPurchaseOrderIds = await _db.ApInvoices
                .Where(x => x.CompanyId == companyId && allocationInvoiceIds.Contains(x.Id) && x.PurchaseOrderId.HasValue)
                .Select(x => x.PurchaseOrderId!.Value)
                .Distinct().OrderBy(x => x).ToListAsync(ct);
            foreach (var purchaseOrderId in paymentPurchaseOrderIds)
                await _db.AcquireTransactionLockAsync(
                    $"public-sector-po-commitment:{companyId:N}:{purchaseOrderId:N}", ct);

            var paymentNo = await GenerateNoAsync(companyId, "PAY", ct);
            var payment = new ApPayment
            {
                CompanyId = companyId,
                PaymentNo = paymentNo,
                SupplierId = supplierId,
                PaymentDate = paymentDate,
                Currency = currency,
                Amount = amount,
                PaymentMethod = method,
                BankReference = string.IsNullOrWhiteSpace(bankReference) ? null : bankReference.Trim()
            };

            // Preserve the originating bank account on the AP payment so statutory
            // withholding evidence can be reconciled to the correct cash account.
            var bankAccounts = await _db.BankAccounts
                .Where(x => x.CompanyId == companyId && x.GlAccountId == bankGlAccountId)
                .OrderBy(x => x.Id)
                .Take(2)
                .ToListAsync(ct);
            if (bankAccounts.Count > 1)
                throw new InvalidOperationException("The selected bank GL account maps to more than one bank account; AP payment origin is ambiguous.");
            if (bankAccounts.Count == 1)
            {
                if (!string.Equals(bankAccounts[0].Currency, currency, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The selected bank account currency does not match the AP payment currency.");
                payment.BankAccountId = bankAccounts[0].Id;
            }

            foreach (var (invoiceId, appliedAmount) in allocations)
            {
                var invoice = await _db.ApInvoices.FirstOrDefaultAsync(i => i.Id == invoiceId && i.CompanyId == companyId, ct)
                    ?? throw new InvalidOperationException($"Invoice {invoiceId} not found.");
                if (invoice.SupplierId != supplierId)
                    throw new InvalidOperationException($"Invoice {invoice.InvoiceNo} belongs to a different supplier.");
                if (invoice.Status is not (InvoiceStatus.Posted or InvoiceStatus.Partial))
                    throw new InvalidOperationException($"Invoice {invoice.InvoiceNo} is not in a payable posted state.");
                if (!invoice.JournalEntryId.HasValue)
                    throw new InvalidOperationException($"AP invoice {invoice.InvoiceNo} has no posted source journal and cannot receive settlement.");
                var sourceJournal = await _db.JournalEntries.FirstOrDefaultAsync(j =>
                    j.Id == invoice.JournalEntryId.Value && j.CompanyId == companyId, ct);
                if (sourceJournal == null || sourceJournal.Source != JournalSource.AP ||
                    sourceJournal.Status != JournalStatus.Posted || sourceJournal.ReversalOfId.HasValue ||
                    sourceJournal.Reference != invoice.InvoiceNo ||
                    sourceJournal.EntryDate.Date != invoice.InvoiceDate.Date)
                    throw new InvalidOperationException($"AP invoice {invoice.InvoiceNo} no longer has its exact posted, unreversed source journal.");
                if (!string.Equals(invoice.Currency, currency, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Invoice {invoice.InvoiceNo} currency does not match the AP payment currency.");
                if (paymentDate.Date < invoice.InvoiceDate.Date)
                    throw new InvalidOperationException($"AP payment date {paymentDate:yyyy-MM-dd} cannot precede invoice {invoice.InvoiceNo} dated {invoice.InvoiceDate:yyyy-MM-dd}.");
                if (invoice.MatchStatus == "Discrepancy")
                    throw new InvalidOperationException($"Invoice {invoice.InvoiceNo} has an unresolved matching discrepancy: {invoice.MatchNotes}");
                if (invoice.PurchaseOrderId.HasValue)
                    await ProcurementPaymentMilestoneGuard.EnsureInvoiceCertifiedAsync(
                        _db, companyId, invoice.PurchaseOrderId.Value, invoice.Id, invoice.Total, ct);
                if (appliedAmount <= 0m || appliedAmount > invoice.Outstanding)
                    throw new InvalidOperationException($"Allocation exceeds outstanding on invoice {invoice.InvoiceNo} or is not positive.");

                // Provider-paid supplier amounts are still part of the invoice's open
                // supplier-payable ceiling until the provider liability is repaid. Prevent
                // an ordinary AP payment from settling the same amount a second time.
                var supplierFinanceLiabilityId = await _db.SupplierFinanceLiabilities
                    .Where(x => x.CompanyId == companyId && x.ApInvoiceId == invoice.Id)
                    .Select(x => (Guid?)x.Id).SingleOrDefaultAsync(ct);
                if (supplierFinanceLiabilityId.HasValue)
                {
                    var providerPaid = await _db.SupplierFinanceProviderPayments
                        .Where(x => x.CompanyId == companyId &&
                            x.SupplierFinanceLiabilityId == supplierFinanceLiabilityId.Value)
                        .SumAsync(x => (decimal?)x.Amount, ct) ?? 0m;
                    if (providerPaid + appliedAmount > invoice.Outstanding + 0.000001m)
                        throw new InvalidOperationException(
                            $"AP settlement plus supplier-finance provider payments would exceed the remaining supplier payable on invoice {invoice.InvoiceNo}.");
                }

                var projectCostCentreId = await GetProjectCostCentreIdAsync(companyId, invoice.ProjectId, ct);
                var controlLines = await _db.JournalLines.Where(l => l.JournalEntryId == sourceJournal.Id &&
                    l.GlAccountId == apControlAccountId && l.Narrative == "AP: " + invoice.InvoiceNo &&
                    l.Credit == invoice.Total - invoice.WhtAmount && l.Debit == 0m).ToListAsync(ct);
                if (controlLines.Count != 1 ||
                    !string.Equals(controlLines[0].Currency, currency, StringComparison.OrdinalIgnoreCase) ||
                    controlLines[0].ExchangeRate != invoice.ExchangeRate ||
                    controlLines[0].ProjectId != invoice.ProjectId ||
                    controlLines[0].FundCentreId != invoice.FundCentreId ||
                    controlLines[0].GrantId != invoice.GrantId ||
                    controlLines[0].CostCentreId != projectCostCentreId ||
                    Math.Abs(controlLines[0].BaseCredit -
                        JournalValidator.Round((invoice.Total - invoice.WhtAmount) * invoice.ExchangeRate)) > 0.01m ||
                    controlLines[0].BaseDebit != 0m)
                    throw new InvalidOperationException("AP settlement requires the exact invoice control-account posting, including its original carrying value and project/fund/grant attribution.");
                // Verify the functional carrying amount on the immutable invoice source journal
                // before either original-rate or revalued settlement releases it. AP control excludes WHT.
                FxSettlementPosting.ValidateOriginalSourceCarrying(
                    invoice.Total - invoice.WhtAmount, invoice.ExchangeRate, controlLines[0].BaseCredit, invoice.InvoiceNo);
                // Outstanding already reflects approved credit-note applications. The FX
                // carrying calculation below uses this residual balance and its own
                // posted invoice-level revaluation allocations.
                var originalCarrying = JournalValidator.Round(appliedAmount * invoice.ExchangeRate);
                decimal carrying = originalCarrying;
                if (foreignSettlement)
                {
                    var revalued = await FxSettlementPosting.RevaluedCarryingAsync(_db, companyId, apControlAccountId,
                        invoice.Id, false, currency, functionalCurrency, paymentDate,
                        invoice.Outstanding, appliedAmount, ct);
                    if (revalued.HasValue)
                    {
    carrying = revalued.Value;
                    }
                    else
                        carrying = await FxSettlementPosting.OriginalCarryingAsync(_db, companyId,
                            apControlAccountId, invoice.Id, false, invoice.Outstanding,
                            appliedAmount, controlLines[0].BaseCredit, paymentDate, ct);
                }
                invoiceSettlementEvidence.Add((invoice.Id, invoice.ProjectId, invoice.FundCentreId, invoice.GrantId,
                    projectCostCentreId, appliedAmount, carrying));
                settlementLines.Add(new GlLineRequest(apControlAccountId, appliedAmount, 0m, currency, invoice.ExchangeRate,
                    projectCostCentreId, Narrative: $"AP settlement invoice {invoice.Id:N}",
                    FundCentreId: invoice.FundCentreId, GrantId: invoice.GrantId, ProjectId: invoice.ProjectId));
                var adjustment = carrying - originalCarrying;
                if (adjustment != 0m)
                {
                    var debit = adjustment > 0m;
                    settlementLines.Add(new GlLineRequest(apControlAccountId, debit ? Math.Abs(adjustment) : 0m,
                        debit ? 0m : Math.Abs(adjustment), functionalCurrency, 1m, projectCostCentreId,
                        Narrative: $"Revalued AP settlement invoice {invoice.Id:N}",
                        FundCentreId: invoice.FundCentreId, GrantId: invoice.GrantId, ProjectId: invoice.ProjectId));
                }
                invoice.Outstanding -= appliedAmount;
                invoice.Status = invoice.Outstanding == 0 ? InvoiceStatus.Paid : InvoiceStatus.Partial;
                var parentAllocation = new ApPaymentAllocation { ApInvoiceId = invoiceId, AmountApplied = appliedAmount };
                payment.Allocations.Add(parentAllocation);
                await AddSettlementComponentsAsync(companyId, invoice, parentAllocation.Id, appliedAmount, componentAllocations, ct);
            }

            // Validate every invoice's ownership, source journal and currency before requiring
            // an FX quote, so missing market data cannot mask invalid settlement provenance.
            settlementRate = await FxSettlementPosting.RateAsync(
                _db, companyId, currency, functionalCurrency, paymentDate, ct);
            settlementLines.Add(new GlLineRequest(bankGlAccountId, 0m, amount, currency, settlementRate,
                Narrative: "Cash/bank paid out"));
            // Keep realised FX differences at invoice/project grain. Aggregating a multi-project
            // payment into one unattributed FX line makes project cost and margin reports incomplete.
            foreach (var allocation in invoiceSettlementEvidence)
            {
                var cashBase = JournalValidator.Round(allocation.Amount * settlementRate);
                var gain = allocation.Carrying - cashBase;
                if (gain == 0m) continue;
                var fxAccount = await FxSettlementPosting.AccountAsync(_db, companyId, gain > 0m, ct);
                settlementLines.Add(new GlLineRequest(fxAccount, gain < 0m ? -gain : 0m,
                    gain > 0m ? gain : 0m, functionalCurrency, 1m, allocation.CostCentreId,
                    Narrative: $"Realised FX gain/loss AP settlement invoice {allocation.InvoiceId:N}",
                    FundCentreId: allocation.FundCentreId, GrantId: allocation.GrantId,
                    ProjectId: allocation.ProjectId));
            }
            var je = await _gl.PostAsync(companyId, paymentDate, JournalSource.AP, $"Payment {paymentNo}", paymentNo, settlementLines, ct);

            payment.JournalEntryId = je.Id;
            _db.ApPayments.Add(payment);
            if (payment.BankAccountId.HasValue)
            {
                _db.BankTransactions.Add(new BankTransaction
                {
                    CompanyId = companyId,
                    BankAccountId = payment.BankAccountId.Value,
                    TransactionDate = paymentDate,
                    Description = $"AP payment {paymentNo}",
                    Debit = amount,
                    Credit = 0m,
                    Reference = payment.BankReference ?? paymentNo,
                    IsReconciled = false,
                    JournalEntryId = je.Id
                });
            }
            await _db.SaveChangesAsync(ct);
            return payment;
        }


        private async Task AddSettlementComponentsAsync(Guid companyId, ApInvoice invoice, Guid allocationId,
            decimal appliedAmount, IReadOnlyCollection<SettlementComponentInput>? requested, CancellationToken ct)
        {
            var invoiceLines = await _db.ApInvoiceLines.Where(x => x.ApInvoiceId == invoice.Id).ToListAsync(ct);
            var taxComponents = await _db.InvoiceTaxComponents.Where(x => x.CompanyId == companyId &&
                x.InvoiceKind == "AP" && x.InvoiceId == invoice.Id).ToListAsync(ct);
            var details = requested?.Where(x => x.InvoiceId == invoice.Id).ToList();
            if (details == null || details.Count == 0)
            {
                if (invoice.VatAmount != 0m || invoice.WhtAmount != 0m)
                    throw new InvalidOperationException("VAT/WHT-bearing AP payments require explicit settlement allocations. WHT is a separate liability and must not be treated as supplier cash.");
                if (appliedAmount < invoice.Total && invoiceLines.Count > 1)
                    throw new InvalidOperationException("A partial AP settlement across multiple dimensions requires explicit settlement component allocations.");
                if (invoiceLines.Count == 0 || invoiceLines.Sum(x => x.LineSubtotal) != invoice.Total)
                    throw new InvalidOperationException("Tax-free AP invoice lines must reconcile to the invoice total before automatic settlement allocation.");
                details = invoiceLines.Select(x => new SettlementComponentInput(invoice.Id, x.Id, null,
                    appliedAmount == invoice.Total ? x.LineSubtotal : appliedAmount)).ToList();
            }
            if (details.Any(x => x.AmountApplied <= 0m || x.InvoiceLineId.HasValue == x.TaxComponentId.HasValue) ||
                details.Sum(x => x.AmountApplied) != appliedAmount ||
                details.Select(x => (x.InvoiceLineId, x.TaxComponentId)).Distinct().Count() != details.Count)
                throw new InvalidOperationException("AP settlement component allocations must be positive, unique and sum exactly to the supplier cash payment allocation.");

            foreach (var detail in details)
            {
                if (detail.InvoiceLineId is Guid invoiceLineId)
                {
                    var sourceLine = invoiceLines.SingleOrDefault(x => x.Id == invoiceLineId)
                        ?? throw new InvalidOperationException("An AP settlement line must belong to the allocated invoice.");
                    var prior = await _db.SettlementComponentAllocations.Where(x => x.CompanyId == companyId &&
                        x.SettlementKind == "AP" && x.InvoiceLineId == sourceLine.Id).SumAsync(x => (decimal?)x.AmountApplied, ct) ?? 0m;
                    if (prior + details.Where(x => x.InvoiceLineId == sourceLine.Id).Sum(x => x.AmountApplied) > sourceLine.LineSubtotal)
                        throw new InvalidOperationException("AP settlements cannot allocate more than the posted expense/asset invoice-line amount.");
                }
                else
                {
                    var taxComponentId = detail.TaxComponentId
                        ?? throw new InvalidOperationException("An AP settlement tax component identifier is required.");
                    var tax = taxComponents.SingleOrDefault(x => x.Id == taxComponentId)
                        ?? throw new InvalidOperationException("An AP settlement tax component must belong to the allocated invoice.");
                    if (tax.TaxType != TaxType.VAT)
                        throw new InvalidOperationException("WHT is not supplier cash. WHT settlement to the tax authority must be captured from its own bank/payment evidence.");
                    var prior = await _db.SettlementComponentAllocations.Where(x => x.CompanyId == companyId &&
                        x.SettlementKind == "AP" && x.TaxComponentId == tax.Id).SumAsync(x => (decimal?)x.AmountApplied, ct) ?? 0m;
                    if (prior + details.Where(x => x.TaxComponentId == tax.Id).Sum(x => x.AmountApplied) > tax.Amount)
                        throw new InvalidOperationException("AP settlements cannot allocate more than the posted VAT input component amount.");
                }
                _db.SettlementComponentAllocations.Add(new SettlementComponentAllocation
                {
                    CompanyId = companyId, SettlementKind = "AP", SettlementAllocationId = allocationId,
                    InvoiceId = invoice.Id,
                    ComponentKind = detail.InvoiceLineId.HasValue ? SettlementComponentKind.InvoiceLine : SettlementComponentKind.TaxComponent,
                    InvoiceLineId = detail.InvoiceLineId, TaxComponentId = detail.TaxComponentId,
                    AmountApplied = detail.AmountApplied
                });
            }
        }

        /// <summary>Historical AP ageing reconstructed from dated payments and supplier-credit applications, including unapplied supplier credit balances.</summary>
        public async Task<List<(Guid SupplierId, string SupplierName, decimal Current, decimal Days30, decimal Days60, decimal Days90Plus, decimal Total)>>
            GetAgeingAsync(Guid companyId, DateTime asOfDate, CancellationToken ct = default,
                Guid? supplierFilter = null, Action<string, string?, decimal>? onDocument = null)
        {
            var endExclusive = ReportingDates.EndExclusive(asOfDate);
            await ValidateSupplierCreditApplicationEvidenceAsync(companyId, asOfDate, supplierFilter, ct);
            var invoiceCandidates = await _db.ApInvoices.IgnoreQueryFilters().Include(x => x.Supplier)
                .Where(x => x.CompanyId == companyId && (!supplierFilter.HasValue || x.SupplierId == supplierFilter.Value) && x.InvoiceDate < endExclusive &&
                    (x.Status == InvoiceStatus.Posted || x.Status == InvoiceStatus.Partial ||
                     x.Status == InvoiceStatus.Paid || x.Status == InvoiceStatus.Cancelled))
                .ToListAsync(ct);
            if (invoiceCandidates.Any(x => !x.JournalEntryId.HasValue))
                throw new InvalidOperationException("AP ageing is blocked by an invoice without a source journal.");
            var candidateJournalIds = invoiceCandidates.Select(x => x.JournalEntryId!.Value).Distinct().ToArray();
            var invoiceJournals = await _db.JournalEntries.IgnoreQueryFilters().AsNoTracking()
                .Include(x => x.Lines)
                .Where(x => x.CompanyId == companyId && candidateJournalIds.Contains(x.Id))
                .ToListAsync(ct);
            var invoiceJournalById = invoiceJournals.ToDictionary(x => x.Id);
            var invoiceReversalJournals = await _db.JournalEntries.IgnoreQueryFilters().AsNoTracking()
                .Include(x => x.Lines)
                .Where(x => x.CompanyId == companyId && x.ReversalOfId.HasValue &&
                    candidateJournalIds.Contains(x.ReversalOfId.Value))
                .ToListAsync(ct);
            var invoiceReversalsByOriginal = invoiceReversalJournals
                .GroupBy(x => x.ReversalOfId!.Value).ToDictionary(x => x.Key, x => x.ToList());
            var invoices = new List<ApInvoice>();
            foreach (var invoice in invoiceCandidates)
            {
                if (!invoiceJournalById.TryGetValue(invoice.JournalEntryId!.Value, out var sourceJournal))
                    throw new InvalidOperationException("AP ageing requires every invoice to have a same-company source journal.");
                if (sourceJournal.Source != JournalSource.AP || sourceJournal.Reference != invoice.InvoiceNo ||
                    sourceJournal.ReversalOfId.HasValue || sourceJournal.EntryDate.Date != invoice.InvoiceDate.Date)
                    throw new InvalidOperationException("AP ageing requires the exact same-company AP source journal, invoice reference and invoice date.");
                if (sourceJournal.EntryDate >= endExclusive)
                    continue; // The invoice had not yet posted at the requested reporting date.
                var directInvoiceReversals = invoiceReversalsByOriginal.GetValueOrDefault(sourceJournal.Id) ??
                    new List<JournalEntry>();
                var exactInvoiceReversalLifecycle = ReconciliationService.HasExactJournalReversalLifecycle(
                    sourceJournal, directInvoiceReversals, invoice.ReversalJournalEntryId);
                if (invoice.Status == InvoiceStatus.Cancelled)
                {
                    if (!exactInvoiceReversalLifecycle || !invoice.ReversedAtUtc.HasValue ||
                        directInvoiceReversals.Count != 1 ||
                        directInvoiceReversals[0].EntryDate.Date != invoice.ReversedAtUtc.Value.Date)
                        throw new InvalidOperationException("A cancelled AP invoice requires its original reversed journal, exact linked same-company posted reversal journal and matching effective reversal date.");
                    if (directInvoiceReversals[0].EntryDate < endExclusive)
                        continue; // Its liability had already been reversed at the reporting date.
                }
                else if (sourceJournal.Status != JournalStatus.Posted ||
                    !exactInvoiceReversalLifecycle || invoice.ReversedAtUtc.HasValue)
                {
                    throw new InvalidOperationException("AP ageing requires a posted invoice journal with no reversal sibling, stale reversal pointer or reversal timestamp.");
                }
                invoices.Add(invoice);
            }
            var invoiceIds = invoices.Select(x => x.Id).ToArray();
            var journalIds = invoices.Select(x => x.JournalEntryId!.Value).Distinct().ToArray();

            var rawAllocationRows = await (
                from allocation in _db.ApPaymentAllocations.IgnoreQueryFilters()
                join payment in _db.ApPayments.IgnoreQueryFilters() on allocation.ApPaymentId equals payment.Id
                join journal in _db.JournalEntries.IgnoreQueryFilters() on payment.JournalEntryId equals (Guid?)journal.Id
                where payment.CompanyId == companyId && payment.JournalEntryId.HasValue &&
                    journal.CompanyId == companyId && invoiceIds.Contains(allocation.ApInvoiceId)
                select new
                {
                    allocation.ApInvoiceId, payment.PaymentDate, payment.PaymentNo, journal.Id, journal.EntryDate,
                    JournalStatus = journal.Status, JournalSource = journal.Source, JournalReference = journal.Reference,
                    JournalReversalOfId = journal.ReversalOfId, allocation.AmountApplied
                }
            ).ToListAsync(ct);
            var allocationCounts = await _db.ApPaymentAllocations.IgnoreQueryFilters()
                .Where(x => invoiceIds.Contains(x.ApInvoiceId)).GroupBy(x => x.ApInvoiceId)
                .Select(group => new { InvoiceId = group.Key, Count = group.Count() }).ToListAsync(ct);
            if (allocationCounts.Any(x => rawAllocationRows.Count(row => row.ApInvoiceId == x.InvoiceId) != x.Count))
                throw new InvalidOperationException("AP ageing is blocked by payment allocations without valid same-company payment journals.");
            var paymentJournalIds = rawAllocationRows.Select(x => x.Id).Distinct().ToArray();
            var reversedPaymentJournalIds = rawAllocationRows
                .Where(x => x.JournalStatus == JournalStatus.Reversed).Select(x => x.Id).Distinct().ToArray();
            var reversedPaymentJournals = await _db.JournalEntries.IgnoreQueryFilters().AsNoTracking()
                .Include(x => x.Lines)
                .Where(x => x.CompanyId == companyId && reversedPaymentJournalIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, ct);
            var paymentReversals = await _db.JournalEntries.IgnoreQueryFilters().AsNoTracking()
                .Include(x => x.Lines)
                .Where(x => x.CompanyId == companyId && x.ReversalOfId.HasValue &&
                    paymentJournalIds.Contains(x.ReversalOfId.Value))
                .ToListAsync(ct);
            var paymentReversalsByOriginal = paymentReversals.GroupBy(x => x.ReversalOfId!.Value)
                .ToDictionary(x => x.Key, x => x.ToList());
            if (paymentReversalsByOriginal.Any(x => x.Value.Count != 1) ||
                rawAllocationRows.Any(x =>
                    x.JournalSource != JournalSource.AP || x.JournalReference != x.PaymentNo ||
                    x.JournalReversalOfId.HasValue || x.EntryDate.Date != x.PaymentDate.Date ||
                    (x.JournalStatus != JournalStatus.Posted && x.JournalStatus != JournalStatus.Reversed) ||
                    (x.JournalStatus == JournalStatus.Reversed &&
                        (!paymentReversalsByOriginal.TryGetValue(x.Id, out var reversal) ||
                         reversal[0].Status != JournalStatus.Posted ||
                         reversal[0].Source != JournalSource.AP ||
                         reversal[0].ReversalOfId != x.Id ||
                         reversal[0].Reference != x.PaymentNo ||
                         reversal[0].EntryDate < x.EntryDate ||
                          !reversedPaymentJournals.TryGetValue(x.Id, out var reversedPaymentJournal) ||
                          !ReconciliationService.JournalReversesExactly(reversedPaymentJournal, reversal[0]))) ||
                    (x.JournalStatus == JournalStatus.Posted && paymentReversalsByOriginal.ContainsKey(x.Id))))
                throw new InvalidOperationException("AP ageing is blocked by payment allocations with an invalid or incomplete payment-reversal journal history.");
            var allocationRows = rawAllocationRows.Select(x => new
            {
                x.ApInvoiceId, x.PaymentDate, x.EntryDate, x.AmountApplied, x.JournalStatus,
                ReversalEntryDate = paymentReversalsByOriginal.TryGetValue(x.Id, out var reversal)
                    ? (DateTime?)reversal[0].EntryDate : null
            }).ToList();

            var creditApplicationRows = await (
                from application in _db.ApSupplierCreditApplications.IgnoreQueryFilters()
                join note in _db.ApSupplierCreditNotes.IgnoreQueryFilters()
                    on application.ApSupplierCreditNoteId equals note.Id
                join journal in _db.JournalEntries.IgnoreQueryFilters()
                    on note.JournalEntryId equals (Guid?)journal.Id
                where application.CompanyId == companyId && note.CompanyId == companyId &&
                    journal.CompanyId == companyId && invoiceIds.Contains(application.ApInvoiceId)
                select new
                {
                    application.ApInvoiceId, application.AppliedAmount, application.ApplicationDate,
                    application.ReversedAtUtc, NoteReversedAt = note.ReversedAtUtc,
                    NoteStatus = note.Status, JournalStatus = journal.Status, JournalDate = journal.EntryDate,
                    CreditNoteNo = note.CreditNoteNo, CreditNoteDate = note.CreditNoteDate,
                    JournalSource = journal.Source, JournalReference = journal.Reference,
                    JournalReversalOfId = journal.ReversalOfId
                }
            ).ToListAsync(ct);
            if (creditApplicationRows.Any(x => x.JournalSource != JournalSource.AP ||
                x.JournalReference != x.CreditNoteNo || x.JournalReversalOfId.HasValue ||
                x.JournalDate.Date != x.CreditNoteDate.Date))
                throw new InvalidOperationException("AP ageing is blocked by supplier-credit applications without exact same-company AP source-journal evidence.");
            var activeCreditApplications = creditApplicationRows.Where(x =>
                !x.ReversedAtUtc.HasValue && !x.NoteReversedAt.HasValue &&
                x.NoteStatus == ApSupplierCreditNoteStatus.Posted && x.JournalStatus == JournalStatus.Posted).ToList();

            var creditNotes = await _db.ApSupplierCreditNotes.IgnoreQueryFilters()
                .Where(x => x.CompanyId == companyId && (!supplierFilter.HasValue || x.SupplierId == supplierFilter.Value) && x.CreditNoteDate < endExclusive && x.JournalEntryId.HasValue)
                .ToListAsync(ct);
            var creditNoteIds = creditNotes.Select(x => x.Id).ToArray();
            var allCreditNoteApplications = creditNoteIds.Length == 0
                ? new List<ApSupplierCreditApplication>()
                : await _db.ApSupplierCreditApplications.IgnoreQueryFilters()
                    .Where(x => x.CompanyId == companyId && creditNoteIds.Contains(x.ApSupplierCreditNoteId))
                    .ToListAsync(ct);
            var creditApplicationsByNote = allCreditNoteApplications.GroupBy(x => x.ApSupplierCreditNoteId)
                .ToDictionary(x => x.Key, x => x.ToList());
            var creditJournalIds = creditNotes.Select(x => x.JournalEntryId!.Value).Distinct().ToArray();
            var creditJournals = await _db.JournalEntries.IgnoreQueryFilters().AsNoTracking()
                .Include(x => x.Lines)
                .Where(x => x.CompanyId == companyId &&
                    (creditJournalIds.Contains(x.Id) ||
                     (x.ReversalOfId.HasValue && creditJournalIds.Contains(x.ReversalOfId.Value))))
                .ToListAsync(ct);
            var creditReversalsByOriginal = creditJournals.Where(x => x.ReversalOfId.HasValue)
                .GroupBy(x => x.ReversalOfId!.Value)
                .ToDictionary(x => x.Key, x => (IReadOnlyCollection<JournalEntry>)x.ToList());
            var supplierIds = invoices.Select(x => x.SupplierId).Concat(creditNotes.Select(x => x.SupplierId)).Distinct().ToArray();
            var suppliers = await _db.Suppliers.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.CompanyId == companyId && supplierIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x.Name, ct);

            var fxRates = await _db.ExchangeRates.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.CompanyId == companyId && x.RateDate < endExclusive && x.Rate > 0m)
                .ToListAsync(ct);
            var companyCurrency = await _db.Companies.IgnoreQueryFilters().AsNoTracking()
                .Where(x => x.Id == companyId).Select(x => x.FunctionalCurrency).SingleAsync(ct);
            var supplierTotals = new Dictionary<Guid, (string Name, decimal Current, decimal Days30, decimal Days60, decimal Days90)>();

            decimal ToFunctionalCurrency(string currency, decimal amount, string documentNo)
            {
                var from = currency.Trim().ToUpperInvariant();
                var to = companyCurrency.Trim().ToUpperInvariant();
                if (from == to) return Math.Round(amount, 2, MidpointRounding.ToEven);
                var direct = fxRates.Where(x => x.FromCurrency.Equals(from, StringComparison.OrdinalIgnoreCase) &&
                    x.ToCurrency.Equals(to, StringComparison.OrdinalIgnoreCase));
                var inverse = fxRates.Where(x => x.FromCurrency.Equals(to, StringComparison.OrdinalIgnoreCase) &&
                    x.ToCurrency.Equals(from, StringComparison.OrdinalIgnoreCase));
                var selected = ExchangeRateResolver.SelectEffectiveRate(direct, inverse, asOfDate.Date);
                if (selected == null)
                    throw new InvalidOperationException(documentNo + " has no effective " + from + "/" + to + " closing rate for historical AP ageing.");
                var rate = selected.IsInverse ? 1m / selected.Rate.Rate : selected.Rate.Rate;
                return Math.Round(amount * rate, 2, MidpointRounding.ToEven);
            }

            void AddSupplierBalance(Guid supplierId, string supplierName, decimal amount, int ageDays)
            {
                var current = supplierTotals.GetValueOrDefault(supplierId,
                    (Name: supplierName, Current: 0m, Days30: 0m, Days60: 0m, Days90: 0m));
                if (ageDays <= 0) current.Current += amount;
                else if (ageDays <= 30) current.Days30 += amount;
                else if (ageDays <= 60) current.Days60 += amount;
                else current.Days90 += amount;
                supplierTotals[supplierId] = current;
            }

            foreach (var invoice in invoices)
            {
                var payments = allocationRows.Where(x => x.ApInvoiceId == invoice.Id).ToArray();
                var creditApps = activeCreditApplications.Where(x => x.ApInvoiceId == invoice.Id).ToArray();
                var paidNow = payments.Where(x => x.JournalStatus == JournalStatus.Posted).Sum(x => x.AmountApplied);
                var creditedNow = creditApps.Sum(x => x.AppliedAmount);
                var supplierPayable = invoice.Total - invoice.WhtAmount;
                if (invoice.Total < 0m || invoice.WhtAmount < 0m || invoice.WhtAmount > invoice.Total ||
                    payments.Any(x => x.AmountApplied < 0m) || creditApps.Any(x => x.AppliedAmount <= 0m) ||
                    paidNow + creditedNow > supplierPayable ||
                    (invoice.Status == InvoiceStatus.Cancelled
                        ? invoice.Outstanding != 0m || paidNow != 0m || creditedNow != 0m
                        : Math.Abs(invoice.Outstanding - Math.Max(0m, supplierPayable - paidNow - creditedNow)) > 0.01m))
                    throw new InvalidOperationException("AP invoice " + invoice.InvoiceNo +
                        " does not reconcile to its current reversal, posted payment and supplier-credit application history.");

                var paidAtDate = payments.Where(x => x.PaymentDate < endExclusive && x.EntryDate < endExclusive &&
                    (x.JournalStatus == JournalStatus.Posted ||
                     (x.JournalStatus == JournalStatus.Reversed && x.ReversalEntryDate >= endExclusive)))
                    .Sum(x => x.AmountApplied);
                var creditedAtDate = creditApplicationRows.Where(x => x.ApInvoiceId == invoice.Id &&
                    x.ApplicationDate < endExclusive &&
                    (!x.ReversedAtUtc.HasValue || x.ReversedAtUtc.Value >= endExclusive) &&
                    (!x.NoteReversedAt.HasValue || x.NoteReversedAt.Value >= endExclusive) &&
                    x.NoteStatus != ApSupplierCreditNoteStatus.Draft && x.JournalDate < endExclusive)
                    .Sum(x => x.AppliedAmount);
                var outstandingAtDate = Math.Max(0m, supplierPayable - paidAtDate - creditedAtDate);
                if (outstandingAtDate <= 0m) continue;
                var functionalOutstanding = ToFunctionalCurrency(invoice.Currency, outstandingAtDate, invoice.InvoiceNo);
                onDocument?.Invoke(invoice.InvoiceNo, invoice.SupplierInvoiceNo, functionalOutstanding);
                var daysOverdue = (asOfDate.Date - invoice.DueDate.Date).Days;
                AddSupplierBalance(invoice.SupplierId, invoice.Supplier?.Name ?? suppliers.GetValueOrDefault(invoice.SupplierId, "Unknown"),
                    functionalOutstanding, daysOverdue);
            }

            foreach (var note in creditNotes)
            {
                var journal = creditJournals.FirstOrDefault(x => x.Id == note.JournalEntryId);
                if (journal == null || journal.Source != JournalSource.AP ||
                    journal.Reference != note.CreditNoteNo ||
                    journal.EntryDate.Date != note.CreditNoteDate.Date)
                    throw new InvalidOperationException("AP ageing requires the exact same-company AP supplier-credit journal, credit-note reference and credit-note date.");

                var directReversals = creditReversalsByOriginal.GetValueOrDefault(journal.Id) ??
                    Array.Empty<JournalEntry>();
                var exactReversalLifecycle = ReconciliationService.HasExactJournalReversalLifecycle(
                    journal, directReversals, note.ReversalJournalEntryId);
                var noteLifecycleValid = note.Status switch
                {
                    ApSupplierCreditNoteStatus.Posted =>
                        journal.Status == JournalStatus.Posted &&
                        !note.ReversedAtUtc.HasValue && !note.ReversalJournalEntryId.HasValue,
                    ApSupplierCreditNoteStatus.Reversed =>
                        journal.Status == JournalStatus.Reversed &&
                        note.ReversedAtUtc.HasValue && directReversals.Count == 1 &&
                        directReversals.Single().EntryDate.Date == note.ReversedAtUtc.Value.Date,
                    _ => false
                };
                if (!exactReversalLifecycle || !noteLifecycleValid)
                    throw new InvalidOperationException("AP ageing is blocked by an incomplete, mismatched or non-exact supplier-credit reversal journal lifecycle.");

                var reversalDate = note.Status == ApSupplierCreditNoteStatus.Reversed
                    ? directReversals.Single().EntryDate : (DateTime?)null;
                var wasPostedAtDate = journal.EntryDate < endExclusive &&
                    (journal.Status == JournalStatus.Posted ||
                     (journal.Status == JournalStatus.Reversed && reversalDate >= endExclusive));
                if (!wasPostedAtDate)
                    continue;
                var noteApplications = creditApplicationsByNote.GetValueOrDefault(note.Id) ?? new List<ApSupplierCreditApplication>();
                var activeAppliedNow = noteApplications.Where(x => !x.ReversedAtUtc.HasValue).Sum(x => x.AppliedAmount);
                if (note.Status == ApSupplierCreditNoteStatus.Posted &&
                    Math.Abs(note.CreditBalance - (note.SupplierCreditAmount - activeAppliedNow)) > 0.01m)
                    throw new InvalidOperationException("Supplier credit note " + note.CreditNoteNo +
                        " does not reconcile to its application history.");
                var appliedAtDate = noteApplications.Where(x => x.ApplicationDate < endExclusive &&
                    (!x.ReversedAtUtc.HasValue || x.ReversedAtUtc.Value >= endExclusive)).Sum(x => x.AppliedAmount);
                var unappliedAtDate = Math.Max(0m, note.SupplierCreditAmount - appliedAtDate);
                if (unappliedAtDate <= 0m) continue;
                var amount = -ToFunctionalCurrency(note.Currency, unappliedAtDate, note.CreditNoteNo);
                onDocument?.Invoke(note.CreditNoteNo, null, amount);
                var ageDays = (asOfDate.Date - note.CreditNoteDate.Date).Days;
                AddSupplierBalance(note.SupplierId, suppliers.GetValueOrDefault(note.SupplierId, "Unknown"), amount, ageDays);
            }

            return supplierTotals.Select(x =>
                (x.Key, x.Value.Name, x.Value.Current, x.Value.Days30, x.Value.Days60,
                    x.Value.Days90, x.Value.Current + x.Value.Days30 + x.Value.Days60 + x.Value.Days90)).ToList();
        }

        private async Task<Guid> ResolveInventoryAccountAsync(Guid companyId, string key, GlAccountType expectedType,
            string description, CancellationToken ct)
        {
            var setting = await _db.CompanySettings.FirstOrDefaultAsync(s => s.CompanyId == companyId && s.Key == key, ct);
            if (setting == null || !Guid.TryParse(setting.Value, out var accountId))
                throw new InvalidOperationException($"Configure the {description} account in Inventory > Accounting Setup.");
            if (!await _db.GlAccounts.AnyAsync(a => a.Id == accountId && a.CompanyId == companyId &&
                a.IsActive && a.IsPostable && a.Type == expectedType, ct))
                throw new InvalidOperationException($"The configured {description} account must be active, postable and of type {expectedType} in this company.");
            return accountId;
        }

        private async Task<string> GenerateNoAsync(Guid companyId, string prefix, CancellationToken ct)
        {
            var yearPrefix = $"{prefix}-{DateTime.UtcNow:yyyy}-";
            // Serialise concurrent number generation (the lock lasts until the request's transaction ends).
            await _db.TryAcquireTransactionLockAsync($"docno:{companyId:N}:AP", ct);
            var count = await _db.ApInvoices.IgnoreQueryFilters().CountAsync(i => i.CompanyId == companyId, ct)
                        + await _db.ApPayments.IgnoreQueryFilters().CountAsync(p => p.CompanyId == companyId, ct)
                        + await _db.ApSupplierCreditNotes.IgnoreQueryFilters().CountAsync(x => x.CompanyId == companyId, ct);
            return $"{yearPrefix}{(count + 1):D5}";
        }
    }
}
