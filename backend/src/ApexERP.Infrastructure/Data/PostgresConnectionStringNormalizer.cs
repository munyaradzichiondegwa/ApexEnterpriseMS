using System;
using System.Collections.Generic;
using System.Linq;
using Npgsql;

namespace ApexERP.Infrastructure.Data;

/// <summary>
/// Converts standard PostgreSQL connection URIs to Npgsql keyword/value strings
/// without logging or exposing the supplied credential.
/// </summary>
public static class PostgresConnectionStringNormalizer
{
    private static readonly IReadOnlyDictionary<string, string> UriOptions =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["sslmode"] = "SSL Mode",
            ["channel_binding"] = "Channel Binding",
            ["application_name"] = "Application Name",
            ["connect_timeout"] = "Timeout",
            ["sslrootcert"] = "Root Certificate",
            ["sslcert"] = "SSL Certificate",
            ["sslkey"] = "SSL Key",
            ["sslpassword"] = "SSL Password"
        };

    public static string Normalize(string? value, bool requireSsl)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException("ConnectionStrings:Default is not configured.");

        var input = value.Trim();
        if (!input.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) &&
            !input.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                return new NpgsqlConnectionStringBuilder(input).ConnectionString;
            }
            catch
            {
                throw new InvalidOperationException(
                    "ConnectionStrings:Default is not a valid Npgsql keyword/value connection string. The supplied value was omitted.");
            }
        }

        try
        {
            if (!Uri.TryCreate(input, UriKind.Absolute, out var uri) ||
                (uri.Scheme != "postgres" && uri.Scheme != "postgresql") ||
                string.IsNullOrWhiteSpace(uri.Host) ||
                !string.IsNullOrEmpty(uri.Fragment))
            {
                throw new InvalidOperationException("Invalid PostgreSQL URI structure.");
            }

            var escapedUserInfo = uri.UserInfo;
            var separator = escapedUserInfo.IndexOf(':');
            var username = Uri.UnescapeDataString(
                separator < 0 ? escapedUserInfo : escapedUserInfo[..separator]);
            var password = separator < 0
                ? string.Empty
                : Uri.UnescapeDataString(escapedUserInfo[(separator + 1)..]);
            var database = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/'));

            if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(database))
                throw new InvalidOperationException("PostgreSQL URI must specify a username and database.");

            var builder = new NpgsqlConnectionStringBuilder
            {
                Host = uri.Host,
                Port = uri.IsDefaultPort || uri.Port <= 0 ? 5432 : uri.Port,
                Database = database,
                Username = username,
                Password = password
            };

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var query = uri.Query.TrimStart('?');
            foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var equals = pair.IndexOf('=');
                var key = Decode(equals < 0 ? pair : pair[..equals]).ToLowerInvariant();
                var optionValue = Decode(equals < 0 ? string.Empty : pair[(equals + 1)..]);

                if (!UriOptions.TryGetValue(key, out var builderKey) || !seen.Add(key))
                    throw new InvalidOperationException("PostgreSQL URI contains an unsupported or duplicate option.");

                if (key == "sslmode")
                    optionValue = NormalizeSslMode(optionValue);

                builder[builderKey] = optionValue;
            }

            if (!seen.Contains("sslmode"))
                builder["SSL Mode"] = requireSsl ? "Require" : "Prefer";

            if (requireSsl)
            {
                var sslMode = Convert.ToString(builder["SSL Mode"], System.Globalization.CultureInfo.InvariantCulture);
                if (sslMode is not ("Require" or "VerifyCA" or "VerifyFull"))
                    throw new InvalidOperationException("Production PostgreSQL connections must require TLS.");
            }

            return builder.ConnectionString;
        }
        catch (InvalidOperationException)
        {
            throw new InvalidOperationException(
                "ConnectionStrings:Default contains an invalid or unsupported PostgreSQL URI. The supplied value was omitted.");
        }
        catch
        {
            throw new InvalidOperationException(
                "ConnectionStrings:Default could not be safely converted from PostgreSQL URI format. The supplied value was omitted.");
        }
    }

    private static string Decode(string value) =>
        Uri.UnescapeDataString(value.Replace("+", " ", StringComparison.Ordinal));

    private static string NormalizeSslMode(string value) =>
        value.Trim().ToLowerInvariant() switch
        {
            "disable" => "Disable",
            "allow" => "Allow",
            "prefer" => "Prefer",
            "require" => "Require",
            "verify-ca" or "verifyca" => "VerifyCA",
            "verify-full" or "verifyfull" => "VerifyFull",
            _ => throw new InvalidOperationException("Unsupported PostgreSQL SSL mode.")
        };
}
