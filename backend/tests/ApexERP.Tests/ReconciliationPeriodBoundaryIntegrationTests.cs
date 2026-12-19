using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Xunit;

namespace ApexERP.Tests;

public sealed class ReconciliationPeriodBoundaryIntegrationTests
{
    [PostgresFact]
    public async Task GL_reconciliation_balance_includes_every_transaction_on_the_as_of_date_but_excludes_the_next_day()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var accountId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Reconciliation Date Tenant" });
            seed.Companies.Add(new Company { Id = companyId, TenantId = tenantId, Name = "Reconciliation Date Company", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.GlAccounts.Add(new GlAccount { Id = accountId, CompanyId = companyId, Code = "1100", Name = "Receivables Control", Type = GlAccountType.Asset });
            var onDate = new JournalEntry
            {
                CompanyId = companyId, PeriodId = periodId, EntryNo = "RECON-END-001",
                EntryDate = new DateTime(2026, 1, 31, 18, 45, 0, DateTimeKind.Utc),
                Source = JournalSource.Manual, Status = JournalStatus.Posted
            };
            var nextDay = new JournalEntry
            {
                CompanyId = companyId, PeriodId = periodId, EntryNo = "RECON-NEXT-001",
                EntryDate = new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc),
                Source = JournalSource.Manual, Status = JournalStatus.Posted
            };
            seed.JournalEntries.AddRange(onDate, nextDay);
            seed.JournalLines.AddRange(
                new JournalLine { JournalEntryId = onDate.Id, GlAccountId = accountId, Debit = 50m, BaseDebit = 50m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = nextDay.Id, GlAccountId = accountId, Debit = 20m, BaseDebit = 20m, Currency = "USD", ExchangeRate = 1m });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var audit = new AuditService(context);
        var settings = new SettingsService(context);
        var governance = new GovernanceService(context, audit, settings);
        var gl = new GlPostingService(context, audit, new JournalControlOptions());
        var service = new ReconciliationService(context, gl, governance, settings, audit);

        var balance = await service.GlDebitBalanceAsync(companyId, new[] { accountId }, new DateTime(2026, 1, 31));
        Assert.Equal(50m, balance);
    }
}
