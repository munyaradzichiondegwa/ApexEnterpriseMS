using ApexERP.Domain.Common;
using ApexERP.Application.Services;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class CompanyAccountingConfigurationGuardIntegrationTests
{
    [PostgresFact]
    public async Task Functional_currency_change_is_blocked_by_currency_denominated_control_register_without_journals()
    {
        await using var db = await TestDb.CreateAsync();
        var configuredCompanyId = Guid.NewGuid();
        var emptyCompanyId = Guid.NewGuid();
        var budgetedProjectCompanyId = Guid.NewGuid();
        var zeroBudgetProjectCompanyId = Guid.NewGuid();
        var inventoryCostCompanyId = Guid.NewGuid();
        var glBalanceCompanyId = Guid.NewGuid();
        var timesheetCompanyId = Guid.NewGuid();
        var tenderBidCompanyId = Guid.NewGuid();
        var timesheetEmployeeId = Guid.NewGuid();
        var timesheetProjectId = Guid.NewGuid();
        var tenderNoticeId = Guid.NewGuid();
        var tenderVendorId = Guid.NewGuid();
        var inventoryAssetAccountId = Guid.NewGuid();
        var inventoryCogsAccountId = Guid.NewGuid();
        var openingBalanceAccountId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.AddRange(
                new Company
                {
                    Id = configuredCompanyId,
                    Name = "Materiality register company",
                    FunctionalCurrency = "USD",
                    BaseCurrency = "USD",
                    IsActive = true
                },
                new Company
                {
                    Id = emptyCompanyId,
                    Name = "Empty currency company",
                    FunctionalCurrency = "USD",
                    BaseCurrency = "USD",
                    IsActive = true
                },
                new Company
                {
                    Id = budgetedProjectCompanyId,
                    Name = "Budgeted project company",
                    FunctionalCurrency = "USD",
                    BaseCurrency = "USD",
                    IsActive = true
                },
                new Company
                {
                    Id = zeroBudgetProjectCompanyId,
                    Name = "Zero-budget project company",
                    FunctionalCurrency = "USD",
                    BaseCurrency = "USD",
                    IsActive = true
                },
                new Company
                {
                    Id = inventoryCostCompanyId,
                    Name = "Inventory master cost company",
                    FunctionalCurrency = "USD",
                    BaseCurrency = "USD",
                    IsActive = true
                },
                new Company
                {
                    Id = glBalanceCompanyId,
                    Name = "Unjournaled opening balance company",
                    FunctionalCurrency = "USD",
                    BaseCurrency = "USD",
                    IsActive = true
                },
                new Company
                {
                    Id = timesheetCompanyId,
                    Name = "Project bill-rate company",
                    FunctionalCurrency = "USD",
                    BaseCurrency = "USD",
                    IsActive = true
                },
                new Company
                {
                    Id = tenderBidCompanyId,
                    Name = "Tender bid price company",
                    FunctionalCurrency = "USD",
                    BaseCurrency = "USD",
                    IsActive = true
                });
            seed.MaterialityConfigurations.Add(new MaterialityConfiguration
            {
                CompanyId = configuredCompanyId,
                Version = 1,
                Currency = "USD",
                MediumThreshold = 1000m,
                HighThreshold = 10000m,
                CriticalThreshold = 100000m,
                EffectiveFrom = new DateTime(2026, 1, 1),
                IsActive = true
            });
            seed.Projects.AddRange(
                new Project
                {
                    CompanyId = budgetedProjectCompanyId, ProjectNo = "CFG-BUDGETED",
                    Name = "Budgeted project", StartDate = new DateTime(2026, 1, 1),
                    Budget = 1000m, Status = ProjectStatus.Active
                },
                new Project
                {
                    CompanyId = zeroBudgetProjectCompanyId, ProjectNo = "CFG-ZERO",
                    Name = "Zero-budget project", StartDate = new DateTime(2026, 1, 1),
                    Budget = 0m, Status = ProjectStatus.Active
                });
            seed.GlAccounts.AddRange(
                new GlAccount
                {
                    Id = inventoryAssetAccountId,
                    CompanyId = inventoryCostCompanyId,
                    Code = "1200",
                    Name = "Inventory asset",
                    Type = GlAccountType.Asset,
                    IsActive = true,
                    IsPostable = true
                },
                new GlAccount
                {
                    Id = inventoryCogsAccountId,
                    CompanyId = inventoryCostCompanyId,
                    Code = "5100",
                    Name = "Cost of sales",
                    Type = GlAccountType.Expense,
                    IsActive = true,
                    IsPostable = true
                },
                new GlAccount
                {
                    Id = openingBalanceAccountId,
                    CompanyId = glBalanceCompanyId,
                    Code = "3000",
                    Name = "Opening balance equity",
                    Type = GlAccountType.Equity,
                    Currency = "USD",
                    CurrentBalance = 500m,
                    IsActive = true,
                    IsPostable = true
                });
            seed.InventoryItems.Add(new InventoryItem
            {
                CompanyId = inventoryCostCompanyId,
                Sku = "CFG-INV-001",
                Name = "Inventory item with master cost",
                AssetAccountId = inventoryAssetAccountId,
                CogsAccountId = inventoryCogsAccountId,
                AverageCost = 25m,
                StandardSalesPrice = 40m
            });
            seed.Employees.Add(new Employee
            {
                Id = timesheetEmployeeId, CompanyId = timesheetCompanyId,
                EmployeeNo = "CFG-TS-001", FirstName = "Project", LastName = "Resource",
                StartDate = new DateTime(2026, 1, 1), BasicSalary = 1000m, Currency = "USD"
            });
            seed.Projects.Add(new Project
            {
                Id = timesheetProjectId, CompanyId = timesheetCompanyId,
                ProjectNo = "CFG-TS-001", Name = "Zero-budget billable project",
                ManagerId = Guid.NewGuid(), StartDate = new DateTime(2026, 1, 1),
                Budget = 0m, Status = ProjectStatus.Active
            });
            seed.Timesheets.Add(new Timesheet
            {
                CompanyId = timesheetCompanyId, EmployeeId = timesheetEmployeeId,
                ProjectId = timesheetProjectId, Date = new DateTime(2026, 12, 1),
                Hours = 4m, BillRate = 75m, IsApproved = false
            });
            seed.Vendors.Add(new Vendor
            {
                Id = tenderVendorId, CompanyId = tenderBidCompanyId, Code = "CFG-TENDER-VENDOR",
                Name = "Tender vendor", Currency = "USD"
            });
            seed.TenderNotices.Add(new TenderNotice
            {
                Id = tenderNoticeId, CompanyId = tenderBidCompanyId,
                TenderNo = "CFG-TENDER-001", Title = "Currency basis test tender",
                SubmissionDeadline = new DateTime(2026, 12, 31), Status = TenderStatus.Open
            });
            seed.TenderBids.Add(new TenderBid
            {
                CompanyId = tenderBidCompanyId, TenderNoticeId = tenderNoticeId,
                VendorId = tenderVendorId, PriceAmount = 25000m
            });

            await seed.SaveChangesAsync();
        }

        await using var verify = db.NewContext(null);
        Assert.Empty(await verify.JournalEntries.IgnoreQueryFilters()
            .Where(x => x.CompanyId == configuredCompanyId).ToListAsync());

        Assert.True(await CompanyAccountingConfigurationGuard.HasCurrencySensitiveActivityAsync(
            verify, configuredCompanyId));
        Assert.True(await CompanyAccountingConfigurationGuard.HasCurrencySensitiveActivityAsync(
            verify, budgetedProjectCompanyId));
        Assert.False(await CompanyAccountingConfigurationGuard.HasCurrencySensitiveActivityAsync(
            verify, zeroBudgetProjectCompanyId));
        Assert.True(await CompanyAccountingConfigurationGuard.HasCurrencySensitiveActivityAsync(
            verify, inventoryCostCompanyId));
        Assert.True(await CompanyAccountingConfigurationGuard.HasCurrencySensitiveActivityAsync(
            verify, glBalanceCompanyId));
        Assert.True(await CompanyAccountingConfigurationGuard.HasCurrencySensitiveActivityAsync(
            verify, timesheetCompanyId));
        Assert.True(await CompanyAccountingConfigurationGuard.HasCurrencySensitiveActivityAsync(
            verify, tenderBidCompanyId));
        Assert.False(await CompanyAccountingConfigurationGuard.HasCurrencySensitiveActivityAsync(
            verify, emptyCompanyId));
    }
}
