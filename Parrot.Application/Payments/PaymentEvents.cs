using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Parrot.Domain.Entities;
using Parrot.Domain.Enums;

namespace Parrot.Application.Payments;

/// <summary>How a payment came to be recorded. For the consumer's logs only: the customer is told the same either way.</summary>
public enum PaymentConfirmedVia
{
    /// <summary>Accelerate's webhook.</summary>
    Webhook,

    /// <summary>The business pressed Confirm payment in the dashboard, and Accelerate said it was paid.</summary>
    Dashboard,

    /// <summary>The customer pressed I've paid on the checkout, and Accelerate said it was paid.</summary>
    Checkout,
}

/// <summary>The customer's conversation an order was made in, as the message store knows it.</summary>
/// <param name="ConversationKey">The key messages.persisted carries for this conversation.</param>
/// <param name="LastCustomerMessageAt">When the customer last wrote; starts the channel's reply window.</param>
/// <param name="ContactName">The name the channel gave for the customer, if any.</param>
public sealed record PaymentConversation(string ConversationKey, MessagingPlatform Platform, DateTime? LastCustomerMessageAt, string? ContactName);

/// <summary>Finds the conversation an order was made in, from its connection and the customer's sender id.</summary>
public interface IPaymentConversationLookup
{
    /// <summary>The conversation, or null when no message from that customer on that connection is stored.</summary>
    Task<PaymentConversation?> FindAsync(string workspaceId, Guid connectionId, string sender, CancellationToken ct);
}

/// <summary>
/// One message on the payment.events topic. Named the way catalog.events and agent.events name things
/// (snake_case, an envelope with the payload inside). <c>event_id</c> never changes for an order and type,
/// so a consumer dedupes on it.
/// </summary>
public sealed record PaymentEventMessage(
    [property: JsonPropertyName("event_id")] Guid EventId,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("schema_version")] int SchemaVersion,
    [property: JsonPropertyName("occurred_at")] DateTime OccurredAt,
    [property: JsonPropertyName("tenant_id")] string TenantId,
    [property: JsonPropertyName("workspace_id")] string WorkspaceId,
    [property: JsonPropertyName("correlation_id")] string CorrelationId,
    [property: JsonPropertyName("payload")] PaymentConfirmedPayload Payload);

/// <summary>What <c>payment.confirmed</c> says about the order. Amounts are in naira, not kobo.</summary>
public sealed record PaymentConfirmedPayload(
    [property: JsonPropertyName("order_id")] Guid OrderId,
    [property: JsonPropertyName("reference")] string Reference,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("attention_code")] string? AttentionCode,
    [property: JsonPropertyName("attention_reason")] string? AttentionReason,
    [property: JsonPropertyName("confirmed_via")] string ConfirmedVia,
    [property: JsonPropertyName("agent_id")] string? AgentId,
    [property: JsonPropertyName("conversation_key")] string? ConversationKey,
    [property: JsonPropertyName("connection_id")] Guid ConnectionId,
    [property: JsonPropertyName("platform")] string? Platform,
    [property: JsonPropertyName("customer_ref")] string CustomerRef,
    [property: JsonPropertyName("customer_first_name")] string? CustomerFirstName,
    [property: JsonPropertyName("currency")] string Currency,
    [property: JsonPropertyName("total")] decimal Total,
    [property: JsonPropertyName("paid")] decimal Paid,
    [property: JsonPropertyName("paid_at")] DateTime? PaidAt,
    [property: JsonPropertyName("lines")] IReadOnlyList<PaymentEventLine> Lines,
    [property: JsonPropertyName("reply_window_closes_at")] DateTime? ReplyWindowClosesAt,
    [property: JsonPropertyName("guidance")] string Guidance,
    [property: JsonPropertyName("instalment")] string Instalment = "full",
    [property: JsonPropertyName("order_total")] decimal? OrderTotal = null,
    [property: JsonPropertyName("remaining")] decimal Remaining = 0,
    [property: JsonPropertyName("rest_due_at")] DateTime? RestDueAt = null,
    [property: JsonPropertyName("rest_due")] string? RestDue = null,
    [property: JsonPropertyName("rest_checkout_url")] string? RestCheckoutUrl = null,
    [property: JsonPropertyName("deposit_order_id")] Guid? DepositOrderId = null);

/// <summary>
/// What <c>payment.rest_due</c> says: a deposit's rest is due, and the link to pay it. Sent once per deposit, on the
/// day the rest falls due (or straight away when it's already late). The channel's reply window has usually closed by
/// then, so the agent needs a template message to reach the customer.
/// </summary>
public sealed record PaymentRestDuePayload(
    [property: JsonPropertyName("order_id")] Guid OrderId,
    [property: JsonPropertyName("deposit_order_id")] Guid DepositOrderId,
    [property: JsonPropertyName("reference")] string Reference,
    [property: JsonPropertyName("agent_id")] string? AgentId,
    [property: JsonPropertyName("conversation_key")] string? ConversationKey,
    [property: JsonPropertyName("connection_id")] Guid ConnectionId,
    [property: JsonPropertyName("platform")] string? Platform,
    [property: JsonPropertyName("customer_ref")] string CustomerRef,
    [property: JsonPropertyName("customer_first_name")] string? CustomerFirstName,
    [property: JsonPropertyName("currency")] string Currency,
    [property: JsonPropertyName("order_total")] decimal OrderTotal,
    [property: JsonPropertyName("deposit_paid")] decimal DepositPaid,
    [property: JsonPropertyName("rest")] decimal Rest,
    [property: JsonPropertyName("rest_due_at")] DateTime? RestDueAt,
    [property: JsonPropertyName("appointment_at")] DateTime? AppointmentAt,
    [property: JsonPropertyName("checkout_url")] string? CheckoutUrl,
    [property: JsonPropertyName("checkout_expires_at")] DateTime? CheckoutExpiresAt,
    [property: JsonPropertyName("lines")] IReadOnlyList<PaymentEventLine> Lines,
    [property: JsonPropertyName("reply_window_closes_at")] DateTime? ReplyWindowClosesAt,
    [property: JsonPropertyName("guidance")] string Guidance);

/// <summary>The <c>payment.rest_due</c> message: the same envelope as payment.confirmed.</summary>
public sealed record PaymentRestDueMessage(
    [property: JsonPropertyName("event_id")] Guid EventId,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("schema_version")] int SchemaVersion,
    [property: JsonPropertyName("occurred_at")] DateTime OccurredAt,
    [property: JsonPropertyName("tenant_id")] string TenantId,
    [property: JsonPropertyName("workspace_id")] string WorkspaceId,
    [property: JsonPropertyName("correlation_id")] string CorrelationId,
    [property: JsonPropertyName("payload")] PaymentRestDuePayload Payload);

/// <summary>
/// What <c>payment.slot_released</c> says: a checkout for a booked slot ran out unpaid, so the booking was cancelled and
/// the time is free again. Sent once per order. booking_cancelled is false when the booking couldn't be cancelled (the
/// business was told to): the slot may still show as taken.
/// </summary>
public sealed record PaymentSlotReleasedPayload(
    [property: JsonPropertyName("order_id")] Guid OrderId,
    [property: JsonPropertyName("reference")] string Reference,
    [property: JsonPropertyName("agent_id")] string? AgentId,
    [property: JsonPropertyName("conversation_key")] string? ConversationKey,
    [property: JsonPropertyName("connection_id")] Guid ConnectionId,
    [property: JsonPropertyName("platform")] string? Platform,
    [property: JsonPropertyName("customer_ref")] string CustomerRef,
    [property: JsonPropertyName("customer_first_name")] string? CustomerFirstName,
    [property: JsonPropertyName("appointment_id")] Guid AppointmentId,
    [property: JsonPropertyName("appointment_at")] DateTime? AppointmentAt,
    [property: JsonPropertyName("held_until")] DateTime? HeldUntil,
    [property: JsonPropertyName("booking_cancelled")] bool BookingCancelled,
    [property: JsonPropertyName("lines")] IReadOnlyList<PaymentEventLine> Lines,
    [property: JsonPropertyName("reply_window_closes_at")] DateTime? ReplyWindowClosesAt,
    [property: JsonPropertyName("guidance")] string Guidance);

/// <summary>The <c>payment.slot_released</c> message: the same envelope as payment.confirmed.</summary>
public sealed record PaymentSlotReleasedMessage(
    [property: JsonPropertyName("event_id")] Guid EventId,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("schema_version")] int SchemaVersion,
    [property: JsonPropertyName("occurred_at")] DateTime OccurredAt,
    [property: JsonPropertyName("tenant_id")] string TenantId,
    [property: JsonPropertyName("workspace_id")] string WorkspaceId,
    [property: JsonPropertyName("correlation_id")] string CorrelationId,
    [property: JsonPropertyName("payload")] PaymentSlotReleasedPayload Payload);

public sealed record PaymentEventLine(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("variant")] string? Variant,
    [property: JsonPropertyName("quantity")] int Quantity,
    [property: JsonPropertyName("unit_price")] decimal UnitPrice);

/// <summary>Builds the payment.events messages and the outbox rows that carry them.</summary>
public static class PaymentEvents
{
    public const string Confirmed = "payment.confirmed";
    public const string RestDue = "payment.rest_due";
    public const string SlotReleased = "payment.slot_released";
    public const int SchemaVersion = 1;

    private static readonly JsonSerializerOptions Json = new() { DefaultIgnoreCondition = JsonIgnoreCondition.Never };

    /// <summary>
    /// The machine-readable reason a paid order needs a look: <c>amount_mismatch</c>, <c>out_of_stock</c> or
    /// <c>late</c>; null when it doesn't. The free-text reason is written for the business and must never be
    /// repeated to the customer, so the agent goes by this.
    /// </summary>
    public static string? AttentionCode(PaymentOrder order) => order.Status switch
    {
        PaymentOrderStatus.NeedsAttention => "amount_mismatch",
        PaymentOrderStatus.PaidOutOfStock => "out_of_stock",
        PaymentOrderStatus.Paid when order.AttentionReason is not null => "late",
        _ => null,
    };

    /// <summary>The event id for an order and type: the same on every retry, so a consumer can dedupe on it.</summary>
    public static Guid EventId(Guid orderId, string type)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{type}:{orderId:D}"));
        return new Guid(hash.AsSpan(0, 16));
    }

    /// <summary>The <c>payment.confirmed</c> message for an order whose payment is being recorded.</summary>
    /// <param name="restCheckoutUrl">For a deposit paid as asked: the link to pay the rest, made with it.</param>
    public static PaymentEventMessage ConfirmedMessage(
        PaymentOrder order, PaymentConfirmedVia via, PaymentConversation? conversation, DateTime now, string correlationId, string? restCheckoutUrl = null)
    {
        (string word, string guidance) = PaymentStatusWords.For(order.Status);
        DateTime? windowCloses = WindowCloses(conversation);
        string money(long minor) => $"{order.Currency} {CheckoutService.FromMinor(minor):N2}";
        if (order.Instalment == PaymentInstalment.Deposit && order.Status == PaymentOrderStatus.Paid)
        {
            guidance = $"The deposit is paid. Tell the customer, and that the rest, {money(order.RemainingMinor)}, is due {Instalments.RestDueWords(order)}. "
                + (restCheckoutUrl is null ? "" : "Send them rest_checkout_url now, while you can still message them: they can pay the rest there any time before it's due. ")
                + "You'll get payment.rest_due when it falls due.";
        }
        else if (order.Instalment == PaymentInstalment.Rest && order.Status == PaymentOrderStatus.Paid)
        {
            guidance = "The rest is paid, so the order is now paid in full. Thank the customer.";
        }

        PaymentConfirmedPayload payload = new(
            order.Id,
            order.Reference,
            word,
            AttentionCode(order),
            order.AttentionReason,
            via.ToString().ToLowerInvariant(),
            order.AgentId,
            conversation?.ConversationKey,
            order.ConnectionId,
            conversation?.Platform.ToString().ToLowerInvariant(),
            order.CustomerSender,
            FirstName(order.CustomerName) ?? FirstName(conversation?.ContactName),
            order.Currency,
            CheckoutService.FromMinor(order.TotalMinor),
            CheckoutService.FromMinor(order.PaidMinor ?? 0),
            order.PaidAt,
            order.Lines.Select(l => new PaymentEventLine(l.Name, l.VariantName, l.Quantity, CheckoutService.FromMinor(l.UnitPriceMinor))).ToList(),
            windowCloses,
            guidance,
            order.Instalment.ToString().ToLowerInvariant(),
            order.AgreedTotalMinor is { } agreed ? CheckoutService.FromMinor(agreed) : null,
            order.Status == PaymentOrderStatus.Paid ? CheckoutService.FromMinor(order.RemainingMinor) : 0,
            order.Instalment == PaymentInstalment.Deposit ? order.RestDueAt : null,
            order.Instalment == PaymentInstalment.Deposit ? Instalments.RestDueWords(order) : null,
            restCheckoutUrl,
            order.Instalment == PaymentInstalment.Rest ? order.ParentOrderId : null);

        // The workspace is Omni's tenant, as on messages.persisted (ownerUserId).
        return new PaymentEventMessage(EventId(order.Id, Confirmed), Confirmed, SchemaVersion, now,
            order.WorkspaceId, order.WorkspaceId, correlationId, payload);
    }

    /// <summary>
    /// The <c>payment.rest_due</c> message for a deposit whose rest has fallen due, with the rest order to pay it.
    /// Its event id is the rest order's, so a rest made again after the last ran out is a new event.
    /// </summary>
    public static PaymentRestDueMessage RestDueMessage(PaymentOrder deposit, PaymentOrder rest, string? checkoutUrl, PaymentConversation? conversation, DateTime now, string correlationId)
    {
        DateTime? windowCloses = WindowCloses(conversation);
        bool windowOpen = windowCloses > now;
        string money = $"{rest.Currency} {CheckoutService.FromMinor(rest.TotalMinor):N2}";
        string guidance = (windowOpen
                ? $"The rest of this customer's order, {money}, is due. Send them checkout_url to pay it."
                : $"The rest of this customer's order, {money}, is due. The chat's reply window has closed, so reach them with the rest-due template message and checkout_url.")
            + " Don't cancel anything if they don't pay: the business decides.";
        PaymentRestDuePayload payload = new(
            rest.Id,
            deposit.Id,
            rest.Reference,
            deposit.AgentId,
            conversation?.ConversationKey,
            deposit.ConnectionId,
            conversation?.Platform.ToString().ToLowerInvariant(),
            deposit.CustomerSender,
            FirstName(deposit.CustomerName) ?? FirstName(conversation?.ContactName),
            rest.Currency,
            CheckoutService.FromMinor(deposit.AgreedTotalMinor ?? deposit.TotalMinor + rest.TotalMinor),
            CheckoutService.FromMinor(deposit.PaidMinor ?? deposit.TotalMinor),
            CheckoutService.FromMinor(rest.TotalMinor),
            deposit.RestDueAt,
            deposit.AppointmentAt,
            checkoutUrl,
            rest.ExpiresAt,
            rest.Lines.Select(l => new PaymentEventLine(l.Name, l.VariantName, l.Quantity, CheckoutService.FromMinor(l.UnitPriceMinor))).ToList(),
            windowCloses,
            guidance);
        return new PaymentRestDueMessage(EventId(rest.Id, RestDue), RestDue, SchemaVersion, now, deposit.WorkspaceId, deposit.WorkspaceId, correlationId, payload);
    }

    public static PaymentEventOutbox ToOutbox(PaymentRestDueMessage message, DateTime now) => new()
    {
        Id = message.EventId,
        WorkspaceId = message.WorkspaceId,
        OrderId = message.Payload.OrderId,
        Type = message.Type,
        Key = message.Payload.ConversationKey ?? message.Payload.DepositOrderId.ToString("D"),
        Payload = JsonSerializer.Serialize(message, Json),
        CreatedAt = now,
    };

    /// <summary>The <c>payment.slot_released</c> message for an order whose held slot was let go (or couldn't be).</summary>
    public static PaymentSlotReleasedMessage SlotReleasedMessage(PaymentOrder order, bool cancelled, PaymentConversation? conversation, DateTime now, string correlationId)
    {
        DateTime? windowCloses = WindowCloses(conversation);
        string guidance = cancelled
            ? "This customer's checkout ran out unpaid, so their booking was cancelled and the time is free again. "
              + (windowCloses > now
                  ? "Let them know, and if they still want it, check availability, book again with create_appointment and send a new cart."
                  : "The chat's reply window has closed, so don't message them about it unless they write again.")
            : "This customer's checkout ran out unpaid. Their booking couldn't be cancelled automatically, so the business will deal with it. Don't tell the customer it was cancelled.";
        PaymentSlotReleasedPayload payload = new(
            order.Id,
            order.Reference,
            order.AgentId,
            conversation?.ConversationKey,
            order.ConnectionId,
            conversation?.Platform.ToString().ToLowerInvariant(),
            order.CustomerSender,
            FirstName(order.CustomerName) ?? FirstName(conversation?.ContactName),
            order.AppointmentId!.Value,
            order.AppointmentAt,
            order.ExpiresAt,
            cancelled,
            order.Lines.Select(l => new PaymentEventLine(l.Name, l.VariantName, l.Quantity, CheckoutService.FromMinor(l.UnitPriceMinor))).ToList(),
            windowCloses,
            guidance);
        return new PaymentSlotReleasedMessage(EventId(order.Id, SlotReleased), SlotReleased, SchemaVersion, now, order.WorkspaceId, order.WorkspaceId, correlationId, payload);
    }

    public static PaymentEventOutbox ToOutbox(PaymentSlotReleasedMessage message, DateTime now) => new()
    {
        Id = message.EventId,
        WorkspaceId = message.WorkspaceId,
        OrderId = message.Payload.OrderId,
        Type = message.Type,
        Key = message.Payload.ConversationKey ?? message.Payload.OrderId.ToString("D"),
        Payload = JsonSerializer.Serialize(message, Json),
        CreatedAt = now,
    };

    private static DateTime? WindowCloses(PaymentConversation? conversation) =>
        conversation?.LastCustomerMessageAt is { } last ? last + Conversations.ReplyWindow.For(conversation.Platform) : null;

    /// <summary>The outbox row that carries <paramref name="message"/> to the topic.</summary>
    public static PaymentEventOutbox ToOutbox(PaymentEventMessage message, DateTime now) => new()
    {
        Id = message.EventId,
        WorkspaceId = message.WorkspaceId,
        OrderId = message.Payload.OrderId,
        Type = message.Type,
        Key = message.Payload.ConversationKey ?? message.Payload.OrderId.ToString("D"),
        Payload = JsonSerializer.Serialize(message, Json),
        CreatedAt = now,
    };

    // "Ada Obi" -> "Ada". Anything that isn't a plausible name (a phone number, an email) is left out.
    private static string? FirstName(string? name)
    {
        string? first = name?.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return first is { Length: > 0 and <= 64 } && first.Any(char.IsLetter) && !first.Contains('@') ? first : null;
    }
}
