using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Parrot.Application.Payments;
using Parrot.Domain.Entities;
using Parrot.Domain.Enums;
using Parrot.Domain.Exceptions;
using Test.Parrot.Api.Tests.Services.Teams;
using FakeCalendarEventRepository = Test.Parrot.Api.Tests.Services.Tools.FakeCalendarEventRepository;
using Test.Parrot.Api.Tests.Services.Workspaces;

namespace Test.Parrot.Api.Tests.Services.Payments;

// Holding a booked slot for a checkout (designer, 20 December 2026): a checkout with a booking create_appointment made
// closes when the workspace's booking hold ends, counted from when the booking first came with the cart; run out unpaid,
// its booking is cancelled so the time is free again, and payment.slot_released tells the agent.
public sealed class BookingSlotHoldTests
{
    private const string Ws = "ws-1";
    private const string Sender = "2348012345678";
    private const string Secret = "client-secret-from-accelerate";

    private readonly FakePaymentOrderRepository _orders = new();
    private readonly FakePaymentProvider _provider = new();
    private readonly FakePriceCatalog _catalog = new();
    private readonly FakeStockClient _stock = new();
    private readonly FakeConnectionDirectory _connections = new();
    private readonly FakeWorkspaceRepository _workspaces = new();
    private readonly FakeNotifier _notifier = new();
    private readonly FakeCalendarEventRepository _calendar = new();
    private readonly FakeWorkspacePaymentSettingsRepository _settings = new();
    private readonly FakeBookingSlots _slots = new();
    private readonly TestClock _clock = new();
    private readonly Guid _whatsApp;
    private readonly WorkspacePaymentSettingsService _rules;
    private readonly CheckoutService _checkouts;
    private readonly PaymentConfirmationService _payments;
    private readonly Guid _braids;

    public BookingSlotHoldTests()
    {
        _workspaces.Seed(Ws, "owner", name: "Ada's Studio");
        _whatsApp = _connections.Add(Ws, MessagingPlatform.WhatsApp);
        PaymentSettings settings = new()
        {
            CallbackUrl = "https://app.example/paid", MaxLinkAmount = 1_000_000m, CheckoutMinutes = 30, LinkMinutes = 15,
            Accelerate = new AccelerateSettings { ClientSecret = Secret },
        };
        CheckoutLinks links = CheckoutServiceTests.Links(settings, "a-secret-long-enough-for-hmac-sha256-signing!!");
        _rules = new WorkspacePaymentSettingsService(_settings, Options.Create(settings), _clock);
        _checkouts = new CheckoutService(_orders, _provider, _catalog, _stock, _connections, _workspaces, new FakeFlags(),
            _rules, links, Options.Create(settings), _clock, NullLogger<CheckoutService>.Instance, calendar: _calendar);
        _payments = new PaymentConfirmationService(_orders, _stock, _notifier, _provider, links, Options.Create(settings), _clock,
            NullLogger<PaymentConfirmationService>.Instance, slots: _slots);
        _braids = _catalog.Product("Box braids", 20000m);
        _catalog.Terms(_braids, ["full"]);
        _settings.Set(Ws, checkoutMinutes: 60, bookingHoldMinutes: 15);
    }

    private DateTime Now => _clock.Now.UtcDateTime;

    private Guid Booking(string sender = Sender)
    {
        DateTime at = Now.AddDays(2);
        CalendarEvent booked = new()
        {
            Id = Guid.NewGuid(), WorkspaceId = Ws, ChannelConnectionId = _whatsApp, CustomerSender = sender, Title = "Box braids", StartsAt = at,
            EndsAt = at.AddHours(3), TimeZone = "Africa/Lagos", ProductId = _braids,
        };
        _calendar.Events.Add(booked);
        return booked.Id;
    }

    private CreateCheckoutRequest Cart(Guid? booking, string sender = Sender) =>
        new("agt_1", _whatsApp, sender, [new CheckoutItem(_braids, null, 1)], "key-" + Guid.NewGuid().ToString("N"), CustomerName: "Kemi",
            AppointmentId: booking);

    private static string Token(CheckoutResult cart) => cart.CheckoutUrl[(cart.CheckoutUrl.LastIndexOf('/') + 1)..];

    private static string Sign(string eventId) =>
        Convert.ToHexString(HMACSHA512.HashData(Encoding.UTF8.GetBytes(Secret), Encoding.UTF8.GetBytes(eventId))).ToLowerInvariant();

    private static JsonElement Payload(PaymentEventOutbox row) => JsonDocument.Parse(row.Payload).RootElement.GetProperty("payload");

    // ---- The setting ------------------------------------------------------------------------

    [Fact]
    public async Task The_hold_defaults_to_the_checkout_up_to_two_hours_and_can_never_outlast_it()
    {
        _settings.Rows.Clear();
        Assert.Equal(30, (await _rules.GetAsync(Ws, default)).BookingHoldMinutes);
        _settings.Set(Ws, checkoutMinutes: 1440);
        Assert.Equal(120, (await _rules.GetAsync(Ws, default)).BookingHoldMinutes);
        Assert.Equal((5, 120), ((await _rules.GetAsync(Ws, default)).Limits.MinBookingHoldMinutes, (await _rules.GetAsync(Ws, default)).Limits.MaxBookingHoldMinutes));

        PaymentSettingsResponse saved = await _rules.UpdateAsync(Ws, "owner",
            new UpdatePaymentSettingsRequest(60, CheckoutHoldMode.AtPay, 15, PriceChangeRule.ConfirmNewPrice, BookingHoldMinutes: 20), default);
        Assert.Equal(20, saved.BookingHoldMinutes);
        Assert.Equal(20, _settings.Rows[Ws].BookingHoldMinutes);

        ValidationException longer = await Assert.ThrowsAsync<ValidationException>(() => _rules.UpdateAsync(Ws, "owner",
            new UpdatePaymentSettingsRequest(30, CheckoutHoldMode.AtPay, 15, PriceChangeRule.ConfirmNewPrice, BookingHoldMinutes: 45), default));
        Assert.Contains(longer.Errors, e => e.Contains("can't be longer than checkoutMinutes"));
        await Assert.ThrowsAsync<ValidationException>(() => _rules.UpdateAsync(Ws, "owner",
            new UpdatePaymentSettingsRequest(300, CheckoutHoldMode.AtPay, 15, PriceChangeRule.ConfirmNewPrice, BookingHoldMinutes: 180), default));
    }

    // ---- The clock ----------------------------------------------------------------------------

    [Fact]
    public async Task A_checkout_for_a_booking_closes_when_its_slot_hold_ends_and_a_change_never_moves_it_on()
    {
        Guid booking = Booking();

        CheckoutResult cart = await _checkouts.CreateAsync(Ws, Cart(booking), default);

        DateTime held = Now.AddMinutes(15);
        Assert.Equal((DateTime?)held, cart.ExpiresAt);
        Assert.Equal((DateTime?)held, cart.SlotHeldUntil);
        Assert.Contains("held until slot_held_until", cart.Guidance);
        PaymentOrder order = Assert.Single(_orders.Orders);
        Assert.Equal(((DateTime?)held, (DateTime?)held), (order.SlotHeldUntil, order.ExpiresAt));
        CheckoutView page = await _checkouts.GetAsync(Token(cart), default);
        Assert.Equal(((DateTime?)held, (DateTime?)held), (page.SlotHeldUntil, page.ExpiresAt));

        // Ten minutes on, the agent adds another: the link's own time would start again, but the slot's doesn't.
        _clock.Advance(TimeSpan.FromMinutes(10));
        CheckoutResult changed = await _checkouts.CreateAsync(Ws, Cart(null) with { Items = [new CheckoutItem(_braids, null, 2)] }, default);
        Assert.Equal(((DateTime?)held, (DateTime?)held), (changed.ExpiresAt, changed.SlotHeldUntil));
        Assert.DoesNotContain("Its time started again", changed.Guidance);
    }

    [Fact]
    public async Task Without_a_booking_create_appointment_made_nothing_is_held()
    {
        CheckoutResult plain = await _checkouts.CreateAsync(Ws, Cart(null), default);
        Assert.Equal((DateTime?)Now.AddMinutes(60), plain.ExpiresAt);
        Assert.Null(plain.SlotHeldUntil);

        // Booked another way (a scheduling link): only its time is known, so nothing is held or let go.
        CheckoutResult linked = await _checkouts.CreateAsync(Ws, Cart(null, "2348022222222") with { AppointmentAt = Now.AddDays(3) }, default);
        Assert.Null(linked.SlotHeldUntil);
        Assert.Null(_orders.Orders.Single(o => o.Id == linked.OrderId).SlotHeldUntil);
    }

    // ---- Letting it go ----------------------------------------------------------------------

    [Fact]
    public async Task Run_out_unpaid_its_booking_is_cancelled_once_and_the_agent_is_told()
    {
        Guid booking = Booking();
        CheckoutResult cart = await _checkouts.CreateAsync(Ws, Cart(booking), default);

        Assert.Equal(0, await _payments.ReleaseSlotsAsync(default)); // Still open: nothing to let go.
        _clock.Advance(TimeSpan.FromMinutes(16));
        await _payments.ExpireDueAsync(default);
        Assert.Equal(1, await _payments.ReleaseSlotsAsync(default));
        Assert.Equal(0, await _payments.ReleaseSlotsAsync(default));

        Assert.Equal([booking], _slots.Released);
        PaymentOrder order = _orders.Get(cart.OrderId);
        Assert.Equal((DateTime?)Now, order.SlotReleasedAt);
        PaymentEventOutbox released = Assert.Single(_orders.Events, e => e.Type == PaymentEvents.SlotReleased);
        JsonElement payload = Payload(released);
        Assert.Equal(booking, payload.GetProperty("appointment_id").GetGuid());
        Assert.True(payload.GetProperty("booking_cancelled").GetBoolean());
        Assert.Contains("booking was cancelled", payload.GetProperty("guidance").GetString());
        Assert.Equal(Sender, payload.GetProperty("customer_ref").GetString());
    }

    [Fact]
    public async Task A_booking_another_order_still_wants_is_kept()
    {
        Guid booking = Booking();
        CheckoutResult first = await _checkouts.CreateAsync(Ws, Cart(booking), default);
        _clock.Advance(TimeSpan.FromMinutes(16));
        await _payments.ExpireDueAsync(default);

        // Before the sweep gets to it, the agent sends a new cart for the same booking.
        CheckoutResult again = await _checkouts.CreateAsync(Ws, Cart(booking), default);
        Assert.Equal(0, await _payments.ReleaseSlotsAsync(default));

        Assert.Empty(_slots.Released);
        Assert.Null(_orders.Get(first.OrderId).SlotHeldUntil);
        Assert.NotNull(_orders.Get(again.OrderId).SlotHeldUntil);
        Assert.DoesNotContain(_orders.Events, e => e.Type == PaymentEvents.SlotReleased);
    }

    [Fact]
    public async Task A_booking_the_calendar_wont_cancel_is_left_for_the_business_and_the_agent_told_so()
    {
        Guid booking = Booking();
        await _checkouts.CreateAsync(Ws, Cart(booking), default);
        _slots.Answer = new SlotRelease(SlotReleaseOutcome.CouldNot, "Reconnect Google Calendar on the Tools page.");
        _clock.Advance(TimeSpan.FromMinutes(16));
        await _payments.ExpireDueAsync(default);

        Assert.Equal(0, await _payments.ReleaseSlotsAsync(default));
        Assert.Equal(0, await _payments.ReleaseSlotsAsync(default));

        Assert.Single(_slots.Released);
        JsonElement payload = Payload(Assert.Single(_orders.Events, e => e.Type == PaymentEvents.SlotReleased));
        Assert.False(payload.GetProperty("booking_cancelled").GetBoolean());
        Assert.Contains("Don't tell the customer it was cancelled", payload.GetProperty("guidance").GetString());
    }

    [Fact]
    public async Task A_payment_after_the_slot_went_says_so_for_the_business()
    {
        Guid booking = Booking();
        CheckoutResult cart = await _checkouts.CreateAsync(Ws, Cart(booking), default);
        await _checkouts.PayAsync(Token(cart), new PayCheckoutRequest(20000m), default);

        // Pressing Pay keeps the slot for as long as the payment link is open.
        Assert.Equal(_orders.Get(cart.OrderId).ExpiresAt, (await _checkouts.GetAsync(Token(cart), default)).SlotHeldUntil);

        _clock.Advance(TimeSpan.FromMinutes(20));
        await _payments.ExpireDueAsync(default);
        await _payments.ReleaseSlotsAsync(default);
        PaymentOrder order = _orders.Get(cart.OrderId);
        AccelerateWebhook paid = new("payment.success", new AccelerateWebhookData("txn-1", order.Reference, "20000.00", "12/23/2026 10:00:00"),
            "Card", order.Reference, Hash: null);
        Assert.Equal(WebhookOutcome.Recorded, await _payments.HandleAsync(paid, Sign(order.Reference), default));

        Assert.Contains("booked slot had been let go", _orders.Get(cart.OrderId).AttentionReason);
    }
}
