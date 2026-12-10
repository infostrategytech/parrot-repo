using System.Data.Common;

namespace Parrot.Infrastructure.Data;

/// <summary>A session sitting idle inside an open transaction, as pg_stat_activity shows it.</summary>
/// <param name="Application">The Application Name its pool set (parrot-api, parrot-worker:…, catalog-api:writer…).</param>
/// <param name="IdleSeconds">How long since its last statement finished.</param>
/// <param name="OpenSeconds">How long its transaction has been open.</param>
/// <param name="LastQuery">The start of the last statement it ran (parameters are placeholders, not values).</param>
public sealed record IdleTransaction(int Pid, string Application, string User, string State, int IdleSeconds, int OpenSeconds, string LastQuery);

/// <summary>
/// Finds sessions on this database that are idle inside a transaction: each holds its locks and a pool slot while
/// it waits. Postgres ends them after PostgresConnections.IdleInTransactionSeconds; this says who they were before
/// it does. Only sessions the querying role may see are listed (all of them for a superuser or pg_read_all_stats).
/// </summary>
public static class IdleTransactions
{
    private const string Query = """
        SELECT pid,
               coalesce(application_name, ''),
               coalesce(usename, ''),
               state,
               floor(extract(epoch FROM now() - state_change))::int,
               floor(extract(epoch FROM now() - coalesce(xact_start, state_change)))::int,
               left(coalesce(query, ''), 200)
        FROM pg_stat_activity
        WHERE datname = current_database()
          AND state IN ('idle in transaction', 'idle in transaction (aborted)')
          AND state_change < now() - make_interval(secs => @seconds)
          AND pid <> pg_backend_pid()
        ORDER BY state_change
        """;

    public static async Task<IReadOnlyList<IdleTransaction>> FindAsync(DbConnection connection, TimeSpan idleFor, CancellationToken ct = default)
    {
        bool opened = false;
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync(ct);
            opened = true;
        }

        try
        {
            await using DbCommand command = connection.CreateCommand();
            command.CommandText = Query;
            DbParameter seconds = command.CreateParameter();
            seconds.ParameterName = "seconds";
            seconds.Value = idleFor.TotalSeconds;
            command.Parameters.Add(seconds);

            List<IdleTransaction> found = [];
            await using DbDataReader reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                found.Add(new IdleTransaction(
                    reader.GetInt32(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                    reader.GetInt32(4), reader.GetInt32(5), reader.GetString(6)));
            }

            return found;
        }
        finally
        {
            if (opened)
            {
                await connection.CloseAsync();
            }
        }
    }
}
