using Parrot.Application.Tasks;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;

namespace Test.Parrot.Api.Tests.Services.Tasks;

/// <summary>Questions in a list over the fake tasks, scoped, joined and changed as the database repository does.</summary>
public sealed class FakeTaskQuestionRepository(FakeWorkTaskRepository tasks) : ITaskQuestionRepository
{
    public List<WorkTaskQuestion> Rows { get; } = [];

    public Task<List<TaskQuestionEntry>> ListAsync(string workspaceId, string? partyId, IReadOnlySet<Guid>? reach, int? taskNumber,
        bool openOnly, int limit, CancellationToken ct) =>
        Task.FromResult(Rows
            .Where(q => q.WorkspaceId == workspaceId)
            .Where(q => partyId is null || q.AskedById == partyId || q.AskedOfId == partyId)
            .Where(q => !openOnly || !q.IsClosed)
            .Select(q => (Question: q, Task: tasks.Rows.Single(t => t.Id == q.TaskId)))
            .Where(row => row.Task.WorkspaceId == workspaceId && (taskNumber is null || row.Task.Number == taskNumber))
            .Where(row => reach is null || row.Task.ConnectionId is null || reach.Contains(row.Task.ConnectionId.Value))
            .OrderByDescending(row => row.Question.AskedAt)
            .Take(limit)
            .Select(row => Entry(row.Question, row.Task))
            .ToList());

    public Task<TaskQuestionEntry?> FindByAskRequestAsync(string workspaceId, Guid requestId, CancellationToken ct) =>
        Task.FromResult(Rows.FirstOrDefault(q => q.WorkspaceId == workspaceId && q.AskRequestId == requestId) is { } found
            ? Entry(found, tasks.Rows.Single(t => t.Id == found.TaskId))
            : null);

    public Task<TaskQuestionEntry?> AskAsync(string workspaceId, int taskNumber,
        Func<WorkTask, IReadOnlyList<WorkTaskQuestion>, (WorkTaskQuestion Question, WorkTaskEvent Entry)> ask, CancellationToken ct)
    {
        WorkTask? task = tasks.Rows.FirstOrDefault(t => t.WorkspaceId == workspaceId && t.Number == taskNumber);
        if (task is null) return Task.FromResult<TaskQuestionEntry?>(null);

        (WorkTaskQuestion question, WorkTaskEvent entry) = ask(task, [.. Rows.Where(q => q.TaskId == task.Id && !q.IsClosed)]);
        if (Rows.Any(q => q.TaskId == task.Id && !q.IsClosed && q.AskedById == question.AskedById && q.AskedOfId == question.AskedOfId))
            throw new ConflictException("You've already asked them about this task. Refresh to see it.");
        question.TaskId = task.Id;
        entry.TaskId = task.Id;
        Rows.Add(question);
        task.History.Add(entry);
        return Task.FromResult<TaskQuestionEntry?>(Entry(question, task));
    }

    public Task<TaskQuestionEntry?> ChangeAsync(string workspaceId, int taskNumber, Guid questionId,
        Func<WorkTask, WorkTaskQuestion, WorkTaskEvent?> change, CancellationToken ct)
    {
        WorkTask? task = tasks.Rows.FirstOrDefault(t => t.WorkspaceId == workspaceId && t.Number == taskNumber);
        WorkTaskQuestion? question = task is null ? null : Rows.FirstOrDefault(q => q.Id == questionId && q.TaskId == task.Id && q.WorkspaceId == workspaceId);
        if (task is null || question is null) return Task.FromResult<TaskQuestionEntry?>(null);

        WorkTaskEvent? entry = change(task, question);
        if (entry is not null) task.History.Add(entry);
        return Task.FromResult<TaskQuestionEntry?>(Entry(question, task));
    }

    public Task CloseOpenForTaskAsync(Guid taskId, DateTime at, CancellationToken ct)
    {
        foreach (WorkTaskQuestion question in Rows.Where(q => q.TaskId == taskId && !q.IsClosed))
        {
            question.ClosedAt = at;
            question.UpdatedAt = at;
            question.Revision++;
        }

        return Task.CompletedTask;
    }

    private static TaskQuestionEntry Entry(WorkTaskQuestion question, WorkTask task) =>
        new(question, task.Number, task.ConnectionId, task.CustomerSender);
}
