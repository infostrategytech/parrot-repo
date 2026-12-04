using Parrot.Web.Features.Notifications;

namespace Parrot.Mobile.AppHost;

/// <summary>Whether this phone lets yára notify: not asked yet, allowed, or turned off (in Android's settings, or by
/// refusing twice, after which only the phone's settings can turn it back on).</summary>
public enum MobilePushPermission { Unknown, NotAsked, Allowed, Blocked, Unsupported }

/// <summary>One notification on the phone: the type's fixed headline, then the detail that says whether to open it now
/// (the customer, the task, the amount: the bell's second line), the channel it rings on, and the page it opens.
/// Repeats share a GroupKey, so the phone shows one with a count and the newest's detail. Where the phone is set to
/// hide sensitive content on the lock screen, only the headline shows there.</summary>
public sealed record MobilePushMessage(PushChannel Channel, string GroupKey, string Title, string Route, int Count = 1, string? Detail = null);

/// <summary>
/// The phone's own notifications (designer, 25 November 2026). Asking is the person's choice, at a moment that explains
/// why: after naming the business, or from Settings, never on first launch. Remote push (Firebase on Android, Apple's
/// service on iPhone) arrives through the same messages once the API sends them; until then Settings › Notifications
/// can send sample ones to try the lock screen, channels and tap-to-open.
/// </summary>
public interface IMobilePush
{
    bool Available { get; }
    Task<MobilePushPermission> PermissionAsync();
    /// <summary>Shows the phone's own permission prompt where it still can; otherwise returns the state as it is.</summary>
    Task<MobilePushPermission> RequestAsync();
    /// <summary>yára's page in the phone's settings, where notifications and each channel can be changed.</summary>
    void OpenSettings();
    Task ShowAsync(MobilePushMessage message);
    /// <summary>Takes one off the phone, when it was handled somewhere else.</summary>
    Task ClearAsync(string groupKey);

    /// <summary>The person's own switch for push on this phone (Settings › Notifications), on top of Android's
    /// permission: off, nothing is posted here (the API stops sending to this phone once it keeps the choice).</summary>
    bool Enabled { get; }
    void SetEnabled(bool on);
}

public sealed class UnavailableMobilePush : IMobilePush
{
    public bool Available => false;
    public Task<MobilePushPermission> PermissionAsync() => Task.FromResult(MobilePushPermission.Unsupported);
    public Task<MobilePushPermission> RequestAsync() => Task.FromResult(MobilePushPermission.Unsupported);
    public void OpenSettings() { }
    public Task ShowAsync(MobilePushMessage message) => Task.CompletedTask;
    public Task ClearAsync(string groupKey) => Task.CompletedTask;
    public bool Enabled => false;
    public void SetEnabled(bool on) { }
}

/// <summary>The browser preview: the prompt is pretended (allowed once asked), and nothing reaches a tray.</summary>
public sealed class PreviewMobilePush : IMobilePush
{
    private MobilePushPermission _state = MobilePushPermission.NotAsked;
    public bool Available => true;
    public IReadOnlyList<MobilePushMessage> Shown => _shown;
    private readonly List<MobilePushMessage> _shown = [];
    public Task<MobilePushPermission> PermissionAsync() => Task.FromResult(_state);
    public Task<MobilePushPermission> RequestAsync() { if (_state == MobilePushPermission.NotAsked) _state = MobilePushPermission.Allowed; return Task.FromResult(_state); }
    public void OpenSettings() { }
    public Task ShowAsync(MobilePushMessage message) { _shown.RemoveAll(item => item.GroupKey == message.GroupKey); _shown.Add(message); return Task.CompletedTask; }
    public Task ClearAsync(string groupKey) { _shown.RemoveAll(item => item.GroupKey == groupKey); return Task.CompletedTask; }
    public bool Enabled { get; private set; } = true;
    public void SetEnabled(bool on) => Enabled = on;
}

/// <summary>
/// Where a notification opens on the phone. The API's links are the web's pages ("/dashboard/tasks/T-1042"); the phone
/// has its own for some ("/dashboard/tasks/task?id=T-1042"). Anything it can't place opens Notifications, never a
/// blank page.
/// </summary>
public static class MobileNotificationLinks
{
    public static string Route(string? href)
    {
        if (!NotificationCatalogue.IsInternalDestination(href)) return MobileRoutes.Notifications;
        var path = href!.Split('?', '#')[0].TrimEnd('/');
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts[0] != "dashboard") return parts.FirstOrDefault() == "ai-operations" ? MobileRoutes.Agents : MobileRoutes.Notifications;
        var section = parts.Length > 1 ? parts[1] : "";
        var id = parts.Length > 2 ? Uri.UnescapeDataString(parts[2]) : null;
        return section switch
        {
            "" => MobileRoutes.Overview,
            "tasks" when id is { Length: > 0 } && id != "task" => MobileRoutes.TaskPage(id),
            "tasks" => MobileRoutes.Tasks,
            "customers" when id is { Length: > 0 } && id != "customer" && id != "import" => MobileRoutes.CustomerPage(id),
            "customers" => MobileRoutes.Customers,
            // A chat's own page needs the channel and the customer's handle, which a web link doesn't carry.
            "inbox" or "conversations" => MobileRoutes.Inbox,
            "knowledge" when id is "review" or "check" => MobileRoutes.KnowledgeCheck,
            "knowledge" => MobileRoutes.Knowledge,
            "channels" => MobileRoutes.Channels,
            "products" or "catalog" => MobileRoutes.Products,
            "ai-operations" or "ai-agents" => MobileRoutes.Agents,
            "insights" => MobileRoutes.Insights,
            "settings" => MobileRoutes.Settings,
            "notifications" => MobileRoutes.Notifications,
            _ => MobileRoutes.Notifications,
        };
    }
}
