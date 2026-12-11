using Parrot.Application.Audit;

namespace Parrot.Api.Realtime;

/// <summary>Every half hour, logs the team invites that ran out unanswered (see <see cref="InviteExpiries"/>).</summary>
public sealed class InviteExpiryLogService(IServiceScopeFactory scopes, ILogger<InviteExpiryLogService> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(30);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            using PeriodicTimer timer = new(Interval);
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    using IServiceScope scope = scopes.CreateScope();
                    await scope.ServiceProvider.GetRequiredService<InviteExpiries>().RecordDueAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "audit.invite_expiry_failed; trying again next round");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }
}
