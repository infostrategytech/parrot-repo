using Parrot.Catalog.Application.Data;

namespace Parrot.Catalog.Infrastructure.Data;

/// <summary>The request's catalog unit of work, on its <see cref="CatalogDbContext"/> (scoped, as the context is).</summary>
public sealed class CatalogUnitOfWork(CatalogDbContext db) : ICatalogUnitOfWork
{
    public bool InTransaction => db.Database.CurrentTransaction is not null;

    public Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default) =>
        CatalogTransactions.RunAsync(db, work, ct);

    public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) =>
        CatalogTransactions.RunAsync(db, work, ct);

    public Task AfterCommitAsync(Func<Task> action) => CatalogTransactions.AfterCommitAsync(db, action);
}
