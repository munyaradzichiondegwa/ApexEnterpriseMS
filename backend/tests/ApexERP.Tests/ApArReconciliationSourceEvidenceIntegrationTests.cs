using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class ApArReconciliationSourceEvidenceIntegrationTests
{
    [PostgresFact]
    public async Task Reconciliation_rejects_missing_authenticated_company_context()
    {
        await using var db = await TestDb.CreateAsync();
        await using var context = db.NewContext(null);
        var audit = new AuditService(context);
        var settings = new SettingsService(context);
        var gl = new GlPostingService(context, audit, new JournalControlOptions());
        var service = new ReconciliationService(context, gl, null!, settings, audit);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.RunAsync(Guid.NewGuid(), "AP", new DateTime(2026, 12, 31), Guid.NewGuid()));
    }

    [PostgresFact]
    public async Task AP_reconciliation_blocks_a_missing_invoice_journal_even_when_the_control_balance_matches()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var payableId = Guid.NewGuid();
        var expenseId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var date = new DateTime(2026, 12, 20);

        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "AP source evidence reconciliation",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Suppliers.Add(new Supplier
            {
                Id = supplierId, CompanyId = companyId, Code = "AP-EVIDENCE-01",
                Name = "Source evidence supplier", Currency = "USD", IsActive = true
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
                Status = PeriodStatus.Open
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = payableId, CompanyId = companyId, Code = "2100",
                    Name = "Trade payables", Type = GlAccountType.Liability, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = expenseId, CompanyId = companyId, Code = "5000",
                    Name = "Operating expense", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true });
            seed.JournalEntries.Add(new JournalEntry
            {
                CompanyId = companyId, EntryNo = "AP-UNRELATED-POSTED", EntryDate = date, PeriodId = periodId,
                Source = JournalSource.AP, Reference = "AP-UNRELATED-POSTED",
                Status = JournalStatus.Posted,
                Lines = new List<JournalLine>
                {
                    new() { GlAccountId = expenseId, Debit = 100m, BaseDebit = 100m, Currency = "USD", ExchangeRate = 1m },
                    new() { GlAccountId = payableId, Credit = 100m, BaseCredit = 100m, Currency = "USD", ExchangeRate = 1m }
                }
            });
            seed.ApInvoices.Add(new ApInvoice
            {
                CompanyId = companyId, SupplierId = supplierId, InvoiceNo = "AP-MISSING-JOURNAL",
                InvoiceDate = date, DueDate = date.AddDays(30), Currency = "USD", ExchangeRate = 1m,
                Subtotal = 100m, Total = 100m, Outstanding = 100m, WhtAmount = 0m,
                Status = InvoiceStatus.Posted, JournalEntryId = null
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId);
        var audit = new AuditService(context);
        var settings = new SettingsService(context);
        var gl = new GlPostingService(context, audit, new JournalControlOptions());
        var service = new ReconciliationService(context, gl, null!, settings, audit);
        var run = await service.RunAsync(companyId, "AP", date, Guid.NewGuid());

        Assert.Equal(100m, run.SubledgerTotal);
        Assert.Equal(100m, run.GlTotal);
        Assert.Equal(0m, run.Difference);
        Assert.Equal("Unreconciled", run.Status);
        Assert.Contains("Invoice source-journal exceptions: 1", run.Explanation);
    }

    [PostgresFact]
    public async Task AR_reconciliation_blocks_a_missing_invoice_journal_even_when_the_control_balance_matches()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var receivableId = Guid.NewGuid();
        var revenueId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var date = new DateTime(2026, 12, 20);

        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "AR source evidence reconciliation",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.Customers.Add(new Customer
            {
                Id = customerId, CompanyId = companyId, Code = "AR-EVIDENCE-01",
                Name = "Source evidence customer", Currency = "USD", IsActive = true
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
                Status = PeriodStatus.Open
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = receivableId, CompanyId = companyId, Code = "1100",
                    Name = "Trade receivables", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = revenueId, CompanyId = companyId, Code = "4000",
                    Name = "Service revenue", Type = GlAccountType.Income, Currency = "USD", IsActive = true, IsPostable = true });
            seed.JournalEntries.Add(new JournalEntry
            {
                CompanyId = companyId, EntryNo = "AR-UNRELATED-POSTED", EntryDate = date, PeriodId = periodId,
                Source = JournalSource.AR, Reference = "AR-UNRELATED-POSTED",
                Status = JournalStatus.Posted,
                Lines = new List<JournalLine>
                {
                    new() { GlAccountId = receivableId, Debit = 100m, BaseDebit = 100m, Currency = "USD", ExchangeRate = 1m },
                    new() { GlAccountId = revenueId, Credit = 100m, BaseCredit = 100m, Currency = "USD", ExchangeRate = 1m }
                }
            });
            seed.ArInvoices.Add(new ArInvoice
            {
                CompanyId = companyId, CustomerId = customerId, InvoiceNo = "AR-MISSING-JOURNAL",
                InvoiceDate = date, DueDate = date.AddDays(30), Currency = "USD", ExchangeRate = 1m,
                Subtotal = 100m, Total = 100m, Outstanding = 100m, VatAmount = 0m,
                Status = InvoiceStatus.Posted, JournalEntryId = null
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId);
        var audit = new AuditService(context);
        var settings = new SettingsService(context);
        var gl = new GlPostingService(context, audit, new JournalControlOptions());
        var service = new ReconciliationService(context, gl, null!, settings, audit);
        var run = await service.RunAsync(companyId, "AR", date, Guid.NewGuid());

        Assert.Equal(100m, run.SubledgerTotal);
        Assert.Equal(100m, run.GlTotal);
        Assert.Equal(0m, run.Difference);
        Assert.Equal("Unreconciled", run.Status);
        Assert.Contains("Invoice source-journal exceptions: 1", run.Explanation);
    }
}
