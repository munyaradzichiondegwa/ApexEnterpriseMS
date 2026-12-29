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

    [PostgresFact]
    public async Task Bank_reconciliation_does_not_double_count_cashbook_items_already_posted_to_the_GL()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var bankAccountId = Guid.NewGuid();
        var bankGlAccountId = Guid.NewGuid();
        var offsetAccountId = Guid.NewGuid();
        var journalId = Guid.NewGuid();
        var date = new DateTime(2026, 12, 12);
        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company { Id = companyId, Name = "Bank double-count control",
                BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.AccountingPeriods.Add(new AccountingPeriod { Id = periodId, CompanyId = companyId,
                Year = 2026, PeriodNo = 12, StartDate = new DateTime(2026, 12, 1),
                EndDate = new DateTime(2026, 12, 31), Status = PeriodStatus.Open });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = bankGlAccountId, CompanyId = companyId, Code = "1000",
                    Name = "Operating bank", Type = GlAccountType.Asset, Currency = "USD",
                    IsActive = true, IsPostable = true, IsBankAccount = true },
                new GlAccount { Id = offsetAccountId, CompanyId = companyId, Code = "4000",
                    Name = "Receipt clearing", Type = GlAccountType.Income, Currency = "USD",
                    IsActive = true, IsPostable = true });
            seed.BankAccounts.Add(new BankAccount { Id = bankAccountId, CompanyId = companyId,
                Name = "Operating bank", AccountNo = "BANK-DOUBLE-001", BankName = "Test Bank",
                Currency = "USD", GlAccountId = bankGlAccountId });
            seed.JournalEntries.Add(new JournalEntry { Id = journalId, CompanyId = companyId,
                PeriodId = periodId, EntryNo = "BANK-DOUBLE-001", EntryDate = date,
                Source = JournalSource.AR, Reference = "BANK-DOUBLE-001", Status = JournalStatus.Posted,
                Lines = new List<JournalLine>
                {
                    new() { GlAccountId = bankGlAccountId, Debit = 10m, BaseDebit = 10m, Currency = "USD", ExchangeRate = 1m },
                    new() { GlAccountId = offsetAccountId, Credit = 10m, BaseCredit = 10m, Currency = "USD", ExchangeRate = 1m }
                }});
            seed.BankTransactions.Add(new BankTransaction { CompanyId = companyId, BankAccountId = bankAccountId,
                TransactionDate = date, Description = "Posted AR receipt", Debit = 10m, Credit = 0m,
                Reference = "BANK-DOUBLE-001", JournalEntryId = journalId, IsReconciled = false });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId);
        var audit = new AuditService(ctx);
        var settings = new SettingsService(ctx);
        var governance = new GovernanceService(ctx, audit, settings);
        var gl = new GlPostingService(ctx, audit, new JournalControlOptions());
        var service = new ReconciliationService(ctx, gl, governance, settings, audit);
        var prepared = await service.PrepareBankReconciliationAsync(companyId, bankAccountId,
            date, 10m, "Statement includes the posted receipt", Guid.NewGuid());
        Assert.Equal(10m, prepared.BookBalance);
        Assert.Equal(0m, prepared.UnreconciledItemsTotal);
        Assert.Equal(0m, prepared.Difference);
        var certified = await service.CertifyBankReconciliationAsync(companyId, prepared.Id,
            Guid.NewGuid(), null);
        Assert.Equal("Certified", certified.Status);
    }

    [PostgresFact]
    public async Task Foreign_currency_bank_reconciliation_uses_bank_currency_not_functional_currency()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var bankAccountId = Guid.NewGuid();
        var bankGlAccountId = Guid.NewGuid();
        var offsetAccountId = Guid.NewGuid();
        var journalId = Guid.NewGuid();
        var date = new DateTime(2026, 12, 14);
        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company { Id = companyId, Name = "Foreign bank currency company",
                BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.AccountingPeriods.Add(new AccountingPeriod { Id = periodId, CompanyId = companyId,
                Year = 2026, PeriodNo = 12, StartDate = new DateTime(2026, 12, 1),
                EndDate = new DateTime(2026, 12, 31), Status = PeriodStatus.Open });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = bankGlAccountId, CompanyId = companyId, Code = "1010",
                    Name = "EUR bank", Type = GlAccountType.Asset, Currency = "EUR",
                    IsActive = true, IsPostable = true, IsBankAccount = true },
                new GlAccount { Id = offsetAccountId, CompanyId = companyId, Code = "4000",
                    Name = "FX settlement offset", Type = GlAccountType.Income, Currency = "USD",
                    IsActive = true, IsPostable = true });
            seed.BankAccounts.Add(new BankAccount { Id = bankAccountId, CompanyId = companyId,
                Name = "EUR operating account", AccountNo = "BANK-EUR-001", BankName = "Test Bank",
                Currency = "EUR", GlAccountId = bankGlAccountId });
            seed.JournalEntries.Add(new JournalEntry { Id = journalId, CompanyId = companyId,
                PeriodId = periodId, EntryNo = "BANK-EUR-001", EntryDate = date,
                Source = JournalSource.Manual, Reference = "BANK-EUR-001", Status = JournalStatus.Posted,
                Lines = new List<JournalLine>
                {
                    new() { GlAccountId = bankGlAccountId, Debit = 100m, BaseDebit = 110m, Currency = "EUR", ExchangeRate = 1.1m },
                    new() { GlAccountId = offsetAccountId, Credit = 110m, BaseCredit = 110m, Currency = "USD", ExchangeRate = 1m }
                }});
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId);
        var audit = new AuditService(ctx);
        var settings = new SettingsService(ctx);
        var governance = new GovernanceService(ctx, audit, settings);
        var gl = new GlPostingService(ctx, audit, new JournalControlOptions());
        var service = new ReconciliationService(ctx, gl, governance, settings, audit);
        var prepared = await service.PrepareBankReconciliationAsync(companyId, bankAccountId,
            date, 100m, "EUR statement balance", Guid.NewGuid());
        Assert.Equal(100m, prepared.BookBalance);
        Assert.Equal(0m, prepared.Difference);
        var certified = await service.CertifyBankReconciliationAsync(companyId, prepared.Id,
            Guid.NewGuid(), null);
        Assert.Equal("Certified", certified.Status);
    }

    [PostgresFact]
    public async Task Bank_area_reconciliation_uses_certified_historical_book_evidence_and_rechecks_it_against_the_GL()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var bankAccountId = Guid.NewGuid();
        var bankGlAccountId = Guid.NewGuid();
        var offsetAccountId = Guid.NewGuid();
        var journalId = Guid.NewGuid();
        var statementDate = new DateTime(2026, 12, 10);
        var preparer = Guid.NewGuid();
        var reviewer = Guid.NewGuid();

        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company { Id = companyId, Name = "Historical bank reconciliation",
                BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.AccountingPeriods.Add(new AccountingPeriod { Id = periodId, CompanyId = companyId,
                Year = 2026, PeriodNo = 12, StartDate = new DateTime(2026, 12, 1),
                EndDate = new DateTime(2026, 12, 31), Status = PeriodStatus.Open });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = bankGlAccountId, CompanyId = companyId, Code = "1000",
                    Name = "Operating bank", Type = GlAccountType.Asset, Currency = "USD",
                    IsActive = true, IsPostable = true, IsBankAccount = true },
                new GlAccount { Id = offsetAccountId, CompanyId = companyId, Code = "4000",
                    Name = "Receipt clearing", Type = GlAccountType.Income, Currency = "USD",
                    IsActive = true, IsPostable = true });
            // CurrentBalance is intentionally left at its default. Historical reconciliation
            // must rely on the certified statement-date book snapshot, not a mutable current field.
            seed.BankAccounts.Add(new BankAccount { Id = bankAccountId, CompanyId = companyId,
                Name = "Operating bank", AccountNo = "BANK-HIST-001", BankName = "Test Bank",
                Currency = "USD", GlAccountId = bankGlAccountId });
            seed.JournalEntries.Add(new JournalEntry { Id = journalId, CompanyId = companyId,
                PeriodId = periodId, EntryNo = "BANK-HIST-001", EntryDate = statementDate,
                Source = JournalSource.AR, Reference = "BANK-HIST-001", Status = JournalStatus.Posted,
                Lines = new List<JournalLine>
                {
                    new() { GlAccountId = bankGlAccountId, Debit = 100m, BaseDebit = 100m,
                        Currency = "USD", ExchangeRate = 1m },
                    new() { GlAccountId = offsetAccountId, Credit = 100m, BaseCredit = 100m,
                        Currency = "USD", ExchangeRate = 1m }
                }});
            seed.BankTransactions.Add(new BankTransaction { CompanyId = companyId,
                BankAccountId = bankAccountId, TransactionDate = statementDate,
                Description = "Posted receipt", Debit = 100m, Credit = 0m,
                Reference = "BANK-HIST-001", JournalEntryId = journalId });
            seed.BankReconciliations.Add(new BankReconciliation { CompanyId = companyId,
                BankAccountId = bankAccountId, StatementDate = statementDate,
                StatementBalance = 100m, BookBalance = 100m, UnreconciledItemsTotal = 0m,
                Difference = 0m, PreparedBy = preparer, ReviewedBy = reviewer,
                CertifiedAt = statementDate.AddDays(1), Status = "Certified" });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId);
        var audit = new AuditService(context);
        var settings = new SettingsService(context);
        var governance = new GovernanceService(context, audit, settings);
        var gl = new GlPostingService(context, audit, new JournalControlOptions());
        var service = new ReconciliationService(context, gl, governance, settings, audit);

        var run = await service.RunAsync(companyId, "Bank", statementDate, Guid.NewGuid());

        Assert.Equal("Reconciled", run.Status);
        Assert.Equal(100m, run.SubledgerTotal);
        Assert.Equal(100m, run.GlTotal);
        Assert.DoesNotContain("CurrentBalance", run.Explanation, StringComparison.Ordinal);
    }

    [PostgresFact]
    public async Task Bank_area_reconciliation_blocks_a_stale_certified_book_balance()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var bankAccountId = Guid.NewGuid();
        var bankGlAccountId = Guid.NewGuid();
        var offsetAccountId = Guid.NewGuid();
        var date = new DateTime(2026, 12, 10);

        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company { Id = companyId, Name = "Stale bank evidence",
                BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.AccountingPeriods.Add(new AccountingPeriod { Id = periodId, CompanyId = companyId,
                Year = 2026, PeriodNo = 12, StartDate = new DateTime(2026, 12, 1),
                EndDate = new DateTime(2026, 12, 31), Status = PeriodStatus.Open });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = bankGlAccountId, CompanyId = companyId, Code = "1000",
                    Name = "Operating bank", Type = GlAccountType.Asset, Currency = "USD",
                    IsActive = true, IsPostable = true, IsBankAccount = true },
                new GlAccount { Id = offsetAccountId, CompanyId = companyId, Code = "4000",
                    Name = "Receipt clearing", Type = GlAccountType.Income, Currency = "USD",
                    IsActive = true, IsPostable = true });
            seed.BankAccounts.Add(new BankAccount { Id = bankAccountId, CompanyId = companyId,
                Name = "Operating bank", AccountNo = "BANK-STALE-001", BankName = "Test Bank",
                Currency = "USD", GlAccountId = bankGlAccountId });
            seed.JournalEntries.Add(new JournalEntry { CompanyId = companyId, PeriodId = periodId,
                EntryNo = "BANK-STALE-001", EntryDate = date, Source = JournalSource.AR,
                Reference = "BANK-STALE-001", Status = JournalStatus.Posted,
                Lines = new List<JournalLine>
                {
                    new() { GlAccountId = bankGlAccountId, Debit = 100m, BaseDebit = 100m,
                        Currency = "USD", ExchangeRate = 1m },
                    new() { GlAccountId = offsetAccountId, Credit = 100m, BaseCredit = 100m,
                        Currency = "USD", ExchangeRate = 1m }
                }});
            seed.BankReconciliations.Add(new BankReconciliation { CompanyId = companyId,
                BankAccountId = bankAccountId, StatementDate = date,
                StatementBalance = 100m, BookBalance = 90m, UnreconciledItemsTotal = 0m,
                Difference = 10m, PreparedBy = Guid.NewGuid(), ReviewedBy = Guid.NewGuid(),
                CertifiedAt = date.AddDays(1), Status = "Certified" });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId);
        var audit = new AuditService(context);
        var settings = new SettingsService(context);
        var governance = new GovernanceService(context, audit, settings);
        var gl = new GlPostingService(context, audit, new JournalControlOptions());
        var service = new ReconciliationService(context, gl, governance, settings, audit);

        var run = await service.RunAsync(companyId, "Bank", date, Guid.NewGuid());

        Assert.Equal("Unreconciled", run.Status);
        Assert.Equal(-10m, run.Difference);
        Assert.Contains("no longer agrees", run.Explanation, StringComparison.OrdinalIgnoreCase);
    }

}
