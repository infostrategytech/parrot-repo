using Parrot.Application.Audit;
using Parrot.Application.Auth;
using Parrot.Domain.Entities;

namespace Test.Parrot.Api.Tests.Audit;

/// <summary>What a request says about itself: which app, which device, who's signed in.</summary>
internal sealed class FakeClient(string client = "web", string? device = "Web browser", string? userId = null) : IAuthClientContext
{
    public string Client { get; set; } = client;
    public string? DeviceName { get; set; } = device;
    public string? IpAddress => null;
    public string? UserId { get; set; } = userId;
}

/// <summary>The log kept in memory. Fails on demand, as a database might.</summary>
internal sealed class MemoryAuditStore : IAuditEventStore
{
    public List<AuditEvent> Events { get; } = [];
    public bool Fail { get; set; }

    public Task AddAsync(IReadOnlyList<AuditEvent> events, CancellationToken ct = default)
    {
        if (Fail) throw new InvalidOperationException("The database is down.");
        Events.AddRange(events);
        return Task.CompletedTask;
    }

    public Task<bool> ExistsAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Events.Any(e => e.Id == id));

    public Task<AuditEvent?> FindAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Events.FirstOrDefault(e => e.Id == id));

    public Task UpdateAsync(AuditEvent e, CancellationToken ct = default)
    {
        if (Fail) throw new InvalidOperationException("The database is down.");
        return Task.CompletedTask;
    }

    public Task<(IReadOnlyList<AuditEvent> Items, int Total, IReadOnlyList<AuditEvent> Actors)> ListAsync(
        string ownerId, AuditQuery query, DateTime now, CancellationToken ct = default)
    {
        List<AuditEvent> mine = Events.Where(e => e.OwnerId == ownerId).OrderByDescending(e => e.OccurredAt).ToList();
        return Task.FromResult<(IReadOnlyList<AuditEvent>, int, IReadOnlyList<AuditEvent>)>(
            (mine.Skip(query.Offset).Take(query.Limit).ToList(), mine.Count, mine.DistinctBy(e => e.ActorId).ToList()));
    }
}

/// <summary>What the services asked to record, for their tests.</summary>
internal sealed class RecordingAuditTrail : IAuditTrail
{
    public sealed record Entry(string Kind, string? OwnerId, string? WorkspaceId, string? Actor, string Action, string? Subject, string? Detail, IReadOnlyList<AuditChange>? Changes);

    public List<Entry> Entries { get; } = [];

    public Entry Single(string action) => Assert.Single(Entries, e => e.Action == action);

    public Task RecordAsync(string ownerId, string? workspaceId, string? actorUserId, string action, string? subject = null,
        string? detail = null, IReadOnlyList<AuditChange>? changes = null, string? link = null, CancellationToken ct = default)
    {
        Entries.Add(new("business", ownerId, workspaceId, actorUserId, action, subject, detail, changes));
        return Task.CompletedTask;
    }

    public Task RecordInWorkspaceAsync(string workspaceId, string? actorUserId, string action, string? subject = null,
        string? detail = null, IReadOnlyList<AuditChange>? changes = null, CancellationToken ct = default)
    {
        Entries.Add(new("workspace", null, workspaceId, actorUserId, action, subject, detail, changes));
        return Task.CompletedTask;
    }

    public Task RecordWorkspaceChangeAsync(string workspaceId, string action, string? subject = null, string? detail = null,
        IReadOnlyList<AuditChange>? changes = null, CancellationToken ct = default)
    {
        Entries.Add(new("signed-in", null, workspaceId, null, action, subject, detail, changes));
        return Task.CompletedTask;
    }

    public Task RecordForPersonAsync(string userId, string action, string? detail = null, CancellationToken ct = default)
    {
        Entries.Add(new("person", null, null, userId, action, null, detail, null));
        return Task.CompletedTask;
    }

    public Task RecordByAgentAsync(string workspaceId, string? agentId, string agentName, string action, string? subject = null,
        string? detail = null, IReadOnlyList<AuditChange>? changes = null, CancellationToken ct = default)
    {
        Entries.Add(new("agent", null, workspaceId, agentName, action, subject, detail, changes));
        return Task.CompletedTask;
    }
}
