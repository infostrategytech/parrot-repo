using Microsoft.EntityFrameworkCore;
using Npgsql;
using Parrot.Application.Models;
using Parrot.Domain.Entities;
using Parrot.Infrastructure.Data;
using Parrot.Infrastructure.Tools;
using Test.Parrot.Api.Tests.Services.Integrations;

namespace Test.Parrot.Api.Tests.Services.Tools;

// Each agent's booking tool against a real PostgreSQL: one row per agent, replaced not added, and nothing read or
// removed across workspaces. Run against a disposable database: see PARROT_TEST_POSTGRES.
public sealed class AgentBookingToolRepositoryPostgresTests : IAsyncLifetime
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
        db.Workspaces.AddRange(new Workspace { Id = "ws-1", OwnerId = "owner" }, new Workspace { Id = "ws-2", OwnerId = "owner" });
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        if (_options is null) return;
        await using ApplicationDbContext db = new(_options);
        await db.Database.EnsureDeletedAsync();
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task SetAsync_ASecondTime_ReplacesTheAgentsToolInOneRow()
    {
        EfAgentBookingToolRepository repository = Repository();

        await repository.SetAsync("ws-1", "agt_1", "google-calendar", DateTime.UtcNow, default);
        await repository.SetAsync("ws-1", "agt_1", "cal-com", DateTime.UtcNow, default);

        Assert.Equal("cal-com", await repository.FindAsync("ws-1", "agt_1", default));
        await using ApplicationDbContext db = new(_options!);
        Assert.Equal(1, await db.AgentBookingTools.CountAsync());
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task SetAsync_ManyAtOnce_LeavesOneRowAndNoError()
    {
        EfAgentBookingToolRepository repository = Repository();

        await Task.WhenAll(Enumerable.Range(0, 8).Select(i =>
            repository.SetAsync("ws-1", "agt_1", i % 2 == 0 ? "calendly" : "cal-com", DateTime.UtcNow, default)));

        await using ApplicationDbContext db = new(_options!);
        Assert.Equal(1, await db.AgentBookingTools.CountAsync());
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task FindAsync_ForTheSameAgentIdInAnotherWorkspace_ReturnsNull()
    {
        EfAgentBookingToolRepository repository = Repository();
        await repository.SetAsync("ws-2", "agt_1", "calendly", DateTime.UtcNow, default);

        Assert.Null(await repository.FindAsync("ws-1", "agt_1", default));
        Assert.Equal("calendly", await repository.FindAsync("ws-2", "agt_1", default));
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task ListAsync_ReturnsOnlyThisWorkspacesAgents()
    {
        EfAgentBookingToolRepository repository = Repository();
        await repository.SetAsync("ws-1", "agt_1", "calendly", DateTime.UtcNow, default);
        await repository.SetAsync("ws-1", "agt_2", "cal-com", DateTime.UtcNow, default);
        await repository.SetAsync("ws-2", "agt_3", "calendly", DateTime.UtcNow, default);

        IReadOnlyList<AgentBookingTool> found = await repository.ListAsync("ws-1", default);

        Assert.Equal([("agt_1", "calendly"), ("agt_2", "cal-com")], found.Select(tool => (tool.AgentId, tool.ToolId)));
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task TryDeleteAsync_OnlyRemovesTheAgentsToolWhileItIsStillThatTool()
    {
        EfAgentBookingToolRepository repository = Repository();
        await repository.SetAsync("ws-1", "agt_1", "cal-com", DateTime.UtcNow, default);

        Assert.False(await repository.TryDeleteAsync("ws-1", "agt_1", "google-calendar", default));
        Assert.False(await repository.TryDeleteAsync("ws-2", "agt_1", "cal-com", default));
        Assert.Equal("cal-com", await repository.FindAsync("ws-1", "agt_1", default));

        Assert.True(await repository.TryDeleteAsync("ws-1", "agt_1", "cal-com", default));
        Assert.Null(await repository.FindAsync("ws-1", "agt_1", default));
    }

    private EfAgentBookingToolRepository Repository() => new(new Contexts(_options!));

    private sealed class Contexts(DbContextOptions<ApplicationDbContext> options) : IDbContextFactory<ApplicationDbContext>
    {
        public ApplicationDbContext CreateDbContext() => new(options);
    }
}
