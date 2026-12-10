using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Npgsql;
using Parrot.Application.Agents;
using Parrot.Application.Models;
using Parrot.Domain.Entities;
using Parrot.Infrastructure.Agents;
using Parrot.Infrastructure.Data;
using Test.Parrot.Api.Tests.Services.Integrations;

namespace Test.Parrot.Api.Tests.Services.Agents;

// Who Parrot calls the AI service as, read from a real PostgreSQL: the owner and a workspace they own, from
// whichever of the two ids a caller holds. Run against a disposable database: see PARROT_TEST_POSTGRES.
public sealed class EfTenantIdLookupPostgresTests : IAsyncLifetime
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
        db.Users.AddRange(
            new ApplicationUser { Id = "old-owner", UserName = "old@example.com", Email = "old@example.com" },
            new ApplicationUser { Id = "new-owner", UserName = "new@example.com", Email = "new@example.com" });
        DateTime now = DateTime.UtcNow;
        db.Workspaces.AddRange(
            // From before workspaces: the first workspace's id is the owner's user id.
            new Workspace { Id = "old-owner", OwnerId = "old-owner", CreatedAt = now.AddDays(-30) },
            new Workspace { Id = "new-ws-second", OwnerId = "new-owner", CreatedAt = now },
            new Workspace { Id = "new-ws-first", OwnerId = "new-owner", CreatedAt = now.AddDays(-7) });
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        if (_options is null) return;
        await using ApplicationDbContext db = new(_options);
        await db.Database.EnsureDeletedAsync();
    }

    private EfTenantIdLookup Lookup() => new(new Contexts(_options!), new MemoryCache(new MemoryCacheOptions()));

    private sealed class Contexts(DbContextOptions<ApplicationDbContext> options) : IDbContextFactory<ApplicationDbContext>
    {
        public ApplicationDbContext CreateDbContext() => new(options);
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task FindAiServiceIdentityAsync_OlderAccount_IsTheOneIdTwice()
    {
        Assert.Equal(new AiServiceIdentity("old-owner", "old-owner"), await Lookup().FindAiServiceIdentityAsync("old-owner", default));
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task FindAiServiceIdentityAsync_WorkspaceId_IsItsOwnerInThatWorkspace()
    {
        Assert.Equal(new AiServiceIdentity("new-owner", "new-ws-second"), await Lookup().FindAiServiceIdentityAsync("new-ws-second", default));
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task FindAiServiceIdentityAsync_OwnersUserId_IsTheirOldestWorkspace()
    {
        Assert.Equal(new AiServiceIdentity("new-owner", "new-ws-first"), await Lookup().FindAiServiceIdentityAsync("new-owner", default));
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task FindAiServiceIdentityAsync_UnknownId_IsNull()
    {
        Assert.Null(await Lookup().FindAiServiceIdentityAsync("nobody", default));
    }
}
