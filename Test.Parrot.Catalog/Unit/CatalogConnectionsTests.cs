using Npgsql;
using Parrot.Catalog.Infrastructure.Data;
using Parrot.Catalog.Infrastructure.Tenancy;
using Xunit;

namespace Test.Parrot.Catalog.Unit;

/// <summary>The catalog's pools share the platform's Postgres, so each is capped and named whatever host runs it.</summary>
public class CatalogConnectionsTests
{
    private const string Plain = "Host=db;Database=parrot;Username=catalog_writer_app;Password=secret";

    [Fact]
    public void A_plain_connection_string_gets_a_capped_named_pool()
    {
        NpgsqlConnectionStringBuilder built = new(CatalogConnections.Harden(Plain, "catalog-api:writer", CatalogConnections.WriterPoolSize));

        Assert.Equal(("catalog-api:writer", 8, 60), (built.ApplicationName, built.MaxPoolSize, built.ConnectionIdleLifetime));
    }

    [Fact]
    public void What_the_host_set_is_kept_and_the_result_is_still_safe_for_tenant_settings()
    {
        string tuned = Plain + ";Maximum Pool Size=4;Application Name=writer-2";

        string built = CatalogConnections.Harden(tuned, "catalog-api:writer", CatalogConnections.WriterPoolSize);

        Assert.Equal(("writer-2", 4), (new NpgsqlConnectionStringBuilder(built).ApplicationName, new NpgsqlConnectionStringBuilder(built).MaxPoolSize));
        TenantConnectionInterceptor.AssertSafe(built, "Writer");
    }

    [Fact]
    public void Postgres_ends_a_catalog_session_left_idle_inside_a_transaction_unless_the_host_says_otherwise()
    {
        NpgsqlConnectionStringBuilder plain = new(CatalogConnections.Harden(Plain, "catalog-api:writer", CatalogConnections.WriterPoolSize));
        Assert.Equal("-c idle_in_transaction_session_timeout=60000", plain.Options);

        string own = CatalogConnections.Harden(Plain + ";Options=-c idle_in_transaction_session_timeout=5000", "catalog-relay", CatalogConnections.RelayPoolSize);
        Assert.Equal("-c idle_in_transaction_session_timeout=5000", new NpgsqlConnectionStringBuilder(own).Options);
        TenantConnectionInterceptor.AssertSafe(own, "Relay");
    }

    [Fact]
    public void The_catalog_pools_take_the_23_connections_the_platform_budget_allows_them()
    {
        // Writer, reader and migrator in catalog-api, a relay in-process there and one standalone.
        int catalog = CatalogConnections.WriterPoolSize + CatalogConnections.ReaderPoolSize + CatalogConnections.MigratorPoolSize
            + (2 * CatalogConnections.RelayPoolSize);

        Assert.True(catalog <= 23, $"The catalog could open {catalog} connections; the platform budget gives it 23.");
    }
}
