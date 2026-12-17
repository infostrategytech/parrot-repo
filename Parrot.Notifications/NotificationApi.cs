using Parrot.Web.Features.Settings;

namespace Parrot.Web.Features.Notifications;

/// <summary>
/// One line of the bell as the API sends it (GET api/notifications), and as the web and the phone read it. Names are
/// sent as text (the catalogue's: TeamQuestionAsked, NeedsYou, Action, Team), so a newer API never breaks an older app.
/// </summary>
public sealed record NotificationItem(
    Guid Id,
    string Group,
    string Kind,
    string Mark,
    string Text,
    string Place,
    DateTimeOffset At,
    bool Unread,
    string? Href,
    DateTimeOffset? ResolvedAt,
    string? ResolvedNote,
    string Type,
    string? AgentId,
    string? AgentName,
    string? Detail,
    string? SubjectId,
    string WorkspaceId,
    string RecipientId,
    string? Resolution);

/// <summary>GET api/notifications/unread-count.</summary>
public sealed record UnreadNotifications(int Unread);

/// <summary>The bell's API, said once for the web and the phone.</summary>
public static class NotificationApi
{
    public const string ListPath = "api/notifications";
    public const string ReadAllPath = "api/notifications/read-all";

    /// <summary>The messaging hub's call when a person's notifications changed. It carries nothing: read again.</summary>
    public const string ChangedMethod = "notificationsChanged";

    /// <summary>How many the bell reads: enough for Everything's Today, Yesterday and Earlier.</summary>
    public const int Take = 100;

    public static string List(int take = Take) => $"{ListPath}?take={take}";

    public static string Read(string id) => $"{ListPath}/{Uri.EscapeDataString(id)}/read";

    /// <summary>The line as the bell shows it. A name this app doesn't know yet is shown as the nearest it does.</summary>
    public static AppNotification ToApp(NotificationItem item) => new(
        item.Id.ToString(),
        Parse(item.Group, AlertGroup.NeedsYou),
        Parse(item.Kind, NotificationKind.Update),
        Parse(item.Mark, NotificationMark.Problem),
        item.Text,
        item.Place,
        item.At,
        item.Unread,
        item.Href,
        item.ResolvedAt,
        item.ResolvedNote,
        Parse(item.Type, NotificationType.Legacy),
        item.AgentId,
        item.AgentName,
        item.Detail,
        item.SubjectId,
        item.WorkspaceId,
        item.RecipientId,
        Parse(item.Resolution, NotificationResolution.Completed));

    private static T Parse<T>(string? name, T fallback) where T : struct, Enum =>
        !string.IsNullOrWhiteSpace(name) && !int.TryParse(name, out _) && Enum.TryParse(name, ignoreCase: true, out T value) ? value : fallback;
}
