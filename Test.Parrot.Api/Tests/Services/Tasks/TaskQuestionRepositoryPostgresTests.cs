using Microsoft.EntityFrameworkCore;
using Npgsql;
using Parrot.Application.Models;
using Parrot.Application.Tasks;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;
using Parrot.Infrastructure.Data;
using Parrot.Infrastructure.Tasks;
using Test.Parrot.Api.Tests.Services.Integrations;

namespace Test.Parrot.Api.Tests.Services.Tasks;

// Task questions against a real PostgreSQL: saved with their history line, one open question per pair of people,
// a stale revision refused, scoped by workspace and reach, and closed with their task.
// Run against a disposable database: see PARROT_TEST_POSTGRES.
public sealed class TaskQuestionRepositoryPostgresTests : IAsyncLifetime
{
    private readonly string _database = "parrot_test_" + Guid.NewGuid().ToString("N");
    private readonly Guid _whatsApp = Guid.NewGuid();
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

        EfWorkTaskRepository tasks = new(new Contexts(_options));
        await tasks.AddAsync(NewTask("ws-1", _whatsApp), default);
        await tasks.AddAsync(NewTask("ws-2", null), default);
    }

    public async Task DisposeAsync()
    {
        if (_options is null) return;
        await using ApplicationDbContext db = new(_options);
        await db.Database.EnsureDeletedAsync();
    }

    private EfTaskQuestionRepository Repository() => new(new Contexts(_options!));

    private sealed class Contexts(DbContextOptions<ApplicationDbContext> options) : IDbContextFactory<ApplicationDbContext>
    {
        public ApplicationDbContext CreateDbContext() => new(options);
    }

    private static WorkTask NewTask(string workspaceId, Guid? connectionId) => new()
    {
        WorkspaceId = workspaceId,
        Title = "Deliver Kemi's cake",
        RaisedBy = "Ngozi",
        ConnectionId = connectionId,
        CustomerSender = connectionId is null ? null : "234801",
        History = [new WorkTaskEvent { Action = WorkTaskActions.Added, Who = "Ngozi" }],
    };

    private static Func<WorkTask, IReadOnlyList<WorkTaskQuestion>, (WorkTaskQuestion, WorkTaskEvent)> From(string askedBy, string askedOf, Guid? requestId = null) =>
        (task, _) =>
        {
            Guid request = requestId ?? Guid.NewGuid();
            return (new WorkTaskQuestion
            {
                WorkspaceId = task.WorkspaceId,
                Text = "Is the red velvet still available?",
                AskedById = askedBy,
                AskedByName = askedBy,
                AskedOfId = askedOf,
                AskedOfName = askedOf,
                AskRequestId = request,
                LastRequestId = request,
            }, new WorkTaskEvent { Action = WorkTaskActions.Asked, Who = askedBy, Value = askedOf, TargetId = askedOf });
        };

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task Ask_SavesTheQuestionWithItsHistoryLine_AndListsItWithTheTasksConversation()
    {
        EfTaskQuestionRepository repository = Repository();

        TaskQuestionEntry? asked = await repository.AskAsync("ws-1", 1, From("owner", "ada"), default);

        TaskQuestionEntry listed = Assert.Single(await repository.ListAsync("ws-1", "ada", null, null, openOnly: true, 10, default));
        Assert.Equal((asked!.Question.Id, 1, (Guid?)_whatsApp, "234801"), (listed.Question.Id, listed.TaskNumber, listed.ConnectionId, listed.Sender));
        WorkTask? task = await new EfWorkTaskRepository(new Contexts(_options!)).FindAsync("ws-1", 1, default);
        Assert.Contains(task!.History, e => e.Action == WorkTaskActions.Asked && e.TargetId == "ada");
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task Ask_ASecondOpenQuestionToTheSamePerson_IsAConflict_EvenWhenTheCheckIsSkipped()
    {
        EfTaskQuestionRepository repository = Repository();
        await repository.AskAsync("ws-1", 1, From("owner", "ada"), default);

        await Assert.ThrowsAsync<ConflictException>(() => repository.AskAsync("ws-1", 1, From("owner", "ada"), default));

        Assert.Single(await repository.ListAsync("ws-1", null, null, null, openOnly: false, 10, default));
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task AnAskIsFoundByItsRequestId_OnlyInItsOwnWorkspace()
    {
        EfTaskQuestionRepository repository = Repository();
        Guid request = Guid.NewGuid();
        await repository.AskAsync("ws-1", 1, From("owner", "ada", request), default);

        Assert.NotNull(await repository.FindByAskRequestAsync("ws-1", request, default));
        Assert.Null(await repository.FindByAskRequestAsync("ws-2", request, default));
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task List_IsScopedByWorkspaceAndReach()
    {
        EfTaskQuestionRepository repository = Repository();
        await repository.AskAsync("ws-1", 1, From("owner", "ada"), default);
        await repository.AskAsync("ws-2", 1, From("owner", "ada"), default);

        Assert.Single(await repository.ListAsync("ws-1", "ada", null, null, openOnly: true, 10, default));
        Assert.Empty(await repository.ListAsync("ws-1", "ada", new HashSet<Guid> { Guid.NewGuid() }, null, openOnly: true, 10, default));
        Assert.Single(await repository.ListAsync("ws-2", "ada", new HashSet<Guid> { Guid.NewGuid() }, null, openOnly: true, 10, default));
        Assert.Empty(await repository.ListAsync("ws-1", "eve", null, null, openOnly: true, 10, default));
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task Change_FromAnotherWorkspacesTaskNumber_FindsNothing()
    {
        EfTaskQuestionRepository repository = Repository();
        TaskQuestionEntry? theirs = await repository.AskAsync("ws-2", 1, From("owner", "ada"), default);

        TaskQuestionEntry? changed = await repository.ChangeAsync("ws-1", 1, theirs!.Question.Id, (_, q) => { q.Answer = "x"; return null; }, default);

        Assert.Null(changed);
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task TwoChangesFromTheSameRevision_TheSecondIsAConflict()
    {
        EfTaskQuestionRepository repository = Repository();
        TaskQuestionEntry? asked = await repository.AskAsync("ws-1", 1, From("owner", "ada"), default);
        Guid id = asked!.Question.Id;
        using SemaphoreSlim bothLoaded = new(0, 2);
        int loaded = 0;

        Task<TaskQuestionEntry?> Change(string answer) => repository.ChangeAsync("ws-1", 1, id, (_, q) =>
        {
            // Both have read revision 1 before either saves.
            if (Interlocked.Increment(ref loaded) == 2) bothLoaded.Release(2);
            bothLoaded.Wait(TimeSpan.FromSeconds(5));
            q.Answer = answer;
            q.Revision++;
            return null;
        }, default);

        Task<TaskQuestionEntry?>[] changes = [Task.Run(() => Change("first")), Task.Run(() => Change("second"))];
        await Assert.ThrowsAsync<ConflictException>(async () => await Task.WhenAll(changes));

        TaskQuestionEntry saved = Assert.Single(await repository.ListAsync("ws-1", null, null, null, openOnly: true, 10, default));
        Assert.Equal(2, saved.Question.Revision);
    }

    [ConnectionMessageReceiptPostgresTests.PostgresFact]
    public async Task CloseOpenForTask_ClosesOnlyThatTasksOpenQuestions_AndMovesTheirRevision()
    {
        EfTaskQuestionRepository repository = Repository();
        TaskQuestionEntry? mine = await repository.AskAsync("ws-1", 1, From("owner", "ada"), default);
        await repository.AskAsync("ws-2", 1, From("owner", "ada"), default);
        DateTime at = DateTime.UtcNow;

        await repository.CloseOpenForTaskAsync(mine!.Question.TaskId, at, default);

        TaskQuestionEntry closed = Assert.Single(await repository.ListAsync("ws-1", null, null, null, openOnly: false, 10, default));
        Assert.Equal(2, closed.Question.Revision);
        Assert.NotNull(closed.Question.ClosedAt);
        Assert.Single(await repository.ListAsync("ws-2", null, null, null, openOnly: true, 10, default));
    }
}
