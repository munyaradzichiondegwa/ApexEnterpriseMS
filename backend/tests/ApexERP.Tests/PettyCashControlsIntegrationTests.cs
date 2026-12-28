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
}
