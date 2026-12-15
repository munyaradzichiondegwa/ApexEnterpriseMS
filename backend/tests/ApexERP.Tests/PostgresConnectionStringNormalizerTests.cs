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
    public void Rls_rewrites_pooled_neon_uri_to_direct_endpoint_without_changing_credentials()
    {
        const string uri = "postgresql://apex_app:p%40ss%3Bword@ep-example-pooler.c-2.us-east-1.aws.neon.tech:5432/neondb?sslmode=require";

        var normalized = PostgresConnectionStringNormalizer.Normalize(uri, requireSsl: true, requireDirectConnection: true);
        var builder = new NpgsqlConnectionStringBuilder(normalized);

        Assert.Equal("ep-example.c-2.us-east-1.aws.neon.tech", builder.Host);
        Assert.Equal("apex_app", builder.Username);
        Assert.Equal("p@ss;word", builder.Password);
        Assert.Equal("Require", builder.SslMode.ToString());
    }

    [Fact]
    public void Rls_disabled_preserves_neon_pooled_endpoint()
    {
        const string uri = "postgresql://apex_app:secret@ep-example-pooler.c-2.us-east-1.aws.neon.tech:5432/neondb?sslmode=require";

        var normalized = PostgresConnectionStringNormalizer.Normalize(uri, requireSsl: true);
        var builder = new NpgsqlConnectionStringBuilder(normalized);

        Assert.Equal("ep-example-pooler.c-2.us-east-1.aws.neon.tech", builder.Host);
    }

    [Fact]
    public void Rls_rewrites_pooled_neon_keyword_connection_string_to_direct_endpoint()
    {
        const string connection = "Host=ep-example-pooler.c-2.us-east-1.aws.neon.tech;Database=ledger;Username=apex_app;Password=secret;SSL Mode=Require";

        var normalized = PostgresConnectionStringNormalizer.Normalize(connection, requireSsl: true, requireDirectConnection: true);
        var builder = new NpgsqlConnectionStringBuilder(normalized);

        Assert.Equal("ep-example.c-2.us-east-1.aws.neon.tech", builder.Host);
        Assert.Equal("secret", builder.Password);
    }

    [Fact]
    public void Rls_keeps_an_already_direct_neon_endpoint_unchanged()
    {
        const string connection = "Host=ep-example.c-2.us-east-1.aws.neon.tech;Database=ledger;Username=apex_app;Password=secret;SSL Mode=Require";

        var normalized = PostgresConnectionStringNormalizer.Normalize(connection, requireSsl: true, requireDirectConnection: true);
        var builder = new NpgsqlConnectionStringBuilder(normalized);

        Assert.Equal("ep-example.c-2.us-east-1.aws.neon.tech", builder.Host);
    }

    [Fact]
    public void Rls_rejects_unknown_pooled_host_instead_of_silently_using_it()
    {
        const string connection = "Host=db-pooler.example.test;Database=ledger;Username=apex_app;Password=secret;SSL Mode=Require";

        var exception = Assert.Throws<InvalidOperationException>(
            () => PostgresConnectionStringNormalizer.Normalize(connection, requireSsl: true, requireDirectConnection: true));

        Assert.DoesNotContain("secret", exception.Message);
        Assert.DoesNotContain(connection, exception.Message);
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
