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
        Assert.False(coverage.IndependentAccountingValidationComplete);
        Assert.False(coverage.RecognitionMeasurementEngineComplete);
        Assert.Contains(coverage.Requirements, x => x.TopicCode == "revenue" && x.Status == "Policy configured — executable accounting treatment not yet linked");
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
        var ipsasCash = await service.GetCoverageAsync(companyId, "ZW", "IPSAS_CASH", new DateTime(2026, 12, 31));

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
        Assert.Contains(ifrs.Requirements, x => x.TopicCode == "employee-benefits" && x.StandardReference == "IAS 19");
        Assert.Contains(ifrs.Requirements, x => x.TopicCode == "leases" && x.StandardReference == "IFRS 16");
        Assert.Contains(ifrs.Requirements, x => x.TopicCode == "financial-instruments" && x.StandardReference == "IFRS 9");
        Assert.Contains(sme.Requirements, x => x.TopicCode == "employee-benefits" && x.StandardReference.Contains("Section 28"));
        Assert.Contains(sme.Requirements, x => x.TopicCode == "leases" && x.StandardReference.Contains("Section 20"));
        Assert.Contains(usGaap.Requirements, x => x.TopicCode == "employee-benefits" && x.StandardReference.Contains("715"));
        Assert.Contains(usGaap.Requirements, x => x.TopicCode == "leases" && x.StandardReference.Contains("842"));
        Assert.Contains(ipsas.Requirements, x => x.TopicCode == "employee-benefits" && x.StandardReference == "IPSAS 39");
        Assert.Contains(ipsas.Requirements, x => x.TopicCode == "non-exchange-revenue" && x.StandardReference == "IPSAS 47");
        Assert.False(ifrs.DisclosureTemplateEngineComplete);
        Assert.False(sme.DisclosureTemplateEngineComplete);
        Assert.False(usGaap.DisclosureTemplateEngineComplete);
        Assert.False(ipsas.DisclosureTemplateEngineComplete);
        Assert.Contains(ipsasCash.Requirements, x => x.TopicCode == "cash-basis-recognition");
        Assert.Contains(ipsasCash.Requirements, x => x.TopicCode == "cash-flows");
        Assert.Contains(ipsasCash.Requirements, x => x.TopicCode == "controlled-entities");
        Assert.Contains(ipsasCash.Requirements, x => x.TopicCode == "third-party-payments");
        Assert.Contains(ipsasCash.Requirements, x => x.TopicCode == "disclosures");
        Assert.False(ipsasCash.RecognitionMeasurementEngineComplete);
        Assert.False(ipsasCash.PresentationEngineComplete);
        Assert.False(ipsasCash.DisclosureTemplateEngineComplete);
        Assert.False(ipsasCash.IndependentAccountingValidationComplete);
        Assert.False(ipsasCash.CoverageComplete);
    }
    [PostgresFact]
    public async Task Advanced_framework_treatment_can_be_published_and_executed_through_effective_policy_service()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Advanced Framework Tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Advanced Framework Company",
                BaseCurrency = "USD", FunctionalCurrency = "ZWL"
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var service = new FrameworkAccountingRuleService(context, new AuditService(context));
        var preparer = Guid.NewGuid();
        var reviewer = Guid.NewGuid();
        var approver = Guid.NewGuid();
        var publisher = Guid.NewGuid();
        var draft = new FrameworkAccountingPolicyDraftRequest(
            "IFRS", "GB", "IFRS Accounting Standards 2026", "foreign-currency", "IAS 21", 1,
            new DateTime(2026, 1, 1), new DateTime(2026, 12, 30),
            "Recognise foreign currency monetary items at the transaction-date spot rate initially.",
            "Remeasure monetary items using the closing spot rate at each reporting date.",
            "Present exchange differences in profit or loss except for specified net-investment and OCI cases.",
            "{}", "The entity has a foreign-currency monetary balance and a documented functional currency.",
            "https://www.ifrs.org/issued-standards/list-of-standards/ias-21-the-effects-of-changes-in-foreign-exchange-rates/",
            ExecutableTreatmentCode: "ifrs.foreign-currency.ias21", TreatmentParametersJson: "{}");
        await service.CreateDraftAsync(companyId, preparer, draft);
        await service.ReviewAsync(companyId, "GB", "IFRS", "foreign-currency", 1, reviewer);
        await service.ApproveAsync(companyId, "GB", "IFRS", "foreign-currency", 1, approver);
        await service.PublishAsync(companyId, "GB", "IFRS", "foreign-currency", 1, publisher);

        var disclosureCoverage = await service.GetCoverageAsync(
            companyId, "GB", "IFRS", new DateTime(2026, 12, 30));
        Assert.Contains(disclosureCoverage.Requirements, requirement =>
            requirement.TopicCode == "foreign-currency" &&
            requirement.Status == "Executable treatment configured — disclosure template incomplete");
        Assert.False(disclosureCoverage.DisclosureTemplateEngineComplete);

        // A versioned, substantive schedule definition changes disclosure readiness,
        // but never self-certifies independent accounting validation.
        var completeTemplateDraft = draft with
        {
            Version = 2,
            EffectiveFrom = new DateTime(2026, 12, 31),
            EffectiveTo = null,
            DisclosureTemplateJson = """{"requiredSchedules":["monetary-items","exchange-differences"],"comparatives":true}"""
        };
        await service.CreateDraftAsync(companyId, preparer, completeTemplateDraft);
        await service.ReviewAsync(companyId, "GB", "IFRS", "foreign-currency", 2, reviewer);
        await service.ApproveAsync(companyId, "GB", "IFRS", "foreign-currency", 2, approver);
        await service.PublishAsync(companyId, "GB", "IFRS", "foreign-currency", 2, publisher);
        var completedTemplateCoverage = await service.GetCoverageAsync(
            companyId, "GB", "IFRS", new DateTime(2026, 12, 31));
        Assert.Contains(completedTemplateCoverage.Requirements, requirement =>
            requirement.TopicCode == "foreign-currency" &&
            requirement.Status == "Executable topic treatment configured — independent accounting validation pending");
        Assert.False(completedTemplateCoverage.CoverageComplete);
        Assert.False(completedTemplateCoverage.IndependentAccountingValidationComplete);

        var input = new FxAccountingInput("USD", "ZWL", "ZWL", "monetary",
            100m, 25000m, 250m, 300m, 250m, 250m, 0m, 300m, false,
            0m, 0m, 0m, 0m, 0m, true, true, "IAS21-RATE-EVIDENCE");
        var result = await service.ExecuteAdvancedAsync(companyId, "GB", "IFRS",
            "foreign-currency", new DateTime(2026, 12, 31), input);

        Assert.Equal(5000m, result.RecognisedAmount);
        Assert.Equal(30000m, result.CarryingAmount);
        Assert.True(result.Complete);
    }


    [PostgresFact]
    public async Task Zimbabwe_PAAB_local_policy_takes_precedence_without_overwriting_the_international_policy()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "PAAB precedence tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "PAAB precedence company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var service = new FrameworkAccountingRuleService(context, new AuditService(context));
        var preparer = Guid.NewGuid();
        var reviewer = Guid.NewGuid();
        var approver = Guid.NewGuid();
        var publisher = Guid.NewGuid();

        var internationalPolicy = new FrameworkAccountingPolicyDraftRequest(
            "IFRS", "ZW", "IFRS Required 2026", "revenue", "IFRS 15", 1,
            new DateTime(2026, 1, 1), null,
            "Recognise revenue when the entity satisfies an identified performance obligation.",
            "Measure the transaction price using the approved consideration and variable consideration assessment.",
            "Present contract assets and contract liabilities separately when the recognition criteria are met.",
            """{"requiredSchedules":["contract balances","disaggregation"],"comparatives":true}""",
            "International baseline policy for the entity's customer contracts.",
            "https://www.ifrs.org/issued-standards/list-of-standards/ifrs-15-revenue-from-contracts-with-customers/");
        await service.CreateDraftAsync(companyId, preparer, internationalPolicy);
        await service.ReviewAsync(companyId, "ZW", "IFRS", "revenue", 1, reviewer);
        await service.ApproveAsync(companyId, "ZW", "IFRS", "revenue", 1, approver);
        await service.PublishAsync(companyId, "ZW", "IFRS", "revenue", 1, publisher);

        var localOverride = internationalPolicy with
        {
            Version = 2,
            StandardReference = "PAAB local pronouncement overlay",
            RecognitionPolicy = "Apply the published PAAB Gazette pronouncement where it conflicts with the prescribed international revenue requirement.",
            MeasurementPolicy = "Measure the affected revenue balance using the locally prescribed measurement rule and retain the international calculation for reconciliation.",
            PresentationPolicy = "Present the local adjustment separately with a reconciliation to the IFRS baseline.",
            PolicyRationale = "The approved local pronouncement is applicable to this entity and overrides the international baseline only to the extent of the identified inconsistency.",
            SourceUrl = "https://paab.org.zw/wp-content/uploads/2026/09/SI-137-OF-2026.pdf",
            IsLocalOverride = true,
            LocalAuthority = "PAAB",
            LocalInstrumentReference = "SI 137 of 2026",
            LocalPronouncementReference = "CI-PAAB-PRONOUNCEMENT-001"
        };
        await service.CreateDraftAsync(companyId, preparer, localOverride);
        await service.ReviewAsync(companyId, "ZW", "IFRS", "revenue", 2, reviewer);
        await service.ApproveAsync(companyId, "ZW", "IFRS", "revenue", 2, approver);
        await service.PublishAsync(companyId, "ZW", "IFRS", "revenue", 2, publisher);

        var overlappingOverride = localOverride with
        {
            Version = 3,
            RecognitionPolicy = "A second local policy version with an overlapping effective period must remain unpublished."
        };
        await service.CreateDraftAsync(companyId, preparer, overlappingOverride);
        await service.ReviewAsync(companyId, "ZW", "IFRS", "revenue", 3, reviewer);
        await service.ApproveAsync(companyId, "ZW", "IFRS", "revenue", 3, approver);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.PublishAsync(companyId, "ZW", "IFRS", "revenue", 3, publisher));

        var zimbabweCoverage = await service.GetCoverageAsync(companyId, "ZW", "IFRS", new DateTime(2026, 12, 31));
        var selected = Assert.Single(zimbabweCoverage.Requirements, x => x.TopicCode == "revenue").EffectiveRule;
        Assert.NotNull(selected);
        Assert.True(selected.IsLocalOverride);
        Assert.Equal("PAAB", selected.LocalAuthority);
        Assert.Equal("CI-PAAB-PRONOUNCEMENT-001", selected.LocalPronouncementReference);
        Assert.Equal(2, selected.Version);

        var otherJurisdictionCoverage = await service.GetCoverageAsync(companyId, "GB", "IFRS", new DateTime(2026, 12, 31));
        Assert.Null(Assert.Single(otherJurisdictionCoverage.Requirements, x => x.TopicCode == "revenue").EffectiveRule);

        var invalidUsOverride = localOverride with
        {
            FrameworkCode = "US_GAAP",
            JurisdictionCode = "ZW",
            Version = 1
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateDraftAsync(companyId, preparer, invalidUsOverride));
    }


    [PostgresFact]
    public async Task Group_policy_consistency_detects_divergent_subsidiary_policy_without_overwriting_it()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var parentId = Guid.NewGuid();
        var subsidiaryId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Group policy tenant" });
            seed.Companies.AddRange(
                new Company
                {
                    Id = parentId, TenantId = tenantId, Name = "Group policy parent",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                },
                new Company
                {
                    Id = subsidiaryId, TenantId = tenantId, ParentCompanyId = parentId,
                    Name = "Group policy subsidiary", BaseCurrency = "USD", FunctionalCurrency = "USD"
                });
            await seed.SaveChangesAsync();
        }

        async Task PublishRevenuePolicy(Guid companyId, string measurementPolicy)
        {
            await using var context = db.NewContext(companyId, tenantId: tenantId);
            var service = new FrameworkAccountingRuleService(context, new AuditService(context));
            var request = new FrameworkAccountingPolicyDraftRequest(
                "IFRS", "GB", "IFRS 2026", "revenue", "IFRS 15", 1,
                new DateTime(2026, 1, 1), null,
                "Recognise revenue when control of the promised good or service transfers to the customer.",
                measurementPolicy,
                "Present contract assets and contract liabilities separately with the related note cross-reference.",
                """{"requiredSchedules":["contract balances","disaggregation"],"comparatives":true}""",
                "Approved group revenue policy based on the nature of customer contracts and the entity's performance obligations.",
                "https://www.ifrs.org/issued-standards/list-of-standards/ifrs-15-revenue-from-contracts-with-customers/");
            var preparer = Guid.NewGuid();
            var reviewer = Guid.NewGuid();
            var approver = Guid.NewGuid();
            var publisher = Guid.NewGuid();
            await service.CreateDraftAsync(companyId, preparer, request);
            await service.ReviewAsync(companyId, "GB", "IFRS", "revenue", 1, reviewer);
            await service.ApproveAsync(companyId, "GB", "IFRS", "revenue", 1, approver);
            await service.PublishAsync(companyId, "GB", "IFRS", "revenue", 1, publisher);
        }

        await PublishRevenuePolicy(parentId,
            "Measure the transaction price using approved consideration and constrained variable consideration.");
        await PublishRevenuePolicy(subsidiaryId,
            "Measure the transaction price using approved consideration and constrained variable consideration, with a separately documented subsidiary-specific contract adjustment.");

        await using var groupContext = db.NewContext(parentId, tenantId: tenantId);
        var groupService = new FrameworkAccountingRuleService(groupContext, new AuditService(groupContext));
        var report = await groupService.GetGroupPolicyConsistencyAsync(
            parentId, "GB", "IFRS", new DateTime(2026, 12, 31));

        Assert.Equal(2, report.CompanyCount);
        Assert.False(report.PolicyConfigurationComplete); // Only the revenue topic is configured; all framework requirements remain in the report.
        Assert.False(report.PoliciesConsistent);
        var revenue = Assert.Single(report.Topics, topic => topic.TopicCode == "revenue");
        Assert.True(revenue.Complete);
        Assert.False(revenue.Consistent);
        Assert.Equal(2, revenue.Companies.Count);
        Assert.All(revenue.Companies, company =>
            Assert.Equal("Policy difference requires group accountant assessment", company.Status));
        Assert.Contains("no parent policy is imposed on a subsidiary", report.ComplianceBoundary);
    }


    [PostgresFact]
    public async Task Group_policy_consistency_resolves_each_companys_own_jurisdiction_and_framework()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var parentId = Guid.NewGuid();
        var subsidiaryId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
                { Id = tenantId, Name = "Cross-jurisdiction policy tenant" });
            seed.Companies.AddRange(
                new Company { Id = parentId, TenantId = tenantId, Name = "Zimbabwe parent",
                    BaseCurrency = "USD", FunctionalCurrency = "USD" },
                new Company { Id = subsidiaryId, TenantId = tenantId, ParentCompanyId = parentId,
                    Name = "United Kingdom subsidiary", BaseCurrency = "GBP", FunctionalCurrency = "GBP" });
            seed.TenantJurisdictions.AddRange(
                new TenantJurisdiction { TenantId = tenantId, CompanyId = parentId,
                    CountryCode = "ZW", ReportingFramework = "IFRS", IsPrimary = true,
                    FunctionalCurrency = "USD", ConfigurationStatus = "Verified" },
                new TenantJurisdiction { TenantId = tenantId, CompanyId = subsidiaryId,
                    CountryCode = "GB", ReportingFramework = "IFRS", IsPrimary = true,
                    FunctionalCurrency = "GBP", ConfigurationStatus = "Verified" });
            await seed.SaveChangesAsync();
        }

        async Task PublishRevenuePolicy(Guid companyId, string jurisdiction)
        {
            await using var context = db.NewContext(companyId, tenantId: tenantId);
            var service = new FrameworkAccountingRuleService(context, new AuditService(context));
            var request = new FrameworkAccountingPolicyDraftRequest(
                "IFRS", jurisdiction, "IFRS Accounting Standards 2026", "revenue", "IFRS 15", 1,
                new DateTime(2026, 1, 1), null,
                "Recognise revenue when control of the promised good or service transfers to the customer.",
                "Measure the transaction price using approved consideration and constrained variable consideration.",
                "Present contract assets and contract liabilities separately with related note cross-references.",
                """{"requiredSchedules":["contract balances","disaggregation"],"comparatives":true}""",
                "The entity documented its contract assessment and approved revenue recognition policy.",
                "https://www.ifrs.org/issued-standards/list-of-standards/ifrs-15-revenue-from-contracts-with-customers/");
            var preparer = Guid.NewGuid();
            var reviewer = Guid.NewGuid();
            var approver = Guid.NewGuid();
            var publisher = Guid.NewGuid();
            await service.CreateDraftAsync(companyId, preparer, request);
            await service.ReviewAsync(companyId, jurisdiction, "IFRS", "revenue", 1, reviewer);
            await service.ApproveAsync(companyId, jurisdiction, "IFRS", "revenue", 1, approver);
            await service.PublishAsync(companyId, jurisdiction, "IFRS", "revenue", 1, publisher);
        }

        await PublishRevenuePolicy(parentId, "ZW");
        await PublishRevenuePolicy(subsidiaryId, "GB");

        await using var groupContext = db.NewContext(parentId, tenantId: tenantId);
        var groupService = new FrameworkAccountingRuleService(groupContext, new AuditService(groupContext));
        var report = await groupService.GetGroupPolicyConsistencyAsync(
            parentId, "ZW", "IFRS", new DateTime(2026, 12, 31));

        Assert.Equal(2, report.CompanyCount);
        var revenue = Assert.Single(report.Topics, topic => topic.TopicCode == "revenue");
        Assert.True(revenue.Complete);
        Assert.True(revenue.Consistent);
        Assert.Contains(revenue.Companies, company =>
            company.CompanyId == parentId && company.JurisdictionCode == "ZW" &&
            company.FrameworkCode == "IFRS" && company.Status == "Aligned");
        Assert.Contains(revenue.Companies, company =>
            company.CompanyId == subsidiaryId && company.JurisdictionCode == "GB" &&
            company.FrameworkCode == "IFRS" && company.Status == "Aligned");
        Assert.Contains("Each legal entity is assessed using its own effective tenant-jurisdiction",
            report.ComplianceBoundary);
    }



    [PostgresFact]
    public async Task Ifrs9_ecl_policy_requires_a_valid_weighted_scenario_matrix_before_publication()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
                { Id = tenantId, Name = "ECL policy tenant" });
            seed.Companies.Add(new Company { Id = companyId, TenantId = tenantId,
                Name = "ECL policy company", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            await seed.SaveChangesAsync();
        }
        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var service = new FrameworkAccountingRuleService(context, new AuditService(context));
        var validParameters = """{"scenarios":[{"name":"Base","weightPercent":70,"bands":[{"fromDays":0,"toDays":30,"lossRatePercent":1},{"fromDays":31,"toDays":2147483647,"lossRatePercent":10}]},{"name":"Downside","weightPercent":30,"bands":[{"fromDays":0,"toDays":30,"lossRatePercent":2},{"fromDays":31,"toDays":2147483647,"lossRatePercent":20}]}]}""";
        var draft = new FrameworkAccountingPolicyDraftRequest(
            "IFRS", "ZW", "IFRS Accounting Standards 2026", "financial-instruments", "IFRS 9", 1,
            new DateTime(2026, 1, 1), null,
            "Recognise lifetime expected credit losses using the approved simplified approach provision matrix.",
            "Measure expected credit losses using probability-weighted forward-looking scenarios and approved ageing loss rates.",
            "Present gross exposure, loss allowance and net carrying amount with credit-risk note disclosures.",
            """{"requiredSchedules":["customer ageing","scenario-weighted ECL","loss allowance reconciliation"]}""",
            "The provision matrix was approved after assessment of historical loss experience and reasonable and supportable forward-looking information.",
            "https://www.ifrs.org/issued-standards/list-of-standards/ifrs-9-financial-instruments/",
            ExecutableTreatmentCode: "ifrs.financial-instruments.ifrs9-ecl-provision-matrix",
            TreatmentParametersJson: validParameters);

        var created = await service.CreateDraftAsync(companyId, Guid.NewGuid(), draft);
        Assert.Equal("Draft", created.Status);
        Assert.True(FrameworkSourceScheduleEngine.IsSupported("IFRS", "financial-instruments",
            created.ExecutableTreatmentCode!));
        var invalid = draft with
        {
            Version = 2,
            TreatmentParametersJson = """{"scenarios":[{"name":"Base","weightPercent":90,"bands":[{"fromDays":0,"toDays":2147483647,"lossRatePercent":2}]}]}"""
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateDraftAsync(companyId, Guid.NewGuid(), invalid));

        // General IFRS 9 staging is a different engine treatment: it requires its
        // explicit method parameter, not the simplified-approach ageing matrix.
        var generalTreatment = draft with
        {
            Version = 3,
            RecognitionPolicy = "Recognise expected credit losses using the general three-stage approach.",
            MeasurementPolicy = "Measure twelve-month or lifetime losses according to significant credit-risk changes.",
            ExecutableTreatmentCode = "ifrs9.credit-loss.general",
            TreatmentParametersJson = """{"method":"ifrs9-general"}"""
        };
        var generalPolicy = await service.CreateDraftAsync(companyId, Guid.NewGuid(), generalTreatment);
        Assert.Equal("ifrs9.credit-loss.general", generalPolicy.ExecutableTreatmentCode);
        Assert.False(FrameworkSourceScheduleEngine.IsEclProvisionMatrixSupported(
            generalPolicy.FrameworkCode, generalPolicy.TopicCode, generalPolicy.ExecutableTreatmentCode!));
    }

}
