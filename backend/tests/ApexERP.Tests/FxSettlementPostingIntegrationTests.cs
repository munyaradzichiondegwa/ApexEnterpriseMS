using ApexERP.Application.Services;
using ApexERP.Domain.Entities;
using ApexERP.Infrastructure.Data;
using Xunit;

namespace ApexERP.Tests;

public sealed class FxSettlementPostingIntegrationTests
{
    [PostgresFact]
    public async Task Rate_resolution_uses_effective_inverse_and_rejects_future_or_stale_rates()
    {
        await using var db = await TestDb.CreateAsync();
        var company = Guid.NewGuid();
        var date = new DateTime(2026, 12, 20);
        await using (var seed = db.NewContext(company))
        {
            seed.Companies.Add(new Company { Id = company, Name = "FX settlement",
                BaseCurrency = "USD", FunctionalCurrency = "USD" });
            seed.ExchangeRates.AddRange(
                new ExchangeRate { CompanyId = company, FromCurrency = "USD", ToCurrency = "EUR",
                    RateDate = date.AddDays(-1), Rate = 0.8m, RateSource = "test" },
                new ExchangeRate { CompanyId = company, FromCurrency = "EUR", ToCurrency = "USD",
                    RateDate = date.AddDays(1), Rate = 2m, RateSource = "future" });
            await seed.SaveChangesAsync();
        }
        await using var ctx = db.NewContext(company);
        Assert.Equal(1.25m, await FxSettlementPosting.RateAsync(ctx, company, "EUR", "USD", date, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            FxSettlementPosting.RateAsync(ctx, company, "EUR", "USD", date.AddDays(8), default));
        Assert.Equal(1m, await FxSettlementPosting.RateAsync(ctx, company, "USD", "USD", date, default));
    }
}
