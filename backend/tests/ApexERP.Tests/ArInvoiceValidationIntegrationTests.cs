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
    public async Task AR_and_AP_settlement_reject_undefined_payment_methods_before_posting()
    {
        await using var db = await TestDb.CreateAsync();
        var f = await SeedAsync(db);
        await using var ctx = db.NewContext(f.CompanyId);
        var gl = new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions());
        var invalid = (PaymentMethod)int.MaxValue;
        var allocations = new Dictionary<Guid, decimal> { [Guid.NewGuid()] = 1m };
        var arError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new ArService(ctx, gl).ReceiveAndAllocateAsync(f.CompanyId, f.CustomerId,
                new DateTime(2026, 12, 10), "USD", 1m, invalid, null,
                Guid.NewGuid(), Guid.NewGuid(), allocations));
        Assert.Contains("supported AR receipt method", arError.Message);
        var apError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new ApService(ctx, gl).PayAndAllocateAsync(f.CompanyId, Guid.NewGuid(),
                new DateTime(2026, 12, 10), "USD", 1m, invalid,
                Guid.NewGuid(), Guid.NewGuid(), allocations));
        Assert.Contains("supported AP payment method", apError.Message);
        Assert.False(await ctx.ArReceipts.AnyAsync(x => x.CompanyId == f.CompanyId));
        Assert.False(await ctx.ApPayments.AnyAsync(x => x.CompanyId == f.CompanyId));
    }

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

    [PostgresFact]
    public async Task AR_ageing_reconstructs_partial_and_paid_invoices_from_dated_receipts()
    {
        await using var db = await TestDb.CreateAsync();
        var f = await SeedAsync(db);
        var periodId = Guid.NewGuid();
        var arControlId = Guid.NewGuid();
        var bankAccountId = Guid.NewGuid();
        var partialInvoiceId = Guid.NewGuid();
        var paidInvoiceId = Guid.NewGuid();
        var partialInvoiceJournalId = Guid.NewGuid();
        var paidInvoiceJournalId = Guid.NewGuid();
        var partialReceiptJournalId = Guid.NewGuid();
        var paidReceiptJournalId = Guid.NewGuid();
        var partialReceiptId = Guid.NewGuid();
        var paidReceiptId = Guid.NewGuid();

        await using (var seed = db.NewContext(f.CompanyId))
        {
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = f.CompanyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31)
            });
            seed.GlAccounts.AddRange(
                new GlAccount
                {
                    Id = arControlId, CompanyId = f.CompanyId, Code = "1200",
                    Name = "Trade receivables", Type = GlAccountType.Asset,
                    Currency = "USD", IsActive = true, IsPostable = true
                },
                new GlAccount
                {
                    Id = bankAccountId, CompanyId = f.CompanyId, Code = "1000",
                    Name = "Operating bank", Type = GlAccountType.Asset,
                    Currency = "USD", IsActive = true, IsPostable = true
                });
            seed.JournalEntries.AddRange(
                new JournalEntry
                {
                    Id = partialInvoiceJournalId, CompanyId = f.CompanyId, EntryNo = "AR-AGE-PARTIAL-JE",
                    EntryDate = new DateTime(2026, 12, 1), PeriodId = periodId,
                    Source = JournalSource.AR, Reference = "AR-AGE-PARTIAL", Status = JournalStatus.Posted,
                    Lines = new List<JournalLine>
                    {
                        new() { GlAccountId = arControlId, Debit = 100m, BaseDebit = 100m, Currency = "USD", ExchangeRate = 1m },
                        new() { GlAccountId = f.IncomeAccountId, Credit = 100m, BaseCredit = 100m, Currency = "USD", ExchangeRate = 1m }
                    }
                },
                new JournalEntry
                {
                    Id = paidInvoiceJournalId, CompanyId = f.CompanyId, EntryNo = "AR-AGE-PAID-JE",
                    EntryDate = new DateTime(2026, 12, 1), PeriodId = periodId,
                    Source = JournalSource.AR, Reference = "AR-AGE-PAID", Status = JournalStatus.Posted,
                    Lines = new List<JournalLine>
                    {
                        new() { GlAccountId = arControlId, Debit = 100m, BaseDebit = 100m, Currency = "USD", ExchangeRate = 1m },
                        new() { GlAccountId = f.IncomeAccountId, Credit = 100m, BaseCredit = 100m, Currency = "USD", ExchangeRate = 1m }
                    }
                },
                new JournalEntry
                {
                    Id = partialReceiptJournalId, CompanyId = f.CompanyId, EntryNo = "AR-AGE-PARTIAL-RCT-JE",
                    EntryDate = new DateTime(2026, 12, 15), PeriodId = periodId,
                    Source = JournalSource.AR, Reference = "RCT-AR-AGE-PARTIAL", Status = JournalStatus.Posted,
                    Lines = new List<JournalLine>
                    {
                        new() { GlAccountId = bankAccountId, Debit = 40m, BaseDebit = 40m, Currency = "USD", ExchangeRate = 1m },
                        new() { GlAccountId = arControlId, Credit = 40m, BaseCredit = 40m, Currency = "USD", ExchangeRate = 1m }
                    }
                },
                new JournalEntry
                {
                    Id = paidReceiptJournalId, CompanyId = f.CompanyId, EntryNo = "AR-AGE-PAID-RCT-JE",
                    EntryDate = new DateTime(2026, 12, 20), PeriodId = periodId,
                    Source = JournalSource.AR, Reference = "RCT-AR-AGE-PAID", Status = JournalStatus.Posted,
                    Lines = new List<JournalLine>
                    {
                        new() { GlAccountId = bankAccountId, Debit = 100m, BaseDebit = 100m, Currency = "USD", ExchangeRate = 1m },
                        new() { GlAccountId = arControlId, Credit = 100m, BaseCredit = 100m, Currency = "USD", ExchangeRate = 1m }
                    }
                });
            seed.ArInvoices.AddRange(
                new ArInvoice
                {
                    Id = partialInvoiceId, CompanyId = f.CompanyId, CustomerId = f.CustomerId,
                    InvoiceNo = "AR-AGE-PARTIAL", InvoiceDate = new DateTime(2026, 12, 1),
                    DueDate = new DateTime(2026, 12, 31), Currency = "USD", ExchangeRate = 1m,
                    Subtotal = 100m, Total = 100m, Outstanding = 60m,
                    Status = InvoiceStatus.Partial, JournalEntryId = partialInvoiceJournalId
                },
                new ArInvoice
                {
                    Id = paidInvoiceId, CompanyId = f.CompanyId, CustomerId = f.CustomerId,
                    InvoiceNo = "AR-AGE-PAID", InvoiceDate = new DateTime(2026, 12, 1),
                    DueDate = new DateTime(2026, 12, 31), Currency = "USD", ExchangeRate = 1m,
                    Subtotal = 100m, Total = 100m, Outstanding = 0m,
                    Status = InvoiceStatus.Paid, JournalEntryId = paidInvoiceJournalId
                });
            seed.ArReceipts.AddRange(
                new ArReceipt
                {
                    Id = partialReceiptId, CompanyId = f.CompanyId, ReceiptNo = "RCT-AR-AGE-PARTIAL",
                    CustomerId = f.CustomerId, ReceiptDate = new DateTime(2026, 12, 15),
                    Currency = "USD", Amount = 40m, PaymentMethod = PaymentMethod.BankTransfer,
                    JournalEntryId = partialReceiptJournalId
                },
                new ArReceipt
                {
                    Id = paidReceiptId, CompanyId = f.CompanyId, ReceiptNo = "RCT-AR-AGE-PAID",
                    CustomerId = f.CustomerId, ReceiptDate = new DateTime(2026, 12, 20),
                    Currency = "USD", Amount = 100m, PaymentMethod = PaymentMethod.BankTransfer,
                    JournalEntryId = paidReceiptJournalId
                });
            seed.ArReceiptAllocations.AddRange(
                new ArReceiptAllocation { ArReceiptId = partialReceiptId, ArInvoiceId = partialInvoiceId, AmountApplied = 40m },
                new ArReceiptAllocation { ArReceiptId = paidReceiptId, ArInvoiceId = paidInvoiceId, AmountApplied = 100m });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(f.CompanyId);
        var service = CreateService(ctx);
        var beforeReceipts = await service.GetAgeingAsync(f.CompanyId, new DateTime(2026, 12, 10));
        var historicalTotal = Assert.Single(beforeReceipts);
        Assert.Equal(f.CustomerId, historicalTotal.CustomerId);
        Assert.Equal(200m, historicalTotal.Total);

        var afterReceipts = await service.GetAgeingAsync(f.CompanyId, new DateTime(2026, 12, 29));
        var currentTotal = Assert.Single(afterReceipts);
        Assert.Equal(f.CustomerId, currentTotal.CustomerId);
        Assert.Equal(60m, currentTotal.Total);
    }

    [PostgresFact]
    public async Task AR_invoice_numbers_are_unique_under_concurrent_creation()
    {
        await using var db = await TestDb.CreateAsync();
        var f = await SeedAsync(db);
        var invoiceDate = new DateTime(2026, 12, 20);

        async Task<ArInvoice> Create()
        {
            await using var context = db.NewContext(f.CompanyId);
            var service = CreateService(context);
            return await service.CreateInvoiceAsync(f.CompanyId, f.CustomerId,
                invoiceDate, "USD", 1m, new[] { ValidLine(f.IncomeAccountId) }, Guid.NewGuid());
        }

        var created = await Task.WhenAll(Create(), Create());
        Assert.Equal(2, created.Select(x => x.InvoiceNo).Distinct(StringComparer.Ordinal).Count());

        await using var verify = db.NewContext(f.CompanyId);
        var persisted = await verify.ArInvoices.Where(x =>
            x.CompanyId == f.CompanyId && created.Select(y => y.Id).Contains(x.Id)).ToListAsync();
        Assert.Equal(2, persisted.Count);
    }

    [PostgresFact]
    public async Task AR_invoice_capture_reads_customer_only_after_company_configuration_lock_is_acquired()
    {
        await using var db = await TestDb.CreateAsync();
        var f = await SeedAsync(db);

        await using var blocker = db.NewContext(f.CompanyId);
        await using var held = await blocker.Database.BeginTransactionAsync();
        await blocker.AcquireCompanyAccountingConfigurationLockAsync(f.CompanyId);

        async Task<ArInvoice> Capture()
        {
            await using var context = db.NewContext(f.CompanyId);
            var service = CreateService(context);
            return await service.CreateInvoiceAsync(f.CompanyId, f.CustomerId,
                new DateTime(2026, 12, 10), "USD", 1m,
                new[] { ValidLine(f.IncomeAccountId) }, Guid.NewGuid());
        }

        var capture = Capture();
        await Task.Delay(150);
        Assert.False(capture.IsCompleted,
            "AR invoice capture must wait for the shared company-accounting-configuration lock before reading its customer.");

        await using (var deactivate = db.NewContext(f.CompanyId))
        {
            var customer = await deactivate.Customers.SingleAsync(x => x.Id == f.CustomerId);
            customer.IsActive = false;
            await deactivate.SaveChangesAsync();
        }

        await held.CommitAsync();
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => capture);
        Assert.Contains("inactive customer", error.Message, StringComparison.OrdinalIgnoreCase);

        await using var verify = db.NewContext(f.CompanyId);
        Assert.Empty(await verify.ArInvoices.Where(x => x.CompanyId == f.CompanyId).ToListAsync());
    }

}
