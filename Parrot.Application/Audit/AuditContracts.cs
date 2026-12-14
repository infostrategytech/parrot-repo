using System.ComponentModel;

namespace Parrot.Application.Audit;

/// <summary>One field that changed, before and after (null where there was nothing).</summary>
public sealed record AuditChange(string Field, string? From, string? To);

/// <summary>What the log is narrowed to. All optional; newest first.</summary>
/// <param name="Area">The first part of a type: team, security, business, channels, tools…</param>
/// <param name="Days">1 for the last day, 7, 30; null for any time.</param>
public sealed record AuditQuery(string? Search = null, string? ActorId = null, string? Area = null, int? Days = null, int Offset = 0, int Limit = 15);

public sealed record AuditActorResponse(
    [property: Description("person, agent or system.")] string Kind,
    string Id,
    string Name,
    [property: Description("Their role in this business when they did it.")] string? Role);

public sealed record AuditEventResponse(
    Guid Id,
    DateTime OccurredAt,
    AuditActorResponse Actor,
    [property: Description("The event type, e.g. team.invited or security.password_changed.")] string Action,
    string? Subject,
    string? Detail,
    IReadOnlyList<AuditChange> Changes,
    string? Link,
    string? WorkspaceId,
    [property: Description("Where it was done from: web, mobile or unknown.")] string Client,
    string? Device);

/// <summary>One page, newest first; the total the query matches; and everyone in the log, for the Who filter.</summary>
public sealed record AuditPageResponse(IReadOnlyList<AuditEventResponse> Items, int Total, IReadOnlyList<AuditActorResponse> Actors);

/// <summary>An event another service saw happen, for <see cref="AuditTrail.RecordImportedAsync"/>.</summary>
/// <param name="Id">The other service's id for it, so a second delivery isn't logged twice.</param>
/// <param name="OwnerId">The business, when the workspace isn't known here.</param>
/// <param name="Client">web, mobile or unknown, as the request to the other service said.</param>
/// <param name="AgentId">When an AI agent did it (Omni-AI's events): its id, logged as the agent, not a person.</param>
/// <param name="AgentName">The agent's name then; with or without <paramref name="AgentId"/>, it's logged as an agent.</param>
public sealed record AuditImport(
    Guid Id,
    DateTime OccurredAt,
    string? WorkspaceId,
    string? OwnerId,
    string? ActorUserId,
    string Action,
    string? Subject,
    string? Detail = null,
    IReadOnlyList<AuditChange>? Changes = null,
    string? Client = null,
    string? Device = null,
    string? AgentId = null,
    string? AgentName = null);
