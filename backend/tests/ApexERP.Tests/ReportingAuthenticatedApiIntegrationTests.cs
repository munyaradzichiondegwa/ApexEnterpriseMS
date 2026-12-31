using System.IO.Compression;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace ApexERP.Tests;

[Collection("Authenticated API host")]
public sealed class ReportingAuthenticatedApiIntegrationTests
{
    private const string JwtSecret = "ci-only-reporting-api-test-signing-key-0123456789-abcdef";
    private const string JwtIssuer = "ApexERP.Tests";

    private sealed class ReportingApiFactory(string connectionString) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Development");
            builder.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:Default"] = connectionString,
                    ["Jwt:Secret"] = JwtSecret,
                    ["Jwt:Issuer"] = JwtIssuer,
                    ["Frontend:Origin"] = "http://localhost:3000",
                    ["Database:ApplyMigrationsOnStartup"] = "false",
                    ["Security:RowLevelSecurity:Enabled"] = "false",
                    ["Jobs:Enabled"] = "false"
                }));
            builder.ConfigureTestServices(services => services.RemoveAll<IHostedService>());
        }
    }

    [PostgresFact]
    public async Task Authenticated_group_and_management_reporting_APIs_return_translated_statements_and_enforce_tenant_and_permission_boundaries()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var outsideTenantId = Guid.NewGuid();
        var planId = Guid.NewGuid();
        var parentId = Guid.NewGuid();
        var subsidiaryId = Guid.NewGuid();
        var outsideCompanyId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var issuanceReviewerId = Guid.NewGuid();
        var issuanceApproverId = Guid.NewGuid();
        var issuancePublisherId = Guid.NewGuid();
        var policyPreparerId = Guid.NewGuid();
        var policyReviewerId = Guid.NewGuid();
        var policyApproverId = Guid.NewGuid();
        var policyPublisherId = Guid.NewGuid();
        var readOnlyUserId = Guid.NewGuid();
        var groupReaderUserId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var readOnlyRoleId = Guid.NewGuid();
        var groupReaderRoleId = Guid.NewGuid();
        var parentPeriod2025 = Guid.NewGuid();
        var parentPeriod2026 = Guid.NewGuid();
        var parentPeriod2026February = Guid.NewGuid();
        var subsidiaryPeriod2025 = Guid.NewGuid();
        var subsidiaryPeriod2026 = Guid.NewGuid();
        var parentCashId = Guid.NewGuid();
        var parentEquityId = Guid.NewGuid();
        var parentRevenueId = Guid.NewGuid();
        var parentProjectExpenseId = Guid.NewGuid();
        var parentProjectId = Guid.NewGuid();
        var parentGrantId = Guid.NewGuid();
        var parentDonorId = Guid.NewGuid();
        var parentFundCentreId = Guid.NewGuid();
        var subsidiaryCashId = Guid.NewGuid();
        var subsidiaryNonCashAssetSameCodeId = Guid.NewGuid();
        var subsidiaryEquityId = Guid.NewGuid();
        var subsidiaryRevenueId = Guid.NewGuid();
        var parentIntercompanyReceivableId = Guid.NewGuid();
        var subsidiaryIntercompanyPayableId = Guid.NewGuid();
        var parentDividendPayableId = Guid.NewGuid();
        var subsidiaryDividendPayableId = Guid.NewGuid();
        var subsidiaryShareCapitalId = Guid.NewGuid();
        var subsidiaryShareSubscriptionReceivableId = Guid.NewGuid();
        var unclassifiedDividendId = Guid.NewGuid();
        var avcoInventoryItemId = Guid.NewGuid();
        var fifoInventoryItemId = Guid.NewGuid();
        var subsidiaryAssetCategoryId = Guid.NewGuid();
        var subsidiaryPpeAssetId = Guid.NewGuid();
        var subsidiaryPpeAccumulatedDepreciationId = Guid.NewGuid();
        var subsidiaryDepreciationExpenseId = Guid.NewGuid();
        var subsidiaryRevaluationReserveId = Guid.NewGuid();
        var subsidiaryFixedAssetId = Guid.NewGuid();
        var subsidiaryCustomerId = Guid.NewGuid();
        var subsidiarySupplierId = Guid.NewGuid();
        var unpostedArInvoiceId = Guid.NewGuid();
        var unpostedApInvoiceId = Guid.NewGuid();
        var unpostedArReceiptId = Guid.NewGuid();
        var unpostedApPaymentId = Guid.NewGuid();

        const string permissions = """["gl.journals.reverse","group.consolidation.read","reports.financial.read","reports.export","equity.dividends.manage","ap.invoices.post","reports.issuance.review","reports.issuance.approve","reports.issuance.publish","reports.accounting-policies.manage","reports.accounting-policies.review","reports.accounting-policies.approve","reports.accounting-policies.publish"]""";
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.AddRange(
                new CustomerOrganisation { Id = tenantId, Name = "Reporting API tenant A", IsActive = true },
                new CustomerOrganisation { Id = outsideTenantId, Name = "Reporting API tenant B", IsActive = true });
            seed.Companies.AddRange(
                new Company { Id = parentId, TenantId = tenantId, Name = "Reporting Parent", BaseCurrency = "USD", FunctionalCurrency = "USD", IsPublicSectorEntity = true, IsActive = true },
                new Company { Id = subsidiaryId, TenantId = tenantId, Name = "Reporting EUR Subsidiary", BaseCurrency = "EUR", FunctionalCurrency = "EUR", ParentCompanyId = parentId, OwnershipPercentage = 80m, IsActive = true },
                new Company { Id = outsideCompanyId, TenantId = outsideTenantId, Name = "Outside Reporting Company", BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true });
            seed.SubscriptionPlans.Add(new SubscriptionPlan
            {
                Id = planId, Code = "REPORTING-API-CI", Name = "Reporting API CI",
                MaxSeats = 100, MaxCompanies = 10, ModuleCodesJson = """["*"]""",
                Currency = "USD", IsPubliclyAvailable = true, IsActive = true
            });
            seed.TenantSubscriptions.Add(new TenantSubscription
            {
                TenantId = tenantId, PlanId = planId, Status = "Active",
                StartsAt = DateTime.UtcNow.AddDays(-1), CurrentPeriodEndsAt = DateTime.UtcNow.AddDays(30),
                SeatOverride = 100, CompanyOverride = 10
            });
            seed.Roles.AddRange(
                new Role { Id = roleId, CompanyId = parentId, Name = "Reporting Reviewer", PermissionsJson = permissions },
                new Role { Id = readOnlyRoleId, CompanyId = parentId, Name = "Financial Report Reader", PermissionsJson = """["reports.financial.read"]""" },
                new Role { Id = groupReaderRoleId, CompanyId = parentId, Name = "Group Reader", PermissionsJson = """["group.consolidation.read"]""" });
            seed.Users.AddRange(
                new User { Id = userId, CompanyId = parentId, Email = "reporting-api@example.test", PasswordHash = "not-used-by-this-API-test", FirstName = "Reporting", LastName = "Reviewer", RoleId = roleId, IsActive = true },
                new User { Id = issuanceReviewerId, CompanyId = parentId, Email = "group-reviewer@example.test", PasswordHash = "not-used-by-this-API-test", FirstName = "Group", LastName = "Reviewer", RoleId = roleId, IsActive = true },
                new User { Id = issuanceApproverId, CompanyId = parentId, Email = "group-approver@example.test", PasswordHash = "not-used-by-this-API-test", FirstName = "Group", LastName = "Approver", RoleId = roleId, IsActive = true },
                new User { Id = issuancePublisherId, CompanyId = parentId, Email = "group-publisher@example.test", PasswordHash = "not-used-by-this-API-test", FirstName = "Group", LastName = "Publisher", RoleId = roleId, IsActive = true },
                new User { Id = policyPreparerId, CompanyId = parentId, Email = "policy-preparer@example.test", PasswordHash = "not-used-by-this-API-test", FirstName = "Policy", LastName = "Preparer", RoleId = roleId, IsActive = true },
                new User { Id = policyReviewerId, CompanyId = parentId, Email = "policy-reviewer@example.test", PasswordHash = "not-used-by-this-API-test", FirstName = "Policy", LastName = "Reviewer", RoleId = roleId, IsActive = true },
                new User { Id = policyApproverId, CompanyId = parentId, Email = "policy-approver@example.test", PasswordHash = "not-used-by-this-API-test", FirstName = "Policy", LastName = "Approver", RoleId = roleId, IsActive = true },
                new User { Id = policyPublisherId, CompanyId = parentId, Email = "policy-publisher@example.test", PasswordHash = "not-used-by-this-API-test", FirstName = "Policy", LastName = "Publisher", RoleId = roleId, IsActive = true },
                new User { Id = readOnlyUserId, CompanyId = parentId, Email = "financial-reader@example.test", PasswordHash = "not-used-by-this-API-test", FirstName = "Financial", LastName = "Reader", RoleId = readOnlyRoleId, IsActive = true },
                new User { Id = groupReaderUserId, CompanyId = parentId, Email = "group-reader@example.test", PasswordHash = "not-used-by-this-API-test", FirstName = "Group", LastName = "Reader", RoleId = groupReaderRoleId, IsActive = true });
            seed.AccountingPeriods.AddRange(
                new AccountingPeriod { Id = parentPeriod2025, CompanyId = parentId, Year = 2025, PeriodNo = 1,
                    StartDate = new DateTime(2025, 1, 1), EndDate = new DateTime(2025, 1, 31), Status = PeriodStatus.Closed },
                new AccountingPeriod { Id = parentPeriod2026, CompanyId = parentId, Year = 2026, PeriodNo = 1,
                    StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 1, 31), Status = PeriodStatus.Closed },
                new AccountingPeriod { Id = parentPeriod2026February, CompanyId = parentId, Year = 2026, PeriodNo = 2,
                    StartDate = new DateTime(2026, 2, 1), EndDate = new DateTime(2026, 2, 28), Status = PeriodStatus.Open },
                new AccountingPeriod { Id = subsidiaryPeriod2025, CompanyId = subsidiaryId, Year = 2025, PeriodNo = 1,
                    StartDate = new DateTime(2025, 1, 1), EndDate = new DateTime(2025, 1, 31), Status = PeriodStatus.Closed },
                new AccountingPeriod { Id = subsidiaryPeriod2026, CompanyId = subsidiaryId, Year = 2026, PeriodNo = 1,
                    StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 1, 31), Status = PeriodStatus.Closed });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = parentCashId, CompanyId = parentId, Code = "1000", Name = "Parent cash", Type = GlAccountType.Asset, Currency = "USD", CashFlowCategory = CashFlowCategory.CashAndCashEquivalents },
                new GlAccount { Id = parentEquityId, CompanyId = parentId, Code = "3000", Name = "Parent capital", Type = GlAccountType.Equity, Currency = "USD" },
                new GlAccount { Id = parentRevenueId, CompanyId = parentId, Code = "4000", Name = "Parent revenue", Type = GlAccountType.Income, Currency = "USD", CashFlowCategory = CashFlowCategory.Operating },
                new GlAccount { Id = parentProjectExpenseId, CompanyId = parentId, Code = "6200", Name = "Project and grant expenditure", Type = GlAccountType.Expense, Currency = "USD", CashFlowCategory = CashFlowCategory.Operating },
                new GlAccount { Id = subsidiaryCashId, CompanyId = subsidiaryId, Code = "1001", Name = "Subsidiary cash", Type = GlAccountType.Asset, Currency = "EUR", CashFlowCategory = CashFlowCategory.CashAndCashEquivalents },
                new GlAccount { Id = subsidiaryNonCashAssetSameCodeId, CompanyId = subsidiaryId, Code = "1000", Name = "Subsidiary non-cash receivable sharing parent cash code", Type = GlAccountType.Asset, Currency = "EUR" },
                new GlAccount { Id = subsidiaryEquityId, CompanyId = subsidiaryId, Code = "3000", Name = "Subsidiary capital", Type = GlAccountType.Equity, Currency = "EUR" },
                new GlAccount { Id = subsidiaryRevenueId, CompanyId = subsidiaryId, Code = "4000", Name = "Subsidiary revenue", Type = GlAccountType.Income, Currency = "EUR", CashFlowCategory = CashFlowCategory.Operating },
                new GlAccount { Id = parentDividendPayableId, CompanyId = parentId, Code = "2400", Name = "Parent dividends payable", Type = GlAccountType.Liability, Currency = "USD" },
                new GlAccount { Id = subsidiaryDividendPayableId, CompanyId = subsidiaryId, Code = "2600", Name = "Subsidiary dividends payable", Type = GlAccountType.Liability, Currency = "EUR" },
                new GlAccount { Id = subsidiaryShareCapitalId, CompanyId = subsidiaryId, Code = "3100", Name = "Subsidiary Share Capital", Type = GlAccountType.Equity, Currency = "EUR" },
                new GlAccount { Id = subsidiaryShareSubscriptionReceivableId, CompanyId = subsidiaryId, Code = "1700", Name = "Share subscription receivable", Type = GlAccountType.Asset, Currency = "EUR" },
                new GlAccount { Id = subsidiaryPpeAssetId, CompanyId = subsidiaryId, Code = "1600", Name = "Property plant and equipment", Type = GlAccountType.Asset, Currency = "EUR" },
                new GlAccount { Id = subsidiaryPpeAccumulatedDepreciationId, CompanyId = subsidiaryId, Code = "1601", Name = "Accumulated depreciation", Type = GlAccountType.Asset, Currency = "EUR" },
                new GlAccount { Id = subsidiaryDepreciationExpenseId, CompanyId = subsidiaryId, Code = "5100", Name = "Depreciation expense", Type = GlAccountType.Expense, Currency = "EUR" },
                new GlAccount { Id = subsidiaryRevaluationReserveId, CompanyId = subsidiaryId, Code = "3200", Name = "Revaluation surplus reserve", Type = GlAccountType.Equity, Currency = "EUR" },
                new GlAccount { Id = parentIntercompanyReceivableId, CompanyId = parentId, Code = "1500", Name = "Due from group entity", Type = GlAccountType.Asset, Currency = "USD", CashFlowCategory = CashFlowCategory.Investing },
                new GlAccount { Id = subsidiaryIntercompanyPayableId, CompanyId = subsidiaryId, Code = "2500", Name = "Due to group entity", Type = GlAccountType.Liability, Currency = "EUR", CashFlowCategory = CashFlowCategory.Investing });
            seed.Customers.Add(new Customer
            {
                Id = parentDonorId, CompanyId = parentId, Code = "DONOR-REPORT-01",
                Name = "Reporting integration donor", Currency = "USD", IsActive = true
            });
            seed.Grants.Add(new Grant
            {
                Id = parentGrantId, CompanyId = parentId, GrantNo = "GR-REPORT-01",
                Title = "Management dashboard grant", DonorCustomerId = parentDonorId,
                AwardAmount = 1000m, Currency = "USD", StartDate = new DateTime(2026, 1, 1),
                EndDate = new DateTime(2026, 12, 31), IndirectCostRatePct = 0m,
                RestrictionsJson = "{}", EnforceRestriction = true, Status = GrantStatus.Active
            });
            seed.GrantBudgetLines.AddRange(
                new GrantBudgetLine { Id = Guid.NewGuid(), GrantId = parentGrantId, GlAccountId = parentProjectExpenseId, PeriodYear = 2026, PeriodMonth = 1, BudgetAmount = 100m },
                new GrantBudgetLine { Id = Guid.NewGuid(), GrantId = parentGrantId, GlAccountId = parentProjectExpenseId, PeriodYear = 2026, PeriodMonth = 2, BudgetAmount = 150m },
                new GrantBudgetLine { Id = Guid.NewGuid(), GrantId = parentGrantId, GlAccountId = parentProjectExpenseId, PeriodYear = 2026, PeriodMonth = 3, BudgetAmount = 150m });
            seed.FundCentres.Add(new FundCentre
            {
                Id = parentFundCentreId, CompanyId = parentId, Code = "VOTE-REPORT-01",
                Name = "Management dashboard vote", Level = FundCentreLevel.Vote,
                FinancialYear = 2026, AppropriationAmount = 200m
            });
            seed.PublicSectorBudgetAllocations.Add(new PublicSectorBudgetAllocation
            {
                CompanyId = parentId, FundCentreId = parentFundCentreId,
                GlAccountId = parentProjectExpenseId, FinancialYear = 2026,
                Amount = 200m, Status = PublicSectorBudgetAllocationStatus.Approved,
                ApprovedBy = userId, ApprovedAt = new DateTime(2026, 1, 1)
            });
            seed.Projects.Add(new Project
            {
                Id = parentProjectId, CompanyId = parentId, ProjectNo = "PRJ-REPORT-01",
                Name = "Management dashboard project", ManagerId = userId,
                StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 1, 31),
                Budget = 500m, Status = ProjectStatus.Completed
            });
            var projectGrantActual = new JournalEntry
            {
                CompanyId = parentId, EntryNo = "P-2026-GRANT-PROJECT-ACTUAL",
                Description = "Tagged project and grant actual for dashboard acceptance",
                EntryDate = new DateTime(2026, 1, 15), PeriodId = parentPeriod2026,
                Source = JournalSource.Manual, Status = JournalStatus.Posted
            };
            seed.JournalEntries.Add(projectGrantActual);
            seed.JournalLines.AddRange(
                new JournalLine
                {
                    JournalEntryId = projectGrantActual.Id, GlAccountId = parentProjectExpenseId,
                    Debit = 50m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 50m,
                    ProjectId = parentProjectId, GrantId = parentGrantId,
                    FundCentreId = parentFundCentreId
                },
                new JournalLine
                {
                    JournalEntryId = projectGrantActual.Id, GlAccountId = parentCashId,
                    Credit = 50m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 50m
                });

            // Management-dashboard scenario analysis uses the three completed months
            // preceding its January 2026 as-of date. Keep a small, independently posted
            // income/expense baseline in Q4 2025; January 2026 reporting actuals remain
            // isolated from this forecast baseline.
            var scenarioBaseline = new JournalEntry
            {
                CompanyId = parentId, EntryNo = "P-2025-Q4-SCENARIO-BASELINE",
                Description = "Completed-month management scenario baseline",
                EntryDate = new DateTime(2025, 12, 15), PeriodId = parentPeriod2025,
                Source = JournalSource.Manual, Status = JournalStatus.Posted
            };
            seed.JournalEntries.Add(scenarioBaseline);
            seed.JournalLines.AddRange(
                new JournalLine
                {
                    JournalEntryId = scenarioBaseline.Id, GlAccountId = parentCashId,
                    Debit = 20m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 20m
                },
                new JournalLine
                {
                    JournalEntryId = scenarioBaseline.Id, GlAccountId = parentRevenueId,
                    Credit = 20m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 20m
                },
                new JournalLine
                {
                    JournalEntryId = scenarioBaseline.Id, GlAccountId = parentProjectExpenseId,
                    Debit = 20m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 20m,
                    ProjectId = parentProjectId, GrantId = parentGrantId, FundCentreId = parentFundCentreId
                },
                new JournalLine
                {
                    JournalEntryId = scenarioBaseline.Id, GlAccountId = parentCashId,
                    Credit = 20m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 20m
                });

            seed.AssetCategories.Add(new AssetCategory
            {
                Id = subsidiaryAssetCategoryId, CompanyId = subsidiaryId, Name = "Equipment",
                DefaultMethod = DepreciationMethod.StraightLine, DefaultUsefulLifeMonths = 60,
                AssetAccountId = subsidiaryPpeAssetId,
                DepreciationExpenseAccountId = subsidiaryDepreciationExpenseId,
                AccumulatedDepreciationAccountId = subsidiaryPpeAccumulatedDepreciationId,
                RevaluationSurplusEquityAccountId = subsidiaryRevaluationReserveId
            });
            seed.FixedAssets.Add(new FixedAsset
            {
                Id = subsidiaryFixedAssetId, CompanyId = subsidiaryId, AssetNo = "FA-REPORT-001",
                Name = "EUR reporting equipment", CategoryId = subsidiaryAssetCategoryId,
                AcquisitionDate = new DateTime(2026, 1, 8), AcquisitionCost = 100m,
                DepreciationMethod = DepreciationMethod.StraightLine, UsefulLifeMonths = 60,
                ResidualValue = 0m, AccumulatedDepreciation = 10m, CumulativeRevaluationSurplus = 20m, CurrentNbv = 110m,
                Status = AssetStatus.Active
            });
            seed.InventoryItems.AddRange(
                new InventoryItem
                {
                    Id = avcoInventoryItemId, CompanyId = subsidiaryId, Sku = "AVCO-NOTE-01",
                    Name = "AVCO note stock", ValuationMethod = ValuationMethod.AVCO,
                    AssetAccountId = subsidiaryNonCashAssetSameCodeId, CogsAccountId = subsidiaryRevenueId,
                    QuantityOnHand = 15m, AverageCost = 8m, IsActive = true
                },
                new InventoryItem
                {
                    Id = fifoInventoryItemId, CompanyId = subsidiaryId, Sku = "FIFO-NOTE-01",
                    Name = "FIFO note stock", ValuationMethod = ValuationMethod.FIFO,
                    AssetAccountId = subsidiaryNonCashAssetSameCodeId, CogsAccountId = subsidiaryRevenueId,
                    QuantityOnHand = 8m, AverageCost = 5m, IsActive = true
                });
            seed.InventoryMovements.AddRange(
                new InventoryMovement
                {
                    CompanyId = subsidiaryId, InventoryItemId = avcoInventoryItemId,
                    MovementDate = new DateTime(2026, 1, 10), MovementType = MovementType.GRN,
                    Quantity = 20m, UnitCost = 8m, Reference = "AVCO opening receipt"
                },
                new InventoryMovement
                {
                    CompanyId = subsidiaryId, InventoryItemId = avcoInventoryItemId,
                    MovementDate = new DateTime(2026, 1, 20), MovementType = MovementType.Sale,
                    Quantity = -5m, UnitCost = 8m, Reference = "AVCO issue"
                },
                new InventoryMovement
                {
                    CompanyId = subsidiaryId, InventoryItemId = fifoInventoryItemId,
                    MovementDate = new DateTime(2026, 1, 5), MovementType = MovementType.GRN,
                    Quantity = 10m, UnitCost = 5m, Reference = "FIFO opening receipt"
                },
                new InventoryMovement
                {
                    CompanyId = subsidiaryId, InventoryItemId = fifoInventoryItemId,
                    MovementDate = new DateTime(2026, 1, 25), MovementType = MovementType.Sale,
                    Quantity = -2m, UnitCost = 5m, Reference = "FIFO issue"
                });
            seed.ExchangeRates.AddRange(
                new ExchangeRate
                {
                    CompanyId = subsidiaryId, FromCurrency = "EUR", ToCurrency = "USD",
                    RateDate = new DateTime(2024, 12, 31), Rate = 1.4m,
                    RateSource = "Authenticated API comparative rate", SourceReference = "API/FX/2024-12-31",
                    ApprovedBy = Guid.NewGuid(), ApprovedAt = new DateTime(2024, 12, 31, 12, 0, 0, DateTimeKind.Utc)
                },
                new ExchangeRate
                {
                    CompanyId = subsidiaryId, FromCurrency = "EUR", ToCurrency = "USD",
                    RateDate = new DateTime(2025, 1, 1), Rate = 1.2m,
                    RateSource = "Authenticated API comparative rate", SourceReference = "API/FX/2025-01-01",
                    ApprovedBy = Guid.NewGuid(), ApprovedAt = new DateTime(2025, 1, 1, 12, 0, 0, DateTimeKind.Utc)
                },
                new ExchangeRate
                {
                    CompanyId = subsidiaryId, FromCurrency = "EUR", ToCurrency = "USD",
                    RateDate = new DateTime(2026, 1, 1), Rate = 1.5m,
                    RateSource = "Authenticated API test rate", SourceReference = "API/FX/2026-01-01",
                    ApprovedBy = Guid.NewGuid(), ApprovedAt = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc)
                });

            Guid AddJournal(Guid companyId, Guid periodId, string number, DateTime date,
                Guid debitAccountId, decimal debit, Guid creditAccountId, decimal credit)
            {
                var journal = new JournalEntry
                {
                    CompanyId = companyId, EntryNo = number, Description = number,
                    EntryDate = date, PeriodId = periodId, Source = JournalSource.Manual,
                    Status = JournalStatus.Posted
                };
                seed.JournalEntries.Add(journal);
                seed.JournalLines.AddRange(
                    new JournalLine { JournalEntryId = journal.Id, GlAccountId = debitAccountId,
                        Debit = debit, Credit = 0m, Currency = companyId == subsidiaryId ? "EUR" : "USD",
                        ExchangeRate = 1m, BaseDebit = debit, BaseCredit = 0m },
                    new JournalLine { JournalEntryId = journal.Id, GlAccountId = creditAccountId,
                        Debit = 0m, Credit = credit, Currency = companyId == subsidiaryId ? "EUR" : "USD",
                        ExchangeRate = 1m, BaseDebit = 0m, BaseCredit = credit });
                return journal.Id;
            }

            AddJournal(parentId, parentPeriod2025, "P-2025-SALE", new DateTime(2025, 1, 15),
                parentCashId, 10m, parentRevenueId, 10m);
            AddJournal(subsidiaryId, subsidiaryPeriod2025, "S-2025-SALE", new DateTime(2025, 1, 15),
                subsidiaryCashId, 25m, subsidiaryRevenueId, 25m);
            AddJournal(parentId, parentPeriod2026, "P-2026-OPEN", new DateTime(2026, 1, 1),
                parentCashId, 100m, parentEquityId, 100m);
            AddJournal(parentId, parentPeriod2026, "P-2026-SALE", new DateTime(2026, 1, 15),
                parentCashId, 20m, parentRevenueId, 20m);
            AddJournal(subsidiaryId, subsidiaryPeriod2026, "S-2026-OPEN", new DateTime(2026, 1, 1),
                subsidiaryCashId, 100m, subsidiaryEquityId, 100m);
            AddJournal(subsidiaryId, subsidiaryPeriod2026, "S-2026-SALE", new DateTime(2026, 1, 15),
                subsidiaryCashId, 50m, subsidiaryRevenueId, 50m);
            // The same chart code is reused for a non-cash receivable. It must not be counted
            // as cash merely because the parent/subsidiary cash accounts share that code.
            AddJournal(subsidiaryId, subsidiaryPeriod2026, "S-2026-NONCASH-ASSET", new DateTime(2026, 1, 22),
                subsidiaryNonCashAssetSameCodeId, 25m, subsidiaryEquityId, 25m);

            // A dated non-cash share-capital transaction provides a historical-rate note test.
            AddJournal(subsidiaryId, subsidiaryPeriod2026, "S-2026-SHARE-CAPITAL", new DateTime(2026, 1, 12),
                subsidiaryShareSubscriptionReceivableId, 10m, subsidiaryShareCapitalId, 10m);
            AddJournal(subsidiaryId, subsidiaryPeriod2026, "S-2026-PPE-ACQUISITION", new DateTime(2026, 1, 8),
                subsidiaryPpeAssetId, 100m, subsidiaryEquityId, 100m);
            var ppeRevaluationJournal = AddJournal(subsidiaryId, subsidiaryPeriod2026, "S-2026-PPE-REVALUATION",
                new DateTime(2026, 1, 15), subsidiaryPpeAssetId, 20m, subsidiaryRevaluationReserveId, 20m);
            var ppeDepreciationJournal = AddJournal(subsidiaryId, subsidiaryPeriod2026, "S-2026-PPE-DEPRECIATION",
                new DateTime(2026, 1, 20), subsidiaryDepreciationExpenseId, 10m,
                subsidiaryPpeAccumulatedDepreciationId, 10m);
            seed.AssetRevaluations.Add(new AssetRevaluation
            {
                CompanyId = subsidiaryId, FixedAssetId = subsidiaryFixedAssetId,
                RevaluationDate = new DateTime(2026, 1, 15), NbvBeforeRevaluation = 100m,
                FairValue = 120m, SurplusAmount = 20m, JournalEntryId = ppeRevaluationJournal,
                ValuerName = "Acceptance-test valuer"
            });
            seed.DepreciationEntries.Add(new DepreciationEntry
            {
                CompanyId = subsidiaryId, FixedAssetId = subsidiaryFixedAssetId,
                PeriodDate = new DateTime(2026, 1, 20), Amount = 10m, NbvAfter = 110m,
                JournalEntryId = ppeDepreciationJournal
            });

            // Declared distributions are posted before recipient attribution is accepted.
            var parentDividendJournal = AddJournal(parentId, parentPeriod2026, "P-2026-DIVIDEND",
                new DateTime(2026, 1, 18), parentEquityId, 5m, parentDividendPayableId, 5m);
            var nciDividendJournal = AddJournal(subsidiaryId, subsidiaryPeriod2026, "S-2026-NCI-DIVIDEND",
                new DateTime(2026, 1, 19), subsidiaryEquityId, 4m, subsidiaryDividendPayableId, 4m);
            var unmatchedIntraGroupDividendJournal = AddJournal(subsidiaryId, subsidiaryPeriod2026,
                "S-2026-UNMATCHED-INTRAGROUP-DIVIDEND", new DateTime(2026, 1, 21),
                subsidiaryEquityId, 2m, subsidiaryDividendPayableId, 2m);
            seed.DividendDeclarations.AddRange(
                new DividendDeclaration
                {
                    CompanyId = parentId, DeclarationDate = new DateTime(2026, 1, 18),
                    Amount = 5m, Currency = "USD", DeclarationJournalEntryId = parentDividendJournal,
                    RecipientClassification = DividendRecipientClassification.ParentOwners
                },
                new DividendDeclaration
                {
                    CompanyId = subsidiaryId, DeclarationDate = new DateTime(2026, 1, 19),
                    Amount = 4m, Currency = "EUR", DeclarationJournalEntryId = nciDividendJournal,
                    RecipientClassification = DividendRecipientClassification.NonControllingInterests
                },
                new DividendDeclaration
                {
                    CompanyId = subsidiaryId, DeclarationDate = new DateTime(2026, 1, 21),
                    Amount = 2m, Currency = "EUR", DeclarationJournalEntryId = unmatchedIntraGroupDividendJournal,
                    RecipientClassification = DividendRecipientClassification.IntraGroupCompany,
                    RecipientCompanyId = parentId
                },
                new DividendDeclaration
                {
                    Id = unclassifiedDividendId, CompanyId = parentId,
                    DeclarationDate = new DateTime(2026, 1, 25), Amount = 1m, Currency = "USD"
                });

            // A parent-to-subsidiary settlement is represented by linked, opposite cash journals.
            // EUR 10 translated at the 1.5 transaction-date rate offsets USD 15 exactly.
            var sourceSettlement = AddJournal(parentId, parentPeriod2026, "P-2026-IC-CASH",
                new DateTime(2026, 1, 20), parentIntercompanyReceivableId, 15m, parentCashId, 15m);
            var mirrorSettlement = AddJournal(subsidiaryId, subsidiaryPeriod2026, "S-2026-IC-CASH",
                new DateTime(2026, 1, 20), subsidiaryCashId, 10m, subsidiaryIntercompanyPayableId, 10m);
            var settlementBatchId = Guid.NewGuid();
            seed.IntercompanyTransactions.Add(new IntercompanyTransaction
            {
                CompanyId = parentId,
                FromCompanyId = parentId, ToCompanyId = subsidiaryId,
                TransactionDate = new DateTime(2026, 1, 20),
                Description = "Matched group cash settlement", Amount = 15m, Currency = "USD",
                Status = IntercompanyStatus.Matched, NettingBatchId = settlementBatchId,
                SourceJournalEntryId = sourceSettlement, MirrorJournalEntryId = mirrorSettlement
            });
            // The same settlement is also traceable through the netting batch. Consolidation must
            // recognise the identical journal pair and eliminate it once without a false duplicate.
            seed.NettingBatches.Add(new NettingBatch
            {
                Id = settlementBatchId, CompanyId = parentId,
                CompanyAId = parentId, CompanyBId = subsidiaryId,
                BatchDate = new DateTime(2026, 1, 20), NetAmount = 15m, PayerCompanyId = parentId,
                SettlementJournalEntryIdPayer = sourceSettlement,
                SettlementJournalEntryIdPayee = mirrorSettlement
            });

            // A cost-centre assignment without an operating-segment mapping must be visible as
            // an incomplete group note, not silently omitted by an inner join.
            var unmappedSegmentCostCentreId = Guid.NewGuid();
            seed.CostCentres.Add(new CostCentre
            {
                Id = unmappedSegmentCostCentreId, CompanyId = subsidiaryId,
                Code = "CC-UNMAPPED-SEG", Name = "Unmapped segment cost centre", IsActive = true
            });
            var unmappedSegmentJournal = new JournalEntry
            {
                CompanyId = subsidiaryId, EntryNo = "S-2026-UNMAPPED-SEGMENT",
                Description = "Unmapped segment acceptance fixture",
                EntryDate = new DateTime(2026, 1, 26), PeriodId = subsidiaryPeriod2026,
                Source = JournalSource.Manual, Status = JournalStatus.Posted
            };
            seed.JournalEntries.Add(unmappedSegmentJournal);
            seed.JournalLines.AddRange(
                new JournalLine
                {
                    JournalEntryId = unmappedSegmentJournal.Id, GlAccountId = subsidiaryCashId,
                    Debit = 1m, Credit = 0m, Currency = "EUR", ExchangeRate = 1m,
                    BaseDebit = 1m, BaseCredit = 0m
                },
                new JournalLine
                {
                    JournalEntryId = unmappedSegmentJournal.Id, GlAccountId = subsidiaryRevenueId,
                    Debit = 0m, Credit = 1m, Currency = "EUR", ExchangeRate = 1m,
                    BaseDebit = 0m, BaseCredit = 1m, CostCentreId = unmappedSegmentCostCentreId
                });
            await seed.SaveChangesAsync();
        }

        string AccessToken(Guid tenantClaim, Guid companyClaim, string permissionClaim, Guid? roleClaim = null, string roleName = "Reporting Reviewer", Guid? actorId = null)
        {
            var claims = new[]
            {
                new Claim("sub", (actorId ?? userId).ToString()),
                new Claim("tenant_id", tenantClaim.ToString()),
                new Claim("company_id", companyClaim.ToString()),
                new Claim("role_id", (roleClaim ?? roleId).ToString()),
                new Claim("role", roleName),
                new Claim("permissions", permissionClaim)
            };
            var credentials = new SigningCredentials(
                new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSecret)),
                SecurityAlgorithms.HmacSha256);
            var jwt = new JwtSecurityToken(
                issuer: JwtIssuer, audience: JwtIssuer, claims: claims,
                notBefore: DateTime.UtcNow.AddMinutes(-1),
                expires: DateTime.UtcNow.AddMinutes(5),
                signingCredentials: credentials);
            return new JwtSecurityTokenHandler().WriteToken(jwt);
        }

        using var environment = new ApiHostTestEnvironment(new Dictionary<string, string?>
        {
            ["Jwt__Secret"] = JwtSecret,
            ["Jwt__Issuer"] = JwtIssuer,
            ["ConnectionStrings__Default"] = db.ConnectionString,
            ["Frontend__Origin"] = "http://localhost:3000",
            ["Database__ApplyMigrationsOnStartup"] = "false",
            ["Security__RowLevelSecurity__Enabled"] = "false",
            ["Jobs__Enabled"] = "false"
        });
        using var factory = new ReportingApiFactory(db.ConnectionString);
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", AccessToken(tenantId, parentId, permissions));

        var classifyDividendResponse = await client.PostAsJsonAsync(
            $"/api/v1/equity/dividends/{unclassifiedDividendId}/classify-recipient",
            new { recipientClassification = (int)DividendRecipientClassification.ParentOwners });
        Assert.Equal(HttpStatusCode.OK, classifyDividendResponse.StatusCode);
        var classifiedDividend = await classifyDividendResponse.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.Equal(nameof(DividendRecipientClassification.ParentOwners),
            classifiedDividend.GetProperty("recipientClassification").GetString());
        await using (var auditCheck = db.NewContext(null))
            Assert.True(await auditCheck.AuditLogs.IgnoreQueryFilters().AnyAsync(x => x.CompanyId == parentId &&
                x.EntityId == unclassifiedDividendId && x.Action == "Dividend recipient classified"));
        var selfRecipientDividend = await client.PostAsJsonAsync(
            $"/api/v1/equity/dividends/{unclassifiedDividendId}/classify-recipient",
            new { recipientClassification = (int)DividendRecipientClassification.IntraGroupCompany,
                recipientCompanyId = parentId });
        Assert.Equal(HttpStatusCode.BadRequest, selfRecipientDividend.StatusCode);
        var crossTenantDividendRecipient = await client.PostAsJsonAsync(
            $"/api/v1/equity/dividends/{unclassifiedDividendId}/classify-recipient",
            new { recipientClassification = (int)DividendRecipientClassification.IntraGroupCompany,
                recipientCompanyId = outsideCompanyId });
        Assert.Equal(HttpStatusCode.BadRequest, crossTenantDividendRecipient.StatusCode);
        var unknownDividendClassification = await client.PostAsJsonAsync(
            $"/api/v1/equity/dividends/{unclassifiedDividendId}/classify-recipient",
            new { recipientClassification = 999 });
        Assert.Equal(HttpStatusCode.BadRequest, unknownDividendClassification.StatusCode);
        var parentOwnerWithCompanyRecipient = await client.PostAsJsonAsync(
            $"/api/v1/equity/dividends/{unclassifiedDividendId}/classify-recipient",
            new { recipientClassification = (int)DividendRecipientClassification.ParentOwners,
                recipientCompanyId = subsidiaryId });
        Assert.Equal(HttpStatusCode.BadRequest, parentOwnerWithCompanyRecipient.StatusCode);
        var nciWithCompanyRecipient = await client.PostAsJsonAsync(
            $"/api/v1/equity/dividends/{unclassifiedDividendId}/classify-recipient",
            new { recipientClassification = (int)DividendRecipientClassification.NonControllingInterests,
                recipientCompanyId = subsidiaryId });
        Assert.Equal(HttpStatusCode.BadRequest, nciWithCompanyRecipient.StatusCode);

        var positionResponse = await client.GetAsync("/api/v1/group/consolidated-statements?asOf=2026-01-31");
        Assert.Equal(HttpStatusCode.OK, positionResponse.StatusCode);
        var position = await positionResponse.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.Equal("USD", position.GetProperty("groupPresentationCurrency").GetString());
        var statement = position.GetProperty("statementOfFinancialPosition");
        Assert.True(statement.GetProperty("isBalanced").GetBoolean());
        // The unclassified segment fixture adds EUR 1 to subsidiary cash, translated at the 1.5 closing rate.
        Assert.Equal(576.5m, statement.GetProperty("totalAssets").GetDecimal());
        // The EUR 1 subsidiary cash fixture also increases subsidiary net assets by USD 1.50; 20% NCI is USD 0.30 higher.
        Assert.Equal(94.5m, statement.GetProperty("totalNonControllingInterest").GetDecimal());
        Assert.Equal(0m, statement.GetProperty("reconciliationDifference").GetDecimal());

        var comparativeResponse = await client.GetAsync(
            "/api/v1/group/consolidated-statements/comparative?currentAsOf=2026-01-31&comparativeAsOf=2025-01-31");
        Assert.Equal(HttpStatusCode.OK, comparativeResponse.StatusCode);
        var comparative = await comparativeResponse.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.True(comparative.GetProperty("currentBalanced").GetBoolean());
        Assert.True(comparative.GetProperty("comparativeBalanced").GetBoolean());
        Assert.Contains(comparative.GetProperty("accountMovements").EnumerateArray(),
            x => x.GetProperty("code").GetString() == "1000");

        var incomeResponse = await client.GetAsync(
            "/api/v1/group/consolidated-income-statement?from=2026-01-01&to=2026-01-31");
        Assert.Equal(HttpStatusCode.OK, incomeResponse.StatusCode);
        var income = await incomeResponse.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.Equal(96.5m, income.GetProperty("totalRevenue").GetDecimal());
        Assert.Equal(65m, income.GetProperty("totalExpenses").GetDecimal());
        Assert.Equal(31.5m, income.GetProperty("netProfit").GetDecimal());
        Assert.Equal(12.3m, income.GetProperty("nonControllingInterestShare").GetDecimal());
        Assert.Equal(19.2m, income.GetProperty("profitAttributableToOwners").GetDecimal());
        Assert.Contains(income.GetProperty("rateEvidence").EnumerateArray(),
            x => x.GetProperty("sourceReference").GetString() == "API/FX/2026-01-01");

        var groupCashFlowResponse = await client.GetAsync(
            "/api/v1/group/consolidated-cash-flow-statement?from=2026-01-01&to=2026-01-31");
        Assert.Equal(HttpStatusCode.OK, groupCashFlowResponse.StatusCode);
        var groupCashFlow = await groupCashFlowResponse.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.Equal("USD", groupCashFlow.GetProperty("presentationCurrency").GetString());
        Assert.Equal(46.5m, groupCashFlow.GetProperty("netCashFromOperating").GetDecimal());
        Assert.Equal(250m, groupCashFlow.GetProperty("unclassifiedCashMovement").GetDecimal());
        Assert.Equal(296.5m, groupCashFlow.GetProperty("netIncreaseInCash").GetDecimal());
        Assert.Equal(40m, groupCashFlow.GetProperty("cashAtStart").GetDecimal());
        Assert.Equal(344m, groupCashFlow.GetProperty("cashAtEnd").GetDecimal());
        Assert.Equal(7.5m, groupCashFlow.GetProperty("fxEffectOnCash").GetDecimal());
        Assert.Equal(0m, groupCashFlow.GetProperty("reconciliationDifference").GetDecimal());
        Assert.Equal(0m, groupCashFlow.GetProperty("netCashFromInvesting").GetDecimal());
        var cashElimination = Assert.Single(groupCashFlow.GetProperty("intercompanyCashEliminations").EnumerateArray());
        Assert.Equal(-15m, cashElimination.GetProperty("firstAmount").GetDecimal());
        Assert.Equal(15m, cashElimination.GetProperty("secondAmount").GetDecimal());
        Assert.DoesNotContain(groupCashFlow.GetProperty("classificationExceptions").EnumerateArray(),
            x => x.GetString()!.Contains("more than one distinct elimination pair", StringComparison.Ordinal));
        Assert.Contains(groupCashFlow.GetProperty("rateEvidence").EnumerateArray(),
            x => x.GetProperty("sourceReference").GetString() == "API/FX/2026-01-01");

        var groupPackUrl = "/api/v1/group/financial-statement-pack?from=2026-01-01&to=2026-01-31";
        var groupPackResponse = await client.GetAsync(groupPackUrl);
        Assert.Equal(HttpStatusCode.OK, groupPackResponse.StatusCode);
        var groupPackEnvelope = await groupPackResponse.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        var groupPack = groupPackEnvelope.GetProperty("report");
        Assert.Equal("USD", groupPack.GetProperty("presentationCurrency").GetString());

        var frameworkAwarePackResponse = await client.GetAsync(
            groupPackUrl + "&jurisdictionCode=ZW&frameworkCode=IFRS");
        Assert.Equal(HttpStatusCode.OK, frameworkAwarePackResponse.StatusCode);
        var frameworkAwareEnvelope = await frameworkAwarePackResponse.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        var groupPackPolicyConsistency = frameworkAwareEnvelope.GetProperty("report")
            .GetProperty("accountingPolicyConsistency");
        Assert.Equal(parentId, groupPackPolicyConsistency.GetProperty("rootCompanyId").GetGuid());
        Assert.Equal("IFRS", groupPackPolicyConsistency.GetProperty("frameworkCode").GetString());
        Assert.Equal("ZW", groupPackPolicyConsistency.GetProperty("jurisdictionCode").GetString());
        Assert.Equal(2, groupPackPolicyConsistency.GetProperty("companyCount").GetInt32());
        Assert.False(groupPackPolicyConsistency.GetProperty("policyConfigurationComplete").GetBoolean());
        Assert.False(groupPackPolicyConsistency.GetProperty("policiesConsistent").GetBoolean());
        var frameworkDisclosureCodes = frameworkAwareEnvelope.GetProperty("report")
            .GetProperty("qualitativeDisclosureChecklist").EnumerateArray()
            .Select(item => item.GetProperty("code").GetString()!).ToArray();
        Assert.Contains("IFRS-18-PRESENTATION-MPM", frameworkDisclosureCodes);
        Assert.DoesNotContain(frameworkDisclosureCodes, code => code.StartsWith("IPSAS-", StringComparison.Ordinal));
        Assert.DoesNotContain(frameworkDisclosureCodes, code => code.StartsWith("US-GAAP-", StringComparison.Ordinal));
        Assert.DoesNotContain(frameworkDisclosureCodes, code => code.StartsWith("IFRS-SME-", StringComparison.Ordinal));
        Assert.Contains("GROUP-IFRS10-CONTROL-NCI", frameworkDisclosureCodes);

        foreach (var (framework, expectedCode, excludedPrefix) in new[]
        {
            ("IFRS_FOR_SME", "IFRS-SME-GROUP-AND-NOTES", "US-GAAP-"),
            ("US_GAAP", "US-GAAP-ASC-810-CONSOLIDATION", "IFRS-"),
            ("IPSAS_ACCRUAL", "IPSAS-BUDGET-COMPARISON", "IFRS-"),
            ("IPSAS_CASH", "IPSAS-CASH-BASIS-PACK", "IFRS-")
        })
        {
            var frameworkPackResponse = await client.GetAsync(
                groupPackUrl + "&jurisdictionCode=ZW&frameworkCode=" + framework);
            Assert.Equal(HttpStatusCode.OK, frameworkPackResponse.StatusCode);
            var frameworkPack = await frameworkPackResponse.Content.ReadFromJsonAsync<JsonElement>();
            var codes = frameworkPack.GetProperty("report").GetProperty("qualitativeDisclosureChecklist")
                .EnumerateArray().Select(item => item.GetProperty("code").GetString()!).ToArray();
            Assert.Contains(expectedCode, codes);
            Assert.DoesNotContain(codes, code => code.StartsWith(excludedPrefix, StringComparison.Ordinal));
            if (framework == "IPSAS_ACCRUAL")
                Assert.DoesNotContain("IPSAS-CASH-BASIS-PACK", codes);
            if (framework == "IPSAS_CASH")
                Assert.DoesNotContain("IPSAS-BUDGET-COMPARISON", codes);
        }

        var nonZimbabwePackResponse = await client.GetAsync(
            groupPackUrl + "&jurisdictionCode=GB&frameworkCode=IFRS");
        Assert.Equal(HttpStatusCode.OK, nonZimbabwePackResponse.StatusCode);
        var nonZimbabwePack = await nonZimbabwePackResponse.Content.ReadFromJsonAsync<JsonElement>();
        var nonZimbabweCodes = nonZimbabwePack.GetProperty("report").GetProperty("qualitativeDisclosureChecklist")
            .EnumerateArray().Select(item => item.GetProperty("code").GetString()!).ToArray();
        Assert.DoesNotContain("PAAB-ADOPTION-REGISTER", nonZimbabweCodes);
        // A consolidated group can contain entities governed by different local
        // jurisdiction/framework profiles. Entity schedules must follow each entity's
        // own effective profile while group-level templates follow the selected group basis.
        await using (var jurisdictionSeed = db.NewContext(null))
        {
            jurisdictionSeed.TenantJurisdictions.AddRange(
                new TenantJurisdiction
                {
                    TenantId = tenantId, CompanyId = parentId, CountryCode = "ZW",
                    ReportingFramework = "IFRS", FunctionalCurrency = "USD",
                    IsPrimary = true, ConfigurationStatus = "Verified"
                },
                new TenantJurisdiction
                {
                    TenantId = tenantId, CompanyId = subsidiaryId, CountryCode = "US",
                    ReportingFramework = "US_GAAP", FunctionalCurrency = "EUR",
                    IsPrimary = true, ConfigurationStatus = "Verified"
                });
            await jurisdictionSeed.SaveChangesAsync();
        }

        var crossJurisdictionPackResponse = await client.GetAsync(
            groupPackUrl + "&jurisdictionCode=ZW&frameworkCode=IFRS");
        Assert.Equal(HttpStatusCode.OK, crossJurisdictionPackResponse.StatusCode);
        var crossJurisdictionPack = await crossJurisdictionPackResponse.Content.ReadFromJsonAsync<JsonElement>();
        var crossJurisdictionChecklist = crossJurisdictionPack.GetProperty("report")
            .GetProperty("qualitativeDisclosureChecklist").EnumerateArray().ToArray();
        Assert.Contains(crossJurisdictionChecklist, item =>
            item.GetProperty("companyId").GetGuid() == parentId &&
            item.GetProperty("scope").GetString() == "Entity" &&
            item.GetProperty("code").GetString() == "IFRS-18-PRESENTATION-MPM");
        Assert.DoesNotContain(crossJurisdictionChecklist, item =>
            item.GetProperty("companyId").GetGuid() == parentId &&
            item.GetProperty("scope").GetString() == "Entity" &&
            item.GetProperty("code").GetString()!.StartsWith("US-GAAP-", StringComparison.Ordinal));
        Assert.Contains(crossJurisdictionChecklist, item =>
            item.GetProperty("companyId").GetGuid() == subsidiaryId &&
            item.GetProperty("scope").GetString() == "Entity" &&
            item.GetProperty("code").GetString() == "US-GAAP-ASC-810-CONSOLIDATION");
        var subsidiaryPpeDisclosure = crossJurisdictionChecklist.Single(item =>
            item.GetProperty("companyId").GetGuid() == subsidiaryId &&
            item.GetProperty("scope").GetString() == "Entity" &&
            item.GetProperty("code").GetString() == "PPE");
        Assert.True(subsidiaryPpeDisclosure.GetProperty("sourceEvidenceCount").GetInt32() > 0);
        Assert.Contains("PPE",
            subsidiaryPpeDisclosure.GetProperty("sourceEvidenceStatus").GetString());

        Assert.DoesNotContain(crossJurisdictionChecklist, item =>
            item.GetProperty("companyId").GetGuid() == subsidiaryId &&
            item.GetProperty("scope").GetString() == "Entity" &&
            item.GetProperty("code").GetString()!.StartsWith("IFRS-", StringComparison.Ordinal));
        Assert.Contains(crossJurisdictionChecklist, item =>
            item.GetProperty("companyId").GetGuid() == parentId &&
            item.GetProperty("scope").GetString() == "Group" &&
            item.GetProperty("code").GetString() == "GROUP-IFRS10-CONTROL-NCI");
        var crossJurisdictionPolicy = crossJurisdictionPack.GetProperty("report")
            .GetProperty("accountingPolicyConsistency");
        var revenuePolicyTopic = crossJurisdictionPolicy.GetProperty("topics").EnumerateArray()
            .Single(item => item.GetProperty("topicCode").GetString() == "revenue");
        Assert.Contains(revenuePolicyTopic.GetProperty("companies").EnumerateArray(), item =>
            item.GetProperty("companyId").GetGuid() == parentId &&
            item.GetProperty("jurisdictionCode").GetString() == "ZW" &&
            item.GetProperty("frameworkCode").GetString() == "IFRS");
        Assert.Contains(revenuePolicyTopic.GetProperty("companies").EnumerateArray(), item =>
            item.GetProperty("companyId").GetGuid() == subsidiaryId &&
            item.GetProperty("jurisdictionCode").GetString() == "US" &&
            item.GetProperty("frameworkCode").GetString() == "US_GAAP");
        Assert.False(revenuePolicyTopic.GetProperty("complete").GetBoolean());
        Assert.False(revenuePolicyTopic.GetProperty("consistent").GetBoolean());
        Assert.Contains("multiple reporting frameworks",
            revenuePolicyTopic.GetProperty("comparisonBasis").GetString(), StringComparison.Ordinal);
        Assert.False(crossJurisdictionPolicy.GetProperty("policiesConsistent").GetBoolean());
        Assert.Contains("spans 2 jurisdiction(s) and 2 reporting framework(s)",
            crossJurisdictionPolicy.GetProperty("complianceBoundary").GetString(), StringComparison.Ordinal);



        var incompleteFrameworkContext = await client.GetAsync(
            groupPackUrl + "&jurisdictionCode=ZW");
        Assert.Equal(HttpStatusCode.BadRequest, incompleteFrameworkContext.StatusCode);
        var groupEquity = groupPack.GetProperty("changesInEquity");
        var baselineEquityDifference = groupEquity.GetProperty("reconciliationDifference").GetDecimal();
        Assert.False(groupEquity.GetProperty("isReconciled").GetBoolean());
        Assert.NotEqual(0m, baselineEquityDifference);
        Assert.Contains(groupEquity.GetProperty("reviewExceptions").EnumerateArray(),
            x => x.GetString()!.Contains("not supported by independently evidenced equity transactions", StringComparison.Ordinal));
        var ownershipAttribution = groupEquity.GetProperty("ownershipAttribution");
        Assert.Equal(12.3m, ownershipAttribution.GetProperty("profitAttributableToNonControllingInterests").GetDecimal());
        Assert.Equal(groupEquity.GetProperty("foreignCurrencyTranslationReserveMovement").GetDecimal(),
            ownershipAttribution.GetProperty("foreignCurrencyTranslationReserveAttributableToOwners").GetDecimal() +
            ownershipAttribution.GetProperty("foreignCurrencyTranslationReserveAttributableToNci").GetDecimal());
        Assert.Equal(5m, groupEquity.GetProperty("parentOwnerDistributions").GetDecimal());
        Assert.Equal(6m, groupEquity.GetProperty("nonControllingInterestDistributions").GetDecimal());
        Assert.Equal(4.8m, ownershipAttribution.GetProperty("nciDistributionAttributionAdjustment").GetDecimal());
        Assert.Equal(0m, groupEquity.GetProperty("intraGroupDistributionsEliminated").GetDecimal());
        Assert.Contains(groupEquity.GetProperty("reviewExceptions").EnumerateArray(),
            x => x.GetString()!.Contains("no matched, journal-linked intercompany transaction", StringComparison.Ordinal));
        Assert.Contains(groupEquity.GetProperty("reviewExceptions").EnumerateArray(),
            x => x.GetString()!.Contains("no matching posted declaration journal", StringComparison.Ordinal));
        Assert.Equal(0m, groupPack.GetProperty("cashFlowStatement").GetProperty("reconciliationDifference").GetDecimal());
        var groupReconciliation = groupPack.GetProperty("reconciliation");
        Assert.False(groupReconciliation.GetProperty("isNumericallyReconciled").GetBoolean(), groupReconciliation.ToString());
        Assert.False(groupReconciliation.GetProperty("changesInEquityReconciled").GetBoolean());
        Assert.Equal(baselineEquityDifference, groupReconciliation.GetProperty("equityDifference").GetDecimal());
        Assert.False(groupReconciliation.GetProperty("isComplete").GetBoolean());
        Assert.Contains(groupPack.GetProperty("completionLimitations").EnumerateArray(),
            x => x.GetString()!.Contains("Group note translation remains incomplete", StringComparison.Ordinal));
        Assert.True(groupReconciliation.GetProperty("cashFlowTiesToPosition").GetBoolean());
        Assert.Equal(0m, groupReconciliation.GetProperty("cashToPositionDifference").GetDecimal());
        var groupNotes = groupPack.GetProperty("notes");
        Assert.False(groupNotes.GetProperty("amountsTranslatedToPresentationCurrency").GetBoolean());
        Assert.DoesNotContain(groupNotes.GetProperty("translationExceptions").EnumerateArray(),
            x => x.GetString()!.Contains("PPE translated carrying amount", StringComparison.Ordinal));
        Assert.Contains(groupNotes.GetProperty("translationExceptions").EnumerateArray(),
            x => x.GetString()!.Contains("without a valid same-company segment mapping", StringComparison.Ordinal));
        // GBP has no transaction-date fixture until the later negative-rate test below.
        // That later response separately asserts the future-only GBP/USD quote is rejected.
        Assert.Equal(2, groupNotes.GetProperty("entitySchedules").GetArrayLength());
        var translatedShareCapital = Assert.Single(groupNotes.GetProperty("translatedAmounts").EnumerateArray(),
            x => x.GetProperty("schedule").GetString() == "Share capital");
        Assert.Equal(10m, translatedShareCapital.GetProperty("functionalAmount").GetDecimal());
        Assert.Equal(15m, translatedShareCapital.GetProperty("presentationAmount").GetDecimal());
        var translatedFifoInventory = Assert.Single(groupNotes.GetProperty("translatedAmounts").EnumerateArray(),
            x => x.GetProperty("schedule").GetString() == "Inventory FIFO");
        Assert.Equal(40m, translatedFifoInventory.GetProperty("functionalAmount").GetDecimal());
        Assert.Equal(60m, translatedFifoInventory.GetProperty("presentationAmount").GetDecimal());
        var translatedAvcoInventory = Assert.Single(groupNotes.GetProperty("translatedAmounts").EnumerateArray(),
            x => x.GetProperty("schedule").GetString() == "Inventory AVCO closing value");
        Assert.Equal(120m, translatedAvcoInventory.GetProperty("functionalAmount").GetDecimal());
        Assert.Equal(180m, translatedAvcoInventory.GetProperty("presentationAmount").GetDecimal());
        var translatedPpe = Assert.Single(groupNotes.GetProperty("translatedAmounts").EnumerateArray(),
            x => x.GetProperty("schedule").GetString() == "Property, plant and equipment closing carrying amount");
        Assert.Equal(110m, translatedPpe.GetProperty("functionalAmount").GetDecimal());
        Assert.Equal(165m, translatedPpe.GetProperty("presentationAmount").GetDecimal());
        var translatedPpeRevaluation = Assert.Single(groupNotes.GetProperty("translatedAmounts").EnumerateArray(),
            x => x.GetProperty("schedule").GetString() == "PPE revaluation movement");
        Assert.Equal(20m, translatedPpeRevaluation.GetProperty("functionalAmount").GetDecimal());
        Assert.Equal(30m, translatedPpeRevaluation.GetProperty("presentationAmount").GetDecimal());
        var translatedPpeDepreciation = Assert.Single(groupNotes.GetProperty("translatedAmounts").EnumerateArray(),
            x => x.GetProperty("schedule").GetString() == "PPE depreciation movement");
        Assert.Equal(10m, translatedPpeDepreciation.GetProperty("functionalAmount").GetDecimal());
        Assert.Equal(15m, translatedPpeDepreciation.GetProperty("presentationAmount").GetDecimal());
        Assert.Contains(groupNotes.GetProperty("rateEvidence").EnumerateArray(),
            x => x.GetProperty("sourceReference").GetString() == "API/FX/2026-01-01");
        Assert.Contains(groupNotes.GetProperty("entitySchedules").EnumerateArray(),
            x => x.GetProperty("functionalCurrency").GetString() == "EUR");
        var groupPackHash = groupPackEnvelope.GetProperty("reportHash").GetString();
        Assert.False(string.IsNullOrWhiteSpace(groupPackHash));

        // Seal the exact group payload and member-company scope; reopen and export only that immutable payload.
        var sealGroupSnapshotResponse = await client.PostAsync(
            "/api/v1/group/financial-statement-pack/snapshots?from=2026-01-01&to=2026-01-31", null);
        Assert.Equal(HttpStatusCode.OK, sealGroupSnapshotResponse.StatusCode);
        using var sealedGroupSnapshot = JsonDocument.Parse(await sealGroupSnapshotResponse.Content.ReadAsStringAsync());
        var groupSnapshotHash = sealedGroupSnapshot.RootElement.GetProperty("snapshotHash").GetString()!;
        Assert.Equal(64, groupSnapshotHash.Length);

        // Authenticated group issuance must preserve maker-checker separation and fail closed
        // for an incomplete accounting/disclosure pack.
        var issuanceUrl = $"/api/v1/group/financial-statement-pack/snapshots/{groupSnapshotHash}/issuance";
        var preparedIssuance = await client.GetFromJsonAsync<JsonElement>(issuanceUrl);
        Assert.Equal("Prepared", preparedIssuance.GetProperty("status").GetString());
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            AccessToken(tenantId, parentId,
                permissions,
                roleId, "Reporting Reviewer", userId));
        var preparerSelfReview = await client.PostAsJsonAsync(issuanceUrl + "/review",
            new { note = "Preparer cannot independently review this group report." });
        Assert.Equal(HttpStatusCode.Conflict, preparerSelfReview.StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            AccessToken(tenantId, parentId,
                permissions,
                roleId, "Reporting Reviewer", issuanceReviewerId));
        var reviewResponse = await client.PostAsJsonAsync(issuanceUrl + "/review",
            new { note = "Independent group accounting review recorded for acceptance testing." });
        Assert.Equal(HttpStatusCode.OK, reviewResponse.StatusCode);
        using var reviewedIssuance = JsonDocument.Parse(await reviewResponse.Content.ReadAsStringAsync());
        Assert.Equal("Reviewed", reviewedIssuance.RootElement.GetProperty("status").GetString());

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            AccessToken(tenantId, parentId,
                permissions,
                roleId, "Reporting Reviewer", issuanceReviewerId));
        var reviewerSelfApproval = await client.PostAsJsonAsync(issuanceUrl + "/approve",
            new { note = "Reviewer cannot approve their own review." });
        Assert.Equal(HttpStatusCode.Conflict, reviewerSelfApproval.StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            AccessToken(tenantId, parentId,
                permissions,
                roleId, "Reporting Reviewer", issuanceApproverId));
        var incompletePackApproval = await client.PostAsJsonAsync(issuanceUrl + "/approve",
            new { note = "Approval must remain blocked while disclosure translation exceptions remain." });
        Assert.Equal(HttpStatusCode.Conflict, incompletePackApproval.StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            AccessToken(tenantId, parentId,
                permissions,
                roleId, "Reporting Reviewer", issuancePublisherId));
        var prematurePublication = await client.PostAsJsonAsync(issuanceUrl + "/publish",
            new { note = "Publication cannot precede an approved report." });
        Assert.Equal(HttpStatusCode.Conflict, prematurePublication.StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            AccessToken(outsideTenantId, outsideCompanyId, permissions,
                roleId, "Reporting Reviewer", userId));
        var crossTenantIssuanceRead = await client.GetAsync(issuanceUrl);
        Assert.Equal(HttpStatusCode.Unauthorized, crossTenantIssuanceRead.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", AccessToken(tenantId, parentId, permissions));

        // Framework-specific policy configuration is an authenticated, effective-dated,
        // four-actor workflow. A published policy still cannot mark the whole framework complete.
        var policyUrl = "/api/v1/reports/framework-accounting-policies";
        var policyDraft = new
        {
            frameworkCode = "IFRS",
            jurisdictionCode = "ZW",
            standardEdition = "IFRS Required 2026",
            topicCode = "revenue",
            standardReference = "IFRS 15",
            version = 1,
            effectiveFrom = new DateTime(2026, 1, 1),
            effectiveTo = (DateTime?)null,
            recognitionPolicy = "Recognise revenue when control transfers under the approved entity policy.",
            measurementPolicy = "Measure consideration using the approved transaction-price assessment.",
            presentationPolicy = "Present contract assets and contract liabilities separately where required.",
            disclosureTemplateJson = """{"requiredSchedules":["contract balances","disaggregation"],"comparatives":true}""",
            policyRationale = "The policy reflects the entity's contract population and material performance obligations.",
            sourceUrl = "https://www.ifrs.org/issued-standards/list-of-standards/ifrs-15-revenue-from-contracts-with-customers/",
            isLocalOverride = false
        };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            AccessToken(tenantId, parentId, """["reports.financial.read"]""",
                readOnlyRoleId, "Financial Report Reader", readOnlyUserId));
        var deniedPolicyDraft = await client.PostAsJsonAsync(policyUrl, policyDraft);
        Assert.Equal(HttpStatusCode.Forbidden, deniedPolicyDraft.StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            AccessToken(tenantId, parentId, permissions,
                roleId, "Reporting Reviewer", policyPreparerId));
        var policyCreate = await client.PostAsJsonAsync(policyUrl, policyDraft);
        Assert.Equal(HttpStatusCode.OK, policyCreate.StatusCode);
        using var policyCreated = JsonDocument.Parse(await policyCreate.Content.ReadAsStringAsync());
        Assert.Equal("Draft", policyCreated.RootElement.GetProperty("status").GetString());

        var policyStageUrl = policyUrl + "/ZW/IFRS/revenue/1";
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            AccessToken(tenantId, parentId, permissions,
                roleId, "Reporting Reviewer", policyPreparerId));
        var policySelfReview = await client.PostAsync(policyStageUrl + "/review", null);
        Assert.Equal(HttpStatusCode.Conflict, policySelfReview.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            AccessToken(tenantId, parentId, permissions,
                roleId, "Reporting Reviewer", policyReviewerId));
        var policyReview = await client.PostAsync(policyStageUrl + "/review", null);
        Assert.Equal(HttpStatusCode.OK, policyReview.StatusCode);
        using var policyReviewed = JsonDocument.Parse(await policyReview.Content.ReadAsStringAsync());
        Assert.Equal("Reviewed", policyReviewed.RootElement.GetProperty("status").GetString());

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            AccessToken(tenantId, parentId, permissions,
                roleId, "Reporting Reviewer", policyReviewerId));
        var policyReviewerApproval = await client.PostAsync(policyStageUrl + "/approve", null);
        Assert.Equal(HttpStatusCode.Conflict, policyReviewerApproval.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            AccessToken(tenantId, parentId, permissions,
                roleId, "Reporting Reviewer", policyApproverId));
        var policyApprove = await client.PostAsync(policyStageUrl + "/approve", null);
        Assert.Equal(HttpStatusCode.OK, policyApprove.StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            AccessToken(tenantId, parentId, permissions,
                roleId, "Reporting Reviewer", policyApproverId));
        var policyApproverPublish = await client.PostAsync(policyStageUrl + "/publish", null);
        Assert.Equal(HttpStatusCode.Conflict, policyApproverPublish.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            AccessToken(tenantId, parentId, permissions,
                roleId, "Reporting Reviewer", policyPublisherId));
        var policyPublish = await client.PostAsync(policyStageUrl + "/publish", null);
        Assert.Equal(HttpStatusCode.OK, policyPublish.StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            AccessToken(tenantId, parentId, permissions));
        var policyCoverage = await client.GetFromJsonAsync<JsonElement>(
            policyUrl + "/coverage?jurisdictionCode=ZW&frameworkCode=IFRS&asOfDate=2026-12-31");
        Assert.False(policyCoverage.GetProperty("coverageComplete").GetBoolean());
        Assert.False(policyCoverage.GetProperty("policyConfigurationComplete").GetBoolean());
        Assert.False(policyCoverage.GetProperty("recognitionMeasurementEngineComplete").GetBoolean());
        Assert.False(policyCoverage.GetProperty("presentationEngineComplete").GetBoolean());
        Assert.False(policyCoverage.GetProperty("disclosureTemplateEngineComplete").GetBoolean());
        Assert.Contains(policyCoverage.GetProperty("requirements").EnumerateArray(),
            x => x.GetProperty("topicCode").GetString() == "revenue" &&
                 x.GetProperty("status").GetString() == "Policy configured — executable accounting treatment not yet linked");


        // Group policy comparison requires group-read permission and includes missing
        // subsidiary configuration as an explicit completeness exception.
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            AccessToken(tenantId, parentId, """["reports.financial.read"]""",
                readOnlyRoleId, "Financial Report Reader", readOnlyUserId));
        var deniedGroupPolicyRead = await client.GetAsync(
            "/api/v1/reports/group/accounting-policy-consistency?jurisdictionCode=ZW&frameworkCode=IFRS&asOfDate=2026-12-31");
        Assert.Equal(HttpStatusCode.Forbidden, deniedGroupPolicyRead.StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            AccessToken(tenantId, parentId, permissions, roleId, "Reporting Reviewer", userId));
        var groupPolicyConsistency = await client.GetFromJsonAsync<JsonElement>(
            "/api/v1/reports/group/accounting-policy-consistency?jurisdictionCode=ZW&frameworkCode=IFRS&asOfDate=2026-12-31");
        Assert.Equal(2, groupPolicyConsistency.GetProperty("companyCount").GetInt32());
        Assert.False(groupPolicyConsistency.GetProperty("policyConfigurationComplete").GetBoolean());
        Assert.False(groupPolicyConsistency.GetProperty("policiesConsistent").GetBoolean());
        var groupRevenuePolicy = Assert.Single(groupPolicyConsistency.GetProperty("topics").EnumerateArray(),
            topic => topic.GetProperty("topicCode").GetString() == "revenue");
        Assert.False(groupRevenuePolicy.GetProperty("complete").GetBoolean());
        Assert.Contains(groupRevenuePolicy.GetProperty("companies").EnumerateArray(),
            company => company.GetProperty("status").GetString() == "Policy configuration required");

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", AccessToken(tenantId, parentId, permissions));
        var frozenGroupMembers = sealedGroupSnapshot.RootElement.GetProperty("groupCompanyIds")
            .EnumerateArray().Select(x => x.GetGuid()).ToHashSet();
        Assert.Contains(parentId, frozenGroupMembers);
        Assert.Contains(subsidiaryId, frozenGroupMembers);

        var listedGroupSnapshots = await client.GetFromJsonAsync<JsonElement>(
            "/api/v1/group/financial-statement-pack/snapshots");
        Assert.Contains(listedGroupSnapshots.EnumerateArray(),
            x => x.GetProperty("snapshotHash").GetString() == groupSnapshotHash);
        var reopenedGroupSnapshot = await client.GetFromJsonAsync<JsonElement>(
            $"/api/v1/group/financial-statement-pack/snapshots/{groupSnapshotHash}");
        Assert.Equal(groupSnapshotHash, reopenedGroupSnapshot.GetProperty("snapshotHash").GetString());
        // The live report was requested earlier, before the issuance workflow.
        // Compare the reopened immutable payload to the payload actually sealed,
        // not to a separately calculated live report.
        Assert.Equal(sealedGroupSnapshot.RootElement.GetProperty("report").GetRawText(),
            reopenedGroupSnapshot.GetProperty("report").GetRawText());

        var sealedGroupPdfUrl = $"/api/v1/group/financial-statement-pack/snapshots/{groupSnapshotHash}.pdf";
        var sealedGroupPdf1 = await client.GetByteArrayAsync(sealedGroupPdfUrl);
        var sealedGroupPdf2 = await client.GetByteArrayAsync(sealedGroupPdfUrl);
        Assert.Equal(sealedGroupPdf1, sealedGroupPdf2);
        Assert.Contains(groupSnapshotHash, Encoding.ASCII.GetString(sealedGroupPdf1));
        var sealedGroupXlsxUrl = $"/api/v1/group/financial-statement-pack/snapshots/{groupSnapshotHash}.xlsx";
        var sealedGroupXlsx1 = await client.GetByteArrayAsync(sealedGroupXlsxUrl);
        var sealedGroupXlsx2 = await client.GetByteArrayAsync(sealedGroupXlsxUrl);
        Assert.Equal(sealedGroupXlsx1, sealedGroupXlsx2);
        using (var sealedWorkbook = new ZipArchive(new MemoryStream(sealedGroupXlsx1), ZipArchiveMode.Read))
        {
            var sealedFirstSheet = await new StreamReader(
                sealedWorkbook.GetEntry("xl/worksheets/sheet1.xml")!.Open()).ReadToEndAsync();
            Assert.Contains(groupSnapshotHash, sealedFirstSheet);
        }

        // The live pack changed after the earlier jurisdiction-profile seed.
        // Export hashes must be compared with the current live report, not the
        // pre-configuration report or the separately sealed snapshot hash.
        var currentGroupPack = await client.GetFromJsonAsync<JsonElement>(groupPackUrl);
        var currentGroupPackHash = currentGroupPack.GetProperty("reportHash").GetString();
        Assert.False(string.IsNullOrWhiteSpace(currentGroupPackHash));
        var groupPdfUrl = "/api/v1/group/financial-statement-pack.pdf?from=2026-01-01&to=2026-01-31";
        var groupPdf1 = await client.GetByteArrayAsync(groupPdfUrl);
        var groupPdf2 = await client.GetByteArrayAsync(groupPdfUrl);
        Assert.Equal(groupPdf1, groupPdf2);
        Assert.StartsWith("%PDF-1.4", Encoding.ASCII.GetString(groupPdf1));
        Assert.Contains(currentGroupPackHash!, Encoding.ASCII.GetString(groupPdf1));

        var groupXlsxUrl = "/api/v1/group/financial-statement-pack.xlsx?from=2026-01-01&to=2026-01-31";
        var groupXlsx1 = await client.GetByteArrayAsync(groupXlsxUrl);
        var groupXlsx2 = await client.GetByteArrayAsync(groupXlsxUrl);
        Assert.Equal(groupXlsx1, groupXlsx2);
        using (var workbook = new ZipArchive(new MemoryStream(groupXlsx1), ZipArchiveMode.Read))
        {
            var workbookXml = await new StreamReader(workbook.GetEntry("xl/workbook.xml")!.Open()).ReadToEndAsync();
            Assert.Contains("Changes in Equity", workbookXml);
            Assert.Contains("Reconciliation", workbookXml);
            var firstSheet = await new StreamReader(workbook.GetEntry("xl/worksheets/sheet1.xml")!.Open()).ReadToEndAsync();
            Assert.Contains(currentGroupPackHash!, firstSheet);
        }

        // A group reviewer may read the pack but cannot export without the separate reports.export permission.
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", AccessToken(tenantId, parentId, """["group.consolidation.read"]""", groupReaderRoleId, "Group Reader", groupReaderUserId));
        var deniedGroupPdfWithoutExport = await client.GetAsync(groupPdfUrl);
        Assert.Equal(HttpStatusCode.Forbidden, deniedGroupPdfWithoutExport.StatusCode);
        var deniedGroupXlsxWithoutExport = await client.GetAsync(groupXlsxUrl);
        Assert.Equal(HttpStatusCode.Forbidden, deniedGroupXlsxWithoutExport.StatusCode);
        var deniedGroupSnapshotSealWithoutExport = await client.PostAsync(
            "/api/v1/group/financial-statement-pack/snapshots?from=2026-01-01&to=2026-01-31", null);
        Assert.Equal(HttpStatusCode.Forbidden, deniedGroupSnapshotSealWithoutExport.StatusCode);
        // Read access remains independent from the export permission.
        var readableGroupPackWithoutExport = await client.GetAsync(groupPackUrl);
        Assert.Equal(HttpStatusCode.OK, readableGroupPackWithoutExport.StatusCode);
        var readableGroupSnapshotWithoutExport = await client.GetAsync(
            $"/api/v1/group/financial-statement-pack/snapshots/{groupSnapshotHash}");
        Assert.Equal(HttpStatusCode.OK, readableGroupSnapshotWithoutExport.StatusCode);
        var deniedSealedGroupPdfWithoutExport = await client.GetAsync(sealedGroupPdfUrl);
        Assert.Equal(HttpStatusCode.Forbidden, deniedSealedGroupPdfWithoutExport.StatusCode);
        var deniedSealedGroupXlsxWithoutExport = await client.GetAsync(sealedGroupXlsxUrl);
        Assert.Equal(HttpStatusCode.Forbidden, deniedSealedGroupXlsxWithoutExport.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", AccessToken(tenantId, parentId, permissions));

        // Historical AR/AP allocations without posted settlement journals must not be treated
        // as valid receipts/payments when reconstructing reporting-date monetary balances.
        await using (var unpostedSettlementSeed = db.NewContext(null))
        {
            unpostedSettlementSeed.Customers.Add(new Customer
            {
                Id = subsidiaryCustomerId, CompanyId = subsidiaryId, Code = "C-NOTE-01",
                Name = "Note FX Customer", Currency = "EUR", IsActive = true
            });
            unpostedSettlementSeed.Suppliers.Add(new Supplier
            {
                Id = subsidiarySupplierId, CompanyId = subsidiaryId, Code = "S-NOTE-01",
                Name = "Note FX Supplier", Currency = "EUR", ApAccountId = subsidiaryIntercompanyPayableId
            });
            unpostedSettlementSeed.ArInvoices.Add(new ArInvoice
            {
                Id = unpostedArInvoiceId, CompanyId = subsidiaryId, CustomerId = subsidiaryCustomerId,
                InvoiceNo = "AR-NOTE-UNPOSTED", InvoiceDate = new DateTime(2026, 1, 10),
                DueDate = new DateTime(2026, 1, 31), Currency = "EUR", Subtotal = 100m, Total = 100m,
                Outstanding = 80m, Status = InvoiceStatus.Posted
            });
            unpostedSettlementSeed.ApInvoices.Add(new ApInvoice
            {
                Id = unpostedApInvoiceId, CompanyId = subsidiaryId, SupplierId = subsidiarySupplierId,
                InvoiceNo = "AP-NOTE-UNPOSTED", InvoiceDate = new DateTime(2026, 1, 10),
                DueDate = new DateTime(2026, 1, 31), Currency = "EUR", Subtotal = 60m, Total = 60m,
                Outstanding = 50m, Status = InvoiceStatus.Posted
            });
            unpostedSettlementSeed.ArReceipts.Add(new ArReceipt
            {
                Id = unpostedArReceiptId, CompanyId = subsidiaryId, ReceiptNo = "AR-RCPT-UNPOSTED",
                CustomerId = subsidiaryCustomerId, ReceiptDate = new DateTime(2026, 1, 20),
                Currency = "EUR", Amount = 20m
            });
            unpostedSettlementSeed.ApPayments.Add(new ApPayment
            {
                Id = unpostedApPaymentId, CompanyId = subsidiaryId, PaymentNo = "AP-PAY-UNPOSTED",
                SupplierId = subsidiarySupplierId, PaymentDate = new DateTime(2026, 1, 22),
                Currency = "EUR", Amount = 10m
            });
            unpostedSettlementSeed.ArReceiptAllocations.Add(new ArReceiptAllocation
            {
                ArReceiptId = unpostedArReceiptId, ArInvoiceId = unpostedArInvoiceId, AmountApplied = 20m
            });
            unpostedSettlementSeed.ApPaymentAllocations.Add(new ApPaymentAllocation
            {
                ApPaymentId = unpostedApPaymentId, ApInvoiceId = unpostedApInvoiceId, AmountApplied = 10m
            });
            await unpostedSettlementSeed.SaveChangesAsync();
        }
        var unpostedSettlementPackResponse = await client.GetAsync(groupPackUrl);
        Assert.Equal(HttpStatusCode.OK, unpostedSettlementPackResponse.StatusCode);
        var unpostedSettlementPack = await unpostedSettlementPackResponse.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.False(unpostedSettlementPack.GetProperty("report").GetProperty("notes").GetProperty("amountsTranslatedToPresentationCurrency").GetBoolean());
        Assert.Contains(unpostedSettlementPack.GetProperty("report").GetProperty("notes").GetProperty("translationExceptions").EnumerateArray(),
            x => x.GetString()!.Contains("AR-NOTE-UNPOSTED", StringComparison.Ordinal));
        Assert.Contains(unpostedSettlementPack.GetProperty("report").GetProperty("notes").GetProperty("translationExceptions").EnumerateArray(),
            x => x.GetString()!.Contains("AP-NOTE-UNPOSTED", StringComparison.Ordinal));

        // Historical transaction-date translation must select a rate effective on the
        // transaction date, while a later quote must not be back-applied to an earlier event.
        await using (var historicalRateSeed = db.NewContext(null))
        {
            historicalRateSeed.IntercompanyTransactions.AddRange(
                new IntercompanyTransaction
                {
                    CompanyId = parentId, FromCompanyId = parentId, ToCompanyId = subsidiaryId,
                    TransactionDate = new DateTime(2026, 1, 10),
                    Description = "Historical-rate group note transaction",
                    Amount = 10m, Currency = "CHF", Status = IntercompanyStatus.Unmatched
                },
                new IntercompanyTransaction
                {
                    CompanyId = parentId, FromCompanyId = parentId, ToCompanyId = subsidiaryId,
                    TransactionDate = new DateTime(2026, 1, 12),
                    Description = "Transaction predating the only available AUD quote",
                    Amount = 5m, Currency = "AUD", Status = IntercompanyStatus.Unmatched
                },
                new IntercompanyTransaction
                {
                    CompanyId = parentId, FromCompanyId = parentId, ToCompanyId = subsidiaryId,
                    TransactionDate = new DateTime(2026, 1, 26),
                    Description = "Foreign-currency note transaction with only a future-dated quote",
                    Amount = 1m, Currency = "GBP", Status = IntercompanyStatus.Unmatched
                });
            historicalRateSeed.ExchangeRates.AddRange(
                new ExchangeRate
                {
                    CompanyId = parentId, FromCurrency = "CHF", ToCurrency = "USD",
                    RateDate = new DateTime(2026, 1, 9), Rate = 1.1m,
                    RateSource = "Historical transaction-date test quote", SourceReference = "API/FX/CHF-2026-01-09",
                    ApprovedBy = Guid.NewGuid(), ApprovedAt = new DateTime(2026, 1, 9, 12, 0, 0, DateTimeKind.Utc)
                },
                new ExchangeRate
                {
                    CompanyId = parentId, FromCurrency = "AUD", ToCurrency = "USD",
                    RateDate = new DateTime(2026, 1, 31), Rate = 0.7m,
                    RateSource = "Later-only historical-rate test quote", SourceReference = "API/FX/AUD-2026-01-31",
                    ApprovedBy = Guid.NewGuid(), ApprovedAt = new DateTime(2026, 1, 31, 12, 0, 0, DateTimeKind.Utc)
                },
                new ExchangeRate
                {
                    CompanyId = parentId, FromCurrency = "GBP", ToCurrency = "USD",
                    RateDate = new DateTime(2026, 2, 1), Rate = 1.25m,
                    RateSource = "Future-only test quote", SourceReference = "API/FX/FUTURE-2026-02-01",
                    ApprovedBy = Guid.NewGuid(), ApprovedAt = new DateTime(2026, 2, 1, 12, 0, 0, DateTimeKind.Utc)
                });
            await historicalRateSeed.SaveChangesAsync();
        }
        var missingRatePackResponse = await client.GetAsync(groupPackUrl);
        Assert.Equal(HttpStatusCode.OK, missingRatePackResponse.StatusCode);
        var missingRatePack = await missingRatePackResponse.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        var missingRateNotes = missingRatePack.GetProperty("report").GetProperty("notes");
        Assert.False(missingRateNotes.GetProperty("amountsTranslatedToPresentationCurrency").GetBoolean());
        var historicalChf = Assert.Single(missingRateNotes.GetProperty("translatedAmounts").EnumerateArray(),
            x => x.GetProperty("schedule").GetString() == "Intra-group transaction disclosure" &&
                x.GetProperty("sourceCurrency").GetString() == "CHF" &&
                x.GetProperty("effectiveDate").GetDateTime().Date == new DateTime(2026, 1, 10));
        Assert.Equal(10m, historicalChf.GetProperty("functionalAmount").GetDecimal());
        Assert.Equal(11m, historicalChf.GetProperty("presentationAmount").GetDecimal());
        Assert.Contains(missingRateNotes.GetProperty("rateEvidence").EnumerateArray(),
            x => x.GetProperty("sourceReference").GetString() == "API/FX/CHF-2026-01-09");
        Assert.Contains(missingRateNotes.GetProperty("translationExceptions").EnumerateArray(),
            x => x.GetString()!.Contains("AUD/USD", StringComparison.Ordinal));
        Assert.Contains(missingRateNotes.GetProperty("translationExceptions").EnumerateArray(),
            x => x.GetString()!.Contains("GBP/USD", StringComparison.Ordinal));

        var comparativeIncomeResponse = await client.GetAsync(
            "/api/v1/group/consolidated-income-statement/comparative?currentFrom=2026-01-01&currentTo=2026-01-31&comparativeFrom=2025-01-01&comparativeTo=2025-01-31");
        Assert.Equal(HttpStatusCode.OK, comparativeIncomeResponse.StatusCode);
        var comparativeIncome = await comparativeIncomeResponse.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.Equal("USD", comparativeIncome.GetProperty("presentationCurrency").GetString());
        Assert.Equal(96.5m, comparativeIncome.GetProperty("current").GetProperty("totalRevenue").GetDecimal());
        Assert.Equal(40m, comparativeIncome.GetProperty("comparative").GetProperty("totalRevenue").GetDecimal());
        Assert.Equal(6m, comparativeIncome.GetProperty("comparative").GetProperty("nonControllingInterestShare").GetDecimal());
        Assert.Equal(34m, comparativeIncome.GetProperty("comparative").GetProperty("profitAttributableToOwners").GetDecimal());
        Assert.Equal(56.5m, comparativeIncome.GetProperty("revenueMovement").GetDecimal());
        Assert.Equal(-8.5m, comparativeIncome.GetProperty("netProfitMovement").GetDecimal());
        Assert.Contains(comparativeIncome.GetProperty("current").GetProperty("rateEvidence").EnumerateArray(),
            x => x.GetProperty("sourceReference").GetString() == "API/FX/2026-01-01");
        Assert.Contains(comparativeIncome.GetProperty("comparative").GetProperty("rateEvidence").EnumerateArray(),
            x => x.GetProperty("sourceReference").GetString() == "API/FX/2025-01-01");
        Assert.Contains(comparativeIncome.GetProperty("accountMovements").EnumerateArray(),
            x => x.GetProperty("code").GetString() == "4000" &&
                 x.GetProperty("movement").GetDecimal() == 56.5m);

        var reversedComparativeIncome = await client.GetAsync(
            "/api/v1/group/consolidated-income-statement/comparative?currentFrom=2025-01-01&currentTo=2025-01-31&comparativeFrom=2026-01-01&comparativeTo=2026-01-31");
        Assert.Equal(HttpStatusCode.BadRequest, reversedComparativeIncome.StatusCode);

        var managementResponse = await client.GetAsync(
            "/api/v1/reports/management-performance?from=2026-01-01&to=2026-01-31&compareFrom=2025-01-01&compareTo=2025-01-31");
        Assert.Equal(HttpStatusCode.OK, managementResponse.StatusCode);
        var management = await managementResponse.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.Equal(20m, management.GetProperty("current").GetProperty("revenue").GetDecimal());
        Assert.Equal(10m, management.GetProperty("comparative").GetProperty("revenue").GetDecimal());
        Assert.Equal(-30m, management.GetProperty("current").GetProperty("netResult").GetDecimal());
        Assert.Equal(10m, management.GetProperty("comparative").GetProperty("netResult").GetDecimal());

        var dashboardResponse = await client.PostAsJsonAsync(
            "/api/v1/reports/management-dashboard?from=2026-01-01&to=2026-01-31&compareFrom=2025-01-01&compareTo=2025-01-31",
            new
            {
                asOfDate = new DateTime(2026, 1, 31),
                horizonMonths = 2,
                scenarios = new[] { new { name = "Base", monthlyRevenueGrowthPercent = 0m, monthlyExpenseGrowthPercent = 0m } }
            });
        Assert.True(dashboardResponse.StatusCode == HttpStatusCode.OK,
            $"Dashboard returned {dashboardResponse.StatusCode}: {await dashboardResponse.Content.ReadAsStringAsync()}");
        var dashboard = await dashboardResponse.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        var dashboardMismatchedAsOf = await client.PostAsJsonAsync(
            "/api/v1/reports/management-dashboard?from=2026-01-01&to=2026-01-31&compareFrom=2025-01-01&compareTo=2025-01-31",
            new
            {
                asOfDate = new DateTime(2026, 1, 30),
                horizonMonths = 2,
                scenarios = new[] { new { name = "Base", monthlyRevenueGrowthPercent = 0m, monthlyExpenseGrowthPercent = 0m } }
            });
        Assert.Equal(HttpStatusCode.BadRequest, dashboardMismatchedAsOf.StatusCode);
        Assert.Contains("match", await dashboardMismatchedAsOf.Content.ReadAsStringAsync(),
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(20m, dashboard.GetProperty("performance").GetProperty("current").GetProperty("revenue").GetDecimal());
        Assert.True(dashboard.TryGetProperty("operationalKpis", out _));
        Assert.True(dashboard.TryGetProperty("dataCoverage", out _));
        Assert.True(dashboard.TryGetProperty("scenarioAnalysis", out _));
        var supportedDrilldowns = dashboard.GetProperty("drilldown").GetProperty("supportedDimensions")
            .EnumerateArray().Select(x => x.GetString()).ToArray();
        Assert.Contains("cost-centre", supportedDrilldowns);
        Assert.Contains("project", supportedDrilldowns);
        Assert.Contains("grant", supportedDrilldowns);

        var dashboardMultiBudgetResponse = await client.PostAsJsonAsync(
            $"/api/v1/reports/management-dashboard?from=2026-01-01&to=2026-01-31&compareFrom=2025-01-01&compareTo=2025-01-31&publicSectorFinancialYear=2026&grantId={parentGrantId}&projectId={parentProjectId}",
            new
            {
                asOfDate = new DateTime(2026, 1, 31),
                horizonMonths = 2,
                grantId = parentGrantId,
                scenarios = new[] { new { name = "Base", monthlyRevenueGrowthPercent = 0m, monthlyExpenseGrowthPercent = 0m } }
            });
        var dashboardMultiBudgetBody = await dashboardMultiBudgetResponse.Content.ReadAsStringAsync();
        Assert.True(dashboardMultiBudgetResponse.StatusCode == HttpStatusCode.OK,
            $"Management dashboard multi-budget request returned {(int)dashboardMultiBudgetResponse.StatusCode}: {dashboardMultiBudgetBody}");
        var multiBudgetDashboard = await dashboardMultiBudgetResponse.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.Equal("grant", multiBudgetDashboard.GetProperty("scenarioAnalysis").GetProperty("actualsScope").GetString());
        Assert.Equal("grant", multiBudgetDashboard.GetProperty("approvedGrantBudget").GetProperty("scope").GetString());
        var publicSectorPopulation = multiBudgetDashboard.GetProperty("approvedPublicSectorBudget");
        Assert.Equal("public-sector", publicSectorPopulation.GetProperty("scope").GetString());
        Assert.Equal(200m, publicSectorPopulation.GetProperty("totalBudget").GetDecimal());
        Assert.Equal(50m, publicSectorPopulation.GetProperty("totalActual").GetDecimal());
        var grantBudgetPopulation = multiBudgetDashboard.GetProperty("approvedGrantBudget");
        Assert.Equal(100m, grantBudgetPopulation.GetProperty("totalBudget").GetDecimal());
        Assert.Equal(50m, grantBudgetPopulation.GetProperty("totalActual").GetDecimal());
        Assert.Equal(50m, grantBudgetPopulation.GetProperty("totalVariance").GetDecimal());
        Assert.True(grantBudgetPopulation.GetProperty("comparable").GetBoolean());
        var projectPopulation = multiBudgetDashboard.GetProperty("projectGlBridge");
        Assert.Equal(500m, projectPopulation.GetProperty("projectBudget").GetDecimal());
        Assert.Equal(50m, projectPopulation.GetProperty("postedGlExpense").GetDecimal());
        Assert.Equal(450m, projectPopulation.GetProperty("budgetVariance").GetDecimal());
        Assert.True(projectPopulation.GetProperty("comparable").GetBoolean());
        Assert.True(multiBudgetDashboard.GetProperty("scenarioGrantBudgetComparison").GetProperty("isComparable").GetBoolean());
        Assert.Equal("grant", multiBudgetDashboard.GetProperty("scenarioGrantBudgetComparison").GetProperty("scope").GetString());

        var dashboardConflictingBudgetScopes = await client.PostAsJsonAsync(
            "/api/v1/reports/management-dashboard?from=2026-01-01&to=2026-01-31&compareFrom=2025-01-01&compareTo=2025-01-31&grantId=11111111-1111-1111-1111-111111111111&projectId=22222222-2222-2222-2222-222222222222",
            new
            {
                asOfDate = new DateTime(2026, 1, 31),
                horizonMonths = 2,
                scenarios = new[] { new { name = "Base", monthlyRevenueGrowthPercent = 0m, monthlyExpenseGrowthPercent = 0m } }
            });
        // A scenario cannot combine mutually exclusive primary grant and project scopes.
        // Reject the request before either budget or scenario services can mix dimensions.
        Assert.Equal(HttpStatusCode.BadRequest, dashboardConflictingBudgetScopes.StatusCode);
        var budgetScopeError = await dashboardConflictingBudgetScopes.Content.ReadAsStringAsync();
        Assert.Contains("primary", budgetScopeError, StringComparison.OrdinalIgnoreCase);

        var dashboardInvalidBudgetYear = await client.PostAsJsonAsync(
            "/api/v1/reports/management-dashboard?from=2026-01-01&to=2026-01-31&compareFrom=2025-01-01&compareTo=2025-01-31&publicSectorFinancialYear=1800",
            new
            {
                asOfDate = new DateTime(2026, 1, 31),
                horizonMonths = 2,
                scenarios = new[] { new { name = "Base", monthlyRevenueGrowthPercent = 0m, monthlyExpenseGrowthPercent = 0m } }
            });
        Assert.Equal(HttpStatusCode.BadRequest, dashboardInvalidBudgetYear.StatusCode);

        var reversedPeriod = await client.GetAsync(
            "/api/v1/reports/management-performance?from=2026-02-01&to=2026-01-01&compareFrom=2025-01-01&compareTo=2025-01-31");
        Assert.Equal(HttpStatusCode.BadRequest, reversedPeriod.StatusCode);

        // Seal one full statement pack, then prove both document controllers export that
        // immutable payload rather than rebuilding figures from subsequently changed ledger data.
        var snapshotResponse = await client.PostAsJsonAsync("/api/v1/reports/full-statement-snapshots",
            new { from = new DateTime(2026, 1, 1), to = new DateTime(2026, 1, 31) });
        Assert.Equal(HttpStatusCode.OK, snapshotResponse.StatusCode);
        var snapshotEnvelope = await snapshotResponse.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        var snapshotHash = snapshotEnvelope.GetProperty("snapshotHash").GetString()!;
        var snapshotPack = snapshotEnvelope.GetProperty("report").GetProperty("statementPack");
        var snapshotIssueStatus = snapshotEnvelope.GetProperty("issueStatus").GetString()!;
        Assert.Equal(snapshotPack.GetProperty("reconciliation").GetProperty("isReconciled").GetBoolean()
            ? "RECONCILED — subject to approval"
            : "DRAFT — reconciliation exceptions require review", snapshotIssueStatus);
        var sealedAssets = snapshotPack.GetProperty("balanceSheet").GetProperty("totalAssets").GetDecimal();
        var statementPackFields = string.Join(", ", snapshotPack.EnumerateObject().Select(x => x.Name));
        var incomeStatementProperty = snapshotPack.EnumerateObject()
            .FirstOrDefault(x => string.Equals(x.Name, "incomeStatement", StringComparison.OrdinalIgnoreCase));
        Assert.True(incomeStatementProperty.Value.ValueKind != System.Text.Json.JsonValueKind.Undefined,
            $"Snapshot is missing the incomeStatement payload. Statement-pack fields: {statementPackFields}");
        Assert.True(incomeStatementProperty.Value.TryGetProperty("totalIncome", out var totalRevenue),
            $"Snapshot income-statement payload is missing totalIncome. Statement-pack fields: {statementPackFields}");
        var sealedRevenue = totalRevenue.GetDecimal();

        var snapshotRead = await client.GetAsync($"/api/v1/reports/full-statement-snapshots/{snapshotHash}");
        Assert.Equal(HttpStatusCode.OK, snapshotRead.StatusCode);
        var retrievedSnapshot = await snapshotRead.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.Equal(snapshotHash, retrievedSnapshot.GetProperty("snapshotHash").GetString());
        Assert.Equal(snapshotIssueStatus, retrievedSnapshot.GetProperty("issueStatus").GetString());
        Assert.Equal(sealedAssets,
            retrievedSnapshot.GetProperty("report").GetProperty("statementPack")
                .GetProperty("balanceSheet").GetProperty("totalAssets").GetDecimal());

        // Add a later-posted journal inside the same report period. Live reporting changes;
        // snapshot-based PDF/XLSX must retain the sealed figures and original snapshot hash.
        await using (var postSnapshot = db.NewContext(parentId, tenantId: tenantId))
        {
            var journal = new JournalEntry
            {
                CompanyId = parentId, EntryNo = "P-2026-POST-SNAPSHOT",
                Description = "Post-snapshot export parity regression",
                EntryDate = new DateTime(2026, 1, 20), PeriodId = parentPeriod2026,
                Source = JournalSource.Manual, Status = JournalStatus.Posted
            };
            postSnapshot.JournalEntries.Add(journal);
            postSnapshot.JournalLines.AddRange(
                new JournalLine { JournalEntryId = journal.Id, GlAccountId = parentCashId,
                    Debit = 5m, Credit = 0m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 5m, BaseCredit = 0m },
                new JournalLine { JournalEntryId = journal.Id, GlAccountId = parentRevenueId,
                    Debit = 0m, Credit = 5m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 0m, BaseCredit = 5m });
            await postSnapshot.SaveChangesAsync();
        }

        var livePackResponse = await client.GetAsync(
            "/api/v1/reports/full-statement-pack?from=2026-01-01&to=2026-01-31");
        Assert.Equal(HttpStatusCode.OK, livePackResponse.StatusCode);
        var livePack = await livePackResponse.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.NotEqual(sealedRevenue,
            livePack.GetProperty("incomeStatement").GetProperty("totalIncome").GetDecimal());

        var exportQuery = $"from=2026-01-01&to=2026-01-31&snapshotHash={snapshotHash}";
        var xlsxResponse = await client.GetAsync($"/api/v1/reports/full-statement-pack.xlsx?{exportQuery}");
        Assert.Equal(HttpStatusCode.OK, xlsxResponse.StatusCode);
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            xlsxResponse.Content.Headers.ContentType?.MediaType);
        var xlsxBytes = await xlsxResponse.Content.ReadAsByteArrayAsync();
        var repeatedXlsxResponse = await client.GetAsync($"/api/v1/reports/full-statement-pack.xlsx?{exportQuery}");
        Assert.Equal(HttpStatusCode.OK, repeatedXlsxResponse.StatusCode);
        Assert.Equal(xlsxBytes, await repeatedXlsxResponse.Content.ReadAsByteArrayAsync());

        string workbookText;
        using (var archive = new ZipArchive(new MemoryStream(xlsxBytes), ZipArchiveMode.Read))
        {
            workbookText = string.Join("\n", archive.Entries
                .Where(entry => entry.FullName.StartsWith("xl/worksheets/", StringComparison.Ordinal))
                .Select(entry =>
                {
                    using var reader = new StreamReader(entry.Open());
                    return reader.ReadToEnd();
                }));
        }
        Assert.Contains(snapshotHash, workbookText);
        Assert.Contains(snapshotIssueStatus, workbookText);
        var sealedAssetsText = sealedAssets.ToString("G29", System.Globalization.CultureInfo.InvariantCulture);
        var sealedRevenueText = sealedRevenue.ToString("G29", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains(sealedAssetsText, workbookText);
        Assert.Contains(sealedRevenueText, workbookText);

        var pdfResponse = await client.GetAsync($"/api/v1/reports/full-statement-pack.pdf?{exportQuery}");
        Assert.Equal(HttpStatusCode.OK, pdfResponse.StatusCode);
        Assert.Equal("application/pdf", pdfResponse.Content.Headers.ContentType?.MediaType);
        var pdfBytes = await pdfResponse.Content.ReadAsByteArrayAsync();
        var repeatedPdfResponse = await client.GetAsync($"/api/v1/reports/full-statement-pack.pdf?{exportQuery}");
        Assert.Equal(HttpStatusCode.OK, repeatedPdfResponse.StatusCode);
        Assert.Equal(pdfBytes, await repeatedPdfResponse.Content.ReadAsByteArrayAsync());
        var pdfText = Encoding.ASCII.GetString(pdfBytes);
        Assert.Contains(snapshotHash, pdfText);
        Assert.Contains(snapshotIssueStatus.Replace('—', '-').Replace('–', '-'), pdfText);
        Assert.Contains($"TotalAssets: {sealedAssetsText}", pdfText);
        Assert.Contains($"TotalIncome: {sealedRevenueText}", pdfText);

        var mismatchedSnapshotPeriod = await client.GetAsync(
            $"/api/v1/reports/full-statement-pack.xlsx?from=2026-01-01&to=2026-02-28&snapshotHash={snapshotHash}");
        Assert.Equal(HttpStatusCode.BadRequest, mismatchedSnapshotPeriod.StatusCode);

        // A tenant member cannot switch the company claim to a sibling legal entity.
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", AccessToken(tenantId, subsidiaryId, permissions));
        var crossCompany = await client.GetAsync(
            "/api/v1/reports/management-performance?from=2026-01-01&to=2026-01-31&compareFrom=2025-01-01&compareTo=2025-01-31");
        Assert.Equal(HttpStatusCode.Unauthorized, crossCompany.StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", AccessToken(tenantId, parentId, """["reports.financial.read"]""",
                readOnlyRoleId, "Financial Report Reader", readOnlyUserId));
        var deniedGroup = await client.GetAsync(
            "/api/v1/group/consolidated-income-statement?from=2026-01-01&to=2026-01-31");
        Assert.Equal(HttpStatusCode.Forbidden, deniedGroup.StatusCode);
        var deniedGroupCashFlow = await client.GetAsync(
            "/api/v1/group/consolidated-cash-flow-statement?from=2026-01-01&to=2026-01-31");
        Assert.Equal(HttpStatusCode.Forbidden, deniedGroupCashFlow.StatusCode);
        var deniedExport = await client.GetAsync(
            "/api/v1/reports/full-statement-pack.pdf?from=2026-01-01&to=2026-01-31");
        Assert.Equal(HttpStatusCode.Forbidden, deniedExport.StatusCode);

        // A posted movement to an equity account that is not independently classified as
        // share capital must not be absorbed into a calculated "other movement" residual.
        await using (var unexplainedEquitySeed = db.NewContext(null))
        {
            var unexplained = new JournalEntry
            {
                CompanyId = parentId, EntryNo = "P-2026-UNEXPLAINED-EQUITY",
                Description = "Unclassified equity movement must fail group reconciliation",
                EntryDate = new DateTime(2026, 1, 27), PeriodId = parentPeriod2026,
                Source = JournalSource.Manual, Status = JournalStatus.Posted
            };
            unexplainedEquitySeed.JournalEntries.Add(unexplained);
            unexplainedEquitySeed.JournalLines.AddRange(
                new JournalLine { JournalEntryId = unexplained.Id, GlAccountId = parentCashId,
                    Debit = 5m, Credit = 0m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 5m, BaseCredit = 0m },
                new JournalLine { JournalEntryId = unexplained.Id, GlAccountId = parentEquityId,
                    Debit = 0m, Credit = 5m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 0m, BaseCredit = 5m });
            await unexplainedEquitySeed.SaveChangesAsync();
        }
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", AccessToken(tenantId, parentId, permissions));
        var unexplainedEquityPackResponse = await client.GetAsync(groupPackUrl);
        Assert.Equal(HttpStatusCode.OK, unexplainedEquityPackResponse.StatusCode);
        var unexplainedEquityPack = await unexplainedEquityPackResponse.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        var unexplainedEquity = unexplainedEquityPack.GetProperty("report").GetProperty("changesInEquity");
        Assert.False(unexplainedEquity.GetProperty("isReconciled").GetBoolean());
        Assert.Equal(baselineEquityDifference + 5m,
            unexplainedEquity.GetProperty("reconciliationDifference").GetDecimal());
        Assert.Contains(unexplainedEquity.GetProperty("reviewExceptions").EnumerateArray(),
            x => x.GetString()!.Contains("not supported by independently evidenced equity transactions", StringComparison.Ordinal));

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", AccessToken(outsideTenantId, outsideCompanyId, permissions));
        var crossTenant = await client.GetAsync(
            "/api/v1/reports/management-performance?from=2026-01-01&to=2026-01-31&compareFrom=2025-01-01&compareTo=2025-01-31");

        Assert.Equal(HttpStatusCode.Unauthorized, crossTenant.StatusCode);

        // Exercise the AP reversal route through the authenticated API host, not a direct service call.
        var apSupplierId = Guid.NewGuid();
        var apExpenseId = Guid.NewGuid();
        var apControlId = Guid.NewGuid();
        var apVatInputId = Guid.NewGuid();
        var apWhtPayableId = Guid.NewGuid();
        await using (var apSeed = db.NewContext(null))
        {
            apSeed.Suppliers.Add(new Supplier
            {
                Id = apSupplierId, CompanyId = parentId, Code = "API-REV-SUP",
                Name = "Authenticated reversal supplier", Currency = "USD"
            });
            apSeed.GlAccounts.AddRange(
                new GlAccount { Id = apExpenseId, CompanyId = parentId, Code = "REV-5200", Name = "Reversal expense", Type = GlAccountType.Expense, Currency = "USD" },
                new GlAccount { Id = apControlId, CompanyId = parentId, Code = "REV-2100", Name = "Reversal payables", Type = GlAccountType.Liability, Currency = "USD" },
                new GlAccount { Id = apVatInputId, CompanyId = parentId, Code = "REV-1150", Name = "Reversal VAT input", Type = GlAccountType.Asset, Currency = "USD" },
                new GlAccount { Id = apWhtPayableId, CompanyId = parentId, Code = "REV-2200", Name = "Reversal WHT payable", Type = GlAccountType.Liability, Currency = "USD" });
            await apSeed.SaveChangesAsync();
        }
        Guid apiReversalInvoiceId;
        await using (var apPostingContext = db.NewContext(parentId, userId))
        {
            var apAudit = new ApexERP.Application.Services.AuditService(apPostingContext);
            var apGl = new ApexERP.Application.Services.GlPostingService(apPostingContext, apAudit, new ApexERP.Application.Services.JournalControlOptions());
            var apService = new ApexERP.Application.Services.ApService(apPostingContext, apGl);
            var apInvoice = await apService.CreateInvoiceAsync(parentId, apSupplierId, new DateTime(2026, 2, 10),
                "USD", 1m, new[] { new ApexERP.Application.Services.ApInvoiceLineRequest("API reversal test", 1m, 45m, null, apExpenseId) });
            await apService.PostInvoiceAsync(parentId, apInvoice.Id, apControlId, apVatInputId, apWhtPayableId);
            apiReversalInvoiceId = apInvoice.Id;
        }
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", AccessToken(tenantId, parentId, """["reports.financial.read"]""", readOnlyRoleId, "Financial Report Reader", readOnlyUserId));
        var deniedApReversal = await client.PostAsJsonAsync(
            $"/api/v1/ap/invoices/{apiReversalInvoiceId}/reverse",
            new { reversalDate = new DateTime(2026, 2, 11), reason = "Permission denial acceptance." });
        Assert.Equal(HttpStatusCode.Forbidden, deniedApReversal.StatusCode);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", AccessToken(tenantId, parentId, permissions));
        var apiReversalResponse = await client.PostAsJsonAsync(
            $"/api/v1/ap/invoices/{apiReversalInvoiceId}/reverse",
            new { reversalDate = new DateTime(2026, 2, 11), reason = "Authenticated API acceptance reversal." });
        Assert.Equal(HttpStatusCode.OK, apiReversalResponse.StatusCode);
        var apiReversalPayload = await apiReversalResponse.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.True(apiReversalPayload.TryGetProperty("reversalJournalEntryId", out var apiReversalJournalId));
        Assert.NotEqual(Guid.Empty, apiReversalJournalId.GetGuid());
        await using (var apVerify = db.NewContext(parentId))
        {
            var reversed = await apVerify.ApInvoices.SingleAsync(x => x.Id == apiReversalInvoiceId);
            Assert.Equal(InvoiceStatus.Cancelled, reversed.Status);
            Assert.NotNull(reversed.ReversalJournalEntryId);
            Assert.NotNull(reversed.ReversedBy);
        }
    }
}
