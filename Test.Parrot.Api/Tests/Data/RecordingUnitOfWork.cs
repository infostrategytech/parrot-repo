using Parrot.Application.Data;

namespace Test.Parrot.Api.Tests.Data;

/// <summary>
/// The unit of work for tests whose repositories are in memory: the work runs as it would, the after-commit actions
/// run only when it finished without throwing, and what happened is kept for the test to look at. The real
/// transaction (commit, rollback, nesting) is EfUnitOfWork's, tested against Postgres in UnitOfWorkPostgresTests.
/// </summary>
public sealed class RecordingUnitOfWork : IUnitOfWork
{
    private readonly List<Func<Task>> _pending = [];
    private int _depth;

    public int Committed { get; private set; }

    public int RolledBack { get; private set; }

    public int AfterCommitRan { get; private set; }

    public bool InTransaction => _depth > 0;

    public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default)
    {
        _depth++;
        try
        {
            T result = await work(ct);
            if (_depth == 1)
            {
                Committed++;
            }

            return result;
        }
        catch
        {
            if (_depth == 1)
            {
                RolledBack++;
                _pending.Clear();
            }

            throw;
        }
        finally
        {
            _depth--;
            if (_depth == 0 && _pending.Count > 0)
            {
                List<Func<Task>> run = [.. _pending];
                _pending.Clear();
                foreach (Func<Task> action in run)
                {
                    AfterCommitRan++;
                    await action();
                }
            }
        }
    }

    public Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) =>
        ExecuteAsync<bool>(async c =>
        {
            await work(c);
            return true;
        }, ct);

    public Task AfterCommitAsync(Func<Task> action)
    {
        if (_depth > 0)
        {
            _pending.Add(action);
            return Task.CompletedTask;
        }

        AfterCommitRan++;
        return action();
    }
}
