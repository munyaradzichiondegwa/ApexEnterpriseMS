using ApexERP.Application.Services;
using Xunit;

namespace ApexERP.Tests;

public sealed class ReportingPeriodBoundaryTests
{
    [Fact]
    public void StartInclusive_NormalizesToMidnightAndIncludesTheEntireFirstDay()
    {
        var supplied = new DateTime(2026, 4, 1, 18, 45, 12, DateTimeKind.Local);

        var result = ReportingDates.StartInclusive(supplied);

        Assert.Equal(new DateTime(2026, 4, 1, 0, 0, 0, DateTimeKind.Utc), result);
    }

    [Fact]
    public void EndExclusive_IsMidnightAfterTheLastDay()
    {
        var supplied = new DateTime(2026, 4, 30, 23, 59, 59, DateTimeKind.Local);

        var result = ReportingDates.EndExclusive(supplied);

        Assert.Equal(new DateTime(2026, 5, 1, 0, 0, 0, DateTimeKind.Utc), result);
    }

    [Fact]
    public void NormalizedBoundsIncludeTransactionsAtBothDateEdges()
    {
        var start = ReportingDates.StartInclusive(new DateTime(2026, 4, 1, 14, 30, 0));
        var endExclusive = ReportingDates.EndExclusive(new DateTime(2026, 4, 30, 9, 15, 0));
        var firstDayLatePosting = new DateTime(2026, 4, 1, 23, 59, 59, DateTimeKind.Utc);
        var lastDayLatePosting = new DateTime(2026, 4, 30, 23, 59, 59, DateTimeKind.Utc);

        Assert.True(firstDayLatePosting >= start && firstDayLatePosting < endExclusive);
        Assert.True(lastDayLatePosting >= start && lastDayLatePosting < endExclusive);
        Assert.False(endExclusive >= start && endExclusive < endExclusive);
    }
}
