using ApexERP.Application.Services;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Xunit;

namespace ApexERP.Tests;

public sealed class GroupCrossFrameworkPolicyGovernanceIntegrationTests
{
    [PostgresFact]
    public async Task Group_policy_governance_keeps_cross_framework_topics_complete_but_never_assumes_equivalence()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var parentId = Guid.NewGuid();
        var subsidiaryId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
                { Id = tenantId, Name = "Cross-framework policy tenant" });
            seed.Companies.AddRange(
                new Company
                {
                    Id = parentId, TenantId = tenantId, Name = "Zimbabwe IFRS parent",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                },
                new Company
                {
                    Id = subsidiaryId, TenantId = tenantId, ParentCompanyId = parentId,
                    Name = "United States GAAP subsidiary",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                });
            seed.TenantJurisdictions.AddRange(
                new TenantJurisdiction
                {
                    TenantId = tenantId, CompanyId = parentId, CountryCode = "ZW",
                    ReportingFramework = "IFRS", IsPrimary = true, FunctionalCurrency = "USD",
                    ConfigurationStatus = "Verified"
                },
                new TenantJurisdiction
                {
                    TenantId = tenantId, CompanyId = subsidiaryId, CountryCode = "US",
                    ReportingFramework = "US_GAAP", IsPrimary = true, FunctionalCurrency = "USD",
                    ConfigurationStatus = "Verified"
                });
            await seed.SaveChangesAsync();
        }

        async Task PublishPolicy(Guid companyId, string framework, string jurisdiction,
            string topic, string reference, string recognition, string measurement, string presentation)
        {
            await using var context = db.NewContext(companyId, tenantId: tenantId);
            var service = new FrameworkAccountingRuleService(context, new AuditService(context));
            var request = new FrameworkAccountingPolicyDraftRequest(
                framework, jurisdiction, framework == "IFRS" ? "IFRS Accounting Standards 2026" : "US GAAP 2026",
                topic, reference, 1, new DateTime(2026, 1, 1), null,
                recognition, measurement, presentation,
                """{"requiredSchedules":["contract balances","disaggregation"],"comparatives":true}""",
                "The entity documented the applicable requirements and approved its policy after review of the underlying contracts.",
                framework == "IFRS"
                    ? "https://www.ifrs.org/issued-standards/list-of-standards/ifrs-15-revenue-from-contracts-with-customers/"
                    : "https://www.fasb.org/page/PageContent?pageId=/standards/accounting-standards-codification.html");
            var preparer = Guid.NewGuid();
            var reviewer = Guid.NewGuid();
            var approver = Guid.NewGuid();
            var publisher = Guid.NewGuid();
            await service.CreateDraftAsync(companyId, preparer, request);
            await service.ReviewAsync(companyId, jurisdiction, framework, topic, 1, reviewer);
            await service.ApproveAsync(companyId, jurisdiction, framework, topic, 1, approver);
            await service.PublishAsync(companyId, jurisdiction, framework, topic, 1, publisher);
        }

        await PublishPolicy(parentId, "IFRS", "ZW", "revenue", "IFRS 15",
            "Recognise revenue when control of the promised good or service transfers to the customer.",
            "Measure the transaction price using approved consideration and constrained variable consideration.",
            "Present contract assets and contract liabilities separately with related note cross-references.");
        await PublishPolicy(subsidiaryId, "US_GAAP", "US", "revenue", "ASC 606",
            "Recognise revenue when control of the promised good or service transfers to the customer.",
            "Measure the transaction price using the ASC 606 transaction-price model and variable-consideration constraint.",
            "Present contract assets and contract liabilities separately with related note cross-references.");
        await PublishPolicy(parentId, "IFRS", "ZW", "ifrs18-transition", "IFRS 18 Appendix C",
            "Apply the IFRS 18 transition requirements to the first annual reporting period in which the standard is applied.",
            "Measure and classify comparative information using the applicable transition provisions.",
            "Present comparative information and reconciliations required by the effective transition provisions.");

        await using var groupContext = db.NewContext(parentId, tenantId: tenantId);
        var groupService = new FrameworkAccountingRuleService(groupContext, new AuditService(groupContext));
        var report = await groupService.GetGroupPolicyConsistencyAsync(
            parentId, "ZW", "IFRS", new DateTime(2026, 12, 31));

        Assert.Equal(2, report.CompanyCount);
        Assert.False(report.PolicyConfigurationComplete);
        Assert.False(report.PoliciesConsistent);

        var revenue = Assert.Single(report.Topics, topic => topic.TopicCode == "revenue");
        Assert.True(revenue.Complete);
        Assert.False(revenue.Consistent);
        Assert.Contains("multiple reporting frameworks", revenue.ComparisonBasis, StringComparison.Ordinal);
        Assert.Contains(revenue.Companies, company =>
            company.CompanyId == parentId && company.JurisdictionCode == "ZW" &&
            company.FrameworkCode == "IFRS" && company.Status == "Policy difference requires group accountant assessment");
        Assert.Contains(revenue.Companies, company =>
            company.CompanyId == subsidiaryId && company.JurisdictionCode == "US" &&
            company.FrameworkCode == "US_GAAP" && company.Status == "Policy difference requires group accountant assessment");

        var ifrsTransition = Assert.Single(report.Topics, topic => topic.TopicCode == "ifrs18-transition");
        Assert.True(ifrsTransition.Complete);
        Assert.False(ifrsTransition.Consistent);
        Assert.Contains("Framework-specific topic", ifrsTransition.ComparisonBasis, StringComparison.Ordinal);
        Assert.Contains(ifrsTransition.Companies, company =>
            company.CompanyId == subsidiaryId &&
            company.Status == "Topic is not applicable in the company's configured framework catalogue");
        Assert.Contains("spans 2 jurisdiction(s) and 2 reporting framework(s)", report.ComplianceBoundary,
            StringComparison.Ordinal);
        var policyService = new FrameworkAccountingRuleService(groupContext, new AuditService(groupContext));
        var differenceCase = await policyService.CreateGroupPolicyDifferenceCaseAsync(parentId, Guid.NewGuid(),
                new GroupPolicyDifferenceDraftRequest("IFRS", "ZW", new DateTime(2026, 12, 31),
                    "revenue", "Revenue policies differ across group companies and require an assessment.",
                    "A group accountant must determine the required adjustment and document the framework differences.",
                    "Prepare a contract-level policy bridge and reconcile the resulting group adjustments.",
                    Guid.NewGuid(), new DateTime(2027, 3, 31), new[] { "WP-REV-UNRESOLVED" }));
        Assert.Equal("Draft", differenceCase.Status);
        Assert.Equal("revenue", differenceCase.TopicCode);
    }

    [PostgresFact]
    public async Task Group_policy_governance_rejects_unverified_or_ambiguous_entity_profiles()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var parentId = Guid.NewGuid();
        var unverifiedSubsidiaryId = Guid.NewGuid();
        var ambiguousSubsidiaryId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
                { Id = tenantId, Name = "Profile verification tenant" });
            seed.Companies.AddRange(
                new Company { Id = parentId, TenantId = tenantId, Name = "Verified parent",
                    BaseCurrency = "USD", FunctionalCurrency = "USD" },
                new Company { Id = unverifiedSubsidiaryId, TenantId = tenantId,
                    ParentCompanyId = parentId, Name = "Unverified subsidiary",
                    BaseCurrency = "USD", FunctionalCurrency = "USD" },
                new Company { Id = ambiguousSubsidiaryId, TenantId = tenantId,
                    ParentCompanyId = parentId, Name = "Ambiguous subsidiary",
                    BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.TenantJurisdictions.AddRange(
                new TenantJurisdiction
                {
                    TenantId = tenantId, CompanyId = parentId, CountryCode = "ZW",
                    ReportingFramework = "IFRS", IsPrimary = true,
                    FunctionalCurrency = "USD", ConfigurationStatus = "Verified"
                },
                new TenantJurisdiction
                {
                    TenantId = tenantId, CompanyId = unverifiedSubsidiaryId, CountryCode = "US",
                    ReportingFramework = "US_GAAP", IsPrimary = true,
                    FunctionalCurrency = "USD", ConfigurationStatus = "Draft"
                },
                new TenantJurisdiction
                {
                    TenantId = tenantId, CompanyId = ambiguousSubsidiaryId, CountryCode = "US",
                    ReportingFramework = "US_GAAP", IsPrimary = true,
                    FunctionalCurrency = "USD", ConfigurationStatus = "Verified"
                },
                new TenantJurisdiction
                {
                    TenantId = tenantId, CompanyId = ambiguousSubsidiaryId, CountryCode = "GB",
                    ReportingFramework = "IFRS", IsPrimary = true,
                    FunctionalCurrency = "GBP", ConfigurationStatus = "Verified"
                });
            await seed.SaveChangesAsync();
        }

        await using var groupContext = db.NewContext(parentId, tenantId: tenantId);
        var service = new FrameworkAccountingRuleService(groupContext, new AuditService(groupContext));
        var report = await service.GetGroupPolicyConsistencyAsync(
            parentId, "ZW", "IFRS", new DateTime(2026, 12, 31));

        Assert.Equal(3, report.CompanyCount);
        Assert.False(report.PolicyConfigurationComplete);
        var revenue = Assert.Single(report.Topics, topic => topic.TopicCode == "revenue");
        Assert.Contains(revenue.Companies, company =>
            company.CompanyId == unverifiedSubsidiaryId &&
            company.Status == "Company jurisdiction/framework configuration required" &&
            company.JurisdictionCode == null && company.FrameworkCode == null);
        Assert.Contains(revenue.Companies, company =>
            company.CompanyId == ambiguousSubsidiaryId &&
            company.Status == "Company jurisdiction/framework configuration required" &&
            company.JurisdictionCode == null && company.FrameworkCode == null);
        Assert.Contains("lack an authoritative jurisdiction/framework profile", report.ComplianceBoundary,
            StringComparison.Ordinal);
    }


    [PostgresFact]
    public async Task Group_policy_difference_requires_independent_review_approval_and_verified_resolution()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var parentId = Guid.NewGuid();
        var subsidiaryId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
                { Id = tenantId, Name = "Group policy difference workflow tenant" });
            seed.Companies.AddRange(
                new Company { Id = parentId, TenantId = tenantId, Name = "IFRS parent",
                    BaseCurrency = "USD", FunctionalCurrency = "USD" },
                new Company { Id = subsidiaryId, TenantId = tenantId, ParentCompanyId = parentId,
                    Name = "US GAAP subsidiary", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.TenantJurisdictions.AddRange(
                new TenantJurisdiction { TenantId = tenantId, CompanyId = parentId, CountryCode = "ZW",
                    ReportingFramework = "IFRS", IsPrimary = true, FunctionalCurrency = "USD",
                    ConfigurationStatus = "Verified" },
                new TenantJurisdiction { TenantId = tenantId, CompanyId = subsidiaryId, CountryCode = "US",
                    ReportingFramework = "US_GAAP", IsPrimary = true, FunctionalCurrency = "USD",
                    ConfigurationStatus = "Verified" });
            await seed.SaveChangesAsync();
        }

        async Task PublishRevenuePolicy(Guid companyId, string framework, string jurisdiction, string reference)
        {
            await using var policyContext = db.NewContext(companyId, tenantId: tenantId);
            var policyService = new FrameworkAccountingRuleService(
                policyContext, new AuditService(policyContext));
            var draft = new FrameworkAccountingPolicyDraftRequest(
                framework, jurisdiction, framework == "IFRS" ? "IFRS 2026" : "US GAAP 2026",
                "revenue", reference, 1, new DateTime(2026, 1, 1), null,
                "Recognise revenue when control of the promised goods or services transfers to the customer.",
                "Measure consideration under the framework's applicable transaction price and variable consideration requirements.",
                "Present contract assets and liabilities separately with appropriate disaggregation.",
                """{"requiredSchedules":["contract balances","disaggregation"]}""",
                "The entity has assessed the relevant contract terms and documented its framework-specific revenue accounting policy.",
                framework == "IFRS"
                    ? "https://www.ifrs.org/issued-standards/list-of-standards/ifrs-15-revenue-from-contracts-with-customers/"
                    : "https://www.fasb.org/page/PageContent?pageId=/standards/accounting-standards-codification.html");
            var preparerId = Guid.NewGuid();
            await policyService.CreateDraftAsync(companyId, preparerId, draft);
            await policyService.ReviewAsync(companyId, jurisdiction, framework, "revenue", 1, Guid.NewGuid());
            await policyService.ApproveAsync(companyId, jurisdiction, framework, "revenue", 1, Guid.NewGuid());
            await policyService.PublishAsync(companyId, jurisdiction, framework, "revenue", 1, Guid.NewGuid());
        }
        await PublishRevenuePolicy(parentId, "IFRS", "ZW", "IFRS 15");
        await PublishRevenuePolicy(subsidiaryId, "US_GAAP", "US", "ASC 606");

        var preparer = Guid.NewGuid();
        var owner = Guid.NewGuid();
        var reviewer = Guid.NewGuid();
        var secondReviewer = Guid.NewGuid();
        var finalReviewer = Guid.NewGuid();
        var approver = Guid.NewGuid();
        await using var context = db.NewContext(parentId, tenantId: tenantId);
        var service = new FrameworkAccountingRuleService(context, new AuditService(context));
        var request = new GroupPolicyDifferenceDraftRequest(
            "IFRS", "ZW", new DateTime(2026, 12, 31), "revenue",
            "IFRS and US GAAP revenue policies use different variable-consideration and contract-cost requirements.",
            "The group must retain each entity's framework-specific policy and assess adjustments required for group presentation without assuming the recognition models are identical.",
            "Prepare a documented bridge between local revenue accounting and the selected group presentation basis, supported by contract-level calculations.",
            owner, new DateTime(2027, 3, 31), new[] { "WP-REV-2026-001" });

        var created = await service.CreateGroupPolicyDifferenceCaseAsync(parentId, preparer, request);
        Assert.Equal("Draft", created.Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateGroupPolicyDifferenceCaseAsync(parentId, Guid.NewGuid(), request));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ReviewGroupPolicyDifferenceCaseAsync(parentId, created.CaseId, preparer));
        var returned = await service.ReturnGroupPolicyDifferenceCaseForRemediationAsync(
            parentId, created.CaseId, reviewer, "The group adjustment bridge does not yet reconcile contract assets and variable consideration.");
        Assert.Equal("RemediationRequired", returned.Status);
        var resubmitted = await service.ResubmitGroupPolicyDifferenceCaseAsync(parentId, created.CaseId,
            owner, "The revised assessment identifies the entity-level recognition differences and the group adjustment required.",
            "Reconcile contract balances by customer contract and post approved consolidation-only adjustments.",
            new[] { "WP-REV-2026-001-R1", "CONTRACT-POPULATION-2026-12" }, new DateTime(2027, 4, 30));
        Assert.Equal("Draft", resubmitted.Status);
        var reviewed = await service.ReviewGroupPolicyDifferenceCaseAsync(parentId, created.CaseId, secondReviewer);
        Assert.Equal("Reviewed", reviewed.Status);
        var returnedAfterReview = await service.ReturnGroupPolicyDifferenceCaseForRemediationAsync(
            parentId, created.CaseId, secondReviewer,
            "The updated bridge still lacks independently reviewed sensitivity evidence for the policy adjustment.");
        Assert.Equal("RemediationRequired", returnedAfterReview.Status);
        await service.ResubmitGroupPolicyDifferenceCaseAsync(parentId, created.CaseId, owner,
            "The final assessment documents the policy bridge and sensitivity analysis and reconciles the group adjustment.",
            "Complete the contract-level reconciliation and retain independent sensitivity review evidence.",
            new[] { "WP-REV-2026-001-R2", "REV-SENSITIVITY-REVIEW-002" }, new DateTime(2027, 5, 31));
        var finalReview = await service.ReviewGroupPolicyDifferenceCaseAsync(parentId, created.CaseId, finalReviewer);
        Assert.Equal("Reviewed", finalReview.Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ApproveGroupPolicyDifferenceCaseAsync(parentId, created.CaseId, owner));
        var approved = await service.ApproveGroupPolicyDifferenceCaseAsync(parentId, created.CaseId, approver);
        Assert.Equal("Approved", approved.Status);
        var governedReport = await service.GetGroupPolicyConsistencyAsync(
            parentId, "ZW", "IFRS", new DateTime(2026, 12, 31));
        Assert.False(governedReport.PoliciesConsistent);
        Assert.False(governedReport.PolicyConfigurationComplete);
        Assert.Empty(governedReport.UngovernedDifferenceTopics);
        Assert.Contains(governedReport.DifferenceCases, x => x.CaseId == created.CaseId && x.Status == "Approved");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ResolveGroupPolicyDifferenceCaseAsync(parentId, created.CaseId, Guid.NewGuid(),
                new[] { "REMEDIATION-COMPLETE-WP" }));

        var listed = await service.ListGroupPolicyDifferenceCasesAsync(parentId);
        var onlyCase = Assert.Single(listed);
        Assert.Equal(created.CaseId, onlyCase.CaseId);
        Assert.Equal("Approved", onlyCase.Status);
        Assert.Equal(owner, onlyCase.RemediationOwnerId);
        await using var otherCompanyContext = db.NewContext(subsidiaryId, tenantId: tenantId);
        var otherCompanyService = new FrameworkAccountingRuleService(
            otherCompanyContext, new AuditService(otherCompanyContext));
        Assert.Empty(await otherCompanyService.ListGroupPolicyDifferenceCasesAsync(subsidiaryId));
    }

}
