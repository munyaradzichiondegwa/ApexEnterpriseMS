using Microsoft.EntityFrameworkCore;
using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Xunit;

namespace ApexERP.Tests;

public sealed class ArApSettlementChronologyIntegrationTests
{
    [PostgresFact]
    public async Task AR_receipts_and_AP_payments_cannot_precede_their_source_invoices()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var arInvoiceId = Guid.NewGuid();
        var apInvoiceId = Guid.NewGuid();
        var arJournalId = Guid.NewGuid();
        var apJournalId = Guid.NewGuid();
        var arControlId = Guid.NewGuid();
        var apControlId = Guid.NewGuid();
        var bankId = Guid.NewGuid();
        var expenseId = Guid.NewGuid();
        var revenueId = Guid.NewGuid();
        var invoiceDate = new DateTime(2026, 4, 10);

        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company { Id = companyId, Name = "Settlement chronology company",
                BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.AccountingPeriods.Add(new AccountingPeriod { Id = periodId, CompanyId = companyId,
                Year = 2026, PeriodNo = 4, StartDate = new DateTime(2026, 4, 1),
                EndDate = new DateTime(2026, 4, 30), Status = PeriodStatus.Open });
            seed.Customers.Add(new Customer { Id = customerId, CompanyId = companyId,
                Code = "CUS-CHRON", Name = "Chronology customer", Currency = "USD", IsActive = true });
            seed.Suppliers.Add(new Supplier { Id = supplierId, CompanyId = companyId,
                Code = "SUP-CHRON", Name = "Chronology supplier", Currency = "USD", IsActive = true });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = arControlId, CompanyId = companyId, Code = "1200", Name = "Receivables",
                    Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = apControlId, CompanyId = companyId, Code = "2100", Name = "Payables",
                    Type = GlAccountType.Liability, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = bankId, CompanyId = companyId, Code = "1000", Name = "Bank",
                    Type = GlAccountType.Asset, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = expenseId, CompanyId = companyId, Code = "5000", Name = "Expense",
                    Type = GlAccountType.Expense, Currency = "USD", IsActive = true, IsPostable = true },
                new GlAccount { Id = revenueId, CompanyId = companyId, Code = "4000", Name = "Revenue",
                    Type = GlAccountType.Income, Currency = "USD", IsActive = true, IsPostable = true });
            seed.JournalEntries.AddRange(
                new JournalEntry { Id = arJournalId, CompanyId = companyId, PeriodId = periodId,
                    EntryNo = "AR-CHRON-001", EntryDate = invoiceDate, Source = JournalSource.AR,
                    Status = JournalStatus.Posted, Reference = "AR-CHRON-001",
                    Lines = new List<JournalLine>
                    {
                        new() { GlAccountId = arControlId, Debit = 20m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 20m },
                        new() { GlAccountId = revenueId, Credit = 20m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 20m }
                    }},
                new JournalEntry { Id = apJournalId, CompanyId = companyId, PeriodId = periodId,
                    EntryNo = "AP-CHRON-001", EntryDate = invoiceDate, Source = JournalSource.AP,
                    Status = JournalStatus.Posted, Reference = "AP-CHRON-001",
                    Lines = new List<JournalLine>
                    {
                        new() { GlAccountId = expenseId, Debit = 20m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 20m },
                        new() { GlAccountId = apControlId, Credit = 20m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 20m }
                    }});
            seed.ArInvoices.Add(new ArInvoice { Id = arInvoiceId, CompanyId = companyId,
                CustomerId = customerId, InvoiceNo = "AR-CHRON-001", InvoiceDate = invoiceDate,
                DueDate = invoiceDate.AddDays(30), Currency = "USD", ExchangeRate = 1m,
                Subtotal = 20m, Total = 20m, Outstanding = 20m, Status = InvoiceStatus.Posted,
                JournalEntryId = arJournalId });
            seed.ApInvoices.Add(new ApInvoice { Id = apInvoiceId, CompanyId = companyId,
                SupplierId = supplierId, InvoiceNo = "AP-CHRON-001", InvoiceDate = invoiceDate,
                DueDate = invoiceDate.AddDays(30), Currency = "USD", ExchangeRate = 1m,
                Subtotal = 20m, Total = 20m, Outstanding = 20m, Status = InvoiceStatus.Posted,
                JournalEntryId = apJournalId });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId);
        var gl = new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions());
        var ar = new ArService(ctx, gl);
        var ap = new ApService(ctx, gl);
        var backdated = invoiceDate.AddDays(-1);

        var arError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ar.ReceiveAndAllocateAsync(companyId, customerId, backdated, "USD", 20m,
                PaymentMethod.BankTransfer, "BACKDATED-AR", bankId, arControlId,
                new Dictionary<Guid, decimal> { [arInvoiceId] = 20m }));
        Assert.Contains("cannot precede invoice", arError.Message, StringComparison.OrdinalIgnoreCase);

        var apError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ap.PayAndAllocateAsync(companyId, supplierId, backdated, "USD", 20m,
                PaymentMethod.BankTransfer, bankId, apControlId,
                new Dictionary<Guid, decimal> { [apInvoiceId] = 20m }));
        Assert.Contains("cannot precede invoice", apError.Message, StringComparison.OrdinalIgnoreCase);

        Assert.Equal(20m, (await ctx.ArInvoices.SingleAsync(x => x.Id == arInvoiceId)).Outstanding);
        Assert.Equal(20m, (await ctx.ApInvoices.SingleAsync(x => x.Id == apInvoiceId)).Outstanding);
        Assert.Equal(JournalStatus.Posted, (await ctx.JournalEntries.SingleAsync(x => x.Id == arJournalId)).Status);
        Assert.Equal(JournalStatus.Posted, (await ctx.JournalEntries.SingleAsync(x => x.Id == apJournalId)).Status);
    }

    [PostgresFact]
    public async Task Foreign_currency_AR_and_AP_settlements_require_a_settlement_rate()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var arControlId = Guid.NewGuid();
        var arRevenueId = Guid.NewGuid();
        var apControlId = Guid.NewGuid();
        var apExpenseId = Guid.NewGuid();
        var arInvoiceId = Guid.NewGuid();
        var apInvoiceId = Guid.NewGuid();
        var arJournalId = Guid.NewGuid();
        var apJournalId = Guid.NewGuid();
        var settlementDate = new DateTime(2026, 4, 20);
        const string arInvoiceNo = "FX-AR-INVOICE";
        const string apInvoiceNo = "FX-AP-INVOICE";

        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company { Id = companyId, Name = "Foreign settlement guard",
                BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.Customers.Add(new Customer { Id = customerId, CompanyId = companyId,
                Code = "FX-AR-CUSTOMER", Name = "FX settlement customer", IsActive = true });
            seed.Suppliers.Add(new Supplier { Id = supplierId, CompanyId = companyId,
                Code = "FX-AP-SUPPLIER", Name = "FX settlement supplier", IsActive = true });
            seed.AccountingPeriods.Add(new AccountingPeriod { Id = periodId, CompanyId = companyId,
                Year = 2026, PeriodNo = 4, StartDate = new DateTime(2026, 4, 1),
                EndDate = new DateTime(2026, 4, 30), Status = PeriodStatus.Open });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = arControlId, CompanyId = companyId, Code = "1200",
                    Name = "AR control", Type = GlAccountType.Asset, Currency = "EUR", IsActive = true, IsPostable = true },
                new GlAccount { Id = arRevenueId, CompanyId = companyId, Code = "4000",
                    Name = "Revenue", Type = GlAccountType.Income, Currency = "EUR", IsActive = true, IsPostable = true },
                new GlAccount { Id = apControlId, CompanyId = companyId, Code = "2100",
                    Name = "AP control", Type = GlAccountType.Liability, Currency = "EUR", IsActive = true, IsPostable = true },
                new GlAccount { Id = apExpenseId, CompanyId = companyId, Code = "5000",
                    Name = "Expense", Type = GlAccountType.Expense, Currency = "EUR", IsActive = true, IsPostable = true });
            seed.JournalEntries.AddRange(
                new JournalEntry { Id = arJournalId, CompanyId = companyId, PeriodId = periodId,
                    EntryNo = "FX-AR-INVOICE-JE", Reference = arInvoiceNo, EntryDate = settlementDate.AddDays(-1),
                    Source = JournalSource.AR, Status = JournalStatus.Posted, Lines = new List<JournalLine> {
                        new() { GlAccountId = arControlId, Debit = 10m, BaseDebit = 10m, Currency = "EUR",
                            ExchangeRate = 1m, Narrative = "AR: " + arInvoiceNo },
                        new() { GlAccountId = arRevenueId, Credit = 10m, BaseCredit = 10m, Currency = "EUR", ExchangeRate = 1m } } },
                new JournalEntry { Id = apJournalId, CompanyId = companyId, PeriodId = periodId,
                    EntryNo = "FX-AP-INVOICE-JE", Reference = apInvoiceNo, EntryDate = settlementDate.AddDays(-1),
                    Source = JournalSource.AP, Status = JournalStatus.Posted, Lines = new List<JournalLine> {
                        new() { GlAccountId = apExpenseId, Debit = 10m, BaseDebit = 10m, Currency = "EUR", ExchangeRate = 1m },
                        new() { GlAccountId = apControlId, Credit = 10m, BaseCredit = 10m, Currency = "EUR",
                            ExchangeRate = 1m, Narrative = "AP: " + apInvoiceNo } } });
            seed.ArInvoices.Add(new ArInvoice { Id = arInvoiceId, CompanyId = companyId,
                CustomerId = customerId, InvoiceNo = arInvoiceNo, InvoiceDate = settlementDate.AddDays(-1),
                DueDate = settlementDate.AddDays(29), Currency = "EUR", ExchangeRate = 1m,
                Subtotal = 10m, Total = 10m, Outstanding = 10m, Status = InvoiceStatus.Posted,
                JournalEntryId = arJournalId, Lines = new List<ArInvoiceLine> {
                    new() { Description = "Foreign currency sale", Quantity = 1m, UnitPrice = 10m,
                        LineSubtotal = 10m, LineTotal = 10m, GlAccountId = arRevenueId } } });
            seed.ApInvoices.Add(new ApInvoice { Id = apInvoiceId, CompanyId = companyId,
                SupplierId = supplierId, InvoiceNo = apInvoiceNo, InvoiceDate = settlementDate.AddDays(-1),
                DueDate = settlementDate.AddDays(29), Currency = "EUR", ExchangeRate = 1m,
                Subtotal = 10m, Total = 10m, Outstanding = 10m, Status = InvoiceStatus.Posted,
                JournalEntryId = apJournalId, MatchStatus = "NotRequired", Lines = new List<ApInvoiceLine> {
                    new() { Description = "Foreign currency purchase", Quantity = 1m, UnitCost = 10m,
                        LineSubtotal = 10m, LineTotal = 10m, GlAccountId = apExpenseId } } });
            await seed.SaveChangesAsync();
        }
        await using var ctx = db.NewContext(companyId);
        var gl = new GlPostingService(ctx, new AuditService(ctx), new JournalControlOptions());
        var ar = new ArService(ctx, gl);
        var ap = new ApService(ctx, gl);

        var arError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ar.ReceiveAndAllocateAsync(companyId, customerId, settlementDate,
                "EUR", 10m, PaymentMethod.BankTransfer, "FX-AR-001", Guid.NewGuid(),
                arControlId, new Dictionary<Guid, decimal> { [arInvoiceId] = 10m }));
        Assert.Contains("settlement-date exchange rate", arError.Message);

        var apError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ap.PayAndAllocateAsync(companyId, supplierId, settlementDate,
                "EUR", 10m, PaymentMethod.BankTransfer, Guid.NewGuid(), apControlId,
                new Dictionary<Guid, decimal> { [apInvoiceId] = 10m }));
        Assert.Contains("settlement-date exchange rate", apError.Message);
        // A rolled-back transaction does not restore EF's in-memory entity snapshots.
        // Clear tracked mutations before asserting the persisted invoice balances.
        ctx.ChangeTracker.Clear();
        Assert.Equal(2, await ctx.JournalEntries.CountAsync());
        Assert.Empty(await ctx.ArReceipts.ToListAsync());
        Assert.Empty(await ctx.ApPayments.ToListAsync());
        Assert.Equal(10m, (await ctx.ArInvoices.SingleAsync(x => x.Id == arInvoiceId)).Outstanding);
        Assert.Equal(10m, (await ctx.ApInvoices.SingleAsync(x => x.Id == apInvoiceId)).Outstanding);
    }
}
