using System.Globalization;
using Parrot.Application.Audit;
using Parrot.Domain.Entities;

namespace Parrot.Application.Tasks;

/// <summary>
/// What the activity log says about a task: one entry for each entry its own history gets, named as the task
/// ("Blue bag for Ada (T-12)"), with the fields that change shown before and after in the Tasks screens' words.
/// Orders, quotes, bookings, refunds and complaints are all tasks, so this is their log too.
/// </summary>
public static class TaskActivity
{
    private const int NoteShown = 120;

    /// <summary>The task's fields as the screens show them, taken before a change to compare with after.</summary>
    public sealed record Snapshot(IReadOnlyList<(string Field, string? Value)> Facts, string? Assignee);

    /// <summary>One log entry: its type, a short detail and what changed.</summary>
    public sealed record Entry(string Action, string? Detail, IReadOnlyList<AuditChange> Changes);

    public static string Subject(WorkTask task) =>
        string.IsNullOrWhiteSpace(task.Title) ? $"T-{task.Number}" : $"{task.Title.Trim()} (T-{task.Number})";

    public static Snapshot Snap(WorkTask task) => new(Facts(task), task.AssigneeName);

    /// <summary>
    /// The log entry for <paramref name="entry"/>, just saved on <paramref name="task"/> (as it is now).
    /// <paramref name="before"/> is the task as it was, or null for one just added. Null when there's nothing to log.
    /// </summary>
    public static Entry? Describe(WorkTaskEvent entry, Snapshot? before, WorkTask task)
    {
        IReadOnlyList<AuditChange> changes = before is null ? [] : Changes(before.Facts, Facts(task));
        WorkTaskStage stage = WorkTaskStages.Of(task);
        return entry.Action switch
        {
            WorkTaskActions.Added => new(AuditActions.TaskCreated, Kind(task.Kind), []),
            WorkTaskActions.Raised => new(AuditActions.TaskRaised,
                task.Kind == WorkTaskKind.Booking && task.Stage == WorkTaskStages.Confirmed ? $"{Kind(task.Kind)}, confirmed in the calendar" : Kind(task.Kind), []),
            WorkTaskActions.Edited or WorkTaskActions.ValidUntil => new(AuditActions.TaskEdited, null, changes),
            WorkTaskActions.State => new(
                stage.State switch
                {
                    WorkTaskState.Done => AuditActions.TaskCompleted,
                    WorkTaskState.Cancelled => AuditActions.TaskCancelled,
                    _ => AuditActions.TaskStatusChanged,
                },
                stage.Label,
                changes),
            WorkTaskActions.Assigned => new(AuditActions.TaskAssigned, entry.Value ?? task.AssigneeName, []),
            WorkTaskActions.Unassigned => new(AuditActions.TaskUnassigned, before?.Assignee, []),
            WorkTaskActions.Urgent => new(AuditActions.TaskPriorityChanged, task.Urgent ? "urgent" : "not urgent", []),
            WorkTaskActions.Due => new(AuditActions.TaskDueChanged, null, changes),
            WorkTaskActions.Payment => new(AuditActions.TaskPaymentChanged, Payment(task) ?? "Not tracked", []),
            WorkTaskActions.Note => new(AuditActions.TaskNoteAdded, Shorten(entry.Note), []),
            _ => null,
        };
    }

    /// <summary>A task's type, as the Tasks screens name it.</summary>
    public static string Kind(WorkTaskKind kind) => kind switch
    {
        WorkTaskKind.Order => "Order",
        WorkTaskKind.Quote => "Quote",
        WorkTaskKind.Booking => "Booking",
        WorkTaskKind.Issue => "Refund or complaint",
        WorkTaskKind.CallBack => "Call back",
        _ => "Other",
    };

    private static IReadOnlyList<(string Field, string? Value)> Facts(WorkTask task) =>
    [
        ("Type", Kind(task.Kind)),
        ("Title", Text(task.Title)),
        ("Customer", Text(task.CustomerName)),
        ("Contact", Text(task.CustomerContact)),
        ("Address", Text(task.Address)),
        ("Items", task.Lines.Count == 0 ? null : Clip(string.Join(", ", task.Lines.Select(l => $"{l.Quantity} x {l.Name}")), 300)),
        ("Total", task.Total is { } total ? $"NGN {total.ToString("#,0.##", CultureInfo.InvariantCulture)}" : null),
        ("Status", WorkTaskStages.Of(task).Label),
        ("Due", task.DueAt is { } due ? Day(due, task.DueHasTime) : null),
        ("Valid until", task.ValidUntil is { } until ? Day(until, withTime: false) : null),
        ("Description", Clip(Text(task.Summary), 300)),
    ];

    private static IReadOnlyList<AuditChange> Changes(IReadOnlyList<(string Field, string? Value)> was, IReadOnlyList<(string Field, string? Value)> now)
    {
        List<AuditChange> changes = [];
        for (int i = 0; i < was.Count; i++)
        {
            if (!string.Equals(was[i].Value, now[i].Value, StringComparison.Ordinal))
            {
                changes.Add(new AuditChange(was[i].Field, was[i].Value, now[i].Value));
            }
        }

        return changes;
    }

    private static string? Payment(WorkTask task) => task.Payment?.State switch
    {
        WorkTaskPaymentState.PayOnDelivery => "Pay on delivery",
        WorkTaskPaymentState.Collected => "Collected",
        WorkTaskPaymentState.Paid => "Paid",
        WorkTaskPaymentState.ToCheck => "To check",
        _ => null,
    };

    // Kept in UTC and said so: the log is read in any time zone.
    private static string Day(DateTime at, bool withTime) => withTime
        ? at.ToString("d MMM yyyy, HH:mm 'UTC'", CultureInfo.InvariantCulture)
        : at.ToString("d MMM yyyy", CultureInfo.InvariantCulture);

    private static string? Shorten(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        string flat = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return Clip(flat, NoteShown);
    }

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? Clip(string? value, int max) => value is { } v && v.Length > max ? v[..(max - 1)] + "…" : value;
}
