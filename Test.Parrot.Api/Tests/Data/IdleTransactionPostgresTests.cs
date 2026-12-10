using Npgsql;
using Parrot.Infrastructure.Data;
using Test.Parrot.Api.Tests.Services.Integrations;
using Xunit;

namespace Test.Parrot.Api.Tests.Data;

/// <summary>
/// Against a real Postgres (PARROT_TEST_POSTGRES): the services' connections carry the idle-in-transaction timeout,
/// the check finds a session left idle in a transaction and names its service, and Postgres ends such a session.
/// Nothing is written: the sessions only open transactions on the server's own database.
/// </summary>
public class IdleTransactionPostgresTests
{
    private static string Server => Environment.GetEnvironmentVariable("PARROT_TEST_POSTGRES")!;

    // Each test its own pool (a distinct name), so a session ended by the server isn't handed to another test.
    private static string Connection(string application, string? options = null)
    {
        NpgsqlConnectionStringBuilder builder = new(Server) { ApplicationName = application, Pooling = false };
        if (options is not null)
        {
            builder.Options = options;
        }

        return builder.ConnectionString;
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task A_hardened_connection_has_the_timeout_set_on_the_server()
    {
        await using NpgsqlConnection connection = new(PostgresConnections.Harden(Connection("parrot-test-timeout"), "ignored", 2));
        await connection.OpenAsync();
        await using NpgsqlCommand show = new("SHOW idle_in_transaction_session_timeout", connection);

        Assert.Equal("1min", await show.ExecuteScalarAsync());
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task The_check_finds_a_session_idle_in_a_transaction_and_names_its_service()
    {
        string name = "parrot-test-idle-" + Guid.NewGuid().ToString("N")[..8];
        await using NpgsqlConnection stuck = new(Connection(name));
        await stuck.OpenAsync();
        await using NpgsqlTransaction tx = await stuck.BeginTransactionAsync();
        await using (NpgsqlCommand work = new("SELECT 1", stuck, tx))
        {
            await work.ExecuteScalarAsync();
        }

        int stuckPid = stuck.ProcessID;
        await Task.Delay(TimeSpan.FromSeconds(2));

        await using NpgsqlConnection watcher = new(Connection("parrot-test-watcher"));
        IReadOnlyList<IdleTransaction> found = await IdleTransactions.FindAsync(watcher, TimeSpan.FromSeconds(1));

        IdleTransaction idle = Assert.Single(found, f => f.Pid == stuckPid);
        Assert.Equal((name, "idle in transaction"), (idle.Application, idle.State));
        Assert.True(idle.IdleSeconds >= 1 && idle.OpenSeconds >= idle.IdleSeconds);
        Assert.Contains("SELECT 1", idle.LastQuery);

        // A busy session isn't one: committed, it's gone from the list.
        await tx.CommitAsync();
        Assert.DoesNotContain(await IdleTransactions.FindAsync(watcher, TimeSpan.Zero), f => f.Pid == stuckPid);
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task Postgres_ends_a_session_left_idle_in_a_transaction_past_its_timeout()
    {
        // The timeout the services get, shortened to a second so the test doesn't wait a minute.
        NpgsqlConnectionStringBuilder shortened = new(Connection("parrot-test-ended"));
        PostgresConnections.EndIdleTransactions(shortened, 1);
        await using NpgsqlConnection stuck = new(shortened.ConnectionString);
        await stuck.OpenAsync();
        await using NpgsqlTransaction tx = await stuck.BeginTransactionAsync();
        await using (NpgsqlCommand work = new("SELECT 1", stuck, tx))
        {
            await work.ExecuteScalarAsync();
        }

        await Task.Delay(TimeSpan.FromSeconds(3));

        // The server has ended it: the next statement fails, and nothing is left holding locks.
        await using NpgsqlCommand next = new("SELECT 1", stuck, tx);
        await Assert.ThrowsAnyAsync<Exception>(() => next.ExecuteScalarAsync());
        await using NpgsqlConnection watcher = new(Connection("parrot-test-watcher"));
        Assert.DoesNotContain(await IdleTransactions.FindAsync(watcher, TimeSpan.Zero), f => f.Application == "parrot-test-ended");
    }
}
