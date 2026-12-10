namespace Parrot.Application.Data;

/// <summary>
/// One commit for a piece of work that writes in several places: everything saved inside
/// <see cref="ExecuteAsync{T}"/> through the request's database context (repositories, and Identity's
/// UserManager, which share it) is committed together at the end, or none of it is.
///
/// A call made while one is already running joins it rather than starting its own, so a repository that keeps its
/// own writes together (TeamRepository.ReplaceGrantsAsync) still does when it's alone, and becomes part of the
/// caller's work when it isn't.
///
/// Not in it: repositories that open their own short-lived context (IDbContextFactory, e.g. sign-in sessions and
/// trusted devices), and MongoDB. Do those after the commit; <see cref="AfterCommitAsync"/> is the place for them,
/// and for clearing caches and sending email.
/// </summary>
public interface IUnitOfWork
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
