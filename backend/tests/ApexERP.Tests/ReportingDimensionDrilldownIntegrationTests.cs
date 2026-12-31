using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Xunit;

namespace ApexERP.Tests;

public sealed class ReportingDimensionDrilldownIntegrationTests
{
    [PostgresFact]
    public async Task Segment_drilldown_returns_only_company_scoped_posted_lines_with_inclusive_end_date()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var otherCompanyId = Guid.NewGuid();
        var segmentId = Guid.NewGuid();
        var otherSegmentId = Guid.NewGuid();
        var branchId = Guid.NewGuid();
        var otherBranchId = Guid.NewGuid();
        var costCentreId = Guid.NewGuid();
        var otherCostCentreId = Guid.NewGuid();
        var donorId = Guid.NewGuid();
        var otherDonorId = Guid.NewGuid();
        var grantId = Guid.NewGuid();
        var otherGrantId = Guid.NewGuid();
        var fundCentreId = Guid.NewGuid();
        var otherFundCentreId = Guid.NewGuid();
        var accountId = Guid.NewGuid();
        var otherAccountId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var periodStart = new DateTime(2026, 1, 1);
        var periodEnd = new DateTime(2026, 1, 31);

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Dimension Tenant" });
            seed.Companies.AddRange(
                new Company { Id = companyId, TenantId = tenantId, Name = "Dimension Company", BaseCurrency = "USD", FunctionalCurrency = "USD" },
                new Company { Id = otherCompanyId, TenantId = tenantId, Name = "Other Dimension Company", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.Segments.AddRange(
                new Segment { Id = segmentId, CompanyId = companyId, Code = "SEG-A", Name = "Segment A" },
                new Segment { Id = otherSegmentId, CompanyId = otherCompanyId, Code = "SEG-B", Name = "Segment B" });
            seed.OrganisationalBranches.AddRange(
                new OrganisationalBranch { Id = branchId, CompanyId = companyId, Code = "BR-A", Name = "Branch A" },
                new OrganisationalBranch { Id = otherBranchId, CompanyId = otherCompanyId, Code = "BR-B", Name = "Branch B" });
            seed.CostCentres.AddRange(
                new CostCentre { Id = costCentreId, CompanyId = companyId, Code = "CC-A", Name = "Cost Centre A", SegmentId = segmentId, BranchId = branchId },
                new CostCentre { Id = otherCostCentreId, CompanyId = otherCompanyId, Code = "CC-B", Name = "Cost Centre B", SegmentId = otherSegmentId, BranchId = otherBranchId });
            seed.Customers.AddRange(
                new Customer { Id = donorId, CompanyId = companyId, Code = "DONOR-A", Name = "Donor A", Currency = "USD", IsActive = true },
                new Customer { Id = otherDonorId, CompanyId = otherCompanyId, Code = "DONOR-B", Name = "Donor B", Currency = "USD", IsActive = true });
            seed.Grants.AddRange(
                new Grant { Id = grantId, CompanyId = companyId, GrantNo = "GR-A", Title = "Grant A", DonorCustomerId = donorId, AwardAmount = 1000m, Currency = "USD", StartDate = periodStart, EndDate = periodEnd, IndirectCostRatePct = 0m, RestrictionsJson = "{}", EnforceRestriction = true, Status = GrantStatus.Active },
                new Grant { Id = otherGrantId, CompanyId = otherCompanyId, GrantNo = "GR-B", Title = "Grant B", DonorCustomerId = otherDonorId, AwardAmount = 1000m, Currency = "USD", StartDate = periodStart, EndDate = periodEnd, IndirectCostRatePct = 0m, RestrictionsJson = "{}", EnforceRestriction = true, Status = GrantStatus.Active });
            seed.FundCentres.AddRange(
                new FundCentre { Id = fundCentreId, CompanyId = companyId, Code = "VOTE-A", Name = "Vote A", Level = FundCentreLevel.Vote, FinancialYear = 2026, AppropriationAmount = 1000m },
                new FundCentre { Id = otherFundCentreId, CompanyId = otherCompanyId, Code = "VOTE-B", Name = "Vote B", Level = FundCentreLevel.Vote, FinancialYear = 2026, AppropriationAmount = 1000m });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = accountId, CompanyId = companyId, Code = "4000", Name = "Sales", Type = GlAccountType.Income, Currency = "USD" },
                new GlAccount { Id = otherAccountId, CompanyId = otherCompanyId, Code = "4000", Name = "Other Sales", Type = GlAccountType.Income, Currency = "USD" });
            var ownJournal = new JournalEntry
            {
                CompanyId = companyId, EntryNo = "DIM-A-001", EntryDate = new DateTime(2026, 1, 31, 18, 30, 0, DateTimeKind.Utc),
                PeriodId = periodId, Source = JournalSource.Manual, Status = JournalStatus.Posted
            };
            var otherJournal = new JournalEntry
            {
                CompanyId = otherCompanyId, EntryNo = "DIM-B-001", EntryDate = new DateTime(2026, 1, 31, 19, 0, 0, DateTimeKind.Utc),
                PeriodId = periodId, Source = JournalSource.Manual, Status = JournalStatus.Posted
            };
            var yearEndJournal = new JournalEntry
            {
                CompanyId = companyId, EntryNo = "DIM-A-YE", EntryDate = new DateTime(2026, 1, 31, 20, 0, 0, DateTimeKind.Utc),
                PeriodId = periodId, Source = JournalSource.YearEnd, Status = JournalStatus.Posted
            };
            seed.JournalEntries.AddRange(ownJournal, otherJournal, yearEndJournal);
            seed.JournalLines.AddRange(
                new JournalLine { JournalEntryId = ownJournal.Id, GlAccountId = accountId, CostCentreId = costCentreId, GrantId = grantId, FundCentreId = fundCentreId, Credit = 100m, BaseCredit = 100m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = otherJournal.Id, GlAccountId = otherAccountId, CostCentreId = otherCostCentreId, Credit = 900m, BaseCredit = 900m, Currency = "USD", ExchangeRate = 1m },
                // Closing transfers are excluded from operating dimension analytics.
                new JournalLine { JournalEntryId = yearEndJournal.Id, GlAccountId = accountId, CostCentreId = costCentreId, Credit = 300m, BaseCredit = 300m, Currency = "USD", ExchangeRate = 1m });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var service = new ReportingDimensionDrilldownService(context);
        var result = await service.GetAsync(companyId, "segment", segmentId, periodStart, periodEnd);
        Assert.Equal(companyId, result.CompanyId);
        Assert.Equal("segment", result.DimensionType);
        Assert.Equal("USD", result.FunctionalCurrency);
        Assert.Equal(0m, result.TotalDebit);
        Assert.Equal(100m, result.TotalCredit);
        Assert.Equal(-100m, result.TotalNet);
        var row = Assert.Single(result.Rows);
        Assert.Equal(new DateTime(2026, 1, 1), row.Month);
        Assert.Equal("4000", row.AccountCode);
        Assert.Equal(1, row.JournalCount);
        Assert.Equal(1, row.LineCount);
        Assert.Single(row.SourceJournalIds);
        Assert.Single(row.SourceJournalIds);
        var branchResult = await service.GetAsync(companyId, "branch", branchId, periodStart, periodEnd);
        Assert.Equal("branch", branchResult.DimensionType);
        Assert.Equal(100m, branchResult.TotalCredit);
        Assert.Equal(-100m, branchResult.TotalNet);
        Assert.Single(branchResult.Rows);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetAsync(companyId, "branch", otherBranchId, periodStart, periodEnd));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetAsync(companyId, "segment", otherSegmentId, periodStart, periodEnd));
        var costCentreResult = await service.GetAsync(companyId, "cost-centre", costCentreId, periodStart, periodEnd);
        Assert.Equal(100m, costCentreResult.TotalCredit);
        var fundCentreResult = await service.GetAsync(companyId, "fund-centre", fundCentreId, periodStart, periodEnd);
        Assert.Equal(100m, fundCentreResult.TotalCredit);
        var grantResult = await service.GetAsync(companyId, "grant", grantId, periodStart, periodEnd);
        Assert.Equal(100m, grantResult.TotalCredit);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetAsync(companyId, "fund-centre", otherFundCentreId, periodStart, periodEnd));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetAsync(companyId, "grant", otherGrantId, periodStart, periodEnd));
    }

    [PostgresFact]
    public async Task Project_drilldown_uses_direct_project_tags_and_rejects_cross_company_projects()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var otherCompanyId = Guid.NewGuid();
        var projectId = Guid.NewGuid();
        var otherProjectId = Guid.NewGuid();
        var managerId = Guid.NewGuid();
        var otherManagerId = Guid.NewGuid();
        var roleId = Guid.NewGuid();
        var otherRoleId = Guid.NewGuid();
        var accountId = Guid.NewGuid();
        var otherAccountId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var start = new DateTime(2026, 3, 1);
        var end = new DateTime(2026, 3, 31);

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Project analytics tenant" });
            seed.Companies.AddRange(
                new Company { Id = companyId, TenantId = tenantId, Name = "Project analytics company", BaseCurrency = "USD", FunctionalCurrency = "USD" },
                new Company { Id = otherCompanyId, TenantId = tenantId, Name = "Other project company", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.Roles.AddRange(
                new Role { Id = roleId, CompanyId = companyId, Name = "Project Manager" },
                new Role { Id = otherRoleId, CompanyId = otherCompanyId, Name = "Other Project Manager" });
            seed.Users.AddRange(
                new User { Id = managerId, CompanyId = companyId, Email = "project-manager@example.test", PasswordHash = "test-hash", RoleId = roleId, FirstName = "Project", LastName = "Manager" },
                new User { Id = otherManagerId, CompanyId = otherCompanyId, Email = "other-project-manager@example.test", PasswordHash = "test-hash", RoleId = otherRoleId, FirstName = "Other", LastName = "Manager" });
            seed.Projects.AddRange(
                new Project { Id = projectId, CompanyId = companyId, ProjectNo = "PRJ-AN-01", Name = "Directly attributed project", ManagerId = managerId, StartDate = start, Budget = 1000m },
                new Project { Id = otherProjectId, CompanyId = otherCompanyId, ProjectNo = "PRJ-AN-02", Name = "Other-company project", ManagerId = otherManagerId, StartDate = start, Budget = 1000m });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = accountId, CompanyId = companyId, Code = "5100", Name = "Project labour", Type = GlAccountType.Expense, Currency = "USD" },
                new GlAccount { Id = otherAccountId, CompanyId = otherCompanyId, Code = "5100", Name = "Other project labour", Type = GlAccountType.Expense, Currency = "USD" });
            var direct = new JournalEntry { CompanyId = companyId, EntryNo = "PRJ-DIRECT", EntryDate = new DateTime(2026, 3, 31), PeriodId = periodId, Source = JournalSource.Manual, Status = JournalStatus.Posted };
            var untagged = new JournalEntry { CompanyId = companyId, EntryNo = "PRJ-UNTAGGED", EntryDate = new DateTime(2026, 3, 31), PeriodId = periodId, Source = JournalSource.Manual, Status = JournalStatus.Posted };
            var foreign = new JournalEntry { CompanyId = otherCompanyId, EntryNo = "PRJ-OTHER", EntryDate = new DateTime(2026, 3, 31), PeriodId = periodId, Source = JournalSource.Manual, Status = JournalStatus.Posted };
            seed.JournalEntries.AddRange(direct, untagged, foreign);
            seed.JournalLines.AddRange(
                new JournalLine { JournalEntryId = direct.Id, GlAccountId = accountId, ProjectId = projectId, Debit = 120m, BaseDebit = 120m, Currency = "USD", ExchangeRate = 1m },
                // Shared or untagged cost-centre activity is not inferred into project results.
                new JournalLine { JournalEntryId = untagged.Id, GlAccountId = accountId, Debit = 300m, BaseDebit = 300m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = foreign.Id, GlAccountId = otherAccountId, ProjectId = otherProjectId, Debit = 900m, BaseDebit = 900m, Currency = "USD", ExchangeRate = 1m });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var service = new ReportingDimensionDrilldownService(context);
        var result = await service.GetAsync(companyId, "project", projectId, start, end);
        Assert.Equal("project", result.DimensionType);
        Assert.Equal(120m, result.TotalDebit);
        Assert.Equal(0m, result.TotalCredit);
        Assert.Equal(120m, result.TotalNet);
        var row = Assert.Single(result.Rows);
        Assert.Equal("5100", row.AccountCode);
        Assert.Equal(1, row.JournalCount);
        Assert.Equal(1, row.LineCount);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetAsync(companyId, "project", otherProjectId, start, end));
    }

    [PostgresFact]
    public async Task Dimensional_drilldown_fails_closed_on_foreign_company_gl_account_references()
    {
        await using var db = await TestDb.CreateAsync();
        var companyA = Guid.NewGuid();
        var companyB = Guid.NewGuid();
        var segmentId = Guid.NewGuid();
        var accountA = Guid.NewGuid();
        var accountB = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.Companies.AddRange(
                new Company { Id = companyA, Name = "Drilldown owner A", BaseCurrency = "USD", FunctionalCurrency = "USD" },
                new Company { Id = companyB, Name = "Drilldown owner B", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.Segments.Add(new Segment { Id = segmentId, CompanyId = companyA, Code = "SEG-A", Name = "Segment A" });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = accountA, CompanyId = companyA, Code = "1000", Name = "Cash A", Type = GlAccountType.Asset, Currency = "USD" },
                new GlAccount { Id = accountB, CompanyId = companyB, Code = "4000", Name = "Revenue B", Type = GlAccountType.Income, Currency = "USD" });
            var journal = new JournalEntry { CompanyId = companyA, PeriodId = periodId, EntryNo = "DRILLDOWN-FOREIGN-GL",
                EntryDate = new DateTime(2026, 6, 30), Source = JournalSource.Manual, Status = JournalStatus.Posted };
            seed.JournalEntries.Add(journal);
            seed.JournalLines.AddRange(
                new JournalLine { JournalEntryId = journal.Id, GlAccountId = accountA, Debit = 50m, BaseDebit = 50m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = journal.Id, GlAccountId = accountB, Credit = 50m, BaseCredit = 50m, Currency = "USD", ExchangeRate = 1m });
            await seed.SaveChangesAsync();
        }
        await using var context = db.NewContext(companyA);
        var service = new ReportingDimensionDrilldownService(context);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetAsync(companyA, "segment", segmentId, new DateTime(2026, 6, 1), new DateTime(2026, 6, 30)));
    }

}
