using System.Globalization;
using Parrot.Web.Features.Settings;

namespace Parrot.Web.Features.Notifications;

/// <summary>
/// The phone's notification channels (Android's "notification categories"): one per group in Settings › Notifications,
/// plus urgent tasks on their own, so a person can give urgent work its own sound, or silence chats without missing
/// what needs them (designer, 25 November 2026).
/// </summary>
public enum PushChannel { NeedsYou, UrgentTasks, Tasks, Chats, Payments, Connections, Billing, Security }

/// <summary>A channel as the phone's settings list it. Interrupts: shows over whatever is on screen, with sound.</summary>
public sealed record PushChannelInfo(PushChannel Channel, string Id, string Name, string Description, bool Interrupts);

/// <summary>A type that can reach a phone. <paramref name="From"/>: the group's level from which it does; Important
/// means Important or Everything, Everything means only Everything.</summary>
public sealed record PushRule(NotificationType Type, AlertGroup Group, AlertLevel From, PushChannel Channel);

/// <summary>
/// What reaches a phone as a push when yára isn't open (designer, 25 November 2026). Push is for what needs you:
/// your agent's questions and approvals, customers and tasks given to you, urgent tasks, a teammate's question and
/// your account's security, always. Due and late tasks, a channel that stopped working, a payment problem and new
/// chats come too unless turned down. Everything else waits in the bell. Each has the catalogue's fixed headline and,
/// under it, the bell's detail (the customer, the task, the amount), so the person can tell whether to open it now
/// (designer, 25 November 2026); a phone set to hide sensitive content shows only the headline on its lock screen.
/// Repeats of one type become one notification with a count. The API sends them; this is the agreed list it sends from.
/// </summary>
public static class NotificationPush
{
    public static IReadOnlyList<PushChannelInfo> Channels { get; } =
    [
        new(PushChannel.NeedsYou, "needs-you", "Needs you", "Your agent's questions and approvals, and customers and tasks given to you", true),
        new(PushChannel.UrgentTasks, "urgent-tasks", "Urgent tasks", "Tasks marked urgent", true),
        new(PushChannel.Tasks, "tasks", "Tasks and bookings", "Tasks due today or running late, and bookings", false),
        new(PushChannel.Chats, "chats", "Customers and chats", "New conversations and messages", false),
        new(PushChannel.Payments, "payments", "Payments", "Payments from customers, and any that fail", false),
        new(PushChannel.Connections, "connections", "Channels", "A channel, tool or agent that stops working", false),
        new(PushChannel.Billing, "billing", "Plan and billing", "Your conversation limit and plan payments", false),
        new(PushChannel.Security, "security", "Account and security", "New sign-ins and password changes", true),
    ];

    public static IReadOnlyList<PushRule> Rules { get; } =
    [
        new(NotificationType.AgentQuestion, AlertGroup.NeedsYou, AlertLevel.Important, PushChannel.NeedsYou),
        new(NotificationType.AgentApproval, AlertGroup.NeedsYou, AlertLevel.Important, PushChannel.NeedsYou),
        new(NotificationType.HumanHandoverTask, AlertGroup.NeedsYou, AlertLevel.Important, PushChannel.NeedsYou),
        new(NotificationType.TaskAssigned, AlertGroup.NeedsYou, AlertLevel.Important, PushChannel.NeedsYou),
        new(NotificationType.TaskNeedsAttention, AlertGroup.NeedsYou, AlertLevel.Important, PushChannel.NeedsYou),
        new(NotificationType.TeamQuestionAsked, AlertGroup.NeedsYou, AlertLevel.Important, PushChannel.NeedsYou),
        new(NotificationType.TaskUrgent, AlertGroup.NeedsYou, AlertLevel.Important, PushChannel.UrgentTasks),
        new(NotificationType.TaskDue, AlertGroup.Tasks, AlertLevel.Important, PushChannel.Tasks),
        new(NotificationType.TaskOverdue, AlertGroup.Tasks, AlertLevel.Important, PushChannel.Tasks),
        new(NotificationType.TeamQuestionAnswered, AlertGroup.Tasks, AlertLevel.Everything, PushChannel.Tasks),
        new(NotificationType.BookingConfirmed, AlertGroup.Tasks, AlertLevel.Everything, PushChannel.Tasks),
        new(NotificationType.BookingChanged, AlertGroup.Tasks, AlertLevel.Everything, PushChannel.Tasks),
        new(NotificationType.BookingCancelled, AlertGroup.Tasks, AlertLevel.Everything, PushChannel.Tasks),
        new(NotificationType.ChatStarted, AlertGroup.Chats, AlertLevel.Important, PushChannel.Chats),
        new(NotificationType.ChatMessage, AlertGroup.Chats, AlertLevel.Everything, PushChannel.Chats),
        new(NotificationType.PaymentProblem, AlertGroup.Payments, AlertLevel.Important, PushChannel.Payments),
        new(NotificationType.PaymentReceived, AlertGroup.Payments, AlertLevel.Everything, PushChannel.Payments),
        new(NotificationType.ConnectionAttention, AlertGroup.Connections, AlertLevel.Important, PushChannel.Connections),
        new(NotificationType.AgentRecovery, AlertGroup.Connections, AlertLevel.Important, PushChannel.Connections),
        new(NotificationType.ToolActionFailed, AlertGroup.Connections, AlertLevel.Important, PushChannel.Connections),
        new(NotificationType.UsageLimitReached, AlertGroup.Billing, AlertLevel.Important, PushChannel.Billing),
        new(NotificationType.BillingPaymentFailed, AlertGroup.Billing, AlertLevel.Important, PushChannel.Billing),
        new(NotificationType.SignInDetected, AlertGroup.Account, AlertLevel.Important, PushChannel.Security),
        new(NotificationType.PasswordChanged, AlertGroup.Account, AlertLevel.Important, PushChannel.Security),
        // Bell only: things to review in Knowledge, a task's update, an import, nearing the limit, a teammate joining.
    ];

    public static PushRule? Rule(NotificationType type) => Rules.FirstOrDefault(rule => rule.Type == type);
    public static PushChannelInfo Channel(PushChannel channel) => Channels.First(info => info.Channel == channel);

    /// <summary>Whether this type reaches the phone with these choices, now: its group is turned up far enough, and
    /// it isn't quiet hours (it still waits in the bell).</summary>
    public static bool Sends(NotificationType type, NotificationSettings settings, DateTimeOffset now, TimeZoneInfo zone) =>
        Allows(type, settings) && !NotificationDelivery.Quiet(settings, now, zone);

    /// <summary>The group's choice alone, without quiet hours.</summary>
    public static bool Allows(NotificationType type, NotificationSettings settings)
    {
        if (Rule(type) is not { } rule) return false;
        return settings.LevelOf(rule.Group) switch
        {
            AlertLevel.Everything => true,
            AlertLevel.Important => rule.From == AlertLevel.Important,
            _ => false,
        };
    }

    /// <summary>The push's headline: the type's fixed one, or its count when several are waiting ("4 tasks need your
    /// attention."). It is also what a lock screen set to hide sensitive content shows on its own.</summary>
    public static string Headline(NotificationType type, int count = 1)
    {
        var definition = NotificationCatalogue.Find(type);
        if (count > 1)
        {
            var many = definition?.Many ?? type switch
            {
                NotificationType.AgentQuestion => "Your agent has {0} questions for you.",
                NotificationType.AgentApproval => "Your agent has {0} actions that need your approval.",
                _ => null,
            };
            if (many is not null) return string.Format(CultureInfo.InvariantCulture, many, count);
        }
        return definition?.Title ?? "An update is available in yára.";
    }

    /// <summary>
    /// The push's second line: the bell's detail for the newest one waiting ("Grace Nwosu asked about delivery to
    /// Abuja"). It tells the person whether to open it now or later (designer, 25 November 2026). When several are
    /// waiting the headline already has the count, as messaging apps do, so the line stays the newest one's own words.
    /// Null when there is nothing beyond the headline.
    /// </summary>
    public static string? Detail(IReadOnlyCollection<AppNotification> waiting)
    {
        if (waiting.OrderByDescending(item => item.At).FirstOrDefault() is not { } newest) return null;
        var detail = string.IsNullOrWhiteSpace(newest.Detail) ? NotificationCatalogue.OutcomeText(newest) : newest.Detail.Trim();
        return string.IsNullOrWhiteSpace(detail) ? null : detail;
    }

    /// <summary>Repeats of one type share a key, so the phone shows one notification and updates its count.</summary>
    public static string GroupKey(NotificationType type) => NotificationCatalogue.Find(type)?.Key ?? "update";
}
