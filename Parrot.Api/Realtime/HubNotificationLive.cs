using Microsoft.AspNetCore.SignalR;
using Parrot.Application.Notifications;
using Parrot.Application.Realtime;

namespace Parrot.Api.Realtime;

/// <summary>
/// Tells the open pages of the people whose notifications changed, in that workspace, to read the bell again. Carries
/// nothing: what's in a notification comes from the read, which checks who's asking.
/// </summary>
public sealed class HubNotificationLive(IOnlineSessionStore sessions, IHubContext<MessagingHub> hub, IRealtimeAudience audience)
    : INotificationLive
{
    public async Task ChangedAsync(string workspaceId, IReadOnlyCollection<string> userIds, CancellationToken ct = default)
    {
        if (userIds.Count == 0) return;
        HashSet<string> people = new(userIds, StringComparer.Ordinal);
        IReadOnlyList<string> connections = await audience.FilterPeopleAsync(workspaceId, await sessions.GetConnectionsAsync(workspaceId, ct),
            (userId, _) => people.Contains(userId));
        if (connections.Count == 0) return;
        await hub.Clients.Clients(connections).SendAsync(MessagingHub.NotificationsChangedMethod, ct);
    }
}
