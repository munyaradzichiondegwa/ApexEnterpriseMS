using ApexERP.Application.Services;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Xunit;

namespace ApexERP.Tests;

public sealed class ZimbabweDswtWithholdingRegisterTests
{
    [PostgresFact]
    public async Task Local_Zimbabwe_supplier_cannot_be_recorded_as_a_DSWT_withholding()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "DSWT local supplier guard",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId);
        var service = new ZimbabweDswtWithholdingRegisterService(ctx, new AuditService(ctx));
        var request = new ZimbabweDswtRecordRequest(
            "LOCAL-PAY-001", "Zimbabwe Bank", "Local Digital Supplier", "ZW",
            "USD", DateTime.UtcNow, "Bank payment and supplier evidence", null,
            new ZimbabweDigitalServicesTaxRequest(
                100m, ZimbabweDigitalServiceKind.ElectronicService,
                ZimbabweSupplierVatStatus.NotRegistered, ZimbabweDigitalPaymentRoute.ZimbabweIntermediary,
                true, false, false));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.RecordWithholdingAsync(companyId, request));
        Assert.Contains("local Zimbabwe suppliers", error.Message, StringComparison.OrdinalIgnoreCase);
    }
}
