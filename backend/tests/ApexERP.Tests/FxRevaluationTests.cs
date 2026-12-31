using ApexERP.Application.Services;
using ApexERP.Domain.Entities;
using System.Globalization;
using Xunit;

namespace ApexERP.Tests;

public sealed class FxRevaluationTests
{
    [Theory]
    [InlineData("100", "100", "1.1", "10")]
    [InlineData("1000", "1200", "1.1", "-100")]
    [InlineData("-1000", "-1000", "1.1", "-100")]
    [InlineData("-1000", "-1200", "1.1", "100")]
    [InlineData("-100", "-100", "1.1", "-10")]
    [InlineData("100", "110", "1.1", "0")]
    [InlineData("0", "0", "1.1", "0")]
    [InlineData("0", "12.34", "1.1", "-12.34")]
    [InlineData("0", "-12.34", "1.1", "12.34")]
    [InlineData("100", "100", "0.9", "-10")]
    public void Monetary_item_revaluation_uses_closing_rate(
        string foreignBalance, string carryingAmount, string closingRate, string expected)
    {
        static decimal D(string value) => decimal.Parse(value, CultureInfo.InvariantCulture);
        Assert.Equal(D(expected), FxRevaluationService.CalculateAdjustment(
            D(foreignBalance), D(carryingAmount), D(closingRate)));
    }

    [Fact]
    public void Effective_rate_selection_ignores_unapproved_or_unreferenced_rates()
    {
        var unapproved = new ExchangeRate
        {
            Id = Guid.NewGuid(), FromCurrency = "EUR", ToCurrency = "USD",
            RateDate = new DateTime(2026, 1, 2), Rate = 1.25m,
            RateSource = "RBZ", SourceReference = "RBZ-2026-01-02"
        };
        var unreferenced = new ExchangeRate
        {
            Id = Guid.NewGuid(), FromCurrency = "EUR", ToCurrency = "USD",
            RateDate = new DateTime(2026, 1, 2), Rate = 1.26m,
            RateSource = "RBZ", ApprovedBy = Guid.NewGuid(),
            ApprovedAt = new DateTime(2026, 1, 2, 12, 0, 0, DateTimeKind.Utc)
        };

        Assert.Null(ExchangeRateResolver.SelectEffectiveRate(
            new[] { unapproved, unreferenced }, Array.Empty<ExchangeRate>(),
            new DateTime(2026, 1, 2)));
    }

    [Theory]
    [InlineData(null, 7)]
    [InlineData("", 7)]
    [InlineData("7", 7)]
    [InlineData("0", 0)]
    [InlineData("30", 30)]
    public void Fx_rate_maximum_age_uses_a_shared_validated_default(string? configuredValue, int expected)
    {
        Assert.Equal(expected, ExchangeRateResolver.ResolveMaximumAgeDays(configuredValue));
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("seven")]
    public void Fx_rate_maximum_age_rejects_invalid_configuration(string configuredValue)
    {
        Assert.Throws<InvalidOperationException>(() =>
            ExchangeRateResolver.ResolveMaximumAgeDays(configuredValue));
    }

    [Fact]
    public void Revaluation_rejects_non_positive_closing_rates()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            FxRevaluationService.CalculateAdjustment(100m, 100m, 0m));
    }
    [Fact]
    public void Effective_rate_selection_uses_newest_quote_even_when_it_is_inverse()
    {
        var direct = new ExchangeRate
        {
            Id = Guid.NewGuid(), FromCurrency = "EUR", ToCurrency = "USD",
            RateDate = new DateTime(2026, 1, 1), Rate = 1.10m, RateSource = "RBZ", SourceReference = "RBZ-2026-01-01", ApprovedBy = Guid.NewGuid(), ApprovedAt = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc)
        };
        var inverse = new ExchangeRate
        {
            Id = Guid.NewGuid(), FromCurrency = "USD", ToCurrency = "EUR",
            RateDate = new DateTime(2026, 1, 2), Rate = 0.80m,
            RateSource = "Reserve Bank of Zimbabwe", SourceReference = "RBZ daily rate bulletin 2026-01-02",
            ApprovedBy = Guid.NewGuid(), ApprovedAt = new DateTime(2026, 1, 2, 12, 0, 0, DateTimeKind.Utc)
        };

        var selected = ExchangeRateResolver.SelectEffectiveRate(
            new[] { direct }, new[] { inverse }, new DateTime(2026, 1, 2));

        Assert.NotNull(selected);
        Assert.True(selected.IsInverse);
        Assert.Equal(inverse.Id, selected.Rate.Id);
        Assert.Equal("Reserve Bank of Zimbabwe", selected.Rate.RateSource);
        Assert.Equal("RBZ daily rate bulletin 2026-01-02", selected.Rate.SourceReference);
    }

    [Fact]
    public void Same_day_manual_override_takes_precedence_over_system_rate_regardless_of_direction()
    {
        var systemDirect = new ExchangeRate
        {
            Id = Guid.NewGuid(), FromCurrency = "EUR", ToCurrency = "USD",
            RateDate = new DateTime(2026, 1, 2), Rate = 1.10m, RateSource = "RBZ", SourceReference = "RBZ-2026-01-02", ApprovedBy = Guid.NewGuid(), ApprovedAt = new DateTime(2026, 1, 2, 12, 0, 0, DateTimeKind.Utc)
        };
        var manualInverse = new ExchangeRate
        {
            Id = Guid.NewGuid(), FromCurrency = "USD", ToCurrency = "EUR",
            RateDate = new DateTime(2026, 1, 2), Rate = 0.82m, IsManualOverride = true, RateSource = "Approved manual override", SourceReference = "FX-OVERRIDE-001", ApprovedBy = Guid.NewGuid(), ApprovedAt = new DateTime(2026, 1, 2, 12, 0, 0, DateTimeKind.Utc)
        };

        var selected = ExchangeRateResolver.SelectEffectiveRate(
            new[] { systemDirect }, new[] { manualInverse }, new DateTime(2026, 1, 2));

        Assert.NotNull(selected);
        Assert.True(selected.IsInverse);
        Assert.True(selected.Rate.IsManualOverride);
    }

    [Fact]
    public void Same_day_manual_direct_quote_wins_a_full_tie_and_future_rates_are_ignored()
    {
        var manualDirect = new ExchangeRate
        {
            Id = Guid.NewGuid(), FromCurrency = "EUR", ToCurrency = "USD",
            RateDate = new DateTime(2026, 1, 2), Rate = 1.20m, IsManualOverride = true, RateSource = "Approved manual override", SourceReference = "FX-OVERRIDE-002", ApprovedBy = Guid.NewGuid(), ApprovedAt = new DateTime(2026, 1, 2, 12, 0, 0, DateTimeKind.Utc)
        };
        var manualInverse = new ExchangeRate
        {
            Id = Guid.NewGuid(), FromCurrency = "USD", ToCurrency = "EUR",
            RateDate = new DateTime(2026, 1, 2), Rate = 0.83m, IsManualOverride = true, RateSource = "Approved manual override", SourceReference = "FX-OVERRIDE-003", ApprovedBy = Guid.NewGuid(), ApprovedAt = new DateTime(2026, 1, 2, 12, 0, 0, DateTimeKind.Utc)
        };
        var future = new ExchangeRate
        {
            Id = Guid.NewGuid(), FromCurrency = "EUR", ToCurrency = "USD",
            RateDate = new DateTime(2026, 1, 3), Rate = 1.30m, IsManualOverride = true, RateSource = "Approved manual override", SourceReference = "FX-OVERRIDE-004", ApprovedBy = Guid.NewGuid(), ApprovedAt = new DateTime(2026, 1, 3, 12, 0, 0, DateTimeKind.Utc)
        };

        var selected = ExchangeRateResolver.SelectEffectiveRate(
            new[] { manualDirect, future }, new[] { manualInverse }, new DateTime(2026, 1, 2));

        Assert.NotNull(selected);
        Assert.False(selected.IsInverse);
        Assert.Equal(manualDirect.Id, selected.Rate.Id);
    }

    [Fact]
    public void Same_day_manual_override_wins_even_when_system_quote_has_a_later_timestamp()
    {
        var systemRate = new ExchangeRate
        {
            Id = Guid.NewGuid(), FromCurrency = "EUR", ToCurrency = "USD",
            RateDate = new DateTime(2026, 1, 2, 16, 30, 0, DateTimeKind.Utc), Rate = 1.10m,
            RateSource = "RBZ", SourceReference = "RBZ-2026-01-02", ApprovedBy = Guid.NewGuid(),
            ApprovedAt = new DateTime(2026, 1, 2, 12, 0, 0, DateTimeKind.Utc)
        };
        var manualOverride = new ExchangeRate
        {
            Id = Guid.NewGuid(), FromCurrency = "EUR", ToCurrency = "USD",
            RateDate = new DateTime(2026, 1, 2, 9, 0, 0, DateTimeKind.Utc),
            Rate = 1.12m, IsManualOverride = true, RateSource = "Approved manual override",
            SourceReference = "FX-OVERRIDE-005", ApprovedBy = Guid.NewGuid(),
            ApprovedAt = new DateTime(2026, 1, 2, 12, 0, 0, DateTimeKind.Utc)
        };

        var selected = ExchangeRateResolver.SelectEffectiveRate(
            new[] { systemRate, manualOverride }, Array.Empty<ExchangeRate>(),
            new DateTime(2026, 1, 2, 23, 59, 0, DateTimeKind.Utc));

        Assert.NotNull(selected);
        Assert.Equal(manualOverride.Id, selected.Rate.Id);
        Assert.True(selected.Rate.IsManualOverride);
    }

}
