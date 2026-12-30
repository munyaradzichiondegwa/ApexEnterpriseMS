using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class ApAgeingWithholdingTaxIntegrationTests
{
    [PostgresFact]
    public async Task AP_ageing_excludes_withholding_tax_from_supplier_payable_balance()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var journalId = Guid.NewGuid();
        var partialJournalId = Guid.NewGuid();
        var paidInvoiceJournalId = Guid.NewGuid();
        var invoiceId = Guid.NewGuid();
        var partialInvoiceId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();
        var paymentJournalId = Guid.NewGuid();
        var paidInvoiceId = Guid.NewGuid();
        var paidPaymentId = Guid.NewGuid();
        var paidPaymentJournalId = Guid.NewGuid();
        var nextPeriodId = Guid.NewGuid();
        var invoiceDate = new DateTime(2026, 12, 1);
        var asOfDate = new DateTime(2026, 12, 31);

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId, Name = "AP WHT ageing test tenant"
            });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "AP WHT ageing test company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31)
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = nextPeriodId, CompanyId = companyId, Year = 2027, PeriodNo = 1,
                StartDate = new DateTime(2027, 1, 1), EndDate = new DateTime(2027, 1, 31)
            });
            seed.Suppliers.Add(new Supplier
            {
                Id = supplierId, CompanyId = companyId, Code = "SUP-WHT",
                Name = "WHT Supplier", Currency = "USD", WhtApplicable = true, WhtRate = 0.10m
            });
            seed.JournalEntries.Add(new JournalEntry
            {
                Id = journalId, CompanyId = companyId, PeriodId = periodId,
                EntryNo = "AP-WHT-AGE-1", EntryDate = invoiceDate,
                Source = JournalSource.AP, Status = JournalStatus.Posted,
                Reference = "PINV-WHT-AGE-1"
            });
            seed.JournalEntries.AddRange(
                new JournalEntry
                {
                    Id = partialJournalId, CompanyId = companyId, PeriodId = periodId,
                    EntryNo = "AP-WHT-AGE-2", EntryDate = invoiceDate,
                    Source = JournalSource.AP, Status = JournalStatus.Posted, Reference = "PINV-WHT-AGE-2"
                },
                new JournalEntry
                {
                    Id = paidInvoiceJournalId, CompanyId = companyId, PeriodId = periodId,
                    EntryNo = "AP-WHT-AGE-3", EntryDate = invoiceDate,
                    Source = JournalSource.AP, Status = JournalStatus.Posted, Reference = "PINV-WHT-AGE-3"
                });
            seed.ApInvoices.Add(new ApInvoice
            {
                Id = invoiceId, CompanyId = companyId, SupplierId = supplierId,
                InvoiceNo = "PINV-WHT-AGE-1", InvoiceDate = invoiceDate,
                DueDate = asOfDate, Currency = "USD", ExchangeRate = 1m,
                Subtotal = 100m, VatAmount = 0m, WhtAmount = 10m,
                Total = 100m, Outstanding = 90m, Status = InvoiceStatus.Posted,
                JournalEntryId = journalId
            });
            seed.JournalEntries.Add(new JournalEntry
            {
                Id = paymentJournalId, CompanyId = companyId, PeriodId = periodId,
                EntryNo = "AP-WHT-AGE-PAY-1", EntryDate = new DateTime(2026, 12, 15),
                Source = JournalSource.AP, Status = JournalStatus.Posted,
                Reference = "PAY-WHT-AGE-1"
            });
            seed.ApInvoices.Add(new ApInvoice
            {
                Id = partialInvoiceId, CompanyId = companyId, SupplierId = supplierId,
                InvoiceNo = "PINV-WHT-AGE-2", InvoiceDate = invoiceDate,
                DueDate = asOfDate, Currency = "USD", ExchangeRate = 1m,
                Subtotal = 100m, VatAmount = 0m, WhtAmount = 10m,
                Total = 100m, Outstanding = 70m, Status = InvoiceStatus.Partial,
                JournalEntryId = partialJournalId
            });
            seed.ApPayments.Add(new ApPayment
            {
                Id = paymentId, CompanyId = companyId, SupplierId = supplierId,
                PaymentNo = "PAY-WHT-AGE-1", PaymentDate = new DateTime(2026, 12, 15),
                Currency = "USD", Amount = 20m, JournalEntryId = paymentJournalId,
                Allocations =
                {
                    new ApPaymentAllocation
                    {
                        Id = Guid.NewGuid(), ApInvoiceId = partialInvoiceId, AmountApplied = 20m
                    }
                }
            });
            seed.JournalEntries.Add(new JournalEntry
            {
                Id = paidPaymentJournalId, CompanyId = companyId, PeriodId = nextPeriodId,
                EntryNo = "AP-WHT-AGE-PAY-2", EntryDate = new DateTime(2027, 1, 15),
                Source = JournalSource.AP, Status = JournalStatus.Posted,
                Reference = "PAY-WHT-AGE-2"
            });
            seed.ApInvoices.Add(new ApInvoice
            {
                Id = paidInvoiceId, CompanyId = companyId, SupplierId = supplierId,
                InvoiceNo = "PINV-WHT-AGE-3", InvoiceDate = invoiceDate,
                DueDate = asOfDate, Currency = "USD", ExchangeRate = 1m,
                Subtotal = 100m, VatAmount = 0m, WhtAmount = 10m,
                Total = 100m, Outstanding = 0m, Status = InvoiceStatus.Paid,
                JournalEntryId = paidInvoiceJournalId
            });
            seed.ApPayments.Add(new ApPayment
            {
                Id = paidPaymentId, CompanyId = companyId, SupplierId = supplierId,
                PaymentNo = "PAY-WHT-AGE-2", PaymentDate = new DateTime(2027, 1, 15),
                Currency = "USD", Amount = 90m, JournalEntryId = paidPaymentJournalId,
                Allocations =
                {
                    new ApPaymentAllocation
                    {
                        Id = Guid.NewGuid(), ApInvoiceId = paidInvoiceId, AmountApplied = 90m
                    }
                }
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var audit = new AuditService(context);
        var gl = new GlPostingService(context, audit, new JournalControlOptions());
        var service = new ApService(context, gl);

        var ageing = await service.GetAgeingAsync(companyId, asOfDate);

        var supplier = Assert.Single(ageing);
        Assert.Equal(supplierId, supplier.SupplierId);
        Assert.Equal(250m, supplier.Current);
        Assert.Equal(0m, supplier.Days30);
        Assert.Equal(0m, supplier.Days60);
        Assert.Equal(0m, supplier.Days90Plus);
        Assert.Equal(250m, supplier.Total);
    }

    [PostgresFact]
    public async Task AP_ageing_reconstructs_invoice_and_payment_reversals_at_their_effective_dates()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var decemberPeriodId = Guid.NewGuid();
        var januaryPeriodId = Guid.NewGuid();
        var reversedInvoiceId = Guid.NewGuid();
        var activeInvoiceId = Guid.NewGuid();
        var reversedInvoiceJournalId = Guid.NewGuid();
        var invoiceReversalJournalId = Guid.NewGuid();
        var activeInvoiceJournalId = Guid.NewGuid();
        var reversedPaymentJournalId = Guid.NewGuid();
        var paymentReversalJournalId = Guid.NewGuid();
        var paymentId = Guid.NewGuid();
        var beforeReversal = new DateTime(2026, 12, 31);
        var afterReversal = new DateTime(2027, 1, 31);
        var reversalDate = new DateTime(2027, 1, 10);

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId, Name = "AP reversal ageing tenant"
            });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "AP reversal ageing company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.AccountingPeriods.AddRange(
                new AccountingPeriod
                {
                    Id = decemberPeriodId, CompanyId = companyId, Year = 2026, PeriodNo = 12,
                    StartDate = new DateTime(2026, 12, 1), EndDate = beforeReversal
                },
                new AccountingPeriod
                {
                    Id = januaryPeriodId, CompanyId = companyId, Year = 2027, PeriodNo = 1,
                    StartDate = new DateTime(2027, 1, 1), EndDate = afterReversal
                });
            seed.Suppliers.Add(new Supplier
            {
                Id = supplierId, CompanyId = companyId, Code = "SUP-REV-AGE",
                Name = "Reversal ageing supplier", Currency = "USD"
            });
            seed.JournalEntries.AddRange(
                new JournalEntry
                {
                    Id = reversedInvoiceJournalId, CompanyId = companyId, PeriodId = decemberPeriodId,
                    EntryNo = "AP-REV-AGE-INV-1", EntryDate = new DateTime(2026, 12, 1),
                    Source = JournalSource.AP, Status = JournalStatus.Reversed, Reference = "AP-REV-AGE-001"
                },
                new JournalEntry
                {
                    Id = invoiceReversalJournalId, CompanyId = companyId, PeriodId = januaryPeriodId,
                    EntryNo = "AP-REV-AGE-INV-1-R", EntryDate = reversalDate,
                    Source = JournalSource.AP, Status = JournalStatus.Posted,
                    ReversalOfId = reversedInvoiceJournalId, Reference = "AP-REV-AGE-001"
                },
                new JournalEntry
                {
                    Id = activeInvoiceJournalId, CompanyId = companyId, PeriodId = decemberPeriodId,
                    EntryNo = "AP-REV-AGE-INV-2", EntryDate = new DateTime(2026, 12, 2),
                    Source = JournalSource.AP, Status = JournalStatus.Posted, Reference = "AP-REV-AGE-002"
                },
                new JournalEntry
                {
                    Id = reversedPaymentJournalId, CompanyId = companyId, PeriodId = decemberPeriodId,
                    EntryNo = "AP-REV-AGE-PAY-1", EntryDate = new DateTime(2026, 12, 15),
                    Source = JournalSource.AP, Status = JournalStatus.Reversed, Reference = "AP-REV-AGE-PAY-1"
                },
                new JournalEntry
                {
                    Id = paymentReversalJournalId, CompanyId = companyId, PeriodId = januaryPeriodId,
                    EntryNo = "AP-REV-AGE-PAY-1-R", EntryDate = reversalDate,
                    Source = JournalSource.AP, Status = JournalStatus.Posted,
                    ReversalOfId = reversedPaymentJournalId, Reference = "AP-REV-AGE-PAY-1"
                });
            // Reversal evidence must contain the original balanced lines, not just journal headers.
            var control = new GlAccount { CompanyId = companyId, Code = "2100", Name = "AP control", Type = GlAccountType.Liability };
            var offset = new GlAccount { CompanyId = companyId, Code = "1000", Name = "Offset", Type = GlAccountType.Asset };
            seed.GlAccounts.AddRange(control, offset);
            void AddPair(Guid journalId, decimal amount, bool debitControl)
            {
                seed.JournalLines.AddRange(
                    new JournalLine { JournalEntryId = journalId, GlAccountId = control.Id, Currency = "USD", ExchangeRate = 1m,
                        Debit = debitControl ? amount : 0m, BaseDebit = debitControl ? amount : 0m,
                        Credit = debitControl ? 0m : amount, BaseCredit = debitControl ? 0m : amount },
                    new JournalLine { JournalEntryId = journalId, GlAccountId = offset.Id, Currency = "USD", ExchangeRate = 1m,
                        Debit = debitControl ? 0m : amount, BaseDebit = debitControl ? 0m : amount,
                        Credit = debitControl ? amount : 0m, BaseCredit = debitControl ? amount : 0m });
            }
            AddPair(reversedInvoiceJournalId, 40m, false);
            AddPair(invoiceReversalJournalId, 40m, true);
            AddPair(activeInvoiceJournalId, 100m, false);
            AddPair(reversedPaymentJournalId, 30m, true);
            AddPair(paymentReversalJournalId, 30m, false);
            seed.ApInvoices.AddRange(
                new ApInvoice
                {
                    Id = reversedInvoiceId, CompanyId = companyId, SupplierId = supplierId,
                    InvoiceNo = "AP-REV-AGE-001", InvoiceDate = new DateTime(2026, 12, 1),
                    DueDate = beforeReversal, Currency = "USD", ExchangeRate = 1m,
                    Subtotal = 40m, Total = 40m, Outstanding = 0m, Status = InvoiceStatus.Cancelled,
                    JournalEntryId = reversedInvoiceJournalId, ReversalJournalEntryId = invoiceReversalJournalId,
                    ReversedAtUtc = reversalDate
                },
                new ApInvoice
                {
                    Id = activeInvoiceId, CompanyId = companyId, SupplierId = supplierId,
                    InvoiceNo = "AP-REV-AGE-002", InvoiceDate = new DateTime(2026, 12, 2),
                    DueDate = beforeReversal, Currency = "USD", ExchangeRate = 1m,
                    Subtotal = 100m, Total = 100m, Outstanding = 100m, Status = InvoiceStatus.Posted,
                    JournalEntryId = activeInvoiceJournalId
                });
            seed.ApPayments.Add(new ApPayment
            {
                Id = paymentId, CompanyId = companyId, SupplierId = supplierId,
                PaymentNo = "AP-REV-AGE-PAY-1", PaymentDate = new DateTime(2026, 12, 15),
                Currency = "USD", Amount = 30m, PaymentMethod = PaymentMethod.BankTransfer,
                JournalEntryId = reversedPaymentJournalId
            });
            seed.ApPaymentAllocations.Add(new ApPaymentAllocation
            {
                ApPaymentId = paymentId, ApInvoiceId = activeInvoiceId, AmountApplied = 30m
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var gl = new GlPostingService(context, new AuditService(context), new JournalControlOptions());
        var service = new ApService(context, gl);

        var audit = new AuditService(context);
        var settings = new SettingsService(context);
        var controls = new ApControlsService(context, service, new GovernanceService(context, audit, settings), settings, audit);
        var statement = new[] { new StatementLine("AP-REV-AGE-001", 40m), new StatementLine("AP-REV-AGE-002", 70m) };
        var historical = System.Text.Json.JsonSerializer.SerializeToElement(
            await controls.ReconcileStatementAsync(companyId, supplierId, statement, beforeReversal));
        Assert.Equal(110m, historical.GetProperty("LedgerTotal").GetDecimal());
        Assert.Equal(0m, historical.GetProperty("Difference").GetDecimal());
        var current = System.Text.Json.JsonSerializer.SerializeToElement(
            await controls.ReconcileStatementAsync(companyId, supplierId, statement, afterReversal));
        Assert.Equal(100m, current.GetProperty("LedgerTotal").GetDecimal());
        Assert.Equal(10m, current.GetProperty("Difference").GetDecimal());
        Assert.Single(current.GetProperty("OnlyOnStatement").EnumerateArray());
        var before = await service.GetAgeingAsync(companyId, beforeReversal);
        Assert.Equal(110m, Assert.Single(before).Total);

        var after = await service.GetAgeingAsync(companyId, afterReversal);
        Assert.Equal(100m, Assert.Single(after).Total);
        Assert.Equal(100m, after.Single().Days60);

        var cancelledInvoice = await context.ApInvoices.SingleAsync(x => x.Id == reversedInvoiceId);
        var exactReversedAt = cancelledInvoice.ReversedAtUtc!.Value;
        cancelledInvoice.ReversedAtUtc = reversalDate.AddDays(-1);
        await context.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetAgeingAsync(companyId, afterReversal));
        cancelledInvoice.ReversedAtUtc = exactReversedAt;
        await context.SaveChangesAsync();

        var strayDraftReversal = new JournalEntry
        {
            CompanyId = companyId, PeriodId = januaryPeriodId,
            EntryNo = "AP-REV-AGE-INV-2-DRAFT-REV",
            EntryDate = afterReversal, Source = JournalSource.AP,
            Reference = "AP-REV-AGE-002", Status = JournalStatus.Draft,
            ReversalOfId = activeInvoiceJournalId
        };
        context.JournalEntries.Add(strayDraftReversal);
        await context.SaveChangesAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetAgeingAsync(companyId, beforeReversal));
        context.JournalEntries.Remove(strayDraftReversal);
        await context.SaveChangesAsync();
    }

}
