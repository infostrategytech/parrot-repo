using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Parrot.Application.Messaging;
using Parrot.Domain.Entities;
using Parrot.Infrastructure.Data;

namespace Parrot.Infrastructure.Payments;

/// <summary>
/// Moves queued payment events from PaymentEventOutbox to the payment.events topic. A batch is claimed in a short
/// transaction (FOR UPDATE SKIP LOCKED, then a lease), published outside it, and each row marked on its own, so
/// several workers can run at once and a crash only delays a row until its lease runs out. Delivery is
/// at-least-once: a row published but not yet marked goes again, and the consumer dedupes on event_id.
/// </summary>
public sealed class PaymentEventRelay(IDbContextFactory<ApplicationDbContext> factory, IMessageBus bus, ILogger<PaymentEventRelay> logger)
{
    public const int BatchSize = 50;
    public static readonly TimeSpan Lease = TimeSpan.FromSeconds(60);

    /// <summary>Publishes what's due. Returns how many went out.</summary>
    public async Task<int> RelayOnceAsync(string topic, CancellationToken ct)
    {
        List<PaymentEventOutbox> claimed = await ClaimAsync(ct);
        int published = 0;
        foreach (PaymentEventOutbox row in claimed)
        {
            string? error = null;
            try
            {
                // Stored as the JSON that goes on the topic; a JsonElement is written out as it is.
                using JsonDocument message = JsonDocument.Parse(row.Payload);
                await bus.PublishAsync(topic, row.Key, message.RootElement, ct);
                published++;
                logger.LogInformation(
                    "payment_event.published EventId={EventId} Type={Type} Order={Order} Workspace={Workspace} Topic={Topic} Attempt={Attempt} WaitedMs={WaitedMs}",
                    row.Id, row.Type, row.OrderId, row.WorkspaceId, topic, row.AttemptCount + 1, (long)(DateTime.UtcNow - row.CreatedAt).TotalMilliseconds);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                error = ex.Message.Length > 2000 ? ex.Message[..2000] : ex.Message;
                logger.LogError(ex, "payment_event.publish_failed EventId={EventId} Order={Order} Topic={Topic} Attempt={Attempt}",
                    row.Id, row.OrderId, topic, row.AttemptCount + 1);
            }

            await MarkAsync(row.Id, error, ct);
        }

        return published;
    }

    private async Task<List<PaymentEventOutbox>> ClaimAsync(CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        await using IDbContextTransaction tx = await db.Database.BeginTransactionAsync(ct);
        List<PaymentEventOutbox> batch = await db.PaymentEventOutbox
            .FromSqlRaw("""
                SELECT * FROM "PaymentEventOutbox"
                WHERE "PublishedAt" IS NULL
                  AND ("NextAttemptAt" IS NULL OR "NextAttemptAt" <= NOW())
                  AND ("LockedUntil" IS NULL OR "LockedUntil" < NOW())
                ORDER BY "CreatedAt"
                LIMIT {0}
                FOR UPDATE SKIP LOCKED
                """, BatchSize)
            .ToListAsync(ct);
        if (batch.Count == 0)
        {
            await tx.RollbackAsync(ct);
            return batch;
        }

        DateTime until = DateTime.UtcNow.Add(Lease);
        batch.ForEach(row => row.LockedUntil = until);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return batch;
    }

    // Published: done. Failed: back off 30s, 1m, 2m ... up to an hour, and keep the reason on the row.
    private async Task MarkAsync(Guid id, string? error, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        PaymentEventOutbox? row = await db.PaymentEventOutbox.FindAsync([id], ct);
        if (row is null)
        {
            return;
        }

        row.LockedUntil = null;
        row.LastError = error;
        if (error is null)
        {
            row.PublishedAt = DateTime.UtcNow;
        }
        else
        {
            row.AttemptCount++;
            row.NextAttemptAt = DateTime.UtcNow.AddSeconds(Math.Min(3600, 30 * Math.Pow(2, row.AttemptCount - 1)));
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>For the startup log: how many events are waiting, how many have failed, and how old the oldest is.</summary>
    public async Task<(int Pending, int Failing, DateTime? Oldest)> BacklogAsync(CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        IQueryable<PaymentEventOutbox> waiting = db.PaymentEventOutbox.Where(e => e.PublishedAt == null);
        return (await waiting.CountAsync(ct), await waiting.CountAsync(e => e.AttemptCount > 0, ct), await waiting.MinAsync(e => (DateTime?)e.CreatedAt, ct));
    }
}
