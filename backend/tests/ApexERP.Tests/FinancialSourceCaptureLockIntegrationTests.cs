using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class FinancialSourceCaptureLockIntegrationTests
{
    private static ReconciliationService CreateReconciliationService(ApexErpDbContext context)
    {
        var audit = new AuditService(context);
        var governance = new GovernanceService(context, audit, new SettingsService(context));
        return new ReconciliationService(context,
            new GlPostingService(context, audit, new JournalControlOptions()), governance,
            new SettingsService(context), audit);
    }

    [PostgresFact]
    public async Task Petty_cash_voucher_capture_waits_for_company_accounting_configuration_lock()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var fundId = Guid.NewGuid();
        var cashAccountId = Guid.NewGuid();
        var expenseAccountId = Guid.NewGuid();
        var userId = Guid.NewGuid();

        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId,
                Name = "Petty cash voucher lock company",
                BaseCurrency = "USD",
                FunctionalCurrency = "USD"
            });
            seed.GlAccounts.AddRange(
                new GlAccount
                {
                    Id = cashAccountId, CompanyId = companyId, Code = "1010", Name = "Petty cash",
                    Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true
                },
                new GlAccount
                {
                    Id = expenseAccountId, CompanyId = companyId, Code = "6100", Name = "Office expense",
                    Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true
                });
            seed.PettyCashFunds.Add(new PettyCashFund
            {
                Id = fundId, CompanyId = companyId, Name = "Office petty cash",
                GlAccountId = cashAccountId, ImprestAmount = 500m, IsActive = true
            });
            await seed.SaveChangesAsync();
        }

        await using var blocker = db.NewContext(companyId);
        await using var held = await blocker.Database.BeginTransactionAsync();
        await blocker.AcquireCompanyAccountingConfigurationLockAsync(companyId);

        async Task<PettyCashVoucher> Capture()
        {
            await using var context = db.NewContext(companyId);
            return await CreateReconciliationService(context).CreateVoucherAsync(
                companyId, fundId, new DateTime(2026, 12, 30), 50m,
                expenseAccountId, "Lock-protected petty cash voucher", userId);
        }

        var capture = Capture();
        await Task.Delay(150);
        Assert.False(capture.IsCompleted,
            "Petty-cash voucher capture must wait for the shared company-accounting-configuration lock before reading its fund.");

        await using (var deactivate = db.NewContext(companyId))
        {
            var fund = await deactivate.PettyCashFunds.SingleAsync(x => x.Id == fundId);
            fund.IsActive = false;
            await deactivate.SaveChangesAsync();
        }

        await held.CommitAsync();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => capture);
        Assert.Contains("Fund not found", error.Message, StringComparison.OrdinalIgnoreCase);

        await using var verify = db.NewContext(companyId);
        Assert.Empty(await verify.PettyCashVouchers.Where(x => x.CompanyId == companyId).ToListAsync());
    }

    [PostgresFact]
    public async Task Bank_reconciliation_preparation_waits_for_company_accounting_configuration_lock()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var bankAccountId = Guid.NewGuid();
        var bankGlAccountId = Guid.NewGuid();
        var userId = Guid.NewGuid();

        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId,
                Name = "Bank reconciliation lock company",
                BaseCurrency = "USD",
                FunctionalCurrency = "USD"
            });
            seed.GlAccounts.Add(new GlAccount
            {
                Id = bankGlAccountId, CompanyId = companyId, Code = "1000", Name = "Operating bank",
                Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true,
                IsBankAccount = true
            });
            seed.BankAccounts.Add(new BankAccount
            {
                Id = bankAccountId, CompanyId = companyId, Name = "Operating bank",
                AccountNo = "BANK-LOCK-001", BankName = "Test Bank", Currency = "USD",
                GlAccountId = bankGlAccountId, IsActive = true
            });
            await seed.SaveChangesAsync();
        }

        await using var blocker = db.NewContext(companyId);
        await using var held = await blocker.Database.BeginTransactionAsync();
        await blocker.AcquireCompanyAccountingConfigurationLockAsync(companyId);

        async Task<BankReconciliation> Prepare()
        {
            await using var context = db.NewContext(companyId);
            return await CreateReconciliationService(context).PrepareBankReconciliationAsync(
                companyId, bankAccountId, new DateTime(2026, 12, 30), 0m,
                "Lock-protected bank statement", userId);
        }

        var prepare = Prepare();
        await Task.Delay(150);
        Assert.False(prepare.IsCompleted,
            "Bank reconciliation preparation must wait for the shared company-accounting-configuration lock.");

        await held.CommitAsync();
        var reconciliation = await prepare;
        Assert.Equal(bankAccountId, reconciliation.BankAccountId);
        Assert.Equal(0m, reconciliation.Difference);

        await using var verify = db.NewContext(companyId);
        Assert.Single(await verify.BankReconciliations.Where(x => x.CompanyId == companyId).ToListAsync());
    }
}
