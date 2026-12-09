using Microsoft.EntityFrameworkCore;
using Npgsql;
using Parrot.Application.Models;
using Parrot.Application.Teams;
using Parrot.Domain.Entities;
using Parrot.Infrastructure.Data;
using Parrot.Infrastructure.Teams;
using Test.Parrot.Api.Tests.Services.Integrations;

namespace Test.Parrot.Api.Tests.Data;

// The unit of work against a real PostgreSQL: work that writes in several places commits once or not at all, a
// nested call or a repository's own transaction joins the caller's, a failure leaves nothing staged on the context,
// and after-commit actions wait for the commit. Run against a disposable database: see PARROT_TEST_POSTGRES.
public sealed class UnitOfWorkPostgresTests : IAsyncLifetime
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
            new ApplicationUser { Id = "owner", UserName = "owner@example.com", Email = "owner@example.com" },
            new ApplicationUser { Id = "ada", UserName = "ada@example.com", Email = "ada@example.com" });
        db.Workspaces.Add(new Workspace { Id = "ws-1", OwnerId = "owner", Name = "Adire House" });
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        if (_options is null) return;
        await using ApplicationDbContext db = new(_options);
        await db.Database.EnsureDeletedAsync();
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task Every_write_in_the_work_commits_together()
    {
        await using ApplicationDbContext db = new(_options!);
        EfUnitOfWork unit = new(db);

        await unit.ExecuteAsync(async ct =>
        {
            db.Workspaces.Add(new Workspace { Id = "ws-2", OwnerId = "owner", Name = "Adire Lagos" });
            await db.SaveChangesAsync(ct);
            db.WorkspaceGrants.Add(Grant("ws-2"));
        });

        await using ApplicationDbContext fresh = new(_options!);
        Assert.True(await fresh.Workspaces.AnyAsync(w => w.Id == "ws-2"));
        Assert.Single(await fresh.WorkspaceGrants.Where(g => g.WorkspaceId == "ws-2").ToListAsync());
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task A_failure_rolls_back_what_was_already_saved_and_forgets_what_was_staged()
    {
        await using ApplicationDbContext db = new(_options!);
        EfUnitOfWork unit = new(db);

        await Assert.ThrowsAsync<Refused>(() => unit.ExecuteAsync(async ct =>
        {
            db.Workspaces.Add(new Workspace { Id = "ws-2", OwnerId = "owner", Name = "Adire Lagos" });
            await db.SaveChangesAsync(ct);
            db.WorkspaceGrants.Add(Grant("ws-2"));
            throw new Refused();
        }));

        Assert.Empty(db.ChangeTracker.Entries());
        Assert.False(unit.InTransaction);
        await using ApplicationDbContext fresh = new(_options!);
        Assert.False(await fresh.Workspaces.AnyAsync(w => w.Id == "ws-2"));
        Assert.Empty(await fresh.WorkspaceGrants.ToListAsync());

        // The context is still good for the next piece of work, and nothing from the failed one comes with it.
        await unit.ExecuteAsync(async ct =>
        {
            db.Workspaces.Add(new Workspace { Id = "ws-3", OwnerId = "owner", Name = "Adire Abuja" });
            await db.SaveChangesAsync(ct);
        });
        Assert.Equal(["ws-1", "ws-3"], await fresh.Workspaces.OrderBy(w => w.Id).Select(w => w.Id).ToListAsync());
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task Nested_work_joins_the_outer_and_commits_only_with_it()
    {
        await using ApplicationDbContext db = new(_options!);
        await using ApplicationDbContext elsewhere = new(_options!);
        EfUnitOfWork unit = new(db);

        await unit.ExecuteAsync(async ct =>
        {
            await unit.ExecuteAsync(async inner =>
            {
                db.Workspaces.Add(new Workspace { Id = "ws-2", OwnerId = "owner", Name = "Adire Lagos" });
                await db.SaveChangesAsync(inner);
            }, ct);

            // Saved inside the outer transaction, not committed: no other connection sees it yet.
            Assert.False(await elsewhere.Workspaces.AnyAsync(w => w.Id == "ws-2", ct));
        });

        Assert.True(await elsewhere.Workspaces.AnyAsync(w => w.Id == "ws-2"));
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task Nested_work_is_rolled_back_when_the_outer_fails()
    {
        await using ApplicationDbContext db = new(_options!);
        EfUnitOfWork unit = new(db);

        await Assert.ThrowsAsync<Refused>(() => unit.ExecuteAsync(async ct =>
        {
            await unit.ExecuteAsync(async inner =>
            {
                db.Workspaces.Add(new Workspace { Id = "ws-2", OwnerId = "owner", Name = "Adire Lagos" });
                await db.SaveChangesAsync(inner);
            }, ct);
            throw new Refused();
        }));

        await using ApplicationDbContext fresh = new(_options!);
        Assert.False(await fresh.Workspaces.AnyAsync(w => w.Id == "ws-2"));
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task A_repository_that_keeps_its_own_transaction_joins_the_callers_work()
    {
        await using ApplicationDbContext db = new(_options!);
        EfUnitOfWork unit = new(db);
        TeamRepository team = new(db);

        // ReplaceGrantsAsync opens a transaction when alone; inside the work it must join it (it used to open a
        // second one on the same connection and fail), and go when the work goes.
        await Assert.ThrowsAsync<Refused>(() => unit.ExecuteAsync(async _ =>
        {
            await team.ReplaceGrantsAsync("owner", "ada", [Grant("ws-1")]);
            throw new Refused();
        }));

        await using ApplicationDbContext fresh = new(_options!);
        Assert.Empty(await fresh.WorkspaceGrants.ToListAsync());

        // And alone it still keeps its writes together.
        await team.ReplaceGrantsAsync("owner", "ada", [Grant("ws-1")]);
        Assert.Single(await fresh.WorkspaceGrants.ToListAsync());
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task Accepting_an_invite_gives_the_grants_and_uses_the_invite_together_or_not_at_all()
    {
        // The writes TeamService.AcceptInviteAsync makes, on the real repository: a failure after the grants (here,
        // before the invite is marked used) must take the grants back, or the invite could be used again.
        await using ApplicationDbContext setup = new(_options!);
        TeamInvite invite = Invite();
        await new TeamRepository(setup).AddInviteAsync(invite);

        await using ApplicationDbContext db = new(_options!);
        EfUnitOfWork unit = new(db);
        TeamRepository team = new(db);
        TeamInvite pending = (await team.FindInviteByTokenHashAsync(invite.TokenHash))!;

        await Assert.ThrowsAsync<Refused>(() => unit.ExecuteAsync(async _ =>
        {
            await team.ReplaceGrantsAsync("owner", "ada", [Grant("ws-1")]);
            pending.AcceptedAt = DateTime.UtcNow;
            pending.AcceptedByUserId = "ada";
            throw new Refused();
        }));

        await using ApplicationDbContext fresh = new(_options!);
        Assert.Empty(await fresh.WorkspaceGrants.ToListAsync());
        Assert.Null((await fresh.TeamInvites.SingleAsync()).AcceptedAt);

        // Done again in full, both land.
        TeamInvite again = (await team.FindInviteByTokenHashAsync(invite.TokenHash))!;
        await unit.ExecuteAsync(async _ =>
        {
            await team.ReplaceGrantsAsync("owner", "ada", [Grant("ws-1")]);
            again.AcceptedAt = DateTime.UtcNow;
            again.AcceptedByUserId = "ada";
            await team.UpdateInviteAsync(again);
        });

        await using ApplicationDbContext after = new(_options!);
        Assert.Single(await after.WorkspaceGrants.ToListAsync());
        Assert.Equal("ada", (await after.TeamInvites.SingleAsync()).AcceptedByUserId);
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task A_refused_duplicate_inside_the_work_doesnt_spoil_the_rest_of_it()
    {
        // Postgres aborts a transaction on any error; EF saves inside one behind a savepoint, so a repository that
        // catches a duplicate (TryAddRoleAsync) can carry on and the work still commits.
        await using ApplicationDbContext db = new(_options!);
        EfUnitOfWork unit = new(db);
        TeamRepository team = new(db);

        bool second = true;
        await unit.ExecuteAsync(async ct =>
        {
            Assert.True(await team.TryAddRoleAsync(Role("Packer")));
            second = await team.TryAddRoleAsync(Role("Packer"));
            db.Workspaces.Add(new Workspace { Id = "ws-2", OwnerId = "owner", Name = "Adire Lagos" });
            await db.SaveChangesAsync(ct);
        });

        Assert.False(second);
        await using ApplicationDbContext fresh = new(_options!);
        Assert.Single(await fresh.OwnerRoles.ToListAsync());
        Assert.True(await fresh.Workspaces.AnyAsync(w => w.Id == "ws-2"));
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task After_commit_actions_wait_for_the_commit_and_are_dropped_on_rollback()
    {
        await using ApplicationDbContext db = new(_options!);
        await using ApplicationDbContext elsewhere = new(_options!);
        EfUnitOfWork unit = new(db);
        List<string> ran = [];

        await unit.ExecuteAsync(async ct =>
        {
            db.Workspaces.Add(new Workspace { Id = "ws-2", OwnerId = "owner", Name = "Adire Lagos" });
            await unit.AfterCommitAsync(async () =>
            {
                // By the time it runs, what the work wrote is there for everyone.
                Assert.True(await elsewhere.Workspaces.AnyAsync(w => w.Id == "ws-2"));
                ran.Add("committed");
            });
            await unit.ExecuteAsync(_ => unit.AfterCommitAsync(() => { ran.Add("nested"); return Task.CompletedTask; }), ct);
            Assert.Empty(ran);
        });
        Assert.Equal(["committed", "nested"], ran);

        await Assert.ThrowsAsync<Refused>(() => unit.ExecuteAsync(async _ =>
        {
            await unit.AfterCommitAsync(() => { ran.Add("rolled back"); return Task.CompletedTask; });
            throw new Refused();
        }));
        Assert.Equal(["committed", "nested"], ran);

        // Outside any work: at once.
        await unit.AfterCommitAsync(() => { ran.Add("now"); return Task.CompletedTask; });
        Assert.Equal(["committed", "nested", "now"], ran);
    }

    /// <summary>Thrown on purpose, so no other failure can pass for it.</summary>
    private sealed class Refused : Exception;

    private static WorkspaceGrant Grant(string? workspaceId) => new()
    {
        OwnerId = "owner",
        UserId = "ada",
        WorkspaceId = workspaceId,
        SystemRole = "conversation-manager",
        Channels = [WorkspaceChannels.WhatsApp],
    };

    private static OwnerRole Role(string name) => new() { OwnerId = "owner", Name = name, NormalizedName = name.ToUpperInvariant() };

    private static TeamInvite Invite() => new()
    {
        OwnerId = "owner", Email = "ada@example.com", NormalizedEmail = "ADA@EXAMPLE.COM", FullName = "Ada",
        TokenHash = TeamService.Hash("invite-token"), InvitedByUserId = "owner", ExpiresAt = DateTime.UtcNow.AddDays(7),
        Grants = [new GrantSpec { WorkspaceId = "ws-1", SystemRole = "conversation-manager", Channels = [WorkspaceChannels.WhatsApp] }],
    };
}
