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
    public async Task Purchase_order_approval_rejects_a_project_closed_after_order_creation()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var vendorId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var managerId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var poId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "PO approval tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "PO approval company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Roles.Add(new Role { Id = roleId, CompanyId = companyId, Name = "Manager" });
            seed.Users.Add(new User
            {
                Id = managerId, CompanyId = companyId, Email = "po-manager@example.test",
                PasswordHash = "test-hash", RoleId = roleId, FirstName = "PO", LastName = "Manager"
            });
            seed.Vendors.Add(new Vendor
            {
                Id = vendorId, CompanyId = companyId, Code = "V-APPROVE", Name = "Compliant vendor",
                IsApproved = true, IsBlacklisted = false,
                TaxClearanceValidTo = DateTime.UtcNow.Date.AddDays(30),
                RegistrationValidTo = DateTime.UtcNow.Date.AddDays(30)
            });
            seed.Projects.Add(new Project
            {
                Id = projectId, CompanyId = companyId, ProjectNo = "PRJ-CLOSED",
                Name = "Closed after PO creation", ManagerId = managerId,
                StartDate = DateTime.UtcNow.Date.AddDays(-30), Status = ProjectStatus.Completed
            });
            seed.PurchaseOrders.Add(new PurchaseOrder
            {
                Id = poId, CompanyId = companyId, VendorId = vendorId, ProjectId = projectId,
                PoNo = "PO-CLOSED-PROJECT", IssueDate = DateTime.UtcNow.Date.AddDays(-1),
                Status = PurchaseOrderStatus.Draft, Currency = "USD", Total = 0m
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, tenantId: tenantId);
        var audit = new AuditService(ctx);
        var gl = new GlPostingService(ctx, audit, new JournalControlOptions());
        var service = new SupplyChainService(ctx, new InventoryService(ctx, gl));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ApproveAsync(companyId, poId, Guid.NewGuid()));
        Assert.Contains("closed project", error.Message);
        Assert.Equal(PurchaseOrderStatus.Draft, (await ctx.PurchaseOrders.SingleAsync()).Status);
    }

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
        Assert.Equal(2, type.GetProperty("OnTimeEligibleReceiptCount")!.GetValue(supplier));
        Assert.Equal(1, type.GetProperty("OnTimeReceiptCount")!.GetValue(supplier));
        Assert.Equal(50m, type.GetProperty("OnTimeReceiptRatePct")!.GetValue(supplier));
        Assert.Contains("Incomplete", (string)type.GetProperty("QualityPerformanceStatus")!.GetValue(supplier)!);
    }
}
