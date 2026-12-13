using ApexERP.API.Services;
using Xunit;

namespace ApexERP.Tests;

public sealed class OperationsWorkerCallbackSecurityTests
{
    [Theory]
    [InlineData("1700000000", 1700000000, true)]
    [InlineData("1699999700", 1700000000, true)]
    [InlineData("1700000300", 1700000000, true)]
    [InlineData("1699999699", 1700000000, false)]
    [InlineData("1700000301", 1700000000, false)]
    [InlineData("", 1700000000, false)]
    [InlineData("not-a-timestamp", 1700000000, false)]
    [InlineData("-1", 1700000000, false)]
    [InlineData("9223372036854775807", 1700000000, false)]
    [InlineData("-9223372036854775808", 1700000000, false)]
    public void Timestamp_validation_rejects_malformed_stale_future_and_overflow_values(
        string timestamp, long nowEpochSeconds, bool expected)
    {
        Assert.Equal(expected, OperationsWorkerCallbackSecurity.IsTimestampValid(
            timestamp, nowEpochSeconds, out _));
    }

    [Fact]
    public void Timestamp_validation_returns_the_parsed_epoch_for_a_valid_timestamp()
    {
        Assert.True(OperationsWorkerCallbackSecurity.IsTimestampValid(
            "1700000000", 1700000000, out var epoch));
        Assert.Equal(1700000000, epoch);
    }
}
