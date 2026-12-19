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
                new JournalLine { JournalEntryId = ownJournal.Id, GlAccountId = accountId, CostCentreId = costCentreId, Credit = 100m, BaseCredit = 100m, Currency = "USD", ExchangeRate = 1m },
                // A corrupted cross-company account reference must not enter the selected company's analytics.
                new JournalLine { JournalEntryId = ownJournal.Id, GlAccountId = otherAccountId, CostCentreId = costCentreId, Credit = 700m, BaseCredit = 700m, Currency = "USD", ExchangeRate = 1m },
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
        var branchResult = await service.GetAsync(companyId, "branch", branchId, periodStart, periodEnd);
        Assert.Equal("branch", branchResult.DimensionType);
        Assert.Equal(100m, branchResult.TotalCredit);
        Assert.Equal(-100m, branchResult.TotalNet);
        Assert.Single(branchResult.Rows);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetAsync(companyId, "branch", otherBranchId, periodStart, periodEnd));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetAsync(companyId, "segment", otherSegmentId, periodStart, periodEnd));
    }
}
