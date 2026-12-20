using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using Xunit;

namespace ApexERP.Tests;

public sealed class PeriodisedGrantBudgetReportingIntegrationTests
{
    [PostgresFact]
    public async Task Grant_budget_report_matches_monthly_budget_to_posted_grant_tagged_actuals_in_selected_period()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var donorId = Guid.NewGuid();
        var grantId = Guid.NewGuid();
        var expenseId = Guid.NewGuid();
        var febPeriodId = Guid.NewGuid();
        var marPeriodId = Guid.NewGuid();
        var aprPeriodId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Periodised grant reporting company",
                BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true
            });
            seed.Customers.Add(new Customer
            {
                Id = donorId, CompanyId = companyId, Code = "DONOR-01",
                Name = "Periodised reporting donor", Currency = "USD", IsActive = true
            });
            seed.Grants.Add(new Grant
            {
                Id = grantId, CompanyId = companyId, GrantNo = "GRANT-2026-01",
                Title = "Periodised grant", DonorCustomerId = donorId,
                AwardAmount = 10000m, Currency = "USD",
                StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 12, 31),
                IndirectCostRatePct = 0m, RestrictionsJson = "{}", EnforceRestriction = true,
                Status = GrantStatus.Active
            });
            seed.GlAccounts.Add(new GlAccount
            {
                Id = expenseId, CompanyId = companyId, Code = "6100",
                Name = "Grant programme expenditure", Type = GlAccountType.Expense,
                Currency = "USD", IsActive = true
            });
            seed.AccountingPeriods.AddRange(
                new AccountingPeriod { Id = febPeriodId, CompanyId = companyId, Year = 2026, PeriodNo = 2, StartDate = new DateTime(2026, 2, 1), EndDate = new DateTime(2026, 2, 28) },
                new AccountingPeriod { Id = marPeriodId, CompanyId = companyId, Year = 2026, PeriodNo = 3, StartDate = new DateTime(2026, 3, 1), EndDate = new DateTime(2026, 3, 31) },
                new AccountingPeriod { Id = aprPeriodId, CompanyId = companyId, Year = 2026, PeriodNo = 4, StartDate = new DateTime(2026, 4, 1), EndDate = new DateTime(2026, 4, 30) });
            seed.GrantBudgetLines.AddRange(
                new GrantBudgetLine { Id = Guid.NewGuid(), GrantId = grantId, GlAccountId = expenseId, PeriodYear = 2026, PeriodMonth = 2, BudgetAmount = 100m },
                new GrantBudgetLine { Id = Guid.NewGuid(), GrantId = grantId, GlAccountId = expenseId, PeriodYear = 2026, PeriodMonth = 3, BudgetAmount = 200m },
                new GrantBudgetLine { Id = Guid.NewGuid(), GrantId = grantId, GlAccountId = expenseId, PeriodYear = 2026, PeriodMonth = 4, BudgetAmount = 300m });

            var feb = new JournalEntry
            {
                CompanyId = companyId, PeriodId = febPeriodId, EntryNo = "GRANT-FEB",
                EntryDate = new DateTime(2026, 2, 15), Source = JournalSource.Manual, Status = JournalStatus.Posted
            };
            var mar = new JournalEntry
            {
                CompanyId = companyId, PeriodId = marPeriodId, EntryNo = "GRANT-MAR",
                EntryDate = new DateTime(2026, 3, 31, 23, 59, 0), Source = JournalSource.Manual, Status = JournalStatus.Posted
            };
            var apr = new JournalEntry
            {
                CompanyId = companyId, PeriodId = aprPeriodId, EntryNo = "GRANT-APR",
                EntryDate = new DateTime(2026, 4, 1), Source = JournalSource.Manual, Status = JournalStatus.Posted
            };
            var yearEnd = new JournalEntry
            {
                CompanyId = companyId, PeriodId = marPeriodId, EntryNo = "GRANT-YEAR-END",
                EntryDate = new DateTime(2026, 3, 31), Source = JournalSource.YearEnd, Status = JournalStatus.Posted
            };
            seed.JournalEntries.AddRange(feb, mar, apr, yearEnd);
            seed.JournalLines.AddRange(
                new JournalLine { JournalEntryId = feb.Id, GlAccountId = expenseId, Debit = 80m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 80m, GrantId = grantId },
                new JournalLine { JournalEntryId = mar.Id, GlAccountId = expenseId, Debit = 250m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 250m, GrantId = grantId },
                new JournalLine { JournalEntryId = apr.Id, GlAccountId = expenseId, Debit = 400m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 400m, GrantId = grantId },
                new JournalLine { JournalEntryId = yearEnd.Id, GlAccountId = expenseId, Debit = 900m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 900m, GrantId = grantId });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId);
        var service = new BudgetPerformanceReportingService(
            context, null!, null!, null!);
        var report = await service.GetGrantPeriodAsync(
            companyId, grantId, new DateTime(2026, 2, 1), new DateTime(2026, 3, 31));

        Assert.Equal("grant", report.Scope);
        Assert.Equal(new DateTime(2026, 2, 1), report.PeriodStart);
        Assert.Equal(new DateTime(2026, 3, 31), report.PeriodEnd);
        Assert.True(report.Comparable);
        var line = Assert.Single(report.Lines);
        Assert.Equal("6100", line.AccountCode);
        Assert.Equal(300m, line.Budget);
        Assert.Equal(330m, line.Actual);
        Assert.Equal(-30m, line.Variance);
        Assert.True(line.OverBudget);
        Assert.Equal(300m, report.TotalBudget);
        Assert.Equal(330m, report.TotalActual);
        Assert.Equal(-30m, report.TotalVariance);
    }

    [PostgresFact]
    public async Task Grant_period_report_does_not_prorate_annual_budget_into_partial_year()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var donorId = Guid.NewGuid();
        var grantId = Guid.NewGuid();
        var expenseId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Annual grant budget reporting company",
                BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true
            });
            seed.Customers.Add(new Customer
            {
                Id = donorId, CompanyId = companyId, Code = "DONOR-02",
                Name = "Annual budget donor", Currency = "USD", IsActive = true
            });
            seed.Grants.Add(new Grant
            {
                Id = grantId, CompanyId = companyId, GrantNo = "GRANT-ANNUAL",
                Title = "Annual grant", DonorCustomerId = donorId,
                AwardAmount = 5000m, Currency = "USD",
                StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 12, 31),
                IndirectCostRatePct = 0m, RestrictionsJson = "{}", EnforceRestriction = true,
                Status = GrantStatus.Active
            });
            seed.GlAccounts.Add(new GlAccount
            {
                Id = expenseId, CompanyId = companyId, Code = "6200",
                Name = "Annual programme expenditure", Type = GlAccountType.Expense,
                Currency = "USD", IsActive = true
            });
            seed.GrantBudgetLines.Add(new GrantBudgetLine
            {
                Id = Guid.NewGuid(), GrantId = grantId, GlAccountId = expenseId,
                PeriodYear = 2026, PeriodMonth = null, BudgetAmount = 1200m
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId);
        var service = new BudgetPerformanceReportingService(context, null!, null!, null!);
        var report = await service.GetGrantPeriodAsync(
            companyId, grantId, new DateTime(2026, 1, 1), new DateTime(2026, 3, 31));

        Assert.False(report.Comparable);
        Assert.Equal(0m, report.TotalBudget);
        var excluded = Assert.Single(report.Lines);
        Assert.Equal("6200", excluded.AccountCode);
        Assert.Equal(0m, excluded.Budget);
        Assert.Contains("cannot be prorated", report.BasisNote, StringComparison.OrdinalIgnoreCase);
    }


    [PostgresFact]
    public async Task Grant_period_report_keeps_actual_only_accounts_visible_and_excludes_other_grants_drafts_and_out_of_period_activity()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var donorId = Guid.NewGuid();
        var grantId = Guid.NewGuid();
        var otherGrantId = Guid.NewGuid();
        var budgetAccountId = Guid.NewGuid();
        var actualOnlyAccountId = Guid.NewGuid();
        var otherGrantAccountId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var outsidePeriodId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Grant isolation reporting company",
                BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true
            });
            seed.Customers.Add(new Customer
            {
                Id = donorId, CompanyId = companyId, Code = "DONOR-03",
                Name = "Grant isolation donor", Currency = "USD", IsActive = true
            });
            seed.Grants.AddRange(
                new Grant
                {
                    Id = grantId, CompanyId = companyId, GrantNo = "GRANT-ISOLATION-01",
                    Title = "Selected grant", DonorCustomerId = donorId,
                    AwardAmount = 10000m, Currency = "USD",
                    StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 12, 31),
                    IndirectCostRatePct = 0m, RestrictionsJson = "{}", EnforceRestriction = true,
                    Status = GrantStatus.Active
                },
                new Grant
                {
                    Id = otherGrantId, CompanyId = companyId, GrantNo = "GRANT-ISOLATION-02",
                    Title = "Other grant", DonorCustomerId = donorId,
                    AwardAmount = 10000m, Currency = "USD",
                    StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 12, 31),
                    IndirectCostRatePct = 0m, RestrictionsJson = "{}", EnforceRestriction = true,
                    Status = GrantStatus.Active
                });
            seed.GlAccounts.AddRange(
                new GlAccount
                {
                    Id = budgetAccountId, CompanyId = companyId, Code = "6300",
                    Name = "Budgeted programme cost", Type = GlAccountType.Expense,
                    Currency = "USD", IsActive = true
                },
                new GlAccount
                {
                    Id = actualOnlyAccountId, CompanyId = companyId, Code = "6310",
                    Name = "Unbudgeted programme cost", Type = GlAccountType.Expense,
                    Currency = "USD", IsActive = true
                },
                new GlAccount
                {
                    Id = otherGrantAccountId, CompanyId = companyId, Code = "6320",
                    Name = "Other grant cost", Type = GlAccountType.Expense,
                    Currency = "USD", IsActive = true
                });
            seed.AccountingPeriods.AddRange(
                new AccountingPeriod
                {
                    Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 5,
                    StartDate = new DateTime(2026, 5, 1), EndDate = new DateTime(2026, 5, 31)
                },
                new AccountingPeriod
                {
                    Id = outsidePeriodId, CompanyId = companyId, Year = 2026, PeriodNo = 6,
                    StartDate = new DateTime(2026, 6, 1), EndDate = new DateTime(2026, 6, 30)
                });
            seed.GrantBudgetLines.Add(new GrantBudgetLine
            {
                Id = Guid.NewGuid(), GrantId = grantId, GlAccountId = budgetAccountId,
                PeriodYear = 2026, PeriodMonth = 5, BudgetAmount = 100m
            });

            var selectedPeriod = new JournalEntry
            {
                CompanyId = companyId, PeriodId = periodId, EntryNo = "GRANT-SELECTED-PERIOD",
                EntryDate = new DateTime(2026, 5, 31, 23, 59, 0),
                Source = JournalSource.Manual, Status = JournalStatus.Posted
            };
            var otherGrant = new JournalEntry
            {
                CompanyId = companyId, PeriodId = periodId, EntryNo = "GRANT-OTHER-GRANT",
                EntryDate = new DateTime(2026, 5, 15),
                Source = JournalSource.Manual, Status = JournalStatus.Posted
            };
            var draft = new JournalEntry
            {
                CompanyId = companyId, PeriodId = periodId, EntryNo = "GRANT-DRAFT",
                EntryDate = new DateTime(2026, 5, 20),
                Source = JournalSource.Manual, Status = JournalStatus.Draft
            };
            var outside = new JournalEntry
            {
                CompanyId = companyId, PeriodId = outsidePeriodId, EntryNo = "GRANT-OUTSIDE-PERIOD",
                EntryDate = new DateTime(2026, 6, 1),
                Source = JournalSource.Manual, Status = JournalStatus.Posted
            };
            var yearEndTransfer = new JournalEntry
            {
                CompanyId = companyId, PeriodId = periodId, EntryNo = "GRANT-YEAR-END-TRANSFER",
                EntryDate = new DateTime(2026, 5, 31),
                Source = JournalSource.YearEnd, Status = JournalStatus.Posted
            };
            seed.JournalEntries.AddRange(selectedPeriod, otherGrant, draft, outside, yearEndTransfer);
            seed.JournalLines.AddRange(
                new JournalLine
                {
                    JournalEntryId = selectedPeriod.Id, GlAccountId = budgetAccountId,
                    Debit = 60m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 60m, GrantId = grantId
                },
                new JournalLine
                {
                    JournalEntryId = selectedPeriod.Id, GlAccountId = actualOnlyAccountId,
                    Debit = 25m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 25m, GrantId = grantId
                },
                new JournalLine
                {
                    JournalEntryId = otherGrant.Id, GlAccountId = otherGrantAccountId,
                    Debit = 500m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 500m, GrantId = otherGrantId
                },
                new JournalLine
                {
                    JournalEntryId = draft.Id, GlAccountId = budgetAccountId,
                    Debit = 700m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 700m, GrantId = grantId
                },
                new JournalLine
                {
                    JournalEntryId = outside.Id, GlAccountId = budgetAccountId,
                    Debit = 900m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 900m, GrantId = grantId
                },
                new JournalLine
                {
                    JournalEntryId = yearEndTransfer.Id, GlAccountId = budgetAccountId,
                    Debit = 300m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 300m, GrantId = grantId
                });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId);
        var service = new BudgetPerformanceReportingService(context, null!, null!, null!);
        var report = await service.GetGrantPeriodAsync(
            companyId, grantId, new DateTime(2026, 5, 1), new DateTime(2026, 5, 31));

        Assert.False(report.Comparable);
        Assert.Equal(85m, report.TotalActual);
        Assert.Equal(100m, report.TotalBudget);
        Assert.Equal(15m, report.TotalVariance);
        Assert.Equal(2, report.Lines.Count);
        Assert.Contains(report.Lines, line =>
            line.AccountCode == "6300" && line.Budget == 100m && line.Actual == 60m);
        Assert.Contains(report.Lines, line =>
            line.AccountCode == "6310" && line.Budget == 0m && line.Actual == 25m);
        Assert.DoesNotContain(report.Lines, line => line.AccountCode == "6320");

        var lifetimeGrantService = new GrantService(context, null!, null!);
        var lifetimeReport = await lifetimeGrantService.GetBudgetVsActualAsync(companyId, grantId);
        var lifetimeActualOnly = Assert.Single(lifetimeReport, line => line.GlAccountId == actualOnlyAccountId);
        Assert.Equal(0m, lifetimeActualOnly.Budget);
        Assert.Equal(25m, lifetimeActualOnly.Actual);
        Assert.True(lifetimeActualOnly.OverBudget);
        var lifetimeBudgeted = Assert.Single(lifetimeReport, line => line.GlAccountId == budgetAccountId);
        Assert.Equal(960m, lifetimeBudgeted.Actual); // 60 selected-period + 900 outside-period; excludes year-end transfer.
    }


    [PostgresFact]
    public async Task Grant_period_budget_variance_is_separated_by_cost_centre_and_gl_account()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var donorId = Guid.NewGuid();
        var grantId = Guid.NewGuid();
        var accountId = Guid.NewGuid();
        var northId = Guid.NewGuid();
        var southId = Guid.NewGuid();
        var periodId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Grant cost-centre reporting company",
                BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true
            });
            seed.Customers.Add(new Customer
            {
                Id = donorId, CompanyId = companyId, Code = "DONOR-DIM",
                Name = "Dimensional reporting donor", Currency = "USD", IsActive = true
            });
            seed.Grants.Add(new Grant
            {
                Id = grantId, CompanyId = companyId, GrantNo = "GRANT-DIM-01",
                Title = "Dimensional grant", DonorCustomerId = donorId, AwardAmount = 10000m,
                Currency = "USD", StartDate = new DateTime(2026, 1, 1),
                EndDate = new DateTime(2026, 12, 31), IndirectCostRatePct = 0m,
                RestrictionsJson = "{}", EnforceRestriction = true, Status = GrantStatus.Active
            });
            seed.GlAccounts.Add(new GlAccount
            {
                Id = accountId, CompanyId = companyId, Code = "6400",
                Name = "Programme delivery costs", Type = GlAccountType.Expense,
                Currency = "USD", IsActive = true
            });
            seed.CostCentres.AddRange(
                new CostCentre { Id = northId, CompanyId = companyId, Code = "NORTH", Name = "Northern programme", IsActive = true },
                new CostCentre { Id = southId, CompanyId = companyId, Code = "SOUTH", Name = "Southern programme", IsActive = true });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 2,
                StartDate = new DateTime(2026, 2, 1), EndDate = new DateTime(2026, 2, 28)
            });
            seed.GrantBudgetLines.AddRange(
                new GrantBudgetLine
                {
                    Id = Guid.NewGuid(), GrantId = grantId, GlAccountId = accountId,
                    CostCentreId = northId, PeriodYear = 2026, PeriodMonth = 2, BudgetAmount = 100m
                },
                new GrantBudgetLine
                {
                    Id = Guid.NewGuid(), GrantId = grantId, GlAccountId = accountId,
                    CostCentreId = southId, PeriodYear = 2026, PeriodMonth = 2, BudgetAmount = 200m
                });
            var journal = new JournalEntry
            {
                CompanyId = companyId, PeriodId = periodId, EntryNo = "GRANT-DIM-FEB",
                EntryDate = new DateTime(2026, 2, 20), Source = JournalSource.Manual,
                Status = JournalStatus.Posted
            };
            seed.JournalEntries.Add(journal);
            seed.JournalLines.AddRange(
                new JournalLine
                {
                    JournalEntryId = journal.Id, GlAccountId = accountId, CostCentreId = northId,
                    Debit = 75m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 75m, GrantId = grantId
                },
                new JournalLine
                {
                    JournalEntryId = journal.Id, GlAccountId = accountId, CostCentreId = southId,
                    Debit = 250m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 250m, GrantId = grantId
                });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId);
        var service = new BudgetPerformanceReportingService(context, null!, null!, null!);
        var report = await service.GetGrantPeriodAsync(
            companyId, grantId, new DateTime(2026, 2, 1), new DateTime(2026, 2, 28));

        Assert.True(report.Comparable);
        Assert.Equal(2, report.Lines.Count);
        var north = Assert.Single(report.Lines.Where(x => x.DimensionCode == "NORTH"));
        Assert.Equal(100m, north.Budget);
        Assert.Equal(75m, north.Actual);
        Assert.Equal(25m, north.Variance);
        var south = Assert.Single(report.Lines.Where(x => x.DimensionCode == "SOUTH"));
        Assert.Equal(200m, south.Budget);
        Assert.Equal(250m, south.Actual);
        Assert.Equal(-50m, south.Variance);
        Assert.Equal(300m, report.TotalBudget);
        Assert.Equal(325m, report.TotalActual);
        Assert.Equal(-25m, report.TotalVariance);

        var northOnly = await service.GetGrantPeriodAsync(
            companyId, grantId, new DateTime(2026, 2, 1), new DateTime(2026, 2, 28),
            CancellationToken.None, northId);
        Assert.True(northOnly.Comparable);
        var scopedNorth = Assert.Single(northOnly.Lines);
        Assert.Equal("NORTH", scopedNorth.DimensionCode);
        Assert.Equal(100m, northOnly.TotalBudget);
        Assert.Equal(75m, northOnly.TotalActual);
        Assert.Equal(25m, northOnly.TotalVariance);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.GetGrantPeriodAsync(
            companyId, grantId, new DateTime(2026, 2, 1), new DateTime(2026, 2, 28),
            CancellationToken.None, Guid.NewGuid()));
    }

    [PostgresFact]
    public async Task Grant_period_report_rejects_a_budget_account_owned_by_another_company()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var otherCompanyId = Guid.NewGuid();
        var donorId = Guid.NewGuid();
        var grantId = Guid.NewGuid();
        var foreignAccountId = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.AddRange(
                new Company { Id = companyId, Name = "Grant owner", BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true },
                new Company { Id = otherCompanyId, Name = "Foreign account owner", BaseCurrency = "USD", FunctionalCurrency = "USD", IsActive = true });
            seed.Customers.Add(new Customer
            {
                Id = donorId, CompanyId = companyId, Code = "DONOR-X",
                Name = "Grant donor", Currency = "USD", IsActive = true
            });
            seed.Grants.Add(new Grant
            {
                Id = grantId, CompanyId = companyId, GrantNo = "GRANT-CROSS-ACCOUNT",
                Title = "Cross-company account rejection", DonorCustomerId = donorId,
                AwardAmount = 1000m, Currency = "USD",
                StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 12, 31),
                IndirectCostRatePct = 0m, RestrictionsJson = "{}", EnforceRestriction = true,
                Status = GrantStatus.Active
            });
            seed.GlAccounts.Add(new GlAccount
            {
                Id = foreignAccountId, CompanyId = otherCompanyId, Code = "6999",
                Name = "Foreign-company expense", Type = GlAccountType.Expense,
                Currency = "USD", IsActive = true
            });
            seed.GrantBudgetLines.Add(new GrantBudgetLine
            {
                Id = Guid.NewGuid(), GrantId = grantId, GlAccountId = foreignAccountId,
                PeriodYear = 2026, PeriodMonth = 1, BudgetAmount = 100m
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId);
        var service = new BudgetPerformanceReportingService(context, null!, null!, null!);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.GetGrantPeriodAsync(companyId, grantId,
                new DateTime(2026, 1, 1), new DateTime(2026, 1, 31)));
        Assert.Contains("cross-company", error.Message, StringComparison.OrdinalIgnoreCase);
    }

}
