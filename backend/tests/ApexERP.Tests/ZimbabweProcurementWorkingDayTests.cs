using ApexERP.Application.Services;
using Xunit;

namespace ApexERP.Tests;

public sealed class ZimbabweProcurementWorkingDayTests
{
    private static IReadOnlyDictionary<int, IReadOnlyCollection<DateOnly>> Calendar2026()
    {
        DateOnly[] holidays =
        {
            new(2026, 1, 1), new(2026, 2, 21),
            new(2026, 4, 3), new(2026, 4, 4), new(2026, 4, 5), new(2026, 4, 6),
            new(2026, 4, 18), new(2026, 5, 1), new(2026, 5, 25),
            new(2026, 8, 10), new(2026, 8, 11), new(2026, 9, 15),
            new(2026, 12, 22), new(2026, 12, 25), new(2026, 12, 26)
        };
        return new Dictionary<int, IReadOnlyCollection<DateOnly>>
        {
            [2026] = holidays
        };
    }

    [Fact]
    public void Twenty_working_days_exclude_weekends_and_all_2026_public_holidays()
    {
        var result = ZimbabweProcurementWorkingDayCalculator.AddWorkingDays(
            new DateOnly(2026, 9, 10), 20, Calendar2026());

        Assert.Equal(new DateOnly(2026, 10, 9), result);
    }

    [Fact]
    public void Forty_working_days_are_calculated_for_national_and_international_competition()
    {
        var result = ZimbabweProcurementWorkingDayCalculator.AddWorkingDays(
            new DateOnly(2026, 9, 10), 40, Calendar2026());

        Assert.Equal(new DateOnly(2026, 11, 6), result);
    }

    [Fact]
    public void Triggering_gazette_publication_date_is_excluded_from_the_count()
    {
        var result = ZimbabweProcurementWorkingDayCalculator.AddWorkingDays(
            new DateOnly(2026, 1, 1), 15, Calendar2026());

        Assert.Equal(new DateOnly(2026, 1, 22), result);
    }

    [Fact]
    public void Calculation_fails_closed_when_a_required_year_has_no_approved_calendar()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            ZimbabweProcurementWorkingDayCalculator.AddWorkingDays(
                new DateOnly(2026, 12, 15), 20, Calendar2026()));

        Assert.Contains("2027", ex.Message);
    }

    [Fact]
    public void Fourteen_day_procurement_standstill_skips_weekends_and_uses_the_approved_calendar()
    {
        var result = ZimbabweProcurementWorkingDayCalculator.AddWorkingDays(
            new DateOnly(2026, 12, 1), 14, Calendar2026());

        Assert.Equal(new DateOnly(2026, 12, 21), result);
    }

    [Fact]
    public void Zero_or_negative_working_day_period_is_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            ZimbabweProcurementWorkingDayCalculator.AddWorkingDays(
                new DateOnly(2026, 1, 1), 0, Calendar2026()));
    }
}
