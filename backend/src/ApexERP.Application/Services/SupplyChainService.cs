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
    public class SupplyChainService
    {
        private readonly ApexErpDbContext _db;
        private readonly InventoryService _inventory;

        public SupplyChainService(ApexErpDbContext db, InventoryService inventory)
        {
            _db = db;
            _inventory = inventory;
        }

        public async Task<PurchaseOrder> CreatePurchaseOrderAsync(Guid companyId, Guid vendorId, DateTime issueDate,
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
