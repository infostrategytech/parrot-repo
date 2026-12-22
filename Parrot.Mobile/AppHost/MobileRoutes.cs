namespace Parrot.Mobile.AppHost;

/// <summary>Mobile destinations aligned with the existing shared navigation.</summary>
public static class MobileRoutes
{
    /// <summary>The first screen when signed out: the ways in (designer, 24 November 2026).</summary>
    public const string Welcome = "/welcome";
    /// <summary>The last step of a new account: the business's name and logo.</summary>
    public const string SetUpBusiness = "/welcome/business";
    public const string AddWorkspace = "/dashboard/workspaces/add";
    /// <summary>After naming the business: whether the phone may notify, with why, before Android asks.</summary>
    public const string AllowNotifications = "/welcome/notifications";
    public const string AllowFingerprint = "/welcome/fingerprint";
    /// <summary>Two-factor at sign-in: the code from the authenticator app (the web's "Confirm it's you").</summary>
    public const string ConfirmSignIn = "/verify-sign-in";
    public const string SignIn = "/login";
    public const string Register = "/register";
    public const string VerifyEmail = "/verify-email";
    public const string ForgotPassword = "/forgot-password";
    public const string ResetPassword = "/reset-password";
    public const string PasswordUpdated = "/reset-password/complete";
    public static string PasswordResetLink(MobileResetLink link) =>
        $"{ResetPassword}?userId={Uri.EscapeDataString(link.UserId)}&token={Uri.EscapeDataString(link.Token)}";
    public const string Overview = "/dashboard";
    public const string Inbox = "/dashboard/inbox";
    public const string InboxThread = "/dashboard/inbox/thread";
    public static string Thread(Guid connectionId, string sender) =>
        $"{InboxThread}?connection={connectionId:D}&sender={Uri.EscapeDataString(sender)}";
    /// <summary>A chat opened at one of its messages (a search result, as the web's, 13 December 2026).</summary>
    public static string Thread(Guid connectionId, string sender, string? messageId) => messageId is { Length: > 0 }
        ? $"{Thread(connectionId, sender)}&message={Uri.EscapeDataString(messageId)}" : Thread(connectionId, sender);
    /// <summary>A chat opened from the phone's notification of an agent's request, with the request open to decide there
    /// (designer, 21 December 2026: never decided on the notification, as a mistaken tap can cost the business).</summary>
    public const string FromPush = "push";
    public static string ThreadToDecide(Guid connectionId, string sender, string? approvalId) => approvalId is { Length: > 0 }
        ? $"{Thread(connectionId, sender)}&from={FromPush}&approval={Uri.EscapeDataString(approvalId)}" : Thread(connectionId, sender);
    public const string Tasks = "/dashboard/tasks";
    /// <summary>One task, as its own page one level under Tasks (designer, 19 November 2026).</summary>
    public const string TaskDetail = "/dashboard/tasks/task";
    public static string TaskPage(string id) => $"{TaskDetail}?id={Uri.EscapeDataString(id)}";
    public const string Agents = "/dashboard/ai-operations";
    /// <summary>One agent, as its own page one level under Agents (designer, 29 November 2026: one scrolling page).</summary>
    public const string AgentDetail = "/dashboard/ai-operations/agent";
    public static string AgentPage(string id) => $"{AgentDetail}?id={Uri.EscapeDataString(id)}";
    /// <summary>An agent's settings, one page each, named as the web's tabs (designer, 30 November 2026).</summary>
    public const string AgentJob = AgentDetail + "/job";
    public const string AgentKnowledge = AgentDetail + "/knowledge";
    public const string AgentPersonality = AgentDetail + "/personality";
    public const string AgentHandover = AgentDetail + "/handover";
    /// <summary>Telling an agent its job: a conversation, by voice or typing (designer, 30 November 2026).</summary>
    public const string AgentTell = AgentDetail + "/tell";
    /// <summary>Testing an agent as a customer, against its own job description (as the web's test chat).</summary>
    public const string AgentTest = AgentDetail + "/test";
    public static string AgentSetting(string page, string id) => $"{page}?id={Uri.EscapeDataString(id)}";
    /// <summary>Creating an agent (the web's address): its main job, then its name, look and where it answers; saved as a draft.</summary>
    public const string AgentCreate = Agents + "/new-agent";
    /// <summary>One of the settings every agent shares, a page of its own one level under Agents (designer, 13 December
    /// 2026, as the web's Settings tab): "voice", "first-message", "avoid" or "fallback".</summary>
    public const string AgentsSetting = Agents + "/settings";
    public static string SharedSetting(string key) => $"{AgentsSetting}?setting={Uri.EscapeDataString(key)}";
    public const string Knowledge = "/dashboard/knowledge";
    /// <summary>Checking what was found, one card at a time (the web's review deck), one level under Knowledge.</summary>
    public const string KnowledgeCheck = "/dashboard/knowledge/check";
    /// <summary>Test as a customer: a chat with the AI, answering only from what was approved, one level under Knowledge.</summary>
    public const string KnowledgeTest = "/dashboard/knowledge/test";
    /// <summary>Back on Knowledge, ready to teach the answer to a question the AI couldn't answer.</summary>
    public static string TeachKnowledge(string question) => $"{Knowledge}?ask={Uri.EscapeDataString(question)}";
    public const string Products = "/dashboard/products";
    /// <summary>One item, as its own page one level under Products (designer, 23 November 2026); a new one says how it starts.</summary>
    public const string ProductDetail = "/dashboard/products/item";
    public static string ProductPage(string id) => $"{ProductDetail}?id={Uri.EscapeDataString(id)}";
    /// <summary>A new item: "camera" or "gallery" opens with that photo picker first, "type" with the name.</summary>
    public static string NewProduct(string start) => $"{ProductDetail}?new={Uri.EscapeDataString(start)}";
    /// <summary>Bringing items in (step 3): "posts", "link" or "list" (a photo of a price list), then their review list.</summary>
    public const string ProductImport = "/dashboard/products/import";
    public static string ImportFrom(string from) => $"{ProductImport}?from={Uri.EscapeDataString(from)}";
    /// <summary>One item being brought in, checked on the item's page.</summary>
    public static string ReviewProduct(string key) => $"{ProductDetail}?review={Uri.EscapeDataString(key)}";
    public const string Tools = "/dashboard/tools";
    public const string Channels = "/dashboard/channels";
    /// <summary>Connecting one channel through its provider's own window (the Tech Provider path), one level under Channels.</summary>
    public const string ChannelSetup = "/dashboard/channels/connect";
    /// <summary>channel: whatsapp, instagram, facebook or x; route: the way in chosen (new, coexistence, or the channel's one).</summary>
    public static string ConnectChannel(string channel, string route) => $"{ChannelSetup}?channel={Uri.EscapeDataString(channel)}&route={Uri.EscapeDataString(route)}";
    public const string Customers = "/dashboard/customers";
    /// <summary>One customer, as their own page one level under Customers (designer, 23 November 2026).</summary>
    public const string CustomerDetail = "/dashboard/customers/customer";
    public static string CustomerPage(string id) => $"{CustomerDetail}?id={Uri.EscapeDataString(id)}";
    /// <summary>Importing customers: "photo", "contacts", "file" or "paste", then the review list.</summary>
    public const string CustomerImport = "/dashboard/customers/import";
    public static string ImportCustomersFrom(string from) => $"{CustomerImport}?from={Uri.EscapeDataString(from)}";
    public const string Insights = "/dashboard/insights";
    /// <summary>The business's money (the web's address): balance, the week, every movement and the links waiting to be paid.</summary>
    public const string Wallet = "/dashboard/wallet";
    public const string Settings = "/dashboard/settings";
    public const string Profile = Settings + "/profile";
    public const string ProfileEmail = Profile + "/email";
    public const string Security = Settings + "/security";
    public const string ChangePassword = Security + "/password";
    public const string TwoFactor = Security + "/two-factor";
    public const string Sessions = Security + "/sessions";
    public const string Appearance = Settings + "/appearance";
    /// <summary>What reaches this phone, and when (designer, 25 November 2026).</summary>
    public const string NotificationSettings = Settings + "/notifications";
    public const string BusinessProfile = Settings + "/business";
    public const string Billing = Settings + "/billing";
    /// <summary>Who changed what in the business, and from where (owner only).</summary>
    public const string ActivityLog = Settings + "/activity";
    public const string Notifications = "/dashboard/notifications";
    // Mobile-only grouped destination, not an overflow added to the web rail.
    public const string More = "/dashboard/more";

    private static readonly IReadOnlyDictionary<string, string> Legacy =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["/dashboard/conversations"] = Inbox,
            ["/dashboard/task-requests"] = Tasks,
            ["/dashboard/ai-agents"] = Agents,
            ["/dashboard/catalog"] = Products,
            ["/dashboard/contacts"] = Customers,
            ["/dashboard/qa-insights"] = Insights,
        };

    public static string? LegacyDestination(string baseRelativePath)
    {
        var suffixAt = baseRelativePath.IndexOfAny(['?', '#']);
        var path = suffixAt < 0 ? baseRelativePath : baseRelativePath[..suffixAt];
        var suffix = suffixAt < 0 ? "" : baseRelativePath[suffixAt..];
        var normalised = "/" + path.Trim('/');
        return Legacy.TryGetValue(normalised, out var destination)
            ? destination + suffix
            : null;
    }
}
