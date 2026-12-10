using ApexERP.Application.Services;
using ApexERP.Domain.Entities;
using Xunit;

namespace ApexERP.Tests;

public sealed class ManagementPerformanceMeasureIntegrationTests
{
    [PostgresFact]
    public async Task Mpm_reconciliation_requires_quantified_bridge_and_independent_approval()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var preparer = Guid.NewGuid();
        var approver = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId, Name = "IFRS 18 MPM Test Tenant"
            });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "IFRS 18 MPM Test Company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, tenantId: tenantId);
        var service = new ManagementPerformanceMeasureService(ctx, new AuditService(ctx));
        var reconciliation = new List<ManagementPerformanceMeasureAdjustment>
        {
            new("Exclude restructuring costs", 125m, -25m, 0m),
            new("Exclude acquisition-related costs", 75m, -15m, -5m)
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateDraftAsync(
            companyId, "Adjusted Operating Profit", "Management adjusted performance measure",
            "Used by management to assess recurring operating performance",
            "Investor presentations and results announcements", "OperatingProfitOrLoss", 1000m,
            "USD", new DateTime(2027, 1, 1), new DateTime(2027, 12, 31),
            reconciliation, 1201m, preparer));

        var draft = await service.CreateDraftAsync(
            companyId, "Adjusted Operating Profit", "Management adjusted performance measure",
            "Used by management to assess recurring operating performance",
            "Investor presentations and results announcements", "OperatingProfitOrLoss", 1000m,
            "USD", new DateTime(2027, 1, 1), new DateTime(2027, 12, 31),
            reconciliation, 1200m, preparer);

        Assert.Equal("Draft", draft.Status);
        Assert.Equal(1200m, draft.ReconciledAmount);
        Assert.Equal(-40m, draft.Reconciliation.Sum(x => x.TaxEffect));
        Assert.Equal(-5m, draft.Reconciliation.Sum(x => x.NonControllingInterestEffect));

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ApproveAsync(
            companyId, draft.MeasureName, draft.PeriodStart, draft.PeriodEnd, preparer));

        var approved = await service.ApproveAsync(
            companyId, draft.MeasureName, draft.PeriodStart, draft.PeriodEnd, approver);
        Assert.Equal("Approved", approved.Status);
        Assert.Equal(approver, approved.ApprovedBy);

        var measures = await service.ListAsync(companyId, new DateTime(2027, 1, 1), new DateTime(2027, 12, 31));
        var stored = Assert.Single(measures);
        Assert.Equal("Approved", stored.Status);
        Assert.Equal(1200m, stored.ReconciledAmount);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ApproveAsync(
            companyId, draft.MeasureName, draft.PeriodStart, draft.PeriodEnd, Guid.NewGuid()));
    }
}
