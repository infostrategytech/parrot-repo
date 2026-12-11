using Microsoft.EntityFrameworkCore;
using Parrot.Application.Audit;
using Parrot.Domain.Entities;
using Parrot.Infrastructure.Data;

namespace Parrot.Infrastructure.Audit;

/// <summary>The activity log in Postgres, on the request's context (so it joins a unit of work that's running).</summary>
public sealed class EfAuditEventStore(ApplicationDbContext db) : IAuditEventStore
{
    public async Task AddAsync(IReadOnlyList<AuditEvent> events, CancellationToken ct = default)
    {
        db.AuditEvents.AddRange(events);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            // Not left staged on the request's context, for its next save to try (and fail on) again.
            foreach (AuditEvent e in events)
            {
                db.Entry(e).State = EntityState.Detached;
            }

            throw;
        }
    }

    public Task<AuditEvent?> FindAsync(Guid id, CancellationToken ct = default) =>
        db.AuditEvents.FirstOrDefaultAsync(e => e.Id == id, ct);

    public async Task UpdateAsync(AuditEvent e, CancellationToken ct = default)
    {
        db.AuditEvents.Update(e);
        await db.SaveChangesAsync(ct);
    }

    public Task<bool> ExistsAsync(Guid id, CancellationToken ct = default) =>
        db.AuditEvents.AsNoTracking().AnyAsync(e => e.Id == id, ct);

    public async Task<(IReadOnlyList<AuditEvent> Items, int Total, IReadOnlyList<AuditEvent> Actors)> ListAsync(
        string ownerId, AuditQuery query, DateTime now, CancellationToken ct = default)
    {
        IQueryable<AuditEvent> log = db.AuditEvents.AsNoTracking().Where(e => e.OwnerId == ownerId);

        // Everyone in the whole log, for the Who filter: as each was last seen.
        List<AuditEvent> seen = await log
            .GroupBy(e => new { e.ActorKind, e.ActorId })
            .Select(g => g.OrderByDescending(e => e.OccurredAt).First())
            .ToListAsync(ct);

        IQueryable<AuditEvent> matched = log;
        if (query.ActorId is { } actor)
        {
            matched = actor == AuditActorKinds.System
                ? matched.Where(e => e.ActorId == null)
                : matched.Where(e => e.ActorId == actor);
        }

        if (query.Area is { } area)
        {
            string prefix = area + ".";
            matched = matched.Where(e => e.Action.StartsWith(prefix));
        }

        if (query.Days is { } days)
        {
            DateTime since = now.AddDays(-days);
            matched = matched.Where(e => e.OccurredAt >= since);
        }

        if (query.Search is { } search)
        {
            string pattern = "%" + search.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
            matched = matched.Where(e =>
                EF.Functions.ILike(e.ActorName, pattern, "\\")
                || (e.Subject != null && EF.Functions.ILike(e.Subject, pattern, "\\"))
                || (e.Detail != null && EF.Functions.ILike(e.Detail, pattern, "\\"))
                || EF.Functions.ILike(e.Action, pattern, "\\"));
        }

        int total = await matched.CountAsync(ct);
        List<AuditEvent> items = await matched
            .OrderByDescending(e => e.OccurredAt).ThenByDescending(e => e.Sequence)
            .Skip(query.Offset).Take(query.Limit)
            .ToListAsync(ct);

        return (items, total, seen);
    }
}
