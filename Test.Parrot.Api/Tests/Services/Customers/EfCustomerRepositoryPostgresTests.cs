using Microsoft.EntityFrameworkCore;
using Npgsql;
using Parrot.Application.Customers;
using Parrot.Application.Models;
using Parrot.Domain.Entities;
using Parrot.Infrastructure.Customers;
using Parrot.Infrastructure.Data;
using Test.Parrot.Api.Tests.Services.Integrations;

namespace Test.Parrot.Api.Tests.Services.Customers;

// The customer list's channel limit in SQL must match CustomerReach.Reaches.
// Run against a disposable database: see PARROT_TEST_POSTGRES.
public sealed class EfCustomerRepositoryPostgresTests : IAsyncLifetime
{
    private readonly string _database = "parrot_test_" + Guid.NewGuid().ToString("N");
    private DbContextOptions<ApplicationDbContext>? _options;

    public async Task InitializeAsync()
    {
        string? server = Environment.GetEnvironmentVariable("PARROT_TEST_POSTGRES");
        if (server is null) return;
        _options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(new NpgsqlConnectionStringBuilder(server) { Database = _database }.ConnectionString).Options;
        await using ApplicationDbContext db = new(_options);
        await db.Database.EnsureCreatedAsync();
        db.Users.Add(new ApplicationUser { Id = "owner", UserName = "owner@example.com", Email = "owner@example.com" });
        db.Workspaces.Add(new Workspace { Id = "ws-1", OwnerId = "owner" });
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        if (_options is null) return;
        await using ApplicationDbContext db = new(_options);
        await db.Database.EnsureDeletedAsync();
    }

    private sealed class Contexts(DbContextOptions<ApplicationDbContext> options) : IDbContextFactory<ApplicationDbContext>
    {
        public ApplicationDbContext CreateDbContext() => new(options);
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task ListAsync_LimitedTeammate_SeesWritersOnTheirConnectionsAndHandAddedOnTheirChannels()
    {
        Guid mine = Guid.NewGuid();
        Guid theirs = Guid.NewGuid();
        await using (ApplicationDbContext db = new(_options!))
        {
            db.Customers.AddRange(
                Manual("Added WhatsApp", "WhatsApp"),
                Manual("Added Instagram", "instagram"),
                Manual("Added no channel", null),
                Writer("Wrote here", mine),
                Writer("Wrote elsewhere", theirs),
                Writer("Added WhatsApp then wrote elsewhere", theirs, "whatsapp"));
            await db.SaveChangesAsync();
        }

        EfCustomerRepository repository = new(new Contexts(_options!));
        CustomerReach reach = new(new HashSet<Guid> { mine }, new HashSet<string> { "whatsapp" });

        (List<Customer> items, int total) = await repository.ListAsync("ws-1", null, null, null, 0, 20, reach, default);

        Assert.Equal(["Added WhatsApp", "Wrote here"], items.Select(c => c.Name).Order());
        Assert.Equal(2, total);
    }

    private static Customer Manual(string name, string? platform) => new()
    {
        WorkspaceId = "ws-1", Name = name, ChannelPlatform = platform, ChannelIdentifier = "+2348012345678",
    };

    private static Customer Writer(string name, Guid connectionId, string? platform = null) => new()
    {
        WorkspaceId = "ws-1", Name = name, ChannelPlatform = platform, LastSeenAt = DateTime.UtcNow,
        Identities = [new CustomerIdentity { ConnectionId = connectionId, Platform = "whatsapp", Sender = Guid.NewGuid().ToString("N") }],
    };
}
