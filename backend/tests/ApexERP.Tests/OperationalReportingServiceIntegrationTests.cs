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
    [PostgresFact]
    public async Task Management_performance_compares_equal_periods_from_posted_gl_and_excludes_year_end_transfers()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var otherCompanyId = Guid.NewGuid();
        var outsideTenantId = Guid.NewGuid();
        var outsideCompanyId = Guid.NewGuid();
        var cashId = Guid.NewGuid();
        var revenueId = Guid.NewGuid();
        var expenseId = Guid.NewGuid();
        var period2025 = Guid.NewGuid();
        var period2026 = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.AddRange(
                new CustomerOrganisation { Id = tenantId, Name = "Management KPI Tenant" },
                new CustomerOrganisation { Id = outsideTenantId, Name = "Outside Management KPI Tenant" });
            seed.Companies.AddRange(
                new Company
                {
                    Id = companyId, TenantId = tenantId, Name = "Management KPI Company",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                },
                new Company
                {
                    Id = otherCompanyId, TenantId = tenantId, Name = "Other Legal Entity",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                },
                new Company
                {
                    Id = outsideCompanyId, TenantId = outsideTenantId, Name = "Outside Tenant Entity",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = cashId, CompanyId = companyId, Code = "1000", Name = "Cash", Type = GlAccountType.Asset },
                new GlAccount { Id = revenueId, CompanyId = companyId, Code = "4000", Name = "Revenue", Type = GlAccountType.Income },
                new GlAccount { Id = expenseId, CompanyId = companyId, Code = "5000", Name = "Operating expense", Type = GlAccountType.Expense });
            seed.AccountingPeriods.AddRange(
                new AccountingPeriod { Id = period2025, CompanyId = companyId, Year = 2025, PeriodNo = 1,
                    StartDate = new DateTime(2025, 1, 1), EndDate = new DateTime(2025, 12, 31), Status = PeriodStatus.Closed },
                new AccountingPeriod { Id = period2026, CompanyId = companyId, Year = 2026, PeriodNo = 1,
                    StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 12, 31), Status = PeriodStatus.Open });

            void AddBalancedJournal(DateTime date, Guid periodId, string number, decimal revenue, decimal expense)
            {
                var journal = new JournalEntry
                {
                    CompanyId = companyId, EntryNo = number, Description = number,
                    EntryDate = date, PeriodId = periodId, Source = JournalSource.Manual,
                    Status = JournalStatus.Posted
                };
                seed.JournalEntries.Add(journal);
                if (revenue != 0m)
                {
                    seed.JournalLines.AddRange(
                        new JournalLine { JournalEntryId = journal.Id, GlAccountId = cashId, Debit = revenue, Credit = 0m, Currency = "USD", ExchangeRate = 1m, BaseDebit = revenue, BaseCredit = 0m },
                        new JournalLine { JournalEntryId = journal.Id, GlAccountId = revenueId, Debit = 0m, Credit = revenue, Currency = "USD", ExchangeRate = 1m, BaseDebit = 0m, BaseCredit = revenue });
                }
                if (expense != 0m)
                {
                    seed.JournalLines.AddRange(
                        new JournalLine { JournalEntryId = journal.Id, GlAccountId = expenseId, Debit = expense, Credit = 0m, Currency = "USD", ExchangeRate = 1m, BaseDebit = expense, BaseCredit = 0m },
                        new JournalLine { JournalEntryId = journal.Id, GlAccountId = cashId, Debit = 0m, Credit = expense, Currency = "USD", ExchangeRate = 1m, BaseDebit = 0m, BaseCredit = expense });
                }
            }

            AddBalancedJournal(new DateTime(2025, 1, 15), period2025, "MGT-2025-01", 80m, 30m);
            AddBalancedJournal(new DateTime(2026, 1, 15), period2026, "MGT-2026-01", 100m, 40m);
            var yearEnd = new JournalEntry
            {
                CompanyId = companyId, EntryNo = "MGT-YE-2026", Description = "Year-end transfer",
                EntryDate = new DateTime(2026, 3, 15), PeriodId = period2026,
                Source = JournalSource.YearEnd, Status = JournalStatus.Posted
            };
            seed.JournalEntries.Add(yearEnd);
            seed.JournalLines.AddRange(
                new JournalLine { JournalEntryId = yearEnd.Id, GlAccountId = expenseId, Debit = 999m, Credit = 0m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 999m, BaseCredit = 0m },
                new JournalLine { JournalEntryId = yearEnd.Id, GlAccountId = revenueId, Debit = 0m, Credit = 999m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 0m, BaseCredit = 999m });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var service = new OperationalReportingService(context);
        var result = await service.GetManagementPerformanceAsync(
            companyId,
            new DateTime(2026, 1, 1), new DateTime(2026, 3, 31),
            new DateTime(2025, 1, 1), new DateTime(2025, 3, 31));

        Assert.Equal("USD", result.Current.FunctionalCurrency);
        Assert.Equal(100m, result.Current.Revenue);
        Assert.Equal(40m, result.Current.Expenses);
        Assert.Equal(60m, result.Current.NetResult);
        Assert.Equal(80m, result.Comparative.Revenue);
        Assert.Equal(30m, result.Comparative.Expenses);
        Assert.Equal(50m, result.Comparative.NetResult);
        Assert.Equal(20m, result.RevenueMovement);
        Assert.Equal(10m, result.ExpenseMovement);
        Assert.Equal(10m, result.NetResultMovement);
        Assert.Equal(60m, result.Current.NetMarginPercent);
        Assert.Equal(62.5m, result.Comparative.NetMarginPercent);
        Assert.Equal(25m, result.RevenueMovementPercent);
        Assert.Equal(33.33m, result.ExpenseMovementPercent);
        Assert.Equal(20m, result.NetResultMovementPercent);
        Assert.Equal(1, result.Current.PostedJournalCount);
        Assert.Equal(1, result.Comparative.PostedJournalCount);
        Assert.Equal(3, result.Current.MonthlyTrend.Count);
        Assert.Equal(new ManagementPerformanceMonth(2026, 1, 100m, 40m, 60m), result.Current.MonthlyTrend[0]);
        Assert.Equal(new ManagementPerformanceMonth(2026, 2, 0m, 0m, 0m), result.Current.MonthlyTrend[1]);
        Assert.Equal(new ManagementPerformanceMonth(2026, 3, 0m, 0m, 0m), result.Current.MonthlyTrend[2]);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.GetManagementPerformanceAsync(
            otherCompanyId,
            new DateTime(2026, 1, 1), new DateTime(2026, 3, 31),
            new DateTime(2025, 1, 1), new DateTime(2025, 3, 31)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.GetManagementPerformanceAsync(
            outsideCompanyId,
            new DateTime(2026, 1, 1), new DateTime(2026, 3, 31),
            new DateTime(2025, 1, 1), new DateTime(2025, 3, 31)));
        var unequalLengthComparison = await service.GetManagementPerformanceAsync(
            companyId,
            new DateTime(2026, 1, 1), new DateTime(2026, 3, 31),
            new DateTime(2025, 1, 1), new DateTime(2025, 3, 30));
        Assert.Equal(80m, unequalLengthComparison.Comparative.Revenue);
        await Assert.ThrowsAsync<ArgumentException>(() => service.GetManagementPerformanceAsync(
            companyId,
            new DateTime(2026, 3, 31), new DateTime(2026, 1, 1),
            new DateTime(2025, 1, 1), new DateTime(2025, 3, 31)));
    }

}
