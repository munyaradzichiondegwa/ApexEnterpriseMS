using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Xunit;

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
                new GlAccount { Id = revenueId, CompanyId = companyId, Code = "4000", Name = "Sales", Type = GlAccountType.Income },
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

        var drafts = await service.CreateDraftsAsync(companyId, preparer, new Dictionary<Guid, string>
        {
            [revenueId] = Ifrs18PresentationCategories.Operating,
            [operatingExpenseId] = Ifrs18PresentationCategories.Operating
        }, from, to, "Classify using the approved entity accounting policy.");
        Assert.Equal(2, drafts.Count);
        Assert.All(drafts, x => Assert.Equal("Draft", x.Status));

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
        Assert.Equal(70m, posted.OperatingProfitOrLoss);
        Assert.Equal(70m, posted.ProfitOrLossBeforeFinancingAndIncomeTaxes);
        Assert.Equal(70m, posted.ProfitOrLossBeforeIncomeTaxes);
        Assert.Equal(70m, posted.ProfitOrLoss);

        var outsideEffectivePeriod = await service.GetPresentationAsync(companyId, new DateTime(2026, 1, 1), new DateTime(2026, 12, 31));
        Assert.False(outsideEffectivePeriod.MappingComplete);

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

}
