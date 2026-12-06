using ApexERP.Application.Services;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class ProcurementLifecycleIsolationIntegrationTests
{
    [PostgresFact]
    public async Task Procurement_lifecycle_rejects_foreign_tenant_ids_and_serialises_concurrent_publication_retries()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantA = new CustomerOrganisation { Name = "Procurement isolation tenant A" };
        var tenantB = new CustomerOrganisation { Name = "Procurement isolation tenant B" };
        var companyA = new Company
        {
            TenantId = tenantA.Id, Name = "Procurement isolation company A",
            BaseCurrency = "USD", FunctionalCurrency = "USD"
        };
        var companyB = new Company
        {
            TenantId = tenantB.Id, Name = "Procurement isolation company B",
            BaseCurrency = "USD", FunctionalCurrency = "USD"
        };
        var tenderBId = Guid.NewGuid();
        var winningVendorBId = Guid.NewGuid();
        var winningBidBId = Guid.NewGuid();
        var actorBId = Guid.NewGuid();
        var awardAtUtc = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
        var awardIdempotencyKey = $"tender-award-finalised:{winningBidBId:N}";
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.AddRange(tenantA, tenantB);
            seed.Companies.AddRange(companyA, companyB);
            await seed.SaveChangesAsync();
        }
        await using (var seedB = db.NewContext(companyB.Id, actorBId, tenantB.Id))
        {
            seedB.TenderNotices.Add(new TenderNotice
            {
                Id = tenderBId, CompanyId = companyB.Id, TenderNo = "TENANT-B-001",
                Title = "Tenant B confidential tender", SubmissionDeadline = awardAtUtc.AddDays(-1),
                Status = ApexERP.Domain.Common.TenderStatus.Awarded,
                AwardedVendorId = winningVendorBId, AwardJustification = "Approved"
            });
            await seedB.SaveChangesAsync();
        }

        await using (var awardContext = db.NewContext(companyB.Id, actorBId, tenantB.Id))
        {
            var awardLifecycle = new ProcurementLifecycleService(awardContext,
                new ZimbabweProcurementCalendarService(awardContext));
            await awardLifecycle.RecordTenderAwardFinalisedAsync(companyB.Id, tenderBId,
                winningBidBId, winningVendorBId, Guid.NewGuid(), "Approved highest-ranked bid",
                actorBId, occurredAtUtc: awardAtUtc);

            // A tender-award event alone is not a contract execution and cannot establish
            // a financial PO/commitment relationship.
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                awardLifecycle.ProposeContractPurchaseOrderLinkAsync(companyB.Id, tenderBId,
                    winningBidBId, Guid.NewGuid(), "AUTHORITY-LINK-APPROVAL",
                    actorBId, "contract-po-link-before-execution"));
        }

        await using var tenantAContext = db.NewContext(companyA.Id, Guid.NewGuid(), tenantA.Id);
        var tenantAService = new ProcurementLifecycleService(tenantAContext,
            new ZimbabweProcurementCalendarService(tenantAContext),
            utcNow: () => new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tenantAService.GetEventsAsync(companyA.Id, tenderBId));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tenantAService.GetProcurementFileRegisterAsync(companyA.Id, tenderBId));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tenantAService.IsProcurementFileDisposalPermittedAsync(companyA.Id, tenderBId, Guid.NewGuid()));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tenantAService.PlaceProcurementLegalHoldAsync(companyA.Id, tenderBId,
                "FOREIGN-HOLD", "Foreign tenant hold attempt", "FOREIGN-AUTHORITY", null,
                Guid.NewGuid(), "foreign-legal-hold"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tenantAService.GetAwardPublicationStatusAsync(companyA.Id, tenderBId));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tenantAService.ProposeContractPurchaseOrderLinkAsync(companyA.Id, tenderBId,
                Guid.NewGuid(), Guid.NewGuid(), "FOREIGN-LINK-AUTHORITY",
                Guid.NewGuid(), "foreign-contract-po-link"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tenantAService.RecordAwardPublicationAsync(companyA.Id, tenderBId,
                new DateTime(2026, 12, 2, 8, 0, 0, DateTimeKind.Utc), "Gazette",
                "FOREIGN-TENDER-AWARD", "FOREIGN-PUBLICATION-EVIDENCE",
                "dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd",
                null, true, new DateTime(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc),
                "FOREIGN-AUTHORITY-SUBMISSION", "FOREIGN-AUTHORITY-EVIDENCE",
                Guid.NewGuid(), "foreign-tender-publication-001"));

        var tenantAMonitor = await tenantAService.MonitorAwardPublicationDeadlinesAsync(
            companyA.Id, new DateTime(2027, 1, 3, 12, 0, 0, DateTimeKind.Utc));
        Assert.Equal(0, tenantAMonitor.Raised);
        Assert.Equal(0, tenantAMonitor.Overdue);
        Assert.Empty(await tenantAContext.ControlExceptions.ToListAsync());

        var publishedAt = new DateTime(2026, 12, 2, 8, 0, 0, DateTimeKind.Utc);
        var authorityCopyAt = new DateTime(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc);
        const string contentDigest = "cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc";
        await using var firstContext = db.NewContext(companyB.Id, actorBId, tenantB.Id);
        await using var secondContext = db.NewContext(companyB.Id, actorBId, tenantB.Id);
        var firstService = new ProcurementLifecycleService(firstContext,
            new ZimbabweProcurementCalendarService(firstContext),
            utcNow: () => new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc));
        var secondService = new ProcurementLifecycleService(secondContext,
            new ZimbabweProcurementCalendarService(secondContext),
            utcNow: () => new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc));

        async Task<ProcurementLifecycleEvent> Record(ProcurementLifecycleService service) =>
            await service.RecordAwardPublicationAsync(companyB.Id, tenderBId, publishedAt,
                "Gazette", "TENANT-B-AWARD-001", "TENANT-B-PUBLICATION-EVIDENCE",
                contentDigest, null, true, authorityCopyAt, "AUTHORITY-COPY-001",
                "AUTHORITY-COPY-TRANSMISSION-EVIDENCE", actorBId, "tenant-b-publication-001");

        var concurrent = await Task.WhenAll(Record(firstService), Record(secondService));
        Assert.Equal(concurrent[0].Id, concurrent[1].Id);

        await using var verify = db.NewContext(companyB.Id, actorBId, tenantB.Id);
        var events = await new ProcurementLifecycleService(verify,
            new ZimbabweProcurementCalendarService(verify)).GetEventsAsync(companyB.Id, tenderBId);
        Assert.Equal(2, events.Count);
        Assert.Equal("TenderAwardFinalised", events[0].EventType);
        Assert.Equal("ProcurementAwardPublicationRecorded", events[1].EventType);
    }
}
