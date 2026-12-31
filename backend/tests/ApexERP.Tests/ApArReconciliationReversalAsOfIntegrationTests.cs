using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Xunit;

namespace ApexERP.Tests;

public sealed class ApArReconciliationReversalAsOfIntegrationTests
{
    [PostgresFact]
    public async Task AP_and_AR_reconciliation_apply_payment_and_receipt_reversals_at_their_effective_dates()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var apControlId = Guid.NewGuid();
        var arControlId = Guid.NewGuid();
        var bankId = Guid.NewGuid();
        var expenseId = Guid.NewGuid();
        var revenueId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var apInvoiceId = Guid.NewGuid();
        var apReversedInvoiceId = Guid.NewGuid();
        var apPaymentId = Guid.NewGuid();
        var arInvoiceId = Guid.NewGuid();
        var arReversedInvoiceId = Guid.NewGuid();
        var arReceiptId = Guid.NewGuid();
        var apInvoiceJournalId = Guid.NewGuid();
        var apReversedInvoiceJournalId = Guid.NewGuid();
        var apInvoiceReversalId = Guid.NewGuid();
        var apPaymentJournalId = Guid.NewGuid();
        var apPaymentReversalId = Guid.NewGuid();
        var arInvoiceJournalId = Guid.NewGuid();
        var arReversedInvoiceJournalId = Guid.NewGuid();
        var arInvoiceReversalId = Guid.NewGuid();
        var arReceiptJournalId = Guid.NewGuid();
        var arReceiptReversalId = Guid.NewGuid();
        var beforeReversal = new DateTime(2026, 12, 15);
        var afterReversal = new DateTime(2026, 12, 25);

        JournalEntry Journal(Guid id, string number, JournalSource source, DateTime date, Guid? reversalOf = null) =>
            new()
            {
                Id = id, CompanyId = companyId, PeriodId = periodId, EntryNo = number,
                EntryDate = date, Source = source, Status = reversalOf.HasValue ? JournalStatus.Posted : JournalStatus.Posted,
                ReversalOfId = reversalOf, Reference = number
            };
        JournalLine Line(Guid journalId, Guid accountId, decimal debit, decimal credit, string? narrative = null) =>
            new()
            {
                JournalEntryId = journalId, GlAccountId = accountId,
                Debit = debit, Credit = credit, BaseDebit = debit, BaseCredit = credit,
                Currency = "USD", ExchangeRate = 1m, Narrative = narrative
            };

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "AP AR reversal test tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "AP AR reversal test company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31)
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = apControlId, CompanyId = companyId, Code = "2100", Name = "Trade payables", Type = GlAccountType.Liability, IsActive = true },
                new GlAccount { Id = arControlId, CompanyId = companyId, Code = "1200", Name = "Trade receivables", Type = GlAccountType.Asset, IsActive = true },
                new GlAccount { Id = bankId, CompanyId = companyId, Code = "1000", Name = "Bank", Type = GlAccountType.Asset, IsActive = true },
                new GlAccount { Id = expenseId, CompanyId = companyId, Code = "5000", Name = "Operating expense", Type = GlAccountType.Expense, IsActive = true },
                new GlAccount { Id = revenueId, CompanyId = companyId, Code = "4000", Name = "Sales", Type = GlAccountType.Income, IsActive = true });
            seed.Suppliers.Add(new Supplier { Id = supplierId, CompanyId = companyId, Code = "SUP-1", Name = "Supplier One", Currency = "USD" });
            seed.Customers.Add(new Customer { Id = customerId, CompanyId = companyId, Code = "CUS-1", Name = "Customer One", Currency = "USD" });

            seed.JournalEntries.AddRange(
                Journal(apInvoiceJournalId, "AP-INV-1", JournalSource.AP, new DateTime(2026, 12, 1)),
                Journal(apReversedInvoiceJournalId, "AP-INV-2", JournalSource.AP, new DateTime(2026, 12, 2)),
                Journal(apInvoiceReversalId, "AP-INV-2-REV", JournalSource.AP, new DateTime(2026, 12, 20), apReversedInvoiceJournalId),
                Journal(apPaymentJournalId, "AP-PAY-1", JournalSource.AP, new DateTime(2026, 12, 5)),
                Journal(apPaymentReversalId, "AP-PAY-1-REV", JournalSource.AP, new DateTime(2026, 12, 20), apPaymentJournalId),
                Journal(arInvoiceJournalId, "AR-INV-1", JournalSource.AR, new DateTime(2026, 12, 1)),
                Journal(arReversedInvoiceJournalId, "AR-INV-2", JournalSource.AR, new DateTime(2026, 12, 2)),
                Journal(arInvoiceReversalId, "AR-INV-2-REV", JournalSource.AR, new DateTime(2026, 12, 20), arReversedInvoiceJournalId),
                Journal(arReceiptJournalId, "AR-REC-1", JournalSource.AR, new DateTime(2026, 12, 5)),
                Journal(arReceiptReversalId, "AR-REC-1-REV", JournalSource.AR, new DateTime(2026, 12, 20), arReceiptJournalId));
            seed.JournalEntries.Local.Single(x => x.Id == apReversedInvoiceJournalId).Status = JournalStatus.Reversed;
            seed.JournalEntries.Local.Single(x => x.Id == arReversedInvoiceJournalId).Status = JournalStatus.Reversed;
            seed.JournalEntries.Local.Single(x => x.Id == apPaymentJournalId).Status = JournalStatus.Reversed;
            seed.JournalEntries.Local.Single(x => x.Id == apInvoiceReversalId).Reference = "AP-INV-2";
            seed.JournalEntries.Local.Single(x => x.Id == arInvoiceReversalId).Reference = "AR-INV-2";
            seed.JournalEntries.Local.Single(x => x.Id == apPaymentReversalId).Reference = "AP-PAY-1";
            seed.JournalEntries.Local.Single(x => x.Id == arReceiptJournalId).Status = JournalStatus.Reversed;
            seed.JournalEntries.Local.Single(x => x.Id == arReceiptReversalId).Reference = "AR-REC-1";
            seed.JournalLines.AddRange(
                Line(apInvoiceJournalId, expenseId, 100m, 0m), Line(apInvoiceJournalId, apControlId, 0m, 100m, "AP: AP-INV-1"),
                Line(apReversedInvoiceJournalId, expenseId, 50m, 0m), Line(apReversedInvoiceJournalId, apControlId, 0m, 50m, "AP: AP-INV-2"),
                Line(apInvoiceReversalId, apControlId, 50m, 0m), Line(apInvoiceReversalId, expenseId, 0m, 50m),
                Line(apPaymentJournalId, apControlId, 40m, 0m, $"AP settlement invoice {apInvoiceId:N}"), Line(apPaymentJournalId, bankId, 0m, 40m, "Cash/bank paid out"),
                Line(apPaymentReversalId, bankId, 40m, 0m), Line(apPaymentReversalId, apControlId, 0m, 40m),
                Line(arInvoiceJournalId, arControlId, 100m, 0m, "AR: AR-INV-1"), Line(arInvoiceJournalId, revenueId, 0m, 100m),
                Line(arReversedInvoiceJournalId, arControlId, 30m, 0m, "AR: AR-INV-2"), Line(arReversedInvoiceJournalId, revenueId, 0m, 30m),
                Line(arInvoiceReversalId, revenueId, 30m, 0m), Line(arInvoiceReversalId, arControlId, 0m, 30m),
                Line(arReceiptJournalId, bankId, 40m, 0m, "Cash/bank received"), Line(arReceiptJournalId, arControlId, 0m, 40m, $"AR settlement invoice {arInvoiceId:N}"),
                Line(arReceiptReversalId, arControlId, 40m, 0m), Line(arReceiptReversalId, bankId, 0m, 40m));

            seed.ApInvoices.AddRange(new[]
            {
                new ApInvoice
            {
                Id = apInvoiceId, CompanyId = companyId, SupplierId = supplierId,
                InvoiceNo = "AP-INV-1", InvoiceDate = new DateTime(2026, 12, 1),
                DueDate = new DateTime(2026, 12, 31), Currency = "USD", ExchangeRate = 1m,
                Subtotal = 100m, Total = 100m, Outstanding = 60m, Status = InvoiceStatus.Posted,
                JournalEntryId = apInvoiceJournalId
            },
                new ApInvoice
            {
                Id = apReversedInvoiceId, CompanyId = companyId, SupplierId = supplierId,
                InvoiceNo = "AP-INV-2", InvoiceDate = new DateTime(2026, 12, 2),
                DueDate = new DateTime(2026, 12, 31), Currency = "USD", ExchangeRate = 1m,
                Subtotal = 50m, Total = 50m, Outstanding = 50m, Status = InvoiceStatus.Posted,
                JournalEntryId = apReversedInvoiceJournalId
            }});
            seed.ApPayments.Add(new ApPayment
            {
                Id = apPaymentId, CompanyId = companyId, SupplierId = supplierId,
                PaymentNo = "AP-PAY-1", PaymentDate = new DateTime(2026, 12, 5),
                Currency = "USD", Amount = 40m, PaymentMethod = PaymentMethod.BankTransfer,
                JournalEntryId = apPaymentJournalId
            });
            seed.ApPaymentAllocations.Add(new ApPaymentAllocation
            {
                ApPaymentId = apPaymentId, ApInvoiceId = apInvoiceId, AmountApplied = 40m
            });
            seed.ArInvoices.AddRange(new[]
            {
                new ArInvoice
            {
                Id = arInvoiceId, CompanyId = companyId, CustomerId = customerId,
                InvoiceNo = "AR-INV-1", InvoiceDate = new DateTime(2026, 12, 1),
                DueDate = new DateTime(2026, 12, 31), Currency = "USD", ExchangeRate = 1m,
                Subtotal = 100m, Total = 100m, Outstanding = 100m, Status = InvoiceStatus.Posted,
                JournalEntryId = arInvoiceJournalId
            },
                new ArInvoice
            {
                Id = arReversedInvoiceId, CompanyId = companyId, CustomerId = customerId,
                InvoiceNo = "AR-INV-2", InvoiceDate = new DateTime(2026, 12, 2),
                DueDate = new DateTime(2026, 12, 31), Currency = "USD", ExchangeRate = 1m,
                Subtotal = 30m, Total = 30m, Outstanding = 30m, Status = InvoiceStatus.Posted,
                JournalEntryId = arReversedInvoiceJournalId
            }});
            seed.ArReceipts.Add(new ArReceipt
            {
                Id = arReceiptId, CompanyId = companyId, CustomerId = customerId,
                ReceiptNo = "AR-REC-1", ReceiptDate = new DateTime(2026, 12, 5),
                Currency = "USD", Amount = 40m, PaymentMethod = PaymentMethod.BankTransfer,
                JournalEntryId = arReceiptJournalId
            });
            seed.ArReceiptAllocations.Add(new ArReceiptAllocation
            {
                ArReceiptId = arReceiptId, ArInvoiceId = arInvoiceId, AmountApplied = 40m
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, tenantId: tenantId);
        var audit = new AuditService(ctx);
        var settings = new SettingsService(ctx);
        await settings.SetAsync(companyId, "recon.ap.accounts", apControlId.ToString(), null);
        await settings.SetAsync(companyId, "recon.ar.accounts", arControlId.ToString(), null);
        var governance = new GovernanceService(ctx, audit, settings);
        var gl = new GlPostingService(ctx, audit, new JournalControlOptions());
        var service = new ReconciliationService(ctx, gl, governance, settings, audit);

        var arSubledger = new ArService(ctx, gl);
        var arAgeingBefore = await arSubledger.GetAgeingAsync(companyId, beforeReversal);
        Assert.Equal(90m, arAgeingBefore.Sum(x => x.Total));
        var arAgeingAfter = await arSubledger.GetAgeingAsync(companyId, afterReversal);
        Assert.Equal(100m, arAgeingAfter.Sum(x => x.Total));

        var apBefore = await service.RunAsync(companyId, "AP", beforeReversal, Guid.NewGuid());
        var arBefore = await service.RunAsync(companyId, "AR", beforeReversal, Guid.NewGuid());
        Assert.Equal(110m, apBefore.SubledgerTotal);
        Assert.Equal(110m, apBefore.GlTotal);
        Assert.Equal("Reconciled", apBefore.Status);
        Assert.Equal(90m, arBefore.SubledgerTotal);
        Assert.Equal(90m, arBefore.GlTotal);
        Assert.Equal("Reconciled", arBefore.Status);

        var apAfter = await service.RunAsync(companyId, "AP", afterReversal, Guid.NewGuid());
        var arAfter = await service.RunAsync(companyId, "AR", afterReversal, Guid.NewGuid());
        Assert.Equal(100m, apAfter.SubledgerTotal);
        Assert.Equal(100m, apAfter.GlTotal);
        Assert.Equal("Reconciled", apAfter.Status);
        Assert.Equal(100m, arAfter.SubledgerTotal);
        Assert.Equal(100m, arAfter.GlTotal);
        Assert.Equal("Reconciled", arAfter.Status);
    }
}
