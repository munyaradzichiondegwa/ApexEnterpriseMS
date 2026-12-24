using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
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
                Reference = "WHT supplier invoice"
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
                Reference = "Partial supplier payment"
            });
            seed.ApInvoices.Add(new ApInvoice
            {
                Id = partialInvoiceId, CompanyId = companyId, SupplierId = supplierId,
                InvoiceNo = "PINV-WHT-AGE-2", InvoiceDate = invoiceDate,
                DueDate = asOfDate, Currency = "USD", ExchangeRate = 1m,
                Subtotal = 100m, VatAmount = 0m, WhtAmount = 10m,
                Total = 100m, Outstanding = 70m, Status = InvoiceStatus.Partial,
                JournalEntryId = journalId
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
                Reference = "Payment after ageing date"
            });
            seed.ApInvoices.Add(new ApInvoice
            {
                Id = paidInvoiceId, CompanyId = companyId, SupplierId = supplierId,
                InvoiceNo = "PINV-WHT-AGE-3", InvoiceDate = invoiceDate,
                DueDate = asOfDate, Currency = "USD", ExchangeRate = 1m,
                Subtotal = 100m, VatAmount = 0m, WhtAmount = 10m,
                Total = 100m, Outstanding = 0m, Status = InvoiceStatus.Paid,
                JournalEntryId = journalId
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
}
