using Parrot.Domain.Entities;
using Parrot.Web.Features.Notifications;
using Parrot.Web.Features.Settings;

namespace Parrot.Application.Notifications;

/// <summary>
/// Something to tell people about, as <see cref="NotificationService.NotifyAsync"/> takes it. <paramref name="Detail"/>
/// is the second line and may reach a lock screen: who and what it's about, never a customer's message.
/// <paramref name="DedupeKey"/> names the event it came from, so a repeat delivery notifies once.
/// </summary>
public sealed record Notice(
    string WorkspaceId,
    NotificationType Type,
    AlertGroup Group,
    NotificationKind Kind,
    NotificationMark Mark,
    string Place,
    string? Href,
    string? Detail = null,
    string? SubjectId = null,
    string? DedupeKey = null,
    string? AgentId = null,
    string? AgentName = null,
    string? Text = null);

/// <summary>A kept notification as the API sends it (<see cref="NotificationItem"/>, shared with the web and the phone).</summary>
public static class NotificationItems
{
    public static NotificationItem From(UserNotification n) => new(n.Id, n.Group, n.Kind, n.Mark, n.Text, n.Place, Utc(n.CreatedAt),
        n.ReadAt is null, n.Href, n.ResolvedAt is { } resolved ? Utc(resolved) : null, n.ResolvedNote, n.Type, n.AgentId, n.AgentName,
        n.Detail, n.SubjectId, n.WorkspaceId, n.UserId, n.Resolution);

    private static DateTimeOffset Utc(DateTime at) => new(DateTime.SpecifyKind(at, DateTimeKind.Utc));
}

/// <summary>Where notifications are kept.</summary>
public interface INotificationRepository
{
    /// <summary>Keeps it. False when one with the same person and DedupeKey is already kept.</summary>
    Task<bool> AddAsync(UserNotification notification, CancellationToken ct = default);

    /// <summary>The person's newest first, in the workspace.</summary>
    Task<IReadOnlyList<UserNotification>> ListAsync(string userId, string workspaceId, int take, CancellationToken ct = default);

    /// <summary>Unread ones, of one type or all.</summary>
    Task<int> CountUnreadAsync(string userId, string workspaceId, string? type, CancellationToken ct = default);

    Task<bool> ExistsAsync(string userId, string workspaceId, Guid id, CancellationToken ct = default);

    /// <summary>The person's notifications of these types about this subject since then, newest first.</summary>
    Task<IReadOnlyList<UserNotification>> ListAboutAsync(string userId, string workspaceId, string subjectId, IReadOnlyCollection<string> types,
        DateTime since, CancellationToken ct = default);

    /// <summary>Marks one (or, with null, every one) read. How many changed.</summary>
    Task<int> MarkReadAsync(string userId, string workspaceId, Guid? id, DateTime now, CancellationToken ct = default);

    /// <summary>Marks every open action of this type about this subject done. The people whose bell changed.</summary>
    Task<IReadOnlyList<string>> ResolveAsync(string workspaceId, string type, string subjectId, string resolution, string? note, DateTime now, CancellationToken ct = default);
}

/// <summary>Tells a person's open pages in the workspace that their notifications changed, so the bell reads again.</summary>
public interface INotificationLive
{
    Task ChangedAsync(string workspaceId, IReadOnlyCollection<string> userIds, CancellationToken ct = default);
}

/// <summary>Sends a push to phones. The tokens it answers with no longer reach a phone (the app was removed).</summary>
public interface IPushSender
{
    bool Configured { get; }

    Task<IReadOnlyList<string>> SendAsync(IReadOnlyList<string> tokens, PushPayload push, CancellationToken ct = default);
}

/// <summary>No push service set up (Firebase:ServiceAccountJson or ServiceAccountPath): notifications reach the bell only.</summary>
public sealed class NoPushSender : IPushSender
{
    public bool Configured => false;

    public Task<IReadOnlyList<string>> SendAsync(IReadOnlyList<string> tokens, PushPayload push, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<string>>([]);
}
