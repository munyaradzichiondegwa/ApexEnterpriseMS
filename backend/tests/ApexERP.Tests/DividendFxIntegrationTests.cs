using Xunit;
using ApexERP.Domain.Common;
using ApexERP.Application.Services;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace ApexERP.Tests;

public class DividendFxIntegrationTests
{
    [PostgresFact]
    public async Task Dividend_declaration_uses_transaction_date_fx_and_defaults_to_functional_currency()
    {
        await using var db = await TestDb.CreateAsync();
        var companyId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var retainedEarningsId = Guid.NewGuid();
        var dividendsPayableId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var declarationDate = new DateTime(2026, 12, 20);

        await using (var seed = db.NewContext(companyId, tenantId: companyId))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation { Id = companyId, Name = "Test tenant" });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = companyId, Name = "Dividend FX company",
                BaseCurrency = "ZWG", FunctionalCurrency = "ZWG"
            });
            seed.AccountingPeriods.Add(new AccountingPeriod
            {
                Id = periodId, CompanyId = companyId, Year = 2026, PeriodNo = 12,
                StartDate = new DateTime(2026, 12, 1), EndDate = new DateTime(2026, 12, 31),
                Status = PeriodStatus.Open
            });
            seed.GlAccounts.AddRange(
                new GlAccount
                {
                    Id = retainedEarningsId, CompanyId = companyId, Code = "3200",
                    Name = "Retained earnings", Type = GlAccountType.Equity,
                    Currency = "ZWG", IsActive = true, IsPostable = true
                },
                new GlAccount
                {
                    Id = dividendsPayableId, CompanyId = companyId, Code = "2300",
                    Name = "Dividends payable", Type = GlAccountType.Liability,
                    Currency = "ZWG", IsActive = true, IsPostable = true
                });
            seed.ExchangeRates.Add(new ExchangeRate
            {
                CompanyId = companyId, FromCurrency = "USD", ToCurrency = "ZWG",
                RateDate = declarationDate, Rate = 26m,
                RateSource = "Approved transaction-date spot rate",
                SourceReference = "DIVIDEND-FX-2026-12-20", ApprovedBy = Guid.NewGuid(), ApprovedAt = declarationDate.AddHours(12)
            });
            await seed.SaveChangesAsync();
        }

        await using var context = db.NewContext(companyId, userId, companyId);
        var audit = new AuditService(context);
        var gl = new GlPostingService(context, audit, new JournalControlOptions());
        var dividends = new DividendService(context, gl, audit);

        var foreign = await dividends.DeclareAsync(companyId, declarationDate, 100m, "USD",
            retainedEarningsId, dividendsPayableId);
        var foreignJournal = await context.JournalEntries.Include(x => x.Lines)
            .SingleAsync(x => x.Id == foreign.DeclarationJournalEntryId!.Value);
        Assert.Equal("USD", foreign.Currency);
        Assert.Equal(2, foreignJournal.Lines.Count);
        Assert.All(foreignJournal.Lines, line =>
        {
            Assert.Equal("USD", line.Currency);
            Assert.Equal(26m, line.ExchangeRate);
        });
        Assert.Equal(2600m, foreignJournal.Lines.Sum(x => x.BaseDebit));
        Assert.Equal(2600m, foreignJournal.Lines.Sum(x => x.BaseCredit));

        var functional = await dividends.DeclareAsync(companyId, declarationDate, 50m, null,
            retainedEarningsId, dividendsPayableId);
        var functionalJournal = await context.JournalEntries.Include(x => x.Lines)
            .SingleAsync(x => x.Id == functional.DeclarationJournalEntryId!.Value);
        Assert.Equal("ZWG", functional.Currency);
        Assert.All(functionalJournal.Lines, line =>
        {
            Assert.Equal("ZWG", line.Currency);
            Assert.Equal(1m, line.ExchangeRate);
        });
        Assert.Equal(50m, functionalJournal.Lines.Sum(x => x.BaseDebit));
        Assert.Equal(50m, functionalJournal.Lines.Sum(x => x.BaseCredit));
    }
}
