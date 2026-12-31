using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Xunit;

namespace ApexERP.Tests;

public sealed class ManagementScenarioAnalysisServiceIntegrationTests
{
    [PostgresFact]
    public async Task Credit_only_expense_baseline_remains_signed_in_scenarios()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var expenseId = Guid.NewGuid();
        var cashId = Guid.NewGuid();
        var asOf = DateTime.UtcNow.Date;
        var start = new DateTime(asOf.Year, asOf.Month, 1).AddMonths(-1);
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Credit baseline tenant" });
            seed.Companies.Add(new Company { Id = companyId, TenantId = tenantId, Name = "Credit baseline company",
                BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = expenseId, CompanyId = companyId, Code = "5000", Name = "Expense", Type = GlAccountType.Expense },
                new GlAccount { Id = cashId, CompanyId = companyId, Code = "1000", Name = "Cash", Type = GlAccountType.Asset });
            seed.AccountingPeriods.Add(new AccountingPeriod { Id = periodId, CompanyId = companyId,
                Year = start.Year, PeriodNo = 1, StartDate = start, EndDate = start.AddMonths(1).AddDays(-1), Status = PeriodStatus.Open });
            var journal = new JournalEntry { Id = Guid.NewGuid(), CompanyId = companyId, PeriodId = periodId,
                EntryNo = "CREDIT-BASE", Description = "Expense refund", EntryDate = start,
                Source = JournalSource.Manual, Status = JournalStatus.Posted };
            seed.JournalEntries.Add(journal);
            seed.JournalLines.AddRange(
                new JournalLine { JournalEntryId = journal.Id, GlAccountId = cashId, Debit = 120m, BaseDebit = 120m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = journal.Id, GlAccountId = expenseId, Credit = 120m, BaseCredit = 120m, Currency = "USD", ExchangeRate = 1m });
            await seed.SaveChangesAsync();
        }
        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var result = await new ManagementScenarioAnalysisService(context).RunAsync(companyId,
            new ManagementScenarioAnalysisRequest(asOf, 1,
                new[] { new ManagementScenarioAssumption("Baseline", 0m, 0m) }, ActualsMonths: 1));
        Assert.Equal(-120m, result.ActualOperatingExpense);
        Assert.Equal(-120m, result.AverageMonthlyOperatingExpense);
        Assert.Equal(-120m, result.Scenarios.Single().Months.Single().ProjectedOperatingExpense);
        Assert.Equal(120m, result.Scenarios.Single().Months.Single().ProjectedOperatingResult);
    }

    [PostgresFact]
    public async Task Management_scenarios_reject_an_unmatched_reversal_pointer()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var originalId = Guid.NewGuid();
        var asOf = DateTime.UtcNow.Date;
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
                { Id = tenantId, Name = "Scenario reversal tenant", IsActive = true });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Scenario reversal company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = asOf.Year, PeriodNo = 1,
                StartDate = new DateTime(asOf.Year, 1, 1), EndDate = new DateTime(asOf.Year, 12, 31)
            });
            seed.JournalEntries.AddRange(
                new JournalEntry
                {
                    Id = originalId, CompanyId = companyId, PeriodId = periodId,
                    EntryNo = "SCENARIO-REV-SOURCE", EntryDate = asOf.AddDays(-5),
                    Source = JournalSource.Manual, Reference = "SCENARIO-REV-SOURCE",
                    Status = JournalStatus.Posted
                },
                new JournalEntry
                {
                    CompanyId = companyId, PeriodId = periodId,
                    EntryNo = "SCENARIO-REV-ORPHAN", EntryDate = asOf.AddDays(-4),
                    Source = JournalSource.Manual, Reference = "SCENARIO-REV-SOURCE",
                    Status = JournalStatus.Posted, ReversalOfId = originalId
                });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var service = new ManagementScenarioAnalysisService(context);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RunAsync(companyId,
            new ManagementScenarioAnalysisRequest(asOf, 1,
                new[] { new ManagementScenarioAssumption("Baseline", 0m, 0m) })));
    }

    [PostgresFact]
    public async Task Scenarios_use_completed_month_gl_actuals_and_exclude_partial_as_of_month()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var revenueId = Guid.NewGuid();
        var expenseId = Guid.NewGuid();
        var cashId = Guid.NewGuid();
        var asOf = DateTime.UtcNow.Date;
        var actualsStart = new DateTime(asOf.Year, asOf.Month, 1).AddMonths(-3);

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Scenario Analysis Tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Scenario Analysis Company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = revenueId, CompanyId = companyId, Code = "4000", Name = "Revenue", Type = GlAccountType.Income },
                new GlAccount { Id = expenseId, CompanyId = companyId, Code = "5000", Name = "Operating expense", Type = GlAccountType.Expense },
                new GlAccount { Id = cashId, CompanyId = companyId, Code = "1000", Name = "Cash", Type = GlAccountType.Asset });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = asOf.Year, PeriodNo = 1,
                StartDate = actualsStart, EndDate = asOf.AddDays(1), Status = PeriodStatus.Open
            });

            Guid AddJournal(DateTime date, string number, decimal revenue, decimal expense,
                JournalStatus status = JournalStatus.Posted, Guid? reversalOfId = null, bool reversedRevenue = false, JournalSource source = JournalSource.Manual)
            {
                var journal = new JournalEntry
                {
                    Id = Guid.NewGuid(), CompanyId = companyId, EntryNo = number, Description = number,
                    EntryDate = date, PeriodId = periodId, Source = source,
                    Status = status, ReversalOfId = reversalOfId
                };
                seed.JournalEntries.Add(journal);
                if (revenue != 0m)
                {
                    seed.JournalLines.Add(new JournalLine
                    {
                        JournalEntryId = journal.Id, GlAccountId = cashId,
                        Debit = reversedRevenue ? 0m : revenue, Credit = reversedRevenue ? revenue : 0m,
                        Currency = "USD", ExchangeRate = 1m,
                        BaseDebit = reversedRevenue ? 0m : revenue, BaseCredit = reversedRevenue ? revenue : 0m
                    });
                    seed.JournalLines.Add(new JournalLine
                    {
                        JournalEntryId = journal.Id, GlAccountId = revenueId,
                        Debit = reversedRevenue ? revenue : 0m, Credit = reversedRevenue ? 0m : revenue,
                        Currency = "USD", ExchangeRate = 1m,
                        BaseDebit = reversedRevenue ? revenue : 0m, BaseCredit = reversedRevenue ? 0m : revenue
                    });
                }
                if (expense != 0m)
                {
                    seed.JournalLines.Add(new JournalLine
                    {
                        JournalEntryId = journal.Id, GlAccountId = expenseId,
                        Debit = reversedRevenue ? 0m : expense, Credit = reversedRevenue ? expense : 0m,
                        Currency = "USD", ExchangeRate = 1m,
                        BaseDebit = reversedRevenue ? 0m : expense, BaseCredit = reversedRevenue ? expense : 0m
                    });
                    seed.JournalLines.Add(new JournalLine
                    {
                        JournalEntryId = journal.Id, GlAccountId = cashId,
                        Debit = reversedRevenue ? expense : 0m, Credit = reversedRevenue ? 0m : expense,
                        Currency = "USD", ExchangeRate = 1m,
                        BaseDebit = reversedRevenue ? expense : 0m, BaseCredit = reversedRevenue ? 0m : expense
                    });
                }
                return journal.Id;
            }

            AddJournal(actualsStart.AddDays(14), "SCN-OCT", 1000m, 600m);
            AddJournal(actualsStart.AddMonths(1).AddDays(14), "SCN-NOV", 1100m, 650m);
            AddJournal(asOf, "SCN-DEC", 1200m, 700m);

            var reversedBeforeAsOf = AddJournal(actualsStart.AddDays(4), "SCN-REV-BEFORE", 400m, 200m, JournalStatus.Reversed);
            AddJournal(actualsStart.AddDays(5), "SCN-REV-BEFORE-POST", 400m, 200m,
                JournalStatus.Posted, reversedBeforeAsOf, reversedRevenue: true);

            var reversedAfterAsOf = AddJournal(actualsStart.AddMonths(1).AddDays(20), "SCN-REV-AFTER", 500m, 300m,
                JournalStatus.Reversed);
            AddJournal(asOf.AddDays(1), "SCN-REV-AFTER-POST", 500m, 300m,
                JournalStatus.Posted, reversedAfterAsOf, reversedRevenue: true);
            AddJournal(asOf.AddDays(1), "SCN-FUTURE", 700m, 350m);
            AddJournal(asOf.AddDays(-1), "SCN-DRAFT", 900m, 450m, JournalStatus.Draft);
            AddJournal(asOf.AddDays(-2), "SCN-YEAR-END", 999m, 999m,
                JournalStatus.Posted, source: JournalSource.YearEnd);
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var service = new ManagementScenarioAnalysisService(context);
        var result = await service.RunAsync(companyId, new ManagementScenarioAnalysisRequest(
            asOf, 2,
            new[]
            {
                new ManagementScenarioAssumption("Baseline", 0m, 0m),
                new ManagementScenarioAssumption("Upside", 10m, 5m)
            }));

        Assert.Equal("USD", result.FunctionalCurrency);
        Assert.Equal(actualsStart, result.ActualsPeriodStart);
        Assert.Equal(new DateTime(asOf.Year, asOf.Month, 1).AddDays(-1), result.ActualsPeriodEnd);
        Assert.Equal(3, result.ActualsMonths);
        Assert.Equal(2600m, result.ActualRevenue);
        Assert.Equal(1550m, result.ActualOperatingExpense);
        Assert.Equal(866.67m, Math.Round(result.AverageMonthlyRevenue, 2));
        Assert.Equal(516.67m, Math.Round(result.AverageMonthlyOperatingExpense, 2));
        Assert.Equal(new DateTime(asOf.Year, asOf.Month, 1).AddMonths(1), result.ForecastStart);
        Assert.Equal(2, result.HorizonMonths);
        Assert.Equal(3, result.MonthlyActuals.Count);
        Assert.Equal(1000m, result.MonthlyActuals[0].Revenue);
        Assert.Equal(600m, result.MonthlyActuals[0].OperatingExpense);
        Assert.Equal(400m, result.MonthlyActuals[0].OperatingResult);
        Assert.Equal(0m, result.MonthlyActuals[2].Revenue);
        Assert.Equal(0m, result.MonthlyActuals[2].OperatingExpense);
        Assert.Equal(result.ActualRevenue, result.ActualAccountBreakdown
            .Where(x => x.AccountType == GlAccountType.Income.ToString()).Sum(x => x.Amount));
        Assert.Equal(result.ActualOperatingExpense, result.ActualAccountBreakdown
            .Where(x => x.AccountType == GlAccountType.Expense.ToString()).Sum(x => x.Amount));
        Assert.Contains(result.ActualAccountBreakdown, x =>
            x.AccountId == revenueId && x.JournalCount > 0 && x.LineCount > 0 &&
            x.SourceJournalIds.Count == x.JournalCount);
        Assert.Contains(result.ActualAccountBreakdown, x =>
            x.AccountId == expenseId && x.JournalCount > 0 && x.LineCount > 0 &&
            x.SourceJournalIds.Count == x.JournalCount);
        Assert.All(result.ActualAccountBreakdown, account =>
        {
            Assert.Equal(account.JournalCount, account.SourceJournalIds.Distinct().Count());
            Assert.NotEmpty(account.SourceJournalIds);
            Assert.Equal(account.Amount, account.Sources.Sum(s => s.Amount));
            Assert.Equal(account.JournalCount, account.Sources.Sum(s => s.JournalCount));
            Assert.Equal(account.LineCount, account.Sources.Sum(s => s.LineCount));
        });
        Assert.DoesNotContain(result.ActualAccountBreakdown, x => x.AccountId == cashId);
        Assert.Equal(2, result.MonthlyAccountBreakdown.Select(x => x.PeriodStart).Distinct().Count());
        Assert.DoesNotContain(result.MonthlyAccountBreakdown, x => x.AccountId == cashId);
        foreach (var month in result.MonthlyActuals)
        {
            var accountRows = result.MonthlyAccountBreakdown
                .Where(x => x.PeriodStart == month.PeriodStart).ToList();
            Assert.Equal(month.Revenue, accountRows
                .Where(x => x.AccountType == GlAccountType.Income.ToString()).Sum(x => x.Amount));
            Assert.Equal(month.OperatingExpense, accountRows
                .Where(x => x.AccountType == GlAccountType.Expense.ToString()).Sum(x => x.Amount));
            Assert.All(accountRows, row =>
            {
                Assert.True(row.JournalCount > 0);
                Assert.True(row.LineCount > 0);
                Assert.Equal(row.JournalCount, row.SourceJournalIds.Distinct().Count());
                Assert.NotEmpty(row.SourceJournalIds);
                Assert.Equal(row.Amount, row.Sources.Sum(s => s.Amount));
                Assert.Equal(row.JournalCount, row.Sources.Sum(s => s.JournalCount));
                Assert.Equal(row.LineCount, row.Sources.Sum(s => s.LineCount));
            });
        }

        Assert.Equal("company-wide", result.ActualsScope);
        foreach (var scenario in result.Scenarios)
        foreach (var month in scenario.Months)
        {
            var accountForecast = scenario.AccountProjections.Where(x => x.PeriodStart == month.PeriodStart).ToList();
            Assert.Equal(month.ProjectedRevenue, accountForecast
                .Where(x => x.AccountType == GlAccountType.Income.ToString()).Sum(x => x.ProjectedAmount));
            Assert.Equal(month.ProjectedOperatingExpense, accountForecast
                .Where(x => x.AccountType == GlAccountType.Expense.ToString()).Sum(x => x.ProjectedAmount));
        }

        var baseline = result.Scenarios.Single(x => x.Name == "Baseline");
        Assert.Equal(1733.34m, baseline.TotalProjectedRevenue);
        Assert.Equal(1033.34m, baseline.TotalProjectedOperatingExpense);
        Assert.Equal(700m, baseline.TotalProjectedOperatingResult);
        foreach (var scenario in result.Scenarios)
        {
            foreach (var month in scenario.Months)
                Assert.Equal(month.ProjectedRevenue - month.ProjectedOperatingExpense, month.ProjectedOperatingResult);
            Assert.Equal(scenario.TotalProjectedRevenue - scenario.TotalProjectedOperatingExpense,
                scenario.TotalProjectedOperatingResult);
        }
        Assert.Contains("not an approved forecast", result.BasisAndLimitations, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("payroll commitments", result.BasisAndLimitations, StringComparison.OrdinalIgnoreCase);

        var sixMonthResult = await service.RunAsync(companyId, new ManagementScenarioAnalysisRequest(
            asOf, 2,
            new[] { new ManagementScenarioAssumption("Baseline", 0m, 0m) },
            ActualsMonths: 6));
        Assert.Equal(6, sixMonthResult.ActualsMonths);
        Assert.Equal(6, sixMonthResult.MonthlyActuals.Count);
        Assert.Equal(actualsStart.AddMonths(-3), sixMonthResult.ActualsPeriodStart);
        Assert.Equal(result.ActualRevenue, sixMonthResult.ActualRevenue);
        Assert.Equal(result.ActualOperatingExpense, sixMonthResult.ActualOperatingExpense);
        Assert.Equal(Math.Round(result.ActualRevenue / 6m, 2),
            Math.Round(sixMonthResult.AverageMonthlyRevenue, 2));
        Assert.Equal(Math.Round(result.ActualOperatingExpense / 6m, 2),
            Math.Round(sixMonthResult.AverageMonthlyOperatingExpense, 2));
    }

    [PostgresFact]
    public async Task Scenario_analysis_rejects_invalid_horizons_assumptions_and_future_actuals()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = tenantId, Name = "Scenario Validation Tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Scenario Validation Company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var service = new ManagementScenarioAnalysisService(context);
        var asOf = DateTime.UtcNow.Date;
        var valid = new ManagementScenarioAnalysisRequest(asOf, 12,
            new[] { new ManagementScenarioAssumption("Base", 0m, 0m) });

        await Assert.ThrowsAsync<ArgumentException>(() => service.RunAsync(companyId,
            valid with { HorizonMonths = 25 }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.RunAsync(companyId,
            valid with { ActualsMonths = 37 }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.RunAsync(companyId,
            valid with { AsOfDate = asOf.AddDays(1) }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.RunAsync(companyId,
            valid with { Scenarios = new[] { new ManagementScenarioAssumption("Invalid", 101m, 0m) } }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.RunAsync(companyId,
            valid with { Scenarios = new[]
            {
                new ManagementScenarioAssumption("Duplicate", 0m, 0m),
                new ManagementScenarioAssumption(" duplicate ", 1m, 1m)
            } }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RunAsync(companyId, valid));
    }

    [PostgresFact]
    public async Task Scenario_analysis_rejects_a_company_outside_the_authenticated_company_context()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var authenticatedCompanyId = Guid.NewGuid();
        var requestedCompanyId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId, Name = "Scenario Company Isolation Tenant"
            });
            seed.Companies.AddRange(
                new Company
                {
                    Id = authenticatedCompanyId, TenantId = tenantId, Name = "Authenticated Entity",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                },
                new Company
                {
                    Id = requestedCompanyId, TenantId = tenantId, Name = "Other Legal Entity",
                    BaseCurrency = "USD", FunctionalCurrency = "USD"
                });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(authenticatedCompanyId, tenantId: tenantId);
        var service = new ManagementScenarioAnalysisService(context);
        var request = new ManagementScenarioAnalysisRequest(DateTime.UtcNow.Date, 3,
            new[] { new ManagementScenarioAssumption("Base", 0m, 0m) });

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.RunAsync(requestedCompanyId, request));
        await using (var unscopedContext = db.NewContext(null, tenantId: tenantId))
        {
            var unscopedService = new ManagementScenarioAnalysisService(unscopedContext);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                unscopedService.RunAsync(authenticatedCompanyId, request));
        }
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.RunAsync(authenticatedCompanyId, request with { GrantId = Guid.NewGuid() }));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.RunAsync(authenticatedCompanyId, request with
            {
                GrantId = Guid.NewGuid(), ProjectId = Guid.NewGuid()
            }));
    }
    [PostgresFact]
    public async Task Scenario_analysis_filters_actuals_and_account_projections_to_the_selected_grant_and_cost_centre()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var donorId = Guid.NewGuid();
        var grantId = Guid.NewGuid();
        var costCentreId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var revenueId = Guid.NewGuid();
        var expenseId = Guid.NewGuid();
        var cashId = Guid.NewGuid();
        var asOf = DateTime.UtcNow.Date;
        var start = new DateTime(asOf.Year, asOf.Month, 1).AddMonths(-3);

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
                { Id = tenantId, Name = "Scoped scenario tenant", IsActive = true });
            seed.Companies.Add(new Company
                { Id = companyId, TenantId = tenantId, Name = "Scoped scenario company",
                    BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true });
            seed.Customers.Add(new Customer
                { Id = donorId, CompanyId = companyId, Code = "DONOR-SCN",
                    Name = "Scenario donor", Currency = "USD", IsActive = true });
            seed.Grants.Add(new Grant
                { Id = grantId, CompanyId = companyId, GrantNo = "GR-SCN",
                    Title = "Scenario grant", DonorCustomerId = donorId, AwardAmount = 10000m,
                    Currency = "USD", StartDate = start, EndDate = asOf.AddYears(1),
                    IndirectCostRatePct = 0m, RestrictionsJson = "{}", EnforceRestriction = true,
                    Status = GrantStatus.Active });
            seed.CostCentres.Add(new CostCentre
                { Id = costCentreId, CompanyId = companyId, Code = "CC-SCN", Name = "Grant cost centre" });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = revenueId, CompanyId = companyId, Code = "4100",
                    Name = "Grant income", Type = GlAccountType.Income, Currency = "USD" },
                new GlAccount { Id = expenseId, CompanyId = companyId, Code = "6100",
                    Name = "Grant expense", Type = GlAccountType.Expense, Currency = "USD" },
                new GlAccount { Id = cashId, CompanyId = companyId, Code = "1000",
                    Name = "Cash", Type = GlAccountType.Asset, Currency = "USD" });
            seed.AccountingPeriods.Add(new AccountingPeriod
                { Id = periodId, CompanyId = companyId, Year = asOf.Year, PeriodNo = 1,
                    StartDate = start, EndDate = asOf.AddDays(1), Status = PeriodStatus.Open });

            var revenues = new[] { 100m, 200m, 300m };
            var expenses = new[] { 50m, 60m, 70m };
            for (var month = 0; month < 3; month++)
            {
                var journal = new JournalEntry
                    { CompanyId = companyId, PeriodId = periodId, EntryNo = $"GR-SCN-{month}",
                        EntryDate = start.AddMonths(month).AddDays(10), Source = JournalSource.Manual,
                        Status = JournalStatus.Posted };
                seed.JournalEntries.Add(journal);
                seed.JournalLines.AddRange(
                    new JournalLine { JournalEntryId = journal.Id, GlAccountId = cashId,
                        Debit = revenues[month], Currency = "USD", ExchangeRate = 1m, BaseDebit = revenues[month] },
                    new JournalLine { JournalEntryId = journal.Id, GlAccountId = revenueId,
                        Credit = revenues[month], Currency = "USD", ExchangeRate = 1m,
                        BaseCredit = revenues[month], GrantId = grantId, CostCentreId = costCentreId },
                    new JournalLine { JournalEntryId = journal.Id, GlAccountId = expenseId,
                        Debit = expenses[month], Currency = "USD", ExchangeRate = 1m,
                        BaseDebit = expenses[month], GrantId = grantId, CostCentreId = costCentreId },
                    new JournalLine { JournalEntryId = journal.Id, GlAccountId = cashId,
                        Credit = expenses[month], Currency = "USD", ExchangeRate = 1m, BaseCredit = expenses[month] });

                var unrelated = new JournalEntry
                    { CompanyId = companyId, PeriodId = periodId, EntryNo = $"UNSCOPED-{month}",
                        EntryDate = start.AddMonths(month).AddDays(11), Source = JournalSource.Manual,
                        Status = JournalStatus.Posted };
                seed.JournalEntries.Add(unrelated);
                seed.JournalLines.AddRange(
                    new JournalLine { JournalEntryId = unrelated.Id, GlAccountId = cashId,
                        Debit = 1000m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 1000m },
                    new JournalLine { JournalEntryId = unrelated.Id, GlAccountId = revenueId,
                        Credit = 1000m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 1000m },
                    new JournalLine { JournalEntryId = unrelated.Id, GlAccountId = expenseId,
                        Debit = 500m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 500m },
                    new JournalLine { JournalEntryId = unrelated.Id, GlAccountId = cashId,
                        Credit = 500m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 500m });
            }
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var service = new ManagementScenarioAnalysisService(context);
        var result = await service.RunAsync(companyId, new ManagementScenarioAnalysisRequest(
            asOf, 2, new[] { new ManagementScenarioAssumption("Grant base", 0m, 0m) },
            GrantId: grantId, CostCentreId: costCentreId));

        Assert.Equal("grant", result.ActualsScope);
        Assert.Equal(600m, result.ActualRevenue);
        Assert.Equal(180m, result.ActualOperatingExpense);
        Assert.All(result.ActualAccountBreakdown, x => Assert.Equal(3, x.JournalCount));
        Assert.Equal(200m, result.Scenarios.Single().Months[0].ProjectedRevenue);
        Assert.Equal(60m, result.Scenarios.Single().Months[0].ProjectedOperatingExpense);
        Assert.All(result.Scenarios.Single().AccountProjections, x =>
            Assert.Contains(x.AccountId, new[] { revenueId, expenseId }));
    }

}
