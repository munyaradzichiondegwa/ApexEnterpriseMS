using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Xunit;

namespace ApexERP.Tests;

public sealed class VendorPerformanceIntegrationTests
{
    [PostgresFact]
    public async Task Vendor_performance_uses_goods_receipt_evidence_for_fulfilment_and_on_time_delivery()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var vendorId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid();
        var cogsAccountId = Guid.NewGuid();
        var onTimePoId = Guid.NewGuid();
        var latePoId = Guid.NewGuid();
        var onTimeLineId = Guid.NewGuid();
        var lateLineId = Guid.NewGuid();

        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Vendor performance test",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = assetAccountId, CompanyId = companyId, Code = "1300", Name = "Inventory", Type = GlAccountType.Asset },
                new GlAccount { Id = cogsAccountId, CompanyId = companyId, Code = "5100", Name = "COGS", Type = GlAccountType.Expense });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = itemId, CompanyId = companyId, Sku = "VPERF-001", Name = "Supplier item",
                AssetAccountId = assetAccountId, CogsAccountId = cogsAccountId, IsActive = true
            });
            seed.Vendors.Add(new Vendor
            {
                Id = vendorId, CompanyId = companyId, Code = "VPERF-001", Name = "Performance Vendor",
                Currency = "USD", IsApproved = true
            });
            seed.PurchaseOrders.AddRange(
                new PurchaseOrder
                {
                    Id = onTimePoId, CompanyId = companyId, VendorId = vendorId, PoNo = "PO-ONTIME",
                    IssueDate = new DateTime(2026, 12, 1), ExpectedDelivery = new DateTime(2026, 12, 10),
                    Status = PurchaseOrderStatus.Fulfilled, Currency = "USD", Total = 50m,
                    Lines = new List<PurchaseOrderLine>
                    {
                        new() { Id = onTimeLineId, InventoryItemId = itemId, QuantityOrdered = 10m, QuantityReceived = 10m, UnitCost = 5m, LineTotal = 50m }
                    }
                },
                new PurchaseOrder
                {
                    Id = latePoId, CompanyId = companyId, VendorId = vendorId, PoNo = "PO-LATE",
                    IssueDate = new DateTime(2026, 12, 5), ExpectedDelivery = new DateTime(2026, 12, 15),
                    Status = PurchaseOrderStatus.Partial, Currency = "USD", Total = 50m,
                    Lines = new List<PurchaseOrderLine>
                    {
                        new() { Id = lateLineId, InventoryItemId = itemId, QuantityOrdered = 10m, QuantityReceived = 5m, UnitCost = 5m, LineTotal = 50m }
                    }
                });
            seed.GoodsReceipts.AddRange(
                new GoodsReceipt
                {
                    CompanyId = companyId, GrnNo = "GRN-ONTIME", PurchaseOrderId = onTimePoId,
                    ReceiptDate = new DateTime(2026, 12, 9),
                    Lines = new List<GoodsReceiptLine>
                    {
                        new() { PurchaseOrderLineId = onTimeLineId, InventoryItemId = itemId, QuantityReceived = 10m, UnitCost = 5m }
                    }
                },
                new GoodsReceipt
                {
                    CompanyId = companyId, GrnNo = "GRN-LATE", PurchaseOrderId = latePoId,
                    ReceiptDate = new DateTime(2026, 12, 16),
                    Lines = new List<GoodsReceiptLine>
                    {
                        new() { PurchaseOrderLineId = lateLineId, InventoryItemId = itemId, QuantityReceived = 5m, UnitCost = 6m }
                    }
                });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId);
        var audit = new AuditService(ctx);
        var service = new SupplyChainService(ctx,
            new InventoryService(ctx, new GlPostingService(ctx, audit, new JournalControlOptions())));

        var result = await service.GetVendorPerformanceAsync(companyId, vendorId, new DateTime(2026, 12, 20));

        Assert.Equal(2, result.PurchaseOrderCount);
        Assert.Equal(1, result.CompletedOrderCount);
        Assert.Equal(1, result.OverdueOpenOrderCount);
        Assert.Equal(20m, result.OrderedQuantity);
        Assert.Equal(15m, result.ReceivedQuantity);
        Assert.Equal(75m, result.FulfilmentRatePct);
        Assert.Equal(1, result.OnTimeCompletedOrderCount);
        Assert.Equal(100m, result.OnTimeDeliveryRatePct);
        Assert.Equal(80m, result.GoodsReceiptValue);
        Assert.Empty(result.Exceptions);
    }
}
