using Xunit;

namespace ApexERP.Tests;

[CollectionDefinition("Authenticated API host", DisableParallelization = true)]
public sealed class AuthenticatedApiHostCollection { }

internal sealed class ApiHostTestEnvironment : IDisposable
{
    private readonly Dictionary<string, string?> _previous = new(StringComparer.Ordinal);

    public ApiHostTestEnvironment(IReadOnlyDictionary<string, string?> values)
    {
        var effectiveValues = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var pair in values) effectiveValues[pair.Key] = pair.Value;
        effectiveValues["ASPNETCORE_ENVIRONMENT"] = "Development";
        effectiveValues["DOTNET_ENVIRONMENT"] = "Development";
        foreach (var pair in effectiveValues)
        {
            _previous[pair.Key] = Environment.GetEnvironmentVariable(pair.Key);
            Environment.SetEnvironmentVariable(pair.Key, pair.Value);
        }
    }

    public void Dispose()
    {
        foreach (var pair in _previous)
            Environment.SetEnvironmentVariable(pair.Key, pair.Value);
    }
}
