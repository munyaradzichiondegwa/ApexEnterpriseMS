using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services
{
    public record PoLineRequest(Guid InventoryItemId, decimal Quantity, decimal UnitCost);
    public record GrnLineRequest(Guid PurchaseOrderLineId, Guid InventoryItemId, decimal QuantityReceived, decimal UnitCost);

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

    public record VendorPurchaseOrderPerformance(
        Guid PurchaseOrderId, string PurchaseOrderNo, string Status, DateTime? ExpectedDelivery,
        DateTime? LastReceiptDate, decimal OrderedQuantity, decimal ReceivedQuantity, bool? DeliveredOnTime);

    public record VendorPerformanceSummary(
        Guid VendorId, string VendorCode, string VendorName, DateTime AsOfDate,
        int PurchaseOrderCount, int CompletedOrderCount, int OverdueOpenOrderCount,
        decimal OrderedQuantity, decimal ReceivedQuantity, decimal FulfilmentRatePct,
        int OnTimeCompletedOrderCount, int OnTimeEligibleOrderCount, decimal OnTimeDeliveryRatePct, decimal GoodsReceiptValue,
        IReadOnlyList<VendorPurchaseOrderPerformance> Orders, IReadOnlyList<string> Exceptions);

    public class SupplyChainService
    {
        private readonly ApexErpDbContext _db;
        private readonly InventoryService _inventory;
        private readonly GlPostingService _gl;
        private readonly AuditService _audit;

        public SupplyChainService(ApexErpDbContext db, InventoryService inventory,
            GlPostingService? gl = null, AuditService? audit = null)
        {
            _db = db;
            _inventory = inventory;
            _audit = audit ?? new AuditService(db);
            _gl = gl ?? new GlPostingService(db, _audit, new JournalControlOptions());
        }

        public Task<PurchaseOrder> CreatePurchaseOrderAsync(Guid companyId, Guid vendorId, DateTime issueDate,
            DateTime? expectedDelivery, IEnumerable<PoLineRequest> lines, Guid? fundCentreId = null, Guid? grantId = null, CancellationToken ct = default, Guid? projectId = null)
        {
            return _db.InTransactionAsync(async token =>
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

            var vendor = await _db.Vendors.FirstOrDefaultAsync(v => v.Id == vendorId && v.CompanyId == companyId, token)
                ?? throw new InvalidOperationException("Vendor not found.");
            var today = DateTime.UtcNow.Date;
            if (!vendor.IsApproved || vendor.IsBlacklisted)
                throw new InvalidOperationException("Purchase orders may only be raised against approved, non-blacklisted vendors.");
            if (!vendor.TaxClearanceValidTo.HasValue || vendor.TaxClearanceValidTo.Value.Date < today ||
                !vendor.RegistrationValidTo.HasValue || vendor.RegistrationValidTo.Value.Date < today)
                throw new InvalidOperationException("The vendor's tax-clearance and company-registration documents must both be current.");

            var itemIds = requestedLines.Select(l => l.InventoryItemId).Distinct().ToList();
            var eligibleItemCount = await _db.InventoryItems.CountAsync(i =>
                i.CompanyId == companyId && i.IsActive && itemIds.Contains(i.Id), token);
            if (eligibleItemCount != itemIds.Count)
                throw new InvalidOperationException("Every purchase-order item must be active and belong to this company.");
            var company = await _db.Companies.FirstOrDefaultAsync(c => c.Id == companyId, token)
                ?? throw new InvalidOperationException("Company not found.");
            Project? project = null;
            if (projectId.HasValue)
            {
                await _db.AcquireTransactionLockAsync($"project:closeout:{companyId:N}:{projectId.Value:N}", token);
                project = await _db.Projects.FirstOrDefaultAsync(p => p.Id == projectId.Value && p.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("The selected project does not belong to this company.");
                if (project.Status is not (ProjectStatus.Planning or ProjectStatus.Active))
                    throw new InvalidOperationException("A procurement commitment cannot be created for a completed or cancelled project.");
                if (project.GrantId.HasValue && grantId.HasValue && project.GrantId != grantId)
                    throw new InvalidOperationException("The purchase-order grant must match the selected project's linked grant.");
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

            var poNo = await GeneratePoNoAsync(companyId, token);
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
            await _db.SaveChangesAsync(token);
            return po;
        
            }, ct);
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
                    grn.Lines.Add(new GoodsReceiptLine
                    {
                        PurchaseOrderLineId = poLine.Id,
                        InventoryItemId = lr.InventoryItemId,
                        QuantityReceived = lr.QuantityReceived,
                        UnitCost = lr.UnitCost
                    });

                    Guid? projectCostCentreId = null;
                    if (po.ProjectId.HasValue)
                    {
                        var project = await _db.Projects.FirstOrDefaultAsync(
                            p => p.Id == po.ProjectId.Value && p.CompanyId == companyId, token)
                            ?? throw new InvalidOperationException("The purchase-order project no longer belongs to this company.");
                        projectCostCentreId = project.CostCentreId;
                    }
                    await _inventory.ReceiveAsync(companyId, lr.InventoryItemId, warehouseId, lr.QuantityReceived,
                        lr.UnitCost, receiptDate, MovementType.GRN, grnNo, projectCostCentreId, token,
                        po.ProjectId, po.FundCentreId, po.GrantId);
                }

                po.Status = po.Lines.All(l => l.QuantityReceived >= l.QuantityOrdered)
                    ? PurchaseOrderStatus.Fulfilled
                    : PurchaseOrderStatus.Partial;

                _db.GoodsReceipts.Add(grn);
                await _db.SaveChangesAsync(token);
                return grn;
            }, ct);
        }

        /// <summary>
        /// Reverses an entire GRN only while its inventory is still reversible and no AP invoice
        /// has consumed the receipt evidence. Original GL journals are reversed, FIFO layers are
        /// removed only when untouched, and AVCO reversal fails closed after any later item movement.
        /// </summary>
        public Task<GoodsReceipt> ReverseGoodsReceiptAsync(Guid companyId, Guid goodsReceiptId,
            DateTime reversalDate, string reason, Guid userId, CancellationToken ct = default)
        {
            if (reversalDate == default || string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 1000)
                throw new InvalidOperationException("A valid reversal date and a reason of no more than 1,000 characters are required.");

            return _db.InTransactionAsync(async token =>
            {
                var receiptHeader = await _db.GoodsReceipts.AsNoTracking().FirstOrDefaultAsync(g =>
                    g.Id == goodsReceiptId && g.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Goods receipt not found in this company.");
                await _db.AcquireTransactionLockAsync($"purchase-order:{companyId:N}:{receiptHeader.PurchaseOrderId:N}", token);
                await _db.AcquireTransactionLockAsync($"goods-receipt:{companyId:N}:{goodsReceiptId:N}", token);

                var grn = await _db.GoodsReceipts.Include(g => g.Lines).FirstOrDefaultAsync(g =>
                    g.Id == goodsReceiptId && g.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("Goods receipt not found in this company.");
                if (await _db.AuditLogs.AnyAsync(a => a.CompanyId == companyId &&
                    a.EntityType == nameof(GoodsReceipt) && a.EntityId == goodsReceiptId &&
                    a.Action == "GoodsReceipt.Reversed", token))
                    throw new InvalidOperationException("This goods receipt has already been reversed.");
                if (reversalDate.Date < grn.ReceiptDate.Date)
                    throw new InvalidOperationException("The GRN reversal date cannot precede the original receipt date.");
                if (await _db.ApInvoices.AnyAsync(i => i.CompanyId == companyId &&
                    i.PurchaseOrderId == grn.PurchaseOrderId, token))
                    throw new InvalidOperationException("A purchase order with a linked AP invoice cannot have its GRN reversed. Resolve or reverse the AP invoice through its controlled workflow first.");

                var po = await _db.PurchaseOrders.Include(p => p.Lines).FirstOrDefaultAsync(p =>
                    p.Id == grn.PurchaseOrderId && p.CompanyId == companyId, token)
                    ?? throw new InvalidOperationException("The goods receipt purchase order no longer exists in this company.");
                if (po.Status is not (PurchaseOrderStatus.Partial or PurchaseOrderStatus.Fulfilled))
                    throw new InvalidOperationException("Only a partially or fully received purchase order can have a GRN reversed.");

                var movements = await _db.InventoryMovements.Where(m => m.CompanyId == companyId &&
                    m.MovementType == MovementType.GRN && m.Reference == grn.GrnNo && m.Quantity > 0m)
                    .OrderBy(m => m.InventoryItemId).ThenBy(m => m.Id).ToListAsync(token);
                if (movements.Count != grn.Lines.Count || movements.Any(m => !m.JournalEntryId.HasValue))
                    throw new InvalidOperationException("The GRN inventory movement and journal population is incomplete; reconcile the source before reversal.");

                var movementIds = movements.Select(m => m.Id).ToArray();
                var journalIds = movements.Select(m => m.JournalEntryId!.Value).Distinct().ToArray();
                var journals = await _db.JournalEntries.Where(j => j.CompanyId == companyId &&
                    journalIds.Contains(j.Id)).ToListAsync(token);
                if (journals.Count != journalIds.Length || journals.Any(j => j.Status != JournalStatus.Posted))
                    throw new InvalidOperationException("Every original GRN journal must still be posted and unreversed before the receipt can be reversed.");

                var receiptQtyByLine = grn.Lines.GroupBy(l => l.PurchaseOrderLineId)
                    .ToDictionary(g => g.Key, g => g.Sum(l => l.QuantityReceived));
                foreach (var pair in receiptQtyByLine)
                {
                    var poLine = po.Lines.SingleOrDefault(l => l.Id == pair.Key)
                        ?? throw new InvalidOperationException("A GRN line no longer matches a purchase-order line.");
                    if (poLine.QuantityReceived < pair.Value)
                        throw new InvalidOperationException("The purchase-order received quantity is below the GRN amount being reversed.");
                }

                foreach (var group in movements.GroupBy(m => m.InventoryItemId).OrderBy(g => g.Key))
                {
                    var item = await _db.InventoryItems.FirstOrDefaultAsync(i =>
                        i.Id == group.Key && i.CompanyId == companyId, token)
                        ?? throw new InvalidOperationException("A GRN inventory item no longer exists in this company.");
                    var itemMovements = group.ToList();
                    var quantity = itemMovements.Sum(m => m.Quantity);
                    if (quantity <= 0m || item.QuantityOnHand + 0.000001m < quantity)
                        throw new InvalidOperationException($"The current company stock for {item.Sku} is below the GRN quantity being reversed.");

                    if (item.ValuationMethod == ValuationMethod.FIFO)
                    {
                        var sourceIds = itemMovements.Select(m => m.Id).ToArray();
                        var layers = await _db.InventoryCostLayers.Where(l => l.CompanyId == companyId &&
                            l.InventoryItemId == item.Id && sourceIds.Contains(l.SourceMovementId)).ToListAsync(token);
                        if (layers.Count != itemMovements.Count || itemMovements.Any(m =>
                            Math.Abs(layers.Where(l => l.SourceMovementId == m.Id).Sum(l => l.RemainingQuantity) - m.Quantity) > 0.000001m))
                            throw new InvalidOperationException($"FIFO layers for {item.Sku} have already been consumed or do not reconcile; reverse downstream issues first.");
                        foreach (var layer in layers) layer.RemainingQuantity = 0m;
                    }
                    else
                    {
                        var latestReceiptCreatedAt = itemMovements.Max(m => m.CreatedAt);
                        var laterMovementExists = await _db.InventoryMovements.AnyAsync(m =>
                            m.CompanyId == companyId && m.InventoryItemId == item.Id &&
                            !movementIds.Contains(m.Id) &&
                            (m.MovementDate.Date > grn.ReceiptDate.Date || m.CreatedAt > latestReceiptCreatedAt), token);
                        if (laterMovementExists)
                            throw new InvalidOperationException($"AVCO item {item.Sku} has subsequent movements; reverse those movements first so its historical average cost can be reconstructed safely.");
                        var receiptValue = itemMovements.Sum(m => m.Quantity * m.UnitCost);
                        var remainingQuantity = item.QuantityOnHand - quantity;
                        var remainingValue = item.QuantityOnHand * item.AverageCost - receiptValue;
                        if (remainingValue < -0.000001m)
                            throw new InvalidOperationException($"Reversing the GRN would produce a negative AVCO value for {item.Sku}.");
                        item.AverageCost = remainingQuantity <= 0m ? 0m :
                            Math.Round(Math.Max(0m, remainingValue) / remainingQuantity, 6);
                    }

                    item.QuantityOnHand -= quantity;
                    if (item.ValuationMethod == ValuationMethod.FIFO)
                    {
                        var remainingLayers = await _db.InventoryCostLayers.Where(l =>
                            l.CompanyId == companyId && l.InventoryItemId == item.Id && l.RemainingQuantity > 0m)
                            .ToListAsync(token);
                        var remainingLayerQty = remainingLayers.Sum(l => l.RemainingQuantity);
                        item.AverageCost = remainingLayerQty <= 0m ? 0m :
                            Math.Round(remainingLayers.Sum(l => l.RemainingQuantity * l.UnitCost) / remainingLayerQty, 6);
                    }
                }

                var reversalJournals = new Dictionary<Guid, Guid>();
                foreach (var originalJournalId in journalIds)
                {
                    var reversal = await _gl.ReverseAsync(companyId, originalJournalId, reversalDate,
                        $"GRN {grn.GrnNo} reversal: {reason.Trim()}", token, userId);
                    reversalJournals.Add(originalJournalId, reversal.Id);
                }

                foreach (var movement in movements)
                {
                    _db.InventoryMovements.Add(new InventoryMovement
                    {
                        CompanyId = companyId, InventoryItemId = movement.InventoryItemId,
                        WarehouseId = movement.WarehouseId, MovementDate = reversalDate,
                        MovementType = MovementType.GRN, Quantity = -movement.Quantity,
                        UnitCost = movement.UnitCost, Reference = grn.GrnNo,
                        JournalEntryId = reversalJournals[movement.JournalEntryId!.Value]
                    });
                }
                foreach (var pair in receiptQtyByLine)
                {
                    var poLine = po.Lines.Single(l => l.Id == pair.Key);
                    poLine.QuantityReceived -= pair.Value;
                }
                po.Status = po.Lines.All(l => l.QuantityReceived >= l.QuantityOrdered)
                    ? PurchaseOrderStatus.Fulfilled
                    : po.Lines.Any(l => l.QuantityReceived > 0m)
                        ? PurchaseOrderStatus.Partial : PurchaseOrderStatus.Approved;

                _audit.Record(companyId, userId, "GoodsReceipt.Reversed", "SupplyChain",
                    nameof(GoodsReceipt), grn.Id,
                    new { grn.GrnNo, grn.PurchaseOrderId, grn.ReceiptDate },
                    new { ReversalDate = reversalDate, Reason = reason.Trim(),
                        OriginalMovementIds = movementIds, ReversalJournalIds = reversalJournals.Values.ToArray() });
                await _db.SaveChangesAsync(token);
                return grn;
            }, ct);
        }

        public async Task<ProcurementLifecycleReconciliation> GetProcurementLifecycleReconciliationAsync(
            Guid companyId, Guid purchaseOrderId, CancellationToken ct = default)
        {
            const decimal tolerance = 0.01m;
            var exceptions = new HashSet<string>(StringComparer.Ordinal);
            var po = await _db.PurchaseOrders.Include(x => x.Lines)
                .FirstOrDefaultAsync(x => x.CompanyId == companyId && x.Id == purchaseOrderId, ct)
                ?? throw new InvalidOperationException("Purchase order not found in this company.");

            var reversedReceiptIds = await _db.AuditLogs.Where(a => a.CompanyId == companyId &&
                a.EntityType == nameof(GoodsReceipt) && a.Action == "GoodsReceipt.Reversed")
                .Select(a => a.EntityId).ToArrayAsync(ct);
            var receipts = await _db.GoodsReceipts.Include(x => x.Lines)
                .Where(x => x.CompanyId == companyId && x.PurchaseOrderId == purchaseOrderId &&
                    !reversedReceiptIds.Contains(x.Id))
                .OrderBy(x => x.ReceiptDate).ThenBy(x => x.GrnNo).ToListAsync(ct);
            var receiptReferences = receipts.Select(x => x.GrnNo).ToList();
            var movements = receiptReferences.Count == 0
                ? new List<InventoryMovement>()
                : await _db.InventoryMovements.Where(x => x.CompanyId == companyId &&
                    x.MovementType == MovementType.GRN && x.Reference != null &&
                    receiptReferences.Contains(x.Reference)).ToListAsync(ct);

            var invoices = await _db.ApInvoices.Include(x => x.Lines)
                .Where(x => x.CompanyId == companyId && x.PurchaseOrderId == purchaseOrderId)
                .OrderBy(x => x.InvoiceDate).ThenBy(x => x.InvoiceNo).ToListAsync(ct);
            var invoiceIds = invoices.Select(x => x.Id).ToList();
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
                .Concat(invoices.Where(x => x.JournalEntryId.HasValue).Select(x => x.JournalEntryId!.Value))
                .Concat(payments.Where(x => x.JournalEntryId.HasValue).Select(x => x.JournalEntryId!.Value))
                .Concat(accruals.Where(x => x.JournalEntryId.HasValue).Select(x => x.JournalEntryId!.Value))
                .Concat(accruals.Where(x => x.ReversalJournalEntryId.HasValue).Select(x => x.ReversalJournalEntryId!.Value))
                .Distinct().ToList();
            var journals = journalIds.Count == 0
                ? new List<JournalEntry>()
                : await _db.JournalEntries.Include(x => x.Lines)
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
                originalId.HasValue && reversalsByOriginal.TryGetValue(originalId.Value, out var reversals) &&
                reversals.Any(x => x.Status.ToString() == "Posted");

            var purchaseOrderLineAmount = po.Lines.Sum(x => x.LineTotal);
            if (Math.Abs(po.Total - purchaseOrderLineAmount) > tolerance)
                exceptions.Add("Purchase-order header total does not equal its line total.");

            var goodsReceivedAmount = receipts.SelectMany(x => x.Lines)
                .Sum(x => x.QuantityReceived * x.UnitCost);
            decimal inventoryReceiptJournalAmount = 0m;
            foreach (var receipt in receipts)
            {
                var receiptMovements = movements.Where(x => x.Reference == receipt.GrnNo).ToList();
                var receiptValue = receipt.Lines.Sum(x => x.QuantityReceived * x.UnitCost);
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

            var postedInvoices = new List<ApInvoice>();
            var reversedInvoices = new List<ApInvoice>();
            foreach (var invoice in invoices)
            {
                var status = invoice.Status.ToString();
                var journalStatus = JournalStatus(invoice.JournalEntryId);
                if (status is "Posted" or "PartiallyPaid" or "Paid" or "Overdue")
                {
                    if (journalStatus != "Posted")
                        exceptions.Add($"AP invoice {invoice.InvoiceNo} is in a posted state without a posted source journal.");
                    else
                        postedInvoices.Add(invoice);
                }
                else if (status == "Reversed" || journalStatus == "Reversed")
                {
                    if (journalStatus != "Reversed" || !HasPostedReversal(invoice.JournalEntryId))
                        exceptions.Add($"AP invoice {invoice.InvoiceNo} is marked reversed without a posted compensating journal.");
                    reversedInvoices.Add(invoice);
                }
                else if (journalStatus == "Posted")
                    exceptions.Add($"AP invoice {invoice.InvoiceNo} has a posted journal but remains in {status} status.");
            }

            var postedInvoiceBaseAmount = postedInvoices.Sum(x => x.Subtotal * x.ExchangeRate);
            var reversedInvoiceBaseAmount = reversedInvoices.Sum(x => x.Subtotal * x.ExchangeRate);
            var postedInventoryInvoiceAmount = postedInvoices.Sum(x =>
                x.Lines.Where(line => line.InventoryItemId.HasValue)
                    .Sum(line => line.LineSubtotal * x.ExchangeRate));
            if (goodsReceivedAmount > tolerance &&
                postedInventoryInvoiceAmount > goodsReceivedAmount + tolerance)
                exceptions.Add("Posted inventory AP invoice value exceeds the goods-received value for this purchase order.");

            var netPaymentAppliedAmount = 0m;
            var reversedPaymentAppliedAmount = 0m;
            var invoicePaidAmount = postedInvoices.Sum(x => Math.Max(0m, x.Total - x.Outstanding));
            var activeAllocationsByInvoice = new Dictionary<Guid, decimal>();
            foreach (var payment in payments)
            {
                var paymentJournalStatus = JournalStatus(payment.JournalEntryId);
                var allocationTotal = payment.Allocations.Sum(x => x.AmountApplied);
                if (Math.Abs(allocationTotal - payment.Amount) > tolerance)
                    exceptions.Add($"AP payment {payment.PaymentNo} allocations do not equal the payment amount.");
                if (paymentJournalStatus == "Posted")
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
                        exceptions.Add($"AP payment {payment.PaymentNo} is reversed without a posted compensating journal.");
                    reversedPaymentAppliedAmount += payment.Allocations
                        .Where(x => invoiceIds.Contains(x.ApInvoiceId)).Sum(x => x.AmountApplied);
                }
                else
                    exceptions.Add($"AP payment {payment.PaymentNo} has no posted or reversed source journal.");
            }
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
                    exceptions.Add($"AP invoice {invoice.InvoiceNo} remains allocated to an active payment after invoice reversal.");
            }
            var paymentAllocationVariance = netPaymentAppliedAmount - invoicePaidAmount;

            var openAccrualAmount = 0m;
            var reversedAccrualAmount = 0m;
            var accrualDoubleCountAmount = 0m;
            foreach (var accrual in accruals)
            {
                var accrualStatus = accrual.Status.Trim();
                var originalStatus = JournalStatus(accrual.JournalEntryId);
                var reversalStatus = JournalStatus(accrual.ReversalJournalEntryId);
                if (accrualStatus == "Posted")
                {
                    if (originalStatus != "Posted")
                        exceptions.Add($"Accrual {accrual.Id} is marked posted without a posted accrual journal.");
                    openAccrualAmount += accrual.Amount;
                    if (postedInvoices.Any(x => x.Id == accrual.MatchedApInvoiceId))
                    {
                        accrualDoubleCountAmount += accrual.Amount;
                        exceptions.Add($"Accrual {accrual.Id} remains unreversed after its matched AP invoice posted; this risks duplicate expense/liability recognition.");
                    }
                }
                else if (accrualStatus is "Matched" or "Reversed")
                {
                    if (reversalStatus != "Posted")
                        exceptions.Add($"Accrual {accrual.Id} is marked {accrualStatus} without a posted reversal journal.");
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

        /// <summary>
        /// Derives supplier delivery performance from approved purchase orders and immutable GRN
        /// receipt lines. It deliberately reports missing dates and quantity mismatches rather than
        /// inventing a quality score or treating incomplete evidence as a successful delivery.
        /// </summary>
        public async Task<VendorPerformanceSummary> GetVendorPerformanceAsync(
            Guid companyId, Guid vendorId, DateTime asOfDate, CancellationToken ct = default)
        {
            if (asOfDate == default)
                throw new InvalidOperationException("A valid supplier performance as-of date is required.");
            var vendor = await _db.Vendors.FirstOrDefaultAsync(v =>
                v.Id == vendorId && v.CompanyId == companyId, ct)
                ?? throw new InvalidOperationException("Vendor not found in this company.");
            var orders = await _db.PurchaseOrders.Include(p => p.Lines)
                .Where(p => p.CompanyId == companyId && p.VendorId == vendorId)
                .OrderBy(p => p.IssueDate).ThenBy(p => p.PoNo).ToListAsync(ct);
            var orderIds = orders.Select(p => p.Id).ToArray();
            var reversedReceiptIds = orderIds.Length == 0 ? Array.Empty<Guid>() :
                await _db.AuditLogs.Where(a => a.CompanyId == companyId &&
                    a.EntityType == nameof(GoodsReceipt) && a.Action == "GoodsReceipt.Reversed")
                    .Select(a => a.EntityId).ToArrayAsync(ct);
            var receipts = orderIds.Length == 0
                ? new List<GoodsReceipt>()
                : await _db.GoodsReceipts.Include(g => g.Lines)
                    .Where(g => g.CompanyId == companyId && orderIds.Contains(g.PurchaseOrderId) &&
                        !reversedReceiptIds.Contains(g.Id))
                    .OrderBy(g => g.ReceiptDate).ToListAsync(ct);
            var receiptsByOrder = receipts.GroupBy(g => g.PurchaseOrderId).ToDictionary(g => g.Key, g => g.ToList());
            var receiptLines = receipts.SelectMany(g => g.Lines.Select(line => new
            {
                g.PurchaseOrderId, g.ReceiptDate, line.PurchaseOrderLineId,
                line.QuantityReceived, line.UnitCost
            })).ToList();
            var exceptions = new List<string>();
            var orderedQuantity = orders.SelectMany(p => p.Lines).Sum(line => line.QuantityOrdered);
            var receivedQuantity = receiptLines.Sum(line => line.QuantityReceived);
            var recordedReceivedQuantity = orders.SelectMany(p => p.Lines).Sum(line => line.QuantityReceived);
            if (Math.Abs(recordedReceivedQuantity - receivedQuantity) > 0.000001m)
                exceptions.Add("Purchase-order line received quantities do not reconcile to the underlying goods-receipt lines.");
            if (receivedQuantity - orderedQuantity > 0.000001m)
                exceptions.Add("Goods-receipt quantities exceed the supplier's total ordered quantity.");
            var completedOrders = orders.Where(p => p.Status == PurchaseOrderStatus.Fulfilled).ToList();
            foreach (var order in completedOrders.Where(p => !p.ExpectedDelivery.HasValue))
                exceptions.Add($"Fulfilled purchase order {order.PoNo} has no expected-delivery date and is excluded from the on-time denominator.");

            var orderPerformance = orders.Select(order =>
            {
                var orderReceipts = receiptsByOrder.TryGetValue(order.Id, out var found)
                    ? found : new List<GoodsReceipt>();
                var orderReceiptLines = orderReceipts.SelectMany(g => g.Lines).ToList();
                var orderOrdered = order.Lines.Sum(line => line.QuantityOrdered);
                var orderReceived = orderReceiptLines.Sum(line => line.QuantityReceived);
                DateTime? lastReceipt = orderReceipts.Count == 0 ? null : orderReceipts.Max(g => g.ReceiptDate);
                bool? onTime = order.Status != PurchaseOrderStatus.Fulfilled || !order.ExpectedDelivery.HasValue
                    ? null : lastReceipt.HasValue && lastReceipt.Value.Date <= order.ExpectedDelivery.Value.Date;
                if (order.Status == PurchaseOrderStatus.Fulfilled && orderReceived + 0.000001m < orderOrdered)
                    exceptions.Add($"Purchase order {order.PoNo} is marked fulfilled before all ordered quantities are evidenced as received.");
                return new VendorPurchaseOrderPerformance(order.Id, order.PoNo, order.Status.ToString(),
                    order.ExpectedDelivery, lastReceipt, orderOrdered, orderReceived, onTime);
            }).ToList();

            var eligibleCompleted = orderPerformance.Where(p => p.DeliveredOnTime.HasValue).ToList();
            var onTimeCount = eligibleCompleted.Count(p => p.DeliveredOnTime == true);
            var overdueOpen = orders.Count(p => p.ExpectedDelivery.HasValue &&
                p.ExpectedDelivery.Value.Date < asOfDate.Date &&
                p.Status is not (PurchaseOrderStatus.Fulfilled or PurchaseOrderStatus.Cancelled));
            var fulfilmentRate = orderedQuantity <= 0m ? 0m :
                Math.Round(receivedQuantity / orderedQuantity * 100m, 2);
            var onTimeRate = eligibleCompleted.Count == 0 ? 0m :
                Math.Round((decimal)onTimeCount / eligibleCompleted.Count * 100m, 2);
            var receiptValue = receiptLines.Sum(line => line.QuantityReceived * line.UnitCost);

            return new VendorPerformanceSummary(vendor.Id, vendor.Code, vendor.Name, asOfDate.Date,
                orders.Count, completedOrders.Count, overdueOpen, orderedQuantity, receivedQuantity,
                fulfilmentRate, onTimeCount, eligibleCompleted.Count, onTimeRate, Math.Round(receiptValue, 6),
                orderPerformance, exceptions.Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToArray());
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
    }
}
