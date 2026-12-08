using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests
{
    public class EvidenceIsolationIntegrationTests
    {
        [PostgresFact]
        public async Task Evidence_download_and_attachment_are_confined_to_the_authenticated_company()
        {
            await using var db = await TestDb.CreateAsync();
            var tenantA = new CustomerOrganisation { Name = "Evidence tenant A" };
            var tenantB = new CustomerOrganisation { Name = "Evidence tenant B" };
            var companyA = new Company
            {
                TenantId = tenantA.Id, Name = "Evidence Company A",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            };
            var companyB = new Company
            {
                TenantId = tenantB.Id, Name = "Evidence Company B",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            };
            var journalId = Guid.NewGuid();
            var userId = Guid.NewGuid();
            var periodId = Guid.NewGuid();

            await using (var seed = db.NewContext(null))
            {
                seed.CustomerOrganisations.AddRange(tenantA, tenantB);
                seed.Companies.AddRange(companyA, companyB);
                await seed.SaveChangesAsync();
            }
            await using (var seedA = db.NewContext(companyA.Id, userId, tenantA.Id))
            {
                seedA.AccountingPeriods.Add(new AccountingPeriod
                {
                    Id = periodId, CompanyId = companyA.Id, Year = 2026, PeriodNo = 10,
                    StartDate = new DateTime(2026, 10, 1), EndDate = new DateTime(2026, 10, 31)
                });
                seedA.JournalEntries.Add(new JournalEntry
                {
                    Id = journalId, CompanyId = companyA.Id, PeriodId = periodId,
                    EntryNo = "EVIDENCE-001", EntryDate = new DateTime(2026, 10, 15),
                    Source = JournalSource.Manual, Status = JournalStatus.Draft
                });
                await seedA.SaveChangesAsync();
            }

            var payload = System.Text.Encoding.UTF8.GetBytes("company A confidential evidence");
            Guid evidenceId;
            await using (var companyContext = db.NewContext(companyA.Id, userId, tenantA.Id))
            {
                var evidence = new EvidenceService(companyContext, new AuditService(companyContext));
                var attached = await evidence.AttachAsync(companyA.Id, nameof(JournalEntry), journalId,
                    "support.txt", "text/plain", payload, "Company A evidence", userId);
                evidenceId = attached.Id;

                var (downloaded, integrityOk) = await evidence.DownloadAsync(companyA.Id, evidenceId, userId);
                Assert.True(integrityOk);
                Assert.Equal(payload, downloaded.Content);
                Assert.Single(await evidence.ListAsync(companyA.Id, nameof(JournalEntry), journalId));
            }

            await using (var otherCompanyContext = db.NewContext(companyB.Id, userId, tenantB.Id))
            {
                var evidence = new EvidenceService(otherCompanyContext, new AuditService(otherCompanyContext));
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    evidence.AttachAsync(companyB.Id, nameof(JournalEntry), journalId, "stolen.txt",
                        "text/plain", payload, null, userId));
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    evidence.DownloadAsync(companyB.Id, evidenceId, userId));
                Assert.Empty(await evidence.ListAsync(companyB.Id, nameof(JournalEntry), journalId));
            }

            await using (var mismatchedContext = db.NewContext(companyB.Id, userId, tenantB.Id))
            {
                var evidence = new EvidenceService(mismatchedContext, new AuditService(mismatchedContext));
                await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                    evidence.DownloadAsync(companyA.Id, evidenceId, userId));
            }
        }
    }
}
