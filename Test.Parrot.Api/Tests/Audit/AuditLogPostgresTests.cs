using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Moq;
using Npgsql;
using Parrot.Application.Audit;
using Parrot.Application.Logging;
using Parrot.Application.Models;
using Parrot.Application.Teams;
using Parrot.Application.Workspaces;
using Parrot.Domain.Entities;
using Parrot.Infrastructure.Audit;
using Parrot.Infrastructure.Data;
using Test.Parrot.Api.Tests.Services.Auth;
using Test.Parrot.Api.Tests.Services.Integrations;
using Xunit;

namespace Test.Parrot.Api.Tests.Audit;

// The activity log in a real PostgreSQL (PARROT_TEST_POSTGRES): each business reads only its own, the filters and
// paging the page uses, an event that commits or rolls back with the change it describes, and a failed write that
// isn't left to break the request's next save.
public sealed class AuditLogPostgresTests : IAsyncLifetime
{
    private readonly string _database = "parrot_test_" + Guid.NewGuid().ToString("N");
    private readonly ManualClock _clock = new();
    private readonly FakeClient _client = new();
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
            new ApplicationUser { Id = "owner", UserName = "tolu@adire.ng", Email = "tolu@adire.ng", FirstName = "Tolu", LastName = "Adeyemi" },
            new ApplicationUser { Id = "ada", UserName = "ada@adire.ng", Email = "ada@adire.ng", FirstName = "Ada", LastName = "Obi" });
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
    public async Task Each_business_reads_its_own_log_newest_first_with_its_filters_and_pages()
    {
        await using ApplicationDbContext db = new(_options!);
        AuditTrail audit = Trail(db);
        await audit.RecordAsync("owner", null, "owner", AuditActions.TeamInvited, "Ada Obi (ada@adire.ng)", "Analyst");
        _clock.Advance(TimeSpan.FromDays(2));
        await audit.RecordAsync("owner", null, "ada", AuditActions.TeamJoined, detail: "Analyst");
        _clock.Advance(TimeSpan.FromHours(1));
        _client.Client = "mobile";
        await audit.RecordAsync("owner", "ws-1", "ada", AuditActions.ChannelConnected, "WhatsApp (Shop line, 50%_off)");
        await audit.RecordAsync("owner", null, null, AuditActions.ChannelDisconnected, "TikTok");
        await audit.RecordAsync("someone-else", null, "ada", AuditActions.TeamJoined);

        await using ApplicationDbContext read = new(_options!);
        AuditTrail reader = Trail(read);
        WorkspaceAccess owner = WorkspaceAccess.ForOwner(new Workspace { Id = "ws-1", OwnerId = "owner" });

        AuditPageResponse all = await reader.ListAsync(owner, new AuditQuery(Limit: 2));
        Assert.Equal(4, all.Total);
        Assert.Equal([AuditActions.ChannelDisconnected, AuditActions.ChannelConnected], all.Items.Select(i => i.Action));
        Assert.Equal("mobile", all.Items[1].Client);
        Assert.Equal(["ada", "owner", "system"], all.Actors.Select(a => a.Id).Order());

        AuditPageResponse second = await reader.ListAsync(owner, new AuditQuery(Offset: 2, Limit: 2));
        Assert.Equal([AuditActions.TeamJoined, AuditActions.TeamInvited], second.Items.Select(i => i.Action));

        Assert.Equal(2, (await reader.ListAsync(owner, new AuditQuery(Area: "team"))).Total);
        Assert.Equal(2, (await reader.ListAsync(owner, new AuditQuery(ActorId: "ada"))).Total);
        Assert.Equal(AuditActions.ChannelDisconnected, Assert.Single((await reader.ListAsync(owner, new AuditQuery(ActorId: "system"))).Items).Action);
        Assert.Equal(3, (await reader.ListAsync(owner, new AuditQuery(Days: 1))).Total);
        // Searching is by words, not patterns: "%" and "_" are only themselves.
        Assert.Equal(AuditActions.ChannelConnected, Assert.Single((await reader.ListAsync(owner, new AuditQuery(Search: "50%_off"))).Items).Action);
        Assert.Empty((await reader.ListAsync(owner, new AuditQuery(Search: "5_%"))).Items);
        // Who did it, or who it was done to: Ada joined and connected WhatsApp, and was the one invited.
        Assert.Equal(3, (await reader.ListAsync(owner, new AuditQuery(Search: "ada obi"))).Total);
        // An area it doesn't know is no filter at all, rather than none matching.
        Assert.Equal(4, (await reader.ListAsync(owner, new AuditQuery(Area: "nonsense"))).Total);
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task An_event_commits_or_rolls_back_with_the_change_it_describes()
    {
        await using ApplicationDbContext db = new(_options!);
        EfUnitOfWork unit = new(db);
        AuditTrail audit = Trail(db);

        await Assert.ThrowsAsync<InvalidOperationException>(() => unit.ExecuteAsync(async _ =>
        {
            db.Workspaces.Add(new Workspace { Id = "ws-2", OwnerId = "owner", Name = "Adire Lagos" });
            await audit.RecordAsync("owner", "ws-2", "owner", AuditActions.BusinessProfileChanged, "Adire Lagos");
            throw new InvalidOperationException("Payment refused");
        }));

        await unit.ExecuteAsync(async _ =>
        {
            db.Workspaces.Add(new Workspace { Id = "ws-3", OwnerId = "owner", Name = "Adire Abuja" });
            await audit.RecordAsync("owner", "ws-3", "owner", AuditActions.BusinessProfileChanged, "Adire Abuja");
        });

        await using ApplicationDbContext fresh = new(_options!);
        Assert.Equal(["ws-3"], await fresh.AuditEvents.Select(e => e.WorkspaceId).ToListAsync());
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task A_write_that_fails_isnt_left_to_break_the_requests_next_save()
    {
        await using ApplicationDbContext db = new(_options!);
        AuditTrail audit = Trail(db);

        // An owner id longer than the column: the database refuses it; the change it describes stands.
        await audit.RecordAsync(new string('o', 500), null, "owner", AuditActions.TeamRemoved, "Ada Obi");

        db.Workspaces.Add(new Workspace { Id = "ws-4", OwnerId = "owner", Name = "Adire Ibadan" });
        await db.SaveChangesAsync();
        await audit.RecordAsync("owner", "ws-4", "owner", AuditActions.BusinessProfileChanged, "Adire Ibadan");

        await using ApplicationDbContext fresh = new(_options!);
        Assert.True(await fresh.Workspaces.AnyAsync(w => w.Id == "ws-4"));
        Assert.Equal([AuditActions.BusinessProfileChanged], await fresh.AuditEvents.Select(e => e.Action).ToListAsync());
    }

    private AuditTrail Trail(ApplicationDbContext db)
    {
        Mock<UserManager<ApplicationUser>> users = new(Mock.Of<IUserStore<ApplicationUser>>(), null!, null!, null!, null!, null!, null!, null!, null!);
        users.Setup(u => u.FindByIdAsync(It.IsAny<string>())).Returns((string id) => db.Users.FirstOrDefaultAsync(u => u.Id == id));
        Mock<ITeamRepository> team = new();
        team.Setup(t => t.ListGrantsAsync(It.IsAny<string>(), It.IsAny<string>())).ReturnsAsync([]);
        return new AuditTrail(new EfAuditEventStore(db), users.Object, team.Object, Mock.Of<IWorkspaceRepository>(), _client, _clock,
            Mock.Of<IAppLogger<AuditTrail>>());
    }
}
