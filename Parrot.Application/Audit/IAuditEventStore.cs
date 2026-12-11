using Parrot.Domain.Entities;

namespace Parrot.Application.Audit;

/// <summary>Where the activity log is kept.</summary>
public interface IAuditEventStore
{
    /// <summary>
    /// Saves the events on the request's database context: inside a unit of work they commit, or roll back, with
    /// the change they describe.
    /// </summary>
    Task AddAsync(IReadOnlyList<AuditEvent> events, CancellationToken ct = default);

    /// <summary>Whether an event with this id is already kept: events from another service may be delivered twice.</summary>
    Task<bool> ExistsAsync(Guid id, CancellationToken ct = default);

    /// <summary>The event with this id, to add to it (an import's items arriving one by one); null when there's none.</summary>
    Task<AuditEvent?> FindAsync(Guid id, CancellationToken ct = default);

    /// <summary>Saves a change to an event <see cref="FindAsync"/> returned.</summary>
    Task UpdateAsync(AuditEvent e, CancellationToken ct = default);

    /// <summary>One page of a business's log, the total the query matches, and everyone in its whole log.</summary>
    Task<(IReadOnlyList<AuditEvent> Items, int Total, IReadOnlyList<AuditEvent> Actors)> ListAsync(
        string ownerId, AuditQuery query, DateTime now, CancellationToken ct = default);
}
