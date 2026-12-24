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
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var audit = new AuditService(context);
        var gl = new GlPostingService(context, audit, new JournalControlOptions());
        var service = new ApService(context, gl);

        var ageing = await service.GetAgeingAsync(companyId, asOfDate);

        var supplier = Assert.Single(ageing);
        Assert.Equal(supplierId, supplier.SupplierId);
        Assert.Equal(90m, supplier.Current);
        Assert.Equal(0m, supplier.Days30);
        Assert.Equal(0m, supplier.Days60);
        Assert.Equal(0m, supplier.Days90Plus);
        Assert.Equal(90m, supplier.Total);
    }
}
