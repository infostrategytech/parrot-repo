using Microsoft.EntityFrameworkCore;
using Npgsql;
using Parrot.Application.Models;
using Parrot.Application.Tools;
using Parrot.Domain.Entities;
using Parrot.Infrastructure.Data;
using Parrot.Infrastructure.Tools;
using Test.Parrot.Api.Tests.Services.Integrations;

namespace Test.Parrot.Api.Tests.Services.Tools;

// Tool connections against a real PostgreSQL: one per tool per workspace, nothing read or deleted across
// workspaces, and deletes guarded by revision. Run against a disposable database: see PARROT_TEST_POSTGRES.
public sealed class ToolConnectionRepositoryPostgresTests : IAsyncLifetime
{
    private readonly string _database = "parrot_test_" + Guid.NewGuid().ToString("N");
    private readonly ToolConnection _calendar = Connection("ws-1");
    private readonly ToolConnection _theirCalendar = Connection("ws-2");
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
        db.Workspaces.AddRange(new Workspace { Id = "ws-1", OwnerId = "owner" }, new Workspace { Id = "ws-2", OwnerId = "owner" });
        db.ToolConnections.AddRange(_calendar, _theirCalendar);
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        if (_options is null) return;
        await using ApplicationDbContext db = new(_options);
        await db.Database.EnsureDeletedAsync();
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task SaveChanges_WhenAWorkspaceConnectsTheSameToolTwice_IsRefused()
    {
        await using ApplicationDbContext db = new(_options!);
        db.ToolConnections.Add(Connection("ws-1"));

        DbUpdateException error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());

        Assert.Equal("UQ_ToolConnections_Workspace_Tool", Assert.IsType<PostgresException>(error.InnerException).ConstraintName);
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task FindAsync_ForAnotherWorkspacesConnection_ReturnsNull()
    {
        EfToolConnectionRepository repository = Repository();

        Assert.Null(await repository.FindAsync("ws-1", _theirCalendar.Id, default));
        Assert.Equal(["create-events"], (await repository.FindAsync("ws-1", _calendar.Id, default))!.GrantedActions);
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task GetByWorkspaceAsync_ReturnsOnlyThisWorkspacesConnections()
    {
        IReadOnlyList<ToolConnection> found = await Repository().GetByWorkspaceAsync("ws-1", default);

        Assert.Equal(_calendar.Id, Assert.Single(found).Id);
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task TryDeleteAsync_WithTheRevisionRead_RemovesTheConnection()
    {
        EfToolConnectionRepository repository = Repository();

        Assert.True(await repository.TryDeleteAsync("ws-1", _calendar.Id, _calendar.Revision, default));

        Assert.Null(await repository.FindAsync("ws-1", _calendar.Id, default));
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task TryDeleteAsync_ForAnotherWorkspaceOrAStaleRevision_DeletesNothing()
    {
        EfToolConnectionRepository repository = Repository();

        Assert.False(await repository.TryDeleteAsync("ws-1", _theirCalendar.Id, _theirCalendar.Revision, default));
        Assert.False(await repository.TryDeleteAsync("ws-1", _calendar.Id, _calendar.Revision + 1, default));

        Assert.NotNull(await repository.FindAsync("ws-1", _calendar.Id, default));
        Assert.NotNull(await repository.FindAsync("ws-2", _theirCalendar.Id, default));
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task GetOrAddAsync_StartedTwiceAtOnce_GivesBothTheSameNewRow()
    {
        EfToolConnectionRepository repository = Repository();
        await using (ApplicationDbContext db = new(_options!))
        {
            db.Workspaces.Add(new Workspace { Id = "ws-3", OwnerId = "owner" });
            await db.SaveChangesAsync();
        }

        ToolConnection[] rows = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ =>
            repository.GetOrAddAsync("ws-3", ToolCatalog.GoogleCalendar, DateTime.UtcNow, default)));

        Assert.Single(rows.Select(row => row.Id).Distinct());
        Assert.Equal(ToolConnectionStatus.SetupIncomplete, rows[0].Status);
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task TrySaveGrantAsync_KeepsTheTokenAndAccountAndBumpsTheRevisionButNotTheStatus()
    {
        EfToolConnectionRepository repository = Repository();

        Assert.True(await repository.TrySaveGrantAsync("ws-1", _calendar.Id, "owner@business.test", ["create-events"], "encrypted-token", null, DateTime.UtcNow, default));

        ToolConnection saved = (await repository.FindAsync("ws-1", _calendar.Id, default))!;
        Assert.Equal(("encrypted-token", "owner@business.test", _calendar.Revision + 1), (saved.RefreshTokenEncrypted, saved.AccountName, saved.Revision));
        Assert.Equal(_calendar.Status, saved.Status);
        Assert.False(await repository.TrySaveGrantAsync("ws-1", _theirCalendar.Id, "x@y.test", ["create-events"], "other", null, DateTime.UtcNow, default));
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task TryConnectAsync_OnlyWithATokenAndTheRevisionRead()
    {
        EfToolConnectionRepository repository = Repository();
        ToolConnection added = await repository.GetOrAddAsync("ws-1", "other-tool", DateTime.UtcNow, default);

        Assert.False(await repository.TryConnectAsync("ws-1", added.Id, added.Revision, "owner", DateTime.UtcNow, default));
        Assert.True(await repository.TrySaveGrantAsync("ws-1", added.Id, "owner@business.test", ["create-events"], "encrypted-token", null, DateTime.UtcNow, default));
        Assert.False(await repository.TryConnectAsync("ws-1", added.Id, added.Revision, "owner", DateTime.UtcNow, default));
        Assert.True(await repository.TryConnectAsync("ws-1", added.Id, added.Revision + 1, "owner", DateTime.UtcNow, default));

        ToolConnection connected = (await repository.FindAsync("ws-1", added.Id, default))!;
        Assert.Equal((ToolConnectionStatus.Connected, "owner"), (connected.Status, connected.ConnectedBy));
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task TryMarkNeedsAttentionAsync_OnlyMarksThisWorkspacesConnectedTool()
    {
        EfToolConnectionRepository repository = Repository();

        Assert.False(await repository.TryMarkNeedsAttentionAsync("ws-1", _theirCalendar.Id, DateTime.UtcNow, default));
        Assert.True(await repository.TryMarkNeedsAttentionAsync("ws-1", _calendar.Id, DateTime.UtcNow, default));
        Assert.False(await repository.TryMarkNeedsAttentionAsync("ws-1", _calendar.Id, DateTime.UtcNow, default));

        Assert.Equal(ToolConnectionStatus.NeedsAttention, (await repository.FindAsync("ws-1", _calendar.Id, default))!.Status);
        Assert.Equal(ToolConnectionStatus.Connected, (await repository.FindAsync("ws-2", _theirCalendar.Id, default))!.Status);
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task CalendarEvents_AreOnePerRequestPerWorkspaceAndReadOnlyByTheirWorkspace()
    {
        EfCalendarEventRepository events = new(new Contexts(_options!));
        Guid requestId = Guid.NewGuid();

        Assert.True(await events.TryAddAsync(Event("ws-1", requestId), default));
        Assert.False(await events.TryAddAsync(Event("ws-1", requestId), default));
        // Another workspace sending the same id gets its own event; neither can read the other's.
        Assert.True(await events.TryAddAsync(Event("ws-2", requestId), default));

        CalendarEvent mine = (await events.FindAsync("ws-1", requestId, default))!;
        Assert.Equal(("ws-1", "Appointment with Ada", new DateTime(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc)), (mine.WorkspaceId, mine.Title, mine.StartsAt));
        Assert.Null(await events.FindAsync("ws-3", requestId, default));
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task TryReplaceRefreshTokenAsync_OnlyReplacesTheTokenItRead()
    {
        EfToolConnectionRepository repository = Repository();
        await using (ApplicationDbContext db = new(_options!))
        {
            await db.ToolConnections.Where(c => c.Id == _calendar.Id || c.Id == _theirCalendar.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(c => c.RefreshTokenEncrypted, "enc:old"));
        }

        Assert.False(await repository.TryReplaceRefreshTokenAsync("ws-1", _theirCalendar.Id, "enc:old", "enc:new", DateTime.UtcNow, default));
        Assert.False(await repository.TryReplaceRefreshTokenAsync("ws-1", _calendar.Id, "enc:stale", "enc:new", DateTime.UtcNow, default));
        Assert.True(await repository.TryReplaceRefreshTokenAsync("ws-1", _calendar.Id, "enc:old", "enc:new", DateTime.UtcNow, default));

        ToolConnection mine = (await repository.FindAsync("ws-1", _calendar.Id, default))!;
        Assert.Equal(("enc:new", _calendar.Revision), (mine.RefreshTokenEncrypted, mine.Revision));
        Assert.Equal("enc:old", (await repository.FindAsync("ws-2", _theirCalendar.Id, default))!.RefreshTokenEncrypted);
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task CalComBookings_AreRecordedOnlyOnTheirWorkspacesActiveRowAndOnlyUnbookedOnesRemoved()
    {
        EfCalendarEventRepository events = new(new Contexts(_options!));
        Guid id = Guid.NewGuid();
        DateTime start = new(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc);
        await events.TryAddAsync(Event("ws-1", id), default);
        await events.TryAddAsync(CalCom("ws-2", id), default);
        await using (ApplicationDbContext db = new(_options!))
        {
            await db.CalendarEvents.Where(e => e.Id == id && e.WorkspaceId == "ws-1")
                .ExecuteUpdateAsync(set => set.SetProperty(e => e.ToolId, ToolCatalog.CalCom));
        }

        Assert.False(await events.TrySetBookingAsync("ws-3", id, "uid-x", start, start.AddMinutes(30), null, default));
        Assert.True(await events.TrySetBookingAsync("ws-1", id, "uid-1", start, start.AddMinutes(30), "https://app.cal.com/booking/uid-1", default));
        // Booked now, so it's never removed as unbooked; the other workspace's unbooked row is untouched by ws-1.
        Assert.False(await events.TryDeleteUnbookedAsync("ws-1", id, default));
        Assert.NotNull(await events.FindAsync("ws-2", id, default));
        Assert.True(await events.TryDeleteUnbookedAsync("ws-2", id, default));
        Assert.Null(await events.FindAsync("ws-2", id, default));

        CalendarEvent mine = (await events.FindAsync("ws-1", id, default))!;
        Assert.Equal(("uid-1", start.AddMinutes(30), "https://app.cal.com/booking/uid-1"), (mine.ExternalId, mine.EndsAt, mine.Link));
        Assert.True(await events.TryCancelAsync("ws-1", id, DateTime.UtcNow, default));
        Assert.False(await events.TrySetBookingAsync("ws-1", id, "uid-2", start, start.AddMinutes(30), null, default));
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task HasOverlapAsync_CountsOnlyGoogleCalendarEvents()
    {
        EfCalendarEventRepository events = new(new Contexts(_options!));
        await events.TryAddAsync(CalCom("ws-1", Guid.NewGuid()), default);
        DateTime start = new(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc);

        Assert.False(await events.HasOverlapAsync("ws-1", start, start.AddHours(1), null, default));

        await events.TryAddAsync(Event("ws-1", Guid.NewGuid()), default);
        Assert.True(await events.HasOverlapAsync("ws-1", start, start.AddHours(1), null, default));
    }

    private static CalendarEvent CalCom(string workspace, Guid id)
    {
        CalendarEvent row = Event(workspace, id);
        row.ToolId = ToolCatalog.CalCom;
        row.Link = null;
        return row;
    }

    private static CalendarEvent Event(string workspace, Guid id) => new()
    {
        Id = id,
        WorkspaceId = workspace,
        ToolConnectionId = Guid.NewGuid(),
        ChannelConnectionId = Guid.NewGuid(),
        CustomerSender = "2348012345678",
        Title = "Appointment with Ada",
        StartsAt = new DateTime(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc),
        EndsAt = new DateTime(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc),
        TimeZone = "Africa/Lagos",
        Link = "https://www.google.com/calendar/event?eid=abc",
    };

    private static ToolConnection Connection(string workspace) => new()
    {
        WorkspaceId = workspace,
        ToolId = ToolCatalog.GoogleCalendar,
        Status = ToolConnectionStatus.Connected,
        AccountName = "calendar@example.test",
        GrantedActions = ["create-events"],
        ConnectedAt = DateTime.UtcNow,
    };

    private EfToolConnectionRepository Repository() => new(new Contexts(_options!));

    private sealed class Contexts(DbContextOptions<ApplicationDbContext> options) : IDbContextFactory<ApplicationDbContext>
    {
        public ApplicationDbContext CreateDbContext() => new(options);
    }
}
