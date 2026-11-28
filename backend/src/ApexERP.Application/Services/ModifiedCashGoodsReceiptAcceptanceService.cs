using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Application.Services;

/// <summary>
/// Records independent acceptance of received goods before a modified-cash recognition can be
/// prepared. Receipt quantity and accepted quantity are deliberately kept distinct.
/// </summary>
public sealed class ModifiedCashGoodsReceiptAcceptanceService
{
    private readonly ApexErpDbContext _db;
    private readonly AuditService _audit;

    public ModifiedCashGoodsReceiptAcceptanceService(ApexErpDbContext db, AuditService audit)
    {
        _db = db;
        _audit = audit;
    }

    public Task<PublicSectorGoodsReceiptAcceptance> AcceptAsync(
        Guid companyId, Guid goodsReceiptLineId, decimal acceptedQuantity,
        decimal rejectedQuantity, string evidenceReference, Guid actorId,
        CancellationToken ct = default) =>
        _db.InTransactionAsync(async token =>
        {
            if (companyId == Guid.Empty || actorId == Guid.Empty)
                throw new ArgumentException("A company and independent acceptance actor are required.");
            if (acceptedQuantity < 0m || rejectedQuantity < 0m ||
                acceptedQuantity + rejectedQuantity <= 0m)
                throw new ArgumentOutOfRangeException(nameof(acceptedQuantity),
                    "Accepted and rejected quantities must be non-negative and their total must be positive.");
            if (string.IsNullOrWhiteSpace(evidenceReference) || evidenceReference.Trim().Length > 1000)
                throw new ArgumentException("Independent inspection/acceptance evidence of up to 1,000 characters is required.");

            await _db.AcquireTransactionLockAsync(
                $"ipsas24-goods-receipt-acceptance:{companyId:N}:{goodsReceiptLineId:N}", token);
            // Receipt and purchase-order lines inherit ownership through their headers;
            // they are BaseEntity rows and intentionally do not carry CompanyId.
            var line = await _db.GoodsReceiptLines.SingleOrDefaultAsync(x =>
                x.Id == goodsReceiptLineId, token)
                ?? throw new InvalidOperationException("Goods-receipt line not found.");
            var header = await _db.GoodsReceipts.SingleOrDefaultAsync(x =>
                x.Id == line.GoodsReceiptId && x.CompanyId == companyId, token)
                ?? throw new InvalidOperationException("Goods-receipt header not found in this company.");
            var purchaseOrder = await _db.PurchaseOrders.SingleOrDefaultAsync(x =>
                x.Id == header.PurchaseOrderId && x.CompanyId == companyId, token)
                ?? throw new InvalidOperationException("The goods receipt is not linked to a purchase order owned by this company.");
            if (!await _db.PurchaseOrderLines.AnyAsync(x =>
                x.Id == line.PurchaseOrderLineId && x.PurchaseOrderId == purchaseOrder.Id, token))
                throw new InvalidOperationException("The goods-receipt line is not linked to a line on its company-owned purchase order.");
            if (line.QuantityReceived <= 0m || line.UnitCost <= 0m ||
                acceptedQuantity + rejectedQuantity != line.QuantityReceived)
                throw new InvalidOperationException("The independent inspection must account for the entire received quantity, with accepted plus rejected quantities exactly equal to quantity received.");
            if (!line.CreatedBy.HasValue || line.CreatedBy.Value == actorId)
                throw new InvalidOperationException("The goods-receipt creator cannot independently accept or reject the same receipt line.");
            if (await _db.PublicSectorGoodsReceiptAcceptances.AnyAsync(x =>
                x.CompanyId == companyId && x.GoodsReceiptLineId == goodsReceiptLineId, token))
                throw new InvalidOperationException("This goods-receipt line already has an immutable acceptance decision.");

            var acceptance = new PublicSectorGoodsReceiptAcceptance
            {
                CompanyId = companyId,
                GoodsReceiptLineId = goodsReceiptLineId,
                AcceptedQuantity = acceptedQuantity,
                RejectedQuantity = rejectedQuantity,
                AcceptedBy = actorId,
                AcceptedAt = DateTime.UtcNow,
                EvidenceReference = evidenceReference.Trim(),
                CreatedBy = actorId
            };
            _db.PublicSectorGoodsReceiptAcceptances.Add(acceptance);
            _audit.Record(companyId, actorId, "ModifiedCash.GoodsReceiptIndependentlyAccepted", "PublicSector",
                nameof(PublicSectorGoodsReceiptAcceptance), acceptance.Id, null,
                new { acceptance.GoodsReceiptLineId, acceptance.AcceptedQuantity,
                    acceptance.RejectedQuantity, acceptance.AcceptedBy, acceptance.AcceptedAt,
                    acceptance.EvidenceReference });
            await _db.SaveChangesAsync(token);
            return acceptance;
        }, ct);
}
