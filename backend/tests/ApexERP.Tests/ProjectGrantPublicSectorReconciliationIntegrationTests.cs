using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class ProjectGrantPublicSectorReconciliationIntegrationTests
{
    [PostgresFact]
    public async Task Project_grant_and_public_sector_bridges_exclude_other_company_rows_and_expose_untagged_gl_adjustments()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantOne = Guid.NewGuid();
        var tenantTwo = Guid.NewGuid();
        var companyOne = Guid.NewGuid();
        var companyTwo = Guid.NewGuid();
        var periodOne = Guid.NewGuid();
        var periodTwo = Guid.NewGuid();
        var accountOne = Guid.NewGuid();
        var accountTwo = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var grantId = Guid.NewGuid();
        var donorId = Guid.NewGuid();
        var fundCentreId = Guid.NewGuid();
        var managerId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var taggedJournalId = Guid.NewGuid();
        var adjustmentJournalId = Guid.NewGuid();
        var foreignJournalId = Guid.NewGuid();
        var reversalJournalId = Guid.NewGuid();
        var draftJournalId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.AddRange(
                new CustomerOrganisation { Id = tenantOne, Name = "Reconciliation tenant one" },
                new CustomerOrganisation { Id = tenantTwo, Name = "Reconciliation tenant two" });
            seed.Companies.AddRange(
                new Company { Id = companyOne, TenantId = tenantOne, Name = "Reconciliation company one", BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true },
                new Company { Id = companyTwo, TenantId = tenantTwo, Name = "Reconciliation company two", BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true });
            seed.AccountingPeriods.AddRange(
                new AccountingPeriod { Id = periodOne, CompanyId = companyOne, Year = 2026, PeriodNo = 1, StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 1, 31) },
                new AccountingPeriod { Id = periodTwo, CompanyId = companyTwo, Year = 2026, PeriodNo = 1, StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 1, 31) });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = accountOne, CompanyId = companyOne, Code = "5100", Name = "Project and grant expenditure", Type = GlAccountType.Expense, Currency = "USD", IsActive = true },
                new GlAccount { Id = accountTwo, CompanyId = companyTwo, Code = "5100", Name = "Other tenant expenditure", Type = GlAccountType.Expense, Currency = "USD", IsActive = true });
            seed.Roles.Add(new Role { Id = roleId, CompanyId = companyOne, Name = "Project Manager", PermissionsJson = "[]" });
            seed.Users.Add(new User { Id = managerId, CompanyId = companyOne, RoleId = roleId, Email = "project.manager@example.test", PasswordHash = "test-hash", FirstName = "Project", LastName = "Manager", IsActive = true });
            seed.Customers.Add(new Customer { Id = donorId, CompanyId = companyOne, Code = "DONOR-01", Name = "Grant donor", Currency = "USD", IsActive = true });
            seed.Projects.Add(new Project
            {
                Id = projectId, CompanyId = companyOne, ProjectNo = "PRJ-01", Name = "Project one",
                ManagerId = managerId, StartDate = new DateTime(2026, 1, 1), Budget = 1000m,
                Status = ProjectStatus.Active
            });
            seed.Grants.Add(new Grant
            {
                Id = grantId, CompanyId = companyOne, GrantNo = "GR-01", Title = "Grant one",
                DonorCustomerId = donorId, AwardAmount = 1000m, Currency = "USD",
                StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 12, 31),
                IndirectCostRatePct = 0m, RestrictionsJson = "{}", EnforceRestriction = true,
                Status = GrantStatus.Active
            });
            seed.GrantBudgetLines.Add(new GrantBudgetLine
            {
                Id = Guid.NewGuid(), GrantId = grantId, GlAccountId = accountOne,
                PeriodYear = 2026, PeriodMonth = null, BudgetAmount = 1000m
            });
            seed.FundCentres.Add(new FundCentre
            {
                Id = fundCentreId, CompanyId = companyOne, Code = "VOTE-01", Name = "Vote one",
                Level = FundCentreLevel.Vote, FinancialYear = 2026, AppropriationAmount = 1000m
            });
            seed.JournalEntries.AddRange(
                new JournalEntry
                {
                    Id = taggedJournalId, CompanyId = companyOne, PeriodId = periodOne,
                    EntryNo = "TAGGED-001", EntryDate = new DateTime(2026, 1, 15),
                    Source = JournalSource.Manual, Status = JournalStatus.Posted
                },
                new JournalEntry
                {
                    Id = adjustmentJournalId, CompanyId = companyOne, PeriodId = periodOne,
                    EntryNo = "ADJUST-001", EntryDate = new DateTime(2026, 1, 20),
                    Source = JournalSource.Manual, Status = JournalStatus.Posted
                },
                new JournalEntry
                {
                    Id = reversalJournalId, CompanyId = companyOne, PeriodId = periodOne,
                    EntryNo = "REVERSAL-001", EntryDate = new DateTime(2026, 1, 25),
                    Source = JournalSource.Manual, Status = JournalStatus.Reversed
                },
                new JournalEntry
                {
                    Id = draftJournalId, CompanyId = companyOne, PeriodId = periodOne,
                    EntryNo = "DRAFT-001", EntryDate = new DateTime(2026, 1, 26),
                    Source = JournalSource.Manual, Status = JournalStatus.Draft
                },
                new JournalEntry
                {
                    Id = foreignJournalId, CompanyId = companyTwo, PeriodId = periodTwo,
                    EntryNo = "FOREIGN-001", EntryDate = new DateTime(2026, 1, 15),
                    Source = JournalSource.Manual, Status = JournalStatus.Posted
                });
            seed.JournalLines.AddRange(
                new JournalLine
                {
                    JournalEntryId = taggedJournalId, GlAccountId = accountOne,
                    Debit = 100m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 100m,
                    Narrative = "Tagged source expenditure", ProjectId = projectId,
                    GrantId = grantId, FundCentreId = fundCentreId
                },
                new JournalLine
                {
                    JournalEntryId = adjustmentJournalId, GlAccountId = accountOne,
                    Debit = 10m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 10m,
                    Narrative = "Unattributed manual adjustment"
                },
                new JournalLine
                {
                    JournalEntryId = reversalJournalId, GlAccountId = accountOne,
                    Credit = 20m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 20m,
                    Narrative = "Posted reversal movement", ProjectId = projectId,
                    GrantId = grantId, FundCentreId = fundCentreId
                },
                new JournalLine
                {
                    JournalEntryId = draftJournalId, GlAccountId = accountOne,
                    Debit = 50m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 50m,
                    Narrative = "Draft source movement", ProjectId = projectId,
                    GrantId = grantId, FundCentreId = fundCentreId
                },
                new JournalLine
                {
                    JournalEntryId = foreignJournalId, GlAccountId = accountTwo,
                    Debit = 900m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 900m,
                    Narrative = "Other tenant transaction", ProjectId = projectId,
                    GrantId = grantId, FundCentreId = fundCentreId
                });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyOne, tenantId: tenantOne);
        var audit = new AuditService(context);
        var settings = new SettingsService(context);
        var governance = new GovernanceService(context, audit, settings);
        var gl = new GlPostingService(context, audit, new JournalControlOptions());
        var service = new ReconciliationService(context, gl, governance, settings, audit);

        foreach (var area in new[] { "Project", "Grant", "PublicSector" })
        {
            var result = await service.RunAsync(companyOne, area, new DateTime(2026, 1, 31), Guid.NewGuid());
            Assert.Equal("Unreconciled", result.Status);
            Assert.Equal(80m, result.SubledgerTotal);
            Assert.Equal(90m, result.GlTotal);
            Assert.Equal(-10m, result.Difference);
            Assert.Contains("same-company", result.Explanation, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Unposted", result.Explanation, StringComparison.OrdinalIgnoreCase);
        }
    }
}
