using ApexERP.Application.Services;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace ApexERP.Tests;

public sealed class ScheduledJobsTenantIsolationIntegrationTests
{
    [PostgresFact]
    public async Task Scheduled_job_receives_only_the_validated_company_and_tenant_scope()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantA = new CustomerOrganisation { Name = "Scheduled job tenant A" };
        var tenantB = new CustomerOrganisation { Name = "Scheduled job tenant B" };
        var inactiveTenant = new CustomerOrganisation { Name = "Inactive scheduled job tenant", IsActive = false };
        var companyA = new Company
        {
            TenantId = tenantA.Id, Name = "Scheduled job company A",
            BaseCurrency = "USD", FunctionalCurrency = "USD"
        };
        var companyASubsidiary = new Company
        {
            TenantId = tenantA.Id, Name = "Scheduled job company A subsidiary",
            ParentCompanyId = companyA.Id, BaseCurrency = "USD", FunctionalCurrency = "USD"
        };
        var companyB = new Company
        {
            TenantId = tenantB.Id, Name = "Scheduled job company B",
            BaseCurrency = "USD", FunctionalCurrency = "USD"
        };
        var inactiveCompany = new Company
        {
            TenantId = inactiveTenant.Id, Name = "Inactive scheduled job company",
            BaseCurrency = "USD", FunctionalCurrency = "USD"
        };

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.AddRange(tenantA, tenantB, inactiveTenant);
            seed.Companies.AddRange(companyA, companyASubsidiary, companyB, inactiveCompany);
            await seed.SaveChangesAsync();
        }

        var executions = 0;
        var probe = new JobDefinition(
            "tests.tenant-scope-probe",
            "Verify scheduled job tenant scope",
            _ => "2026-12-02",
            async (services, requestedCompanyId, cancellationToken) =>
            {
                var scopedDb = services.GetRequiredService<ApexErpDbContext>();
                Assert.Equal(companyA.Id, requestedCompanyId);
                Assert.Equal(companyA.Id, scopedDb.CurrentCompanyId);
                Assert.Equal(tenantA.Id, scopedDb.CurrentTenantId);

                var visibleCompanies = await scopedDb.Companies
                    .OrderBy(x => x.Name)
                    .Select(x => x.Id)
                    .ToListAsync(cancellationToken);
                Assert.Equal(
                    new[] { companyA.Id, companyASubsidiary.Id }.OrderBy(x => x).ToArray(),
                    visibleCompanies.OrderBy(x => x).ToArray());
                Assert.DoesNotContain(companyB.Id, visibleCompanies);
                Assert.DoesNotContain(inactiveCompany.Id, visibleCompanies);

                Interlocked.Increment(ref executions);
                return "tenant scope verified";
            });

        using var root = new ServiceCollection()
            .AddScoped<ApexErpDbContext>(_ => db.NewContext(null))
            .BuildServiceProvider();

        var now = new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);
        var ran = await ScheduledJobs.RunDueForCompanyAsync(root, companyA.Id, now, new[] { probe });

        Assert.Equal(1, ran);
        Assert.Equal(1, executions);

        await using (var verify = db.NewContext(companyA.Id, tenantId: tenantA.Id))
        {
            var execution = await verify.JobExecutions.SingleAsync(x =>
                x.CompanyId == companyA.Id && x.JobCode == probe.Code && x.RunKey == "2026-12-02");
            Assert.Equal("Succeeded", execution.Status);
            Assert.Equal("tenant scope verified", execution.Message);
        }

        // The scheduler revalidates company and tenant activation immediately before each job.
        var inactiveRan = await ScheduledJobs.RunDueForCompanyAsync(root, inactiveCompany.Id, now, new[] { probe });
        Assert.Equal(0, inactiveRan);
        Assert.Equal(1, executions);
    }
}
