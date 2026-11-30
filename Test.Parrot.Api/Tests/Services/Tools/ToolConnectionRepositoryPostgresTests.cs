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
