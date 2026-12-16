using Parrot.SharedComponents.DesignSystem;
using Parrot.SharedComponents.DesignSystem.Mobile;
using Parrot.SharedComponents.Layout;

namespace Parrot.Mobile.AppHost;

public sealed record MobileNavigationGroup(string Title, IReadOnlyList<NavEntry> Entries);

/// <summary>Mobile arrangement of existing destinations, not changes to the web's navigation.</summary>
public static class MobileNavigationMap
{
    // Five tabs (designer, 12 November 2026): Products joins them, since vendors change stock and prices daily.
    public static IReadOnlyList<MobileNavigationItem> Tabs(MobileShellSnapshot context) => [
        new("overview", "Overview", MobileRoutes.Overview, IconName.RiHome5Fill),
        new("inbox", "Inbox", MobileRoutes.Inbox, IconName.RiInbox2Fill, context.InboxCount),
        new("tasks", "Tasks", MobileRoutes.Tasks, IconName.RiClipboardFill, context.TaskCount),
        new("products", "Products", MobileRoutes.Products, IconName.RiShoppingBag3Fill),
        new("more", "More", MobileRoutes.More, IconName.RiMore2Fill)
    ];

    /// <summary>
    /// A screen's one main action, shown as a round + above the tab bar (designer, 12 November 2026, style F): only
    /// screens with something to add have one. Null shows nothing. Forms for screens not built yet say so for now.
    /// </summary>
    public static MobileScreenAction? Action(string path) => path switch
    {
        MobileRoutes.Products => new("Add product"),
        MobileRoutes.Tasks => new("New task"),
        MobileRoutes.Customers => new("Add customers"),
        // Agents: in its header instead; its rows end in buttons and switches, which the round + covered (designer,
        // 8 December 2026).
        _ => null,
    };
    public static readonly IReadOnlyList<MobileNavigationGroup> More = [
        // Two groups, not four headings over one row each (designer review, 27 November 2026).
        // Wallet beside Customers: money is the business's (designer, 9 December 2026).
        Group("Your business", MobileRoutes.Customers, MobileRoutes.Wallet, MobileRoutes.Channels, MobileRoutes.Insights),
        Group("Your agents", MobileRoutes.Agents, MobileRoutes.Knowledge)
    ];
    /// <summary>
    /// Where the Overview's mist shows at the top (designer, 9 December 2026): the five tabs and the main sections under
    /// More, the places you browse. Plain wherever you're doing one thing: a conversation, one item's page, an agent's
    /// settings and its conversations, checks and tests, imports, connecting a channel, Settings and Notifications.
    /// </summary>
    public static bool ShowsMist(string path) => path is MobileRoutes.Overview or MobileRoutes.Inbox or MobileRoutes.Tasks
        or MobileRoutes.Products or MobileRoutes.More or MobileRoutes.Customers or MobileRoutes.Wallet or MobileRoutes.Channels
        or MobileRoutes.Insights or MobileRoutes.Agents or MobileRoutes.Knowledge;
    public static string PathOnly(string relative) => "/" + relative.Split('?', '#')[0].Trim('/');
    public static bool IsSettingsDetail(string path) => path is MobileRoutes.Profile or MobileRoutes.ProfileEmail or MobileRoutes.Appearance or MobileRoutes.Security or MobileRoutes.ChangePassword or MobileRoutes.TwoFactor or MobileRoutes.Sessions or MobileRoutes.NotificationSettings or MobileRoutes.BusinessProfile or MobileRoutes.Billing;
    public static bool IsAuxiliary(string path) => path is MobileRoutes.Settings or MobileRoutes.Notifications || IsSettingsDetail(path);
    public static bool IsConversation(string path) => path == MobileRoutes.InboxThread;
    /// <summary>A task's own page: a Back button, and its actions where the tab bar was.</summary>
    public static bool IsTask(string path) => path == MobileRoutes.TaskDetail;
    /// <summary>An item's own page: a Back button, and Save where the tab bar was.</summary>
    public static bool IsProduct(string path) => path == MobileRoutes.ProductDetail || path == MobileRoutes.ProductImport;
    /// <summary>A page one level under a list, with its own actions in place of the tab bar.</summary>
    public static bool IsDetail(string path) => IsTask(path) || IsProduct(path) || IsCustomer(path) || IsKnowledgeTool(path) || IsChannelSetup(path) || IsSettingsDetail(path) || IsAgent(path);
    /// <summary>An agent's own page: a Back button to Agents, and its actions where the tab bar was.</summary>
    public static bool IsAgent(string path) => path is MobileRoutes.AgentDetail or MobileRoutes.AgentCreate or MobileRoutes.AgentsSetting || IsAgentSetting(path);
    /// <summary>One of an agent's settings pages: Back returns to that agent.</summary>
    public static bool IsAgentSetting(string path) => path is MobileRoutes.AgentJob or MobileRoutes.AgentKnowledge or MobileRoutes.AgentPersonality or MobileRoutes.AgentHandover or MobileRoutes.AgentTell or MobileRoutes.AgentTest;
    /// <summary>A customer's own page: a Back button, and Open conversation where the tab bar was.</summary>
    public static bool IsCustomer(string path) => path == MobileRoutes.CustomerDetail || path == MobileRoutes.CustomerImport;
    /// <summary>Checking what was found, or testing as a customer: a Back button to Knowledge, and its own bar where the tab bar was.</summary>
    public static bool IsKnowledgeTool(string path) => path == MobileRoutes.KnowledgeCheck || path == MobileRoutes.KnowledgeTest;
    /// <summary>Connecting a channel: a Back button to Channels, and its own bar where the tab bar was.</summary>
    public static bool IsChannelSetup(string path) => path == MobileRoutes.ChannelSetup;
    /// <summary>
    /// A page under More that keeps the whole screen for itself, without the tabs (designer, 23 November 2026:
    /// Customers; 24 November 2026: Channels). Back returns to More; a round + stays, alone, where it always is.
    /// </summary>
    // Pages opened from the top bar (Notifications, Settings) are a level down with Back, as Instagram's activity and
    // WhatsApp's settings are: no tab bar, so no tab claims to be the one you're on (notifications audit, 25 November 2026).
    public static bool HidesTabs(string path) => path is MobileRoutes.Customers or MobileRoutes.Wallet or MobileRoutes.Channels or MobileRoutes.Agents or MobileRoutes.Notifications or MobileRoutes.Settings;
    /// <summary>The list a detail page belongs to, and its name for Back.</summary>
    public static (string Path, string Name) ListOf(string path) => IsProduct(path) ? (MobileRoutes.Products, "Products")
        : IsCustomer(path) ? (MobileRoutes.Customers, "Customers") : IsKnowledgeTool(path) ? (MobileRoutes.Knowledge, "Knowledge")
        : IsChannelSetup(path) ? (MobileRoutes.Channels, "Channels") : IsAgentSetting(path) ? (MobileRoutes.AgentDetail, "Back") : IsAgent(path) ? (MobileRoutes.Agents, "Agents") : path is MobileRoutes.ChangePassword or MobileRoutes.TwoFactor or MobileRoutes.Sessions ? (MobileRoutes.Security, "Sign-in & security")
        : path == MobileRoutes.ProfileEmail ? (MobileRoutes.Profile, "Profile")
        : IsSettingsDetail(path) ? (MobileRoutes.Settings, "Settings") : (MobileRoutes.Tasks, "Tasks");
    public static string TabFor(string path, string auxiliaryTab = "overview") => path switch {
        MobileRoutes.Overview => "overview", MobileRoutes.Inbox or MobileRoutes.InboxThread => "inbox", MobileRoutes.Tasks or MobileRoutes.TaskDetail => "tasks", MobileRoutes.Products or MobileRoutes.ProductDetail or MobileRoutes.ProductImport => "products",
        MobileRoutes.Settings or MobileRoutes.Notifications => auxiliaryTab, _ when IsSettingsDetail(path) => auxiliaryTab, _ => "more"
    };
    public static bool IsMoreChild(string path) => More.SelectMany(group => group.Entries).Any(entry => entry.Path == path);
    private static MobileNavigationGroup Group(string title, params string[] paths) =>
        new(title, paths.Select(path => NavMap.Primary.Single(entry => entry.Path == path)).ToArray());
}
