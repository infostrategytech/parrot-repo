using Parrot.Domain.Entities;

namespace Parrot.Application.Tasks;

public interface IWorkTaskRepository
{
    /// <summary>
    /// Every open task in the workspace, and the latest <paramref name="closedLimit"/>
    /// closed ones, each with its history.
    /// </summary>
    /// <param name="connections">
    /// For a team member limited to some channels: tasks from conversations on
    /// other channels are left out. Tasks with no conversation are always in.
    /// Null is every connection.
    /// </param>
    Task<List<WorkTask>> ListAsync(string workspaceId, IReadOnlySet<Guid>? connections, int closedLimit, CancellationToken ct);

    /// <summary>
    /// One customer's tasks, from their conversation: every open one, and those closed since
    /// <paramref name="closedSince"/>, newest activity first, at most <paramref name="limit"/>, each with its history.
    /// </summary>
    Task<List<WorkTask>> ListForCustomerAsync(string workspaceId, Guid connectionId, string sender, DateTime closedSince, int limit, CancellationToken ct);

    /// <summary>
    /// Bookings paid on the day whose appointment (their due time) was before <paramref name="appointmentBefore"/>, still
    /// to collect and not yet reminded about, in any workspace: the earliest first, at most <paramref name="limit"/>.
    /// </summary>
    Task<List<(string WorkspaceId, int Number)>> ListUncollectedAsync(DateTime appointmentBefore, int limit, CancellationToken ct);

    /// <summary>One task with its history; null when the workspace has no task of that number.</summary>
    Task<WorkTask?> FindAsync(string workspaceId, int number, CancellationToken ct);

    /// <summary>
    /// Saves a new task with its first history entry, numbering it next in its
    /// workspace. Two tasks added at once never share a number.
    /// </summary>
    Task AddAsync(WorkTask task, CancellationToken ct);

    /// <summary>
    /// Loads the task, applies <paramref name="change"/> and saves it with the
    /// history entry the change returns, all in one go. Null when there is no
    /// such task. Whatever <paramref name="change"/> throws is thrown, and nothing is saved.
    /// </summary>
    Task<WorkTask?> ChangeAsync(string workspaceId, int number, Func<WorkTask, WorkTaskEvent?> change, CancellationToken ct);
}
