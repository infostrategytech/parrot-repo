using Parrot.Domain.Entities;

namespace Parrot.Application.Payments;

public interface IPaymentOrderRepository
{
    Task<PaymentOrder?> FindByIdempotencyKeyAsync(string workspaceId, string idempotencyKey, CancellationToken ct);

    Task<PaymentOrder?> FindAsync(string workspaceId, Guid orderId, CancellationToken ct);

    /// <summary>The order a payment names. References are unique across workspaces, so the payment finds its workspace.</summary>
    Task<PaymentOrder?> FindByReferenceAsync(string reference, CancellationToken ct);

    /// <summary>The order a checkout link's short code names. Codes are unique across workspaces, so the code finds its workspace.</summary>
    Task<PaymentOrder?> FindByLinkCodeAsync(string code, CancellationToken ct);

    /// <summary>Saves a new order. False when the workspace already has one with its idempotency key.</summary>
    Task<bool> TryAddAsync(PaymentOrder order, CancellationToken ct);

    /// <summary>Saves the changes to an order already saved.</summary>
    Task UpdateAsync(PaymentOrder order, CancellationToken ct);

    /// <summary>
    /// Saves the order's status and payment only if it's still in <paramref name="expected"/>:
    /// the payment and the sweep can reach the same order at once, and only one may win.
    /// </summary>
    Task<bool> TryUpdateFromAsync(PaymentOrder order, PaymentOrderStatus expected, CancellationToken ct);

    /// <summary>
    /// As <see cref="TryUpdateFromAsync"/> for a payment, and credits the workspace's wallet with
    /// <paramref name="credit"/> in the same transaction: the order is never paid without the money in
    /// the wallet, nor the other way round. Fills in the credit's BalanceAfterMinor. The payment event
    /// <paramref name="paymentEvent"/> is queued in that transaction too, so it exists exactly when the payment
    /// does. False, with nothing saved, when the order has moved on.
    /// </summary>
    /// <remarks>
    /// <paramref name="rest"/>, for a deposit: the order for what's left, saved in the same transaction, so a paid deposit
    /// always has its rest and the event can carry the rest's link. Its idempotency key is the deposit's own, so it's made once.
    /// </remarks>
    Task<bool> TryRecordPaymentAsync(PaymentOrder order, PaymentOrderStatus expected, WalletTransaction credit, PaymentEventOutbox paymentEvent, CancellationToken ct, PaymentOrder? rest = null);

    /// <summary>The newest rest order for a deposit; null when it has none.</summary>
    Task<PaymentOrder?> FindRestAsync(string workspaceId, Guid depositOrderId, CancellationToken ct);

    /// <summary>
    /// Paid deposits whose rest is due by <paramref name="dueBy"/> and that nobody has asked the customer for yet
    /// (RestRequestedAt is null), whatever workspace, the earliest due first. Their rest may already be paid: the caller checks.
    /// </summary>
    Task<IReadOnlyList<PaymentOrder>> ListRestsDueAsync(DateTime dueBy, int limit, CancellationToken ct);

    /// <summary>
    /// Marks a deposit's rest as asked for, queuing <paramref name="restDue"/> with it, only if nobody asked first.
    /// <paramref name="rest"/>, when given, is a new rest order to save with it (the last one ran out unpaid).
    /// </summary>
    /// <remarks><paramref name="restDue"/> is null when there's nothing to ask: the rest was paid before it fell due.</remarks>
    Task<bool> TryMarkRestRequestedAsync(PaymentOrder deposit, DateTime at, PaymentEventOutbox? restDue, PaymentOrder? rest, CancellationToken ct);

    /// <summary>
    /// A booking moved: every order made for it (and their rests) gets the new time, and a rest due date worked out
    /// again from it. Returns how many orders changed.
    /// </summary>
    Task<int> MoveAppointmentAsync(string workspaceId, Guid appointmentId, DateTime startsAt, CancellationToken ct);

    /// <summary>Orders that ran out unpaid holding a booked slot not yet dealt with, oldest first: the sweep lets each slot go.</summary>
    Task<IReadOnlyList<PaymentOrder>> ListSlotsToReleaseAsync(int limit, CancellationToken ct);

    /// <summary>Whether an order other than <paramref name="exceptOrderId"/> still wants the booking: paid for, or open at <paramref name="now"/>.</summary>
    Task<bool> IsAppointmentWantedAsync(string workspaceId, Guid appointmentId, Guid exceptOrderId, DateTime now, CancellationToken ct);

    /// <summary>
    /// Marks the order's held slot as let go at <paramref name="at"/>, so it's done once: false when it already was, or
    /// the order was paid meanwhile. A payment arriving later finds it marked and says the slot went.
    /// </summary>
    Task<bool> TryMarkSlotReleasedAsync(PaymentOrder order, DateTime at, CancellationToken ct);

    /// <summary>Another order wants the booking, so this one no longer holds it: its SlotHeldUntil is cleared and the booking kept.</summary>
    Task PassSlotOnAsync(PaymentOrder order, CancellationToken ct);

    /// <summary>Queues a payment.events message on its own.</summary>
    Task QueueEventAsync(PaymentEventOutbox paymentEvent, CancellationToken ct);

    /// <summary>
    /// The workspace's unpaid orders that got a payment link since <paramref name="since"/> (waiting, run out or replaced),
    /// newest first: the ones a business may have been paid for without hearing from Accelerate.
    /// </summary>
    Task<IReadOnlyList<PaymentOrder>> ListUnconfirmedAsync(string workspaceId, DateTime since, int limit, CancellationToken ct);

    /// <summary>
    /// Moves an order from one status to another, with the fields given, only if it's still in
    /// <paramref name="expected"/> and unpaid. Two presses of Pay at once: only one starts the payment.
    /// </summary>
    Task<bool> TryMoveAsync(PaymentOrder order, PaymentOrderStatus expected, CancellationToken ct);

    /// <summary>
    /// The conversation's cart the customer hasn't pressed Pay on yet and whose time isn't up: the one
    /// create_cart changes rather than replaces. The newest, should there be more than one. A rest order is never a cart.
    /// </summary>
    Task<PaymentOrder?> FindOpenCartAsync(string workspaceId, Guid connectionId, string sender, DateTime now, CancellationToken ct);

    /// <summary>The conversation's newest cart, whatever its state; null when it has never had one. Rest orders aren't carts.</summary>
    Task<PaymentOrder?> FindLatestCartAsync(string workspaceId, Guid connectionId, string sender, CancellationToken ct);

    /// <summary>
    /// Saves a cart's new contents (lines, totals, times, reference, hold, customer details) only if
    /// it's still unpaid, Pay hasn't been pressed and nobody changed it since it was read
    /// (<paramref name="readAt"/> is the UpdatedAt it was read with). False when any of that changed.
    /// </summary>
    Task<bool> TryReplaceCartAsync(PaymentOrder order, DateTime readAt, CancellationToken ct);

    /// <summary>Cancels the conversation's other open carts (awaiting checkout or payment), never a rest. Returns them, to let their stock go.</summary>
    Task<IReadOnlyList<PaymentOrder>> CancelOpenAsync(string workspaceId, Guid connectionId, string sender, Guid keep, DateTime at, CancellationToken ct);

    /// <summary>Open orders (awaiting checkout or payment) whose time is up, and orders stuck being made since <paramref name="stuckBefore"/>.</summary>
    Task<IReadOnlyList<PaymentOrder>> ListDueAsync(DateTime now, DateTime stuckBefore, int limit, CancellationToken ct);
}
