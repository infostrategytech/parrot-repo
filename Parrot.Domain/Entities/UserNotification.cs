namespace Parrot.Domain.Entities;

/// <summary>
/// One notification for one person in one workspace: what the bell lists, and what a push to their phone is made from.
/// The type, group, kind and mark are the shared catalogue's names (Parrot.Notifications), kept as text so a value
/// added later never shifts the ones stored. Never holds a customer's message.
/// </summary>
public class UserNotification
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public required string WorkspaceId { get; set; }

    /// <summary>Who it's for.</summary>
    public required string UserId { get; set; }

    /// <summary>The catalogue's type (NotificationType), e.g. TeamQuestionAsked.</summary>
    public required string Type { get; set; }

    /// <summary>Its group in Settings › Notifications (AlertGroup), e.g. NeedsYou.</summary>
    public required string Group { get; set; }

    /// <summary>Action (stays until it's done) or Update (done once seen).</summary>
    public required string Kind { get; set; }

    /// <summary>The mark on its line (NotificationMark), e.g. Team.</summary>
    public required string Mark { get; set; }

    /// <summary>What happened, in plain words: the type's headline, or an outcome's own words.</summary>
    public required string Text { get; set; }

    /// <summary>The second line: who and what it's about ("Ada Obi asked about task T-12"). Safe on a lock screen.</summary>
    public string? Detail { get; set; }

    /// <summary>Where it opens, said on its line ("Tasks").</summary>
    public required string Place { get; set; }

    /// <summary>The web page it opens ("/dashboard/tasks/T-12"); the phone opens its own page for it.</summary>
    public string? Href { get; set; }

    /// <summary>What it's about (a question's id, a task's number), so it can be marked done wherever that happens.</summary>
    public string? SubjectId { get; set; }

    /// <summary>The event it came from, so a second delivery of that event doesn't notify twice. Unique per person.</summary>
    public string? DedupeKey { get; set; }

    public string? AgentId { get; set; }

    public string? AgentName { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime? ReadAt { get; set; }

    /// <summary>An action that's been done, by whoever or wherever (NotificationResolution in Resolution).</summary>
    public DateTime? ResolvedAt { get; set; }

    public string? Resolution { get; set; }

    public string? ResolvedNote { get; set; }
}
