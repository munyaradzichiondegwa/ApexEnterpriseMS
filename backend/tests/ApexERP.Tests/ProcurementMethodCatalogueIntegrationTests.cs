using ApexERP.Application.Services;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Xunit;

namespace ApexERP.Tests;

public sealed class ProcurementMethodCatalogueIntegrationTests
{
    [PostgresFact]
    public async Task Procurement_method_and_standard_document_versions_require_independent_approval_and_are_company_scoped()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantA = new CustomerOrganisation { Name = "Method catalogue tenant A" };
        var tenantB = new CustomerOrganisation { Name = "Method catalogue tenant B" };
        var companyA = new Company { TenantId = tenantA.Id, Name = "Method catalogue company A", BaseCurrency = "USD", FunctionalCurrency = "USD" };
        var companyB = new Company { TenantId = tenantB.Id, Name = "Method catalogue company B", BaseCurrency = "USD", FunctionalCurrency = "USD" };
        var drafter = Guid.NewGuid();
        var approver = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.AddRange(tenantA, tenantB);
            seed.Companies.AddRange(companyA, companyB);
            await seed.SaveChangesAsync();
        }

        const string digest = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(2));
        await using var contextA = db.NewContext(companyA.Id, drafter, tenantA.Id);
        var serviceA = new ProcurementMethodCatalogueService(contextA,
            utcNow: () => DateTime.UtcNow);
        var draft = await serviceA.CreateDraftAsync(companyA.Id, "NATIONAL_COMPETITIVE",
            "National competitive bidding", "Goods", "NationalOnly", 20,
            "PRAZ-SBD-GOODS", "2026.1", digest,
            "S.I. 5 of 2018 regulation 19(1); PRAZ Procurement Manual Table 6",
            "EVIDENCE/PRAZ-SBD-GOODS-2026", today, null, drafter, "method-catalogue-v1");
        Assert.Equal(1, draft.Version);
        Assert.Equal("Draft", draft.Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() => serviceA.ApproveAsync(companyA.Id,
            draft.MethodCode, draft.Version, "APPROVAL/EVIDENCE/SELF", drafter));

        var approved = await serviceA.ApproveAsync(companyA.Id, draft.MethodCode,
            draft.Version, "APPROVAL/EVIDENCE/INDEPENDENT", approver);
        Assert.Equal("Approved", approved.Status);
        Assert.Equal(approver, approved.ApprovedBy);
        var replay = await serviceA.ApproveAsync(companyA.Id, draft.MethodCode,
            draft.Version, "APPROVAL/EVIDENCE/INDEPENDENT", approver);
        Assert.Equal(approved.ApprovedAtUtc, replay.ApprovedAtUtc);
        await Assert.ThrowsAsync<InvalidOperationException>(() => serviceA.ApproveAsync(companyA.Id,
            draft.MethodCode, draft.Version, "APPROVAL/EVIDENCE/ALTERED", approver));

        var effective = await serviceA.GetApprovedAsync(companyA.Id,
            draft.MethodCode, draft.Version, today);
        Assert.Equal("PRAZ-SBD-GOODS", effective.StandardDocumentReference);
        await Assert.ThrowsAsync<InvalidOperationException>(() => serviceA.GetApprovedAsync(
            companyA.Id, draft.MethodCode, draft.Version, today.AddDays(-1)));

        var secondDraft = await serviceA.CreateDraftAsync(companyA.Id, "NATIONAL_COMPETITIVE",
            "National competitive bidding", "Goods", "NationalOnly", 20,
            "PRAZ-SBD-GOODS", "2026.2", digest,
            "S.I. 5 of 2018 regulation 19(1); PRAZ Procurement Manual Table 6",
            "EVIDENCE/PRAZ-SBD-GOODS-2026-REV2", today.AddDays(1), null,
            drafter, "method-catalogue-v2");
        Assert.Equal(2, secondDraft.Version);

        await using var contextB = db.NewContext(companyB.Id, Guid.NewGuid(), tenantB.Id);
        var serviceB = new ProcurementMethodCatalogueService(contextB);
        Assert.Empty(await serviceB.ListAsync(companyB.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() => serviceB.GetApprovedAsync(
            companyB.Id, draft.MethodCode, draft.Version, today));
    }

    [PostgresFact]
    public async Task Approved_method_catalogue_blocks_bid_receipt_and_evaluation_until_tender_selects_an_effective_version()
    {
        await using var db = await TestDb.CreateAsync();
        var tenant = new CustomerOrganisation { Name = "Tender method gate tenant" };
        var company = new Company { TenantId = tenant.Id, Name = "Tender method gate company", BaseCurrency = "USD", FunctionalCurrency = "USD" };
        var actor = Guid.NewGuid();
        var tenderId = Guid.NewGuid();
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(2));
        var approved = new ProcurementMethodDocumentVersion(
            "NATIONAL_COMPETITIVE", "National competitive bidding", "Goods", "NationalOnly",
            1, 25, "PRAZ-SBD-GOODS", "2026.1",
            "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
            "S.I. 5 of 2018 regulation 19(1)", "EVIDENCE/PRAZ-SBD-GOODS",
            new DateOnly(2026, 1, 1), null, "Approved", actor, DateTime.UtcNow,
            Guid.NewGuid(), DateTime.UtcNow, "catalogue-gate-seed");
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(tenant);
            seed.Companies.Add(company);
            seed.TenderNotices.Add(new TenderNotice
            {
                Id = tenderId, CompanyId = company.Id, TenderNo = "METHOD-GATE-001",
                Title = "Method selection gate", SubmissionDeadline = DateTime.UtcNow.AddDays(-1),
                Status = ApexERP.Domain.Common.TenderStatus.Open
            });
            seed.CompanySettings.Add(new CompanySetting
            {
                CompanyId = company.Id,
                Key = "procurement.method.catalogue:NATIONAL_COMPETITIVE:000001",
                Value = System.Text.Json.JsonSerializer.Serialize(approved),
                CreatedBy = actor
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(company.Id, actor, tenant.Id);
        var tenderService = new TenderService(context, new ApprovalChainService(context));
        var bidError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tenderService.SubmitBidAsync(company.Id, tenderId, Guid.NewGuid(), 100m));
        Assert.Contains("Select an approved", bidError.Message);
        var evaluationError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tenderService.BeginEvaluationAsync(company.Id, tenderId));
        Assert.Contains("Select an approved", evaluationError.Message);

        // After selection, the catalogue's method-specific minimum must be enforced,
        // not merely recorded. The statutory schedule has 20 working days; this
        // approved method requires 25 and therefore cannot inherit the shorter close.
        var calendarService = new ZimbabweProcurementCalendarService(context);
        var calendarCreator = Guid.NewGuid();
        var calendarApprover = Guid.NewGuid();
        await calendarService.CreateDraftAsync(company.Id, 2026, 1,
            "TEST-GAZETTE-2026", "https://example.org/gazette/2026", true,
            new[] { new ZimbabwePublicHoliday(new DateOnly(2026, 1, 1), "New Year's Day", "TEST-GAZETTE-2026") },
            calendarCreator);
        await calendarService.ApproveAsync(company.Id, 2026, 1, calendarApprover);
        var gazetteDate = new DateOnly(2026, 1, 5);
        var statutoryMinimum = await calendarService.CalculateMethodSpecificDeadlineAsync(
            company.Id, gazetteDate, 20);
        var methodMinimum = await calendarService.CalculateMethodSpecificDeadlineAsync(
            company.Id, gazetteDate, 25);
        Assert.True(methodMinimum.MinimumClosingDate > statutoryMinimum.MinimumClosingDate);

        var schedule = new TenderProcurementScheduleDocument(
            "NationalOnly", gazetteDate, 20, statutoryMinimum.MinimumClosingDate,
            statutoryMinimum.MinimumClosingDate,
            new DateTimeOffset(statutoryMinimum.MinimumClosingDate.ToDateTime(new TimeOnly(16, 0)), TimeSpan.FromHours(2)),
            new DateTimeOffset(statutoryMinimum.MinimumClosingDate.AddDays(1).ToDateTime(new TimeOnly(10, 0)), TimeSpan.FromHours(2)),
            "Harare", "SBD opening clause 1", statutoryMinimum.CalendarVersions,
            "S.I. 5 of 2018 regulation 19(1)", DateTime.UtcNow, actor);
        context.CompanySettings.AddRange(
            new CompanySetting
            {
                CompanyId = company.Id, Key = $"procurement.tender.schedule:{tenderId:N}",
                Value = System.Text.Json.JsonSerializer.Serialize(schedule), CreatedBy = actor
            },
            new CompanySetting
            {
                CompanyId = company.Id, Key = $"procurement.tender.method:{tenderId:N}",
                Value = System.Text.Json.JsonSerializer.Serialize(approved), CreatedBy = actor
            });
        await context.SaveChangesAsync();
        var deadlineError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tenderService.SubmitBidAsync(company.Id, tenderId, Guid.NewGuid(), 100m));
        Assert.Contains("25-working-day minimum", deadlineError.Message);
        Assert.Contains(methodMinimum.MinimumClosingDate.ToString("yyyy-MM-dd"), deadlineError.Message);
    }

    [PostgresFact]
    public async Task Procurement_method_catalogue_rejects_unverifiable_document_digests_and_conflicting_idempotency_replays()
    {
        await using var db = await TestDb.CreateAsync();
        var tenant = new CustomerOrganisation { Name = "Method catalogue validation tenant" };
        var company = new Company { TenantId = tenant.Id, Name = "Method catalogue validation company", BaseCurrency = "USD", FunctionalCurrency = "USD" };
        var actor = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(tenant);
            seed.Companies.Add(company);
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(company.Id, actor, tenant.Id);
        var service = new ProcurementMethodCatalogueService(context);
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(2));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateDraftAsync(company.Id,
            "DIRECT", "Direct procurement", "Goods", "NationalOnly", 1,
            "PRAZ-DIRECT", "1.0", "not-a-sha256",
            "PPDPA Act section 33", "EVIDENCE/DIRECT", today, null, actor, "invalid-digest"));

        const string digest = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
        var created = await service.CreateDraftAsync(company.Id, "DIRECT", "Direct procurement",
            "Goods", "NationalOnly", 1, "PRAZ-DIRECT", "1.0", digest,
            "PPDPA Act section 33", "EVIDENCE/DIRECT", today, null, actor, "direct-method-v1");
        var replay = await service.CreateDraftAsync(company.Id, "DIRECT", "Direct procurement",
            "Goods", "NationalOnly", 1, "PRAZ-DIRECT", "1.0", digest,
            "PPDPA Act section 33", "EVIDENCE/DIRECT", today, null, actor, "direct-method-v1");
        Assert.Equal(created.Version, replay.Version);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateDraftAsync(company.Id,
            "DIRECT", "Direct procurement", "Goods", "NationalOnly", 1,
            "PRAZ-DIRECT", "2.0", digest, "PPDPA Act section 33",
            "EVIDENCE/DIRECT-REV2", today, null, actor, "direct-method-v1"));
    }
}
