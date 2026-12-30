using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class PettyCashBankCashbookIntegrationTests
{
    [PostgresFact]
    public async Task Petty_cash_replenishment_posts_linked_unreconciled_bank_movement()
    {
        await using var database = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var bankGlId = Guid.NewGuid();
        var pettyCashGlId = Guid.NewGuid();
        var bankAccountId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var date = new DateTime(2026, 12, 29, 0, 0, 0, DateTimeKind.Utc);

        await using var context = database.NewContext(companyId, userId, tenantId);
        context.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Test tenant" });
        context.Companies.Add(new Company
        {
            Id = companyId, TenantId = tenantId,
            Name = "Petty cash bank-link test company",
            BaseCurrency = "USD",
            FunctionalCurrency = "USD"
        });
        context.GlAccounts.AddRange(
            new GlAccount
            {
                Id = bankGlId, CompanyId = companyId, Code = "1010",
                Name = "Operating bank", Type = GlAccountType.Asset,
                Currency = "USD", IsBankAccount = true
            },
            new GlAccount
            {
                Id = pettyCashGlId, CompanyId = companyId, Code = "1020",
                Name = "Petty cash float", Type = GlAccountType.Asset, Currency = "USD"
            });
        context.BankAccounts.Add(new BankAccount
        {
            Id = bankAccountId, CompanyId = companyId, Name = "Operating bank",
            AccountNo = "PETTY-BANK-001", BankName = "Test Bank",
            Currency = "USD", GlAccountId = bankGlId
        });
        await context.SaveChangesAsync();

        var audit = new AuditService(context);
        var settings = new SettingsService(context);
        var gl = new GlPostingService(context, audit, new JournalControlOptions());
        var governance = new GovernanceService(context, audit, settings);
        var service = new ReconciliationService(context, gl, governance, settings, audit);
        var fund = await service.CreateFundAsync(companyId, "Office float", pettyCashGlId,
            200m, null, userId);

        var journal = await service.ReplenishFundAsync(companyId, fund.Id, bankGlId, date, userId);

        var movement = await context.BankTransactions.SingleAsync(x =>
            x.CompanyId == companyId && x.JournalEntryId == journal.Id);
        Assert.Equal(bankAccountId, movement.BankAccountId);
        Assert.Equal(date.Date, movement.TransactionDate.Date);
        Assert.Equal(200m, movement.Debit);
        Assert.Equal(0m, movement.Credit);
        Assert.False(movement.IsReconciled);
        Assert.Equal($"PCR-{fund.Id.ToString("N")[..6]}-{date:yyyyMMdd}", movement.Reference);
        Assert.Equal(movement.Reference, journal.Reference);
    }

    [PostgresFact]
    public async Task Petty_cash_replenishment_fails_closed_without_a_registered_bank_mapping()
    {
        await using var database = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var bankGlId = Guid.NewGuid();
        var pettyCashGlId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var date = new DateTime(2026, 12, 29, 0, 0, 0, DateTimeKind.Utc);

        await using var context = database.NewContext(companyId, userId, tenantId);
        context.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Test tenant" });
        context.Companies.Add(new Company
        {
            Id = companyId, TenantId = tenantId,
            Name = "Petty cash missing bank-link test company",
            BaseCurrency = "USD",
            FunctionalCurrency = "USD"
        });
        context.GlAccounts.AddRange(
            new GlAccount
            {
                Id = bankGlId, CompanyId = companyId, Code = "1010",
                Name = "Operating bank", Type = GlAccountType.Asset,
                Currency = "USD", IsBankAccount = true
            },
            new GlAccount
            {
                Id = pettyCashGlId, CompanyId = companyId, Code = "1020",
                Name = "Petty cash float", Type = GlAccountType.Asset, Currency = "USD"
            });
        await context.SaveChangesAsync();

        var audit = new AuditService(context);
        var settings = new SettingsService(context);
        var gl = new GlPostingService(context, audit, new JournalControlOptions());
        var governance = new GovernanceService(context, audit, settings);
        var service = new ReconciliationService(context, gl, governance, settings, audit);
        var fund = await service.CreateFundAsync(companyId, "Office float", pettyCashGlId,
            200m, null, userId);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ReplenishFundAsync(companyId, fund.Id, bankGlId, date, userId));
        Assert.Contains("exactly one registered bank account", error.Message);
        Assert.Empty(await context.BankTransactions.Where(x => x.CompanyId == companyId).ToListAsync());
        Assert.Empty(await context.JournalEntries.Where(x => x.CompanyId == companyId).ToListAsync());
    }
}
