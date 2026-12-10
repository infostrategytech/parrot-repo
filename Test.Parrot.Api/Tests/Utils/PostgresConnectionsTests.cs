using Npgsql;
using Parrot.Infrastructure.Data;
using Xunit;

namespace Test.Parrot.Api.Tests.Utils;

// Several services share one Postgres whose limit is 100 in all; each must cap its own pool whatever host it runs on.
public class PostgresConnectionsTests
{
    private const string Plain = "Host=db;Port=5432;Database=parrot;Username=postgres;Password=secret";

    [Fact]
    public void A_plain_connection_string_gets_a_capped_named_pool_that_lets_idle_connections_go()
    {
        NpgsqlConnectionStringBuilder built = new(PostgresConnections.Harden(Plain, "parrot-api", PostgresConnections.ApiPoolSize));

        Assert.Equal(("parrot-api", 30, 60), (built.ApplicationName, built.MaxPoolSize, built.ConnectionIdleLifetime));
        Assert.Equal(("db", "parrot", "postgres", "secret"), (built.Host, built.Database, built.Username, built.Password));
    }

    [Fact]
    public void What_the_host_set_in_the_connection_string_is_kept()
    {
        string tuned = Plain + ";Maximum Pool Size=12;Connection Idle Lifetime=120;Application Name=api-blue";

        NpgsqlConnectionStringBuilder built = new(PostgresConnections.Harden(tuned, "parrot-api", PostgresConnections.ApiPoolSize));

        Assert.Equal(("api-blue", 12, 120), (built.ApplicationName, built.MaxPoolSize, built.ConnectionIdleLifetime));
    }

    [Fact]
    public void A_minimum_above_the_cap_is_brought_down_to_it_rather_than_refused_at_first_connect()
    {
        NpgsqlConnectionStringBuilder built = new(PostgresConnections.Harden(Plain + ";Minimum Pool Size=20", "parrot-worker:all", PostgresConnections.WorkerPoolSize));

        Assert.Equal((8, 8), (built.MinPoolSize, built.MaxPoolSize));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    public void No_connection_string_is_refused_naming_the_service(string? missing)
    {
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => PostgresConnections.Harden(missing, "parrot-grpc", 10));

        Assert.Contains("parrot-grpc", error.Message);
    }

    [Fact]
    public void Postgres_is_asked_to_end_a_session_left_idle_inside_a_transaction()
    {
        NpgsqlConnectionStringBuilder built = new(PostgresConnections.Harden(Plain, "parrot-api", PostgresConnections.ApiPoolSize));

        Assert.Equal("-c idle_in_transaction_session_timeout=60000", built.Options);
    }

    [Fact]
    public void Startup_options_the_host_set_are_kept_and_its_own_timeout_wins()
    {
        NpgsqlConnectionStringBuilder other = new(PostgresConnections.Harden(Plain + ";Options=-c statement_timeout=5000", "parrot-api", 30));
        Assert.Equal("-c statement_timeout=5000 -c idle_in_transaction_session_timeout=60000", other.Options);

        NpgsqlConnectionStringBuilder own = new(PostgresConnections.Harden(Plain + ";Options=-c idle_in_transaction_session_timeout=0", "parrot-api", 30));
        Assert.Equal("-c idle_in_transaction_session_timeout=0", own.Options);
    }

    [Fact]
    public void The_parrot_services_leave_the_catalog_room_under_postgres_default_limit()
    {
        // API + gRPC + up to four worker processes. The catalog's pools (writer, reader, migrator, relays) take 23 more,
        // checked in CatalogConnectionsTests; Postgres keeps 3 of its 100 for superusers.
        int parrot = PostgresConnections.ApiPoolSize + PostgresConnections.GrpcPoolSize + (4 * PostgresConnections.WorkerPoolSize);

        Assert.True(parrot + 23 <= 97, $"Pools could open {parrot + 23} connections; Postgres allows 97 to applications by default.");
    }
}
