using Npgsql;

namespace Dagforge.Infrastructure.Persistence;

/// <summary>
/// Normalizes PostgreSQL connection strings so both Npgsql key/value strings
/// and Neon-style <c>postgresql://</c> URLs can be supplied via configuration.
/// </summary>
public static class PostgresConnectionString
{
    /// <summary>
    /// Converts <c>postgres://</c> / <c>postgresql://</c> URLs into the
    /// key/value form Npgsql expects. Key/value strings pass through untouched.
    /// </summary>
    /// <param name="value">Connection string or URL.</param>
    /// <exception cref="ArgumentException">When the value is empty or malformed.</exception>
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("A PostgreSQL connection string is required.", nameof(value));
        }

        var trimmed = value.Trim();
        if (!trimmed.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase)
            && !trimmed.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }

        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri))
        {
            throw new ArgumentException("The PostgreSQL URL is malformed.", nameof(value));
        }

        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.IsDefaultPort ? 5432 : uri.Port,
            Database = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/')),
        };

        var userInfo = uri.UserInfo.Split(':', 2);
        if (userInfo[0].Length > 0)
        {
            builder.Username = Uri.UnescapeDataString(userInfo[0]);
        }

        if (userInfo.Length > 1)
        {
            builder.Password = Uri.UnescapeDataString(userInfo[1]);
        }

        foreach (var parameter in uri.Query.TrimStart('?').Split(
                     '&',
                     StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = parameter.Split('=', 2);
            if (pair.Length != 2)
            {
                continue;
            }

            var key = Uri.UnescapeDataString(pair[0]);
            var parameterValue = Uri.UnescapeDataString(pair[1]);

            switch (key.ToLowerInvariant())
            {
                case "sslmode":
                    builder.SslMode = Enum.Parse<SslMode>(parameterValue, ignoreCase: true);
                    break;
                case "channel_binding":
                    builder.ChannelBinding = Enum.Parse<ChannelBinding>(parameterValue, ignoreCase: true);
                    break;
                case "application_name":
                    builder.ApplicationName = parameterValue;
                    break;
                case "connect_timeout":
                    if (int.TryParse(parameterValue, out var seconds))
                    {
                        builder.Timeout = seconds;
                    }

                    break;
            }
        }

        return builder.ConnectionString;
    }
}
