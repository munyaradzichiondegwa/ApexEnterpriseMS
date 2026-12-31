using ApexERP.Infrastructure.Data;
using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class FinancialSourceConfigurationLockIntegrationTests
{
    [PostgresFact]
    public async Task Accrual_prepayment_and_revenue_contract_capture_share_the_company_configuration_lock()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var expenseId = Guid.NewGuid();
        var liabilityId = Guid.NewGuid();
        var prepaidAssetId = Guid.NewGuid();
        var receivableId = Guid.NewGuid();
        var contractLiabilityId = Guid.NewGuid();
        var incomeId = Guid.NewGuid();
        var date = new DateTime(2026, 12, 20);

        await using (var seed = db.NewContext(companyId, tenantId: companyId))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = companyId, Name = "Test tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = companyId, Name = "Financial source configuration-lock company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Customers.Add(new Customer
            {
                Id = customerId, CompanyId = companyId, Code = "FIN-LOCK-CUSTOMER",
                Name = "Financial source customer", Currency = "USD", IsActive = true
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = expenseId, CompanyId = companyId, Code = "6100", Name = "Expense", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = liabilityId, CompanyId = companyId, Code = "2200", Name = "Accrued liability", Type = GlAccountType.Liability, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = prepaidAssetId, CompanyId = companyId, Code = "1500", Name = "Prepaid asset", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = receivableId, CompanyId = companyId, Code = "1100", Name = "Receivable", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = contractLiabilityId, CompanyId = companyId, Code = "2300", Name = "Contract liability", Type = GlAccountType.Liability, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = incomeId, CompanyId = companyId, Code = "4100", Name = "Revenue", Type = GlAccountType.Income, Currency = "USD", IsActive = true, IsPostable = true });
            await seed.SaveChangesAsync();
        }

        await using var blocker = db.NewContext(companyId, userId, companyId);
        await using var held = await blocker.Database.BeginTransactionAsync();
        await blocker.AcquireCompanyAccountingConfigurationLockAsync(companyId);

        async Task<AccrualSchedule> CreateAccrual()
        {
            await using var context = db.NewContext(companyId, userId, companyId);
            var audit = new AuditService(context);
            var settings = new SettingsService(context);
            var gl = new GlPostingService(context, audit, new JournalControlOptions());
            var governance = new GovernanceService(context, audit, settings);
            return await new AccrualService(context, gl, governance, audit).CreateAsync(
                companyId, "Configuration-lock accrual", 100m, "USD", date,
                expenseId, liabilityId, null, false, null, userId);
        }

        async Task<PrepaymentSchedule> CreatePrepayment()
        {
            await using var context = db.NewContext(companyId, userId, companyId);
            var audit = new AuditService(context);
            var settings = new SettingsService(context);
            var gl = new GlPostingService(context, audit, new JournalControlOptions());
            var governance = new GovernanceService(context, audit, settings);
            return await new PrepaymentService(context, gl, governance, audit).CreateAsync(
                companyId, "Configuration-lock prepayment", 120m, "USD", date, 12,
                prepaidAssetId, expenseId, null, null, userId);
        }

        async Task<RevenueContract> CreateRevenue()
        {
            await using var context = db.NewContext(companyId, userId, companyId);
            var audit = new AuditService(context);
            var settings = new SettingsService(context);
            var gl = new GlPostingService(context, audit, new JournalControlOptions());
            var governance = new GovernanceService(context, audit, settings);
            var obligations = new[]
            {
                new ObligationRequest("Support", 100m, "PointInTime", date, null, incomeId)
            };
            return await new RevenueService(context, gl, governance, audit).CreateContractAsync(
                companyId, "FIN-LOCK-REV-001", customerId, date, null, 100m, "USD",
                receivableId, contractLiabilityId, null, obligations, userId);
        }

        var accrual = CreateAccrual();
        var prepayment = CreatePrepayment();
        var revenue = CreateRevenue();
        await Task.Delay(200);
        Assert.False(accrual.IsCompleted);
        Assert.False(prepayment.IsCompleted);
        Assert.False(revenue.IsCompleted);

        await using (var changeMasterData = db.NewContext(companyId, userId, companyId))
        {
            var accounts = await changeMasterData.GlAccounts
                .Where(x => x.CompanyId == companyId && (x.Id == expenseId || x.Id == incomeId))
                .ToListAsync();
            foreach (var account in accounts) account.IsActive = false;
            await changeMasterData.SaveChangesAsync();
        }

        await held.CommitAsync();
        var accrualError = await Assert.ThrowsAsync<InvalidOperationException>(() => accrual);
        var prepaymentError = await Assert.ThrowsAsync<InvalidOperationException>(() => prepayment);
        var revenueError = await Assert.ThrowsAsync<InvalidOperationException>(() => revenue);
        Assert.Contains("active", accrualError.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("active", prepaymentError.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("active", revenueError.Message, StringComparison.OrdinalIgnoreCase);

        await using var verify = db.NewContext(companyId, userId, companyId);
        Assert.Empty(await verify.AccrualSchedules.Where(x => x.CompanyId == companyId).ToListAsync());
        Assert.Empty(await verify.PrepaymentSchedules.Where(x => x.CompanyId == companyId).ToListAsync());
        Assert.Empty(await verify.RevenueContracts.Where(x => x.CompanyId == companyId).ToListAsync());
    }
    [PostgresFact]
    public async Task Accrual_prepayment_and_revenue_contract_default_to_functional_currency_and_accept_foreign_currency_with_dated_rates()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var expenseId = Guid.NewGuid();
        var liabilityId = Guid.NewGuid();
        var prepaidAssetId = Guid.NewGuid();
        var receivableId = Guid.NewGuid();
        var contractLiabilityId = Guid.NewGuid();
        var incomeId = Guid.NewGuid();
        var date = new DateTime(2026, 12, 20);

        await using (var seed = db.NewContext(companyId, tenantId: companyId))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = companyId, Name = "Test tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = companyId, Name = "Functional-currency schedule defaults",
                BaseCurrency = "ZWG", FunctionalCurrency = "ZWG"
            });
            seed.Customers.Add(new Customer
            {
                Id = customerId, CompanyId = companyId, Code = "SCHEDULE-CUSTOMER",
                Name = "Schedule customer", Currency = "ZWG", IsActive = true
            });
            seed.ExchangeRates.Add(new ExchangeRate
            {
                CompanyId = companyId, FromCurrency = "USD", ToCurrency = "ZWG",
                RateDate = date, Rate = 26m, RateSource = "Schedule transaction-date rate",
                SourceReference = "SCHEDULE-FX-2026-12-20", ApprovedBy = Guid.NewGuid(), ApprovedAt = DateTime.UtcNow
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = expenseId, CompanyId = companyId, Code = "6100", Name = "Expense", Type = GlAccountType.Expense, Currency = "ZWG", IsActive = true, IsPostable = true },
                new GlAccount { Id = liabilityId, CompanyId = companyId, Code = "2200", Name = "Accrued liability", Type = GlAccountType.Liability, Currency = "ZWG", IsActive = true, IsPostable = true },
                new GlAccount { Id = prepaidAssetId, CompanyId = companyId, Code = "1500", Name = "Prepaid asset", Type = GlAccountType.Asset, Currency = "ZWG", IsActive = true, IsPostable = true },
                new GlAccount { Id = receivableId, CompanyId = companyId, Code = "1100", Name = "Receivable", Type = GlAccountType.Asset, Currency = "ZWG", IsActive = true, IsPostable = true },
                new GlAccount { Id = contractLiabilityId, CompanyId = companyId, Code = "2300", Name = "Contract liability", Type = GlAccountType.Liability, Currency = "ZWG", IsActive = true, IsPostable = true },
                new GlAccount { Id = incomeId, CompanyId = companyId, Code = "4100", Name = "Revenue", Type = GlAccountType.Income, Currency = "ZWG", IsActive = true, IsPostable = true });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, userId, companyId);
        var audit = new AuditService(context);
        var settings = new SettingsService(context);
        var gl = new GlPostingService(context, audit, new JournalControlOptions());
        var governance = new GovernanceService(context, audit, settings);
        var accruals = new AccrualService(context, gl, governance, audit);
        var prepayments = new PrepaymentService(context, gl, governance, audit);
        var revenue = new RevenueService(context, gl, governance, audit);

        var accrual = await accruals.CreateAsync(companyId, "ZWG accrual", 100m, null,
            date, expenseId, liabilityId, null, false, null, userId);
        var prepayment = await prepayments.CreateAsync(companyId, "ZWG prepayment", 120m, null,
            date, 12, prepaidAssetId, expenseId, null, null, userId);
        var contract = await revenue.CreateContractAsync(companyId, "SCHEDULE-ZWG-001", customerId,
            date, null, 100m, null, receivableId, contractLiabilityId, null,
            new[] { new ObligationRequest("Support", 100m, "PointInTime", date, null, incomeId) }, userId);

        Assert.Equal("ZWG", accrual.Currency);
        Assert.Equal("ZWG", prepayment.Currency);
        Assert.Equal("ZWG", contract.Currency);

        var foreignAccrual = await accruals.CreateAsync(companyId, "USD accrual with dated FX", 100m, "USD",
            date, expenseId, liabilityId, null, false, null, userId);
        var foreignPrepayment = await prepayments.CreateAsync(companyId, "USD prepayment with dated FX", 120m, "USD",
            date, 12, prepaidAssetId, expenseId, null, null, userId);
        var foreignRevenue = await revenue.CreateContractAsync(companyId, "SCHEDULE-USD-001", customerId, date, null,
            100m, "USD", receivableId, contractLiabilityId, null,
            new[] { new ObligationRequest("Support", 100m, "PointInTime", date, null, incomeId) }, userId);
        Assert.Equal("USD", foreignAccrual.Currency);
        Assert.Equal("USD", foreignPrepayment.Currency);
        Assert.Equal("USD", foreignRevenue.Currency);
    }

    [PostgresFact]
    public async Task Foreign_currency_accrual_prepayment_and_revenue_postings_use_dated_functional_rates()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var expenseId = Guid.NewGuid();
        var liabilityId = Guid.NewGuid();
        var prepaidAssetId = Guid.NewGuid();
        var receivableId = Guid.NewGuid();
        var contractLiabilityId = Guid.NewGuid();
        var incomeId = Guid.NewGuid();
        var date = new DateTime(2026, 12, 20);

        await using (var seed = db.NewContext(companyId, tenantId: companyId))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = companyId, Name = "Test tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = companyId, Name = "Foreign-currency schedules company",
                BaseCurrency = "ZWG", FunctionalCurrency = "ZWG"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
                Status = PeriodStatus.Open
            });
            seed.Customers.Add(new Customer
            {
                Id = customerId, CompanyId = companyId, Code = "FX-SCHEDULE-CUSTOMER",
                Name = "Foreign currency schedule customer", Currency = "USD", IsActive = true
            });
            seed.ExchangeRates.Add(new ExchangeRate
            {
                CompanyId = companyId, FromCurrency = "USD", ToCurrency = "ZWG",
                RateDate = date, Rate = 26m, RateSource = "Approved transaction-date spot rate",
                SourceReference = "FX-SCHEDULE-2026-12-20", ApprovedBy = Guid.NewGuid(), ApprovedAt = DateTime.UtcNow
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = expenseId, CompanyId = companyId, Code = "6100", Name = "Expense", Type = GlAccountType.Expense, Currency = "ZWG", IsActive = true, IsPostable = true },
                new GlAccount { Id = liabilityId, CompanyId = companyId, Code = "2200", Name = "Accrued liability", Type = GlAccountType.Liability, Currency = "ZWG", IsActive = true, IsPostable = true },
                new GlAccount { Id = prepaidAssetId, CompanyId = companyId, Code = "1500", Name = "Prepaid asset", Type = GlAccountType.Asset, Currency = "ZWG", IsActive = true, IsPostable = true },
                new GlAccount { Id = receivableId, CompanyId = companyId, Code = "1100", Name = "Receivable", Type = GlAccountType.Asset, Currency = "ZWG", IsActive = true, IsPostable = true },
                new GlAccount { Id = contractLiabilityId, CompanyId = companyId, Code = "2300", Name = "Contract liability", Type = GlAccountType.Liability, Currency = "ZWG", IsActive = true, IsPostable = true },
                new GlAccount { Id = incomeId, CompanyId = companyId, Code = "4100", Name = "Revenue", Type = GlAccountType.Income, Currency = "ZWG", IsActive = true, IsPostable = true });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, userId, companyId);
        var audit = new AuditService(context);
        var settings = new SettingsService(context);
        var gl = new GlPostingService(context, audit, new JournalControlOptions());
        var governance = new GovernanceService(context, audit, settings);
        var accruals = new AccrualService(context, gl, governance, audit);
        var prepayments = new PrepaymentService(context, gl, governance, audit);
        var revenue = new RevenueService(context, gl, governance, audit);

        var accrual = await accruals.CreateAsync(companyId, "USD accrual", 100m, "USD",
            date, expenseId, liabilityId, null, false, null, userId);
        accrual.Status = "Approved";
        accrual.ApprovedBy = Guid.NewGuid();
        await context.SaveChangesAsync();
        var postedAccrual = await accruals.PostAsync(companyId, accrual.Id, userId);

        var prepayment = await prepayments.CreateAsync(companyId, "USD prepayment", 120m, "USD",
            date, 1, prepaidAssetId, expenseId, null, null, userId);
        prepayment.Status = "Active";
        prepayment.ApprovedBy = Guid.NewGuid();
        await context.SaveChangesAsync();
        var prepaymentResult = await prepayments.RunDueAsync(companyId, new DateTime(2026, 12, 31), userId);
        Assert.Equal(1, prepaymentResult.Posted);

        var contract = await revenue.CreateContractAsync(companyId, "FX-REVENUE-001", customerId,
            date, null, 100m, "USD", receivableId, contractLiabilityId, null,
            new[] { new ObligationRequest("Delivered service", 100m, "PointInTime", date, null, incomeId) }, userId);
        contract.Status = "Active";
        contract.ApprovedBy = Guid.NewGuid();
        await context.SaveChangesAsync();
        await revenue.BillAsync(companyId, contract.Id, 100m, date, userId);
        await revenue.SatisfyPointInTimeAsync(companyId, contract.Id,
            contract.Obligations.Single().Id, date, userId);

        var journalIds = new[]
        {
            postedAccrual.JournalEntryId!.Value,
            (await context.PrepaymentScheduleLines.Where(x => x.PrepaymentScheduleId == prepayment.Id)
                .Select(x => x.JournalEntryId).SingleAsync())!.Value,
            contract.BillingJournalEntryId!.Value,
            contract.Obligations.Single().SatisfactionJournalEntryId!.Value
        };
        var journals = await context.JournalEntries.Include(x => x.Lines)
            .Where(x => journalIds.Contains(x.Id)).ToListAsync();
        Assert.Equal(4, journals.Count);
        foreach (var journal in journals)
        {
            Assert.Equal(2, journal.Lines.Count);
            Assert.All(journal.Lines, line =>
            {
                Assert.Equal("USD", line.Currency);
                Assert.Equal(26m, line.ExchangeRate);
            });
            Assert.Equal(journal.Lines.Sum(x => x.Debit) * 26m,
                journal.Lines.Sum(x => x.BaseDebit));
            Assert.Equal(journal.Lines.Sum(x => x.Credit) * 26m,
                journal.Lines.Sum(x => x.BaseCredit));
        }
    }

}
