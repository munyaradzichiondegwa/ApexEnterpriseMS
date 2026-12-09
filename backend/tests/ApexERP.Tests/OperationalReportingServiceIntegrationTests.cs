using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Xunit;

namespace ApexERP.Tests;

public sealed class OperationalReportingServiceIntegrationTests
{
    [PostgresFact]
    public async Task Operational_summary_values_inventory_and_reports_outstanding_commitments_by_currency()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid();
        var cogsAccountId = Guid.NewGuid();
        var avcoItemId = Guid.NewGuid();
        var fifoItemId = Guid.NewGuid();
        var vendorId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId,
                Name = "Operational Reporting Test Entity",
                BaseCurrency = "USD",
                FunctionalCurrency = "USD"
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = assetAccountId, CompanyId = companyId, Code = "1300", Name = "Inventory", Type = GlAccountType.Asset },
                new GlAccount { Id = cogsAccountId, CompanyId = companyId, Code = "5100", Name = "Cost of Sales", Type = GlAccountType.Expense });
            seed.InventoryItems.AddRange(
                new InventoryItem
                {
                    Id = avcoItemId, CompanyId = companyId, Sku = "AVCO-001", Name = "AVCO item",
                    AssetAccountId = assetAccountId, CogsAccountId = cogsAccountId,
                    ValuationMethod = ValuationMethod.AVCO, QuantityOnHand = 3m, AverageCost = 4m,
                    ReorderLevel = 4m, IsActive = true
                },
                new InventoryItem
                {
                    Id = fifoItemId, CompanyId = companyId, Sku = "FIFO-001", Name = "FIFO item",
                    AssetAccountId = assetAccountId, CogsAccountId = cogsAccountId,
                    ValuationMethod = ValuationMethod.FIFO, QuantityOnHand = 5m,
                    ReorderLevel = 2m, IsActive = true
                });
            seed.Vendors.Add(new Vendor { Id = vendorId, CompanyId = companyId, Code = "V-001", Name = "Test Supplier", Currency = "USD" });

            seed.PurchaseOrders.AddRange(
                new PurchaseOrder
                {
                    CompanyId = companyId, VendorId = vendorId, PoNo = "PO-USD",
                    IssueDate = new DateTime(2026, 3, 1), Status = PurchaseOrderStatus.Partial, Currency = "USD", Total = 100m,
                    Lines = new List<PurchaseOrderLine>
                    {
                        new() { InventoryItemId = avcoItemId, QuantityOrdered = 10m, QuantityReceived = 4m, UnitCost = 10m, LineTotal = 100m }
                    }
                },
                new PurchaseOrder
                {
                    CompanyId = companyId, VendorId = vendorId, PoNo = "PO-EUR",
                    IssueDate = new DateTime(2026, 3, 2), Status = PurchaseOrderStatus.Approved, Currency = "EUR", Total = 100m,
                    Lines = new List<PurchaseOrderLine>
                    {
                        new() { InventoryItemId = avcoItemId, QuantityOrdered = 5m, QuantityReceived = 0m, UnitCost = 20m, LineTotal = 100m }
                    }
                },
                new PurchaseOrder
                {
                    CompanyId = companyId, VendorId = vendorId, PoNo = "PO-LEGACY",
                    IssueDate = new DateTime(2026, 3, 3), Status = PurchaseOrderStatus.Approved, Currency = null, Total = 25m
                });
            await seed.SaveChangesAsync();
        }

        await using var companyContext = db.NewContext(companyId);
        var service = new OperationalReportingService(companyContext);
        var result = await service.GetSummaryAsync(companyId);

        Assert.Equal("USD", result.FunctionalCurrency);
        Assert.Equal(2, result.ActiveInventoryItems);
        Assert.Equal(1, result.BelowReorderItems);
        Assert.Equal(0, result.OutOfStockItems);
        Assert.Equal(12m, result.AvcoInventoryValue);
        Assert.Equal(0m, result.FifoInventoryValue);
        Assert.Equal(12m, result.InventoryValue);
        Assert.Equal(1, result.InventoryValuationExceptions);

        Assert.Equal(3, result.ApprovedProcurementCommitments.Count);
        Assert.Equal(60m, result.ApprovedProcurementCommitments.Single(x => x.Currency == "USD").ApprovedCommitments);
        Assert.Equal(100m, result.ApprovedProcurementCommitments.Single(x => x.Currency == "EUR").ApprovedCommitments);
        Assert.Equal(25m, result.ApprovedProcurementCommitments.Single(x => x.Currency == "UNRECONCILED").ApprovedCommitments);

        var coverage = await service.GetDataCoverageAsync(companyId);
        var inventoryCoverage = coverage.Single(x => x.Module == "Inventory" && x.Source == "Inventory items");
        Assert.Equal(2, inventoryCoverage.RecordCount);
        Assert.Equal("Records present", inventoryCoverage.AvailabilityStatus);
        var arCoverage = coverage.Single(x => x.Module == "Accounts Receivable" && x.Source == "AR invoices");
        Assert.Equal(0, arCoverage.RecordCount);
        Assert.Equal("No records", arCoverage.AvailabilityStatus);
        Assert.Contains("not evaluated", arCoverage.ReconciliationStatus, StringComparison.OrdinalIgnoreCase);
    }
}
