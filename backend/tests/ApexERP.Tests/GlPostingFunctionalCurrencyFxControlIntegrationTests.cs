using Microsoft.EntityFrameworkCore;
using ApexERP.Application.Services;
using ApexERP.Domain.Common;
using ApexERP.Domain.Entities;
using Xunit;

namespace ApexERP.Tests;

public sealed class GlPostingFunctionalCurrencyFxControlIntegrationTests
{
    [PostgresFact]
    public async Task Fx_controls_use_functional_currency_support_inverse_quotes_and_post_rounding_in_functional_currency()
    {
        await using var db = await TestDb.CreateAsync();
        var tenantId = Guid.NewGuid();
        var companyId = Guid.NewGuid();
        var periodId = Guid.NewGuid();
        var foreignAccountId = Guid.NewGuid();
        var functionalAccountId = Guid.NewGuid();
        var roundingAccountId = Guid.NewGuid();
        var entryDate = new DateTime(2026, 12, 29);

        await using (var seed = db.NewContext(companyId, tenantId: tenantId))
        {
            seed.CustomerOrganisations.Add(new CustomerOrganisation
            {
                Id = tenantId, Name = "Functional currency FX controls tenant"
            });
            seed.Companies.Add(new Company
            {
                Id = companyId, TenantId = tenantId, Name = "Functional currency FX controls",
                BaseCurrency = "USD", FunctionalCurrency = "ZWG", FiscalYearStartMonth = 1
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
                    Id = foreignAccountId, CompanyId = companyId, Code = "1200",
                    Name = "EUR receivable", Type = GlAccountType.Asset, Currency = "EUR",
                    IsActive = true, IsPostable = true
                },
                new GlAccount
                {
                    Id = functionalAccountId, CompanyId = companyId, Code = "4000",
                    Name = "Functional currency clearing", Type = GlAccountType.Income, Currency = "ZWG",
                    IsActive = true, IsPostable = true
                },
                new GlAccount
                {
                    Id = roundingAccountId, CompanyId = companyId, Code = "6999",
                    Name = "Functional currency rounding", Type = GlAccountType.Expense, Currency = "ZWG",
                    IsActive = true, IsPostable = true
                });
            seed.ExchangeRates.AddRange(
                new ExchangeRate
                {
                    CompanyId = companyId, FromCurrency = "EUR", ToCurrency = "ZWG",
                    RateDate = entryDate, Rate = 35m, RateSource = "Functional-currency test quote",
                    SourceReference = "FX-FUNCTIONAL-2026-12-29", ApprovedBy = Guid.NewGuid(), ApprovedAt = entryDate.AddHours(12)
                },
                new ExchangeRate
                {
                    CompanyId = companyId, FromCurrency = "EUR", ToCurrency = "USD",
                    RateDate = entryDate, Rate = 1.1m, RateSource = "Presentation-currency decoy quote",
                    SourceReference = "FX-PRESENTATION-2026-12-29", ApprovedBy = Guid.NewGuid(), ApprovedAt = entryDate.AddHours(12)
                });
            await seed.SaveChangesAsync();

            var settings = new SettingsService(seed);
            await settings.SetAsync(companyId, "gl.fx.rateTolerancePct", "0.5", null);
            await settings.SetAsync(companyId, "gl.fx.rateMaxAgeDays", "7", null);
            await settings.SetAsync(companyId, "gl.fx.roundingAccountId", roundingAccountId.ToString("D"), null);
            await settings.SetAsync(companyId, "gl.fx.roundingTolerance", "0.05", null);
        }

        async Task<JournalEntry> PostAsync(string reference, Guid? costCentreId = null,
            Guid? fundCentreId = null, Guid? grantId = null, Guid? taxCodeId = null)
        {
            await using var context = db.NewContext(companyId, tenantId: tenantId);
            var gl = new GlPostingService(context, new AuditService(context), new JournalControlOptions());
            return await gl.PostAsync(companyId, entryDate, JournalSource.Manual,
                "Functional-currency FX control regression", reference,
                new[]
                {
                    new GlLineRequest(foreignAccountId, 10m, 0m, "EUR", 35m,
                        CostCentreId: costCentreId, FundCentreId: fundCentreId,
                        GrantId: grantId, TaxCodeId: taxCodeId),
                    new GlLineRequest(functionalAccountId, 0m, 349.99m, "ZWG", 1m)
                });
        }

        var invalidCostCentre = await Assert.ThrowsAsync<InvalidOperationException>(
            () => PostAsync("GL-INVALID-COST-CENTRE", costCentreId: Guid.NewGuid()));
        Assert.Contains("cost centre must belong", invalidCostCentre.Message);

        var invalidFundCentre = await Assert.ThrowsAsync<InvalidOperationException>(
            () => PostAsync("GL-INVALID-FUND-CENTRE", fundCentreId: Guid.NewGuid()));
        Assert.Contains("fund centre must belong", invalidFundCentre.Message);

        var invalidGrant = await Assert.ThrowsAsync<InvalidOperationException>(
            () => PostAsync("GL-INVALID-GRANT", grantId: Guid.NewGuid()));
        Assert.Contains("grant must belong", invalidGrant.Message);

        var invalidTaxCode = await Assert.ThrowsAsync<InvalidOperationException>(
            () => PostAsync("GL-INVALID-TAX-CODE", taxCodeId: Guid.NewGuid()));
        Assert.Contains("tax code must belong", invalidTaxCode.Message);

        var directQuoteJournal = await PostAsync("FX-FUNCTIONAL-DIRECT");
        var directRoundingLine = Assert.Single(directQuoteJournal.Lines.Where(x => x.GlAccountId == roundingAccountId));
        Assert.Equal("ZWG", directRoundingLine.Currency);
        Assert.Equal(0m, directRoundingLine.Debit);
        Assert.Equal(0.01m, directRoundingLine.Credit);
        Assert.Equal(0.01m, directRoundingLine.BaseCredit);
        Assert.Equal(3, directQuoteJournal.Lines.Count);

        await using (var rates = db.NewContext(companyId, tenantId: tenantId))
        {
            var direct = await rates.ExchangeRates.SingleAsync(x =>
                x.CompanyId == companyId && x.FromCurrency == "EUR" && x.ToCurrency == "ZWG");
            rates.ExchangeRates.Remove(direct);
            rates.ExchangeRates.Add(new ExchangeRate
            {
                CompanyId = companyId, FromCurrency = "ZWG", ToCurrency = "EUR",
                RateDate = entryDate, Rate = 1m / 35m, RateSource = "Inverse functional-currency test quote",
                SourceReference = "FX-FUNCTIONAL-INVERSE-2026-12-29", ApprovedBy = Guid.NewGuid(), ApprovedAt = entryDate.AddHours(12)
            });
            await rates.SaveChangesAsync();
        }

        var inverseQuoteJournal = await PostAsync("FX-FUNCTIONAL-INVERSE");
        var inverseRoundingLine = Assert.Single(inverseQuoteJournal.Lines.Where(x => x.GlAccountId == roundingAccountId));
        Assert.Equal("ZWG", inverseRoundingLine.Currency);
        Assert.Equal(0.01m, inverseRoundingLine.Credit);

        await using (var config = db.NewContext(companyId, tenantId: tenantId))
        {
            var settings = new SettingsService(config);
            await settings.SetAsync(companyId, "gl.fx.rateTolerancePct", "not-a-number", null);
        }
        var invalidRateTolerance = await Assert.ThrowsAsync<InvalidOperationException>(
            () => PostAsync("FX-INVALID-RATE-TOLERANCE"));
        Assert.Contains("valid non-negative percentage", invalidRateTolerance.Message);

        await using (var config = db.NewContext(companyId, tenantId: tenantId))
        {
            var settings = new SettingsService(config);
            await settings.SetAsync(companyId, "gl.fx.rateTolerancePct", "0.5", null);
            await settings.SetAsync(companyId, "gl.fx.rateMaxAgeDays", "-1", null);
        }
        var invalidRateAge = await Assert.ThrowsAsync<InvalidOperationException>(
            () => PostAsync("FX-INVALID-RATE-AGE"));
        Assert.Contains("valid non-negative whole number", invalidRateAge.Message);

        await using (var config = db.NewContext(companyId, tenantId: tenantId))
        {
            var settings = new SettingsService(config);
            await settings.SetAsync(companyId, "gl.fx.rateMaxAgeDays", "7", null);
            await settings.SetAsync(companyId, "gl.fx.roundingTolerance", "-0.01", null);
        }
        var invalidRoundingTolerance = await Assert.ThrowsAsync<InvalidOperationException>(
            () => PostAsync("FX-INVALID-ROUNDING-TOLERANCE"));
        Assert.Contains("valid non-negative amount", invalidRoundingTolerance.Message);

        await using (var config = db.NewContext(companyId, tenantId: tenantId))
        {
            var settings = new SettingsService(config);
            await settings.SetAsync(companyId, "gl.fx.roundingTolerance", "0.05", null);
            var account = await config.GlAccounts.SingleAsync(x => x.Id == roundingAccountId);
            account.Type = GlAccountType.Asset;
            await config.SaveChangesAsync();
        }
        var invalidRoundingAccount = await Assert.ThrowsAsync<InvalidOperationException>(
            () => PostAsync("FX-INVALID-ROUNDING-ACCOUNT"));
        Assert.Contains("Income or Expense", invalidRoundingAccount.Message);

        await using (var config = db.NewContext(companyId, tenantId: tenantId))
        {
            var account = await config.GlAccounts.SingleAsync(x => x.Id == roundingAccountId);
            account.Type = GlAccountType.Expense;
            await config.SaveChangesAsync();
        }

        await using (var rates = db.NewContext(companyId, tenantId: tenantId))
        {
            var inverse = await rates.ExchangeRates.SingleAsync(x =>
                x.CompanyId == companyId && x.FromCurrency == "ZWG" && x.ToCurrency == "EUR");
            rates.ExchangeRates.Remove(inverse);
            await rates.SaveChangesAsync();
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => PostAsync("FX-BASE-CURRENCY-MUST-NOT-FALLBACK"));
    }
}
