using ApexERP.Application.Services;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Xunit;

namespace ApexERP.Tests;

public sealed class FinancialStatementSnapshotIntegrationTests
{
    [PostgresFact]
    public async Task Full_statement_snapshot_is_company_scoped_hash_verified_and_append_only()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var otherCompanyId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var from = new DateTime(2026, 1, 1);
        var to = new DateTime(2026, 12, 31);

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Report Snapshot Tenant" });
            seed.Companies.AddRange(
                new Company { Id = companyId, TenantId = tenantId, Name = "Snapshot Company", BaseCurrency = "USD", FunctionalCurrency = "USD" },
                new Company { Id = otherCompanyId, TenantId = tenantId, Name = "Other Snapshot Company", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            await seed.SaveChangesAsync();
        }

        const string reportJson = "{\"periodStart\":\"2026-01-01\",\"periodEnd\":\"2026-12-31\",\"statementPack\":{\"balanceSheet\":{\"totalAssets\":100}}}";
        string snapshotHash;
        string settingKey;
        await using (var companyContext = db.NewContext(companyId, tenantId: tenantId))
        {
            var service = new FinancialStatementSnapshotService(companyContext, new AuditService(companyContext));
            var created = await service.CreateAsync(companyId, actorId, from, to, reportJson);
            snapshotHash = created.SnapshotHash;
            settingKey = "reporting.financial-statement-snapshot.v1." + snapshotHash;

            Assert.Equal(64, snapshotHash.Length);
            Assert.Equal(reportJson, created.ReportJson);

            var retrieved = await service.GetAsync(companyId, snapshotHash);
            Assert.NotNull(retrieved);
            Assert.Equal(snapshotHash, retrieved!.SnapshotHash);
            Assert.Equal(reportJson, retrieved.ReportJson);

            var listed = await service.ListAsync(companyId);
            Assert.Single(listed);
            Assert.Equal(snapshotHash, listed[0].SnapshotHash);
        }

        await using (var otherContext = db.NewContext(otherCompanyId, tenantId: tenantId))
        {
            var otherService = new FinancialStatementSnapshotService(otherContext, new AuditService(otherContext));
            Assert.Null(await otherService.GetAsync(otherCompanyId, snapshotHash));
            Assert.Empty(await otherService.ListAsync(otherCompanyId));
        }

        await using (var companyContext = db.NewContext(companyId, tenantId: tenantId))
        {
            await Assert.ThrowsAsync<PostgresException>(() => companyContext.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE \"CompanySettings\" SET \"Value\" = 'tampered' WHERE \"CompanyId\" = {companyId} AND \"Key\" = {settingKey}"));
            await Assert.ThrowsAsync<PostgresException>(() => companyContext.Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM \"CompanySettings\" WHERE \"CompanyId\" = {companyId} AND \"Key\" = {settingKey}"));
            await Assert.ThrowsAsync<PostgresException>(() => companyContext.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE \"CompanySettings\" SET \"Key\" = 'reporting.user-preference' WHERE \"CompanyId\" = {companyId} AND \"Key\" = {settingKey}"));

            companyContext.CompanySettings.Add(new CompanySetting
            {
                CompanyId = companyId, Key = "reporting.user-preference", Value = "original"
            });
            await companyContext.SaveChangesAsync();
            var preference = await companyContext.CompanySettings.SingleAsync(x => x.Key == "reporting.user-preference");
            preference.Value = "updated";
            await companyContext.SaveChangesAsync();
            Assert.Equal("updated", preference.Value);
        }
    }

    [PostgresFact]
    public async Task Group_statement_snapshot_freezes_membership_is_root_scoped_and_append_only()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var rootId = Guid.NewGuid();
        var subsidiaryId = Guid.NewGuid();
        var otherCompanyId = Guid.NewGuid();
        var otherTenantId = Guid.NewGuid();
        var otherTenantCompanyId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var from = new DateTime(2026, 1, 1);
        var to = new DateTime(2026, 12, 31);
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.AddRange(
                new CustomerOrganisation { Id = tenantId, Name = "Group Snapshot Tenant" },
                new CustomerOrganisation { Id = otherTenantId, Name = "Separate Snapshot Tenant" });
            seed.Companies.AddRange(
                new Company { Id = rootId, TenantId = tenantId, Name = "Group Root", BaseCurrency = "USD", FunctionalCurrency = "USD" },
                new Company { Id = subsidiaryId, TenantId = tenantId, ParentCompanyId = rootId, Name = "Group Subsidiary", BaseCurrency = "EUR", FunctionalCurrency = "EUR" },
                new Company { Id = otherCompanyId, TenantId = tenantId, Name = "Other Group", BaseCurrency = "USD", FunctionalCurrency = "USD" },
                new Company { Id = otherTenantCompanyId, TenantId = otherTenantId, Name = "Other Tenant Group", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            await seed.SaveChangesAsync();
        }

        const string reportJson = "{\"statementOfFinancialPosition\":{\"totalAssets\":100},\"reconciliation\":{\"isComplete\":false}}";
        string hash;
        string key;
        await using (var rootContext = db.NewContext(rootId, tenantId: tenantId))
        {
            var service = new GroupFinancialStatementSnapshotService(rootContext, new AuditService(rootContext));
            var created = await service.CreateAsync(rootId, actorId, from, to,
                new[] { subsidiaryId, rootId, subsidiaryId }, reportJson);
            hash = created.SnapshotHash;
            key = "reporting.group-financial-statement-snapshot.v1." + hash;
            Assert.Equal(64, hash.Length);
            Assert.Equal(new[] { rootId, subsidiaryId }.OrderBy(x => x), created.GroupCompanyIds);
            Assert.Equal(reportJson, created.ReportJson);

            var retrieved = await service.GetAsync(rootId, hash);
            Assert.NotNull(retrieved);
            Assert.Equal(hash, retrieved!.SnapshotHash);
            Assert.Equal(created.GroupCompanyIds, retrieved.GroupCompanyIds);
            var listed = await service.ListAsync(rootId);
            Assert.Single(listed);
            Assert.Equal(hash, listed[0].SnapshotHash);
            await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateAsync(
                rootId, actorId, from, to, new[] { subsidiaryId }, reportJson));
        }

        // A later hierarchy change must not rewrite the historical member list in the sealed report.
        await using (var restructureContext = db.NewContext(null, tenantId: tenantId))
        {
            var subsidiary = await restructureContext.Companies.SingleAsync(x => x.Id == subsidiaryId);
            subsidiary.ParentCompanyId = null;
            await restructureContext.SaveChangesAsync();
        }
        await using (var reopenedContext = db.NewContext(rootId, tenantId: tenantId))
        {
            var reopenedService = new GroupFinancialStatementSnapshotService(reopenedContext, new AuditService(reopenedContext));
            var reopened = await reopenedService.GetAsync(rootId, hash);
            Assert.NotNull(reopened);
            Assert.Contains(subsidiaryId, reopened!.GroupCompanyIds);
            Assert.Equal(reportJson, reopened.ReportJson);
        }

        await using (var otherContext = db.NewContext(otherCompanyId, tenantId: tenantId))
        {
            var otherService = new GroupFinancialStatementSnapshotService(otherContext, new AuditService(otherContext));
            Assert.Null(await otherService.GetAsync(otherCompanyId, hash));
            Assert.Empty(await otherService.ListAsync(otherCompanyId));
        }
        await using (var otherTenantContext = db.NewContext(otherTenantCompanyId, tenantId: otherTenantId))
        {
            var otherTenantService = new GroupFinancialStatementSnapshotService(
                otherTenantContext, new AuditService(otherTenantContext));
            Assert.Null(await otherTenantService.GetAsync(otherTenantCompanyId, hash));
            Assert.Empty(await otherTenantService.ListAsync(otherTenantCompanyId));
        }

        await using (var rootContext = db.NewContext(rootId, tenantId: tenantId))
        {
            await Assert.ThrowsAsync<PostgresException>(() => rootContext.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE \"CompanySettings\" SET \"Value\" = 'tampered' WHERE \"CompanyId\" = {rootId} AND \"Key\" = {key}"));
            await Assert.ThrowsAsync<PostgresException>(() => rootContext.Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM \"CompanySettings\" WHERE \"CompanyId\" = {rootId} AND \"Key\" = {key}"));
        }
    }

    [PostgresFact]
    public async Task Snapshot_service_rejects_invalid_periods_and_non_json_payloads()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        await using (var seed = db.NewContext(companyId))
        {
            seed.Companies.Add(new Company { Id = companyId, Name = "Snapshot Validation", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId);
        var service = new FinancialStatementSnapshotService(context, new AuditService(context));
        var actorId = Guid.NewGuid();
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateAsync(
            companyId, actorId, new DateTime(2026, 12, 31), new DateTime(2026, 1, 1), "{}"));
        await Assert.ThrowsAnyAsync<System.Text.Json.JsonException>(() => service.CreateAsync(
            companyId, actorId, new DateTime(2026, 1, 1), new DateTime(2026, 12, 31), "{not-json"));
    }
}
