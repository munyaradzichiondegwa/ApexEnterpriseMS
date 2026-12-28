using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class ArInvoiceValidationIntegrationTests
{
    private sealed record Fixture(Guid CompanyId, Guid CustomerId, Guid IncomeAccountId);

    private static async Task<Fixture> SeedAsync(TestDb db, bool customerActive = true)
    {
        var companyId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var incomeAccountId = Guid.NewGuid();
        await using var ctx = db.NewContext(companyId);
        ctx.Companies.Add(new Company
        {
            Id = companyId, Name = "AR invoice validation company",
            BaseCurrency = "USD", FunctionalCurrency = "USD"
        });
        ctx.Customers.Add(new Customer
        {
            Id = customerId, CompanyId = companyId, Code = "AR-VALIDATION",
            Name = "AR Validation Customer", Currency = "USD",
            PaymentTermsDays = 30, IsActive = customerActive
        });
        ctx.GlAccounts.Add(new GlAccount
        {
            Id = incomeAccountId, CompanyId = companyId, Code = "4000",
            Name = "Sales income", Type = GlAccountType.Income, Currency = "USD",
            IsActive = true, IsPostable = true
        });
        await ctx.SaveChangesAsync();
        return new Fixture(companyId, customerId, incomeAccountId);
    }

    private static ArService CreateService(ApexErpDbContext ctx) =>
        new(ctx, new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions()));

    private static ArInvoiceLineRequest ValidLine(Guid incomeAccountId) =>
        new("Consulting services", 1m, 100m, null, incomeAccountId);

    [PostgresFact]
    public async Task AR_invoice_creation_rejects_inactive_customer_and_invalid_denominations()
    {
        await using var db = await TestDb.CreateAsync();
        var inactive = await SeedAsync(db, customerActive: false);
        await using (var ctx = db.NewContext(inactive.CompanyId))
        {
            var service = CreateService(ctx);
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateInvoiceAsync(inactive.CompanyId, inactive.CustomerId,
                    new DateTime(2026, 12, 10), "USD", 1m,
                    new[] { ValidLine(inactive.IncomeAccountId) }, Guid.NewGuid()));
            Assert.Contains("inactive customer", error.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(await ctx.ArInvoices.ToListAsync());
        }

        var active = await SeedAsync(db);
        await using (var ctx = db.NewContext(active.CompanyId))
        {
            var service = CreateService(ctx);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateInvoiceAsync(active.CompanyId, active.CustomerId,
                    new DateTime(2026, 12, 10), "US", 1m,
                    new[] { ValidLine(active.IncomeAccountId) }, Guid.NewGuid()));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.CreateInvoiceAsync(active.CompanyId, active.CustomerId,
                    new DateTime(2026, 12, 10), "USD", 0m,
                    new[] { ValidLine(active.IncomeAccountId) }, Guid.NewGuid()));
            Assert.Empty(await ctx.ArInvoices.ToListAsync());
        }
    }

    [PostgresFact]
    public async Task AR_invoice_creation_rejects_empty_and_non_positive_invoice_lines()
    {
        await using var db = await TestDb.CreateAsync();
        var f = await SeedAsync(db);
        await using var ctx = db.NewContext(f.CompanyId);
        var service = CreateService(ctx);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateInvoiceAsync(f.CompanyId, f.CustomerId,
                new DateTime(2026, 12, 10), "USD", 1m,
                Array.Empty<ArInvoiceLineRequest>(), Guid.NewGuid()));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateInvoiceAsync(f.CompanyId, f.CustomerId,
                new DateTime(2026, 12, 10), "USD", 1m,
                new[] { new ArInvoiceLineRequest("Invalid quantity", 0m, 100m, null, f.IncomeAccountId) },
                Guid.NewGuid()));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateInvoiceAsync(f.CompanyId, f.CustomerId,
                new DateTime(2026, 12, 10), "USD", 1m,
                new[] { new ArInvoiceLineRequest("Invalid price", 1m, -1m, null, f.IncomeAccountId) },
                Guid.NewGuid()));
        Assert.Empty(await ctx.ArInvoices.ToListAsync());
    }
    [PostgresFact]
    public async Task AR_invoice_creation_rejects_foreign_or_non_income_ledger_dimensions()
    {
        await using var db = await TestDb.CreateAsync();
        var f = await SeedAsync(db);
        await using var ctx = db.NewContext(f.CompanyId);
        var service = CreateService(ctx);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateInvoiceAsync(f.CompanyId, f.CustomerId,
                new DateTime(2026, 12, 10), "USD", 1m,
                new[] { ValidLine(Guid.NewGuid()) }, Guid.NewGuid()));
        Assert.Empty(await ctx.ArInvoices.ToListAsync());
    }

    [PostgresFact]
    public async Task AR_receipt_is_linked_to_the_originating_bank_account_and_cashbook_transaction()
    {
        await using var db = await TestDb.CreateAsync();
        var f = await SeedAsync(db);
        var bankGlId = Guid.NewGuid();
        var arControlId = Guid.NewGuid();
        var invoiceId = Guid.NewGuid();
        var invalidInvoiceId = Guid.NewGuid();
        var invoiceJournalId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var bankAccountId = Guid.NewGuid();
        await using (var seed = db.NewContext(f.CompanyId))
        {
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = f.CompanyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31)
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = bankGlId, CompanyId = f.CompanyId, Code = "1000", Name = "Operating bank", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true, IsBankAccount = true },
                new GlAccount { Id = arControlId, CompanyId = f.CompanyId, Code = "1200", Name = "Trade receivables", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true });
            seed.BankAccounts.Add(new BankAccount
            {
                Id = bankAccountId, CompanyId = f.CompanyId, Name = "Operating bank",
                AccountNo = "AR-RECEIPT-001", BankName = "Test Bank", Currency = "USD",
                GlAccountId = bankGlId
            });
            seed.JournalEntries.Add(new JournalEntry
            {
                Id = invoiceJournalId, CompanyId = f.CompanyId, PeriodId = periodId,
                EntryNo = "AR-RECEIPT-SOURCE-001", EntryDate = new DateTime(2026, 12, 1),
                Source = JournalSource.AR, Status = JournalStatus.Posted, Reference = "AR-RECEIPT-001"
            });
            seed.JournalLines.AddRange(
                new JournalLine { JournalEntryId = invoiceJournalId, GlAccountId = arControlId, Debit = 25m, BaseDebit = 25m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = invoiceJournalId, GlAccountId = f.IncomeAccountId, Credit = 25m, BaseCredit = 25m, Currency = "USD", ExchangeRate = 1m });
            seed.ArInvoices.Add(new ArInvoice
            {
                Id = invoiceId, CompanyId = f.CompanyId, CustomerId = f.CustomerId,
                InvoiceNo = "AR-RECEIPT-001", InvoiceDate = new DateTime(2026, 12, 1),
                DueDate = new DateTime(2026, 12, 31), Currency = "USD", ExchangeRate = 1m,
                Subtotal = 25m, Total = 25m, Outstanding = 25m, Status = InvoiceStatus.Posted,
                JournalEntryId = invoiceJournalId,
                Lines = new List<ArInvoiceLine>
                {
                    new()
                    {
                        Description = "Consulting services", Quantity = 1m, UnitPrice = 25m,
                        LineSubtotal = 25m, LineVat = 0m, LineTotal = 25m,
                        GlAccountId = f.IncomeAccountId
                    }
                }
            });
            seed.ArInvoices.Add(new ArInvoice
            {
                Id = invalidInvoiceId, CompanyId = f.CompanyId, CustomerId = f.CustomerId,
                InvoiceNo = "AR-RECEIPT-NO-JOURNAL", InvoiceDate = new DateTime(2026, 12, 1),
                DueDate = new DateTime(2026, 12, 31), Currency = "USD", ExchangeRate = 1m,
                Subtotal = 25m, Total = 25m, Outstanding = 25m, Status = InvoiceStatus.Posted,
                Lines = new List<ArInvoiceLine>
                {
                    new()
                    {
                        Description = "Unjournaled service", Quantity = 1m, UnitPrice = 25m,
                        LineSubtotal = 25m, LineVat = 0m, LineTotal = 25m,
                        GlAccountId = f.IncomeAccountId
                    }
                }
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(f.CompanyId);
        var service = CreateService(ctx);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ReceiveAndAllocateAsync(f.CompanyId, f.CustomerId,
                new DateTime(2026, 12, 10), "USD", 25m, PaymentMethod.BankTransfer,
                "BANK-AR-RECEIPT-INVALID", bankGlId, arControlId,
                new Dictionary<Guid, decimal> { [invalidInvoiceId] = 25m }));
        var receipt = await service.ReceiveAndAllocateAsync(f.CompanyId, f.CustomerId,
            new DateTime(2026, 12, 10), "USD", 25m, PaymentMethod.BankTransfer,
            "BANK-AR-RECEIPT-001", bankGlId, arControlId,
            new Dictionary<Guid, decimal> { [invoiceId] = 25m });

        Assert.Equal(bankAccountId, receipt.BankAccountId);
        var bankTransaction = await ctx.BankTransactions.SingleAsync(x =>
            x.CompanyId == f.CompanyId && x.JournalEntryId == receipt.JournalEntryId);
        Assert.Equal(bankAccountId, bankTransaction.BankAccountId);
        Assert.Equal(0m, bankTransaction.Debit);
        Assert.Equal(25m, bankTransaction.Credit);
        Assert.Equal("BANK-AR-RECEIPT-001", bankTransaction.Reference);
        Assert.False(bankTransaction.IsReconciled);
    }

}
