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
        var tenantId = Guid.NewGuid();
        var assetAccountId = Guid.NewGuid();
        var cogsAccountId = Guid.NewGuid();
        var usdBankGlId = Guid.NewGuid();
        var eurBankGlId = Guid.NewGuid();
        var usdBankId = Guid.NewGuid();
        var eurBankId = Guid.NewGuid();
        var avcoItemId = Guid.NewGuid();
        var fifoItemId = Guid.NewGuid();
        var vendorId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Operational Reporting Test Tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId,
                TenantId = tenantId,
                Name = "Operational Reporting Test Entity",
                BaseCurrency = "USD",
                FunctionalCurrency = "USD"
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = assetAccountId, CompanyId = companyId, Code = "1300", Name = "Inventory", Type = GlAccountType.Asset },
                new GlAccount { Id = cogsAccountId, CompanyId = companyId, Code = "5100", Name = "Cost of Sales", Type = GlAccountType.Expense },
                new GlAccount { Id = usdBankGlId, CompanyId = companyId, Code = "1010", Name = "USD Bank", Type = GlAccountType.Asset, IsBankAccount = true, CashFlowCategory = CashFlowCategory.CashAndCashEquivalents },
                new GlAccount { Id = eurBankGlId, CompanyId = companyId, Code = "1020", Name = "EUR Bank", Type = GlAccountType.Asset, IsBankAccount = true, CashFlowCategory = CashFlowCategory.CashAndCashEquivalents });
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
            seed.BankAccounts.AddRange(
                new BankAccount { Id = usdBankId, CompanyId = companyId, Name = "USD Bank", AccountNo = "USD-001", BankName = "Test Bank", Currency = "USD", GlAccountId = usdBankGlId },
                new BankAccount { Id = eurBankId, CompanyId = companyId, Name = "EUR Bank", AccountNo = "EUR-001", BankName = "Test Bank", Currency = "EUR", GlAccountId = eurBankGlId });
            seed.BankReconciliations.AddRange(
                new BankReconciliation { CompanyId = companyId, BankAccountId = usdBankId, StatementDate = new DateTime(2026, 3, 31), Difference = 10m, Status = "Draft" },
                new BankReconciliation { CompanyId = companyId, BankAccountId = eurBankId, StatementDate = new DateTime(2026, 3, 31), Difference = -5m, Status = "Draft" });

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

        await using var companyContext = db.NewContext(companyId, tenantId: tenantId);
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
        Assert.Equal(2, result.BankAccountsAwaitingCertification);
        Assert.Equal(10m, result.LatestBankReconciliationDifferencesByCurrency.Single(x => x.Currency == "USD").Amount);
        Assert.Equal(-5m, result.LatestBankReconciliationDifferencesByCurrency.Single(x => x.Currency == "EUR").Amount);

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
