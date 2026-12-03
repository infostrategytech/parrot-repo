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
    [property: JsonPropertyName("guidance")] string Guidance);

public sealed record PaymentEventLine(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("variant")] string? Variant,
    [property: JsonPropertyName("quantity")] int Quantity,
    [property: JsonPropertyName("unit_price")] decimal UnitPrice);

/// <summary>Builds the payment.events messages and the outbox rows that carry them.</summary>
public static class PaymentEvents
{
    public const string Confirmed = "payment.confirmed";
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
    public static PaymentEventMessage ConfirmedMessage(
        PaymentOrder order, PaymentConfirmedVia via, PaymentConversation? conversation, DateTime now, string correlationId)
    {
        (string word, string guidance) = PaymentStatusWords.For(order.Status);
        DateTime? windowCloses = conversation?.LastCustomerMessageAt is { } last
            ? last + Conversations.ReplyWindow.For(conversation.Platform)
            : null;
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
            guidance);

        // The workspace is Omni's tenant, as on messages.persisted (ownerUserId).
        return new PaymentEventMessage(EventId(order.Id, Confirmed), Confirmed, SchemaVersion, now,
            order.WorkspaceId, order.WorkspaceId, correlationId, payload);
    }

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
