using ApexERP.Application.Services;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace ApexERP.Tests;

public sealed class ReportIssuanceIntegrationTests
{
    [PostgresFact]
    public async Task Company_report_issuance_enforces_maker_checker_order_and_immutable_evidence()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var otherCompanyId = Guid.NewGuid();
        var preparer = Guid.NewGuid();
        var reviewer = Guid.NewGuid();
        var approver = Guid.NewGuid();
        var publisher = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Issuance Tenant" });
            seed.Companies.AddRange(
                new Company { Id = companyId, TenantId = tenantId, Name = "Issuance Company", BaseCurrency = "USD", FunctionalCurrency = "USD" },
                new Company { Id = otherCompanyId, TenantId = tenantId, Name = "Other Issuance Company", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var audit = new AuditService(context);
        var companySnapshots = new FinancialStatementSnapshotService(context, audit);
        var groupSnapshots = new GroupFinancialStatementSnapshotService(context, audit);
        var issuance = new ReportIssuanceService(context, audit, companySnapshots, groupSnapshots);
        var snapshot = await companySnapshots.CreateAsync(companyId, preparer,
            new DateTime(2026, 1, 1), new DateTime(2026, 12, 31),
            """{"reconciliation":{"isReconciled":true},"reportingContext":{"accountingPolicyCoverage":{"coverageComplete":true}},"statementPack":{"totalAssets":100,"notes":{"financingLiabilityMovements":[],"propertyPlantEquipment":[],"supplierFinanceArrangements":[]}}}""");
        var prepared = await issuance.PrepareAsync(companyId, "company", snapshot.SnapshotHash, preparer);
        Assert.Equal("Prepared", prepared.Status);
        Assert.Equal(preparer, prepared.PreparedBy);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            issuance.ReviewAsync(companyId, "company", snapshot.SnapshotHash, preparer, "Self review is prohibited."));
        var reviewed = await issuance.ReviewAsync(companyId, "company", snapshot.SnapshotHash, reviewer, "Independent review completed.");
        Assert.Equal("Reviewed", reviewed.Status);
        Assert.Equal(reviewer, reviewed.ReviewedBy);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            issuance.ApproveAsync(companyId, "company", snapshot.SnapshotHash, reviewer, "Reviewer cannot approve."));
        var approved = await issuance.ApproveAsync(companyId, "company", snapshot.SnapshotHash, approver, "Approved after accounting review.");
        Assert.Equal("Approved", approved.Status);
        Assert.Equal(approver, approved.ApprovedBy);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            issuance.PublishAsync(companyId, "company", snapshot.SnapshotHash, approver, "Approver cannot publish."));
        var published = await issuance.PublishAsync(companyId, "company", snapshot.SnapshotHash, publisher, "Board authority reference BRD-2026-19");
        Assert.Equal("Published", published.Status);
        Assert.Equal(publisher, published.PublishedBy);
        Assert.Equal(new[] { "Prepared", "Reviewed", "Approved", "Published" }, published.Events.Select(x => x.Status));
        Assert.Equal(new[] { preparer, reviewer, approver, publisher }, published.Events.Select(x => x.ActorId));

        var reloaded = await issuance.GetAsync(companyId, "company", snapshot.SnapshotHash);
        Assert.Equal(published.Events.Select(x => x.EventHash), reloaded.Events.Select(x => x.EventHash));
        var eventKey = (await context.CompanySettings.AsNoTracking()
            .OrderBy(x => x.Key).FirstAsync(x => x.Key.StartsWith("reporting.statement-pack-issuance-event.v1.company."))).Key;
        await Assert.ThrowsAsync<PostgresException>(() => context.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE \"CompanySettings\" SET \"Value\" = 'tampered' WHERE \"CompanyId\" = {companyId} AND \"Key\" = {eventKey}"));
        await Assert.ThrowsAsync<PostgresException>(() => context.Database.ExecuteSqlInterpolatedAsync(
            $"DELETE FROM \"CompanySettings\" WHERE \"CompanyId\" = {companyId} AND \"Key\" = {eventKey}"));

        await using var otherContext = db.NewContext(otherCompanyId, tenantId: tenantId);
        var otherAudit = new AuditService(otherContext);
        var otherIssuance = new ReportIssuanceService(otherContext, otherAudit,
            new FinancialStatementSnapshotService(otherContext, otherAudit),
            new GroupFinancialStatementSnapshotService(otherContext, otherAudit));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            otherIssuance.GetAsync(otherCompanyId, "company", snapshot.SnapshotHash));
    }

    [PostgresFact]
    public async Task Group_report_cannot_be_approved_or_published_until_all_pack_limitations_are_cleared()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var rootId = Guid.NewGuid();
        var preparer = Guid.NewGuid();
        var reviewer = Guid.NewGuid();
        var approver = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Group Issuance Tenant" });
            seed.Companies.Add(new Company { Id = rootId, TenantId = tenantId, Name = "Group Issuance Root", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(rootId, tenantId: tenantId);
        var audit = new AuditService(context);
        var companySnapshots = new FinancialStatementSnapshotService(context, audit);
        var groupSnapshots = new GroupFinancialStatementSnapshotService(context, audit);
        var issuance = new ReportIssuanceService(context, audit, companySnapshots, groupSnapshots);
        var snapshot = await groupSnapshots.CreateAsync(rootId, preparer,
            new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), new[] { rootId },
            """{"reconciliation":{"isComplete":false,"isNumericallyReconciled":true},"completionLimitations":["Framework-specific notes remain incomplete"]}""");
        await issuance.PrepareAsync(rootId, "group", snapshot.SnapshotHash, preparer);
        await issuance.ReviewAsync(rootId, "group", snapshot.SnapshotHash, reviewer, "Review identified unresolved statutory note limitations.");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            issuance.ApproveAsync(rootId, "group", snapshot.SnapshotHash, approver, "Cannot approve an incomplete group pack."));
        var timeline = await issuance.GetAsync(rootId, "group", snapshot.SnapshotHash);
        Assert.Equal("Reviewed", timeline.Status);
        Assert.Null(timeline.ApprovedBy);
        Assert.Null(timeline.PublishedBy);
    }

    [PostgresFact]
    public async Task Group_report_cannot_be_approved_when_completion_limitations_remain_even_if_reconciliation_flags_are_true()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var rootId = Guid.NewGuid();
        var preparer = Guid.NewGuid();
        var reviewer = Guid.NewGuid();
        var approver = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Group Disclosure Gate Tenant" });
            seed.Companies.Add(new Company { Id = rootId, TenantId = tenantId, Name = "Group Disclosure Gate Root", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(rootId, tenantId: tenantId);
        var audit = new AuditService(context);
        var issuance = new ReportIssuanceService(context, audit,
            new FinancialStatementSnapshotService(context, audit),
            new GroupFinancialStatementSnapshotService(context, audit));
        var snapshots = new GroupFinancialStatementSnapshotService(context, audit);
        var snapshot = await snapshots.CreateAsync(rootId, preparer,
            new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), new[] { rootId },
            """{"reconciliation":{"isComplete":true,"isNumericallyReconciled":true},"completionLimitations":["Framework-specific disclosures have not been independently validated"],"reportingContext":{"accountingPolicyCoverage":{"coverageComplete":true}}}""");

        await issuance.PrepareAsync(rootId, "group", snapshot.SnapshotHash, preparer);
        await issuance.ReviewAsync(rootId, "group", snapshot.SnapshotHash, reviewer,
            "Review confirms disclosure limitations remain outstanding.");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            issuance.ApproveAsync(rootId, "group", snapshot.SnapshotHash, approver,
                "Approval is blocked while disclosure limitations remain."));
        var timeline = await issuance.GetAsync(rootId, "group", snapshot.SnapshotHash);
        Assert.Equal("Reviewed", timeline.Status);
        Assert.Null(timeline.ApprovedBy);
    }

    [PostgresFact]
    public async Task Group_report_issuance_requires_four_distinct_authenticated_actors_and_persists_the_full_lifecycle()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var rootId = Guid.NewGuid();
        var preparer = Guid.NewGuid();
        var reviewer = Guid.NewGuid();
        var approver = Guid.NewGuid();
        var publisher = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Group Lifecycle Tenant" });
            seed.Companies.Add(new Company
            {
                Id = rootId, TenantId = tenantId, Name = "Group Lifecycle Root",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(rootId, tenantId: tenantId);
        var audit = new AuditService(context);
        var issuance = new ReportIssuanceService(context, audit,
            new FinancialStatementSnapshotService(context, audit),
            new GroupFinancialStatementSnapshotService(context, audit));
        var snapshots = new GroupFinancialStatementSnapshotService(context, audit);
        var missingPolicySnapshot = await snapshots.CreateAsync(rootId, preparer,
            new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), new[] { rootId },
            """{"reconciliation":{"isComplete":true,"isNumericallyReconciled":true},"completionLimitations":[],"reportingContext":{"accountingPolicyCoverage":{"coverageComplete":true}}}""");
        await issuance.PrepareAsync(rootId, "group", missingPolicySnapshot.SnapshotHash, preparer);
        await issuance.ReviewAsync(rootId, "group", missingPolicySnapshot.SnapshotHash, reviewer,
            "Review the pack without group policy evidence.");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            issuance.ApproveAsync(rootId, "group", missingPolicySnapshot.SnapshotHash, approver,
                "Group policy alignment evidence is missing."));

        var snapshot = await snapshots.CreateAsync(rootId, preparer,
            new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), new[] { rootId },
            """{"reconciliation":{"isComplete":true,"isNumericallyReconciled":true},"completionLimitations":[],"accountingPolicyConsistency":{"policyConfigurationComplete":true,"policiesConsistent":true}}""");

        var prepared = await issuance.PrepareAsync(rootId, "group", snapshot.SnapshotHash, preparer);
        Assert.Equal("Prepared", prepared.Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            issuance.ReviewAsync(rootId, "group", snapshot.SnapshotHash, preparer, "Preparer self-review is prohibited."));
        var reviewed = await issuance.ReviewAsync(rootId, "group", snapshot.SnapshotHash, reviewer,
            "Independent group accounting review completed.");
        Assert.Equal("Reviewed", reviewed.Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            issuance.ApproveAsync(rootId, "group", snapshot.SnapshotHash, reviewer, "Reviewer cannot approve."));
        var approved = await issuance.ApproveAsync(rootId, "group", snapshot.SnapshotHash, approver,
            "Group report approved by the authorised approver.");
        Assert.Equal("Approved", approved.Status);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            issuance.PublishAsync(rootId, "group", snapshot.SnapshotHash, approver, "Approver cannot publish."));
        var published = await issuance.PublishAsync(rootId, "group", snapshot.SnapshotHash, publisher,
            "Board authority reference GRP-2026-01");

        Assert.Equal("Published", published.Status);
        Assert.Equal(new[] { "Prepared", "Reviewed", "Approved", "Published" },
            published.Events.Select(x => x.Status));
        Assert.Equal(new[] { preparer, reviewer, approver, publisher },
            published.Events.Select(x => x.ActorId));
        var reopened = await issuance.GetAsync(rootId, "group", snapshot.SnapshotHash);
        Assert.Equal(published.Events.Select(x => x.EventHash), reopened.Events.Select(x => x.EventHash));
    }


    [PostgresFact]
    public async Task Snapshot_lookup_rejects_payload_stored_under_a_different_hash()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Snapshot key tenant" });
            seed.Companies.Add(new Company { Id = companyId, TenantId = tenantId, Name = "Snapshot key company", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var audit = new AuditService(context);
        var company = new FinancialStatementSnapshotService(context, audit);
        var group = new GroupFinancialStatementSnapshotService(context, audit);
        var start = new DateTime(2026, 1, 1);
        var end = new DateTime(2026, 12, 31);
        var companySnapshot = await company.CreateAsync(companyId, actorId, start, end, """{"value":1}""");
        var groupSnapshot = await group.CreateAsync(companyId, actorId, start, end, new[] { companyId }, """{"value":2}""");
        var companyWrongHash = new string(companySnapshot.SnapshotHash[0] == '0' ? '1' : '0', 64);
        var groupWrongHash = new string(groupSnapshot.SnapshotHash[0] == '0' ? '1' : '0', 64);
        var jsonOptions = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
        context.CompanySettings.AddRange(
            new CompanySetting { CompanyId = companyId, Key = "reporting.financial-statement-snapshot.v1." + companyWrongHash, Value = System.Text.Json.JsonSerializer.Serialize(companySnapshot, jsonOptions) },
            new CompanySetting { CompanyId = companyId, Key = "reporting.group-financial-statement-snapshot.v1." + groupWrongHash, Value = System.Text.Json.JsonSerializer.Serialize(groupSnapshot, jsonOptions) });
        await context.SaveChangesAsync();
        Assert.NotNull(await company.GetAsync(companyId, companySnapshot.SnapshotHash));
        Assert.NotNull(await group.GetAsync(companyId, groupSnapshot.SnapshotHash));
        await Assert.ThrowsAsync<InvalidOperationException>(() => company.GetAsync(companyId, companyWrongHash));
        await Assert.ThrowsAsync<InvalidOperationException>(() => group.GetAsync(companyId, groupWrongHash));
    }

    [PostgresFact]
    public async Task Group_report_can_be_approved_with_explicitly_approved_cross_framework_differences_but_not_ungoverned_differences()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var rootId = Guid.NewGuid();
        var preparer = Guid.NewGuid();
        var reviewer = Guid.NewGuid();
        var approver = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
                { Id = tenantId, Name = "Cross-framework issuance tenant" });
            seed.Companies.Add(new Company { Id = rootId, TenantId = tenantId,
                Name = "Cross-framework issuance root", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            await seed.SaveChangesAsync();
        }
        await using var context = db.NewContext(rootId, tenantId: tenantId);
        var audit = new AuditService(context);
        var snapshots = new GroupFinancialStatementSnapshotService(context, audit);
        var issuance = new ReportIssuanceService(context, audit,
            new FinancialStatementSnapshotService(context, audit), snapshots);

        var ungoverned = await snapshots.CreateAsync(rootId, preparer,
            new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), new[] { rootId },
            """{"reconciliation":{"isComplete":true,"isNumericallyReconciled":true},"completionLimitations":[],"accountingPolicyConsistency":{"policyConfigurationComplete":true,"policiesConsistent":false,"ungovernedDifferenceTopics":["revenue"]}}""");
        await issuance.PrepareAsync(rootId, "group", ungoverned.SnapshotHash, preparer);
        await issuance.ReviewAsync(rootId, "group", ungoverned.SnapshotHash, reviewer,
            "The shared revenue policy difference has no approved group assessment.");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            issuance.ApproveAsync(rootId, "group", ungoverned.SnapshotHash, approver,
                "Cannot approve an ungoverned group policy difference."));

        var governed = await snapshots.CreateAsync(rootId, preparer,
            new DateTime(2027, 1, 1), new DateTime(2027, 12, 31), new[] { rootId },
            """{"reconciliation":{"isComplete":true,"isNumericallyReconciled":true},"completionLimitations":[],"accountingPolicyConsistency":{"policyConfigurationComplete":true,"policiesConsistent":false,"ungovernedDifferenceTopics":[],"differenceCases":[{"status":"Approved","topicCode":"revenue"}]}}""");
        await issuance.PrepareAsync(rootId, "group", governed.SnapshotHash, preparer);
        await issuance.ReviewAsync(rootId, "group", governed.SnapshotHash, reviewer,
            "The revenue policy difference has a documented approved group assessment.");
        var approved = await issuance.ApproveAsync(rootId, "group", governed.SnapshotHash, approver,
            "Approve subject to the recorded group policy assessment.");
        Assert.Equal("Approved", approved.Status);
    }

}
