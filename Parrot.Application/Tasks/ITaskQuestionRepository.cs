using Parrot.Domain.Entities;

namespace Parrot.Application.Tasks;

public interface ITaskQuestionRepository
{
    /// <summary>
    /// Questions in the workspace, newest first, at most <paramref name="limit"/>.
    /// </summary>
    /// <param name="partyId">Only those this person asked or was asked; null for every question.</param>
    /// <param name="reach">Only those on tasks from these connections, or from no conversation; null for every connection.</param>
    /// <param name="taskNumber">Only this task's; null for every task.</param>
    Task<List<TaskQuestionEntry>> ListAsync(string workspaceId, string? partyId, IReadOnlySet<Guid>? reach, int? taskNumber,
        bool openOnly, int limit, CancellationToken ct);

    /// <summary>The question an ask with this request id made; null when none did.</summary>
    Task<TaskQuestionEntry?> FindByAskRequestAsync(string workspaceId, Guid requestId, CancellationToken ct);

    /// <summary>
    /// Loads the task and its open questions, and saves the question and the history entry <paramref name="ask"/>
    /// returns, in one go. Null when there is no such task. Whatever <paramref name="ask"/> throws is thrown, and
    /// nothing is saved. A second open question from the same person to the same person is a conflict.
    /// </summary>
    Task<TaskQuestionEntry?> AskAsync(string workspaceId, int taskNumber,
        Func<WorkTask, IReadOnlyList<WorkTaskQuestion>, (WorkTaskQuestion Question, WorkTaskEvent Entry)> ask, CancellationToken ct);

    /// <summary>
    /// Loads the question with its task, applies <paramref name="change"/> and saves it with the history entry it
    /// returns, if any, in one go. Null when the task has no such question. A question changed by someone else
    /// meanwhile is a conflict, and nothing is saved.
    /// </summary>
    Task<TaskQuestionEntry?> ChangeAsync(string workspaceId, int taskNumber, Guid questionId,
        Func<WorkTask, WorkTaskQuestion, WorkTaskEvent?> change, CancellationToken ct);

    /// <summary>Closes the task's open questions, as its closing does.</summary>
    Task CloseOpenForTaskAsync(Guid taskId, DateTime at, CancellationToken ct);
}
