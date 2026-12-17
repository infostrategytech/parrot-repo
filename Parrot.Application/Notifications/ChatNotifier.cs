using Parrot.Application.Messaging;
using Parrot.Application.Teams;
using Parrot.Application.Workspaces;
using Parrot.Domain.Entities;
using Parrot.Domain.Enums;
using Parrot.Web.Features.Notifications;
using Parrot.Web.Features.Settings;

namespace Parrot.Application.Notifications;

/// <summary>
/// A customer's message, into the bell of everyone who can read that chat (the owner, and teammates who can view
/// conversations on that channel). A customer writing after a quiet spell has started a conversation: in the bell and
/// pushed (the designer's push list). A further message in the same conversation is a new message: in the bell, and
/// pushed only to those who turn Chats up to Everything. While a chat's notification is still unread, more messages
/// add nothing: the bell already says it. The words are who and where ("Ada Obi on WhatsApp"), never the message.
/// </summary>
public sealed class ChatNotifier(
    IWorkspaceRepository workspaces,
    ITeamRepository team,
    IWorkspaceAccessService access,
    INotificationRepository store,
    NotificationService notifications,
    TimeProvider clock)
{
    /// <summary>A customer quiet this long who writes again has started a new conversation.</summary>
    public static readonly TimeSpan ConversationGap = TimeSpan.FromHours(12);

    /// <summary>A message older than this when it reaches here is a replay (a restart, a backlog): it's in the Inbox, not news.</summary>
    public static readonly TimeSpan TooOld = TimeSpan.FromHours(1);

    public const string Place = "Inbox";

    private static readonly string[] ChatTypes = [nameof(NotificationType.ChatStarted), nameof(NotificationType.ChatMessage)];

    /// <summary>The web's chat: /dashboard/inbox/{connection}:{customer} (the phone opens its own page for it).</summary>
    public static string ChatHref(Guid connectionId, string customer) => $"/dashboard/inbox/{connectionId}:{Uri.EscapeDataString(customer)}";

    /// <summary>The people told, by type. Empty when it isn't a customer's message, or is old, or nobody can read it.</summary>
    public async Task<IReadOnlyList<string>> NotifyAsync(StoredMessage message, CancellationToken ct = default)
    {
        string? workspaceId = string.IsNullOrWhiteSpace(message.WorkspaceId) ? message.OwnerUserId : message.WorkspaceId;
        if (message.Outgoing || message.ConnectionId is not { } connection || string.IsNullOrWhiteSpace(workspaceId)
            || string.IsNullOrWhiteSpace(message.Sender) || clock.GetUtcNow().UtcDateTime - message.PersistedAt > TooOld)
        {
            return [];
        }

        string subject = $"{connection}:{message.Sender}";
        DateTime since = clock.GetUtcNow().UtcDateTime - ConversationGap;
        List<string> started = [], more = [];
        foreach (string userId in await ReadersAsync(workspaceId, connection, message.Platform))
        {
            IReadOnlyList<UserNotification> recent = await store.ListAboutAsync(userId, workspaceId, subject, ChatTypes, since, ct);
            if (recent.Any(n => n.ReadAt is null && n.ResolvedAt is null)) continue;
            (recent.Count == 0 ? started : more).Add(userId);
        }

        string who = string.IsNullOrWhiteSpace(message.SenderName) ? "A customer" : message.SenderName.Trim();
        string detail = $"{who} on {PlatformName(message.Platform)}";
        string href = ChatHref(connection, message.Sender);
        List<string> told = [];
        if (started.Count > 0)
        {
            told.AddRange(await notifications.NotifyAsync(Notice(workspaceId, NotificationType.ChatStarted, href, detail, subject, message.MessageId), started, ct));
        }

        if (more.Count > 0)
        {
            told.AddRange(await notifications.NotifyAsync(Notice(workspaceId, NotificationType.ChatMessage, href, detail, subject, message.MessageId), more, ct));
        }

        return told;
    }

    private static Notice Notice(string workspaceId, NotificationType type, string href, string detail, string subject, string messageId) =>
        new(workspaceId, type, AlertGroup.Chats, NotificationKind.Update, NotificationMark.Chat, Place, href, detail, subject,
            DedupeKey: $"chat:{messageId}");

    /// <summary>The owner, then teammates whose access here lets them read this channel's conversations.</summary>
    private async Task<IReadOnlyList<string>> ReadersAsync(string workspaceId, Guid connection, MessagingPlatform platform)
    {
        if (await workspaces.GetByIdAsync(workspaceId) is not { } workspace) return [];
        List<string> readers = [workspace.OwnerId];
        foreach (WorkspaceGrant grant in await team.ListTeamGrantsAsync(workspace.OwnerId))
        {
            if (grant.WorkspaceId is not null && grant.WorkspaceId != workspaceId || readers.Contains(grant.UserId)) continue;
            if (await access.GetAsync(grant.UserId, workspaceId) is { } granted && granted.Can(WorkspacePermissions.ConversationsView)
                && granted.CanReach(connection) && granted.CanReach(platform))
            {
                readers.Add(grant.UserId);
            }
        }

        return readers;
    }

    public static string PlatformName(MessagingPlatform platform) => platform switch
    {
        MessagingPlatform.WhatsApp => "WhatsApp",
        MessagingPlatform.Facebook => "Facebook",
        MessagingPlatform.Instagram => "Instagram",
        MessagingPlatform.TikTok => "TikTok",
        _ => "a channel",
    };
}
