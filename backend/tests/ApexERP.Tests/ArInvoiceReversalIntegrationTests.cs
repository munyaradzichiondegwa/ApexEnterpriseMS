using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class ArInvoiceReversalIntegrationTests
{
    [PostgresFact]
    public async Task Unpaid_AR_invoice_reversal_is_atomic_and_preserves_historical_ageing_and_VAT_periods()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var invoiceId = Guid.NewGuid();
        var journalId = Guid.NewGuid();
        var arAccountId = Guid.NewGuid();
        var incomeAccountId = Guid.NewGuid();
        var vatAccountId = Guid.NewGuid();
        var invoiceDate = new DateTime(2026, 1, 5);
        var reversalDate = new DateTime(2026, 1, 20);
        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company { Id = companyId, Name = "AR reversal integration company",
                BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.AccountingPeriods.Add(new AccountingPeriod { Id = periodId, CompanyId = companyId,
                Year = 2026, PeriodNo = 1, StartDate = new DateTime(2026, 1, 1),
                EndDate = new DateTime(2026, 1, 31), Status = PeriodStatus.Open });
            seed.Customers.Add(new Customer { Id = customerId, CompanyId = companyId,
                Code = "AR-REV-01", Name = "AR reversal customer", Currency = "USD", IsActive = true });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = arAccountId, CompanyId = companyId, Code = "1200",
                    Name = "Trade receivables", Type = GlAccountType.Asset, Currency = "USD",
                    IsActive = true, IsPostable = true },
                new GlAccount { Id = incomeAccountId, CompanyId = companyId, Code = "4000",
                    Name = "Sales income", Type = GlAccountType.Income, Currency = "USD",
                    IsActive = true, IsPostable = true },
                new GlAccount { Id = vatAccountId, CompanyId = companyId, Code = "2200",
                    Name = "VAT output", Type = GlAccountType.Liability, Currency = "USD",
                    IsActive = true, IsPostable = true });
            seed.JournalEntries.Add(new JournalEntry { Id = journalId, CompanyId = companyId,
                PeriodId = periodId, EntryNo = "AR-REV-ORIGINAL", EntryDate = invoiceDate,
                Source = JournalSource.AR, Status = JournalStatus.Posted, Reference = "AR-REV-INV-01",
                Lines = new List<JournalLine>
                {
                    new() { GlAccountId = arAccountId, Debit = 115m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 115m },
                    new() { GlAccountId = incomeAccountId, Credit = 100m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 100m },
                    new() { GlAccountId = vatAccountId, Credit = 15m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 15m }
                }});
            seed.ArInvoices.Add(new ArInvoice { Id = invoiceId, CompanyId = companyId,
                InvoiceNo = "AR-REV-INV-01", CustomerId = customerId, InvoiceDate = invoiceDate,
                DueDate = new DateTime(2026, 2, 4), Currency = "USD", ExchangeRate = 1m,
                Subtotal = 100m, VatAmount = 15m, Total = 115m, Outstanding = 115m,
                Status = InvoiceStatus.Posted, JournalEntryId = journalId, VatOutputAccountId = vatAccountId });
            // Cancelled/rejected credit notes are terminal and must not block reversal of
            // an otherwise unpaid invoice. Active draft/approved/posted notes still do.
            seed.ArCreditNotes.AddRange(
                new ArCreditNote
                {
                    CompanyId = companyId, ArInvoiceId = invoiceId, CustomerId = customerId,
                    CreditNoteNo = "AR-REV-CANCELLED-CN", Amount = 5m,
                    Reason = "Cancelled before posting", Status = "Cancelled"
                },
                new ArCreditNote
                {
                    CompanyId = companyId, ArInvoiceId = invoiceId, CustomerId = customerId,
                    CreditNoteNo = "AR-REV-REJECTED-CN", Amount = 5m,
                    Reason = "Rejected before posting", Status = "Rejected"
                });
            await seed.SaveChangesAsync();
        }
        var actorId = Guid.NewGuid();
        await using (var ctx = db.NewContext(companyId))
        {
            var service = new ArService(ctx,
                new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions()));
            var reversed = await service.ReverseInvoiceAsync(companyId, invoiceId, reversalDate,
                "Duplicate customer invoice", actorId);
            Assert.Equal(InvoiceStatus.Cancelled, reversed.Status);
            Assert.Equal(0m, reversed.Outstanding);
            var original = await ctx.JournalEntries.SingleAsync(x => x.Id == journalId);
            Assert.Equal(JournalStatus.Reversed, original.Status);
            var compensating = await ctx.JournalEntries.SingleAsync(x => x.ReversalOfId == journalId);
            Assert.Equal(JournalStatus.Posted, compensating.Status);
            Assert.Equal(JournalSource.AR, compensating.Source);
            Assert.Equal("AR-REV-INV-01", compensating.Reference);
        }
        await using (var ctx = db.NewContext(companyId))
        {
            var service = new ArService(ctx,
                new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions()));
            var beforeReversal = await service.GetAgeingAsync(companyId, new DateTime(2026, 1, 10));
            Assert.Equal(115m, Assert.Single(beforeReversal).Total);
            Assert.Empty(await service.GetAgeingAsync(companyId, new DateTime(2026, 1, 31)));
            var tax = new TaxComplianceService(ctx);
            var invoicePeriod = await tax.GenerateVatReturnAsync(companyId,
                new DateTime(2026, 1, 1), new DateTime(2026, 1, 19));
            Assert.Equal(15m, invoicePeriod.OutputVat);
            Assert.Empty(invoicePeriod.Exceptions);
            var reversalPeriod = await tax.GenerateVatReturnAsync(companyId,
                new DateTime(2026, 1, 20), new DateTime(2026, 1, 31));
            Assert.Equal(-15m, reversalPeriod.OutputVat);
            Assert.Empty(reversalPeriod.Exceptions);
        }
    }

    [PostgresFact]
    public async Task AR_invoice_reversal_is_blocked_after_any_customer_receipt_allocation()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var invoiceId = Guid.NewGuid();
        var journalId = Guid.NewGuid();
        var receiptId = Guid.NewGuid();
        var accountA = Guid.NewGuid();
        var accountB = Guid.NewGuid();
        var invoiceDate = new DateTime(2026, 2, 1);
        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company { Id = companyId, Name = "AR settled reversal company",
                BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.AccountingPeriods.Add(new AccountingPeriod { Id = periodId, CompanyId = companyId,
                Year = 2026, PeriodNo = 2, StartDate = new DateTime(2026, 2, 1),
                EndDate = new DateTime(2026, 2, 28), Status = PeriodStatus.Open });
            seed.Customers.Add(new Customer { Id = customerId, CompanyId = companyId,
                Code = "AR-SETTLED", Name = "Settled customer", Currency = "USD" });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = accountA, CompanyId = companyId, Code = "1200",
                    Name = "Receivables", Type = GlAccountType.Asset, Currency = "USD",
                    IsActive = true, IsPostable = true },
                new GlAccount { Id = accountB, CompanyId = companyId, Code = "4000",
                    Name = "Revenue", Type = GlAccountType.Income, Currency = "USD",
                    IsActive = true, IsPostable = true });
            seed.JournalEntries.Add(new JournalEntry { Id = journalId, CompanyId = companyId,
                PeriodId = periodId, EntryNo = "AR-SETTLED-ORIGINAL", EntryDate = invoiceDate,
                Source = JournalSource.AR, Status = JournalStatus.Posted, Reference = "AR-SETTLED-01",
                Lines = new List<JournalLine>
                {
                    new() { GlAccountId = accountA, Debit = 50m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 50m },
                    new() { GlAccountId = accountB, Credit = 50m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 50m }
                }});
            seed.ArInvoices.Add(new ArInvoice { Id = invoiceId, CompanyId = companyId,
                InvoiceNo = "AR-SETTLED-01", CustomerId = customerId, InvoiceDate = invoiceDate,
                DueDate = invoiceDate.AddDays(30), Currency = "USD", ExchangeRate = 1m,
                Subtotal = 50m, Total = 50m, Outstanding = 40m, Status = InvoiceStatus.Partial,
                JournalEntryId = journalId });
            seed.ArReceipts.Add(new ArReceipt { Id = receiptId, CompanyId = companyId,
                ReceiptNo = "AR-RCT-SETTLED", CustomerId = customerId, ReceiptDate = invoiceDate,
                Currency = "USD", Amount = 10m, PaymentMethod = PaymentMethod.BankTransfer });
            seed.ArReceiptAllocations.Add(new ArReceiptAllocation
            {
                ArReceiptId = receiptId, ArInvoiceId = invoiceId, AmountApplied = 10m
            });
            await seed.SaveChangesAsync();
        }
        await using var ctx = db.NewContext(companyId);
        var service = new ArService(ctx,
            new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions()));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ReverseInvoiceAsync(companyId, invoiceId, new DateTime(2026, 2, 10),
                "Attempt to reverse a settled invoice", Guid.NewGuid()));
        Assert.Contains("receipt", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(InvoiceStatus.Partial, (await ctx.ArInvoices.SingleAsync(x => x.Id == invoiceId)).Status);
        Assert.Equal(JournalStatus.Posted, (await ctx.JournalEntries.SingleAsync(x => x.Id == journalId)).Status);
    }

    [PostgresFact]
    public async Task AR_invoice_reversal_blocks_fiscalised_and_inventory_linked_invoices()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var fiscalisedInvoiceId = Guid.NewGuid();
        var inventoryInvoiceId = Guid.NewGuid();
        var fiscalisedJournalId = Guid.NewGuid();
        var inventoryJournalId = Guid.NewGuid();
        var submissionId = Guid.NewGuid();
        var inventoryItemId = Guid.NewGuid();
        var arAccountId = Guid.NewGuid();
        var incomeAccountId = Guid.NewGuid();
        var inventoryAccountId = Guid.NewGuid();
        var cogsAccountId = Guid.NewGuid();
        var invoiceDate = new DateTime(2026, 3, 1);

        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company { Id = companyId, Name = "AR protected reversal company",
                BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.AccountingPeriods.Add(new AccountingPeriod { Id = periodId, CompanyId = companyId,
                Year = 2026, PeriodNo = 3, StartDate = invoiceDate,
                EndDate = new DateTime(2026, 3, 31), Status = PeriodStatus.Open });
            seed.Customers.Add(new Customer { Id = customerId, CompanyId = companyId,
                Code = "AR-PROTECTED", Name = "Protected reversal customer", Currency = "USD", IsActive = true });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = arAccountId, CompanyId = companyId, Code = "1200",
                    Name = "Receivables", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = incomeAccountId, CompanyId = companyId, Code = "4000",
                    Name = "Revenue", Type = GlAccountType.Income, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = inventoryAccountId, CompanyId = companyId, Code = "1300",
                    Name = "Inventory", Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = cogsAccountId, CompanyId = companyId, Code = "5000",
                    Name = "Cost of sales", Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true });
            seed.InventoryItems.Add(new InventoryItem { Id = inventoryItemId, CompanyId = companyId,
                Sku = "AR-INV-001", Name = "Inventory-linked sale", AssetAccountId = inventoryAccountId,
                CogsAccountId = cogsAccountId, IsActive = true });
            seed.JournalEntries.AddRange(
                new JournalEntry { Id = fiscalisedJournalId, CompanyId = companyId, PeriodId = periodId,
                    EntryNo = "AR-FISCALISED-ORIGINAL", EntryDate = invoiceDate, Source = JournalSource.AR,
                    Status = JournalStatus.Posted, Reference = "AR-FISCALISED-01",
                    Lines = new List<JournalLine>
                    {
                        new() { GlAccountId = arAccountId, Debit = 50m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 50m },
                        new() { GlAccountId = incomeAccountId, Credit = 50m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 50m }
                    }},
                new JournalEntry { Id = inventoryJournalId, CompanyId = companyId, PeriodId = periodId,
                    EntryNo = "AR-INVENTORY-ORIGINAL", EntryDate = invoiceDate, Source = JournalSource.AR,
                    Status = JournalStatus.Posted, Reference = "AR-INVENTORY-01",
                    Lines = new List<JournalLine>
                    {
                        new() { GlAccountId = arAccountId, Debit = 25m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 25m },
                        new() { GlAccountId = incomeAccountId, Credit = 25m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 25m }
                    }});
            seed.ArInvoices.AddRange(
                new ArInvoice { Id = fiscalisedInvoiceId, CompanyId = companyId, InvoiceNo = "AR-FISCALISED-01",
                    CustomerId = customerId, InvoiceDate = invoiceDate, DueDate = invoiceDate.AddDays(30),
                    Currency = "USD", ExchangeRate = 1m, Subtotal = 50m, Total = 50m, Outstanding = 50m,
                    Status = InvoiceStatus.Posted, JournalEntryId = fiscalisedJournalId, FdmsSubmissionId = submissionId },
                new ArInvoice { Id = inventoryInvoiceId, CompanyId = companyId, InvoiceNo = "AR-INVENTORY-01",
                    CustomerId = customerId, InvoiceDate = invoiceDate, DueDate = invoiceDate.AddDays(30),
                    Currency = "USD", ExchangeRate = 1m, Subtotal = 25m, Total = 25m, Outstanding = 25m,
                    Status = InvoiceStatus.Posted, JournalEntryId = inventoryJournalId,
                    Lines = new List<ArInvoiceLine>
                    {
                        new() { Description = "Inventory-linked sale", Quantity = 1m, UnitPrice = 25m,
                            LineSubtotal = 25m, LineTotal = 25m, GlAccountId = incomeAccountId,
                            InventoryItemId = inventoryItemId }
                    }});
            seed.FdmsSubmissions.Add(new FdmsSubmission { Id = submissionId, CompanyId = companyId,
                ArInvoiceId = fiscalisedInvoiceId, InvoiceHash = "fiscal-hash", Signature = "signature",
                QrCode = "0123456789abcdef", Status = FdmsSubmissionStatus.Acknowledged });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId);
        var service = new ArService(ctx,
            new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions()));
        var fiscalisedError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ReverseInvoiceAsync(companyId, fiscalisedInvoiceId, invoiceDate.AddDays(1),
                "Attempt local reversal of fiscalised invoice", Guid.NewGuid()));
        Assert.Contains("fiscal", fiscalisedError.Message, StringComparison.OrdinalIgnoreCase);
        var inventoryError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ReverseInvoiceAsync(companyId, inventoryInvoiceId, invoiceDate.AddDays(1),
                "Attempt local reversal of inventory sale", Guid.NewGuid()));
        Assert.Contains("inventory", inventoryError.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(JournalStatus.Posted, (await ctx.JournalEntries.SingleAsync(x => x.Id == fiscalisedJournalId)).Status);
        Assert.Equal(JournalStatus.Posted, (await ctx.JournalEntries.SingleAsync(x => x.Id == inventoryJournalId)).Status);
    }
}
