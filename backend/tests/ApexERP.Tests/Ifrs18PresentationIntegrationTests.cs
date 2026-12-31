using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Xunit;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Tests;

public sealed class Ifrs18PresentationIntegrationTests
{
    [PostgresFact]
    public async Task Presentation_requires_explicit_effective_dated_independent_approval_and_is_company_scoped()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var otherCompanyId = Guid.NewGuid();
        var preparer = Guid.NewGuid();
        var approver = Guid.NewGuid();
        var revenueId = Guid.NewGuid();
        var operatingExpenseId = Guid.NewGuid();
        var cashId = Guid.NewGuid();
        var from = new DateTime(2027, 1, 1);
        var to = new DateTime(2027, 12, 31);

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "IFRS 18 Presentation Test Tenant" });
            seed.Companies.AddRange(
                new Company { Id = companyId, TenantId = tenantId, Name = "Presentation Test Company", BaseCurrency = "USD", FunctionalCurrency = "USD" },
                new Company { Id = otherCompanyId, TenantId = tenantId, Name = "Other Presentation Company", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = revenueId, CompanyId = companyId, Code = "4000", Name = "Investment income", Type = GlAccountType.Income },
                new GlAccount { Id = operatingExpenseId, CompanyId = companyId, Code = "5000", Name = "Operating costs", Type = GlAccountType.Expense },
                new GlAccount { Id = cashId, CompanyId = companyId, Code = "1000", Name = "Cash", Type = GlAccountType.Asset },
                new GlAccount { CompanyId = otherCompanyId, Code = "4000", Name = "Other company sales", Type = GlAccountType.Income });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, tenantId: tenantId);
        var audit = new AuditService(ctx);
        var service = new Ifrs18PresentationService(ctx, audit);
        var initial = await service.GetMappingsAsync(companyId, from);
        Assert.Equal(2, initial.Count);
        Assert.All(initial, x => Assert.Null(x.Category));

        var incomplete = await service.GetPresentationAsync(companyId, from, to);
        Assert.False(incomplete.MappingComplete);
        Assert.Equal(2, incomplete.UnmappedAccounts.Count);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateDraftsAsync(companyId, preparer,
            new Dictionary<Guid, string> { [revenueId] = Ifrs18PresentationCategories.Operating, [Guid.NewGuid()] = Ifrs18PresentationCategories.Investing },
            from, to, "Classify using the approved entity accounting policy."));

        var investmentProfile = await service.CreateBusinessActivityDraftAsync(companyId, preparer,
            investsInAssetsAsMainBusinessActivity: true,
            providesFinancingToCustomersAsMainBusinessActivity: false,
            investmentActivityRationale: "The entity's principal activity during this period is investing in assets.",
            investmentActivityEvidenceReferences: new[] { "Board strategy minute 2027-01" },
            financingActivityRationale: "The entity does not provide financing to customers as a main business activity.",
            financingActivityEvidenceReferences: Array.Empty<string>(), from, new DateTime(2028, 6, 30),
            interestPaidCashFlowCategory: Ifrs18PresentationCategories.Financing,
            interestReceivedCashFlowCategory: Ifrs18PresentationCategories.Investing,
            dividendsReceivedCashFlowCategory: Ifrs18PresentationCategories.Operating);
        await service.ApproveBusinessActivityDraftAsync(companyId, investmentProfile.Id, approver);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateDraftsAsync(companyId, preparer,
            new Dictionary<Guid, string> { [revenueId] = Ifrs18PresentationCategories.Investing },
            from, new DateTime(2028, 6, 30), "Link only to an approved profile.",
            businessActivityProfileId: Guid.NewGuid()));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateDraftsAsync(companyId, preparer,
            new Dictionary<Guid, string> { [revenueId] = Ifrs18PresentationCategories.Investing },
            from, null, "The linked profile must cover the full mapping period.",
            businessActivityProfileId: investmentProfile.Id));

        var drafts = await service.CreateDraftsAsync(companyId, preparer, new Dictionary<Guid, string>
        {
            [revenueId] = Ifrs18PresentationCategories.Investing,
            [operatingExpenseId] = Ifrs18PresentationCategories.Operating
        }, from, new DateTime(2028, 6, 30), "Classify using the approved entity accounting policy.",
            businessActivityProfileId: investmentProfile.Id);
        Assert.Equal(2, drafts.Count);
        Assert.All(drafts, x => Assert.Equal("Draft", x.Status));
        Assert.All(drafts, x => Assert.Equal(investmentProfile.Id, x.BusinessActivityProfileId));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ApproveDraftAsync(companyId, drafts[0].Id, preparer));
        var approved = await service.ApproveDraftAsync(companyId, drafts[0].Id, approver);
        Assert.Equal("Approved", approved.Status);
        Assert.Equal(approver, approved.ApprovedBy);

        var partlyApproved = await service.GetPresentationAsync(companyId, from, to);
        Assert.False(partlyApproved.MappingComplete);
        Assert.Single(partlyApproved.UnmappedAccounts);

        var approvedExpense = await service.ApproveDraftAsync(companyId, drafts[1].Id, approver);
        Assert.Equal("Approved", approvedExpense.Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ApproveDraftAsync(companyId, drafts[1].Id, approver));

        var duplicateOverlap = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateDraftsAsync(companyId, preparer,
                new Dictionary<Guid, string> { [revenueId] = Ifrs18PresentationCategories.Investing },
                new DateTime(2027, 6, 1), null, "Attempt overlapping classification period."));
        Assert.Contains("overlaps", duplicateOverlap.Message, StringComparison.OrdinalIgnoreCase);

        var complete = await service.GetPresentationAsync(companyId, from, to);
        Assert.True(complete.MappingComplete);
        Assert.Empty(complete.UnmappedAccounts);
        Assert.Equal(2, complete.MappedProfitAndLossAccounts);
        Assert.Equal("USD", complete.Currency);

        var gl = new GlPostingService(ctx, audit, new JournalControlOptions());
        await gl.PostAsync(companyId, new DateTime(2027, 6, 30), JournalSource.Manual, "IFRS 18 presentation test",
            "IFRS18-PRESENTATION-1", new[]
            {
                new GlLineRequest(cashId, 70m, 0m, "USD", 1m),
                new GlLineRequest(operatingExpenseId, 30m, 0m, "USD", 1m),
                new GlLineRequest(revenueId, 0m, 100m, "USD", 1m)
            });
        var posted = await service.GetPresentationAsync(companyId, from, to);
        Assert.Equal(-30m, posted.OperatingProfitOrLoss);
        Assert.Equal(70m, posted.ProfitOrLossBeforeFinancingAndIncomeTaxes);
        Assert.Equal(70m, posted.ProfitOrLossBeforeIncomeTaxes);
        Assert.Equal(70m, posted.ProfitOrLoss);
        Assert.True(posted.BusinessActivityProfile?.InvestsInAssetsAsMainBusinessActivity);
        Assert.Equal(Ifrs18PresentationCategories.Financing, posted.BusinessActivityProfile?.InterestPaidCashFlowCategory);
        Assert.Equal(Ifrs18PresentationCategories.Investing, posted.BusinessActivityProfile?.InterestReceivedCashFlowCategory);
        Assert.Equal(Ifrs18PresentationCategories.Operating, posted.BusinessActivityProfile?.DividendsReceivedCashFlowCategory);
        Assert.All(posted.AccountLines, x => Assert.Equal(investmentProfile.Id, x.BusinessActivityProfileId));

        await gl.PostAsync(companyId, new DateTime(2028, 3, 31), JournalSource.Manual,
            "IFRS 18 pre-assessment-change activity", "IFRS18-PRESENTATION-BEFORE-CHANGE",
            new[]
            {
                new GlLineRequest(cashId, 14m, 0m, "USD", 1m),
                new GlLineRequest(operatingExpenseId, 6m, 0m, "USD", 1m),
                new GlLineRequest(revenueId, 0m, 20m, "USD", 1m)
            });
        await gl.PostAsync(companyId, new DateTime(2028, 9, 30), JournalSource.Manual,
            "IFRS 18 post-assessment-change activity", "IFRS18-PRESENTATION-AFTER-CHANGE",
            new[]
            {
                new GlLineRequest(cashId, 21m, 0m, "USD", 1m),
                new GlLineRequest(operatingExpenseId, 9m, 0m, "USD", 1m),
                new GlLineRequest(revenueId, 0m, 30m, "USD", 1m)
            });

        var outsideEffectivePeriod = await service.GetPresentationAsync(companyId, new DateTime(2026, 1, 1), new DateTime(2026, 12, 31));
        Assert.False(outsideEffectivePeriod.MappingComplete);

        var currentFrom = new DateTime(2028, 1, 1);
        var currentTo = new DateTime(2028, 12, 31);
        var changeDate = new DateTime(2028, 7, 1);
        var revisedProfile = await service.CreateBusinessActivityDraftAsync(companyId, preparer,
            investsInAssetsAsMainBusinessActivity: false,
            providesFinancingToCustomersAsMainBusinessActivity: false,
            investmentActivityRationale: "The entity no longer invests in assets as a main business activity.",
            investmentActivityEvidenceReferences: Array.Empty<string>(),
            financingActivityRationale: "The entity does not provide financing to customers as a main business activity.",
            financingActivityEvidenceReferences: Array.Empty<string>(), changeDate, currentTo);
        await service.ApproveBusinessActivityDraftAsync(companyId, revisedProfile.Id, approver);
        var revisedMappings = await service.CreateDraftsAsync(companyId, preparer,
            new Dictionary<Guid, string>
            {
                [revenueId] = Ifrs18PresentationCategories.Operating,
                [operatingExpenseId] = Ifrs18PresentationCategories.Operating
            }, changeDate, currentTo, "The entity's revised approved business-activity assessment supports this category presentation.",
            businessActivityProfileId: revisedProfile.Id);
        Assert.All(revisedMappings, x => Assert.Equal(revisedProfile.Id, x.BusinessActivityProfileId));
        foreach (var draft in revisedMappings)
            await service.ApproveDraftAsync(companyId, draft.Id, approver);

        var currentPresentation = await service.GetPresentationAsync(companyId, currentFrom, currentTo);
        Assert.True(currentPresentation.MappingComplete);
        Assert.Equal(15m, currentPresentation.OperatingProfitOrLoss);
        Assert.Equal(20m, Assert.Single(currentPresentation.Categories,
            x => x.Category == Ifrs18PresentationCategories.Investing).Amount);
        Assert.Equal(2, currentPresentation.Segments.Count);
        Assert.Equal(2, currentPresentation.BusinessActivityProfiles.Count);

        var bridge = await service.GetComparativeBridgeAsync(companyId, from, to, currentFrom, currentTo);
        Assert.True(bridge.Complete);
        Assert.NotNull(bridge.BusinessActivityAssessmentChange);
        Assert.Equal(-30m, bridge.OriginallyReported.OperatingProfitOrLoss);
        // IFRS 18 B41 is prospective: do not restate the comparative statement.
        Assert.Equal(-30m, bridge.RestatedUnderCurrentPolicy.OperatingProfitOrLoss);
        var currentAssessmentAnalysis = Assert.IsType<Ifrs18ProfitOrLossPresentation>(bridge.CurrentAssessmentComparativeAnalysis);
        var assessmentChangeDisclosure = Assert.IsType<Ifrs18BusinessActivityAssessmentChangeDisclosure>(bridge.BusinessActivityAssessmentChange);
        Assert.Equal(changeDate, assessmentChangeDisclosure.EffectiveFrom);
        Assert.Equal(70m, currentAssessmentAnalysis.OperatingProfitOrLoss);
        Assert.All(currentAssessmentAnalysis.AccountLines,
            x => Assert.Equal(revisedProfile.Id, x.BusinessActivityProfileId));
        Assert.Equal(100m, Assert.Single(bridge.CategoryAdjustments, x =>
            x.Category == Ifrs18PresentationCategories.Investing).OriginallyReported);
        Assert.Contains(bridge.CategoryAdjustments, x =>
            x.Category == Ifrs18PresentationCategories.Investing && x.Movement == -100m);
        Assert.Contains(bridge.CategoryAdjustments, x =>
            x.Category == Ifrs18PresentationCategories.Operating && x.Movement == 100m);
        Assert.Equal(64, bridge.SourceFingerprint.Length);
        Assert.True(bridge.RestatedUnderCurrentPolicy.BusinessActivityProfile!.InvestsInAssetsAsMainBusinessActivity);
        Assert.False(currentAssessmentAnalysis.BusinessActivityProfile!.InvestsInAssetsAsMainBusinessActivity);
        Assert.Contains(assessmentChangeDisclosure.PriorPeriodAffectedItems,
            x => x.AccountId == revenueId && x.OriginallyReportedCategory == Ifrs18PresentationCategories.Investing &&
                x.RestatedCategory == Ifrs18PresentationCategories.Operating && x.OriginallyReported == 100m);
        Assert.Equal(-6m, assessmentChangeDisclosure.CurrentPeriodBeforeChange!.OperatingProfitOrLoss);
        Assert.Equal(21m, assessmentChangeDisclosure.CurrentPeriodAfterChange.OperatingProfitOrLoss);

        await using var otherContext = db.NewContext(otherCompanyId, tenantId: tenantId);
        var otherService = new Ifrs18PresentationService(otherContext, new AuditService(otherContext));
        var otherMappings = await otherService.GetMappingsAsync(otherCompanyId, from);
        Assert.Single(otherMappings);
        Assert.Null(Assert.Single(otherMappings).Category);
    }

    [PostgresFact]
    public async Task Main_business_activity_profiles_require_evidence_independent_approval_effective_dates_and_company_scope()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var otherCompanyId = Guid.NewGuid();
        var preparer = Guid.NewGuid();
        var approver = Guid.NewGuid();
        var from = new DateTime(2027, 1, 1);
        var to = new DateTime(2027, 12, 31);

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "IFRS 18 Business Activity Tenant" });
            seed.Companies.AddRange(
                new Company { Id = companyId, TenantId = tenantId, Name = "Business Activity Company", BaseCurrency = "USD", FunctionalCurrency = "USD" },
                new Company { Id = otherCompanyId, TenantId = tenantId, Name = "Other Business Activity Company", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, tenantId: tenantId);
        var service = new Ifrs18PresentationService(ctx, new AuditService(ctx));

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateBusinessActivityDraftAsync(
            companyId, preparer, true, false,
            "The entity regularly invests in assets as a main business activity.", Array.Empty<string>(),
            "The entity does not provide customer financing as a main business activity.", Array.Empty<string>(),
            from, to));

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateBusinessActivityDraftAsync(
            companyId, preparer, false, true,
            "The entity does not invest in assets as a main business activity.", Array.Empty<string>(),
            "The entity provides financing to customers as a main business activity.", Array.Empty<string>(),
            from, to));

        var draft = await service.CreateBusinessActivityDraftAsync(
            companyId, preparer, true, false,
            "The entity regularly invests in assets as a main business activity.",
            new[] { "Board-approved strategy paper BA-2026-04", "Investment committee mandate IC-17" },
            "The entity does not provide customer financing as a main business activity.",
            Array.Empty<string>(), from, to);
        Assert.Equal("Draft", draft.Status);
        Assert.True(draft.InvestsInAssetsAsMainBusinessActivity);
        Assert.False(draft.ProvidesFinancingToCustomersAsMainBusinessActivity);
        Assert.Null(draft.ApprovedBy);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ApproveBusinessActivityDraftAsync(companyId, draft.Id, preparer));

        var overlappingDraft = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.CreateBusinessActivityDraftAsync(companyId, preparer, false, false,
                "The entity does not invest in assets as a main business activity.",
                Array.Empty<string>(),
                "The entity does not provide customer financing as a main business activity.",
                Array.Empty<string>(), new DateTime(2027, 6, 1), null));
        Assert.Contains("overlaps", overlappingDraft.Message, StringComparison.OrdinalIgnoreCase);

        var approved = await service.ApproveBusinessActivityDraftAsync(companyId, draft.Id, approver);
        Assert.Equal("Approved", approved.Status);
        Assert.Equal(approver, approved.ApprovedBy);
        Assert.NotNull(approved.ApprovedAt);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ApproveBusinessActivityDraftAsync(companyId, draft.Id, approver));

        var report = await service.GetPresentationAsync(companyId, from, to);
        Assert.NotNull(report.BusinessActivityProfile);
        Assert.Equal(draft.Id, report.BusinessActivityProfile!.Id);
        Assert.True(report.BusinessActivityProfile.InvestsInAssetsAsMainBusinessActivity);
        Assert.Equal("Approved", report.BusinessActivityProfile.Status);
        Assert.Contains("does not automatically classify", report.BusinessActivityProfileStatus, StringComparison.OrdinalIgnoreCase);

        var outsidePeriod = await service.GetPresentationAsync(companyId, new DateTime(2026, 1, 1), new DateTime(2026, 12, 31));
        Assert.Null(outsidePeriod.BusinessActivityProfile);

        await using var otherContext = db.NewContext(otherCompanyId, tenantId: tenantId);
        var otherService = new Ifrs18PresentationService(otherContext, new AuditService(otherContext));
        Assert.Empty(await otherService.GetBusinessActivityProfilesAsync(otherCompanyId));
        var otherReport = await otherService.GetPresentationAsync(otherCompanyId, from, to);
        Assert.Null(otherReport.BusinessActivityProfile);
    }


    [PostgresFact]
    public async Task Operating_expense_function_lines_and_nature_disclosures_reconcile_to_posted_ledger_and_require_independent_approval()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var otherTenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var otherCompanyId = Guid.NewGuid();
        var otherTenantCompanyId = Guid.NewGuid();
        var preparer = Guid.NewGuid();
        var approver = Guid.NewGuid();
        var revenueId = Guid.NewGuid();
        var wagesId = Guid.NewGuid();
        var inventoryId = Guid.NewGuid();
        var financeExpenseId = Guid.NewGuid();
        var cashId = Guid.NewGuid();
        var capitalAssetId = Guid.NewGuid();
        var from = new DateTime(2027, 1, 1);
        var to = new DateTime(2027, 12, 31);

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.AddRange(
                new CustomerOrganisation { Id = tenantId, Name = "IFRS 18 Expense Tenant" },
                new CustomerOrganisation { Id = otherTenantId, Name = "Other IFRS 18 Expense Tenant" });
            seed.Companies.AddRange(
                new Company { Id = companyId, TenantId = tenantId, Name = "IFRS 18 Expense Company", BaseCurrency = "USD", FunctionalCurrency = "USD" },
                new Company { Id = otherCompanyId, TenantId = tenantId, Name = "Other IFRS 18 Company", BaseCurrency = "USD", FunctionalCurrency = "USD" },
                new Company { Id = otherTenantCompanyId, TenantId = otherTenantId, Name = "Other Tenant IFRS 18 Company", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = revenueId, CompanyId = companyId, Code = "4000", Name = "Sales", Type = GlAccountType.Income },
                new GlAccount { Id = wagesId, CompanyId = companyId, Code = "5100", Name = "Wages", Type = GlAccountType.Expense },
                new GlAccount { Id = inventoryId, CompanyId = companyId, Code = "5200", Name = "Inventory write-downs", Type = GlAccountType.Expense },
                new GlAccount { Id = financeExpenseId, CompanyId = companyId, Code = "5300", Name = "Finance costs", Type = GlAccountType.Expense },
                new GlAccount { Id = cashId, CompanyId = companyId, Code = "1000", Name = "Cash", Type = GlAccountType.Asset },
                new GlAccount { Id = capitalAssetId, CompanyId = companyId, Code = "1500", Name = "Capitalised development asset", Type = GlAccountType.Asset });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, tenantId: tenantId);
        var audit = new AuditService(ctx);
        var classifications = new Ifrs18PresentationService(ctx, audit);
        var expensePresentation = new Ifrs18OperatingExpensePresentationService(ctx, audit, classifications);
        var noPolicyReport = await expensePresentation.GetPresentationAsync(companyId, from, to);
        Assert.False(noPolicyReport.MappingComplete);
        Assert.Contains(noPolicyReport.UnmappedAccounts, x => x.Contains("company-level operating-expense presentation policy", StringComparison.OrdinalIgnoreCase));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            expensePresentation.CreateComparativeDisclosureSnapshotAsync(
                companyId, preparer, from, to, new DateTime(2028, 1, 1), new DateTime(2028, 12, 31)));
        Assert.Empty(await ctx.CompanySettings.Where(x =>
            x.Key.StartsWith("reporting.ifrs18.expense-disclosure-snapshot.v1.")).ToListAsync());
        var policyDraft = await expensePresentation.CreatePolicyDraftAsync(companyId, preparer,
            Ifrs18ExpensePresentationBasis.Function, from, to,
            "The approved entity policy presents operating expenses by function and disaggregates specified nature categories.");
        Assert.Equal("Draft", policyDraft.Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            expensePresentation.ApprovePolicyDraftAsync(companyId, policyDraft.Id, preparer));
        var approvedPolicy = await expensePresentation.ApprovePolicyDraftAsync(companyId, policyDraft.Id, approver);
        Assert.Equal("Approved", approvedPolicy.Status);
        Assert.Equal(approver, approvedPolicy.ApprovedBy);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            expensePresentation.CreatePolicyDraftAsync(companyId, preparer,
                Ifrs18ExpensePresentationBasis.Nature, new DateTime(2027, 6, 1), null,
                "Attempt to overlap the approved entity presentation policy."));
        var primaryDrafts = await classifications.CreateDraftsAsync(companyId, preparer,
            new Dictionary<Guid, string>
            {
                [revenueId] = Ifrs18PresentationCategories.Operating,
                [wagesId] = Ifrs18PresentationCategories.Operating,
                [inventoryId] = Ifrs18PresentationCategories.Operating,
                [financeExpenseId] = Ifrs18PresentationCategories.Financing
            }, from, to, "Operating and financing classifications are explicitly approved for this regression.");
        foreach (var draft in primaryDrafts)
            await classifications.ApproveDraftAsync(companyId, draft.Id, approver);

        // Missing nature is not silently defaulted to "Other"; the preparer must make an explicit classification.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            expensePresentation.CreateDraftsAsync(companyId, preparer,
                Ifrs18ExpensePresentationBasis.Function,
                new Dictionary<Guid, Ifrs18ExpenseAllocation>
                {
                    [wagesId] = new("", "Administrative expenses")
                }, from, to, "Do not infer an expense nature from an account name or code."));

        var allocations = await expensePresentation.CreateDraftsAsync(companyId, preparer,
            Ifrs18ExpensePresentationBasis.Function,
            new Dictionary<Guid, Ifrs18ExpenseAllocation>
            {
                [wagesId] = new(Ifrs18ExpenseNatureCategories.EmployeeBenefits, "Administrative expenses"),
                [inventoryId] = new(Ifrs18ExpenseNatureCategories.InventoryWriteDown, "Cost of sales")
            }, from, to, "Functional presentation reflects the entity's approved expense reporting policy.");
        Assert.Equal(2, allocations.Count);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            expensePresentation.ApproveDraftAsync(companyId, allocations[0].Id, preparer));
        foreach (var draft in allocations)
            await expensePresentation.ApproveDraftAsync(companyId, draft.Id, approver);

        var gl = new GlPostingService(ctx, audit, new JournalControlOptions());
        await gl.PostAsync(companyId, new DateTime(2027, 6, 30), JournalSource.Manual,
            "IFRS 18 operating expense presentation test", "IFRS18-EXPENSE-PRESENTATION-1",
            new[]
            {
                new GlLineRequest(cashId, 50m, 0m, "USD", 1m),
                new GlLineRequest(wagesId, 20m, 0m, "USD", 1m),
                new GlLineRequest(inventoryId, 30m, 0m, "USD", 1m),
                new GlLineRequest(financeExpenseId, 5m, 0m, "USD", 1m),
                new GlLineRequest(cashId, 0m, 5m, "USD", 1m),
                new GlLineRequest(revenueId, 0m, 100m, "USD", 1m)
            });

        // Payroll-generated postings must be included in the same posted-GL population.
        await gl.PostAsync(companyId, new DateTime(2027, 7, 31), JournalSource.Payroll,
            "Payroll wages for IFRS 18 source-type regression", "IFRS18-PAYROLL-1",
            new[]
            {
                new GlLineRequest(wagesId, 5m, 0m, "USD", 1m),
                new GlLineRequest(cashId, 0m, 5m, "USD", 1m)
            });

        await gl.PostAsync(companyId, new DateTime(2027, 8, 31), JournalSource.Inventory,
            "Inventory write-down for IFRS 18 source-type regression", "IFRS18-INVENTORY-1",
            new[]
            {
                new GlLineRequest(inventoryId, 4m, 0m, "USD", 1m),
                new GlLineRequest(cashId, 0m, 4m, "USD", 1m)
            });

        // The presentation derives from posted GL, not a hard-coded subset of module sources.
        // Exercise every ordinary posting source. YearEnd is deliberately excluded here because it can
        // only be created by the configured fiscal-year close workflow, covered by its own PostgreSQL regression.
        var alreadyCoveredSources = new[]
            { JournalSource.Manual, JournalSource.Payroll, JournalSource.Inventory, JournalSource.Assets, JournalSource.YearEnd };
        foreach (var source in Enum.GetValues<JournalSource>().Except(alreadyCoveredSources))
        {
            await gl.PostAsync(companyId, new DateTime(2027, 9, 30), source,
                $"IFRS 18 source-population regression: {source}", $"IFRS18-SOURCE-{source}",
                new[]
                {
                    new GlLineRequest(wagesId, 1m, 0m, "USD", 1m),
                    new GlLineRequest(cashId, 0m, 1m, "USD", 1m)
                });
        }

        var report = await expensePresentation.GetPresentationAsync(companyId, from, to);
        Assert.True(report.MappingComplete);
        Assert.True(report.Reconciled);
        Assert.Equal(70m, report.OperatingExpenseTotal);
        Assert.Equal(0m, report.PresentationDifference);
        Assert.Equal(0m, report.NatureDisclosureDifference);
        Assert.Equal(36m, Assert.Single(report.NatureDisclosures, x =>
            x.Nature == Ifrs18ExpenseNatureCategories.EmployeeBenefits).Amount);
        Assert.Equal(34m, Assert.Single(report.NatureDisclosures, x =>
            x.Nature == Ifrs18ExpenseNatureCategories.InventoryWriteDown).Amount);
        Assert.Equal(36m, Assert.Single(report.PresentationLines, x => x.Line == "Administrative expenses").Amount);
        Assert.Equal(34m, Assert.Single(report.PresentationLines, x => x.Line == "Cost of sales").Amount);
        Assert.Equal(36m, Assert.Single(report.NatureFunctionReconciliation, x =>
            x.Nature == Ifrs18ExpenseNatureCategories.EmployeeBenefits &&
            x.PresentationLine == "Administrative expenses").Amount);
        Assert.Equal(34m, Assert.Single(report.NatureFunctionReconciliation, x =>
            x.Nature == Ifrs18ExpenseNatureCategories.InventoryWriteDown &&
            x.PresentationLine == "Cost of sales").Amount);

        var currentFrom = new DateTime(2028, 1, 1);
        var currentTo = new DateTime(2028, 12, 31);
        var nextPrimaryDrafts = await classifications.CreateDraftsAsync(companyId, preparer,
            new Dictionary<Guid, string>
            {
                [revenueId] = Ifrs18PresentationCategories.Operating,
                [wagesId] = Ifrs18PresentationCategories.Operating,
                [inventoryId] = Ifrs18PresentationCategories.Operating,
                [financeExpenseId] = Ifrs18PresentationCategories.Financing
            }, currentFrom, currentTo, "Continue the approved Operating and Financing classifications under the revised policy.");
        foreach (var draft in nextPrimaryDrafts)
            await classifications.ApproveDraftAsync(companyId, draft.Id, approver);

        var nextPolicyDraft = await expensePresentation.CreatePolicyDraftAsync(companyId, preparer,
            Ifrs18ExpensePresentationBasis.Nature, currentFrom, currentTo,
            "The approved revised entity policy presents operating expenses by nature.");
        await expensePresentation.ApprovePolicyDraftAsync(companyId, nextPolicyDraft.Id, approver);
        var nextAllocations = await expensePresentation.CreateDraftsAsync(companyId, preparer,
            Ifrs18ExpensePresentationBasis.Nature,
            new Dictionary<Guid, Ifrs18ExpenseAllocation>
            {
                [wagesId] = new(Ifrs18ExpenseNatureCategories.EmployeeBenefits, null),
                [inventoryId] = new(Ifrs18ExpenseNatureCategories.InventoryWriteDown, null)
            }, currentFrom, currentTo, "The revised policy presents these operating expenses by nature.");
        foreach (var draft in nextAllocations)
            await expensePresentation.ApproveDraftAsync(companyId, draft.Id, approver);

        var bridge = await expensePresentation.GetComparativeBridgeAsync(
            companyId, from, to, currentFrom, currentTo);
        Assert.True(bridge.Complete);
        Assert.Equal(Ifrs18ExpensePresentationBasis.Function, bridge.OriginallyReported.Basis);
        Assert.Equal(Ifrs18ExpensePresentationBasis.Nature, bridge.RestatedUnderCurrentPolicy.Basis);
        Assert.Equal(36m, Assert.Single(bridge.RestatedUnderCurrentPolicy.PresentationLines, x =>
            x.Line == Ifrs18ExpenseNatureCategories.EmployeeBenefits).Amount);
        Assert.Equal(34m, Assert.Single(bridge.RestatedUnderCurrentPolicy.PresentationLines, x =>
            x.Line == Ifrs18ExpenseNatureCategories.InventoryWriteDown).Amount);
        Assert.Equal(64, bridge.SourceFingerprint.Length);
        Assert.Contains(bridge.LineAdjustments, x => x.Line == "Administrative expenses" && x.Movement == -36m);
        Assert.Contains(bridge.LineAdjustments, x => x.Line == "EmployeeBenefits" && x.Movement == 36m);

        var snapshot = await expensePresentation.CreateComparativeDisclosureSnapshotAsync(
            companyId, preparer, from, to, currentFrom, currentTo);
        Assert.Equal(companyId, snapshot.CompanyId);
        Assert.Equal(64, snapshot.SnapshotHash.Length);
        var retrievedSnapshot = await expensePresentation.GetComparativeDisclosureSnapshotAsync(
            companyId, snapshot.SnapshotHash);
        Assert.NotNull(retrievedSnapshot);
        Assert.Equal(snapshot.SnapshotHash, retrievedSnapshot!.SnapshotHash);
        Assert.Equal(snapshot.ComparativeBridge.SourceFingerprint,
            retrievedSnapshot.ComparativeBridge.SourceFingerprint);
        Assert.True(snapshot.ProfitOrLossComparativeBridge.Complete);
        Assert.Equal(snapshot.ProfitOrLossComparativeBridge.OriginallyReported.ProfitOrLoss,
            snapshot.ProfitOrLossComparativeBridge.OriginallyReported.Categories.Sum(x => x.Amount));
        Assert.Equal(snapshot.ProfitOrLossComparativeBridge.OriginallyReported.ProfitOrLoss,
            snapshot.ProfitOrLossComparativeBridge.OriginallyReported.AccountLines.Sum(x => x.Amount));
        Assert.Equal(snapshot.ProfitOrLossComparativeBridge.RestatedUnderCurrentPolicy.ProfitOrLoss,
            snapshot.ProfitOrLossComparativeBridge.RestatedUnderCurrentPolicy.Categories.Sum(x => x.Amount));
        Assert.Equal(snapshot.ProfitOrLossComparativeBridge.RestatedUnderCurrentPolicy.ProfitOrLoss,
            snapshot.ProfitOrLossComparativeBridge.RestatedUnderCurrentPolicy.AccountLines.Sum(x => x.Amount));
        Assert.Equal(snapshot.ProfitOrLossComparativeBridge.SourceFingerprint,
            retrievedSnapshot.ProfitOrLossComparativeBridge.SourceFingerprint);
        Assert.Equal(snapshot.ProfitOrLossComparativeBridge.CategoryAdjustments,
            retrievedSnapshot.ProfitOrLossComparativeBridge.CategoryAdjustments);
        var savedSnapshots = await expensePresentation.GetComparativeDisclosureSnapshotsAsync(companyId);
        Assert.Single(savedSnapshots);
        Assert.Equal(snapshot.SnapshotHash, savedSnapshots[0].SnapshotHash);
        await using (var otherContext = db.NewContext(otherCompanyId, tenantId: tenantId))
        {
            var otherAudit = new AuditService(otherContext);
            var otherService = new Ifrs18OperatingExpensePresentationService(
                otherContext, otherAudit, new Ifrs18PresentationService(otherContext, otherAudit));
            Assert.Null(await otherService.GetComparativeDisclosureSnapshotAsync(otherCompanyId, snapshot.SnapshotHash));
            Assert.Empty(await otherService.GetComparativeDisclosureSnapshotsAsync(otherCompanyId));
        }
        await using (var otherTenantContext = db.NewContext(otherTenantCompanyId, tenantId: otherTenantId))
        {
            var otherTenantAudit = new AuditService(otherTenantContext);
            var otherTenantService = new Ifrs18OperatingExpensePresentationService(
                otherTenantContext, otherTenantAudit, new Ifrs18PresentationService(otherTenantContext, otherTenantAudit));
            Assert.Null(await otherTenantService.GetComparativeDisclosureSnapshotAsync(otherTenantCompanyId, snapshot.SnapshotHash));
            Assert.Empty(await otherTenantService.GetComparativeDisclosureSnapshotsAsync(otherTenantCompanyId));
        }

        var storedSnapshot = await ctx.CompanySettings.SingleAsync(x =>
            x.CompanyId == companyId && x.Key.EndsWith(snapshot.SnapshotHash));
        storedSnapshot.Value += " ";
        await Assert.ThrowsAsync<Microsoft.EntityFrameworkCore.DbUpdateException>(() => ctx.SaveChangesAsync());
        ctx.Entry(storedSnapshot).State = Microsoft.EntityFrameworkCore.EntityState.Detached;
        var afterTamperAttempt = await expensePresentation.GetComparativeDisclosureSnapshotAsync(companyId, snapshot.SnapshotHash);
        Assert.Equal(snapshot.SnapshotHash, afterTamperAttempt!.SnapshotHash);

        var deleteAttempt = await ctx.CompanySettings.SingleAsync(x =>
            x.CompanyId == companyId && x.Key.EndsWith(snapshot.SnapshotHash));
        ctx.CompanySettings.Remove(deleteAttempt);
        await Assert.ThrowsAsync<Microsoft.EntityFrameworkCore.DbUpdateException>(() => ctx.SaveChangesAsync());
        ctx.Entry(deleteAttempt).State = Microsoft.EntityFrameworkCore.EntityState.Detached;

        // An ordinary setting cannot be converted into a protected snapshot row by changing its key.
        var ordinarySetting = new CompanySetting
        {
            CompanyId = companyId,
            Key = "reporting.test.ifrs18.snapshot-key-guard",
            Value = "ordinary"
        };
        ctx.CompanySettings.Add(ordinarySetting);
        await ctx.SaveChangesAsync();
        ordinarySetting.Value = "ordinary setting remains mutable";
        await ctx.SaveChangesAsync();
        Assert.Equal("ordinary setting remains mutable",
            (await ctx.CompanySettings.SingleAsync(x => x.Id == ordinarySetting.Id)).Value);
        ordinarySetting.Key = "reporting.ifrs18.expense-disclosure-snapshot.v1." + new string('b', 64);
        await Assert.ThrowsAsync<Microsoft.EntityFrameworkCore.DbUpdateException>(() => ctx.SaveChangesAsync());
        ctx.Entry(ordinarySetting).State = Microsoft.EntityFrameworkCore.EntityState.Detached;

        // A qualifying cost capitalised to an asset is reclassified out of the operating-expense
        // account. The report must reflect the posted credit to expense, not treat the asset debit as expense.
        var capitalisationJournal = await gl.PostAsync(companyId, new DateTime(2027, 10, 1), JournalSource.Assets,
            "Capitalise qualifying development expenditure", "IFRS18-CAPITALISED-COST-1",
            new[]
            {
                new GlLineRequest(capitalAssetId, 10m, 0m, "USD", 1m),
                new GlLineRequest(wagesId, 0m, 10m, "USD", 1m)
            });
        var afterCapitalisation = await expensePresentation.GetPresentationAsync(companyId, from, to);
        Assert.True(afterCapitalisation.Reconciled);
        Assert.Equal(60m, afterCapitalisation.OperatingExpenseTotal);
        Assert.Equal(26m, Assert.Single(afterCapitalisation.NatureDisclosures, x =>
            x.Nature == Ifrs18ExpenseNatureCategories.EmployeeBenefits).Amount);
        Assert.NotEqual(report.SourceFingerprint, afterCapitalisation.SourceFingerprint);

        // A posted reversal must restore the expense balance without double-counting the
        // original journal and reversal pair. Both entries remain in the immutable source trace.
        await gl.ReverseAsync(companyId, capitalisationJournal.Id, new DateTime(2027, 11, 1),
            "Reverse the capitalisation for the regression test.", userId: approver);
        var afterReversal = await expensePresentation.GetPresentationAsync(companyId, from, to);
        Assert.True(afterReversal.Reconciled);
        Assert.Equal(70m, afterReversal.OperatingExpenseTotal);
        Assert.Equal(36m, Assert.Single(afterReversal.NatureDisclosures, x =>
            x.Nature == Ifrs18ExpenseNatureCategories.EmployeeBenefits).Amount);
        Assert.NotEqual(afterCapitalisation.SourceFingerprint, afterReversal.SourceFingerprint);
    }

    [PostgresFact]
    public async Task Ias7_cash_flow_policy_requires_evidence_independent_approval_and_non_overlapping_effective_periods()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid(); var companyId = Guid.NewGuid(); var otherCompanyId = Guid.NewGuid();
        var preparer = Guid.NewGuid(); var approver = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "IAS 7 Policy Test Tenant" });
            seed.Companies.AddRange(
                new Company { Id = companyId, TenantId = tenantId, Name = "IAS 7 Policy Company", BaseCurrency = "USD", FunctionalCurrency = "USD" },
                new Company { Id = otherCompanyId, TenantId = tenantId, Name = "Other IAS 7 Policy Company", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            await seed.SaveChangesAsync();
        }
        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var service = new Ifrs18PresentationService(context, new AuditService(context));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateIas7CashFlowPolicyDraftAsync(
            companyId, preparer, "Investing", "Investing", "Investing", "Financing",
            new DateTime(2026, 1, 1), null, "Invalid interest paid classification.", new[] { "IAS7-INVALID-001" }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateIas7CashFlowPolicyDraftAsync(
            companyId, preparer, "Operating", "Investing", "Operating", "Financing",
            new DateTime(2026, 1, 1), null, "Missing supporting evidence reference.", Array.Empty<string>()));
        var draft = await service.CreateIas7CashFlowPolicyDraftAsync(
            companyId, preparer, "Operating", "Investing", "Operating", "Financing",
            new DateTime(2026, 1, 1), new DateTime(2026, 12, 31),
            "The entity consistently classifies interest and dividends based on the approved IAS 7 accounting policy.",
            new[] { "Board-approved accounting policy minute IAS7-2025-12" });
        Assert.Equal("Draft", draft.Status); Assert.Null(draft.ApprovedBy);
        Assert.Single(await service.GetIas7CashFlowPoliciesAsync(companyId));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ApproveIas7CashFlowPolicyDraftAsync(companyId, draft.Id, preparer));
        var approved = await service.ApproveIas7CashFlowPolicyDraftAsync(companyId, draft.Id, approver);
        Assert.Equal("Approved", approved.Status); Assert.Equal(approver, approved.ApprovedBy); Assert.NotNull(approved.ApprovedAt);
        var overlap = await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateIas7CashFlowPolicyDraftAsync(
            companyId, preparer, "Financing", "Investing", "Investing", "Financing",
            new DateTime(2026, 6, 1), new DateTime(2027, 5, 31),
            "Attempt an overlapping effective policy.", new[] { "IAS7-OVERLAP-001" }));
        Assert.Contains("overlaps", overlap.Message, StringComparison.OrdinalIgnoreCase);
        await using var otherContext = db.NewContext(otherCompanyId, tenantId: tenantId);
        var otherService = new Ifrs18PresentationService(otherContext, new AuditService(otherContext));
        Assert.Empty(await otherService.GetIas7CashFlowPoliciesAsync(otherCompanyId));
    }

}
