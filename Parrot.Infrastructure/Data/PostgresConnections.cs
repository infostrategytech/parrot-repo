using Npgsql;

namespace Parrot.Infrastructure.Data;

/// <summary>
/// Every process opens its own Npgsql pool per connection string, and Npgsql lets each grow to 100 connections,
/// as many as Postgres allows in all by default. With several services on one database a busy minute could ask
/// for many times the server's limit. So each service caps its own pool, names itself (so pg_stat_activity shows
/// who holds what) and lets idle connections go after a minute rather than five.
/// Values the connection string sets itself win: a Maximum Pool Size other than 100, a Connection Idle Lifetime
/// other than 300 or any Application Name are kept, so a host can still tune a service without a release.
///
/// A connection left idle inside an open transaction (work that awaited something slow, or forgot to commit) keeps
/// its locks and its pool slot until it's closed. Each connection asks Postgres to end such a session after
/// <see cref="IdleInTransactionSeconds"/>: the transaction rolls back, the locks go, and the pool drops the broken
/// connection. A connection string that sets idle_in_transaction_session_timeout itself (in Options) keeps its own.
/// </summary>
public static class PostgresConnections
{
    private const int NpgsqlDefaultMaxPoolSize = 100;
    private const int NpgsqlDefaultIdleLifetimeSeconds = 300;
    public const int IdleLifetimeSeconds = 60;

    /// <summary>How long a session may sit idle inside a transaction before Postgres ends it.</summary>
    public const int IdleInTransactionSeconds = 60;

    /// <summary>The API: one pool for requests and the singletons that create short-lived contexts.</summary>
    public const int ApiPoolSize = 30;

    /// <summary>The gRPC service: read-only lookups for Omni-AI.</summary>
    public const int GrpcPoolSize = 10;

    /// <summary>
    /// Each MessageProcessor process. Its loops each use one connection at a time, so 8 covers a process running
    /// every role; split into four processes the workers can still hold no more than 32 between them.
    /// </summary>
    public const int WorkerPoolSize = 8;

    public static string Harden(string? connectionString, string applicationName, int maxPoolSize)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException($"{applicationName}: the Postgres connection string is not set.");
        }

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
            builder.ConnectionIdleLifetime = IdleLifetimeSeconds;
        }

        if (builder.MinPoolSize > builder.MaxPoolSize)
        {
            builder.MinPoolSize = builder.MaxPoolSize;
        }

        EndIdleTransactions(builder, IdleInTransactionSeconds);
        return builder.ConnectionString;
    }

    /// <summary>Adds idle_in_transaction_session_timeout to the startup Options, unless they set it already.</summary>
    public static void EndIdleTransactions(NpgsqlConnectionStringBuilder builder, int seconds)
    {
        string options = builder.Options ?? string.Empty;
        if (options.Contains("idle_in_transaction_session_timeout", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        builder.Options = $"{options} -c idle_in_transaction_session_timeout={seconds * 1000}".Trim();
    }
}
