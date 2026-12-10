using ApexERP.Infrastructure.Data;
using Npgsql;
using Xunit;

namespace ApexERP.Tests;

public sealed class PostgresConnectionStringNormalizerTests
{
    [Fact]
    public void PostgreSql_uri_is_converted_to_npgsql_keyword_value_format_without_changing_credentials()
    {
        const string uri = "postgresql://apex_app:p%40ss%3Bword%3Atail@db.example.test:5432/apex?sslmode=require&application_name=ApexERP";

        var normalized = PostgresConnectionStringNormalizer.Normalize(uri, requireSsl: true);
        var builder = new NpgsqlConnectionStringBuilder(normalized);

        Assert.Equal("db.example.test", builder.Host);
        Assert.Equal(5432, builder.Port);
        Assert.Equal("apex", builder.Database);
        Assert.Equal("apex_app", builder.Username);
        Assert.Equal("p@ss;word:tail", builder.Password);
        Assert.Equal("Require", builder.SslMode.ToString());
        Assert.Equal("ApexERP", builder.ApplicationName);
        Assert.DoesNotContain("postgresql://", normalized, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Production_uri_without_sslmode_defaults_to_required_tls()
    {
        var normalized = PostgresConnectionStringNormalizer.Normalize(
            "postgres://app:secret@db.example.test/ledger", requireSsl: true);
        var builder = new NpgsqlConnectionStringBuilder(normalized);

        Assert.Equal("Require", builder.SslMode.ToString());
        Assert.Equal("secret", builder.Password);
    }

    [Theory]
    [InlineData("prefer")]
    [InlineData("allow")]
    [InlineData("disable")]
    public void Production_uri_rejects_non_tls_or_downgrade_ssl_modes(string sslMode)
    {
        var uri = $"postgres://app:secret@db.example.test/ledger?sslmode={sslMode}";

        var exception = Assert.Throws<InvalidOperationException>(
            () => PostgresConnectionStringNormalizer.Normalize(uri, requireSsl: true));

        Assert.DoesNotContain("secret", exception.Message);
        Assert.DoesNotContain(uri, exception.Message);
    }

    [Fact]
    public void Unsupported_uri_options_fail_without_echoing_the_uri_or_password()
    {
        const string uri = "postgres://app:secret@db.example.test/ledger?sslmode=require&unknown=secret-value";

        var exception = Assert.Throws<InvalidOperationException>(
            () => PostgresConnectionStringNormalizer.Normalize(uri, requireSsl: true));

        Assert.DoesNotContain("secret", exception.Message);
        Assert.DoesNotContain(uri, exception.Message);
        Assert.DoesNotContain("unknown", exception.Message);
    }

    [Fact]
    public void Existing_npgsql_keyword_value_connection_string_is_preserved()
    {
        const string connection = "Host=db.example.test;Port=5432;Database=ledger;Username=app;Password=secret;SSL Mode=Require";

        var normalized = PostgresConnectionStringNormalizer.Normalize(connection, requireSsl: true);
        var builder = new NpgsqlConnectionStringBuilder(normalized);

        Assert.Equal("db.example.test", builder.Host);
        Assert.Equal("ledger", builder.Database);
        Assert.Equal("secret", builder.Password);
        Assert.Equal("Require", builder.SslMode.ToString());
    }
}
