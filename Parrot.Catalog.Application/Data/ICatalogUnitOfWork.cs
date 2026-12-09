namespace Parrot.Catalog.Application.Data;

/// <summary>
/// One commit for a piece of catalog work that writes in several places: everything saved inside
/// <see cref="ExecuteAsync{T}"/> through the request's CatalogDbContext is committed together at the end, or none of
/// it is. The admin services' writes (AdminServiceBase.WriteAsync) run on the same engine, so either joins the other.
///
/// A call made while one is already running joins it rather than starting its own. Not in it: the read context and
/// the outbox relay's, which are separate. Clearing caches belongs in <see cref="AfterCommitAsync"/>.
/// </summary>
public interface ICatalogUnitOfWork
{
    /// <summary>Whether a piece of work is running on the request's context now.</summary>
    bool InTransaction { get; }

    /// <summary>
    /// Runs <paramref name="work"/> in one transaction and commits it once at the end. Any exception rolls all of it
    /// back, forgets what was staged, and is thrown on. Inside another piece of work, it joins that one.
    /// </summary>
    Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default);

    /// <inheritdoc cref="ExecuteAsync{T}"/>
    Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default);

    /// <summary>
    /// Runs <paramref name="action"/> once the work running now has committed, and not at all if it rolls back.
    /// Outside any work, it runs at once.
    /// </summary>
    Task AfterCommitAsync(Func<Task> action);
}
