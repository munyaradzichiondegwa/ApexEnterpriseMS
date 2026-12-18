namespace ApexERP.Tests;

[CollectionDefinition("Authenticated API host", DisableParallelization = true)]
public sealed class AuthenticatedApiHostCollection { }

internal sealed class ApiHostTestEnvironment : IDisposable
{
    private readonly Dictionary<string, string?> _previous = new(StringComparer.Ordinal);

    public ApiHostTestEnvironment(IReadOnlyDictionary<string, string?> values)
    {
        foreach (var pair in values)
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
