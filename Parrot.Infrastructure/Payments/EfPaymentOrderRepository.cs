using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;
using Parrot.Application.Payments;
using Parrot.Domain.Entities;
using Parrot.Infrastructure.Data;
using Parrot.Infrastructure.Wallets;

namespace Parrot.Infrastructure.Payments;

public sealed class EfPaymentOrderRepository(IDbContextFactory<ApplicationDbContext> factory) : IPaymentOrderRepository
{
    /// <summary>The unique index on (workspace, idempotency key), named in the model.</summary>
    public const string IdempotencyIndex = "UQ_PaymentOrders_Workspace_IdempotencyKey";

    public async Task<PaymentOrder?> FindByIdempotencyKeyAsync(string workspaceId, string idempotencyKey, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        return await db.PaymentOrders.AsNoTracking()
            .FirstOrDefaultAsync(o => o.WorkspaceId == workspaceId && o.IdempotencyKey == idempotencyKey, ct);
    }

    public async Task<PaymentOrder?> FindAsync(string workspaceId, Guid orderId, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        return await db.PaymentOrders.AsNoTracking().FirstOrDefaultAsync(o => o.WorkspaceId == workspaceId && o.Id == orderId, ct);
    }

    public async Task<PaymentOrder?> FindByReferenceAsync(string reference, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        return await db.PaymentOrders.AsNoTracking().FirstOrDefaultAsync(o => o.Reference == reference, ct);
    }

    public async Task<PaymentOrder?> FindByLinkCodeAsync(string code, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        return await db.PaymentOrders.AsNoTracking().FirstOrDefaultAsync(o => o.LinkCode == code, ct);
    }

    public async Task<bool> TryAddAsync(PaymentOrder order, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        db.PaymentOrders.Add(order);
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: IdempotencyIndex })
        {
            return false;
        }
    }

    public async Task UpdateAsync(PaymentOrder order, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        db.PaymentOrders.Update(order);
        await db.SaveChangesAsync(ct);
    }

    public async Task<bool> TryUpdateFromAsync(PaymentOrder order, PaymentOrderStatus expected, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        return await UpdateFromAsync(db, order, expected, ct);
    }

    public async Task<bool> TryRecordPaymentAsync(PaymentOrder order, PaymentOrderStatus expected, WalletTransaction credit, PaymentEventOutbox paymentEvent, CancellationToken ct, PaymentOrder? rest = null)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await UpdateFromAsync(db, order, expected, ct))
        {
            return false;
        }

        // Only one webhook can get past the order's update, so this credit is new; its reference stops a second one regardless.
        await WalletLedger.PostAsync(db, credit, ct);

        // A deposit's rest goes with it. Only one payment gets past the order's update, so it's new.
        if (rest is not null)
        {
            db.PaymentOrders.Add(rest);
            await db.SaveChangesAsync(ct);
        }

        // The event for Omni-AI goes with the payment. Its id is the event id, so a second one for the order adds nothing.
        await QueueAsync(db, paymentEvent, ct);
        await transaction.CommitAsync(ct);
        return true;
    }

    private static Task QueueAsync(ApplicationDbContext db, PaymentEventOutbox paymentEvent, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO "PaymentEventOutbox" ("Id", "WorkspaceId", "OrderId", "Type", "Key", "Payload", "CreatedAt", "AttemptCount")
            VALUES ({paymentEvent.Id}, {paymentEvent.WorkspaceId}, {paymentEvent.OrderId}, {paymentEvent.Type}, {paymentEvent.Key},
                {paymentEvent.Payload}, {paymentEvent.CreatedAt}, 0)
            ON CONFLICT ("Id") DO NOTHING
            """,
            ct);

    public async Task<PaymentOrder?> FindRestAsync(string workspaceId, Guid depositOrderId, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        return await db.PaymentOrders.AsNoTracking()
            .Where(o => o.WorkspaceId == workspaceId && o.ParentOrderId == depositOrderId && o.Instalment == PaymentInstalment.Rest)
            .OrderByDescending(o => o.CreatedAt)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<IReadOnlyList<PaymentOrder>> ListRestsDueAsync(DateTime dueBy, int limit, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        return await db.PaymentOrders.AsNoTracking()
            .Where(o => o.Instalment == PaymentInstalment.Deposit && o.Status == PaymentOrderStatus.Paid && o.RestRequestedAt == null
                && o.RestDueAt != null && o.RestDueAt <= dueBy)
            .OrderBy(o => o.RestDueAt)
            .Take(limit)
            .ToListAsync(ct);
    }

    public async Task<bool> TryMarkRestRequestedAsync(PaymentOrder deposit, DateTime at, PaymentEventOutbox? restDue, PaymentOrder? rest, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        await using IDbContextTransaction transaction = await db.Database.BeginTransactionAsync(ct);
        int changed = await db.PaymentOrders
            .Where(o => o.Id == deposit.Id && o.WorkspaceId == deposit.WorkspaceId && o.RestRequestedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(o => o.RestRequestedAt, at).SetProperty(o => o.UpdatedAt, at), ct);
        if (changed != 1)
        {
            return false;
        }

        if (rest is not null)
        {
            db.PaymentOrders.Add(rest);
            await db.SaveChangesAsync(ct);
        }

        if (restDue is not null)
        {
            await QueueAsync(db, restDue, ct);
        }

        await transaction.CommitAsync(ct);
        return true;
    }

    public async Task<int> MoveAppointmentAsync(string workspaceId, Guid appointmentId, DateTime startsAt, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        List<PaymentOrder> booked = await db.PaymentOrders
            .Where(o => o.WorkspaceId == workspaceId && o.AppointmentId == appointmentId)
            .ToListAsync(ct);
        foreach (PaymentOrder order in booked)
        {
            DateTime? due = PaymentOrder.RestDue(startsAt, order.RestDaysBefore);
            // A rest already asked for on the old date is asked for again on the new one.
            if (order.RestDueAt != due && order.RestRequestedAt is not null && !booked.Any(r => r.ParentOrderId == order.Id && r.PaidAt != null))
            {
                order.RestRequestedAt = null;
            }

            order.AppointmentAt = startsAt;
            order.RestDueAt = due;
            order.UpdatedAt = DateTime.UtcNow;
        }

        await db.SaveChangesAsync(ct);
        return booked.Count;
    }

    public async Task<IReadOnlyList<PaymentOrder>> ListSlotsToReleaseAsync(int limit, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        return await db.PaymentOrders.AsNoTracking()
            .Where(o => o.Status == PaymentOrderStatus.Expired && o.SlotHeldUntil != null && o.SlotReleasedAt == null
                && o.PaidAt == null && o.AppointmentId != null)
            .OrderBy(o => o.ExpiresAt)
            .Take(limit)
            .ToListAsync(ct);
    }

    public async Task<bool> IsAppointmentWantedAsync(string workspaceId, Guid appointmentId, Guid exceptOrderId, DateTime now, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        return await db.PaymentOrders.AnyAsync(o => o.WorkspaceId == workspaceId && o.AppointmentId == appointmentId && o.Id != exceptOrderId
            && (o.PaidAt != null
                || (o.ExpiresAt > now && (o.Status == PaymentOrderStatus.AwaitingCheckout || o.Status == PaymentOrderStatus.Pending || o.Status == PaymentOrderStatus.Creating))),
            ct);
    }

    public async Task<bool> TryMarkSlotReleasedAsync(PaymentOrder order, DateTime at, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        int changed = await db.PaymentOrders
            .Where(o => o.Id == order.Id && o.WorkspaceId == order.WorkspaceId && o.SlotReleasedAt == null && o.PaidAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(o => o.SlotReleasedAt, at), ct);
        return changed == 1;
    }

    public async Task PassSlotOnAsync(PaymentOrder order, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        await db.PaymentOrders
            .Where(o => o.Id == order.Id && o.WorkspaceId == order.WorkspaceId && o.SlotReleasedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(o => o.SlotHeldUntil, (DateTime?)null), ct);
    }

    public async Task QueueEventAsync(PaymentEventOutbox paymentEvent, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        await QueueAsync(db, paymentEvent, ct);
    }

    private static async Task<bool> UpdateFromAsync(ApplicationDbContext db, PaymentOrder order, PaymentOrderStatus expected, CancellationToken ct)
    {
        int changed = await db.PaymentOrders
            .Where(o => o.Id == order.Id && o.Status == expected && o.PaidAt == null)
            .ExecuteUpdateAsync(set => set
                .SetProperty(o => o.Status, order.Status)
                .SetProperty(o => o.PaidAt, order.PaidAt)
                .SetProperty(o => o.PaidMinor, order.PaidMinor)
                .SetProperty(o => o.ProviderTransactionId, order.ProviderTransactionId)
                .SetProperty(o => o.AttentionReason, order.AttentionReason)
                .SetProperty(o => o.FailureReason, order.FailureReason)
                .SetProperty(o => o.UpdatedAt, order.UpdatedAt), ct);
        return changed == 1;
    }

    public async Task<IReadOnlyList<PaymentOrder>> ListUnconfirmedAsync(string workspaceId, DateTime since, int limit, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        return await db.PaymentOrders.AsNoTracking()
            .Where(o => o.WorkspaceId == workspaceId && o.PaidAt == null && o.PaymentUrl != null && o.CreatedAt >= since
                && (o.Status == PaymentOrderStatus.Pending || o.Status == PaymentOrderStatus.Expired || o.Status == PaymentOrderStatus.Cancelled))
            .OrderByDescending(o => o.CreatedAt)
            .Take(limit)
            .ToListAsync(ct);
    }

    public async Task<bool> TryMoveAsync(PaymentOrder order, PaymentOrderStatus expected, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        List<PaymentOrderLine> lines = [.. order.Lines];
        int changed = await db.PaymentOrders
            .Where(o => o.Id == order.Id && o.WorkspaceId == order.WorkspaceId && o.Status == expected && o.PaidAt == null)
            .ExecuteUpdateAsync(set => set
                .SetProperty(o => o.Status, order.Status)
                .SetProperty(o => o.Lines, lines)
                .SetProperty(o => o.TotalMinor, order.TotalMinor)
                .SetProperty(o => o.AgreedTotalMinor, order.AgreedTotalMinor)
                .SetProperty(o => o.ExpiresAt, order.ExpiresAt)
                .SetProperty(o => o.PaymentUrl, order.PaymentUrl)
                .SetProperty(o => o.ProviderSessionId, order.ProviderSessionId)
                .SetProperty(o => o.PaymentStartedAt, order.PaymentStartedAt)
                .SetProperty(o => o.FailureReason, order.FailureReason)
                .SetProperty(o => o.UpdatedAt, order.UpdatedAt), ct);
        return changed == 1;
    }

    public async Task<PaymentOrder?> FindOpenCartAsync(string workspaceId, Guid connectionId, string sender, DateTime now, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        return await db.PaymentOrders.AsNoTracking()
            .Where(o => o.WorkspaceId == workspaceId && o.ConnectionId == connectionId && o.CustomerSender == sender && o.Instalment != PaymentInstalment.Rest
                && o.Status == PaymentOrderStatus.AwaitingCheckout && o.PaidAt == null && o.ExpiresAt > now)
            .OrderByDescending(o => o.CreatedAt)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<PaymentOrder?> FindLatestCartAsync(string workspaceId, Guid connectionId, string sender, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        return await db.PaymentOrders.AsNoTracking()
            .Where(o => o.WorkspaceId == workspaceId && o.ConnectionId == connectionId && o.CustomerSender == sender && o.Instalment != PaymentInstalment.Rest)
            .OrderByDescending(o => o.CreatedAt)
            .FirstOrDefaultAsync(ct);
    }

    public async Task<bool> TryReplaceCartAsync(PaymentOrder order, DateTime readAt, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        List<PaymentOrderLine> lines = [.. order.Lines];
        int changed = await db.PaymentOrders
            .Where(o => o.Id == order.Id && o.WorkspaceId == order.WorkspaceId && o.Status == PaymentOrderStatus.AwaitingCheckout
                && o.PaidAt == null && o.UpdatedAt == readAt)
            .ExecuteUpdateAsync(set => set
                .SetProperty(o => o.Lines, lines)
                .SetProperty(o => o.TotalMinor, order.TotalMinor)
                .SetProperty(o => o.QuotedTotalMinor, order.QuotedTotalMinor)
                .SetProperty(o => o.Reference, order.Reference)
                .SetProperty(o => o.HoldMode, order.HoldMode)
                .SetProperty(o => o.AgentId, order.AgentId)
                .SetProperty(o => o.CustomerName, order.CustomerName)
                .SetProperty(o => o.CustomerEmail, order.CustomerEmail)
                .SetProperty(o => o.CustomerPhone, order.CustomerPhone)
                .SetProperty(o => o.Note, order.Note)
                .SetProperty(o => o.LastChangeKey, order.LastChangeKey)
                .SetProperty(o => o.Instalment, order.Instalment)
                .SetProperty(o => o.AgreedTotalMinor, order.AgreedTotalMinor)
                .SetProperty(o => o.RestDaysBefore, order.RestDaysBefore)
                .SetProperty(o => o.AppointmentId, order.AppointmentId)
                .SetProperty(o => o.AppointmentAt, order.AppointmentAt)
                .SetProperty(o => o.RestDueAt, order.RestDueAt)
                .SetProperty(o => o.SlotHeldUntil, order.SlotHeldUntil)
                .SetProperty(o => o.CheckoutExpiresAt, order.CheckoutExpiresAt)
                .SetProperty(o => o.ExpiresAt, order.ExpiresAt)
                .SetProperty(o => o.UpdatedAt, order.UpdatedAt), ct);
        return changed == 1;
    }

    public async Task<IReadOnlyList<PaymentOrder>> CancelOpenAsync(string workspaceId, Guid connectionId, string sender, Guid keep, DateTime at, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        List<PaymentOrder> open = await db.PaymentOrders
            .Where(o => o.WorkspaceId == workspaceId && o.ConnectionId == connectionId && o.CustomerSender == sender
                && o.Id != keep && o.Instalment != PaymentInstalment.Rest
                && (o.Status == PaymentOrderStatus.Pending || o.Status == PaymentOrderStatus.AwaitingCheckout) && o.PaidAt == null)
            .ToListAsync(ct);
        List<PaymentOrder> cancelled = [];
        foreach (PaymentOrder order in open)
        {
            // One at a time, and only while still open: a payment may land on any of them.
            PaymentOrderStatus was = order.Status;
            int changed = await db.PaymentOrders
                .Where(o => o.Id == order.Id && o.Status == was && o.PaidAt == null)
                .ExecuteUpdateAsync(set => set.SetProperty(o => o.Status, PaymentOrderStatus.Cancelled).SetProperty(o => o.UpdatedAt, at), ct);
            if (changed == 1)
            {
                order.Status = PaymentOrderStatus.Cancelled;
                cancelled.Add(order);
            }
        }

        return cancelled;
    }

    public async Task<IReadOnlyList<PaymentOrder>> ListDueAsync(DateTime now, DateTime stuckBefore, int limit, CancellationToken ct)
    {
        await using ApplicationDbContext db = await factory.CreateDbContextAsync(ct);
        return await db.PaymentOrders.AsNoTracking()
            .Where(o => o.PaidAt == null && (((o.Status == PaymentOrderStatus.Pending || o.Status == PaymentOrderStatus.AwaitingCheckout) && o.ExpiresAt <= now)
                || (o.Status == PaymentOrderStatus.Creating && o.UpdatedAt <= stuckBefore)))
            .OrderBy(o => o.ExpiresAt)
            .Take(limit)
            .ToListAsync(ct);
    }
}
