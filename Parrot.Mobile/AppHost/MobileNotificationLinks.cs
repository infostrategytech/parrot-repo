using Parrot.Web.Features.Notifications;

namespace Parrot.Mobile.AppHost;

/// <summary>
/// Where a notification opens on the phone, from the bell or a push. The API's links are the web's pages
/// ("/dashboard/tasks/T-1042"); the phone opens its own page for the same thing ("/dashboard/tasks/task?id=T-1042"):
/// the task, the chat, the agent, the wallet, the settings page. Anything it can't place opens Notifications, never a
/// blank page or somewhere outside the app.
/// </summary>
public static class MobileNotificationLinks
{
    public static string Route(string? href)
    {
        if (!NotificationCatalogue.IsInternalDestination(href)) return MobileRoutes.Notifications;
        var address = href!.Split('#')[0].Split('?', 2);
        var query = address.Length > 1 ? address[1] : "";
        var parts = address[0].Split('/', StringSplitOptions.RemoveEmptyEntries);
        // Older links name AI operations without /dashboard.
        if (parts.FirstOrDefault() == "ai-operations") parts = ["dashboard", .. parts];
        if (parts.Length == 0 || parts[0] != "dashboard") return MobileRoutes.Notifications;
        var section = parts.Length > 1 ? parts[1] : "";
        var id = parts.Length > 2 ? Uri.UnescapeDataString(parts[2]) : null;
        return section switch
        {
            "" => MobileRoutes.Overview,
            "tasks" when id is { Length: > 0 } && id != "task" => MobileRoutes.TaskPage(id),
            "tasks" => MobileRoutes.Tasks,
            "customers" when id is { Length: > 0 } && id != "customer" && id != "import" => MobileRoutes.CustomerPage(id),
            "customers" => MobileRoutes.Customers,
            "inbox" or "conversations" => Chat(id) ?? MobileRoutes.Inbox,
            "knowledge" when id is "review" or "check" || Asks(query, "review") => MobileRoutes.KnowledgeCheck,
            "knowledge" => MobileRoutes.Knowledge,
            "channels" => MobileRoutes.Channels,
            "tools" => MobileRoutes.Tools,
            "wallet" => MobileRoutes.Wallet,
            "products" or "catalog" => MobileRoutes.Products,
            "ai-operations" or "ai-agents" when id is { Length: > 0 } and not ("new-agent" or "settings" or "agent") => MobileRoutes.AgentPage(id),
            "ai-operations" or "ai-agents" => MobileRoutes.Agents,
            "insights" => MobileRoutes.Insights,
            "settings" => Setting(id),
            _ => MobileRoutes.Notifications,
        };
    }

    // The web names a chat "{connection id}:{customer}" (/dashboard/inbox/53d0…:2348012345678); the phone's chat page
    // takes the two apart. A customer's reference can itself hold a colon, so only the first one splits.
    private static string? Chat(string? id)
    {
        if (id is null || id.IndexOf(':') is not (> 0 and var colon)) return null;
        var sender = id[(colon + 1)..];
        return Guid.TryParse(id[..colon], out var connection) && sender.Length > 0 ? MobileRoutes.Thread(connection, sender) : null;
    }

    // Settings › a tab on the web is that page on the phone, where it has one.
    private static string Setting(string? tab) => tab switch
    {
        "billing" => MobileRoutes.Billing,
        "security" => MobileRoutes.Security,
        "notifications" => MobileRoutes.NotificationSettings,
        "business" => MobileRoutes.BusinessProfile,
        "profile" => MobileRoutes.Profile,
        "activity" => MobileRoutes.ActivityLog,
        "wallet" => MobileRoutes.Wallet,
        _ => MobileRoutes.Settings,
    };

    // "?review=1" or "?review": the web's way of opening Knowledge on the things to check.
    private static bool Asks(string query, string flag) => query.Split('&').Any(part =>
        part == flag || (part.StartsWith(flag + "=", StringComparison.Ordinal) && part[(flag.Length + 1)..] is not ("0" or "false" or "")));
}
