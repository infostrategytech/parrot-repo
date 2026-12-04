namespace Parrot.Web.Features.Settings;

// A person's notification choices, which the API doesn't keep yet (designer, 1 November 2026). Shared by the web and the
// phone (25 November 2026), so a choice made on one applies on the other once it's saved; see settings-backend-requests.
// Tasks and Payments start at the part that matters (designer, 25 November 2026): a phone buzzes for due, late and
// failed, not for every booking or payment, which still wait in the bell.

/// <summary>A few groups rather than every event: a seller can take it in at a glance. The bell and Settings use the
/// same ones (designer, 3 November 2026), so turning one down matches what was seen.</summary>
public enum AlertGroup { NeedsYou, Chats, Tasks, Payments, Connections, Billing, Account }

/// <summary>How much of a group reaches you outside yára: all of it, the part that matters, or none.</summary>
public enum AlertLevel { Everything, Important, Off }

/// <summary>One choice in a group's menu, in its own words, with a line saying what it means.</summary>
public sealed record AlertLevelOption(AlertLevel Level, string Label, string Detail);

/// <summary>Levels: the group's menu, first to last; empty when it's always on (Required). OwnersOnly: only the owner
/// sees it (the plan and its billing).</summary>
public sealed record AlertGroupInfo(AlertGroup Group, string Title, string Description, IReadOnlyList<AlertLevelOption> Levels,
    AlertLevel Default = AlertLevel.Everything, bool Required = false, bool OwnersOnly = false);

public static class AlertGroups
{
    // Standard words (designer, 25 November 2026): every group offers All, Important only and Off, in that order, and
    // each choice's line says what that means for the group. Channels has one kind, so it's simply On or Off. "Connections"
    // was renamed Channels (designer, 25 November 2026): it read as nothing until opened.
    public static IReadOnlyList<AlertGroupInfo> All { get; } =
    [
        new(AlertGroup.NeedsYou, "Needs you", "Your agent's questions and approvals, and customers and tasks given to you", [], Required: true),
        new(AlertGroup.Chats, "Messages", "New conversations and messages",
            [new(AlertLevel.Everything, "All", "Every new message in a chat you're handling"),
             new(AlertLevel.Important, "Important only", "When a customer starts a new conversation"),
             new(AlertLevel.Off, "Off", "Messages still show in Inbox")], AlertLevel.Important),
        new(AlertGroup.Tasks, "Tasks & bookings", "Tasks your agent creates, and bookings",
            [new(AlertLevel.Everything, "All", "New tasks, tasks due or late, and bookings made, moved or cancelled"),
             new(AlertLevel.Important, "Important only", "Tasks due today or running late"),
             new(AlertLevel.Off, "Off", "They still show in Tasks and the bell")], AlertLevel.Important),
        new(AlertGroup.Payments, "Payments", "What your customers pay",
            [new(AlertLevel.Everything, "All", "Every payment, and any that fail"),
             new(AlertLevel.Important, "Important only", "Failed payments and expired payment links"),
             new(AlertLevel.Off, "Off", "They still show in the bell")], AlertLevel.Important),
        new(AlertGroup.Connections, "Channels", "WhatsApp, Instagram and your other channels, tools and agents",
            [new(AlertLevel.Important, "On", "When a channel stops receiving messages, or a tool or agent stops working"),
             new(AlertLevel.Off, "Off", "It still shows in the bell")], AlertLevel.Important),
        new(AlertGroup.Billing, "Plan & billing", "Your yára plan",
            [new(AlertLevel.Everything, "All", "Receipts and renewals too"),
             new(AlertLevel.Important, "Important only", "Close to your conversation limit, or a plan payment failed"),
             new(AlertLevel.Off, "Off", "They still show in the bell")], AlertLevel.Important, OwnersOnly: true),
        new(AlertGroup.Account, "Account & security", "New sign-ins, password changes and your team", [], Required: true),
    ];

    public static AlertGroupInfo Of(AlertGroup group) => All.First(info => info.Group == group);
}

/// <summary>Pop-ups while yára is open: everything, only what needs you, or none.</summary>
public enum PopupLevel { Everything, NeedsYou, Off }

/// <summary>Sounds while yára is open: for messages and notifications, for new messages, or none.</summary>
public enum SoundLevel { All, Messages, Off }

/// <summary>Email: each one as it happens, one a day, or none.</summary>
public enum EmailDelivery { AsTheyHappen, Daily, Off }

/// <summary>The weekly summary by email: Monday morning, Friday evening, or none.</summary>
public enum WeeklySummary { Monday, Friday, Off }

/// <summary>
/// One person's delivery preferences. The simplified UI (4 November 2026) exposes pop-ups, browser delivery,
/// email and an optional quiet schedule. Sounds are controlled on the device. Weekly, Levels, Everything and
/// Sounds remain for compatibility and round-trip unchanged; they are not new permissions or delivery promises.
/// QuietTimeZone is an IANA zone, so the server need not guess an overnight schedule's time zone or DST rules.
/// </summary>
public sealed record NotificationSettings(PopupLevel Popups, SoundLevel Sounds, bool Push, EmailDelivery Email, WeeklySummary Weekly,
    IReadOnlyDictionary<AlertGroup, AlertLevel> Levels, bool QuietHours, TimeOnly QuietFrom, TimeOnly QuietTo, bool Everything, int Revision,
    string? QuietTimeZone = null)
{
    public static NotificationSettings Defaults { get; } = new(PopupLevel.NeedsYou, SoundLevel.Messages, false, EmailDelivery.Daily, WeeklySummary.Off,
        AlertGroups.All.Where(info => !info.Required).ToDictionary(info => info.Group, info => info.Default), false, new(22, 0), new(7, 0), false, 0);

    /// <summary>A group's level; always Everything for one that can't be turned down (Needs you, security).</summary>
    public AlertLevel LevelOf(AlertGroup group) => AlertGroups.Of(group) is { Required: true } ? AlertLevel.Everything
        : Levels.TryGetValue(group, out var level) ? level : AlertGroups.Of(group).Default;

    public NotificationSettings With(AlertGroup group, AlertLevel level) => AlertGroups.Of(group).Required ? this
        : this with { Levels = new Dictionary<AlertGroup, AlertLevel>(Levels) { [group] = level } };
}

public interface INotificationSettingsStore
{
    bool Available { get; }
    Task<NotificationSettings> ReadAsync(CancellationToken ct = default);
    Task<NotificationSettings> SaveAsync(NotificationSettings settings, CancellationToken ct = default);
}

/// <summary>No preferences API yet: the defaults are shown and nothing is saved or claimed to be.</summary>
public sealed class UnavailableNotificationSettings : INotificationSettingsStore
{
    public bool Available => false;
    public Task<NotificationSettings> ReadAsync(CancellationToken ct = default) => Task.FromResult(NotificationSettings.Defaults);
    public Task<NotificationSettings> SaveAsync(NotificationSettings settings, CancellationToken ct = default) => throw new NotSupportedException();
}
