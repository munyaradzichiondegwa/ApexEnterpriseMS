using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Xunit;

namespace ApexERP.Tests;

public sealed class ReportingTenantIsolationIntegrationTests
{
    [PostgresFact]
    public async Task Financial_report_sources_are_confined_to_the_requested_company()
    {
        await using var db = await TestDb.CreateAsync();
        var companyA = Guid.NewGuid();
        var companyB = Guid.NewGuid();
        var periodA = Guid.NewGuid();
        var periodB = Guid.NewGuid();
        var cashA = Guid.NewGuid();
        var incomeA = Guid.NewGuid();
        var cashB = Guid.NewGuid();
        var incomeB = Guid.NewGuid();

        await using (var seed = db.NewContext(null))
        {
            seed.Companies.AddRange(
                new Company { Id = companyA, Name = "Report Tenant A", BaseCurrency = "USD", FunctionalCurrency = "USD" },
                new Company { Id = companyB, Name = "Report Tenant B", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.AccountingPeriods.AddRange(
                new AccountingPeriod { Id = periodA, CompanyId = companyA, Year = 2026, PeriodNo = 3, StartDate = new DateTime(2026, 3, 1), EndDate = new DateTime(2026, 3, 31) },
                new AccountingPeriod { Id = periodB, CompanyId = companyB, Year = 2026, PeriodNo = 3, StartDate = new DateTime(2026, 3, 1), EndDate = new DateTime(2026, 3, 31) });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = cashA, CompanyId = companyA, Code = "A-100", Name = "Tenant A Cash", Type = GlAccountType.Asset, Currency = "USD" },
                new GlAccount { Id = incomeA, CompanyId = companyA, Code = "A-400", Name = "Tenant A Revenue", Type = GlAccountType.Income, Currency = "USD" },
                new GlAccount { Id = cashB, CompanyId = companyB, Code = "B-100", Name = "Tenant B Cash", Type = GlAccountType.Asset, Currency = "USD" },
                new GlAccount { Id = incomeB, CompanyId = companyB, Code = "B-400", Name = "Tenant B Revenue", Type = GlAccountType.Income, Currency = "USD" });

            var journalA = new JournalEntry
            {
                CompanyId = companyA, PeriodId = periodA, EntryNo = "TENANT-A-001",
                EntryDate = new DateTime(2026, 3, 15), Source = JournalSource.Manual, Status = JournalStatus.Posted
            };
            var journalB = new JournalEntry
            {
                CompanyId = companyB, PeriodId = periodB, EntryNo = "TENANT-B-001",
                EntryDate = new DateTime(2026, 3, 15), Source = JournalSource.Manual, Status = JournalStatus.Posted
            };
            seed.JournalEntries.AddRange(journalA, journalB);
            seed.JournalLines.AddRange(
                new JournalLine { JournalEntryId = journalA.Id, GlAccountId = cashA, Debit = 100m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 100m },
                new JournalLine { JournalEntryId = journalA.Id, GlAccountId = incomeA, Credit = 100m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 100m },
                new JournalLine { JournalEntryId = journalB.Id, GlAccountId = cashB, Debit = 900m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 900m },
                new JournalLine { JournalEntryId = journalB.Id, GlAccountId = incomeB, Credit = 900m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 900m });
            await seed.SaveChangesAsync();
        }

        await using var tenantContext = db.NewContext(companyA);
        var reports = new ReportingService(tenantContext);
        var trialBalance = await reports.GetTrialBalanceAsync(companyA, new DateTime(2026, 3, 31));
        var income = await reports.GetIncomeStatementAsync(companyA, new DateTime(2026, 3, 1), new DateTime(2026, 3, 31));
        var trend = await reports.GetFinancialTrendAsync(companyA, new DateTime(2026, 3, 1), new DateTime(2026, 3, 31));

        Assert.Equal(new[] { "A-100", "A-400" }, trialBalance.Select(x => x.Code).OrderBy(x => x).ToArray());
        Assert.DoesNotContain(trialBalance, x => x.Code.StartsWith("B-", StringComparison.Ordinal));
        Assert.Equal(100m, income.TotalIncome);
        Assert.Equal(0m, income.TotalExpense);
        Assert.Equal(100m, income.NetProfit);
        var march = Assert.Single(trend);
        Assert.Equal(100m, march.Income);
        Assert.Equal(0m, march.Expense);
        Assert.Equal(100m, march.NetProfit);
    }


    [PostgresFact]
    public async Task Core_financial_reports_fail_closed_on_an_unmatched_reversal_pointer()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var debitAccountId = Guid.NewGuid();
        var creditAccountId = Guid.NewGuid();
        var originalId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Reversal integrity reporting company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31)
            });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = debitAccountId, CompanyId = companyId, Code = "1000", Name = "Cash", Type = GlAccountType.Asset, Currency = "USD" },
                new GlAccount { Id = creditAccountId, CompanyId = companyId, Code = "4000", Name = "Revenue", Type = GlAccountType.Income, Currency = "USD" });
            seed.JournalEntries.AddRange(
                new JournalEntry
                {
                    Id = originalId, CompanyId = companyId, PeriodId = periodId, EntryNo = "REV-REPORT-001",
                    EntryDate = new DateTime(2026, 12, 10), Source = JournalSource.Manual,
                    Reference = "REV-REPORT-001", Status = JournalStatus.Posted
                },
                new JournalEntry
                {
                    CompanyId = companyId, PeriodId = periodId, EntryNo = "REV-REPORT-001-BAD",
                    EntryDate = new DateTime(2026, 12, 11), Source = JournalSource.Manual,
                    Reference = "REV-REPORT-001", Status = JournalStatus.Posted, ReversalOfId = originalId
                });
            seed.JournalLines.AddRange(
                new JournalLine { JournalEntryId = originalId, GlAccountId = debitAccountId, Debit = 50m, Currency = "USD", ExchangeRate = 1m, BaseDebit = 50m },
                new JournalLine { JournalEntryId = originalId, GlAccountId = creditAccountId, Credit = 50m, Currency = "USD", ExchangeRate = 1m, BaseCredit = 50m });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId);
        var reports = new ReportingService(context);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            reports.GetTrialBalanceAsync(companyId, new DateTime(2026, 12, 31)));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            reports.GetIncomeStatementAsync(companyId, new DateTime(2026, 12, 1), new DateTime(2026, 12, 31)));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            reports.GetFinancialTrendAsync(companyId, new DateTime(2026, 12, 1), new DateTime(2026, 12, 31)));
    }

    [PostgresFact]
    public async Task Financial_statement_and_trend_services_reject_missing_or_reversed_periods()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.Companies.Add(new Company
            {
                Id = companyId, Name = "Reporting validation company",
                BaseCurrency = "USD", FunctionalCurrency = "USD"
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId);
        var reports = new ReportingService(context);
        var later = new DateTime(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc);
        var earlier = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            reports.GetIncomeStatementAsync(companyId, later, earlier));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            reports.GetIncomeStatementAsync(companyId, default, later));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            reports.GetFinancialTrendAsync(companyId, later, earlier));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            reports.GetFinancialTrendAsync(companyId, earlier, default));
    }

    [PostgresFact]
    public async Task Financial_reports_reject_posted_lines_using_another_companys_gl_account()
    {
        await using var db = await TestDb.CreateAsync();
        var companyA = Guid.NewGuid(); var companyB = Guid.NewGuid();
        var period = Guid.NewGuid(); var cash = Guid.NewGuid(); var foreignIncome = Guid.NewGuid();
        await using (var seed = db.NewContext(null))
        {
            seed.Companies.AddRange(
                new Company { Id = companyA, Name = "Ledger owner A", BaseCurrency = "USD", FunctionalCurrency = "USD" },
                new Company { Id = companyB, Name = "Ledger owner B", BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.AccountingPeriods.Add(new AccountingPeriod { Id = period, CompanyId = companyA,
                Year = 2026, PeriodNo = 1, StartDate = new DateTime(2026,1,1), EndDate = new DateTime(2026,12,31) });
            seed.GlAccounts.AddRange(
                new GlAccount { Id = cash, CompanyId = companyA, Code = "1000", Name = "Cash", Type = GlAccountType.Asset, Currency = "USD" },
                new GlAccount { Id = foreignIncome, CompanyId = companyB, Code = "4000", Name = "Foreign income", Type = GlAccountType.Income, Currency = "USD" });
            var journal = new JournalEntry { CompanyId = companyA, PeriodId = period, EntryNo = "FOREIGN-GL-LINE",
                EntryDate = new DateTime(2026,6,30), Source = JournalSource.Manual, Status = JournalStatus.Posted };
            seed.JournalEntries.Add(journal);
            seed.JournalLines.AddRange(
                new JournalLine { JournalEntryId = journal.Id, GlAccountId = cash, Debit = 100m, BaseDebit = 100m, Currency = "USD", ExchangeRate = 1m },
                new JournalLine { JournalEntryId = journal.Id, GlAccountId = foreignIncome, Credit = 100m, BaseCredit = 100m, Currency = "USD", ExchangeRate = 1m });
            await seed.SaveChangesAsync();
        }
        await using var context = db.NewContext(companyA);
        var reports = new ReportingService(context);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            reports.GetTrialBalanceAsync(companyA, new DateTime(2026,6,30)));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            reports.GetIncomeStatementAsync(companyA, new DateTime(2026,6,1), new DateTime(2026,6,30)));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            reports.GetFinancialTrendAsync(companyA, new DateTime(2026,6,1), new DateTime(2026,6,30)));
    }

}
