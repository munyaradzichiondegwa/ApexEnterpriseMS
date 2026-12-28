using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class BankReconciliationEvidenceIntegrationTests
{
    [PostgresFact]
    public async Task Bank_reconciliation_cannot_be_certified_after_cashbook_evidence_changes()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var bankAccountId = Guid.NewGuid();
        var bankGlAccountId = Guid.NewGuid();
        var preparer = Guid.NewGuid();
        var reviewer = Guid.NewGuid();
        var statementDate = new DateTime(2026, 12, 10);

        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Bank reconciliation evidence company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.GlAccounts.Add(new GlAccount
            {
                Id = bankGlAccountId, CompanyId = companyId, Code = "1000",
                Name = "Operating bank", Type = GlAccountType.Asset,
                Currency = "USD", IsActive = true, IsPostable = true, IsBankAccount = true
            });
            seed.BankAccounts.Add(new BankAccount
            {
                Id = bankAccountId, CompanyId = companyId, Name = "Operating bank",
                AccountNo = "BANK-REC-001", BankName = "Test Bank", Currency = "USD",
                GlAccountId = bankGlAccountId
            });
            seed.BankTransactions.Add(new BankTransaction
            {
                CompanyId = companyId, BankAccountId = bankAccountId,
                TransactionDate = statementDate, Description = "First cashbook item",
                Debit = 10m, Credit = 0m, Reference = "BANK-ITEM-001"
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId);
        var audit = new AuditService(ctx);
        var settings = new SettingsService(ctx);
        var governance = new GovernanceService(ctx, audit, settings);
        var gl = new GlPostingService(ctx, audit, new JournalControlOptions());
        var service = new ReconciliationService(ctx, gl, governance, settings, audit);

        var prepared = await service.PrepareBankReconciliationAsync(companyId, bankAccountId,
            statementDate, 10m, "Prepared from the bank statement", preparer);
        Assert.Equal(0m, prepared.Difference);

        ctx.BankTransactions.Add(new BankTransaction
        {
            CompanyId = companyId, BankAccountId = bankAccountId,
            TransactionDate = statementDate, Description = "Late cashbook item",
            Debit = 5m, Credit = 0m, Reference = "BANK-ITEM-002"
        });
        await ctx.SaveChangesAsync();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CertifyBankReconciliationAsync(companyId, prepared.Id, reviewer,
                "The original preparation is stale."));
        Assert.Contains("changed after preparation", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Draft", (await ctx.BankReconciliations.SingleAsync(x => x.Id == prepared.Id)).Status);
    }
}
