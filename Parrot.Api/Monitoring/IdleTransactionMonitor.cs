using Microsoft.EntityFrameworkCore;
using Parrot.Infrastructure.Data;

namespace Parrot.Api.Monitoring;

/// <summary>
/// Every minute, warns about database sessions left idle inside a transaction for longer than
/// <see cref="Threshold"/>, from any service on this database (the log line names it by its Application Name).
/// Postgres ends them at PostgresConnections.IdleInTransactionSeconds; this is how one is noticed and traced to its
/// code before then. Off with Database:IdleTransactionCheck=false.
/// </summary>
public sealed class IdleTransactionMonitor(IDbContextFactory<ApplicationDbContext> contexts, ILogger<IdleTransactionMonitor> logger) : BackgroundService
{
    public static readonly TimeSpan Threshold = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        bool failing = false;
        try
        {
            using PeriodicTimer timer = new(Interval);
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await using ApplicationDbContext db = await contexts.CreateDbContextAsync(stoppingToken);
                    if (!db.Database.IsNpgsql())
                    {
                        return;
                    }

                    foreach (IdleTransaction idle in await IdleTransactions.FindAsync(db.Database.GetDbConnection(), Threshold, stoppingToken))
                    {
                        logger.LogWarning(
                            "postgres.idle_in_transaction Application={Application} Pid={Pid} User={User} State={State} IdleSeconds={IdleSeconds} OpenSeconds={OpenSeconds} LastQuery={LastQuery}",
                            idle.Application, idle.Pid, idle.User, idle.State, idle.IdleSeconds, idle.OpenSeconds, idle.LastQuery);
                    }

                    failing = false;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Once per run of failures, not every minute.
                    if (!failing)
                    {
                        logger.LogWarning(ex, "postgres.idle_in_transaction_check_failed; trying again each minute");
                    }

                    failing = true;
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
