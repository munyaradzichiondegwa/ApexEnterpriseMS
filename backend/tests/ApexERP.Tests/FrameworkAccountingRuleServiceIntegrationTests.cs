using ApexERP.Application.Services;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Xunit;

namespace ApexERP.Tests;

public sealed class FrameworkAccountingRuleServiceIntegrationTests
{
    [PostgresFact]
    public async Task Framework_policy_requires_independent_review_approval_and_publication_and_never_self_certifies_coverage()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var preparer = Guid.NewGuid();
        var reviewer = Guid.NewGuid();
        var approver = Guid.NewGuid();
        var publisher = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Framework Policy Tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Framework Policy Company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var service = new FrameworkAccountingRuleService(context, new AuditService(context));
        var draft = new FrameworkAccountingPolicyDraftRequest(
            "IFRS", "ZW", "IFRS Required 2026", "revenue", "IFRS 15", 1,
            new DateTime(2026, 1, 1), null,
            "Recognise revenue when control transfers under the approved policy.",
            "Measure transaction price using the approved consideration model.",
            "Present contract assets and liabilities separately where required.",
            """{"requiredSchedules":["contract balances","disaggregation"],"comparatives":true}""",
            "Policy approved for the entity after assessment of material contract terms.",
            "https://www.ifrs.org/issued-standards/list-of-standards/ifrs-15-revenue-from-contracts-with-customers/");

        var created = await service.CreateDraftAsync(companyId, preparer, draft);
        Assert.Equal("Draft", created.Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ReviewAsync(companyId, "ZW", "IFRS", "revenue", 1, preparer));
        var reviewed = await service.ReviewAsync(companyId, "ZW", "IFRS", "revenue", 1, reviewer);
        Assert.Equal("Reviewed", reviewed.Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ApproveAsync(companyId, "ZW", "IFRS", "revenue", 1, reviewer));
        var approved = await service.ApproveAsync(companyId, "ZW", "IFRS", "revenue", 1, approver);
        Assert.Equal("Approved", approved.Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.PublishAsync(companyId, "ZW", "IFRS", "revenue", 1, approver));
        var published = await service.PublishAsync(companyId, "ZW", "IFRS", "revenue", 1, publisher);
        Assert.Equal("Published", published.Status);

        var listed = await service.ListAsync(companyId, "ZW", "IFRS", "revenue");
        Assert.Equal("Published", Assert.Single(listed).Status);
        var coverage = await service.GetCoverageAsync(companyId, "ZW", "IFRS", new DateTime(2026, 12, 18));
        Assert.False(coverage.CoverageComplete);
        Assert.Contains(coverage.Requirements, x => x.TopicCode == "revenue" && x.Status == "Policy configured — accounting engine integration and independent validation pending");
        Assert.Contains(coverage.Requirements, x => x.Status == "Policy configuration required");
        Assert.Contains("SI 137 of 2026", coverage.ComplianceBoundary);
    }

    [PostgresFact]
    public async Task Framework_policy_catalogue_is_distinct_for_all_four_required_accounting_frameworks()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Framework Catalogue Tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Framework Catalogue Company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var service = new FrameworkAccountingRuleService(context, new AuditService(context));
        var ifrs = await service.GetCoverageAsync(companyId, "ZW", "IFRS", new DateTime(2026, 12, 31));
        var sme = await service.GetCoverageAsync(companyId, "ZW", "IFRS_FOR_SME", new DateTime(2026, 12, 31));
        var usGaap = await service.GetCoverageAsync(companyId, "US", "US_GAAP", new DateTime(2026, 12, 31));
        var ipsas = await service.GetCoverageAsync(companyId, "ZW", "IPSAS_ACCRUAL", new DateTime(2026, 12, 31));

        Assert.True(ifrs.Requirements.Count >= 18);
        Assert.True(sme.Requirements.Count >= 17);
        Assert.True(usGaap.Requirements.Count >= 17);
        Assert.True(ipsas.Requirements.Count >= 18);
        Assert.False(ifrs.CoverageComplete);
        Assert.False(sme.CoverageComplete);
        Assert.False(usGaap.CoverageComplete);
        Assert.False(ipsas.CoverageComplete);
        Assert.Contains(ifrs.Requirements, x => x.TopicCode == "revenue" && x.StandardReference == "IFRS 15");
        Assert.Contains(sme.Requirements, x => x.TopicCode == "revenue" && x.StandardReference.Contains("Section 23"));
        Assert.Contains(usGaap.Requirements, x => x.TopicCode == "revenue" && x.StandardReference.Contains("606"));
        Assert.Contains(ipsas.Requirements, x => x.TopicCode == "budget-comparison" && x.StandardReference == "IPSAS 24");
        Assert.Contains(ifrs.Requirements, x => x.TopicCode == "intangible-assets" && x.StandardReference == "IAS 38");
        Assert.Contains(sme.Requirements, x => x.TopicCode == "government-grants-transfers" && x.StandardReference.Contains("Section 24"));
        Assert.Contains(usGaap.Requirements, x => x.TopicCode == "business-combinations" && x.StandardReference.Contains("805"));
        Assert.Contains(ipsas.Requirements, x => x.TopicCode == "government-grants-transfers" && x.StandardReference.Contains("IPSAS 48"));
        Assert.Contains(ipsas.Requirements, x => x.TopicCode == "subsequent-events" && x.StandardReference == "IPSAS 14");
    }
}
