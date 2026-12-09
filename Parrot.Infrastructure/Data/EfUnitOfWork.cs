using Parrot.Application.Data;

namespace Parrot.Infrastructure.Data;

/// <summary>The request's unit of work, on its <see cref="ApplicationDbContext"/> (scoped, as the context is).</summary>
public sealed class EfUnitOfWork(ApplicationDbContext db) : IUnitOfWork
{
    public bool InTransaction => db.Database.CurrentTransaction is not null;

    public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) =>
        DbTransactions.RunAsync(db, work, ct);

    public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) =>
        DbTransactions.RunAsync(db, work, ct);

    public Task AfterCommitAsync(Func<Task> action) => DbTransactions.AfterCommitAsync(db, action);
}
