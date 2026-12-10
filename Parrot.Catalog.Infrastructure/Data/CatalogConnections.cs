using Npgsql;

namespace Parrot.Catalog.Infrastructure.Data;

/// <summary>
/// The catalog's pools share the Parrot database with the rest of the platform, so each is capped, named and lets
/// idle connections go after a minute (the same policy as Parrot.Infrastructure's PostgresConnections; the catalog
/// doesn't reference that project). Values the connection string sets itself win: a Maximum Pool Size other than
/// 100, a Connection Idle Lifetime other than 300 or any Application Name are kept.
///
/// As there, Postgres ends a session left idle inside a transaction for <see cref="IdleInTransactionSeconds"/>, so
/// a stuck one can't hold locks or a pool slot (an idle_in_transaction_session_timeout in the string's Options wins).
/// </summary>
public static class CatalogConnections
{
    private const int NpgsqlDefaultMaxPoolSize = 100;
    private const int NpgsqlDefaultIdleLifetimeSeconds = 300;

    public const int WriterPoolSize = 8;
    public const int ReaderPoolSize = 8;
    public const int RelayPoolSize = 3;

    /// <summary>How long a session may sit idle inside a transaction before Postgres ends it.</summary>
    public const int IdleInTransactionSeconds = 60;

    /// <summary>Migrations run once at startup on one connection.</summary>
    public const int MigratorPoolSize = 1;

    public static string Harden(string connectionString, string applicationName, int maxPoolSize)
    {
        NpgsqlConnectionStringBuilder builder = new(connectionString);
        if (string.IsNullOrEmpty(builder.ApplicationName))
        {
            builder.ApplicationName = applicationName;
        }

        if (builder.MaxPoolSize == NpgsqlDefaultMaxPoolSize)
        {
            builder.MaxPoolSize = maxPoolSize;
        }

        if (builder.ConnectionIdleLifetime == NpgsqlDefaultIdleLifetimeSeconds)
        {
            builder.ConnectionIdleLifetime = 60;
        }

        if (builder.MinPoolSize > builder.MaxPoolSize)
        {
            builder.MinPoolSize = builder.MaxPoolSize;
        }

        string startup = builder.Options ?? string.Empty;
        if (!startup.Contains("idle_in_transaction_session_timeout", StringComparison.OrdinalIgnoreCase))
        {
            builder.Options = $"{startup} -c idle_in_transaction_session_timeout={IdleInTransactionSeconds * 1000}".Trim();
        }

        return builder.ConnectionString;
    }
}
