using ApexERP.Domain.Entities;

namespace ApexERP.Application.Services;

/// <summary>
/// Selects the most recent effective direct or inverse exchange rate. At the same effective
/// date a manual override wins; a direct quote wins only when source and date are otherwise tied.
/// </summary>
public sealed record SelectedExchangeRate(ExchangeRate Rate, bool IsInverse);

public static class ExchangeRateResolver
{
    public static int ResolveMaximumAgeDays(string? configuredValue)
    {
        if (string.IsNullOrWhiteSpace(configuredValue)) return 7;
        if (!int.TryParse(configuredValue, out var days) || days < 0)
            throw new InvalidOperationException("The configured FX rate maximum age must be a valid non-negative whole number of days.");
        return days;
    }

    public static bool IsApprovedRate(ExchangeRate rate) =>
        rate.Rate > 0m &&
        !string.IsNullOrWhiteSpace(rate.FromCurrency) &&
        rate.FromCurrency.Trim().Length == 3 &&
        !string.IsNullOrWhiteSpace(rate.ToCurrency) &&
        rate.ToCurrency.Trim().Length == 3 &&
        !string.Equals(rate.FromCurrency.Trim(), rate.ToCurrency.Trim(), StringComparison.OrdinalIgnoreCase) &&
        rate.ApprovedBy.HasValue && rate.ApprovedAt.HasValue &&
        !string.IsNullOrWhiteSpace(rate.RateSource) &&
        !string.Equals(rate.RateSource.Trim(), "Unspecified", StringComparison.OrdinalIgnoreCase) &&
        !string.IsNullOrWhiteSpace(rate.SourceReference);

    public static SelectedExchangeRate? SelectEffectiveRate(
        IEnumerable<ExchangeRate> directRates,
        IEnumerable<ExchangeRate> inverseRates,
        DateTime effectiveOn)
    {
        return directRates.Select(rate => new SelectedExchangeRate(rate, false))
            .Concat(inverseRates.Select(rate => new SelectedExchangeRate(rate, true)))
            .Where(candidate => IsApprovedRate(candidate.Rate) &&
                candidate.Rate.RateDate.Date <= effectiveOn.Date)
            .OrderByDescending(candidate => candidate.Rate.RateDate.Date)
            .ThenByDescending(candidate => candidate.Rate.IsManualOverride)
            .ThenBy(candidate => candidate.IsInverse)
            .ThenBy(candidate => candidate.Rate.Id)
            .FirstOrDefault();
    }
}
