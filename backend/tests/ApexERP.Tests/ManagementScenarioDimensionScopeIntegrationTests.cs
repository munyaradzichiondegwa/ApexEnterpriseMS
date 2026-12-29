using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Xunit;

namespace ApexERP.Tests;

public sealed class ManagementScenarioDimensionScopeIntegrationTests
{
    [PostgresFact]
    public async Task Scenario_actuals_and_account_breakdowns_respect_branch_and_segment_scope_and_reject_foreign_dimensions()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var branchId = Guid.NewGuid();
        var otherBranchId = Guid.NewGuid();
        var segmentId = Guid.NewGuid();
        var costCentreId = Guid.NewGuid();
        var otherCostCentreId = Guid.NewGuid();
        var revenueId = Guid.NewGuid();
        var expenseId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var asOf = DateTime.UtcNow.Date;
        var periodStart = new DateTime(asOf.Year, asOf.Month, 1).AddMonths(-2);

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Management dimension tenant" });
            seed.Companies.Add(new Company { Id = companyId, TenantId = tenantId, Name = "Management entity", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.OrganisationalBranches.AddRange(
                new OrganisationalBranch { Id = branchId, CompanyId = companyId, Code = "HQ", Name = "Head Office" },
                new OrganisationalBranch { Id = otherBranchId, CompanyId = companyId, Code = "NORTH", Name = "North Branch" });
            seed.Segments.Add(new Segment { Id = segmentId, CompanyId = companyId, Code = "SERVICES", Name = "Services" });
            seed.CostCentres.AddRange(
                new CostCentre { Id = costCentreId, CompanyId = companyId, Code = "HQ-OPS", Name = "Head Office Operations", BranchId = branchId, SegmentId = segmentId, IsActive = true },
                new CostCentre { Id = otherCostCentreId, CompanyId = companyId, Code = "NORTH-OPS", Name = "North Operations", BranchId = otherBranchId, SegmentId = segmentId, IsActive = true });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = revenueId, CompanyId = companyId, Code = "4000", Name = "Service revenue", Type = GlAccountType.Income, Currency = "USD" },
                new GlAccount { Id = expenseId, CompanyId = companyId, Code = "5000", Name = "Operating expense", Type = GlAccountType.Expense, Currency = "USD" });
            seed.AccountingPeriods.Add(new AccountingPeriod { Id = periodId, CompanyId = companyId, Year = asOf.Year, PeriodNo = 1, StartDate = periodStart, EndDate = asOf, Status = PeriodStatus.Open });
            var journal = new JournalEntry { CompanyId = companyId, PeriodId = periodId, EntryNo = "DIM-HQ", EntryDate = asOf, Source = JournalSource.Manual, Status = JournalStatus.Posted };
            var otherJournal = new JournalEntry { CompanyId = companyId, PeriodId = periodId, EntryNo = "DIM-NORTH", EntryDate = asOf, Source = JournalSource.Manual, Status = JournalStatus.Posted };
            seed.JournalEntries.AddRange(journal, otherJournal);
            seed.JournalLines.AddRange(
                new JournalLine { JournalEntryId = journal.Id, GlAccountId = revenueId, CostCentreId = costCentreId, Credit = 1000m, BaseCredit = 1000m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = journal.Id, GlAccountId = expenseId, CostCentreId = costCentreId, Debit = 400m, BaseDebit = 400m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = otherJournal.Id, GlAccountId = revenueId, CostCentreId = otherCostCentreId, Credit = 900m, BaseCredit = 900m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = otherJournal.Id, GlAccountId = expenseId, CostCentreId = otherCostCentreId, Debit = 300m, BaseDebit = 300m, Currency = "USD", ExchangeRate = 1m });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var service = new ManagementScenarioAnalysisService(context);
        var request = new ManagementScenarioAnalysisRequest(asOf, 1,
            new[] { new ManagementScenarioAssumption("Base", 0m, 0m) }, BranchId: branchId);
        var branchResult = await service.RunAsync(companyId, request);
        Assert.Equal("branch", branchResult.ActualsScope);
        Assert.Equal(1000m, branchResult.ActualRevenue);
        Assert.Equal(400m, branchResult.ActualOperatingExpense);
        Assert.Equal(2, branchResult.ActualAccountBreakdown.Count);
        Assert.Equal(1400m, branchResult.MonthlyAccountBreakdown.Sum(x => x.Amount));

        var segmentResult = await service.RunAsync(companyId, request with { BranchId = null, SegmentId = segmentId });
        Assert.Equal("segment", segmentResult.ActualsScope);
        Assert.Equal(1900m, segmentResult.ActualRevenue);
        Assert.Equal(700m, segmentResult.ActualOperatingExpense);
        Assert.Equal(2, segmentResult.ActualAccountBreakdown.Count);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RunAsync(companyId, request with { BranchId = Guid.NewGuid() }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RunAsync(companyId, request with { SegmentId = Guid.NewGuid() }));
    }
}
