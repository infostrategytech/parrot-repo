using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Parrot.Application.Auth;
using Parrot.Application.Logging;
using Parrot.Application.Models;
using Parrot.Application.Teams;
using Parrot.Application.Workspaces;
using Parrot.Domain.Entities;
using Parrot.Domain.Exceptions;

namespace Parrot.Application.Audit;

/// <summary>Records what people change, for the activity log (see <see cref="AuditTrail"/>). Never throws.</summary>
public interface IAuditTrail
{
    /// <summary>A change to a business: logged in the log of <paramref name="ownerId"/>'s business.</summary>
    /// <param name="actorUserId">Who did it; null for yára itself.</param>
    Task RecordAsync(string ownerId, string? workspaceId, string? actorUserId, string action, string? subject = null,
        string? detail = null, IReadOnlyList<AuditChange>? changes = null, string? link = null, CancellationToken ct = default);

    /// <summary>A change in one workspace: logged in its owner's business.</summary>
    Task RecordInWorkspaceAsync(string workspaceId, string? actorUserId, string action, string? subject = null,
        string? detail = null, IReadOnlyList<AuditChange>? changes = null, CancellationToken ct = default);

    /// <summary>A change in one workspace made by the person signed in on this request (yára itself when nobody is).</summary>
    Task RecordWorkspaceChangeAsync(string workspaceId, string action, string? subject = null, string? detail = null,
        IReadOnlyList<AuditChange>? changes = null, CancellationToken ct = default);

    /// <summary>A change to a person's own account: logged in every business they're in.</summary>
    Task RecordForPersonAsync(string userId, string action, string? detail = null, CancellationToken ct = default);

    /// <summary>Something an AI agent did in one workspace: logged in its owner's business, as the agent.</summary>
    /// <param name="agentId">The agent's id as Omni-AI knows it; null when the agent gave none.</param>
    Task RecordByAgentAsync(string workspaceId, string? agentId, string agentName, string action, string? subject = null,
        string? detail = null, IReadOnlyList<AuditChange>? changes = null, CancellationToken ct = default);
}

/// <summary>
/// Records what people change in a business, for its activity log, and reads the log back for its owner.
///
/// Each event keeps who did it as they were then (name and role in that business), when, and where from: the web or
/// the phone app (X-Yara-Client) and the device's name. A change to the business (its team, profile, channels,
/// tools) is logged in that business; a change to a person's own sign-in and security is logged in every business
/// they're in, their own included, so each owner sees it.
///
/// Recording never fails the change it describes: it's done after the change has succeeded, and a log that can't
/// be written is reported in the server's logs instead. Inside a unit of work the event is part of the same commit.
/// </summary>
public sealed class AuditTrail(
    IAuditEventStore store,
    UserManager<ApplicationUser> users,
    ITeamRepository team,
    IWorkspaceRepository workspaces,
    IAuthClientContext client,
    TimeProvider clock,
    IAppLogger<AuditTrail> logger) : IAuditTrail
{
    public const int MaxPageSize = 200;
    private const string SystemName = "yára";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task RecordAsync(
        string ownerId,
        string? workspaceId,
        string? actorUserId,
        string action,
        string? subject = null,
        string? detail = null,
        IReadOnlyList<AuditChange>? changes = null,
        string? link = null,
        CancellationToken ct = default)
    {
        try
        {
            (string name, ApplicationUser? _) = await ActorAsync(actorUserId);
            string? role = await RoleAsync(ownerId, workspaceId, actorUserId);
            await store.AddAsync([Make(ownerId, workspaceId, actorUserId, name, role, action, subject, detail, changes, link ?? LinkFor(action))], ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Failed(ex, action, actorUserId);
        }
    }

    public async Task RecordInWorkspaceAsync(string workspaceId, string? actorUserId, string action, string? subject = null,
        string? detail = null, IReadOnlyList<AuditChange>? changes = null, CancellationToken ct = default)
    {
        Workspace? workspace;
        try
        {
            workspace = await workspaces.GetByIdAsync(workspaceId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Failed(ex, action, actorUserId);
            return;
        }

        if (workspace is not null)
        {
            await RecordAsync(workspace.OwnerId, workspaceId, actorUserId, action, subject, detail, changes, null, ct);
        }
    }

    public Task RecordWorkspaceChangeAsync(string workspaceId, string action, string? subject = null, string? detail = null,
        IReadOnlyList<AuditChange>? changes = null, CancellationToken ct = default) =>
        RecordInWorkspaceAsync(workspaceId, client.UserId, action, subject, detail, changes, ct);

    public async Task RecordForPersonAsync(string userId, string action, string? detail = null, CancellationToken ct = default)
    {
        try
        {
            (string name, ApplicationUser? user) = await ActorAsync(userId);
            if (user is null)
            {
                return;
            }

            HashSet<string> owners = [];
            if ((await workspaces.ListByOwnerAsync(userId)).Count > 0)
            {
                owners.Add(userId);
            }

            IReadOnlyList<WorkspaceGrant> grants = await team.ListGrantsForUserAsync(userId);
            foreach (WorkspaceGrant grant in grants)
            {
                owners.Add(grant.OwnerId);
            }

            List<AuditEvent> events = [];
            foreach (string owner in owners)
            {
                string? role = owner == userId ? WorkspaceRoles.Owner : await RoleNameAsync(owner, grants.Where(g => g.OwnerId == owner).ToList(), null);
                events.Add(Make(owner, null, userId, name, role, action, null, detail, null, null));
            }

            if (events.Count > 0)
            {
                await store.AddAsync(events, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Failed(ex, action, userId);
        }
    }

    public async Task RecordByAgentAsync(string workspaceId, string? agentId, string agentName, string action, string? subject = null,
        string? detail = null, IReadOnlyList<AuditChange>? changes = null, CancellationToken ct = default)
    {
        try
        {
            if (await workspaces.GetByIdAsync(workspaceId) is not { } workspace)
            {
                return;
            }

            AuditEvent e = Make(workspace.OwnerId, workspaceId, null, AgentName(agentName), null, action, subject, detail, changes, LinkFor(action));
            AsAgent(e, agentId);
            await store.AddAsync([e], ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Failed(ex, action, agentId);
        }
    }

    /// <summary>
    /// An event another service saw happen (the catalog's item changes), logged under its own id and time and as
    /// coming from the app it said. Logged once however often it's delivered. The workspace's owner gets it; when
    /// the workspace isn't known here, <paramref name="import"/>'s owner does. An agent (Omni-AI's events) is logged as
    /// the agent; any other actor who isn't a person here (a service's token) as yára.
    /// </summary>
    public async Task RecordImportedAsync(AuditImport import, CancellationToken ct = default)
    {
        try
        {
            if (await store.ExistsAsync(import.Id, ct))
            {
                return;
            }

            Workspace? workspace = import.WorkspaceId is { Length: > 0 } id ? await workspaces.GetByIdAsync(id) : null;
            string? owner = workspace?.OwnerId ?? import.OwnerId;
            if (string.IsNullOrEmpty(owner))
            {
                logger.LogWarning("audit.import_no_business Action={Action} EventId={EventId}", import.Action, import.Id);
                return;
            }

            ApplicationUser? user = import.ActorUserId is { Length: > 0 } actor ? await users.FindByIdAsync(actor) : null;
            string? actorId = user?.Id;
            string? workspaceId = workspace?.Id;
            AuditEvent e = Make(owner, workspaceId, actorId, user is null ? SystemName : NameOf(user), await RoleAsync(owner, workspaceId, actorId),
                import.Action, import.Subject, import.Detail, import.Changes, LinkFor(import.Action));
            e.Id = import.Id;
            e.OccurredAt = DateTime.SpecifyKind(import.OccurredAt, DateTimeKind.Utc);
            e.Client = ClientOf(import.Client);
            e.Device = Clip(import.Device, 120);
            if (import.AgentId is not null || import.AgentName is not null)
            {
                e.ActorName = Clip(AgentName(import.AgentName), 200)!;
                e.ActorRole = null;
                AsAgent(e, import.AgentId);
            }

            await store.AddAsync([e], ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Failed(ex, import.Action, import.ActorUserId);
        }
    }

    /// <summary>Most items an import's entry lists; past that it still counts them.</summary>
    public const int MaxImportListed = 500;

    /// <summary>
    /// One item of an import (a price list, a spreadsheet, posts) arriving: the import's one entry is made with the
    /// first, and each after is added to it, so the log shows "Imported 12 items" rather than twelve lines. An item
    /// delivered twice is counted once.
    /// </summary>
    /// <param name="import">The import's entry as the first item would make it: its id is the import's.</param>
    public async Task RecordImportedItemAsync(AuditImport import, string name, bool added, CancellationToken ct = default)
    {
        try
        {
            AuditChange item = new(added ? "Added" : "Updated", null, name);
            if (await store.FindAsync(import.Id, ct) is not { } entry)
            {
                await RecordImportedAsync(import with { Changes = [item], Detail = ImportWords(added ? 1 : 0, added ? 0 : 1) }, ct);
                return;
            }

            List<AuditChange> items = entry.ChangesJson is { Length: > 0 } json ? JsonSerializer.Deserialize<List<AuditChange>>(json, Json) ?? [] : [];
            (int addedCount, int updatedCount) = ImportCounts(entry.Detail);
            if (items.Contains(item) || (items.Any(i => i.To == name) && !added))
            {
                return;
            }

            if (items.Count < MaxImportListed)
            {
                items.Add(item);
            }

            entry.ChangesJson = JsonSerializer.Serialize(items, Json);
            entry.Detail = ImportWords(addedCount + (added ? 1 : 0), updatedCount + (added ? 0 : 1));
            await store.UpdateAsync(entry, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Failed(ex, import.Action, import.ActorUserId);
        }
    }

    /// <summary>"12 added, 2 updated", leaving out a count of none.</summary>
    public static string ImportWords(int added, int updated) => (added, updated) switch
    {
        (> 0, > 0) => $"{added} added, {updated} updated",
        (_, > 0) => $"{updated} updated",
        _ => $"{added} added",
    };

    private static (int Added, int Updated) ImportCounts(string? detail)
    {
        int added = 0, updated = 0;
        foreach (string part in (detail ?? "").Split(", "))
        {
            string[] words = part.Split(' ');
            if (words.Length == 2 && int.TryParse(words[0], out int n))
            {
                if (words[1] == "added") added = n;
                else if (words[1] == "updated") updated = n;
            }
        }

        return (added, updated);
    }

    /// <summary>The business's log, for its owner only (403 otherwise).</summary>
    public async Task<AuditPageResponse> ListAsync(WorkspaceAccess access, AuditQuery query, CancellationToken ct = default)
    {
        if (!access.IsOwner)
        {
            throw new ForbiddenException("Only the owner can see the activity log.");
        }

        AuditQuery bounded = query with
        {
            Offset = Math.Max(0, query.Offset),
            Limit = Math.Clamp(query.Limit, 1, MaxPageSize),
            Search = string.IsNullOrWhiteSpace(query.Search) ? null : query.Search.Trim(),
            Area = query.Area is { } area && AuditActions.Areas.Contains(area) ? area : null,
            Days = query.Days is > 0 ? query.Days : null,
        };

        (IReadOnlyList<AuditEvent> items, int total, IReadOnlyList<AuditEvent> actors) =
            await store.ListAsync(access.Workspace.OwnerId, bounded, clock.GetUtcNow().UtcDateTime, ct);

        return new AuditPageResponse(
            items.Select(ToResponse).ToList(),
            total,
            actors.Select(e => new AuditActorResponse(e.ActorKind, e.ActorId ?? AuditActorKinds.System, e.ActorName, e.ActorRole)).ToList());
    }

    public static AuditEventResponse ToResponse(AuditEvent e) => new(
        e.Id,
        DateTime.SpecifyKind(e.OccurredAt, DateTimeKind.Utc),
        new AuditActorResponse(e.ActorKind, e.ActorId ?? AuditActorKinds.System, e.ActorName, e.ActorRole),
        e.Action,
        e.Subject,
        e.Detail,
        e.ChangesJson is { Length: > 0 } json ? JsonSerializer.Deserialize<List<AuditChange>>(json, Json) ?? [] : [],
        e.Link,
        e.WorkspaceId,
        e.Client,
        e.Device);

    /// <summary>web or mobile, as the client said; anything else is unknown.</summary>
    public static string ClientOf(string? said) => said switch
    {
        AuthSessions.WebClient => AuthSessions.WebClient,
        AuthSessions.MobileClient => AuthSessions.MobileClient,
        _ => AuthSessions.UnknownClient,
    };

    private AuditEvent Make(
        string ownerId, string? workspaceId, string? actorId, string actorName, string? role, string action,
        string? subject, string? detail, IReadOnlyList<AuditChange>? changes, string? link) => new()
    {
        OwnerId = ownerId,
        WorkspaceId = workspaceId,
        OccurredAt = clock.GetUtcNow().UtcDateTime,
        ActorKind = actorId is null ? AuditActorKinds.System : AuditActorKinds.Person,
        ActorId = actorId,
        ActorName = Clip(actorName, 200)!,
        ActorRole = Clip(role, 100),
        Action = action,
        Subject = Clip(subject, 300),
        Detail = Clip(detail, 200),
        ChangesJson = changes is { Count: > 0 } ? JsonSerializer.Serialize(changes, Json) : null,
        Link = link,
        Client = ClientOf(client.Client),
        Device = Clip(client.DeviceName, 120),
    };

    private async Task<(string Name, ApplicationUser? User)> ActorAsync(string? userId)
    {
        if (userId is null)
        {
            return (SystemName, null);
        }

        ApplicationUser? user = await users.FindByIdAsync(userId);
        return (NameOf(user), user);
    }

    /// <summary>First and last name; the email when there's no name.</summary>
    public static string NameOf(ApplicationUser? user)
    {
        if (user is null)
        {
            return "Someone";
        }

        string name = $"{user.FirstName} {user.LastName}".Trim();
        return name.Length > 0 ? name : user.Email ?? "Someone";
    }

    private async Task<string?> RoleAsync(string ownerId, string? workspaceId, string? userId)
    {
        if (userId is null)
        {
            return null;
        }

        if (userId == ownerId)
        {
            return WorkspaceRoles.Owner;
        }

        return await RoleNameAsync(ownerId, await team.ListGrantsAsync(ownerId, userId), workspaceId);
    }

    // The grant for the workspace if it has its own, else the every-workspace one, as access is worked out.
    private async Task<string?> RoleNameAsync(string ownerId, IReadOnlyList<WorkspaceGrant> grants, string? workspaceId)
    {
        WorkspaceGrant? grant = grants.FirstOrDefault(g => workspaceId is not null && g.WorkspaceId == workspaceId)
            ?? grants.FirstOrDefault(g => g.WorkspaceId is null)
            ?? grants.FirstOrDefault();
        if (grant is null)
        {
            return null;
        }

        if (grant.CustomRoleId is { } custom)
        {
            return (await team.GetRoleAsync(ownerId, custom))?.Name;
        }

        return WorkspaceRoles.FindById(grant.SystemRole)?.Name;
    }

    private static string? LinkFor(string action) => action.Split('.')[0] switch
    {
        "team" => "/dashboard/settings/team",
        "business" => "/dashboard/settings/business",
        "channels" => "/dashboard/channels",
        "tools" => "/dashboard/tools",
        "agents" => "/dashboard/ai-operations",
        "knowledge" => "/dashboard/knowledge",
        "catalog" => "/dashboard/products",
        "customers" => "/dashboard/customers",
        "inbox" => "/dashboard/inbox",
        "tasks" => "/dashboard/tasks",
        "orders" => "/dashboard/wallet",
        "bookings" => "/dashboard/inbox",
        _ => null,
    };

    private static string AgentName(string? name) => string.IsNullOrWhiteSpace(name) ? "AI agent" : name.Trim();

    private static void AsAgent(AuditEvent e, string? agentId)
    {
        e.ActorKind = AuditActorKinds.Agent;
        // Kept apart from people's ids, so the Who filter never mixes an agent up with a person.
        e.ActorId = Clip($"agent:{(string.IsNullOrWhiteSpace(agentId) ? e.ActorName : agentId.Trim())}", 200);
    }

    private static string? Clip(string? value, int max) =>
        value is null ? null : value.Length <= max ? value : value[..max];

    private void Failed(Exception ex, string action, string? userId)
    {
        using (logger.BeginEntityScope("User", userId ?? "system"))
        {
            logger.LogError(ex, "audit.record_failed Action={Action}", action);
        }
    }
}
