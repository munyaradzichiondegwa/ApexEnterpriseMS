using System.Security.Claims;
using ApexERP.API.Controllers;
using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class VendorPerformanceIntegrationTests
{
    [PostgresFact]
    public async Task Vendor_performance_reports_fulfilment_and_on_time_receipts_without_inventing_quality_scores()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var vendorId = Guid.NewGuid();
        var poId = Guid.NewGuid();
        var lineId = Guid.NewGuid();
        var itemId = Guid.NewGuid();
        var onTimeReceiptId = Guid.NewGuid();
        var lateReceiptId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Vendor KPI tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Vendor KPI company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Vendors.Add(new Vendor
            {
                Id = vendorId, CompanyId = companyId, Code = "V-KPI", Name = "Measured supplier",
                IsApproved = true, IsBlacklisted = false,
                TaxClearanceValidTo = new DateTime(2026, 12, 31),
                RegistrationValidTo = new DateTime(2026, 12, 31)
            });
            seed.InventoryItems.Add(new InventoryItem
            {
                Id = itemId, CompanyId = companyId, Sku = "KPI-ITEM", Name = "KPI item"
            });
            seed.PurchaseOrders.Add(new PurchaseOrder
            {
                Id = poId, CompanyId = companyId, VendorId = vendorId, PoNo = "PO-KPI",
                IssueDate = new DateTime(2026, 12, 1), ExpectedDelivery = new DateTime(2026, 12, 15),
                Status = PurchaseOrderStatus.Partial, Total = 100m, Currency = "USD",
                Lines = new List<PurchaseOrderLine>
                {
                    new()
                    {
                        Id = lineId, InventoryItemId = itemId, QuantityOrdered = 10m,
                        QuantityReceived = 8m, UnitCost = 10m, LineTotal = 100m
                    }
                }
            });
            seed.GoodsReceipts.AddRange(
                new GoodsReceipt
                {
                    Id = onTimeReceiptId, CompanyId = companyId, GrnNo = "GRN-KPI-1",
                    PurchaseOrderId = poId, ReceiptDate = new DateTime(2026, 12, 14),
                    Lines = new List<GoodsReceiptLine>
                    {
                        new() { PurchaseOrderLineId = lineId, InventoryItemId = itemId, QuantityReceived = 4m, UnitCost = 10m }
                    }
                },
                new GoodsReceipt
                {
                    Id = lateReceiptId, CompanyId = companyId, GrnNo = "GRN-KPI-2",
                    PurchaseOrderId = poId, ReceiptDate = new DateTime(2026, 12, 17),
                    Lines = new List<GoodsReceiptLine>
                    {
                        new() { PurchaseOrderLineId = lineId, InventoryItemId = itemId, QuantityReceived = 4m, UnitCost = 10m }
                    }
                });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, tenantId: tenantId);
        var audit = new AuditService(ctx);
        var gl = new GlPostingService(ctx, audit, new JournalControlOptions());
        var controller = new SupplyChainController(ctx,
            new SupplyChainService(ctx, new InventoryService(ctx, gl)), null!, audit)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                    {
                        new Claim("company_id", companyId.ToString("D")),
                        new Claim("sub", Guid.NewGuid().ToString("D"))
                    }, "test"))
                }
            }
        };

        var response = Assert.IsType<OkObjectResult>(
            await controller.GetVendorPerformance(new DateTime(2026, 12, 20), CancellationToken.None));
        var suppliers = response.Value!.GetType().GetProperty("suppliers")!.GetValue(response.Value)!;
        var supplier = ((System.Collections.IEnumerable)suppliers).Cast<object>().Single();
        var type = supplier.GetType();
        Assert.Equal(10m, type.GetProperty("OrderedQuantity")!.GetValue(supplier));
        Assert.Equal(8m, type.GetProperty("ReceivedQuantity")!.GetValue(supplier));
        Assert.Equal(2m, type.GetProperty("OutstandingQuantity")!.GetValue(supplier));
        Assert.Equal(80m, type.GetProperty("FulfilmentRatePct")!.GetValue(supplier));
        Assert.Equal(1, type.GetProperty("OnTimeEligibleReceiptCount")!.GetValue(supplier));
        Assert.Equal(1, type.GetProperty("OnTimeReceiptCount")!.GetValue(supplier));
        Assert.Equal(100m, type.GetProperty("OnTimeReceiptRatePct")!.GetValue(supplier));
        Assert.False((bool)type.GetProperty("QualityInspectionEvidenceComplete")!.GetValue(supplier)!);
    }
}
