using Microsoft.EntityFrameworkCore;
using Npgsql;
using Parrot.Application.Models;
using Parrot.Domain.Entities;
using Parrot.Infrastructure.Auth;
using Parrot.Infrastructure.Data;
using Test.Parrot.Api.Tests.Services.Integrations;

namespace Test.Parrot.Api.Tests.Services.Auth;

// Sessions against a real PostgreSQL: a refresh token found by its hash, two refreshes with one token and only one
// wins, and signing out everywhere but here. Run against a disposable database: see PARROT_TEST_POSTGRES.
public sealed class AuthSessionRepositoryPostgresTests : IAsyncLifetime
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
            new ApplicationUser { Id = "user-1", UserName = "a@example.com", Email = "a@example.com" },
            new ApplicationUser { Id = "user-2", UserName = "b@example.com", Email = "b@example.com" });
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        if (_options is null) return;
        await using ApplicationDbContext db = new(_options);
        await db.Database.EnsureDeletedAsync();
    }

    private EfAuthSessionRepository Repository() => new(new Contexts(_options!));

    private sealed class Contexts(DbContextOptions<ApplicationDbContext> options) : IDbContextFactory<ApplicationDbContext>
    {
        public ApplicationDbContext CreateDbContext() => new(options);
    }

    private static readonly DateTime Now = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);

    private static AuthSession Session(string user, string hash) => new()
    {
        UserId = user, WorkspaceId = "ws-1", Client = "web", RefreshTokenHash = hash,
        CreatedAt = Now, LastUsedAt = Now, ExpiresAt = Now.AddDays(30),
    };

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task A_token_is_found_by_its_hash_now_and_after_it_was_replaced()
    {
        EfAuthSessionRepository repository = Repository();
        AuthSession session = Session("user-1", "hash-1");
        await repository.AddAsync(session);

        Assert.True(await repository.TryRotateAsync(session.Id, "hash-1", "hash-2", Now.AddMinutes(1), Now.AddDays(31), "198.51.100.4"));

        AuthSession current = (await repository.FindByTokenHashAsync("hash-2"))!;
        AuthSession previous = (await repository.FindByTokenHashAsync("hash-1"))!;
        Assert.Equal((session.Id, "hash-2", "hash-1", "198.51.100.4"), (current.Id, current.RefreshTokenHash, current.PreviousTokenHash, current.IpAddress));
        Assert.Equal(session.Id, previous.Id);
        Assert.Null(await repository.FindByTokenHashAsync("hash-0"));
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task Two_refreshes_with_one_token_at_once_only_one_wins()
    {
        EfAuthSessionRepository repository = Repository();
        AuthSession session = Session("user-1", "hash-1");
        await repository.AddAsync(session);

        bool[] won = await Task.WhenAll(
            repository.TryRotateAsync(session.Id, "hash-1", "hash-a", Now, Now.AddDays(30), null),
            repository.TryRotateAsync(session.Id, "hash-1", "hash-b", Now, Now.AddDays(30), null));

        Assert.Single(won, true);
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task A_revoked_session_cant_be_refreshed_and_signing_out_others_keeps_this_one()
    {
        EfAuthSessionRepository repository = Repository();
        AuthSession here = Session("user-1", "h-here");
        AuthSession laptop = Session("user-1", "h-laptop");
        AuthSession other = Session("user-2", "h-other");
        foreach (AuthSession s in new[] { here, laptop, other }) await repository.AddAsync(s);

        Assert.Equal([laptop.Id], await repository.RevokeAllAsync("user-1", here.Id, "others_revoked", Now));

        Assert.False(await repository.TryRotateAsync(laptop.Id, "h-laptop", "h-new", Now, Now.AddDays(30), null));
        Assert.Equal([here.Id], (await repository.ListActiveAsync("user-1", Now)).Select(s => s.Id));
        Assert.False(await repository.RevokeAsync("user-1", other.Id, "revoked", Now));
        Assert.True(await repository.RevokeAsync("user-2", other.Id, "revoked", Now));
        await repository.SetWorkspaceAsync(here.Id, "ws-2");
        Assert.Equal("ws-2", (await repository.FindAsync(here.Id))!.WorkspaceId);
    }
}
