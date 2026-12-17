using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using Xunit;

namespace ApexERP.Tests;

public sealed class TaxCompliancePeriodIntegrationTests
{
    [PostgresFact]
    public async Task Tax_returns_include_the_whole_end_date_and_exclude_drafts_cancelled_and_next_day_invoices()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var customerId = Guid.NewGuid();
        var supplierId = Guid.NewGuid();
        var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var endAtMidnight = new DateTime(2026, 1, 31, 0, 0, 0, DateTimeKind.Utc);
        var endOfDay = new DateTime(2026, 1, 31, 23, 59, 0, DateTimeKind.Utc);
        var nextDay = new DateTime(2026, 2, 1, 0, 1, 0, DateTimeKind.Utc);

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId, Name = "Tax reporting tenant", IsActive = true
            });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Tax reporting company",
                BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true
            });
            seed.Customers.Add(new Customer
            {
                Id = customerId, CompanyId = companyId, Code = "TAX-CUSTOMER",
                Name = "Tax customer", Currency = "USD", IsActive = true
            });
            seed.Suppliers.Add(new Supplier
            {
                Id = supplierId, CompanyId = companyId, Code = "TAX-SUPPLIER",
                Name = "Tax supplier", Currency = "USD", WhtRate = 0.1m, IsActive = true
            });
            seed.ArInvoices.AddRange(
                new ArInvoice { CompanyId = companyId, CustomerId = customerId, InvoiceNo = "AR-END-DAY", InvoiceDate = endOfDay, DueDate = endOfDay.AddDays(30), VatAmount = 15m, Status = InvoiceStatus.Posted },
                new ArInvoice { CompanyId = companyId, CustomerId = customerId, InvoiceNo = "AR-NEXT-DAY", InvoiceDate = nextDay, DueDate = nextDay.AddDays(30), VatAmount = 99m, Status = InvoiceStatus.Posted },
                new ArInvoice { CompanyId = companyId, CustomerId = customerId, InvoiceNo = "AR-DRAFT", InvoiceDate = endOfDay, DueDate = endOfDay.AddDays(30), VatAmount = 77m, Status = InvoiceStatus.Draft },
                new ArInvoice { CompanyId = companyId, CustomerId = customerId, InvoiceNo = "AR-CANCELLED", InvoiceDate = endOfDay, DueDate = endOfDay.AddDays(30), VatAmount = 55m, Status = InvoiceStatus.Cancelled });
            seed.ApInvoices.AddRange(
                new ApInvoice { CompanyId = companyId, SupplierId = supplierId, InvoiceNo = "AP-END-DAY", InvoiceDate = endOfDay, DueDate = endOfDay.AddDays(30), VatAmount = 5m, WhtAmount = 2m, Subtotal = 100m, Status = InvoiceStatus.Posted },
                new ApInvoice { CompanyId = companyId, SupplierId = supplierId, InvoiceNo = "AP-NEXT-DAY", InvoiceDate = nextDay, DueDate = nextDay.AddDays(30), VatAmount = 90m, WhtAmount = 9m, Subtotal = 900m, Status = InvoiceStatus.Posted });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var tax = new TaxComplianceService(context);
        var vat = await tax.GenerateVatReturnAsync(companyId, start, endAtMidnight);
        var wht = await tax.GenerateWhtReportAsync(companyId, start, endAtMidnight);

        Assert.Equal(15m, vat.OutputVat);
        Assert.Equal(5m, vat.InputVat);
        Assert.Equal(10m, vat.NetVatPayable);
        Assert.Single(wht);
        Assert.Equal("AP-END-DAY", wht[0].InvoiceNo);
        Assert.Equal(2m, wht[0].WhtAmount);
    }

    [Fact]
    public async Task Tax_reporting_rejects_a_reversed_period()
    {
        var service = new TaxComplianceService(null!);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.GenerateVatReturnAsync(Guid.NewGuid(),
                new DateTime(2026, 2, 1), new DateTime(2026, 1, 31)));
    }
}
