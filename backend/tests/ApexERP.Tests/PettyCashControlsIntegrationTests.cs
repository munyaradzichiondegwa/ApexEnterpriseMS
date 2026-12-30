using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Xunit;

namespace ApexERP.Tests;

public sealed class PettyCashControlsIntegrationTests
{
    [PostgresFact]
    public async Task Petty_cash_fund_and_voucher_require_correct_postable_company_account_types()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var cashControlId = Guid.NewGuid();
        var expenseId = Guid.NewGuid();
        var liabilityId = Guid.NewGuid();
        await using var seed = db.NewContext(companyId);
        seed.Companies.Add(new Company
        {
            Id = companyId, Name = "Petty cash controls company",
            BaseCurrency = "ZWG", FunctionalCurrency = "ZWG"
        });
        seed.GlAccounts.AddRange(
            new GlAccount { Id = cashControlId, CompanyId = companyId, Code = "1010", Name = "Petty cash", Type = GlAccountType.Asset, Currency = "ZWG", IsActive = true, IsPostable = true },
            new GlAccount { Id = expenseId, CompanyId = companyId, Code = "6100", Name = "Office expense", Type = GlAccountType.Expense, Currency = "ZWG", IsActive = true, IsPostable = true },
            new GlAccount { Id = liabilityId, CompanyId = companyId, Code = "2100", Name = "Trade payable", Type = GlAccountType.Liability, Currency = "ZWG", IsActive = true, IsPostable = true });
        await seed.SaveChangesAsync();

        await using var ctx = db.NewContext(companyId);
        var audit = new AuditService(ctx);
        var settings = new SettingsService(ctx);
        var governance = new GovernanceService(ctx, audit, settings);
        var service = new ReconciliationService(ctx,
            new GlPostingService(ctx, audit, new JournalControlOptions()), governance, settings, audit);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateFundAsync(companyId, "Invalid fund", liabilityId, 100m, null, Guid.NewGuid()));

        var fund = await service.CreateFundAsync(companyId, "Office petty cash", cashControlId,
            100m, null, Guid.NewGuid());
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateVoucherAsync(companyId, fund.Id, new DateTime(2026, 12, 10),
                20m, liabilityId, "Invalid liability posting", Guid.NewGuid()));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateVoucherAsync(companyId, fund.Id, default,
                20m, expenseId, "Missing voucher date", Guid.NewGuid()));
    }
    [PostgresFact]
    public async Task Petty_cash_replenishment_posts_in_company_functional_currency()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var cashControlId = Guid.NewGuid();
        var bankGlId = Guid.NewGuid();
        var fundId = Guid.NewGuid();
        var openingJournalId = Guid.NewGuid();
        await using (var seed = db.NewContext(companyId))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId, Name = "ZWG petty cash tenant"
            });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "ZWG petty cash company",
                BaseCurrency = "ZWG", FunctionalCurrency = "ZWG"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31)
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = cashControlId, CompanyId = companyId, Code = "1010", Name = "Petty cash", Type = GlAccountType.Asset, Currency = "ZWG", IsActive = true, IsPostable = true },
                new GlAccount { Id = bankGlId, CompanyId = companyId, Code = "1000", Name = "Operating bank", Type = GlAccountType.Asset, Currency = "ZWG", IsActive = true, IsPostable = true, IsBankAccount = true });
            seed.BankAccounts.Add(new BankAccount { Id = Guid.NewGuid(), CompanyId = companyId, Name = "Operating bank", AccountNo = "PC-001", BankName = "Test Bank", Currency = "ZWG", GlAccountId = bankGlId });
            seed.PettyCashFunds.Add(new PettyCashFund
            {
                Id = fundId, CompanyId = companyId, Name = "Office petty cash",
                GlAccountId = cashControlId, ImprestAmount = 100m, IsActive = true
            });
            seed.JournalEntries.Add(new JournalEntry
            {
                Id = openingJournalId, CompanyId = companyId, PeriodId = periodId,
                EntryNo = "OPEN-PC-001", EntryDate = new DateTime(2026, 12, 1),
                Source = JournalSource.Manual, Status = JournalStatus.Posted
            });
            seed.JournalLines.AddRange(
                new JournalLine { JournalEntryId = openingJournalId, GlAccountId = cashControlId, Debit = 40m, BaseDebit = 40m, Currency = "ZWG", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = openingJournalId, GlAccountId = bankGlId, Credit = 40m, BaseCredit = 40m, Currency = "ZWG", ExchangeRate = 1m });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, tenantId: tenantId);
        var audit = new AuditService(ctx);
        var settings = new SettingsService(ctx);
        var governance = new GovernanceService(ctx, audit, settings);
        var service = new ReconciliationService(ctx,
            new GlPostingService(ctx, audit, new JournalControlOptions()), governance, settings, audit);
        var journal = await service.ReplenishFundAsync(companyId, fundId, bankGlId,
            new DateTime(2026, 12, 15), Guid.NewGuid());

        Assert.Equal(2, journal.Lines.Count);
        Assert.All(journal.Lines, line => Assert.Equal("ZWG", line.Currency));
        Assert.Equal(60m, journal.Lines.Single(x => x.GlAccountId == cashControlId).Debit);
        Assert.Equal(60m, journal.Lines.Single(x => x.GlAccountId == bankGlId).Credit);
    }

}
