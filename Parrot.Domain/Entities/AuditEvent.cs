namespace Parrot.Domain.Entities;

/// <summary>
/// One entry in a business's activity log (Settings › Activity log): who changed what, and when. Written once and
/// never edited or removed. It belongs to the business's owner (<see cref="OwnerId"/>), as the team does, and names
/// the workspace it happened in when there is one. Who did it is kept as they were then (name and role), so the log
/// still reads right after a rename or a removal.
/// </summary>
public class AuditEvent
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Whose business log this is in: the owner of the workspaces it covers.</summary>
    public required string OwnerId { get; set; }

    /// <summary>The workspace it happened in, or null for the business as a whole or a person's own security.</summary>
    public string? WorkspaceId { get; set; }

    public DateTime OccurredAt { get; set; }

    /// <summary>The order they were written in, set by the database: events in the same instant read in that order.</summary>
    public long Sequence { get; set; }

    /// <summary>person, agent or system.</summary>
    public required string ActorKind { get; set; }

    /// <summary>The account that did it (a person), or the agent's id; null for yára itself.</summary>
    public string? ActorId { get; set; }

    /// <summary>Their name then.</summary>
    public required string ActorName { get; set; }

    /// <summary>Their role in this business then: "Owner", a built-in role or one of the owner's own.</summary>
    public string? ActorRole { get; set; }

    /// <summary>A fixed type, area first: "team.invited", "security.password_changed" (AuditActions).</summary>
    public required string Action { get; set; }

    /// <summary>What it was done to: a person, a role, a channel.</summary>
    public string? Subject { get; set; }

    /// <summary>A word the sentence needs: the role someone was invited as, how they signed in.</summary>
    public string? Detail { get; set; }

    /// <summary>Fields that changed, as JSON: [{"field","from","to"}].</summary>
    public string? ChangesJson { get; set; }

    /// <summary>Where the thing lives in the web app, to open it.</summary>
    public string? Link { get; set; }

    /// <summary>Where it was done from: web, mobile, or unknown (X-Yara-Client).</summary>
    public required string Client { get; set; }

    /// <summary>The device it was done on, as the client named it (X-Yara-Device).</summary>
    public string? Device { get; set; }
}
