using ApexERP.Application.Services;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Xunit;

namespace ApexERP.Tests;

public sealed class FrameworkAccountingRuleIntegrationTests
{
    [PostgresFact]
    public async Task Framework_policies_require_separate_preparer_reviewer_approver_publisher_and_resolve_PAAB_override_first()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var preparer = Guid.NewGuid();
        var reviewer = Guid.NewGuid();
        var approver = Guid.NewGuid();
        var publisher = Guid.NewGuid();
        var localPreparer = Guid.NewGuid();
        var localReviewer = Guid.NewGuid();
        var localApprover = Guid.NewGuid();
        var localPublisher = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Framework Policy Tenant" });
            seed.Companies.Add(new Company { Id = companyId, TenantId = tenantId, Name = "Framework Policy Company", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var service = new FrameworkAccountingRuleService(context, new AuditService(context));
        var baseRule = await service.CreateDraftAsync(companyId, preparer, new FrameworkAccountingPolicyDraftRequest(
            "IFRS", "ZW", "IFRS Accounting Standards 2026", "ppe", "IAS 16", 1,
            new DateTime(2026, 1, 1), null,
            "Recognise an item when the entity controls the resource and recognition criteria are met.",
            "Measure initially at cost and apply the entity-approved subsequent measurement policy.",
            "Present gross cost, accumulated depreciation and impairment with clear classification.",
            """{"required":["measurement-basis","useful-life","depreciation-method","reconciliation"]}""",
            "Entity policy approved for this reporting period after technical accounting assessment.",
            "https://www.ifrs.org/issued-standards/list-of-standards/ias-16-property-plant-and-equipment/"));
        Assert.Equal("Draft", baseRule.Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ReviewAsync(companyId, "ZW", "IFRS", "ppe", 1, preparer));
        await service.ReviewAsync(companyId, "ZW", "IFRS", "ppe", 1, reviewer);
        await service.ApproveAsync(companyId, "ZW", "IFRS", "ppe", 1, approver);
        await service.PublishAsync(companyId, "ZW", "IFRS", "ppe", 1, publisher);

        var localRule = await service.CreateDraftAsync(companyId, localPreparer, new FrameworkAccountingPolicyDraftRequest(
            "IFRS", "ZW", "Zimbabwe PAAB local pronouncement register 2026", "ppe", "IAS 16 as locally adopted",
            2, new DateTime(2026, 1, 1), null,
            "Apply the locally adopted recognition requirements and document any PAAB-specific departure.",
            "Apply the measurement basis required by the effective local pronouncement and retain source evidence.",
            "Present the local statutory disclosures separately from the underlying IFRS mapping.",
            """{"required":["local-pronouncement","measurement-basis","local-statutory-disclosure"]}""",
            "Local override requires the exact effective Gazette and PAAB pronouncement to be retained.",
            "https://www.paab.org.zw/",
            true, "PAAB", "SI 137 of 2026", "PAAB local pronouncement reference ZW-TEST-001"));
        await service.ReviewAsync(companyId, "ZW", "IFRS", "ppe", 2, localReviewer);
        await service.ApproveAsync(companyId, "ZW", "IFRS", "ppe", 2, localApprover);
        await service.PublishAsync(companyId, "ZW", "IFRS", "ppe", 2, localPublisher);

        var coverage = await service.GetCoverageAsync(companyId, "ZW", "IFRS", new DateTime(2026, 12, 31));
        Assert.False(coverage.CoverageComplete);
        Assert.False(coverage.RecognitionMeasurementEngineComplete);
        Assert.False(coverage.PresentationEngineComplete);
        Assert.False(coverage.DisclosureTemplateEngineComplete);
        var ppe = Assert.Single(coverage.Requirements.Where(x => x.TopicCode == "ppe"));
        Assert.Equal("Policy configured — accounting engine integration and independent validation pending", ppe.Status);
        Assert.Equal(localRule.RuleId, ppe.EffectiveRule!.RuleId);
        Assert.True(ppe.EffectiveRule.IsLocalOverride);
        Assert.Contains("SI 137 of 2026", coverage.ComplianceBoundary);
        var policies = await service.ListAsync(companyId, "ZW", "IFRS", "ppe");
        Assert.Equal(2, policies.Count);
        Assert.Contains(policies, x => x.Status == "Published" && !x.IsLocalOverride);
        Assert.Contains(policies, x => x.Status == "Published" && x.IsLocalOverride);
    }

    [PostgresFact]
    public async Task Framework_policy_publish_rejects_overlapping_effective_periods_in_the_same_precedence_layer()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Framework Overlap Tenant" });
            seed.Companies.Add(new Company { Id = companyId, TenantId = tenantId, Name = "Framework Overlap Company", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var service = new FrameworkAccountingRuleService(context, new AuditService(context));
        async Task CreateAndApprove(int version, Guid maker, Guid reviewer, Guid approver)
        {
            await service.CreateDraftAsync(companyId, maker, new FrameworkAccountingPolicyDraftRequest(
                "US_GAAP", "US", "FASB ASC current codification", "revenue", "ASC 606", version,
                new DateTime(2026, 1, 1), null,
                "Recognise revenue when the applicable contract recognition criteria are satisfied.",
                "Measure the transaction price under the approved policy and documented estimates.",
                "Present contract assets, contract liabilities and revenue in the appropriate classifications.",
                """{"required":["contract-balances","disaggregation","performance-obligations"]}""",
                "Entity-specific accounting policy rationale approved for the selected reporting period.",
                "https://asc.fasb.org/"));
            await service.ReviewAsync(companyId, "US", "US_GAAP", "revenue", version, reviewer);
            await service.ApproveAsync(companyId, "US", "US_GAAP", "revenue", version, approver);
        }

        await CreateAndApprove(1, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await service.PublishAsync(companyId, "US", "US_GAAP", "revenue", 1, Guid.NewGuid());
        await CreateAndApprove(2, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.PublishAsync(companyId, "US", "US_GAAP", "revenue", 2, Guid.NewGuid()));
    }

    [PostgresFact]
    public async Task Framework_matrix_catalogue_covers_specialist_reporting_topics_without_claiming_engine_completeness()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId, Name = "Framework matrix coverage tenant"
            });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Framework matrix coverage company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var service = new FrameworkAccountingRuleService(context, new AuditService(context));
        var specialistTopics = new[]
        {
            "share-based-payments", "held-for-sale-discontinued-operations",
            "insurance-contracts", "earnings-per-share", "interim-financial-reporting",
            "hyperinflation", "exploration-evaluation", "social-benefits"
        };

        foreach (var framework in new[] { "IFRS", "IFRS_FOR_SME", "US_GAAP", "IPSAS_ACCRUAL" })
        {
            var coverage = await service.GetCoverageAsync(
                companyId, "ZW", framework, new DateTime(2026, 12, 31));
            foreach (var topic in specialistTopics)
            {
                var requirement = Assert.Single(coverage.Requirements.Where(x => x.TopicCode == topic));
                Assert.False(string.IsNullOrWhiteSpace(requirement.StandardReference));
                Assert.NotEqual(
                    "Confirm applicable current edition in the authoritative standard-setter source",
                    requirement.StandardReference);
            }

            Assert.False(coverage.PolicyConfigurationComplete);
            Assert.False(coverage.RecognitionMeasurementEngineComplete);
            Assert.False(coverage.PresentationEngineComplete);
            Assert.False(coverage.DisclosureTemplateEngineComplete);
            Assert.False(coverage.CoverageComplete);
        }
    }
}
