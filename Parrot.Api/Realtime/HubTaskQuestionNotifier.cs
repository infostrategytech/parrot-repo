using Microsoft.AspNetCore.SignalR;
using Parrot.Application.Contracts.TaskQuestions;
using Parrot.Application.Realtime;
using Parrot.Application.Tasks;

namespace Parrot.Api.Realtime;

/// <summary>
/// Pushes a changed question to the live connections of the person who asked, the person asked and the workspace's
/// owner, while they can still work tasks and reach the task's conversation. Best effort, as
/// <see cref="HubReceiptNotifier"/> is: nothing here is durable, and a screen catches up on its next read.
/// </summary>
public sealed class HubTaskQuestionNotifier(IOnlineSessionStore sessions, IHubContext<MessagingHub> hub,
    IRealtimeAudience audience, ILogger<HubTaskQuestionNotifier> logger) : ITaskQuestionNotifier
{
    public async Task ChangedAsync(string workspaceId, Guid? connectionId, TaskQuestionChangedEvent change, CancellationToken ct)
    {
        try
        {
            IReadOnlyList<string> connections = await audience.FilterPeopleAsync(workspaceId, await sessions.GetConnectionsAsync(workspaceId, ct),
                (userId, access) => (access.IsOwner || userId == change.AskedBy.Id || userId == change.AskedOf.Id)
                    && TaskService.CanWork(access)
                    && (connectionId is not { } connection || access.CanReach(connection)));
            if (connections.Count == 0) return;
            await hub.Clients.Clients(connections).SendAsync(MessagingHub.TaskQuestionChangedMethod, change, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "realtime.task_question_push_failed QuestionId={QuestionId}; screens show it on their next read", change.QuestionId);
        }
    }
}
