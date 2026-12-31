using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class DividendPaymentBankCashbookIntegrationTests
{
    [PostgresFact]
    public async Task Dividend_payment_posts_one_linked_bank_cashbook_movement()
    {
        await using var database = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var retainedEarningsId = Guid.NewGuid();
        var dividendsPayableId = Guid.NewGuid();
        var bankGlAccountId = Guid.NewGuid();
        var bankAccountId = Guid.NewGuid();
        var paymentDate = new DateTime(2026, 12, 29, 0, 0, 0, DateTimeKind.Utc);

        await using var context = database.NewContext(companyId, tenantId: tenantId);
        context.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Test tenant" });
        context.Companies.Add(new Company
        {
            Id = companyId, TenantId = tenantId,
            Name = "Dividend cashbook test company",
            BaseCurrency = "USD",
            FunctionalCurrency = "USD"
        });
        context.GlAccounts.AddRange(
            new GlAccount
            {
                Id = retainedEarningsId, CompanyId = companyId, Code = "3100",
                Name = "Retained earnings", Type = GlAccountType.Equity, Currency = "USD"
            },
            new GlAccount
            {
                Id = dividendsPayableId, CompanyId = companyId, Code = "3200",
                Name = "Dividends payable", Type = GlAccountType.Liability, Currency = "USD"
            },
            new GlAccount
            {
                Id = bankGlAccountId, CompanyId = companyId, Code = "1010",
                Name = "Operating bank", Type = GlAccountType.Asset, Currency = "USD",
                IsBankAccount = true
            });
        context.BankAccounts.Add(new BankAccount
        {
            Id = bankAccountId, CompanyId = companyId, Name = "Operating bank",
            AccountNo = "DIV-BANK-001", BankName = "Test Bank", Currency = "USD",
            GlAccountId = bankGlAccountId
        });
        await context.SaveChangesAsync();

        var audit = new AuditService(context);
        var service = new DividendService(context,
            new GlPostingService(context, audit, new JournalControlOptions()), audit);
        var declaration = await service.DeclareAsync(companyId, paymentDate, 125m, "USD",
            retainedEarningsId, dividendsPayableId);
        var paid = await service.PayAsync(companyId, declaration.Id, paymentDate,
            dividendsPayableId, bankAccountId);

        Assert.True(paid.IsPaid);
        Assert.Equal(paymentDate, paid.PaymentDate);
        Assert.NotNull(paid.PaymentJournalEntryId);

        var bankMovement = await context.BankTransactions.SingleAsync(x =>
            x.CompanyId == companyId && x.JournalEntryId == paid.PaymentJournalEntryId);
        Assert.Equal(bankAccountId, bankMovement.BankAccountId);
        Assert.Equal(paymentDate, bankMovement.TransactionDate);
        Assert.Equal(125m, bankMovement.Debit);
        Assert.Equal(0m, bankMovement.Credit);
        Assert.False(bankMovement.IsReconciled);
        Assert.Equal($"DIV-{declaration.Id:N}", bankMovement.Reference);

        var paymentJournal = await context.JournalEntries.SingleAsync(x =>
            x.CompanyId == companyId && x.Id == paid.PaymentJournalEntryId);
        Assert.Equal(JournalSource.Bank, paymentJournal.Source);
        Assert.Equal(bankMovement.Reference, paymentJournal.Reference);

        var secondDeclaration = await service.DeclareAsync(companyId, paymentDate, 50m, "USD",
            retainedEarningsId, dividendsPayableId);
        var secondDeclarationJournalId = secondDeclaration.DeclarationJournalEntryId!.Value;
        var secondDeclarationJournal = await context.JournalEntries.SingleAsync(x =>
            x.Id == secondDeclarationJournalId);
        context.JournalEntries.Add(new JournalEntry
        {
            Id = Guid.NewGuid(), CompanyId = companyId, PeriodId = secondDeclarationJournal.PeriodId,
            EntryNo = "DIV-DECLARATION-INVALID-REVERSAL",
            Reference = "DIV-DECLARATION-INVALID-REVERSAL",
            EntryDate = paymentDate, Source = JournalSource.Manual,
            Status = JournalStatus.Posted, ReversalOfId = secondDeclarationJournalId
        });
        await context.SaveChangesAsync();
        var reversalError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.PayAsync(companyId, secondDeclaration.Id, paymentDate,
                dividendsPayableId, bankAccountId));
        Assert.Contains("reversal record", reversalError.Message, StringComparison.OrdinalIgnoreCase);
        var unpaidDeclaration = await context.DividendDeclarations.SingleAsync(x => x.Id == secondDeclaration.Id);
        Assert.False(unpaidDeclaration.IsPaid);
        Assert.Null(unpaidDeclaration.PaymentJournalEntryId);
    }

    [PostgresFact]
    public async Task Dividend_payment_fails_closed_when_the_bank_GL_has_no_unique_register_mapping()
    {
        await using var database = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var retainedEarningsId = Guid.NewGuid();
        var dividendsPayableId = Guid.NewGuid();
        var bankGlAccountId = Guid.NewGuid();
        var paymentDate = new DateTime(2026, 12, 29, 0, 0, 0, DateTimeKind.Utc);

        await using var context = database.NewContext(companyId, tenantId: tenantId);
        context.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Test tenant" });
        context.Companies.Add(new Company
        {
            Id = companyId, TenantId = tenantId,
            Name = "Dividend cashbook missing mapping test",
            BaseCurrency = "USD",
            FunctionalCurrency = "USD"
        });
        context.GlAccounts.AddRange(
            new GlAccount
            {
                Id = retainedEarningsId, CompanyId = companyId, Code = "3100",
                Name = "Retained earnings", Type = GlAccountType.Equity, Currency = "USD"
            },
            new GlAccount
            {
                Id = dividendsPayableId, CompanyId = companyId, Code = "3200",
                Name = "Dividends payable", Type = GlAccountType.Liability, Currency = "USD"
            },
            new GlAccount
            {
                Id = bankGlAccountId, CompanyId = companyId, Code = "1010",
                Name = "Operating bank", Type = GlAccountType.Asset, Currency = "USD",
                IsBankAccount = true
            });
        await context.SaveChangesAsync();

        var audit = new AuditService(context);
        var service = new DividendService(context,
            new GlPostingService(context, audit, new JournalControlOptions()), audit);
        var declaration = await service.DeclareAsync(companyId, paymentDate, 125m, "USD",
            retainedEarningsId, dividendsPayableId);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.PayAsync(companyId, declaration.Id, paymentDate, dividendsPayableId, bankGlAccountId));
        Assert.Contains("registered bank account in the active company", error.Message);

        var persisted = await context.DividendDeclarations.SingleAsync(x => x.Id == declaration.Id);
        Assert.False(persisted.IsPaid);
        Assert.Null(persisted.PaymentJournalEntryId);
        Assert.Empty(await context.BankTransactions.Where(x => x.CompanyId == companyId).ToListAsync());
        Assert.Single(await context.JournalEntries.Where(x =>
            x.CompanyId == companyId && x.Source == JournalSource.Manual).ToListAsync());
    }
}
