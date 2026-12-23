using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Parrot.Application.Payments;
using Parrot.Domain.Entities;
using Parrot.Domain.Enums;
using Test.Parrot.Api.Tests.Services.Teams;
using FakeCalendarEventRepository = Test.Parrot.Api.Tests.Services.Tools.FakeCalendarEventRepository;
using Test.Parrot.Api.Tests.Services.Workspaces;

namespace Test.Parrot.Api.Tests.Services.Payments;

// Paying in parts, from the business's payment rules: the agent only says full or deposit (the customer's choice),
// the deposit comes from the catalog's terms, a paid deposit counts as paid and gets its rest at once, the rest is its
// own order that's never priced again, and the customer is asked for it when it falls due.
public sealed class PartPaymentTests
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
    private readonly TestClock _clock = new();
    private readonly Guid _whatsApp;
    private readonly CheckoutService _checkouts;
    private readonly PaymentConfirmationService _payments;

    public PartPaymentTests()
    {
        _workspaces.Seed(Ws, "owner", name: "Ada's Studio");
        _whatsApp = _connections.Add(Ws, MessagingPlatform.WhatsApp);
        PaymentSettings settings = new()
        {
            CallbackUrl = "https://app.example/paid", MaxLinkAmount = 1_000_000m, CheckoutMinutes = 30, LinkMinutes = 15,
            Accelerate = new AccelerateSettings { ClientSecret = Secret },
        };
        CheckoutLinks links = CheckoutServiceTests.Links(settings, "a-secret-long-enough-for-hmac-sha256-signing!!");
        WorkspacePaymentSettingsService rules = new(new FakeWorkspacePaymentSettingsRepository(), Options.Create(settings), _clock);
        _checkouts = new CheckoutService(_orders, _provider, _catalog, _stock, _connections, _workspaces, new FakeFlags(),
            rules, links, Options.Create(settings), _clock, NullLogger<CheckoutService>.Instance, calendar: _calendar);
        _payments = new PaymentConfirmationService(_orders, _stock, _notifier, _provider, links, Options.Create(settings), _clock,
            NullLogger<PaymentConfirmationService>.Instance);
    }

    private DateTime Now => _clock.Now.UtcDateTime;

    private CreateCheckoutRequest Cart(string? payment, params CheckoutItem[] items) =>
        new("agt_1", _whatsApp, Sender, items, "key-" + Guid.NewGuid().ToString("N"), CustomerName: "Kemi", Payment: payment);

    /// <summary>A service at 20,000 that takes full or a 25% deposit (5,000), the rest on the day.</summary>
    private Guid Braids(params string[] options)
    {
        Guid id = _catalog.Product("Box braids", 20000m);
        _catalog.Terms(id, options.Length == 0 ? ["full", "deposit"] : options, deposit: 5000m, restDaysBefore: 0);
        return id;
    }

    private static string Token(CheckoutResult cart) => cart.CheckoutUrl[(cart.CheckoutUrl.LastIndexOf('/') + 1)..];

    private static string Sign(string eventId) =>
        Convert.ToHexString(HMACSHA512.HashData(Encoding.UTF8.GetBytes(Secret), Encoding.UTF8.GetBytes(eventId))).ToLowerInvariant();

    /// <summary>The customer presses Pay on the link, then Accelerate's signed webhook says they paid <paramref name="naira"/>.</summary>
    private async Task<PaymentOrder> PayAsync(string token, decimal naira)
    {
        CheckoutView view = await _checkouts.GetAsync(token, default);
        await _checkouts.PayAsync(token, new PayCheckoutRequest(view.Total), default);
        PaymentOrder order = _orders.Orders.Single(o => o.LinkCode == token);
        AccelerateWebhook paid = new("payment.success", new AccelerateWebhookData("txn-" + order.Reference[^6..], order.Reference, naira.ToString("0.00"), "12/23/2026 10:00:00"),
            "Card", order.Reference, Hash: null);
        Assert.Equal(WebhookOutcome.Recorded, await _payments.HandleAsync(paid, Sign(order.Reference), default));
        return _orders.Get(order.Id);
    }

    private static JsonElement Payload(PaymentEventOutbox row) => JsonDocument.Parse(row.Payload).RootElement.GetProperty("payload");

    // ---- The agent: choosing how to pay ----------------------------------------------------

    [Fact]
    public async Task A_deposit_checkout_charges_the_business_deposit_and_says_what_is_left()
    {
        Guid braids = Braids();

        CheckoutResult cart = await _checkouts.CreateAsync(Ws, Cart("deposit", new CheckoutItem(braids, null, 1)), default);

        Assert.Equal(5000m, cart.Total);
        Assert.Equal(new CheckoutPart("deposit", 5000m, 20000m, 0m, 15000m, null, "on the day"), cart.Payment);
        Assert.Contains("deposit of NGN 5,000.00 now", cart.Guidance);
        PaymentOrder order = Assert.Single(_orders.Orders);
        Assert.Equal((PaymentInstalment.Deposit, 500_000L, 500_000L, (long?)2_000_000L, (int?)0), (order.Instalment, order.TotalMinor, order.QuotedTotalMinor, order.AgreedTotalMinor, order.RestDaysBefore));
        Assert.Equal((long?)500_000, Assert.Single(order.Lines).DepositUnitMinor);

        // The customer's page says the same, and Pay charges the deposit only.
        CheckoutView view = await _checkouts.GetAsync(Token(cart), default);
        Assert.Equal((5000m, "deposit", 20000m, 15000m), (view.Total, view.Payment!.Part, view.Payment.OrderTotal, view.Payment.Remaining));
        await _checkouts.PayAsync(Token(cart), new PayCheckoutRequest(5000m), default);
        (string _, long amount, string description) = Assert.Single(_provider.Calls);
        Assert.Equal(500_000L, amount);
        Assert.Equal("Ada's Studio: deposit for 1 x Box braids", description);
    }

    [Fact]
    public async Task With_a_choice_to_make_the_agent_must_say_which_the_customer_chose()
    {
        Guid braids = Braids();

        CheckoutRefusedException refused = await Assert.ThrowsAsync<CheckoutRefusedException>(() => _checkouts.CreateAsync(Ws, Cart(null, new CheckoutItem(braids, null, 1)), default));
        Assert.Contains("in full or with a deposit", refused.Message);
        Assert.Contains("Ask them which they want", refused.Message);
        Assert.Empty(_orders.Orders);

        CheckoutResult full = await _checkouts.CreateAsync(Ws, Cart("full", new CheckoutItem(braids, null, 1)), default);
        Assert.Equal(20000m, full.Total);
        Assert.Null(full.Payment);
        Assert.Equal((PaymentInstalment.Full, (long?)null), (_orders.Orders.Single().Instalment, _orders.Orders.Single().AgreedTotalMinor));
    }

    [Fact]
    public async Task A_payment_the_items_do_not_allow_is_refused_with_what_to_do()
    {
        Guid bag = _catalog.Product("Quilted bag", 4000m);
        Guid wig = _catalog.Product("Wig styling", 8000m);
        _catalog.Terms(wig, ["deposit"], deposit: 2400m, restDaysBefore: 1);
        Guid haircut = _catalog.Product("Haircut", 5000m);
        _catalog.Terms(haircut, ["later"]);

        Assert.Contains("None of these items takes a deposit",
            (await Assert.ThrowsAsync<CheckoutRefusedException>(() => _checkouts.CreateAsync(Ws, Cart("deposit", new CheckoutItem(bag, null, 1)), default))).Message);
        Assert.Contains("Wig styling can only be paid with a deposit",
            (await Assert.ThrowsAsync<CheckoutRefusedException>(() => _checkouts.CreateAsync(Ws, Cart("full", new CheckoutItem(wig, null, 1)), default))).Message);
        Assert.Contains("Haircut is paid on the day",
            (await Assert.ThrowsAsync<CheckoutRefusedException>(() => _checkouts.CreateAsync(Ws, Cart(null, new CheckoutItem(haircut, null, 1)), default))).Message);
        Assert.Contains("\"full\" or \"deposit\"",
            (await Assert.ThrowsAsync<CheckoutRefusedException>(() => _checkouts.CreateAsync(Ws, Cart("half", new CheckoutItem(bag, null, 1)), default))).Message);

        // With only one option there's nothing to ask: a deposit-only service is a deposit without being told.
        CheckoutResult cart = await _checkouts.CreateAsync(Ws, Cart(null, new CheckoutItem(wig, null, 1)), default);
        Assert.Equal((2400m, "deposit"), (cart.Total, cart.Payment!.Part));
    }

    [Fact]
    public async Task In_a_deposit_cart_what_has_no_deposit_is_paid_in_full_and_options_keep_their_own_deposit()
    {
        Guid bag = _catalog.Product("Quilted bag", 4000m, left: 5);
        (Guid wig, Guid[] lengths) = _catalog.WithOptions("Wig styling", ("Short", 8000m, true, null), ("Long", 15000m, true, null));
        _catalog.Terms(wig, ["deposit"], deposit: 2400m, restDaysBefore: 1, variantDeposits: new() { [lengths[0]] = 2400m, [lengths[1]] = 4500m });

        CheckoutResult cart = await _checkouts.CreateAsync(Ws, Cart("deposit", new CheckoutItem(bag, null, 2), new CheckoutItem(wig, lengths[1], 1)), default);

        // 2 bags in full (8,000) and the long wig's deposit (4,500), of 23,000 in all.
        Assert.Equal(12500m, cart.Total);
        Assert.Equal((23000m, 10500m, "1 day before"), (cart.Payment!.OrderTotal, cart.Payment.Remaining, cart.Payment.RestDue));
    }

    [Fact]
    public async Task Adding_to_a_deposit_cart_keeps_it_a_deposit_and_the_deposit_follows_the_items()
    {
        Guid braids = Braids();
        Guid bag = _catalog.Product("Quilted bag", 4000m);
        CheckoutResult cart = await _checkouts.CreateAsync(Ws, Cart("deposit", new CheckoutItem(braids, null, 1)), default);

        CheckoutResult more = await _checkouts.AddToCartAsync(Ws, new ChangeCartRequest("agt_1", _whatsApp, Sender, [new CartItemChange(bag, null, 1)], "add-1"), default);

        Assert.Equal(cart.OrderId, more.OrderId);
        Assert.Equal((9000m, 24000m), (more.Total, more.Payment!.OrderTotal));
    }

    // ---- Bookings ---------------------------------------------------------------------------

    [Fact]
    public async Task A_booked_appointment_sets_when_the_rest_is_due()
    {
        Guid decor = _catalog.Product("Event decor", 200000m);
        _catalog.Terms(decor, ["deposit"], deposit: 50000m, restDaysBefore: 7);
        DateTime party = Now.AddDays(30);
        _calendar.Events.Add(new CalendarEvent
        {
            Id = Guid.NewGuid(), WorkspaceId = Ws, ChannelConnectionId = _whatsApp, CustomerSender = Sender, Title = "Decor", StartsAt = party,
            EndsAt = party.AddHours(4), TimeZone = "Africa/Lagos", ProductId = decor,
        });
        Guid booking = _calendar.Events[0].Id;

        CheckoutResult cart = await _checkouts.CreateAsync(Ws, Cart(null, new CheckoutItem(decor, null, 1)) with { AppointmentId = booking }, default);

        PaymentOrder order = Assert.Single(_orders.Orders);
        Assert.Equal(((Guid?)booking, (DateTime?)party, (DateTime?)party.AddDays(-7)), (order.AppointmentId, order.AppointmentAt, order.RestDueAt));
        Assert.Equal($"by {party.AddDays(-7):ddd d MMM}", cart.Payment!.RestDue);

        // Another customer's booking, or one for a service that isn't in the cart, isn't taken.
        Guid bag = _catalog.Product("Quilted bag", 4000m);
        Assert.Contains("isn't in the cart", (await Assert.ThrowsAsync<CheckoutRefusedException>(() =>
            _checkouts.CreateAsync(Ws, Cart(null, new CheckoutItem(bag, null, 1)) with { AppointmentId = booking }, default))).Message);
        Assert.Contains("another conversation", (await Assert.ThrowsAsync<CheckoutRefusedException>(() =>
            _checkouts.CreateAsync(Ws, Cart(null, new CheckoutItem(decor, null, 1)) with { Sender = "2348099999999", AppointmentId = booking }, default))).Message);
        Assert.Contains("in the past", (await Assert.ThrowsAsync<CheckoutRefusedException>(() =>
            _checkouts.CreateAsync(Ws, Cart(null, new CheckoutItem(decor, null, 1)) with { AppointmentAt = Now.AddDays(-1) }, default))).Message);
    }

    // ---- Paying the deposit, then the rest ---------------------------------------------------

    [Fact]
    public async Task A_paid_deposit_counts_as_paid_and_gets_its_rest_straight_away()
    {
        Guid braids = Braids();
        DateTime appointment = Now.AddDays(10);
        CheckoutResult cart = await _checkouts.CreateAsync(Ws, Cart("deposit", new CheckoutItem(braids, null, 1)) with { AppointmentAt = appointment }, default);

        PaymentOrder deposit = await PayAsync(Token(cart), 5000m);

        Assert.Equal((PaymentOrderStatus.Paid, (string?)null), (deposit.Status, deposit.AttentionReason));
        Assert.Equal([deposit.Reference], _stock.Committed);
        Assert.Equal(500_000L, Assert.Single(_orders.Credits).AmountMinor);
        PaymentOrder rest = _orders.Orders.Single(o => o.Instalment == PaymentInstalment.Rest);
        Assert.Equal((deposit.Id, 1_500_000L, PaymentOrderStatus.AwaitingCheckout, CheckoutHoldMode.Never, (DateTime?)appointment),
            (rest.ParentOrderId!.Value, rest.TotalMinor, rest.Status, rest.HoldMode, rest.RestDueAt));
        Assert.Equal(appointment + Instalments.RestOpenFor, rest.ExpiresAt);

        // payment.confirmed says it's a deposit, what's left and when, with the rest's link.
        JsonElement confirmed = Payload(Assert.Single(_orders.Events));
        Assert.Equal("deposit", confirmed.GetProperty("instalment").GetString());
        Assert.Equal((20000m, 15000m), (confirmed.GetProperty("order_total").GetDecimal(), confirmed.GetProperty("remaining").GetDecimal()));
        Assert.Equal(appointment, confirmed.GetProperty("rest_due_at").GetDateTime());
        Assert.EndsWith("/pay/" + rest.LinkCode, confirmed.GetProperty("rest_checkout_url").GetString());
        Assert.Contains("The deposit is paid", confirmed.GetProperty("guidance").GetString());
    }

    [Fact]
    public async Task The_rest_is_its_own_checkout_never_priced_again_and_paying_it_completes_the_order()
    {
        Guid braids = Braids();
        CheckoutResult cart = await _checkouts.CreateAsync(Ws, Cart("deposit", new CheckoutItem(braids, null, 1)), default);
        PaymentOrder deposit = await PayAsync(Token(cart), 5000m);
        PaymentOrder rest = _orders.Orders.Single(o => o.Instalment == PaymentInstalment.Rest);

        // The business changes the price meanwhile: the rest is what was agreed.
        _catalog.Change(braids, price: 30000m);
        int catalogCalls = _catalog.Calls.Count;
        CheckoutView view = await _checkouts.GetAsync(rest.LinkCode!, default);
        Assert.Equal((CheckoutState.Open, true, 15000m), (view.State, view.CanPay, view.Total));
        Assert.Equal(new CheckoutPart("rest", 15000m, 20000m, 5000m, 0m, null, "on the day"), view.Payment);
        Assert.Equal(catalogCalls, _catalog.Calls.Count);

        // It can't be changed, and a new cart for the conversation doesn't replace it.
        await Assert.ThrowsAsync<CheckoutChangedException>(() => _checkouts.ChangeAsync(rest.LinkCode!, new ChangeCheckoutRequest([new CheckoutItem(braids, null, 2)]), default));
        Guid bag = _catalog.Product("Quilted bag", 4000m);
        await _checkouts.CreateAsync(Ws, Cart(null, new CheckoutItem(bag, null, 1)), default);
        Assert.Equal(PaymentOrderStatus.AwaitingCheckout, _orders.Get(rest.Id).Status);

        PaymentOrder paid = await PayAsync(rest.LinkCode!, 15000m);

        Assert.Equal(PaymentOrderStatus.Paid, paid.Status);
        Assert.Equal("Ada's Studio: rest of 1 x Box braids", _provider.Calls[^1].Description);
        Assert.Equal([deposit.Reference], _stock.Committed);
        JsonElement event2 = Payload(_orders.Events[^1]);
        Assert.Equal(("rest", deposit.Id), (event2.GetProperty("instalment").GetString(), event2.GetProperty("deposit_order_id").GetGuid()));
        Assert.Equal(0m, event2.GetProperty("remaining").GetDecimal());
        Assert.Equal(PaymentInstalment.Rest, _notifier.Told[^1].Instalment);
    }

    [Fact]
    public async Task A_short_payment_on_a_deposit_still_needs_a_look_and_gets_no_rest()
    {
        Guid braids = Braids();
        CheckoutResult cart = await _checkouts.CreateAsync(Ws, Cart("deposit", new CheckoutItem(braids, null, 1)), default);

        PaymentOrder deposit = await PayAsync(Token(cart), 3000m);

        Assert.Equal(PaymentOrderStatus.NeedsAttention, deposit.Status);
        Assert.Equal("The customer paid NGN 3,000.00, but the deposit is NGN 5,000.00.", deposit.AttentionReason);
        Assert.DoesNotContain(_orders.Orders, o => o.Instalment == PaymentInstalment.Rest);
    }

    // ---- Asking for the rest when it's due ----------------------------------------------------

    [Fact]
    public async Task When_the_rest_falls_due_the_agent_is_told_once_with_its_link()
    {
        Guid braids = Braids();
        DateTime appointment = Now.AddDays(5);
        CheckoutResult cart = await _checkouts.CreateAsync(Ws, Cart("deposit", new CheckoutItem(braids, null, 1)) with { AppointmentAt = appointment }, default);
        PaymentOrder deposit = await PayAsync(Token(cart), 5000m);
        PaymentOrder rest = _orders.Orders.Single(o => o.Instalment == PaymentInstalment.Rest);

        Assert.Equal(0, await _payments.RequestRestsDueAsync(default));

        _clock.Advance(TimeSpan.FromDays(4.5));
        Assert.Equal(1, await _payments.RequestRestsDueAsync(default));
        Assert.Equal(0, await _payments.RequestRestsDueAsync(default));

        PaymentEventOutbox due = _orders.Events.Single(e => e.Type == PaymentEvents.RestDue);
        JsonElement payload = Payload(due);
        Assert.Equal((rest.Id, deposit.Id, 15000m), (payload.GetProperty("order_id").GetGuid(), payload.GetProperty("deposit_order_id").GetGuid(), payload.GetProperty("rest").GetDecimal()));
        Assert.EndsWith("/pay/" + rest.LinkCode, payload.GetProperty("checkout_url").GetString());
        Assert.Equal(Now, _orders.Get(deposit.Id).RestRequestedAt);
        Assert.Equal(deposit.Id, Assert.Single(_notifier.RestsRequested).Deposit);
    }

    [Fact]
    public async Task A_rest_whose_link_ran_out_gets_a_new_one_and_a_rest_paid_early_is_not_asked_for()
    {
        Guid braids = Braids();
        CheckoutResult first = await _checkouts.CreateAsync(Ws, Cart("deposit", new CheckoutItem(braids, null, 1)) with { AppointmentAt = Now.AddDays(3) }, default);
        PaymentOrder deposit = await PayAsync(Token(first), 5000m);
        PaymentOrder oldRest = _orders.Orders.Single(o => o.Instalment == PaymentInstalment.Rest);
        _orders.Orders.Single(o => o.Id == oldRest.Id).Status = PaymentOrderStatus.Expired;

        _clock.Advance(TimeSpan.FromDays(2.5));
        Assert.Equal(1, await _payments.RequestRestsDueAsync(default));

        PaymentOrder newRest = _orders.Orders.Where(o => o.Instalment == PaymentInstalment.Rest).OrderBy(o => o.CreatedAt).Last();
        Assert.NotEqual(oldRest.Id, newRest.Id);
        Assert.Equal((deposit.Id, 1_500_000L), (newRest.ParentOrderId!.Value, newRest.TotalMinor));
        Assert.Equal(newRest.Id, Payload(_orders.Events.Single(e => e.Type == PaymentEvents.RestDue)).GetProperty("order_id").GetGuid());

        // Another customer paid their rest before it fell due: marked, but nothing is sent.
        CheckoutResult second = await _checkouts.CreateAsync(Ws, Cart("deposit", new CheckoutItem(braids, null, 1)) with { Sender = "2348022222222", AppointmentAt = Now.AddDays(3) }, default);
        PaymentOrder secondDeposit = await PayAsync(Token(second), 5000m);
        await PayAsync(_orders.Orders.Single(o => o.ParentOrderId == secondDeposit.Id).LinkCode!, 15000m);
        _clock.Advance(TimeSpan.FromDays(2.5));
        Assert.Equal(0, await _payments.RequestRestsDueAsync(default));
        Assert.NotNull(_orders.Get(secondDeposit.Id).RestRequestedAt);
        Assert.Single(_orders.Events, e => e.Type == PaymentEvents.RestDue);
    }
}
