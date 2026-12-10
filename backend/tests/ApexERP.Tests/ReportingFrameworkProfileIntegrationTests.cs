using ApexERP.Application.Services;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class ReportingFrameworkProfileIntegrationTests
{
    [PostgresFact]
    public async Task Framework_profile_requires_separate_review_approval_and_publisher_and_never_claims_compliance()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var preparer = Guid.NewGuid();
        var reviewer = Guid.NewGuid();
        var approver = Guid.NewGuid();
        var publisher = Guid.NewGuid();

        await using (var seed = db.NewContext(companyId, tenantId: tenantId))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Framework Test Tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Framework Test Company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.TenantJurisdictions.Add(new TenantJurisdiction
            {
                TenantId = tenantId, CompanyId = companyId, CountryCode = "ZW",
                FunctionalCurrency = "USD", FiscalYearStartMonth = 1,
                ReportingFramework = "IFRS", IsPrimary = true, ConfigurationStatus = "PendingReview"
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, tenantId: tenantId);
        var service = new ReportingFrameworkProfileService(ctx, new AuditService(ctx));
        var standards = new List<ReportingFrameworkStandardReference>
        {
            new("IAS 1", "Presentation of Financial Statements", null, new DateTime(2026, 1, 1), null,
                "https://www.ifrs.org/issued-standards/list-of-standards/ias-1-presentation-of-financial-statements/")
        };
        var sources = new List<ReportingFrameworkSource>
        {
            new("IFRS Foundation", "Issued IFRS Accounting Standards", "https://www.ifrs.org/issued-standards/", null, new DateTime(2026, 1, 1))
        };

        var draft = await service.CreateDraftAsync(companyId, "IFRS", "IFRS Accounting Standards", "ZW",
            1, "Issued as at 2026-12-09", new DateTime(2026, 1, 1), null,
            "Accrual", "baseline-only", "pending", standards, sources, preparer);
        Assert.Equal("Draft", draft.Status);
        Assert.Equal("baseline-only", draft.CoverageStatus);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ReviewAsync(companyId, "ZW", "IFRS", 1, preparer));

        await service.ReviewAsync(companyId, "ZW", "IFRS", 1, reviewer);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ApproveAsync(companyId, "ZW", "IFRS", 1, reviewer));
        await service.ApproveAsync(companyId, "ZW", "IFRS", 1, approver);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.PublishAsync(companyId, "ZW", "IFRS", 1, approver));

        var published = await service.PublishAsync(companyId, "ZW", "IFRS", 1, publisher);
        Assert.Equal("Published", published.Status);
        Assert.Equal("baseline-only", published.CoverageStatus);
        Assert.Equal("pending", published.LicensingStatus);

        var effective = await service.GetEffectiveAsync(companyId, "ZW", "IFRS", new DateTime(2026, 12, 9));
        Assert.NotNull(effective);
        Assert.Equal("Issued as at 2026-12-09", effective!.StandardSetEdition);
        Assert.Equal("baseline-only", effective.CoverageStatus);

        var jurisdiction = await ctx.TenantJurisdictions.SingleAsync(x => x.CompanyId == companyId && x.CountryCode == "ZW");
        Assert.Equal("IFRS", jurisdiction.ReportingFramework);
        Assert.Equal("Configured", jurisdiction.ConfigurationStatus);
        var company = await ctx.Companies.SingleAsync(x => x.Id == companyId);
        Assert.Equal(ApexERP.Domain.Common.AccountingBasis.Accrual, company.AccountingBasis);

        var futureDraft = await service.CreateDraftAsync(companyId, "IFRS", "IFRS Accounting Standards", "ZW",
            2, "IFRS 18 effective-date profile", new DateTime(2027, 1, 1), null,
            "Accrual", "partial", "pending", standards, sources, preparer);
        await service.ReviewAsync(companyId, "ZW", "IFRS", 2, reviewer);
        await service.ApproveAsync(companyId, "ZW", "IFRS", 2, approver);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.PublishAsync(companyId, "ZW", "IFRS", 2, publisher));
        var futureProfile = (await service.ListAsync(companyId, "ZW", "IFRS")).Single(x => x.Version == 2);
        Assert.Equal("Approved", futureProfile.Status);
    }

    [PostgresFact]
    public async Task Framework_profile_rejects_invalid_source_urls_and_wrong_cash_basis_selection()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company { Id = companyId, Name = "Framework Validation", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId);
        var service = new ReportingFrameworkProfileService(ctx, new AuditService(ctx));
        var standards = new List<ReportingFrameworkStandardReference>
        {
            new("IPSAS 1", "Presentation of Financial Statements", null, new DateTime(2026, 1, 1), null, "http://example.org/ipsas-1")
        };
        var sources = new List<ReportingFrameworkSource>
        {
            new("IPSASB", "Standards and Pronouncements", "https://www.ipsasb.org/standards-pronouncements", null, new DateTime(2026, 1, 1))
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateDraftAsync(
            companyId, "IPSAS_CASH", "Cash Basis IPSAS", "ZW", 1, "2026 edition",
            new DateTime(2026, 1, 1), null, "Accrual", "baseline-only", "not-assessed",
            standards, sources, Guid.NewGuid()));

        var invalidUrlStandards = new List<ReportingFrameworkStandardReference>
        {
            new("IAS 1", "Presentation of Financial Statements", null, new DateTime(2026, 1, 1), null, "http://example.org/ias-1")
        };
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateDraftAsync(
            companyId, "IFRS", "IFRS Accounting Standards", "ZW", 2, "2026 edition",
            new DateTime(2026, 1, 1), null, "Accrual", "baseline-only", "not-assessed",
            invalidUrlStandards, sources, Guid.NewGuid()));

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateDraftAsync(
            companyId, "GASB", "US Governmental GAAP", "US", 1, "GASB Codification",
            new DateTime(2026, 1, 1), null, "Accrual", "baseline-only", "not-assessed",
            standards, sources, Guid.NewGuid()));

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateDraftAsync(
            companyId, "IFRS", "IFRS Accounting Standards", "ZW", 3, "2026 edition",
            new DateTime(2026, 1, 1), null, "Accrual", "complete", "licensed",
            standards, sources, Guid.NewGuid()));
    }

    [PostgresFact]
    public async Task Effective_standard_register_selects_IFRS_18_only_for_periods_beginning_in_2027()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var tenantId = Guid.NewGuid();
        var preparer = Guid.NewGuid();
        var reviewer = Guid.NewGuid();
        var approver = Guid.NewGuid();
        var publisher = Guid.NewGuid();

        await using (var seed = db.NewContext(companyId, tenantId: tenantId))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "IFRS 18 Effective Date Tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "IFRS 18 Effective Date Company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.TenantJurisdictions.Add(new TenantJurisdiction
            {
                TenantId = tenantId, CompanyId = companyId, CountryCode = "ZW",
                FunctionalCurrency = "USD", FiscalYearStartMonth = 1,
                ReportingFramework = "IFRS", IsPrimary = true, ConfigurationStatus = "PendingReview"
            });
            await seed.SaveChangesAsync();
        }

        await using var ctx = db.NewContext(companyId, tenantId: tenantId);
        var service = new ReportingFrameworkProfileService(ctx, new AuditService(ctx));
        var standards = new List<ReportingFrameworkStandardReference>
        {
            new("IAS 1", "Presentation of Financial Statements", null,
                new DateTime(2026, 1, 1), new DateTime(2026, 12, 31),
                "https://www.ifrs.org/issued-standards/list-of-standards/ias-1-presentation-of-financial-statements/"),
            new("IFRS 18", "Presentation and Disclosure in Financial Statements", new DateTime(2024, 4, 9),
                new DateTime(2027, 1, 1), null,
                "https://www.ifrs.org/issued-standards/list-of-standards/ifrs-18-presentation-and-disclosure-in-financial-statements/")
        };
        var sources = new List<ReportingFrameworkSource>
        {
            new("IFRS Foundation", "Issued IFRS Accounting Standards",
                "https://www.ifrs.org/issued-standards/", null, new DateTime(2026, 1, 1))
        };

        await service.CreateDraftAsync(companyId, "IFRS", "IFRS Accounting Standards", "ZW",
            1, "2026 issued standards with 2027 effective-date watchlist", new DateTime(2026, 1, 1), null,
            "Accrual", "partial", "pending", standards, sources, preparer);
        await service.ReviewAsync(companyId, "ZW", "IFRS", 1, reviewer);
        await service.ApproveAsync(companyId, "ZW", "IFRS", 1, approver);
        await service.PublishAsync(companyId, "ZW", "IFRS", 1, publisher);

        var standardsFor2026 = await service.GetEffectiveStandardsAsync(
            companyId, "ZW", "IFRS", new DateTime(2026, 12, 31));
        var standardsFor2027 = await service.GetEffectiveStandardsAsync(
            companyId, "ZW", "IFRS", new DateTime(2027, 1, 1));

        Assert.Contains(standardsFor2026, x => x.Code == "IAS 1");
        Assert.DoesNotContain(standardsFor2026, x => x.Code == "IFRS 18");
        Assert.Contains(standardsFor2027, x => x.Code == "IFRS 18");
        Assert.DoesNotContain(standardsFor2027, x => x.Code == "IAS 1");
    }

}
