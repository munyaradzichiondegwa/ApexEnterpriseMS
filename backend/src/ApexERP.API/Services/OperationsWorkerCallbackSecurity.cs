using System.Globalization;

namespace ApexERP.API.Services;

/// <summary>Validation rules for unauthenticated, HMAC-authenticated operations-worker callbacks.</summary>
public static class OperationsWorkerCallbackSecurity
{
    public const int TimestampToleranceSeconds = 300;

    public static bool IsTimestampValid(string? timestamp, long nowEpochSeconds, out long epochSeconds)
    {
        epochSeconds = 0;
        if (!long.TryParse(timestamp, NumberStyles.None, CultureInfo.InvariantCulture, out epochSeconds))
            return false;

        // Range comparisons avoid Math.Abs(long.MinValue) overflow on attacker-controlled input.
        return epochSeconds >= nowEpochSeconds - TimestampToleranceSeconds &&
               epochSeconds <= nowEpochSeconds + TimestampToleranceSeconds;
    }
}
