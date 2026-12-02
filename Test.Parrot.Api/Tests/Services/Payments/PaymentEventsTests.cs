using System.Text.Json;
using Parrot.Application.Payments;
using Parrot.Domain.Entities;
using Parrot.Domain.Enums;

namespace Test.Parrot.Api.Tests.Services.Payments;

public class PaymentEventsTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 14, 6, 7, DateTimeKind.Utc);

    private static PaymentOrder Order(PaymentOrderStatus status = PaymentOrderStatus.Paid, string? attention = null) => new()
    {
        WorkspaceId = "ws-1",
        AgentId = "agt_sales_01",
        ConnectionId = Guid.Parse("3d8a6f2e-91c4-4b7d-a5e0-7c2f9b1d6e48"),
        CustomerSender = "2348031234567",
        CustomerName = "Ada Obi",
        Reference = "prt_9e4b1c7a2f6d48e0b3a5c9d1e7f20a64",
        IdempotencyKey = "k1",
        Currency = "NGN",
        Provider = "accelerate",
        Status = status,
        AttentionReason = attention,
        TotalMinor = 1_500_000,
        PaidMinor = 1_500_000,
        PaidAt = Now,
        Lines = [new PaymentOrderLine(Guid.NewGuid(), Guid.NewGuid(), "Ankara Shirt", "Large", 2, 750_000, 1_500_000)],
    };

    private static readonly PaymentConversation Conversation =
        new("whatsapp:2348031234567:2348090001111", MessagingPlatform.WhatsApp, Now.AddMinutes(-8), "Ada");

    [Theory]
    [InlineData(PaymentOrderStatus.Paid, null, null)]
    [InlineData(PaymentOrderStatus.Paid, "Paid after the link's time ran out.", "late")]
    [InlineData(PaymentOrderStatus.PaidOutOfStock, "Out of stock by then: 1 x Sandals. Refund or arrange it with the customer.", "out_of_stock")]
    [InlineData(PaymentOrderStatus.NeedsAttention, "The customer paid NGN 120.00, but the order is NGN 150.00.", "amount_mismatch")]
    public void The_attention_code_follows_the_orders_state(PaymentOrderStatus status, string? reason, string? code) =>
        Assert.Equal(code, PaymentEvents.AttentionCode(Order(status, reason)));

    [Fact]
    public void The_event_id_is_the_same_on_every_retry_and_differs_by_order_and_type()
    {
        Guid order = Guid.NewGuid();
        Assert.Equal(PaymentEvents.EventId(order, PaymentEvents.Confirmed), PaymentEvents.EventId(order, PaymentEvents.Confirmed));
        Assert.NotEqual(PaymentEvents.EventId(order, PaymentEvents.Confirmed), PaymentEvents.EventId(Guid.NewGuid(), PaymentEvents.Confirmed));
        Assert.NotEqual(PaymentEvents.EventId(order, PaymentEvents.Confirmed), PaymentEvents.EventId(order, "payment.expired"));
    }

    [Fact]
    public void The_outbox_row_carries_the_message_in_snake_case_keyed_by_conversation()
    {
        PaymentOrder order = Order();
        PaymentEventOutbox row = PaymentEvents.ToOutbox(
            PaymentEvents.ConfirmedMessage(order, PaymentConfirmedVia.Dashboard, Conversation, Now, "trace-1"), Now);

        Assert.Equal(PaymentEvents.EventId(order.Id, PaymentEvents.Confirmed), row.Id);
        Assert.Equal(Conversation.ConversationKey, row.Key);
        Assert.Equal("payment.confirmed", row.Type);

        using JsonDocument json = JsonDocument.Parse(row.Payload);
        JsonElement root = json.RootElement;
        Assert.Equal(row.Id, root.GetProperty("event_id").GetGuid());
        Assert.Equal(1, root.GetProperty("schema_version").GetInt32());
        Assert.Equal("ws-1", root.GetProperty("tenant_id").GetString());
        Assert.Equal("ws-1", root.GetProperty("workspace_id").GetString());
        Assert.Equal("trace-1", root.GetProperty("correlation_id").GetString());

        JsonElement payload = root.GetProperty("payload");
        Assert.Equal(order.Id, payload.GetProperty("order_id").GetGuid());
        Assert.Equal("paid", payload.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, payload.GetProperty("attention_code").ValueKind);
        Assert.Equal("dashboard", payload.GetProperty("confirmed_via").GetString());
        Assert.Equal("agt_sales_01", payload.GetProperty("agent_id").GetString());
        Assert.Equal("whatsapp", payload.GetProperty("platform").GetString());
        Assert.Equal("2348031234567", payload.GetProperty("customer_ref").GetString());
        Assert.Equal("Ada", payload.GetProperty("customer_first_name").GetString());
        Assert.Equal(15000m, payload.GetProperty("total").GetDecimal());
        Assert.Equal(15000m, payload.GetProperty("paid").GetDecimal());
        Assert.Equal(Now.AddMinutes(-8).AddHours(24), payload.GetProperty("reply_window_closes_at").GetDateTime());

        JsonElement line = Assert.Single(payload.GetProperty("lines").EnumerateArray());
        Assert.Equal("Ankara Shirt", line.GetProperty("name").GetString());
        Assert.Equal("Large", line.GetProperty("variant").GetString());
        Assert.Equal(2, line.GetProperty("quantity").GetInt32());
        Assert.Equal(7500m, line.GetProperty("unit_price").GetDecimal());

        Assert.StartsWith("The payment arrived.", payload.GetProperty("guidance").GetString());
    }

    [Fact]
    public void TikToks_reply_window_is_48_hours()
    {
        PaymentConversation tiktok = Conversation with { Platform = MessagingPlatform.TikTok };
        PaymentEventMessage message = PaymentEvents.ConfirmedMessage(Order(), PaymentConfirmedVia.Webhook, tiktok, Now, "t");
        Assert.Equal(tiktok.LastCustomerMessageAt!.Value.AddHours(48), message.Payload.ReplyWindowClosesAt);
    }

    [Fact]
    public void Without_a_stored_conversation_the_order_id_is_the_key_and_the_window_is_unknown()
    {
        PaymentOrder order = Order();
        order.CustomerName = null;
        PaymentEventMessage message = PaymentEvents.ConfirmedMessage(order, PaymentConfirmedVia.Webhook, null, Now, "t");
        PaymentEventOutbox row = PaymentEvents.ToOutbox(message, Now);

        Assert.Null(message.Payload.ConversationKey);
        Assert.Null(message.Payload.Platform);
        Assert.Null(message.Payload.ReplyWindowClosesAt);
        Assert.Null(message.Payload.CustomerFirstName);
        Assert.Equal(order.Id.ToString("D"), row.Key);
    }

    [Theory]
    [InlineData("Ada Obi", "Ada")]
    [InlineData("  Tunde  ", "Tunde")]
    [InlineData("08031234567", null)]
    [InlineData("ada@example.com", null)]
    [InlineData("", null)]
    public void Only_a_plausible_first_name_is_sent(string name, string? expected)
    {
        PaymentOrder order = Order();
        order.CustomerName = name;
        Assert.Equal(expected, PaymentEvents.ConfirmedMessage(order, PaymentConfirmedVia.Webhook, null, Now, "t").Payload.CustomerFirstName);
    }

    [Fact]
    public void The_business_only_reason_travels_but_the_code_is_what_the_agent_reads()
    {
        PaymentOrder order = Order(PaymentOrderStatus.PaidOutOfStock, "Out of stock by then: 1 x Sandals. Refund or arrange it with the customer.");
        PaymentEventMessage message = PaymentEvents.ConfirmedMessage(order, PaymentConfirmedVia.Webhook, Conversation, Now, "t");

        Assert.Equal("paid_needs_attention", message.Payload.Status);
        Assert.Equal("out_of_stock", message.Payload.AttentionCode);
        Assert.DoesNotContain("refund", message.Payload.Guidance.Replace("Don't promise a refund", ""), StringComparison.OrdinalIgnoreCase);
    }
}
