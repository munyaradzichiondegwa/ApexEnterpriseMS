using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services
{
    public record PoLineRequest(Guid InventoryItemId, decimal Quantity, decimal UnitCost);
    public record GrnLineRequest(Guid PurchaseOrderLineId, Guid InventoryItemId, decimal QuantityReceived, decimal UnitCost, string? LotNumber = null, string? SerialNumber = null, DateTime? ExpiryDate = null);
    public record SupplierReturnLineRequest(Guid GoodsReceiptLineId, decimal Quantity, Guid? ApInvoiceLineId = null);

    /// <summary>PRD Module 11 (Supply Chain & Procurement): PO creation and approval, goods receipt
    /// (which increases inventory via InventoryService and posts a GRN accrual to the GL), feeding
    /// the three-way match (PO / GRN / AP Invoice).</summary>
    public record ProcurementLifecycleReconciliation(
        Guid PurchaseOrderId, string PurchaseOrderNo, string PurchaseOrderStatus,
        decimal PurchaseOrderAmount, decimal PurchaseOrderLineAmount,
        decimal GoodsReceivedAmount, decimal InventoryReceiptJournalAmount,
        decimal PostedApInvoiceBaseAmount, decimal ReversedApInvoiceBaseAmount,
        decimal PostedInventoryInvoiceAmount,
        decimal NetPaymentAppliedAmount, decimal ReversedPaymentAppliedAmount, decimal InvoicePaidAmount,
        decimal OpenAccrualAmount, decimal ReversedAccrualAmount, decimal AccrualDoubleCountAmount,
        decimal CommitmentAmount, decimal CommitmentRealisedAmount, decimal CommitmentLedgerAmount,
        decimal CommitmentLedgerRealisedAmount, decimal CommitmentOutstandingAmount,
        decimal CommitmentLedgerOutstandingAmount, int ReleasedCommitmentCount,
        decimal ReceiptVariance, decimal InvoiceReceiptVariance, decimal CommitmentAmountVariance,
        decimal CommitmentRealisationVariance, decimal PaymentAllocationVariance,
        bool Reconciled, IReadOnlyList<string> Exceptions);

    public class SupplyChainService
    {
        private readonly ApexErpDbContext _db;
        private readonly InventoryService _inventory;

        public SupplyChainService(ApexErpDbContext db, InventoryService inventory)
        {
            _db = db;
            _inventory = inventory;
        }

        public Task<PurchaseOrder> CreatePurchaseOrderAsync(Guid companyId, Guid vendorId, DateTime issueDate,
            DateTime? expectedDelivery, IEnumerable<PoLineRequest> lines, Guid? fundCentreId = null,
            Guid? grantId = null, CancellationToken ct = default, Guid? projectId = null)
        {
            // Purchase orders are currency-bearing source records in the company-configuration guard.
            // Hold the shared lock before reading vendor currency, company settings or project dimensions.
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireCompanyAccountingConfigurationLockAsync(companyId, token);
                return await CreatePurchaseOrderCoreAsync(companyId, vendorId, issueDate, expectedDelivery,
                    lines, fundCentreId, grantId, token, projectId);
            }, ct);
        }

        private async Task<PurchaseOrder> CreatePurchaseOrderCoreAsync(Guid companyId, Guid vendorId, DateTime issueDate,
            DateTime? expectedDelivery, IEnumerable<PoLineRequest> lines, Guid? fundCentreId = null, Guid? grantId = null, CancellationToken ct = default, Guid? projectId = null)
        {
            if (lines == null) throw new ArgumentNullException(nameof(lines));
            var requestedLines = lines.ToList();
            if (requestedLines.Count == 0)
                throw new InvalidOperationException("A purchase order must contain at least one line.");
            if (requestedLines.Any(line => line.InventoryItemId == Guid.Empty || line.Quantity <= 0m || line.UnitCost < 0m))
                throw new InvalidOperationException("Purchase-order lines require an inventory item, positive quantity and non-negative unit cost.");
            if (issueDate == default)
                throw new InvalidOperationException("A valid purchase-order issue date is required.");
            if (expectedDelivery.HasValue && expectedDelivery.Value.Date < issueDate.Date)
                throw new InvalidOperationException("Expected delivery cannot be earlier than the purchase-order issue date.");

            var vendor = await _db.Vendors.FirstOrDefaultAsync(v => v.Id == vendorId && v.CompanyId == companyId, ct)
                ?? throw new InvalidOperationException("Vendor not found.");
            var today = DateTime.UtcNow.Date;
            if (!vendor.IsApproved || vendor.IsBlacklisted)
                throw new InvalidOperationException("Purchase orders may only be raised against approved, non-blacklisted vendors.");
            if (!vendor.TaxClearanceValidTo.HasValue || vendor.TaxClearanceValidTo.Value.Date < today ||
                !vendor.RegistrationValidTo.HasValue || vendor.RegistrationValidTo.Value.Date < today)
                throw new InvalidOperationException("The vendor's tax-clearance and company-registration documents must both be current.");

            var itemIds = requestedLines.Select(l => l.InventoryItemId).Distinct().ToList();
            var eligibleItemCount = await _db.InventoryItems.CountAsync(i =>
                i.CompanyId == companyId && i.IsActive && itemIds.Contains(i.Id), ct);
            if (eligibleItemCount != itemIds.Count)
                throw new InvalidOperationException("Every purchase-order item must be active and belong to this company.");
            var company = await _db.Companies.FirstOrDefaultAsync(c => c.Id == companyId, ct)
                ?? throw new InvalidOperationException("Company not found.");
            Project? project = null;
            if (projectId.HasValue)
            {
                project = await _db.Projects.FirstOrDefaultAsync(p => p.Id == projectId.Value && p.CompanyId == companyId, ct)
                    ?? throw new InvalidOperationException("The selected project does not belong to this company.");
                if (project.Status is not (ProjectStatus.Planning or ProjectStatus.Active))
                    throw new InvalidOperationException("A procurement commitment cannot be created for a completed or cancelled project.");
                if (grantId.HasValue && project.GrantId != grantId)
                    throw new InvalidOperationException("A project-linked purchase order cannot use a grant different from the project's configured grant.");
                grantId ??= project.GrantId;
            }
            var poCurrency = (vendor.Currency ?? string.Empty).Trim().ToUpperInvariant();
            if (poCurrency.Length != 3 || poCurrency.Any(ch => ch < 'A' || ch > 'Z'))
                throw new InvalidOperationException("The vendor must have a valid three-letter ISO currency before a purchase order can be created.");
            if (fundCentreId.HasValue && company.IsPublicSectorEntity &&
                !string.Equals(poCurrency, company.FunctionalCurrency, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("A public-sector purchase order linked to a fund centre must be denominated in the company's functional currency. Foreign-currency procurement requires an approved FX commitment workflow.");

            var lineEntities = requestedLines.Select(l => new PurchaseOrderLine
            {
                InventoryItemId = l.InventoryItemId,
                QuantityOrdered = l.Quantity,
                QuantityReceived = 0,
                UnitCost = l.UnitCost,
                LineTotal = Math.Round(l.Quantity * l.UnitCost, 6)
            }).ToList();

            var poNo = await GeneratePoNoAsync(companyId, ct);
            var po = new PurchaseOrder
            {
                CompanyId = companyId,
                PoNo = poNo,
                VendorId = vendorId,
                IssueDate = issueDate,
                ExpectedDelivery = expectedDelivery,
                Status = PurchaseOrderStatus.Draft,
                Total = lineEntities.Sum(l => l.LineTotal),
                Currency = poCurrency,
                FundCentreId = fundCentreId,
                GrantId = grantId,
                ProjectId = projectId,
                Lines = lineEntities
            };
            _db.PurchaseOrders.Add(po);
            await _db.SaveChangesAsync(ct);
            return po;
        }

        public Task<PurchaseOrder> ApproveAsync(Guid companyId, Guid poId, Guid approvedBy, CancellationToken ct = default)
        {
            return _db.InTransactionAsync(async token =>
            {
                await _db.AcquireTransactionLockAsync($"purchase-order:{companyId:N}:{poId:N}", token);
                var po = await _db.PurchaseOrders.FirstOrDefaultAsync(p => p.Id == poId && p.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Purchase order not found.");
                if (po.Status != PurchaseOrderStatus.Submitted && po.Status != PurchaseOrderStatus.Draft)
                    throw new InvalidOperationException("Purchase order cannot be approved in its current status.");
                if (po.CreatedBy.HasValue && po.CreatedBy.Value == approvedBy)
                    throw new InvalidOperationException("The purchase-order preparer cannot approve their own purchase order.");
                var vendor = await _db.Vendors.FirstOrDefaultAsync(v => v.Id == po.VendorId && v.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("The purchase-order vendor no longer exists in this company.");
                var today = DateTime.UtcNow.Date;
                if (!vendor.IsApproved || vendor.IsBlacklisted ||
                    !vendor.TaxClearanceValidTo.HasValue || vendor.TaxClearanceValidTo.Value.Date < today ||
                    !vendor.RegistrationValidTo.HasValue || vendor.RegistrationValidTo.Value.Date < today)
                    throw new InvalidOperationException("The vendor must remain approved, unblacklisted and document-compliant at purchase-order approval.");
                if (string.IsNullOrWhiteSpace(po.Currency))
                    throw new InvalidOperationException("This legacy purchase order has no verified currency. Reconcile its contractual denomination before approval.");
                if (po.ProjectId.HasValue)
                {
                    var project = await _db.Projects.FirstOrDefaultAsync(p =>
                        p.Id == po.ProjectId.Value && p.CompanyId == companyId, token)
                        ?? throw new InvalidOperationException("The linked project no longer belongs to this company.");
                    if (project.Status is not (ProjectStatus.Planning or ProjectStatus.Active))
                        throw new InvalidOperationException("A purchase order cannot be approved against a closed project.");
                    if (project.GrantId != po.GrantId)
                        throw new InvalidOperationException("The purchase-order grant attribution no longer matches the linked project.");
                }
                if (po.GrantId.HasValue && !await _db.Grants.AnyAsync(g =>
                    g.Id == po.GrantId.Value && g.CompanyId == companyId && g.Status == GrantStatus.Active, token))
                    throw new InvalidOperationException("The purchase-order grant must remain active in this company at approval.");
                if (po.FundCentreId.HasValue)
                {
                    var company = await _db.Companies.FirstOrDefaultAsync(c => c.Id == companyId, token)
                        ?? throw new InvalidOperationException("Company not found.");
                    if (company.IsPublicSectorEntity &&
                        !string.Equals(po.Currency, company.FunctionalCurrency, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("A public-sector budget commitment must be denominated in the company's functional currency.");
                }
                po.Status = PurchaseOrderStatus.Approved;
                po.ApprovedBy = approvedBy;
                await _db.SaveChangesAsync(token);
                return po;
            }, ct);
        }

        /// <summary>Records a goods receipt against an approved PO, increasing inventory quantity/value
        /// and updating PO fulfilment status (partial/fulfilled).</summary>
        public Task<GoodsReceipt> ReceiveGoodsAsync(Guid companyId, Guid poId, DateTime receiptDate,
            Guid? warehouseId, IEnumerable<GrnLineRequest> lines, CancellationToken ct = default)
        {
            var receiptLines = lines?.ToList() ?? throw new ArgumentNullException(nameof(lines));
            if (receiptLines.Count == 0)
                throw new InvalidOperationException("A goods receipt must contain at least one PO line.");

            return _db.InTransactionAsync(async token =>
            {
                // Serialize receipts against the same PO so concurrent GRNs cannot over-receive it.
                await _db.AcquireTransactionLockAsync($"purchase-order:{companyId:N}:{poId:N}", token);
                var po = await _db.PurchaseOrders.Include(p => p.Lines)
                    .FirstOrDefaultAsync(p => p.Id == poId && p.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Purchase order not found.");
                if (po.Status is not (PurchaseOrderStatus.Approved or PurchaseOrderStatus.Partial))
                    throw new InvalidOperationException("Only approved purchase orders can receive goods.");
                var vendor = await _db.Vendors.FirstOrDefaultAsync(v =>
                    v.Id == po.VendorId && v.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("The purchase-order vendor no longer belongs to this company.");
                if (!vendor.IsApproved || vendor.IsBlacklisted)
                    throw new InvalidOperationException("Goods cannot be received from a vendor that is no longer approved or has been blacklisted.");
                if (!vendor.TaxClearanceValidTo.HasValue || vendor.TaxClearanceValidTo.Value.Date < receiptDate.Date ||
                    !vendor.RegistrationValidTo.HasValue || vendor.RegistrationValidTo.Value.Date < receiptDate.Date)
                    throw new InvalidOperationException("Vendor tax-clearance and registration evidence must be valid on the goods-receipt date.");
                if (_db.CurrentCompanyId != companyId)
                    throw new InvalidOperationException("The active company context does not match the purchase order company.");
                var company = await _db.Companies.IgnoreQueryFilters().FirstOrDefaultAsync(x => x.Id == companyId, token)
                    ?? throw new InvalidOperationException("Company not found.");
                if (string.IsNullOrWhiteSpace(po.Currency) ||
                    !string.Equals(po.Currency, company.FunctionalCurrency, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Inventory goods receipts currently require the PO currency to equal the company functional currency; foreign-currency GRN valuation is not yet enabled.");
                if (receiptDate.Date < po.IssueDate.Date)
                    throw new InvalidOperationException("A goods receipt date cannot precede the purchase-order issue date.");
                if (warehouseId.HasValue && !await _db.Warehouses.AnyAsync(w =>
                    w.Id == warehouseId.Value && w.CompanyId == companyId && w.IsActive, token))
                    throw new InvalidOperationException("The selected warehouse is not active in this company.");

                var grnNo = await GenerateGrnNoAsync(companyId, token);
                var grn = new GoodsReceipt
                {
                    CompanyId = companyId, GrnNo = grnNo, PurchaseOrderId = poId,
                    ReceiptDate = receiptDate, WarehouseId = warehouseId
                };

                foreach (var lr in receiptLines)
                {
                    if (lr.QuantityReceived <= 0m)
                        throw new InvalidOperationException("Goods receipt quantities must be greater than zero.");
                    if (lr.UnitCost < 0m)
                        throw new InvalidOperationException("Goods receipt unit cost cannot be negative.");

                    var poLine = po.Lines.FirstOrDefault(l => l.Id == lr.PurchaseOrderLineId)
                        ?? throw new InvalidOperationException("PO line not found.");
                    if (poLine.InventoryItemId != lr.InventoryItemId)
                        throw new InvalidOperationException("The received inventory item does not match the purchase order line.");
                    if (Math.Round(lr.UnitCost, 6) != Math.Round(poLine.UnitCost, 6))
                        throw new InvalidOperationException("Goods receipt unit cost must match the approved purchase-order price. Record price variances through an approved change or invoice-discrepancy process.");
                    if (!await _db.InventoryItems.AnyAsync(i =>
                        i.Id == lr.InventoryItemId && i.CompanyId == companyId && i.IsActive, token))
                        throw new InvalidOperationException("The received inventory item is no longer active in this company.");

                    var remainingQty = poLine.QuantityOrdered - poLine.QuantityReceived;
                    if (lr.QuantityReceived > remainingQty)
                        throw new InvalidOperationException($"Receiving {lr.QuantityReceived} exceeds remaining ordered quantity {remainingQty}.");

                    poLine.QuantityReceived += lr.QuantityReceived;
                    var receiptLine = new GoodsReceiptLine
                    {
                        PurchaseOrderLineId = poLine.Id,
                        InventoryItemId = lr.InventoryItemId,
                        QuantityReceived = lr.QuantityReceived,
                        UnitCost = lr.UnitCost,
                        LotNumber = string.IsNullOrWhiteSpace(lr.LotNumber) ? null : lr.LotNumber.Trim(),
                        SerialNumber = string.IsNullOrWhiteSpace(lr.SerialNumber) ? null : lr.SerialNumber.Trim(),
                        ExpiryDate = lr.ExpiryDate?.Date
                    };
                    grn.Lines.Add(receiptLine);

                    Guid? projectCostCentreId = null;
                    if (po.ProjectId.HasValue)
                    {
                        var project = await _db.Projects.FirstOrDefaultAsync(
                            p => p.Id == po.ProjectId.Value && p.CompanyId == companyId, token)
                            ?? throw new InvalidOperationException("The purchase-order project no longer belongs to this company.");
                        if (project.Status is not (ProjectStatus.Planning or ProjectStatus.Active))
                            throw new InvalidOperationException("Goods cannot be received against a closed project; resolve the outstanding commitment before closeout.");
                        if (project.GrantId != po.GrantId)
                            throw new InvalidOperationException("The purchase-order grant no longer matches the linked project.");
                        if (po.GrantId.HasValue && !await _db.Grants.AnyAsync(g =>
                            g.Id == po.GrantId.Value && g.CompanyId == companyId &&
                            g.Status == GrantStatus.Active, token))
                            throw new InvalidOperationException("The linked project grant must remain active at goods receipt.");
                        projectCostCentreId = project.CostCentreId;
                    }
                    var movement = await _inventory.ReceiveAsync(companyId, lr.InventoryItemId, warehouseId, lr.QuantityReceived,
                        lr.UnitCost, receiptDate, MovementType.GRN, grnNo, projectCostCentreId, token,
                        po.ProjectId, po.FundCentreId, po.GrantId,
                        lotNumber: lr.LotNumber, serialNumber: lr.SerialNumber, expiryDate: lr.ExpiryDate);
                    receiptLine.InventoryMovementId = movement.Id;
                }

                po.Status = po.Lines.All(l => l.QuantityReceived >= l.QuantityOrdered)
                    ? PurchaseOrderStatus.Fulfilled
                    : PurchaseOrderStatus.Partial;

                _db.GoodsReceipts.Add(grn);
                await _db.SaveChangesAsync(token);
                return grn;
            }, ct);
        }

        public Task<SupplierReturn> CreateSupplierReturnAsync(Guid companyId, Guid goodsReceiptId,
            DateTime returnDate, string reason, IEnumerable<SupplierReturnLineRequest>? requestedLines,
            Guid preparedBy, bool isFullGrnReversal = false, CancellationToken ct = default)
        {
            if (returnDate == default || preparedBy == Guid.Empty || string.IsNullOrWhiteSpace(reason))
                throw new InvalidOperationException("A return date, reason and preparer are required.");

            return _db.InTransactionAsync(async token =>
            {
                var receipt = await _db.GoodsReceipts.Include(x => x.Lines)
                    .FirstOrDefaultAsync(x => x.Id == goodsReceiptId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Goods receipt not found in this company.");
                await _db.AcquireTransactionLockAsync("purchase-order:" + companyId.ToString("N") + ":" + receipt.PurchaseOrderId.ToString("N"), token);
                await _db.AcquireTransactionLockAsync("supplier-return-number:" + companyId.ToString("N") + ":" + returnDate.ToString("yyyyMMdd"), token);
                await _db.Entry(receipt).ReloadAsync(token);
                if (!await HasPostedGoodsReceiptEvidenceAsync(companyId, receipt.Id, token))
                    throw new InvalidOperationException("Supplier returns require every source GRN line to retain its exact inventory movement and posted journal evidence.");
                var po = await _db.PurchaseOrders.Include(x => x.Lines)
                    .FirstOrDefaultAsync(x => x.Id == receipt.PurchaseOrderId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("The goods receipt purchase order was not found in this company.");
                if (returnDate.Date < receipt.ReceiptDate.Date)
                    throw new InvalidOperationException("A supplier return cannot be backdated before its source goods receipt.");

                var receiptIds = await _db.GoodsReceipts.Where(x =>
                    x.CompanyId == companyId && x.PurchaseOrderId == po.Id).Select(x => x.Id).ToListAsync(token);
                var allReceiptLines = await _db.GoodsReceiptLines.Where(x => receiptIds.Contains(x.GoodsReceiptId)).ToListAsync(token);
                var returnHeaders = await _db.SupplierReturns.Include(x => x.Lines)
                    .Where(x => x.CompanyId == companyId && x.PurchaseOrderId == po.Id &&
                        (x.Status == "Draft" || x.Status == "Posted")).ToListAsync(token);
                var invoices = await _db.ApInvoices.Include(x => x.Lines)
                    .Where(x => x.CompanyId == companyId && x.PurchaseOrderId == po.Id &&
                        x.Status != InvoiceStatus.Draft && x.Status != InvoiceStatus.Cancelled).ToListAsync(token);

                var lineRequests = requestedLines?.ToList() ?? new List<SupplierReturnLineRequest>();
                if (isFullGrnReversal)
                {
                    lineRequests = new List<SupplierReturnLineRequest>();
                    foreach (var receiptLine in receipt.Lines)
                    {
                        var poLine = po.Lines.First(x => x.Id == receiptLine.PurchaseOrderLineId);
                        var invoiced = GetInvoicedQuantityForPurchaseOrderLine(invoices, po.Lines, poLine);
                        if (invoiced > 0m)
                            throw new InvalidOperationException("A full GRN reversal is blocked while any quantity on the purchase order has been invoiced; reverse or credit the AP invoice through its controlled workflow first.");
                        var alreadyReturned = returnHeaders.SelectMany(x => x.Lines)
                            .Where(x => x.GoodsReceiptLineId == receiptLine.Id).Sum(x => x.Quantity);
                        var remaining = receiptLine.QuantityReceived - alreadyReturned;
                        if (remaining > 0m) lineRequests.Add(new SupplierReturnLineRequest(receiptLine.Id, remaining));
                    }
                }
                if (lineRequests.Count == 0 || lineRequests.Any(x => x.GoodsReceiptLineId == Guid.Empty || x.Quantity <= 0m) ||
                    lineRequests.Select(x => x.GoodsReceiptLineId).Distinct().Count() != lineRequests.Count)
                    throw new InvalidOperationException("A supplier return must contain unique goods-receipt lines with positive quantities.");

                var header = new SupplierReturn
                {
                    CompanyId = companyId,
                    ReturnNumber = "SR-" + returnDate.ToString("yyyyMMdd") + "-" +
                        ((await _db.SupplierReturns.CountAsync(x => x.CompanyId == companyId &&
                            x.ReturnNumber.StartsWith("SR-" + returnDate.ToString("yyyyMMdd") + "-"), token)) + 1).ToString("D4"),
                    GoodsReceiptId = receipt.Id,
                    PurchaseOrderId = po.Id,
                    ReturnDate = returnDate,
                    Reason = reason.Trim(),
                    Status = "Draft",
                    IsFullGrnReversal = isFullGrnReversal,
                    PreparedBy = preparedBy
                };

                var pendingReturnByPoLine = new Dictionary<Guid, decimal>();
                foreach (var request in lineRequests)
                {
                    var receiptLine = receipt.Lines.FirstOrDefault(x => x.Id == request.GoodsReceiptLineId)
                        ?? throw new InvalidOperationException("A return line must belong to the selected goods receipt.");
                    var poLine = po.Lines.FirstOrDefault(x => x.Id == receiptLine.PurchaseOrderLineId)
                        ?? throw new InvalidOperationException("The source purchase-order line no longer exists.");
                    var priorReceiptReturns = returnHeaders.SelectMany(x => x.Lines)
                        .Where(x => x.GoodsReceiptLineId == receiptLine.Id).Sum(x => x.Quantity);
                    if (request.Quantity > receiptLine.QuantityReceived - priorReceiptReturns)
                        throw new InvalidOperationException("The return quantity exceeds the unreturned quantity on its goods-receipt line.");
                    var invoiced = GetInvoicedQuantityForPurchaseOrderLine(invoices, po.Lines, poLine);
                    var draftReturnsForPoLine = returnHeaders.Where(x => x.Status == "Draft")
                        .SelectMany(x => x.Lines)
                        .Where(x => !x.ApInvoiceLineId.HasValue && allReceiptLines.Any(r =>
                            r.Id == x.GoodsReceiptLineId && r.PurchaseOrderLineId == poLine.Id))
                        .Sum(x => x.Quantity);
                    if (request.ApInvoiceLineId.HasValue)
                    {
                        var sourceInvoiceLine = invoices.SelectMany(x => x.Lines)
                            .SingleOrDefault(x => x.Id == request.ApInvoiceLineId.Value)
                            ?? throw new InvalidOperationException("An invoiced supplier return must identify a posted AP invoice line belonging to this purchase order.");
                        if (sourceInvoiceLine.PurchaseOrderLineId != poLine.Id ||
                            sourceInvoiceLine.InventoryItemId != receiptLine.InventoryItemId)
                            throw new InvalidOperationException("The AP invoice line must belong to the same purchase-order line and inventory item as the returned receipt line.");
                        var alreadyReturned = returnHeaders.SelectMany(x => x.Lines)
                            .Where(x => x.ApInvoiceLineId == sourceInvoiceLine.Id).Sum(x => x.Quantity);
                        var pendingForInvoiceLine = header.Lines.Where(x => x.ApInvoiceLineId == sourceInvoiceLine.Id).Sum(x => x.Quantity);
                        if (request.Quantity + alreadyReturned + pendingForInvoiceLine > sourceInvoiceLine.Quantity + 0.000001m)
                            throw new InvalidOperationException("The return exceeds the unreturned quantity on its exact AP invoice line.");
                    }
                    else
                    {
                        var availableUnbilled = poLine.QuantityReceived - invoiced - draftReturnsForPoLine - pendingReturnByPoLine.GetValueOrDefault(poLine.Id);
                        if (request.Quantity > availableUnbilled)
                            throw new InvalidOperationException("A return of invoiced goods must identify the exact posted AP invoice line; otherwise only unbilled received quantities may be returned.");
                    }
                    if (!request.ApInvoiceLineId.HasValue)
                        pendingReturnByPoLine[poLine.Id] = pendingReturnByPoLine.GetValueOrDefault(poLine.Id) + request.Quantity;
                    header.Lines.Add(new SupplierReturnLine
                    {
                        CompanyId = companyId, GoodsReceiptLineId = receiptLine.Id,
                        InventoryItemId = receiptLine.InventoryItemId, Quantity = request.Quantity,
                        UnitCost = receiptLine.UnitCost, ApInvoiceLineId = request.ApInvoiceLineId
                    });
                }

                _db.SupplierReturns.Add(header);
                await _db.SaveChangesAsync(token);
                return header;
            }, ct);
        }

        public Task<SupplierReturn> PostSupplierReturnAsync(Guid companyId, Guid supplierReturnId,
            Guid postedBy, CancellationToken ct = default)
        {
            if (postedBy == Guid.Empty)
                throw new InvalidOperationException("A posting user is required.");

            return _db.InTransactionAsync(async token =>
            {
                var header = await _db.SupplierReturns.Include(x => x.Lines)
                    .FirstOrDefaultAsync(x => x.Id == supplierReturnId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Supplier return not found.");
                await _db.AcquireTransactionLockAsync("purchase-order:" + companyId.ToString("N") + ":" + header.PurchaseOrderId.ToString("N"), token);
                // The header was loaded before waiting for the PO lock; refresh it after acquiring the lock.
                await _db.Entry(header).ReloadAsync(token);
                if (header.Status != "Draft")
                    throw new InvalidOperationException("Only a draft supplier return can be posted.");
                if (header.PreparedBy == postedBy)
                    throw new InvalidOperationException("The supplier-return preparer cannot post their own return.");

                var receipt = await _db.GoodsReceipts.Include(x => x.Lines)
                    .FirstOrDefaultAsync(x => x.Id == header.GoodsReceiptId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("The source goods receipt no longer exists.");
                if (!await HasPostedGoodsReceiptEvidenceAsync(companyId, receipt.Id, token))
                    throw new InvalidOperationException("A supplier return cannot be posted unless every source GRN line retains its exact inventory movement and posted journal evidence.");
                var po = await _db.PurchaseOrders.Include(x => x.Lines)
                    .FirstOrDefaultAsync(x => x.Id == header.PurchaseOrderId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("The source purchase order no longer exists.");
                var receiptIds = await _db.GoodsReceipts.Where(x =>
                    x.CompanyId == companyId && x.PurchaseOrderId == po.Id).Select(x => x.Id).ToListAsync(token);
                var allReceiptLines = await _db.GoodsReceiptLines.Where(x => receiptIds.Contains(x.GoodsReceiptId)).ToListAsync(token);
                var otherReturns = await _db.SupplierReturns.Include(x => x.Lines)
                    .Where(x => x.CompanyId == companyId && x.PurchaseOrderId == po.Id &&
                        x.Id != header.Id && (x.Status == "Draft" || x.Status == "Posted")).ToListAsync(token);
                var invoices = await _db.ApInvoices.Include(x => x.Lines)
                    .Where(x => x.CompanyId == companyId && x.PurchaseOrderId == po.Id &&
                        x.Status != InvoiceStatus.Draft && x.Status != InvoiceStatus.Cancelled).ToListAsync(token);

                // A receipt may contain several lines for the same PO line. Validate the
                // entire return as a group before issuing stock, not each line in isolation.
                foreach (var group in header.Lines.GroupBy(line =>
                    receipt.Lines.FirstOrDefault(r => r.Id == line.GoodsReceiptLineId)?.PurchaseOrderLineId
                    ?? throw new InvalidOperationException("A supplier-return line no longer belongs to its source receipt.")))
                {
                    var poLine = po.Lines.FirstOrDefault(x => x.Id == group.Key)
                        ?? throw new InvalidOperationException("The source purchase-order line no longer exists.");
                    var invoiced = GetInvoicedQuantityForPurchaseOrderLine(invoices, po.Lines, poLine);
                    var unbilledReturnQuantity = group.Where(x => !x.ApInvoiceLineId.HasValue).Sum(x => x.Quantity);
                    var priorDraftUnbilled = otherReturns.Where(x => x.Status == "Draft")
                        .SelectMany(x => x.Lines)
                        .Where(x => !x.ApInvoiceLineId.HasValue && allReceiptLines.Any(r =>
                            r.Id == x.GoodsReceiptLineId && r.PurchaseOrderLineId == poLine.Id)).Sum(x => x.Quantity);
                    var priorPostedCredited = otherReturns.Where(x => x.Status == "Posted")
                        .SelectMany(x => x.Lines)
                        .Where(x => x.ApInvoiceLineId.HasValue && allReceiptLines.Any(r =>
                            r.Id == x.GoodsReceiptLineId && r.PurchaseOrderLineId == poLine.Id)).Sum(x => x.Quantity);
                    if (unbilledReturnQuantity > poLine.QuantityReceived - invoiced + priorPostedCredited - priorDraftUnbilled)
                        throw new InvalidOperationException("The combined unbilled return quantity exceeds the remaining unbilled quantity on the purchase-order line.");
                    foreach (var invoiceGroup in group.Where(x => x.ApInvoiceLineId.HasValue).GroupBy(x => x.ApInvoiceLineId))
                    {
                        var invoiceLine = invoices.SelectMany(x => x.Lines).SingleOrDefault(x => x.Id == invoiceGroup.Key!.Value)
                            ?? throw new InvalidOperationException("The linked AP invoice line is no longer posted and available for return credit.");
                        var previouslyReturned = otherReturns.SelectMany(x => x.Lines)
                            .Where(x => x.ApInvoiceLineId == invoiceLine.Id).Sum(x => x.Quantity);
                        if (invoiceGroup.Sum(x => x.Quantity) + previouslyReturned > invoiceLine.Quantity + 0.000001m)
                            throw new InvalidOperationException("The combined return exceeds the remaining quantity on its exact AP invoice line.");
                    }
                }

                foreach (var line in header.Lines)
                {
                    var receiptLine = receipt.Lines.FirstOrDefault(x => x.Id == line.GoodsReceiptLineId)
                        ?? throw new InvalidOperationException("A supplier-return line no longer belongs to its source receipt.");
                    if (line.Quantity <= 0m || line.InventoryItemId != receiptLine.InventoryItemId ||
                        Math.Abs(line.UnitCost - receiptLine.UnitCost) > 0.000001m)
                        throw new InvalidOperationException("Supplier-return item, quantity and original unit price must remain identical to the source GRN line.");
                    var poLine = po.Lines.FirstOrDefault(x => x.Id == receiptLine.PurchaseOrderLineId)
                        ?? throw new InvalidOperationException("The source purchase-order line no longer exists.");
                    var priorReceiptReturns = otherReturns.SelectMany(x => x.Lines)
                        .Where(x => x.GoodsReceiptLineId == receiptLine.Id).Sum(x => x.Quantity);
                    if (line.Quantity > receiptLine.QuantityReceived - priorReceiptReturns)
                        throw new InvalidOperationException("The supplier return exceeds the remaining quantity on its goods-receipt line.");
                    var invoiced = GetInvoicedQuantityForPurchaseOrderLine(invoices, po.Lines, poLine);
                    if (line.ApInvoiceLineId.HasValue)
                    {
                        var sourceInvoiceLine = invoices.SelectMany(x => x.Lines)
                            .SingleOrDefault(x => x.Id == line.ApInvoiceLineId.Value)
                            ?? throw new InvalidOperationException("The linked AP invoice line is no longer posted and available for return credit.");
                        if (sourceInvoiceLine.PurchaseOrderLineId != poLine.Id ||
                            sourceInvoiceLine.InventoryItemId != line.InventoryItemId)
                            throw new InvalidOperationException("The linked AP invoice line no longer matches the returned purchase-order line and item.");
                        var priorCreditedQuantity = otherReturns.SelectMany(x => x.Lines)
                            .Where(x => x.ApInvoiceLineId == sourceInvoiceLine.Id).Sum(x => x.Quantity);
                        if (line.Quantity + priorCreditedQuantity > sourceInvoiceLine.Quantity + 0.000001m)
                            throw new InvalidOperationException("The return exceeds the remaining quantity on its exact AP invoice line.");
                    }
                    else
                    {
                        var otherDraftReturnsForPoLine = otherReturns.Where(x => x.Status == "Draft")
                            .SelectMany(x => x.Lines)
                            .Where(x => !x.ApInvoiceLineId.HasValue && allReceiptLines.Any(r =>
                                r.Id == x.GoodsReceiptLineId && r.PurchaseOrderLineId == poLine.Id)).Sum(x => x.Quantity);
                        var postedCreditedQuantity = otherReturns.Where(x => x.Status == "Posted")
                            .SelectMany(x => x.Lines)
                            .Where(x => x.ApInvoiceLineId.HasValue && allReceiptLines.Any(r =>
                                r.Id == x.GoodsReceiptLineId && r.PurchaseOrderLineId == poLine.Id)).Sum(x => x.Quantity);
                        if (line.Quantity > poLine.QuantityReceived - invoiced + postedCreditedQuantity - otherDraftReturnsForPoLine)
                            throw new InvalidOperationException("The return quantity is no longer available after AP invoice and concurrent return matching.");
                    }

                    var item = await _db.InventoryItems.FirstOrDefaultAsync(x =>
                        x.Id == line.InventoryItemId && x.CompanyId == companyId && x.IsActive, token)
                        ?? throw new InvalidOperationException("The returned inventory item is no longer active in this company.");
                    if (!receiptLine.InventoryMovementId.HasValue)
                        throw new InvalidOperationException("The source GRN line has no linked inventory movement; this legacy receipt must be reconciled before it can be returned.");
                    var sourceGrnMovement = await _db.InventoryMovements.FirstOrDefaultAsync(x =>
                        x.Id == receiptLine.InventoryMovementId.Value && x.CompanyId == companyId &&
                        x.InventoryItemId == receiptLine.InventoryItemId &&
                        x.MovementType == MovementType.GRN && x.Reference == receipt.GrnNo, token)
                        ?? throw new InvalidOperationException("The source GRN movement is missing or does not match the receipt line.");
                    if (Math.Abs(sourceGrnMovement.Quantity - receiptLine.QuantityReceived) > 0.000001m ||
                        sourceGrnMovement.WarehouseId != receipt.WarehouseId ||
                        Math.Abs(sourceGrnMovement.UnitCost - receiptLine.UnitCost) > 0.000001m)
                        throw new InvalidOperationException("The source GRN movement quantity, warehouse or original unit cost does not reconcile to the receipt line.");
                    var movement = await _inventory.IssueAsync(companyId, line.InventoryItemId,
                        receipt.WarehouseId, line.Quantity, header.ReturnDate, MovementType.SupplierReturn,
                        "SR-" + header.ReturnNumber + "-" + line.Id.ToString("N"), ct: token,
                        costCentreId: sourceGrnMovement.CostCentreId,
                        projectId: sourceGrnMovement.ProjectId,
                        fundCentreId: sourceGrnMovement.FundCentreId,
                        grantId: sourceGrnMovement.GrantId,
                        lotNumber: receiptLine.LotNumber, serialNumber: receiptLine.SerialNumber,
                        sourceMovementId: receiptLine.InventoryMovementId);
                    line.InventoryMovementId = movement.Id;
                    line.JournalEntryId = movement.JournalEntryId;
                    if (item.ValuationMethod == ValuationMethod.AVCO)
                    {
                        line.PriceVarianceJournalEntryId = await _inventory.PostSupplierReturnPriceVarianceAsync(
                            companyId, line.Quantity, line.UnitCost, movement.UnitCost,
                            header.ReturnDate, "SRPPV-" + line.Id.ToString("N"), postedBy,
                            costCentreId: sourceGrnMovement.CostCentreId,
                            projectId: sourceGrnMovement.ProjectId,
                            fundCentreId: sourceGrnMovement.FundCentreId,
                            grantId: sourceGrnMovement.GrantId,
                            ct: token);
                    }
                    poLine.QuantityReceived -= line.Quantity;
                }

                po.Status = po.Lines.All(x => x.QuantityReceived >= x.QuantityOrdered)
                    ? PurchaseOrderStatus.Fulfilled
                    : po.Lines.Any(x => x.QuantityReceived > 0m)
                        ? PurchaseOrderStatus.Partial : PurchaseOrderStatus.Approved;
                header.Status = "Posted";
                header.PostedBy = postedBy;
                header.PostedAt = DateTime.UtcNow;
                await _db.SaveChangesAsync(token);
                return header;
            }, ct);
        }

        public Task<SupplierReturn> CancelSupplierReturnAsync(Guid companyId, Guid supplierReturnId,
            string reason, Guid cancelledBy, CancellationToken ct = default)
        {
            if (cancelledBy == Guid.Empty || string.IsNullOrWhiteSpace(reason) || reason.Trim().Length < 5)
                throw new InvalidOperationException("A cancelling user and documented reason of at least five characters are required.");
            return _db.InTransactionAsync(async token =>
            {
                var header = await _db.SupplierReturns.FirstOrDefaultAsync(x =>
                    x.Id == supplierReturnId && x.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Supplier return not found in this company.");
                await _db.AcquireTransactionLockAsync("purchase-order:" +
                    companyId.ToString("N") + ":" + header.PurchaseOrderId.ToString("N"), token);
                await _db.Entry(header).ReloadAsync(token);
                if (header.Status != "Draft")
                    throw new InvalidOperationException("Only a draft supplier return may be cancelled; posted returns require a controlled accounting reversal.");
                if (header.PreparedBy == cancelledBy)
                    throw new InvalidOperationException("The supplier-return preparer cannot independently cancel their own draft.");
                header.Status = "Cancelled";
                header.CancelledBy = cancelledBy;
                header.CancelledAt = DateTime.UtcNow;
                header.CancellationReason = reason.Trim();
                await _db.SaveChangesAsync(token);
                return header;
            }, ct);
        }

        public async Task<ProcurementLifecycleReconciliation> GetProcurementLifecycleReconciliationAsync(
            Guid companyId, Guid purchaseOrderId, CancellationToken ct = default)
        {
            const decimal tolerance = 0.01m;
            const decimal quantityTolerance = 0.000001m;
            var exceptions = new HashSet<string>(StringComparer.Ordinal);
            var po = await _db.PurchaseOrders.Include(x => x.Lines)
                .FirstOrDefaultAsync(x => x.CompanyId == companyId && x.Id == purchaseOrderId, ct)
                ?? throw new InvalidOperationException("Purchase order not found in this company.");

            var receipts = await _db.GoodsReceipts.Include(x => x.Lines)
                .Where(x => x.CompanyId == companyId && x.PurchaseOrderId == purchaseOrderId)
                .OrderBy(x => x.ReceiptDate).ThenBy(x => x.GrnNo).ToListAsync(ct);
            var receiptReferences = receipts.Select(x => x.GrnNo).ToList();
            var receiptLineById = receipts.SelectMany(x => x.Lines).ToDictionary(x => x.Id);
            var supplierReturns = await _db.SupplierReturns.Include(x => x.Lines)
                .Where(x => x.CompanyId == companyId && x.PurchaseOrderId == purchaseOrderId && x.Status == "Posted")
                .OrderBy(x => x.ReturnDate).ThenBy(x => x.ReturnNumber).ToListAsync(ct);
            var returnMovementIds = supplierReturns.SelectMany(x => x.Lines)
                .Where(x => x.InventoryMovementId.HasValue).Select(x => x.InventoryMovementId!.Value).ToList();
            var movements = await _db.InventoryMovements.Where(x => x.CompanyId == companyId &&
                ((x.MovementType == MovementType.GRN && x.Reference != null && receiptReferences.Contains(x.Reference)) ||
                 (x.MovementType == MovementType.SupplierReturn && returnMovementIds.Contains(x.Id))))
                .ToListAsync(ct);

            var invoices = await _db.ApInvoices.Include(x => x.Lines)
                .Where(x => x.CompanyId == companyId && x.PurchaseOrderId == purchaseOrderId)
                .OrderBy(x => x.InvoiceDate).ThenBy(x => x.InvoiceNo).ToListAsync(ct);
            var invoiceIds = invoices.Select(x => x.Id).ToList();
            var creditNotes = invoiceIds.Count == 0
                ? new List<ApSupplierCreditNote>()
                : await _db.ApSupplierCreditNotes.Include(x => x.Lines)
                    .Where(x => x.CompanyId == companyId && invoiceIds.Contains(x.ApInvoiceId))
                    .OrderBy(x => x.CreditNoteDate).ThenBy(x => x.CreditNoteNo).ToListAsync(ct);
            var creditNoteIds = creditNotes.Select(x => x.Id).ToArray();
            var creditApplications = creditNoteIds.Length == 0
                ? new List<ApSupplierCreditApplication>()
                : await _db.ApSupplierCreditApplications
                    .Where(x => x.CompanyId == companyId && creditNoteIds.Contains(x.ApSupplierCreditNoteId))
                    .ToListAsync(ct);

            // Cross-module source integrity: an invoiced return must point to one exact,
            // still-posted AP invoice line for this PO and item. Unattributed returns are
            // permitted only against the PO line's genuinely unbilled received quantity.
            var postedInvoiceLines = invoices.Where(x => x.Status == InvoiceStatus.Posted ||
                x.Status == InvoiceStatus.Paid || x.Status == InvoiceStatus.Partial)
                .SelectMany(x => x.Lines.Select(line => (Invoice: x, Line: line))).ToList();
            foreach (var returnedLine in supplierReturns.SelectMany(x => x.Lines)
                .Where(x => x.ApInvoiceLineId.HasValue))
            {
                var source = postedInvoiceLines.SingleOrDefault(x => x.Line.Id == returnedLine.ApInvoiceLineId!.Value);
                if (source.Line == null || source.Invoice.PurchaseOrderId != purchaseOrderId ||
                    source.Line.InventoryItemId != returnedLine.InventoryItemId ||
                    !receiptLineById.TryGetValue(returnedLine.GoodsReceiptLineId, out var sourceReceiptLine) ||
                    source.Line.PurchaseOrderLineId != sourceReceiptLine.PurchaseOrderLineId)
                    exceptions.Add($"Supplier return line {returnedLine.Id} has an invalid or non-posted AP invoice-line source link.");
            }
            foreach (var source in postedInvoiceLines)
            {
                var returnedAgainstInvoiceLine = supplierReturns.SelectMany(x => x.Lines)
                    .Where(x => x.ApInvoiceLineId == source.Line.Id).Sum(x => x.Quantity);
                if (returnedAgainstInvoiceLine - source.Line.Quantity > quantityTolerance)
                    exceptions.Add($"Supplier returns credited against AP invoice line {source.Line.Id} exceed its invoiced quantity.");
            }
            foreach (var poLine in po.Lines)
            {
                var grossReceived = receipts.SelectMany(x => x.Lines)
                    .Where(x => x.PurchaseOrderLineId == poLine.Id).Sum(x => x.QuantityReceived);
                var postedInvoiced = postedInvoiceLines
                    .Where(x => x.Line.PurchaseOrderLineId == poLine.Id ||
                        (!x.Line.PurchaseOrderLineId.HasValue && x.Line.InventoryItemId == poLine.InventoryItemId &&
                         po.Lines.Count(y => y.InventoryItemId == poLine.InventoryItemId) == 1))
                    .Sum(x => x.Line.Quantity);
                var unbilledReturns = supplierReturns.SelectMany(x => x.Lines)
                    .Where(x => !x.ApInvoiceLineId.HasValue &&
                        receiptLineById.TryGetValue(x.GoodsReceiptLineId, out var sourceReceiptLine) &&
                        sourceReceiptLine.PurchaseOrderLineId == poLine.Id).Sum(x => x.Quantity);
                if (unbilledReturns - Math.Max(0m, grossReceived - postedInvoiced) > quantityTolerance)
                    exceptions.Add($"Unattributed supplier returns on PO line {poLine.Id} exceed the received quantity not covered by posted AP invoice lines.");
            }
            var commitments = await _db.Commitments
                .Where(x => x.CompanyId == companyId && x.PurchaseOrderId == purchaseOrderId)
                .ToListAsync(ct);
            var commitmentIds = commitments.Select(x => x.Id).ToList();
            var commitmentEvents = commitmentIds.Count == 0
                ? new List<CommitmentLedgerEntry>()
                : await _db.CommitmentLedgerEntries.Where(x => x.CompanyId == companyId &&
                    commitmentIds.Contains(x.CommitmentId))
                    .OrderBy(x => x.CommitmentId).ThenBy(x => x.Sequence).ToListAsync(ct);
            var accruals = invoiceIds.Count == 0
                ? new List<AccrualSchedule>()
                : await _db.AccrualSchedules.Where(x => x.CompanyId == companyId &&
                    x.MatchedApInvoiceId.HasValue && invoiceIds.Contains(x.MatchedApInvoiceId.Value))
                    .OrderBy(x => x.AccrualDate).ToListAsync(ct);
            var payments = invoiceIds.Count == 0
                ? new List<ApPayment>()
                : await _db.ApPayments.Include(x => x.Allocations)
                    .Where(x => x.CompanyId == companyId &&
                        x.Allocations.Any(a => invoiceIds.Contains(a.ApInvoiceId)))
                    .OrderBy(x => x.PaymentDate).ThenBy(x => x.PaymentNo).ToListAsync(ct);

            var journalIds = movements.Where(x => x.JournalEntryId.HasValue).Select(x => x.JournalEntryId!.Value)
                .Concat(supplierReturns.SelectMany(x => x.Lines)
                    .Where(x => x.PriceVarianceJournalEntryId.HasValue)
                    .Select(x => x.PriceVarianceJournalEntryId!.Value))
                .Concat(invoices.Where(x => x.JournalEntryId.HasValue).Select(x => x.JournalEntryId!.Value))
                .Concat(payments.Where(x => x.JournalEntryId.HasValue).Select(x => x.JournalEntryId!.Value))
                .Concat(creditNotes.Where(x => x.JournalEntryId.HasValue).Select(x => x.JournalEntryId!.Value))
                .Concat(creditNotes.Where(x => x.ReversalJournalEntryId.HasValue).Select(x => x.ReversalJournalEntryId!.Value))
                .Concat(accruals.Where(x => x.JournalEntryId.HasValue).Select(x => x.JournalEntryId!.Value))
                .Concat(accruals.Where(x => x.ReversalJournalEntryId.HasValue).Select(x => x.ReversalJournalEntryId!.Value))
                .Distinct().ToList();
            var journals = journalIds.Count == 0
                ? new List<JournalEntry>()
                : await _db.JournalEntries.AsNoTracking().Include(x => x.Lines)
                    .Where(x => x.CompanyId == companyId &&
                        (journalIds.Contains(x.Id) ||
                         (x.ReversalOfId.HasValue && journalIds.Contains(x.ReversalOfId.Value))))
                    .ToListAsync(ct);
            var journalById = journals.ToDictionary(x => x.Id);
            var reversalsByOriginal = journals.Where(x => x.ReversalOfId.HasValue)
                .GroupBy(x => x.ReversalOfId!.Value)
                .ToDictionary(x => x.Key, x => x.OrderByDescending(j => j.CreatedAt).ToList());
            string? JournalStatus(Guid? id) =>
                id.HasValue && journalById.TryGetValue(id.Value, out var journal)
                    ? journal.Status.ToString() : null;
            bool HasPostedReversal(Guid? originalId) =>
                originalId.HasValue &&
                journalById.TryGetValue(originalId.Value, out var original) &&
                reversalsByOriginal.TryGetValue(originalId.Value, out var reversals) &&
                ReconciliationService.HasExactJournalReversalLifecycle(original, reversals);

            var purchaseOrderLineAmount = po.Lines.Sum(x => x.LineTotal);
            if (Math.Abs(po.Total - purchaseOrderLineAmount) > tolerance)
                exceptions.Add("Purchase-order header total does not equal its line total.");
            foreach (var line in po.Lines)
            {
                if (line.QuantityOrdered <= 0m || line.UnitCost < 0m ||
                    Math.Abs(line.LineTotal - line.QuantityOrdered * line.UnitCost) > tolerance)
                    exceptions.Add($"Purchase-order line {line.Id} has invalid quantity, unit cost or extended line value.");
                if (line.QuantityReceived < 0m || line.QuantityReceived - line.QuantityOrdered > quantityTolerance)
                    exceptions.Add($"Purchase-order line {line.Id} has a received quantity outside its ordered quantity.");
                var grossReceiptQuantity = receipts.SelectMany(x => x.Lines)
                    .Where(x => x.PurchaseOrderLineId == line.Id).Sum(x => x.QuantityReceived);
                var returnedQuantity = supplierReturns.SelectMany(x => x.Lines)
                    .Where(x => receipts.SelectMany(r => r.Lines).Any(r =>
                        r.Id == x.GoodsReceiptLineId && r.PurchaseOrderLineId == line.Id))
                    .Sum(x => x.Quantity);
                var receiptQuantity = grossReceiptQuantity - returnedQuantity;
                if (Math.Abs(receiptQuantity - line.QuantityReceived) > quantityTolerance)
                    exceptions.Add("Purchase-order line " + line.Id + " net received quantity does not reconcile to goods receipts less posted supplier returns.");
            }
            var expectedPoStatus = po.Lines.All(x => x.QuantityReceived >= x.QuantityOrdered)
                ? PurchaseOrderStatus.Fulfilled
                : po.Lines.Any(x => x.QuantityReceived > 0m)
                    ? PurchaseOrderStatus.Partial
                    : po.Status is PurchaseOrderStatus.Approved or PurchaseOrderStatus.Partial
                        ? PurchaseOrderStatus.Approved : po.Status;
            if ((po.Status is PurchaseOrderStatus.Approved or PurchaseOrderStatus.Partial or PurchaseOrderStatus.Fulfilled) &&
                po.Status != expectedPoStatus)
                exceptions.Add("Purchase-order lifecycle status does not reconcile to cumulative goods-receipt quantities.");

            var grossGoodsReceivedAmount = receipts.SelectMany(x => x.Lines)
                .Sum(x => x.QuantityReceived * x.UnitCost);
            var postedSupplierReturnAmount = supplierReturns.SelectMany(x => x.Lines)
                .Sum(x => x.Quantity * x.UnitCost);
            var goodsReceivedAmount = grossGoodsReceivedAmount - postedSupplierReturnAmount;
            decimal inventoryReceiptJournalAmount = 0m;
            foreach (var receipt in receipts)
            {
                var receiptMovements = movements.Where(x => x.Reference == receipt.GrnNo).ToList();
                var receiptValue = receipt.Lines.Sum(x => x.QuantityReceived * x.UnitCost);
                var expectedReceiptByItem = receipt.Lines.GroupBy(x => x.InventoryItemId)
                    .ToDictionary(x => x.Key, x => x.Sum(line => line.QuantityReceived));
                var actualReceiptByItem = receiptMovements.GroupBy(x => x.InventoryItemId)
                    .ToDictionary(x => x.Key, x => x.Sum(movement => movement.Quantity));
                foreach (var expected in expectedReceiptByItem)
                {
                    var actual = actualReceiptByItem.GetValueOrDefault(expected.Key);
                    if (Math.Abs(expected.Value - actual) > quantityTolerance)
                        exceptions.Add($"GRN {receipt.GrnNo} item {expected.Key} quantity does not reconcile to its inventory movements.");
                }
                foreach (var unexpected in actualReceiptByItem.Keys.Except(expectedReceiptByItem.Keys))
                    exceptions.Add($"GRN {receipt.GrnNo} has an inventory movement for item {unexpected} that is absent from its receipt lines.");
                var postedMovementValue = 0m;
                foreach (var movement in receiptMovements)
                {
                    var status = JournalStatus(movement.JournalEntryId);
                    if (status == "Posted")
                        postedMovementValue += movement.Quantity * movement.UnitCost;
                    else if (status == "Reversed")
                        exceptions.Add($"GRN {receipt.GrnNo} has a reversed inventory journal without a compensating inventory movement in the procurement receipt register.");
                    else
                        exceptions.Add($"GRN {receipt.GrnNo} inventory movement {movement.Id} has no posted journal.");
                }
                inventoryReceiptJournalAmount += postedMovementValue;
                if (Math.Abs(receiptValue - postedMovementValue) > tolerance)
                    exceptions.Add($"GRN {receipt.GrnNo} receipt value does not reconcile to its posted inventory journal movements.");
            }

            foreach (var supplierReturn in supplierReturns)
            {
                foreach (var returnLine in supplierReturn.Lines)
                {
                    var movement = returnLine.InventoryMovementId.HasValue
                        ? movements.FirstOrDefault(x => x.Id == returnLine.InventoryMovementId.Value)
                        : null;
                    if (movement == null || movement.MovementType != MovementType.SupplierReturn ||
                        Math.Abs(movement.Quantity + returnLine.Quantity) > quantityTolerance)
                    {
                        exceptions.Add("Supplier return " + supplierReturn.ReturnNumber + " line " + returnLine.Id + " has no matching negative inventory movement.");
                        continue;
                    }
                    var status = JournalStatus(movement.JournalEntryId);
                    if (status == "Posted" && returnLine.JournalEntryId == movement.JournalEntryId)
                        inventoryReceiptJournalAmount += movement.Quantity * movement.UnitCost;
                    else
                        exceptions.Add("Supplier return " + supplierReturn.ReturnNumber + " movement " + movement.Id + " has no matching posted GRNI reversal journal link.");
                    var sourceReceiptLine = receiptLineById.GetValueOrDefault(returnLine.GoodsReceiptLineId);
                    InventoryMovement? originalGrnMovement = null;
                    if (sourceReceiptLine != null && sourceReceiptLine.InventoryMovementId.HasValue)
                        originalGrnMovement = movements.FirstOrDefault(x =>
                            x.Id == sourceReceiptLine.InventoryMovementId.Value &&
                            x.MovementType == MovementType.GRN);
                    if (originalGrnMovement == null ||
                        movement.CostCentreId != originalGrnMovement.CostCentreId ||
                        movement.ProjectId != originalGrnMovement.ProjectId ||
                        movement.FundCentreId != originalGrnMovement.FundCentreId ||
                        movement.GrantId != originalGrnMovement.GrantId)
                        exceptions.Add("Supplier return " + supplierReturn.ReturnNumber + " movement " + movement.Id + " does not preserve the source GRN financial dimensions.");

                    var ppvAmount = Math.Round(returnLine.Quantity * (returnLine.UnitCost - movement.UnitCost), 6,
                        MidpointRounding.AwayFromZero);
                    if (Math.Abs(ppvAmount) > quantityTolerance)
                    {
                        var ppvStatus = JournalStatus(returnLine.PriceVarianceJournalEntryId);
                        if (ppvStatus != "Posted" || !returnLine.PriceVarianceJournalEntryId.HasValue ||
                            !journalById.TryGetValue(returnLine.PriceVarianceJournalEntryId.Value, out var ppvJournal) ||
                            ppvJournal.Source != JournalSource.Procurement ||
                            Math.Abs(ppvJournal.Lines.Sum(x => x.Debit) - Math.Abs(ppvAmount)) > tolerance ||
                            Math.Abs(ppvJournal.Lines.Sum(x => x.Credit) - Math.Abs(ppvAmount)) > tolerance ||
                            ppvJournal.Lines.Any(x => x.CostCentreId != originalGrnMovement?.CostCentreId ||
                                x.ProjectId != originalGrnMovement?.ProjectId ||
                                x.FundCentreId != originalGrnMovement?.FundCentreId ||
                                x.GrantId != originalGrnMovement?.GrantId))
                            exceptions.Add("Supplier return " + supplierReturn.ReturnNumber + " line " + returnLine.Id + " has an unposted, incorrect or dimensionally inconsistent AVCO purchase-price-variance journal.");
                        inventoryReceiptJournalAmount -= ppvAmount;
                    }
                    else if (returnLine.PriceVarianceJournalEntryId.HasValue)
                    {
                        if (JournalStatus(returnLine.PriceVarianceJournalEntryId) != "Posted")
                            exceptions.Add("Supplier return " + supplierReturn.ReturnNumber + " line " + returnLine.Id + " has an invalid unnecessary PPV journal.");
                    }

                    var postedReturnValue = -movement.Quantity * movement.UnitCost + ppvAmount;
                    var expectedReturnValue = returnLine.Quantity * returnLine.UnitCost;
                    if (Math.Abs(expectedReturnValue - postedReturnValue) > tolerance)
                        exceptions.Add("Supplier return " + supplierReturn.ReturnNumber + " line " + returnLine.Id + " original receipt value does not reconcile to the AVCO movement and PPV journal.");
                }
            }

            var postedInvoices = new List<ApInvoice>();
            var reversedInvoices = new List<ApInvoice>();
            foreach (var invoice in invoices)
            {
                var status = invoice.Status.ToString();
                var journalStatus = JournalStatus(invoice.JournalEntryId);
                var invoiceJournal = invoice.JournalEntryId.HasValue &&
                    journalById.TryGetValue(invoice.JournalEntryId.Value, out var invoiceSourceJournal)
                    ? invoiceSourceJournal : null;
                var invoiceReversalRows = invoice.JournalEntryId.HasValue
                    ? reversalsByOriginal.GetValueOrDefault(invoice.JournalEntryId.Value) ?? new List<JournalEntry>()
                    : new List<JournalEntry>();
                var exactInvoiceReversalLifecycle = invoiceJournal != null &&
                    ReconciliationService.HasExactJournalReversalLifecycle(
                        invoiceJournal, invoiceReversalRows, invoice.ReversalJournalEntryId);
                if (status is "Posted" or "Partial" or "Paid")
                {
                    if (journalStatus != "Posted" || !exactInvoiceReversalLifecycle ||
                        invoice.ReversedAtUtc.HasValue)
                        exceptions.Add($"AP invoice {invoice.InvoiceNo} is in a posted state without a clean, unlinked original source-journal lifecycle.");
                    else
                        postedInvoices.Add(invoice);
                }
                else if (status == "Reversed" || journalStatus == "Reversed")
                {
                    var exactReversalDate = invoice.ReversedAtUtc.HasValue &&
                        invoiceReversalRows.Count == 1 &&
                        invoiceReversalRows[0].EntryDate.Date == invoice.ReversedAtUtc.Value.Date;
                    if (journalStatus != "Reversed" || !exactInvoiceReversalLifecycle || !exactReversalDate)
                        exceptions.Add($"AP invoice {invoice.InvoiceNo} is marked reversed without its exact linked posted compensating journal and effective reversal date; it is excluded from reversed payables totals.");
                    else
                        reversedInvoices.Add(invoice);
                }
                else if (journalStatus == "Posted")
                    exceptions.Add($"AP invoice {invoice.InvoiceNo} has a posted journal but remains in {status} status.");
            }

            foreach (var returnedLine in supplierReturns.SelectMany(x => x.Lines).Where(x => x.ApInvoiceLineId.HasValue))
            {
                var creditLines = creditNotes.Where(note => note.Status != ApSupplierCreditNoteStatus.Reversed)
                    .SelectMany(note => note.Lines.Select(line => (Note: note, Line: line)))
                    .Where(x => x.Line.SupplierReturnLineId == returnedLine.Id).ToList();
                if (creditLines.Count != 1)
                {
                    exceptions.Add("Invoiced supplier return line " + returnedLine.Id +
                        " must have exactly one source-linked AP supplier credit-note line.");
                    continue;
                }
                var credited = creditLines[0];
                if (credited.Line.ApInvoiceLineId != returnedLine.ApInvoiceLineId ||
                    credited.Line.Quantity != returnedLine.Quantity ||
                    credited.Note.SupplierReturnId != supplierReturns.Single(x => x.Lines.Any(l => l.Id == returnedLine.Id)).Id)
                    exceptions.Add("Supplier credit note line " + credited.Line.Id +
                        " does not exactly match its source supplier return line and AP invoice line.");
                if (credited.Note.Status != ApSupplierCreditNoteStatus.Posted ||
                    JournalStatus(credited.Note.JournalEntryId) != "Posted")
                    exceptions.Add("Supplier return line " + returnedLine.Id +
                        " has no posted AP supplier credit-note journal.");
            }

            var creditAppliedByNote = creditApplications.Where(x => !x.ReversedAtUtc.HasValue)
                .GroupBy(x => x.ApSupplierCreditNoteId)
                .ToDictionary(x => x.Key, x => x.Sum(a => a.AppliedAmount));
            var creditSupplierIds = creditNotes.Select(x => x.SupplierId).Distinct().ToArray();
            var creditSuppliers = creditSupplierIds.Length == 0
                ? new List<Supplier>()
                : await _db.Suppliers.Where(x => x.CompanyId == companyId && creditSupplierIds.Contains(x.Id)).ToListAsync(ct);
            var creditSupplierById = creditSuppliers.ToDictionary(x => x.Id);
            foreach (var note in creditNotes)
            {
                if (note.Subtotal != note.Lines.Sum(x => x.Subtotal) ||
                    note.VatAmount != note.Lines.Sum(x => x.VatAmount) ||
                    note.WhtAmount != note.Lines.Sum(x => x.WhtAmount) ||
                    note.Total != note.Subtotal + note.VatAmount ||
                    note.SupplierCreditAmount != note.Total - note.WhtAmount)
                    exceptions.Add("Supplier credit note " + note.CreditNoteNo +
                        " header totals do not reconcile to its source-linked lines.");
                var applied = creditAppliedByNote.GetValueOrDefault(note.Id);
                if (applied - note.SupplierCreditAmount > tolerance ||
                    (note.Status == ApSupplierCreditNoteStatus.Posted &&
                     Math.Abs(note.CreditBalance - (note.SupplierCreditAmount - applied)) > tolerance))
                    exceptions.Add("Supplier credit note " + note.CreditNoteNo +
                        " unapplied balance does not reconcile to its application history.");
                var sourceInvoice = invoices.FirstOrDefault(x => x.Id == note.ApInvoiceId);
                if (sourceInvoice == null || sourceInvoice.SupplierId != note.SupplierId ||
                    sourceInvoice.Currency != note.Currency)
                    exceptions.Add("Supplier credit note " + note.CreditNoteNo +
                        " no longer agrees with its source AP invoice supplier and currency.");
                if (!creditSupplierById.TryGetValue(note.SupplierId, out var linkedSupplier) ||
                    linkedSupplier.ProcurementVendorId != po.VendorId)
                    exceptions.Add("Supplier credit note " + note.CreditNoteNo +
                        " lacks the explicit same-company AP supplier to purchase-order vendor crosswalk.");
                var noteJournalStatus = JournalStatus(note.JournalEntryId);
                var noteJournal = note.JournalEntryId.HasValue &&
                    journalById.TryGetValue(note.JournalEntryId.Value, out var sourceCreditJournal)
                    ? sourceCreditJournal : null;
                var noteReversalRows = note.JournalEntryId.HasValue
                    ? reversalsByOriginal.GetValueOrDefault(note.JournalEntryId.Value) ?? new List<JournalEntry>()
                    : new List<JournalEntry>();
                var exactNoteReversalLifecycle = noteJournal != null &&
                    ReconciliationService.HasExactJournalReversalLifecycle(
                        noteJournal, noteReversalRows, note.ReversalJournalEntryId);
                if (note.Status == ApSupplierCreditNoteStatus.Posted)
                {
                    if (noteJournalStatus != "Posted" || !exactNoteReversalLifecycle ||
                        note.ReversedAtUtc.HasValue || noteJournal == null ||
                        Math.Abs(noteJournal.Lines.Sum(x => x.Debit) - noteJournal.Lines.Sum(x => x.Credit)) > tolerance ||
                        Math.Abs(noteJournal.Lines.Where(x => x.GlAccountId == note.ApControlAccountId).Sum(x => x.Debit) -
                            note.SupplierCreditAmount) > tolerance)
                        exceptions.Add("Supplier credit note " + note.CreditNoteNo +
                            " does not have a balanced posted journal with the exact AP control debit and clean reversal lifecycle.");
                }
                else if (note.Status == ApSupplierCreditNoteStatus.Reversed)
                {
                    var exactReversalDate = note.ReversedAtUtc.HasValue &&
                        noteReversalRows.Count == 1 &&
                        noteReversalRows[0].EntryDate.Date == note.ReversedAtUtc.Value.Date;
                    if (noteJournalStatus != "Reversed" || !exactNoteReversalLifecycle || !exactReversalDate)
                        exceptions.Add("Supplier credit note " + note.CreditNoteNo +
                            " is reversed without its exact linked posted compensating journal and effective reversal date.");
                    if (!creditNotes.Any(x => x.Id != note.Id && x.SupplierReturnId == note.SupplierReturnId &&
                        x.ApInvoiceId == note.ApInvoiceId && x.Status == ApSupplierCreditNoteStatus.Posted))
                        exceptions.Add("Supplier credit note " + note.CreditNoteNo +
                            " is reversed while its source supplier return remains posted and has no replacement credit note.");
                }
                else
                    exceptions.Add("Supplier credit note " + note.CreditNoteNo + " remains unposted.");
            }

            var targetInvoiceIds = creditApplications.Select(x => x.ApInvoiceId).Distinct().ToArray();
            var targetInvoices = targetInvoiceIds.Length == 0
                ? new List<ApInvoice>()
                : await _db.ApInvoices.Where(x => x.CompanyId == companyId && targetInvoiceIds.Contains(x.Id)).ToListAsync(ct);
            foreach (var application in creditApplications.Where(x => !x.ReversedAtUtc.HasValue))
            {
                var note = creditNotes.SingleOrDefault(x => x.Id == application.ApSupplierCreditNoteId);
                var target = targetInvoices.SingleOrDefault(x => x.Id == application.ApInvoiceId);
                if (note == null || note.Status != ApSupplierCreditNoteStatus.Posted ||
                    target == null || target.SupplierId != note.SupplierId ||
                    !string.Equals(target.Currency, note.Currency, StringComparison.OrdinalIgnoreCase))
                    exceptions.Add("Supplier credit application " + application.Id +
                        " has an invalid source credit note or target AP invoice.");
            }

            var postedCreditNotes = creditNotes.Where(x => x.Status == ApSupplierCreditNoteStatus.Posted &&
                JournalStatus(x.JournalEntryId) == "Posted" && x.JournalEntryId.HasValue &&
                !reversalsByOriginal.ContainsKey(x.JournalEntryId.Value)).ToList();
            var postedInvoiceBaseAmount = postedInvoices.Sum(x => x.Subtotal * x.ExchangeRate) -
                postedCreditNotes.Sum(x => x.Subtotal * x.ExchangeRate);
            var reversedInvoiceBaseAmount = reversedInvoices.Sum(x => x.Subtotal * x.ExchangeRate);
            var postedInventoryInvoiceAmount = postedInvoices.Sum(x =>
                x.Lines.Where(line => line.InventoryItemId.HasValue)
                    .Sum(line => line.LineSubtotal * x.ExchangeRate)) -
                postedCreditNotes.Sum(x => x.Subtotal * x.ExchangeRate);
            var receivedQuantityByPoLine = receipts.SelectMany(x => x.Lines)
                .GroupBy(x => x.PurchaseOrderLineId)
                .ToDictionary(x => x.Key, x => x.Sum(line => line.QuantityReceived));
            var invoicedQuantityByPoLine = new Dictionary<Guid, decimal>();
            foreach (var invoiceLine in postedInvoices.SelectMany(x => x.Lines)
                .Where(line => line.InventoryItemId.HasValue))
            {
                Guid poLineId;
                if (invoiceLine.PurchaseOrderLineId.HasValue)
                {
                    var attributedLine = po.Lines.FirstOrDefault(x =>
                        x.Id == invoiceLine.PurchaseOrderLineId.Value &&
                        x.InventoryItemId == invoiceLine.InventoryItemId!.Value);
                    if (attributedLine == null)
                    {
                        exceptions.Add("AP invoice line " + invoiceLine.Id +
                            " references a purchase-order line outside this order or for a different inventory item.");
                        continue;
                    }
                    poLineId = attributedLine.Id;
                }
                else
                {
                    var candidates = po.Lines.Where(x => x.InventoryItemId == invoiceLine.InventoryItemId!.Value).ToList();
                    if (candidates.Count != 1)
                    {
                        exceptions.Add("Legacy AP invoice line " + invoiceLine.Id +
                            " cannot be attributed safely because this purchase order repeats the inventory item across multiple lines.");
                        continue;
                    }
                    poLineId = candidates[0].Id;
                }
                invoicedQuantityByPoLine[poLineId] =
                    invoicedQuantityByPoLine.GetValueOrDefault(poLineId) + invoiceLine.Quantity;
            }
            foreach (var creditLine in postedCreditNotes.SelectMany(x => x.Lines))
            {
                var sourceInvoiceLine = postedInvoices.SelectMany(x => x.Lines)
                    .SingleOrDefault(x => x.Id == creditLine.ApInvoiceLineId);
                if (sourceInvoiceLine?.PurchaseOrderLineId is Guid sourcePoLineId)
                    invoicedQuantityByPoLine[sourcePoLineId] =
                        invoicedQuantityByPoLine.GetValueOrDefault(sourcePoLineId) - creditLine.Quantity;
            }
            foreach (var invoiced in invoicedQuantityByPoLine)
            {
                var returnedQuantity = supplierReturns.SelectMany(x => x.Lines)
                    .Where(x => receiptLineById.TryGetValue(x.GoodsReceiptLineId, out var receiptLine) &&
                        receiptLine.PurchaseOrderLineId == invoiced.Key).Sum(x => x.Quantity);
                var received = Math.Max(0m, receivedQuantityByPoLine.GetValueOrDefault(invoiced.Key) - returnedQuantity);
                if (invoiced.Value - received > quantityTolerance)
                    exceptions.Add($"Net AP invoice quantity after supplier credits for purchase-order line {invoiced.Key} exceeds its net goods-received quantity.");
            }
            if (goodsReceivedAmount > tolerance &&
                postedInventoryInvoiceAmount > goodsReceivedAmount + tolerance)
                exceptions.Add("Posted inventory AP invoice value exceeds the goods-received value for this purchase order.");

            var netPaymentAppliedAmount = 0m;
            var reversedPaymentAppliedAmount = 0m;
            var invoicePaidAmount = postedInvoices.Sum(x => Math.Max(0m, x.Total - x.WhtAmount - x.Outstanding));
            var activeAllocationsByInvoice = new Dictionary<Guid, decimal>();
            var activeCreditApplications = creditApplications.Where(x => !x.ReversedAtUtc.HasValue).ToList();
            var activeCreditAppliedAmount = activeCreditApplications.Where(x => invoiceIds.Contains(x.ApInvoiceId)).Sum(x => x.AppliedAmount);
            foreach (var payment in payments)
            {
                var paymentJournalStatus = JournalStatus(payment.JournalEntryId);
                var allocationTotal = payment.Allocations.Sum(x => x.AmountApplied);
                if (Math.Abs(allocationTotal - payment.Amount) > tolerance)
                    exceptions.Add($"AP payment {payment.PaymentNo} allocations do not equal the payment amount.");
                if (paymentJournalStatus == "Posted" &&
                    (!payment.JournalEntryId.HasValue ||
                     !reversalsByOriginal.ContainsKey(payment.JournalEntryId.Value)))
                {
                    foreach (var allocation in payment.Allocations.Where(x => invoiceIds.Contains(x.ApInvoiceId)))
                    {
                        netPaymentAppliedAmount += allocation.AmountApplied;
                        activeAllocationsByInvoice[allocation.ApInvoiceId] =
                            activeAllocationsByInvoice.GetValueOrDefault(allocation.ApInvoiceId) + allocation.AmountApplied;
                    }
                }
                else if (paymentJournalStatus == "Reversed")
                {
                    if (!HasPostedReversal(payment.JournalEntryId))
                        exceptions.Add($"AP payment {payment.PaymentNo} is reversed without one exact posted compensating journal; its allocations are excluded from reversed settlement totals.");
                    else
                        reversedPaymentAppliedAmount += payment.Allocations
                            .Where(x => invoiceIds.Contains(x.ApInvoiceId)).Sum(x => x.AmountApplied);
                }
                else if (paymentJournalStatus == "Posted")
                    exceptions.Add($"AP payment {payment.PaymentNo} remains Posted but has a direct reversal sibling; its allocations are excluded from active settlement evidence.");
                else
                    exceptions.Add($"AP payment {payment.PaymentNo} has no posted or reversed source journal.");
            }
            foreach (var application in activeCreditApplications)
                activeAllocationsByInvoice[application.ApInvoiceId] =
                    activeAllocationsByInvoice.GetValueOrDefault(application.ApInvoiceId) + application.AppliedAmount;
            foreach (var invoice in postedInvoices)
            {
                var applied = activeAllocationsByInvoice.GetValueOrDefault(invoice.Id);
                var paidFromInvoice = Math.Max(0m, invoice.Total - invoice.Outstanding);
                if (Math.Abs(applied - paidFromInvoice) > tolerance)
                    exceptions.Add($"AP invoice {invoice.InvoiceNo} paid amount does not reconcile to posted payment allocations.");
            }
            foreach (var invoice in reversedInvoices)
            {
                if (activeAllocationsByInvoice.GetValueOrDefault(invoice.Id) > tolerance)
                    exceptions.Add($"AP invoice {invoice.InvoiceNo} remains allocated to an active payment or supplier credit after invoice reversal.");
            }
            var paymentAllocationVariance = netPaymentAppliedAmount - (invoicePaidAmount - activeCreditAppliedAmount);

            var openAccrualAmount = 0m;
            var reversedAccrualAmount = 0m;
            var accrualDoubleCountAmount = 0m;
            foreach (var accrual in accruals)
            {
                var accrualStatus = accrual.Status.Trim();
                var accrualJournal = accrual.JournalEntryId.HasValue &&
                    journalById.TryGetValue(accrual.JournalEntryId.Value, out var sourceAccrualJournal)
                    ? sourceAccrualJournal : null;
                var accrualReversalRows = accrual.JournalEntryId.HasValue
                    ? reversalsByOriginal.GetValueOrDefault(accrual.JournalEntryId.Value) ?? new List<JournalEntry>()
                    : new List<JournalEntry>();
                var exactAccrualReversalLifecycle = accrualJournal != null &&
                    ReconciliationService.HasExactJournalReversalLifecycle(
                        accrualJournal, accrualReversalRows, accrual.ReversalJournalEntryId);
                var originalStatus = JournalStatus(accrual.JournalEntryId);
                if (accrualStatus == "Posted")
                {
                    if (originalStatus != "Posted" || !exactAccrualReversalLifecycle)
                        exceptions.Add($"Accrual {accrual.Id} is marked posted without a clean, unlinked original accrual journal lifecycle.");
                    else
                        openAccrualAmount += accrual.Amount;
                    if (postedInvoices.Any(x => x.Id == accrual.MatchedApInvoiceId))
                    {
                        accrualDoubleCountAmount += accrual.Amount;
                        exceptions.Add($"Accrual {accrual.Id} remains unreversed after its matched AP invoice posted; this risks duplicate expense/liability recognition.");
                    }
                }
                else if (accrualStatus is "Matched" or "Reversed")
                {
                    if (originalStatus != "Reversed" || !exactAccrualReversalLifecycle)
                        exceptions.Add($"Accrual {accrual.Id} is marked {accrualStatus} without its exact linked posted compensating journal.");
                    else
                        reversedAccrualAmount += accrual.Amount;
                }
            }

            var commitmentAmount = commitments.Sum(x => x.Amount);
            var commitmentRealisedAmount = commitments.Sum(x => x.RealisedAmount);
            var commitmentLedgerAmount = 0m;
            var commitmentLedgerRealisedAmount = 0m;
            var commitmentLedgerOutstandingAmount = 0m;
            var commitmentOutstandingAmount = commitments.Sum(x =>
                x.Status == CommitmentStatus.Active ? Math.Max(0m, x.Amount - x.RealisedAmount) : 0m);
            var releasedCommitmentCount = commitments.Count(x => x.Status == CommitmentStatus.Released);
            foreach (var commitment in commitments)
            {
                var events = commitmentEvents.Where(x => x.CommitmentId == commitment.Id)
                    .OrderBy(x => x.Sequence).ToList();
                if (events.Count == 0)
                {
                    exceptions.Add($"Commitment {commitment.Id} has no append-only lifecycle ledger entries.");
                    continue;
                }
                commitmentLedgerAmount += events.Sum(x => x.AmountDelta);
                commitmentLedgerRealisedAmount += events.Sum(x => x.RealisedAmountDelta);
                var outstanding = events[^1].OutstandingAmount;
                commitmentLedgerOutstandingAmount += outstanding;
                if (Math.Abs(events.Sum(x => x.AmountDelta) - commitment.Amount) > tolerance)
                    exceptions.Add($"Commitment {commitment.Id} amount does not reconcile to its immutable ledger movements.");
                if (Math.Abs(events.Sum(x => x.RealisedAmountDelta) - commitment.RealisedAmount) > tolerance)
                    exceptions.Add($"Commitment {commitment.Id} realised amount does not reconcile to its ledger movements.");
                var expectedOutstanding = commitment.Status == CommitmentStatus.Active
                    ? Math.Max(0m, commitment.Amount - commitment.RealisedAmount) : 0m;
                if (Math.Abs(outstanding - expectedOutstanding) > tolerance)
                    exceptions.Add($"Commitment {commitment.Id} outstanding amount does not reconcile to its latest ledger event.");
                if (commitment.Status == CommitmentStatus.Released &&
                    (!commitment.ReleasedDate.HasValue || outstanding > tolerance))
                    exceptions.Add($"Commitment {commitment.Id} is released without a zero outstanding balance and release timestamp.");
                if (commitment.Status == CommitmentStatus.Active && expectedOutstanding <= tolerance)
                    exceptions.Add($"Commitment {commitment.Id} is fully realised but remains active instead of released.");
            }
            if (po.FundCentreId.HasValue && commitments.Count == 0 &&
                po.Status is PurchaseOrderStatus.Approved or PurchaseOrderStatus.Partial or PurchaseOrderStatus.Fulfilled)
                exceptions.Add("A public-sector purchase order has no linked commitment.");
            if (!po.FundCentreId.HasValue && commitments.Count > 0)
                exceptions.Add("A commitment exists for a purchase order without a fund-centre dimension.");

            var commitmentAmountVariance = po.FundCentreId.HasValue ? commitmentAmount - po.Total : 0m;
            if (Math.Abs(commitmentAmountVariance) > tolerance)
                exceptions.Add("Purchase-order value does not reconcile to its linked budget commitment amount.");
            var commitmentRealisationVariance = commitmentLedgerRealisedAmount -
                (postedInvoiceBaseAmount);
            if (Math.Abs(commitmentRealisationVariance) > tolerance)
                exceptions.Add("Commitment ledger realisations do not reconcile to net posted AP invoice base-currency amounts.");
            var receiptVariance = goodsReceivedAmount - inventoryReceiptJournalAmount;
            var invoiceReceiptVariance = postedInventoryInvoiceAmount - goodsReceivedAmount;
            if (invoiceReceiptVariance > tolerance)
                exceptions.Add("Posted inventory invoice value exceeds cumulative goods receipts.");

            return new ProcurementLifecycleReconciliation(
                po.Id, po.PoNo, po.Status.ToString(), po.Total, purchaseOrderLineAmount,
                goodsReceivedAmount, inventoryReceiptJournalAmount,
                postedInvoiceBaseAmount, reversedInvoiceBaseAmount, postedInventoryInvoiceAmount,
                netPaymentAppliedAmount, reversedPaymentAppliedAmount, invoicePaidAmount,
                openAccrualAmount, reversedAccrualAmount, accrualDoubleCountAmount,
                commitmentAmount, commitmentRealisedAmount, commitmentLedgerAmount,
                commitmentLedgerRealisedAmount, commitmentOutstandingAmount,
                commitmentLedgerOutstandingAmount, releasedCommitmentCount,
                receiptVariance, invoiceReceiptVariance, commitmentAmountVariance,
                commitmentRealisationVariance, paymentAllocationVariance,
                exceptions.Count == 0, exceptions.OrderBy(x => x, StringComparer.Ordinal).ToArray());
        }

        private async Task<bool> HasPostedGoodsReceiptEvidenceAsync(
            Guid companyId, Guid goodsReceiptId, CancellationToken ct)
        {
            // GoodsReceiptLine is a child row and has no independent CompanyId;
            // scope the count through its owning receipt, just like the evidence query.
            var sourceLineCount = await (from line in _db.GoodsReceiptLines
                join receipt in _db.GoodsReceipts on line.GoodsReceiptId equals receipt.Id
                where line.GoodsReceiptId == goodsReceiptId && receipt.CompanyId == companyId
                select line.Id).CountAsync(ct);
            if (sourceLineCount == 0) return false;
            var evidencedLineCount = await (from line in _db.GoodsReceiptLines
                join receipt in _db.GoodsReceipts on line.GoodsReceiptId equals receipt.Id
                join movement in _db.InventoryMovements on line.InventoryMovementId equals movement.Id
                join journal in _db.JournalEntries on movement.JournalEntryId equals journal.Id
                where line.GoodsReceiptId == goodsReceiptId &&
                    receipt.CompanyId == companyId && receipt.Id == goodsReceiptId &&
                    movement.CompanyId == companyId && movement.InventoryItemId == line.InventoryItemId &&
                    movement.WarehouseId == receipt.WarehouseId && movement.MovementType == MovementType.GRN && movement.Reference == receipt.GrnNo &&
                    movement.MovementDate.Date == receipt.ReceiptDate.Date &&
                    movement.Quantity == line.QuantityReceived && movement.UnitCost == line.UnitCost &&
                    journal.CompanyId == companyId && journal.Source == JournalSource.Procurement &&
                    journal.Reference == receipt.GrnNo && journal.EntryDate.Date == receipt.ReceiptDate.Date &&
                    journal.Status == JournalStatus.Posted
                select line.Id).Distinct().CountAsync(ct);
            return evidencedLineCount == sourceLineCount;
        }

        private async Task<string> GeneratePoNoAsync(Guid companyId, CancellationToken ct)
        {
            var prefix = $"PO-{DateTime.UtcNow:yyyy}-";
            // Serialise concurrent number generation (the lock lasts until the request's transaction ends).
            await _db.TryAcquireTransactionLockAsync($"docno:{companyId:N}:{prefix}", ct);
            var count = await _db.PurchaseOrders.IgnoreQueryFilters().CountAsync(p => p.CompanyId == companyId && p.PoNo.StartsWith(prefix), ct);
            return $"{prefix}{(count + 1):D5}";
        }

        private async Task<string> GenerateGrnNoAsync(Guid companyId, CancellationToken ct)
        {
            var prefix = $"GRN-{DateTime.UtcNow:yyyy}-";
            // Serialise concurrent number generation (the lock lasts until the request's transaction ends).
            await _db.TryAcquireTransactionLockAsync($"docno:{companyId:N}:{prefix}", ct);
            var count = await _db.GoodsReceipts.IgnoreQueryFilters().CountAsync(g => g.CompanyId == companyId && g.GrnNo.StartsWith(prefix), ct);
            return $"{prefix}{(count + 1):D5}";
        }

        private static decimal GetInvoicedQuantityForPurchaseOrderLine(
            IEnumerable<ApInvoice> invoices, IEnumerable<PurchaseOrderLine> purchaseOrderLines,
            PurchaseOrderLine purchaseOrderLine)
        {
            var sameItemLines = invoices.SelectMany(x => x.Lines)
                .Where(x => x.InventoryItemId == purchaseOrderLine.InventoryItemId).ToList();
            var legacyUnattributed = sameItemLines.Where(x => !x.PurchaseOrderLineId.HasValue)
                .Sum(x => x.Quantity);
            if (legacyUnattributed > 0m && purchaseOrderLines.Count(x =>
                x.InventoryItemId == purchaseOrderLine.InventoryItemId) > 1)
                throw new InvalidOperationException(
                    "Legacy AP invoice quantities for this repeated inventory item cannot be attributed safely to an individual purchase-order line; reconcile the invoice line attribution before preparing or posting a supplier return.");
            return sameItemLines.Where(x => x.PurchaseOrderLineId == purchaseOrderLine.Id)
                .Sum(x => x.Quantity) + legacyUnattributed;
        }
    }
}
