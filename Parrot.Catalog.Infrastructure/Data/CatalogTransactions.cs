using System.Data.Common;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Parrot.Catalog.Infrastructure.Data;

/// <summary>
/// The one way this codebase opens a transaction on a context: nested calls join the transaction already open on
/// it, the outermost one commits, a failure rolls everything back and forgets what was staged, and actions queued
/// with <see cref="AfterCommitAsync"/> run only after the commit. <see cref="CatalogUnitOfWork"/> is its face for
/// services; AdminServiceBase uses it directly on its context. The same engine as Parrot.Infrastructure's DbTransactions:
/// the two services share no EF project, so each keeps its own copy.
/// </summary>
public static class CatalogTransactions
{
    // Actions waiting for a transaction's commit. Keyed on the transaction itself, so whoever opened it, they run when
    // it commits, and go with it when it rolls back.
    private static readonly ConditionalWeakTable<IDbContextTransaction, List<Func<Task>>> Pending = new();

    public static async Task<T> RunAsync<T>(DbContext db, Func<CancellationToken, Task<T>> work, CancellationToken ct = default)
    {
        if (db.Database.CurrentTransaction is not null)
        {
            // Part of a larger piece of work: save what this part staged, and let the outermost call commit.
            T inner = await work(ct);
            await db.SaveChangesAsync(ct);
            return inner;
        }

        // Through the execution strategy, so a retrying one (EnableRetryOnFailure) reruns the whole unit; the default
        // runs it once.
        IExecutionStrategy strategy = db.Database.CreateExecutionStrategy();
        List<Func<Task>>? committed = null;
        T result = await strategy.ExecuteAsync(async () =>
        {
            await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(ct);
            try
            {
                T done = await work(ct);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                committed = Pending.TryGetValue(tx, out List<Func<Task>>? actions) ? actions : null;
                Pending.Remove(tx);
                return done;
            }
            catch
            {
                Pending.Remove(tx);
                try
                {
                    await tx.RollbackAsync(CancellationToken.None);
                }
                catch (Exception rollback) when (rollback is InvalidOperationException or DbException)
                {
                    // The connection is already gone: the server has rolled it back.
                }

                // Nothing staged for the failed work may slip into a later save on the same context.
                db.ChangeTracker.Clear();
                throw;
            }
        });

        if (committed is not null)
        {
            foreach (Func<Task> action in committed)
            {
                await action();
            }
        }

        return result;
    }

    public static Task RunAsync(DbContext db, Func<CancellationToken, Task> work, CancellationToken ct = default) =>
        RunAsync<bool>(db, async c =>
        {
            await work(c);
            return true;
        }, ct);

    /// <summary>After the transaction open on <paramref name="db"/> commits; at once when none is.</summary>
    public static Task AfterCommitAsync(DbContext db, Func<Task> action)
    {
        if (db.Database.CurrentTransaction is { } tx)
        {
            Pending.GetOrCreateValue(tx).Add(action);
            return Task.CompletedTask;
        }

        return action();
    }
}
