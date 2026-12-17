using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace ApexERP.Tests;

public sealed class GrantIndirectCostFunctionalCurrencyIntegrationTests
{
    [PostgresFact]
    public async Task Indirect_cost_recovery_uses_functional_currency_for_base_currency_costs()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var donorId = Guid.NewGuid();
        var grantId = Guid.NewGuid();
        var expenseId = Guid.NewGuid();
        var incomeId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var sourceJournalId = Guid.NewGuid();
        var recoveryDate = new DateTime(2026, 11, 30);

        await using (var seed = db.NewContext(null))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId, Name = "Grant functional-currency tenant", IsActive = true
            });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Grant functional-currency company",
                FunctionalCurrency = "ZWG", BaseCurrency = "ZWG", IsActive = true
            });
            seed.Customers.Add(new Customer
            {
                Id = donorId, CompanyId = companyId, Code = "DONOR-FX",
                Name = "Grant donor", Currency = "ZWG", IsActive = true
            });
            seed.GlAccounts.AddRange(
                new GlAccount
                {
                    Id = expenseId, CompanyId = companyId, Code = "6100",
                    Name = "Indirect cost expense", Type = GlAccountType.Expense, IsActive = true
                },
                new GlAccount
                {
                    Id = incomeId, CompanyId = companyId, Code = "4100",
                    Name = "Overhead recovery income", Type = GlAccountType.Income, IsActive = true
                });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 11,
                StartDate = new DateTime(2026, 11, 1), EndDate = recoveryDate,
                Status = PeriodStatus.Open
            });
            seed.Grants.Add(new Grant
            {
                Id = grantId, CompanyId = companyId, GrantNo = "GRANT-ZWG-001",
                Title = "Functional currency grant", DonorCustomerId = donorId,
                AwardAmount = 1000m, Currency = "USD",
                StartDate = new DateTime(2026, 1, 1), EndDate = new DateTime(2026, 12, 31),
                IndirectCostRatePct = 10m, RestrictionsJson = "{}", EnforceRestriction = true,
                Status = GrantStatus.Active
            });
            seed.JournalEntries.Add(new JournalEntry
            {
                Id = sourceJournalId, CompanyId = companyId, EntryNo = "GRANT-DIRECT-COST-001",
                Description = "Direct grant costs", EntryDate = new DateTime(2026, 11, 15),
                PeriodId = periodId, Source = JournalSource.Manual, Status = JournalStatus.Posted
            });
            seed.JournalLines.AddRange(
                new JournalLine
                {
                    JournalEntryId = sourceJournalId, GlAccountId = expenseId, GrantId = grantId,
                    Debit = 100m, Credit = 0m, Currency = "ZWG", ExchangeRate = 1m,
                    BaseDebit = 100m, BaseCredit = 0m
                },
                new JournalLine
                {
                    JournalEntryId = sourceJournalId, GlAccountId = incomeId, GrantId = grantId,
                    Debit = 0m, Credit = 100m, Currency = "ZWG", ExchangeRate = 1m,
                    BaseDebit = 0m, BaseCredit = 100m
                });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, tenantId: tenantId);
        var gl = new GlPostingService(context, new AuditService(context), new JournalControlOptions());
        var grants = new GrantService(context, gl, new TaxComplianceService(context));

        var recovery = await grants.CalculateAndPostIndirectCostRecoveryAsync(
            companyId, grantId, recoveryDate, expenseId, incomeId);

        var postedLines = await context.JournalLines
            .Where(x => x.JournalEntryId == recovery.Id)
            .ToListAsync();
        Assert.Equal(2, postedLines.Count);
        Assert.All(postedLines, line =>
        {
            Assert.Equal("ZWG", line.Currency);
            Assert.Equal(1m, line.ExchangeRate);
        });
        Assert.Equal(10m, postedLines.Sum(x => x.BaseDebit));
        Assert.Equal(10m, postedLines.Sum(x => x.BaseCredit));
    }
}
