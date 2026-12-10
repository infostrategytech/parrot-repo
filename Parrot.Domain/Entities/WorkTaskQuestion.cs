namespace Parrot.Domain.Entities;

/// <summary>
/// A private question about a task, from one teammate to another. The person who asks keeps the task; the person
/// asked answers once; the asker closes it when they've used the answer. It never changes the task's assignee,
/// status or money. Only the two of them, and the workspace's owner, read its words.
/// </summary>
public class WorkTaskQuestion
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>The workspace it belongs to. Every lookup is scoped by it.</summary>
    public required string WorkspaceId { get; set; }

    public Guid TaskId { get; set; }

    public required string Text { get; set; }

    public required string AskedById { get; set; }

    /// <summary>Their name when they asked, so the question still says who asked after they leave the team.</summary>
    public required string AskedByName { get; set; }

    public required string AskedOfId { get; set; }

    public required string AskedOfName { get; set; }

    public DateTime AskedAt { get; set; } = DateTime.UtcNow;

    public string? Answer { get; set; }

    public DateTime? AnsweredAt { get; set; }

    /// <summary>When the asker closed it, or its task closed; null while open.</summary>
    public DateTime? ClosedAt { get; set; }

    /// <summary>Who closed it; null when its task closing closed it.</summary>
    public string? ClosedById { get; set; }

    /// <summary>1 when asked, one up with each change: a screen sends the one it read, so a stale screen can't overwrite.</summary>
    public int Revision { get; set; } = 1;

    /// <summary>The screen's id for the ask, so sending it twice asks once.</summary>
    public Guid AskRequestId { get; set; }

    /// <summary>The screen's id for the last change, so sending that change twice makes it once.</summary>
    public Guid LastRequestId { get; set; }

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    public bool IsClosed => ClosedAt is not null;

    public bool IsAnswered => Answer is not null;
}
