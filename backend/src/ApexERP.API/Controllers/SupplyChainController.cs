using System.Text.Json;
using ApexERP.Application.Services;
using ApexERP.API.Authorization;
using ApexERP.Application.Security;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.API.Controllers
{
    public record CreatePoRequest(Guid VendorId, DateTime IssueDate, DateTime? ExpectedDelivery, List<PoLineRequest> Lines, Guid? FundCentreId, Guid? GrantId, Guid? ProjectId = null);
    public record ReceiveGoodsRequest(DateTime ReceiptDate, Guid? WarehouseId, List<GrnLineRequest> Lines);
    public record CreateSupplierReturnRequest(DateTime ReturnDate, string Reason, List<SupplierReturnLineRequest>? Lines, bool IsFullGrnReversal = false);
    public record CancelSupplierReturnRequest(string Reason);

    [Route("api/v1/supply-chain")]
    public class SupplyChainController : ApiControllerBase
    {
        private readonly ApexErpDbContext _db;
        private readonly SupplyChainService _sc;
        private readonly PublicSectorService _publicSector;
        private readonly AuditService _audit;

        public SupplyChainController(ApexErpDbContext db, SupplyChainService sc,
            PublicSectorService publicSector, AuditService audit)
        {
            _db = db;
            _sc = sc;
            _publicSector = publicSector;
            _audit = audit;
        }

        [HttpGet("vendors")]
        public async Task<IActionResult> GetVendors() => Ok(await _db.Vendors.Where(v => v.CompanyId == CompanyId).ToListAsync());

        /// <summary>
        /// Evidence-derived supplier operational measures. This deliberately reports the underlying
        /// denominators and does not manufacture a weighted quality score where inspection evidence
        /// is not yet captured by the procurement receipt workflow.
        /// </summary>
        [HttpGet("vendors/performance")]
        [HasPermission("supply-chain.read")]
        public async Task<IActionResult> GetVendorPerformance([FromQuery] DateTime? asOf, CancellationToken ct)
        {
            var date = (asOf ?? DateTime.UtcNow).Date;
            if (date == default || date > DateTime.UtcNow.Date)
                return BadRequest(new { error = "The performance as-of date must be a valid date no later than today." });

            var vendors = await _db.Vendors.Where(v => v.CompanyId == CompanyId)
                .OrderBy(v => v.Name).ToListAsync(ct);
            var orders = await _db.PurchaseOrders.Include(p => p.Lines)
                 .Where(p => p.CompanyId == CompanyId && p.IssueDate <= date &&
                    p.Status != ApexERP.Domain.Common.PurchaseOrderStatus.Draft &&
                    p.Status != ApexERP.Domain.Common.PurchaseOrderStatus.Cancelled)
                .ToListAsync(ct);
            var receipts = await _db.GoodsReceipts.Include(g => g.Lines)
                .Where(g => g.CompanyId == CompanyId && g.ReceiptDate <= date)
                .ToListAsync(ct);
            var receiptLineIds = receipts.SelectMany(x => x.Lines).Select(x => x.Id).ToList();
            var acceptanceEvidence = receiptLineIds.Count == 0
                ? new List<PublicSectorGoodsReceiptAcceptance>()
                : await _db.PublicSectorGoodsReceiptAcceptances.Where(x =>
                    x.CompanyId == CompanyId && receiptLineIds.Contains(x.GoodsReceiptLineId)).ToListAsync(ct);
            var acceptanceByLine = acceptanceEvidence.ToDictionary(x => x.GoodsReceiptLineId);
            var orderById = orders.ToDictionary(x => x.Id);
            var receivedByPoLine = receipts.SelectMany(x => x.Lines)
                .GroupBy(x => x.PurchaseOrderLineId)
                .ToDictionary(x => x.Key, x => x.Sum(line => line.QuantityReceived));

            var result = vendors.Select(vendor =>
            {
                var vendorOrders = orders.Where(x => x.VendorId == vendor.Id).ToList();
                var vendorOrderIds = vendorOrders.Select(x => x.Id).ToHashSet();
                var vendorReceipts = receipts.Where(x => vendorOrderIds.Contains(x.PurchaseOrderId)).ToList();
                var orderedLines = vendorOrders.SelectMany(x => x.Lines).ToList();
                var vendorReceiptLines = vendorReceipts.SelectMany(x => x.Lines).ToList();
                var acceptedReceiptLines = vendorReceiptLines
                    .Where(x => acceptanceByLine.ContainsKey(x.Id)).ToList();
                var acceptedQuantity = acceptedReceiptLines.Sum(x => acceptanceByLine[x.Id].AcceptedQuantity);
                var rejectedQuantity = acceptedReceiptLines.Sum(x => acceptanceByLine[x.Id].RejectedQuantity);
                var acceptedReceiptQuantity = acceptedQuantity + rejectedQuantity;
                var acceptanceCoveragePct = vendorReceiptLines.Count == 0 ? (decimal?)null :
                    Math.Round((decimal)acceptedReceiptLines.Count / vendorReceiptLines.Count * 100m, 2);
                var orderedQuantity = orderedLines.Sum(x => x.QuantityOrdered);
                var receivedQuantity = orderedLines.Sum(x => receivedByPoLine.GetValueOrDefault(x.Id));
                var onTimeEligible = vendorReceipts.Where(x =>
                    orderById.TryGetValue(x.PurchaseOrderId, out var po) && po.ExpectedDelivery.HasValue).ToList();
                var onTimeReceipts = onTimeEligible.Count(x =>
                    orderById[x.PurchaseOrderId].ExpectedDelivery!.Value.Date >= x.ReceiptDate.Date);
                var taxCurrent = vendor.TaxClearanceValidTo.HasValue && vendor.TaxClearanceValidTo.Value.Date >= date;
                var registrationCurrent = vendor.RegistrationValidTo.HasValue && vendor.RegistrationValidTo.Value.Date >= date;
                var qualified = vendor.IsApproved && !vendor.IsBlacklisted && taxCurrent && registrationCurrent;

                return new
                {
                    vendor.Id, vendor.Code, vendor.Name, vendor.Category,
                    Qualification = new
                    {
                        vendor.IsApproved, vendor.IsBlacklisted, vendor.BlacklistedReason,
                        vendor.TaxClearanceValidTo, TaxClearanceCurrent = taxCurrent,
                        vendor.RegistrationValidTo, RegistrationCurrent = registrationCurrent,
                        EligibleForNewOrders = qualified
                    },
                    PurchaseOrderCount = vendorOrders.Count,
                    PurchaseOrderValueByCurrency = vendorOrders.GroupBy(x => x.Currency ?? "UNSPECIFIED")
                        .Select(group => new { Currency = group.Key, Amount = group.Sum(x => x.Total) }).ToList(),
                    OrderedQuantity = orderedQuantity,
                    ReceivedQuantity = receivedQuantity,
                    OutstandingQuantity = Math.Max(0m, orderedQuantity - receivedQuantity),
                    FulfilmentRatePct = orderedQuantity == 0m ? (decimal?)null :
                        Math.Round(receivedQuantity / orderedQuantity * 100m, 2),
                    GoodsReceiptCount = vendorReceipts.Count,
                    OnTimeEligibleReceiptCount = onTimeEligible.Count,
                    OnTimeReceiptCount = onTimeReceipts,
                    OnTimeReceiptRatePct = onTimeEligible.Count == 0 ? (decimal?)null :
                        Math.Round((decimal)onTimeReceipts / onTimeEligible.Count * 100m, 2),
                    IndependentAcceptanceEvidenceLineCount = acceptedReceiptLines.Count,
                    ReceiptLineCount = vendorReceiptLines.Count,
                    IndependentAcceptanceEvidenceCoveragePct = acceptanceCoveragePct,
                    IndependentAcceptanceEvidenceComplete = vendorReceiptLines.Count > 0 &&
                        acceptedReceiptLines.Count == vendorReceiptLines.Count,
                    AcceptedQuantity = acceptedQuantity,
                    RejectedQuantity = rejectedQuantity,
                    RejectionRatePct = acceptedReceiptQuantity == 0m ? (decimal?)null :
                        Math.Round(rejectedQuantity / acceptedReceiptQuantity * 100m, 2),
                    QualityPerformanceStatus = vendorReceiptLines.Count == 0
                        ? "Not measured: no goods-receipt lines exist in the selected period."
                        : acceptedReceiptLines.Count != vendorReceiptLines.Count
                            ? "Incomplete: independent receipt acceptance evidence is missing for one or more lines."
                            : "Measured from independently recorded accepted and rejected receipt quantities; this is not a weighted supplier quality score."
                };
            }).ToList();

            return Ok(new { asOfDate = date, suppliers = result });
        }

        [HttpPost("vendors")]
        [HasPermission("supply-chain.write")]
        public async Task<IActionResult> CreateVendor([FromBody] Vendor v)
        {
            if (v.IsApproved)
                return BadRequest(new { error = "A vendor must be created as pending and approved separately after eligibility verification." });
            var today = DateTime.UtcNow.Date;
            if (v.IsBlacklisted && string.IsNullOrWhiteSpace(v.BlacklistedReason))
                return BadRequest(new { error = "A documented reason is required when blacklisting a vendor." });
            if (v.IsApproved && (!v.TaxClearanceValidTo.HasValue || v.TaxClearanceValidTo.Value.Date < today ||
                !v.RegistrationValidTo.HasValue || v.RegistrationValidTo.Value.Date < today))
                return BadRequest(new { error = "A vendor cannot be approved without current tax-clearance and company-registration documents." });
            v.CompanyId = CompanyId;
            v.IsApproved = false;
            v.CreatedBy = UserId;
            _db.Vendors.Add(v);
            _audit.Record(CompanyId, UserId, "Vendor.Created", "Procurement", nameof(Vendor), v.Id,
                before: null, after: new { v.Code, v.Name, v.IsApproved, v.IsBlacklisted,
                    v.TaxClearanceValidTo, v.RegistrationValidTo });
            await _db.SaveChangesAsync();
            return Ok(v);
        }

        public record VendorEligibilityUpdateRequest(bool IsApproved, bool IsBlacklisted, string? BlacklistedReason,
            DateTime? TaxClearanceValidTo, DateTime? RegistrationValidTo);

        [HttpPut("vendors/{id}/eligibility")]
        [HasPermission("supply-chain.write")]
        public async Task<IActionResult> UpdateVendorEligibility(Guid id, VendorEligibilityUpdateRequest request)
        {
            var vendor = await _db.Vendors.FirstOrDefaultAsync(v => v.Id == id && v.CompanyId == CompanyId);
            if (vendor == null) return NotFound();
            var today = DateTime.UtcNow.Date;
            if (request.IsBlacklisted && string.IsNullOrWhiteSpace(request.BlacklistedReason))
                return BadRequest(new { error = "A documented reason is required when blacklisting a vendor." });
            if (request.IsApproved && vendor.Code.StartsWith("SELF-", StringComparison.OrdinalIgnoreCase))
            {
                var verificationSetting = await _db.CompanySettings.IgnoreQueryFilters().SingleOrDefaultAsync(
                    x => x.CompanyId == CompanyId &&
                         x.Key == "procurement.vendor-registration.email-verification:" + vendor.Id.ToString("N"));
                var emailVerified = false;
                if (verificationSetting != null)
                {
                    try
                    {
                        using var verification = JsonDocument.Parse(verificationSetting.Value);
                        emailVerified = verification.RootElement.TryGetProperty("status", out var status) &&
                            string.Equals(status.GetString(), "Verified", StringComparison.Ordinal);
                    }
                    catch (JsonException) { emailVerified = false; }
                }
                if (!emailVerified)
                    return Conflict(new { error = "A self-registered supplier's email address must be verified before eligibility approval." });
            }
            if (request.IsApproved && vendor.CreatedBy.HasValue && vendor.CreatedBy.Value == UserId)
                return Conflict(new { error = "The vendor creator cannot independently approve the same vendor record." });
            if (request.IsApproved && (!request.TaxClearanceValidTo.HasValue || request.TaxClearanceValidTo.Value.Date < today ||
                !request.RegistrationValidTo.HasValue || request.RegistrationValidTo.Value.Date < today))
                return BadRequest(new { error = "A vendor cannot be approved without current tax-clearance and company-registration documents." });
            var before = new { vendor.IsApproved, vendor.IsBlacklisted, vendor.BlacklistedReason,
                vendor.TaxClearanceValidTo, vendor.RegistrationValidTo };
            vendor.IsApproved = request.IsApproved;
            vendor.IsBlacklisted = request.IsBlacklisted;
            vendor.BlacklistedReason = request.IsBlacklisted ? request.BlacklistedReason!.Trim() : null;
            vendor.TaxClearanceValidTo = request.TaxClearanceValidTo?.Date;
            vendor.RegistrationValidTo = request.RegistrationValidTo?.Date;
            _audit.Record(CompanyId, UserId, "Vendor.EligibilityUpdated", "Procurement", nameof(Vendor), vendor.Id,
                before, new { vendor.IsApproved, vendor.IsBlacklisted, vendor.BlacklistedReason,
                    vendor.TaxClearanceValidTo, vendor.RegistrationValidTo });
            await _db.SaveChangesAsync();
            return Ok(vendor);
        }

        [HttpGet("purchase-orders")]
        public async Task<IActionResult> GetPurchaseOrders() =>
            Ok(await _db.PurchaseOrders.Include(p => p.Lines).Where(p => p.CompanyId == CompanyId).OrderByDescending(p => p.IssueDate).ToListAsync());

        [HttpGet("purchase-orders/{id}/lifecycle-reconciliation")]
        [HasPermission("supply-chain.read")]
        public async Task<IActionResult> GetPurchaseOrderLifecycleReconciliation(Guid id, CancellationToken ct)
        {
            try
            {
                return Ok(await _sc.GetProcurementLifecycleReconciliationAsync(CompanyId, id, ct));
            }
            catch (InvalidOperationException ex) { return NotFound(new { error = ex.Message }); }
        }

        [HttpPost("purchase-orders")]
        public async Task<IActionResult> CreatePurchaseOrder(CreatePoRequest req, CancellationToken ct)
        {
            try
            {
                var po = await _db.InTransactionAsync(token =>
                    _sc.CreatePurchaseOrderAsync(CompanyId, req.VendorId, req.IssueDate, req.ExpectedDelivery,
                        req.Lines, req.FundCentreId, req.GrantId, token, req.ProjectId), ct);
                return Ok(po);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        /// <summary>Approving a PO that carries a FundCentreId creates the budget commitment
        /// (encumbrance) immediately -- Available Budget drops right away, before any invoice exists
        /// (PRD Module 16).</summary>
        [HttpPost("purchase-orders/{id}/approve")]
        public async Task<IActionResult> ApprovePo(Guid id, [FromQuery] bool allowBudgetOverride = false,
            [FromQuery] string? overrideReason = null, CancellationToken ct = default)
        {
            if (allowBudgetOverride && !HasPermission(Permissions.PublicSectorBudgetOverride))
                return Forbid();
            if (allowBudgetOverride && string.IsNullOrWhiteSpace(overrideReason))
                return BadRequest(new { error = "An override justification is required." });

            try
            {
                var po = await _db.InTransactionAsync(async token =>
                {
                    var approved = await _sc.ApproveAsync(CompanyId, id, UserId, token);
                    if (approved.FundCentreId.HasValue)
                        await _publicSector.CommitAsync(CompanyId, approved.FundCentreId.Value, approved.Id, approved.Total,
                            allowBudgetOverride, overrideReason, UserId,
                            HttpContext.Connection.RemoteIpAddress?.ToString(), token);
                    return approved;
                }, ct);
                return Ok(po);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpPost("purchase-orders/{id}/receive")]
        public async Task<IActionResult> ReceiveGoods(Guid id, ReceiveGoodsRequest req)
        {
            try
            {
                // A GRN confirms receipt, not the supplier's payable amount. Keep the budget
                // encumbrance active until the linked AP invoice posts and realises it against
                // the actual base-currency expense. Releasing it here would make AP realisation fail.
                var grn = await _sc.ReceiveGoodsAsync(CompanyId, id, req.ReceiptDate, req.WarehouseId, req.Lines);
                return Ok(grn);
            }
            catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        }

        [HttpGet("goods-receipts")]
        [HasPermission("supply-chain.read")]
        public async Task<IActionResult> GetGoodsReceipts(CancellationToken ct) =>
            Ok(await _db.GoodsReceipts.Include(x => x.Lines)
                .Where(x => x.CompanyId == CompanyId)
                .OrderByDescending(x => x.ReceiptDate).ThenByDescending(x => x.GrnNo)
                .ToListAsync(ct));

        [HttpGet("supplier-returns")]
        [HasPermission("supply-chain.read")]
        public async Task<IActionResult> GetSupplierReturns(CancellationToken ct) =>
            Ok(await _db.SupplierReturns.Include(x => x.Lines)
                .Where(x => x.CompanyId == CompanyId)
                .OrderByDescending(x => x.ReturnDate).ThenByDescending(x => x.ReturnNumber).ToListAsync(ct));

        [HttpGet("supplier-returns/{id}")]
        [HasPermission("supply-chain.read")]
        public async Task<IActionResult> GetSupplierReturn(Guid id, CancellationToken ct)
        {
            var result = await _db.SupplierReturns.Include(x => x.Lines)
                .FirstOrDefaultAsync(x => x.Id == id && x.CompanyId == CompanyId, ct);
            return result == null ? NotFound() : Ok(result);
        }

        [HttpPost("goods-receipts/{id}/returns")]
        [HasPermission("supply-chain.write")]
        public async Task<IActionResult> CreateSupplierReturn(Guid id, CreateSupplierReturnRequest request,
            CancellationToken ct)
        {
            try
            {
                var result = await _sc.CreateSupplierReturnAsync(CompanyId, id, request.ReturnDate,
                    request.Reason, request.Lines, UserId, request.IsFullGrnReversal, ct);
                _audit.Record(CompanyId, UserId, "SupplierReturn.Created", "Procurement",
                    nameof(SupplierReturn), result.Id, before: null,
                    after: new { result.ReturnNumber, result.GoodsReceiptId, result.PurchaseOrderId,
                        result.IsFullGrnReversal, result.Status, LineCount = result.Lines.Count });
                await _db.SaveChangesAsync(ct);
                return CreatedAtAction(nameof(GetSupplierReturn), new { id = result.Id }, result);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("supplier-returns/{id}/post")]
        [HasPermission("supply-chain.write")]
        public async Task<IActionResult> PostSupplierReturn(Guid id, CancellationToken ct)
        {
            try
            {
                var before = await _db.SupplierReturns.FirstOrDefaultAsync(x =>
                    x.Id == id && x.CompanyId == CompanyId, ct);
                if (before == null) return NotFound();
                var result = await _sc.PostSupplierReturnAsync(CompanyId, id, UserId, ct);
                _audit.Record(CompanyId, UserId, "SupplierReturn.Posted", "Procurement",
                    nameof(SupplierReturn), result.Id,
                    before: new { before.Status, before.PostedBy, before.PostedAt },
                    after: new { result.Status, result.PostedBy, result.PostedAt,
                        MovementCount = result.Lines.Count(x => x.InventoryMovementId.HasValue) });
                await _db.SaveChangesAsync(ct);
                return Ok(result);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("supplier-returns/{id}/cancel")]
        [HasPermission("supply-chain.write")]
        public async Task<IActionResult> CancelSupplierReturn(Guid id,
            [FromBody] CancelSupplierReturnRequest request, CancellationToken ct)
        {
            try
            {
                var before = await _db.SupplierReturns.FirstOrDefaultAsync(x =>
                    x.Id == id && x.CompanyId == CompanyId, ct);
                if (before == null) return NotFound();
                var result = await _sc.CancelSupplierReturnAsync(CompanyId, id,
                    request.Reason, UserId, ct);
                _audit.Record(CompanyId, UserId, "SupplierReturn.Cancelled", "Procurement",
                    nameof(SupplierReturn), result.Id,
                    before: new { before.Status, before.CancelledBy, before.CancelledAt },
                    after: new { result.Status, result.CancelledBy, result.CancelledAt, result.CancellationReason });
                await _db.SaveChangesAsync(ct);
                return Ok(result);
            }
            catch (InvalidOperationException ex) { return Conflict(new { error = ex.Message }); }
        }

        [HttpPost("purchase-orders/{id}/cancel")]
        public async Task<IActionResult> CancelPo(Guid id, CancellationToken ct)
        {
            try
            {
                var cancelled = await _db.InTransactionAsync(async token =>
                {
                    await _db.AcquireTransactionLockAsync($"purchase-order:{CompanyId:N}:{id:N}", token);
                    var po = await _db.PurchaseOrders.FirstOrDefaultAsync(
                        p => p.Id == id && p.CompanyId == CompanyId, token);
                    if (po == null) return null;

                    if (po.Status == Domain.Common.PurchaseOrderStatus.Cancelled)
                        return po;
                    if (po.Status is not (Domain.Common.PurchaseOrderStatus.Draft or
                        Domain.Common.PurchaseOrderStatus.Submitted or Domain.Common.PurchaseOrderStatus.Approved))
                        throw new InvalidOperationException(
                            "Only draft, submitted or approved purchase orders with no receipts or invoices can be cancelled.");

                    if (await _db.GoodsReceipts.AnyAsync(g =>
                        g.CompanyId == CompanyId && g.PurchaseOrderId == id, token))
                        throw new InvalidOperationException(
                            "A purchase order with a goods receipt cannot be cancelled. Process a controlled return or reversal.");

                    if (await _db.ApInvoices.AnyAsync(i =>
                        i.CompanyId == CompanyId && i.PurchaseOrderId == id, token))
                        throw new InvalidOperationException(
                            "A purchase order linked to an AP invoice cannot be cancelled. Resolve or reverse the invoice through AP controls.");

                    po.Status = Domain.Common.PurchaseOrderStatus.Cancelled;
                    await _publicSector.CancelCommitmentForPoAsync(CompanyId, id, token);
                    await _db.SaveChangesAsync(token);
                    return po;
                }, ct);
                return cancelled == null ? NotFound() : Ok(cancelled);
            }
            catch (InvalidOperationException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
        }
    }
}
