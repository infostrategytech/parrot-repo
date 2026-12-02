using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Parrot.Application.Payments;
using Parrot.Domain.Entities;
using Parrot.Domain.Enums;

namespace Test.Parrot.Api.Tests.Services.Payments;

// Whichever way a payment is confirmed (Accelerate's webhook, the dashboard's Confirm payment, the customer's
// "I've paid"), one payment.confirmed event is queued with it, for the agent to tell the customer.
public sealed class PaymentEventQueueingTests
{
    private const string Secret = "client-secret-from-accelerate";
    private const string Ws = "ws-1";

    private readonly FakePaymentOrderRepository _orders = new();
    private readonly FakePaymentProvider _provider = new();
    private readonly FakeConversationLookup _conversations = new();
    private readonly CheckoutLinks _links;
    private readonly PaymentConfirmationService _service;

    public PaymentEventQueueingTests()
    {
        PaymentSettings settings = new() { Accelerate = new AccelerateSettings { ClientSecret = Secret } };
        _links = CheckoutServiceTests.Links(settings, "a-secret-long-enough-for-hmac-sha256-signing!!");
        _service = new PaymentConfirmationService(_orders, new FakeStockClient(), new FakeNotifier(), _provider, _links,
            Options.Create(settings), TimeProvider.System, NullLogger<PaymentConfirmationService>.Instance, _conversations);
    }

    private PaymentOrder Order(long total = 800_000)
    {
        PaymentOrder order = new()
        {
            WorkspaceId = Ws,
            AgentId = "agt_test",
            ConnectionId = Guid.NewGuid(),
            CustomerSender = "234801",
            CustomerName = "Ada Obi",
            Reference = "prt_" + Guid.NewGuid().ToString("N"),
            IdempotencyKey = Guid.NewGuid().ToString(),
            Status = PaymentOrderStatus.Pending,
            Currency = "NGN",
            TotalMinor = total,
            Lines = [new PaymentOrderLine(Guid.NewGuid(), null, "Quilted bag", null, 2, 400_000, 800_000)],
            Provider = "accelerate",
            PaymentUrl = "https://pay.example/x",
            ExpiresAt = DateTime.UtcNow.AddMinutes(20),
        };
        _orders.Orders.Add(order);
        return order;
    }

    private static AccelerateWebhook Paid(string reference, string amount = "8000.00") =>
        new("payment.success", new AccelerateWebhookData("txn-1", reference, amount, "11/16/2026 10:00:00"), "Card", reference, Hash: null);

    private static string Sign(string eventId) =>
        Convert.ToHexString(HMACSHA512.HashData(Encoding.UTF8.GetBytes(Secret), Encoding.UTF8.GetBytes(eventId))).ToLowerInvariant();

    private static JsonElement Payload(PaymentEventOutbox row) => JsonDocument.Parse(row.Payload).RootElement.GetProperty("payload").Clone();

    [Fact]
    public async Task A_webhook_payment_queues_one_event_keyed_by_the_conversation()
    {
        PaymentOrder order = Order();
        _conversations.Answer = new PaymentConversation("whatsapp:234801:234900", MessagingPlatform.WhatsApp, DateTime.UtcNow.AddMinutes(-5), null);

        Assert.Equal(WebhookOutcome.Recorded, await _service.HandleAsync(Paid(order.Reference), Sign(order.Reference), default));

        PaymentEventOutbox row = Assert.Single(_orders.Events);
        Assert.Equal(PaymentEvents.EventId(order.Id, PaymentEvents.Confirmed), row.Id);
        Assert.Equal("whatsapp:234801:234900", row.Key);
        JsonElement payload = Payload(row);
        Assert.Equal("paid", payload.GetProperty("status").GetString());
        Assert.Equal("webhook", payload.GetProperty("confirmed_via").GetString());
        Assert.Equal("whatsapp:234801:234900", payload.GetProperty("conversation_key").GetString());
        Assert.Equal("Ada", payload.GetProperty("customer_first_name").GetString());
        Assert.Equal(8000m, payload.GetProperty("paid").GetDecimal());
        Assert.Equal((Ws, order.ConnectionId, "234801"), Assert.Single(_conversations.Asked));
    }

    [Fact]
    public async Task The_same_webhook_twice_queues_one_event()
    {
        PaymentOrder order = Order();

        await _service.HandleAsync(Paid(order.Reference), Sign(order.Reference), default);
        Assert.Equal(WebhookOutcome.Duplicate, await _service.HandleAsync(Paid(order.Reference), Sign(order.Reference), default));

        Assert.Single(_orders.Events);
    }

    [Fact]
    public async Task Confirm_payment_in_the_dashboard_queues_the_event_as_dashboard()
    {
        PaymentOrder order = Order();
        _provider.Checks[order.Reference] = new PaymentCheck(true, 800_000, "pay-1", "Successful");

        Assert.True((await _service.ConfirmAsync(Ws, order.Id, "user-1", default)).Paid);

        Assert.Equal("dashboard", Payload(Assert.Single(_orders.Events)).GetProperty("confirmed_via").GetString());
    }

    [Fact]
    public async Task Ive_paid_on_the_checkout_queues_the_event_as_checkout()
    {
        PaymentOrder order = Order();
        _provider.Checks[order.Reference] = new PaymentCheck(true, 800_000, "pay-1", "Successful");

        string url = _links.For(order);
        Assert.True((await _service.CheckFromCheckoutAsync(url[(url.LastIndexOf('/') + 1)..], default)).Paid);

        Assert.Equal("checkout", Payload(Assert.Single(_orders.Events)).GetProperty("confirmed_via").GetString());
    }

    [Fact]
    public async Task A_payment_that_isnt_confirmed_queues_nothing()
    {
        PaymentOrder order = Order();
        _provider.Checks[order.Reference] = new PaymentCheck(false, null, null, "Pending");

        Assert.False((await _service.ConfirmAsync(Ws, order.Id, "user-1", default)).Paid);

        Assert.Empty(_orders.Events);
    }

    [Fact]
    public async Task The_wrong_amount_goes_as_needing_attention_with_its_code()
    {
        PaymentOrder order = Order();

        await _service.HandleAsync(Paid(order.Reference, amount: "5000.00"), Sign(order.Reference), default);

        JsonElement payload = Payload(Assert.Single(_orders.Events));
        Assert.Equal("paid_needs_attention", payload.GetProperty("status").GetString());
        Assert.Equal("amount_mismatch", payload.GetProperty("attention_code").GetString());
    }

    [Fact]
    public async Task A_failed_conversation_lookup_never_stops_the_payment_or_its_event()
    {
        PaymentOrder order = Order();
        _conversations.Fail = true;

        Assert.Equal(WebhookOutcome.Recorded, await _service.HandleAsync(Paid(order.Reference), Sign(order.Reference), default));

        PaymentEventOutbox row = Assert.Single(_orders.Events);
        Assert.Equal(order.Id.ToString("D"), row.Key);
        Assert.Equal(JsonValueKind.Null, Payload(row).GetProperty("conversation_key").ValueKind);
    }

    private sealed class FakeConversationLookup : IPaymentConversationLookup
    {
        public PaymentConversation? Answer { get; set; }

        public bool Fail { get; set; }

        public List<(string, Guid, string)> Asked { get; } = [];

        public Task<PaymentConversation?> FindAsync(string workspaceId, Guid connectionId, string sender, CancellationToken ct)
        {
            Asked.Add((workspaceId, connectionId, sender));
            return Fail ? throw new InvalidOperationException("mongo down") : Task.FromResult(Answer);
        }
    }
}
