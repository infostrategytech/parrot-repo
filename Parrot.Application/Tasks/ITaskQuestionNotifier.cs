using Parrot.Application.Contracts.TaskQuestions;

namespace Parrot.Application.Tasks;

/// <summary>Tells the people a question is for, live, that it changed.</summary>
public interface ITaskQuestionNotifier
{
    /// <summary>
    /// Best effort: never throws. A screen that misses it catches up on its next read.
    /// </summary>
    /// <param name="connectionId">The task's conversation, which limits who hears it; null for a task with none.</param>
    Task ChangedAsync(string workspaceId, Guid? connectionId, TaskQuestionChangedEvent change, CancellationToken ct);
}
