using System.Globalization;
using Parrot.Application.Audit;
using Parrot.Application.Tasks;
using Parrot.Domain.Entities;

namespace Parrot.Application.Payments;

/// <summary>
/// What becomes of an agent's cart, for the activity log: sent to the customer (as the agent), replaced, run out,
/// a payment link made, a payment failed, and the money confirmed (as the person who asked Accelerate from the
/// dashboard, else yára). Each names the customer and the order's reference. Never throws.
/// </summary>
public sealed class OrderActivity(IAuditTrail audit, ITaskAgentDirectory? agents = null)
{
    public static string Subject(PaymentOrder order)
    {
        string who = !string.IsNullOrWhiteSpace(order.CustomerName) ? order.CustomerName.Trim() : order.CustomerSender;
        return $"{who} ({order.Reference})";
    }

    /// <summary>The order's amount and what's in it, kept to one short line.</summary>
    public static string Summary(PaymentOrder order)
    {
        string items = string.Join(", ", order.Lines.Select(l => $"{l.Quantity} x {(l.VariantName is null ? l.Name : $"{l.Name} ({l.VariantName})")}"));
        string text = items.Length == 0 ? Money(order.TotalMinor) : $"{Money(order.TotalMinor)}: {items}";
        return text.Length <= 200 ? text : text[..199] + "…";
    }

    public static string Money(long minor) =>
        "NGN " + CheckoutService.FromMinor(minor).ToString("#,0.##", CultureInfo.InvariantCulture);

    /// <summary>The agent sent the customer a checkout.</summary>
    public async Task CreatedAsync(PaymentOrder order, CancellationToken ct = default)
    {
        try
        {
            (string? id, string? name) = (order.AgentId, null);
            if (agents is not null && await agents.FindAsync(order.WorkspaceId, order.AgentId, order.ConnectionId, ct) is { } found)
            {
                (id, name) = (found.Id, found.Name);
            }

            if (id is null && name is null)
            {
                await audit.RecordInWorkspaceAsync(order.WorkspaceId, null, AuditActions.OrderCreated, Subject(order), Summary(order), ct: ct);
                return;
            }

            await audit.RecordByAgentAsync(order.WorkspaceId, id, name ?? TaskService.AgentFallbackName, AuditActions.OrderCreated, Subject(order), Summary(order), ct: ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Naming the agent is a nicety; the trail itself never throws.
        }
    }

    /// <summary>A newer cart for the same conversation took its place.</summary>
    public Task ReplacedAsync(PaymentOrder order, CancellationToken ct = default) =>
        System(order, AuditActions.OrderCancelled, "A newer cart replaced it", ct);

    /// <summary>The customer pressed Pay and has a payment link.</summary>
    public Task LinkCreatedAsync(PaymentOrder order, CancellationToken ct = default) =>
        System(order, AuditActions.PaymentLinkCreated, Money(order.TotalMinor), ct);

    /// <summary>Ran out unpaid: the payment link if the customer had one, else the checkout.</summary>
    public Task ExpiredAsync(PaymentOrder order, PaymentOrderStatus before, CancellationToken ct = default) =>
        System(order, before == PaymentOrderStatus.Pending ? AuditActions.PaymentLinkExpired : AuditActions.OrderCheckoutExpired, Money(order.TotalMinor), ct);

    /// <summary>The checkout ran out unpaid and the slot booked for it was let go.</summary>
    public Task SlotReleasedAsync(PaymentOrder order, string? when, CancellationToken ct = default) =>
        System(order, AuditActions.OrderSlotReleased, when, ct);

    /// <summary>The checkout ran out unpaid, but its booking couldn't be cancelled.</summary>
    public Task SlotNotReleasedAsync(PaymentOrder order, string why, CancellationToken ct = default) =>
        System(order, AuditActions.OrderSlotNotReleased, why, ct);

    /// <summary>The checkout or its payment link couldn't be made.</summary>
    public Task FailedAsync(PaymentOrder order, CancellationToken ct = default) =>
        System(order, AuditActions.PaymentFailed, order.FailureReason, ct);

    /// <summary>
    /// Accelerate confirmed the money arrived. As <paramref name="byUserId"/> when a person asked from the dashboard;
    /// otherwise yára (Accelerate's webhook, or the customer back on their checkout).
    /// </summary>
    public async Task PaidAsync(PaymentOrder order, long paidMinor, PaymentConfirmedVia via, string? byUserId, CancellationToken ct = default)
    {
        bool clean = order.Status == PaymentOrderStatus.Paid;
        string how = via switch
        {
            PaymentConfirmedVia.Dashboard => "checked with Accelerate from the dashboard",
            PaymentConfirmedVia.Checkout => "checked when the customer came back to pay",
            _ => "confirmed by Accelerate",
        };
        string detail = clean
            ? $"{Money(paidMinor)}, {how}"
            : order.AttentionReason ?? $"{Money(paidMinor)}, {how}";
        await audit.RecordInWorkspaceAsync(order.WorkspaceId, via == PaymentConfirmedVia.Dashboard ? byUserId : null,
            clean ? AuditActions.PaymentVerified : AuditActions.PaymentNeedsAttention, Subject(order), detail, ct: ct);
    }

    private Task System(PaymentOrder order, string action, string? detail, CancellationToken ct) =>
        audit.RecordInWorkspaceAsync(order.WorkspaceId, null, action, Subject(order), detail, ct: ct);
}
